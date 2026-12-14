package aswf;

import java.io.File;
import java.io.FileOutputStream;
import java.io.IOException;
import java.nio.ByteBuffer;
import java.nio.MappedByteBuffer;
import java.nio.channels.FileChannel;
import java.nio.channels.FileLock;
import java.nio.channels.ReadableByteChannel;
import java.nio.channels.WritableByteChannel;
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
        catch (Throwable t) { check(name + " (" + t.getClass().getName() + ": " + t.getMessage() + ")", false); }
    }
    static void expectOk(String name, Action a) {
        try { a.run(); check(name, true); }
        catch (Throwable t) { check(name + " (" + t.getClass().getName() + ": " + t.getMessage() + ")", false); }
    }
    static String meta(String extra) { return "{\"kind\":\"export\",\"source\":\"native\"" + extra + "}"; }
    static List<Spectrum> one(long seq) { return Collections.singletonList(Spectrum.of(0L, 1000000L, 1L, seq, 0, new long[]{1,2,3}, null, null)); }
    static long[] three() { return new long[]{1,2,3}; }
    static byte[] f32(float v) { byte[] b = new byte[4]; int x = Float.floatToRawIntBits(v); for (int i=0;i<4;i++) b[i]=(byte)((x>>>(i*8))&0xFF); return b; }
    static byte[] f64x2(double a, double b) { byte[] r = new byte[16]; long la=Double.doubleToRawLongBits(a), lb=Double.doubleToRawLongBits(b); for (int i=0;i<8;i++){r[i]=(byte)((la>>>(i*8))&0xFF); r[8+i]=(byte)((lb>>>(i*8))&0xFF);} return r; }
    static byte[] i64(long v) { byte[] b = new byte[8]; for (int i=0;i<8;i++) b[i]=(byte)((v>>>(i*8))&0xFF); return b; }
    static Map<Integer,byte[]> tlv(int tag, byte[] value) { Map<Integer,byte[]> m = new HashMap<>(); m.put(tag, value); return m; }
    static void putLe(byte[] b, int pos, long v, int n) { for (int i=0;i<n;i++) b[pos+i]=(byte)((v>>>(i*8))&0xFF); }
    static long u32(byte[] b, int p) { return (b[p]&255L)|((b[p+1]&255L)<<8)|((b[p+2]&255L)<<16)|((b[p+3]&255L)<<24); }
    static int prefixRows(Path p) throws IOException {
        byte[] b=Files.readAllBytes(p);
        if(b.length<32 || b[0]!='A'||b[1]!='S'||b[2]!='W'||b[3]!='7') return -1;
        int n=(b[12]&255)|((b[13]&255)<<8); if(n==0)n=65536;
        int base=b[14]&255; long at=32+u32(b,8)+(long)n*4*base; int rows=0;
        while(at<b.length){
            if(at+48>b.length || b[(int)at]!='R'||b[(int)at+1]!='O'||b[(int)at+2]!='W'||b[(int)at+3]!='7')return -1;
            long size=u32(b,(int)at+4); if(size<48||at+size>b.length)return -1;
            CRC32 c=new CRC32(); c.update(b,(int)at,(int)size-4);
            if(c.getValue()!=u32(b,(int)(at+size-4)))return -1;
            rows++; at+=size;
        }
        return rows;
    }
    static boolean onlyAswfFiles(Path dir) throws IOException {
        try(java.util.stream.Stream<Path> paths=Files.list(dir)) {
            return paths.allMatch(p -> p.getFileName().toString().endsWith(".aswf"));
        }
    }
    static long entryCount(Path dir) throws IOException {
        try(java.util.stream.Stream<Path> paths=Files.list(dir)) { return paths.count(); }
    }

    // Forward only the operations used by WriterSession. Fail after a real
    // partial write to exercise truncation, including on Android's FileChannel.
    static final class InterruptedChannel extends FileChannel {
        final FileChannel real;
        boolean armed;
        int failForce;
        InterruptedChannel(FileChannel real) { this.real = real; }
        public int write(ByteBuffer b) throws IOException {
            if (!armed) return real.write(b);
            armed = false;
            b.limit(b.position() + 3);
            while (b.hasRemaining()) real.write(b);
            throw new IOException("injected partial write");
        }
        public long position() throws IOException { return real.position(); }
        public FileChannel position(long p) throws IOException { real.position(p); return this; }
        public long size() throws IOException { return real.size(); }
        public FileChannel truncate(long p) throws IOException { real.truncate(p); return this; }
        public void force(boolean meta) throws IOException {
            if (failForce > 0 && --failForce == 0) throw new IOException("injected force failure");
            real.force(meta);
        }
        protected void implCloseChannel() throws IOException { real.close(); }
        public int read(ByteBuffer b) { throw new UnsupportedOperationException(); }
        public int read(ByteBuffer b, long p) { throw new UnsupportedOperationException(); }
        public long read(ByteBuffer[] b, int i, int n) { throw new UnsupportedOperationException(); }
        public int write(ByteBuffer b, long p) { throw new UnsupportedOperationException(); }
        public long write(ByteBuffer[] b, int i, int n) { throw new UnsupportedOperationException(); }
        public long transferTo(long p, long n, WritableByteChannel c) { throw new UnsupportedOperationException(); }
        public long transferFrom(ReadableByteChannel c, long p, long n) { throw new UnsupportedOperationException(); }
        public MappedByteBuffer map(MapMode m, long p, long n) { throw new UnsupportedOperationException(); }
        public FileLock lock(long p, long n, boolean s) { throw new UnsupportedOperationException(); }
        public FileLock tryLock(long p, long n, boolean s) { throw new UnsupportedOperationException(); }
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

    static int probeWriterLock(Path p) throws Exception {
        boolean android = "Dalvik".equals(System.getProperty("java.vm.name"));
        String vm = android ? "dalvikvm" : System.getProperty("java.home") + "/bin/java";
        String cp = android ? "app.jar" : System.getProperty("java.class.path");
        Process process = new ProcessBuilder(vm, "-cp", cp, "aswf.ResilienceTest",
            "lock", p.toAbsolutePath().toString()).inheritIO().start();
        if (!process.waitFor(20, java.util.concurrent.TimeUnit.SECONDS)) {
            process.destroy();
            throw new IOException("lock probe timeout");
        }
        return process.exitValue();
    }

    public static void main(String[] args) throws Exception {
        if (args.length == 2 && "lock".equals(args[0])) {
            try (java.io.RandomAccessFile f = new java.io.RandomAccessFile(args[1], "rw")) {
                if (f.getChannel().tryLock(1L << 62, 1, false) == null) System.exit(23);
            }
            return;
        }
        Path dir = Files.createTempDirectory("aswf-resilience");
        try {
        run(dir);
        } finally {
            try (java.util.stream.Stream<Path> paths = Files.walk(dir)) {
                paths.sorted(java.util.Comparator.reverseOrder()).forEach(p -> {
                    try { Files.deleteIfExists(p); } catch (IOException e) { throw new RuntimeException(e); }
                });
            }
        }
    }

    static void run(Path dir) throws Exception {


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
                check("1a-target-kept", p.toFile().exists());
                check("1a-single-file", entryCount(dir) == 1);
                check("1a-prefix-readable", prefixRows(p) == 1);
                check("1a-single-aswf-files", onlyAswfFiles(dir));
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
                check("1b-target-kept", p.toFile().exists());
                check("1b-prefix-readable", prefixRows(p) == 1);
                check("1b-single-aswf-files", onlyAswfFiles(dir));
            }
        }
        {
            Path p = dir.resolve("c" + (counter++) + ".aswf");
            AswfWriter.write(p.toString(), 3, one(1));
            check("1c-target", p.toFile().exists());
            check("1c-single-aswf-files", onlyAswfFiles(dir));
            AswfReader r = AswfReader.open(p.toString());
            check("1c-read-one", r.readAll().size() == 1);
            r.close();
        }
        {
            Path p = dir.resolve("c" + (counter++) + ".aswf");
            final long[] good = new long[1];
            try {
                AswfWriter.write(p.toString(), 3, twoRows(() -> {
                    throw new IOException("simulated disk full");
                }));
                check("1d-thrown", false);
            } catch (RuntimeException e) {
                check("1d-thrown", true);
                check("1d-target-kept", p.toFile().exists());
                check("1d-prefix-readable", prefixRows(p) == 1);
                check("1d-single-aswf-files", onlyAswfFiles(dir));
            }
        }
        {
            Path p = dir.resolve("c" + (counter++) + ".aswf");
            Files.write(p, new byte[]{'x'});
            try {
                AswfWriter.write(p.toString(), 3, twoRows(() -> {
                    return null;
                }));
                check("1e-no-overwrite-throws", false);
            } catch (IOException e) {
                check("1e-no-overwrite-throws", true);
                check("1e-target-untouched", Files.readAllBytes(p).length == 1);
                check("1e-single-aswf-files", onlyAswfFiles(dir));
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
                check("1f-empty-file-retained", p.toFile().exists());
                check("1f-empty-prefix", prefixRows(p) == 0);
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
                check("1g-untouched", Files.readAllBytes(p).length == 1 && onlyAswfFiles(dir));
            }
        }
        {
            Path p = dir.resolve("c" + (counter++) + ".aswf");
            try (AswfWriter.WriterSession writer = AswfWriter.open(p.toString(), 3)) {
                writer.write(one(1).get(0));
                try { writer.write(one(1).get(0)); check("1h-duplicate-retry", false); }
                catch (IllegalArgumentException e) { check("1h-duplicate-retry", true); }
                writer.write(one(2).get(0));
                writer.complete();
            }
            AswfReader r = AswfReader.open(p.toString());
            check("1h-retry-preserved-rows", r.readAll().size() == 2);
            r.close();
            check("1h-single-aswf-files", onlyAswfFiles(dir));
        }
        {
            Path p = dir.resolve("c" + (counter++) + ".aswf");
            String broken = meta(",\"title\":\"" + (char)0xd800 + "\"");
            expectIo("1i-unpaired-surrogate", () -> AswfWriter.writeRawHeader(
                p.toString(), broken, 3, 1, 1, 0, null, one(1)));
            check("1i-no-target", !Files.exists(p));
            String declared = meta(",\"fields\":{\"16384\":\"org.example.t.v1\"}");
            byte[] data = "{\"org.example.t.v1\":{\"value\":1,\"unit\":\"C\"}}".getBytes(StandardCharsets.UTF_8);
            try (AswfWriter.WriterSession writer = AswfWriter.openRawHeader(
                    p.toString(), declared, 3, 1, 1, 0, null)) {
                Spectrum bad = Spectrum.of(0L, 1000000L, 1L, 1L, 0, three(), null, tlv(8, data));
                expectIo("1i-declared-sensor", () -> writer.write(bad));
                writer.write(one(1).get(0));
                writer.complete();
            }
            try (AswfReader r = AswfReader.open(p.toString())) {
                check("1i-sensor-retry", r.readAll().size() == 1);
            }
        }
        {
            Path p = dir.resolve("c" + (counter++) + ".aswf");
            try (AswfWriter.WriterSession writer = AswfWriter.open(p.toString(), 3)) {
                java.lang.reflect.Field field = writer.getClass().getDeclaredField("out");
                field.setAccessible(true);
                InterruptedChannel channel = new InterruptedChannel((FileChannel)field.get(writer));
                field.set(writer, channel);
                writer.write(one(1).get(0));
                channel.armed = true;
                expectIo("1j-partial-row", () -> writer.write(one(2).get(0)));
                check("1j-rollback-row", !channel.armed && prefixRows(p) == 1);
                writer.write(one(2).get(0));
                channel.armed = true;
                expectIo("1j-partial-index", writer::complete);
                check("1j-rollback-index", !channel.armed && prefixRows(p) == 2);
                writer.complete();
            }
            try (AswfReader r = AswfReader.open(p.toString())) {
                check("1j-complete-retry", r.readAll().size() == 2);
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
        String baseDepth = meta(",\"x\":");
        baseDepth = baseDepth.substring(0, baseDepth.length() - 1);
        StringBuilder sb2e = new StringBuilder(baseDepth);
        for (int i=0;i<16;i++) sb2e.append('['); sb2e.append('1'); for (int i=0;i<16;i++) sb2e.append(']'); sb2e.append('}');
        String j2e = sb2e.toString();
        expectIo("2e-writer", () -> AswfWriter.writeRawHeader(dir.resolve("c"+(counter++)+".aswf").toString(), j2e, 3,1,1,0,null,one(1)));
        expectIo("2e-strict", () -> Codec.checkStrictJson(j2e));
        String j2f = meta(",\"title\":\"\\ud800\"");
        expectIo("2f-writer", () -> AswfWriter.writeRawHeader(dir.resolve("c"+(counter++)+".aswf").toString(), j2f, 3,1,1,0,null,one(1)));
        expectIo("2f-strict", () -> Codec.checkStrictJson(j2f));
        String j2g = "{\"kind\":\"export\",\"source\":\"native\",}";
        expectIo("2g-writer", () -> AswfWriter.writeRawHeader(dir.resolve("c"+(counter++)+".aswf").toString(), j2g, 3,1,1,0,null,one(1)));
        expectIo("2g-strict", () -> Codec.checkStrictJson(j2g));
        StringBuilder sb2h = new StringBuilder(baseDepth);
        for (int i=0;i<100000;i++) sb2h.append('['); for (int i=0;i<100000;i++) sb2h.append(']'); sb2h.append('}');
        String j2h = sb2h.toString();
        expectIo("2h-writer", () -> AswfWriter.writeRawHeader(dir.resolve("c"+(counter++)+".aswf").toString(), j2h, 3,1,1,0,null,one(1)));
        expectIo("2h-strict", () -> Codec.checkStrictJson(j2h));
        StringBuilder sb2p = new StringBuilder(baseDepth);
        for (int i=0;i<15;i++) sb2p.append('['); sb2p.append('1'); for (int i=0;i<15;i++) sb2p.append(']'); sb2p.append('}');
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

        // Live writer publishes two CKP7 slots after the header baseline.
        {
            Path p = dir.resolve("c" + (counter++) + ".aswf");
            try (AswfWriter.WriterSession w = AswfWriter.createLive(p.toString(), 3)) {
                w.write(Spectrum.of(new long[]{1, 2, 3}, 1000000, 0));
                check("live-row-count", w.rowCount() == 1);
                w.complete();
            }
            byte[] b = Files.readAllBytes(p);
            int meta = (int) u32(b, 8);
            int slot = 32 + meta;
            check("live-header-v4-mask15", (b[6] & 255) == 4 && u32(b, 16) == 15);
            check("live-checkpoint-slots", b[slot] == 'C' && b[slot + 48] == 'C'
                && b[slot + 4] == 0 && b[slot + 48 + 4] == 1
                && u32(b, slot + 48 + 44) == crc32(b, slot + 48, 44));
            try (AswfReader r = AswfReader.openLive(p.toString())) {
                check("live-snapshot-count", r.rowCount() == 1);
                check("live-snapshot-complete", r.isComplete());
                check("live-snapshot-read", r.readRow(0).counts[2] == 3);
            }
            byte[] beforeResume = Files.readAllBytes(p);
            try (AswfWriter.WriterSession w = AswfWriter.resume(p.toString())) {
                check("live-resume-count", w.rowCount() == 1);
                try (AswfReader r = AswfReader.openLive(p.toString())) {
                    check("live-read-during-write", r.readRow(0).counts[2] == 3);
                }
                expectIo("live-second-writer", () -> {
                    try (AswfWriter.WriterSession ignored = AswfWriter.recover(p.toString())) { }
                });
                check("live-lock-after-read", probeWriterLock(p) == 23);
                w.complete();
            }
            check("live-lock-after-release", probeWriterLock(p) == 0);
            check("live-resume-byte-identical", java.util.Arrays.equals(beforeResume, Files.readAllBytes(p)));
            try (AswfReader r = AswfReader.open(p.toString())) {
                check("live-strict-open", r.rowCount() == 1 && r.isComplete());
            }
            // Model a torn row after Resume has durably reopened the closed file.
            try (AswfWriter.WriterSession w = AswfWriter.resume(p.toString())) {
                w.write(Spectrum.of(new long[]{4, 5, 6}, 1000000, 1));
            }
            Files.write(p, new byte[] {'R', 'O'}, java.nio.file.StandardOpenOption.APPEND);
            try (AswfWriter.WriterSession w = AswfWriter.recover(p.toString())) {
                check("live-recover-count", w.rowCount() == 2 && w.incompleteTailBytes() == 2);
                try (AswfReader r = AswfReader.openLive(p.toString())) {
                    check("live-torn-tail", !r.isComplete() && r.incompleteTailBytes() == 2);
                }
                w.write(Spectrum.of(new long[]{7, 8, 9}, 1000000, 2));
                w.complete();
            }
            try (AswfReader r = AswfReader.openLive(p.toString())) {
                check("live-recover-truncated-tail", r.rowCount() == 3 && r.readRow(2).counts[2] == 9);
            }
        }
        {
            Path p = dir.resolve("c" + (counter++) + ".aswf");
            try (AswfWriter.WriterSession w = AswfWriter.createLive(p.toString(), 3)) {
                for (int i = 0; i < 513; i++) w.write(Spectrum.of(new long[] {i, 2, 3}, 1000000, i));
                w.complete();
            }
            AswfReader snapshot = AswfReader.openLive(p.toString());
            byte[] bytes = Files.readAllBytes(p);
            long at = 32 + u32(bytes, 8) + 96;
            check("live-block-offset", bytes[(int) at] == 'B' && bytes[(int) at + 1] == 'L'
                && bytes[(int) at + 2] == 'K' && bytes[(int) at + 3] == '7');
            at += 32;
            for (int i = 0; i < 256; i++) at += u32(bytes, (int) at + 4);
            long block1 = at;
            at += 32 + u32(bytes, (int)at + 36);
            for (int i = 0; i < 256; i++) at += u32(bytes, (int) at + 4);
            long block2 = at;
            try (java.io.RandomAccessFile f = new java.io.RandomAccessFile(p.toFile(), "rw")) {
                byte[] h = new byte[32]; f.seek(block2); f.readFully(h);
                putLe(h, 20, block1, 8); putLe(h, 28, crc32(h, 0, 28), 4);
                f.seek(block2); f.write(h);
            }
            expectIo("live-skip-corruption-readall", () -> snapshot.readAll(row -> { }));
            snapshot.close();
            expectIo("live-skip-corruption-recover", () -> {
                try (AswfWriter.WriterSession ignored = AswfWriter.recover(p.toString())) { }
            });
        }

        {
            Path p = dir.resolve("c" + (counter++) + ".aswf");
            byte[] header;
            try (AswfWriter.WriterSession w = AswfWriter.createLive(p.toString(), 3)) {
                header = Files.readAllBytes(p);
                for (int i = 0; i < 1025; ++i)
                    w.write(Spectrum.of(new long[] {i, 2, 3}, 1000000, i));
            }
            byte[] bytes = Files.readAllBytes(p);
            System.arraycopy(header, 0, bytes, 0, header.length);
            Files.write(p, bytes);
            Files.write(p, new byte[] {'R', 'O'}, java.nio.file.StandardOpenOption.APPEND);
            try (AswfWriter.WriterSession w = AswfWriter.recover(p.toString())) {
                check("long-tail-recovery", w.rowCount() == 1025 && w.incompleteTailBytes() == 2);
                w.write(Spectrum.of(new long[] {1025, 2, 3}, 1000000, 1025));
                w.complete();
            }
            try (AswfReader r = AswfReader.open(p.toString())) {
                check("long-tail-append", r.rowCount() == 1026 && r.readRow(1024).counts[0] == 1024
                    && r.readRow(1025).counts[0] == 1025);
            }
            bytes[bytes.length - 1] ^= 1;
            Files.write(p, bytes);
            expectIo("long-tail-bad-crc", () -> {
                try (AswfWriter.WriterSession ignored = AswfWriter.recover(p.toString())) { }
            });
            check("long-tail-bad-crc-unchanged", java.util.Arrays.equals(bytes, Files.readAllBytes(p)));
            bytes[bytes.length - 1] ^= 1;
            int last = bytes.length - 48;
            while (last >= header.length && u32(bytes, last) != 0x37574f52L) --last;
            if (last < header.length) throw new AssertionError("last row missing");
            bytes[last + 4] ^= 128;
            byte[] ambiguous = java.util.Arrays.copyOf(bytes, bytes.length + 1);
            ambiguous[bytes.length] = 'R';
            Files.write(p, ambiguous);
            expectIo("long-tail-bad-length", () -> {
                try (AswfWriter.WriterSession ignored = AswfWriter.recover(p.toString())) { }
            });
            check("long-tail-bad-length-unchanged", java.util.Arrays.equals(ambiguous, Files.readAllBytes(p)));
        }

        expectOk("g64-optimized-roundtrip-all-tail-sizes", () -> {
            long[] maxima = {1, 3, 15, 255, 65535, 0xffffffffL};
            Codec.RowEncoder encoder = new Codec.RowEncoder();
            for (int tail = 1; tail <= 64; tail++) for (long max : maxima) {
                long[] counts = new long[256 + tail];
                for (int j = 0; j < 8; j++) counts[j * 9] = j + 1;
                for (int j = 0; j < 9; j++) counts[64 + j * 7] = 65536 + j;
                for (int j = 0; j < tail; j++) counts[256 + j] = max - (j % 2);
                int end = encoder.encode(counts, 44, 4);
                long[] decoded = Codec.decode(encoder.code, encoder.buffer, 44, end, counts.length);
                if (!java.util.Arrays.equals(counts, decoded)) throw new AssertionError("G64 mismatch tail=" + tail + " max=" + max);
            }
        });

        expectOk("live-nested-read-and-reused-buffers", () -> {
            Path p = dir.resolve("nested.aswf");
            try (AswfWriter.WriterSession w = AswfWriter.createLive(p.toString(), 1033)) {
                long[] counts = new long[1033];
                for (int i = 0; i < 260; ++i) {
                    java.util.Arrays.fill(counts, i == 2 ? 0xffffffffL : i);
                    w.write(counts, 1000000);
                }
                w.complete();
            }
            try (AswfReader r = AswfReader.openLive(p.toString())) {
                Spectrum[] rows = new Spectrum[3];
                r.readSlice(1, 4, row -> {
                    rows[(int) row.index - 1] = row;
                    if (r.readRow(259).counts[7] != 259) throw new AssertionError("nested read");
                });
                if (rows[0].counts[0] != 1 || rows[1].counts[0] != 0xffffffffL || rows[2].counts[0] != 3)
                    throw new AssertionError("reused row data");
            }
        });

        expectOk("writer-simple-overload-auto-identities", () -> {
            Path p = dir.resolve("c" + (counter++) + ".aswf");
            try (AswfWriter.WriterSession w = AswfWriter.open(p.toString(), 3)) {
                long[] counts = {2, 0, 4};
                w.write(counts, 1000);
                counts[0] = 9;
                w.write(new long[] {3, 5, 7}, 2000);
                w.complete();
            }
            try (AswfReader r = AswfReader.open(p.toString())) {
                check("writer-simple-overload-data", r.readRow(0).counts[0] == 2 && r.readRow(1).counts[0] == 3);
                check("writer-simple-overload-identities", r.readRow(0).session == 1 && r.readRow(0).sequence == 0
                    && r.readRow(1).session == 1 && r.readRow(1).sequence == 1
                    && r.readRow(0).endTicks == Long.MIN_VALUE);
            }
            Path livePath = dir.resolve("c" + (counter++) + ".aswf");
            try (AswfWriter.WriterSession w = AswfWriter.createLive(livePath.toString(), 3)) {
                w.write(new long[] {1, 2, 3}, 1000);
                w.complete();
            }
            try (AswfWriter.WriterSession w = AswfWriter.resume(livePath.toString())) {
                w.write(new long[] {4, 5, 6}, 1000);
                w.complete();
            }
            try (AswfReader r = AswfReader.openLive(livePath.toString())) {
                check("writer-simple-overload-resume-identity", r.rowCount() == 2
                    && r.readRow(0).session == 1 && r.readRow(0).sequence == 0
                    && r.readRow(1).session == 1 && r.readRow(1).sequence == 1);
            }
        });

        expectOk("checkpoint-force-failure", () -> {
            Path p = dir.resolve("force31.aswf");
            try (AswfWriter.WriterSession w = AswfWriter.createAppendOnly(p.toString(), 3)) {
                for (int i = 0; i < 255; ++i) w.write(new long[] {1, 0, 0}, 1000);
                java.lang.reflect.Field field = w.getClass().getDeclaredField("out");
                field.setAccessible(true);
                InterruptedChannel channel = new InterruptedChannel((FileChannel)field.get(w));
                field.set(w, channel);
                channel.failForce = 3;  // row, pre-publication, then the CKP7 itself
                expectIo("failed-CKP7-force", () -> w.write(new long[] {1, 0, 0}, 1000));
                if (channel.failForce != 0 || w.rowCount() != 256 || w.confirmedRowCount() != 0)
                    throw new AssertionError("unsynced checkpoint reported durable");
                expectIo("no-write-after-force-failure", () -> w.write(new long[] {1, 0, 0}, 1000));
            }
        });
        expectOk("mask15-checkpoint-count", () -> {
            Path p = dir.resolve("confirmed15.aswf");
            try (AswfWriter.WriterSession w = AswfWriter.createLive(p.toString(), 3)) {
                w.write(new long[] {1, 0, 0}, 1000);
                if (w.confirmedRowCount() != 0) throw new AssertionError("early confirmation");
                w.complete();
                if (w.confirmedRowCount() != 1) throw new AssertionError("missing confirmation");
            }
        });

        expectOk("append-only-create-close-resume", () -> {
            Path p = dir.resolve("append-only.aswf");
            try (AswfWriter.WriterSession w = AswfWriter.createAppendOnly(p.toString(), 3)) {
                for (int i = 0; i < 257; i++) w.write(new long[] {i, 2, 3}, 1000);
                if (w.rowCount() != 257 || w.confirmedRowCount() != 256 || w.ambiguousTail())
                    throw new AssertionError("writer checkpoint status");
                w.complete();
            }
            byte[] original = Files.readAllBytes(p);
            if (u32(original, 16) != 31) throw new AssertionError("mask");
            String json = new String(original, 32, (int)u32(original, 8), StandardCharsets.UTF_8);
            org.json.JSONObject metadata = new org.json.JSONObject(json);
            String recordId = metadata.getString("record_id");
            if (!recordId.matches("[0-9a-f]{32}")) throw new AssertionError("record_id");
            try (AswfReader r = AswfReader.openLive(p.toString())) {
                if (!r.isComplete() || r.rowCount() != 257 || r.confirmedRowCount() != 257 || r.ambiguousTail())
                    throw new AssertionError("closed reader status complete=" + r.isComplete() + " rows=" + r.rowCount()
                        + " confirmed=" + r.confirmedRowCount() + " ambiguous=" + r.ambiguousTail());
                if (r.readRow(256).counts[0] != 256) throw new AssertionError("last row");
            }
            try (AswfWriter.WriterSession w = AswfWriter.resume(p.toString())) {
                w.write(new long[] {257, 2, 3}, 1000);
                w.complete();
            }
            byte[] resumed = Files.readAllBytes(p);
            if (resumed.length <= original.length) throw new AssertionError("no appended bytes");
            for (int i = 0; i < original.length; i++) if (original[i] != resumed[i])
                throw new AssertionError("prefix changed at " + i);
            try (AswfReader r = AswfReader.open(p.toString())) {
                if (!r.isComplete() || r.rowCount() != 258 || !recordId.equals(r.metadata().getString("record_id")))
                    throw new AssertionError("resumed closed file");
            }
        });

        expectOk("append-only-recover-after-close-tail", () -> {
            Path p = dir.resolve("append-tail.aswf");
            try (AswfWriter.WriterSession w = AswfWriter.createAppendOnly(p.toString(), 3)) {
                for (int i = 0; i < 256; i++) w.write(new long[] {i, 2, 3}, 1000);
                w.complete();
            }
            byte[] closed = Files.readAllBytes(p);
            long lastBlock;
            try (AswfReader r = AswfReader.openLive(p.toString())) { lastBlock = r.liveLastBlock(); }
            byte[] partial = AswfWriter.block(1, lastBlock, lastBlock);
            try (java.io.OutputStream out = Files.newOutputStream(p, java.nio.file.StandardOpenOption.APPEND)) {
                out.write(partial, 0, 24);
            }
            try (AswfWriter.WriterSession w = AswfWriter.recover(p.toString())) { w.complete(); }
            byte[] repaired = Files.readAllBytes(p);
            if (!java.util.Arrays.equals(closed, repaired)) throw new AssertionError("closed publication was duplicated or changed");
            try (AswfReader r = AswfReader.open(p.toString())) {
                if (!r.isComplete() || r.rowCount() != 256 || r.confirmedRowCount() != 256 || r.ambiguousTail())
                    throw new AssertionError("recovered closed status");
            }
        });

        expectOk("append-only-array-overflow", () -> {
            Path p = dir.resolve("append-array.aswf");
            String raw = "{\"kind\":\"segment\",\"source\":\"native\",\"original\":{\"nested\":[1e400]}}";
            try (AswfWriter.WriterSession w = AswfWriter.openRawHeader(p.toString(), raw, 3, 4, 31, 0, null)) {
                w.complete();
            }
            try (AswfReader r = AswfReader.open(p.toString())) {
                if (!r.metadataJson().contains("\"nested\":[1e400]") ||
                    r.metadata().getJSONObject("original").getJSONArray("nested").length() != 1)
                    throw new AssertionError("array metadata lost");
            }
        });
        expectOk("append-only-raw-header-new-record-id", () -> {
            Path p = dir.resolve("append-raw.aswf");
            String invalid = "{\"kind\":\"segment\",\"source\":\"native\",\"calibration\":[1e400]}";
            try (AswfWriter.WriterSession w = AswfWriter.openRawHeader(p.toString(), invalid, 3, 4, 31, 0, null)) {
                throw new AssertionError("overflowing calibration accepted");
            } catch (IOException expected) {
                if (Files.exists(p)) throw new AssertionError("invalid calibration created a file");
            }
            String raw = "{\"kind\":\"segment\",\"source\":\"native\",\"large\":9007199254740993,"
                + "\"nested\":{\"wide\":1e400},\"record_id\":\"00000000000000000000000000000000\"}";
            try (AswfWriter.WriterSession w = AswfWriter.openRawHeader(p.toString(), raw, 3, 4, 31, 0, null)) {
                w.complete();
            }
            try (AswfReader r = AswfReader.open(p.toString())) {
                String json = r.metadataJson();
                if (!json.contains("\"large\":9007199254740993") || !json.contains("\"wide\":1e400"))
                    throw new AssertionError("unknown JSON number token changed");
                String id = r.metadata().getString("record_id");
                if (!id.matches("[0-9a-f]{32}") || id.equals("00000000000000000000000000000000"))
                    throw new AssertionError("record_id was not replaced");
            }
        });

        System.out.println("dir=" + dir);
        System.out.println("checks=" + checks + " failures=" + failures);
        if (failures != 0) throw new AssertionError("resilience tests failed: " + failures);
    }

    static long crc32(byte[] b, int p, int n) {
        CRC32 c = new CRC32(); c.update(b, p, n); return c.getValue();
    }
}
