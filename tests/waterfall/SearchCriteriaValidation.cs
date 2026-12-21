// Compile as documented in search-criteria-validation.md. Uses the product
// reader via reflection and the same search sources as the application.
using System;
using System.IO;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using MathNet.Numerics.Distributions;
using BecquerelMonitor;
using Scan = BecquerelMonitor.WaterfallSearch;

static class SearchCriteriaValidation
{
    const int Runs = 100;
    const BindingFlags Flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
    sealed class Sample : IWaterfallReader
    {
        public int[][] Rows;
        public long Count => Rows.Length;
        public int ChannelCount => 256;
        public double[] Calibration => null;
        public bool ReadRow(long i, int[] bins, out AswfRow row)
        {
            Array.Copy(Rows[i], bins, 256);
            long end = new DateTime(2026,1,1).AddSeconds((i+1)*600).Ticks;
            row = new AswfRow { HasDate=true, LiveSeconds=600, UtcTicks=end, StartUtcTicks=end-6000000000L };
            return true;
        }
    }

    static Sample Read(string assembly, string path)
    {
        var asm=Assembly.LoadFrom(Path.GetFullPath(assembly));
        var type=asm.GetType("BecquerelMonitor.AswfReader",true);
        var iface=asm.GetType("BecquerelMonitor.IWaterfallReader",true);
        using(var reader=(IDisposable)Activator.CreateInstance(type,Flags,null,new object[]{path},null))
        {
            long count=(long)iface.GetProperty("Count").GetValue(reader,null);
            int channels=(int)iface.GetProperty("ChannelCount").GetValue(reader,null);
            var data=new Sample { Rows = new int[count][] };
            var read=iface.GetMethod("ReadRow");
            var bins=new int[channels];
            long previous=0;
            for(int i=0;i<count;i++)
            {
                object[] a={ (long)i,bins,null };
                if(!(bool)read.Invoke(reader,a)) throw new InvalidDataException();
                var row=a[2];
                double t=(double)row.GetType().GetProperty("LiveSeconds").GetValue(row);
                long time=(long)row.GetType().GetField("Timestamp",Flags).GetValue(row);
                if (Math.Abs(t-600)>1e-6 || i>0 && Math.Abs(time-previous-600)>30)
                    throw new InvalidDataException("Expected continuous 600 s rows");
                previous=time;
                var cell=data.Rows[i]=new int[256];
                for(int c=0;c<channels;c++) cell[c*256/channels]+=bins[c];
            }
            return data;
        }
    }

    static Scan.Result Search(Sample input, int model, double threshold)
    {
        var r=Scan.Study(input,0,input.Count-1,-1,-1,CancellationToken.None,null,
            new Scan.Settings { Model=model, Threshold=threshold, Extended=false, SingleChannels=false });
        if (r.Valid!=input.Count || r.Segments!=1 || r.Limited) throw new InvalidDataException("Coverage");
        return r;
    }

    static bool Detect(Scan.Result r,int start,double phase) =>
        r.Hits.Any(h=>h.Low<0 && h.Score>0 &&
            Math.Min(h.Last+1,start+phase+3)-Math.Max(h.First,start+phase)>=0.5*Math.Min(3,h.Last-h.First+1) &&
            h.Last-h.First+1<=6);

    // Non-overlapping injections into the complete measured record. Only one
    // slot is modified per run. These trials share a background and are correlated.
    static void Overlay(Sample data, Scan.Result original, int model, double threshold, double[] mu)
    {
        int added=0,weak=0,skipped=0,windows=0,baseWindows=0;
        for(int k=0;k<Runs;k++)
        {
            var rng=new Random(64010+k);
            int start=72+9*k+rng.Next(0,5);
            double phase=rng.NextDouble();
            if(Detect(original,start,phase)) { skipped++; continue; }
            bool HasWindow(Scan.Result r) => Detect(r,start,phase) || r.Hits.Any(h=>h.Support.Any(e=>
                e.Low<0 && e.Observed>e.Expected && e.Last-e.First+1<=6 &&
                Math.Min(e.Last+1,start+phase+3)-Math.Max(e.First,start+phase)>=0.5*Math.Min(3,e.Last-e.First+1)));
            bool baseline=HasWindow(original);
            if (baseline) baseWindows++;
            var input=new Sample { Rows=(int[][])data.Rows.Clone() };
            for(int i=start;i<=start+3;i++) input.Rows[i]=(int[])data.Rows[i].Clone();
            foreach(double step in new[]{0.01,0.02})
            {
                for(int i=start;i<=start+3;i++)
                {
                    double share=i==start ? 1-phase : i==start+3 ? phase : 1;
                    for(int j=0;j<256;j++) if(mu[j]*share>0)
                        input.Rows[i][j]+=Poisson.Sample(rng,mu[j]*step*share);
                }
                var run=Search(input,model,threshold);
                if (step==0.02 && !baseline && HasWindow(run)) windows++;
                if(Detect(run,start,phase))
                {
                    if(step==0.01) weak++;
                    else added++;
                }
            }
        }
        Console.WriteLine("overlay model={0} threshold={1} +1%={2}/{3} +3%={4}/{3} skipped={5}",
            model,threshold,weak,Runs-skipped,added,skipped);
        Console.WriteLine("including support +3%={0}/{1} existing windows={2}",windows,Runs-skipped-baseWindows,baseWindows);
    }

