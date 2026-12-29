using System;

namespace BecquerelMonitor
{
    // Compare the estimated scale with unity in disjoint bands.
    // This is a consistency screen, not a test on held-out events.
    internal sealed class DriftFit
    {
        readonly int[] band=new int[1024];
        readonly double[][] logP;
        readonly double[] evidence=new double[5],shape=new double[5],logSize=new double[5];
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
                evidence[b]+=sign*(double)n*(values[j]-values[30]);
                shape[b]+=sign*(double)n*(values[j]+logSize[b]);
            }
        }
        internal bool Supported(){
            int votes=0;
            for(int b=0;b<5;b++)if(Math.Min(evidence[b],shape[b])>=Math.Log(20))votes++;
            return votes>=2;
        }
    }
}
