using System;

namespace BecquerelMonitor
{
    // Compare the estimated scale with unity in disjoint bands.
    // This is a consistency screen, not a test on held-out events.
    internal sealed class DriftFit
    {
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
            for(int i=0;i<row.Length;i++){
                int k=(int)(row[i]>>19);
                uint n=row[i]&65535;
                if(n==65535)n=row[++i];
                var values=logP[k];
                if(values==null)continue;
                int b=band[k];
                evidence[5*j+b]+=sign*(double)n*(values[j]-values[30]);
                shape[5*j+b]+=sign*(double)n*(values[j]+logSize[b]);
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
                if(Math.Min(score,fit)>=Math.Log(20))votes++;
            }
            return votes>=2;
        }
    }
}
