package aswf;

import java.io.File;
import java.io.IOException;
import java.io.RandomAccessFile;
import java.nio.ByteBuffer;
import java.nio.ByteOrder;
import java.nio.charset.StandardCharsets;
import java.util.ArrayList;
import java.util.Comparator;
import java.util.HashSet;
import java.util.List;
import java.util.Map;
import java.util.Set;
import java.util.zip.CRC32;
import org.json.JSONException;
import org.json.JSONObject;

/** Writes a closed ASWF 7 file. Creation is exclusive and failed files are removed. */
public final class AswfWriter {
    private AswfWriter() {}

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
        if (path == null || metadata == null || rows == null)
            throw new NullPointerException();
        if (channels < 1 || channels > 65536 || mask != 0 && mask != 1)
            throw new IllegalArgumentException("invalid channel count or mask");
        if (mask == 0 && (channels < 2 || channels > 8192))
            throw new IllegalArgumentException("basic profile N0");
        if (minor < 0 || minor > 65535 || (minor == 0 && mask != 0) || baseKind < 0 || baseKind > 2
            || (baseline == null) != (baseKind == 0))
            throw new IllegalArgumentException("profile or baseline type");
        byte[] json = metadata.getBytes(StandardCharsets.UTF_8);
        if (json.length < 2 || json.length > 1048576)
            throw new IllegalArgumentException("JSON size");
        Codec.Header header = new Codec.Header();
        header.minor = minor;
        header.mask = mask;
        try {
            Codec.loadMetadata(header, channels, json);
        } catch (JSONException e) {
            throw new IOException("invalid metadata", e);
        }
        Map<String, String> units = new java.util.HashMap<>();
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
        if (!target.createNewFile())
            throw new IOException("target already exists");
        boolean complete = false;
        try {
            try (RandomAccessFile out = new RandomAccessFile(target, "rw")) {
                byte[] prefix = new byte[32];
                System.arraycopy("ASW7".getBytes(StandardCharsets.US_ASCII), 0, prefix, 0, 4);
                put16(prefix, 4, 7);
                put16(prefix, 6, minor);
                put32(prefix, 8, json.length);
                put16(prefix, 12, channels == 65536 ? 0 : channels);
                prefix[14] = (byte) baseKind;
                put32(prefix, 16, mask);
                put32(prefix, 24, crc(base));
                CRC32 headerCrc = new CRC32();
                headerCrc.update(prefix, 0, 28);
                headerCrc.update(json);
                put32(prefix, 28, headerCrc.getValue());
                out.write(prefix);
                out.write(json);
                out.write(base);
                List<Long> offsets = new ArrayList<>();
                Set<Long> identities = new HashSet<>();
                int i = 0;
                for (Spectrum row : rows) {
                    if (row.grid < 0 || row.grid > 255 || mask == 0 && row.grid != 0)
                        throw new IllegalArgumentException("grid requires extended profile");
                    if (row.session < 0 || row.session > 0xffffffffL || row.sequence < 0
                        || row.sequence > 0xffffffffL)
                        throw new IllegalArgumentException("session and sequence are u32");
                    if (!identities.add((row.session << 32) | row.sequence))
                        throw new IllegalArgumentException("duplicate session/sequence");
                    byte[] tlv = encodeFields(row.fields);
                    Codec.Row checked = new Codec.Row();
                    checked.grid = row.grid;
                    if (row.grid != 255) {
                        Integer n = header.grids.get(row.grid);
                        if (n == null)
                            throw new IllegalArgumentException("undeclared grid");
                        checked.channels = n;
                        checked.calibration = header.calibrations.get(row.grid);
                    }
                    try {
                        Codec.parseTlvs(tlv, checked, header);
                        Codec.checkUnits(units, checked);
                    } catch (JSONException ex) {
                        throw new IOException("invalid telemetry", ex);
                    }
                    if (checked.channels != row.counts.length)
                        throw new IllegalArgumentException("row channel count");
                    if (row.calibration != null && !same(row.calibration, checked.calibration))
                        throw new IllegalArgumentException("row calibration disagrees with grid");
                    Codec.Encoded encoded = Codec.encodeCanonical(row.counts);
                    int size = 48 + encoded.data.length + tlv.length;
                    byte[] data = new byte[size];
                    System.arraycopy("ROW7".getBytes(StandardCharsets.US_ASCII), 0, data, 0, 4);
                    put32(data, 4, size);
                    put64(data, 8, i);
                    put64(data, 16, row.endTicks);
                    put64(data, 24, row.durationUs);
                    put32(data, 32, row.session);
                    put32(data, 36, row.sequence);
                    data[40] = (byte) encoded.code;
                    data[41] = (byte) row.grid;
                    put16(data, 42, tlv.length);
                    System.arraycopy(encoded.data, 0, data, 44, encoded.data.length);
                    System.arraycopy(tlv, 0, data, 44 + encoded.data.length, tlv.length);
                    put32(data, size - 4, crc(data, 0, size - 4));
                    offsets.add(out.getFilePointer());
                    out.write(data);
                    i++;
                }
                long index = out.getFilePointer();
                CRC32 indexCrc = new CRC32();
                for (long off : offsets) {
                    byte[] b = new byte[8];
                    put64(b, 0, off);
                    indexCrc.update(b);
                    out.write(b);
                }
                byte[] footer = new byte[40];
                System.arraycopy("END7".getBytes(StandardCharsets.US_ASCII), 0, footer, 0, 4);
                put64(footer, 8, offsets.size());
                put64(footer, 16, index);
                put32(footer, 24, indexCrc.getValue());
                put32(footer, 28, headerCrc.getValue());
                put32(footer, 36, crc(footer, 0, 36));
                out.write(footer);
                out.getFD().sync();
            }
            complete = true;
        } catch (RuntimeException | IOException e) {
            if (!complete)
                target.delete();
            throw e;
        }
    }

    private static byte[] encodeFields(Map<Integer, byte[]> fields) throws IOException {
        if (fields == null)
            throw new IllegalArgumentException("fields cannot be null");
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
    private static long u32(byte[] b, int p) {
        return (b[p] & 255L) | ((b[p + 1] & 255L) << 8) | ((b[p + 2] & 255L) << 16)
            | ((b[p + 3] & 255L) << 24);
    }
    private static int u16(byte[] b, int p) {
        return (b[p] & 255) | ((b[p + 1] & 255) << 8);
    }
    private static void put16(byte[] b, int p, long x) {
        b[p] = (byte) x;
        b[p + 1] = (byte) (x >>> 8);
    }
    private static void put32(byte[] b, int p, long x) {
        for (int i = 0; i < 4; i++) b[p + i] = (byte) (x >>> (i * 8));
    }
    private static void put64(byte[] b, int p, long x) {
        for (int i = 0; i < 8; i++) b[p + i] = (byte) (x >>> (i * 8));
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
