using System;
using System.Collections.Generic;
using System.Linq;

namespace BecquerelMonitor
{
    internal static partial class WaterfallCalibrationStudy
    {
        internal enum Decision { Insufficient, Stable, Compensable, ShapeChanged, Incompatible }
        internal enum ResponseModel { Unknown, Stable, Gain, OffsetGain, Broader, Continuous, TwoScales }
        internal enum EdgeRole { Unknown, Regular, Overflow }
        internal enum Trend { Insufficient, Constant, Linear, Step, Irregular }

        internal sealed class Peak
        {
            public double Energy, SampleCenter, BackgroundCenter, SampleFwhm, BackgroundFwhm;
            public double SampleError, BackgroundError, SampleWidthError, BackgroundWidthError;
            public bool Validation, Accepted, WidthUsable, WidthChanged;
        }
        internal sealed class Result
        {
            public bool CanAlign, Suspect, IsMixture, SingleAnchor;
            public Decision State;
            public ResponseModel Model;
            public EdgeRole Edge;
            public bool EdgeSensitive, OverflowLike, SearchDrift, WidthChange, CenterMismatch, AmbiguousShape, Limited;
            public double EdgeSample, EdgeReference, EdgeEffect=double.NaN, GainError=double.NaN;
            public Trend TimePattern;
            public int TimeBlocks;
            public bool SidesDisagree, UnresolvedShape, ProfileWidth, OffCenter;
            public double StableScore=double.NaN, GainScore=double.NaN, AffineScore=double.NaN;
            public double SideDifference=double.NaN, SideError=double.NaN, TimeEnergy=double.NaN;
            public readonly List<TimePoint> Timeline=new List<TimePoint>();
            public double TimeSpanGain=double.NaN;
            public double Offset = double.NaN, Gain = double.NaN;
            public double PeakValidationDeviance = double.NaN, ValidationDeviance = double.NaN, MixtureDeviance = double.NaN;
            public double MixtureGain = double.NaN, MixtureFraction = double.NaN, MixtureBase=double.NaN;
            public double SingleOffset = double.NaN, SingleGain = double.NaN, Broadening = double.NaN;
            public double DriftDeviance=double.NaN, DriftFrom=double.NaN, DriftTo=double.NaN;
            public double AddedLineChannel = double.NaN, AddedLineCounts = double.NaN, AddedLineValidationDeviance = double.NaN;
            public List<Peak> Peaks = new List<Peak>();

