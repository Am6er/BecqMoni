package aswf;

import java.io.File;
import java.io.IOException;
import java.nio.ByteBuffer;
import java.nio.ByteOrder;
import java.nio.charset.StandardCharsets;
import java.nio.channels.FileChannel;
import java.nio.file.StandardOpenOption;
import java.util.ArrayList;
import java.util.Comparator;
import java.util.HashSet;
import java.util.List;
import java.util.Map;
import java.util.Set;
import java.util.zip.CRC32;
import org.json.JSONException;
import org.json.JSONObject;

/** Writes ASWF 7 files directly at the destination and never replaces an existing file. */
public final class AswfWriter {
    private AswfWriter() {}
    private static final byte[] EMPTY_TLVS = new byte[0];

    /** Reopens a closed live file without changing its bytes. */
    public static WriterSession resume(String path) throws IOException {
        if (path == null) throw new NullPointerException("path");
        return new WriterSession(new File(path).getAbsoluteFile(), false);
    }

    /** Explicitly validates and reopens an interrupted live file for recovery. */
    public static WriterSession recover(String path) throws IOException {
        if (path == null) throw new NullPointerException("path");
        return new WriterSession(new File(path).getAbsoluteFile(), true);
    }

    /** Create a native export with no baseline or declared calibration. */
    public static void write(String path, int channels, Iterable<Spectrum> rows) throws IOException {
        writeRawHeader(path, "{\"kind\":\"export\",\"source\":\"native\"}", channels, 1, 1, 0, null, rows);
    }

    /** Writes the extended profile with an optional unsigned-u32 initial spectrum. */
    public static void write(String path, JSONObject metadata, int channels, int mask, long[] baseline,
        Iterable<Spectrum> rows) throws IOException {
        double[] values = null;
        if (baseline != null) {
            values = new double[baseline.length];
            for (int i = 0; i < baseline.length; i++) {
                if (baseline[i] < 0 || baseline[i] > 0xffffffffL)
                    throw new IllegalArgumentException("baseline u32");
                values[i] = baseline[i];
            }
        }
        writeRawHeader(path, metadata.toString(), channels, 1, mask, baseline == null ? 0 : 1, values, rows);
    }

    /** Writes with an optional non-negative finite f64 initial spectrum. */
    public static void writeWithDoubleBaseline(String path, JSONObject metadata, int channels, int mask,
        double[] baseline, Iterable<Spectrum> rows) throws IOException {
        writeRawHeader(
            path, metadata.toString(), channels, 1, mask, baseline == null ? 0 : 2, baseline, rows);
    }

    /** Preserve raw JSON tokens and profile when copying a compatible source. */
    public static void writeRawHeader(String path, String metadata, int channels, int minor, int mask,
        int baseKind, double[] baseline, Iterable<Spectrum> rows) throws IOException {
        if (rows == null) throw new NullPointerException("rows");
        try (WriterSession writer = openRawHeader(path, metadata, channels, minor, mask, baseKind, baseline)) {
            for (Spectrum row : rows) writer.write(row);
            writer.complete();
        }
    }

    /** Opens the single destination file for incremental row writes. */
    public static WriterSession open(String path, int channels) throws IOException {
        return openRawHeader(path, "{\"kind\":\"export\",\"source\":\"native\"}", channels, 1, 1, 0, null);
    }

    /** Creates a live ASWF v7 fast-resume file (minor 4, mask 15). */
    public static WriterSession createLive(String path, int channels) throws IOException {
        return openRawHeader(path, "{\"kind\":\"export\",\"source\":\"native\"}", channels, 4, 15, 0, null);
    }

    /** Creates a live append-only ASWF v7 file (minor 4, mask 31). */
    public static WriterSession createAppendOnly(String path, int channels) throws IOException {
        return openRawHeader(path, "{\"kind\":\"segment\",\"source\":\"native\"}", channels, 4, 31, 0, null);
    }

