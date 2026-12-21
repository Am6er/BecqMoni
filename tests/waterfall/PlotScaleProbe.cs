using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using BecquerelMonitor;

// Compile with AnalysisProbe.cs and /define:PLOT_SCALE. Use a private config.
static partial class AnalysisProbe
{
    static void CheckPlotScales(Form doc, string dir, Action ready, Action<Func<bool>> wait, bool forecast)
    {
        T F<T>(string name) => Field<T>(doc, name);
        object Call(string name, params object[] args) => Doc.GetMethod(name, All).Invoke(doc, args);
        var canvas = F<Control>("canvas");
        var scale = F<ToolStripDropDownButton>("scale");
        var modes = new[] { "LOG", "POW", "LIN", "LOG" };
        var tabs = F<TabControl>("Tools");
        var preview = F<ComboBox>("preview");
        var units = F<ToolStripButton>("cps");
        var plotMode = F<ComboBox>("plotMode");
        object Frame() => F<object>("frame");
        object View() => Field<object>(Frame(),"View");
        void Select(string mode)
        {
            scale.DropDownItems.Cast<ToolStripItem>().Single(i=>i.Text==mode).PerformClick();
            ready();
            Check(scale.Text==mode && Field<string>(View(),"Scale")==mode,"stale toolbar/frame "+mode);
        }
        byte[] Pixels(Bitmap bitmap, Rectangle bounds)
        {
            using(var part=bitmap.Clone(bounds,PixelFormat.Format32bppArgb))
            using(var stream=new MemoryStream())
            {
                part.Save(stream,ImageFormat.Png);
                return stream.ToArray();
            }
        }
        void Compare(string name, List<byte[]> images)
        {
            Check(images.Count==4 && images.First().SequenceEqual(images.Last()),name+" did not restore LOG");
            for(int i=0;i<3;i++)
                for(int j=0;j<i;j++)
                    Check(!images[i].SequenceEqual(images[j]),name+" identical "+modes[i]+" / "+modes[j]);
            Console.WriteLine("PASS "+name+" LOG POW LIN LOG");
        }
        void Cycle(string name, bool checkMap=false, bool zero=false, bool net=false)
        {
            var images=new List<byte[]>();
            var maps=new List<byte[]>();
            foreach(string mode in modes)
            {
                Select(mode);
                var map=(Rectangle)Call("MapBounds");
                var plot=(Rectangle)Call("SpectrumBounds",map);
                plot.Inflate(-1,-1);
                using(var bitmap=new Bitmap(canvas.Width,canvas.Height))
                {
                    canvas.DrawToBitmap(bitmap,canvas.ClientRectangle);
                    images.Add(Pixels(bitmap,plot));
                    if(checkMap)
                    {
                        var raster=Field<Bitmap>(Frame(),"Bitmap");
                        if(images.Count==1) Console.WriteLine(name+" map "+raster.Width+" x "+raster.Height+" finite nonzero="+Field<float[]>(Frame(),"Display").Count(v=>!float.IsNaN(v)&&v!=0));
                        maps.Add(Pixels(raster,new Rectangle(Point.Empty,raster.Size)));
                    }
                    if(net || zero)
                    {
                        bool above=false, below=false;
                        int color=(net ? Color.Gold : Color.PaleGreen).ToArgb();
                        for(int x=plot.Left;x<plot.Right;x++)
                        for(int y=plot.Top;y<plot.Bottom;y++)
                            if(bitmap.GetPixel(x,y).ToArgb()==color)
                            {
                                int offset=y-plot.Top-plot.Height/2;
                                above|=offset < -2; below|=offset > 2;
                            }
                        if(!zero) Console.WriteLine(mode+" net above="+above+" below="+below);
                        Check(zero ? !above && !below : above && below,name+" zero/sign "+mode);
                    }
                    if(images.Count<4 && !name.StartsWith("layer"))
                        bitmap.Save(Path.Combine(dir,name+"-"+mode+".png"),ImageFormat.Png);
                }
            }
            if(zero) Check(images.All(p=>p.SequenceEqual(images[0])),"nonzero residual");
            else Compare(name,images);
            if(zero) Console.WriteLine("PASS "+name+" zero baseline");
            if(!checkMap) return;
            if(name=="layer6" && !Field<float[]>(Frame(),"Display").Any(v=>!float.IsNaN(v) && v>0))
            {
                Check(maps.All(p=>p.SequenceEqual(maps[0])),"spurious positive deviation");
                Console.WriteLine("No positive deviations in this projection, checking synthetic series separately");
            }
            else Compare(name+" map",maps);
        }

        F<ToolStripButton>("spectrum").Checked=true;
        Call("SelectRows",0L,21L,true); ready();
        Cycle("ordinary",true);
        Call("PinBackground");
        preview.SelectedIndex=1;
        units.Checked=true;
        Cycle("zero-rate",zero:true);
        // 5/3 is not exactly representable. Independent CPS conversions once
        // produced a residual that filled half the graph on autoscaling.
        object saved=F<object>("Selection");
        object small=Activator.CreateInstance(saved.GetType(),true);
        var cells=new long[Field<long[]>(saved,"Counts").Length];
        cells[cells.Length/2]=5;
        small.GetType().GetField("Counts",All).SetValue(small,cells);
        small.GetType().GetField("Seconds",All).SetValue(small,3d);
        small.GetType().GetField("Total",All).SetValue(small,5L);
        try
        {
            Doc.GetField("Selection",All).SetValue(doc,small);
            Doc.GetField("Background",All).SetValue(doc,small);
            Cycle("zero-five-in-three",zero:true);
            var longer=Activator.CreateInstance(saved.GetType(),true);
            var background=new long[cells.Length];
            cells[cells.Length/2]=1;
            background[cells.Length/2]=49;
            small.GetType().GetField("Seconds",All).SetValue(small,1d);
            small.GetType().GetField("Total",All).SetValue(small,1L);
            longer.GetType().GetField("Counts",All).SetValue(longer,background);
            longer.GetType().GetField("Seconds",All).SetValue(longer,49d);
            longer.GetType().GetField("Total",All).SetValue(longer,49L);
            Doc.GetField("Background",All).SetValue(doc,longer);
            Cycle("equal-rates-cps",zero:true);
            units.Checked=false;
            Cycle("equal-rates-counts",zero:true);
        }
        finally
        {
            Doc.GetField("Selection",All).SetValue(doc,saved);
            Doc.GetField("Background",All).SetValue(doc,saved);
        }
        units.Checked=false;
        Cycle("zero-counts",zero:true);
        units.Checked=true;
        Call("SelectRows",22L,54L,true); ready();
        Cycle("ordinary-net");
        preview.SelectedIndex=0;
        Cycle("ordinary-overlay");
        preview.SelectedIndex=2;
        Cycle("ordinary-hidden");
        Call("ClearBackground");
        tabs.SelectedIndex=4;
        if(forecast)
        {
            var defaults=GlobalConfigManager.GetInstance().GlobalConfig.Spectrogram.Search;
            defaults.Extended=true; defaults.ByCriteria=false; defaults.GatedThreshold=5m;
            F<ComboBox>("studyModel").SelectedIndex=4;
        }
        F<Button>("findButton").PerformClick();
        wait(()=>F<object>("finding")==null); ready();
        Check(F<object>("comparison")!=null,"missing automatic preview");
        Cycle("journal",true);
        F<Button>("detail").PerformClick(); ready();
        var sample=Field<long[]>(F<object>("analysisSample"),"Counts");
        var original=sample.ToArray();
        var reference=Field<double[]>(F<object>("comparison"),"Reference");
        var originalReference=reference.ToArray();
        doc.ClientSize=new Size(1300,1100); ready();
        for(int i=0;i<3;i++)
        {
            plotMode.SelectedIndex=i;
            Cycle(new[]{"sample","overlay","net"}[i],net:i==2);
        }
        if(forecast)
        {
            Call("FitRows"); ready();
            F<ComboBox>("mapDisplay").SelectedIndex=6; ready();
            Cycle("positive-history",true);
            F<ComboBox>("mapDisplay").SelectedIndex=0; ready();
        }
        else
        {
            // The positive-deviation map requires 300 preceding cells.
            F<ToolStripButton>("allTime").Checked=true;
            Call("FitTime"); ready();
            var layers=F<ComboBox>("mapDisplay");
            for(int i=0;i<layers.Items.Count;i++)
            {
                layers.SelectedIndex=i; ready();
                Check(Field<int>(View(),"Layer")==i,"layer fallback "+i);
                Cycle("layer"+i,true);
            }
            layers.SelectedIndex=0;
            var sd=F<CheckBox>("variability");
            sd.Checked=true; ready();
            Check(Field<double[]>(Frame(),"Profile")!=null,"missing profile");
            Cycle("SDIQ");
            sd.Checked=false; ready();
        }

        Exception failure=null;
        bool captured=false;
        using(var timer=new System.Windows.Forms.Timer { Interval=100 })
        {
            timer.Tick+=(sender,e)=>{
                var window=Application.OpenForms.Cast<Form>().FirstOrDefault(w=>w.Modal);
                if(window==null) return;
                timer.Stop();
                try
                {
                    CheckAnalysisIcon(window);
                    var combo=window.Controls.OfType<TableLayoutPanel>().Single().Controls.OfType<ComboBox>().Single();
                    var panel=window.Controls.Cast<Control>().Single(c=>c.Dock==DockStyle.Fill);
                    Check(combo.Text==scale.Text && combo.Visible,"peak selector");
                    var upper=new List<byte[]>(); var lower=new List<byte[]>();
                    foreach(string mode in modes)
                    {
                        combo.SelectedItem=mode; ready();
                        Check(scale.Text==mode && Field<string>(View(),"Scale")==mode,"peak synchronization");
                        using(var image=new Bitmap(panel.Width,panel.Height))
                        {
                            panel.DrawToBitmap(image,panel.ClientRectangle);
                            int h=panel.Height/2;
                            upper.Add(Pixels(image,new Rectangle(70,30,panel.Width-82,h-45)));
                            lower.Add(Pixels(image,new Rectangle(70,h+30,panel.Width-82,h-45)));
                        }
                        using(var image=new Bitmap(window.Width,window.Height))
                        {
                            window.DrawToBitmap(image,new Rectangle(Point.Empty,window.Size));
                            image.Save(Path.Combine(dir,"peaks-"+mode+".png"),ImageFormat.Png);
                        }
                    }
                    Compare("K-40",upper); Compare("Tl-208",lower);
                    captured=true;
                }
                catch(Exception ex) { failure=ex; }
                finally { window.Close(); }
            };
            timer.Start(); Call("ShowPeaks");
        }
        if(failure!=null) throw failure;
        Check(captured,"missing peak comparison");
        Check(sample.SequenceEqual(original) && reference.SequenceEqual(originalReference),"numeric data changed");
        Call("ReturnToSelection"); ready();
        Cycle("restored");
        double Fraction(double value,double max,string mode) => (double)Call("PlotFraction",value,max,mode);
        foreach(string mode in modes)
        {
            double expected=mode=="LIN" ? 0.25 : mode=="POW" ? 0.5 : Math.Log10(1+999*0.25)/3;
            Check(Fraction(0,0,mode)==0 && Fraction(0,2,mode)==0 &&
                Fraction(2,2,mode)==1 && Fraction(-2,2,mode)==-1 &&
                Math.Abs(Fraction(1,4,mode)-expected)<1e-12 &&
                Math.Abs(Fraction(-1,4,mode)+expected)<1e-12,"fraction "+mode);
        }
        // A series without interruptions supplies a complete 300-cell baseline.
        var data=Activator.CreateInstance(Field<object>(Frame(),"Data").GetType(),All,null,new object[]{3,301,false},null);
        for(int i=0;i<301;i++)
        {
            Field<double[]>(data,"Exposure")[i]=1;
            for(int j=0;j<3;j++) Field<float[]>(data,"Values")[3*i+j]=i<300 ? 9+2*(i%2) : 14+j;
        }
        foreach(int layer in new[]{6,1})
        {
            var images=new List<byte[]>();
            foreach(string mode in modes)
            {
                var view=Activator.CreateInstance(View().GetType(),true);
                void Set(string key,object value) => view.GetType().GetField(key,All).SetValue(view,value);
                Set("Width",3); Set("Right",3); Set("Height",301); Set("Gain",1d); Set("Gamma",1d);
                Set("Clip",4d); Set("Scale",mode); Set("Layer",layer);
                Set("ReferenceRates",new[]{15d,15d,15d});
                object result=Call("Raster",view,data,System.Threading.CancellationToken.None);
                using(var bitmap=Field<Bitmap>(result,"Bitmap"))
                {
                    if(layer==1)
                    {
                        Check(bitmap.GetPixel(1,300).ToArgb()==Color.FromArgb(35,48,65).ToArgb(),"neutral zero");
                        Check(bitmap.GetPixel(0,300).B>bitmap.GetPixel(0,300).R &&
                            bitmap.GetPixel(2,300).R>bitmap.GetPixel(2,300).B,"signed colors");
                    }
                    images.Add(Pixels(bitmap,new Rectangle(0,300,3,1)));
                }
            }
            Compare(layer==6 ? "positive deviation control" : "signed color control",images);
        }
        Console.WriteLine("PASS signed fractions, zero, round trip and data preservation");
    }
}
