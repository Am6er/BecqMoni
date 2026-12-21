package aswf;
import java.io.EOFException;
import java.io.IOException;
import java.nio.ByteBuffer;
import java.nio.charset.CharacterCodingException;
import java.nio.charset.CodingErrorAction;
import java.nio.charset.StandardCharsets;
import java.util.Arrays;
import java.util.LinkedHashMap;
import java.util.Map;
import java.util.zip.CRC32;
import org.json.JSONArray;
import org.json.JSONException;
import org.json.JSONObject;
import org.json.JSONTokener;

/** Internal binary decoder, CRC implementation and count codec shared by the public API. */
final class Codec {
    static final int MAJOR = 7;
    private static final byte[] MAGIC = ascii("ASW7");
    private static final byte[] END_MAGIC = ascii("END7");
    private static final int HEADER_SIZE = 32;
    private static final int ROW_LIMIT = 327727;

    /** Decoded row API: unsigned counters are represented as long values in 0..4294967295. */
    public static final class Row {
        public long index, timestamp100ns, durationUs, session, sequence;
        public int code, grid, channels;
        public long[] counts;
        public double[] calibration;
        public final Map<Integer, byte[]> tlvs = new LinkedHashMap<Integer, byte[]>();
        public String sensors;
        public JSONObject telemetry;
    }

    /** Use one Reader per thread. Full reads and slices visit one row at a time. */
    public interface Visitor {
        void accept(Row row) throws IOException;
    }

    private interface Access extends AutoCloseable {
        long length() throws IOException; void seek(long p) throws IOException; long getFilePointer() throws IOException;
        int read(byte[] b, int off, int len) throws IOException; void close() throws IOException;
    }
    private static final class RafAccess implements Access {
        final LiveFiles.Input input;
        RafAccess(String path) throws IOException {
            input = new LiveFiles.Input(path);
        }
        public long length() throws IOException { return input.get().length(); }
        public void seek(long p) throws IOException { input.get().seek(p); }
        public long getFilePointer() throws IOException { return input.get().getFilePointer(); }
        public int read(byte[] b, int o, int n) throws IOException { return input.get().read(b, o, n); }
        public void close() throws IOException { input.close(); }
    }
    private static final class ChannelAccess implements Access {
        final java.nio.channels.FileChannel f; ChannelAccess(java.nio.channels.FileChannel f) { this.f = f; }
        public long length() throws IOException { return f.size(); }
        public void seek(long p) throws IOException { f.position(p); }
        public long getFilePointer() throws IOException { return f.position(); }
        public int read(byte[] b, int o, int n) throws IOException { return f.read(ByteBuffer.wrap(b, o, n)); }
        public void close() { }
    }

    public static final class Reader implements AutoCloseable {
        private final Access file;
        private final boolean ownsFile;
        final Header h;
        public final long rowCount;
        public final double[] baseline; // null if absent, u32 is exactly representable
        private final boolean live;
        private long liveEnd;
        private WriterState stateIdentity;
        private WriterState recoveredState;
        private Checkpoint confirmed;
        private boolean previousClose, needsCheckpoint, ambiguousTail;
        // Only closing pairs have variable lengths. Store their physical end,
        // never the row payloads or an offset per spectrum.
        private Map<Long, Long> closures;
        private long liveLastBlock, liveGeneration, incompleteTailBytes;
        private byte[] liveRowBuffer;
        public final boolean complete;

        public Reader(String path) throws IOException, JSONException {
            this(path, false);
        }

        public Reader(String path, boolean openLive) throws IOException, JSONException {
            this(new RafAccess(path), true, openLive, false);
        }
        Reader(java.nio.channels.FileChannel channel, boolean openLive) throws IOException, JSONException {
            this(new ChannelAccess(channel), false, openLive, false);
        }
        Reader(java.nio.channels.FileChannel channel, boolean openLive, boolean recovery) throws IOException, JSONException {
            this(new ChannelAccess(channel), false, openLive, recovery);
        }
        private Reader(Access source, boolean owns, boolean openLive, boolean recovery) throws IOException, JSONException {
            file = source; ownsFile = owns;
            try {
                h = readHeader(file, openLive);
                baseline = h.baseline;
                live = h.mask == 3 || h.mask == 7 || h.mask == 15 || h.mask == 31;
                if (h.mask == 31) {
                    long size = file.length();
                    liveEnd = h.startRows;
                    if (size >= (1L << 62) || size < liveEnd ||
                        !accept(liveEnd - 96, size, AswfWriter.checkpoint(0, 0, liveEnd, 0, h.headerCrc, false)) ||
                        !accept(liveEnd - 48, size, new byte[48]))
                        throw new IOException("invalid append-only header");
                    confirmed = new Checkpoint();
                    recoveredState = new WriterState();
                    try {
                        scanAppendOnly(size);
                    } catch (IOException | JSONException ex) {
                        if (!openLive || recovery) throw ex;
                        ambiguousTail = true;
                    }
                    rowCount = h.rowCount;
                    complete = previousClose && liveEnd == size;
                    incompleteTailBytes = size - liveEnd;
                    h.indexStart = liveEnd;
                    if (!openLive && !complete) throw new IOException("recording is not closed");
                } else if (live) {
                    long data = h.startRows;
                    Checkpoint cp = liveCheckpoint(file, data, h.headerCrc);
                    confirmed = cp;
                    if (!openLive && !cp.closed)
                        throw new IOException("live recording is not complete");
                    long size = file.length();
                    WriterState savedState = null;
                    boolean staleClosed = false;
                    if ((h.mask == 7 || h.mask == 15) && cp.closed) {
                        try {
                            if (cp.end > size - 8) throw new IOException("closed STA7 missing");
                            byte[] sh = new byte[8]; file.seek(cp.end); readFully(file, sh);
                            long sl = u32(sh, 4);
                            if (!prefix(sh, 4, "STA7") || sl < 64 || sl > WriterState.MAX_BYTES || sl != size - cp.end)
                                throw new IOException("closed STA7 boundary mismatch");
                            byte[] sb = new byte[(int) sl];
                            System.arraycopy(sh, 0, sb, 0, sh.length);
                            readFully(file, sb, sh.length, sb.length - sh.length);
                            savedState = WriterState.decode(sb, h.headerCrc, cp.generation, cp.count, cp.end, cp.lastBlock);
                        } catch (IOException damaged) {
                            if (!recovery || !cp.staleFallback || cp.end >= size) throw damaged;
                            byte[] next = new byte[(int)Math.min(4, size-cp.end)]; file.seek(cp.end); readFully(file,next);
                            if (next.length != 4 || !prefix(next, 4, cp.count % 256 == 0 ? "BLK7" : "ROW7"))
                                throw damaged;
                            staleClosed = true;
                        }
                    }
                    stateIdentity = savedState;
                    // Only the locked mask-15 writer replays the checkpoint and tail
                    // before this constructor returns. Other readers validate immediately.
                    boolean replay = h.mask == 15 && !owns;
                    liveEnd = checkLiveBoundary(file, data, cp, h, replay);
                    liveLastBlock = cp.lastBlock;
                    long visible = cp.count;
                    while (liveEnd < size && visible < Long.MAX_VALUE) {
                        if ((h.mask == 7 || h.mask == 15) && size > liveEnd) {
                            byte[] m = new byte[(int)Math.min(4, size-liveEnd)]; file.seek(liveEnd); readFully(file, m);
                            if (prefix(m, m.length, "STA7")) {
                                if (staleClosed) throw new IOException("unexpected state after stale checkpoint");
                                break;
                            }
                        }
                        long next = liveNextEnd(file, liveEnd, size, visible, h, liveLastBlock, replay);
                        if (next <= liveEnd) break;
                        if ((visible & 255) == 0) liveLastBlock = liveEnd;
                        liveEnd = next;
                        visible++;
                    }
                    if (staleClosed && visible == cp.count)
                        throw new IOException("unconfirmed successor to closed checkpoint");
                    incompleteTailBytes = size - liveEnd;
                    liveGeneration = cp.generation;
                    rowCount = visible;
                    complete = cp.closed && !staleClosed && (h.mask == 7 || h.mask == 15 ? savedState != null : cp.end == size) &&
                        liveEnd == cp.end && (h.mask == 7 || h.mask == 15 ? size == cp.end + u32At(file, cp.end + 4) : cp.end == size);
                    if (complete) incompleteTailBytes = 0;
                    if (!openLive && !complete) throw new IOException("live recording changed during open");
                    h.indexStart = liveEnd;
                    h.rowCount = visible;
                    h.startRows = data;
                    if (replay) recoveredState = restoreFastState(cp, visible);
                } else {
                    rowCount = h.rowCount;
                    complete = true;
                    if (offset(0) != h.startRows) throw new IOException("bad first offset");
                }
            } catch (Exception ex) {
                try {
                    if (ownsFile) file.close();
                } catch (IOException close) {
                    ex.addSuppressed(close);
                }
                throw ex;
            }
        }

        public JSONObject metadata() {
            return h.metadata;
        }
        long liveEnd() { return liveEnd; }
        long liveLastBlock() { return liveLastBlock; }
        long liveGeneration() { return liveGeneration; }
        WriterState liveState() { return stateIdentity; }
        WriterState recoveredState() { return recoveredState; }

        long confirmedRowCount() { return live ? confirmed.count : rowCount; }
        boolean ambiguousTail() { return ambiguousTail; }
        boolean previousClose() { return previousClose; }
        boolean needsCheckpoint() { return needsCheckpoint; }
        boolean hasUnconfirmedRows() { return rowCount != confirmed.count; }

        private WriterState restoreFastState(Checkpoint cp, long visible) throws IOException, JSONException {
            long first = cp.count == 0 ? 0 : (cp.count-1) / 256 * 256;
            WriterState state = new WriterState();
            long firstRow = 0;
            if (first != 0) {
                WriterState[] captured = new WriterState[1];
                firstRow = blockRowStart(file, cp.lastBlock, first/256, cp.end, h, null, captured, null);
                state = captured[0];
                if ("segment".equals(h.metadata.optString("kind"))) state.checkSegment(first);
            }
            verifyRows(first, visible, state, row -> {}, firstRow);
            state.checkBudget();
            return state;
        }

        // Import starts at row zero. Resume starts at the confirmed block,
        // seeded with its immutable snapshot. The same row checks apply to both.
        private void verifyRows(long first, long stop, WriterState state, Visitor sink, long firstRow)
            throws IOException, JSONException {
            boolean segment = "segment".equals(h.metadata.optString("kind"));
            readLiveRange(first, stop, row -> {
                account(state, row, segment);
                sink.accept(row);
            }, state, firstRow);
            if (stateIdentity != null && (!state.ranges.equals(stateIdentity.ranges)
                || !state.units.equals(stateIdentity.units) || state.lastSession != stateIdentity.lastSession
                || state.lastSequence != stateIdentity.lastSequence))
                throw new IOException("STA7 summary disagrees with rows");
        }

