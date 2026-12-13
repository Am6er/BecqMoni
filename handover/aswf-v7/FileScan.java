import java.io.*;
import java.util.*;
import java.util.zip.CRC32;

// Structural throughput probe for known G64 samples, no JSON or TLV semantics.
public final class FileScan {
    static final int BUFFER=65536;
    final File path;
    final long length, first, index;
    final int count, channels, indexCrc;
    final byte[] a=new byte[98351], pair=new byte[16];
    final int[] bins;
    final CRC32 crc=new CRC32();
    static volatile long sink;
    static void ok(boolean v) { if(!v) throw new IllegalArgumentException(); }
    static int i(byte[] b,int p) { return Bench.u32(b,p); }
    static long l(byte[] b,int p) {
        return (i(b,p)&0xffffffffL) | ((long)i(b,p+4)<<32);
    }
    int checksum(int n) { crc.reset(); crc.update(a,0,n); return (int)crc.getValue(); }
    FileScan(File f)throws IOException {
        path=f;
        try(RandomAccessFile r=new RandomAccessFile(f,"r")) {
            length=r.length();
            r.readFully(a,0,32);
            ok(i(a,0)==0x37575341 && Bench.word(a,4)==7 && i(a,16)==0 && i(a,20)==0);
            int j=i(a,8), b=a[14]&255;
            channels=Bench.word(a,12);
            ok(j>=2 && j<=1048576 && b<=2 && a[15]==0 && channels>=2 && channels<=8192);
            bins=new int[channels];
            int h=i(a,28), base=i(a,24);
            byte[] json=new byte[j];
            r.readFully(json);
            checksum(28); crc.update(json);
            ok((int)crc.getValue()==h);
            int size=4*b*channels;
            r.readFully(a,0,size); ok(checksum(size)==base);
            first=r.getFilePointer();
            ok(length>=first+40);
            r.seek(length-40); r.readFully(a,0,40);
            ok(i(a,0)==0x37444e45 && i(a,4)==0 && i(a,28)==h && i(a,32)==0 && checksum(36)==i(a,36));
            index=l(a,16); indexCrc=i(a,24);
            long rows=l(a,8);
            ok(rows>0 && rows<=Integer.MAX_VALUE && index>=first && index<=length-40);
            ok(length-40-index==8*rows && rows<=(index-first)/48);
            count=(int)rows;
        }
    }
    long read(DataInput stream,int k,long available)throws IOException {
        ok(available>=48);
        stream.readFully(a,0,44);
        int s=i(a,4), p=s-48-Bench.word(a,42);
        ok(i(a,0)==0x37574f52 && l(a,8)==k && s>=48 && s<=available &&
           s<=a.length && p>=0 && p<=channels*4 && a[40]==64 && a[41]==0);
        stream.readFully(a,44,s-44);
        ok(checksum(s-4)==i(a,s-4));
        Bench.groups(a,44,44+p,bins,64);
        long total=0;
        for(int x:bins)total+=x&0xffffffffL;
        return total;
    }
    long scan()throws IOException {
        try(DataInputStream data=new DataInputStream(new BufferedInputStream(new FileInputStream(path),BUFFER));
            FileInputStream idx=new FileInputStream(path)) {
            long pos=first, sum=0;
            idx.getChannel().position(index);
            DataInputStream offsets=new DataInputStream(new BufferedInputStream(idx,BUFFER));
            CRC32 c=new CRC32();

            int skip=(int)first;
            while(skip>0) {int n=data.skipBytes(skip); ok(n>0); skip-=n;}
            for(int k=0;k<count;k++) {
                offsets.readFully(pair,0,8); c.update(pair,0,8);
                ok(l(pair,0)==pos);
                sum+=read(data,k,index-pos); pos+=i(a,4);
            }
            ok(pos==index && (int)c.getValue()==indexCrc);
            return sum;
        }
    }
    long random()throws IOException {
        long sum=0;
        Random rng=new Random(7);
        try(RandomAccessFile r=new RandomAccessFile(path,"r")) {
            for(int j=0;j<1024;j++) {
                int k=rng.nextInt(count);
                r.seek(index+8L*k); r.readFully(pair,0,k==count-1?8:16);
                long pos=l(pair,0), end=k==count-1?index:l(pair,8);
                ok(pos>=first && pos<end && end<=index && (k!=0 || pos==first));
                r.seek(pos); sum+=read(r,k,end-pos);
                ok(i(a,4)==end-pos);
            }
        }
        return sum;
    }
    public static void main(String[] args)throws Exception {
        for(String arg:args) {
            File f=new File(arg);
            FileScan z=new FileScan(f);
            long expected=z.scan();
            long[] full=new long[9],seek=new long[9];
            for(int k=-3;k<9;k++) {
                long t=System.nanoTime();
                long sum=new FileScan(f).scan();
                long mid=System.nanoTime();
                ok(sum==expected); sink=z.random();
                long end=System.nanoTime();
                if(k>=0){ full[k]=mid-t; seek[k]=end-mid; }
            }
            Arrays.sort(full); Arrays.sort(seek);
            System.out.printf(Locale.ROOT,"%s %d %.3f ms %.3f us%n",f.getName(),expected,
                 full[4]/1e6,seek[4]/1024000.0);
        }
    }
}
