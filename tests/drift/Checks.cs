using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Reflection;
using System.Collections.Generic;
using Aswf;

// Compile together with aswf/sdk/csharp/{Aswf,Live}.cs. Run in an empty directory.
class DriftChecks {
 const BindingFlags Flags=BindingFlags.Static|BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic;
 static Assembly app;
 static Type TypeOf(string name)=>app.GetType("BecquerelMonitor."+name,true);
 static object New(string name,params object[] args)=>Activator.CreateInstance(TypeOf(name),Flags & ~BindingFlags.Static,null,args,null);
 static object Get(object obj,string name)=>obj.GetType().GetField(name,Flags).GetValue(obj);
 static void Set(object obj,string name,object value)=>obj.GetType().GetField(name,Flags).SetValue(obj,value);
 static void Require(bool ok,string msg){if(!ok)throw new Exception(msg);}
 static uint[] Shift(uint[] input,double g,int row)=>(uint[])TypeOf("DriftRead").GetMethod("ShiftCounts",Flags).Invoke(null,new object[]{input,g,row});
 static void Equal(uint[] a,uint[] b){
  if(a.Length!=b.Length)throw new InvalidDataException();
  for(int i=0;i<a.Length;i++)if(a[i]!=b[i])throw new InvalidDataException("channel "+i);
 }
 // Independent destination sum. Each pulse is assigned by a uniform
 // sub-channel lattice. For large bins count lattice points analytically.
 static uint[] Reference(uint[] input,double gain,int row){
  if(gain==1)return (uint[])input.Clone();
  var result=new uint[8192];
  uint state=unchecked((uint)(row+1)*0x9e3779b1u);
  Func<int,double> edge=k=>k==0?0:k<=7168||gain>=1?(k-.5)/gain+.5:
    k+(8191-k)*(7167.5/gain-7167.5)/1023;
  result[8191]=input[8191];
  for(int i=0;i<8191;i++){
   uint n=input[i];if(n==0)continue;
   state^=state<<13;state^=state>>17;state^=state<<5;
   double u=state/4294967296d,a=edge(i),b=edge(i+1);
   if(n<=128){
    for(int q=1;q<=n;q++){
     int j=(int)Math.Ceiling(a+(b-a)*((q-u)/n))-1;
     checked{result[j]++;}
    }
   }else{
    Func<int,long> cum=x=>x<=a?0:x>=b?n:(long)Math.Floor(n*((x-a)/(b-a))+u);
    for(int j=(int)a;j<b;j++)checked{result[j]+=(uint)(cum(j+1)-cum(j));}
   }
  }
  return result;
 }
 static void Limits(){
  foreach(double g in new[]{.97,1,1.12}){
   foreach(int c in new[]{0,1,7167,7168,8150,8190,8191}){
    var input=new uint[8192];input[c]=100000;
    var actual=Shift(input,g,0);
    // Independent overlap oracle in channel-centre coordinates.
    Func<double,double> edge=x=>c==8191?x:x==-.5?-.5:g>=1||x<=7167.5?x/g:
        x+7167.5*(1/g-1)*(8190.5-x)/1023;
    double l=edge(c-.5),r=edge(c+.5);
    Require(l>=-.5&&r<=8191.5&&actual.Sum(v=>(long)v)==100000,"range");
    for(int k=0;k<8192;k++){
     double mass=Math.Max(0,Math.Min(r,k+.5)-Math.Max(l,k-.5))*100000/(r-l);
     Require(Math.Abs(actual[k]-mass)<1.000001&&(mass>0||actual[k]==0),"overlap "+c);
    }
   }
  }
  foreach(int row in new[]{0,1,72,84598}){
   var many=new uint[8192];
   foreach(int i in new[]{0,1,2,976,977,978,7167,7168,7169,8190,8191})many[i]=(uint)(1+i%13);
   foreach(double g in new[]{.97,.999,1d,1.02,1.12})Equal(Reference(many,g,row),Shift(many,g,row));
  }
  bool overflow=false;
  var high=new uint[8192];high[0]=high[1]=uint.MaxValue;
  try{Shift(high,1.12,0);}catch(TargetInvocationException ex){overflow=ex.InnerException is OverflowException;}
  Require(overflow,"count overflow");
  bool rejected=false;
  try{Equal(new uint[]{1,2},new uint[]{2,1});}catch(InvalidDataException){rejected=true;}
  Require(rejected,"permutation");
 }
 static void Simultaneous(){
  foreach(double second in new[]{1.02,1.04,.98,1d}){
   var d=New("DriftRead+Record");var sample=New("DriftRead+Sample");
   var rows=new uint[30][];
   for(int i=0;i<30;i++){
    var counts=new uint[8192];
    for(int c=0;c<8192;c++){
     double x=(c/(i<10?1:1.02)-1200)/28;
     double y=(c/(i<10?1:second)-2920)/28;
     counts[c]=(uint)(4+Math.Round(5000*(Math.Exp(-.5*x*x)+Math.Exp(-.5*y*y))));
    }
    rows[i]=(uint[])TypeOf("DriftRead+Record").GetMethod("Pack",Flags).Invoke(null,new object[]{counts,new List<uint>(),0L});
   }
   Set(d,"Rows",rows);Set(d,"End",new long[30]);Set(d,"Valid",Enumerable.Repeat(true,30).ToArray());Set(d,"Cut",new bool[30]);
   Set(d,"P",new[]{0d,.5});Set(d,"E",Enumerable.Range(0,8192).Select(x=>.5*x).ToArray());
   Set(sample,"D",d);Set(sample,"R",30);
   var survey=New("DriftSurvey",sample);
   survey.GetType().GetMethod("Run",Flags).Invoke(survey,new object[]{10,30,CancellationToken.None,null});
   int changed=(int)Get(survey,"Modified");
   Console.WriteLine("1.02 / "+second+" changed "+changed);
   Require(changed==(second==1.02?20:0),"simultaneous peaks");
  }
 }
 static void Stationary(){
  const int n=30;
  var d=New("DriftRead+Record");var sample=New("DriftRead+Sample");
  Set(d,"End",new long[n]);Set(d,"Valid",Enumerable.Repeat(true,n).ToArray());Set(d,"Cut",new bool[n]);
  Set(d,"P",new[]{0d,.405});Set(d,"E",Enumerable.Range(0,8192).Select(x=>.405*x).ToArray());
  Set(sample,"D",d);Set(sample,"R",n);
  var type=TypeOf("DriftRead").GetMethod("Continuous",Flags);
  var rowType=type.GetParameters()[0].ParameterType;
  var before=Activator.CreateInstance(rowType);var after=Activator.CreateInstance(rowType);
  rowType.GetProperty("Sequence").SetValue(after,1u,null);
  rowType.GetProperty("EndTicks").SetValue(before,50000000L,null);
  rowType.GetProperty("DurationUs").SetValue(after,5000000UL,null);
  foreach(long offset in new long[]{0,1,-1,1000000,9999999,10000000,10000001}){
   rowType.GetProperty("EndTicks").SetValue(after,100000000L+offset,null);
   Require((bool)type.Invoke(null,new[]{before,after})==(offset==0),"inferred gap");
  }
  int failures=0;
  foreach(int width in new[]{0,2,12})foreach(int height in new[]{1000,1000000})for(int phase=0;phase<8;phase++){
   var counts=Enumerable.Repeat(1u,8192).ToArray();
   foreach(int c in new[]{1480+phase,3600+phase})for(int k=-4*width;k<=4*width;k++)
    counts[c+k]+=(uint)Math.Round(width==0?height:height*Math.Exp(-.5*k*k/(width*width)));
   var row=(uint[])TypeOf("DriftRead+Record").GetMethod("Pack",Flags).Invoke(null,new object[]{counts,new List<uint>(),0L});
   Set(d,"Rows",Enumerable.Repeat(row,n).ToArray());
   var s=New("DriftSurvey",sample);
   s.GetType().GetMethod("Run",Flags).Invoke(s,new object[]{10,11,CancellationToken.None,null});
   if((int)Get(s,"Modified")!=0)failures++;
  }
  Console.WriteLine("Stationary false changes: "+failures+"/48");
  Require(failures==0,"stationary");
 }
 static void Estimate(){
  foreach(int line in new[]{0,1,2,3})EstimateLine(line);
 }
 static void EstimateLine(int line){
  const int n=30;
  var d=New("DriftRead+Record");var sample=New("DriftRead+Sample");
  var rows=new uint[n][];var cut=new bool[n];var valid=Enumerable.Repeat(true,n).ToArray();
  valid[2]=false;cut[10]=cut[19]=cut[28]=true;
  for(int i=0;i<n;i++){
   var entries=new List<uint>();
   double g=i<10?1:i<19?1.02:.98;
   for(int c=0;c<8192;c++){
    int count=4;
    foreach(int center in new[]{660,1200,2920,3600,5200})
     count+=(int)Math.Round(5000*Math.Exp(-.5*Math.Pow((c/g-center)/28,2)));
    if(line!=0&&c==(line==3?8100:(int)Math.Round(7300*(line==1?1:g))))count+=20000;
    if(i>=28)count=c==20?500:0;
    if(count>0)entries.Add((uint)((c<<16)|count));
   }
   rows[i]=entries.ToArray();
  }
  Set(d,"Rows",rows);Set(d,"End",new long[n]);Set(d,"Valid",valid);Set(d,"Cut",cut);
  Set(d,"P",new[]{0d,.5});Set(d,"E",Enumerable.Range(0,8192).Select(x=>.5*x).ToArray());
  Set(sample,"D",d);Set(sample,"R",n);
  foreach(int start in new[]{0,28}){
   var s=New("DriftSurvey",sample);
   s.GetType().GetMethod("Run",Flags).Invoke(s,new object[]{start,n,CancellationToken.None,null});
   var gain=(double[])Get(Get(s,"Path"),"G");
   Require((int)Get(s,"ReferenceStop")==10&&(int)Get(s,"ReferenceCount")==9,"reference");
   if(start==28){
    Require((int)Get(s,"Modified")==0&&gain==null,"empty section");
    var win=((System.Collections.IList)Get(s,"Windows"))[0];
    Require((int)Get(win,"Estimated")==0&&(string)Get(win,"Reason")=="NoData","window");
    var prior=System.Globalization.CultureInfo.CurrentUICulture;
    foreach(string lang in new[]{"ru-RU","en-US"}){
     System.Globalization.CultureInfo.CurrentUICulture=new System.Globalization.CultureInfo(lang);
     var text=(string)TypeOf("DriftPreview").GetMethod("ResultLine",Flags).Invoke(null,new[]{win});
     Require(text.Contains(lang=="ru-RU"?"Недостаточно данных":"Insufficient data")&&text.Contains("0/2"),lang);
    }
    System.Globalization.CultureInfo.CurrentUICulture=prior;
    continue;
   }
   if(line!=0){
    Require((int)Get(s,"ControlCount")>0&&(int)Get(s,"UsedControls")>0&&
        (long)Get(s,"Comparisons")>0,"reference peak not used "+line);
   }else Require((int)Get(s,"ControlCount")==0,"unexpected reference peak");
   if(line==1||line==3){
    Require((int)Get(s,"Conflicts")>=18,"stationary peak not detected");
    Require(gain==null||gain.Skip(10).Take(18).All(v=>v==1),"stationary control moved");
    continue;
   }
   Require(gain[2]==1&&gain[28]==1&&gain[29]==1,"excluded rows");
   for(int i=10;i<28;i++)Require(Math.Abs(gain[i]-(i<19?1.02:.98))<=.001,"synthetic gain "+i+" "+gain[i]);
  }
 }
 static void Controls(){
  const int n=30;
  foreach(int scenario in new[]{0,1,2,3,4,5,6,7,8,9,10,11,12,13,14}){
   var d=New("DriftRead+Record");var sample=New("DriftRead+Sample");
   double step=scenario==4||scenario==14?.405:.5;
   var rows=new uint[n][];
   for(int i=0;i<n;i++){
    var entries=new List<uint>();
    for(int c=0;c<8192;c++){
     double factor=i>=10&&scenario==4?.98:1;
     if(i>=10&&scenario>=7&&scenario<=10)factor=new[]{.97,1.12,.96,1.13}[scenario-7];
     int count=4;
     foreach(double energy in new[]{330d,600,1460,1800,2600})
      count+=(int)Math.Round(5000*Math.Exp(-.5*Math.Pow((c/factor-energy/step)/28,2)));
     if(scenario==1)count=c%41==0?11:10;
     if(i>=10){
      if(scenario>=11&&scenario<=13){
       // Two non-coincident shifts and a stationary line outside the model.
       double center=i<20?1224:2920*(scenario==11?.98:scenario==12?1.06:1.02);
       count=c==7300?900:4+(int)Math.Round(50000*Math.Exp(-.5*Math.Pow((c-center)/28,2)));
      }
      if(scenario==6){
       // Only one line moves, a second line outside the bands stays fixed.
       count=c==7300?900:4+(int)Math.Round(50000*Math.Exp(-.5*Math.Pow((c-1224)/28d,2)));
      }
      if(scenario==0)count=i==10&&c==1200?1:0;
      if(scenario==2)count*=c<2000?2:1;
      if(scenario==3)count=i%5==0&&c==2920?1:0;
     }
     if(count>0)entries.Add((uint)((c<<16)|count));
    }
    rows[i]=entries.ToArray();
   }
   Set(d,"Rows",rows);Set(d,"End",new long[n]);Set(d,"Valid",Enumerable.Repeat(true,n).ToArray());Set(d,"Cut",new bool[n]);
   Set(d,"P",new[]{0d,step});Set(d,"E",Enumerable.Range(0,8192).Select(x=>step*x).ToArray());
   Set(sample,"D",d);Set(sample,"R",n);
   var survey=New("DriftSurvey",sample);
   survey.GetType().GetMethod("Run",Flags).Invoke(survey,new object[]{10,n,CancellationToken.None,null});
   Require((bool)Get(survey,"Broad")==(scenario!=4&&scenario!=14),"band selection");
   if(scenario==5||scenario==14){
    var model=(string)TypeOf("DriftPreview").GetMethod("ModelReport",Flags).Invoke(null,new object[]{survey});
    Require(model.Contains(scenario==14?"Coverage":"")&&model.Contains("–")&&
        model.Split('–').Length==(scenario==14?3:6)+(scenario==14?1:0),"model report "+model);
   }
   if(scenario>=7&&scenario<=10)Require((int)Get(survey,"Limited")>0,"grid boundary "+scenario);
   if(scenario!=4)Require((int)Get(survey,"Modified")==0,"false change "+scenario);
   else Require(((double[])Get(Get(survey,"Path"),"G")).Skip(10).All(x=>Math.Abs(x-.98)<=.001),"negative shift two bands");
  }
  Func<double,double,bool> near=(a,b)=>(bool)TypeOf("ContinuousGain").GetMethod("Compatible",Flags).Invoke(null,new object[]{a,b});
  Require(!near(.999,1.001)&&!near(1.02,1.04)&&near(.98,.985)&&near(1.02,1.026),"anchor");
  var view=TypeOf("DriftView");
  foreach(int k in new[]{0,10,29})
   Require((bool)TypeOf("DriftPreview").GetMethod("IsSelection",Flags).Invoke(null,new object[]{(long)k,(long)k,30L}),"one row");
  foreach(double gain in new[]{1d,1.02,1.1}){
   var edge=view.GetMethod("EndEdge",Flags).Invoke(null,new object[]{gain});
   var code=view.GetMethod("CorrectedCoverage",Flags).Invoke(null,new object[]{8191d,8192d,edge});
   var data=new uint[8192];data[8191]=947;
   Require((byte)code==1&&Shift(data,gain,1)[8191]==947,"terminal bin");
  }
  foreach(long gap in new[]{0L,2L,-2L}){
   var fractions=(double[])view.GetMethod("TimeCoverage",Flags).Invoke(null,new object[]{
    new long[]{0,5+gap},new long[]{5,10},new long[]{2,2},0,2,0L,10L,1});
   Require(Math.Abs(fractions[0]-(gap>0?.8:1))<1e-10,"time coverage");
  }
  var shortRecord=New("DriftRead+Record");
  Set(shortRecord,"P",new[]{0d,.3});
  Set(shortRecord,"E",Enumerable.Range(0,8192).Select(i=>.3*i).ToArray());
  var shortSample=New("DriftRead+Sample");Set(shortSample,"D",shortRecord);
  var chart=New("DriftView");Set(chart,"S",shortSample);
  Require((double)view.GetMethod("Energy",Flags).Invoke(chart,new object[]{1d})==2800,"short axis");
  using(var plot=(IDisposable)New("DriftPlot")){
   Set(plot,"Data",shortSample);
   plot.GetType().GetMethod("Zoom",Flags).Invoke(plot,new object[]{0d,double.MaxValue});
   Require((double)Get(plot,"hi")==2800,"short plot axis");
   for(int i=0;i<40;i++){
    double span=(double)Get(plot,"hi")-(double)Get(plot,"lo");
    plot.GetType().GetMethod("Zoom",Flags).Invoke(plot,new object[]{1460d,span/100});
    Require((double)Get(plot,"hi")-(double)Get(plot,"lo")>=4,"zoom floor");
   }
  }
  Func<double,double,int,int> pixel=(time,n,x)=>(int)view.GetMethod("Pixel",Flags).Invoke(null,new object[]{(byte)1,time,100d,n,x,0});
  Require(pixel(1,1,5)==pixel(.99,1,5)&&pixel(.99,1,5)!=pixel(.99,50,5)&&
    pixel(.99,1,0)!=pixel(1,1,0)&&pixel(0,1,5)!=pixel(.99,1,5),"partial time intensity");
  // At 50 keV offset the first pixels of the default scale have no energy coverage.
  Func<double,int,int> margin=(time,x)=>(int)view.GetMethod("Pixel",Flags).Invoke(null,new object[]{(byte)2,time,1d,0d,x,0});
  Require(margin(.99,0)==pixel(.99,1,0)&&margin(.99,0)!=margin(1,0)&&
          margin(.99,4)==margin(1,4)&&margin(0,0)==margin(1,0),"time gap outside energy range");
  var end=(double)view.GetMethod("EndEdge",Flags).Invoke(null,new object[]{1.1});
  Func<double,double,byte> part=(a,b)=>(byte)view.GetMethod("CorrectedCoverage",Flags).Invoke(null,new object[]{a,b,end});
  Require(part(7445,7446)==1&&part(7446,7446.1)==3&&part(7446.3,7446.7)==3&&
    part(7446.8,7447)==3&&part(7447,7448)==2&&part(8191,8192)==1,"fractional end bin");
  Func<double,double,byte> status=(a,b)=>(byte)view.GetMethod("Coverage",Flags).Invoke(null,new object[]{a,b,end});
  Require(status(end-1,end)==1&&status(end-.5,end+.5)==3&&status(end,end+1)==2,"coverage");
 }
 static void Cancellation(){
  // Short independent fixture, no device or original file required.
  var source=Path.GetFullPath("control.aswf");
  using(var writer=AswfWriter.Create(source,8192)){
   for(int i=0;i<501;i++){
    var counts=new uint[8192];counts[8150]=50;counts[970]=500;
    writer.Write(counts,5000000,(i+1)*50000000L);
   }
   writer.Complete();
  }
  var original=File.ReadAllBytes(source);
  var d=New("DriftRead+Record");
  Set(d,"End",Enumerable.Range(1,501).Select(i=>i*50000000L).ToArray());
  Set(d,"Us",Enumerable.Repeat(5000000L,501).ToArray());
  Set(d,"Total",Enumerable.Repeat(550L,501).ToArray());
  Set(d,"E",new double[8192]);Set(d,"Rows",Enumerable.Range(0,501).Select(i=>new[]{(970u<<16)|500u,(8150u<<16)|50u}).ToArray());
  foreach(int stage in new[]{0,70,99}){
   var output=Path.GetFullPath("cancel-"+stage+".aswf");bool caught=false;
   using(var cts=new CancellationTokenSource()){
    Action<string,int> progress=(s,p)=>{if(p==stage)cts.Cancel();};
    try{
     TypeOf("DriftRead").GetMethod("Export",Flags).Invoke(null,new object[]{source,output,d,Enumerable.Repeat(.97,501).ToArray(),cts.Token,progress});
    }catch(TargetInvocationException ex){
     var e=ex.InnerException;
     if(e.GetType()!=TypeOf("DriftArchiveException")||(string)Get(e,"Code")!="Partial")throw;
     string path=(string)Get(e,"TemporaryPath");
     Require(path.StartsWith(output+".")&&path.EndsWith(".partial")&&File.Exists(path),"temporary path");
     caught=true;
    }
   }
   Require(caught&&!File.Exists(output)&&original.SequenceEqual(File.ReadAllBytes(source)),"cancel "+stage);
  }
  var corrected=Path.GetFullPath("uniform.aswf");
  TypeOf("DriftRead").GetMethod("Export",Flags).Invoke(null,new object[]{source,corrected,d,Enumerable.Repeat(.97,501).ToArray(),CancellationToken.None,null});
  using(var file=AswfReader.Open(corrected)){
   Require(file.Metadata["bm_drift"].ToString().Contains("7167"),"taper metadata");
   int read=0;
   foreach(var row in file.ReadAll()){
    Require(row.Counts[1000]>=480&&row.Counts.Sum(v=>(long)v)==550,"central line");
    Equal(Reference(new uint[8192].Select((v,i)=>i==970?500u:i==8150?50u:0u).ToArray(),.97,read++),row.Counts);
   }
   Require(read==501,"uniform reopen");
  }
 }
 static void Verify(string source,string dest,string gainFile){
  var gains=File.ReadAllLines(gainFile).Select(s=>double.Parse(s,System.Globalization.CultureInfo.InvariantCulture)).ToArray();
  using(var a=AswfReader.Open(source))
  using(var b=AswfReader.Open(dest))
  using(var x=a.ReadAll().GetEnumerator())
  using(var y=b.ReadAll().GetEnumerator()){
   int i=0;bool tested=false;
   while(x.MoveNext()){
    Require(y.MoveNext(),"short export");
    var m=x.Current;var n=y.Current;
    Require(m.EndTicks==n.EndTicks&&m.DurationUs==n.DurationUs&&m.Sequence==n.Sequence&&m.Session==n.Session&&m.Grid==n.Grid,"row "+i);
    var expected=Reference(m.Counts,gains[i],i);
    Equal(expected,n.Counts);
    if(!tested&&n.Counts.Any(v=>v>0)){
     tested=true;
     int c=Array.FindIndex(n.Counts,v=>v>0);
     var swapped=(uint[])n.Counts.Clone();
     swapped[c]--;swapped[(c+1)%8192]++;
     bool caught=false;try{Equal(expected,swapped);}catch(InvalidDataException){caught=true;}
     Require(caught,"undetected adjacent-channel mutation");
    }
    i++;
   }
   Require(i==gains.Length&&!y.MoveNext()&&b.IsComplete,"length");
   if(!tested)Console.WriteLine("Empty archive: mutation not applicable");
   Console.WriteLine(i+" rows checked channel by channel");
  }
 }
 static void Main(string[] args){
  app=Assembly.LoadFrom(Path.GetFullPath(args[0]));
  Limits();Simultaneous();Stationary();Estimate();Controls();Console.WriteLine("limits and gain OK");
  Cancellation();Console.WriteLine("cancellation OK");
  if(args.Length==4)Verify(args[1],args[2],args[3]);
 }
}