            public void Block(Decision reason)
            {
                State=reason;
                Suspect=reason==Decision.Incompatible || reason==Decision.ShapeChanged;
                CanAlign=false;
                Offset=Gain=double.NaN;
            }
        }
        static bool Finite(double x) { return !double.IsNaN(x) && !double.IsInfinity(x); }
        static bool MeasureWindow(long[] counts, double[] energy, double target, out double center, out double width, out double error)
        {
            center = width = error = double.NaN;
            double f = 0.07 * Math.Sqrt(662 * target);
            int a = Array.BinarySearch(energy, target - 1.5 * f);
            int b = Array.BinarySearch(energy, target + 1.5 * f);
            if (a < 0) a = ~a;
            if (b < 0) b = ~b;
            if (a < 0 || b >= energy.Length || b - a < 12) return false;
            int side = Math.Max(2, (b - a) / 5);
            double left = 0, right = 0;
            for (int i = 0; i < side; i++) { left += counts[a+i]; right += counts[b-1-i]; }
            left /= side; right /= side;
            double sum = 0, m = 0, noise = 0;
            for (int i = a + side; i < b - side; i++)
            {
                double baseline = left + (right-left)*(i-a)/(b-a-1);
                double net = counts[i] - baseline;
                sum += net; m += i * net;
                noise += counts[i] + baseline;
            }
            if (sum <= 5 * Math.Sqrt(Math.Max(0, noise)) || sum <= 0) return false;
            center = m / sum;
            double v = 0, uncertainty = 0;
            for (int i = a + side; i < b - side; i++)
            {
                double baseline = left + (right-left)*(i-a)/(b-a-1);
                double dx = i-center;
                v += (counts[i]-baseline)*dx*dx;
                uncertainty += (counts[i]+baseline)*dx*dx;
            }
            if (v <= 0) return false;
            width = 2.35482 * Math.Sqrt(v / sum);
            error = Math.Sqrt(Math.Max(0, uncertainty)) / sum;
            return Finite(width) && width >= 2 && width < (b-a)*0.55 && Finite(error) && error > 0;
        }
        // Keep the centroid local, but locate half-height crossings in a
        // wider interval. The local second moment truncates broad peak wings.
        internal static double HalfHeight(long[] counts, double[] energy, double center, double target)
        {
            double nominal=0.07*Math.Sqrt(662*target);
            int a=Array.BinarySearch(energy,target-2.5*nominal);
            int b=Array.BinarySearch(energy,target+2.5*nominal);
            if(a<0) a=~a;
            if(b<0) b=~b;
            if(a==0 || b>=counts.Length || b-a<15 || center<=a || center>=b-1) return double.NaN;
            int side=(b-a)/5;
            double left=0,right=0;
            for(int i=0;i<side;i++) { left+=counts[a+i]; right+=counts[b-1-i]; }
            left/=side; right/=side;
            int radius=Math.Max(0,(b-a)/100);
            double Net(int i)
            {
                double sum=0;
                for(int j=i-radius;j<=i+radius;j++) sum+=counts[j];
                return sum/(2*radius+1)-(left+(right-left)*(i-a-0.5*(side-1))/(b-a-side));
            }
            int top=(int)Math.Round(center), reach=Math.Max(1,(b-a)/20);
            int low=Math.Max(a+side,top-reach), high=Math.Min(b-1-side,top+reach);
            if(low>=high) return double.NaN;
            top=low;
            for(int i=low+1;i<=high;i++) if(Net(i)>Net(top)) top=i;
            double half=Net(top)/2;
            if(!(half>0)) return double.NaN;
            int l=top,r=top;
            while(l>a+side && Net(l)>half) l--;
            while(r<b-side-1 && Net(r)>half) r++;
            if(l==a+side || r==b-side-1 || l>=center || r<=center) return double.NaN;
            double start=l+(half-Net(l))/(Net(l+1)-Net(l));
            double end=r-(half-Net(r))/(Net(r-1)-Net(r));
            return end-start;
        }

        static bool Measure(long[] counts, double[] energy, double target, out double center, out double width, out double error)
        {
            center=width=error=double.NaN;
            double nominal=target;
            for(int iteration=0;iteration<5;iteration++)
            {
                if(!MeasureWindow(counts,energy,target,out center,out width,out error)) return false;
                int k=(int)Math.Floor(center);
                if(k<0 || k+1>=energy.Length) return false;
                double next=energy[k]+(center-k)*(energy[k+1]-energy[k]);
                if(Math.Abs(next-nominal)>0.12*nominal) return false;
                target=next;
            }
            return true;
        }
        static double[] Energies(PolynomialEnergyCalibration scale, int n)
        {
            if (scale == null || n < 20) return null;
            var e = new double[n];
            for (int i=0;i<n;i++) { e[i]=scale.ChannelToEnergy(i); if (!Finite(e[i]) || (i>0 && e[i]<=e[i-1])) return null; }
            return e;
        }
        static bool Fit(List<Peak> peaks, bool offset, out double a, out double g)
        {
            a=0; g=double.NaN;
            double sw=0, sx=0, sy=0, sxx=0, sxy=0;
            foreach (var p in peaks.Where(p=>p.Accepted && !p.Validation))
            {
                double w=1/(p.SampleError*p.SampleError+p.BackgroundError*p.BackgroundError+0.125);
                double x=p.BackgroundCenter, y=p.SampleCenter;
                sw+=w; sx+=w*x; sy+=w*y; sxx+=w*x*x; sxy+=w*x*y;
            }
            if (sw<=0) return false;
            if (offset)
            {
                double den=sxx-sx*sx/sw;
                if (den<=0) return false;
                g=(sxy-sx*sy/sw)/den; a=(sy-g*sx)/sw;
            }
            else { if(sxx<=0) return false; g=sxy/sxx; }
            return Finite(g) && Finite(a) && g>0.8 && g<1.2 && Math.Abs(a)<100;
        }
        static double Score(List<Peak> peaks, double a, double g, bool validation)
        {
            double q=0;
            foreach(var p in peaks.Where(p=>p.Accepted && p.Validation==validation))
            {
                double d=p.SampleCenter-a-g*p.BackgroundCenter;
                q+=d*d/(p.SampleError*p.SampleError+g*g*p.BackgroundError*p.BackgroundError+0.125);
            }
            return q;
        }
        // Local Poisson fit: linear continuum (two nonnegative endpoints),
        // Gaussian height, centre and log(sigma). The inverse expected information
        // includes the covariance with both background endpoints and the height.
        static bool Solve(double[,] a, double[] x)
        {
            const int n=5;
            for (int k=0;k<n;k++)
            {
                int pivot=k;
                for(int i=k+1;i<n;i++) if(Math.Abs(a[i,k])>Math.Abs(a[pivot,k])) pivot=i;
                if(Math.Abs(a[pivot,k])<1e-12) return false;
                for(int j=k;j<=n;j++)
                {
                    double t=a[k,j]; a[k,j]=a[pivot,j]; a[pivot,j]=t;
                }
                double divisor=a[k,k];
                for(int j=k;j<=n;j++) a[k,j]/=divisor;
                for(int i=0;i<n;i++)
                {
                    if(i==k) continue;
                    double f=a[i,k];
                    for(int j=k;j<=n;j++) a[i,j]-=f*a[k,j];
                }
            }
            for(int i=0;i<n;i++) x[i]=a[i,n];
            return x.All(Finite);
        }

