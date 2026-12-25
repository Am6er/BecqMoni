// .NET Framework 4.8, VS Developer PowerShell, in a disposable portable build directory.
// csc /codepage:65001 /nologo /target:exe /platform:x64 /r:System.Windows.Forms.dll /r:System.Drawing.dll /out:ShiftReviewProbe.exe <source>\tests\ShiftReviewProbe.cs
// Copy-Item BecquerelMonitor.exe.config ShiftReviewProbe.exe.config
// .\ShiftReviewProbe.exe <continuous-360-row-archive.aswf> [en-US|ru-RU]
// Use a copy of any readable, continuous 360-row recording. No specific spectra
// are required. The two UI cases install deterministic search masks in memory.
using System;
using System.Collections;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Remoting.Messaging;
using System.Runtime.Remoting.Proxies;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

static class ShiftReviewProbe
{
    const BindingFlags Flags=BindingFlags.Instance|BindingFlags.Static|BindingFlags.Public|BindingFlags.NonPublic;
    static Assembly app;
    static Type T(string name) => app.GetType("BecquerelMonitor."+name,true);
    static object New(string name,params object[] args) => Activator.CreateInstance(T(name),Flags,null,args,null);
    static object Get(object o,string name)
    {
        var f=o.GetType().GetField(name,Flags);
        return f!=null ? f.GetValue(o) : o.GetType().GetProperty(name,Flags).GetValue(o);
    }
    static void Set(object o,string name,object v) => o.GetType().GetField(name,Flags).SetValue(o,v);
    static object Call(object o,string name,params object[] args)
    {
        Type type=o as Type ?? o.GetType();
        return type.GetMethod(name,Flags).Invoke(o is Type ? null : o,args);
    }
    static IList List(object o,string name) => (IList)Get(o,name);
    static string Text(string key) => (string)Call(T("WaterfallText"),"Get",key);
    static void Check(bool ok,string name)
    {
        if(!ok) throw new InvalidOperationException(name);
        Console.WriteLine("PASS "+name);
    }

    static object Result()
    {
        var r=New("WaterfallSearch+Result");
        Set(r,"Settings",New("WaterfallSearch+Settings"));
        Set(r,"Channels",512);
        var part=New("WaterfallSearch+Segment");
        Set(part,"Last",359L);
        List(r,"Parts").Add(part);
        return r;
    }
    static object Hit(long first,long last,double shift=0)
    {
        var h=New("WaterfallSearch+Hit");
        Set(h,"First",first); Set(h,"Last",last);
        Set(h,"Observed",2.0*(last-first+1)); Set(h,"Expected",2.0*(last-first+1));
        Set(h,"Exposure",30.0*(last-first+1));
        if(shift!=0)
        {
            Set(h,"ShiftOnly",true); Set(h,"SpectrumShift",true);
            Set(h,"BeforeFirst",0L); Set(h,"BeforeLast",4L);
            Set(h,"ReferenceSeconds",150d); Set(h,"ReferenceCounts",10d);
            Set(h,"ShiftPercent",shift); Set(h,"ShiftLines",2);
        }
        return h;
    }

    // Exercise the production reader interface without writing a damaged archive.
    sealed class TestReader : RealProxy
    {
        readonly bool fail;
        internal bool Expand, Sampled;
        internal TestReader(bool fail) : base(T("IWaterfallReader")) { this.fail=fail; }
        public override IMessage Invoke(IMessage request)
        {
            var call=(IMethodCallMessage)request;
            object value;
            if(call.MethodName=="get_ChannelCount") value=512;
            else if(Expand && call.MethodName=="ReadRow")
            {
                long index=(long)call.Args[0];
                var row=New("AswfRow");
                Set(row,"Temperature",10d+index);
                Sampled|=index==1;
                return new ReturnMessage(true,new object[]{index,call.Args[1],row},3,call.LogicalCallContext,call);
            }
            else if(call.MethodName=="Sum")
            {
                long first=(long)call.Args[0],last=(long)call.Args[1];
                if(fail && first<=3 && last>=3)
                    return new ReturnMessage(new InvalidDataException("Controlled read failure"),call);
                var slice=New("AswfSlice");
                Set(slice,"Rows",last-first+1);
                Set(slice,"Seconds",fail ? 60d*(last-first+1) : 3601d);
                var counts=new long[512];
                if(Expand)
                {
                    if(first==0) counts=Enumerable.Repeat(100000L,512).ToArray();
                    if(last==2) counts[100]+=400;
                }
                Set(slice,"Counts",counts);
                value=slice;
            }
            else throw new NotSupportedException(call.MethodName);
            return new ReturnMessage(value,null,0,call.LogicalCallContext,call);
        }
    }

