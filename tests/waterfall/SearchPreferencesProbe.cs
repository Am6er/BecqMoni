using System;
using System.IO;
using System.Reflection;
using System.Linq;
using System.Globalization;
using System.Windows.Forms;
using System.Drawing;
using System.Xml.Serialization;
using BecquerelMonitor;

// Run on a private copy of the build. Redirect the manager before the first save.
static class SearchPreferencesProbe
{
    const BindingFlags All=BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Instance|BindingFlags.Static;
    static readonly Type Doc=typeof(MainForm).Assembly.GetType("BecquerelMonitor.DocWaterfall",true);
    static T Field<T>(object instance,string name) => (T)instance.GetType().GetField(name,All).GetValue(instance);
    static T Get<T>(Control parent,string name) where T:Control => (T)parent.Controls.Find(name,true).Single();
    static void Check(bool success,string message) { if(!success) throw new Exception(message); }
    static Form Document() => (Form)Activator.CreateInstance(Doc,All,null,new object[]{null},null);
    static object Options(Form doc,bool live=false) => Doc.GetMethod("StudySettings",All).Invoke(doc,new object[]{live});
    static void Edit(Form doc,Action<Form> act,bool live=false)
    {
        Exception error=null;
        using(var timer=new Timer { Interval=80 })
        {
            timer.Tick+=(s,e)=>{
                var f=Application.OpenForms.Cast<Form>().Single(x=>x.Modal);
                timer.Stop();
                try { act(f); } catch(Exception ex) { error=ex; f.Close(); }
            };
            timer.Start();
            if(live) Doc.GetMethod("EditStudySettings",All).Invoke(doc,new object[]{true});
            else Doc.GetMethod("ConfigureStudy",All).Invoke(doc,null);
            Check(!timer.Enabled,"no dialog");
            if(error!=null) throw error;
        }
    }

