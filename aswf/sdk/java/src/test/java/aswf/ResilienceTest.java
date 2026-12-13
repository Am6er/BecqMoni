package aswf;

import java.io.File;
import java.io.FileOutputStream;
import java.io.IOException;
import java.nio.charset.StandardCharsets;
import java.nio.file.Files;
import java.nio.file.Path;
import java.util.ArrayList;
import java.util.Collections;
import java.util.HashMap;
import java.util.LinkedHashMap;
import java.util.List;
import java.util.Map;
import java.util.zip.CRC32;

public final class ResilienceTest {
    static int failures = 0, checks = 0, counter = 0;
    interface Action { void run() throws Exception; }

    static void check(String name, boolean ok) {
        System.out.println((ok ? "PASS " : "FAIL ") + name);
        checks++; if (!ok) failures++;
    }
    static void expectIo(String name, Action a) {
        try { a.run(); check(name + " (no exception)", false); }
        catch (IOException e) { check(name, true); }
        catch (Throwable t) { check(name + " (" + t.getClass().getName() + ")", false); }
    }
    static void expectOk(String name, Action a) {
        try { a.run(); check(name, true); }
        catch (Throwable t) { check(name + " (" + t.getClass().getName() + ")", false); }
    }
    static String meta(String extra) { return "{\"kind\":\"export\",\"source\":\"native\"" + extra + "}"; }
    static List<Spectrum> one(long seq) { return Collections.singletonList(Spectrum.of(0L, 1000000L, 1L, seq, 0, new long[]{1,2,3}, null, null)); }
    static long[] three() { return new long[]{1,2,3}; }
    static byte[] f32(float v) { byte[] b = new byte[4]; int x = Float.floatToRawIntBits(v); for (int i=0;i<4;i++) b[i]=(byte)((x>>>(i*8))&0xFF); return b; }
    static byte[] f64x2(double a, double b) { byte[] r = new byte[16]; long la=Double.doubleToRawLongBits(a), lb=Double.doubleToRawLongBits(b); for (int i=0;i<8;i++){r[i]=(byte)((la>>>(i*8))&0xFF); r[8+i]=(byte)((lb>>>(i*8))&0xFF);} return r; }
    static byte[] i64(long v) { byte[] b = new byte[8]; for (int i=0;i<8;i++) b[i]=(byte)((v>>>(i*8))&0xFF); return b; }
    static Map<Integer,byte[]> tlv(int tag, byte[] value) { Map<Integer,byte[]> m = new HashMap<>(); m.put(tag, value); return m; }
    static void putLe(byte[] b, int pos, long v, int n) { for (int i=0;i<n;i++) b[pos+i]=(byte)((v>>>(i*8))&0xFF); }

    static File[] parts(Path target) {
        File dir = target.getParent().toFile();
        String base = target.getFileName().toString();
        File[] files = dir.listFiles(new java.io.FileFilter() {
            @Override
            public boolean accept(File file) {
                String name = file.getName();
                return file.isFile() && name.startsWith(base + ".") && name.endsWith(".part");
            }
        });
        List<File> result = new ArrayList<>();
        if (files != null) {
            for (File f : files) {
                result.add(f);
            }
        }
        return result.toArray(new File[0]);
    }

    static Iterable<Spectrum> twoRows(final java.util.concurrent.Callable<Void> between) {
        return new Iterable<Spectrum>() {
            @Override
            public java.util.Iterator<Spectrum> iterator() {
                final Spectrum first = one(1).get(0);
                final int[] pos = {0};
                return new java.util.Iterator<Spectrum>() {
                    @Override
                    public boolean hasNext() {
                        return pos[0] < 2;
                    }

                    @Override
                    public Spectrum next() {
                        if (pos[0] == 0) {
                            pos[0]++;
                            return first;
                        }
                        pos[0]++;
                        try {
                            between.call();
                        } catch (RuntimeException e) {
                            throw e;
                        } catch (Exception e) {
                            throw new RuntimeException(e);
                        }
                        return one(2).get(0);
                    }
                };
            }
        };
    }
    static void rawFile(Path p, String json, int channels) throws IOException {
        byte[] jb = json.getBytes(StandardCharsets.UTF_8);
        int jl = jb.length;
        byte[] h = new byte[32];
        h[0]='A'; h[1]='S'; h[2]='W'; h[3]='7';
        putLe(h,4,7,2); putLe(h,6,1,2); putLe(h,8,jl,4); putLe(h,12,channels,2);
        h[14]=0; h[15]=0; putLe(h,16,1,4); putLe(h,20,0,4); putLe(h,24,0,4);
        CRC32 c = new CRC32(); c.update(h,0,28); c.update(jb,0,jl); long hc = c.getValue();
        putLe(h,28,hc,4);
        byte[] f = new byte[40];
        f[0]='E'; f[1]='N'; f[2]='D'; f[3]='7';
        putLe(f,4,0,4); putLe(f,8,0,8); putLe(f,16,32L+jl,8); putLe(f,24,0,4); putLe(f,28,hc,4); putLe(f,32,0,4);
        CRC32 fc = new CRC32(); fc.update(f,0,36); putLe(f,36,fc.getValue(),4);
        FileOutputStream fos = new FileOutputStream(p.toFile());
        fos.write(h); fos.write(jb); fos.write(f); fos.close();
    }