    /** Creates an append-only live file with metadata and an optional unsigned-u32 baseline. */
    public static WriterSession createAppendOnly(String path, JSONObject metadata, int channels, long[] baseline)
        throws IOException {
        if (metadata == null) throw new NullPointerException("metadata");
        double[] values = null;
        if (baseline != null) {
            values = new double[baseline.length];
            for (int i = 0; i < baseline.length; i++) {
                if (baseline[i] < 0 || baseline[i] > 0xffffffffL) throw new IllegalArgumentException("baseline u32");
                values[i] = baseline[i];
            }
        }
        return openRawHeader(path, metadata.toString(), channels, 4, 31, values == null ? 0 : 1, values);
    }

    /** Creates a live file with metadata and an optional unsigned-u32 baseline. */
    public static WriterSession createLive(String path, JSONObject metadata, int channels, long[] baseline)
        throws IOException {
        if (metadata == null) throw new NullPointerException("metadata");
        double[] values = null;
        if (baseline != null) {
            values = new double[baseline.length];
            for (int i = 0; i < baseline.length; i++) {
                if (baseline[i] < 0 || baseline[i] > 0xffffffffL) throw new IllegalArgumentException("baseline u32");
                values[i] = baseline[i];
            }
        }
        return openRawHeader(path, metadata.toString(), channels, 4, 15,
            values == null ? 0 : 1, values);
    }

    /** Opens the destination file using the supplied ASWF 7 header. */
    public static WriterSession openRawHeader(String path, String metadata, int channels, int minor, int mask,
        int baseKind, double[] baseline) throws IOException {
        if (path == null || metadata == null)
            throw new NullPointerException();
        if (channels < 1 || channels > 65536 || mask != 0 && mask != 1
            && !(minor >= 2 && mask == 3) && !(minor >= 3 && (mask == 7 || minor >= 4 && (mask == 15 || mask == 31))))
            throw new IllegalArgumentException("invalid channel count or mask");
        if (mask == 0 && (channels < 2 || channels > 8192))
            throw new IllegalArgumentException("basic profile N0");
        if (minor < 0 || minor > 65535 || (minor == 0 && mask != 0) || baseKind < 0 || baseKind > 2
            || (baseline == null) != (baseKind == 0))
            throw new IllegalArgumentException("profile or baseline type");
        if (mask == 31) metadata = Codec.assignRecordId(metadata);
        // The convenience getBytes overload silently replaces unpaired surrogates.
        ByteBuffer encoded = StandardCharsets.UTF_8.newEncoder().encode(java.nio.CharBuffer.wrap(metadata));
        byte[] json = new byte[encoded.remaining()];
        encoded.get(json);
        if (json.length < 2 || json.length > 1048576)
            throw new IllegalArgumentException("JSON size");
        Codec.Header header = new Codec.Header();
        header.minor = minor;
        header.mask = mask;
        header.baseKind = baseKind;
        try {
            Codec.loadMetadata(header, channels, json);
        } catch (JSONException e) {
            throw new IOException("invalid metadata", e);
        }
        if (baseline != null && baseline.length != channels)
            throw new IllegalArgumentException("baseline length");
        byte[] base = new byte[baseline == null ? 0 : channels * 4 * baseKind];
        if (baseline != null)
            for (int i = 0; i < channels; i++) {
                if (Double.isNaN(baseline[i]) || Double.isInfinite(baseline[i]) || baseline[i] < 0)
                    throw new IllegalArgumentException("baseline values must be finite and non-negative");
                if (baseKind == 1) {
                    if (baseline[i] > 0xffffffffL || baseline[i] != Math.rint(baseline[i]))
                        throw new IllegalArgumentException("baseline u32");
                    put32(base, i * 4, (long) baseline[i]);
                } else {
                    ByteBuffer.wrap(base).order(ByteOrder.LITTLE_ENDIAN).putDouble(i * 8, baseline[i]);
                }
            }
        File target = new File(path).getAbsoluteFile();
        File parent = target.getParentFile();
        if (parent == null || !parent.isDirectory())
            throw new IOException("parent directory does not exist");
        return new WriterSession(target, json, base, header);
    }