        static double Width(long[] counts,double[] energies,double energy,double center,out double error)
        {
            error=double.NaN;
            if(!Finite(center)) return double.NaN;
            int k=(int)Math.Round(center);
            if(k<1 || k>=counts.Length-2) return double.NaN;
            double f=0.07*Math.Sqrt(662*energy)/(energies[k+1]-energies[k]);
            if(!Finite(f) || f<3 || f>counts.Length/3.0) return double.NaN;
            int radius=(int)Math.Ceiling(2.2*f);
            if(k-radius<1 || k+radius>=counts.Length-1) return double.NaN;
            double left=0,right=0,area=0;
            int side=Math.Max(2,radius/4);
            for(int i=0;i<side;i++) { left+=counts[k-radius+i];right+=counts[k+radius-i]; }
            left/=side; right/=side;
            for(int i=k-radius;i<=k+radius;i++) area+=counts[i];
            double height=(area-(left+right)*(radius+0.5))/f;
            if(height<=0) return double.NaN;
            double[] p={left,right,height,center,Math.Log(f/2.35482)};
            var h=new double[5,6];
            var d=new double[5];
            var delta=new double[5];
            double Evaluate(double[] v,bool derivatives)
            {
                if(derivatives) Array.Clear(h,0,h.Length);
                double sigma=Math.Exp(v[4]), total=0;
                for(int i=k-radius;i<=k+radius;i++)
                {
                    double u=(i-k+radius)/(2.0*radius), z=(i-v[3])/sigma;
                    double g=Math.Exp(-0.5*z*z), y=Math.Max(1e-12,(1-u)*v[0]+u*v[1]+v[2]*g);
                    double x=counts[i];
                    total+=2*(y-x+(x>0 ? x*Math.Log(x/y) : 0));
                    if(!derivatives) continue;
                    d[0]=1-u; d[1]=u; d[2]=g; d[3]=v[2]*g*z/sigma; d[4]=v[2]*g*z*z;
                    for(int j=0;j<5;j++)
                    {
                        h[j,5]+=d[j]*(x-y)/y;
                        for(int l=0;l<5;l++) h[j,l]+=d[j]*d[l]/y;
                    }
                }
                return total;
            }
            for(int it=0;it<18;it++)
            {
                double old=Evaluate(p,true);
                if(!Solve(h,delta)) return double.NaN;
                bool improved=false;
                for(double step=1;step>=1.0/128;step*=0.5)
                {
                    var v=new double[5];
                    for(int j=0;j<5;j++) v[j]=p[j]+step*delta[j];
                    v[0]=Math.Max(0,v[0]);v[1]=Math.Max(0,v[1]);
                    if(v[2]<=0 || Math.Abs(v[3]-center)>0.55*f ||
                       Math.Exp(v[4])<0.12*f || Math.Exp(v[4])>1.1*f) continue;
                    if(Evaluate(v,false)>=old-1e-6) continue;
                    p=v;improved=true;break;
                }
                if(!improved) break;
            }
            double q=Evaluate(p,true), width=2.35482*Math.Exp(p[4]);
            double dof=2*radius-4;
            // Allow moderate overdispersion but inflate the information-based error below.
            if(!(width>0.3*f && width<2.5*f) || !Finite(q) || Math.Abs(p[3]-center)>0.45*f ||
               q>Math.Max(2*dof,dof+6*Math.Sqrt(2*dof))) return double.NaN;
            for(int j=0;j<5;j++) h[j,5]=j==4?1:0;
            if(!Solve(h,delta) || !(delta[4]>0) || delta[4]>0.04) return double.NaN;
            error=width*Math.Sqrt(delta[4]*Math.Max(1,q/dof));
            return error<=0.2*width ? width : double.NaN;
        }

