using System;
using System.IO;
using System.Reflection;
using System.Globalization;
using System.Linq;
using System.Threading;

// assembly recording output.bin sampleFirst sampleLast backgroundFirst backgroundLast
// Row indices are zero-based, inclusive. Output .txt contains seconds and calibration.
static class ScaleAuditExtract
{
    static IDisposable Open(Assembly assembly, string path)
    {
        bool v7;
        using (var stream = File.OpenRead(path))
        using (var input = new BinaryReader(stream))
        {
            uint magic = input.ReadUInt32();
            v7 = magic == 0x37575341 || magic == 0x38575341;
        }
        Type type = assembly.GetType("BecquerelMonitor." + (v7 ? "AswfV7Reader" : "AswfReader"), true);
        return (IDisposable)Activator.CreateInstance(type, BindingFlags.Instance | BindingFlags.NonPublic |
            BindingFlags.Public, null, new object[] {path}, CultureInfo.InvariantCulture);
    }

    static void Main(string[] a)
    {
        if (a.Length == 5 && a[0] == "short")
        {
            var api=Assembly.LoadFrom(Path.GetFullPath(a[1])).GetType("BecquerelMonitor.IWaterfallReader",true);
            using(var reader=Open(api.Assembly,a[2]))
            using(var output=new BinaryWriter(File.Open(a[4],FileMode.CreateNew,FileAccess.Write)))
            {
                if((int)api.GetProperty("ChannelCount").GetValue(reader,null)!=8192) throw new InvalidDataException("Expected 8192 channels");
                var sum=api.GetMethod("Sum");
                long[] Two(long i)
                {
                    var s=sum.Invoke(reader,new object[]{i,i+1,CancellationToken.None});
                    if((double)s.GetType().GetField("Seconds").GetValue(s)!=10)
                        throw new InvalidDataException("Expected 10 s");
                    return (long[])s.GetType().GetField("Counts").GetValue(s);
                }
                foreach(string line in File.ReadAllLines(a[3]))
                {
                    long start=long.Parse(line,CultureInfo.InvariantCulture)-1;
                    var left=Two(start);var middle=Two(start+2);var right=Two(start+4);
                    foreach(long count in middle) output.Write(count);
                    for(int i=0;i<left.Length;i++) output.Write(checked(left[i]+right[i]));
                }
            }
            return;
        }
        if (a.Length == 4 && (a[0] == "blocks" || a[0] == "grid"))
        {
            var rt = Assembly.LoadFrom(Path.GetFullPath(a[1])).GetType("BecquerelMonitor.IWaterfallReader", true);
            using (var reader = Open(rt.Assembly,a[2]))
            {
                var read = rt.GetMethod("ReadRow");
                var rowType = rt.Assembly.GetType("BecquerelMonitor.AswfRow", true);
                var timestamp = rowType.GetField("Timestamp");
                var live = rowType.GetProperty("LiveSeconds");
                long count = (long)rt.GetProperty("Count").GetValue(reader, null);
                var starts = new System.Collections.Generic.List<long>();
                bool fixedGrid=a[0]=="grid";
                int streak = 0;
                var session=rowType.GetField("Session");
                uint previousSession=0;
                long previous = long.MinValue;
                var bins = new int[8192];
                for (long i=0;i<count;i++)
                {
                    object[] args = {i,bins,Activator.CreateInstance(rowType)};
                    bool ok = (bool)read.Invoke(reader,args);
                    long ts = (long)timestamp.GetValue(args[2]);
                    double seconds = (double)live.GetValue(args[2], null);
                    uint currentSession=(uint)session.GetValue(args[2]);
                    if(currentSession!=previousSession) streak=0;
                    previousSession=currentSession;
                    if (!ok || seconds != 5) { streak=0; previous=long.MinValue; continue; }
                    if (previous != long.MinValue && ts-previous != 5) streak=0;
                    previous=ts;
                    if (fixedGrid && streak==0 && i%6!=1) continue;
                    if (++streak == 6) { starts.Add(i-4); streak=0; }
                }
                Console.WriteLine("Continuous six-row blocks: "+starts.Count);
                if (starts.Count < 100) throw new InvalidDataException("Fewer than 100 continuous six-row blocks");
                File.WriteAllLines(a[3],Enumerable.Range(0,100).Select(i=>starts[fixedGrid ? i*(starts.Count-1)/99 : i*starts.Count/100].ToString(CultureInfo.InvariantCulture)).ToArray());
            }
            return;
        }
        if (a.Length != 7) throw new ArgumentException("assembly recording output sampleFirst sampleLast backgroundFirst backgroundLast");
        var t = Assembly.LoadFrom(Path.GetFullPath(a[0])).GetType("BecquerelMonitor.IWaterfallReader", true);
        using (var reader = Open(t.Assembly,a[1]))
        using (var w = new BinaryWriter(File.Create(a[2])))
        using (var meta = new StreamWriter(a[2] + ".txt"))
        {
            var sum = t.GetMethod("Sum");
            for (int i=3;i<7;i+=2)
            {
                var s=sum.Invoke(reader,new object[]{long.Parse(a[i]),long.Parse(a[i+1]),CancellationToken.None});
                var st=s.GetType();
                foreach (long n in (long[])st.GetField("Counts").GetValue(s)) w.Write(n);
                meta.WriteLine(((double)st.GetField("Seconds").GetValue(s)).ToString("R",CultureInfo.InvariantCulture));
            }
            meta.WriteLine(string.Join(",",((double[])t.GetProperty("Calibration").GetValue(reader,null))
                .Select(x=>x.ToString("R",CultureInfo.InvariantCulture))));
        }
    }
}