        private static void checkSegmentRow(WriterState state, Row row) throws IOException {
            if (row.session != state.lastSession ||
                row.sequence != ((state.lastSequence + 1) & 0xffffffffL))
                throw new IOException("non-contiguous segment");
            byte[] flags = row.tlvs.get(4);
            if (flags == null) flags = row.tlvs.get(0x800a);
            if (flags != null && (u16(flags, 0) & 0x00b0) != 0)
                throw new IOException("segment flags after first row");
        }

        private static void account(WriterState state, Row row, boolean segment) throws IOException {
            if (segment && row.index != 0) checkSegmentRow(state, row);
            state.add(row.session, row.sequence);
            try { checkUnits(state.units, row); }
            catch (JSONException ex) { throw new IOException("invalid fields", ex); }
            if (state.units.size() > 65536) throw new IOException("live sensor-name limit exceeded");
        }

        // Compare even an interrupted publication with the canonical bytes
        // generated from the rows before it. Commit the boundary only as a unit.
        private boolean accept(long at, long limit, byte[] expected) throws IOException {
            int length = (int)Math.min(expected.length, limit - at);
            file.seek(at);
            byte[] part = readBytes(file, length);
            for (int i = 0; i < length; ++i)
                if (part[i] != expected[i]) throw new IOException("unexpected recording bytes at " + (at+i));
            return length == expected.length;
        }

        private boolean publishBoundary(boolean closed, long size) throws IOException {
            long pos = liveEnd;
            if (closed) {
                byte[] state = recoveredState.encode(h.headerCrc, liveGeneration+1, h.rowCount, pos, liveLastBlock);
                if (!accept(pos, size, state)) return false;
                pos += state.length;
            }
            byte[] slot = AswfWriter.checkpoint(liveGeneration+1, h.rowCount, liveEnd, liveLastBlock, h.headerCrc, closed);
            if (!accept(pos, size, slot)) return false;
            if (closed) {
                if (closures == null) closures = new java.util.HashMap<>();
                closures.put(liveEnd, pos+48);
            }
            liveEnd = pos+48;
            liveGeneration++;
            confirmed.count = h.rowCount;
            previousClose = closed;
            needsCheckpoint = false;
            return true;
        }

        private void scanAppendOnly(long size) throws IOException, JSONException {
            boolean segment = "segment".equals(h.metadata.optString("kind"));
            LiveRowData current = new LiveRowData();
            byte[] head = new byte[8];
            int unitBytes = 0;
            while (liveEnd < size) {
                if (needsCheckpoint) {
                    if (!publishBoundary(false, size)) return;
                    continue;
                }
                if (previousClose && h.rowCount == 0) throw new IOException("bytes after empty close");
                long pos = liveEnd, block = liveLastBlock;
                long index = h.rowCount;
                if (file.getFilePointer() != pos) file.seek(pos);
                readFully(file, head, (int)Math.min(size-pos, 8));
                if (!previousClose && head[0] == 'S') {
                    if (!publishBoundary(true, size)) return;
                    continue;
                }
                if (index % 256 == 0) {
                    long b = index/256;
                    long skip = b == 0 ? 0 : findLiveBlock(file, liveLastBlock, b-1, b & (b-1), h.startRows, pos);
                    if (!accept(pos, size, AswfWriter.block(b, liveLastBlock, skip))) return;
                    block = pos;
                    pos += 32;
                    if (b != 0) {
                        if (pos == size) return;
                        file.seek(pos);
                        readFully(file, head, 1);
                        byte[] image = expectedImage(file, h, b, block, liveLastBlock, recoveredState, head[0]);
                        if (!accept(pos, size, image)) return;
                        pos += image.length;
                    }
                    file.seek(pos);
                    readFully(file, head, (int)Math.min(size-pos, 8));
                }
                if (size-pos < 8 || u32(head, 4) > size-pos) {
                    checkPartialRow(pos, size, segment);
                    return;
                }
                readLiveRow(pos, index, size, current);
                Row row = readAtData(index, current.data, current.size, true);
                int priorUnits = recoveredState.units.size();
                int intervals = recoveredState.intervalsAfter(row.session, row.sequence);
                account(recoveredState, row, segment);
                if (priorUnits != recoveredState.units.size()) unitBytes = WriterState.unitBytes(recoveredState.units);
                if (64 + intervals*12 + unitBytes > WriterState.MAX_BYTES)
                    throw new IOException("live state budget exceeded");
                previousClose = false;
                liveLastBlock = block;
                liveEnd = current.end;
                h.rowCount++;
                needsCheckpoint = h.rowCount % 256 == 0;
            }
        }

        private boolean possibleRawLength(int x) {
            return x == 0 || (MAJOR == 8 && x >= 4 && x <= 65535);
        }

        private void checkPartialRow(long pos, long size, boolean segment) throws IOException, JSONException {
            if (size-pos > ROW_LIMIT) throw new IOException("invalid partial row length");
            byte[] tail = readPartialHeader(file, pos, size, h.rowCount);
            if (tail.length < 7) return;
            if (tail.length <= 40) {
                // No codec yet. Require a possible plain row on the default grid.
                int payload = u16(tail, 4) + ((tail[6] & 255) << 16) - 48;
                int channels = h.grids.get(0);
                if (!possibleRawLength(payload) && !possibleRawLength(payload - channels)
                    && !possibleRawLength(payload - 2*channels) && !possibleRawLength(payload - 4*channels))
                    throw new IOException("unverified partial row size");
                if (tail.length < 8) return;
            }
            int n = (int)u32(tail, 4);
            if (segment && h.rowCount != 0) {
                byte[] pair = new byte[8];
                little(pair).putInt((int)recoveredState.lastSession).putInt((int)(recoveredState.lastSequence + 1));
                for (int i = 32; i < Math.min(40, tail.length); ++i)
                    if (tail[i] != pair[i-32]) throw new IOException("invalid partial segment identity");
            }
            if (tail.length >= 40 && recoveredState.contains(u32(tail, 32), u32(tail, 36)))
                throw new IOException("duplicate partial identity");
            file.seek(pos);
            tail = readBytes(file, (int)(size-pos));
            if (tail.length >= n-4) {
                byte[] full = Arrays.copyOf(tail, n);
                little(full).putInt(n-4, (int)crc(full, 0, n-4).getValue());
                for (int i = n-4; i < tail.length; i++)
                    if (full[i] != tail[i]) throw new IOException("invalid partial CRC");
                Row row = readAtData(h.rowCount, full, n);
                if (segment && h.rowCount != 0) checkSegmentRow(recoveredState, row);
                checkUnits(new java.util.HashMap<>(recoveredState.units), row);
            } else if (tail.length > 40) {
                int code = tail[40] & 255;
                int payload = code * h.grids.get(0), x = n - 48 - payload;
                if ((code != 0 && code != 1 && code != 2 && code != 4) ||
                    !possibleRawLength(x) || tail.length > 44 + payload)
                    throw new IOException("unverified partial payload");
                if (tail.length > 41 && tail[41] != 0 || tail.length > 42 && tail[42] != (byte)x ||
                    tail.length > 43 && tail[43] != (byte)(x >> 8))
                    throw new IOException("unverified partial grid or fields");
            }
            rejectAmbiguousRow(tail, 0);
        }

        void validateFastResumeTail() throws IOException, JSONException {
            if (!live || (h.mask != 7 && h.mask != 15) || stateIdentity == null) throw new IOException("fast resume state unavailable");
            if (rowCount == 0) return;
            long first = ((rowCount - 1) / 256) * 256;
            java.util.Set<Long> seen = new java.util.HashSet<>();
            long[] prior = {-1,-1};
            boolean segment = "segment".equals(h.metadata.optString("kind"));
            if (segment) stateIdentity.checkSegment(rowCount);
            readLiveRange(first, rowCount, row -> {
                if (!stateIdentity.contains(row.session,row.sequence)) throw new IOException("STA7 missing final-block identity");
                long key=(row.session<<32)|row.sequence;
                if (!seen.add(key)) throw new IOException("duplicate final-block identity");
                if (segment && prior[0] != -1) {
                    if (row.session != prior[0] || row.sequence != ((prior[1]+1)&0xffffffffL))
                        throw new IOException("non-contiguous final segment block");
                }
                if (segment && row.index != 0) {
                    byte[] flags=row.tlvs.get(4); if(flags==null)flags=row.tlvs.get(0x800a);
                    if(flags!=null && (u16(flags,0)&0x00b0)!=0) throw new IOException("segment flags in final block");
                }
                prior[0]=row.session;prior[1]=row.sequence;
                if(row.telemetry!=null) try {
                    java.util.Iterator<String> names=row.telemetry.keys();
                    while(names.hasNext()) { String name=names.next(); String unit=row.telemetry.getJSONObject(name).getString("unit");
                        if(!unit.equals(stateIdentity.units.get(name))) throw new IOException("STA7 sensor unit mismatch"); }
                } catch(JSONException e) { throw new IOException("invalid final-block sensors",e); }
            });
            if (prior[0] != stateIdentity.lastSession || prior[1] != stateIdentity.lastSequence)
                throw new IOException("STA7 last row mismatch");
        }
        long incompleteTailBytes() { return incompleteTailBytes; }
        Header header() { return h; }
        void validateRecoveryTail() throws IOException, JSONException {
            if (ambiguousTail) throw new IOException("ambiguous tail");
            if (h.mask == 31 || !live || incompleteTailBytes == 0) return;
            if (incompleteTailBytes > WriterState.MAX_BYTES + 32 + ROW_LIMIT) throw new IOException("recovery tail exceeds STA7 limit");
            byte[] tail = new byte[(int) incompleteTailBytes];
            file.seek(liveEnd);
            readFully(file, tail);
            if ((h.mask == 7 || h.mask == 15) && prefix(tail, Math.min(4, tail.length), "STA7")) {
                WriterState derived = h.mask == 15 ? recoveredState : new WriterState();
                if (h.mask == 7) readAll(row -> {
                    derived.add(row.session,row.sequence);
                    if (row.telemetry != null) try {
                        java.util.Iterator<String> names=row.telemetry.keys();
                        while(names.hasNext()) { String name=names.next(); derived.units.put(name,row.telemetry.getJSONObject(name).getString("unit")); }
                    } catch(JSONException e) { throw new IOException("invalid sensor state",e); }
                });
                boolean matched = false;
                long[] candidates = confirmed.closed ? new long[0] : new long[] { confirmed.generation + 1,
                    (rowCount == confirmed.count && liveEnd == confirmed.end && confirmed.generation > 0) ? confirmed.generation - 1 : -1 };
                for (long generation : candidates) if (generation >= 0) {
                    byte[] expected = derived.encode(h.headerCrc,generation,rowCount,liveEnd,liveLastBlock);
                    if (tail.length <= expected.length && Arrays.equals(tail,Arrays.copyOf(expected,tail.length))) matched=true;
                }
                if (!matched) throw new IOException("unrecognized interrupted STA7 trailer");
                return;
            }
            int start = rowCount % 256 == 0 ? 32 : 0;
            if (h.mask == 15 && start != 0 && rowCount != 0 && tail.length > start) {
                byte[] expected = encodeImage(file, h, rowCount/256, liveEnd, liveLastBlock, recoveredState);
                int bytes = Math.min(tail.length-start, expected.length);
                for (int i = 0; i < bytes; ++i)
                    if (tail[start+i] != expected[i]) throw new IOException("incorrect partial state");
                start += bytes;
            }
            rejectAmbiguousRow(tail, start);
        }

