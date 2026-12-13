import java.io.RandomAccessFile;
import java.nio.ByteBuffer;
import java.nio.ByteOrder;
import java.nio.charset.StandardCharsets;
import java.util.Arrays;
import java.util.zip.CRC32;
import org.json.JSONArray;
import org.json.JSONObject;

// Android-only interoperability test for the fixed mixed.py fixture.
public final class AndroidMixed {
    static final int[] GRIDS = {1,0,4,2,3,255,254,255,0,1};
    static final int[][] TAGS = {{},{4},{},{16384},{8},{8,0x8009},{},{0x8009},{0x800a},{}};
    static final int[] WIDTHS = {65,65536,1,8192,8192,16384,1001,65,65536,65};
    static final double[][] CAL = {{0,50},{0,0.05},{},{0,0.375},{1,0.374},
                                   {1,0.2},{},{},{0,0.05},{0,50}};

    static void check(boolean ok) {
        if (!ok) throw new AssertionError();
    }
    static ByteBuffer read(RandomAccessFile f, long pos, int n) throws Exception {
        byte[] b=new byte[n];
        f.seek(pos);
        f.readFully(b);
        return ByteBuffer.wrap(b).order(ByteOrder.LITTLE_ENDIAN);
    }
    static int crc(byte[] data,int p,int size) {
        CRC32 c=new CRC32();
        c.update(data,p,size);
        return (int)c.getValue();
    }
    static double[] coefficients(JSONObject meta) throws Exception {
        JSONArray array=meta.optJSONArray("calibration");
        if (array==null) return new double[0];
        double[] a=new double[array.length()];
        for (int i=0;i<a.length;i++) a[i]=array.getDouble(i);
        return a;
    }
    public static void main(String[] args) throws Exception {
        try (RandomAccessFile f=new RandomAccessFile(args[0],"r")) {
            ByteBuffer h=read(f,0,32);
            check(h.getInt(0)==0x37575341 && h.getInt(4)==0x00010007 && h.getInt(16)==1);
            int n0=h.getShort(12)&65535;
            if (n0==0) n0=65536;
            int j=h.getInt(8);
            byte[] json=read(f,32,j).array();
            CRC32 c=new CRC32();
            c.update(h.array(),0,28); c.update(json);
            check((int)c.getValue()==h.getInt(28));
            JSONObject m=new JSONObject(new String(json,StandardCharsets.UTF_8));
            int size=4*n0*h.get(14);
            check(size==524288 && crc(read(f,32+j,size).array(),0,size)==h.getInt(24));
            ByteBuffer tail=read(f,f.length()-40,40);
            long ix=tail.getLong(16);
            check(tail.getInt(0)==0x37444e45 && tail.getLong(8)==10 && ix==f.length()-120);
            check(tail.getInt(28)==h.getInt(28) && crc(tail.array(),0,36)==tail.getInt(36));
            check(crc(read(f,ix,80).array(),0,80)==tail.getInt(24));
            long total=0;
            int sensorRows=0, humidity=0;
            for (int i:new int[]{7,3,9,2,4,0,8,1,6,5}) {
                ByteBuffer ptr=read(f,ix+8L*i,i==9?8:16);
                long pos=ptr.getLong(), end=i==9?ix:ptr.getLong();
                check(pos>=32+j+size && pos<end && end<=ix && end-pos<=327727);
                if (i==0) check(pos==32+j+size);
                int s=(int)(end-pos);
                ByteBuffer row=read(f,pos,s);
                check(row.getInt(0)==0x37574f52 && row.getInt(4)==s && row.getLong(8)==i);
                check(crc(row.array(),0,s-4)==row.getInt(s-4));
                int grid=row.get(41)&255, code=row.get(40)&255;
                int stop=s-4-(row.getShort(42)&65535);
                int n=0;
                double[] cal=null;
                if (grid!=255) {
                    JSONObject desc=grid==0?m:m.getJSONObject("grids").getJSONObject(""+grid);
                    n=grid==0?n0:desc.getInt("channels");
                    cal=coefficients(desc);
                }
                int field=0;
                row.position(stop);
                while (row.position()<s-4) {
                    int tag=row.getShort()&65535, len=row.getShort()&65535;
                    check(field<TAGS[i].length && tag==TAGS[i][field++]);
                    int next=row.position()+len;
                    check(next<=s-4);
                    if (tag==0x8009) {
                        check(grid==255 && cal==null);
                        n=row.getInt();
                        cal=new double[row.get()&255];
                        check(len==5+cal.length*8);
                        for (int k=0;k<cal.length;k++) cal[k]=row.getDouble();
                    } else if (tag==8) {
                        byte[] value=new byte[len];
                        row.get(value);
                        JSONObject data=new JSONObject(new String(value,StandardCharsets.UTF_8));
                        JSONObject pressure=data.getJSONObject("org.example.pressure.v1");
                        check(pressure.getInt("value")==101325 && pressure.getString("unit").equals("Pa"));
                        sensorRows++;
                    } else if (tag==16384) {
                        check(m.getJSONObject("fields").getString("16384").equals("org.example.humidity.v1"));
                        check(len==2 && row.getShort()==5500);
                        humidity++;
                    } else if (tag==0x800a) {
                        check(i==8 && n==65536 && len==10 && row.getInt(row.position()+2)==65536);
                    } else check(tag==4 && i==1 && len==8 && (row.getShort(row.position()+2)&65535)==65535);
                    row.position(next);
                }
                check(field==TAGS[i].length);
                check(grid==GRIDS[i] && n==WIDTHS[i] && Arrays.equals(cal,CAL[i]));
                int[] out=new int[n];
                if (code==64) Bench.groups(row.array(),44,stop,out,64);
                else {
                    check(n==1 && code==1 && stop==45);
                    out[0]=row.get(44)&255;
                }
                for (int k=0;k<n;k++) {
                    check(out[k]==(k==n-1?i+1:0));
                    total+=out[k];
                }
            }
            check(total==55 && sensorRows==2 && humidity==1);
            System.out.println("OK: 10 rows, 1..65536 channels, 55 counts, 2 pressure, 1 humidity");
        }
    }
}
