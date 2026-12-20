using System;
using System.Collections.Generic;
using System.Linq;

namespace BecquerelMonitor
{
    internal static class WaterfallCalibrationStudy
    {
        internal sealed class Peak
        {
            public double Energy, SampleCenter, BackgroundCenter, SampleFwhm, BackgroundFwhm;
            public double SampleError, BackgroundError;
            public bool Validation, Accepted;
        }
        internal sealed class Result
        {
            public bool CanAlign, Suspect, IsMixture, SingleAnchor;
            public double Offset = double.NaN, Gain = double.NaN;
            public double PeakValidationDeviance = double.NaN, ValidationDeviance = double.NaN, MixtureDeviance = double.NaN;
            public double MixtureGain = double.NaN, MixtureFraction = double.NaN;
            public double SingleOffset = double.NaN, SingleGain = double.NaN, Broadening = double.NaN;
            public double AddedLineChannel = double.NaN, AddedLineCounts = double.NaN, AddedLineValidationDeviance = double.NaN;
            public List<Peak> Peaks = new List<Peak>();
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
            if (a < 0 || b >= counts.Length || b - a < 12) return false;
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
            double measured=HalfHeight(counts,energy,center,target);
            if(Finite(measured) && measured>=2) width=measured;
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
        // Compare models on disjoint groups of 32 channels. The exposure ratio is
        // fixed by live time for every model, preserving comparable normalization.
        const int Group = 32;
        static double[] Grouped(double[] values)
        {
            var groups=new double[(values.Length+Group-1)/Group];
            for(int i=0;i<values.Length;i++) groups[i/Group]+=values[i];
            return groups;
        }
        static double Deviance(double[] observed, double[] expected, bool validation)
        {
            double q=0;
            int split=observed.Length*2/3;
            for(int i=validation?split:0;i<(validation?observed.Length:split);i++)
            {
                double x=observed[i], y=Math.Max(1e-9,expected[i]);
                q+=2*(y-x+(x>0 ? x*Math.Log(x/y) : 0));
            }
            return q;
        }
        static double[] Transform(long[] source, double a, double g)
        {
            var dest=new double[source.Length];
            for(int i=0;i<source.Length;i++)
            {
                double l=a+g*(i-0.5)+0.5, r=l+g;
                for(int j=Math.Max(0,(int)Math.Floor(l));j<dest.Length && j<r;j++)
                    dest[j]+=source[i]*Math.Max(0,Math.Min(r,j+1)-Math.Max(l,j))/g;
            }
            return dest;
        }
        static double[] Blur(double[] source, double sigma)
        {
            if(sigma==0) return source;
            int radius=(int)Math.Ceiling(3*sigma);
            var kernel=new double[2*radius+1];
            double norm=0;
            for(int k=-radius;k<=radius;k++) { double w=Math.Exp(-0.5*k*k/(sigma*sigma)); kernel[k+radius]=w; norm+=w; }
            var output=new double[source.Length];
            for(int i=0;i<source.Length;i++)
                for(int k=-radius;k<=radius;k++)
                    if(i+k>=0 && i+k<source.Length) output[i+k]+=source[i]*kernel[k+radius]/norm;
            return output;
        }
        static void Mixture(Result result, AswfSlice sample, AswfSlice background)
        {
            int n=sample.Counts.Length;
            if(n<256) return;
            double exposure=sample.Seconds/background.Seconds;
            if(!Finite(exposure) || exposure<=0) return;
            var observed=Grouped(sample.Counts.Select(x=>(double)x).ToArray());
            var baseline=Grouped(background.Counts.Select(x=>x*exposure).ToArray());
            double bestSingle=double.PositiveInfinity, bestMix=double.PositiveInfinity;
            double[] single=null, mixture=null;
            double mg=0, mp=0;
            for(int k=-12;k<=12;k++)
            {
                double g=1+k*0.01;
                var raw=Transform(background.Counts,0,g);
                for(int i=0;i<n;i++) raw[i]*=exposure;
                var transformed=Grouped(raw);
                for(int j=1;j<=9;j++)
                {
                    double p=j*0.1;
                    var mix=new double[baseline.Length];
                    for(int i=0;i<mix.Length;i++) mix[i]=(1-p)*baseline[i]+p*transformed[i];
                    double q=Deviance(observed,mix,false);
                    if(q<bestMix) { bestMix=q; mixture=mix; mg=g; mp=p; }
                }
                // Compare against a single affine transform with optional Gaussian broadening.
                for(int offset=-4;offset<=4;offset+=4)
                {
                    var shifted=offset==0?raw:Transform(background.Counts,offset,g).Select(x=>x*exposure).ToArray();
                    foreach(double sigma in new double[]{0,2,8})
                    {
                        var candidate=Grouped(Blur(shifted,sigma));
                        double q=Deviance(observed,candidate,false);
                        if(q<bestSingle)
                        {
                            bestSingle=q; single=candidate;
                            result.SingleOffset=offset; result.SingleGain=g; result.Broadening=sigma;
                        }
                    }
                }
            }
            if(single==null || mixture==null) return;
            result.ValidationDeviance=Deviance(observed,single,true);
            result.MixtureDeviance=Deviance(observed,mixture,true);
            result.MixtureGain=mg;
            result.MixtureFraction=mp;
            result.IsMixture=Math.Abs(mg-1)>=0.02 && mp>0.1 &&
                result.MixtureDeviance+20<result.ValidationDeviance;
            // Keep the line as a training residual. A free line supported
            // only in the fitted range has no independent energy validation.
            double bestLine=bestSingle;
            int split=observed.Length*2/3;
            for(int k=1;k+1<split;k++)
            {
                double amp=Math.Max(0,observed[k]-single[k]);
                var candidate=(double[])single.Clone();
                candidate[k]+=amp;
                double q=Deviance(observed,candidate,false);
                if(q+4<bestLine)
                {
                    bestLine=q;
                    result.AddedLineChannel=(k+0.5)*Group; result.AddedLineCounts=amp;
                }
            }
            if(result.IsMixture) { result.Suspect=true; result.CanAlign=false; result.Offset=result.Gain=double.NaN; }
        }

