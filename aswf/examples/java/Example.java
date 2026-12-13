import aswf.AswfReader;
import aswf.AswfWriter;
import aswf.Spectrum;
import java.io.IOException;
import java.nio.ByteBuffer;
import java.nio.ByteOrder;
import java.nio.charset.StandardCharsets;
import java.util.ArrayList;
import java.util.LinkedHashMap;
import java.util.List;
import java.util.Map;
import org.json.JSONObject;

/** Small consumer program compiled only against the public SDK. */
public final class Example {
    public static void main(String[] args) throws Exception {
        if (args.length < 2)
            throw new IllegalArgumentException("write PATH | read PATH | slice PATH START STOP | row PATH I");
        switch (args[0]) {
            case "live":
            case "resume":
            case "recover":
                try (AswfWriter.WriterSession writer = args[0].equals("live")
                        ? AswfWriter.createLive(args[1], 2)
                        : args[0].equals("resume") ? AswfWriter.resume(args[1]) : AswfWriter.recover(args[1])) {
                    int n = args[0].equals("live") ? 513 : args[0].equals("resume") ? 1 : 0;
                    for (int i = 0; i < n; ++i)
                        writer.write(Spectrum.of(Long.MIN_VALUE, 1000000,
                            writer.rowCount() == 0 ? 1 : writer.lastSession(),
                            (writer.lastSequence() + 1) & 0xffffffffL, 0, new long[]{1, 0}, null, null));
                    writer.complete();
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
                // This copy example is for the small supplied fixtures. The API also accepts a lazy Iterable.
                try (AswfReader src = AswfReader.open(args[1])) {
                    List<Spectrum> rows = new ArrayList<>();
                    src.readAll(rows::add);
                    AswfWriter.writeRawHeader(args[2], src.metadataJson(), src.channels(), src.minor(),
                        src.mask(), src.baselineType(), src.baseline(), rows);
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
