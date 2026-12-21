package example;

import android.content.Context;
import android.net.Uri;
import aswf.AswfReader;
import aswf.AswfWriter;
import aswf.Spectrum;
import java.io.File;
import java.io.IOException;
import java.io.InputStream;
import java.nio.file.Files;
import java.util.Collections;
import java.util.UUID;
import org.json.JSONException;
import org.json.JSONObject;

/** Call from a worker thread. Android 8 (API 26) or newer. */
public final class AndroidExample {
    private AndroidExample() {}

    /** Use the v8 package in the same AAR for a compensated rate and its uncertainty. */
    public static File record8(Context context) throws IOException {
        File target = new File(context.getFilesDir(), UUID.randomUUID() + ".aswf");
        java.util.Map<Integer, byte[]> fields = new java.util.LinkedHashMap<>();
        fields.put(12, java.nio.ByteBuffer.allocate(4).order(java.nio.ByteOrder.LITTLE_ENDIAN).putFloat(.25f).array());
        fields.put(13, java.nio.ByteBuffer.allocate(4).order(java.nio.ByteOrder.LITTLE_ENDIAN).putFloat(4f).array());
        try (aswf8.AswfWriter.WriterSession w = aswf8.AswfWriter.createLive(target.getPath(), 2)) {
            w.write(aswf8.Spectrum.of(17000000000000000L, 1000000, 1, 0, 0, new long[]{1, 2}, null, fields));
            w.complete();
        }
        try (aswf8.AswfReader r = aswf8.AswfReader.open(target.getPath())) {
            if (!r.readRow(0).fields.containsKey(13)) throw new IOException("Missing uncertainty");
        }
        return target;
    }

    /** Create a file in private app storage. Requires no shared-storage permission. */
    public static File record(Context context) throws IOException, JSONException {
        File target = new File(context.getFilesDir(), UUID.randomUUID() + ".aswf");
        JSONObject metadata = new JSONObject()
                .put("kind", "export").put("source", "native").put("title", "Android");
        long ticks = Math.multiplyExact(System.currentTimeMillis(), 10000L);
        Spectrum first = Spectrum.of(ticks, 1000000, 1, 0, 0, new long[]{1, 0, 3, 4, 0},
                                     null, null);
        AswfWriter.write(target.getAbsolutePath(), metadata, 5, 1, null,
                         Collections.singletonList(first));
        return target;
    }

    /** Reuse one input array. Read across a block boundary while recording. */
    public static void recordLive(File target, AswfReader.Consumer visitor) throws IOException {
        String path = target.getAbsolutePath();
        long[] counts = new long[1024];
        try (AswfWriter.WriterSession writer = AswfWriter.createLive(path, counts.length)) {
            for (int i = 0; i < 513; i++) {
                counts[7] = i + 1;
                writer.write(counts, 1000000);
            }
            try (AswfReader snapshot = AswfReader.openLive(path)) {
                snapshot.readSlice(255, 258, visitor);
            }
            writer.complete();
        }
    }

    /** Direct indexed read of a local file, without copying the complete spectrogram. */
    public static Spectrum readLocal(File file, long index) throws IOException {
        try (AswfReader reader = AswfReader.open(file.getAbsolutePath())) {
            return reader.readRow(index);
        }
    }

    /** For a URI returned by ACTION_OPEN_DOCUMENT. A provider may expose only a stream.
     * Copy once to obtain random access. Limit the space used by this example.
     */
    public static void readSelected(Context context, Uri uri, long start, long stop,
                                    long maxBytes, AswfReader.Consumer visitor) throws IOException {
        File cache = File.createTempFile("aswf-", ".aswf", context.getCacheDir());
        try {
            try (InputStream in = context.getContentResolver().openInputStream(uri);
                 java.io.OutputStream out = Files.newOutputStream(cache.toPath())) {
                if (in == null) throw new IOException("Provider returned no stream");
                byte[] buffer = new byte[65536];
                int n;
                while ((n = in.read(buffer)) != -1) {
                    if (n > maxBytes) throw new IOException("Selected file exceeds the cache budget");
                    out.write(buffer, 0, n);
                    maxBytes -= n;
                }
            }
            try (AswfReader reader = AswfReader.open(cache.getAbsolutePath())) {
                reader.readSlice(start, stop, visitor);
            }
        } finally {
            Files.deleteIfExists(cache.toPath());
        }
    }
}
