package aswf;

import java.io.ByteArrayOutputStream;
import java.io.IOException;
import java.nio.ByteBuffer;
import java.nio.ByteOrder;
import java.nio.charset.CharacterCodingException;
import java.nio.charset.CodingErrorAction;
import java.nio.charset.StandardCharsets;
import java.util.Comparator;
import java.util.Map;
import java.util.TreeMap;
import java.util.zip.CRC32;

/** Bounded identity and sensor-unit summary persisted in the minor-3 STA7 trailer. */
final class WriterState {
    static final int MAX_BYTES = 4 * 1024 * 1024;
    static final Comparator<String> UTF8_ORDER = (a, b) -> compare(a.getBytes(StandardCharsets.UTF_8), b.getBytes(StandardCharsets.UTF_8));
    final TreeMap<Long, TreeMap<Long, Long>> ranges = new TreeMap<>();
    final TreeMap<String, String> units = new TreeMap<>(UTF8_ORDER);
    long lastSession = -1, lastSequence = -1;

    private int intervals;

    int intervalsAfter(long session, long sequence) {
        TreeMap<Long, Long> spans = ranges.get(session);
        if (spans == null) return intervals + 1;
        Map.Entry<Long, Long> lo = spans.floorEntry(sequence), hi = spans.ceilingEntry(sequence);
        return intervals + 1 - (lo != null && lo.getValue() + 1 == sequence ? 1 : 0)
                             - (hi != null && sequence + 1 == hi.getKey() ? 1 : 0);
    }

    static int unitBytes(Map<String, String> sensors) throws IOException {
        int bytes = 0;
        for (Map.Entry<String, String> entry : sensors.entrySet()) {
            int n = strictUtf8(entry.getKey()).length, u = strictUtf8(entry.getValue()).length;
            if (n == 0 || u == 0 || n > 65536 || u > 65536) throw new IOException("invalid sensor size");
            bytes += 8 + n + u;
            if (bytes > MAX_BYTES - 64) throw new IOException("STA7 size limit");
        }
        return bytes;
    }

    void checkBudget() throws IOException {
        if (64 + intervals*12 + unitBytes(units) > MAX_BYTES)
            throw new IOException("recovered STA7 size limit");
    }

    void checkSegment(long count) throws IOException {
        if (count == 0) return;
        long start = (lastSequence + 1 - count) & 0xffffffffL;
        TreeMap<Long, Long> expected = new TreeMap<>();
        if (count == 0x100000000L) expected.put(0L, 0xffffffffL);
        else if (start <= lastSequence) expected.put(start, lastSequence);
        else {
            expected.put(0L, lastSequence);
            expected.put(start, 0xffffffffL);
        }
        if (count > 0x100000000L || ranges.size() != 1 || !expected.equals(ranges.get(lastSession)))
            throw new IOException("invalid STA7 segment intervals");
    }

    void add(long session, long sequence) throws IOException {
        TreeMap<Long, Long> spans = ranges.computeIfAbsent(session, k -> new TreeMap<>());
        Map.Entry<Long, Long> lo = spans.floorEntry(sequence), hi = spans.ceilingEntry(sequence);
        if (lo != null && lo.getValue() >= sequence) throw new IOException("duplicate live identity");
        boolean left = lo != null && lo.getValue() + 1 == sequence;
        boolean right = hi != null && sequence + 1 == hi.getKey();
        intervals += 1 - (left ? 1 : 0) - (right ? 1 : 0);
        if (intervals > 65536) throw new IOException("live sequence-interval limit exceeded");
        if (left && right) { spans.put(lo.getKey(), hi.getValue()); spans.remove(hi.getKey()); }
        else if (left) spans.put(lo.getKey(), sequence);
        else if (right) { long end = hi.getValue(); spans.remove(hi.getKey()); spans.put(sequence, end); }
        else spans.put(sequence, sequence);
        lastSession = session; lastSequence = sequence;
    }

    byte[] encode(long headerCrc, long generation, long count, long end, long lastBlock) throws IOException {
        int ni = intervals;
        if (ni > 65536 || units.size() > 65536) throw new IOException("STA7 entry limit");
        ByteArrayOutputStream out = new ByteArrayOutputStream();
        byte[] head = new byte[60];
        System.arraycopy("STA7".getBytes(StandardCharsets.US_ASCII), 0, head, 0, 4);
        put32(head, 8, headerCrc); put64(head, 12, generation); put64(head, 20, count);
        put64(head, 28, end); put64(head, 36, lastBlock);
        put32(head, 44, count == 0 ? 0 : lastSession); put32(head, 48, count == 0 ? 0 : lastSequence);
        put32(head, 52, ni); put32(head, 56, units.size()); out.write(head);
        for (Map.Entry<Long, TreeMap<Long, Long>> s : ranges.entrySet())
            for (Map.Entry<Long, Long> r : s.getValue().entrySet()) {
                write32(out, s.getKey()); write32(out, r.getKey()); write32(out, r.getValue());
            }
        for (Map.Entry<String, String> e : units.entrySet()) {
            byte[] n = strictUtf8(e.getKey()), u = strictUtf8(e.getValue());
            if (n.length > 65536 || u.length > 65536) throw new IOException("STA7 UTF-8 entry limit");
            write32(out, n.length); write32(out, u.length); out.write(n); out.write(u);
            if (out.size() + 4 > MAX_BYTES) throw new IOException("STA7 size limit");
        }
        int total = out.size() + 4;
        if (total < 64 || total > MAX_BYTES) throw new IOException("STA7 size limit");
        byte[] body = out.toByteArray(); put32(body, 4, total);
        byte[] result = new byte[total]; System.arraycopy(body, 0, result, 0, body.length);
        put32(result, total - 4, crc(body, 0, body.length));
        return result;
    }