    static void ReadFailure()
    {
        Array Read(bool fail,long[] first,long[] last) =>
            (Array)Call(T("WaterfallDriftHistory"),"Read",new TestReader(fail).GetTransparentProxy(),
                first,last,null,100d,CancellationToken.None);
        var reader=new TestReader(true) { Expand=true };
        var series=(Array)Call(T("WaterfallDriftHistory"),"Read",reader.GetTransparentProxy(),
            new long[]{0,1},new long[]{1,2},null,100d,CancellationToken.None);
        var extended=series.GetValue(1);
        Check(reader.Sampled && (bool)Get(extended,"Extended") && (long)Get(extended,"First")==0 &&
            (bool)Get(extended,"Rejected") && double.IsNaN((double)Get(extended,"Temperature")),
            "no stale temperature after failed expansion");
        var points=Read(true,new long[]{0,0,0,1},new long[]{2,3,3,3});
        Check((bool)Get(points.GetValue(1),"ReadFailed"),"injected read failure");
        for(int i=2;i<4;i++)
        {
            var p=points.GetValue(i);
            Check((bool)Get(p,"AfterReadFailure") && (bool)Get(p,"Rejected") &&
                !(bool)Get(p,"RowTooLong"),"empty history after failure "+i);
        }
        var longRow=Read(false,new long[]{0},new long[]{0}).GetValue(0);
        Check((bool)Get(longRow,"RowTooLong") && (bool)Get(longRow,"Rejected"),"3601 s row");
    }

    static void NarrowTransfers()
    {
        foreach(int seconds in new[]{30,119,120,121,149,150,151,299,300,301,600,1800,1801,3600})
        foreach(int background in new[]{25,30})
        foreach(int direction in new[]{-1,0,1})
        foreach(int change in new[]{-20,-1,0,1,20,50})
        {
            object r=Result(), monitor=New("WaterfallSearch+ShiftMonitor",r,CancellationToken.None);
            for(int row=0;row<2;row++)
            {
                int[] counts=Enumerable.Repeat(row==0 ? 25 : background,512).ToArray();
                foreach(int x in new[]{100,200}) counts[x+row*direction*x/10]=400+row*change;
                var start=new DateTime(2020,1,1).AddSeconds(seconds*row);
                Call(monitor,"Observe",(long)row,start,start.AddSeconds(seconds), (double)seconds,
                    (double)counts.Sum(),counts,null);
            }
            Call(monitor,"Break");
            var shifts=List(r,"Shifts");
            Check((bool)Get(r,"ShiftCompared") && (direction==0 ? shifts.Count==0 :
                shifts.Count==1 && Math.Abs((double)Get(shifts[0],"ShiftPercent")-direction*10)<1e-6 &&
                (long)Get(shifts[0],"First")==1 && (long)Get(shifts[0],"Last")==1),
                "narrow transfer "+background+" "+seconds+" "+direction+" "+change);
        }
    }

