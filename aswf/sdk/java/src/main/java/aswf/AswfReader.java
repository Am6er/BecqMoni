package aswf;

import java.io.IOException;
import java.util.List;
import java.util.ArrayList;
import org.json.JSONException;
import org.json.JSONObject;

/** Random access and streaming reader for ASWF 7 exports and live snapshots. Not thread-safe. */
public final class AswfReader implements AutoCloseable {
    @FunctionalInterface
    public interface Consumer {
        void accept(Spectrum spectrum) throws IOException;
    }
    private final Codec.Reader reader;

    public static AswfReader open(String path) throws IOException {
        return new AswfReader(path, false);
    }
    private AswfReader(String path, boolean live) throws IOException {
        try {
            reader = new Codec.Reader(path, live);
        } catch (JSONException e) {
            throw new IOException("invalid ASWF metadata", e);
        }
    }
    private AswfReader(Codec.Reader shared) { reader = shared; }
    static AswfReader openLive(java.nio.channels.FileChannel shared) throws IOException {
        try { return new AswfReader(new Codec.Reader(shared, true)); }
        catch (JSONException e) { throw new IOException("invalid ASWF metadata", e); }
    }
    static AswfReader openLive(java.nio.channels.FileChannel shared, boolean recovery) throws IOException {
        try { return new AswfReader(new Codec.Reader(shared, recovery, recovery)); }
        catch (JSONException e) { throw new IOException("invalid ASWF metadata", e); }
    }
    /** Opens a fixed snapshot of a live file, including complete rows after its latest checkpoint. */
    public static AswfReader openLive(String path) throws IOException {
        return new AswfReader(path, true);
    }
    /** True when this snapshot includes a closed checkpoint and no uncheckpointed file tail. */
    public boolean isComplete() { return reader.complete; }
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
    Codec.Header codecHeader() { return reader.header(); }
    long liveEnd() { return reader.liveEnd(); }
    long liveLastBlock() { return reader.liveLastBlock(); }
    long liveGeneration() { return reader.liveGeneration(); }
    WriterState liveState() { return reader.liveState(); }
    boolean hasUnconfirmedRows() { return reader.hasUnconfirmedRows(); }
    WriterState recoveredState() { return reader.recoveredState(); }
    void validateFastResumeTail() throws IOException {
        try { reader.validateFastResumeTail(); }
        catch (JSONException e) { throw new IOException("invalid live fields", e); }
    }
    /** Count covered by the most recent validated publication. */
    public long confirmedRowCount() { return reader.confirmedRowCount(); }
    /** A damaged or unverifiable tail precludes repair in place. */
    public boolean ambiguousTail() { return reader.ambiguousTail(); }
    boolean previousClose() { return reader.previousClose(); }
    boolean needsCheckpoint() { return reader.needsCheckpoint(); }
    public long incompleteTailBytes() { return reader.incompleteTailBytes(); }
    void validateRecoveryTail() throws IOException {
        try { reader.validateRecoveryTail(); }
        catch (JSONException e) { throw new IOException("invalid live fields", e); }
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
        return Spectrum.decoded(r);
    }
    @Override
    public void close() throws IOException {
        reader.close();
    }
}
