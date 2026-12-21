using System;
using System.Linq;

namespace BecquerelMonitor
{
    internal static partial class WaterfallCalibrationStudy
    {
        // Profile out the unknown background rate using BOTH exposures. With
        // integral counts this is the conditional binomial likelihood ratio.
        // Fractional predictions use an effective count (two moment approximation).
        internal static double JointScore(double x, double m, double ratio, double h=1)
        {
            if(x==0 && m==0) return 0;
            double n=m/h, t=ratio*h, fit=(x+n)/(1+t);
            return 2*((x>0 ? x*Math.Log(x/(t*fit)) : 0)+(n>0 ? n*Math.Log(n/fit) : 0));
        }

        // Prefix integrals in channel-edge coordinates. All trials see the same
        // interior, even with gain 0.88, negative offset and the widest blur.
        sealed class Profile
        {
            internal readonly int Size, First, End, Length;
            internal readonly double[] Observed;
            readonly double[] cumulative;
            internal Profile(AswfSlice a,AswfSlice b,int length)
            {
                Length=length;
                Size=Math.Max(2,(length+1)/256);
                First=Math.Max(6,3+(int)Math.Ceiling(0.011*length/Size));
                End=(int)(0.88*length/Size)-Math.Max(6,(int)Math.Ceiling(0.104*length/Size));
                cumulative=new double[b.Counts.Length+1];
                Observed=new double[End];
                for(int i=0;i<b.Counts.Length;i++)
                {
                    cumulative[i+1]=cumulative[i]+b.Counts[i];
                    if(i/Size<End) Observed[i/Size]+=a.Counts[i];
                }
            }

            internal double Integral(double u)
            {
                if(u<=0) return 0;
                if(u>=Length) return cumulative[Length];
                int i=(int)u;
                return cumulative[i]+(u-i)*(cumulative[i+1]-cumulative[i]);
            }
            internal void Add(double[] dest,double gain,double offset,double fraction)
            {
                double step=Size/gain, start=(First*Size-0.5-offset)/gain+0.5;
                double before=Integral(start);
                for(int i=First;i<End;i++)
                {
                    double after=Integral(start+(i-First+1)*step);
                    dest[i]+=fraction*(after-before);
                    before=after;
                }
            }
        }

        struct Shape
        {
            public double Gain, Offset, Blur, Other, Fraction;
            public bool Uniform, Resolution;
            public Shape(double gain,double offset=0,double blur=0,double other=0,double fraction=0,bool uniform=false,bool resolution=false)
            { Gain=gain;Offset=offset;Blur=blur;Other=other;Fraction=fraction;Uniform=uniform;Resolution=resolution; }
            public int Nodes(int resolution)
            {
                if(Uniform) return resolution;
                if(Fraction>0) return 2;
                return Blur>0 ? 9 : 1;
            }
            public void Node(int i,int nodes,out double g,out double a,out double w)
            {
                g=Gain; a=Offset; w=1;
                if(Uniform) { g+=(Other-Gain)*(i+0.5)/nodes; w=1.0/nodes; }
                else if(Fraction>0) { if(i>0) g=Other; w=i>0?Fraction:1-Fraction; }
                else if(Blur>0)
                {
                    // Nine-point binomial approximation to a Gaussian.
                    a+=Blur*(i-4)/Math.Sqrt(2);
                    w=Binomial[i]/256.0;
                }
            }
            static readonly double[] Binomial={1,8,28,56,70,56,28,8,1};
            // Resolution in channels often grows roughly as sqrt(energy).
            // Monotone shifts of bin boundaries preserve the mass in each branch.
            double Inverse(Profile p,int i,double g,double a)
            {
                double edge=i*p.Size;
                if(Resolution) a=Offset+(a-Offset)*Math.Sqrt(edge/p.Length);
                return (edge-0.5-a)/g+0.5;
            }
            public void Render(Profile p,double[] output,int resolution)
            {
                Array.Clear(output,0,output.Length);
                int n=Nodes(resolution);
                for(int i=0;i<n;i++)
                {
                    double g,a,w;
                    Node(i,n,out g,out a,out w);
                    if(!Resolution) p.Add(output,g,a,w);
                    else
                    {
                        double before=p.Integral(Inverse(p,p.First,g,a));
                        for(int j=p.First;j<p.End;j++)
                        {
                            double after=p.Integral(Inverse(p,j+1,g,a));
                            output[j]+=w*(after-before);before=after;
                        }
                    }
                }
            }