        private static void rejectAmbiguousRow(byte[] tail, int start) throws IOException {
            if (tail.length-start < 48) return;
            int declared = little(tail).getInt(start+4);
            // The damaged row may be followed by just a prefix of the next record.
            for (int end = start + 48; end <= tail.length; ++end) {
                if (end != tail.length && !prefixAt(tail, end, "ROW7") &&
                    !prefixAt(tail, end, "BLK7") && !prefixAt(tail, end, "STA7") && !prefixAt(tail, end, "CKP7")) continue;
                little(tail).putInt(start + 4, end - start);
                if (crc(tail, start, end - start - 4).getValue() == u32(tail, end - 4))
                    throw new IOException("ambiguous final row length");
            }
            little(tail).putInt(start+4, declared);
            for (int i = start + 1; i <= tail.length - 48; ++i) {
                if (u32(tail, i) != 0x37574f52L) continue;
                long n = u32(tail, i + 4);
                if (n >= 48 && n <= tail.length - i &&
                    crc(tail, i, (int)n - 4).getValue() == u32(tail, i + (int)n - 4))
                    throw new IOException("ambiguous recovery tail contains a complete row");
            }
        }

        public void readAll(Visitor sink) throws IOException, JSONException {
            if (live) {
                verifyRows(0, rowCount, new WriterState(), sink, 0);
                return;
            }
            if (crc(file, h.indexStart, 8 * rowCount).getValue() != h.indexCrc)
                throw new IOException("index CRC mismatch");
            Map<Long, Long> first = new java.util.HashMap<>();
            Map<String, String> units = new java.util.HashMap<>();
            slice(0, rowCount, row -> {
                long key = (row.session << 32) | row.sequence;
                Long prior = first.putIfAbsent(key, row.index);
                try {
                    if (prior != null && !sameRow(readRow(prior), row, h))
                        throw new IOException("conflicting session and sequence");
                    checkUnits(units, row);
                } catch (JSONException ex) {
                    throw new IOException("invalid fields", ex);
                }
                sink.accept(row);
            });
        }

        public void slice(long first, long stop, Visitor sink) throws IOException, JSONException {
            if (first < 0 || first > stop || stop > rowCount)
                throw new IllegalArgumentException("bad range");
            if (live) {
                readLiveRange(first, stop, sink);
                return;
            }
            // Page just the requested offsets. The last row ends at the index.
            while (first < stop) {
                int count = (int) Math.min(8192, stop - first);
                int entries = first + count == rowCount ? count : count + 1;
                file.seek(h.indexStart + first * 8);
                ByteBuffer page = little(readBytes(file, entries * 8));
                long left = page.getLong();
                for (int j = 0; j < count; ++j) {
                    long right = page.hasRemaining() ? page.getLong() : h.indexStart;
                    sink.accept(readAt(first + j, left, right));
                    left = right;
                }
                first += count;
            }
        }

        public Row readRow(long i) throws IOException, JSONException {
            if (i < 0 || i >= rowCount)
                throw new IllegalArgumentException("row out of bounds");
            if (live) {
                final Row[] result = new Row[1];
                readLiveRange(i, i + 1, row -> result[0] = row);
                return result[0];
            }
            return readAt(i, offset(i), offset(i + 1));
        }

        private void readLiveRange(long first, long stop, Visitor sink) throws IOException, JSONException {
            readLiveRange(first, stop, sink, null, 0);
        }

        private void readLiveRange(long first, long stop, Visitor sink, WriterState progress, long firstRow)
            throws IOException, JSONException {
            if (first == stop) return;
            long blockNo = first / 256;
            byte[] header = new byte[32];
            long blockAddress = findLiveBlock(file, liveLastBlock, (rowCount - 1) / 256,
                blockNo, h.startRows, liveEnd, header);
            long previousBlock = checkBlockLinks(file, header, blockAddress, blockNo, h.startRows);
            if (firstRow != 0 && blockAddress != confirmed.lastBlock)
                throw new IOException("unrelated recovery block");
            long at = firstRow != 0 ? firstRow :
                blockRowStart(file, blockAddress, blockNo, liveEnd, h, null, null, previousBlock);
            long row = blockNo * 256;
            LiveRowData current = new LiveRowData();
            for (; row < stop; row++) {
                if (row != blockNo * 256 && (row & 255) == 0) {
                    long number = row / 256;
                    long expectedSkip = number == 0 ? 0 : findLiveBlock(file, blockAddress, number - 1,
                        number & (number - 1), h.startRows, liveEnd);
                    byte[] b = checkBlock(file, at, number, h.startRows, liveEnd);
                    if (little(b).getLong(12) != blockAddress || little(b).getLong(20) != expectedSkip)
                        throw new IOException("invalid live block links");
                    long previous = little(b).getLong(12);
                    blockAddress = at;
                    at = blockRowStart(file, at, number, liveEnd, h, progress, null, previous);
                }
                readLiveRow(at, row, liveEnd, current);
                long end = current.end;
                if (h.mask == 31) {
                    if ((row+1) % 256 == 0 && end < liveEnd) end += 48;
                    if (closures != null) end = closures.getOrDefault(end, end);
                } else if (row + 1 == confirmed.count && (end != confirmed.end || blockAddress != confirmed.lastBlock))
                    throw new IOException("checkpoint does not match row chain");
                if (row + 1 == rowCount && (end != liveEnd || liveLastBlock != blockAddress))
                    throw new IOException("live end mismatch");
                if (row >= first) sink.accept(readAtData(row, current.data, current.size, true));
                at = end;
            }
        }

        // Reuse a large buffer only for this traversal. A nested callback can
        // move the file position, but all returned spectra own their data.
        private static final class LiveRowData {
            long end;
            int size;
            byte[] data, largeBuffer;
            final CRC32 crc = new CRC32();
        }

        private void readLiveRow(long at, long index, long limit, LiveRowData result) throws IOException {
            if (at < h.startRows || at > limit - 48) throw new IOException("short live row header");
            if (liveRowBuffer == null) liveRowBuffer = new byte[4096];
            if (file.getFilePointer() != at) file.seek(at);
            readFully(file, liveRowBuffer, 16);
            long declared = u32(liveRowBuffer, 4);
            if (!prefix(liveRowBuffer, 4, "ROW7") || declared < 48 || declared > ROW_LIMIT || declared > limit - at)
                throw new IOException("invalid live row size or magic");
            if (little(liveRowBuffer).getLong(8) != index) throw new IOException("invalid live row index");
            int size = (int) declared;
            byte[] data = liveRowBuffer;
            if (size > data.length) {
                if (result.largeBuffer == null || result.largeBuffer.length < size)
                    result.largeBuffer = new byte[size];
                data = result.largeBuffer;
                System.arraycopy(liveRowBuffer, 0, data, 0, 16);
            }
            readFully(file, data, 16, size - 16);
            // Preserve CRC checks on every traversed row, including those before first.
            result.crc.reset();
            result.crc.update(data, 0, size - 4);
            if (result.crc.getValue() != u32(data, size - 4)) throw new IOException("invalid live row CRC");
            result.data = data;
            result.size = size;
            result.end = at + size;
        }

        private long offset(long i) throws IOException {
            if (i == rowCount)
                return h.indexStart;
            file.seek(h.indexStart + i * 8);
            byte[] b = new byte[8]; readFully(file, b); return little(b).getLong();
        }

        private Row readAt(long i, long start, long end) throws IOException, JSONException {
            if (start < h.startRows || end <= start || end > h.indexStart || end - start < 48
                || end - start > ((h.mask & 1) != 0 ? ROW_LIMIT : 98351))
                throw new IOException("bad row offsets");
            if (file.getFilePointer() != start) file.seek(start);
            byte[] data = readBytes(file, (int) (end - start));
            return readAtData(i, data, data.length);
        }

        private Row readAtData(long i, byte[] data, int length) throws IOException, JSONException {
            return readAtData(i, data, length, false);
        }

        private Row readAtData(long i, byte[] data, int length, boolean crcChecked) throws IOException, JSONException {
            int last = length - 4;
            if (!crcChecked && crc(data, 0, last).getValue() != u32(data, last))
                throw new IOException("row CRC mismatch at " + i);
            ByteBuffer b = little(data);
            if (!prefix(data, 4, "ROW7") || b.getInt(4) != length
                || b.getLong(8) != i)
                throw new IOException("bad row prefix");
            Row row = new Row();
            row.index = i;
            row.timestamp100ns = b.getLong(16);
            row.durationUs = b.getLong(24); // use Long.toUnsignedString for display
            row.session = u32(data, 32);
            row.sequence = u32(data, 36);
            row.code = data[40] & 255;
            row.grid = data[41] & 255;
            int tail = last - u16(data, 42);
            if (tail < 44)
                throw new IOException("invalid TLV length");
            // Resolve the inline grid before allocating the channel array.
            if (row.grid != 255) {
                Integer n = h.grids.get(row.grid);
                if (n == null)
                    throw new IOException("undeclared grid");
                row.channels = n;
                row.calibration = h.calibrations.get(row.grid).clone();
            }
            parseTlvs(data, tail, last, row, h);
            row.counts = decode(row.code, data, 44, tail, row.channels);
            return row;
        }

        @Override
        public void close() throws IOException {
            if (ownsFile) file.close();
        }
    }

    private static ByteBuffer little(byte[] b) {
        return ByteBuffer.wrap(b).order(java.nio.ByteOrder.LITTLE_ENDIAN);
    }

    static final class Header {
        long startRows, indexStart, rowCount, indexCrc;
        long headerCrc;
        int mask, minor, baseKind;
        String metadataJson;
        JSONObject metadata;
        double[] baseline;
        Map<Integer, Integer> grids = new LinkedHashMap<>();
        Map<Integer, double[]> calibrations = new LinkedHashMap<>();
    }

