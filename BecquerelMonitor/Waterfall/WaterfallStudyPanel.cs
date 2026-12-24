using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Windows.Forms;
using static BecquerelMonitor.WaterfallText;
using Scan = BecquerelMonitor.WaterfallSearch;

namespace BecquerelMonitor
{
    internal class WaterfallAnalysisForm : Form
    {
        internal WaterfallAnalysisForm()
        {
            Icon = Properties.Resources.becqmoni;
        }
    }

    internal sealed partial class DocWaterfall
    {
        static readonly string[] ModelKeys = { "StudyLocal", "StudyInitial", "StudyFast", "StudySlow", "StudyGate", "StudyWhole" };
        readonly ComboBox studyModel = Options(ModelKeys);
        SpectrogramSearchSettings SearchDefaults => SpectrogramSettings.Current.Search;
        bool useSeed;
        readonly Label scopeInfo=Caption();
        readonly ComboBox searchKind=Options("AnalysisAny","AnalysisCounts","AnalysisShift","SpectrumShift");
        WaterfallDriftPoint[] driftResult;

        static void ShiftOption(ComboBox box,bool available)
        {
            if(available && box.Items.Count==3) box.Items.Add(Get("SpectrumShift"));
            if(!available && box.Items.Count==4)
            {
                if(box.SelectedIndex==3) box.SelectedIndex=0;
                // SelectionChanged may have refreshed the same list.
                if(box.Items.Count==4) box.Items.RemoveAt(3);
            }
        }

        void ShowScope()
        {
            if(closed || searchScope==null) return;
            bool shifts=studyModel.SelectedIndex==0 && !RecordingNow;
            ShiftOption(searchKind,shifts);
            if(count<=0) return;
            if(activeHit!=null) latestRow.Visible=RecordingNow;
            string range=searchScope.SelectedIndex==1 ? RowSpan(First,Last) : RowSpan(0,count-1);
            if(useSeed && studyModel.SelectedIndex>0) range=RowSpan(First,count-1);
            string info=Format("StudyScopeText",range,count,channels,calibration==null ? Get("StudyNoCal") : Get("AnalysisKeV"));
            if (includeBand.Checked) info+=Environment.NewLine+Format("StudyScopeBand",bandLow,bandHigh-1);
            if (found!=null && found.Blocks.Count>0)
                info+=Environment.NewLine+UTC(found.Blocks[0].Start)+" – "+UTC(found.Blocks.Last().End)+" UTC";
            else if(studyModel.SelectedIndex>0) info+=Environment.NewLine+Format("StudyScopeMin",SearchDefaults.Warmup);
            if(!shifts) info+=Environment.NewLine+Get("ShiftUnavailable");
            scopeInfo.Text=info;
        }

        double[] BlockTrack(int kind)
        {
            var result=Enumerable.Repeat(double.NaN,frame.Height).ToArray();
            if(found==null) return result;
            int k=0;
            var blocks=found.Blocks;
            for(int y=0;y<frame.Height;y++)
            {
                long row=frame.Row(y)+(frame.Row(y+1)-frame.Row(y)-1)/2;
                while(k<blocks.Count && blocks[k].Last<row) k++;
                if(k>=blocks.Count) break;
                var b=blocks[k];
                if(row<b.First) continue;
                if(kind==4 && calibration!=null && !double.IsNaN(b.Center))
                    result[y]=100*(calibration.ChannelToEnergy(b.Center)/1461-1);
                if(kind==5) result[y]=b.Fwhm;
                if(kind==6 && b.Prediction!=null) result[y]=b.Prediction.Expected[found.Groups]/b.Seconds;
            }
            return result;
        }
        static string ModelName(int model) => Get(ModelKeys[model]);
        static string N(double n) => double.IsNaN(n) ? "—" : n.ToString("G7", Inv);
        static string UTC(DateTime t) => t==DateTime.MinValue ? "" : t.ToUniversalTime().ToString("yyyy-MM-dd HH:mm:ss.fff",Inv);
        static string RowSpan(long a, long b) => (a+1).ToString(Inv)+"–"+(b+1).ToString(Inv);

        Scan.Settings StudySettings(bool live)
        {
            var searchDefaults = SearchDefaults;
            int m = studyModel.SelectedIndex;
            if (live && m == 0) studyModel.SelectedIndex = m = 4;
            ShiftOption(searchKind,m==0 && !live);
            return new Scan.Settings
            {
                Live=live, Model=m, Warmup=searchDefaults.Warmup, Restart=searchDefaults.Restart,
                BlockSeconds=searchDefaults.BlockSeconds, FastHours=(double)searchDefaults.FastHours, SlowHours=(double)searchDefaults.SlowHours,
                ConfidencePercent=searchDefaults.ConfidencePercent,
                Threshold=(double)searchDefaults.ThresholdFor(m), DetectionPercent=searchDefaults.DetectionPercent,
                FalseEpisodesPerHour=searchDefaults.FalseEpisodesPerHour, ByCriteria=searchDefaults.ByCriteria && (m==0 || m==4),
                Extended=searchDefaults.Extended, SingleChannels=searchDefaults.SingleChannels,
                Library=nuclideLine.SelectedItem is NuclideDefinition line ? new[] {line.Energy} : Array.Empty<double>(),
                SeedFirst=m>0 && useSeed ? First : -1, SeedLast=m>0 && useSeed ? Last : -1
            };
        }

