using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
namespace BecquerelMonitor {
internal static class WaterfallSearch {
 internal sealed class Result { public List<Block> Blocks=new List<Block>(); public List<Band> Bands=new List<Band>(); public int Groups; }
 internal sealed class Block { public DateTime Start,End; public int Part; public double Seconds,Temperature,Center,Fwhm; public double[] Counts; }
 internal sealed class Band { public string Name; }
}
}
class ResearchProbe {
 static int Main() {
 var input=new BecquerelMonitor.WaterfallSearch.Result {Groups=4};
 input.Bands.Add(new BecquerelMonitor.WaterfallSearch.Band {Name="ROI"});
 for(int i=0;i<240;i++) {
 double wave=Math.Sin(2*Math.PI*i/24), a=100+20*wave;
 var start=new DateTime(2026,1,1).AddHours(i+(i>=120 ? 5:0));
 input.Blocks.Add(new BecquerelMonitor.WaterfallSearch.Block {Start=start,End=start.AddHours(1),Part=i>=120?1:0,Seconds=3600,
 Temperature=20+wave,Center=480+wave,Fwhm=30+wave,Counts=new[]{a,100-wave*10,100d,100d,400+10*wave,a}});
 }
 var r=BecquerelMonitor.WaterfallResearch.Run(input,CancellationToken.None,null);
 var corr=r.Correlations.First(c=>c.X==0 && c.Y==1 && c.Lag==0);
 if(corr.R<0.99 || corr.Detrended<0.99 || r.Coverage>=1 || r.Coverage<0.9) return 1;
 var p=r.Periods.Where(v=>v.Series==0).OrderByDescending(v=>v.Power).First();
 if(Math.Abs(p.Hours-24)>3 || p.ValidationPower<0.8) return 2;
 var models=r.Models.Where(m=>m.Method=="NMF" && m.Rank==2).ToArray();
 if(models.Length!=2 || models.Any(m=>double.IsNaN(m.SSE)||m.SSE<0||m.Stability<0.5||m.Stability>1.00001)) return 3;
 var pca=r.Models.Where(m=>m.Method=="PCA").ToArray();
 if(pca[1].SSE>pca[0].SSE+1e-10) return 4;
 foreach(var block in input.Blocks) block.Counts=new[]{25d,25d,25d,25d,100d,25d};
 var flat=BecquerelMonitor.WaterfallResearch.Run(input,CancellationToken.None,null);
 if(flat.Models.Where(m=>m.Method=="PCA"||m.Method=="Robust").Any(m=>m.Rank!=0||m.Components.Count!=0||m.SSE>1e-20)) return 6;
 try { var c=new CancellationToken(true); BecquerelMonitor.WaterfallResearch.Run(input,c,null); return 5; } catch(OperationCanceledException) {}
 Console.WriteLine(string.Format(System.Globalization.CultureInfo.InvariantCulture,"OK r={0} period={1} holdout={2} stability={3}",corr.R,p.Hours,p.ValidationPower,models[0].Stability));
 return 0;
 }
}