    /** Incremental writer for one destination .aswf file. */
    public static final class WriterSession implements AutoCloseable {
        private final FileChannel out;
        private final LiveFiles liveFiles;
        private final Codec.Header header;
        private final long headerCrc;
        private final List<Long> offsets = new ArrayList<>();
        private final Set<Long> identities = new HashSet<>();
        private int unitBytes;
        private long liveRows;
        private long lastSession, lastSequence;
        private Map<String, String> units = new java.util.HashMap<>();
        private WriterState state = new WriterState();
        private long dataEnd;
        private boolean finished, closed, faulted;
        private boolean resumeNoChange, dirty, refreshBeforeAppend;
        private final boolean live;
        private final boolean appendOnly;
        private long generation;
        private long lastBlock;
        private long incompleteTailBytes;
        private long confirmedRows;
        private boolean ambiguousTail;
        private boolean needsCheckpoint;
        private boolean previousClose;
        private final Codec.RowEncoder rowEncoder = new Codec.RowEncoder();

        private WriterSession(File path, byte[] json, byte[] base, Codec.Header header) throws IOException {
            this.header = header;
            this.live = header.minor >= 2 && (header.mask == 3 || header.mask == 7 || header.mask == 15 || header.mask == 31);
            this.appendOnly = header.mask == 31;
            try {
                liveFiles = live ? LiveFiles.open(path, true) : null;
                out = live ? liveFiles.channel : FileChannel.open(path.toPath(),
                    StandardOpenOption.CREATE_NEW, StandardOpenOption.WRITE, StandardOpenOption.READ);
            } catch (java.nio.file.FileAlreadyExistsException e) {
                throw new IOException("target already exists", e);
            }
            byte[] prefix = new byte[32];
            System.arraycopy("ASW7".getBytes(StandardCharsets.US_ASCII), 0, prefix, 0, 4);
            put16(prefix, 4, Codec.MAJOR);
            put16(prefix, 6, header.minor);
            put32(prefix, 8, json.length);
            int channels = header.grids.get(0);
            put16(prefix, 12, channels == 65536 ? 0 : channels);
            prefix[14] = (byte) header.baseKind;
            put32(prefix, 16, header.mask);
            put32(prefix, 24, crc(base));
            CRC32 headerChecksum = new CRC32();
            headerChecksum.update(prefix, 0, 28);
            headerChecksum.update(json);
            headerCrc = headerChecksum.getValue();
            header.headerCrc = headerCrc;
            put32(prefix, 28, headerCrc);
            try {
                writeFully(out, ByteBuffer.wrap(prefix));
                writeFully(out, ByteBuffer.wrap(json));
                writeFully(out, ByteBuffer.wrap(base));
                dataEnd = out.position();
                if (live) {
                    slotsStart = dataEnd;
                    long firstData = dataEnd + 96;
                    header.startRows = firstData;
                    byte[] slots = new byte[96];
                    byte[] slot = checkpoint(0, 0, firstData, 0, headerCrc, false);
                    System.arraycopy(slot, 0, slots, 0, 48);
                    writeFully(out, ByteBuffer.wrap(slots));
                    dataEnd = out.position();
                    out.force(true);
                }
            } catch (IOException | RuntimeException | Error e) {
                try { close(); } catch (IOException close) { e.addSuppressed(close); }
                throw e;
            }
        }

