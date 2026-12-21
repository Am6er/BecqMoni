using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using MathNet.Numerics;

namespace BecquerelMonitor
{
    internal static partial class WaterfallSearch
    {
        internal sealed class Settings
        {
            // 0 retrospective, 1 frozen, 2 fast, 3 slow, 4 gated cell, 5 gated row.
            public int Model = 0, Warmup = 60, Restart = 30;
            public double Threshold = 5, BlockSeconds = 60, FastHours = 1, SlowHours = 20;
            public decimal ConfidencePercent = 95m;
            public int DetectionPercent;
            public decimal FalseEpisodesPerHour;
            public bool ByCriteria;
            public bool Live = false, Extended = false, SingleChannels = false;
            public double[] Library = Array.Empty<double>();
            public long SeedFirst = -1, SeedLast = -1;
        }

        internal sealed class Band { public string Name; public int Low, High; }
        internal sealed class Gap { public long First, Last; public string Reason; }
        internal sealed class Evidence
        {
            public long First, Last, Left, Right;
            public int Low, High;
            public double Observed, Expected, Seconds, Score;
            public bool Shape;
        }
        internal sealed class Forecast
        {
            public double[] Expected;
            public double Fixed, Fast, Slow, Gated, Whole;
            public bool Rejected;
            public int Empty, Surplus, Unsupported;
            public double L1, Hellinger, JensenShannon, Deviance;
        }

        static void ConfigureBands(Result r, int lo, int hi)
        {
            void Add(int a, int b, string name)
            {
                if (a < 0 || b >= r.Channels || b < a || r.Bands.Any(x => x.Low == a && x.High == b)) return;
                r.Bands.Add(new Band { Low = a, High = b, Name = name });
            }
            if (lo >= 0) Add(lo, hi, "ROI");
            if (!r.Settings.Extended) return;
            Add(r.Channels - 1, r.Channels - 1, "Last");
            for (int i = 0; i + 1 < r.Groups; i += 2)
            {
                int step = Math.Max(1, r.Channels / r.Groups);
                int start = i * r.Channels / r.Groups + step / 2;
                Add(start, start + step - 1, "Channel");
            }
            var coefficients = r.Calibration;
            if (coefficients == null || coefficients.Length < 2 || coefficients.Length > 8) return;
            var grid = new double[r.Channels];
            for (int i = 0; i < grid.Length; i++)
            {
                for (int j = coefficients.Length - 1; j >= 0; j--) grid[i] = grid[i] * i + coefficients[j];
                if (double.IsInfinity(grid[i]) || double.IsNaN(grid[i]) || i > 0 && grid[i] <= grid[i-1]) return;
            }
            int Lower(double energy)
            {
                int i = Array.BinarySearch(grid, energy);
                return i < 0 ? ~i : i;
            }
            void Window(double a, double b, string label)
            {
                if (a >= grid[0] && b <= grid[grid.Length-1]) Add(Lower(a), Lower(b)-1, label);
            }
            Window(2750, 2900, "2750-2900");
            Window(2750, 3000, "2750-3000");
            Window(2600, 2750, "2600-2750");
            Window(2900, 3000, "2900-3000");
            foreach (double e in new[] { 352d, 609, 662, 1120, 1461, 1764, 2204, 2615 }.Concat(r.Settings.Library).Distinct().Take(48))
            {
                double width = 0.07 * Math.Sqrt(e * 662);
                string name = e.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);
                Window(e - width / 2, e + width / 2, name);
                Window(e - width, e + width, name + " ×2");
            }
        }

        static void RecordGap(Result r, long i, string reason)
        {
            var last = r.Gaps.LastOrDefault();
            if (last != null && last.Last + 1 == i && last.Reason == reason) last.Last = i;
            else if (r.Gaps.Count < 16384) r.Gaps.Add(new Gap { First = i, Last = i, Reason = reason });
            else r.Limited = true;
        }

        static Evidence Proof(List<Block> b, int begin, Candidate c) => new Evidence
        {
            First = b[begin+c.A].First, Last = b[begin+c.B].Last,
            Left = b[begin+c.Left].First, Right = b[begin+c.Right].Last, Low = c.Lo, High = c.Hi,
            Observed = c.Observed, Expected = c.Expected, Seconds = c.Seconds, Score = c.Score, Shape = c.Shape
        };

