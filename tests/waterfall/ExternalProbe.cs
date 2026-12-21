using System;
using System.IO;
using System.Threading;
using System.Globalization;
using BecquerelMonitor;
class ExternalProbe
{
 static int Main(string[] args)
 {
  string path=Path.Combine(args[0],"external-fixture.csv");
  var lines=new System.Text.StringBuilder("#source=fixture\n#units=nT\n#timezone=UTC\n#location=test\n#sensitivity=test\n#resolution_seconds=3600\n#clock_uncertainty_seconds=1\nutc;value\n");
  var input=new WaterfallSearch.Result {Groups=1};
  for(int i=0;i<13;i++){
   var t=new DateTime(2026,1,1,0,0,0,DateTimeKind.Utc).AddHours(i);
   if(i<12) lines.Append(t.ToString("yyyy-MM-ddTHH:mm:ssZ",CultureInfo.InvariantCulture)).Append(";").Append(i+1).Append("\n");
   input.Blocks.Add(new WaterfallSearch.Block {Start=t,End=t,Seconds=1,Part=i>=6?1:0,Counts=new[]{0d,(double)i}});
  }
  File.WriteAllText(path,lines.ToString());
  var src=WaterfallExternal.Read(path);
  var result=WaterfallExternal.Match(src,input,1800,CancellationToken.None);
  if(result.Pairs.Count!=12||result.Missing!=1||double.IsNaN(result.R)||double.IsNaN(result.ControlR)||
    double.IsInfinity(result.R)||double.IsInfinity(result.ControlR)||Math.Abs(result.R-1)>1e-8||Math.Abs(result.ControlR-1)>1e-8||
    result.Pairs[5].Part==result.Pairs[6].Part||!result.Pairs[8].Control||!result.SolarTimingReady)return 1;
  var narrow=WaterfallExternal.Match(src,input,0,CancellationToken.None);
  if(narrow.SolarTimingReady)return 2;
  File.AppendAllText(path,"2026-01-01T13:00:00;5\n");
  try {WaterfallExternal.Read(path);return 3;} catch(FormatException){}
  Console.WriteLine("OK external UTC, segments, matching, missing, control, metadata, invalid offset");
  return 0;
 }
}