        static string StudyHash(SourceStamp source, CancellationToken token)
        {
            using (var stream = new FileStream(source.Source,FileMode.Open,FileAccess.Read, FileShare.ReadWrite|FileShare.Delete,
                65536,FileOptions.SequentialScan))
            using (var sha=SHA256.Create())
            {
                long remaining=source.Size;
                var buffer=new byte[131072];
                while (remaining>0)
                {
                    token.ThrowIfCancellationRequested();
                    int n=stream.Read(buffer,0,(int)Math.Min(buffer.Length,remaining));
                    if(n==0) throw new EndOfStreamException(Get("Replaced"));
                    sha.TransformBlock(buffer,0,n,buffer,0);
                    remaining-=n;
                }
                sha.TransformFinalBlock(buffer,0,0);
                return BitConverter.ToString(sha.Hash).Replace("-","").ToLowerInvariant();
            }
        }

        static string ArchiveWindowNote(Scan.Result r, Scan.Hit h)
        {
            if (r?.Settings == null || r.Settings.Model != 0 || (h != null && h.Model != 0)) return "";
            string note = Get("StudyArchiveWindow");
            if (h == null)
            {
                if (r.Rises.Count > 0) note += " " + Format("CpsRiseCount",r.Rises.Count);
                var overview = r.Overview;
                if (overview != null && !overview.Available) note += " " + Get("CpsInsufficient");
                if (overview != null && overview.Limited)
                {
                    var steps = new List<string>();
                    if (overview.HourlyLimited) steps.Add("1");
                    if (overview.DailyLimited) steps.Add("24");
                    if (overview.WeeklyLimited) steps.Add("168");
                    note += " " + Format("CpsLimit",string.Join(", ",steps));
                }
                if (overview?.PoissonFallback == true) note += " " + Get("CpsFallback");
                if (r.SessionChanges > 0) note += " " + Format("StudySessionCount", r.SessionChanges);
            }
            else if (r.SessionChanges > 0 || r.Pauses.Count > 0)
            {
                // RecordGap coalesces consecutive breaks. Each row in a run starts a new session.
                foreach (long row in new[] { h.SearchLeft, h.SearchRight + 1 })
                {
                    bool session = r.Gaps.Any(g => g.Reason == "StudySessionBreak" && g.First <= row && row <= g.Last);
                    if (r.Pauses.TryGetValue(row, out double pause))
                        note += Environment.NewLine + Format(session ? "StudySessionPause" : "StudyPauseEdge", row, row + 1, pause);
                    else if (session)
                        note += Environment.NewLine + Format("StudySessionEdge", row, row + 1);
                }
            }
            return note;
        }

        static string ArchiveWindowDetails(Scan.Result r, Scan.Hit h)
        {
            if (h == null || h.StepHours > 0) return "";
            if (h.ShiftOnly) return ShiftText(h);
            string note = ArchiveWindowNote(r, h);
            if (note.Length == 0) return "";
            // The later review can trim or replace the reference. Reconstruct the
            // original comparison from the search bounds, not Before/After.
            var reference = new List<string>();
            if (h.SearchLeft < h.First) reference.Add(RowSpan(h.SearchLeft, h.First - 1));
            if (h.Last < h.SearchRight) reference.Add(RowSpan(h.Last + 1, h.SearchRight));
            if (reference.Count == 0) return note;
            return Format("StudyStrongest", RowSpan(h.First, h.Last), string.Join(", ", reference)) +
                Environment.NewLine + note;
        }

        string StudySummary(Scan.Result r)
        {
            string s = ModelName(r.Settings.Model) + " · " +
                Format("AnalysisCoverage", searched, r.Valid, r.Skipped, r.Segments, r.EventCount);
            if (r.Settings.Model == 0) s += Environment.NewLine + ArchiveWindowNote(r, null);
            if(r.Settings.Model>0) s+=Environment.NewLine+Get("ShiftUnavailable");
            else if(!r.ShiftCompared) s+=Environment.NewLine+Get("ShiftNoComparison");
            if(r.Settings.Model>0) s += Environment.NewLine+Format("StudySummary",r.Trained,r.TrainingTime/3600,r.Ready,r.ReadyTime/3600,r.Rejected,r.Pending);
            if(r.Settings.Model>0 && r.Ready==0) s+=Environment.NewLine+Get("StudyStillCold");
            long windows = r.Hits.Sum(h => (long)h.Support.Count);
            if (windows > 0) s += Environment.NewLine + Format("StudyMergedWindows", windows);
            if(r.InitialUnstable) s += Environment.NewLine+Get("StudyUnstable");
            if(r.Limited) s += Environment.NewLine+Get("StudyPartial");
            return s;
        }

        static Form StudyDialog(string key,int w=880,int h=520) => new WaterfallAnalysisForm
        {
            Text=Get(key), StartPosition=FormStartPosition.CenterParent, ShowInTaskbar=false,
            ClientSize=new Size(w,h), MinimumSize=new Size(Math.Min(500,w),Math.Min(340,h)),
            AutoScaleMode=AutoScaleMode.Font, MinimizeBox=false
        };

