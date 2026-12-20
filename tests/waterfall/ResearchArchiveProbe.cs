using System;
using System.IO;
using System.Reflection;
using System.Collections;
using System.Threading;
using System.Globalization;
using System.Diagnostics;
class ResearchArchiveProbe {
 const BindingFlags F=BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Instance|BindingFlags.Static;
 static object V(object o,string n){return o.GetType().GetField(n,F).GetValue(o);}
 static int Main(string[] args){
  CultureInfo.CurrentCulture=CultureInfo.InvariantCulture;
  var asm=Assembly.LoadFrom(Path.GetFullPath(args[0]));
  var rt=asm.GetType("BecquerelMonitor.AswfReader",true);
  var it=asm.GetType("BecquerelMonitor.IWaterfallReader",true);
  var search=asm.GetType("BecquerelMonitor.WaterfallSearch",true);
  var cfgtype=search.GetNestedType("Settings",F);
  var study=search.GetMethod("Study",F);
  var run=asm.GetType("BecquerelMonitor.WaterfallResearch",true).GetMethod("Run",F);
  foreach(string path in args[1].Split('|')){
   using(var reader=(IDisposable)Activator.CreateInstance(rt,F,null,new object[]{path},null)){
    long count=(long)it.GetProperty("Count").GetValue(reader,null);
    foreach(long first in new long[]{0,count/3}) {
   long last=Math.Min(count-1,first+719);
    var cfg=Activator.CreateInstance(cfgtype,true);cfgtype.GetField("Extended",F).SetValue(cfg,true);
    var sw=Stopwatch.StartNew();
    var result=study.Invoke(null,new object[]{reader,first,last,-1,-1,CancellationToken.None,null,cfg});
    var blocks=(ICollection)V(result,"Blocks");
    var research=run.Invoke(null,new object[]{result,CancellationToken.None,null});
    Console.WriteLine("FILE {0} rows {1}..{2} of {3} blocks {4} coverage {5:F4} elapsed {6}s",Path.GetFileName(path),first,last,count,blocks.Count,V(research,"Coverage"),sw.Elapsed.TotalSeconds);
    foreach(object m in (IEnumerable)V(research,"Models"))
     Console.WriteLine("  {0} rank={1} seed={2} holdoutRMS={3:G6} SSE={4:G6} stability={5:F4}",V(m,"Method"),V(m,"Rank"),V(m,"Seed"),V(m,"Error"),V(m,"SSE"),V(m,"Stability"));
    foreach(object p in (IEnumerable)V(research,"Periods"))
     if((int)V(p,"Series")==0 && Math.Abs((double)V(p,"Hours")-24)<1e-8)
      Console.WriteLine("  daily power={0:G6} validation={1:G6} cycles={2:F2}",V(p,"Power"),V(p,"ValidationPower"),V(p,"Cycles"));
   }
  }
  }
  return 0;
 }
}
