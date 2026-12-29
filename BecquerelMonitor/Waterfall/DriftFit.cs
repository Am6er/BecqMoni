using System;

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
        internal DriftFit(double[][] map){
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
            Array.Clear(local,0,5);Array.Clear(contrast,0,5);
            for(int i=0;i<row.Length;i++){
                int k=(int)(row[i]>>19);
                uint n=row[i]&65535;
                if(n==65535)n=row[++i];
                var values=logP[k];
                if(values==null)continue;
                int b=band[k];
                local[b]+=n*(values[j]-values[30]);
                contrast[b]+=n*(values[j]+logSize[b]);
            }
            for(int b=0;b<5;b++){
                evidence[5*j+b]+=sign*local[b];
                shape[5*j+b]+=sign*contrast[b];
                if(local[b]<=0||contrast[b]<=0)continue;
                for(int c=0;c<b;c++)
                    if(local[c]>0&&contrast[c]>0)together[25*j+5*b+c]+=sign;
            }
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