            // Collapse overlapping branches before squaring their weights.
            // Accumulate changes of weight at integer bin boundaries. Only
            // finalists require this calculation. No dense covariance matrix.
            internal double WeightScale(Profile p,int group,double mass,double[] changes)
            {
                int n=Nodes(33);
                int start=p.Length, end=0;
                for(int k=0;k<n;k++)
                {
                    double g,a,w;
                    Node(k,n,out g,out a,out w);
                    double l=Inverse(p,group,g,a),r=Inverse(p,group+1,g,a);
                    int i=(int)l,j=(int)r;
                    start=Math.Min(start,i); end=Math.Max(end,j+1);
                    changes[i]+=w*(1-l+i); changes[i+1]+=w*(l-i);
                    changes[j]-=w*(1-r+j); changes[j+1]-=w*(r-j);
                }
                double v=0,sum=0,weight=0;
                for(int j=start;j<=end;j++)
                {
                    weight+=changes[j];changes[j]=0;
                    if(weight<1e-12) continue;
                    double amount=mass>0 ? p.Integral(j+1)-p.Integral(j) : 1;
                    v+=weight*weight*amount;sum+=weight*amount;
                }
                return sum>0?Math.Min(1,v/sum):1;
            }
        }
        sealed class ModelFit
        {
            internal Shape Best;
            internal double Training=double.PositiveInfinity, Validation, Normalization;
            internal double[] Loss;
        }