    static WriterState decode(byte[] b, long hcrc, long generation, long count, long end, long lastBlock) throws IOException {
        if (b.length < 64 || b.length > MAX_BYTES || !prefix(b, "STA7") || u32(b, 4) != b.length
            || u32(b, 8) != hcrc || i64(b, 12) != generation || i64(b, 20) != count
            || i64(b, 28) != end || i64(b, 36) != lastBlock || crc(b, 0, b.length - 4) != u32(b, b.length - 4))
            throw new IOException("invalid STA7 header, binding, or CRC");
        long ni = u32(b, 52), nu = u32(b, 56); int p = 60;
        if (ni > 65536 || nu > 65536) throw new IOException("STA7 entry limit");
        WriterState state = new WriterState(); long priorSession = -1, priorLo = -1, total = 0;
        for (long i = 0; i < ni; i++) {
            if (p > b.length - 16) throw new IOException("truncated STA7 intervals");
            long s = u32(b,p), lo = u32(b,p+4), hi = u32(b,p+8); p += 12;
            if (lo > hi || s < priorSession || (s == priorSession && lo <= priorLo)) throw new IOException("STA7 interval order");
            TreeMap<Long,Long> spans = state.ranges.computeIfAbsent(s,k->new TreeMap<>());
            Map.Entry<Long,Long> prev = spans.lastEntry();
            if (prev != null && lo <= prev.getValue()+1) throw new IOException("STA7 overlapping intervals");
            spans.put(lo,hi); total += hi-lo+1; priorSession=s; priorLo=lo;
        }
        byte[] previous = null;
        for (long i = 0; i < nu; i++) {
            if (p > b.length - 12) throw new IOException("truncated STA7 units");
            long nl=u32(b,p), ul=u32(b,p+4); p += 8;
            if (nl == 0 || ul == 0 || nl > 65536 || ul > 65536 || nl+ul > b.length-p-4) throw new IOException("invalid STA7 unit lengths");
            byte[] nb=new byte[(int)nl], ub=new byte[(int)ul]; System.arraycopy(b,p,nb,0,nb.length); p+=nb.length;
            System.arraycopy(b,p,ub,0,ub.length); p+=ub.length;
            String name=decodeUtf8(nb), unit=decodeUtf8(ub);
            if (previous != null && compare(previous,nb) >= 0) throw new IOException("STA7 unit order");
            state.units.put(name,unit); previous=nb;
        }
        if (p != b.length-4 || total != count) throw new IOException("STA7 state totals");
        state.intervals = (int)ni;
        state.lastSession = count == 0 ? -1 : u32(b,44); state.lastSequence = count == 0 ? -1 : u32(b,48);
        if (count == 0 && (ni != 0 || nu != 0 || u32(b,44) != 0 || u32(b,48) != 0)
            || count > 0 && !state.contains(state.lastSession,state.lastSequence))
            throw new IOException("STA7 last identity");
        return state;
    }
    boolean contains(long session, long sequence) {
        TreeMap<Long, Long> spans = ranges.get(session);
        if (spans == null) return false;
        Map.Entry<Long, Long> e = spans.floorEntry(sequence);
        return e != null && e.getValue() >= sequence;
    }

    private static byte[] strictUtf8(String s) throws IOException {
        try {
            ByteBuffer b = StandardCharsets.UTF_8.newEncoder().onMalformedInput(CodingErrorAction.REPORT)
                .onUnmappableCharacter(CodingErrorAction.REPORT).encode(java.nio.CharBuffer.wrap(s));
            byte[] result = new byte[b.remaining()];
            b.get(result);
            return result;
        } catch (CharacterCodingException e) { throw new IOException("invalid UTF-8", e); }
    }

    private static String decodeUtf8(byte[] bytes) throws IOException {
        try {
            return StandardCharsets.UTF_8.newDecoder().onMalformedInput(CodingErrorAction.REPORT)
                .onUnmappableCharacter(CodingErrorAction.REPORT).decode(ByteBuffer.wrap(bytes)).toString();
        } catch (CharacterCodingException e) { throw new IOException("invalid STA7 UTF-8", e); }
    }

    static int compare(byte[] a, byte[] b) {
        for (int i = 0; i < Math.min(a.length, b.length); i++) {
            int delta = (a[i] & 255) - (b[i] & 255);
            if (delta != 0) return delta;
        }
        return a.length - b.length;
    }

    private static boolean prefix(byte[] b,String s){byte[] m=s.getBytes(StandardCharsets.US_ASCII);for(int i=0;i<m.length;i++)if(b[i]!=m[i])return false;return true;}
    private static long crc(byte[] b,int at,int n){CRC32 c=new CRC32();c.update(b,at,n);return c.getValue();}
    private static long u32(byte[] b,int p){return (b[p]&255L)|((b[p+1]&255L)<<8)|((b[p+2]&255L)<<16)|((b[p+3]&255L)<<24);}
    private static long i64(byte[] b,int p){return ByteBuffer.wrap(b,p,8).order(ByteOrder.LITTLE_ENDIAN).getLong();}
    private static void put32(byte[] b,int p,long x){for(int i=0;i<4;i++)b[p+i]=(byte)(x >>> (8*i));}
    private static void put64(byte[] b,int p,long x){for(int i=0;i<8;i++)b[p+i]=(byte)(x >>> (8*i));}
    private static void write32(ByteArrayOutputStream o,long x){for(int i=0;i<4;i++)o.write((int)(x >>> (8*i))&255);}
}