    [STAThread]
    static void Main(string[] args)
    {
        Application.EnableVisualStyles();
        CultureInfo.CurrentUICulture=CultureInfo.CurrentCulture=CultureInfo.GetCultureInfo(args[1]);
        var dir=Path.GetFullPath(args[0]);
        Directory.CreateDirectory(dir);
        string file=Path.Combine(dir,"private-config.xml");
        if(File.Exists(file)) throw new IOException("Need an empty test directory");
        var manager=GlobalConfigManager.GetInstance();
        typeof(GlobalConfigManager).GetField("becqMoniMainConfig",All).SetValue(manager,file);
        AppUi.Probe=(kind,message,title)=>{ throw new Exception(message); };
        var xml=new XmlSerializer(typeof(GlobalConfigInfo));
        GlobalConfigInfo Read()
        {
            using(var stream=File.OpenRead(file)) return (GlobalConfigInfo)xml.Deserialize(stream);
        }
        var settings=manager.GlobalConfig.Spectrogram=new SpectrogramSettings { IntervalSeconds=9 };
        var old=new XmlSerializer(typeof(SpectrogramSettings));
        using(var text=new StringReader("<SpectrogramSettings><IntervalSeconds>42</IntervalSeconds></SpectrogramSettings>"))
        {
            var legacy=(SpectrogramSettings)old.Deserialize(text);
            Check(legacy.IntervalSeconds==42 && legacy.Search.ByCriteria && legacy.Search.GatedThreshold==5.5m,"legacy defaults");
        }
        using(var text=new StringReader("<SpectrogramSettings><Search><Model>99</Model><DetectionPercent>-1</DetectionPercent><Warmup>0</Warmup><FastHours>99999</FastHours></Search></SpectrogramSettings>"))
        {
            var p=((SpectrogramSettings)old.Deserialize(text)).Search;
            Check(p.Model==0 && p.DetectionPercent==90 && p.Warmup==60 && p.FastHours==1,"invalid settings");
        }
        void Shot(Form f,string name)
        {
            using(var b=new Bitmap(f.Width,f.Height))
            {
                f.DrawToBitmap(b,new Rectangle(0,0,b.Width,b.Height));
                b.Save(Path.Combine(dir,name+".png"));
            }
        }
        using(var a=Document())
        using(var b=Document())
        {
            var oldRun=Options(a);
            Check(Field<double>(oldRun,"Threshold")==5 && Field<double>(Options(b,true),"Threshold")==5.5 &&
                settings.Search.Model==0 && !File.Exists(file),"live fallback or initial write");
            Edit(a,f=>{
                var confidence=Get<NumericUpDown>(f,"confidence");
                Check(confidence.Value==95m && confidence.Enabled, "confidence default");
                confidence.Value=99.5m;
                Shot(f,"criteria");
                var detect=Get<NumericUpDown>(f,"detection");
                detect.Focus();
                detect.Text="93.9";
                var limit=Get<NumericUpDown>(f,"rate");
                limit.Focus();
                Check(detect.Value==94 && !Get<Button>(f,"apply").Enabled,"rounded percentage");
                detect.Value=90;
                limit.Text="0.0048";
                detect.Focus();
                Check(limit.Value==0.005m && Get<NumericUpDown>(f,"archive").Value==5 &&
                    Get<NumericUpDown>(f,"gated").Value==6,"rounded rate");
                detect.Value=99;
                Check(!Get<Button>(f,"apply").Enabled,"infeasible target");
                detect.Value=85;
                Get<NumericUpDown>(f,"rate").Value=0.1m;
                Check(Get<NumericUpDown>(f,"archive").Value==4.5m && Get<NumericUpDown>(f,"gated").Value==5m,"target lookup");
                Get<ComboBox>(f,"model").SelectedIndex=4;
                f.Controls.OfType<TabControl>().Single().SelectedIndex=1;
                Get<NumericUpDown>(f,"fast").Value=1.2m;
                Get<NumericUpDown>(f,"block").Value=180;
                Get<CheckBox>(f,"extended").Checked=true;
                Get<CheckBox>(f,"seed").Checked=true;
                Shot(f,"parameters");
                Get<Button>(f,"apply").PerformClick();
            });
            var saved=Read().Spectrogram;
            Check(saved.Search.ConfidencePercent==99.5m && Field<decimal>(Options(b),"ConfidencePercent")==99.5m &&
                Field<decimal>(oldRun,"ConfidencePercent")==95m, "confidence snapshot");
            Check(saved.IntervalSeconds==9 && saved.Search.Model==4 && saved.Search.DetectionPercent==85 &&
                saved.Search.FalseEpisodesPerHour==0.1m && saved.Search.Extended && saved.Search.FastHours==1.2m &&
                saved.Search.BlockSeconds==180 && saved.Search.GatedThreshold==5 && saved.Search.ArchiveThreshold==4.5m,
                "immediate disk save");
            Check(Field<ComboBox>(b,"studyModel").SelectedIndex==4 && Field<double>(Options(b),"Threshold")==5 &&
                Field<bool>(a,"useSeed") && !Field<bool>(b,"useSeed") && Field<int>(oldRun,"DetectionPercent")==90,
                "two documents or frozen result");
            var bytes=File.ReadAllBytes(file);
            Edit(a,f=>{ Get<Button>(f,"defaults").PerformClick(); f.Close(); });
            Check(bytes.SequenceEqual(File.ReadAllBytes(file)) && settings.Search.DetectionPercent==85,"cancel");
            Edit(a,f=>{
                Get<CheckBox>(f,"automatic").Checked=false;
                Get<NumericUpDown>(f,"gated").Value=6.2m;
                Get<Button>(f,"apply").PerformClick();
            });
            Check(!Read().Spectrogram.Search.ByCriteria && Field<double>(Options(b),"Threshold")==6.2,"manual");
            var model=Field<ComboBox>(b,"studyModel");
            model.SelectedIndex=2;
            typeof(ComboBox).GetMethod("OnSelectionChangeCommitted",All).Invoke(model,new object[]{EventArgs.Empty});
            Check(Read().Spectrogram.Search.Model==2 && Field<int>(Options(a),"Model")==2,"quick selector");
            manager.GlobalConfig=Read();
            using(var reopened=Document())
            {
                Check(Field<int>(Options(reopened),"Model")==2 && manager.GlobalConfig.Spectrogram.Search.GatedThreshold==6.2m,
                    "reopen");
                Edit(reopened,f=>{ Get<Button>(f,"defaults").PerformClick(); Get<Button>(f,"apply").PerformClick(); },true);
                Check(Field<int>(Options(a),"Model")==0,"live reset affected archive");
                var reset=Read().Spectrogram;
                Check(reset.Search.ConfidencePercent==95m && reset.Search.DetectionPercent==90 && reset.Search.FalseEpisodesPerHour==0.04m &&
                    reset.Search.ByCriteria && reset.Search.Model==0 && reset.Search.GatedThreshold==5.5m &&
                    reset.IntervalSeconds==9 && !reset.Search.Extended,"reset");
            }
        }
        Check(Doc.GetField("SearchPreferencesChanged",All).GetValue(null)==null,"document subscription retained");
        Console.WriteLine("PASS "+args[1]+" criteria, disk, XML, scope, two documents, live fallback, cancel, reset, disposal");
    }
}
