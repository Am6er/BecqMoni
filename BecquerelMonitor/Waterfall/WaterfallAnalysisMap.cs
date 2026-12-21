using System;
using System.Drawing;
using System.Threading;

namespace BecquerelMonitor
{
    internal sealed partial class DocWaterfall
    {
        static bool AnalysisSigned(int layer) => layer==1 || layer==2 || layer==4 || layer==5 || layer==7 || layer==8 || layer==10;
        static int AnalysisWidth(View v,int x) => Math.Max(1,
            v.Left+(int)((long)(x+1)*(v.Right-v.Left)/v.Width) - v.Left-(int)((long)x*(v.Right-v.Left)/v.Width));
        static int AnalysisStart(View v,int x) => v.Left+(int)((long)x*(v.Right-v.Left)/v.Width);
        internal static double ResearchCell(int layer,double observed,double expected,double seconds,double total,double referenceTotal)
        {
            if(seconds<=0 || double.IsNaN(observed)) return double.NaN;
            if(layer==0 || layer==11) return observed;
            if(layer==3) return observed/seconds;
            if(double.IsNaN(expected)||double.IsInfinity(expected)||expected<0) return double.NaN;
            double delta=observed-expected;
            switch(layer)
            {
                case 1: case 10: return delta/seconds;
                case 4: return expected>=1 ? 100*delta/expected : double.NaN;
                case 2: case 5: return expected>0 ? delta/Math.Sqrt(expected) : double.NaN;
                case 6: return double.NaN; // Requires historical dispersion, see PositiveDeviation.
                case 7:
                    if(expected==0) return double.NaN;
                    double d=observed==0 ? 2*expected : 2*(observed*Math.Log(observed/expected)-delta);
                    return Math.Sign(delta)*Math.Sqrt(Math.Max(0,d));
                case 8: return total>0 && referenceTotal>0 ? observed/total-expected/referenceTotal : double.NaN;
                case 9: return expected/seconds;
                default: return double.NaN;
            }
        }
        static double ReferenceCount(View v,int x,double seconds)
        {
            if(v.ReferenceRates==null) return double.NaN;
            if(v.Grid!=null)
            {
                double left=v.Grid.First[x]*v.DisplayBinWidth, right=Math.Min(v.Grid.Limit,v.Grid.End[x]*v.DisplayBinWidth);
                double total=0;
                for(int c=(int)left;c<right && c<v.ReferenceRates.Length;c++)
                    total+=v.ReferenceRates[c]*(Math.Min(right,c+1)-Math.Max(left,c));
                return total*seconds;
            }
            int a=AnalysisStart(v,x), b=a+AnalysisWidth(v,x);
            if(a<0 || b>v.ReferenceRates.Length) return double.NaN;
            double sum=0; for(int c=a;c<b;c++) sum+=v.ReferenceRates[c];
            return sum*seconds;
        }
        // Deviation Display with a trailing 300-bin baseline, in the visible
        // time projection only. Never include the current bin in its baseline.
        struct PositiveDeviation
        {
            double mean, m2;
            int n;
            internal double Next(WaterfallOverview data,int x,int y,int width,int group,out double expected)
            {
                double rate=data.Values[y*width+x]*group;
                double seconds=data.Exposure[y];
                if(data.Events[y]!=null) { n=0; mean=m2=0; }
                expected=n==300 ? mean*seconds : double.NaN;
                if(seconds<=0 || double.IsNaN(rate)) { n=0; mean=m2=0; return double.NaN; }
                double value=n==300 && m2>1e-14 ? Math.Max(0,(rate-mean)/(2*Math.Sqrt(m2/299))-1) : double.NaN;
                if(n==300)
                {
                    double previous=data.Values[(y-300)*width+x]*group, old=mean;
                    mean+=(mean-previous)/299;
                    m2=Math.Max(0,m2-(previous-old)*(previous-mean));
                    n--;
                }
                double dx=rate-mean;
                mean+=dx/++n;
                m2+=dx*(rate-mean);
                return value;
            }
        }

