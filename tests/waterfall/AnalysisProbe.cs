using System;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using System.Drawing;
using System.Diagnostics;
using System.Reflection;
using System.Threading;
using System.Globalization;
using System.Collections;
using BecquerelMonitor;

// Run next to a private Release build. Arguments: recording, empty screenshot folder,
// UI culture and (optionally) the 1-based selection to inspect.
static partial class AnalysisProbe
{
    const BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;
    static readonly Type Doc = typeof(MainForm).Assembly.GetType("BecquerelMonitor.DocWaterfall", true);
    static T Field<T>(object instance, string name) => (T)instance.GetType().GetField(name, All).GetValue(instance);
    static void Check(bool ok, string detail) { if (!ok) throw new Exception(detail); }

    static void CheckAnalysisIcon(Form window)
    {
        var icon = BecquerelMonitor.Properties.Resources.becqmoni;
        Check(window.ShowIcon && icon != null && window.Icon != null, "Hidden icon on " + window.Text);
        using (var expected = new MemoryStream())
        using (var actual = new MemoryStream())
        {
            icon.Save(expected);
            window.Icon.Save(actual);
            Check(expected.ToArray().SequenceEqual(actual.ToArray()), "Wrong icon on " + window.Text);
        }
        Console.WriteLine("PASS icon " + window.Text);
    }

    static void CheckGridBounds(DataGridView grid)
    {
        int last = grid.RowCount - 1;
        Console.WriteLine("{0} grid {1} rows x {2} columns", grid.VirtualMode ? "Virtual" : "Drift", last+1, grid.ColumnCount);
        if (last < 1 || grid.Rows[last].Displayed)
        {
            Console.WriteLine("SKIP offscreen bounds, all rows fit in the viewport");
            return;
        }
        using (var timeout = new System.Threading.Timer(_ => {
            Console.Error.WriteLine("FAIL accessibility bounds stalled");
            Environment.Exit(12);
        }, null, 5000, Timeout.Infinite))
        {
            var elapsed = Stopwatch.StartNew();
            int visible = 0;
            foreach (DataGridViewRow row in grid.Rows)
            {
                if (!row.AccessibilityObject.Bounds.IsEmpty) visible++;
                foreach (DataGridViewCell cell in row.Cells)
                    if (!cell.AccessibilityObject.Bounds.IsEmpty) visible++;
            }
            Console.WriteLine("Bounds traversal {0} ms, nonempty {1}", elapsed.ElapsedMilliseconds, visible);
            Check(grid.Rows[last].AccessibilityObject.Bounds.IsEmpty, "offscreen row");
            Check(grid.Rows[last].Cells[0].AccessibilityObject.Bounds.IsEmpty, "offscreen cell");
            Check(grid.Rows[0].Cells[0].AccessibilityObject.Bounds == grid.RectangleToScreen(grid.GetCellDisplayRectangle(0,0,true)), "visible cell");
            Check(!string.IsNullOrEmpty(grid.Rows[0].Cells[0].AccessibilityObject.Value), "accessible value");
            grid.FirstDisplayedScrollingRowIndex = last;
            Check(grid.Rows[0].AccessibilityObject.Bounds.IsEmpty, "row above viewport");
            Check(!grid.Rows[last].AccessibilityObject.Bounds.IsEmpty, "scrolled row");
            Check(grid.Rows[last].Cells[0].AccessibilityObject.Bounds == grid.RectangleToScreen(grid.GetCellDisplayRectangle(0,last,true)), "scrolled cell");
            var scrolled = grid.Rows[last].Cells[0];
            Check(scrolled.AccessibilityObject.Value == Convert.ToString(scrolled.FormattedValue), "scrolled value");
            int right = grid.ColumnCount - 1;
            grid.FirstDisplayedScrollingColumnIndex = right;
            Check(!grid.Rows[last].Cells[right].AccessibilityObject.Bounds.IsEmpty, "rightmost cell");
            grid.FirstDisplayedScrollingColumnIndex = 0;
            grid.FirstDisplayedScrollingRowIndex = 0;
        }
    }

    [STAThread]
    static int Main(string[] args)
    {
        Application.EnableVisualStyles();
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
        Control.CheckForIllegalCrossThreadCalls = true;
        int code = 0;
        using (var dispatcher = new Control())
        {
            dispatcher.CreateControl();
            dispatcher.BeginInvoke((Action)(() => {
                try { Run(args); }
                catch (Exception e) { Console.WriteLine(e); code = 1; }
                finally { Application.ExitThread(); }
            }));
            Application.Run();
        }
        return code;
    }

    static string Fixture(string dir, bool pulse, int rows = 96)
    {
        string path = Path.Combine(dir, rows > 256 ? "restore.aswf" : pulse ? "pulse.aswf" : "steady.aswf");
        using (var writer = Aswf.AswfWriter.CreateLive(path, 1024, "{\"kind\":\"export\",\"source\":\"native\",\"calibration\":[0,3]}"))
        {
            long time = 17970000000000000;
            for (int i = 0; i < rows; i++)
            {
                int live = 1 + i % 2;
                if (i == 64) time += 600000000;
                var bins = new uint[1024];
                for (int j = 0; j < bins.Length; j++)
                {
                    double peak = Math.Exp(-0.5 * Math.Pow((j - 487) / 9.0, 2));
                    bins[j] = pulse ? (uint)((2 + Math.Round(100 * peak)) * live) : (uint)(100 * live);
                }
                if (pulse && i >= 24 && i < 40) bins[588] += (uint)(1000 * live);
                time += live * 10000000;
                writer.Write(bins, (ulong)live * 1000000, time);
            }
        }
        return path;
    }

