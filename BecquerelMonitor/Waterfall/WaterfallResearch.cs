using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace BecquerelMonitor
{
    internal static class WaterfallResearch
    {
        internal sealed class Series
        {
            public string Name;
            public double[] Values;
        }
        internal sealed class Correlation
        {
            public int X, Y, Lag, N;
            public double R, Detrended;
        }
        internal sealed class Period
        {
            public int Series; public double Hours, Power, ValidationPower, Coverage, Cycles;
        }
        internal sealed class Component
        {
            public double[] Shape, Weight, Residual;
        }
        internal sealed class Model
        {
            public string Method;
            public int Rank, Seed;
            public double Error, SSE, Stability;
            public List<Component> Components = new List<Component>();
        }
        internal sealed class Result
        {
            public double[] Hours;
            public int[] Parts;
            public List<Series> Series = new List<Series>();
            public List<Correlation> Correlations = new List<Correlation>();
            public List<Period> Periods = new List<Period>();
            public List<Model> Models = new List<Model>();
            public double Coverage;
        }
        static bool Fin(double x) { return !double.IsNaN(x) && !double.IsInfinity(x); }
        internal static Result Run(WaterfallSearch.Result input, CancellationToken token, Action<int> progress)
        {
            var result = AnalyzeSeries(input, token, progress);
            result.Models = FitModels(input, token, progress);
            return result;
        }

        internal static Result AnalyzeSeries(WaterfallSearch.Result input, CancellationToken token, Action<int> progress)
        {
            token.ThrowIfCancellationRequested();
            if (input == null || input.Blocks.Count < 8) throw new ArgumentException("Insufficient data");
            var b = input.Blocks;
            int n = b.Count;
            var r = new Result { Hours = new double[n], Parts = new int[n] };
            var origin = b[0].Start;
            for (int i = 0; i < n; i++)
            {
                r.Hours[i] = (b[i].Start - origin).TotalHours + (b[i].End - b[i].Start).TotalHours / 2;
                r.Parts[i] = b[i].Part;
            }
            double span = (b[n-1].End - origin).TotalSeconds;
            r.Coverage = span > 0 ? Math.Min(1, b.Sum(x => x.Seconds) / span) : 0;
            void Add(string name, Func<WaterfallSearch.Block,double> f)
            { r.Series.Add(new Series { Name = name, Values = b.Select(f).ToArray() }); }
            double Rate(WaterfallSearch.Block x, int k) { return x.Seconds > 0 ? x.Counts[k] / x.Seconds : double.NaN; }
            Add("Total", x => Rate(x, input.Groups));
            Add("Temperature", x => x.Temperature);
            Add("K-40 center", x => x.Center);
            Add("K-40 FWHM", x => x.Fwhm);
            for (int j = 0; j < input.Bands.Count; j++)
            {
                if (input.Bands[j].Name == "Channel" || r.Series.Count >= 52) continue;
                int k = input.Groups + 1 + j;
                Add(input.Bands[j].Name, x => Rate(x,k));
                Add(input.Bands[j].Name + " excluded", x => Rate(x,input.Groups) - Rate(x,k));
            }
            progress?.Invoke(10);
            // Lag is measured in hours. Pair only within the same continuous part.
            double step = Math.Max(1.0/3600, (r.Hours[n-1] - r.Hours[0]) / Math.Max(1,n-1));
            for (int x = 0; x < r.Series.Count; x++)
                for (int y = x; y < r.Series.Count; y++)
                    for (int lag = -3; lag <= 3; lag++)
                    {
                        token.ThrowIfCancellationRequested();
                        double sx=0,sy=0,xx=0,yy=0,xy=0; int count=0;
                        for (int i=0;i<n;i++)
                        {
                            int j=i+lag;
                            if(j<0 || j>=n || r.Parts[i]!=r.Parts[j]) continue;
                            double a=r.Series[x].Values[i], c=r.Series[y].Values[j];
                            if(!Fin(a)||!Fin(c)) continue;
                            sx+=a; sy+=c; xx+=a*a; yy+=c*c; xy+=a*c; count++;
                        }
                        double den=Math.Sqrt(Math.Max(0,xx-sx*sx/Math.Max(1,count))*Math.Max(0,yy-sy*sy/Math.Max(1,count)));
                        if(count>=4 && den>0) r.Correlations.Add(new Correlation { X=x,Y=y,Lag=lag,N=count,R=Math.Max(-1,Math.Min(1,(xy-sx*sy/count)/den)) });
                    }
            // Compute correlations after removing a linear trend independently in each part.
            var byPart = Enumerable.Range(0,n).ToLookup(i=>r.Parts[i]);
            progress?.Invoke(20);
            var detrended = r.Series.Select(z => Detrend(z.Values, r.Hours, byPart, token)).ToArray();
            foreach(var c in r.Correlations)
            {
                token.ThrowIfCancellationRequested();
                double sx=0,sy=0,xx=0,yy=0,xy=0; int count=0;
                for(int i=0;i<n;i++)
                {
                    int j=i+c.Lag;
                    if(j<0||j>=n||r.Parts[i]!=r.Parts[j]) continue;
                    double a=detrended[c.X][i], b1=detrended[c.Y][j];
                    if(!Fin(a)||!Fin(b1)) continue;
                    sx+=a;sy+=b1;xx+=a*a;yy+=b1*b1;xy+=a*b1;count++;
                }
                double den=Math.Sqrt(Math.Max(0,xx-sx*sx/Math.Max(1,count))*Math.Max(0,yy-sy*sy/Math.Max(1,count)));
                c.Detrended=count>=4 && den>0 ? Math.Max(-1,Math.Min(1,(xy-sx*sy/count)/den)) : double.NaN;
            }
            progress?.Invoke(30);
            // Generalized Lomb-Scargle with floating mean and linear trend.
            double duration=r.Hours[n-1]-r.Hours[0];
            if(duration>=4)
            {
                double min=Math.Max(2*step,1), max=duration/2;
                for(int si=0;si<4;si++)
                foreach(double period in Enumerable.Range(0,120).Select(p=>min*Math.Pow(max/min,p/119.0)).Concat(new[]{12d,24,168}).Where(v=>v>=min && v<=max).Distinct().OrderBy(v=>v))
                {
                    token.ThrowIfCancellationRequested();

                    double Power(int lo,int hi)
                    {
                        var rows=Enumerable.Range(lo,hi-lo).Where(i=>Fin(r.Series[si].Values[i])).ToArray();
                        if(rows.Length<8) return double.NaN;
                        double[,] a=new double[4,5];
                        foreach(int i in rows)
                        {
                            double t=r.Hours[i], w=2*Math.PI*t/period;
                            double[] v={1,t/Math.Max(1,duration),Math.Cos(w),Math.Sin(w)};
                            for(int j=0;j<4;j++){for(int k=0;k<4;k++) a[j,k]+=v[j]*v[k]; a[j,4]+=v[j]*r.Series[si].Values[i];}
                        }
                        double baseline=0, full=0;
                        double[] Fit(int m)
                        {
                            var q=new double[m,m+1];
                            for(int j=0;j<m;j++){for(int k=0;k<m;k++) q[j,k]=a[j,k];q[j,m]=a[j,4];}
                            for(int j=0;j<m;j++)
                            {
                                int pivot=j; for(int k=j+1;k<m;k++) if(Math.Abs(q[k,j])>Math.Abs(q[pivot,j])) pivot=k;
                                if(Math.Abs(q[pivot,j])<1e-10) return null;
                                for(int k=j;k<=m;k++){double tmp=q[j,k];q[j,k]=q[pivot,k];q[pivot,k]=tmp;}
                                double d=q[j,j];for(int k=j;k<=m;k++) q[j,k]/=d;
                                for(int h=0;h<m;h++) if(h!=j){d=q[h,j];for(int k=j;k<=m;k++) q[h,k]-=d*q[j,k];}
                            }
                            return Enumerable.Range(0,m).Select(j=>q[j,m]).ToArray();
                        }
                        var f=Fit(4); var g=Fit(2); if(f==null||g==null) return double.NaN;
                        foreach(int i in rows)
                        {
                            double t=r.Hours[i], y=r.Series[si].Values[i], w=2*Math.PI*t/period;
                            baseline+=Math.Pow(y-g[0]-g[1]*t/Math.Max(1,duration),2);
                            full+=Math.Pow(y-f[0]-f[1]*t/Math.Max(1,duration)-f[2]*Math.Cos(w)-f[3]*Math.Sin(w),2);
                        }
                        return baseline>0 ? Math.Max(0,1-full/baseline) : 0;
                    }
                    r.Periods.Add(new Period { Series=si, Hours=period, Power=Power(0,n*2/3), ValidationPower=Power(n*2/3,n),
                        Coverage=r.Coverage, Cycles=duration/period });
                }
            }
            progress?.Invoke(50);
            return r;
        }

        internal static List<Model> FitModels(WaterfallSearch.Result input, CancellationToken token, Action<int> progress)
        {
            var b=input.Blocks;
            int n=b.Count;
            var matrix=new double[n][];
            for(int i=0;i<n;i++)
            {
                token.ThrowIfCancellationRequested();
                double sum=0; for(int j=0;j<input.Groups;j++) sum+=b[i].Counts[j];
                matrix[i]=new double[input.Groups];
                for(int j=0;j<input.Groups;j++) matrix[i][j]=sum>0 ? b[i].Counts[j]/sum : 0;
            }
            var models=new List<Model>();
            int ranks=Math.Min(4,Math.Min(n/4,input.Groups)), last=50;
            void Report(double fraction)
            {
                int value=50+(int)(49*(models.Count+fraction)/(4*ranks));
                if(value>last) { last=value; progress?.Invoke(value); }
            }
            // With the same seed, deflation gives identical prefixes for all requested
            // PCA/Robust ranks. NMF updates all factors jointly and needs separate fits.
            Fit(matrix,"PCA",ranks,1,token,models.Add,Report);
            for(int rank=1;rank<=ranks;rank++)
                for(int seed=1;seed<=2;seed++)
                    Fit(matrix,"NMF",rank,seed,token,models.Add,Report);
            Fit(matrix,"Robust",ranks,1,token,models.Add,Report);
            foreach(var m in models.Where(m=>m.Method=="NMF"))
            {
                var other=models.FirstOrDefault(z=>z.Method==m.Method && z.Rank==m.Rank && z.Seed!=m.Seed);
                if(other!=null) m.Stability=Similarity(m,other);
            }
            token.ThrowIfCancellationRequested();
            progress?.Invoke(100);
            return models;
        }

        static double Similarity(Model a,Model b)
        {
            var used=new HashSet<int>(); double total=0;
            foreach(var c in a.Components)
            {
                int best=-1; double score=-1;
                for(int k=0;k<b.Components.Count;k++)
                {
                    if(used.Contains(k)) continue;
                    var v=b.Components[k].Shape; double dot=0,aa=0,bb=0;
                    for(int j=0;j<v.Length;j++){dot+=c.Shape[j]*v[j];aa+=c.Shape[j]*c.Shape[j];bb+=v[j]*v[j];}
                    double sim=aa*bb>0 ? Math.Abs(dot)/Math.Sqrt(aa*bb) : 0;
                    if(sim>score){score=sim;best=k;}
                }
                if(best>=0){used.Add(best);total+=score;}
            }
            return total/Math.Max(1,a.Components.Count);
        }

        static double[] Detrend(double[] values,double[] time,ILookup<int,int> byPart,CancellationToken token)
        {
            var output=(double[])values.Clone();
            foreach(var part in byPart)
            {
                token.ThrowIfCancellationRequested();
                var ids=part.Where(i=>Fin(values[i])).ToArray();
                if(ids.Length<3) { foreach(int i in ids) output[i]=double.NaN; continue; }
                double t=ids.Average(i=>time[i]), y=ids.Average(i=>values[i]);
                double v=ids.Sum(i=>Math.Pow(time[i]-t,2));
                double slope=v>0 ? ids.Sum(i=>(time[i]-t)*(values[i]-y))/v : 0;
                foreach(int i in ids) output[i]=values[i]-y-slope*(time[i]-t);
            }
            return output;
        }

        static void Fit(double[][] x,string method,int rank,int seed,CancellationToken token,
            Action<Model> publish, Action<double> report)
        {
            token.ThrowIfCancellationRequested();
            int n=x.Length, d=x[0].Length, train=n*4/5;
            var rng=new Random(seed);
            var shapes=new List<double[]>(); var weights=new List<double[]>();
            var residual=x.Select(row=>(double[])row.Clone()).ToArray();
            void Snapshot()
            {
                var m=new Model { Method=method,Rank=shapes.Count,Seed=seed };
                var errors=residual.Select(row=>Math.Sqrt(row.Sum(z=>z*z)/d)).ToArray();
                m.Error=errors.Skip(train).Average();
                m.SSE=residual.Skip(train).Sum((double[] row)=>row.Sum((double z)=>z*z));
                for(int k=0;k<shapes.Count;k++) m.Components.Add(new Component { Shape=shapes[k],Weight=weights[k],Residual=errors });
                publish(m);
            }
            if(method=="PCA" || method=="Robust")
            {
                var mean=new double[d];
                for(int j=0;j<d;j++) mean[j]=Enumerable.Range(0,train).Average(i=>x[i][j]);
                for(int i=0;i<n;i++) for(int j=0;j<d;j++) residual[i][j]-=mean[j];
                var norms=method=="Robust" ? new double[train] : null;
                var dots=new double[train];
                for(int k=0;k<rank;k++)
                {
                    var v=Enumerable.Range(0,d).Select(j=>rng.NextDouble()-0.5).ToArray();
                    double energy=0; for(int i=0;i<train;i++) for(int j=0;j<d;j++) energy+=residual[i][j]*residual[i][j];
                    bool extracted=false;
                    for(int iter=0;iter<35;iter++)
                    {
                        token.ThrowIfCancellationRequested();
                        var next=new double[d];
                        double robustScale=1;
                        for(int i=0;i<train;i++)
                        {
                            var row=residual[i];
                            double dot=0;for(int j=0;j<d;j++) dot+=row[j]*v[j];
                            dots[i]=dot;
                            if(norms!=null)
                            {
                                double q=0;
                                for(int j=0;j<d;j++) q+=Math.Pow(row[j]-dot*v[j],2);
                                norms[i]=Math.Sqrt(q);
                            }
                        }
                        if(norms!=null)
                        {
                            var sorted=(double[])norms.Clone();
                            Array.Sort(sorted); robustScale=Math.Max(1e-12,1.5*sorted[train/2]);
                        }
                        for(int i=0;i<train;i++)
                        {
                            double w=norms!=null ? 1/Math.Max(1,norms[i]/robustScale) : 1;
                            double scale=w*dots[i];
                            var row=residual[i];
                            for(int j=0;j<d;j++) next[j]+=scale*row[j];
                        }
                        report((iter+1)/35.0);
                        double norm=Math.Sqrt(next.Sum(z=>z*z)); if(norm<Math.Max(1e-20,energy*1e-12)) break; extracted=true;
                        for(int j=0;j<d;j++) v[j]=next[j]/norm;
                    }
                    if(!extracted)
                    {
                        // Larger requested ranks also stop at this same exhausted residual.
                        for(int remaining=k;remaining<rank;remaining++) Snapshot();
                        break;
                    }
                    var wgt=new double[n];
                    for(int i=0;i<n;i++)
                    {
                        for(int j=0;j<d;j++) wgt[i]+=residual[i][j]*v[j];
                        for(int j=0;j<d;j++) residual[i][j]-=wgt[i]*v[j];
                    }
                    shapes.Add(v);weights.Add(wgt);
                    Snapshot();
                }
            }
            else
            {
                for(int k=0;k<rank;k++)
                {
                    shapes.Add(Enumerable.Range(0,d).Select(j=>0.001+rng.NextDouble()*0.01).ToArray());
                    weights.Add(Enumerable.Range(0,n).Select(i=>0.1+rng.NextDouble()).ToArray());
                }
                var next=new double[rank];
                for(int iter=0;iter<40;iter++)
                {
                    token.ThrowIfCancellationRequested();
                    var hh=new double[rank,rank];
                    for(int k=0;k<rank;k++) for(int h=0;h<rank;h++)
                        for(int j=0;j<d;j++) hh[k,h]+=shapes[k][j]*shapes[h][j];
                    for(int i=0;i<n;i++)
                    {
                        var row=x[i];
                        for(int k=0;k<rank;k++)
                        {
                            var shape=shapes[k];
                            double num=0,den=0;
                            for(int j=0;j<d;j++) num+=row[j]*shape[j];
                            for(int h=0;h<rank;h++) den+=weights[h][i]*hh[h,k];
                            next[k]=weights[k][i]*num/Math.Max(1e-20,den);
                        }
                        for(int k=0;k<rank;k++) weights[k][i]=next[k];
                    }
                    var ww=new double[rank,rank];
                    for(int k=0;k<rank;k++) for(int h=0;h<rank;h++)
                        for(int i=0;i<train;i++) ww[k,h]+=weights[k][i]*weights[h][i];
                    var nextShapes=new double[rank][];
                    for(int k=0;k<rank;k++)
                    {
                        nextShapes[k]=new double[d];
                        // Traverse each row contiguously, preserving summation order per channel.
                        for(int i=0;i<train;i++)
                        {
                            var row=x[i];
                            double weight=weights[k][i];
                            for(int j=0;j<d;j++) nextShapes[k][j]+=row[j]*weight;
                        }
                        for(int j=0;j<d;j++)
                        {
                            double num=nextShapes[k][j],den=0;
                            for(int h=0;h<rank;h++) den+=ww[k,h]*shapes[h][j];
                            nextShapes[k][j]=shapes[k][j]*num/Math.Max(1e-20,den);
                        }
                    }
                    for(int k=0;k<rank;k++) shapes[k]=nextShapes[k];
                    report((iter+1)/50.0);
                }
                // Estimate holdout weights with the final training shapes fixed.
                var prediction=new double[d];
                for(int iter=0;iter<20;iter++)
                {
                    token.ThrowIfCancellationRequested();
                    for(int i=train;i<n;i++)
                        for(int k=0;k<rank;k++)
                        {
                            // Update each weight in sequence using all preceding updates.
                            Array.Clear(prediction,0,d);
                            for(int h=0;h<rank;h++)
                            {
                                double weight=weights[h][i];
                                var factor=shapes[h];
                                for(int j=0;j<d;j++) prediction[j]+=weight*factor[j];
                            }
                            var row=x[i];
                            var shape=shapes[k];
                            double num=0,den=0;
                            for(int j=0;j<d;j++)
                            {
                                num+=row[j]*shape[j];den+=prediction[j]*shape[j];
                            }
                            weights[k][i]*=num/Math.Max(1e-20,den);
                        }
                    report(0.8+(iter+1)/100.0);
                }
                for(int i=0;i<n;i++) for(int j=0;j<d;j++){residual[i][j]=x[i][j];for(int k=0;k<rank;k++) residual[i][j]-=weights[k][i]*shapes[k][j];}
                Snapshot();
            }
        }
    }
}
