import java.io.EOFException;
import java.io.File;
import java.io.IOException;
import java.io.RandomAccessFile;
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

/** Small ASWF 7 writer and reader example. Compile with org.json (or Android API 26+). */
public final class AswfDemo {
    private static final byte[] MAGIC = ascii("ASW7");
    private static final byte[] ROW_MAGIC = ascii("ROW7");
    private static final byte[] END_MAGIC = ascii("END7");
    private static final byte[] METADATA = ascii(
        "{\"kind\":\"export\",\"source\":\"native\",\"title\":\"ASWF 7 "
        + "demo\",\"calibration\":[0,3],\"grids\":{\"1\":{\"channels\":65,\"calibration\":[0.25,45]},\"2\":{"
        + "\"channels\":1024,\"calibration\":[1,2.9]}},\"fields\":{\"16384\":\"org.example.humidity.v1\"}}");
    private static final int HEADER_SIZE = 32;
    private static final int BASE_CHANNELS = 1024;
    private static final int ROW_LIMIT = 327727;

    private AswfDemo() {}

    public static void main(String[] args) {
        try {
            if (args.length == 0)
                throw new IllegalArgumentException(
                    "usage: write PATH | write8 PATH | read PATH | slice PATH START STOP | row PATH I");
            if (("write".equals(args[0]) || "write8".equals(args[0])) && args.length == 2) {
                writeDemo(args[1], "write8".equals(args[0]));
            }
            else if (args.length >= 2) {
                try (Reader r = new Reader(args[1])) {
                    Printer printer = new Printer();
                    if ("read".equals(args[0]) && args.length == 2)
                        r.readAll(printer::add);
                    else if ("slice".equals(args[0]) && args.length == 4)
                        r.slice(parseIndex(args[2]), parseIndex(args[3]), printer::add);
                    else if ("row".equals(args[0]) && args.length == 3)
                        printer.add(r.readRow(parseIndex(args[2])));
                    else
                        throw new IllegalArgumentException("bad command or argument count");
                    printer.finish();
                }
            } else
                throw new IllegalArgumentException("missing path");
        } catch (Exception e) {
            System.err.println("ASWF: " + e.getMessage());
            System.exit(1);
        }
    }

    private static long parseIndex(String s) {
        if (s.length() == 0)
            throw new IllegalArgumentException("empty index");
        for (int i = 0; i < s.length(); i++)
            if (s.charAt(i) < '0' || s.charAt(i) > '9')
                throw new IllegalArgumentException("index must be an ASCII non-negative integer");
        try {
            return Long.parseLong(s);
        } catch (NumberFormatException e) {
            throw new IllegalArgumentException("index is too large");
        }
    }

    /** Decoded row API: unsigned counters are represented as long values in 0..4294967295. */
    public static final class Row {
        public long index, timestamp100ns, durationUs, session, sequence;
        public int code, grid, channels;
        public long[] counts;
        public double[] calibration;
        public final Map<Integer, byte[]> tlvs = new LinkedHashMap<Integer, byte[]>();
        public String sensors;
    }

    /** Use one Reader per thread. Full reads and slices visit one row at a time. */
    public interface Visitor {
        void accept(Row row) throws IOException;
    }

    public static final class Reader implements AutoCloseable {
        private final RandomAccessFile file;
        private final Header h;
        private final byte[] scratch = new byte[4096];
        private final CRC32 rowCrc = new CRC32();
        public final long rowCount;
        public final double[] baseline; // null if absent, u32 is exactly representable

        public Reader(String path) throws IOException, JSONException {
            file = new RandomAccessFile(path, "r");
            try {
                h = readHeader(file);
                rowCount = h.rowCount;
                baseline = h.baseline;
                if (offset(0) != h.startRows)
                    throw new IOException("bad first offset");
            } catch (Exception ex) {
                try {
                    file.close();
                } catch (IOException close) {
                    ex.addSuppressed(close);
                }
                throw ex;
            }
        }

        public void readAll(Visitor sink) throws IOException, JSONException {
            if (crc(file, h.indexStart, 8 * rowCount).getValue() != h.indexCrc)
                throw new IOException("index CRC mismatch");
            slice(0, rowCount, sink);
        }

        public void slice(long first, long stop, Visitor sink) throws IOException, JSONException {
            if (first < 0 || first > stop || stop > rowCount)
                throw new IllegalArgumentException("bad range");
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
            return readAt(i, offset(i), offset(i + 1));
        }