    private static Header readHeader(Access f, boolean live) throws IOException, JSONException {
        Header h = new Header();
        byte[] prefix = readBytes(f, 32);
        h.minor = u16(prefix, 6);
        h.mask = (int) u32(prefix, 16);
        int n = u16(prefix, 12), kind = prefix[14] & 255;
        int size = (int) u32(prefix, 8);
        if (!Arrays.equals(MAGIC, Arrays.copyOf(prefix, 4)) || u16(prefix, 4) != MAJOR || prefix[15] != 0
            || u32(prefix, 20) != 0 || (h.mask != 0 && h.mask != 1 && h.mask != 3 && h.mask != 7 && h.mask != 15 && h.mask != 31)
            || (h.mask == 3 && h.minor < 2) || (h.mask == 7 && h.minor < 3) || ((h.mask == 15 || h.mask == 31) && h.minor < 4)
            || size < 2 || size > 1048576 || kind > 2
            || (h.mask == 0 ? n < 2 || n > 8192 : h.minor == 0))
            throw new IOException("invalid header or unsupported capability");
        if (n == 0)
            n = 65536;
        byte[] json = readBytes(f, size);
        CRC32 hc = crc(prefix, 0, 28);
        hc.update(json);
        if (hc.getValue() != u32(prefix, 28))
            throw new IOException("header CRC mismatch");
        h.baseKind = kind;
        h.headerCrc = hc.getValue();
        loadMetadata(h, n, json);
        if (h.mask == 31) {
            Object id = h.metadata.opt("record_id");
            if (!(id instanceof String) || !((String)id).matches("[0-9a-f]{32}"))
                throw new IOException("invalid record_id");
        }

        byte[] base = readBytes(f, 4 * n * kind);
        if (crc(base, 0, base.length).getValue() != u32(prefix, 24))
            throw new IOException("baseline CRC");
        if (kind != 0) {
            h.baseline = new double[n];
            for (int j = 0; j < n; j++) {
                double v = kind == 1 ? u32(base, 4 * j) : f64(base, 8 * j);
                if (!finite(v) || v < 0)
                    throw new IOException("bad baseline");
                h.baseline[j] = v;
            }
        }
        h.startRows = f.getFilePointer();
        if (live || h.mask == 3 || h.mask == 7 || h.mask == 15 || h.mask == 31) {
            if (h.minor < 2 || (h.mask != 3 && h.mask != 7 && h.mask != 15 && h.mask != 31) || f.length() < h.startRows + 96)
                throw new IOException("not a supported live ASWF file");
            h.startRows += 96;
            return h;
        }
        long footer = f.length() - 40;
        if (footer < h.startRows)
            throw new IOException("file too short");
        f.seek(footer);
        byte[] tail = readBytes(f, 40);
        h.rowCount = little(tail).getLong(8);
        h.indexStart = little(tail).getLong(16);
        h.indexCrc = u32(tail, 24);
        if (!Arrays.equals(END_MAGIC, Arrays.copyOf(tail, 4)) || u32(tail, 4) != 0
            || u32(tail, 28) != hc.getValue() || u32(tail, 32) != 0
            || crc(tail, 0, 36).getValue() != u32(tail, 36) || h.indexStart < h.startRows
            || h.indexStart > footer || (footer - h.indexStart) % 8 != 0
            || (footer - h.indexStart) / 8 != h.rowCount || h.rowCount > (h.indexStart - h.startRows) / 48)
            throw new IOException("invalid footer or index size");
        return h;
    }

    private static final class Checkpoint { long count, end, lastBlock, generation; boolean closed, staleFallback; }
    private static Checkpoint liveCheckpoint(Access f, long data, long hcrc) throws IOException {
        Checkpoint best = null;
        boolean[] valid = new boolean[2];
        for (int k = 0; k < 2; k++) {
            byte[] b = new byte[48]; f.seek(data - 96 + 48L * k);
            readFully(f, b);
            if (crc(b, 0, 44).getValue() != u32(b, 44)) continue;
            valid[k] = true;
            if (!prefix(b, 4, "CKP7")) throw new IOException("checkpoint magic");
            Checkpoint c = new Checkpoint(); c.generation = little(b).getLong(8); c.count = little(b).getLong(16);
            c.end = little(b).getLong(24); c.lastBlock = little(b).getLong(32);
            if (u32(b, 4) > 1 || u32(b, 40) != hcrc || c.generation < 0 || (c.generation & 1) != k)
                throw new IOException("checkpoint header, state, or generation mismatch");
            c.closed = u32(b, 4) == 1;
            if (best == null || c.generation > best.generation) best = c;
        }
        if (best == null) throw new IOException("no valid live checkpoint");
        best.staleFallback = best.closed && !valid[1-(int)(best.generation & 1)];
        if (f.length() >= (1L << 62) || best.count < 0 || best.end < data || best.end > f.length()
            || best.count > (best.end - data) / 48) throw new IOException("newest live checkpoint exceeds file bounds");
        return best;
    }

    private static long checkLiveBoundary(Access f, long data, Checkpoint cp, Header h, boolean replay) throws IOException {
        if (cp.count == 0) {
            if (cp.lastBlock != 0 || cp.end != data) throw new IOException("invalid empty live checkpoint");
            return data;
        }
        long blockNo = (cp.count - 1) / 256;
        long block = cp.lastBlock;
        byte[] header = checkBlock(f, block, blockNo, data, cp.end);
        long prev = checkBlockLinks(f, header, block, blockNo, data);
        if (replay) return cp.end; // restoreFastState checks every row and both boundaries.
        long at = blockRowStart(f, block, blockNo, cp.end, h, null, null, prev);
        long first = blockNo * 256;
        for (long i = first; i < cp.count; i++) {
            long next = liveCheckedRowEnd(f, at, cp.end, i);
            at = next;
        }
        if (at != cp.end) throw new IOException("checkpoint end does not match last block");
        return at;
    }

    private static byte[] checkBlock(Access f, long at, long number, long start, long end) throws IOException {
        if (at < start || at > end - 32) throw new IOException("block address outside live snapshot");
        byte[] b = new byte[32]; f.seek(at); readFully(f, b);
        if (!prefix(b, 4, "BLK7") || little(b).getLong(4) != number || crc(b, 0, 28).getValue() != u32(b, 28))
            throw new IOException("invalid live block header");
        long prev = little(b).getLong(12), skip = little(b).getLong(20);
        if (number == 0 ? at != start || prev != 0 || skip != 0 : skip < start || skip > prev || prev >= at)
            throw new IOException("invalid live block links");
        return b;
    }

    static byte[] writerImage(java.nio.channels.FileChannel channel, Header h, long number,
                              long address, long previous, WriterState state) throws IOException {
        return encodeImage(new ChannelAccess(channel), h, number, address, previous, state);
    }

    private static byte[] encodeImage(Access f, Header h, long number, long address,
                                      long previous, WriterState state) throws IOException {
        byte[] full = state.encode(h.headerCrc, number, number*256, address, previous);
        if (number == 1 || full.length <= 84) return full;
        byte[] header = checkBlock(f, previous, number-1, h.startRows, address);
        byte[] prior = imageBytes(f, previous, address);
        if (prior[0] == 'S') {
            WriterState.decode(prior, h.headerCrc, number-1, (number-1)*256, previous,
                               little(header).getLong(12));
            return compactSnapshot(full, prior, previous);
        }
        long ref = little(prior).getLong(60);
        return compactSnapshot(full, fullBase(f, h, previous, number-1, ref, address), ref);
    }

    private static byte[] imageBytes(Access f, long at, long end) throws IOException {
        if (at < 0 || at > end-40) throw new IOException("short block state");
        if (f.getFilePointer() != at+32) f.seek(at+32);
        byte[] head = readBytes(f, 8);
        long n = u32(head, 4);
        boolean diff = prefix(head, 4, "DIF7");
        if ((!prefix(head, 4, "STA7") && !diff) || n < (diff ? 84 : 64)
            || n > WriterState.MAX_BYTES || n > end-at-32)
            throw new IOException("invalid block snapshot length");
        byte[] image = new byte[(int)n];
        System.arraycopy(head, 0, image, 0, head.length);
        readFully(f, image, 8, image.length - 8);
        if (crc(image, 0, image.length-4).getValue() != u32(image, image.length-4))
            throw new IOException("block snapshot CRC");
        return image;
    }

    private static byte[] fullBase(Access f, Header h, long at, long number, long ref, long end)
        throws IOException {
        if (ref < h.startRows || ref > at || ref > end-96) throw new IOException("invalid base address");
        f.seek(ref);
        byte[] header = readBytes(f, 32);
        long index = little(header).getLong(4);
        if (index <= 0 || index > number || findLiveBlock(f, at, number, index, h.startRows, end) != ref)
            throw new IOException("unrelated base block");
        byte[] base = imageBytes(f, ref, ref < at ? at : end);
        if (base[0] != 'S') throw new IOException("chained state reference");
        WriterState.decode(base, h.headerCrc, index, index*256, ref, little(header).getLong(12));
        return base;
    }

    // A mask-31 device can store a canonical full STA7 even if a DIF7 would save space.
    private static byte[] expectedImage(Access f, Header h, long number, long at, long previous,
                                        WriterState state, byte first) throws IOException {
        return h.mask == 31 && first == 'S' ? state.encode(h.headerCrc, number, number*256, at, previous)
                                            : encodeImage(f, h, number, at, previous, state);
    }

    private static long blockRowStart(Access f, long at, long number, long end, Header h,
                                      WriterState expected, WriterState[] capture, Long previousOverride) throws IOException {
        if (number == 0 || (h.mask != 15 && h.mask != 31)) return at+32;
        byte[] image = imageBytes(f, at, end);
        long previous = previousOverride == null ? readBlockPrevious(f, at) : previousOverride;
        if (expected != null) {
            if (!Arrays.equals(image, expectedImage(f, h, number, at, previous, expected, image[0])))
                throw new IOException("block snapshot disagrees with prior rows");
            return at+32+image.length;
        }
        byte[] full = image;
        if (image[0] == 'D') {
            long ref = little(image).getLong(60);
            if (ref >= at) throw new IOException("invalid DIF7 reference");
            byte[] base = fullBase(f, h, at, number, ref, end);
            long left = u32(image, 68), right = u32(image, 72);
            long length = image.length-20L+left+right;
            if (left+right <= 20 || left+right > base.length-64 || length > WriterState.MAX_BYTES)
                throw new IOException("invalid snapshot spans");
            int p = (int)left, s = (int)right;
            full = new byte[(int)length];
            System.arraycopy("STA7".getBytes(StandardCharsets.US_ASCII), 0, full, 0, 4);
            put32(full, 4, length);
            System.arraycopy(image, 8, full, 8, 52);
            System.arraycopy(base, 60, full, 60, p);
            System.arraycopy(image, 76, full, 60+p, image.length-84);
            System.arraycopy(base, base.length-4-s, full, full.length-4-s, s);
            System.arraycopy(image, image.length-8, full, full.length-4, 4);
            if (!Arrays.equals(compactSnapshot(full, base, ref), image))
                throw new IOException("noncanonical snapshot difference");
        }
        WriterState decoded = WriterState.decode(full, h.headerCrc, number, number*256, at, previous);
        if (capture != null) capture[0] = decoded;
        return at+32+image.length;
    }