        private WriterSession(File path, boolean recovery) throws IOException {
            liveFiles = LiveFiles.open(path, false);
            FileChannel channel = liveFiles.channel;
            try {
                try (AswfReader reader = AswfReader.openLive(channel, recovery)) {
                    if (!recovery && !reader.isComplete()) throw new IOException("resume requires a closed live file");
                    if (recovery) reader.validateRecoveryTail();
                    Codec.Header h = reader.codecHeader();
                    if (h.minor < 2 || (h.mask != 3 && h.mask != 7 && h.mask != 15 && h.mask != 31)) throw new IOException("not a live ASWF file");
                    this.out = channel;
                    this.header = h;
                    this.headerCrc = h.headerCrc;
                    this.live = true;
                    this.appendOnly = h.mask == 31;
                    this.dataEnd = reader.liveEnd();
                    this.liveRows = reader.rowCount();
                    this.lastBlock = reader.liveLastBlock();
                    this.generation = reader.liveGeneration();
                    this.slotsStart = h.startRows - 96;
                    this.incompleteTailBytes = reader.incompleteTailBytes();
                    this.confirmedRows = reader.confirmedRowCount();
                    this.ambiguousTail = reader.ambiguousTail();
                    this.needsCheckpoint = reader.needsCheckpoint();
                    this.previousClose = reader.previousClose();
                    this.finished = false;
                    this.resumeNoChange = reader.isComplete();
                    if (appendOnly && reader.previousClose() && reader.rowCount() == 0)
                        throw new IOException("cannot continue an empty closed recording");
                    refreshBeforeAppend = h.mask == 15 && recovery && reader.hasUnconfirmedRows();
                    if (h.mask == 7 && reader.isComplete() && !recovery) {
                        WriterState restored = reader.liveState();
                        if (restored == null) throw new IOException("closed STA7 state is missing");
                        reader.validateFastResumeTail();
                        state = restored;
                        units.putAll(restored.units);
                        lastSession = restored.lastSession; lastSequence = restored.lastSequence;
                    } else if (h.mask == 15 || h.mask == 31) {
                        WriterState restored = reader.recoveredState();
                        if (restored == null) throw new IOException("inline block state is unavailable");
                        state = restored;
                        units.putAll(restored.units);
                        lastSession = restored.lastSession; lastSequence = restored.lastSequence;
                    } else {
                        reader.readAll(row -> {
                            lastSession = row.session; lastSequence = row.sequence;
                            state.add(row.session, row.sequence);
                            byte[] sensorBytes = row.fields.get(8);
                            if (sensorBytes != null) {
                                try {
                                    JSONObject sensors = new JSONObject(new String(sensorBytes, StandardCharsets.UTF_8));
                                    java.util.Iterator<String> names = sensors.keys();
                                    while (names.hasNext()) {
                                        String name = names.next();
                                        units.put(name, sensors.getJSONObject(name).getString("unit"));
                                    }
                                } catch (org.json.JSONException ex) { throw new IOException("invalid sensor fields", ex); }
                            }
                        });
                        state.units.putAll(units);
                    }
                }
                if (header.mask == 7 || header.mask == 15 || header.mask == 31) unitBytes = WriterState.unitBytes(units);
                if (channel.position() != dataEnd) channel.position(dataEnd);
            } catch (IOException | RuntimeException | Error failure) {
                try { liveFiles.close(); } catch (IOException close) { failure.addSuppressed(close); }
                throw failure;
            }
        }

        /** Appends counts using the next automatic identity, without copying the input array. */
        public void write(long[] counts, long durationUs) throws IOException {
            if (counts == null) throw new IllegalArgumentException("counts");
            long session = live && liveRows != 0 ? lastSession : 1;
            long sequence = live && liveRows != 0
                ? (lastSequence + 1) & 0xffffffffL : rowCount() & 0xffffffffL;
            write(Spectrum.writerSimple(counts, durationUs, session, sequence));
        }

