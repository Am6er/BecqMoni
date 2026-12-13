import java.io.*;
import java.util.*;
import java.util.zip.CRC32;

// Count-plane microbenchmark for trusted fixtures only, not a file importer.
public final class Bench {
    static int word(byte[] a, int p) {
        return (a[p]&255) | ((a[p+1]&255)<<8);
    }
    static int u32(byte[] a, int p) {
        return word(a,p) | word(a,p+2)<<16;
    }
    static void put32(ByteArrayOutputStream o, int v) {
        o.write(v); o.write(v>>>8); o.write(v>>>16); o.write(v>>>24);
    }
    static void check(boolean ok) {
        if (!ok) throw new IllegalArgumentException();
    }
    static void decode(byte[] a, int[] r) {
        int n=r.length, p=1, code=a[0]&255;
        if (code==128) { // experimental packed sparse row
            Arrays.fill(r,0);
            int last=-1;
            while(p<a.length) {
                int x=word(a,p); p+=2;
                int j=x&8191, v=(x>>>13)+1;
                check(j>last && j<n);
                if(v==8) { v=u32(a,p); p+=4; check((v&0xffffffffL)>=8); }
                r[j]=v; last=j;
            }
            check(p==a.length);
        } else groups(a,p,a.length,r,code);
    }
    static void groups(byte[] a, int p, int limit, int[] r, int code) {
        int n=r.length;
        for(int i=0;i<n;) {
            int m=code==64 ? Math.min(64,n-i) : n;
            int w=code==64 ? a[p++]&255 : code;
            int end=i+m;
            if(w==0) Arrays.fill(r,i,end,0);
            else if(w==8) {
                for(int j=i;j<end;j++) r[j]=a[p++]&255;
            } else if(w==16) {
                for(int j=i;j<end;j++,p+=2) r[j]=word(a,p);
            } else if(w==32) {
                for(int j=i;j<end;j++,p+=4) r[j]=u32(a,p);
            } else if(w==4 && m==64) {
                for(int j=i;j<end;j+=2) {
                    int x=a[p++]&255;
                    r[j]=x&15; r[j+1]=x>>>4;
                }
            } else if(w==2 && m==64) {
                for(int j=i;j<end;j+=4) {
                    int x=a[p++]&255;
                    r[j]=x&3; r[j+1]=(x>>>2)&3; r[j+2]=(x>>>4)&3; r[j+3]=x>>>6;
                }
            } else if(w==1 || w==2 || w==4) {
                int mask=(1<<w)-1;
                for(int j=0;j<m;j++) r[i+j]=(a[p+((j*w)>>>3)]>>>((j*w)&7))&mask;
                p+=(m*w+7)/8;
            } else if(w>=129 && w<=128+m) {
                Arrays.fill(r,i,end,0);
                int last=-1;
                for(int k=128;k<w;k++) {
                    int e=a[p++]&255, j=e&63, v=(e>>>6)+1;
                    check(j>last && j<m);
                    if(v==4) { v=u32(a,p); p+=4; check((v&0xffffffffL)>=4); }
                    r[i+j]=v; last=j;
                }
            } else { // experimental widths, 3..15
                check(w>=3 && w<16);
                int bits=0, left=0, mask=(1<<w)-1;
                for(int j=i;j<end;j++) {
                    while(left<w) { bits|=(a[p++]&255)<<left; left+=8; }
                    r[j]=bits&mask; bits>>>=w; left-=w;
                }
            }
            i=end;
        }
        check(p==limit);
    }
    static byte[] encode(int[] r,int mode) {
        ByteArrayOutputStream o=new ByteArrayOutputStream();
        if (mode==0 || mode==1) {
            int w=mode==0?16:8;
            for(int x:r) if((x&0xffffffffL)>255) w=16;
            o.write(w);
            for(int x:r) { check((x>>>16)==0); o.write(x); if(w==16)o.write(x>>>8); }
        } else if(mode==3) {
            o.write(64);
            for(int i=0;i<r.length;i+=64) {
                int end=Math.min(i+64,r.length), max=0,k=0,size=0;
                for(int j=i;j<end;j++) if(r[j]!=0) {
                    k++; size+=r[j]>=4?5:1; max=Math.max(max,r[j]);
                }
                int w=32-Integer.numberOfLeadingZeros(max);
                if(size<((end-i)*w+7)/8) {
                    o.write(128+k);
                    for(int j=i;j<end;j++) if(r[j]!=0) {
                        o.write((j-i)|(Math.min(3,r[j]-1)<<6));
                        if(r[j]>=4) put32(o,r[j]);
                    }
                } else {
                    o.write(w);
                    int bits=0,left=0;
                    for(int j=i;j<end;j++) {
                        bits|=r[j]<<left; left+=w;
                        while(left>=8) {o.write(bits); bits>>>=8; left-=8;}
                    }
                    if(left!=0)o.write(bits);
                }
            }
        } else {
            o.write(128);
            for(int j=0;j<r.length;j++) if(r[j]!=0) {
                int v=r[j], x=j|(Math.min(7,v-1)<<13);
                o.write(x); o.write(x>>>8); if(v>=8)put32(o,v);
            }
        }
        return o.toByteArray();
    }
    static volatile long sink;
    static long scan(byte[][] rows,int[] dest,int repeat) {
        CRC32 c=new CRC32();
        long sum=0;
        long start=System.nanoTime();
        for(int it=0;it<repeat;it++) for(byte[] b:rows) {
            c.reset(); c.update(b,0,b.length);
            decode(b,dest);
            sum+=c.getValue();
            for(int v:dest) sum+=v&0xffffffffL;
        }
        sink=sum;
        return System.nanoTime()-start;
    }
    static int readInt(DataInputStream s)throws IOException {return Integer.reverseBytes(s.readInt());}
    public static void main(String[] args)throws Exception {
        for(String path:args) try(DataInputStream in=new DataInputStream(new BufferedInputStream(new FileInputStream(path)))) {
            int n=readInt(in), count=readInt(in);
            int[] r=new int[n], copy=new int[n];
            byte[][] source=new byte[count][];
            long total=0;
            for(int i=0;i<count;i++) {
                int code=readInt(in), len=readInt(in);
                check(code==64);
                source[i]=new byte[len+1]; source[i][0]=64; in.readFully(source[i],1,len);
                decode(source[i],r);
                for(int x:r) total+=x&0xffffffffL;
            }
            System.out.println(new File(path).getName()+" "+count+" "+n+" sum="+total);
            for(int mode=0;mode<5;mode++) {
                byte[][] rows=new byte[count][];
                long bytes=0;
                for(int i=0;i<count;i++) {
                    decode(source[i],r);
                    byte[] b=mode==2?source[i]:encode(r,mode);
                    if(mode==4 && b.length>=source[i].length)b=source[i];
                    rows[i]=b; bytes+=b.length-1;
                    decode(b,copy); check(Arrays.equals(r,copy));
                }
                int rep=(int)Math.max(1L,4000000L/((long)n*count));
                for(int k=0;k<3;k++)scan(rows,r,rep);
                long[] samples=new long[9];
                for(int k=0;k<samples.length;k++)samples[k]=scan(rows,r,rep);
                Arrays.sort(samples);
                System.out.printf(Locale.ROOT,"%d %d %.3f [%.3f %.3f]%n",mode,bytes,
                     samples[4]/1e6/rep,samples[0]/1e6/rep,samples[8]/1e6/rep);
            }
        }
    }
}