    private static long readBlockPrevious(Access f, long at) throws IOException {
        byte[] header = new byte[32]; f.seek(at); readFully(f, header);
        return little(header).getLong(12);
    }

    private static byte[] compactSnapshot(byte[] full, byte[] base, long reference) {
        int overlap = Math.min(full.length, base.length) - 64, p = 0, s = 0;
        while (p < overlap && full[60+p] == base[60+p]) ++p;
        while (s < overlap-p && full[full.length-5-s] == base[base.length-5-s]) ++s;
        if (p+s <= 20) return full;
        byte[] diff = new byte[full.length + 20 - p - s];
        System.arraycopy("DIF7".getBytes(StandardCharsets.US_ASCII), 0, diff, 0, 4);
        put32(diff, 4, diff.length);
        System.arraycopy(full, 8, diff, 8, 52);
        put64(diff, 60, reference);
        put32(diff, 68, p);
        put32(diff, 72, s);
        System.arraycopy(full, 60+p, diff, 76, diff.length-84);
        System.arraycopy(full, full.length-4, diff, diff.length-8, 4);
        put32(diff, diff.length-4, crc(diff, 0, diff.length-4).getValue());
        return diff;
    }

    private static long checkBlockLinks(Access f, byte[] header, long at, long number,
                                        long start) throws IOException {
        if (number == 0) return 0;
        long prev = little(header).getLong(12);
        // findLiveBlock also validates the first header of the walk (number - 1).
        long expectedSkip = findLiveBlock(f, prev, number-1, number & (number-1), start, at);
        if (little(header).getLong(20) != expectedSkip)
            throw new IOException("invalid live block links");
        return prev;
    }

    static long findWriterBlock(java.nio.channels.FileChannel channel, long address,
        long number, long target, long start, long end) throws IOException {
        return findLiveBlock(new ChannelAccess(channel), address, number, target, start, end);
    }

    private static long findLiveBlock(Access f, long address, long number, long target, long start, long end)
        throws IOException {
        return findLiveBlock(f, address, number, target, start, end, null);
    }

    private static long findLiveBlock(Access f, long address, long number, long target, long start, long end,
                                      byte[] result) throws IOException {
        if (target > number) throw new IOException("live block index out of bounds");
        while (true) {
            byte[] b = checkBlock(f, address, number, start, end);
            if (number == target) {
                if (result != null) System.arraycopy(b, 0, result, 0, b.length);
                return address;
            }
            long skipNo = number & (number - 1);
            boolean jump = skipNo >= target;
            address = little(b).getLong(jump ? 20 : 12);
            number = jump ? skipNo : number - 1;
        }
    }

    private static long liveCheckedRowEnd(Access f, long at, long limit, long index) throws IOException {
        if (at < 0 || at > limit - 8) throw new IOException("short live row header");
        if (f.getFilePointer() != at) f.seek(at);
        byte[] p = readBytes(f, 8);
        long n = u32(p, 4);
        if (!prefix(p, 4, "ROW7") || n < 48 || n > ROW_LIMIT || n > limit - at)
            throw new IOException("invalid live row size or magic");
        return finishCheckedRow(f, at, index, p, (int)n);
    }

    private static long finishCheckedRow(Access f, long at, long index, byte[] head, int n) throws IOException {
        byte[] row = new byte[n];
        System.arraycopy(head, 0, row, 0, head.length);
        readFully(f, row, head.length, n - head.length);
        if (little(row).getLong(8) != index || crc(row, 0, row.length - 4).getValue() != u32(row, row.length - 4))
            throw new IOException("invalid live row index or CRC");
        return at + n;
    }

    /** Returns the next complete row end, or at when the tail ends at a confirmed partial record. */
    private static long liveNextEnd(Access f, long at, long fileSize, long row, Header h, long previousBlock, boolean replay) throws IOException {
        long p = at;
        if ((row & 255) == 0) {
            long b = row / 256;
            long skip = b == 0 ? 0 : findLiveBlock(f, previousBlock, b - 1, b & (b - 1), h.startRows, at);
            byte[] expected = AswfWriter.block(b, previousBlock, skip);
            byte[] actual = new byte[(int)Math.min(32, fileSize - p)];
            f.seek(p);
            readFully(f, actual);
            if (!Arrays.equals(actual, Arrays.copyOf(expected, actual.length)))
                throw new IOException("invalid live tail block");
            if (actual.length < 32) return at;
            if (h.mask == 15 && b > 0) {
                if (fileSize-at < 40) return at;
                f.seek(at+32);
                byte[] image = readBytes(f, 8);
                long length = u32(image, 4);
                boolean diff = prefix(image, 4, "DIF7");
                if ((!diff && !prefix(image, 4, "STA7")) || length < (diff ? 84 : 64)
                    || length > WriterState.MAX_BYTES) throw new IOException("invalid pending state header");
                if (length > fileSize-at-32) return at;
            }
            p = blockRowStart(f, at, b, fileSize, h, null, null, previousBlock);
        }
        byte[] head = readPartialHeader(f, p, fileSize, row);
        if (head.length < 8) return at;
        long size = u32(head, 4);
        long available = fileSize - p;
        if (available < size) return at;
        // The writer's provisional extent cannot escape until verifyRows has
        // checked the CRC, decoded the row and reconciled the checkpoint.
        return replay ? p + size : finishCheckedRow(f, p, row, head, (int)size);
    }

    private static byte[] readPartialHeader(Access f, long p, long fileSize, long row) throws IOException {
        long available = fileSize - p;
        byte[] head = new byte[(int)Math.min(44, available)];
        f.seek(p);
        readFully(f, head);
        if (!prefix(head, Math.min(4, head.length), "ROW7")) throw new IOException("bad live row magic");
        if (available < 8) {
            if (available == 7) {
                int low = u16(head, 4) + ((head[6] & 255) << 16);
                if (low < 48 || low > ROW_LIMIT) throw new IOException("impossible partial row length");
            }
            return head;
        }
        long size = u32(head, 4);
        if (size < 48 || size > ROW_LIMIT || (head.length == 44 && (size < 48 + u16(head, 42)
            || size > 48 + u16(head, 42) + 4*65536)))
            throw new IOException("invalid live row size");
        for (int i = 8; i < Math.min(head.length, 16); i++)
            if (head[i] != (byte)(row >>> (8 * (i - 8)))) throw new IOException("invalid live row index");
        return head;
    }

    private static boolean prefixAt(byte[] b, int at, String magic) {
        for (int i = 0; i < magic.length() && at+i < b.length; ++i)
            if (b[at+i] != magic.charAt(i)) return false;
        return true;
    }

    private static boolean prefix(byte[] b, int n, String magic) {
        for (int i = 0; i < n; ++i) if (b[i] != magic.charAt(i)) return false;
        return true;
    }

    static void loadMetadata(Header h, int n, byte[] json) throws IOException, JSONException {
        try {
            loadMetadataChecked(h, n, json);
        } catch (JSONException | IOException e) {
            throw e;
        } catch (RuntimeException e) {
            throw new IOException("invalid metadata", e);
        }
    }

    private static void checkAppendHeader(Header h) throws IOException, JSONException {
        JSONObject meta = h.metadata;
        if (meta.has("base_us")) {
            String us = meta.getString("base_us");
            if (!us.matches("0|[1-9][0-9]{0,19}") ||
                (us.length() == 20 && us.compareTo("18446744073709551615") > 0))
                throw new IOException("invalid base_us");
        }
        if (meta.has("start")) {
            String start = meta.getString("start");
            long ticks = Long.parseLong(start);
            if (ticks == Long.MIN_VALUE || !start.equals(Long.toString(ticks)))
                throw new IOException("invalid start");
        }
        if (meta.has("fields")) {
            JSONObject fields = meta.getJSONObject("fields");
            java.util.Set<String> names = new java.util.HashSet<>();
            java.util.Iterator<String> keys = fields.keys();
            while (keys.hasNext()) {
                String key = keys.next();
                int id = Integer.parseInt(key);
                Object name = fields.get(key);
                if (id < 16384 || id > 32767 || !key.equals(Integer.toString(id))
                    || !(name instanceof String) || ((String)name).isEmpty() || !names.add((String)name))
                    throw new IOException("invalid private field declaration");
            }
        }
        String kind = meta.getString("kind");
        boolean recovered = meta.has("recovered");
        if (recovered != meta.has("recovery_reason") ||
            (recovered && (!Boolean.TRUE.equals(meta.opt("recovered")) || !"export".equals(kind)
                || !(meta.opt("recovery_reason") instanceof String) || meta.getString("recovery_reason").isEmpty())))
            throw new IOException("invalid recovery metadata");
        boolean v6 = "aswf6".equals(meta.getString("source"));
        if (v6 && "segment".equals(kind) && h.baseKind == 0)
            throw new IOException("ASWF6 segment needs a baseline");
        boolean required = v6 && !recovered && !"stitched".equals(kind);
        if (meta.has("aswt_hex") != required)
            throw new IOException("invalid ASWT placement");
        JSONObject original = meta.optJSONObject("original");
        if (!required && !(v6 && recovered && original != null && original.has("recovered_aswt_hex")))
            return;
        Object trailer = required ? meta.get("aswt_hex") : original.get("recovered_aswt_hex");
        if (!(trailer instanceof String) || !((String)trailer).matches("[0-9a-f]{128}"))
            throw new IOException("invalid ASWT hex");
        String hex = (String)trailer;
        byte[] raw = new byte[64];
        for (int i = 0; i < raw.length; ++i)
            raw[i] = (byte)Integer.parseInt(hex.substring(2*i, 2*i+2), 16);
        if (u32(raw, 0) != 0x54575341L || u32(raw, 4) != 0x00400001L ||
            crc(raw, 0, 60).getValue() != u32(raw, 60))
            throw new IOException("invalid ASWT");
    }

    private static void loadMetadataChecked(Header h, int n, byte[] json) throws IOException, JSONException {
        h.metadata = parseObject(json);
        h.metadataJson = decodeUtf8(json);
        if (!Arrays.asList("export", "stitched", "segment").contains(h.metadata.optString("kind"))
            || !Arrays.asList("native", "aswf6", "atom3", "rc-ios", "rc-android")
                .contains(h.metadata.optString("source")))
            throw new IOException("invalid kind/source");
        if (h.mask == 31) {
            for (String key : Arrays.asList("title", "model", "serial", "base_us", "start"))
                if (h.metadata.has(key) && !(h.metadata.opt(key) instanceof String))
                    throw new IOException("expected a string for " + key);
            if (h.metadata.has("original") && !(h.metadata.opt("original") instanceof JSONObject))
                throw new IOException("invalid original metadata");
            checkAppendHeader(h);
        }
        h.grids.put(0, n);
        h.calibrations.put(0, calibration(h.metadata));
        if (h.minor != 0 && h.metadata.has("grids")) {
            if ((h.mask & 1) == 0)
                throw new IOException("grids require capability bit");
            JSONObject grids = h.metadata.getJSONObject("grids");
            java.util.Iterator<String> keys = grids.keys();
            while (keys.hasNext()) {
                String key = keys.next();
                int id = Integer.parseInt(key);
                JSONObject desc = grids.getJSONObject(key);
                Object count = desc.get("channels");
                if (id < 1 || id > 254 || !key.equals(Integer.toString(id)) || !(count instanceof Integer)
                    || (int) count < 1 || (int) count > 65536)
                    throw new IOException("invalid grid");
                h.grids.put(id, (int) count);
                h.calibrations.put(id, calibration(desc));
            }
        }
    }