        // All documents live on the UI thread. The event is detached on Dispose.
        static event Action SearchPreferencesChanged;

        void LoadSearchPreferences()
        {
            if (closed) return;
            int model = SpectrogramSettings.Current.Search.Model;
            studyModel.SelectedIndex = RecordingNow && model == 0 ? 4 : model;
            ShowScope();
            if (found != null) searchSummary.Text = Get("PreviousAnalysis");
        }

        static void SaveSearchPreferences(SpectrogramSearchSettings settings)
        {
            SpectrogramSettings.Current.Search = settings;
            GlobalConfigManager.GetInstance().SaveConfigFile();
            SearchPreferencesChanged?.Invoke();
        }

        void ConfigureStudy() => EditStudySettings(RecordingNow);

        void EditStudySettings(bool live)
        {
            using (var dialog = StudyDialog("StudyConfigure", 620, 550))
            {
                var s = SpectrogramSettings.Current.Search.Copy();
                bool resetModel = false;
                var models = Options(ModelKeys);
                models.Name = "model";
                models.SelectedIndex = live && studyModel.SelectedIndex == 0 ? 4 : studyModel.SelectedIndex;
                var automatic = Check("StudyByCriteria", s.ByCriteria);
                automatic.Name = "automatic";
                NumericUpDown Field(string name, string label, decimal value, decimal min, decimal max, int digits = 1)
                {
                    var n = Adjust(value, min, max, digits);
                    n.Name = name;
                    n.AccessibleName = Get(label);
                    // Match the F-format used by InvariantNumericUpDown on .NET Framework.
                    n.ValueChanged += (sender, e) =>
                    {
                        decimal rounded = decimal.Round(n.Value, digits, MidpointRounding.AwayFromZero);
                        if (n.Value != rounded) n.Value = rounded;
                    };
                    return n;
                }
                var detection = Field("detection", "StudyDetection", s.DetectionPercent, 1, 100, 0);
                var rate = Field("rate", "StudyFalseRate", s.FalseEpisodesPerHour, 0.001m, 100, 3);
                var confidence = Field("confidence", "StudyConfidence", s.ConfidencePercent, 0.1m, 99.9m);
                var archive = Field("archive", "StudyArchiveThreshold", s.ArchiveThreshold, 2, 20);
                var gated = Field("gated", "StudyGatedThreshold", s.GatedThreshold, 2, 20);
                var other = Field("other", "StudyOtherThreshold", s.OtherThreshold, 2, 20);
                var block = Field("block", "StudySeconds", s.BlockSeconds, 60, 86400, 0);
                var fast = Field("fast", "StudyTau", s.FastHours, 0.1m, 720);
                var slow = Field("slow", "StudyTau", s.SlowHours, 0.1m, 720);
                var warm = Field("warm", "StudyTrain", s.Warmup, 1, 10000, 0);
                var restart = Field("restart", "StudyTrain", s.Restart, 1, 10000, 0);
                var extra = Check("StudyExtra", s.Extended);
                var singles = Check("StudyChannels", s.SingleChannels);
                var seed = Check("StudyLocalSeed", useSeed);
                extra.Name = "extended";
                singles.Name = "single";
                seed.Name = "seed";
                var message = Caption();
                message.Name = "advice";
                var apply = ButtonFor("StudyOK");
                apply.Name = "apply";
                apply.DialogResult = DialogResult.OK;
                var cancel = ButtonFor("StudyCancel");
                cancel.DialogResult = DialogResult.Cancel;
                var reset = ButtonFor("StudyDefaults");
                reset.Name = "defaults";
                dialog.AcceptButton = apply;
                dialog.CancelButton = cancel;

                var tabs = new TabControl { Dock = DockStyle.Fill };
                TableLayoutPanel PageFor(string key)
                {
                    var page = new TabPage(Get(key)) { AutoScroll = true, Padding = new Padding(6) };
                    var table = Section();
                    page.Controls.Add(table);
                    tabs.TabPages.Add(page);
                    return table;
                }
                var criteria = PageFor("StudyCriteria");
                Line(criteria, LabelFor("StudyReferenceSignal"));
                Line(criteria, LabelFor("StudyDetection"), detection);
                Line(criteria, LabelFor("StudyFalseRate"), rate);
                Line(criteria, automatic);
                Line(criteria, LabelFor("StudyArchiveThreshold"), archive);
                Line(criteria, LabelFor("StudyGatedThreshold"), gated);
                Line(criteria, LabelFor("StudyOtherThreshold"), other);
                Line(criteria, LabelFor("StudyConfidence"), confidence);
                Line(criteria, message);
                Line(criteria, LabelFor("StudyCriteriaNote"));
                Line(criteria, LabelFor("StudyReferenceResult"));
                var parameters = PageFor("StudyParameters");
                Line(parameters, LabelFor("StudySeconds"), block);
                Line(parameters, LabelFor("StudyTrain"), Actions(warm, restart));
                Line(parameters, LabelFor("StudyTau"), Actions(fast, slow));
                Line(parameters, seed);
                Line(parameters, extra);
                Line(parameters, singles);
                Line(parameters, LabelFor("StudySchedule"));
                Line(parameters, LabelFor("StudySettingsNote"));
                var header = Section();
                Line(header, LabelFor("StudyGlobalNote"));
                Line(header, LabelFor("StudyMode"), models);
                var buttons = Actions(reset, apply, cancel);
                buttons.Dock = DockStyle.Bottom;
                dialog.Padding = new Padding(8);
                dialog.Controls.Add(tabs);
                dialog.Controls.Add(header);
                dialog.Controls.Add(buttons);

                void Update()
                {
                    bool predictive = models.SelectedIndex > 0;
                    seed.Enabled = warm.Enabled = restart.Enabled = block.Enabled = fast.Enabled = slow.Enabled = predictive;
                    confidence.Enabled = !predictive || singles.Checked;
                    archive.Enabled = gated.Enabled = !automatic.Checked;
                    var a = SpectrogramSearchSettings.Recommend(0, (int)detection.Value, rate.Value);
                    var g = SpectrogramSearchSettings.Recommend(4, (int)detection.Value, rate.Value);
                    bool matched = a.HasValue && g.HasValue;
                    if (automatic.Checked && matched)
                    {
                        archive.Value = a.Value;
                        gated.Value = g.Value;
                    }
                    apply.Enabled = (!automatic.Checked || matched) && (!live || predictive);
                    bool custom = models.SelectedIndex != 0 && models.SelectedIndex != 4 ||
                        extra.Checked || singles.Checked || includeBand.Checked ||
                        predictive && (seed.Checked || warm.Value != 60 || restart.Value != 30 ||
                            fast.Value != 1 || slow.Value != 20 || block.Value != 60);
                    message.Text = live && !predictive ? Get("StudyLiveOnly") :
                        !matched ? Get("StudyUnmatched") :
                        custom ? Get("StudyOffGrid") :
                        Format("StudyRecommended", a.Value, g.Value);
                    message.ForeColor = apply.Enabled ? SystemColors.ControlText : SystemColors.HotTrack;
                }
                foreach (var n in new[] { detection, rate, block, warm, restart, fast, slow })
                    n.ValueChanged += (sender, e) => Update();
                foreach (var box in new[] { automatic, extra, singles, seed })
                    box.CheckedChanged += (sender, e) => Update();
                models.SelectedIndexChanged += (sender, e) => { resetModel = false; Update(); };
                reset.Click += (sender, e) =>
                {
                    var defaults = new SpectrogramSearchSettings();
                    models.SelectedIndex = live ? 4 : defaults.Model;
                    resetModel = true;
                    confidence.Value = defaults.ConfidencePercent;
                    detection.Value = defaults.DetectionPercent;
                    rate.Value = defaults.FalseEpisodesPerHour;
                    automatic.Checked = defaults.ByCriteria;
                    other.Value = defaults.OtherThreshold;
                    block.Value = defaults.BlockSeconds;
                    fast.Value = defaults.FastHours;
                    slow.Value = defaults.SlowHours;
                    warm.Value = defaults.Warmup;
                    restart.Value = defaults.Restart;
                    extra.Checked = singles.Checked = seed.Checked = false;
                    Update();
                };
                Update();
                if (dialog.ShowDialog(this) != DialogResult.OK || closed || !apply.Enabled) return;
                // The live fallback to model 4 must not change the default for archives.
                if (resetModel) s.Model = 0;
                else if (!live || s.Model != 0 || models.SelectedIndex != 4) s.Model = models.SelectedIndex;
                useSeed = seed.Checked;
                s.ByCriteria = automatic.Checked;
                s.ConfidencePercent = confidence.Value;
                s.DetectionPercent = (int)detection.Value;
                s.FalseEpisodesPerHour = rate.Value;
                s.ArchiveThreshold = archive.Value;
                s.GatedThreshold = gated.Value;
                s.OtherThreshold = other.Value;
                s.BlockSeconds = (int)block.Value;
                s.Warmup = (int)warm.Value;
                s.Restart = (int)restart.Value;
                s.FastHours = fast.Value;
                s.SlowHours = slow.Value;
                s.Extended = extra.Checked;
                s.SingleChannels = singles.Checked;
                SaveSearchPreferences(s);
            }
        }