        private long offset(long i) throws IOException {
            if (i == rowCount)
                return h.indexStart;
            file.seek(h.indexStart + i * 8);
            return Long.reverseBytes(file.readLong());
        }

        private Row readAt(long i, long start, long end) throws IOException, JSONException {
            if (start < h.startRows || end <= start || end > h.indexStart || end - start < 48
                || end - start > (h.mask == 1 ? ROW_LIMIT : 98351))
                throw new IOException("bad row offsets");
            int size = (int) (end - start);
            if (file.getFilePointer() != start) file.seek(start);
            byte[] data = size <= scratch.length ? scratch : new byte[size];
            readFully(file, data, size);
            int last = size - 4;
            rowCrc.reset();
            rowCrc.update(data, 0, last);
            if (rowCrc.getValue() != u32(data, last))
                throw new IOException("row CRC mismatch at " + i);
            ByteBuffer b = little(data);
            if (b.getInt(0) != (h.v8 ? 0x38574f52 : 0x37574f52) || b.getInt(4) != size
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
            file.close();
        }
    }

    private static ByteBuffer little(byte[] b) {
        return ByteBuffer.wrap(b).order(java.nio.ByteOrder.LITTLE_ENDIAN);
    }

    private static final class Header {
        long startRows, indexStart, rowCount, indexCrc;
        int mask, minor;
        boolean v8;
        JSONObject metadata;
        double[] baseline;
        Map<Integer, Integer> grids = new LinkedHashMap<>();
        Map<Integer, double[]> calibrations = new LinkedHashMap<>();
    }

