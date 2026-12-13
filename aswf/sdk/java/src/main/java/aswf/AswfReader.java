package aswf;

import java.io.IOException;
import java.util.LinkedHashMap;
import java.util.Map;
import java.util.List;
import java.util.ArrayList;
import org.json.JSONException;
import org.json.JSONObject;

/** Random access and streaming reader for closed ASWF 7 files. Not thread-safe. */
public final class AswfReader implements AutoCloseable {
    @FunctionalInterface
    public interface Consumer {
        void accept(Spectrum spectrum) throws IOException;
    }
    private final Codec.Reader reader;

    private AswfReader(String path) throws IOException {
        try {
            reader = new Codec.Reader(path);
        } catch (JSONException e) {
            throw new IOException("invalid ASWF metadata", e);
        }
    }
    public static AswfReader open(String path) throws IOException {
        return new AswfReader(path);
    }
    public long rowCount() {
        return reader.rowCount;
    }
    public int channels() {
        return reader.h.grids.get(0);
    }
    public int minor() {
        return reader.h.minor;
    }
    public int mask() {
        return reader.h.mask;
    }
    public int baselineType() {
        return reader.h.baseKind;
    }
    public String metadataJson() {
        return reader.h.metadataJson;
    }
    public JSONObject metadata() {
        try {
            return new JSONObject(reader.metadata().toString());
        } catch (JSONException e) {
            throw new IllegalStateException("cannot copy validated metadata", e);
        }
    }
    public double[] baseline() {
        return reader.baseline == null ? null : reader.baseline.clone();
    }

    public Spectrum readRow(long index) throws IOException {
        try {
            return convert(reader.readRow(index));
        } catch (JSONException e) {
            throw new IOException("invalid row metadata", e);
        }
    }
    /** Materialize a small window. Use the consumer overload for large ranges. */
    public List<Spectrum> readSlice(long start, long stop) throws IOException {
        List<Spectrum> rows = new ArrayList<>();
        readSlice(start, stop, rows::add);
        return rows;
    }

    /** Materialize a small file after validating the index and all rows. */
    public List<Spectrum> readAll() throws IOException {
        List<Spectrum> rows = new ArrayList<>();
        readAll(rows::add);
        return rows;
    }

    public void readSlice(long start, long stop, Consumer consumer) throws IOException {
        if (consumer == null)
            throw new NullPointerException("consumer");
        try {
            reader.slice(start, stop, row -> consumer.accept(convert(row)));
        } catch (JSONException e) {
            throw new IOException("invalid row metadata", e);
        }
    }
    /** Validates the complete index and visits rows one by one. */
    public void readAll(Consumer consumer) throws IOException {
        if (consumer == null)
            throw new NullPointerException("consumer");
        try {
            reader.readAll(row -> consumer.accept(convert(row)));
        } catch (JSONException e) {
            throw new IOException("invalid row metadata", e);
        }
    }
    private static Spectrum convert(Codec.Row r) {
        Map<Integer, byte[]> fields = new LinkedHashMap<>();
        for (Map.Entry<Integer, byte[]> e : r.tlvs.entrySet()) fields.put(e.getKey(), e.getValue().clone());
        return new Spectrum(r.index, r.timestamp100ns, r.durationUs, r.session, r.sequence, r.grid, r.code,
            r.counts, r.calibration, fields, r.sensors);
    }
    @Override
    public void close() throws IOException {
        reader.close();
    }
}