        static readonly int[] Times = { 60, 300, 900, 1800, 3600, 10800, 21600, 43200, 86400 };
        static void TimedWindows(double[] t, Action<int,int,int,int> compare, CancellationToken token)
        {
            int n = t.Length - 1;
            foreach (int duration in Times)
            {
                int a = 0;
                while (a < n && t[n] - t[a] >= duration)
                {
                    token.ThrowIfCancellationRequested();
                    int Bound(double x) { int i = Array.BinarySearch(t, x); return i >= 0 ? i : ~i; }
                    int z = Bound(t[a] + duration);
                    if (z > a + 1 && z <= n)
                    {
                        int l = Bound(t[a] - duration);
                        if (l > 0 && t[a]-t[l] < duration) l--;
                        int h = Math.Min(n, Bound(t[z] + duration));
                        if (l < a || h > z) compare(a,z,l,h);
                    }
                    a = Math.Max(a + 1, Bound(t[a] + duration / 4.0));
                }
            }
        }

        // Raw channels are compared only with the immediately preceding complete row.
        // This stream is independent of the grouping used for the overview.
        static void CheckChannels(Result r, long row, double[] prefix, double seconds, DateTime start, DateTime end, bool reset)
        {
            if (r.Previous == null) r.Previous = new double[r.Channels];
            double max = 0, observed = 0, background = 0;
            int channel = -1;
            for (int i = 0; i < r.Channels; i++)
            {
                double x = prefix[i+1] - prefix[i], y = r.Previous[i];
                r.Previous[i] = x;
                if (reset) continue;
                double gain = Gain(x, y, seconds, r.PreviousSeconds);
                if (gain > max) { channel = i; max = gain; observed = x; background = y; }
            }
            if (!reset) r.Tests += r.Channels;
            if (channel >= 0 && max >= r.Settings.Threshold * r.Settings.Threshold)
            {
                double expected = background * seconds / r.PreviousSeconds;
                if (r.Singles.Count >= 8192) r.Limited = true;
                else r.Singles.Add(new Hit { First = row, Last = row, Start = start, End = end,
                    Observed = observed, Expected = expected, Score = Math.Sign(observed - expected) * Math.Sqrt(max),
                    ReferenceSeconds = r.PreviousSeconds, ReferenceCounts = background, Exposure = seconds,
                    SearchLeft = row-1, SearchRight = row, BeforeFirst = row-1, BeforeLast = row-1,
                    Low = channel, High = channel });
            }
            r.PreviousSeconds = seconds;
        }

        // Equal-tail conditional test of two measured Poisson rates. For a fitted
        // EWMA, a data-dependent shape or a selected boundary no exact p is claimed.
        internal static double Conditional(double x, double y, double t, double u)
        {
            if (!(t > 0 && u > 0) || x < 0 || y < 0 || x + y > 100000000) return double.NaN;
            double p = t / (t + u);
            if (x + y == 0) return 1;
            try
            {
                double tail = x * u > y * t ? SpecialFunctions.BetaRegularized(x, y+1, p) :
                    SpecialFunctions.BetaRegularized(y, x+1, 1-p);
                return tail<=0 ? double.NaN : Math.Min(1, 2*tail);
            }
            catch (NonConvergenceException) { return double.NaN; }
        }

        static void FinalizeSearch(Result r, CancellationToken token)
        {
            r.Previous = null;
            r.Hits.Sort((x,y)=>x.First.CompareTo(y.First));
            int j = 0;
            var add = new List<Hit>();
            foreach (var hit in r.Singles)
            {
                token.ThrowIfCancellationRequested();
                while (j < r.Hits.Count && Math.Max(r.Hits[j].Last,r.Hits[j].EpisodeLast) < hit.First) j++;
                if (j < r.Hits.Count && r.Hits[j].First <= hit.First)
                    r.Hits[j].Support.Add(new Evidence { First=hit.First, Last=hit.Last, Left=hit.SearchLeft, Right=hit.Last,
                        Low=hit.Low, High=hit.High, Seconds=hit.Exposure, Observed=hit.Observed, Expected=hit.Expected, Score=hit.Score });
                else add.Add(hit);
            }
            r.Hits.AddRange(add);
            r.Hits.Sort((x,y)=>x.First.CompareTo(y.First));
            for (int i = 0; i < r.Hits.Count; i++)
            {
                var h = r.Hits[i];
                if (i > 0 && h.BeforeFirst >= 0) h.BeforeFirst = Math.Max(h.BeforeFirst,Math.Max(r.Hits[i-1].Last,r.Hits[i-1].EpisodeLast)+1);
                if (i+1 < r.Hits.Count && h.AfterLast >= 0) h.AfterLast = Math.Min(h.AfterLast,r.Hits[i+1].First-1);
                if (h.BeforeFirst > h.BeforeLast) h.BeforeFirst = h.BeforeLast = -1;
                if (h.AfterFirst > h.AfterLast) h.AfterFirst = h.AfterLast = -1;
                if (!h.Shape && h.Model == 0) h.LocalP = Conditional(h.Observed,h.ReferenceCounts,h.Exposure,h.ReferenceSeconds);
            }
        }