    private static Header readHeader(RandomAccessFile f) throws IOException, JSONException {
        Header h = new Header();
        byte[] prefix = readBytes(f, 32);
        h.v8 = prefix[3] == '8';
        h.minor = u16(prefix, 6);
        h.mask = (int) u32(prefix, 16);
        int n = u16(prefix, 12), kind = prefix[14] & 255;
        int size = (int) u32(prefix, 8);
        if (!(h.v8 ? Arrays.equals(ascii("ASW8"), Arrays.copyOf(prefix, 4)) : Arrays.equals(MAGIC, Arrays.copyOf(prefix, 4))) || u16(prefix, 4) != (h.v8 ? 8 : 7) || prefix[15] != 0
            || u32(prefix, 20) != 0 || (h.mask & ~1) != 0 || size < 2 || size > 1048576 || kind > 2
            || (h.mask == 0 ? n < 2 || n > 8192 : h.minor == 0))
            throw new IOException("invalid header or unsupported capability");
        if (n == 0)
            n = 65536;
        byte[] json = readBytes(f, size);
        CRC32 hc = crc(prefix, 0, 28);
        hc.update(json);
        if (hc.getValue() != u32(prefix, 28))
            throw new IOException("header CRC mismatch");
        h.metadata = parseObject(json);
        h.grids.put(0, n);
        h.calibrations.put(0, calibration(h.metadata));
        if (h.minor != 0 && h.metadata.has("grids")) {
            if (h.mask == 0)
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
        long footer = f.length() - 40;
        if (footer < h.startRows)
            throw new IOException("file too short");
        f.seek(footer);
        byte[] tail = readBytes(f, 40);
        h.rowCount = little(tail).getLong(8);
        h.indexStart = little(tail).getLong(16);
        h.indexCrc = u32(tail, 24);
        if (!Arrays.equals(h.v8 ? ascii("END8") : END_MAGIC, Arrays.copyOf(tail, 4)) || u32(tail, 4) != 0
            || u32(tail, 28) != hc.getValue() || u32(tail, 32) != 0
            || crc(tail, 0, 36).getValue() != u32(tail, 36) || h.indexStart < h.startRows
            || h.indexStart > footer || (footer - h.indexStart) % 8 != 0
            || (footer - h.indexStart) / 8 != h.rowCount || h.rowCount > (h.indexStart - h.startRows) / 48)
            throw new IOException("invalid footer or index size");
        return h;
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
        if (row.tlvs.isEmpty()) { row.sensors = ""; return; }
        StringBuilder text = new StringBuilder();
        if (h.v8) {
            for (int id = 11; id <= 20; id++) {
                byte[] b = row.tlvs.get(id);
                if (b == null) continue;
                if (b.length != (id == 14 ? 8 : id == 20 ? 1 : 4))
                    throw new IOException("invalid v8 field length");
                text.append(" TLV").append(id).append("=");
                if (id == 14) {
                    long ticks = little(b).getLong(0);
                    if (ticks == Long.MIN_VALUE) throw new IOException("GPS fix time");
                    text.append(ticks);
                } else if (id == 20) {
                    text.append(b[0] & 255);
                } else {
                    float v = little(b).getFloat(0);
                    if (!Float.isFinite(v) || (id != 16 && v < 0) || (id == 18 && v == 0))
                        throw new IOException("invalid v8 value");
                    text.append(v);
                }
            }
            if (row.tlvs.containsKey(11) && (!row.tlvs.containsKey(2) || !(little(row.tlvs.get(2)).getFloat(0) > 0))
                || row.tlvs.containsKey(12) && row.durationUs == 0
                || row.tlvs.containsKey(13) && (!row.tlvs.containsKey(12) || little(row.tlvs.get(12)).getFloat(0) <= 0)
                || (row.tlvs.containsKey(14) || row.tlvs.containsKey(15) || row.tlvs.containsKey(20)) && !row.tlvs.containsKey(1)
                || row.tlvs.containsKey(19) && !row.tlvs.containsKey(17))
                throw new IOException("invalid v8 field relationship");
        }
        byte[] temp = row.tlvs.get(3);
        if (temp != null)
            text.append(" C=").append(Float.intBitsToFloat((int) u32(temp, 0)));
        if (h.minor != 0 && row.tlvs.containsKey(8))
            text.append(" ").append(parseObject(row.tlvs.get(8)));
        JSONObject fields = h.metadata.optJSONObject("fields");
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

    private static JSONObject parseObject(byte[] data) throws IOException, JSONException {
        String s = decodeUtf8(data);
        JSONTokener t = new JSONTokener(s);
        Object o = t.nextValue();
        if (!(o instanceof JSONObject) || ((JSONObject) o).length() == 0 || t.nextClean() != 0)
            throw new IOException("expected a non-empty JSON object");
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

    private static long[] decode(int code, byte[] p, int pos, int end, int n) throws IOException {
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

    public static void writeDemo(String path) throws IOException {
        writeDemo(path, false);
    }

    public static void writeDemo(String path, boolean writeV8) throws IOException {
        File target = new File(path).getAbsoluteFile();
        File parent = target.getParentFile();
        if (parent != null && !parent.isDirectory())
            throw new IOException("parent directory does not exist");
        if (!target.createNewFile())
            throw new IOException("target already exists");
        try (RandomAccessFile f = new RandomAccessFile(target, "rw")) {
            try {
                if (f.length() != 0)
                    throw new IOException("target already exists and is not empty");
                long headerCrc = writeHeader(f, writeV8);
                Encoder encoder = new Encoder();
                long[] offsets = new long[16];
                for (int i = 0; i < 16; i++) {
                    offsets[i] = f.getFilePointer();
                    writeDemoRow(f, i, encoder, writeV8);
                }
                long index = f.getFilePointer();
                CRC32 idx = new CRC32();
                for (long offset : offsets) {
                    byte[] b = le64(offset);
                    f.write(b);
                    idx.update(b);
                }
                byte[] footer = new byte[40];
                System.arraycopy(writeV8 ? ascii("END8") : END_MAGIC, 0, footer, 0, 4);
                put64(footer, 8, offsets.length);
                put64(footer, 16, index);
                put32(footer, 24, idx.getValue());
                put32(footer, 28, headerCrc);
                put32(footer, 36, crc(footer, 0, 36).getValue());
                f.write(footer);
                f.getFD().sync();
            } catch (IOException | RuntimeException e) {
                try {
                    f.close();
                } catch (IOException close) {
                    e.addSuppressed(close);
                }
                target.delete();
                throw e;
            }
        }
    }

    private static long writeHeader(RandomAccessFile f, boolean writeV8) throws IOException {
        byte[] h = new byte[32];
        System.arraycopy(writeV8 ? ascii("ASW8") : MAGIC, 0, h, 0, 4);
        put16(h, 4, writeV8 ? 8 : 7);
        put16(h, 6, 1);
        byte[] metadata = writeV8 ? ascii(new String(METADATA, StandardCharsets.US_ASCII).replace("ASWF 7 demo", "ASWF 8 demo")) : METADATA;
        put32(h, 8, metadata.length);
        put16(h, 12, BASE_CHANNELS);
        h[14] = 1;
        put32(h, 16, 1);
        ByteArrayOutputStreamEx base = new ByteArrayOutputStreamEx(BASE_CHANNELS * 4);
        for (int i = 0; i < BASE_CHANNELS; i++) base.u32(i == 0 ? 17 : 0);
        byte[] baseBytes = base.toByteArray();
        put32(h, 24, crc(baseBytes, 0, baseBytes.length).getValue());
        CRC32 crc = new CRC32();
        crc.update(h, 0, 28);
        crc.update(metadata);
        put32(h, 28, crc.getValue());
        f.write(h);
        f.write(metadata);
        f.write(baseBytes);
        return crc.getValue();
    }

    private static void writeDemoRow(RandomAccessFile f, int i, Encoder encoder, boolean writeV8) throws IOException {
        int k = i % 8, grid = new int[] {0, 1, 1, 1, 0, 2, 255, 0}[k];
        int n = grid == 1 ? 65 : grid == 255 ? 1001 : 1024;
        long[] counts = new long[n];
        if (k == 1 || k == 2 || k == 3)
            for (int j = 0; j < n; j++) counts[j] = (k == 1 ? 128L : k == 2 ? 1000L : 3000000000L) + j;
        else if (k == 4) {
            counts[0] = 1;
            counts[63] = 2;
            counts[64] = 3;
            counts[300] = 70000L + i;
            counts[1023] = 1;
        } else if (k == 5)
            for (int j = 0; j < n; j++) counts[j] = (j + i) % 4;
        else if (k == 6) {
            counts[10] = 42;
            counts[1000] = i + 1;
        } else if (k == 7)
            for (int j = 0; j < n; j++) counts[j] = (j % 64) % 16;
        ByteArrayOutputStreamEx tlv = encoder.fields;
        tlv.size = 0;
        if (writeV8) {
            ByteArrayOutputStreamEx gps=new ByteArrayOutputStreamEx();
            gps.f64(55.75); gps.f64(37.625);
            tlv.tlv(1,gps.toByteArray());
            tlv.tlv(2,le32(Float.floatToIntBits(.125f)));
        }
        tlv.tlv(3, le32(Float.floatToIntBits(20.0f + i * 0.25f)));
        if (k == 5 || k == 6)
            tlv.tlv(8, ascii("{\"org.example.pressure.v1\":{\"value\":101325,\"unit\":\"Pa\"}}"));
        if (k == 6) {
            ByteArrayOutputStreamEx inline = new ByteArrayOutputStreamEx();
            inline.u32(n);
            inline.u8(2);
            inline.f64(0.5);
            inline.f64(3.125);
            tlv.tlv(0x8009, inline.toByteArray());
        }
        if (writeV8) {
            float[] values={5,.25f,4,0,3,150+i,2,760,.5f};
            for (int id=11;id<=19;id++) {
                if (id==14) tlv.tlv(id,le64(17000000000000000L+(long)i*12500000L));
                else tlv.tlv(id,le32(Float.floatToIntBits(values[id-11])));
            }
            tlv.tlv(20,new byte[]{1});
        }
        ByteArrayOutputStreamEx privateField = new ByteArrayOutputStreamEx();
        privateField.u16(5000 + i);
        tlv.tlv(16384, privateField.toByteArray());
        int size = encoder.encode(counts, tlv.size);
        byte[] row = encoder.buffer;
        System.arraycopy(writeV8 ? ascii("ROW8") : ROW_MAGIC, 0, row, 0, 4);
        put32(row, 4, size);
        put64(row, 8, i);
        put64(row, 16, 17000000000000000L + (long) (i + 1) * 12500000L);
        put64(row, 24, 1250000L);
        put32(row, 32, 7);
        put32(row, 36, i);
        row[41] = (byte) grid;
        put16(row, 42, tlv.size);
        System.arraycopy(tlv.data, 0, row, size - 4 - tlv.size, tlv.size);
        encoder.crc.reset();
        encoder.crc.update(row, 0, size - 4);
        put32(row, size - 4, encoder.crc.getValue());
        f.write(row, 0, size);
    }

    // One writer owns the plan and the complete row. Only the winning payload is built.
    private static final class Encoder {
        final CRC32 crc = new CRC32();
        final ByteArrayOutputStreamEx fields = new ByteArrayOutputStreamEx();
        byte[] buffer = new byte[0], descriptors = new byte[0];
        long[] positions = new long[0];

        int encode(long[] a, int fieldBytes) throws IOException {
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
            int size = 48 + Math.min(rawBytes, packed) + fieldBytes;
            if (buffer.length < size)
                buffer = new byte[Math.max(size, Math.min(ROW_LIMIT, buffer.length * 2))];
            buffer[40] = (byte) (packed < rawBytes ? 64 : raw);
            if (packed < rawBytes) writeGroups(a, groups);
            else if (raw != 0) writeRaw(a, 0, a.length, raw, 44);
            return size;
        }

        private void writeRaw(long[] a, int start, int end, int width, int p) {
            if (width == 1)
                for (int i = start; i < end; i++) buffer[p++] = (byte) a[i];
            else if (width == 2)
                for (int i = start; i < end; i++, p += 2) put16(buffer, p, (int) a[i]);
            else
                for (int i = start; i < end; i++, p += 4) put32(buffer, p, a[i]);
        }

        private void writeGroups(long[] a, int groups) {
            int p = 44;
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

    private static final class Printer {
        private long rows, total;
        void add(Row r) throws IOException {
            long sum = 0;
            for (long value : r.counts) {
                if (value > Long.MAX_VALUE - sum)
                    throw new IOException("physical count sum overflow");
                sum += value;
            }
            if (sum > Long.MAX_VALUE - total)
                throw new IOException("physical count sum overflow");
            total += sum;
            rows++;
            System.out.println("index=" + r.index + " N=" + r.channels + " grid=" + r.grid
                + " physical_sum=" + sum + " code=" + r.code + " cal=" + Arrays.toString(r.calibration)
                + " t=" + r.timestamp100ns + " d_us=" + Long.toUnsignedString(r.durationUs) + r.sensors
                + " tlvs=" + r.tlvs.keySet());
        }
        void finish() {
            System.out.println("rows=" + rows + " total=" + total);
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
    private static boolean finite(double x) {
        return !Double.isNaN(x) && !Double.isInfinite(x);
    }
    private static byte[] readBytes(RandomAccessFile f, int n) throws IOException {
        if (n < 0)
            throw new IOException("negative length");
        byte[] b = new byte[n];
        readFully(f, b);
        return b;
    }
    private static void readFully(RandomAccessFile f, byte[] b) throws IOException {
        readFully(f, b, b.length);
    }
    private static CRC32 crc(RandomAccessFile f, long at, long length) throws IOException {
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
    private static void readFully(RandomAccessFile f, byte[] b, int n) throws IOException {
        int p = 0;
        while (p < n) {
            int r = f.read(b, p, n - p);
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
        put16(b, p, (int) v);
        put16(b, p + 2, (int) (v >>> 16));
    }
    private static void put64(byte[] b, int p, long v) {
        put32(b, p, v);
        put32(b, p + 4, v >>> 32);
    }
    private static byte[] le32(long v) {
        byte[] b = new byte[4];
        put32(b, 0, v);
        return b;
    }
    private static byte[] le64(long v) {
        byte[] b = new byte[8];
        put64(b, 0, v);
        return b;
    }

    private static final class ByteArrayOutputStreamEx {
        private byte[] data;
        private int size;
        ByteArrayOutputStreamEx() {
            this(128);
        }
        ByteArrayOutputStreamEx(int capacity) {
            data = new byte[Math.max(16, capacity)];
        }
        void ensure(int n) {
            if (n > Integer.MAX_VALUE - size)
                throw new IllegalArgumentException("buffer too large");
            if (size + n > data.length)
                data = Arrays.copyOf(data, Math.max(size + n, data.length * 2));
        }
        void u8(int v) {
            ensure(1);
            data[size++] = (byte) v;
        }
        void u16(int v) {
            u8(v);
            u8(v >>> 8);
        }
        void u32(long v) {
            for (int i = 0; i < 4; i++) u8((int) (v >>> (8 * i)));
        }
        void f64(double v) {
            long bits = Double.doubleToLongBits(v);
            for (int i = 0; i < 8; i++) u8((int) (bits >>> (8 * i)));
        }
        void bytes(byte[] b) {
            ensure(b.length);
            System.arraycopy(b, 0, data, size, b.length);
            size += b.length;
        }
        void tlv(int tag, byte[] value) {
            u16(tag);
            u16(value.length);
            bytes(value);
        }
        byte[] toByteArray() {
            return Arrays.copyOf(data, size);
        }
    }
}
