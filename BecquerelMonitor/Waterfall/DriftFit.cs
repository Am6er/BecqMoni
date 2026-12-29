using System;
using System.Collections.Generic;

namespace BecquerelMonitor
{
    // Compare the estimated scale with unity in disjoint bands.
    // This is a consistency screen, not a test on held-out events.
    internal sealed class DriftFit
    {
        readonly double[] local=new double[5],contrast=new double[5];
        readonly int[] together=new int[151*25];
        readonly int[] band=new int[1024];
        readonly double[][] logP;
        readonly double[] evidence=new double[151*5],shape=new double[151*5],logSize=new double[5];
        // A resolved stationary peak outside the fitted bands can contradict
        // the common-gain assumption. Compare equal, disjoint channel windows.
        internal sealed class ControlPeak {
            internal int Center,Radius;
            internal bool Used;
            internal readonly long[] Fixed=new long[151],Moving=new long[151];
        }
        internal static List<ControlPeak> Controls(long[] reference,double[][] map){
            var peaks=new List<ControlPeak>();
            for(int c=1;c<8190;c++){
                if(map[c/8]!=null||reference[c]<=reference[c-1]||reference[c]<reference[c+1])continue;
                foreach(int radius in new[]{0,3,12,32,64}){
                    int width=2*radius+1;
                    int left=c-radius-width,right=c+radius+width;
                    if(left<0||right>=8191||map[left/8]!=null||map[right/8]!=null)continue;
                    long center=0,lower=0,upper=0;
                    for(int k=c-radius;k<=c+radius;k++){
                        center+=reference[k];lower+=reference[k-width];upper+=reference[k+width];
                    }
                    if(!Excess(center,Math.Max(lower,upper)))continue;
                    peaks.Add(new ControlPeak{Center=c,Radius=radius});
                    c=right;break;
                }
            }
            return peaks;
        }
        static bool Excess(long a,long b)=>a-b>6*Math.Sqrt(a+b);
        readonly List<ControlPeak> controls;
        readonly long[] prefix;
        internal bool Conflict(double gain,DriftSurvey survey){
            bool compared=false,conflict=false;
            int center=30+(int)Math.Round((gain-1)*1000);
            foreach(var peak in controls){
                long fixedSum=0,movingSum=0;
                for(int j=Math.Max(0,center-6);j<=Math.Min(150,center+6);j++){
                    if((center-30)*(j-30)<=0)continue;
                    fixedSum+=peak.Fixed[j];movingSum+=peak.Moving[j];
                }
                if(fixedSum+movingSum==0)continue;
                if(!peak.Used){peak.Used=true;survey.UsedControls++;}
                survey.Comparisons++;compared=true;
                if(Excess(fixedSum,movingSum))conflict=true;
            }
            if(!compared)survey.UncheckedRows++;
            return conflict;
        }
        internal DriftFit(double[][] map,List<ControlPeak> peaks){
            controls=peaks;
            if(peaks.Count>0)prefix=new long[8193];
            logP=map;
            int id=-1;
            for(int k=0;k<map.Length;k++){
                if(map[k]==null)continue;
                if(k==0||map[k-1]==null)id++;
                band[k]=id;logSize[id]++;
            }
            for(int b=0;b<=id;b++)logSize[b]=Math.Log(logSize[b]);
        }
        internal void Add(uint[] row,double gain,int sign){
            int j=Math.Max(0,Math.Min(150,30+(int)Math.Round((gain-1)*1000)));
            if(j==30)return;
            if(prefix!=null)Array.Clear(prefix,0,prefix.Length);
            Array.Clear(local,0,5);Array.Clear(contrast,0,5);
            for(int i=0;i<row.Length;i++){
                int channel=(int)(row[i]>>16),k=channel/8;
                uint n=row[i]&65535;
                if(n==65535)n=row[++i];
                if(prefix!=null)prefix[channel+1]=n;
                var values=logP[k];
                if(values==null)continue;
                int b=band[k];
                local[b]+=n*(values[j]-values[30]);
                contrast[b]+=n*(values[j]+logSize[b]);
            }
            if(prefix!=null){
                for(int k=1;k<prefix.Length;k++)prefix[k]+=prefix[k-1];
                foreach(var peak in controls){
                    int c=peak.Center,r=peak.Radius,m=(int)Math.Round(c*gain);
                    if(Math.Abs(m-c)<=2*r)continue;
                    long alternative;
                    if(m-r<0||m+r>=8191||logP[(m-r)/8]!=null||logP[(m+r)/8]!=null){
                        // If the predicted peak is not observable, test whether
                        // a resolved peak persists between its original sidebands.
                        int width=2*r+1;
                        long left=prefix[c-r]-prefix[c-r-width];
                        long right=prefix[c+r+1+width]-prefix[c+r+1];
                        alternative=Math.Max(left,right);
                    }else alternative=prefix[m+r+1]-prefix[m-r];
                    peak.Fixed[j]+=sign*(prefix[c+r+1]-prefix[c-r]);
                    peak.Moving[j]+=sign*alternative;
                }
            }
            for(int b=0;b<5;b++){
                evidence[5*j+b]+=sign*local[b];
                shape[5*j+b]+=sign*contrast[b];
                if(local[b]<=0||contrast[b]<=0)continue;
                for(int c=0;c<b;c++)
                    if(local[c]>0&&contrast[c]>0)together[25*j+5*b+c]+=sign;
            }
        }
        // A strong contradiction in any individual band vetoes a common gain.
        // This is a conservative diagnostic, not a calibrated significance test.
        readonly double[] profile=new double[5*151];
        internal bool Disagrees(uint[] row,double gain){
            int center=30+(int)Math.Round((gain-1)*1000);
            Array.Clear(profile,0,profile.Length);
            for(int i=0;i<row.Length;i++){
                int k=(int)(row[i]>>19);uint n=row[i]&65535;
                if(n==65535)n=row[++i];
                var values=logP[k];if(values==null)continue;
                int offset=151*band[k];
                for(int j=0;j<151;j++)profile[offset+j]+=n*values[j];
            }
            for(int offset=0;offset<profile.Length;offset+=151){
                int best=0;
                for(int j=1;j<151;j++)if(profile[offset+j]>profile[offset+best])best=j;
                if(Math.Abs(best-center)>6&&profile[offset+best]-profile[offset+center]>18)return true;
            }
            return false;
        }
        internal bool Supported(double gain){
            int center=30+(int)Math.Round((gain-1)*1000);
            if(center==30)return false;
            // Pool only estimates of the same sign within six grid steps.
            int low=Math.Max(center-6,center>30?31:0);
            int high=Math.Min(center+6,center<30?29:150);
            int votes=0;
            for(int b=0;b<5;b++){
                double score=0,fit=0;
                for(int j=low;j<=high;j++){
                    score+=evidence[5*j+b];fit+=shape[5*j+b];
                }
                if(Math.Min(score,fit)<Math.Log(20))continue;
                // Both voting bands must also support the shift in a common row.
                for(int c=0;c<b;c++)if((votes&(1<<c))!=0)
                    for(int j=low;j<=high;j++)if(together[25*j+5*b+c]>0)return true;
                votes|=1<<b;
            }
            return false;
        }
    }
}
