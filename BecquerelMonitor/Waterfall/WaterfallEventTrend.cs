using System;
using System.Collections.Generic;
using System.Threading;

namespace BecquerelMonitor
{
    internal static class WaterfallEventTrend
    {
        internal sealed class Result
        {
            public double Difference, Error, CountingError;
            public int Lags, Blocks;
        }

        // Weighted linear rate trend plus an event step. The sandwich variance
        // uses Bartlett weights to account for serial correlation of block scores.
        internal static Result Evaluate(WaterfallSearch.Result coverage,long first,long last,
            long low,long high,CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if(coverage==null || low<0 || first<=low || last<first || high<=last ||
                coverage.Groups<1 || coverage.Limited) return null;
            var selected=new List<WaterfallSearch.Block>();
            long next=low;
            int part=-1;
            foreach(var b in coverage.Blocks)
            {
                token.ThrowIfCancellationRequested();
                if(b.Last<low) continue;
                if(b.First>high) break;
                if(b.First!=next || b.Last<b.First || b.Last>high ||
                    b.First<first && b.Last>=first || b.First<=last && b.Last>last ||
                    b.Counts==null || b.Counts.Length<=coverage.Groups ||
                    !(b.Seconds>0) || double.IsInfinity(b.Seconds) ||
                    double.IsNaN(b.Counts[coverage.Groups]) || double.IsInfinity(b.Counts[coverage.Groups]) ||
                    b.Counts[coverage.Groups]<0 || part!=-1 && part!=b.Part) return null;
                part=b.Part;
                selected.Add(b);
                next=b.Last+1;
            }
            int n=selected.Count;
            if(next!=high+1 || n<12) return null;
            var t=new double[n]; var d=new double[n]; var y=new double[n]; var w=new double[n];
            double elapsed=0,sw=0,st=0,sd=0,sy=0;
            int before=0,inside=0,after=0;
            for(int i=0;i<n;i++)
            {
                var b=selected[i]; w[i]=b.Seconds;
                t[i]=(elapsed+w[i]/2)/3600; elapsed+=w[i];
                d[i]=b.First>=first && b.Last<=last?1:0;
                if(d[i]>0) inside++; else if(b.Last<first) before++; else after++;
                y[i]=b.Counts[coverage.Groups]/w[i];
                sw+=w[i];st+=w[i]*t[i];sd+=w[i]*d[i];sy+=w[i]*y[i];
            }
            if(before<2 || inside<2 || after<2) return null;
            double mt=st/sw,md=sd/sw,my=sy/sw,tt=0,td=0,ty=0;
            for(int i=0;i<n;i++)
            {
                double dt=t[i]-mt;
                tt+=w[i]*dt*dt;td+=w[i]*dt*(d[i]-md);ty+=w[i]*dt*(y[i]-my);
            }
            if(!(tt>0)) return null;
            double den=0,num=0;
            var r=new double[n]; var q=new double[n];
            for(int i=0;i<n;i++)
            {
                r[i]=d[i]-md-(td/tt)*(t[i]-mt);
                q[i]=y[i]-my-(ty/tt)*(t[i]-mt);
                den+=w[i]*r[i]*r[i]; num+=w[i]*r[i]*q[i];
            }
            if(!(den>1e-12*sw)) return null;
            double c=num/den;
            var z=new double[n];
            double meanSeconds=elapsed/n;
            int lag=(int)Math.Min(n/4,Math.Ceiling(600/meanSeconds));
            double counting=0;
            for(int i=0;i<n;i++)
            {
                z[i]=w[i]*r[i]*(q[i]-c*r[i])/den;
                // The fitted residual in a very short event can vanish even
                // for a noisy measurement. Retain the Poisson variance floor.
                counting+=r[i]*r[i]*selected[i].Counts[coverage.Groups]/(den*den);
            }
            double variance=0;
            for(int i=0;i<n;i++) variance+=z[i]*z[i];
            for(int h=1;h<=lag;h++)
            {
                token.ThrowIfCancellationRequested();
                double cov=0;
                for(int i=h;i<n;i++) cov+=z[i]*z[i-h];
                variance+=2*(1-h/(lag+1.0))*cov;
            }
            if(variance<0 || !(counting>0) || double.IsInfinity(counting) || double.IsNaN(variance) || double.IsInfinity(variance) || double.IsNaN(c) || double.IsInfinity(c)) return null;
            return new Result { Difference=c,Error=Math.Sqrt(variance),CountingError=Math.Sqrt(counting),Lags=lag,Blocks=n };
        }
    }
}