        /** Validates and appends one row. Validation failures leave the session usable. */
        public void write(Spectrum row) throws IOException {
            if (closed || finished) throw new IllegalStateException("writer is closed");
            if (faulted) throw new IOException("writer cannot continue after rollback failed");
            if (row == null || row.counts == null) throw new IllegalArgumentException("row/counts");
            if (row.grid < 0 || row.grid > 255 || header.mask == 0 && row.grid != 0)
                throw new IllegalArgumentException("grid requires extended profile");
            if (row.session < 0 || row.session > 0xffffffffL || row.sequence < 0
                || row.sequence > 0xffffffffL)
                throw new IllegalArgumentException("session and sequence are u32");
            boolean segment = "segment".equals(header.metadata.optString("kind"));
            if (live && segment && liveRows != 0) {
                if (row.session != lastSession || row.sequence != ((lastSequence + 1) & 0xffffffffL))
                    throw new IllegalArgumentException("segment identity must be contiguous");
                for (int tag : new int[] {4, 0x800a}) {
                    byte[] flags = row.fields.get(tag);
                    if (flags != null && flags.length >= 2 && (((flags[0] & 255) | ((flags[1] & 255) << 8)) & 0x00b0) != 0)
                        throw new IllegalArgumentException("segment flags are allowed only on the first row");
                }
            }
            long identity = (row.session << 32) | row.sequence;
            if (live ? state.contains(row.session, row.sequence) : identities.contains(identity))
                throw new IllegalArgumentException("duplicate session/sequence");
            if (Codec.MAJOR == 8) {
                byte[] source = row.fields.get(20);
                if (source != null && source.length == 1 && (source[0] & 255) > 2 &&
                    (source[0] & 255) != row.originalProvider)
                    throw new IllegalArgumentException("reserved coordinate source");
            }
            byte[] tlv = encodeFields(row.fields);
            Codec.Row checked = new Codec.Row();
            checked.grid = row.grid;
            checked.durationUs = row.durationUs;
            if (row.grid != 255) {
                Integer n = header.grids.get(row.grid);
                if (n == null) throw new IllegalArgumentException("undeclared grid");
                checked.channels = n;
                checked.calibration = header.calibrations.get(row.grid);
            }
            Map<String, String> nextUnits = row.fields.containsKey(8) || row.fields.containsKey(0x8008)
                ? new java.util.HashMap<>(units) : units;
            try {
                Codec.parseTlvs(tlv, checked, header);
                Codec.checkUnits(nextUnits, checked);
            } catch (JSONException ex) {
                throw new IOException("invalid telemetry", ex);
            }
            if (live && nextUnits.size() > 65536) throw new IOException("live sensor-name limit exceeded");
            int nextUnitBytes = unitBytes;
            if (live) {
                int intervals = state.intervalsAfter(row.session, row.sequence);
                if (intervals > 65536) throw new IOException("live sequence-interval limit exceeded");
                if (header.mask == 7 || header.mask == 15 || header.mask == 31) {
                    if (!units.equals(nextUnits)) nextUnitBytes = WriterState.unitBytes(nextUnits);
                    if (64 + intervals * 12 + nextUnitBytes > WriterState.MAX_BYTES)
                        throw new IOException("STA7 size limit");
                }
            }
            if (checked.channels != row.counts.length)
                throw new IllegalArgumentException("row channel count");
            if (row.calibration != null && !same(row.calibration, checked.calibration))
                throw new IllegalArgumentException("row calibration disagrees with grid");
            int payloadEnd = rowEncoder.encode(row.counts, 44, tlv.length + 4);
            int size = payloadEnd + tlv.length + 4;
            byte[] data = rowEncoder.buffer;
            put32(data, 0, 0x37574f52); // ROW7
            put32(data, 4, size);
            put64(data, 8, live ? liveRows : offsets.size());
            put64(data, 16, row.endTicks);
            put64(data, 24, row.durationUs);
            put32(data, 32, row.session);
            put32(data, 36, row.sequence);
            data[40] = (byte) rowEncoder.code;
            data[41] = (byte) row.grid;
            put16(data, 42, tlv.length);
            System.arraycopy(tlv, 0, data, payloadEnd, tlv.length);
            put32(data, size - 4, crc(data, 0, size - 4));
            long blockStart = dataEnd + (appendOnly && needsCheckpoint ? 48 : 0);
            byte[] image = live && (header.mask == 15 || appendOnly) && liveRows != 0 && liveRows % 256 == 0
                ? Codec.writerImage(out, header, liveRows/256, blockStart, lastBlock, state) : null;
            if (live && (blockStart + size + (liveRows % 256 == 0 ? 32 : 0)
                    + (image == null ? 0 : image.length) >= (1L << 62)
                    || generation == Long.MAX_VALUE))
                throw new IOException("recording limit reached");
            long rowStart = blockStart;
            boolean resumePublished = false;
            if (live && appendOnly && resumeNoChange) {
                resumePublished = true;
                resumeNoChange = false;
            } else if (live && (header.mask == 7 || header.mask == 15) && resumeNoChange) {
                resumePublished = true;
                publish(false);
                resumeNoChange = false;
            }
            try {
                if (live && (incompleteTailBytes != 0 || (!appendOnly && resumePublished))) {
                    out.truncate(dataEnd);
                    incompleteTailBytes = 0;
                }
                if (appendOnly && needsCheckpoint) {
                    publish(false);
                    needsCheckpoint = false;
                }
                if (refreshBeforeAppend) {
                    publish(false);
                    refreshBeforeAppend = false;
                }
                if (live && liveRows % 256 == 0) {
                    long blockNo = liveRows / 256;
                    byte[] block = block(blockNo, blockNo == 0 ? 0 : lastBlock,
                        blockNo == 0 ? 0 : findBlockAddress(blockNo & (blockNo - 1)));
                    if (out.position() != dataEnd) out.position(dataEnd);
                    writeFully(out, ByteBuffer.wrap(block));
                    if (image != null) writeFully(out, ByteBuffer.wrap(image));
                    lastBlock = dataEnd;
                    rowStart = out.position();
                }
                if (out.position() != rowStart) out.position(rowStart);
                writeFully(out, ByteBuffer.wrap(data, 0, size));
                if (appendOnly) out.force(true);
            } catch (IOException | RuntimeException | Error failure) {
                if (!appendOnly && !resumePublished) try {
                    long rollback = live ? dataEnd : rowStart;
                    out.truncate(rollback);
                    out.position(rollback);
                } catch (IOException rollback) {
                    faulted = true;
                    failure.addSuppressed(rollback);
                }
                if (live) faulted = true;
                throw failure;
            }
            dataEnd = rowStart + size;
            if (appendOnly) previousClose = false;
            if (live) dirty = true;
            try {
                if (live) {
                    state.add(row.session, row.sequence);
                    if (!state.units.equals(nextUnits)) {
                        state.units.clear();
                        state.units.putAll(nextUnits);
                    }
                    unitBytes = nextUnitBytes;
                    liveRows++;
                    lastSession = row.session;
                    lastSequence = row.sequence;
                } else {
                    offsets.add(rowStart);
                    identities.add(identity);
                }
                units = nextUnits;
            } catch (IOException | RuntimeException | Error failure) {
                // Bytes may already be durable while in-memory index allocation failed.
                // Keep the file intact and require explicit recovery before any next row.
                faulted = true;
                throw failure;
            }
            if (live && liveRows % 256 == 0) {
                if (appendOnly) needsCheckpoint = true;
                publish(false);
                needsCheckpoint = false;
            }
        }

