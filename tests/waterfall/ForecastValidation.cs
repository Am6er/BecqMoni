using System;
using System.Linq;
using System.Diagnostics;
using System.Threading;
using BecquerelMonitor;

#if FORECAST_STANDALONE
namespace BecquerelMonitor
{
    interface IWaterfallReader
    {
        long Count { get; }
        int ChannelCount { get; }
        double[] Calibration { get; }
        bool ReadRow(long i, int[] bins, out AswfRow row);
    }
    struct AswfRow
    {
        public double LiveSeconds, Temperature;
        public long UtcTicks, StartUtcTicks, Timestamp;
        public bool HasDate, NominalDuration;
        public uint RowFlags, Session, Sequence;
    }
    abstract class AswfReader : IWaterfallReader
    {
        public int Version, IntervalSeconds;
        public abstract long Count { get; }
        public abstract int ChannelCount { get; }
        public abstract double[] Calibration { get; }
        public abstract bool ReadRow(long i, int[] bins, out AswfRow row);
    }
    abstract class AswfV7Reader : AswfReader
    {
        public bool Indexed;
        public abstract uint[] OverviewRow(long i, out AswfRow row, out bool duplicate,
            out bool added, System.Collections.Generic.Dictionary<ulong,ulong> ids);
    }
}
#endif

sealed class Fixture : IWaterfallReader
{
    public int[][] Rows;
    public bool Gap;
    public long Count => Rows.Length;
    public int ChannelCount => Rows[0].Length;
    public double[] Calibration => ChannelCount==1024 ? new[]{0.0,3.0} : null;
    public bool ReadRow(long i, int[] bins, out AswfRow row)
    {
        Array.Copy(Rows[i], bins, ChannelCount);
        long end = new DateTime(2026,1,1).AddSeconds((i+1)*60 + (Gap && i>=180 ? 600 : 0)).Ticks;
        row = new AswfRow { HasDate=true, LiveSeconds=60, UtcTicks=end, StartUtcTicks=end-600000000 };
        return true;
    }
}