        // Framework 4.8 walks adjacent rows recursively for offscreen accessibility
        // bounds. UI Automation can request these for every cell on the UI thread.
        sealed class AnalysisRow : DataGridViewRow
        {
            protected override AccessibleObject CreateAccessibilityInstance() => new RowAccessible(this);

            sealed class RowAccessible : DataGridViewRowAccessibleObject
            {
                readonly AnalysisRow row;
                internal RowAccessible(AnalysisRow row) : base(row) { this.row = row; }

                public override Rectangle Bounds
                {
                    get
                    {
                        var grid = row.DataGridView;
                        if (grid == null || !grid.IsHandleCreated || row.Index < 0 || !row.Displayed)
                            return Rectangle.Empty;
                        var bounds = grid.GetRowDisplayRectangle(row.Index, true);
                        return bounds.IsEmpty ? Rectangle.Empty : grid.RectangleToScreen(bounds);
                    }
                }
            }
        }

        static DataGridViewColumn AnalysisColumn(string name, string title)
        {
            return new DataGridViewTextBoxColumn
            {
                Name = name, HeaderText = title, SortMode = DataGridViewColumnSortMode.NotSortable,
                CellTemplate = new AnalysisTextCell()
            };
        }

        sealed class AnalysisTextCell : DataGridViewTextBoxCell
        {
            protected override AccessibleObject CreateAccessibilityInstance() => new CellAccessible(this);