        /** Number of rows accepted by this writer session. */
        public long rowCount() { return live ? liveRows : offsets.size(); }
        /** Bytes excluded from the visible prefix and pending explicit recovery. */
        public long incompleteTailBytes() { return incompleteTailBytes; }
        /** Number of rows covered by the last successfully synchronized live checkpoint. */
        public long confirmedRowCount() { return confirmedRows; }
        /** Whether recovery found a tail whose boundary cannot be proved. */
        public boolean ambiguousTail() { return ambiguousTail; }
        public long nextPhysicalIndex() { return rowCount(); }
        public long lastSession() { return liveRows == 0 ? -1 : lastSession; }
        public long lastSequence() { return liveRows == 0 ? -1 : lastSequence; }

        /** Publishes a closed checkpoint or the final export index and END7. */
        public void complete() throws IOException {
            if (closed) throw new IllegalStateException("writer is closed");
            if (faulted) throw new IOException("writer cannot complete after rollback failed");
            if (finished) return;
            if (live) {
                if (appendOnly && previousClose && !dirty) {
                    try {
                        if (incompleteTailBytes != 0) {
                            out.truncate(dataEnd);
                            out.force(true);
                            incompleteTailBytes = 0;
                        }
                        finished = true;
                        return;
                    } catch (IOException | RuntimeException | Error failure) {
                        faulted = true;
                        throw failure;
                    }
                }
                if (resumeNoChange && !dirty) { finished = true; return; }
                try {
                    byte[] trailer = header.mask == 7 || header.mask == 15 || header.mask == 31
                        ? state.encode(headerCrc, generation + 1, liveRows, dataEnd, lastBlock) : null;
                    if (incompleteTailBytes != 0) {
                        out.truncate(dataEnd);
                        incompleteTailBytes = 0;
                    }
                    if (trailer != null) {
                        if (appendOnly && needsCheckpoint) {
                            publish(false);
                            trailer = state.encode(headerCrc, generation + 1, liveRows, dataEnd, lastBlock);
                            needsCheckpoint = false;
                        }
                        out.position(dataEnd);
                        writeFully(out, ByteBuffer.wrap(trailer));
                        if (appendOnly) {
                            out.force(true);
                            byte[] close = checkpoint(generation + 1, liveRows, dataEnd, lastBlock, headerCrc, true);
                            writeFully(out, ByteBuffer.wrap(close));
                            out.force(true);
                            dataEnd += trailer.length + close.length;
                            generation++;
                            confirmedRows = liveRows;
                            finished = true;
                            return;
                        }
                    }
                    publish(true);
                } catch (IOException | RuntimeException | Error failure) {
                    faulted = true;
                    throw failure;
                }
                finished = true;
                return;
            }
            try {
                out.position(dataEnd);
                long index = dataEnd;
                CRC32 indexCrc = new CRC32();
                byte[] page = new byte[8192];
                int used = 0;
                for (long off : offsets) {
                    put64(page, used, off);
                    indexCrc.update(page, used, 8);
                    used += 8;
                    if (used == page.length) {
                        writeFully(out, ByteBuffer.wrap(page));
                        used = 0;
                    }
                }
                if (used != 0) writeFully(out, ByteBuffer.wrap(page, 0, used));
                byte[] footer = new byte[40];
                System.arraycopy("END7".getBytes(StandardCharsets.US_ASCII), 0, footer, 0, 4);
                put64(footer, 8, offsets.size());
                put64(footer, 16, index);
                put32(footer, 24, indexCrc.getValue());
                put32(footer, 28, headerCrc);
                put32(footer, 36, crc(footer, 0, 36));
                writeFully(out, ByteBuffer.wrap(footer));
                out.force(true);
                finished = true;
            } catch (IOException | RuntimeException | Error failure) {
                try {
                    out.truncate(dataEnd);
                    out.position(dataEnd);
                } catch (IOException rollback) {
                    faulted = true;
                    failure.addSuppressed(rollback);
                }
                throw failure;
            }
        }

