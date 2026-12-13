package aswf;

import java.util.Collections;
import java.util.LinkedHashMap;
import java.util.Map;

/** One decoded physical spectrum. Counts are unsigned 32-bit values stored in long[]. */
public final class Spectrum {
    public final long index, endTicks, durationUs, session, sequence;
    public final int grid, code;
    public final long[] counts;
    public final double[] calibration;
    /** Raw TLV values keyed by their complete tag, including the required bit. */
    public final Map<Integer, byte[]> fields;
    public final String sensors;

    /** A spectrum on the default grid with no reliable UTC timestamp. */
    public static Spectrum of(long[] counts, long durationUs, long sequence) {
        return of(Long.MIN_VALUE, durationUs, 1, sequence, 0, counts, null, null);
    }

    /** Creates a row; for grid 255 the writer encodes the supplied inline calibration as TLV 9. */
    public static Spectrum of(long endTicks, long durationUs, long session, long sequence, int grid,
        long[] counts, double[] calibration, Map<Integer, byte[]> fields) {
        Map<Integer, byte[]> copy = new LinkedHashMap<>();
        if (fields != null)
            for (Map.Entry<Integer, byte[]> e : fields.entrySet()) copy.put(e.getKey(), e.getValue().clone());
        if (grid == 255) {
            if (calibration == null || calibration.length > 33)
                throw new IllegalArgumentException("inline calibration required");
            java.nio.ByteBuffer b = java.nio.ByteBuffer.allocate(5 + 8 * calibration.length)
                                        .order(java.nio.ByteOrder.LITTLE_ENDIAN);
            b.putInt(counts.length).put((byte) calibration.length);
            for (double v : calibration) b.putDouble(v);
            if (copy.containsKey(0x8009) && !java.util.Arrays.equals(copy.get(0x8009), b.array()))
                throw new IllegalArgumentException("conflicting inline calibration");
            copy.put(0x8009, b.array());
        }
        return new Spectrum(
            -1, endTicks, durationUs, session, sequence, grid, 0, counts, calibration, copy, "");
    }
    public Spectrum(long index, long endTicks, long durationUs, long session, long sequence, int grid,
        int code, long[] counts, double[] calibration, Map<Integer, byte[]> fields, String sensors) {
        this.index = index;
        this.endTicks = endTicks;
        this.durationUs = durationUs;
        this.session = session;
        this.sequence = sequence;
        this.grid = grid;
        this.code = code;
        this.counts = counts.clone();
        this.calibration = calibration == null ? null : calibration.clone();
        this.fields = Collections.unmodifiableMap(new LinkedHashMap<>(fields));
        this.sensors = sensors;
    }
}