        internal static void ShapeDistances(double[] x, double[] y, int count, Forecast f)
        {
            double a = 0, b = 0;
            for (int i=0;i<count;i++) { a += x[i]; b += y[i]; }
            if (a <= 0 || b <= 0) { f.L1=f.Hellinger=f.JensenShannon=f.Deviance=double.NaN; return; }
            double d = 0;
            for(int i=0;i<count;i++)
            {
                double p = x[i]/a, q = y[i]/b, m = (p+q)/2;
                f.L1 += Math.Abs(p-q);
                d += Math.Pow(Math.Sqrt(p)-Math.Sqrt(q),2);
                if(p>0) f.JensenShannon += p*Math.Log(p/m)/2;
                if(q>0) f.JensenShannon += q*Math.Log(q/m)/2;
                if(q == 0 && p > 0) f.Deviance = double.PositiveInfinity;
                else if(p>0) f.Deviance += 2*x[i]*Math.Log(p/q);
            }
            f.Hellinger = Math.Sqrt(d/2);
        }

        sealed class Monitor
        {
            readonly Result result;
            readonly Settings settings;
            readonly CancellationToken token;
            readonly double[][] rates;
            readonly int size;
            int warm;
            long first = -1, last, lastClean;
            double seconds, firstRate;
            sealed class Window
            {
                internal readonly Queue<Block> Queue = new Queue<Block>();
                internal readonly double[] Obs, Exp;
                internal readonly int Duration;
                internal double Seconds;
                internal Window(int seconds,int n)
                {
                    Duration=seconds; Obs=new double[n]; Exp=new double[n];
                }
                internal void Add(Block block, int sign)
                {
                    Seconds+=sign*block.Seconds;
                    for(int i=0;i<Obs.Length;i++)
                    {
                        Obs[i]+=sign*block.Counts[i];
                        Exp[i]+=sign*block.Prediction.Expected[i];
                    }
                }
            }
            Window[] windows;
            Hit prior;
            long activeUntil = -1;
            internal Monitor(Result result, int dimensions, CancellationToken token)
            {
                this.result = result;
                this.token = token;
                settings = result.Settings;
                size = dimensions;
                rates = Enumerable.Range(0,5).Select(i=>new double[size]).ToArray();
            }

            internal void Break()
            {
                if (first < 0) return;
                result.Parts.Add(new Segment { First = first, Last = last });
                result.Segments++;
                first = -1; seconds = 0; warm = 0; prior = null;
                windows=null;
                foreach (var rate in rates) Array.Clear(rate,0,size);
            }

            internal void Observe(Block b)
            {
                token.ThrowIfCancellationRequested();
                int groups = result.Groups;
                last=b.Last;
                if(first < 0) { first=b.First; lastClean=first; firstRate=b.Counts[groups]/b.Seconds; }
                if (result.Blocks.Count < 16384) result.Blocks.Add(b);
                else result.Limited=true;
                bool seeded = settings.SeedFirst >= 0 && result.Segments == 0;
                int training = result.Segments == 0 ? settings.Warmup : settings.Restart;
                if (seeded ? b.First <= settings.SeedLast : warm < training)
                {
                    if (seeded && b.First < settings.SeedFirst) return;
                    double z = Math.Abs(b.Counts[groups] - b.Seconds*firstRate) / Math.Sqrt(Math.Max(1,2*b.Seconds*firstRate));
                    if(z > 5) result.InitialUnstable = true;
                    for(int i=0;i<size;i++) rates[0][i]+=b.Counts[i];
                    seconds+=b.Seconds;
                    warm++; result.Trained++; result.TrainingTime+=b.Seconds;
                    return;
                }
                if(warm == 0) return;
                if (seconds > 0)
                {
                    for(int i=0;i<size;i++)
                    {
                        rates[0][i]/=seconds;
                        for(int k=1;k<rates.Length;k++) rates[k][i]=rates[0][i];
                    }
                    seconds=0;
                }
                result.Ready++; result.ReadyTime+=b.Seconds;
                double[] chosen=rates[settings.Model-1];
                var f = b.Prediction = new Forecast { Fixed=rates[0][groups], Fast=rates[1][groups], Slow=rates[2][groups],
                    Gated=rates[3][groups], Whole=rates[4][groups], Expected=new double[size] };
                ShapeDistances(b.Counts,chosen,groups,f);
                for(int i=0;i<size;i++)
                {
                    double expected=chosen[i]*b.Seconds, x=b.Counts[i];
                    f.Expected[i]=expected;
                    if (i<groups && expected==0 && x>0) f.Unsupported++;
                    if (i<groups && expected>=10 && x==0) f.Empty++;
                    if (i<groups && expected>=10 && x-expected>5*Math.Sqrt(expected)) f.Surplus++;
                    double rowMu=rates[4][i]*b.Seconds;
                    if (Math.Abs(x-rowMu)>settings.Threshold*Math.Sqrt(Math.Max(1,rowMu))) f.Rejected=true;
                }
                if (f.Rejected) result.Rejected++;
                result.EmptyGroups+=f.Empty;
                if (windows == null) windows=new[] { 0 }.Concat(Times).Select(t=>new Window(t,size)).ToArray();
                Score(b);
                // All forecasts and the decision about admission precede every update.
                double fast=1-Math.Exp(-b.Seconds/(3600*settings.FastHours));
                double slow=1-Math.Exp(-b.Seconds/(3600*settings.SlowHours));
                for(int i=0;i<size;i++)
                {
                    double x=b.Counts[i]/b.Seconds;
                    double mu=rates[3][i]*b.Seconds;
                    double weight=Math.Abs(b.Counts[i]-mu)>3*Math.Sqrt(Math.Max(1,mu)) ? 0.05 : 1;
                    rates[1][i]+=fast*(x-rates[1][i]);
                    rates[2][i]+=slow*(x-rates[2][i]);
                    rates[3][i]+=weight*fast*(x-rates[3][i]);
                    if(!f.Rejected) rates[4][i]+=fast*(x-rates[4][i]);
                }
            }