    private static double[] calibration(JSONObject desc) throws IOException, JSONException {
        if (!desc.has("calibration"))
            return new double[0];
        JSONArray a = desc.getJSONArray("calibration");
        if (a.length() < 1 || a.length() > 33)
            throw new IOException("calibration length");
        double[] values = new double[a.length()];
        for (int i = 0; i < values.length; ++i) {
            Object value = a.get(i);
            if (!(value instanceof Number))
                throw new IOException("non-numeric calibration");
            values[i] = ((Number) value).doubleValue();
            if (!finite(values[i]))
                throw new IOException("non-finite calibration");
        }
        return values;
    }

    private static final int[] FIELD_SIZES = {0, 16, 4, 4, 8, 8, 20, 8};

    static void parseTlvs(byte[] bytes, Row row, Header h) throws IOException, JSONException {
        parseTlvs(bytes, 0, bytes.length, row, h);
    }

    private static void parseTlvs(byte[] bytes, int p, int end, Row row, Header h) throws IOException, JSONException {
        int previous = 0;
        boolean inline = false;
        while (p < end) {
            if (end - p < 4)
                throw new IOException("short TLV header");
            int tag = u16(bytes, p), id = tag & 0x7fff, length = u16(bytes, p + 2);
            p += 4;
            if (id == 0 || id <= previous || length > end - p)
                throw new IOException("invalid TLV order/length");
            previous = id;
            boolean special = h.minor > 0 && (id == 9 || id == 10);
            if (special ? h.mask == 0 || tag == id : tag != id)
                throw new IOException("invalid required TLV " + id);
            if (id <= 7 && length != FIELD_SIZES[id])
                throw new IOException("standard TLV length");
            if (tag == 0x8009) {
                if (tag != 0x8009 || row.grid != 255 || length < 5)
                    throw new IOException("invalid inline grid TLV");
                int n = (int) u32(bytes, p), k = bytes[p + 4] & 255;
                if (n < 1 || n > 65536 || k > 33 || length != 5 + 8 * k)
                    throw new IOException("invalid inline grid value");
                row.channels = n;
                row.calibration = new double[k];
                for (int j = 0; j < k; j++) {
                    row.calibration[j] = f64(bytes, p + 5 + 8 * j);
                    if (!finite(row.calibration[j]))
                        throw new IOException("invalid inline calibration");
                }
                inline = true;
            } else if (id >= 16384
                && (h.metadata.optJSONObject("fields") == null
                    || !h.metadata.optJSONObject("fields").has(Integer.toString(id)))) {
                throw new IOException("private TLV lacks fields declaration");
            }
            row.tlvs.put(tag, Arrays.copyOfRange(bytes, p, p + length));
            p += length;
        }
        if ((row.grid == 255) != inline)
            throw new IOException("grid 255 requires exactly one inline grid TLV");
        if (row.channels < 1 || row.channels > 65536)
            throw new IOException("invalid row channels");
        byte[] sat = row.tlvs.get(4), wide = row.tlvs.get(0x800a);
        if (sat != null && u16(sat, 2) > row.channels)
            throw new IOException("sat_ch");
        if (wide != null
            && (sat != null || wide.length != 10 || row.channels != 65536 || u32(wide, 2) != 65536
                || "aswf6".equals(h.metadata.optString("source"))))
            throw new IOException("wide sat_ch");
        checkTlvValues(row.tlvs, "aswf6".equals(h.metadata.optString("source")));
        if (MAJOR == 8) checkMeasurements(row.tlvs, row.durationUs);
        StringBuilder text = new StringBuilder();
        byte[] temp = row.tlvs.get(3);
        if (temp != null)
            text.append(" C=").append(Float.intBitsToFloat((int) u32(temp, 0)));
        JSONObject fields = h.metadata.optJSONObject("fields");
        if (h.minor != 0 && row.tlvs.containsKey(8)) {
            row.telemetry = parseObject(row.tlvs.get(8));
            if (fields != null) {
                java.util.Iterator<String> ids = fields.keys();
                while (ids.hasNext())
                    if (row.telemetry.has(fields.getString(ids.next())))
                        throw new IOException("sensor already declared in fields");
            }
            java.util.Iterator<String> names = row.telemetry.keys();
            while (names.hasNext()) {
                String name = names.next();
                JSONObject reading = row.telemetry.getJSONObject(name);
                if (name.isEmpty() || !(reading.opt("value") instanceof Number)
                    || !finite(reading.getDouble("value")) || !(reading.opt("unit") instanceof String)
                    || reading.getString("unit").isEmpty())
                    throw new IOException("invalid sensor");
            }
            text.append(" ").append(row.telemetry);
        }
        if (fields != null)
            for (Map.Entry<Integer, byte[]> entry : row.tlvs.entrySet()) {
                if ("org.example.humidity.v1".equals(fields.optString(entry.getKey().toString()))) {
                    byte[] rh = entry.getValue();
                    if (rh.length != 2 || u16(rh, 0) > 10000)
                        throw new IOException("invalid humidity");
                    text.append(" RH=").append(u16(rh, 0) / 100.0).append("%");
                }
            }
        row.sensors = text.toString();
    }

    static void checkUnits(Map<String, String> units, Row row) throws IOException, JSONException {
        if (row.telemetry == null)
            return;
        java.util.Iterator<String> names = row.telemetry.keys();
        while (names.hasNext()) {
            String name = names.next();
            String unit = row.telemetry.getJSONObject(name).getString("unit");
            String old = units.put(name, unit);
            if ((old != null && !unit.equals(old))
                || ("org.example.pressure.v1".equals(name) && !"Pa".equals(unit)))
                throw new IOException("sensor unit mismatch");
        }
    }

    private static boolean sameRow(Row a, Row b, Header h) {
        if ("segment".equals(h.metadata.optString("kind")) || a.grid != b.grid
            || a.durationUs != b.durationUs
            || (!"aswf6".equals(h.metadata.optString("source")) && a.timestamp100ns != b.timestamp100ns)
            || !Arrays.equals(a.counts, b.counts) || !a.tlvs.keySet().equals(b.tlvs.keySet()))
            return false;
        for (int tag : a.tlvs.keySet()) {
            byte[] x = a.tlvs.get(tag), y = b.tlvs.get(tag);
            if (x.length != y.length)
                return false;
            for (int j = (tag == 4 || tag == 0x800a ? 2 : 0); j < x.length; ++j)
                if (x[j] != y[j])
                    return false;
        }
        return true;
    }

    // Keep original JSON tokens (including unbounded numbers) on repack.
    // Replace only the value of the decoded, top-level record_id key.
    static String assignRecordId(String s) throws IOException {
        int[] span = {-1, -1};
        checkStrictJson(s, span);
        String id = "\"" + java.util.UUID.randomUUID().toString().replace("-", "") + "\"";
        if (span[0] >= 0) return s.substring(0, span[0]) + id + s.substring(span[1]);
        int start = jsonWs(s, 0) + 1;
        String comma = s.charAt(jsonWs(s, start)) == '}' ? "" : ",";
        return s.substring(0, start) + "\"record_id\":" + id + comma + s.substring(start);
    }

    static void checkStrictJson(String s) throws java.io.IOException {
        checkStrictJson(s, null);
    }

    private static void checkStrictJson(String s, int[] recordSpan) throws java.io.IOException {
        java.util.ArrayList<java.util.HashSet<java.lang.String>> frames = new java.util.ArrayList<>();
        int i = jsonWs(s, 0);
        if (i >= s.length() || s.charAt(i) != '{') throw new java.io.IOException("invalid JSON: root must be object");
        frames.add(new java.util.HashSet<java.lang.String>());
        i = jsonWs(s, i + 1);
        if (i >= s.length()) throw new java.io.IOException("invalid JSON: unterminated");
        int phase;
        if (s.charAt(i) == '}') { frames.remove(frames.size() - 1); i++; phase = 2; }
        else { phase = 1; }
        while (true) {
            if (phase == 0) {
                i = jsonWs(s, i);
                if (i >= s.length()) throw new java.io.IOException("invalid JSON: unexpected end");
                char c = s.charAt(i);
                if (c == '{') {
                    if (frames.size() == 16) throw new java.io.IOException("invalid JSON: depth");
                    frames.add(new java.util.HashSet<java.lang.String>());
                    i = jsonWs(s, i + 1);
                    if (i >= s.length()) throw new java.io.IOException("invalid JSON: unterminated");
                    if (s.charAt(i) == '}') { frames.remove(frames.size() - 1); i++; phase = 2; }
                    else { phase = 1; }
                } else if (c == '[') {
                    if (frames.size() == 16) throw new java.io.IOException("invalid JSON: depth");
                    frames.add(null);
                    i = jsonWs(s, i + 1);
                    if (i >= s.length()) throw new java.io.IOException("invalid JSON: unterminated");
                    if (s.charAt(i) == ']') { frames.remove(frames.size() - 1); i++; phase = 2; }
                    else { phase = 0; }
                } else if (c == '"') {
                    i = jsonString(s, i, null);
                    phase = 2;
                } else {
                    i = jsonScalar(s, i);
                    phase = 2;
                }
            } else if (phase == 1) {
                i = jsonWs(s, i);
                if (i >= s.length()) throw new java.io.IOException("invalid JSON: unexpected end");
                if (s.charAt(i) != '"') throw new java.io.IOException("invalid JSON: expected key");
                java.lang.StringBuilder k = new java.lang.StringBuilder();
                i = jsonString(s, i, k);
                if (!frames.get(frames.size() - 1).add(k.toString())) throw new java.io.IOException("invalid JSON: duplicate key");
                i = jsonWs(s, i);
                if (i >= s.length() || s.charAt(i) != ':') throw new java.io.IOException("invalid JSON: expected colon");
                i = jsonWs(s, i + 1);
                if (recordSpan != null && frames.size() == 1 && "record_id".equals(k.toString()))
                    recordSpan[0] = i;
                phase = 0;
            } else {
                if (recordSpan != null && frames.size() == 1 && recordSpan[0] >= 0 && recordSpan[1] < 0)
                    recordSpan[1] = i;
                i = jsonWs(s, i);
                if (frames.isEmpty()) {
                    if (i != s.length()) throw new java.io.IOException("invalid JSON: trailing content");
                    return;
                }
                java.util.HashSet<java.lang.String> top = frames.get(frames.size() - 1);
                if (i >= s.length()) throw new java.io.IOException("invalid JSON: unexpected end");
                char c = s.charAt(i);
                if (top == null) {
                    if (c == ',') { i = jsonWs(s, i + 1); phase = 0; }
                    else if (c == ']') { frames.remove(frames.size() - 1); i++; }
                    else { throw new java.io.IOException("invalid JSON: expected , or ]"); }
                } else {
                    if (c == ',') { i = jsonWs(s, i + 1); phase = 1; }
                    else if (c == '}') { frames.remove(frames.size() - 1); i++; }
                    else { throw new java.io.IOException("invalid JSON: expected , or }"); }
                }
            }
        }
    }