    // Run on a long archive so the timer can interact with the form during fitting.
    static void CheckResearch(Form doc, string dir)
    {
        var tools = Field<TableLayoutPanel>(doc, "archiveTools");
        var toggle = tools.Controls.Find("DockMore", true).OfType<Button>().Single();
        var open = tools.Controls.Find("StudyMethods", true).OfType<Button>().Single();
        Check(toggle.Visible && toggle.Enabled && !open.Visible, "Additional tools initially collapsed");
        toggle.PerformClick();
        Application.DoEvents();
        Check(open.Visible && open.Enabled, "Research button");
        void Visit(string test)
        {
            bool preview = false, done = false;
            int last = -1;
            var watch = Stopwatch.StartNew();
            using (var timer = new System.Windows.Forms.Timer { Interval = 40 })
            {
                timer.Tick += (s,e) =>
                {
                    var form = Application.OpenForms.Cast<Form>().FirstOrDefault(f=>f.Modal);
                    if (form == null) return;
                    Check(watch.ElapsedMilliseconds < 120000, "Research timeout");
                    form.Location = new Point(-16000, -16000);
                    var kind = Field<ComboBox>(form, "kind");
                    var item = Field<ComboBox>(form, "item");
                    var bar = Field<ProgressBar>(form, "bar");
                    var status = Field<Label>(form, "status");
                    Check(bar.Value >= last && status.Text.Length > 0, "Research progress");
                    last = bar.Value;
                    void Capture(string name)
                    {
                        using (var image = new Bitmap(form.Width,form.Height))
                        {
                            form.DrawToBitmap(image,new Rectangle(Point.Empty,form.Size));
                            image.Save(Path.Combine(dir,name+".png"));
                        }
                    }
                    if (Field<bool>(form,"running"))
                    {
                        Check(test != "cached", "recomputed cached result");
                        if (bar.Value <= 50 || bar.Value >= 100) return;
                        if (!preview)
                        {
                            Check(kind.Enabled && kind.Items.Count == 3 && item.SelectedIndex == 0, "early plots");
                            Check(Field<double[]>(Field<object>(form,"plot"),"Y").Length > 0, "empty preview");
                            Console.WriteLine("Preview {0} ms, {1}",watch.ElapsedMilliseconds,status.Text);
                            kind.SelectedIndex = 1;
                            Check(item.Items.Count > 0, "missing correlations");
                            kind.SelectedIndex = 2;
                            Check(item.Items.Count == 4, "missing periodograms");
                            if (test == "full") Capture("research-progress");
                            preview = true;
                        }
                        if (test == "cancel" && bar.Value >= 65 || test == "close" && bar.Value >= 90)
                        {
                            timer.Stop();
                            done = true;
                            watch.Restart();
                            if (test == "cancel") Field<Button>(form,"cancel").PerformClick();
                            else form.Close();
                        }
                        return;
                    }
                    if (kind.Items.Count == 0 && last == 0) return;
                    timer.Stop();
                    CheckAnalysisIcon(form);
                    Check(last == 100 && kind.Items.Count == 4, "incomplete "+status.Text);
                    Check(test == "cached" || (preview && kind.SelectedIndex == 2), "selection lost");
                    kind.SelectedIndex = 3;
                    Check(item.Items.Count == 16, "missing fits");
                    item.SelectedIndex = 15;
                    var component = Field<ComboBox>(form,"component");
                    Check(component.Visible && component.Items.Count == 4, "missing components");
                    component.SelectedIndex = 3;
                    if (test == "full") Capture("research-components");
                    done = true;
                    form.Close();
                };
                timer.Start();
                open.PerformClick();
            }
            Check(done, test+" dialog");
            Console.WriteLine("PASS {0} {1} ms",test,watch.ElapsedMilliseconds);
        }
        Visit("cancel");
        Check(Field<object>(doc,"researchResult")==null,"published cancelled fit");
        Visit("close");
        Check(Field<object>(doc,"researchResult")==null,"published closed fit");
        Visit("full");
        var result = Field<object>(doc,"researchResult");
        Visit("cached");
        Check(result != null && Field<object>(doc,"researchResult")==result,"cache identity");
    }

    static void LiveSearch(string dir)
    {
        string path = Path.Combine(dir, "growing.aswf");
        Type reader = Doc.Assembly.GetType("BecquerelMonitor.AswfV7Reader", true);
        Type search = Doc.Assembly.GetType("BecquerelMonitor.WaterfallSearch", true);
        Type settings = search.GetNestedType("Settings", All);
        var options = Activator.CreateInstance(settings);
        settings.GetField("Live").SetValue(options, true);
        settings.GetField("Model").SetValue(options, 4);
        settings.GetField("Warmup").SetValue(options, 3);
        settings.GetField("BlockSeconds").SetValue(options, 5d);
        object Study(long count, Action<int> progress)
        {
            using (var file = (IDisposable)Activator.CreateInstance(reader, All, null, new object[] { path }, null))
            {
                Check((long)reader.GetProperty("Count").GetValue(file) == count, "reader row count");
                return search.GetMethod("Study", All).Invoke(null, new object[] {
                    file, 0L, count - 1, -1, -1, CancellationToken.None, progress, options
                });
            }
        }
        using (var writer = Aswf.AswfWriter.CreateLive(path, 1024))
        {
            long time = 17970000000000000;
            var bins = Enumerable.Repeat(1u, 1024).ToArray();
            void Append(int n)
            {
                for (int i = 0; i < n; i++) writer.Write(bins, 1000000, time += 10000000);
            }
            Append(98);
            bool appended = false;
            var first = Study(98, percent => {
                if (percent >= 40 && percent < 90 && !appended)
                {
                    Append(7);
                    appended = true;
                }
            });
            Check(appended && Field<long>(first,"Valid") == 98 && Field<long>(first,"Pending") == 3 &&
                Field<IList>(first,"Blocks").Count == 19, "snapshot included appended or unfinished data");
            var second = Study(105, null);
            Check(Field<long>(second,"Valid") == 105 && Field<long>(second,"Pending") == 0 &&
                Field<IList>(second,"Blocks").Count == 21, "next search missed completed blocks");
            Console.WriteLine("PASS live append during search, fixed prefix, pending rows and refresh");
        }
    }

