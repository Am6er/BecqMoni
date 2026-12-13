import aswf.AswfReader;
import aswf.AswfWriter;
import aswf.Spectrum;
import java.util.Arrays;

// Destructive test on a synthetic LiveYear crash fixture in a test directory only.
public final class RecoverYear {
    public static void main(String[] args) throws Exception {
        String path = args[0];
        int step = Integer.parseInt(args[1]);
        int n = 31536000 / step;
        long[] times = new long[11];
        for (int i = -1; i < times.length; ++i) {
            long start = System.nanoTime();
            try (AswfWriter.WriterSession w = AswfWriter.recover(path)) {
                if (i >= 0) times[i] = (System.nanoTime() - start) / 1000;
                if (w.rowCount() != n || w.lastSession() != 1 || w.lastSequence() != n - 1 ||
                    w.incompleteTailBytes() != 31) throw new AssertionError("state");
            }
        }
        Arrays.sort(times);
        long[] counts = new long[1024];
        counts[7] = 1;
        try (AswfWriter.WriterSession w = AswfWriter.recover(path)) {
            w.write(Spectrum.of(counts, 1000000L * step, n));
            w.complete();
        }
        try (AswfReader r = AswfReader.open(path)) {
            if (r.rowCount() != n+1 || r.readRow(n).counts[7] != 1) throw new AssertionError("append");
        }
        System.out.println("Java PASS step=" + step + " median_us=" + times[5] + " max_us=" + times[10]);
    }
}
