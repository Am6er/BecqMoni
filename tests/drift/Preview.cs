using System;
using System.Collections;
using System.Globalization;
using System.IO;
using System.Drawing;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Windows.Forms;
using System.Diagnostics;
class Probe {
 const BindingFlags F=BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Instance|BindingFlags.Static;
 static Assembly asm;
 static Type T(string s)=>asm.GetType("BecquerelMonitor."+s,true);
 static object Get(object a,string name)=>a.GetType().GetField(name,F).GetValue(a);
 static void Set(object a,string name,object v)=>a.GetType().GetField(name,F).SetValue(a,v);
 static object New(string s,params object[] args)=>Activator.CreateInstance(T(s),F,null,args,null);
 static object Call(object o,string name,params object[] args)=>(o as Type??o.GetType()).GetMethod(name,F).Invoke(o is Type?null:o,args);
 static void Assert(bool ok,string why){if(!ok)throw new Exception(why);}
 static void Wait(Form f){
   var sw=Stopwatch.StartNew();
   do{Application.DoEvents();Thread.Sleep(25);Assert(sw.Elapsed.TotalSeconds<240&&!f.IsDisposed,"timeout or closed");}while(Get(f,"cancel")!=null);
   Console.WriteLine(((Label)Get(f,"message")).Text);
 }
 static void Snap(Form f,string file){
   f.Refresh();Application.DoEvents();
   using(var b=new Bitmap(f.Width,f.Height)){f.DrawToBitmap(b,new Rectangle(0,0,b.Width,b.Height)); b.Save(file,System.Drawing.Imaging.ImageFormat.Png);}
 }
 static void Map(Form f,string name){
   var watch=Stopwatch.StartNew();var tabs=(TabControl)Get(f,"tabs");
   do{
     f.Refresh();Application.DoEvents();Thread.Sleep(40);
     var maps=FindAll(tabs.SelectedTab).Where(a=>a.GetType().Name=="DriftMap"&&a.Visible).ToArray();
     if(maps.Length==2&&maps.All(x=>Get(x,"cache")!=null))break;
     Assert(watch.Elapsed.TotalSeconds<35,"no map "+name);
   }while(true);
   Snap(f,name+".png");
 }
 static Control[] FindAll(Control x)=>x.Controls.Cast<Control>().SelectMany(c=>new[]{c}.Concat(FindAll(c))).ToArray();
 [STAThread] static int Main(string[] args){
  try{
   CultureInfo.CurrentCulture=CultureInfo.InvariantCulture;CultureInfo.CurrentUICulture=new CultureInfo(args.Length>2?args[2]:"ru-RU");
   Control.CheckForIllegalCrossThreadCalls=true;Application.EnableVisualStyles();asm=Assembly.LoadFrom(args[0]);
   Assert(!Directory.EnumerateFileSystemEntries(Directory.GetCurrentDirectory()).Any(f=>f.EndsWith(".aswf",StringComparison.OrdinalIgnoreCase)),"Use a fresh output directory without ASWF files.");
   Directory.CreateDirectory("config");
   File.Copy(Path.Combine(Path.GetDirectoryName(args[0]),"config","BecquerelMonitor.xml"),"config/BecquerelMonitor.xml");
   File.Copy(Path.Combine(Path.GetDirectoryName(args[0]),"config","NuclideDefinition.xml"),"config/NuclideDefinition.xml");
   var path=args[1];string dest=Path.GetFullPath("board-corrected.aswf");
   using(var document=(Form)New("DocWaterfall",path)){
    document.ShowInTaskbar=false;document.Opacity=0;document.Show();
    var loading=Stopwatch.StartNew();
    do{
     Application.DoEvents();Thread.Sleep(40);
     Assert(loading.Elapsed.TotalSeconds<120,"document did not load");
    }while(Get(document,"stamp")==null||(bool)Get(document,"reading")||Get(document,"indexing")!=null||Get(document,"verifying")!=null);
    Set(document,"First",63000L);Set(document,"Last",71999L);
    using(var f=(Form)Call(document,"CreateDriftPreview")){
    Assert(f!=null&&Get(f,"ValidateSnapshot")!=null,"document validator");
    f.ShowInTaskbar=false;f.Opacity=0;f.Show();Wait(f);
    var tabs=(TabControl)Get(f,"tabs");var d=Get(f,"d");
    Assert(d!=null,"input");
    ((Button)Get(f,"run")).PerformClick();Wait(f);
    var s=Get(f,"survey");Assert(s!=null,"survey");
    var g=(double[])Get(Get(f,"result"),"G");
    Console.WriteLine("Rows="+g.Length+" changed="+g.Count(x=>x!=1)+" min="+g.Min()+" max="+g.Max());
    File.WriteAllLines("gain.txt",g.Select(x=>x.ToString("R")));
    var save=(Button)Get(f,"saveLayer");Assert(save.Enabled&&(save.Text.Contains("спектрограмму")||save.Text.Contains("spectrogram")),"save");
    Assert(tabs.TabCount==2&&tabs.SelectedIndex==0,"tabs");
    var full=(CheckBox)Get(f,"full");var view=Get(f,"view");var plot=Get(f,"plot");
    var axis=(double[])Get(d,"E");
    double left=axis[0]-.5*(axis[1]-axis[0]),right=axis.Last()+.5*(axis.Last()-axis[axis.Length-2]);
    Action<bool> check=wide=>{
     double edge=(double)Call(view,"Energy",1d);
     Assert(edge==(wide?right:2800)&&(double)Call(view,"Energy",0d)==(wide?left:0)
       &&edge==(double)Get(plot,"hi")&&(double)Get(plot,"lo")== (wide?left:0),"range");
    };
    check(false);Map(f,"comparison");
    full.Checked=true;check(true);Map(f,"full");
    tabs.SelectedIndex=1;full.Checked=false;check(false);Snap(f,"spectrum.png");
    tabs.SelectedIndex=0;f.Size=new Size(960,600);Map(f,"compact");
    Assert(!FindAll(f).Any(c=>c.Name.StartsWith("event")||c.Text=="Наибольшие сдвиги"||c.Text=="Largest shifts"),"events");
    if(args.Length>2){Console.WriteLine("EN PASS");return 0;}
    var stopped=Path.GetFullPath("stopped.aswf");
    Call(f,"Work",4,stopped);
    var abort=(Button)Get(f,"abort");Assert(abort.Visible&&abort.Enabled,"export stop button");
    abort.PerformClick();Assert(!((CancellationTokenSource)Get(f,"cancel")).IsCancellationRequested,"confirm stop");
    abort.PerformClick();Wait(f);Assert(!File.Exists(stopped),"cancelled final file");
    Console.WriteLine("Stop and retry");
    Call(f,"Work",4,dest);
    Assert((bool)Get(f,"exporting"),"export busy");f.Close();
    Assert(!f.IsDisposed&&!((CancellationTokenSource)Get(f,"cancel")).IsCancellationRequested,"close during save");
    Console.WriteLine("Close protected");Wait(f);
    Assert(File.Exists(dest),"export");
    using(var reader=(IDisposable)New("AswfV7Reader",dest)){
     object count=reader.GetType().GetProperty("Count",F).GetValue(reader,null);
     Assert((long)count==84599,"reopen");Console.WriteLine("Reopened "+count);
    }
    Call(f,"Work",4,dest);Wait(f);
    Assert(((Label)Get(f,"message")).Text.Contains("новое имя"),"overwrite");
    full.Checked=true;check(true);
    var other=Path.GetFullPath("full-corrected.aswf");
    Assert(!File.Exists(other),"second path already exists");
    Call(f,"Work",4,other);Wait(f);
    Assert(File.Exists(other),"full range export");
    using(var a=File.OpenRead(dest))
    using(var b=File.OpenRead(other)){
     Assert(a.Length==b.Length,"output length");
     var x=new byte[65536];var y=new byte[x.Length];int count;
     while((count=a.Read(x,0,x.Length))>0){
      Assert(b.Read(y,0,count)==count,"read full");
      for(int j=0;j<count;j++)Assert(x[j]==y[j],"range affected export");
     }
    }
    var select=(CheckBox)Get(f,"selection");
    Assert(select.Visible,"selection");select.Checked=true;
    Assert(!((Button)Get(f,"saveLayer")).Enabled,"stale export");
    ((Button)Get(f,"run")).PerformClick();Wait(f);
    var part=(double[])Get(Get(f,"result"),"G");
    Assert(part.Length==84599&&part.Take(63000).All(x=>x==1)&&part.Skip(72000).All(x=>x==1)&&
        part.Skip(63000).Take(9000).Any(x=>x!=1),"selection limits");
    File.WriteAllLines("selected.txt",part.Select(x=>x.ToString("R")));
    string selected=Path.GetFullPath("selected.aswf");
    Call(f,"Work",4,selected);Wait(f);Assert(File.Exists(selected),"selection export");
    using(var opened=(IDisposable)New("AswfV7Reader",selected))
     Assert((long)opened.GetType().GetProperty("Count",F).GetValue(opened,null)==84599,"selected reopen");
    Console.WriteLine("PASS");
    }
   }
   return 0;
  }catch(Exception e){Console.WriteLine(e);return 1;}
 }
}