    static void MixedDurations()
    {
        foreach(var seconds in new[]{new[]{30,119},new[]{30,120},new[]{30,121},new[]{120,30},new[]{120,120},new[]{30,301},new[]{301,30},new[]{300,600},new[]{1801,1800},new[]{3600,3600}})
        foreach(int direction in new[]{-1,0,1})
        {
            var r=Result();
            var monitor=New("WaterfallSearch+ShiftMonitor",r,CancellationToken.None);
            var start=new DateTime(2020,1,1);
            for(int row=0;row<2;row++)
            {
                int[] counts=new int[512];
                foreach(int x in new[]{100,200}) counts[x+row*direction*x/10]=seconds[row]*10;
                var end=start.AddSeconds(seconds[row]);
                Call(monitor,"Observe",(long)row,start,end,(double)seconds[row],(double)counts.Sum(),counts,null);
                start=end;
            }
            Call(monitor,"Break");
            var hits=List(r,"Shifts");
            Check((bool)Get(r,"ShiftCompared") && (direction==0 ? hits.Count==0 : hits.Count==1 &&
                Math.Abs((double)Get(hits[0],"ShiftPercent")-direction*10)<1e-6 &&
                (double)Get(hits[0],"Exposure")==seconds[1] && (double)Get(hits[0],"ReferenceSeconds")==seconds[0]),
                "row durations "+seconds[0]+" and "+seconds[1]+" direction "+direction);
        }
        foreach(int delta in new[]{5,6,7,8,13,14,15})
        {
            var r=Result();
            Set(r,"Channels",5120);
            var monitor=New("WaterfallSearch+ShiftMonitor",r,CancellationToken.None);
            for(int row=0;row<2;row++)
            {
                int[] counts=new int[5120];
                counts[2000+row*delta]=counts[4000+2*row*delta]=400;
                var start=new DateTime(2020,1,1).AddSeconds(row*30);
                Call(monitor,"Observe",(long)row,start,start.AddSeconds(30),30d,800d,counts,null);
            }
            Call(monitor,"Break");
            Check((bool)Get(r,"ShiftCompared") && List(r,"Shifts").Count==(delta>=14 ? 1 : 0),
                "comparison threshold "+delta);
        }
    }

    static void ShortWindows()
    {
        // A strong 30 s reference and two weak, disjoint peaks in the next row.
        // Each weak peak has only 28 counts (box score below 6).
        foreach(int direction in new[]{-1,0,1})
        {
            object r=Result(), monitor=New("WaterfallSearch+ShiftMonitor",r,CancellationToken.None);
            for(int row=0;row<2;row++)
            {
                int[] counts=new int[512];
                foreach(int x in new[]{100,200})
                    for(int i=-3;i<=3;i++) counts[x+row*direction*x/10+i]=row==0 ? 40 : 4;
                var start=new DateTime(2020,1,1).AddSeconds(30*row);
                Call(monitor,"Observe",(long)row,start,start.AddSeconds(30),30d,(double)counts.Sum(),counts,null);
            }
            Call(monitor,"Break");
            var shifts=List(r,"Shifts");
            Check(direction==0 ? shifts.Count==0 : shifts.Count==1 &&
                Math.Sign((double)Get(shifts[0],"ShiftPercent"))==direction &&
                (long)Get(shifts[0],"First")==1,"30 s transfer "+direction);
        }
    }

    static void ProfileDecisions()
    {
        string Shape(int paired,int shared,double after,double width) =>
            Call(T("WaterfallSearch+ShiftMonitor"),"ClassifyProfiles",3,paired,shared,6d,after,width).ToString();
        Check(Shape(3,0,-1,-0.1)=="Asymmetric","persistent shoulder is tentative");
        Check(Shape(3,0,3,-0.1)=="Mixed","reversed shoulder stays vetoed");
        Check(Shape(3,0,0,-0.1)=="Mixed","disappearing shoulder stays vetoed");
        Check(Shape(3,0,-1,0.3)=="Mixed","broadening stays vetoed");
        Check(Shape(2,0,-1,-0.1)=="Mixed","incomplete profile pairing stays vetoed");
        Check(Shape(3,1,-1,-0.1)=="Mixed","shared bins prevent the exception");
        Check(Shape(3,0,-4,0)=="Clear","strong same-side tail remains compatible");
    }

