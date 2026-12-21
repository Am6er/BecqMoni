using System;
using System.Collections.Generic;
using System.Linq;

namespace BecquerelMonitor
{
    internal static partial class WaterfallCalibrationStudy
    {
        internal sealed class TimePoint
        {
            public double Seconds, Midpoint, EdgeRate;
            public double Center=double.NaN, Error=double.NaN;
            public double Weight => 1/(Error*Error+0.125);
        }

        // Small, well-resolved movements can coexist with a useful comparison.
        // Keep them visible. Only veto a common transform for a substantial
        // fraction of the observed resolution, or if resolution is unknown.
        static double ResolutionLimit(Peak p)
        {
            return p.WidthUsable ? Math.Min(p.BackgroundFwhm,p.SampleFwhm)/4 : 0;
        }

        // Fit centres in original channels. No shared estimate of the background
        // is subtracted from the blocks, and no search windows are reused.
        internal static void CheckTime(Result r, AswfSlice[] blocks, AswfSlice[] sides,
            PolynomialEnergyCalibration scale)
        {
            if(blocks==null || blocks.Length==0) return;
            int n=blocks[0].Counts.Length;
            var axis=Energies(scale,r.Edge==EdgeRole.Regular?n:n-1);
            if(axis==null) return;
            var anchor=r.Peaks.Where(p=>p.Accepted).OrderByDescending(p=>p.Energy==1461)
                .ThenBy(p=>p.SampleError/p.SampleCenter).FirstOrDefault();
            if(anchor!=null) r.TimeEnergy=anchor.Energy;
            double elapsed=0;
            foreach(var part in blocks)
            {
                var point=new TimePoint { Midpoint=elapsed+part.Seconds/2, Seconds=part.Seconds,
                    EdgeRate=part.Counts[n-1]/part.Seconds };
                double c,e;
                if(anchor!=null && Centroid(part.Counts,axis,scale.ChannelToEnergy(anchor.SampleCenter),out c,out e) && c>1 && e<0.015*c)
                { point.Center=c; point.Error=e; }
                r.Timeline.Add(point);
                elapsed+=part.Seconds;
            }
            if(sides!=null && sides.Length==2 && anchor!=null)
            {
                double a,b,ea,eb;
                if(Centroid(sides[0].Counts,axis,scale.ChannelToEnergy(anchor.BackgroundCenter),out a,out ea) &&
                   Centroid(sides[1].Counts,axis,scale.ChannelToEnergy(anchor.BackgroundCenter),out b,out eb))
                {
                    r.SideDifference=b-a;
                    r.SideError=Math.Sqrt(ea*ea+eb*eb+0.125);
                    if(Math.Abs(b-a)>5*r.SideError && Math.Abs(b-a)>ResolutionLimit(anchor))
                    {
                        r.SidesDisagree=true;
                        if(!r.Suspect) r.Block(Decision.Incompatible);
                    }
                }
            }
            var points=r.Timeline.Where(p=>Finite(p.Center)).ToArray();
            r.TimeBlocks=points.Length;
            if(points.Length<6 || points.Length*3<2*blocks.Length) return;
            double mean=points.Sum(p=>p.Weight*p.Center)/points.Sum(p=>p.Weight);
            double constant=points.Sum(p=>p.Weight*Math.Pow(p.Center-mean,2));
            double Fit(Func<TimePoint,double> x,out double amplitude)
            {
                double t=points.Sum(p=>p.Weight*x(p))/points.Sum(p=>p.Weight);
                double denominator=points.Sum(p=>p.Weight*Math.Pow(x(p)-t,2));
                double slope=points.Sum(p=>p.Weight*(x(p)-t)*(p.Center-mean))/denominator;
                amplitude=slope*(x(points.Last())-x(points.First()))/mean;
                return points.Sum(p=>p.Weight*Math.Pow(p.Center-mean-slope*(x(p)-t),2));
            }
            double span;
            double linear=Fit(p=>p.Midpoint,out span);
            double step=double.PositiveInfinity,jump=0;
            for(int i=2;i<=points.Length-2;i++)
            {
                double size;
                double trial=Fit(p=>p.Midpoint<points[i].Midpoint?0:1,out size);
                if(trial<step) { step=trial; jump=size; }
            }
            // The change point is selected, not fixed in advance. Require
            // both a large improvement and a good fit before naming a pattern.
            double limit=4*(points.Length-2);
            if(constant-Math.Min(linear,step)>25 || constant>4*(points.Length-1))
            {
                if(linear<=limit && step-linear>6) { r.TimePattern=Trend.Linear; r.TimeSpanGain=span; }
                else if(step<=limit && linear-step>10) { r.TimePattern=Trend.Step; r.TimeSpanGain=jump; }
                else r.TimePattern=Trend.Irregular;
                double excursion=Finite(r.TimeSpanGain) ? Math.Abs(r.TimeSpanGain*mean) :
                    points.Max(p=>p.Center)-points.Min(p=>p.Center);
                if(!r.Suspect && excursion>ResolutionLimit(anchor)) r.Block(Decision.ShapeChanged);
            }
            else r.TimePattern=Trend.Constant;
        }
    }
}