    static void Main(string[] args)
    {
        CultureInfo.CurrentCulture=CultureInfo.InvariantCulture;
        bool test=args[2]=="test";
        if (!test && args[2]!="train") throw new ArgumentException();
        var data=Read(args[0],Path.Combine(args[1],test ? "spectrogram_31-10-2026.aswf" : "spectrogram_22-08-2026.aswf"));
        var mu=Enumerable.Range(0,256).Select(c=>data.Rows.Average(b=>b[c])).ToArray();
        Console.WriteLine("{0} rows={1} mean cps={2:F4}",args[2],data.Count,mu.Sum()/600);
        var thresholds=args.Skip(3).Select(v=>double.Parse(v,CultureInfo.InvariantCulture)).ToArray();
        if (thresholds.Length==0) throw new ArgumentException("Supply screening thresholds");
        foreach(int model in new[]{0,4})
        foreach(double threshold in thresholds)
        {
            int falseHits=0,strong=0,weak=0;
            double hours=0;
            Parallel.For(0,Runs,new ParallelOptions { MaxDegreeOfParallelism=4 },k=>{
                var rng=new Random((test ? 40200 : 20100)+k);
                var sample=new Sample { Rows=new int[144][] };
                int start=rng.Next(72,132);
                double phase=rng.NextDouble();
                for(int i=0;i<sample.Count;i++)
                {
                    var cells=sample.Rows[i]=new int[256];
                    for(int j=0;j<256;j++) if(mu[j]>0) cells[j]=Poisson.Sample(rng,mu[j]);
                }
                var blank=Search(sample,model,threshold);
                Interlocked.Add(ref falseHits,blank.Hits.Count);
                lock(mu) hours+=(model==0?blank.Blocks.Sum(b=>b.Seconds):blank.ReadyTime)/3600;
                foreach(double step in new[]{0.01,0.02})
                {
                    // Cumulative independent Poisson increments: +1%, then +3%.
                    for(int i=start;i<=start+3;i++)
                    {
                        double share=i==start ? 1-phase : i==start+3 ? phase : 1;
                        for(int j=0;j<256;j++) if(mu[j]*share>0)
                            sample.Rows[i][j]+=Poisson.Sample(rng,mu[j]*step*share);
                    }
                    var added=Search(sample,model,threshold);
                    if (Detect(added,start,phase) && !Detect(blank,start,phase))
                    {
                        if(step==0.01) Interlocked.Increment(ref weak);
                        else Interlocked.Increment(ref strong);
                    }
                }
            });
            var real=Search(data,model,threshold);
            if (test && threshold==(model==0?5:5.5)) Overlay(data,real,model,threshold,mu);
            double actualHours=(model==0?real.Blocks.Sum(b=>b.Seconds):real.ReadyTime)/3600;
            double lower=strong==0 ? 0 : Beta.InvCDF(strong,Runs-strong+1,0.05);
            double upper=Gamma.InvCDF(falseHits+1,1,0.95)/hours;
            Console.WriteLine("model={0} threshold={1} real={2}/{3:F1}h null={4}/{5:F1}h U95={6:F6} +1%={7}/{8} +3%={9}/{8} L95={10:F6}",
                model,threshold,real.Hits.Count,actualHours,falseHits,hours,upper,weak,Runs,strong,lower);
        }
    }
}
