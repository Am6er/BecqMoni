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

    /** Opens the destination file using the supplied ASWF 7 header. */
    public static WriterSession openRawHeader(String path, String metadata, int channels, int minor, int mask,
        int baseKind, double[] baseline) throws IOException {
        if (path == null || metadata == null)
            throw new NullPointerException();
        if (channels < 1 || channels > 65536 || mask != 0 && mask != 1)
            throw new IllegalArgumentException("invalid channel count or mask");
        if (mask == 0 && (channels < 2 || channels > 8192))
            throw new IllegalArgumentException("basic profile N0");
        if (minor < 0 || minor > 65535 || (minor == 0 && mask != 0) || baseKind < 0 || baseKind > 2
            || (baseline == null) != (baseKind == 0))
            throw new IllegalArgumentException("profile or baseline type");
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
        private final Codec.Header header;
        private final long headerCrc;
        private final List<Long> offsets = new ArrayList<>();
        private final Set<Long> identities = new HashSet<>();
        private Map<String, String> units = new java.util.HashMap<>();
        private long dataEnd;
        private boolean finished, closed, faulted;

        private WriterSession(File path, byte[] json, byte[] base, Codec.Header header) throws IOException {
            this.header = header;
            try {
                out = FileChannel.open(path.toPath(), StandardOpenOption.CREATE_NEW, StandardOpenOption.WRITE);
            } catch (java.nio.file.FileAlreadyExistsException e) {
                throw new IOException("target already exists", e);
            }
            byte[] prefix = new byte[32];
            System.arraycopy("ASW7".getBytes(StandardCharsets.US_ASCII), 0, prefix, 0, 4);
            put16(prefix, 4, 7);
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
            put32(prefix, 28, headerCrc);
            try {
                writeFully(out, ByteBuffer.wrap(prefix));
                writeFully(out, ByteBuffer.wrap(json));
                writeFully(out, ByteBuffer.wrap(base));
                dataEnd = out.position();
            } catch (IOException | RuntimeException | Error e) {
                try { out.close(); } catch (IOException close) { e.addSuppressed(close); }
                throw e;
            }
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
            long identity = (row.session << 32) | row.sequence;
            if (identities.contains(identity)) throw new IllegalArgumentException("duplicate session/sequence");
            byte[] tlv = encodeFields(row.fields);
            Codec.Row checked = new Codec.Row();
            checked.grid = row.grid;
            if (row.grid != 255) {
                Integer n = header.grids.get(row.grid);
                if (n == null) throw new IllegalArgumentException("undeclared grid");
                checked.channels = n;
                checked.calibration = header.calibrations.get(row.grid);
            }
            Map<String, String> nextUnits = new java.util.HashMap<>(units);
            try {
                Codec.parseTlvs(tlv, checked, header);
                Codec.checkUnits(nextUnits, checked);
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
            put64(data, 8, offsets.size());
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
            long rowStart = dataEnd;
            try {
                out.position(rowStart);
                writeFully(out, ByteBuffer.wrap(data));
            } catch (IOException | RuntimeException | Error failure) {
                try {
                    out.truncate(rowStart);
                    out.position(rowStart);
                } catch (IOException rollback) {
                    faulted = true;
                    failure.addSuppressed(rollback);
                }
                throw failure;
            }
            dataEnd = rowStart + size;
            try {
                offsets.add(rowStart);
                identities.add(identity);
                units = nextUnits;
            } catch (RuntimeException | Error failure) {
                // Bytes may already be durable while in-memory index allocation failed.
                // Keep the file intact and require explicit recovery before any next row.
                faulted = true;
                throw failure;
            }
        }

        /** Writes the final index and END7. A previous valid row prefix is never deleted. */
        public void complete() throws IOException {
            if (closed) throw new IllegalStateException("writer is closed");
            if (faulted) throw new IOException("writer cannot complete after rollback failed");
            if (finished) return;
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

        /** Closes the channel. Call complete explicitly to add the index and END7. */
        @Override public void close() throws IOException {
            if (closed) return;
            closed = true;
            out.close();
        }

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
