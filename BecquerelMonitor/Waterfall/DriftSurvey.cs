using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using static BecquerelMonitor.DriftRead;

namespace BecquerelMonitor
{
    internal sealed class DriftSurvey
    {
        internal sealed class Window
        {
            internal int L,R,Modified,Estimated,Limited;
            internal string Reason;
            internal double Shift;
        }
        internal readonly Sample All;
        internal readonly List<Window> Windows=new List<Window>();
        internal DriftPath Path;
        internal int L,R,Modified,Tested,Limited;
        internal readonly List<double[]> Edges=new List<double[]>();
        internal bool Broad;
        internal string Fallback;
        internal int Disagreements;
        internal int ControlCount,UsedControls,Conflicts,UncheckedRows;
        internal long Comparisons;
        internal int ReferenceStop,ReferenceCount;
        internal Record D=>All.D;
        internal DriftSurvey(Sample all){All=all;}
        internal static Sample Source(Record d,CancellationToken token){
            var s=new Sample{D=d,L=0,R=d.Count,Sum=new long[d.Channels]};
            for(int i=0;i<d.Count;i++){
                token.ThrowIfCancellationRequested();
                d.Expand(i,null,s.Sum);s.Exposure=checked(s.Exposure+d.Us[i]);
            }
            return s;
        }
        internal void Run(int l,int r,CancellationToken token,Action<string,int> notify){
            if(D.P==null||D.Channels!=8192)throw new DriftArchiveException("Unsupported");
            L=l;R=r;
            Path=new DriftPath{G=Enumerable.Repeat(1d,D.Count).ToArray(),
                SD=Enumerable.Repeat(double.NaN,D.Count).ToArray()};
            ContinuousGain.Run(this,token,notify);
        }
    }
}