static class ForecastValidation
{
    static int Poisson(Random rng, double mu)
    {
        double p=1, limit=Math.Exp(-mu); int k=0;
        do { k++; p*=rng.NextDouble(); } while(p>limit);
        return k-1;
    }
    static Fixture Generate(string scenario,int seed)
    {
        var rng=new Random(seed);
        var f=new Fixture { Rows=new int[360][], Gap=scenario=="gap" };
        for(int i=0;i<360;i++)
        {
            double change=0;
            switch(scenario)
            {
                case "pulse": if(i>=160 && i<163) change=2; break;
                case "step-return": if(i>=120 && i<240) change=.35; break;
                case "step": if(i>=120) change=.35; break;
                case "ramp": change=Math.Max(0,i-120)*.002; break;
                case "weak": if(i>=120 && i<300) change=.08; break;
                case "contaminated": if(i<60) change=.5; else if(i>=160 && i<220) change=.3; break;
            }
            f.Rows[i]=new int[32];
            for(int j=0;j<32;j++)
            {
                double mu=20*(1+change);
                if(scenario=="shape" && i>=120 && i<240) mu= j<8 ? 30 : j<16 ? 10 : 20;
                f.Rows[i][j]=Poisson(rng,mu);
            }
        }
        return f;
    }
    static WaterfallSearch.Result Run(Fixture f,int model)
    {
        return WaterfallSearch.Study(f,0,f.Count-1,-1,-1,CancellationToken.None,null,
            new WaterfallSearch.Settings { Model=model, Warmup=60, Restart=30, Threshold=6.5, Extended=true });
    }
    // Independent common-boundary Poisson segmentation on the same counts.
    // Fitness is twice the log likelihood, omitting data-only constants.
    static void Partition(Fixture f,string name)
    {
        int n=f.Rows.Length, d=f.ChannelCount;
        var s=new double[n+1,d];
        for(int i=0;i<n;i++) for(int j=0;j<d;j++) s[i+1,j]=s[i,j]+f.Rows[i][j];
        double Cost(int a,int b)
        {
            double v=0;
            for(int j=0;j<d;j++)
            {
                double x=s[b,j]-s[a,j];
                if(x>0) v-=2*x*Math.Log(x/(b-a));
            }
            return v;
        }
        double penalty=4*d*Math.Log(n);
        var sw=Stopwatch.StartNew();
        var ranges=new System.Collections.Generic.List<Tuple<int,int>> { Tuple.Create(0,n) };
        while(true)
        {
            double best=penalty; int ri=-1, cut=-1;
            for(int r=0;r<ranges.Count;r++)
            {
                int a=ranges[r].Item1,b=ranges[r].Item2;
                for(int k=a+8;k<=b-8;k++)
                {
                    double gain=Cost(a,b)-Cost(a,k)-Cost(k,b);
                    if(gain>best) { best=gain; ri=r; cut=k; }
                }
            }
            if(ri<0) break;
            var old=ranges[ri]; ranges[ri]=Tuple.Create(old.Item1,cut);
            ranges.Insert(ri+1,Tuple.Create(cut,old.Item2));
        }
        sw.Stop();
        Console.WriteLine($"{name},greedy cuts={string.Join("|",ranges.Skip(1).Select(r=>r.Item1))},ms={sw.ElapsedMilliseconds}");
        // PELT with K=0, minimum segment length one.
        sw.Restart();
        var dp=new double[n+1]; var prev=new int[n+1]; dp[0]=-penalty;
        var active=new System.Collections.Generic.List<int> { 0 };
        for(int t=1;t<=n;t++)
        {
            dp[t]=double.PositiveInfinity;
            foreach(int k in active)
            {
                double v=dp[k]+Cost(k,t)+penalty;
                if(v<dp[t]) { dp[t]=v; prev[t]=k; }
            }
            active.RemoveAll(k=>dp[k]+Cost(k,t)>dp[t]+1e-8);
            active.Add(t);
        }
        sw.Stop();
        string Cuts(int[] back)
        {
            var cuts=new System.Collections.Generic.List<int>();
            for(int t=n;back[t]>0;t=back[t]) cuts.Add(back[t]);
            cuts.Reverse(); return string.Join("|",cuts);
        }
        Console.WriteLine($"{name},PELT cuts={Cuts(prev)},ms={sw.ElapsedMilliseconds}");
        // Bayesian Blocks optimal partition with independent Poisson bands,
        // common boundaries and the same prior penalty on twice-log L.
        sw.Restart();
        var bb=new double[n+1]; var back=new int[n+1]; bb[0]=-penalty;
        for(int t=1;t<=n;t++)
        {
            bb[t]=double.PositiveInfinity;
            for(int k=0;k<t;k++)
            {
                double v=bb[k]+Cost(k,t)+penalty;
                if(v<bb[t]) { bb[t]=v; back[t]=k; }
            }
        }
        sw.Stop();
        if(Math.Abs(bb[n]-dp[n])>1e-5) throw new Exception("PELT objective mismatch");
        Console.WriteLine($"{name},Blocks cuts={Cuts(back)},ms={sw.ElapsedMilliseconds}");
    }
    static void Dynamics()
    {
        // Reserved evaluation seeds. Threshold fixed before evaluation.
        foreach(string name in new[]{"pulse","step-return","weak","step"})
        foreach(int model in new[]{1,2,3,4,5})
        foreach(int seed in new[]{201,202,203})
        {
            int a=name=="pulse"?160:120;
            int end=name=="pulse"?163:name=="weak"?300:name=="step"?360:240;
            double injected=640*(name=="pulse"?2:name=="weak"?.08:.35);
            var r=Run(Generate(name,seed),model);
            var predictions=r.Blocks.Where(b=>b.Prediction!=null)
                .ToDictionary(b=>(int)b.First,b=>b.Prediction.Expected.Take(32).Sum());
            var during=predictions.Where(p=>p.Key>=a && p.Key<end).Select(p=>p.Value).ToArray();
            double absorbed=during.Length==0?double.NaN:(during.Average()-640)/injected;
            var onset=r.Hits.Where(h=>h.First>=a && h.First<end).Select(h=>h.First).DefaultIfEmpty(-1).Min();
            int recovery=-1;
            if(end<360)
                for(int i=end;i<=355;i++)
                    if(Enumerable.Range(i,5).All(k=>predictions.ContainsKey(k) &&
                        Math.Abs(predictions[k]-640)<=.1*injected))
                    { recovery=i-end; break; }
            Console.WriteLine(FormattableString.Invariant(
                $"dynamics {name},model={model},seed={seed},delayRows={(onset<0?-1:onset-a)},absorbed={absorbed:F3},recoveryRows={recovery}"));
        }
    }
    static void Main()
    {
        foreach(string name in new[]{"steady","pulse","step-return","step","ramp","weak","shape","contaminated","gap"})
        foreach(int model in new[]{0,1,2,3,4,5})
        {
            int hit=0, evidenceHit=0, onsetHit=0, outside=0, episodes=0, predictions=0; double ms=0, squaredError=0; long memory=0;
            for(int seed=101;seed<=103;seed++)
            {
                var f=Generate(name,seed);
                long before=GC.GetTotalMemory(true);
                var sw=Stopwatch.StartNew(); var r=Run(f,model); sw.Stop();
                ms+=sw.Elapsed.TotalMilliseconds;
                memory=Math.Max(memory,GC.GetTotalMemory(false)-before);
                episodes+=r.Hits.Count;
                foreach(var block in r.Blocks)
                {
                    if(block.Prediction==null) continue;
                    double forecast=block.Prediction.Expected.Take(32).Sum();
                    squaredError+=Math.Pow(forecast-640,2);
                    predictions++;
                }
                bool changed=name!="steady" && name!="gap";
                int a=name=="pulse" || name=="contaminated" ? 160 : 120;
                int b=name=="pulse" ? 162 : name=="contaminated" ? 219 : name=="step" || name=="ramp" ? 359 : name=="weak" ? 299 : 239;
                long End(WaterfallSearch.Hit h) => Math.Max(h.Last,h.EpisodeLast);
                if(changed && r.Hits.Any(h=>End(h)>=a && h.First<=b)) hit++;
                if(changed && r.Hits.Any(h=>h.Last>=a && h.First<=b || h.Support.Any(e=>e.Last>=a && e.First<=b))) evidenceHit++;
                if(changed && r.Hits.Any(h=>h.First>=a && h.First<=b)) onsetHit++;
                outside+=r.Hits.Count(h=>!changed || End(h)<a || h.First>b);
                if(name=="gap" && r.Segments<2) throw new Exception("Missing gap");
            }
            Console.WriteLine(FormattableString.Invariant($"{name},model={model},detected={hit}/3,evidenceHit={evidenceHit}/3,onsetHit={onsetHit}/3,episodes={episodes},outside={outside},baselineRMSE={(predictions>0 ? Math.Sqrt(squaredError/predictions) : double.NaN):F2},ms={ms:F1},maxManagedDelta={memory}"));
        }
        var anchor=new Fixture {Rows=Enumerable.Range(0,8).Select(_=>new int[1024]).ToArray()};
        for(int j=0;j<1024;j++) anchor.Rows[0][j]=(int)(10000*Math.Exp(-0.5*Math.Pow((j-487)/5.0,2)));
        var anchored=Run(anchor,0);
        if(anchored.Anchors[2].First!=0 || anchored.Anchors[2].Last!=4 || double.IsNaN(anchored.Anchors[2].Center) ||
           !double.IsNaN(anchored.Anchors[3].Center)) throw new Exception("Invalid five-block window");
        Console.WriteLine("PASS first block present in all overlapping anchors");
        var empty=new Fixture {Rows=Enumerable.Range(0,75).Select(_=>new int[32]).ToArray()};
        empty.Rows[60][5]=100;
        var unsupported=Run(empty,1);
        if(unsupported.Hits.Count==0 || unsupported.Hits[0].Expected!=0 ||
            unsupported.Blocks[60].Prediction.Unsupported!=1) throw new Exception("Missing unsupported baseline");
        var stepped=Generate("step",101);
        stepped.Rows[170][1]+=800;
        var merged=WaterfallSearch.Study(stepped,0,stepped.Count-1,-1,-1,CancellationToken.None,null,
            new WaterfallSearch.Settings {Model=1,SingleChannels=true,Threshold=6.5});
        if(merged.Hits.Count!=1 || !merged.Hits[0].Support.Any(e=>e.First==170 && e.Low==1))
            throw new Exception("Duplicate channel episode");
        Console.WriteLine("PASS zero support and embedded single channel");
        var full=Generate("ramp",101);
        var prefix= new Fixture { Rows=full.Rows.Take(180).ToArray() };
        var a1=Run(full,2); var a2=Run(prefix,2);
        var p=a1.Blocks.Where(b=>b.Last<180 && b.Prediction!=null).SelectMany(b=>b.Prediction.Expected).ToArray();
        var q=a2.Blocks.Where(b=>b.Prediction!=null).SelectMany(b=>b.Prediction.Expected).ToArray();
        if(!p.SequenceEqual(q)) throw new Exception("Causal prefix differs");
        Console.WriteLine("PASS causal prefix");
        foreach(string name in new[]{"steady","pulse","step-return","step","ramp","weak","shape","contaminated"})
            Partition(Generate(name,104),name);
        Dynamics();
    }
}