            sealed class CellAccessible : DataGridViewTextBoxCellAccessibleObject
            {
                readonly AnalysisTextCell cell;
                internal CellAccessible(AnalysisTextCell cell) : base(cell) { this.cell = cell; }

                public override Rectangle Bounds
                {
                    get
                    {
                        var grid = cell.DataGridView;
                        if (grid == null || !grid.IsHandleCreated || cell.RowIndex < 0 || cell.ColumnIndex < 0 || !cell.Displayed)
                            return Rectangle.Empty;
                        var bounds = grid.GetCellDisplayRectangle(cell.ColumnIndex, cell.RowIndex, true);
                        return bounds.IsEmpty ? Rectangle.Empty : grid.RectangleToScreen(bounds);
                    }
                }
            }
        }

        sealed class StudyTable
        {
            internal readonly string Title;
            internal readonly string[] Columns;
            internal readonly List<string[]> Rows = new List<string[]>();
            internal Scan.Hit[] RiseItems;
            internal readonly List<long[]> Source = new List<long[]>();
            internal StudyTable(string title,params string[] columns) { Title=title; Columns=columns; }
            internal void Add(long first,long last,params object[] fields)
            {
                Rows.Add(fields.Select(v=>v is double x ? (double.IsNaN(x) ? "—" : x.ToString("R",Inv)) : Convert.ToString(v,Inv)).ToArray());
                Source.Add(new[] {first,last});
            }
            internal DataGridView Grid()
            {
                var grid=new DataGridView { RowTemplate=new AnalysisRow(), Dock=DockStyle.Fill, AllowUserToAddRows=false,AllowUserToDeleteRows=false,
                    RowHeadersVisible=false,ReadOnly=true,MultiSelect=false,VirtualMode=true,SelectionMode=DataGridViewSelectionMode.FullRowSelect,
                    BackgroundColor=SystemColors.Window, BorderStyle=BorderStyle.None,AutoSizeColumnsMode=DataGridViewAutoSizeColumnsMode.DisplayedCells };
                for(int i=0;i<Columns.Length;i++)
                {
                    grid.Columns.Add(AnalysisColumn("C"+i.ToString(Inv),Columns[i]));
                    grid.Columns[i].MinimumWidth=68;
                }
                grid.CellValueNeeded+=(s,e)=> { if(e.RowIndex>=0 && e.RowIndex<Rows.Count && e.ColumnIndex>=0 &&
                    e.ColumnIndex<Rows[e.RowIndex].Length)
                    {
                        var text=Rows[e.RowIndex][e.ColumnIndex];
                        e.Value=text!=null && text.Length>10 && double.TryParse(text,NumberStyles.Float,Inv,out double number) ? N(number) : text;
                    } };
                if(Columns.Length==3 && Columns[2]==Get("StudyCaution"))
                {
                    grid.AutoSizeColumnsMode=DataGridViewAutoSizeColumnsMode.Fill;
                    grid.Columns[0].FillWeight=23; grid.Columns[1].FillWeight=36; grid.Columns[2].FillWeight=41;
                    grid.DefaultCellStyle.WrapMode=DataGridViewTriState.True;
                    grid.AutoSizeRowsMode=DataGridViewAutoSizeRowsMode.DisplayedCells;
                }
                grid.RowCount=Rows.Count;
                return grid;
            }
        }

        void Tables(string title,string summary,params StudyTable[] tables)
        {
            using (var dialog=StudyDialog(title,960,540))
            {
                var pages=new TabControl { Dock=DockStyle.Fill };
                var info=new TextBox { ReadOnly=true,Multiline=true, Text=summary,Dock=DockStyle.Top,Height=100,
                    ScrollBars=ScrollBars.Vertical, BackColor=SystemColors.Window };
                dialog.Controls.Add(pages); dialog.Controls.Add(info);
                var snapshot=found;
                foreach(var table in tables)
                {
                    var tab=new TabPage(table.Title);
                    var grid=table.Grid();
                    grid.CellDoubleClick+=(s,e)=>
                    {
                        if(e.RowIndex<0 || table.Source[e.RowIndex][0]<0) return;
                        dialog.Tag = table.RiseItems == null ? (object)table.Source[e.RowIndex] : table.RiseItems[e.RowIndex];
                        dialog.Close();
                    };
                    tab.Controls.Add(grid);pages.TabPages.Add(tab);
                }
                dialog.ShowDialog(this);
                if (closed || snapshot != found) return;
                if (dialog.Tag is Scan.Hit rise && rise.Last < count)
                {
                    // Select the actual candidate, including when the journal was filtered.
                    if (!hitList.Items.Cast<HitItem>().Any(x => x.Hit == rise))
                    {
                        hitFilter = null;
                        updatingReview = true;
                        filterHits.SelectedIndex = 0;
                        updatingReview = false;
                        FillHits();
                    }
                    var item = hitList.Items.Cast<HitItem>().FirstOrDefault(x => x.Hit == rise);
                    if (item == null) return;
                    Tools.SelectedTab = eventPage;
                    ShowJournal(false);
                    hitList.SelectedItem = item;
                    ShowHit();
                    return;
                }
                if(dialog.Tag is long[] rows && rows[1]<count)
                {
                    SaveReview(); SelectRows(rows[0],rows[1]); FitRows();
                }
            }
        }

