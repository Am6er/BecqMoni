package aswf;
import java.io.EOFException;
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

/** Internal binary decoder, CRC implementation and count codec shared by the public API. */
final class Codec {
    private static final byte[] MAGIC = ascii("ASW7");
    private static final byte[] ROW_MAGIC = ascii("ROW7");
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

    public static final class Reader implements AutoCloseable {
        private final RandomAccessFile file;
        final Header h;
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

        public JSONObject metadata() {
            return h.metadata;
        }

        public void readAll(Visitor sink) throws IOException, JSONException {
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
            file.seek(start);
            byte[] data = readBytes(file, (int) (end - start));
            int last = data.length - 4;
            if (crc(data, 0, last).getValue() != u32(data, last))
                throw new IOException("row CRC mismatch at " + i);
            ByteBuffer b = little(data);
            if (!Arrays.equals(ROW_MAGIC, Arrays.copyOf(data, 4)) || b.getInt(4) != data.length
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
            parseTlvs(Arrays.copyOfRange(data, tail, last), row, h);
            row.counts = decode(row.code, Arrays.copyOfRange(data, 44, tail), row.channels);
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

    static final class Header {
        long startRows, indexStart, rowCount, indexCrc;
        int mask, minor, baseKind;
        String metadataJson;
        JSONObject metadata;
        double[] baseline;
        Map<Integer, Integer> grids = new LinkedHashMap<>();
        Map<Integer, double[]> calibrations = new LinkedHashMap<>();
    }

    private static Header readHeader(RandomAccessFile f) throws IOException, JSONException {
        Header h = new Header();
        byte[] prefix = readBytes(f, 32);
        h.minor = u16(prefix, 6);
        h.mask = (int) u32(prefix, 16);
        int n = u16(prefix, 12), kind = prefix[14] & 255;
        int size = (int) u32(prefix, 8);
        if (!Arrays.equals(MAGIC, Arrays.copyOf(prefix, 4)) || u16(prefix, 4) != 7 || prefix[15] != 0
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
        h.baseKind = kind;
        loadMetadata(h, n, json);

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
        if (!Arrays.equals(END_MAGIC, Arrays.copyOf(tail, 4)) || u32(tail, 4) != 0
            || u32(tail, 28) != hc.getValue() || u32(tail, 32) != 0
            || crc(tail, 0, 36).getValue() != u32(tail, 36) || h.indexStart < h.startRows
            || h.indexStart > footer || (footer - h.indexStart) % 8 != 0
            || (footer - h.indexStart) / 8 != h.rowCount || h.rowCount > (h.indexStart - h.startRows) / 48)
            throw new IOException("invalid footer or index size");
        return h;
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

    private static void loadMetadataChecked(Header h, int n, byte[] json) throws IOException, JSONException {
        h.metadata = parseObject(json);
        h.metadataJson = decodeUtf8(json);
        if (!Arrays.asList("export", "stitched", "segment").contains(h.metadata.optString("kind"))
            || !Arrays.asList("native", "aswf6", "atom3", "rc-ios", "rc-android")
                .contains(h.metadata.optString("source")))
            throw new IOException("invalid kind/source");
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
        int p = 0, previous = 0;
        boolean inline = false;
        while (p < bytes.length) {
            if (bytes.length - p < 4)
                throw new IOException("short TLV header");
            int tag = u16(bytes, p), id = tag & 0x7fff, length = u16(bytes, p + 2);
            p += 4;
            if (id == 0 || id <= previous || length > bytes.length - p)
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

    static void checkStrictJson(String s) throws java.io.IOException {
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
                phase = 0;
            } else {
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
        JSONTokener t = new JSONTokener(s);
        Object o = t.nextValue();
        if (!(o instanceof JSONObject) || ((JSONObject) o).length() == 0 || t.nextClean() != 0)
            throw new IOException("expected a non-empty JSON object");
        return (JSONObject) o;
    }

    private static long[] decode(int code, byte[] p, int n) throws IOException {
        if (n < 1 || p.length > 4L * n)
            throw new IOException("bad spectrum dimensions");
        long[] out = new long[n];
        int pos = 0;
        if (code == 0) {
            if (p.length != 0)
                throw new IOException("code 0 must be empty");
            return out;
        }
        if (code == 1 || code == 2 || code == 4) {
            if (p.length != (long) n * code)
                throw new IOException("raw spectrum length mismatch");
            for (int i = 0; i < n; i++) {
                if (code == 1)
                    out[i] = p[pos++] & 255L;
                else if (code == 2) {
                    out[i] = take16(p, pos);
                    pos += 2;
                } else {
                    out[i] = take32(p, pos);
                    pos += 4;
                }
            }
            return out;
        }
        if (code != 64)
            throw new IOException("unknown spectrum code " + code);
        for (int base = 0; base < n; base += 64) {
            int m = Math.min(64, n - base);
            if (pos >= p.length)
                throw new IOException("missing G64 group");
            int descriptor = p[pos++] & 255;
            if (descriptor == 0)
                continue;
            if (descriptor == 1 || descriptor == 2 || descriptor == 4 || descriptor == 8 || descriptor == 16
                || descriptor == 32) {
                int len = (m * descriptor + 7) / 8;
                if (len > p.length - pos)
                    throw new IOException("short G64 bits");
                for (int j = 0; j < m; j++) {
                    int bit = j * descriptor;
                    long value = 0;
                    for (int b = 0; b < descriptor; b++)
                        if (((p[pos + ((bit + b) >>> 3)] >>> ((bit + b) & 7)) & 1) != 0)
                            value |= 1L << b;
                    out[base + j] = value;
                }
                int used = m * descriptor;
                if ((used & 7) != 0 && ((p[pos + len - 1] & 255) >>> (used & 7)) != 0)
                    throw new IOException("nonzero G64 padding");
                pos += len;
            } else if (descriptor >= 129 && descriptor <= 128 + m) {
                int k = descriptor - 128, last = -1;
                for (int q = 0; q < k; q++) {
                    if (pos >= p.length)
                        throw new IOException("short G64 sparse group");
                    int e = p[pos++] & 255, j = e & 63, v = 1 + (e >>> 6);
                    if (j <= last || j >= m)
                        throw new IOException("invalid G64 sparse index");
                    last = j;
                    if (v == 4) {
                        if (p.length - pos < 4)
                            throw new IOException("short G64 u32");
                        v = (int) take32(p, pos);
                        pos += 4;
                        if (Integer.toUnsignedLong(v) < 4)
                            throw new IOException("invalid sparse value");
                    }
                    out[base + j] = v < 0 ? Integer.toUnsignedLong(v) : v;
                }
            } else
                throw new IOException("invalid G64 descriptor");
        }
        if (pos != p.length)
            throw new IOException("trailing G64 bytes");
        return out;
    }

    static final class Encoded {
        final int code;
        final byte[] data;
        Encoded(int c, byte[] d) {
            code = c;
            data = d;
        }
    }
    static Encoded encodeCanonical(long[] values) throws IOException {
        long max = 0;
        for (long v : values) {
            if (v < 0 || v > 0xffffffffL)
                throw new IOException("count outside u32");
            max = Math.max(max, v);
        }
        if (max == 0)
            return new Encoded(0, new byte[0]);
        int rawCode = max < 256 ? 1 : max < 65536 ? 2 : 4;
        ByteArrayOutputStreamEx raw = new ByteArrayOutputStreamEx();
        for (long v : values) {
            if (rawCode == 1)
                raw.u8((int) v);
            else if (rawCode == 2)
                raw.u16((int) v);
            else
                raw.u32(v);
        }
        ByteArrayOutputStreamEx g64 = new ByteArrayOutputStreamEx();
        for (int base = 0; base < values.length; base += 64)
            encodeGroup(g64, values, base, Math.min(64, values.length - base));
        byte[] packed = g64.toByteArray();
        return packed.length < raw.size() ? new Encoded(64, packed) : new Encoded(rawCode, raw.toByteArray());
    }

    private static void encodeGroup(ByteArrayOutputStreamEx out, long[] a, int start, int m) {
        long max = 0;
        int k = 0, large = 0;
        for (int j = 0; j < m; j++) {
            long v = a[start + j];
            max = Math.max(max, v);
            if (v != 0) {
                k++;
                if (v >= 4)
                    large++;
            }
        }
        if (max == 0) {
            out.u8(0);
            return;
        }
        int width = max <= 1 ? 1 : max <= 3 ? 2 : max <= 15 ? 4 : max <= 255 ? 8 : max <= 65535 ? 16 : 32;
        int bitBytes = (m * width + 7) / 8, sparseBytes = k + 4 * large;
        if (sparseBytes < bitBytes) {
            out.u8(128 + k);
            for (int j = 0; j < m; j++) {
                long v = a[start + j];
                if (v == 0)
                    continue;
                out.u8(j | (int) Math.min(v - 1, 3) << 6);
                if (v >= 4)
                    out.u32(v);
            }
        } else {
            out.u8(width);
            byte[] bits = new byte[bitBytes];
            for (int j = 0; j < m; j++)
                for (int b = 0; b < width; b++)
                    if (((a[start + j] >>> b) & 1) != 0) {
                        int bit = j * width + b;
                        bits[bit >>> 3] |= (byte) (1 << (bit & 7));
                    }
            out.bytes(bits);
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
    private static byte[] readBytes(RandomAccessFile f, int n) throws IOException {
        if (n < 0)
            throw new IOException("negative length");
        byte[] b = new byte[n];
        readFully(f, b);
        return b;
    }
    private static void readFully(RandomAccessFile f, byte[] b) throws IOException {
        int p = 0;
        while (p < b.length) {
            int n = f.read(b, p, b.length - p);
            if (n < 0)
                throw new EOFException("unexpected EOF");
            if (n == 0)
                continue;
            p += n;
        }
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
    private static long take32(byte[] b, int p) {
        return u32(b, p);
    }
    private static long take16(byte[] b, int p) {
        return u16(b, p);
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
        for (int i = 0; i < 4; i++) b[p + i] = (byte) (v >>> (8 * i));
    }
    private static void put64(byte[] b, int p, long v) {
        for (int i = 0; i < 8; i++) b[p + i] = (byte) (v >>> (8 * i));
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
        int size() {
            return size;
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