    static void CheckShift(object scale)
    {
        Type slice = Doc.Assembly.GetType("BecquerelMonitor.AswfSlice", true);
        Type comparison = Doc.Assembly.GetType("BecquerelMonitor.WaterfallComparison", true);
        object Spectrum(int center)
        {
            var value = Activator.CreateInstance(slice);
            var cells = Enumerable.Range(0,1024).Select(c=>10L+(long)Math.Round(
                500 * Math.Exp(-0.5 * Math.Pow((c - center) / 9.0, 2)))).ToArray();
            slice.GetField("Counts").SetValue(value, cells);
            slice.GetField("Seconds").SetValue(value, 120d);
            slice.GetField("Total").SetValue(value, cells.Sum());
            return value;
        }
        var reference = Spectrum(487);
        foreach (int center in new[] { 482, 492 })
        {
            var pair = comparison.GetMethod("Build",All).Invoke(null,
                new object[]{ Spectrum(center),reference,scale,true,false,0d,null });
            Check(Field<bool>(pair,"Aligned"), "small drift was not corrected");
            double[] mapped = Field<double[]>(pair,"Reference");
            double low = Field<double>(pair,"LostLow"), high = Field<double>(pair,"LostHigh");
            Check(low >= 0 && high >= 0 && mapped.Min() >= 0 &&
                Math.Abs(mapped.Sum() + low + high - Field<long>(reference,"Total")) < 0.00001, "shift conservation");
            double moment = 0, total = 0;
            for (int i = 440; i <= 535; i++)
            {
                double y = Math.Max(0, mapped[i] - mapped[440]);
                moment += y * i;
                total += y;
            }
            Check(Math.Abs(moment / total - center) < 0.1, "wrong shift direction");
        }
        var last=Field<long[]>(reference,"Counts");
        last[1023]=1000000;
        var detailed=comparison.GetMethod("BuildDetailed",All);
        foreach(string role in new[]{"Unknown","Overflow","Regular"})
        {
            object mode=Enum.Parse(detailed.GetParameters()[7].ParameterType,role);
            object pair=detailed.Invoke(null,new object[]{Spectrum(482),reference,scale,true,false,0d,null,mode,null,null});
            var counts=Field<double[]>(pair,"Reference");
            Check(Field<bool>(pair,"Aligned") && Field<bool>(Field<object>(pair,"Study"),"OverflowLike"),"edge controls");
            Check(Math.Abs(counts.Sum()+Field<double>(pair,"LostLow")+Field<double>(pair,"LostHigh")-last.Sum())<1e-5,
                "edge count conservation");
            if(role=="Regular") Check(counts[1023]==0 && counts[1012]+counts[1013]>990000,"ordinary edge");
            else Check(counts[1023]==1000000 && counts[1012]+counts[1013]<50,"edge leaked into physical bins");
        }
        Check(last[1023]==1000000,"original background changed");
        Console.WriteLine("PASS both gain directions, count conservation, centroid and edge roles");
    }

    static void CheckDriftSelection(Form doc)
    {
        bool tested = false;
        using (var timer = new System.Windows.Forms.Timer { Interval = 50 })
        {
            var clock = Stopwatch.StartNew();
            timer.Tick += (s, e) =>
            {
                var dialog = Application.OpenForms["DriftPlotDialog"];
                if (dialog == null) return;
                Control Find(string name) => dialog.Controls.Find(name, true).Single();
                if (!Find("DriftCalculate").Enabled && clock.ElapsedMilliseconds < 30000) return;
                timer.Stop();
                try
                {
                    var nav = Find("DriftNavigator");
                    var grid = (DataGridView)Find("DriftGrid");
                    var toggle = (Button)Find("DriftTableButton");
                    int Selected() => (int)nav.GetType().GetProperty("SelectedIndex").GetValue(nav);
                    ((CheckBox)Find("DriftRegular")).Checked = false;
                    ((CheckBox)Find("DriftExtendedCheck")).Checked = false;
                    int row = Selected();
                    Check(row >= 0, "missing initial drift point");
                    void OpenEmpty()
                    {
                        nav.GetType().GetMethod("Place", All).Invoke(nav, new object[] { 18d, 1d });
                        Check(Selected() < 0, "expected a gap between reference windows");
                        toggle.PerformClick();
                        Check(grid.Visible && grid.SelectedRows.Count == 0, "stale drift row in empty range");
                    }
                    toggle.PerformClick();
                    Check(grid.CurrentRow.Index == row && grid.CurrentRow.Selected, "initial drift selection");
                    toggle.PerformClick();
                    OpenEmpty();
                    toggle.PerformClick();
                    Check(Selected() < 0, "implicit selection moved the plot");
                    OpenEmpty();
                    var mouse = new DataGridViewCellMouseEventArgs(0, row, 5, 5,
                        new MouseEventArgs(MouseButtons.Left, 1, 5, 5, 0));
                    typeof(DataGridView).GetMethod("OnCellMouseDown", All, null,
                        new[] { typeof(DataGridViewCellMouseEventArgs) }, null).Invoke(grid, new object[] { mouse });
                    toggle.PerformClick();
                    Check(Selected() == row, "clicking the previous drift row");
                    OpenEmpty();
                    typeof(Control).GetMethod("OnKeyDown", All).Invoke(grid, new object[] { new KeyEventArgs(Keys.Space) });
                    toggle.PerformClick();
                    Check(Selected() == row, "selecting the previous drift row with Space");
                    tested = true;
                }
                finally { dialog.Close(); }
            };
            timer.Start();
            Doc.GetMethod("ShowDriftDialog", All).Invoke(doc, null);
        }
        Check(tested, "drift dialog did not open");
        Console.WriteLine("PASS empty drift range, no choice, mouse and Space");
    }