    static void EnvelopeAndReport()
    {
        object r=Result(), monitor=New("WaterfallSearch+ShiftMonitor",r,CancellationToken.None);
        var c=List(monitor,"candidates");
        var peak=Hit(25,29,5.2);
        Set(peak,"BeforeLast",1L); Set(peak,"ReferenceSeconds",60d); Set(peak,"ReferenceCounts",4d);
        var whole=Hit(10,29,5);
        Set(whole,"ProfilePairs",3);
        c.Add(Hit(10,12,5.1)); c.Add(peak); c.Add(whole);
        c.Add(Hit(30,32,-5));
        Call(monitor,"Drain",long.MaxValue);
        var events=List(r,"Shifts");
        Check(events.Count==2 && (long)Get(events[0],"First")==10 && (long)Get(events[0],"Last")==29 &&
            (double)Get(events[0],"Exposure")==600 && (double)Get(events[0],"Observed")==40 &&
            List(events[0],"ShiftWindows").Count==3,"envelope with inner measurements and separate reversal");
        Check(Get(events[0],"ShiftSource")==peak && (long)Get(events[0],"BeforeLast")==4 &&
            (long)Get(peak,"BeforeLast")==1,"episode and peak retain separate references");
        Check(Get(events[0],"ShiftSummary")==whole && !(bool)Get(whole,"TentativeShift") &&
            (bool)Get(peak,"TentativeShift"),"summary and peak confidence are independent");
        var text=(string)Call(T("DocWaterfall"),"ShiftText",events[0]);
        Check(text.Contains(Text("ShiftWhole")) && text.Contains(Text("ShiftPeak")) &&
            text.Contains(Text("ShiftChecked")) && text.Contains(Text("ShiftUnresolved")) &&
            text.Contains("+5.2"),"details include both measurements and assessments");
        Set(whole,"AsymmetricShift",true); Set(peak,"ProfilePairs",2);
        Check((bool)Get(Get(events[0],"ShiftSummary"),"TentativeShift") && !(bool)Get(peak,"TentativeShift") &&
            ((string)Call(T("DocWaterfall"),"ShiftText",events[0])).Contains(Text("ShiftAsymmetric")),
            "a stronger maximum does not confirm an asymmetric episode");
        Set(whole,"AsymmetricShift",false); Set(peak,"ProfilePairs",0);
        object h=Hit(17,18);
        Set(h,"Observed",150d); Set(h,"Expected",100d);
        List(r,"Hits").Add(h);
        Call(monitor,"Mark",Get(r,"Hits"));
        Check((double)Get(h,"ShiftPercent")==5,"count event attributed only to intersecting window");
        var report=New("DocWaterfall+ReportData");
        Set(report,"Search",r);
        var tables=((IEnumerable)Call(T("DocWaterfall"),"ReportTables",report,CancellationToken.None)).Cast<object>().Take(3).ToArray();
        var columns=(string[])Get(tables[1],"Columns");
        var row=(string[])List(tables[1],"Rows")[1];
        Check(row[Array.IndexOf(columns,Text("ShiftValue"))]=="5" &&
            row[Array.IndexOf(columns,Text("ShiftPairs"))]=="3" &&
            row[Array.IndexOf(columns,Text("ShiftWindow"))]=="11–30","CSV summary is the whole measurement");
        int rate=Array.IndexOf(columns,Text("ShiftRateChange"));
        Check(((string[])List(tables[1],"Rows")[0])[rate]=="+50%" &&
            ((string[])List(tables[1],"Rows")[1])[rate]=="0%","CSV event and shift use independent rates");
        // Non-numeric signed fields are protected with an apostrophe for spreadsheets.
        foreach(var raw in new[]{"+50%","-50%","0%","+<0.01%",""})
        {
            string expected=(raw.StartsWith("+") || raw.StartsWith("-") ? "'" : "")+raw;
            Check((string)Call(T("DocWaterfall"),"CsvField",raw)=="\""+expected+"\"","CSV escape "+raw);
        }
        var path=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"probe-"+Guid.NewGuid().ToString("N")+".csv");
        Call(T("DocWaterfall"),"WriteReport",report,path,CancellationToken.None);
        Check(File.ReadLines(path).Any(line=>line.EndsWith(",\"'+50%\",\"\"",StringComparison.Ordinal)),
            "serialized event rate");
        var dialog=Call(T("DocWaterfall"),"EpisodeMeasurements",2,events[0]);
        var windows=List(dialog,"Rows");
        Check(windows.Count==3 && Enumerable.Range(0,3).All(i=>
            ((string[])windows[i]).SequenceEqual((string[])List(tables[2],"Rows")[i])),
            "episode dialog and export agree");
        Check(List(tables[2],"Rows").Count==4,"CSV includes envelope and inner measurements");
        var exact=Hit(10,29);
        var partial=Hit(25,27);
        List(r,"Hits").Add(exact); List(r,"Hits").Add(partial);
        Call(monitor,"Mark",Get(r,"Hits"));
        Check(Get(exact,"ShiftSummary")==whole && Get(exact,"ShiftSource")==peak &&
            Get(partial,"ShiftSummary")==peak,"exact and partial count intervals select their own evidence");
        var extended=New("WaterfallSearch+ShiftMonitor",Result(),CancellationToken.None);
        Call(extended,"AddWindow",events[0]);
        Call(extended,"AddWindow",Hit(30,34,5.1));
        Check((long)Get(events[0],"Last")==34 && Get(events[0],"ShiftSummary")==peak &&
            Get(events[0],"ShiftEnvelope")==null,"extension without a full measurement uses the labelled maximum");
    }

    static void Plot()
    {
        var data=Array.CreateInstance(T("WaterfallDriftPoint"),3);
        for(int i=0;i<3;i++)
        {
            var p=New("WaterfallDriftPoint");
            Set(p,"Channel",100.0+i); Set(p,"First",(long)i); Set(p,"Last",4L+i);
            Set(p,"Extended",true); Set(p,"OriginalNet",i==0 ? 1d : 10d);
            Set(p,"OriginalSignificance",i==0 ? 0.5 : 2.0);
            Set(p,"OriginalPositionSupported",true);
            Set(p,"Calibrated",true); Set(p,"Energy",1461d); Set(p,"EnergyCenter",1576.901);
            data.SetValue(p,i);
        }
        var args=new object[]{data,new long[]{1,2,3},new long[]{4,5,6},null,null};
        var hist=T("WaterfallDriftHistory");
        foreach(int offset in new[]{-1,0,1})
        {
            var local=new long[15];
            local[7+offset]=9;
            Check((bool)Call(hist,"LocalPosition",local,0,15,3,7d,1.5d,9d)==(offset==0),
                "single-bin local support "+offset);
        }
        var weak=new long[15];
        weak[6]=weak[8]=2; weak[7]=5;
        Check((bool)Call(hist,"LocalPosition",weak,0,15,3,7d,1.5d,9d),"distributed weak local peak");
        var refs=(int[])Call(hist,"BuildShifts",args);
        var indices=(int[])Call(hist,"BuildPlotIndices",data,refs,args[4]);
        Check(refs.SequenceEqual(new[]{-1,1,1}) && indices.SequenceEqual(new[]{1,2}),"weak original window cannot anchor plot");
        var title=(string)Call(T("DocWaterfall"),"PlotReference",data.GetValue(1));
        Check(title.Contains("1461") && (title.Contains("1576.901") || title.Contains("1577")),"reference and requested energies");
    }

    static void Winner()
    {
        object r=Result(), monitor=New("WaterfallSearch+ShiftMonitor",r,CancellationToken.None);
        object track=New("WaterfallSearch+ShiftMonitor+Track",512,30d);
        object Window(int row)
        {
            var w=New("WaterfallSearch+ShiftMonitor+Window");
            Set(w,"First",(long)row); Set(w,"Last",(long)row); Set(w,"Seconds",30d);
            var list=(IList)Activator.CreateInstance(w.GetType().GetField("Lines",Flags).FieldType);
            var counts=row==0 ? new long[512] : (long[])Get(track,"Counts");
            foreach(int x in new[]{50,100,150,250,400})
            {
                // Three translated single bins and two outliers with swapped intensities.
                int y=x+(x<200 ? x/10 : x/25);
                var peak=New("WaterfallSearch+Peak");
                Set(peak,"Center",(double)(row==0 ? x : y)); Set(peak,"Radius",1);
                Set(peak,"Error",0.03); Set(peak,"Score",20d);
                list.Add(peak);
                counts[row==0 ? x : y]=400;
                if(x>=200) counts[row==0 ? y : x]=100;
            }
            Set(w,"Lines",list);
            if(row==0) Call(w,"Seed",counts);
            return w;
        }
        Call(monitor,"Compare",Window(0),Window(1),track,true,false);
        var votes=List(monitor,"candidates");
        Check(votes.Count==1 && (int)Get(votes[0],"ShiftLines")==3 &&
            (int)Get(votes[0],"ProfilePairs")==0,"outliers cannot veto the winning group");
    }

    static async Task Review(string path)
    {
        // The document owns Tools even when it is hosted on the test panel.
        using(var panel=new Form())
        using(var doc=(Form)New("DocWaterfall",Path.GetFullPath(path)))
        {
            object F(string key) => Get(doc,key);
            void TraceState()
            {
                Console.WriteLine("First={0} Last={1} selection={2} found={3} active={4} comparing={5} rendered={6}",
                    F("First"),F("Last"),F("Selection")!=null,F("found")!=null,F("activeHit")!=null,
                    F("comparing")!=null,F("frame")!=null && F("render")==null);
                Console.WriteLine("reference={0} sample={1} background={2} comparison={3} plot={4} open={5}",
                    F("shiftReference")!=null,F("analysisSample")!=null,F("analysisBackground")!=null,
                    F("comparison")!=null,((Control)F("plotMode")).Enabled,((Control)F("openPair")).Enabled);
                Console.WriteLine("ranges={0} picking={1} info={2} review={3} preview={4}",
                    F("analysisRanges")==null ? "-" : Call(doc,"RangeText"),F("pickingReference"),
                    ((Control)F("pickInfo")).Text,((Control)F("reviewValue")).Text,
                    ((Control)F("reviewValue")).Text==Text("ShiftPreview"));
            }
            async Task Ready()
            {
                var watch=Stopwatch.StartNew();
                do
                {
                    await Task.Delay(15);
                    if(F("error")!=null) throw new Exception("Archive read failed");
                    if(watch.ElapsedMilliseconds>60000) { TraceState(); throw new TimeoutException("Archive view"); }
                } while(F("sum")!=null || F("Selection")==null || F("frame")==null || F("render")!=null || F("comparing")!=null);
                TraceState();
            }
            foreach(var form in new[]{doc,panel})
            {
                form.ShowInTaskbar=false;
                form.StartPosition=FormStartPosition.Manual;
                form.Location=new Point(-16000,-16000);
            }
            doc.ClientSize=new Size(940,700);
            panel.ClientSize=new Size(400,700);
            panel.Controls.Add((Control)F("Tools"));
            doc.Show(); panel.Show(); await Ready();
            ((System.Windows.Forms.Timer)F("poll")).Stop();
            Check((long)F("count")==360,"360-row input");
            var r=Result();
            Set(doc,"found",r); Set(doc,"searched",New("DocWaterfall+Interval",0L,359L));
            var shift=Hit(35,49,-11.34);
            List(r,"Hits").Add(Hit(0,7)); List(r,"Shifts").Add(shift);
            var item=Call(doc,"DescribeHit",shift);
            Check(((string)Get(item,"Subject")).StartsWith(Text("ShiftTentative")),"tentative journal status");
            var full=Hit(35,49,5); Set(full,"ProfilePairs",3);
            var merged=Call(full,"NewEpisode");
            Set(merged,"ShiftEnvelope",full); Set(merged,"ShiftSource",Hit(40,42,5.3)); Set(merged,"ShiftPercent",5.3);
            var summary=Call(doc,"DescribeHit",merged);
            Check(((string)Get(summary,"Subject")).StartsWith(Text("ShiftCandidate")) &&
                (string)Get(summary,"Change")=="+5%","journal uses whole interval and confidence");
            Call(doc,"PreviewHit",shift,false); await Ready();
            Check(F("shiftReference")!=null && F("analysisSample")!=null && F("analysisBackground")==null &&
                F("comparison")==null && !((Control)F("plotMode")).Enabled && !((Control)F("openPair")).Enabled &&
                ((Control)F("reviewValue")).Text==Text("ShiftPreview"),"busy reference is overlay only");
            Check(Convert.ToInt64(Get(F("analysisSample"),"Rows"))==15 &&
                Convert.ToInt64(Get(F("shiftReference"),"Rows"))==5,"raw episode and reference lengths");
            var peak=Hit(45,47,-11.4);
            Set(peak,"BeforeLast",1L);
            Set(shift,"ShiftSource",peak);
            Call(doc,"PreviewPeak",shift); await Ready();
            Check(F("activeHit")==peak && Convert.ToInt64(Get(F("analysisSample"),"Rows"))==3 &&
                Convert.ToInt64(Get(F("shiftReference"),"Rows"))==2 && F("comparison")==null,
                "peak measurement and its own occupied reference");
            Check(Text("ShiftMapReference")!=Text("Background"),"separate reference caption");
            Call(doc,"PreviewHit",shift,false); await Ready();
            Check(F("activeHit")==shift && Convert.ToInt64(Get(F("analysisSample"),"Rows"))==15 &&
                Convert.ToInt64(Get(F("shiftReference"),"Rows"))==5,"return to episode pair");
            var partial=Array.CreateInstance(T("WaterfallDriftPoint"),2);
            var good=Array.CreateInstance(T("WaterfallDriftPoint"),1);
            good.SetValue(New("WaterfallDriftPoint"),0);
            partial.SetValue(New("WaterfallDriftPoint"),0);
            partial.SetValue(New("WaterfallDriftPoint"),1);
            Set(partial.GetValue(1),"ReadFailed",true);
            string Scope(Array a)=>(string)Call(doc,"DriftReportScope",a,true);
            Set(doc,"driftResult",null);
            var firstScope=Scope(partial);
            Check(firstScope.Contains(Text("DriftExportCurrent")) && firstScope==Scope(partial) &&
                F("driftResult")==partial,"partial report on reopen");
            Check(Scope(good)=="" && Scope(partial).Contains(Text("DriftExportPrevious")) &&
                F("driftResult")==good,"previous complete report identified after partial read");
            Set(doc,"driftResult",null);
            using(var bitmap=new Bitmap(doc.Width,doc.Height)) doc.DrawToBitmap(bitmap,doc.ClientRectangle);
            Call(doc,"SelectRows",180L,239L,true); await Ready();
            List(r,"Hits").Clear(); List(r,"Shifts").Clear();
            List(r,"Shifts").Add(Hit(120,179,1.23));
            Call(doc,"CompareSelection"); await Ready();
            Check(F("shiftReference")==null && F("comparison")!=null &&
                (string)Call(doc,"RangeText")=="241\u2013300","automatic background excludes known shift");
            Call(doc,"PickReference");
            ((NumericUpDown)F("pickFirst")).Value=121;
            ((NumericUpDown)F("pickLast")).Value=180;
            Call(doc,"ApplyReference"); TraceState();
            Check((bool)F("pickingReference") && ((Control)F("pickInfo")).Text==Text("AnalysisBusyRange") &&
                (string)Call(doc,"RangeText")=="241\u2013300","manual background rejects known shift");
            ((NumericUpDown)F("pickFirst")).Value=301;
            ((NumericUpDown)F("pickLast")).Value=360;
            Call(doc,"ApplyReference"); await Ready();
            Check(!(bool)F("pickingReference") && F("comparison")!=null &&
                (string)Call(doc,"RangeText")=="301\u2013360","manual clean range accepted");
        }
    }

    [STAThread]
    static int Main(string[] args)
    {
        try
        {
            if(args.Length<1 || args.Length>2) throw new ArgumentException("Expected archive and optional UI culture");
            string language=args.Length==2 ? args[1] : "en-US";
            Console.OutputEncoding=new System.Text.UTF8Encoding(false);
            Application.EnableVisualStyles();
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
            var root=AppDomain.CurrentDomain.BaseDirectory;
            app=Assembly.LoadFrom(Path.Combine(root,"BecquerelMonitor.exe"));
            Call(T("Program"),"ApplyLanguage",language);
            Check(CultureInfo.CurrentUICulture.Name==language &&
                CultureInfo.DefaultThreadCurrentUICulture?.Name==language,"UI and worker culture");
            var package=Call(T("Package"),"GetInstance");
            Check((bool)Get(package,"IsStandAlone") && Path.GetFullPath((string)Get(package,"MainConfig"))
                .StartsWith(root,StringComparison.OrdinalIgnoreCase),"portable copy");
            T("AppUi").GetField("Probe",Flags).SetValue(null,new Func<string,string,string,bool>((k,m,t)=>false));
            Check(Text("ShiftPreview").StartsWith(CultureInfo.CurrentUICulture.TwoLetterISOLanguageName=="ru"
                ? "\u041e\u043f\u043e\u0440\u0430" : "The reference",StringComparison.Ordinal),"requested UI language");
            MixedDurations();
            NarrowTransfers();
            ReadFailure();
            ShortWindows();
            Winner();
            ProfileDecisions();
            EnvelopeAndReport();
            Plot();
            // Exercise the same UI synchronization context as the desktop application.
            bool completed=false;
            Exception failure=null;
            using(var start=new System.Windows.Forms.Timer { Interval=1 })
            {
                start.Tick+=async (sender,e)=>
                {
                    start.Stop();
                    try { await Review(args[0]); completed=true; }
                    catch(Exception ex) { failure=ex; }
                    finally { Application.ExitThread(); }
                };
                start.Start();
                Application.Run();
            }
            if(failure!=null) throw new Exception("UI regression",failure);
            Check(completed,"UI run completed");
            return 0;
        }
        catch(Exception ex) { Console.Error.WriteLine(ex); return 1; }
    }
}