    private static int jsonWs(java.lang.String s, int i) {
        while (i < s.length() && (s.charAt(i) == ' ' || s.charAt(i) == '\t' || s.charAt(i) == '\n' || s.charAt(i) == '\r')) i++;
        return i;
    }

    private static int jsonString(java.lang.String s, int i, java.lang.StringBuilder key) throws java.io.IOException {
        if (i >= s.length() || s.charAt(i) != '"') throw new java.io.IOException("invalid JSON: expected string");
        i++;
        while (true) {
            if (i >= s.length()) throw new java.io.IOException("invalid JSON: unterminated string");
            char c = s.charAt(i);
            if (c == '"') return i + 1;
            if (c < 0x20) throw new java.io.IOException("invalid JSON: control char in string");
            if (c == '\\') {
                i++;
                if (i >= s.length()) throw new java.io.IOException("invalid JSON: unterminated escape");
                char esc = s.charAt(i);
                if (esc == '"') { if (key != null) key.append('"'); i++; }
                else if (esc == '\\') { if (key != null) key.append('\\'); i++; }
                else if (esc == '/') { if (key != null) key.append('/'); i++; }
                else if (esc == 'b') { if (key != null) key.append('\b'); i++; }
                else if (esc == 'f') { if (key != null) key.append('\f'); i++; }
                else if (esc == 'n') { if (key != null) key.append('\n'); i++; }
                else if (esc == 'r') { if (key != null) key.append('\r'); i++; }
                else if (esc == 't') { if (key != null) key.append('\t'); i++; }
                else if (esc == 'u') {
                    i++;
                    if (i + 4 > s.length()) throw new java.io.IOException("invalid JSON: bad \\u escape");
                    int code = 0;
                    for (int j = 0; j < 4; j++) {
                        char h = s.charAt(i + j);
                        int d;
                        if (h >= '0' && h <= '9') d = h - '0';
                        else if (h >= 'a' && h <= 'f') d = h - 'a' + 10;
                        else if (h >= 'A' && h <= 'F') d = h - 'A' + 10;
                        else throw new java.io.IOException("invalid JSON: bad hex digit");
                        code = (code << 4) | d;
                    }
                    char decoded = (char) code;
                    i += 4;
                    if (decoded >= 0xD800 && decoded <= 0xDBFF) {
                        if (i + 6 > s.length()) throw new java.io.IOException("invalid JSON: bad surrogate pair");
                        if (s.charAt(i) != '\\' || s.charAt(i + 1) != 'u') throw new java.io.IOException("invalid JSON: bad surrogate pair");
                        int code2 = 0;
                        for (int j = 0; j < 4; j++) {
                            char h = s.charAt(i + 2 + j);
                            int d;
                            if (h >= '0' && h <= '9') d = h - '0';
                            else if (h >= 'a' && h <= 'f') d = h - 'a' + 10;
                            else if (h >= 'A' && h <= 'F') d = h - 'A' + 10;
                            else throw new java.io.IOException("invalid JSON: bad hex digit");
                            code2 = (code2 << 4) | d;
                        }
                        char decoded2 = (char) code2;
                        if (decoded2 < 0xDC00 || decoded2 > 0xDFFF) throw new java.io.IOException("invalid JSON: bad surrogate pair");
                        if (key != null) { key.append(decoded); key.append(decoded2); }
                        i += 6;
                    } else if (decoded >= 0xDC00 && decoded <= 0xDFFF) {
                        throw new java.io.IOException("invalid JSON: lone low surrogate");
                    } else {
                        if (key != null) key.append(decoded);
                    }
                }
                else throw new java.io.IOException("invalid JSON: bad escape");
            } else {
                if (java.lang.Character.isHighSurrogate(c)) {
                    i++;
                    if (i >= s.length()) throw new java.io.IOException("invalid JSON: unterminated string");
                    char c2 = s.charAt(i);
                    if (!java.lang.Character.isLowSurrogate(c2)) throw new java.io.IOException("invalid JSON: bad surrogate pair");
                    if (key != null) { key.append(c); key.append(c2); }
                    i++;
                } else if (java.lang.Character.isLowSurrogate(c)) {
                    throw new java.io.IOException("invalid JSON: lone low surrogate");
                } else {
                    if (key != null) key.append(c);
                    i++;
                }
            }
        }
    }

    private static int jsonScalar(java.lang.String s, int i) throws java.io.IOException {
        if (i >= s.length()) throw new java.io.IOException("invalid JSON: unexpected end");
        char c = s.charAt(i);
        if (c == 't') {
            if (!s.startsWith("true", i)) throw new java.io.IOException("invalid JSON: bad literal");
            return i + 4;
        } else if (c == 'f') {
            if (!s.startsWith("false", i)) throw new java.io.IOException("invalid JSON: bad literal");
            return i + 5;
        } else if (c == 'n') {
            if (!s.startsWith("null", i)) throw new java.io.IOException("invalid JSON: bad literal");
            return i + 4;
        } else if (c == '-' || (c >= '0' && c <= '9')) {
            int j = i;
            if (s.charAt(j) == '-') j++;
            if (j >= s.length()) throw new java.io.IOException("invalid JSON: bad number");
            if (s.charAt(j) == '0') { j++; }
            else if (s.charAt(j) >= '1' && s.charAt(j) <= '9') { j++; while (j < s.length() && s.charAt(j) >= '0' && s.charAt(j) <= '9') j++; }
            else { throw new java.io.IOException("invalid JSON: bad number"); }
            if (j < s.length() && s.charAt(j) == '.') {
                j++;
                if (j >= s.length() || s.charAt(j) < '0' || s.charAt(j) > '9') throw new java.io.IOException("invalid JSON: bad number");
                while (j < s.length() && s.charAt(j) >= '0' && s.charAt(j) <= '9') j++;
            }
            if (j < s.length() && (s.charAt(j) == 'e' || s.charAt(j) == 'E')) {
                j++;
                if (j < s.length() && (s.charAt(j) == '+' || s.charAt(j) == '-')) j++;
                if (j >= s.length() || s.charAt(j) < '0' || s.charAt(j) > '9') throw new java.io.IOException("invalid JSON: bad number");
                while (j < s.length() && s.charAt(j) >= '0' && s.charAt(j) <= '9') j++;
            }
            return j;
        } else {
            throw new java.io.IOException("invalid JSON: unexpected token");
        }
    }
    private static JSONObject parseObject(byte[] data) throws IOException, JSONException {
        String s = decodeUtf8(data);
        checkStrictJson(s);
        try {
            return objectView(s);
        } catch (JSONException ex) {
            // Android's JSONObject rejects overflowing doubles even in opaque
            // fields. Only adapt its convenience view, never the source JSON.
            // NULL is neither a Number nor a String, so it cannot make an
            // invalid calibration, grid count, unit or sensor reading valid.
            StringBuilder view = new StringBuilder();
            int copied = 0;
            for (int i = 0; i < s.length();) {
                char c = s.charAt(i);
                if (c == '"') i = jsonString(s, i, null);
                else if (c == '-' || (c >= '0' && c <= '9')) {
                    int start = i;
                    i = jsonScalar(s, i);
                    if (!finite(Double.parseDouble(s.substring(start, i)))) {
                        view.append(s, copied, start).append("null");
                        copied = i;
                    }
                } else i++;
            }
            if (copied == 0) throw ex;
            return objectView(view.append(s, copied, s.length()).toString());
        }
    }

    private static JSONObject objectView(String s) throws IOException, JSONException {
        JSONTokener t = new JSONTokener(s);
        Object o = t.nextValue();
        if (!(o instanceof JSONObject) || ((JSONObject) o).length() == 0 || t.nextClean() != 0)
            throw new IOException("expected a non-empty JSON object");
        // Some Android releases accept Infinity inside arrays but return null
        // when converting the containing object back to JSON in metadata().
        if (s.indexOf('[') >= 0 && o.toString() == null)
            throw new JSONException("unrepresentable JSON array");
        return (JSONObject) o;
    }

    private static void readRaw(byte[] data, int p, long[] out, int start, int m, int width) {
        if (width == 1)
            for (int j = 0; j < m; ++j) out[start + j] = data[p++] & 255L;
        else if (width == 2)
            for (int j = 0; j < m; ++j, p += 2) out[start + j] = u16(data, p);
        else
            for (int j = 0; j < m; ++j, p += 4) out[start + j] = u32(data, p);
    }

    static long[] decode(int code, byte[] p, int pos, int end, int n) throws IOException {
        if (n < 1 || end - pos > 4L * n)
            throw new IOException("bad spectrum dimensions");
        long[] out = new long[n];
        if (code == 0) {
            if (end != pos)
                throw new IOException("code 0 must be empty");
            return out;
        }
        if (code == 1 || code == 2 || code == 4) {
            if (end - pos != (long) n * code)
                throw new IOException("raw spectrum length mismatch");
            readRaw(p, pos, out, 0, n, code);
            return out;
        }
        if (code != 64)
            throw new IOException("unknown spectrum code " + code);
        for (int base = 0; base < n; base += 64) {
            int m = Math.min(64, n - base);
            if (pos >= end)
                throw new IOException("missing G64 group");
            int descriptor = p[pos++] & 255;
            if (descriptor == 0)
                continue;
            if (descriptor == 1 || descriptor == 2 || descriptor == 4 || descriptor == 8 || descriptor == 16
                || descriptor == 32) {
                int len = (m * descriptor + 7) / 8;
                if (len > end - pos)
                    throw new IOException("short G64 bits");
                if (descriptor >= 8) {
                    readRaw(p, pos, out, base, m, descriptor / 8);
                } else {
                    int mask = (1 << descriptor) - 1;
                    for (int j = 0; j < m; j++) {
                        int bit = j * descriptor;
                        out[base + j] = (p[pos + (bit >>> 3)] >>> (bit & 7)) & mask;
                    }
                }
                int used = m * descriptor;
                if ((used & 7) != 0 && ((p[pos + len - 1] & 255) >>> (used & 7)) != 0)
                    throw new IOException("nonzero G64 padding");
                pos += len;
            } else if (descriptor >= 129 && descriptor <= 128 + m) {
                int k = descriptor - 128, last = -1;
                for (int q = 0; q < k; q++) {
                    if (pos >= end)
                        throw new IOException("short G64 sparse group");
                    int e = p[pos++] & 255, j = e & 63, v = 1 + (e >>> 6);
                    if (j <= last || j >= m)
                        throw new IOException("invalid G64 sparse index");
                    last = j;
                    if (v == 4) {
                        if (end - pos < 4)
                            throw new IOException("short G64 u32");
                        v = (int) u32(p, pos);
                        pos += 4;
                        if (Integer.toUnsignedLong(v) < 4)
                            throw new IOException("invalid sparse value");
                    }
                    out[base + j] = v < 0 ? Integer.toUnsignedLong(v) : v;
                }
            } else
                throw new IOException("invalid G64 descriptor");
        }
        if (pos != end)
            throw new IOException("trailing G64 bytes");
        return out;
    }