        /** Closes the channel. Call complete explicitly to finalize the file. */
        @Override public void close() throws IOException {
            if (closed) return;
            closed = true;
            if (liveFiles != null) liveFiles.close();
            else out.close();
        }

        private long findBlockAddress(long wanted) throws IOException {
            return Codec.findWriterBlock(out, lastBlock, liveRows / 256 - 1, wanted,
                slotsStart + 96, dataEnd);
        }

        private void publish(boolean closedState) throws IOException {
            try {
                out.force(true);
                generation = Math.incrementExact(generation);
                byte[] slot = checkpoint(generation, liveRows, dataEnd, lastBlock, headerCrc, closedState);
                if (appendOnly) {
                    out.position(dataEnd);
                    writeFully(out, ByteBuffer.wrap(slot));
                    dataEnd += slot.length;
                } else {
                    long slotOffset = (generation & 1) == 0 ? baseSlotsOffset() : baseSlotsOffset() + 48;
                    writeAt(out, slotOffset, slot);
                }
                out.force(true);
                confirmedRows = liveRows;
            } catch (IOException | RuntimeException | Error failure) {
                faulted = true;
                throw failure;
            }
        }

        private long baseSlotsOffset() { return slotsStart; }
        private long slotsStart;

        private static void writeFully(FileChannel channel, ByteBuffer bytes) throws IOException {
            while (bytes.hasRemaining()) {
                int written = channel.write(bytes);
                if (written <= 0) throw new IOException("file write made no progress");
            }
        }
    }

