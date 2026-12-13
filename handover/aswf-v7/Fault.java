import java.io.*;
import java.nio.file.*;
import java.util.Arrays;

public final class Fault {
    static void check(File f, byte[] b, boolean accept) throws Exception {
        Files.write(f.toPath(), b);
        boolean read = false;
        try {
            FileScan scan = new FileScan(f);
            long total = scan.scan();
            read = true;
            if (total != 8 || scan.count != 1 ||
                    !Arrays.equals(scan.bins, new int[]{1, 0, 3, 4, 0}) ||
                    FileScan.l(scan.a, 16) != -1 || FileScan.l(scan.a, 24) != 1500000L) {
                throw new AssertionError("incorrect decoded contents");
            }
        } catch (EOFException | IllegalArgumentException ex) {
            // Expected for a truncated or damaged file.
        }
        if (read != accept) throw new AssertionError("unexpected result for length " + b.length);
    }

    public static void main(String[] args) throws Exception {
        byte[] b = Files.readAllBytes(Paths.get(args[0]));
        File f = File.createTempFile("aswf7-fault-", ".bin", new File(args[1]));
        f.deleteOnExit();
        check(f, b, true);
        for (int i=0; i<b.length; i++) {
            check(f, Arrays.copyOf(b,i), false);
            for (int bit=0; bit<8; bit++) {
                b[i] ^= 1 << bit;
                check(f, b, false);
                b[i] ^= 1 << bit;
            }
        }
        check(f, b, true);
        System.out.println("truncated="+b.length+" bits="+8*b.length+" positive=2");
    }
}
