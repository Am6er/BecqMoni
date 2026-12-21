using System;
using System.Collections.Generic;
using System.Threading;

namespace BecquerelMonitor
{
    // Compile with WaterfallEventTrend.cs. The extra columns are not total counts.
    static class WaterfallSearch
    {
        internal class Block
        {
            public long First,Last;
            public int Part;
            public double Seconds;
            public double[] Counts;
        }
        internal class Result
        {
            public int Groups=1;
            public bool Limited;
            public List<Block> Blocks=new List<Block>();
        }
    }

    class EventTrendProbe
    {
        static void Main()
        {
            var scan=new WaterfallSearch.Result();
            WaterfallEventTrend.Result Fit() => WaterfallEventTrend.Evaluate(scan,400,599,0,999,CancellationToken.None);
            foreach(double step in new[]{0d,50d})
            {
                double elapsed=0;
                scan.Blocks.Clear();
                for(int i=0;i<1000;i++)
                {
                    double w=i%2==0?8:12;
                    double rate=2000-(elapsed+w/2)/10+(i>=400 && i<=599?step:0);
                    scan.Blocks.Add(new WaterfallSearch.Block { First=i,Last=i,Seconds=w,
                        Counts=new[]{9999d,w*rate,7777d} });
                    elapsed+=w;
                }
                var r=Fit();
                if(r==null || Math.Abs(r.Difference-step)>1e-8 || r.Lags!=60 || r.Blocks!=1000 ||
                    (Math.Abs(r.Difference)>=2*Math.Max(r.CountingError,r.Error))!=(step!=0))
                    throw new Exception("linear decline or step");
            }
            if(WaterfallEventTrend.Evaluate(scan,400,599,1,1000,CancellationToken.None)!=null) throw new Exception("gap");
            scan.Blocks[450].Part=1;
            if(Fit()!=null) throw new Exception("part");
            scan.Blocks[450].Part=0;
            scan.Limited=true;
            if(Fit()!=null) throw new Exception("limited");
            scan.Limited=false;
            try
            {
                WaterfallEventTrend.Evaluate(scan,400,599,0,999,new CancellationToken(true));
                throw new Exception("cancel");
            }
            catch(OperationCanceledException) { }
            scan.Blocks.Clear();
            foreach(double x in new[]{99,101,100,100,100,101,101,100,100,100,101,99})
            {
                int i=scan.Blocks.Count;
                scan.Blocks.Add(new WaterfallSearch.Block { First=i,Last=i,Seconds=1,Counts=new[]{0d,x} });
            }
            var weak=WaterfallEventTrend.Evaluate(scan,5,6,0,11,CancellationToken.None);
            if(weak==null || Math.Abs(weak.CountingError-Math.Sqrt(60.5))>1e-8 ||
                Math.Abs(weak.Difference)>=2*weak.CountingError) throw new Exception("short event");
            Console.WriteLine("PASS trend, step, unequal exposure, lag, gap, part, short event and cancellation");
        }
    }
}