    public static void main(String[] args) throws Exception {
        Path dir = Files.createTempDirectory("aswf-resilience");

        // Group 1
        {
            Path p = dir.resolve("c" + (counter++) + ".aswf");
            List<Spectrum> rows = new ArrayList<>();
            rows.add(Spectrum.of(0L, 1000000L, 7L, 0L, 0, new long[]{1, 2, 3}, null, null));
            rows.add(Spectrum.of(0L, 1000000L, 7L, 0L, 0, new long[]{1, 2, 3}, null, null));
            try {
                AswfWriter.write(p.toString(), 3, rows);
                check("1a-args-thrown", false);
            } catch (IllegalArgumentException e) {
                check("1a-args-thrown", true);
                check("1a-no-target", !p.toFile().exists());
                String part = AswfWriter.partialFile(e);
                check("1a-part-kept", part != null && new File(part).exists() && parts(p).length == 1);
                if (part != null) {
                    byte[] d = Files.readAllBytes(new File(part).toPath());
                    int jl = (d[8] & 0xFF) | (d[9] & 0xFF) << 8 | (d[10] & 0xFF) << 16 | ((d[11] & 0xFF) << 24);
                    int off = 32 + jl;
                    check("1a-row7", d[off] == (byte)'R' && d[off + 1] == (byte)'O' && d[off + 2] == (byte)'W' && d[off + 3] == (byte)'7');
                    int sz = (d[off + 4] & 0xFF) | (d[off + 5] & 0xFF) << 8 | (d[off + 6] & 0xFF) << 16 | ((d[off + 7] & 0xFF) << 24);
                    check("1a-row-boundary", d.length == off + sz);
                }
            }
        }
        {
            Path p = dir.resolve("c" + (counter++) + ".aswf");
            String json1 = "{\"x\":{\"value\":1,\"unit\":\"Pa\"}}";
            String json2 = "{\"x\":{\"value\":1,\"unit\":\"kPa\"}}";
            Map<Integer, byte[]> f1 = new HashMap<>();
            f1.put(8, json1.getBytes(StandardCharsets.UTF_8));
            Map<Integer, byte[]> f2 = new HashMap<>();
            f2.put(8, json2.getBytes(StandardCharsets.UTF_8));
            List<Spectrum> rows = new ArrayList<>();
            rows.add(Spectrum.of(0L, 1000000L, 1L, 1L, 0, new long[]{1, 2, 3}, null, f1));
            rows.add(Spectrum.of(0L, 1000000L, 1L, 2L, 0, new long[]{1, 2, 3}, null, f2));
            try {
                AswfWriter.write(p.toString(), 3, rows);
                check("1b-unit-throws", false);
            } catch (IOException e) {
                check("1b-unit-throws", true);
                check("1b-no-target", !p.toFile().exists());
                String part = AswfWriter.partialFile(e);
                check("1b-part-kept", part != null && new File(part).exists());
            }
        }
        {
            Path p = dir.resolve("c" + (counter++) + ".aswf");
            AswfWriter.write(p.toString(), 3, one(1));
            check("1c-target", p.toFile().exists());
            check("1c-no-part", parts(p).length == 0);
            AswfReader r = AswfReader.open(p.toString());
            check("1c-read-one", r.readAll().size() == 1);
            r.close();
        }
        {
            Path p = dir.resolve("c" + (counter++) + ".aswf");
            final long[] good = new long[1];
            try {
                AswfWriter.write(p.toString(), 3, twoRows(() -> {
                    File f = parts(p)[0];
                    good[0] = f.length();
                    byte[] d = Files.readAllBytes(f.toPath());
                    int jl = (d[8] & 0xFF) | (d[9] & 0xFF) << 8 | (d[10] & 0xFF) << 16 | ((d[11] & 0xFF) << 24);
                    int off = 32 + jl;
                    try (FileOutputStream fos = new FileOutputStream(f, true)) {
                        fos.write(d, off, 20);
                    }
                    check("1d-partial-appended", f.length() == good[0] + 20);
                    throw new IOException("simulated disk full");
                }));
                check("1d-thrown", false);
            } catch (RuntimeException e) {
                check("1d-thrown", true);
                check("1d-no-target", !p.toFile().exists());
                String part = AswfWriter.partialFile(e);
                check("1d-truncated", part != null && new File(part).length() == good[0]);
            }
        }
        {
            Path p = dir.resolve("c" + (counter++) + ".aswf");
            try {
                AswfWriter.write(p.toString(), 3, twoRows(() -> {
                    Files.write(p, new byte[]{'x'});
                    return null;
                }));
                check("1e-no-overwrite-throws", false);
            } catch (IOException e) {
                check("1e-no-overwrite-throws", true);
                check("1e-target-untouched", Files.readAllBytes(p).length == 1);
                String part = AswfWriter.partialFile(e);
                check("1e-part-kept", part != null && new File(part).exists());
                if (part != null) {
                    AswfReader r = AswfReader.open(part);
                    check("1e-part-complete", r.readAll().size() == 2);
                    r.close();
                }
            }
        }
        {
            Path p = dir.resolve("c" + (counter++) + ".aswf");
            List<Spectrum> rows = new ArrayList<>();
            rows.add(Spectrum.of(0L, 1000000L, 1L, 1L, 5, new long[]{1, 2, 3}, null, null));
            try {
                AswfWriter.write(p.toString(), 3, rows);
                check("1f-thrown", false);
            } catch (IllegalArgumentException e) {
                check("1f-thrown", true);
                check("1f-nothing-left", !p.toFile().exists() && parts(p).length == 0 && AswfWriter.partialFile(e) == null);
            }
        }
        {
            Path p = dir.resolve("c" + (counter++) + ".aswf");
            Files.write(p, new byte[]{'x'});
            try {
                AswfWriter.write(p.toString(), 3, one(1));
                check("1g-existing-rejected", false);
            } catch (IOException e) {
                check("1g-existing-rejected", true);
                check("1g-untouched", Files.readAllBytes(p).length == 1 && parts(p).length == 0);
            }
        }
        // Group 2
        String j2a = "{'kind':'export','source':'native'}";
        expectIo("2a-writer", () -> AswfWriter.writeRawHeader(dir.resolve("c"+(counter++)+".aswf").toString(), j2a, 3,1,1,0,null,one(1)));
        expectIo("2a-strict", () -> Codec.checkStrictJson(j2a));
        String j2b = "{\"kind\":\"export\",\"source\":\"native\",\"kind\":\"segment\"}";
        expectIo("2b-writer", () -> AswfWriter.writeRawHeader(dir.resolve("c"+(counter++)+".aswf").toString(), j2b, 3,1,1,0,null,one(1)));
        expectIo("2b-strict", () -> Codec.checkStrictJson(j2b));
        String j2c = meta(",\"original\":{\"a\":1,\"a\":2}");
        expectIo("2c-writer", () -> AswfWriter.writeRawHeader(dir.resolve("c"+(counter++)+".aswf").toString(), j2c, 3,1,1,0,null,one(1)));
        expectIo("2c-strict", () -> Codec.checkStrictJson(j2c));
        String j2d = meta(",\"\\u0061\":1,\"\\u0061\":2");
        expectIo("2d-writer", () -> AswfWriter.writeRawHeader(dir.resolve("c"+(counter++)+".aswf").toString(), j2d, 3,1,1,0,null,one(1)));
        expectIo("2d-strict", () -> Codec.checkStrictJson(j2d));
        StringBuilder sb2e = new StringBuilder(meta(",\"x\":"));
        for (int i=0;i<16;i++) sb2e.append('['); sb2e.append('1'); for (int i=0;i<16;i++) sb2e.append(']');
        String j2e = sb2e.toString();
        expectIo("2e-writer", () -> AswfWriter.writeRawHeader(dir.resolve("c"+(counter++)+".aswf").toString(), j2e, 3,1,1,0,null,one(1)));
        expectIo("2e-strict", () -> Codec.checkStrictJson(j2e));
        String j2f = meta(",\"title\":\"\\ud800\"");
        expectIo("2f-writer", () -> AswfWriter.writeRawHeader(dir.resolve("c"+(counter++)+".aswf").toString(), j2f, 3,1,1,0,null,one(1)));
        expectIo("2f-strict", () -> Codec.checkStrictJson(j2f));
        String j2g = "{\"kind\":\"export\",\"source\":\"native\",}";
        expectIo("2g-writer", () -> AswfWriter.writeRawHeader(dir.resolve("c"+(counter++)+".aswf").toString(), j2g, 3,1,1,0,null,one(1)));
        expectIo("2g-strict", () -> Codec.checkStrictJson(j2g));
        StringBuilder sb2h = new StringBuilder(meta(",\"x\":"));
        for (int i=0;i<100000;i++) sb2h.append('['); for (int i=0;i<100000;i++) sb2h.append(']');
        String j2h = sb2h.toString();
        expectIo("2h-writer", () -> AswfWriter.writeRawHeader(dir.resolve("c"+(counter++)+".aswf").toString(), j2h, 3,1,1,0,null,one(1)));
        expectIo("2h-strict", () -> Codec.checkStrictJson(j2h));
        StringBuilder sb2p = new StringBuilder(meta(",\"x\":"));
        for (int i=0;i<15;i++) sb2p.append('['); sb2p.append('1'); for (int i=0;i<15;i++) sb2p.append(']');
        expectOk("2p-depth-16-ok", () -> Codec.checkStrictJson(sb2p.toString()));
        expectOk("2q-big-numbers-ok", () -> Codec.checkStrictJson(meta(",\"org.example.big\":1e400,\"org.example.n\":9007199254740993")));
        expectOk("2r-escaped-pair-ok", () -> Codec.checkStrictJson(meta(",\"title\":\"\\ud83d\\ude00\"")));
        expectIo("2x-reader-a", () -> { rawFile(dir.resolve("c"+(counter++)+".aswf"), j2a, 3); AswfReader.open(dir.resolve("c"+(counter-1)+".aswf").toString()).close(); });
        expectIo("2x-reader-b", () -> { rawFile(dir.resolve("c"+(counter++)+".aswf"), j2b, 3); AswfReader.open(dir.resolve("c"+(counter-1)+".aswf").toString()).close(); });
        expectIo("2x-reader-e", () -> { rawFile(dir.resolve("c"+(counter++)+".aswf"), j2e, 3); AswfReader.open(dir.resolve("c"+(counter-1)+".aswf").toString()).close(); });
        {
            Path p = dir.resolve("c" + (counter++) + ".aswf");
            rawFile(p, meta(""), 3);
            expectOk("2s-reader-ok", () -> { AswfReader r = AswfReader.open(p.toString()); check("2s-rowcount", r.rowCount() == 0); r.close(); });
        }

        // Group 3
        String[] keys = {"x","01","0","255","1000","-1","1.0"," 1","+1"};
        for (String k : keys) {
            String j = meta(",\"grids\":{\"" + k + "\":{\"channels\":2}}");
            expectIo("3-writer-key-" + k, () -> AswfWriter.writeRawHeader(dir.resolve("c"+(counter++)+".aswf").toString(), j, 3,1,1,0,null,one(1)));
            Path rp = dir.resolve("c" + (counter++) + ".aswf");
            rawFile(rp, j, 3);
            expectIo("3-reader-key-" + k, () -> AswfReader.open(rp.toString()).close());
        }
        {
            String j = "{\"kind\":\"export\",\"source\":\"native\",\"grids\":{\"1\":{\"channels\":2},\"254\":{\"channels\":5}}}";
            Path p = dir.resolve("c" + (counter++) + ".aswf");
            rawFile(p, j, 3);
            expectOk("3p-key-1-ok", () -> { AswfReader r = AswfReader.open(p.toString()); r.close(); });
        }

        // Group 4
        expectIo("4a-dose-negative", () -> AswfWriter.writeRawHeader(dir.resolve("c"+(counter++)+".aswf").toString(), meta(""), 3,1,1,0,null, Collections.singletonList(Spectrum.of(0L,1000000L,1L,1L,0,three(),null,tlv(2,f32(-1.0f))))));
        expectIo("4b-temp-nan", () -> AswfWriter.writeRawHeader(dir.resolve("c"+(counter++)+".aswf").toString(), meta(""), 3,1,1,0,null, Collections.singletonList(Spectrum.of(0L,1000000L,1L,1L,0,three(),null,tlv(3,f32(Float.NaN))))));
        expectIo("4c-dose-inf", () -> AswfWriter.writeRawHeader(dir.resolve("c"+(counter++)+".aswf").toString(), meta(""), 3,1,1,0,null, Collections.singletonList(Spectrum.of(0L,1000000L,1L,1L,0,three(),null,tlv(2,f32(Float.POSITIVE_INFINITY))))));
        expectIo("4d-gps-lat-91", () -> AswfWriter.writeRawHeader(dir.resolve("c"+(counter++)+".aswf").toString(), meta(""), 3,1,1,0,null, Collections.singletonList(Spectrum.of(0L,1000000L,1L,1L,0,three(),null,tlv(1,f64x2(91.0,10.0))))));
        expectIo("4e-gps-lon-181", () -> AswfWriter.writeRawHeader(dir.resolve("c"+(counter++)+".aswf").toString(), meta(""), 3,1,1,0,null, Collections.singletonList(Spectrum.of(0L,1000000L,1L,1L,0,three(),null,tlv(1,f64x2(10.0,181.0))))));
        expectIo("4f-gps-nan", () -> AswfWriter.writeRawHeader(dir.resolve("c"+(counter++)+".aswf").toString(), meta(""), 3,1,1,0,null, Collections.singletonList(Spectrum.of(0L,1000000L,1L,1L,0,three(),null,tlv(1,f64x2(Double.NaN,0.0))))));
        expectIo("4g-start-min", () -> AswfWriter.writeRawHeader(dir.resolve("c"+(counter++)+".aswf").toString(), meta(""), 3,1,1,0,null, Collections.singletonList(Spectrum.of(0L,1000000L,1L,1L,0,three(),null,tlv(5,i64(Long.MIN_VALUE))))));
        expectIo("4h-tlv6-on-native", () -> AswfWriter.writeRawHeader(dir.resolve("c"+(counter++)+".aswf").toString(), meta(""), 3,1,1,0,null, Collections.singletonList(Spectrum.of(0L,1000000L,1L,1L,0,three(),null,tlv(6,new byte[20])))));
        String aswf6 = "{\"kind\":\"export\",\"source\":\"aswf6\"}";
        expectIo("4i-aswf6-missing", () -> AswfWriter.writeRawHeader(dir.resolve("c"+(counter++)+".aswf").toString(), aswf6, 3,1,1,0,null, Collections.singletonList(Spectrum.of(0L,1000000L,1L,1L,0,three(),null,null))));
        {
            Map<Integer,byte[]> f = new LinkedHashMap<>(); f.put(4,new byte[8]); f.put(6,new byte[20]); f.put(1,f64x2(1.0,1.0));
            expectIo("4j-aswf6-with-gps", () -> AswfWriter.writeRawHeader(dir.resolve("c"+(counter++)+".aswf").toString(), aswf6, 3,1,1,0,null, Collections.singletonList(Spectrum.of(0L,1000000L,1L,1L,0,three(),null,f))));
        }
        {
            Map<Integer,byte[]> f = new LinkedHashMap<>(); f.put(1,f64x2(45.0,-100.0)); f.put(2,f32(0.25f)); f.put(3,f32(-5.5f)); f.put(5,i64(0L));
            Path p = dir.resolve("c" + (counter++) + ".aswf");
            expectOk("4p-valid-values", () -> AswfWriter.writeRawHeader(p.toString(), meta(""), 3,1,1,0,null, Collections.singletonList(Spectrum.of(0L,1000000L,1L,1L,0,three(),null,f))));
            AswfReader r = AswfReader.open(p.toString()); check("4p-read", r.readAll().size()==1); r.close();
        }
        {
            Map<Integer,byte[]> f = new LinkedHashMap<>(); f.put(1,f64x2(90.0,-180.0)); f.put(2,f32(0.0f)); f.put(5,i64(Long.MIN_VALUE+1));
            Path p = dir.resolve("c" + (counter++) + ".aswf");
            expectOk("4q-boundaries", () -> AswfWriter.writeRawHeader(p.toString(), meta(""), 3,1,1,0,null, Collections.singletonList(Spectrum.of(0L,1000000L,1L,1L,0,three(),null,f))));
            AswfReader r = AswfReader.open(p.toString()); check("4q-read", r.readAll().size()==1); r.close();
        }
        {
            Map<Integer,byte[]> f = new LinkedHashMap<>(); f.put(4,new byte[8]); f.put(6,new byte[20]);
            Path p = dir.resolve("c" + (counter++) + ".aswf");
            expectOk("4r-aswf6-ok", () -> AswfWriter.writeRawHeader(p.toString(), aswf6, 3,1,1,0,null, Collections.singletonList(Spectrum.of(0L,1000000L,1L,1L,0,three(),null,f))));
            AswfReader r = AswfReader.open(p.toString()); check("4r-read", r.readAll().size()==1); r.close();
        }

        System.out.println("dir=" + dir);
        System.out.println("checks=" + checks + " failures=" + failures);
        System.exit(failures == 0 ? 0 : 1);
    }
}
