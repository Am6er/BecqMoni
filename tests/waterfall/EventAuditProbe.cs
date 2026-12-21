using System;
using System.Collections;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using System.Threading;
using System.Net;

// Compile together with AnalysisProbe.cs and /define:EVENT_AUDIT.
// Deliberate mutations live only in this test document and its library snapshot.
static partial class AnalysisProbe
{
    static void AuditEvent(Form doc,string dir,Action ready,Action<string> shot,string target)
    {
        T F<T>(string name) => Field<T>(doc,name);
        void Set(object obj,string key,object value) => obj.GetType().GetField(key,All).SetValue(obj,value);
        void Call(string name,params object[] args) => Doc.GetMethod(name,All).Invoke(doc,args);
        string Summary() => F<Label>("findingSummary").Text;
        string Result() => F<Label>("reviewValue").Text;
        void Save(string key,params string[] tokens)
        {
            object snap=Doc.GetMethod("ReportSnapshot",All).Invoke(doc,null);
            foreach(string format in new[]{".csv",".html"})
            {
                var path=Path.Combine(dir,key+format);
                Doc.GetMethod("WriteReport",All).Invoke(null,new object[]{snap,path,CancellationToken.None});
                string body=WebUtility.HtmlDecode(File.ReadAllText(path));
                foreach(var value in tokens) Check(body.Contains(value),key+format+" missing "+value);
                Check(!body.Contains("↑ Bi-214 1764 · ↑ Bi-214 1764") && !body.Contains("цепочки C."),
                    "duplicate or false family in "+key+format);
            }
        }
        void Reference(int index) { Call("ChangeReference",index);ready(); }
        Console.WriteLine(Result()+" "+Summary());
        if(target=="manual155")
        {
            var allowed=new bool[3];
            for(int i=0;i<3;i++)
            {
                Reference(i);
                var pair=F<object>("comparison");
                allowed[i]=(bool)pair.GetType().GetProperty("CanInterpret",All).GetValue(pair);
            }
            int tables=0;
            using(var timer=new System.Windows.Forms.Timer { Interval=80 })
            {
                timer.Tick+=(s,e)=>{
                    var win=Application.OpenForms.Cast<Form>().FirstOrDefault(f=>f.Modal);
                    if(win==null) return;
                    timer.Stop();
                    try
                    {
                        foreach(TabPage page in win.Controls.OfType<TabControl>().Single().TabPages)
                        {
                            var grid=page.Controls.OfType<DataGridView>().Single();
                            var status=Convert.ToString(grid.Rows[0].Cells[12].Value);
                            if(tables<3)
                                Check((status!="DiagnosticOnly")==allowed[new[]{0,2,1}[tables]],"manual drift mismatch "+page.Text);
                            tables++;
                        }
                    }
                    finally { win.Close(); }
                };
                timer.Start(); Call("CompareNeighbors"); ready();
            }
            Check(tables==4,"missing manual comparison");
        }
        else if(target=="9389")
        {
            foreach(int index in new[]{0,2,1})
            {
                Reference(index);
                string delta=new[]{"+213.64%","+130%","+81.58%"}[index];
                Check(Result().Contains("480–511") && Result().Contains("69") &&
                    Result().Contains("+213.64%") && Result().Contains(delta) &&
                    Result().Contains("8.19E-07"),"search or reference changed");
                Console.WriteLine(Result());
                Save("side"+index,delta,"DiagnosticOnly","Insufficient","480–511");
                shot("side"+index);
            }
        }
        else if(target=="11087")
        {
            Check(Summary().Contains("-0.007 ± 0.206") && Summary().Contains("9039–13370"),"trend");
            Save("trend","2166","-0.007","0.20632");
        }
        else if(target=="621")
        {
            Check(Result().Contains("128–159") && Result().Contains("-12.63%") &&
                Result().Contains("5.093%") && Result().Contains("5.7944%"),"share");
            Save("share","128–159","ShapeChanged","DiagnosticOnly");
        }
        else if(target=="23")
        {
            string baseline=Summary();
            Check(baseline.Contains("Ra-226") && baseline.Contains("↑ Bi-214 1764") &&
                baseline.Contains("0.01311 ± 0.01209") && baseline.Contains("0.02486 ± 0.00806") &&
                baseline.Contains("0.02597 ± 0.0088") && baseline.Contains("609, 662") &&
                baseline.Contains("0.19691 ± 0.0354") && baseline.Contains("Ra-226 зависит от фона"),"counterargument");
            foreach(string isotope in new[]{"Bi-214","Pb-214","Co-60","Pb-214"})
            {
                using(var timer=new System.Windows.Forms.Timer { Interval=60 })
                {
                    timer.Tick+=(s,e)=>{
                        var win=Application.OpenForms.Cast<Form>().FirstOrDefault(f=>f.Modal);
                        if(win==null) return;
                        timer.Stop();
                        var list=win.Controls.OfType<ListBox>().Single();
                        list.SelectedIndex=list.FindString(isotope+" ");
                        win.Controls.OfType<Button>().Single().PerformClick();
                    };
                    timer.Start();
                    Call("SelectCompanions");
                }
                ready();
                Check(Field<string>(F<object>("choice"),"Candidate")==isotope && Summary()==baseline,
                    "library changed conclusion "+isotope);
                if(isotope=="Bi-214") { shot("bi");Save("bi","Variant","↑ Bi-214 1764"); }
            }

            // F6 and F7. A manual sample has no automatic flag. Inject drift
            // inside and outside it, then repeat with the automatic flag.
            object hit=F<object>("activeHit");
            object sample=typeof(object).GetMethod("MemberwiseClone",All).Invoke(hit,null);
            Set(doc,"activeHit",sample);
            var hits=Field<IList>(F<object>("found"),"Hits");
            var drift=Activator.CreateInstance(hit.GetType(),true);
            Set(drift,"Drift",true);
            var view=F<object>("choice");
            Set(view,"Energy",1234.5d); Set(view,"Companions",Array.Empty<double>());
            Set(view,"Candidate",null);
            foreach(string mode in new[]{"clean","inside","outside","auto"})
            {
                if(mode=="inside" || mode=="outside")
                {
                    long row=mode=="inside"?35L:120L;
                    Set(drift,"First",row);Set(drift,"Last",row+1);Set(drift,"EpisodeLast",row+2);
                    hits.Add(drift);
                }
                Set(sample,"Drift",mode=="auto");
                Reference(1);
                var pair=F<object>("comparison");
                bool blocked=mode=="inside" || mode=="auto";
                Check((bool)pair.GetType().GetProperty("CanInterpret",All).GetValue(pair)!=blocked,mode);
                Check(Field<IList>(pair,"Lines").Cast<object>().Any(l=>Field<double>(l,"Energy")==1234.5),"custom energy");
                int count=0;
                using(var timer=new System.Windows.Forms.Timer { Interval=80 })
                {
                    timer.Tick+=(s,e)=>{
                        var win=Application.OpenForms.Cast<Form>().FirstOrDefault(f=>f.Modal);
                        if(win==null) return;
                        timer.Stop();
                        try
                        {
                            foreach(TabPage page in win.Controls.OfType<TabControl>().Single().TabPages)
                            {
                                var grid=page.Controls.OfType<DataGridView>().Single();
                                var row=grid.Rows.Cast<DataGridViewRow>().Single(r=>Convert.ToString(r.Cells[1].Value)=="1234.5");
                                bool diagnostic=Convert.ToString(row.Cells[12].Value)=="DiagnosticOnly";
                                Check(diagnostic==(blocked && count<3),"wrong drift gate "+mode+" "+page.Text);
                                count++;
                            }
                        }
                        finally { win.Close(); }
                    };
                    timer.Start(); Call("CompareNeighbors"); ready();
                }
                Check(count==4,"missing sides"); hits.Remove(drift);
            }
            Set(sample,"Drift",false);Set(view,"Energy",0d);
            Set(view,"Align",false);
            Set(view,"Companions",new[]{351.71,352.28});
            var type=Doc.GetNestedType("LibraryEntry",All);
            var entries=Array.CreateInstance(type,2);
            for(int i=0;i<2;i++)
            {
                var line=Activator.CreateInstance(type,true);
                Set(line,"Name",i==0?"X":"Y");Set(line,"Chain","C");
                Set(line,"Energy",i==0?351.71:352.28);entries.SetValue(line,i);
            }
            Set(doc,"eventLibrary",entries); Reference(1);
            Check(!Summary().Contains("цепочки C.") && Summary().Contains("Y, X"),"unresolved family");
            Save("xy","Ambiguous","351.71","352.28");shot("xy");
            Set(doc,"eventLibrary",Array.CreateInstance(type,0));
            Set(view,"Companions",Array.Empty<double>()); Reference(1);
            var measurement=Result();Call("SelectCompanions");
            Check(Result()==measurement && measurement.Contains("+2.68%"),"empty library erased measurement");
            Save("empty","+2.68%");shot("empty");
        }
        else throw new ArgumentException("unsupported audit row");
        Console.WriteLine("PASS event audit "+target);
    }
}
