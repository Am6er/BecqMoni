import aswf.AswfReader;
import aswf.AswfWriter;
import aswf.Spectrum;
import java.io.IOException;
import java.nio.ByteBuffer;
import java.nio.ByteOrder;
import java.nio.charset.StandardCharsets;
import java.util.ArrayList;
import java.util.Arrays;
import java.util.LinkedHashMap;
import java.util.List;
import java.util.Map;
import org.json.JSONObject;

/** Small consumer program compiled only against the public SDK. */
public final class Example {
    private static void demo8(String path) throws IOException {
        Map<Integer, byte[]> fields = new LinkedHashMap<>();
        fields.put(1, ByteBuffer.allocate(16).order(ByteOrder.LITTLE_ENDIAN)
                       .putDouble(55.75).putDouble(37.625).array());
        fields.put(2, f32(.125f));
        fields.put(11, f32(5));
        fields.put(12, f32(.25f));
        fields.put(13, f32(4));
        fields.put(14, ByteBuffer.allocate(8).order(ByteOrder.LITTLE_ENDIAN).putLong(16999999995000000L).array());
        fields.put(15, f32(3));
        fields.put(16, f32(150));
        fields.put(17, f32(2));
        fields.put(18, f32(760));
        fields.put(19, f32(.5f));
        fields.put(20, new byte[]{1});
        try (aswf8.AswfWriter.WriterSession w = aswf8.AswfWriter.createLive(path, 2)) {
            w.write(aswf8.Spectrum.of(17000000000000000L, 1000000, 1, 0, 0, new long[]{1, 2}, null, fields));
            w.complete();
        }
        try (aswf8.AswfReader r = aswf8.AswfReader.open(path)) {
            Map<Integer, byte[]> data = r.readRow(0).fields;
            float pressure = ByteBuffer.wrap(data.get(18)).order(ByteOrder.LITTLE_ENDIAN).getFloat();
            System.out.println("ASWF 8 pressure=" + pressure + " mmHg provider=" + (data.get(20)[0] & 255));
        }
    }

    public static void main(String[] args) throws Exception {
        if (args.length < 2)
            throw new IllegalArgumentException("demo|demo8|write|read|live|live31|peek|status|recover PATH | resume PATH [CHANNELS] | slice PATH START STOP | row PATH I | copy INPUT OUTPUT");
        switch (args[0]) {
            case "demo8":
                demo8(args[1]);
                break;
            case "demo":
                if (args.length != 2) throw new IllegalArgumentException("demo PATH");
                demo(args[1]);
                break;
            case "live31":
            case "live":
            case "resume":
            case "recover":
                int channels = args[0].equals("resume") && args.length == 3 ? Integer.parseInt(args[2]) : 2;
                if (channels < 1 || channels > 65536) throw new IllegalArgumentException("invalid channels");
                try (AswfWriter.WriterSession writer = args[0].equals("live31")
                        ? AswfWriter.createAppendOnly(args[1], channels)
                        : args[0].equals("live")
                        ? AswfWriter.createLive(args[1], 2)
                        : args[0].equals("resume") ? AswfWriter.resume(args[1]) : AswfWriter.recover(args[1])) {
                    int n = args[0].equals("live31") ? 256 : args[0].equals("live") ? 513 : args[0].equals("resume") ? 1 : 0;
                    long[] counts = new long[channels];
                    counts[0] = 1;
                    for (int i = 0; i < n; ++i) writer.write(counts, 1000000);
                    writer.complete();
                }
                break;
            case "status":
                try (AswfReader r = AswfReader.openLive(args[1])) {
                    System.out.println("visible=" + r.rowCount() + " confirmed=" + r.confirmedRowCount()
                        + " tail=" + r.incompleteTailBytes() + " ambiguous=" + (r.ambiguousTail() ? 1 : 0));
                }
                break;
            case "peek":
                try (AswfReader r = AswfReader.openLive(args[1])) {
                    if (r.rowCount() > 0) r.readRow(r.rowCount() - 1);
                    System.out.println("visible=" + r.rowCount() + " closed=" + (r.isComplete() ? 1 : 0));
                }
                break;
            case "copy":
                if (args.length != 3) throw new IllegalArgumentException("copy INPUT OUTPUT");
                try (AswfReader src = AswfReader.open(args[1]);
                     AswfWriter.WriterSession dst = AswfWriter.openRawHeader(args[2], src.metadataJson(),
                         src.channels(), src.minor(), src.mask(), src.baselineType(), src.baseline())) {
                    src.readAll(dst::write);
                    dst.complete();
                }
                break;
            case "write":
                if (args.length != 2)
                    throw new IllegalArgumentException("write PATH");
                write(args[1]);
                break;
            case "read":
                if (args.length != 2)
                    throw new IllegalArgumentException("read PATH");
                read(args[1], 0, Long.MAX_VALUE, true);
                break;
            case "slice":
                if (args.length != 4)
                    throw new IllegalArgumentException("slice PATH START STOP");
                read(args[1], Long.parseLong(args[2]), Long.parseLong(args[3]), false);
                break;
            case "row":
                if (args.length != 3)
                    throw new IllegalArgumentException("row PATH I");
                read(args[1], Long.parseLong(args[2]), Long.parseLong(args[2]) + 1, false);
                break;
            default:
                throw new IllegalArgumentException("unknown command");
        }
    }
    // Three live blocks. Reuse counts only after write has returned.
    private static void demo(String path) throws IOException {
        long[] counts = new long[1033];
        try (AswfWriter.WriterSession writer = AswfWriter.createLive(path, counts.length)) {
            writer.write(counts, 1000000);
            for (long value : new long[]{255, 65535, 0xffffffffL}) {
                Arrays.fill(counts, value);
                writer.write(counts, 1000000);
            }
            // All six packed widths, sparse groups of eight and nine hits, partial byte.
            Arrays.fill(counts, 0);
            long[] levels = {1, 3, 15, 255, 65535, 0xffffffffL};
            for (int g = 0; g < levels.length; ++g)
                Arrays.fill(counts, g * 64, g * 64 + 64, levels[g]);
            Arrays.fill(counts, 384, 392, 1);
            Arrays.fill(counts, 448, 457, 1);
            counts[384] = counts[448] = 0xffffffffL;
            Arrays.fill(counts, 1024, counts.length, 1);
            writer.write(counts, 1000000);
            Arrays.fill(counts, 0);
            counts[7] = 1;
            for (int i = 5; i < 513; ++i) writer.write(counts, 1000000);
            try (AswfReader snapshot = AswfReader.openLive(path)) {
                long[] sum = {0};
                snapshot.readSlice(255, 258, row -> sum[0] += row.counts[7]);
                if (snapshot.rowCount() != 513 || snapshot.isComplete() || sum[0] != 3)
                    throw new IOException("unexpected live snapshot");
            }
            writer.complete();
        }
    }