    private static byte[] encodeFields(Map<Integer, byte[]> fields) throws IOException {
        if (fields == null)
            throw new IllegalArgumentException("fields cannot be null");
        if (fields.isEmpty()) return EMPTY_TLVS;
        List<Integer> tags = new ArrayList<>(fields.keySet());
        tags.sort(Comparator.comparingInt(x -> x & 0x7fff));
        int prior = 0, total = 0;
        for (int tag : tags) {
            int id = tag & 0x7fff;
            byte[] v = fields.get(tag);
            if (tag < 0 || tag > 65535 || id <= prior || v == null || v.length > 65535 - total - 4)
                throw new IOException("duplicate or invalid TLV");
            prior = id;
            total += 4 + v.length;
        }
        if (total > 65535)
            throw new IOException("TLV area too large");
        byte[] out = new byte[total];
        int p = 0;
        for (int tag : tags) {
            byte[] v = fields.get(tag);
            put16(out, p, tag);
            put16(out, p + 2, v.length);
            System.arraycopy(v, 0, out, p + 4, v.length);
            p += 4 + v.length;
        }
        return out;
    }

    private static boolean same(double[] a, double[] b) {
        if (a == null || b == null)
            return a == b;
        if (a.length != b.length)
            return false;
        for (int i = 0; i < a.length; i++) {
            double x = a[i] == 0 ? 0 : a[i], y = b[i] == 0 ? 0 : b[i];
            if (Double.doubleToLongBits(x) != Double.doubleToLongBits(y))
                return false;
        }
        return true;
    }
    private static int u16(byte[] b, int p) {
        return (b[p] & 255) | ((b[p + 1] & 255) << 8);
    }
    private static void put16(byte[] b, int p, long x) {
        b[p] = (byte) x;
        b[p + 1] = (byte) (x >>> 8);
    }
    private static void put32(byte[] b, int p, long x) {
        b[p] = (byte) x;
        b[p + 1] = (byte) (x >>> 8);
        b[p + 2] = (byte) (x >>> 16);
        b[p + 3] = (byte) (x >>> 24);
    }
    private static void put64(byte[] b, int p, long x) {
        put32(b, p, x);
        put32(b, p + 4, x >>> 32);
    }
    static byte[] checkpoint(long generation, long count, long end, long lastBlock,
        long hcrc, boolean closed) {
        byte[] b = new byte[48];
        System.arraycopy("CKP7".getBytes(StandardCharsets.US_ASCII), 0, b, 0, 4);
        put32(b, 4, closed ? 1 : 0); put64(b, 8, generation); put64(b, 16, count);
        put64(b, 24, end); put64(b, 32, lastBlock); put32(b, 40, hcrc); put32(b, 44, crc(b, 0, 44));
        return b;
    }
    static byte[] block(long number, long previous, long skip) {
        byte[] b = new byte[32];
        System.arraycopy("BLK7".getBytes(StandardCharsets.US_ASCII), 0, b, 0, 4);
        put64(b, 4, number); put64(b, 12, previous); put64(b, 20, skip); put32(b, 28, crc(b, 0, 28));
        return b;
    }
    private static void writeAt(FileChannel f, long at, byte[] bytes) throws IOException {
        ByteBuffer b = ByteBuffer.wrap(bytes);
        while (b.hasRemaining()) { int n = f.write(b, at + b.position()); if (n <= 0) throw new IOException("file write made no progress"); }
    }
    private static long crc(byte[] b) {
        return crc(b, 0, b.length);
    }
    private static long crc(byte[] b, int p, int n) {
        CRC32 c = new CRC32();
        c.update(b, p, n);
        return c.getValue();
    }
}
