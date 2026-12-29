using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Collections.Generic;
namespace BecquerelMonitor {
 internal static class ContinuousGain {
  const int N=151;
  internal static bool Compatible(double estimate,double anchor){
   return (estimate-1)*(anchor-1)>0&&Math.Abs(estimate-anchor)<=.006+1e-12;
  }
  static double Sq(double a)=>a*a;
  static double[] Kernel(int sd){
   var a=new double[N*N];
   for(int i=0;i<N;i++){
    double s=0;for(int j=0;j<N;j++)s+=a[i*N+j]=Math.Exp(-.5*Sq((i-j)/(double)sd));
    for(int j=0;j<N;j++)a[i*N+j]/=s;
   }
   return a;
  }
  static double[] Matrix(bool reverse,bool broad){
   var a=Kernel(1);var b=Kernel(10);var f=new double[N*N];
   for(int i=0;i<N;i++)for(int j=0;j<N;j++){
    int k=i*N+j;f[reverse?k:j*N+i]=broad ? (i==j?.978:0)+.01*a[k]+.01*b[k]+.002/N : (i==j?.9888:0)+.01*a[k]+.001*b[k]+.0002/N;
   }
   return f;
  }
  static void Move(double[] a,double[] x,double[] y){
   int k=0;
   for(int i=0;i<N;i++){
    double s=0; for(int j=0;j<N;j++)s+=a[k++]*x[j];y[i]=s;
   }
  }
  static void Norm(double[] x){
   double s=0;for(int i=0;i<N;i++)s+=x[i];
   if(!(s>0)||double.IsInfinity(s))throw new DriftArchiveException("Numeric");
   for(int i=0;i<N;i++)x[i]/=s;
  }
  static void Band(DriftSurvey survey,long[] counts,double[][] map,int low,int high,int sigma){
   var d=survey.D;
   string band=low+"–"+high;
   int l=d.Index(low)/8+1,r=d.Index(high)/8;
   if(l>=r||d.E.Last()<high||(r*8-.5)/.97+.5>7168)throw new DriftArchiveException("Coverage",band);
   survey.Edges.Add(new[]{d.Energy(l*8-.5),d.Energy(r*8-.5)});
   var cdf=new double[8193];int radius=4*sigma;
   double[] w=Enumerable.Range(-radius,2*radius+1).Select(k=>Math.Exp(-.5*Sq((double)k/sigma))).ToArray();
   for(int i=0;i<8192;i++){
    double sum=0;
    for(int k=-radius;k<=radius;k++){
     int c=i+k;c=c<0?-1-c:c>=8192?16383-c:c;
     sum+=counts[c]*w[k+radius];
    }
    cdf[i+1]=cdf[i]+sum;
   }
   double At(int edge,int j){
    double u=(edge*8-.5)/(1+(j-30)*.001)+.5;int i=(int)u;
    if(i>=8192)throw new DriftArchiveException("Coverage",band);
    return cdf[i]+(cdf[i+1]-cdf[i])*(u-i);
   }
   for(int i=l;i<r;i++){
    var v=map[i]=new double[N];
    for(int j=0;j<N;j++){
     double p=(At(i+1,j)-At(i,j))/(At(r,j)-At(l,j));
     if(!(p>0))throw new DriftArchiveException("Template",band);
     v[j]=Math.Log(p);
    }
   }
   // The smoothed template can favour a neighbouring gain for an unchanged
   // sharp line near a group boundary. Remove only that positive null bias.
   // The resulting scores are penalized log likelihoods, not log probabilities.
   var excess=new double[N];double total=0;
   for(int i=l;i<r;i++){
    double mass=0;for(int c=8*i;c<8*i+8;c++)mass+=counts[c];
    total+=mass;
    for(int j=0;j<N;j++)excess[j]+=mass*(map[i][j]-map[i][30]);
   }
   if(total==0)throw new DriftArchiveException("Template",band);
   for(int j=0;j<N;j++)if(excess[j]>0){
    double penalty=excess[j]/total;
    for(int i=l;i<r;i++)map[i][j]-=penalty;
   }
  }
  static double[] Obs(DriftRead.Record d,int i,double[][] map){
   var row=d.Rows[i];var x=new double[N];
   for(int k=0;k<row.Length;k++){
    var v=map[row[k]>>19];uint cnt=row[k]&65535;if(cnt==65535)cnt=row[++k];
    if(v!=null)for(int j=0;j<N;j++)x[j]+=v[j]*cnt;
   }
   double max=x.Max();for(int j=0;j<N;j++)x[j]=Math.Exp(x[j]-max);
   return x;
  }
  internal static void Run(DriftSurvey s,CancellationToken token,Action<string,int> report){
   var d=s.D;var p=s.Path;int stop=Math.Min(17280,Math.Max(1,d.Count/3));
   var counts=new long[8192];
   s.ReferenceStop=stop;
   for(int i=0;i<stop;i++)if(d.Valid[i]){d.Expand(i,null,counts);s.ReferenceCount++;}
   var map=new double[1024][];Band(s,counts,map,505,710,10);Band(s,counts,map,1260,1610,15);
   // Keep the original two-band model if auxiliary bands have no usable template.
   var extra=new double[1024][];
   bool broad=true;
   try {
    Band(s,counts,extra,1670,2010,17);
    Band(s,counts,extra,2320,3180,20);
    Band(s,counts,extra,265,410,7);
   }catch(DriftArchiveException ex) when(ex.Code=="Template"||ex.Code=="Coverage"){broad=false;s.Fallback=ex.Code+" "+ex.Message;}
   if(broad)for(int i=0;i<map.Length;i++)if(extra[i]!=null)map[i]=extra[i];
   if(!broad)s.Edges.RemoveRange(2,s.Edges.Count-2);
   s.Edges.Sort((x,y)=>x[0].CompareTo(y[0]));
   s.Broad=broad;
   var controls=DriftFit.Controls(counts,map);s.ControlCount=controls.Count;
   var forward=Matrix(false,broad);var back=Matrix(true,broad);
   var prior=Enumerable.Range(0,N).Select(j=>.01+Math.Exp(-.5*Sq((j-30)/12.0))).ToArray();Norm(prior);
   foreach(var section in d.Sections()){
    int a=Math.Max(section[0],s.L);
    while(a<Math.Min(s.R,section[1])){
     int b=Math.Min(s.R,a<stop?Math.Min(stop,section[1]):section[1]);
     if(b<=s.L||a>=s.R){a=b;continue;}
     // Only interpolate between informative rows of this same section.
     // Outside their convex hull the prior cannot establish a scale.
     int first=b,last=a-1;var limited=new bool[b-a];
     var alpha=new double[b-a][];var pred=(double[])prior.Clone();
     for(int i=a;i<b;i++){
      token.ThrowIfCancellationRequested();
      if(i%500==0)report?.Invoke("g(t)",(int)(90L*i/d.Count));
      var x=alpha[i-a]=Obs(d,i,map);
      if(x.Any(value=>value!=x[0])){first=Math.Min(first,i);last=i;}
      for(int j=0;j<N;j++)x[j]*=pred[j];Norm(x);Move(forward,x,pred);
     }
     var beta=Enumerable.Repeat(1d,N).ToArray();
     for(int i=b-1;i>=a;i--){
      token.ThrowIfCancellationRequested();
      var x=alpha[i-a];for(int j=0;j<N;j++)x[j]*=beta[j];Norm(x);
      double mean=0,v=0;
      for(int j=0;j<N;j++){mean+=(j-30)*x[j];v+=Sq(j-30)*x[j];}
      if(i>=s.L&&i<s.R&&i>=first&&i<=last){

       p.SD[i]=.001*Math.Sqrt(Math.Max(0,v-mean*mean));
       // Reject clipped estimates, including a local maximum at either end.
       double interior=0;
       for(int j=1;j<N-1;j++)interior=Math.Max(interior,x[j]);
       limited[i-a]=x[0]+x[N-1]>=.025||Math.Max(x[0],x[N-1])>=interior;
       if(limited[i-a])s.Limited++;
       else p.G[i]=1+mean*.001;
       s.Tested++;
      }
      var obs=Obs(d,i,map);for(int j=0;j<N;j++)obs[j]*=beta[j];
      Move(back,obs,beta);Norm(beta);
     }
     // A local 3-SD observation supports adjacent estimates for up to 120 rows.
     // Do not extrapolate through gaps, uninformative ends or diffuse posteriors.
     int from=Math.Max(a,s.L),to=Math.Min(b,s.R);
     var fit=new DriftFit(map,controls);
     int enter=from,leave=from;
     var supported=new bool[to-from];
     for(int i=from;i<to;i++){
      token.ThrowIfCancellationRequested();
      while(enter<to&&enter<=i+60){fit.Add(d.Rows[enter],p.G[enter],1);enter++;}
      while(leave<i-60){fit.Add(d.Rows[leave],p.G[leave],-1);leave++;}
      supported[i-from]=fit.Supported(p.G[i]);
      if(supported[i-from]&&fit.Disagrees(d.Rows[i],p.G[i])){
       supported[i-from]=false;s.Disagreements++;
      }
      if(supported[i-from]&&fit.Conflict(p.G[i],s)){supported[i-from]=false;s.Conflicts++;}
     }
     // Drain the rolling window before reusing the controls in another section.
     while(leave<enter){fit.Add(d.Rows[leave],p.G[leave],-1);leave++;}
     var accepted=new bool[to-from];
     for(int i=from;i<to;i++){
      if(!supported[i-from]||!(p.SD[i]<.02))continue;
      for(int k=Math.Max(from,i-120);k<Math.Min(to,i+121);k++){
       double sd=p.SD[k];
       if(supported[k-from]&&sd<=.006&&Math.Abs(p.G[k]-1)>3*sd&&Compatible(p.G[i],p.G[k])){
        accepted[i-from]=true;break;
       }
      }
     }
     for(int i=from;i<to;i++){
      if(!accepted[i-from])p.G[i]=1;
      else s.Modified++;
     }
     for(int l=Math.Max(a,s.L);l<Math.Min(b,s.R);l+=120){
      int r=Math.Min(l+120,Math.Min(b,s.R));double peak=0;int m=0,estimated=0,clipped=0;
      for(int i=l;i<r;i++){if(!double.IsNaN(p.SD[i]))estimated++;if(limited[i-a])clipped++;double delta=p.G[i]-1;if(Math.Abs(delta)>Math.Abs(peak))peak=delta;if(delta!=0)m++;}
      s.Windows.Add(new DriftSurvey.Window{L=l,R=r,Limited=clipped,Modified=m,Estimated=estimated,Reason=estimated==0?"NoData":m==0?"Uncertain":null,Shift=100*peak});
     }
     a=b;
    }
   }
   p.Taper=p.G.Any(g=>g<1);
   p.CoverageMin=DriftView.EndEdge(p.G.Max());
   p.CoverageMax=DriftView.EndEdge(p.G.Min());
   s.Windows.Sort((x,y)=>Math.Abs(y.Shift).CompareTo(Math.Abs(x.Shift)));
   if(s.Modified==0){p.G=null;return;}
   // Sum the same integer channels used for the map and the saved file.
   var raw=new uint[d.Channels];var total=new long[d.Channels];
   p.Integrated=total;
   for(int i=0;i<d.Count;i++){
    token.ThrowIfCancellationRequested();
    if(p.G[i]==1){d.Expand(i,null,total);continue;}
    Array.Clear(raw,0,raw.Length);d.Expand(i,raw);
    var shifted=DriftRead.ShiftCounts(raw,p.G[i],i);
    for(int j=0;j<shifted.Length;j++)total[j]+=shifted[j];
   }
  }
 }
}