            void Score(Block b)
            {
                long previous=-1;
                foreach(var window in windows)
                {
                    window.Queue.Enqueue(b);
                    window.Add(b,1);
                    while (window.Queue.Count>1 && window.Seconds-window.Queue.Peek().Seconds>=window.Duration)
                        window.Add(window.Queue.Dequeue(),-1);
                    var q=window.Queue.Peek();
                    if (window.Seconds < window.Duration || q.First==previous) continue;
                    previous=q.First;
                    double[] obs=window.Obs, exp=window.Exp;
                    double time=window.Seconds;
                    token.ThrowIfCancellationRequested();
                    int index=-1;
                    double best=0;
                    for(int i=0;i<size;i++)
                    {
                        double x=obs[i], mu=exp[i];
                        // No support is a model failure, not a significance estimate.
                        // Report sparse unsupported groups in the audit. An empty
                        // total baseline with new counts needs an explicit event.
                        if (mu<=0)
                        {
                            if(i==result.Groups && x>0) { index=i; best=double.PositiveInfinity; }
                            continue;
                        }
                        result.Tests++;
                        double value=x>0 ? 2*(x*Math.Log(x/mu)-x+mu) : 2*mu;
                        if(value>best) { best=value; index=i; }
                    }
                    if (index >= 0 && best >= settings.Threshold*settings.Threshold)
                    {
                        int g=result.Groups;
                        int lo=index==g ? -1 : index<g ? (int)Math.Ceiling((double)index*result.Channels/g) : result.Bands[index-g-1].Low;
                        int hi=index==g ? -1 : index<g ? (int)Math.Ceiling((double)(index+1)*result.Channels/g)-1 : result.Bands[index-g-1].High;
                        double score=Math.Sign(obs[index]-exp[index])*Math.Sqrt(best);
                        if(prior != null && (activeUntil >= q.First || activeUntil + 1 >= b.First && Math.Sign(prior.Score)==Math.Sign(score)))
                        {
                            activeUntil=b.Last;
                            lastClean=b.Last+1;
                            prior.EpisodeLast=b.Last;
                            if (prior.Support.Count < 8192) prior.Support.Add(new Evidence { First=q.First, Last=b.Last, Left=first, Right=b.Last,
                                Low=lo, High=hi, Seconds=time, Score=score, Observed=obs[index], Expected=exp[index] });
                            else result.Limited=true;
                        }
                        else if(result.Hits.Count<16384)
                        {
                            long left=Math.Max(lastClean,q.First-(b.Last-q.First+1));
                            prior=new Hit { First=q.First, Last=b.Last, Start=q.Start, End=b.End,
                                Exposure=time, Low=lo, High=hi, Observed=obs[index], Expected=exp[index], Score=score,
                                BeforeFirst=left < q.First ? left : -1, BeforeLast=left < q.First ? q.First-1 : -1,
                                SearchLeft=first, SearchRight=b.Last, Model=settings.Model };
                            activeUntil=b.Last;
                            result.Hits.Add(prior);
                            lastClean=b.Last+1;
                        }
                        else result.Limited=true;
                    }

                }
            }
        }
    }
}
