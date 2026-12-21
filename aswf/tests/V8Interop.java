import aswf8.AswfReader;
import aswf8.AswfWriter;
import aswf8.Spectrum;
import java.util.Arrays;
import java.util.LinkedHashMap;
import java.util.Map;

public final class V8Interop {
    public static void main(String[] args) throws Exception {
        Spectrum sample;
        try (AswfReader r = AswfReader.open(args[0])) { sample = r.readRow(0); }
        String path = args[1], mode = args[2];
        int n = Integer.parseInt(args[3]);
        if (mode.equals("validate")) {
            try (AswfReader r = AswfReader.open(path)) { r.readAll(); }
            return;
        }
        if (mode.equals("read")) {
            try (AswfReader r = AswfReader.open(path)) {
                if (r.rowCount() != n) throw new AssertionError();
                for (Spectrum row : r.readAll()) {
                    if (!Arrays.equals(row.counts, sample.counts) || row.fields.size() != sample.fields.size())
                        throw new AssertionError();
                    for (int id : sample.fields.keySet())
                        if (!Arrays.equals(row.fields.get(id), sample.fields.get(id))) throw new AssertionError(id);
                }
            }
            return;
        }
        try (AswfWriter.WriterSession w = mode.equals("resume") ? AswfWriter.resume(path) :
                mode.equals("recover") ? AswfWriter.recover(path) :
                mode.equals("31") ? AswfWriter.createAppendOnly(path, 2) :
                mode.equals("15") ? AswfWriter.createLive(path, 2) : AswfWriter.open(path, 2)) {
            Map<Integer,byte[]> bad = new LinkedHashMap<>(sample.fields);
            bad.put(20, new byte[]{3});
            try {
                w.write(Spectrum.of(0, 1000000, 1, w.rowCount(), 0, sample.counts, null, bad));
                throw new AssertionError("reserved source accepted");
            } catch (IllegalArgumentException expected) { }
            for (int i = 0; i < n; ++i)
                w.write(Spectrum.of(sample.endTicks, sample.durationUs, 1, w.rowCount(), 0, sample.counts, null, sample.fields));
            w.complete();
        }
    }
}