    // One writer owns the plan and the complete row. Only the winning payload is built.
    static final class RowEncoder {
        int code;
        byte[] buffer = new byte[0], descriptors = new byte[0];
        long[] positions = new long[0];

        int encode(long[] a, int offset, int trailingBytes) throws IOException {
            int groups = (a.length + 63) / 64;
            if (descriptors.length < groups) {
                descriptors = new byte[groups];
                positions = new long[groups];
            }
            int packed = groups;
            long all = 0;
            for (int g = 0; g < groups; ++g) {
                int start = g * 64, end = Math.min(start + 64, a.length);
                long bits = 0, indexes = 0;
                int hits = 0, large = 0;
                for (int i = start; i < end; i += 4) {
                    if (i <= end - 4 && (a[i] | a[i+1] | a[i+2] | a[i+3]) == 0) continue;
                    int stop = Math.min(end, i + 4);
                    for (int j = i; j < stop; ++j) {
                        long value = a[j];
                        if (value == 0) continue;
                        bits |= value;
                        indexes = (indexes << 8) | (j - start);
                        hits++;
                        if (value >= 4) large++;
                    }
                }
                if (bits == 0) {
                    descriptors[g] = 0;
                    continue;
                }
                all |= bits;
                positions[g] = indexes;
                int width = bits < 2 ? 1 : bits < 4 ? 2 : bits < 16 ? 4 :
                            bits < 256 ? 8 : bits < 65536 ? 16 : 32;
                int bitBytes = ((end - start) * width + 7) / 8;
                int sparse = hits + 4 * large;
                descriptors[g] = (byte) (sparse < bitBytes ? 128 + hits : width);
                packed += Math.min(sparse, bitBytes);
            }
            if ((all >>> 32) != 0) throw new IOException("count outside u32");
            int raw = all == 0 ? 0 : all < 256 ? 1 : all < 65536 ? 2 : 4;
            int rawBytes = raw * a.length;
            int end = offset + Math.min(rawBytes, packed);
            int size = end + trailingBytes;
            if (buffer.length < size)
                buffer = new byte[Math.max(size, Math.min(ROW_LIMIT, buffer.length * 2))];
            code = packed < rawBytes ? 64 : raw;
            if (packed < rawBytes) writeGroups(a, groups, offset);
            else if (raw != 0) writeRaw(a, 0, a.length, raw, offset);
            return end;
        }

        private void writeRaw(long[] a, int start, int end, int width, int p) {
            if (width == 1)
                for (int i = start; i < end; i++) buffer[p++] = (byte) a[i];
            else if (width == 2)
                for (int i = start; i < end; i++, p += 2) put16(buffer, p, (int) a[i]);
            else
                for (int i = start; i < end; i++, p += 4) put32(buffer, p, a[i]);
        }

        private void writeGroups(long[] a, int groups, int p) {
            for (int g = 0; g < groups; ++g) {
                int start = g * 64, end = Math.min(start + 64, a.length);
                int d = descriptors[g] & 255;
                buffer[p++] = (byte) d;
                if (d == 0) continue;
                if (d >= 129) {
                    int hits = d - 128;
                    // Up to eight offsets fit in the saved index. Otherwise walk the group.
                    int limit = hits <= 8 ? hits : end - start;
                    for (int j = 0; j < limit; ++j) {
                        int k = hits <= 8 ? (int) (positions[g] >>> (8 * (hits - 1 - j))) & 63 : j;
                        long v = a[start + k];
                        if (v == 0) continue;
                        buffer[p++] = (byte) (k | (int) Math.min(v - 1, 3) << 6);
                        if (v >= 4) {
                            put32(buffer, p, v);
                            p += 4;
                        }
                    }
                } else if (d >= 8) {
                    writeRaw(a, start, end, d / 8, p);
                    p += (end - start) * (d / 8);
                } else {
                    // Start each byte at zero, including the final partial byte.
                    for (int i = start; i < end;) {
                        int value = 0;
                        for (int shift = 0; shift < 8 && i < end; shift += d)
                            value |= (int) a[i++] << shift;
                        buffer[p++] = (byte) value;
                    }
                }
            }
        }
    }

    private static String decodeUtf8(byte[] bytes) throws IOException {
        try {
            return StandardCharsets.UTF_8.newDecoder()
                .onMalformedInput(CodingErrorAction.REPORT)
                .onUnmappableCharacter(CodingErrorAction.REPORT)
                .decode(ByteBuffer.wrap(bytes))
                .toString();
        } catch (CharacterCodingException e) {
            throw new IOException("invalid UTF-8", e);
        }
    }

    private static byte[] ascii(String s) {
        return s.getBytes(StandardCharsets.US_ASCII);
    }
    private static void checkMeasurements(java.util.Map<Integer, byte[]> tlvs, long duration) throws IOException {
        for (int id = 11; id <= 20; id++) {
            byte[] b = tlvs.get(id);
            if (b == null) continue;
            if (b.length != (id == 14 ? 8 : id == 20 ? 1 : 4))
                throw new IOException("invalid v8 field length");
            if (id != 14 && id != 20) {
                float v = little(b).getFloat(0);
                if (!Float.isFinite(v) || (id != 16 && v < 0) || (id == 18 && v == 0))
                    throw new IOException("invalid v8 value");
            }
        }
        if (tlvs.containsKey(11) && (!tlvs.containsKey(2) || little(tlvs.get(2)).getFloat(0) <= 0)
            || tlvs.containsKey(12) && duration == 0
            || tlvs.containsKey(13) && (!tlvs.containsKey(12) || little(tlvs.get(12)).getFloat(0) <= 0)
            || (tlvs.containsKey(14) || tlvs.containsKey(15) || tlvs.containsKey(20)) && !tlvs.containsKey(1)
            || tlvs.containsKey(14) && little(tlvs.get(14)).getLong(0) == Long.MIN_VALUE
            || tlvs.containsKey(19) && !tlvs.containsKey(17))
            throw new IOException("invalid v8 field relationship");
    }

    private static void checkTlvValues(java.util.Map<Integer, byte[]> tlvs, boolean aswf6) throws java.io.IOException {
        byte[] gps = tlvs.get(1);
        if (gps != null) {
            double lat = f64(gps, 0), lon = f64(gps, 8);
            if (!(Math.abs(lat) <= 90) || !(Math.abs(lon) <= 180)) throw new java.io.IOException("invalid GPS");
        }
        byte[] dose = tlvs.get(2);
        if (dose != null) {
            if (!finiteFloat(dose) || little(dose).getFloat(0) < 0) throw new java.io.IOException("invalid dose rate");
        }
        byte[] temp = tlvs.get(3);
        if (temp != null) {
            if (!finiteFloat(temp)) throw new java.io.IOException("invalid temperature");
        }
        byte[] ticks = tlvs.get(5);
        if (ticks != null) {
            if (little(ticks).getLong(0) == Long.MIN_VALUE) throw new java.io.IOException("invalid start ticks");
        }
        if (aswf6) {
            if (!tlvs.containsKey(4) || !tlvs.containsKey(6) || tlvs.containsKey(1) || tlvs.containsKey(2) || tlvs.containsKey(3))
                throw new java.io.IOException("invalid ASWF6 fields");
        } else if (tlvs.containsKey(6)) {
            throw new java.io.IOException("invalid ASWF6 fields");
        }
    }
    private static boolean finiteFloat(byte[] four) {
        float v = Float.intBitsToFloat((int) u32(four, 0));
        return !Float.isNaN(v) && !Float.isInfinite(v);
    }

    private static boolean finite(double x) {
        return !Double.isNaN(x) && !Double.isInfinite(x);
    }
    private static byte[] readBytes(Access f, int n) throws IOException {
        if (n < 0)
            throw new IOException("negative length");
        byte[] b = new byte[n];
        readFully(f, b);
        return b;
    }
    private static void readFully(Access f, byte[] b) throws IOException {
        readFully(f, b, 0, b.length);
    }
    private static CRC32 crc(Access f, long at, long length) throws IOException {
        if (at < 0 || length < 0 || at > f.length() - length)
            throw new IOException("CRC range out of bounds");
        CRC32 c = new CRC32();
        byte[] b = new byte[8192];
        f.seek(at);
        long left = length;
        while (left > 0) {
            int n = (int) Math.min(b.length, left);
            readFully(f, b, n);
            c.update(b, 0, n);
            left -= n;
        }
        return c;
    }
    private static void readFully(Access f, byte[] b, int n) throws IOException {
        readFully(f, b, 0, n);
    }
    private static void readFully(Access f, byte[] b, int offset, int n) throws IOException {
        int p = 0;
        while (p < n) {
            int r = f.read(b, offset + p, n - p);
            if (r < 0)
                throw new EOFException("unexpected EOF");
            if (r == 0)
                continue;
            p += r;
        }
    }
    private static CRC32 crc(byte[] b, int at, int n) {
        CRC32 c = new CRC32();
        c.update(b, at, n);
        return c;
    }
    private static int u16(byte[] b, int p) {
        return (b[p] & 255) | ((b[p + 1] & 255) << 8);
    }
    private static long u32(byte[] b, int p) {
        return (b[p] & 255L) | ((b[p + 1] & 255L) << 8) | ((b[p + 2] & 255L) << 16)
            | ((b[p + 3] & 255L) << 24);
    }
    private static long u32At(Access f, long at) throws IOException {
        byte[] b = new byte[4]; f.seek(at); readFully(f, b); return u32(b, 0);
    }
    private static double f64(byte[] b, int p) {
        long bits = 0;
        for (int i = 7; i >= 0; i--) bits = (bits << 8) | (b[p + i] & 255L);
        return Double.longBitsToDouble(bits);
    }
    private static void put16(byte[] b, int p, int v) {
        b[p] = (byte) v;
        b[p + 1] = (byte) (v >>> 8);
    }
    private static void put32(byte[] b, int p, long v) {
        b[p] = (byte) v;
        b[p + 1] = (byte) (v >>> 8);
        b[p + 2] = (byte) (v >>> 16);
        b[p + 3] = (byte) (v >>> 24);
    }
    private static void put64(byte[] b, int p, long v) {
        put32(b, p, v);
        put32(b, p + 4, v >>> 32);
    }
}