        static StudyTable[] AuditTables(Scan.Result r)
        {
            var forecast = new StudyTable(Get("StudyProfile"),Get("StudyRows"),"UTC",Get("StudyExposure"),
                Get("Cps"),ModelName(1),ModelName(2),ModelName(3),ModelName(4),ModelName(5),"°C","K-40","FWHM");
            var shape = new StudyTable(Get("StudyAlerts"),Get("StudyRows"),"L₁","Hellinger","Jensen–Shannon","D",
                "X = 0, μ ≥ 10","X > μ + 5√μ","X > 0, μ = 0",Get("StudyWhole"),Get("StudyUnsupportedBands"));
            foreach(var b in r.Blocks)
            {
                var f=b.Prediction;
                var label=RowSpan(b.First,b.Last);
                forecast.Add(b.First,b.Last,label,UTC(b.End),b.Seconds,b.Counts[r.Groups]/b.Seconds,
                    f==null ? (r.Settings.Model==0 ? "—" : Get("StudyCold")) : N(f.Fixed), f?.Fast, f?.Slow, f?.Gated, f?.Whole,
                    b.Temperature,b.Center,b.Fwhm);
                if(f!=null)
                {
                    var unsupported=Enumerable.Range(0,r.Groups).Where(i=>b.Counts[i]>0 && f.Expected[i]==0)
                        .Select(i=>Format("AnalysisChannels",(int)Math.Ceiling((double)i*r.Channels/r.Groups),
                            (int)Math.Ceiling((i+1.0)*r.Channels/r.Groups)-1)+" ×"+N(b.Counts[i]));
                    shape.Add(b.First,b.Last,label,f.L1,f.Hellinger,f.JensenShannon,f.Deviance,f.Empty,f.Surplus,f.Unsupported,
                        f.Rejected ? "×" : "✓",string.Join(", ",unsupported));
                }
            }
            var gaps=new StudyTable(Get("StudyAudit"),Get("StudyRows"),Get("StudyQuality"));
            foreach(var g in r.Gaps) gaps.Add(g.First,g.Last,RowSpan(g.First,g.Last),Get(g.Reason));
            var parts=new StudyTable(Get("AnalysisRegimes"),Get("StudyRows"),Get("Cps"));
            foreach(var p in r.Regimes) parts.Add(p.First,p.Last,RowSpan(p.First,p.Last),p.Rate);
            if (r.Rises.Count > 0) return new[] { forecast,shape,gaps,parts,RiseTable(r.Rises) };
            return new[] { forecast,shape,gaps,parts };
        }

        static StudyTable RiseTable(IEnumerable<Scan.Hit> rises)
        {
            var table = new StudyTable(Get("CpsRise"), "UTC start", "UTC end", Get("StudyRows"), Get("CpsStep"),
                Get("StudyExposure"), Get("Cps"), Get("CpsReference"), Get("CpsPrevious"), Get("CpsRestarts"),Get("SpectrumShift"));
            table.RiseItems = rises.ToArray();
            foreach (var h in table.RiseItems)
                table.Add(h.First,h.Last,UTC(h.Start),UTC(h.End),RowSpan(h.First,h.Last),h.StepHours,
                    h.Exposure,N(h.Observed/h.Exposure),RowSpan(h.SearchLeft,h.First-1),
                    N(h.ReferenceCounts/h.ReferenceSeconds),h.Restarts,h.SpectrumShift ? ShiftText(h) : "");
            return table;
        }

        void ShowAudit()
        {
            if(found==null) {searchSummary.Text=Get("StudyChoose");return;}
            Tables("StudyReview",StudySummary(found)+Environment.NewLine+Format("StudyStats",found.Tests,
                found.Settings.Threshold,found.Channels,found.Groups)+Environment.NewLine+Get("StudyEstimate"),AuditTables(found));
        }

        static string SearchEvidence(Scan.Result r, Scan.Hit h)
        {
            string text=Format("StudyOriginal",ModelName(h.Model),h.SearchLeft+1,h.SearchRight+1,
                h.Exposure,h.ReferenceSeconds,h.Observed,h.Expected);
            if(h.ShiftOnly) return ArchiveWindowDetails(r,h);
            if(h.SpectrumShift) text+=Environment.NewLine+ShiftText(h);
            if (h.Model == 0) text += Environment.NewLine + ArchiveWindowDetails(r, h);
            if(h.Expected==0 && h.Observed>0) text+=Environment.NewLine+Get("StudyUnsupported");
            if(h.Model!=0) text+=Environment.NewLine+Get("StudyForecastOnly");
            string confidence = WaterfallConfidence.Describe(r,h);
            if (!string.IsNullOrEmpty(confidence)) text += Environment.NewLine + confidence;
            else if(!double.IsNaN(h.LocalP))
                text+=Environment.NewLine+Format("StudyTest",N(h.LocalP),N(Math.Min(1,r.Tests*h.LocalP)),r.Tests);
            return text;
        }