    private static void write(String path) throws Exception {
        JSONObject metadata =
            new JSONObject("{\"kind\":\"export\",\"source\":\"native\",\"title\":\"SDK\",\"calibration\":[0,"
                           + "3],\"grids\":{\"1\":{\"channels\":3,\"calibration\":[1,2.5]}}}");
        List<Spectrum> rows = new ArrayList<>();
        Map<Integer, byte[]> fields = new LinkedHashMap<>();
        fields.put(3, f32(21.5));
        rows.add(Spectrum.of(
            10_000_000, 1_000_000, 7, 0, 0, new long[] {1, 0, 3, 4, 0}, new double[] {0, 3}, fields));
        rows.add(Spectrum.of(
            20_000_000, 1_000_000, 7, 1, 1, new long[] {0, 0xffffffffL, 2}, new double[] {1, 2.5}, null));
        Map<Integer, byte[]> inlineFields = new LinkedHashMap<>();
        inlineFields.put(8,
            "{\"org.example.pressure.v1\":{\"value\":101325,\"unit\":\"Pa\"}}".getBytes(
                StandardCharsets.UTF_8));
        long[] zeros = new long[65];
        zeros[64] = 42;
        rows.add(Spectrum.of(30_000_000, 1_000_000, 7, 2, 255, zeros, new double[] {.25, 4}, inlineFields));
        AswfWriter.write(path, metadata, 5, 1, new long[] {17, 0, 0, 0, 0}, rows);
    }
    private static void read(String path, long start, long stop, boolean all) throws IOException {
        long[] total = {0}, seen = {0};
        try (AswfReader r = AswfReader.open(path)) {
            long end = all ? r.rowCount() : stop;
            AswfReader.Consumer print = s -> {
                long sum = 0;
                for (long v : s.counts) sum = Math.addExact(sum, v);
                total[0] = Math.addExact(total[0], sum);
                seen[0]++;
                System.out.println("row=" + s.index + " N=" + s.counts.length + " grid=" + s.grid + " sum="
                    + sum + " code=" + s.code + " cal=" + java.util.Arrays.toString(s.calibration));
            };
            if (all)
                r.readAll(print);
            else
                r.readSlice(start, end, print);
        }
        System.out.println("rows=" + seen[0] + " total=" + total[0]);
    }
    private static byte[] f32(double d) {
        return ByteBuffer.allocate(4).order(ByteOrder.LITTLE_ENDIAN).putFloat((float) d).array();
    }
}