        static void CompareModels(Result r,AswfSlice sample,AswfSlice background)
        {
            int n=sample.Counts.Length;
            if(n<256) return;
            var p=new Profile(sample,background,r.Edge==EdgeRole.Regular?n:n-1);
            // Gate on usable interior information. An empty tail, a counter or
            // a single bright channel must not pay for a multi-parameter fit.
            if(p.Observed.Skip(p.First).Count(v=>v>=20)<12 ||
                p.Observed.Skip(p.First).Sum()<4000 ||
                p.Integral(p.End*p.Size)-p.Integral(p.First*p.Size)<4000) return;

            var fixedScale=new ModelFit(); var gainOnly=new ModelFit(); var affine=new ModelFit();
            var single=new ModelFit(); var mix=new ModelFit(); var drift=new ModelFit();
            var prediction=new double[p.End];
            var changes=new double[n+2];
            bool Held(int i)=>i%3==1;
            double trainingCount=0;
            for(int i=p.First;i<p.End;i++) if(!Held(i)) trainingCount+=p.Observed[i];
            if(trainingCount<=0) return;
            // Relative activity is a nuisance parameter. Estimate it on the
            // training rows of the energy grid only, separately for each model.
            void Try(ModelFit fit,Shape shape)
            {
                if(shape.Gain<0.88 || shape.Gain>1.12 ||
                   (shape.Other!=0 && (shape.Other<0.88 || shape.Other>1.12)) ||
                   Math.Abs(shape.Offset)>p.Size*2 || shape.Blur>(shape.Resolution ? 0.032*p.Length:p.Size) || shape.Blur<0 ||
                   shape.Fraction<0 || shape.Fraction>1) return;
                shape.Render(p,prediction,shape.Uniform && Math.Abs(shape.Gain-shape.Other)>0.08 ? 17 : 9);
                double count=0;
                for(int i=p.First;i<p.End;i++) if(!Held(i)) count+=prediction[i];
                if(count<=0) return;
                double ratio=trainingCount/count, loss=0;
                for(int i=p.First;i<p.End;i++)
                {
                    if(Held(i)) continue;
                    loss+=JointScore(p.Observed[i],prediction[i],ratio);
                    if(loss>=fit.Training) return;
                }
                fit.Best=shape;fit.Training=loss;
            }
            // Independently refine gain and zero for the affine null. The coarse
            // 1% grid alone systematically favours mixtures for e.g. a 7.8% shift.
            Try(fixedScale,new Shape(1));
            for(int k=-12;k<=12;k++)
            {
                double g=1+k/100.0;
                Try(gainOnly,new Shape(g));
                for(int j=-2;j<=2;j++) Try(affine,new Shape(g,j*p.Size));
                for(int j=1;j<=9;j++) Try(mix,new Shape(1,0,0,g,j/10.0));
                // Search both endpoints. A uniform spread can straddle unity,
                // or lie entirely on one side of the nominal scale.
                for(int l=k;l<=12;l++) Try(drift,new Shape(g,0,0,1+l/100.0,0,true));
            }
            if(!Finite(fixedScale.Training) || !Finite(affine.Training) || !Finite(mix.Training) || !Finite(drift.Training)) return;
            for(int step=0;step<7;step++)
            {
                double d=0.005/(1<<step), z=p.Size*0.5/(1<<step);
                Shape a=affine.Best;
                double g=gainOnly.Best.Gain;
                for(int i=-2;i<=2;i++)
                {
                    Try(gainOnly,new Shape(g+i*d));
                    for(int j=-2;j<=2;j++) Try(affine,new Shape(a.Gain+i*d,a.Offset+j*z));
                }
            }
            Try(affine,gainOnly.Best);
            Try(single,affine.Best);
            for(int j=1;j<=8;j++)
                Try(single,new Shape(single.Best.Gain,single.Best.Offset,0.004*j*p.Length,resolution:true));
            for(int step=0;step<7;step++)
            {
                double d=0.005/(1<<step), z=p.Size*0.5/(1<<step);
                Shape s=single.Best;
                for(int i=-2;i<=2;i++)
                    for(int j=-2;j<=2;j++) Try(single,new Shape(s.Gain+i*d,s.Offset+j*z,s.Blur,resolution:s.Resolution));
                s=single.Best;
                for(int j=-2;j<=2;j++) Try(single,new Shape(s.Gain,s.Offset,s.Blur+j*z,resolution:s.Resolution));
                var m=mix.Best;
                for(int i=-1;i<=1;i++)
                    for(int j=-1;j<=1;j++)
                        Try(mix,new Shape(m.Gain+i*d,m.Offset,0,m.Other+j*d,m.Fraction));
                m=mix.Best;
                for(int i=-1;i<=1;i++)
                    for(int j=-1;j<=1;j++)
                        Try(mix,new Shape(m.Gain,m.Offset+i*z,0,m.Other,m.Fraction+j*10*d));
                var u=drift.Best;
                for(int i=-1;i<=1;i++)
                    for(int j=-1;j<=1;j++)
                        Try(drift,new Shape(u.Gain+i*d,u.Offset,0,u.Other+j*d,0,true));
                u=drift.Best;
                Try(drift,new Shape(u.Gain,u.Offset+z,0,u.Other,0,true));
                Try(drift,new Shape(u.Gain,u.Offset-z,0,u.Other,0,true));
            }
            void Validate(ModelFit fit)
            {
                fit.Best.Render(p,prediction,33);
                double count=0;
                for(int i=p.First;i<p.End;i++) if(!Held(i)) count+=prediction[i];
                fit.Normalization=trainingCount/count;
                fit.Loss=new double[p.End];
                for(int i=p.First;i<p.End;i++)
                {
                    if(!Held(i)) continue;
                    double h=fit.Best.WeightScale(p,i,prediction[i],changes);
                    fit.Loss[i]=JointScore(p.Observed[i],prediction[i],fit.Normalization,h);
                    fit.Validation+=fit.Loss[i];
                }
            }
            Validate(fixedScale); Validate(gainOnly); Validate(affine);
            Validate(single); Validate(mix); Validate(drift);
            r.StableScore=fixedScale.Validation;r.GainScore=gainOnly.Validation;r.AffineScore=affine.Validation;
            var one=single.Best; var two=mix.Best; var uniform=drift.Best;
            r.SingleGain=one.Gain; r.SingleOffset=one.Offset; r.Broadening=one.Blur;
            r.MixtureBase=two.Gain; r.MixtureGain=two.Other; r.MixtureFraction=two.Fraction;
            r.DriftFrom=Math.Min(uniform.Gain,uniform.Other);
            r.DriftTo=Math.Max(uniform.Gain,uniform.Other);
            r.ValidationDeviance=single.Validation;r.MixtureDeviance=mix.Validation;r.DriftDeviance=drift.Validation;
            // Adjacent bins share background. Require improvement outside the
            // best local region too. These are diagnostic scores, never p-values.
            bool Supported(ModelFit fit)
            {
                if(single.Training-fit.Training<20 || single.Validation-fit.Validation<20) return false;
                var regions=new double[8];
                for(int i=p.First;i<p.End;i++) regions[i*8/p.End]+=single.Loss[i]-fit.Loss[i];
                return regions.Sum()-regions.Max()>5;
            }
            bool mixture=Supported(mix) && Math.Abs(two.Other-two.Gain)>=0.02 &&
                two.Fraction>=0.1 && two.Fraction<=0.9;
            bool spread=Supported(drift) && r.DriftTo-r.DriftFrom>=0.02;
            r.Limited=Math.Abs(one.Gain-1)>0.1199 || Math.Abs(one.Offset)>=2*p.Size;
            r.IsMixture=mixture && drift.Validation-mix.Validation>10 && drift.Training-mix.Training>10;
            bool continuous=spread && mix.Validation-drift.Validation>10 && mix.Training-drift.Training>10;
            r.AmbiguousShape=(mixture || spread) && !r.IsMixture && !continuous;
            // Lack of evidence for a mixture is not proof of a good single
            // transform. A local or borderline improvement warrants abstention.
            r.ProfileWidth=one.Blur>p.Size && affine.Training-single.Training>20 && affine.Validation-single.Validation>20;
            r.UnresolvedShape=single.Validation-Math.Min(mix.Validation,drift.Validation)>15 &&
                single.Training-Math.Min(mix.Training,drift.Training)>15 && one.Blur>p.Size;
            if(r.IsMixture) r.Model=ResponseModel.TwoScales;
            else if(continuous) r.Model=ResponseModel.Continuous;
            // Counterfactual only: how much would the final group change the
            // single vs mixture preference if the edge were an ordinary bin?
            if(r.Edge==EdgeRole.Unknown && (sample.Counts[n-1]!=0 || background.Counts[n-1]!=0))
            {
                var full=new Profile(sample,background,n);
                double x=0;
                for(int i=n-p.Size;i<n;i++) x+=sample.Counts[i];
                double Tail(ModelFit fit)
                {
                    var shape=fit.Best;
                    int nodes=shape.Nodes(33);
                    double total=0;
                    for(int i=0;i<nodes;i++)
                    {
                        double g,a,w;shape.Node(i,nodes,out g,out a,out w);
                        total+=w*(full.Integral((n-0.5-a)/g+0.5)-full.Integral((n-p.Size-0.5-a)/g+0.5));
                    }
                    return JointScore(x,total,fit.Normalization);
                }
                r.EdgeEffect=Tail(single)-Tail(mix);
                double diff=single.Validation-mix.Validation;
                r.EdgeSensitive=(diff>=20)!=(diff+r.EdgeEffect>=20) && Math.Abs(two.Other-two.Gain)>=0.02;
            }
            single.Best.Render(p,prediction,33);
            double best=4;
            for(int i=p.First;i<p.End;i++)
            {
                double added=p.Observed[i]-single.Normalization*prediction[i];
                if(Held(i) || added<=0) continue;
                double score=JointScore(p.Observed[i],prediction[i],single.Normalization);
                if(score>best) { best=score;r.AddedLineCounts=added;r.AddedLineChannel=(i+0.5)*p.Size; }
            }
        }
    }
}