        internal static bool Centroid(long[] counts,double[] e,double target,out double center,out double error)
        {
            double width;
            return Measure(counts,e,target,out center,out width,out error);
        }

        public static Result Analyze(AswfSlice sample, AswfSlice background, PolynomialEnergyCalibration scale, double[] selectedAnchors = null)
        {
            return Assess(sample,background,scale,selectedAnchors,EdgeRole.Unknown);
        }

        internal static Result Assess(AswfSlice sample,AswfSlice background,PolynomialEnergyCalibration scale,
            double[] selectedAnchors,EdgeRole role)
        {
            var r=new Result { Edge=role };
            if(sample==null || background==null || sample.Counts==null || background.Counts==null ||
                sample.Counts.Length!=background.Counts.Length || !(sample.Seconds>0) || !(background.Seconds>0) ||
                !Finite(sample.Seconds) || !Finite(background.Seconds)) return r;
            int n=sample.Counts.Length;
            var e=Energies(scale,n);
            if(e==null || sample.Counts.Any(v=>v<0) || background.Counts.Any(v=>v<0)) return r;
            r.EdgeSample=sample.Counts[n-1]/sample.Seconds;
            r.EdgeReference=background.Counts[n-1]/background.Seconds;
            long[] Physical(long[] counts)
            {
                if(role==EdgeRole.Regular || counts[n-1]==0) return counts;
                var copy=(long[])counts.Clone();
                copy[n-1]=0;
                return copy;
            }
            var x=Physical(sample.Counts);
            var y=Physical(background.Counts);
            CompareModels(r,sample,background);
            var anchors=(selectedAnchors ?? new double[]{352,609,662,1120,1461,1764,2204,2615})
                .Where(t=>Finite(t)&&t>0).Distinct().OrderBy(t=>t).ToArray();
            foreach(double en in anchors)
            {
                double sc,sw,se,bc,bw,be;
                bool b=Measure(y,e,en,out bc,out bw,out be);
                // A large gain change can put the line outside the nominal
                // search window. Use the profile only as a starting position.
                // All centres, widths and validation residuals are remeasured.
                double target=en;
                if(b && Math.Abs(r.SingleGain-1)>0.02 && !r.Limited)
                {
                    double predicted=bc*r.SingleGain+r.SingleOffset;
                    if(predicted>0 && predicted<n-1) target=scale.ChannelToEnergy(predicted);
                }
                bool s=Measure(x,e,target,out sc,out sw,out se);
                var p=new Peak { Energy=en, SampleCenter=sc, BackgroundCenter=bc, SampleError=se, BackgroundError=be,
                    SampleWidthError=double.NaN, BackgroundWidthError=double.NaN, SampleFwhm=double.NaN, BackgroundFwhm=double.NaN,
                    Accepted=s && b && !anchors.Any(t=>t!=en && Math.Abs(t-en)<1.5*0.07*Math.Sqrt(662*en)) &&
                        Math.Abs(sc-bc)<0.12*Math.Max(sc,bc) && Math.Min(sc,bc)>1 };
                if(s) p.SampleFwhm=Width(x,e,en,sc,out p.SampleWidthError);
                if(b) p.BackgroundFwhm=Width(y,e,en,bc,out p.BackgroundWidthError);
                p.WidthUsable=p.Accepted && Finite(p.SampleFwhm) && Finite(p.BackgroundFwhm);
                r.Peaks.Add(p);
            }
            var good=r.Peaks.Where(p=>p.Accepted).ToList();
            for(int i=0;i<good.Count;i++) good[i].Validation=(i%2==1);
            // A good relative alignment does not calibrate the sample itself.
            r.OffCenter=good.Any(p=>Math.Abs(scale.ChannelToEnergy(p.SampleCenter)-p.Energy)>
                0.035*Math.Sqrt(662*p.Energy));
            if(r.IsMixture || r.AmbiguousShape || r.Model==ResponseModel.Continuous)
            {
                r.Block(Decision.ShapeChanged);
                return r;
            }
            if(good.Count==0 || !good.Any(p=>p.WidthUsable)) return r;
            double a=0,g=1;
            if(good.Count==1)
            {
                var p=good[0];
                g=p.SampleCenter/p.BackgroundCenter;
                if(!p.WidthUsable || p.SampleError>=0.5 || p.BackgroundError>=0.5 || g<=0.8 || g>=1.2) return r;
                r.SingleAnchor=true;
            }
            else
            {
                double a0,g0,a1=0,g1=1;
                bool gain=Fit(good,false,out a0,out g0);
                bool affine=good.Count>=5 && Fit(good,true,out a1,out g1);
                if(!gain && !affine) { r.Block(Decision.Incompatible);return r; }
                bool useAffine=affine && (!gain || Score(good,a1,g1,false)+2 < Score(good,a0,g0,false));
                a=useAffine?a1:a0; g=useAffine?g1:g0;
            }
            // Prediction variance includes the uncertainty of the fitted scale.
            double weight(Peak p)=>1/(p.SampleError*p.SampleError+g*g*p.BackgroundError*p.BackgroundError+0.125);
            var train=good.Where(p=>!p.Validation).ToArray();
            double swt=train.Sum(weight), mean=train.Sum(p=>weight(p)*p.BackgroundCenter)/swt;
            double information=train.Sum(p=>weight(p)*Math.Pow(p.BackgroundCenter-(a==0?0:mean),2));
            if(!(information>0)) return r;
            r.GainError=1/Math.Sqrt(information);
            double Q(Peak p)
            {
                double z=p.BackgroundCenter-(a==0?0:mean);
                double extra=p.Validation ? z*z/information+(a==0?0:1/swt) : 0;
                return Math.Pow(p.SampleCenter-a-g*p.BackgroundCenter,2)/(1/weight(p)+extra);
            }
            int nv=good.Count-train.Length;
            if(nv>0) r.PeakValidationDeviance=good.Where(p=>p.Validation).Sum(Q);
            r.CenterMismatch=r.PeakValidationDeviance>12.25*nv || train.Sum(Q)>12.25*train.Length;
            foreach(var p in good.Where(p=>p.WidthUsable))
            {
                double change=Math.Abs(Math.Log(p.SampleFwhm/(g*p.BackgroundFwhm)));
                // Conservative bound when the same centroids also determined gain.
                double uncertainty=Math.Sqrt(Math.Pow(p.SampleWidthError/p.SampleFwhm,2)+
                    Math.Pow(p.BackgroundWidthError/p.BackgroundFwhm,2))+r.GainError/g;
                p.WidthChanged=change>Math.Log(1.4) && change>3.5*uncertainty;
            }
            r.WidthChange=good.Any(p=>p.WidthChanged);
            if(r.WidthChange || r.CenterMismatch)
            {
                if(r.WidthChange) r.Model=ResponseModel.Broader;
                r.Block(r.CenterMismatch?Decision.Incompatible:Decision.ShapeChanged);
                return r;
            }
            // Smoothing can improve a noisy reference even at constant resolution.
            // Withhold alignment but do not claim a change without confirmation.
            if(r.ProfileWidth || r.UnresolvedShape || r.Limited || (Math.Abs(r.SingleGain-g)>Math.Max(0.015,5*r.GainError) && r.ValidationDeviance>0))
                return r;
            r.CanAlign=true; r.Gain=g; r.Offset=a;
            r.State=Math.Abs(g-1)>3*r.GainError || Math.Abs(a)>1 ? Decision.Compensable : Decision.Stable;
            r.Model=r.State==Decision.Stable ? ResponseModel.Stable : a==0 ? ResponseModel.Gain : ResponseModel.OffsetGain;
            return r;
        }
    }
}