    static void Run(string[] args)
    {
        string path = Path.GetFullPath(args[0]);
        string dir = Path.GetFullPath(args[1]);
        Directory.CreateDirectory(dir);
        if (args[0] == "--live") { LiveSearch(dir); return; }
        bool synthetic = args[0] == "--pulse" || args[0] == "--steady";
        if (synthetic) path = Fixture(dir, args[0] == "--pulse");
        bool restoreLong = args[0] == "--restore-long";
        if (restoreLong) path = Fixture(dir, true, 513);

        CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(args[2]);
        GlobalConfigManager.GetInstance().GlobalConfig.Spectrogram = new SpectrogramSettings();
        AppUi.Probe = (kind, message, title) => { Console.WriteLine(message); return false; };
        using (var doc = (Form)Activator.CreateInstance(Doc, All, null, new object[] { path }, null))
        using (var right = new Form())
        {
            T F<T>(string name) => Field<T>(doc, name);
            void Invoke(string name, params object[] param) => Doc.GetMethod(name, All).Invoke(doc, param);
            void Wait(Func<bool> done)
            {
                var t = Stopwatch.StartNew();
                do
                {
                    Application.DoEvents(); Thread.Sleep(10);
                    if (F<string>("error") != null) throw new Exception(F<string>("error"));
                    if (t.ElapsedMilliseconds > (args.Length>3 && args[3]=="snapshot" ? 240000 : 30000)) throw new TimeoutException(string.Join(" ",new[]{"render","frame","comparing","Selection","analysisBackground","comparison"}.Select(k=>k+"="+(F<object>(k)!=null)))+" / "+F<Label>("reviewValue").Text);
                } while (!done());
            }
            void Ready() => Wait(() => F<object>("render") == null && F<object>("frame") != null &&
                F<object>("comparing") == null && F<object>("Selection") != null);
            var tabs = F<TabControl>("Tools");
            void Shot(string name)
            {
                Console.WriteLine("WAIT "+name);Ready();
                Console.WriteLine("DRAW "+name);Application.DoEvents();
                using (var image = new Bitmap(doc.Width + right.Width, Math.Max(doc.Height, right.Height)))
                {
                    doc.DrawToBitmap(image, new Rectangle(0,0,doc.Width,doc.Height));
                    right.DrawToBitmap(image, new Rectangle(doc.Width,0,right.Width,right.Height));
                    image.Save(Path.Combine(dir,name+".png"));
                }
                using (var panel = new Bitmap(right.Width, right.Height))
                {
                    right.DrawToBitmap(panel, new Rectangle(0,0,right.Width,right.Height));
                    panel.Save(Path.Combine(dir,name+"-panel.png"));
                }
            }
            right.Text = "BecqMoni";
            foreach (var form in new[] { doc, right })
            {
                form.ShowInTaskbar = false;
                form.StartPosition = FormStartPosition.Manual;
                form.Location = new Point(-16000, -16000);
            }
            doc.ClientSize = new Size(920, 680);
            right.ClientSize = new Size(390, 680);
            right.Controls.Add(tabs);
            doc.Show(); right.Show(); Ready();
            Console.WriteLine("Opened {0} rows, {1} tabs", F<long>("count"), tabs.TabCount);
            Check(tabs.TabCount == 5, "tab count");
            long initialLast = F<long>("count") - 1;
            Check(F<long>("First") == 0 && F<long>("Last") == initialLast, "initial selection");
            if (restoreLong)
            {
                Check(initialLast == 512, "long fixture size");
                void Restore(long first, long last)
                {
                    var counts = Field<long[]>(F<object>("Selection"), "Counts");
                    Invoke("SaveReview");
                    Invoke("SelectRows", 24L, 39L, false);
                    Ready();
                    Check(F<long>("First") == 24 && F<long>("Last") == 39, "temporary review selection");
                    Invoke("ReturnToSelection");
                    Ready();
                    Check(F<long>("First") == first && F<long>("Last") == last &&
                        counts.SequenceEqual(Field<long[]>(F<object>("Selection"), "Counts")), "restored rows and sums");
                }
                Restore(0, initialLast);
                Invoke("SelectRows", 300L, 400L, true);
                Ready();
                Restore(300, 400);
                Console.WriteLine("PASS full and manual selections restored beyond row 256");
                return;
            }
#if PLOT_SCALE
            if (args.Length > 3 && args[3] == "scales")
            {
                CheckPlotScales(doc,dir,Ready,Wait,args.Length > 4 && args[4]=="forecast");
                return;
            }
#endif
            var find = F<Button>("findButton");
            if (synthetic)
            {
                tabs.SelectedIndex = 1;
                var band = (Button)tabs.Controls.Find("DockBandRange", true).Single();
                var axis = F<ToolStripButton>("kev");
                bool original = axis.Checked;
                bool ru = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ru";
                band.PerformClick();
                foreach (bool energy in new[] { true, false })
                {
                    axis.Checked = energy;
                    string title = energy ? (ru ? "Полоса, кэВ" : "Band, keV") : (ru ? "Полоса, каналы" : "Band, channels");
                    Check(band.AccessibleName == title && band.Text.EndsWith(title) && !F<TextBox>("bandStart").Visible,
                        "band units changed the collapsed state or title");
                }
                axis.Checked = original;
                band.PerformClick();
                Check(F<TextBox>("bandStart").Visible, "band fields did not reopen");
                Check(!F<Button>("additionalFilters").Enabled && !F<Button>("supportingWindows").Enabled &&
                    !F<ComboBox>("filterHits").Enabled && !F<Button>("returnSelection").Enabled, "idle journal actions");
                Check(((TableLayoutPanel)find.Parent).GetControlFromPosition(0, 0) == find, "search must be first");
            }
            tabs.SelectedIndex = 4;
            Shot("01-analysis");
            if(args.Length>3 && args[3]=="snapshot")
            {
                var defaults=GlobalConfigManager.GetInstance().GlobalConfig.Spectrogram.Search;
                defaults.Extended=true;
                defaults.ByCriteria=false;
                defaults.GatedThreshold=5m;
                F<ComboBox>("studyModel").SelectedIndex=4;
                var watch=Stopwatch.StartNew();
                find.PerformClick();
                Wait(()=>F<object>("finding")==null);
                var run=F<object>("found");
                Check(run!=null && Field<long>(run,"Ready")>0,"forecast not ready "+F<Label>("searchSummary").Text);
                Console.WriteLine("Causal search "+F<Label>("searchSummary").Text+" ms="+watch.ElapsedMilliseconds+
                    " peakWorkingSet="+Process.GetCurrentProcess().PeakWorkingSet64);
                Shot("02-forecast");
                Invoke("ReturnToSelection");Ready();
                Invoke("SelectRows",87623L,88522L,true);Ready();
                Invoke("CompareSelection");Ready();
                Console.WriteLine("Manual "+F<Label>("reviewValue").Text);
                Check(F<object>("comparison")!=null,"missing manual background");
                {
                    F<ComboBox>("plotMode").SelectedIndex=2;
                    Invoke("FitComparison");Ready();
                    Invoke("SetBand",7450,8147,false,false);Invoke("FitBand"); Ready();
                    var measured=Field<long[]>(F<object>("analysisSample"),"Counts");
                    Check(measured.Skip(7695).Take(7973-7695).Sum()==324 &&
                        measured.Skip(7695).Take(8147-7695).Sum()==353,"mismatched tail counts");
                    foreach(int edge in new[]{7973,8147})
                    {
                        Invoke("SetBand",7695,edge,false,false);
                        F<Button>("concludeBand").PerformClick();
                        var outcome=F<Label>("reviewValue").Text;
                        Console.WriteLine(outcome);
                        Check(outcome.Contains(edge==7973 ? "324" : "353") &&
                            (edge!=8147 || outcome.Contains("271.66")), "band conclusion");
                    }
                    Shot("03-manual");
                    var report=Doc.GetMethod("ReportSnapshot",All).Invoke(doc,null);
                    Doc.GetMethod("WriteReport",All).Invoke(null,new object[]{report,Path.Combine(dir,"event.html"),CancellationToken.None});
                    Doc.GetMethod("WriteReport",All).Invoke(null,new object[]{report,Path.Combine(dir,"event.csv"),CancellationToken.None});
                }
                Console.WriteLine("PASS snapshot search");
                return;
            }
            if(args.Length>3 && args[3]=="manual155")
            {
                Invoke("SelectRows",154L,154L,true); Ready();
                Invoke("CompareSelection"); Ready();
                Shot("manual155");
                Console.WriteLine(F<Label>("reviewValue").Text+" "+F<Label>("referenceInfo").Text);
                Check(F<Label>("reviewValue").Text.Contains("+0.25%"),"manual 155 rate");
#if EVENT_AUDIT
                Check(F<object>("found")==null,"expected manual comparison before search");
                AuditEvent(doc,dir,Ready,Shot,args[3]);
#endif
                return;
            }
            find.PerformClick();
            Wait(() => F<object>("finding") == null);
            Console.WriteLine(F<Label>("searchSummary").Text);
            var list = F<ListBox>("hitList");
            var found = F<object>("found");
            Check(found != null, "failed search");
            if (args.Length > 3 && args[3] == "research")
            {
                tabs.SelectedIndex = 4;
                Ready();
                CheckResearch(doc,dir);
                return;
            }
            foreach (var part in Field<IEnumerable>(found,"Regimes"))
                Console.WriteLine("Segment {0}-{1}",Field<long>(part,"First")+1, Field<long>(part,"Last")+1);
            int n = list.Items.Count;
            for (int i=0;i<Math.Min(6,n);i++) Console.WriteLine(list.Items[i]);
            if (Path.GetFileName(path) == "v5good.aswf" && args.Length == 3 && F<long>("count")==2)
                Check(Field<long>(found,"Skipped")==1 && Field<long>(found,"Valid")==1, "nominal exposure");
            if (synthetic)
            {
                var filter = F<ComboBox>("filterHits");
                Check(F<Button>("supportingWindows").Enabled == (n > 0) && F<Button>("detail").Enabled == (n > 0),
                    "selected event actions");
                Check(F<Button>("additionalFilters").Enabled == (n > 0) && filter.Enabled == (n > 0), "journal filters");
                if (n > 0)
                {
                    int original = filter.SelectedIndex;
                    filter.SelectedIndex = 2;
                    Check(list.Items.Count == 0 && !F<Button>("supportingWindows").Enabled &&
                        F<Button>("additionalFilters").Enabled && filter.Enabled, "cannot reset an empty filtered list");
                    filter.SelectedIndex = original;
                    Ready();
                    Check(list.Items.Count == n && F<Button>("supportingWindows").Enabled, "filter reset");
                }
                CheckShift(F<object>("calibration"));
                Check(Field<int>(found,"Segments")==2 && Field<long>(found,"Valid")==96, "continuity");
                if (args[0] == "--steady")
                {
                    Check(n == 0, "variable exposure false alarm");
                    var journal = tabs.SelectedTab;
                    typeof(Control).GetMethod("OnKeyDown", All).Invoke(list, new object[] { new KeyEventArgs(Keys.Escape) });
                    Check(tabs.SelectedTab == journal, "Escape left an empty journal without a saved selection");
                    Check(Field<IEnumerable>(found,"Anchors").Cast<object>().All(anchor =>
                        double.IsNaN(Field<double>(anchor,"Center"))), "flat K-40 false anchor");
                    Console.WriteLine("PASS flat spectrum without false K-40 anchor");
                }
                else
                {
                    var p = Field<object>(list.Items[0],"Hit");
                    Check(Field<long>(p,"First")==24 && Field<long>(p,"Last")==39, "pulse bounds");
                    Check(Field<int>(p,"Low") <= 588 && Field<int>(p,"High") >= 588, "pulse band");
                    CheckDriftSelection(doc);
                }
            }
            Check(!list.HorizontalScrollbar && list.DrawMode == DrawMode.OwnerDrawFixed, "wide journal");
            Check(F<Label>("hitPreview").Text.Length > 0 == (n > 0), "missing or stale event counts");
            Shot("02-events");
            if (n > 0)
            {
                if (args.Length > 3)
                {
                    long target = long.Parse(args[3]) - 1;
                    bool located = false;
                    for (int i=0;i<n;i++)
                    {
                        var hit = Field<object>(list.Items[i], "Hit");
                        if (Field<long>(hit,"First") <= target && Field<long>(hit,"Last") >= target)
                        { list.SelectedIndex=i; located = true; break; }
                    }
                    Check(located, "target outside all candidates");
                }
                F<Button>("detail").PerformClick();
                Shot("03-review");
#if EVENT_AUDIT
                if(args.Length>4 && args[4]=="audit")
                {
                    AuditEvent(doc,dir,Ready,Shot,args[3]);
                    return;
                }
#endif
                var pages = F<TabControl>("reviewPages");
                Check(pages.SelectedIndex == 0 && pages.TabCount == 3, "missing event result");
                Check(F<Label>("findingSummary").Text.Length > 0, "missing summary");
                pages.SelectedIndex = 1;
                Shot("20-background");
                pages.SelectedIndex = 2;
                Shot("21-tools");
                pages.SelectedIndex = 0;
                Console.WriteLine(F<Label>("reviewValue").Text + " " + F<Label>("referenceInfo").Text + " " + F<Label>("lineInfo").Text);
                var cmp = F<object>("comparison");
                if (args.Length > 4) Check(cmp != null, "missing comparison");
                if (synthetic)
                {
                    Check(cmp != null && Field<bool>(cmp, "Aligned"), "missing aligned comparison");
                    var measured = F<object>("analysisSample");
                    var background = F<object>("analysisBackground");
                    Check(Field<double>(measured, "Seconds")==24 && Field<double>(background, "Seconds")==48, "live exposure");
                    double kept = Field<double[]>(cmp,"Reference").Sum() + Field<double>(cmp,"LostLow") + Field<double>(cmp,"LostHigh");
                    Check(Math.Abs(kept - Field<long>(background,"Total")) < 0.0001, "conservation");
                    var line = Field<IEnumerable>(cmp,"Lines").Cast<object>().Single(l=>Field<double>(l,"Energy")==1764);
                    Check(Math.Abs(Field<double>(line,"Difference") - 1000)<0.001, "line subtraction");
                    Invoke("PickReference");
                    F<NumericUpDown>("pickFirst").Value = 25;
                    F<NumericUpDown>("pickLast").Value = 40;
                    Invoke("ApplyReference");
                    Check(F<bool>("pickingReference") && ReferenceEquals(cmp,F<object>("comparison")), "accepted overlap");
                    Invoke("CancelPicking");
                    Console.WriteLine("PASS exposure, pulse, conservation, subtraction and overlap");
                    Invoke("FitComparison");Ready();
                    F<ComboBox>("mapDisplay").SelectedIndex=1; Ready();
                    var frame=F<object>("frame");
                    var view=Field<object>(frame,"View");
                    int width=Field<int>(view,"Width"), left=Field<int>(view,"Left"), rightBound=Field<int>(view,"Right");
                    var data=Field<object>(frame,"Data");
                    var bounds=Field<long[]>(data,"Bounds");
                    var values=Field<float[]>(frame,"Display");
                    int x=Enumerable.Range(0,width).Single(j=>left+j*(rightBound-left)/width<=588 && left+(j+1)*(rightBound-left)/width>588);
                    int y=Array.IndexOf(bounds,24L);
                    Check(y>=0 && Math.Abs(values[y*width+x]-1000)<0.001,"signed map sum over grouped channels");
                    var map=(Rectangle)Doc.GetMethod("MapBounds",All).Invoke(doc,null);
                    string hint=(string)Doc.GetMethod("MapHint",All).Invoke(doc,new object[]{
                        new Point(map.Left+(int)((x+0.5)*map.Width/width),map.Top+(int)((y+0.5)*map.Height/(bounds.Length-1))),map});
                    Check(hint.Contains("1000"),"cursor and numerical map differ: "+hint);
                    Console.WriteLine("PASS analytical map and cursor");
                }
                if (cmp != null)
                {
                    if (args.Length > 4)
                    {
                        var study=Field<object>(cmp,"Study");
                        if(study!=null)
                            foreach(string key in new[]{"State","Model","IsMixture","ValidationDeviance","MixtureDeviance","DriftDeviance",
                                "TimePattern","TimeBlocks","TimeSpanGain","SideDifference","SideError","EdgeSensitive","SearchDrift","UnresolvedShape"})
                                Console.WriteLine(key+"="+Field<object>(study,key));
                        Check(args[4] == "mixed" ? Field<bool>(cmp, "Suspect") : Field<bool>(cmp, "Aligned"), "scale state");
                        void CaptureDialog(string method, string name)
                        {
                            using (var timer = new System.Windows.Forms.Timer { Interval = 200 })
                            {
                                bool captured = false;
                                timer.Tick += (s,e) =>
                                {
                                    var window = Application.OpenForms.Cast<Form>().FirstOrDefault(f=>f.Modal);
                                    if (window == null) return;
                                    if(method=="ShowResearch" && Field<bool>(window,"running")) return;
                                    if(method=="ShowStability" && !window.Controls.OfType<DataGridView>().Any(g=>g.Rows.Count>0)) return;
                                    timer.Stop();
                                    CheckAnalysisIcon(window);
                                    if(method=="ShowAudit")
                                        CheckGridBounds(window.Controls.OfType<TabControl>().Single().SelectedTab.Controls.OfType<DataGridView>().Single());
                                    if(method=="ShowStability")
                                    {
                                        var grid = window.Controls.OfType<DataGridView>().Single();
                                        CheckGridBounds(grid);
                                        var previous = F<object>("driftResult");
                                        var calculate = window.Controls.OfType<FlowLayoutPanel>().Single().Controls.OfType<Button>().First();
                                        calculate.PerformClick();
                                        Wait(() => calculate.Enabled);
                                        Check(previous != F<object>("driftResult"), "drift recalculation");
                                        CheckGridBounds(grid);
                                    }
                                    using (var image = new Bitmap(window.Width,window.Height))
                                    {
                                        window.DrawToBitmap(image,new Rectangle(0,0,window.Width,window.Height));
                                        image.Save(Path.Combine(dir,name+".png"));
                                    }
                                    captured = true;
                                    window.Close();
                                };
                                timer.Start();
                                Invoke(method);
                                if(method=="CompareNeighbors") Wait(()=>captured);
                                Check(captured, method);
                            }
                        }
                        CaptureDialog("ShowPeaks", "08-peaks");
                        CaptureDialog("ShowHypotheses","11-hypotheses");
                        CaptureDialog("ShowCalibration","12-scale");
                        CaptureDialog("ShowAudit","13-audit");
                        CaptureDialog("ConfigureStudy","14-settings");
                        CaptureDialog("FilterJournal","15-filter");
                        CaptureDialog("ShowExternal","18-external");
                        CaptureDialog("ShowResearch","16-research");
                        Check(F<object>("researchResult")!=null,"missing decomposition");
                        if(args[4]=="aligned") CaptureDialog("CompareNeighbors","17-sides");
                        if (Field<IEnumerable>(found,"Anchors").Cast<object>().Any(p=>!double.IsNaN(Field<double>(p,"Center"))))
                        {
                            CaptureDialog("ShowStability", "09-stability");
                            CaptureDialog("ShowQuickStability", "19-quick-k40");
                        }
                        else Console.WriteLine("SKIP drift grid, no accepted anchor");
                    }
                    if (F<Button>("lineHistory").Enabled)
                    {
                        using (var timer = new System.Windows.Forms.Timer { Interval = 100 })
                        {
                            int ticks = 0;
                            string caption = F<Button>("lineHistory").Text;
                            bool captured = false;
                            timer.Tick += (s,e) =>
                            {
                                Form dialog = Application.OpenForms.Cast<Form>().FirstOrDefault(f=>f.Text==caption);
                                if (dialog == null) return;
                                var status = dialog.Controls.OfType<Label>().Single(l=>l.Dock==DockStyle.Bottom);
                                if (++ticks < 150 && !status.Text.Any(char.IsDigit)) return;
                                timer.Stop();
                                CheckAnalysisIcon(dialog);
                                // Hover can replace the initial range with any row. Exercise
                                // the last column explicitly without moving the system cursor.
                                var chart=dialog.Controls.Cast<Control>().Single(c=>c.Dock==DockStyle.Fill);
                                typeof(Control).GetMethod("OnMouseMove",All).Invoke(chart,new object[]{
                                    new MouseEventArgs(MouseButtons.None,0,chart.ClientSize.Width-9,1,0)});
                                Console.WriteLine("History " + status.Text);
                                using (var image = new Bitmap(dialog.Width, dialog.Height))
                                {
                                    dialog.DrawToBitmap(image,new Rectangle(0,0,dialog.Width,dialog.Height));
                                    image.Save(Path.Combine(dir,"07-history.png"));
                                }
                                captured = status.Text.Contains((F<long>("Last")+1).ToString());
                                dialog.Close();
                            };
                            timer.Start();
                            F<Button>("lineHistory").PerformClick();
                            Check(captured, "line timeline");
                        }
                    }
                    object report=Doc.GetMethod("ReportSnapshot",All).Invoke(doc,null);
                    string html=Path.Combine(dir,"analysis.html"),csv=Path.Combine(dir,"analysis.csv");
                    void Export(string target,CancellationToken token) =>
                        Doc.GetMethod("WriteReport",All).Invoke(null,new object[]{report,target,token});
                    Export(html,CancellationToken.None); Export(csv,CancellationToken.None);
                    Check(File.ReadAllText(html).Contains("<svg") && File.ReadAllText(csv).Contains(Field<string>(found,"Digest")) &&
                        Field<string>(found,"Digest").Length==64,"report missing input or spectrum");
                    Check(System.Net.WebUtility.HtmlDecode(File.ReadAllText(html)).Contains(F<Label>("findingSummary").Text) &&
                        File.ReadAllText(csv).Contains(F<Label>("findingSummary").Text.Split('\r','\n')[0]), "report missing outcome");
                    Check(File.ReadAllText(csv).Contains("3%") && File.ReadAllText(html).Contains("3%"),
                        "report missing detection reference");
                    long bytes=new FileInfo(html).Length;
                    try { Export(html,new CancellationToken(true)); throw new Exception("cancelled report written"); }
                    catch(TargetInvocationException ex) when(ex.InnerException is OperationCanceledException) { }
                    Check(bytes==new FileInfo(html).Length && Directory.GetFiles(dir,"*.tmp").Length==0,"report cancellation");
                    if(synthetic)
                    {
                        var raw=File.ReadLines(csv).Single(row=>row.Contains("\"588\",\"1764\""));
                        Check(raw.Contains("\"24048\",\"96\"") && raw.Contains("\"1000\""),"raw spectrum in CSV");
                    }
                    Console.WriteLine("PASS report, CSV and cancellation");
                    if(args.Length>4 && args[4]=="aligned")
                    {
                        for(int layer=0;layer<=11;layer++)
                        {
                            F<ComboBox>("mapDisplay").SelectedIndex=layer;
                            Ready();
                            object displayed=F<object>("frame");
                            Check(Field<int>(Field<object>(displayed,"View"),"Layer")==layer,"wrong layer "+layer);
                            var bounds=(Rectangle)Doc.GetMethod("MapBounds",All).Invoke(doc,null);
                            string text=(string)Doc.GetMethod("MapHint",All).Invoke(doc,new object[]{
                                new Point(bounds.Left+bounds.Width/2,bounds.Top+bounds.Height/2),bounds});
                            Check(!string.IsNullOrEmpty(text),"missing map data "+layer);
                            if(layer==7 || layer==10) Shot("map"+layer);
                        }
                        Console.WriteLine("PASS all map quantities");
                    }
                    var lines = F<ListView>("linesView");
                    foreach (ListViewItem line in lines.Items)
                        if (line.Text == "1764") { line.Selected = true; break; }
                    F<ComboBox>("mapMode").SelectedIndex = 1;
                    Shot("04-line");
                    Console.WriteLine(F<Label>("lineInfo").Text);
                    Check(Field<int>(Field<object>(F<object>("frame"),"View"),"Layer") == 1, "difference layer");
                    Check(F<object>("Background") == null, "overwrote user background");
                    Check(lines.Columns.Count == 5, "library column missing");
                    Check(F<Button>("saveEvent").Enabled, "report unavailable");
                    pages.SelectedIndex = 2;
                    var manager = DocumentManager.GetInstance();
                    object[] pair = null;
                    Action<object,object,string,BackgroundMode> transferred = (sample, reference, note, mode) =>
                        pair = new object[] { doc, sample, reference, note, mode };
                    Doc.GetField("OpenComparison",All).SetValue(doc,transferred);
                    var previousProbe = AppUi.Probe;
                    try
                    {
                        if (Field<bool>(cmp, "Aligned"))
                        {
                            AppUi.Probe = (kind,message,title)=>false;
                            F<Button>("openPair").PerformClick();
                            Ready();
                            Check(pair == null,"refusal ignored");
                        }
                        AppUi.Probe = (kind,message,title)=>true;
                        F<Button>("openPair").PerformClick();
                        Ready();
                    }
                    finally { AppUi.Probe = previousProbe; }
                    Check(pair != null && ((string)pair[3]).Contains(Path.GetFileName(path)), "missing pair provenance");
                    if (Field<bool>(cmp,"Aligned")) Check(((string)pair[3]).Contains("×"),"missing scale factor");
                    using (var opened = (DocEnergySpectrum)typeof(DocumentManager).GetMethod("CreateWaterfallPair",All).Invoke(manager, pair))
                    {
                        manager.DocumentList.Remove(opened);
                        var result = opened.ActiveResultData;
                        Check(!result.BackgroundSpectrumFile.Contains(Environment.NewLine),"multiline name");
                        Check(((string)result.SampleInfo.Note).Contains(Path.GetFileName(path)), "missing source");
                        Check(result.EnergySpectrum.TotalPulseCount == Field<long>(pair[1],"Total"),"sample export");
                        Check(result.BackgroundEnergySpectrum.TotalPulseCount == Field<long>(pair[2],"Total"),"background export");
                    }
                    var original=pair;
                    AppUi.Probe=(kind,message,title)=>true;
                    try
                    {
                        Invoke("TransferStudy",1);Ready();
                        Check(pair!=original && pair[2]==null, "sample unexpectedly pinned a reference");
                        using(var single=(DocEnergySpectrum)typeof(DocumentManager).GetMethod("CreateWaterfallPair",All).Invoke(manager,pair))
                        {
                            manager.DocumentList.Remove(single);
                            Check(single.ActiveResultData.BackgroundEnergySpectrum==null,"sample background");
                        }
                        Invoke("TransferStudy",2);Ready();
                        Check(pair[2]!=null && (BackgroundMode)pair[4]==BackgroundMode.Substract,"difference mode");
                    }
                    finally {AppUi.Probe=previousProbe;}
                    Console.WriteLine("PASS sample, difference and separate original spectra");
                }
                pages.SelectedIndex = 0;
                if (args.Length > 5 && args[5] == "library")
                {
                    using (var choose = new System.Windows.Forms.Timer { Interval = 60 })
                    {
                        choose.Tick += (s,e) =>
                        {
                            var window = Application.OpenForms.Cast<Form>().FirstOrDefault(f => f.Modal);
                            if (window == null) return;
                            choose.Stop();
                            var library = window.Controls.OfType<ListBox>().Single();
                            library.SelectedIndex = library.FindString("Co-60 ");
                            window.Controls.OfType<Button>().Single().PerformClick();
                        };
                        choose.Start();
                        F<Button>("reviewNuclide").PerformClick();
                    }
                    Shot("22-co60");
                    var updated = F<ListView>("linesView");
                    foreach (var energy in new[] { "1173", "1332" })
                        Check(updated.Items.Cast<ListViewItem>().Any(item => item.Text == energy &&
                            item.SubItems[1].Text.Contains("Co-60") && updated.ClientRectangle.IntersectsWith(item.Bounds)),
                            "missing or hidden Co-60 transition at " + energy);
                    Check(F<Label>("lineInfo").Text.Contains("Co-60"), "missing candidate");
                    Console.WriteLine("PASS Co-60 library choice");
                }
                right.ClientSize = new Size(326,440);
                Shot("05-narrow");
                Invoke("ReturnToSelection"); Ready();
                Check(F<long>("First")==0 && F<long>("Last")==initialLast,"restore");
            }
            tabs.SelectedIndex = 4;
            var segments = F<ComboBox>("regimes");
            if (segments.Items.Count > 0)
            {
                segments.SelectedIndex = Math.Min(1,segments.Items.Count - 1);
                var part = Field<IList>(found,"Regimes")[segments.SelectedIndex];
                F<Button>("goRegime").PerformClick();
                Shot("10-segment");
                Check(F<long>("First")==Field<long>(part,"First") && F<long>("Last")==Field<long>(part,"Last"),"segment bounds");
                Invoke("ReturnToSelection"); Ready();
            }
            var sd = F<CheckBox>("variability");
            sd.Checked = true;
            Shot("06-sdiq");
            var profile = Field<double[]>(F<object>("frame"),"Profile");
            Check(profile != null && profile.Length > 0,"profile");
            sd.Checked = false;
            find.PerformClick(); find.PerformClick();
            Wait(() => F<object>("finding") == null);
            Check(ReferenceEquals(found,F<object>("found")), "cancel lost results");
            Console.WriteLine("PASS search, SDIQ and cancel");
        }
    }
}