        void ShowWindows()
        {
            if(found==null || !(hitList.SelectedItem is HitItem item)) return;
            var h=item.Hit;
            if(h.ShiftOnly)
            {
                int index=found.Shifts.IndexOf(h);
                if(index<0) return;
                Tables("StudyWindows",SearchEvidence(found,h),
                    EpisodeMeasurements(found.Hits.Count+index+1,h));
                return;
            }
            if (h.StepHours > 0)
            {
                Tables("CpsRise", RiseText(h) + Environment.NewLine + Get("CpsRiseHint"), RiseTable(new[] { h }));
                return;
            }
            var table=new StudyTable(Get("StudyWindows"),Get("StudyRows"),Get("StudyExposure"),Get("Band"),Get("StudyCounts"),
                Get("StudyExpected"),"√D",Get("StudyMode"),Get("StudyRows")+" ±");
            string Band(int a,int b)=>a<0 ? Get("AnalysisTotal") : Format("AnalysisChannels",a,b);
            table.Add(h.First,h.Last,RowSpan(h.First,h.Last),h.Exposure,Band(h.Low,h.High),h.Observed,h.Expected,h.Score,
                Get(h.ShiftOnly ? "SpectrumShift" : h.Shape ? "AnalysisByShape":"AnalysisByTime"),RowSpan(h.SearchLeft,h.SearchRight));
            foreach(var e in h.Support) table.Add(e.First,e.Last,RowSpan(e.First,e.Last),e.Seconds,Band(e.Low,e.High),
                e.Observed,e.Expected,Math.Sign(e.Observed-e.Expected)*Math.Abs(e.Score),Get(e.Shape?"AnalysisByShape":"AnalysisByTime"),RowSpan(e.Left,e.Right));
            Tables("StudyWindows",SearchEvidence(found,h),table);
        }

        static string TransformLabel(WaterfallComparison pair)
        {
            var s=pair.Study;
            if(s==null || !s.CanAlign) return Get("FlowRaw");
            return "c′ = "+N(s.Offset)+" + c ×"+N(s.Gain);
        }

        static string ScaleReason(WaterfallComparison pair)
        {
            var s=pair.Study;
            if(s==null) return Get("StudyNoCal");
            if(s.SearchDrift) return Get("ScaleSearch");
            if(s.SidesDisagree) return Get("ScaleSides");
            if(s.WidthChange) return Get("ScaleWidth");
            if(s.ProfileWidth && !s.Suspect) return Get("ScaleProfileWidth");
            if(s.Suspect) return Get(s.CenterMismatch?"ScaleIncompatible":"ScaleShapeChanged");
            if(s.UnresolvedShape || s.Limited) return Get("ScaleUnresolved");
            if(!s.CanAlign) return Get("ScaleInsufficient");
            if(s.OffCenter) return Get("ScaleOffCenter");
            if(s.SingleAnchor) return Get("StudyAnchorOne");
            return Get(s.State==WaterfallCalibrationStudy.Decision.Stable?"ScaleStable":"ScaleCompensable");
        }

        static string ModelScores(WaterfallCalibrationStudy.Result s)
        {
            if(double.IsNaN(s.ValidationDeviance)) return Get("StudyWeak");
            var text=Format("ScaleScores",N(s.ValidationDeviance),N(s.DriftDeviance),N(s.MixtureDeviance));
            if(s.IsMixture) return text+" "+Get("StudyMixWarning");
            if(s.Model==WaterfallCalibrationStudy.ResponseModel.Continuous) return text+" "+Get("ScaleContinuous");
            return text+(s.AmbiguousShape?" "+Get("ScaleAmbiguous"):"");
        }

        static string ScaleSummary(WaterfallComparison pair)
        {
            var s=pair.Study;
            if(s==null) return Get("StudyNoCal");
            var lines=new List<string> { ScaleReason(pair)+" "+Get(pair.Aligned?"AnalysisCorrected":"AnalysisUncorrected") };
            if(s.CanAlign) lines.Add(TransformLabel(pair)+"   u(g) = "+N(s.GainError));
            if(s.Limited) lines.Add(Get("ScaleLimited"));
            lines.Add(Format("ScaleTimeline",N(s.TimeEnergy),s.TimeBlocks,s.Timeline.Count,
                Format("Trend"+s.TimePattern,N(100*s.TimeSpanGain))));
            if(!double.IsNaN(s.SideDifference)) lines.Add(Format("ScaleOffsetCheck",N(s.SideDifference),N(s.SideError)));
            lines.Add(Format("EdgeRates",Get("Edge"+s.Edge),N(s.EdgeSample),N(s.EdgeReference))+
                (s.OverflowLike && s.Edge!=WaterfallCalibrationStudy.EdgeRole.Overflow?" "+Get("EdgeWarning"):""));
            if(s.EdgeSensitive) lines.Add(Get("EdgeEffect"));
            lines.Add(ModelScores(s));
            if(s.IsMixture || s.AmbiguousShape)
                lines.Add(Format("ScaleMixFit",N(s.MixtureBase),N(s.MixtureGain),N(s.MixtureFraction)));
            if(!double.IsNaN(s.AddedLineChannel))
                lines.Add(Format("StudyMixLine",N(s.AddedLineChannel),N(s.AddedLineCounts)));
            return string.Join(Environment.NewLine,lines);
        }