        public static Result Analyze(AswfSlice sample, AswfSlice background, PolynomialEnergyCalibration scale, double[] selectedAnchors = null)
        {
            var r=new Result();
            if(sample==null || background==null || sample.Counts==null || background.Counts==null ||
                sample.Counts.Length!=background.Counts.Length || sample.Seconds<=0 || background.Seconds<=0) return r;
            var e=Energies(scale,sample.Counts.Length);
            if(e==null || sample.Counts.Any(x=>x<0) || background.Counts.Any(x=>x<0)) return r;
            var anchors=(selectedAnchors ?? new double[]{352,609,662,1120,1461,1764,2204,2615}).Where(x=>Finite(x)&&x>0).Distinct().OrderBy(x=>x);
            var anchorList=anchors.ToList();
            foreach(double en in anchorList)
            {
                double sc,sw,se,bc,bw,be;
                bool s=Measure(sample.Counts,e,en,out sc,out sw,out se);
                bool b=Measure(background.Counts,e,en,out bc,out bw,out be);
                var p=new Peak { Energy=en, SampleCenter=sc, SampleFwhm=sw, SampleError=se,
                    BackgroundCenter=bc, BackgroundFwhm=bw, BackgroundError=be,
                    Accepted=s && b && !anchorList.Any(t=>t!=en && Math.Abs(t-en)<1.5*0.07*Math.Sqrt(662*en)) && Math.Abs(sc-bc)<0.12*Math.Max(sc,bc) };
                r.Peaks.Add(p);
            }
            var good=r.Peaks.Where(p=>p.Accepted).ToList();
            // Reserve alternating energies for independent validation.
            for(int i=0;i<good.Count;i++) good[i].Validation=(i%2==1);
            Mixture(r,sample,background);
            if(good.Count==1)
            {
                var p=good[0];
                // A single peak determines gain only. Preserve the lack of
                // independent peak validation in the result.
                double ratio=p.SampleCenter/p.BackgroundCenter;
                if(!r.IsMixture && p.BackgroundCenter>1 && Finite(ratio) && ratio>0.8 && ratio<1.2 &&
                    p.SampleError<0.5 && p.BackgroundError<0.5 &&
                    Math.Abs(p.SampleFwhm-ratio*p.BackgroundFwhm)<0.25*p.SampleFwhm)
                { r.SingleAnchor=true; r.CanAlign=true; r.Offset=0; r.Gain=ratio; }
                else r.Suspect=true;
                return r;
            }
            if(good.Count<2) return r;
            double a0,g0,a1=0,g1=1;
            bool gain=Fit(good,false,out a0,out g0);
            bool affine=good.Count>=5 && Fit(good,true,out a1,out g1);
            if(!gain && !affine) { r.Suspect=true; return r; }
            bool useAffine=affine && (!gain || Score(good,a1,g1,false)+2 < Score(good,a0,g0,false));
            double a=useAffine?a1:a0, g=useAffine?g1:g0;
            double v=Score(good,a,g,true);
            r.PeakValidationDeviance=v;
            double train=Score(good,a,g,false);
            int nv=good.Count(p=>p.Validation);
            // Diagnostic tolerance, symmetric when event and reference swap.
            bool widths=good.All(p=>Math.Max(p.SampleFwhm,g*p.BackgroundFwhm)<=1.4*Math.Min(p.SampleFwhm,g*p.BackgroundFwhm));
            r.Suspect=!widths || v>9*nv || train>9*good.Count(p=>!p.Validation);
            r.Suspect |= r.IsMixture;
            if(!r.Suspect) { r.CanAlign=true; r.Offset=a; r.Gain=g; }
            return r;
        }
    }
}
