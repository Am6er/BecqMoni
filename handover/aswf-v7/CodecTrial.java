import java.io.*;
import java.util.*;
import java.util.zip.CRC32;
import com.github.luben.zstd.Zstd;

// Additional controlled experiment. 32 G64 rows per file, whole groups, max 44994.
public final class CodecTrial {
    static volatile long sink;
    static final com.github.luben.zstd.ZstdDecompressCtx ctx=new com.github.luben.zstd.ZstdDecompressCtx();
    static int put(byte[] a, int p, int x, int w) {
        for(int i=0;i<w;i+=8) a[p++]=(byte)(x>>>i);
        return p;
    }
    static int write(int[] r,byte[] a,boolean packed) {
        int p=0;
        if(!packed) {
            for(int x:r) { a[p++]=(byte)x; a[p++]=(byte)(x>>>8); }
            return p;
        }
        for(int i=0;i<r.length;i+=64) {
            int k=0, sparse=0, max=0;
            for(int j=i;j<i+64;j++) {
                int x=r[j];
                if(x!=0) { k++; sparse+=x>=4?5:1; max=Math.max(x,max); }
            }
            int w=max==0?0:max<2?1:max<4?2:max<16?4:max<256?8:16;
            if(sparse<w*8) {
                a[p++]=(byte)(128+k);
                for(int j=i;j<i+64;j++) {
                    int x=r[j];
                    if(x!=0) {
                        a[p++]=(byte)((j-i)|(Math.min(x-1,3)<<6));
                        if(x>=4)p=put(a,p,x,32);
                    }
                }
            } else {
                a[p++]=(byte)w;
                if(w>=8) {
                    for(int j=i;j<i+64;j++)p=put(a,p,r[j],w);
                } else if(w!=0) {
                    int bits=0, used=0;
                    for(int j=i;j<i+64;j++) {
                        bits|=r[j]<<used; used+=w;
                        if(used==8){a[p++]=(byte)bits; bits=0; used=0;}
                    }
                }
            }
        }
        return p;
    }
    static byte[] delta(int[] r) {
        ByteArrayOutputStream o=new ByteArrayOutputStream();
        for(int j=1;j<r.length;j++) {
            int d=r[j]-r[j-1], x=(d<<1)^(d>>31);
            while(x>=128) { o.write(128|(x&127)); x>>>=7; }
            o.write(x);
        }
        byte[] z=Zstd.compress(o.toByteArray(),22);
        byte[] b=new byte[8+z.length];
        put(b,0,r[0],32); put(b,4,z.length,32);
        System.arraycopy(z,0,b,8,z.length);
        return b;
    }
    static void restore(byte[] b,byte[] temp,int[] r) {
        int size=Bench.u32(b,4);
        Bench.check(size==b.length-8);
        long limit=ctx.decompressByteArray(temp,0,temp.length,b,8,size);
        int p=0; r[0]=Bench.u32(b,0);
        for(int j=1;j<r.length;j++) {
            int x=0, shift=0, v;
            do {
                v=temp[p++]&255;
                x|=(v&127)<<shift; shift+=7;
            } while(v>=128);
            r[j]=r[j-1]+((x>>>1)^-(x&1));
        }
        Bench.check(p==limit);
    }
    static long trial(int mode,int[][] raw,byte[][] g,byte[][] z,int repeat) {
        int[] dest=new int[raw[0].length];
        byte[] temp=new byte[dest.length*5];
        CRC32 c=new CRC32();
        long sum=0;
        long start=System.nanoTime();
        for(int it=0;it<repeat;it++) for(int k=0;k<32;k++) {
            c.reset();
            if(mode<2) {
                int p=write(raw[k],temp,mode==1);
                c.update(temp,0,p);
            } else {
                byte[] b=mode==2?g[k]:z[k];
                c.update(b,0,b.length);
                if(mode==2)Bench.groups(b,0,b.length,dest,64);
                else restore(b,temp,dest);
                for(int x:dest)sum+=x;
            }
            sum+=c.getValue();
        }
        sink=sum;
        return System.nanoTime()-start;
    }
    public static void main(String[] args)throws Exception {
        for(String path:args)try(DataInputStream s=new DataInputStream(new BufferedInputStream(new FileInputStream(path)))) {
            int n=Bench.readInt(s),count=Bench.readInt(s);
            Bench.check(n%64==0 && count>=32);
            int[][] raw=new int[32][n];
            byte[][] g=new byte[32][],z=new byte[32][];
            int lenG=0,lenZ=0,k=0;
            for(int i=0;i<count;i++) {
                int code=Bench.readInt(s),size=Bench.readInt(s);
                byte[] b=new byte[size]; s.readFully(b);
                if(i!=(int)((long)k*(count-1)/31))continue;
                Bench.check(code==64);
                g[k]=b; Bench.groups(b,0,b.length,raw[k],64);
                for(int x:raw[k])Bench.check(x>=0 && x<=44994);
                byte[] tmp=new byte[5*n];
                Bench.check(Arrays.equals(b,Arrays.copyOf(tmp,write(raw[k],tmp,true))));
                z[k]=delta(raw[k]);
                int[] decoded=new int[n]; restore(z[k],tmp,decoded);
                Bench.check(Arrays.equals(raw[k],decoded));
                lenG+=b.length; lenZ+=z[k].length; k++;
            }
            Bench.check(k==32);
            int rep=Math.max(1,1000000/(32*n));
            long[][] times=new long[4][9];
            for(int q=0;q<13;q++)for(int j=0;j<4;j++) {
                int mode=(q+j)%4;
                long elapsed=trial(mode,raw,g,z,rep);
                if(q>=4)times[mode][q-4]=elapsed;
            }
            System.out.printf("%s %d %d",new File(path).getName(),lenG,lenZ);
            for(long[] t:times) { Arrays.sort(t); System.out.printf(Locale.ROOT," %.3f",t[4]/1e6/rep); }
            System.out.println();
        }
        ctx.close();
    }
}