        static StudyTable TimeTable(WaterfallComparison pair)
        {
            var t=new StudyTable(Get("ScaleTime"),Get("ScaleTimeStart"),"s",Get("AnalysisKeV"),
                Get("DriftChannel"),"u(c)",Get("ScaleEdge")+" · "+Get("Cps"));
            if(pair.Study!=null)
                foreach(var p in pair.Study.Timeline)
                    t.Add(-1,-1,p.Midpoint-p.Seconds/2,p.Seconds,pair.Study.TimeEnergy,p.Center,p.Error,p.EdgeRate);
            return t;
        }

        static StudyTable PeakTable(WaterfallComparison pair)
        {
            var table=new StudyTable(Get("StudyScales"),Get("AnalysisKeV"),Get("StudyAnchorRole"),
                Get("AnalysisSample")+" · "+Get("StudyPeakLabel"),"FWHM", Get("Background")+" · "+Get("StudyPeakLabel"),
                "FWHM","Δ c",Get("ScaleWidthQuality"));
            string WithError(double value,double error)=>double.IsNaN(value)||double.IsNaN(error)?"—":N(value)+" ± "+N(error);
            if(pair.Study!=null)
                foreach(var p in pair.Study.Peaks)
                    table.Add(-1,-1,p.Energy,Get(!p.Accepted ? "StudyAnchorWeak":p.Validation ? "StudyAnchorTest":"StudyAnchorFit"),
                        WithError(p.SampleCenter,p.SampleError),WithError(p.SampleFwhm,p.SampleWidthError),
                        WithError(p.BackgroundCenter,p.BackgroundError),WithError(p.BackgroundFwhm,p.BackgroundWidthError),
                        p.Accepted?p.SampleCenter-p.BackgroundCenter:double.NaN,
                        Get(!p.WidthUsable || double.IsNaN(pair.Study.GainError) ? "StudyWeak" :
                            p.WidthChanged ? "ScaleWidthDifferent" : "ScaleWidthOk"));
            return table;
        }

        void ShowCalibration()
        {
            var pair=comparison;
            if(pair==null) { reviewValue.Text=Get("StudyInspect");return; }
            using(var dialog=StudyDialog("StudyScales",1100,680))
            {
                var footer=Section();
                footer.Dock=DockStyle.Bottom;
                var anchors=new TextBox {Text=choice.Anchors==null ? "" : string.Join(" ",choice.Anchors.Select(N))};
                var label=LabelFor("StudyTune");
                var enabled=Check("AnalysisAlign",choice.Align);
                var apply=ButtonFor("StudyOK");
                Line(footer,LabelFor("FlowFileHint"));
                Line(footer,label);
                Line(footer,anchors);
                var edge=Options("EdgeUnknown","EdgeRegular","EdgeOverflow");
                edge.SelectedIndex=(int)choice.Edge;
                Line(footer,LabelFor("ScaleEdge"),edge);
                Line(footer,enabled,apply);
                var info=new TextBox { Text=ScaleSummary(pair),Multiline=true,ReadOnly=true,ScrollBars=ScrollBars.Vertical,
                    BackColor=SystemColors.Window,Height=158,Dock=DockStyle.Top };
                var pages=new TabControl {Dock=DockStyle.Fill};
                foreach(var table in new[]{PeakTable(pair),TimeTable(pair)})
                {
                    var tab=new TabPage(table.Title);
                    tab.Controls.Add(table.Grid());
                    pages.TabPages.Add(tab);
                }
                dialog.Controls.Add(pages); dialog.Controls.Add(info);dialog.Controls.Add(footer);
                double[] values=null;
                apply.Click+=(sender,e)=>
                {
                    var items=anchors.Text.Split(new[] { ' ', ',', ';', '\t' },StringSplitOptions.RemoveEmptyEntries);
                    values=items.Length==0 ? null : new double[items.Length];
                    for(int i=0;i<items.Length;i++)
                        if(!double.TryParse(items[i],NumberStyles.Float,Inv,out values[i]) || !(values[i]>0) ||
                            double.IsInfinity(values[i]) || items.Length>32)
                        { label.Text=Get("StudyInvalid"); return; }
                    dialog.DialogResult=DialogResult.OK;
                };
                if(dialog.ShowDialog(this)!=DialogResult.OK || comparison!=pair || closed) return;
                choice.Anchors=values; choice.Align=enabled.Checked;
                choice.Edge=(WaterfallCalibrationStudy.EdgeRole)edge.SelectedIndex;
                SetReference();
            }
        }
    }
}