        static void AnalysisCell(View v,WaterfallOverview data,int x,int y,out double observed,out double expected,out double value)
        {
            int w=v.Width, width=v.Grid==null ? AnalysisWidth(v,x) : v.Grid.End[x]-v.Grid.First[x];
            double seconds=data.Exposure[y];
            observed=data.Values[y*w+x]*seconds*(v.Grid!=null ? v.Grid.End[x]-v.Grid.First[x] : width);
            if(v.Layer==6)
            {
                var history=new PositiveDeviation();
                value=expected=double.NaN;
                for(int i=0;i<=y;i++) value=history.Next(data,x,i,w,width,out expected);
                return;
            }
            if(v.Layer==2)
            {
                double counts=0, exposure=0;
                for(int j=0;j<data.Rate.Length;j++)
                    if(data.Exposure[j]>0 && !float.IsNaN(data.Values[j*w+x]))
                    {counts+=data.Values[j*w+x]*data.Exposure[j]*width;exposure+=data.Exposure[j];}
                expected=exposure>0 ? counts/exposure*seconds : double.NaN;
            }
            else expected=ReferenceCount(v,x,seconds);
            double total=data.Rate[y]*seconds, refTotal=0;
            if(v.Layer==8 && v.ReferenceRates!=null)
                foreach(double rate in v.ReferenceRates) refTotal+=rate*seconds;
            value=ResearchCell(v.Layer,observed,expected,seconds,total,refTotal);
        }
        static float[] AnalysisValues(View view,WaterfallOverview data,CancellationToken token,out double[] profile)
        {
            profile=null;
            if(view.Layer==0) return data.Values;
            int width=view.Width,height=data.Rate.Length;
            var result=new float[data.Values.Length];
            if(view.Layer==2) profile=new double[width];
            double refTotal=0;
            if(view.ReferenceRates!=null) foreach(double v in view.ReferenceRates) refTotal+=v;
            for(int x=0;x<width;x++)
            {
                token.ThrowIfCancellationRequested();
                double pooled=0, live=0;
                if(view.Layer==2)
                    for(int j=0;j<height;j++)
                        if(data.Exposure[j]>0 && !float.IsNaN(data.Values[j*width+x]))
                        {pooled+=data.Values[j*width+x]*data.Exposure[j];live+=data.Exposure[j];}
                int group=AnalysisWidth(view,x);
                if(view.Grid!=null) group=view.Grid.End[x]-view.Grid.First[x];
                double reference=view.Layer==2 ? (live>0 ? pooled/live*group : double.NaN) : ReferenceCount(view,x,1);
                var history=new PositiveDeviation();
                double squares=0;int n=0;
                for(int y=0;y<height;y++)
                {
                    double seconds=data.Exposure[y], observed=data.Values[y*width+x]*seconds*group;
                    double value=view.Layer==6 ? history.Next(data,x,y,width,group,out _) : ResearchCell(view.Layer,observed,reference*seconds,seconds,data.Rate[y]*seconds,refTotal*seconds);
                    result[y*width+x]=(float)value;
                    if(view.Layer==2 && !double.IsNaN(value)){squares+=value*value;n++;}
                }
                if(profile!=null) profile[x]=n>1 ? Math.Sqrt(squares/n) : double.NaN;
            }
            return result;
        }
        static Color SignedColor(double value)
        {
            double t=Math.Min(1,Math.Abs(value));
            Color start=Color.FromArgb(35,48,65), end=value<0 ? Color.DeepSkyBlue : Color.Gold;
            if(value>0 && t>0.6)
            {
                start=Color.Gold;end=Color.OrangeRed;t=(t-0.6)/0.4;
            }
            else if(value>0) t/=0.6;
            return Color.FromArgb((int)(start.R+t*(end.R-start.R)),(int)(start.G+t*(end.G-start.G)),(int)(start.B+t*(end.B-start.B)));
        }
        void DrawVariability(Graphics g,Rectangle plot)
        {
            var profile=frame.Profile;
            double max=1;
            foreach(double value in profile) if(value>max) max=value;
            int Y(double value) => plot.Bottom-(int)(plot.Height*PlotFraction(value,max,frame.View.Scale));
            int y=Y(1);
            g.DrawLine(Pens.SlateGray,plot.Left,y,plot.Right,y);
            TextAt(g,WaterfallText.Get("MapSdiqScope"),Ink,plot.Left,plot.Top,Math.Min(plot.Width,170));
            for(int i=0;i<profile.Length;i++)
            {
                if(double.IsNaN(profile[i])) continue;
                int x=plot.Left+(int)((i+0.5)*plot.Width/profile.Length);
                int topY=Y(profile[i]);
                g.DrawLine(Pens.Gold,x,plot.Bottom,x,topY);
            }
        }
    }
}
