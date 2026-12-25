using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using static BecquerelMonitor.WaterfallText;
using Hit = BecquerelMonitor.WaterfallSearch.Hit;

namespace BecquerelMonitor
{
    internal sealed partial class DocWaterfall
    {
        sealed class Interval
        {
            internal long First, Last;
            internal Interval(long first, long last) { First = first; Last = last; }
            public override string ToString() => (First + 1).ToString(Inv) + "–" + (Last + 1).ToString(Inv);
        }

        sealed class ReviewState
        {
            internal long First, Last, Top, Bottom;
            internal int Left, Right, Low, High;
            internal bool Follow, All, Spectrum;
        }

        sealed class ViewChoice
        {
            internal int Reference, Plot, Layer, Line = -1, BandLow, BandHigh;
            internal bool Align = true;
            internal WaterfallCalibrationStudy.EdgeRole Edge;
            internal double Energy;
            internal double[] Anchors;
            internal string Candidate;
            internal double[] Companions = Array.Empty<double>();
            internal Interval Custom;
        }

        readonly Dictionary<Hit, ViewChoice> choices = new Dictionary<Hit, ViewChoice>();
        ReviewState savedReview;
        ViewChoice choice;
        Hit activeHit;
        WaterfallSearch.Result found, manualCoverage;
        Interval searched;
        object analysisWriter;
        CancellationTokenSource finding, comparing;
        WaterfallComparison comparison;
        AswfSlice analysisBackground, analysisSample;
        // A busy measurement reference can be drawn, never subtracted or transferred.
        AswfSlice shiftReference;
        Interval[] analysisRanges;
        bool pickingReference, updatingReview, manualReview;
        internal Action<AswfSlice, AswfSlice, string, BackgroundMode> OpenComparison;
        static bool NeedsReference(int layer) => layer==1 || layer==4 || layer==5 || layer==7 || layer==8 || layer==9 || layer==10;
        bool RecordingNow => SourcePath != null && WaterfallRecording.WriterSession(SourcePath) != null;

        void DiscardAnalysis()
        {
            finding?.Cancel();
            finding = null;
            StopComparison();
            found = null;
            driftResult = null;
            ClearExternal();
            ClearResearch();
            reporting?.Cancel();
            searched = null;
            savedReview = null;
            analysisWriter = null;
            choices.Clear();
            if (closed) return;
            updatingReview = true;
            variability.Checked = false;
            hitList.Items.Clear();
            hitPreview.Text = "";
            regimes.Items.Clear();
            goRegime.Enabled = regimes.Enabled = false;
            updatingReview = false;
            ShowJournal(false);
            chooseInitialJournal = true;
            archiveTools.Visible = false;
            searchSummary.Text = "";
            resultSummary.Text = Get("AnalysisIdle");
            findButton.Text = Get("FindChanges");
            searchProgress.Visible = false;
        }

        void StopComparison()
        {
            comparing?.Cancel();
            comparing = null;
            comparison = null;
            manualCoverage = null;
            activeHit = null;
            analysisSample = analysisBackground = shiftReference = null;
            analysisRanges = null;
            pickingReference = false;
            choice = null;
            if(!closed && (NeedsReference(mapDisplay.SelectedIndex) || NeedsReference(frame?.View.Layer??0)))
            {
                render?.Cancel();
                if(NeedsReference(mapDisplay.SelectedIndex)) mapDisplay.SelectedIndex=0;
                else RequestFrame();
            }
        }

        void SaveReview()
        {
            if (savedReview != null) return;
            savedReview = new ReviewState { First = First, Last = Last, Low = bandLow, High = bandHigh,
                Top = top, Bottom = bottom, Left = left, Right = right, Follow = follow.Checked,
                All = allTime.Checked, Spectrum = spectrum.Checked };
            UpdateJournalActions();
        }

        void ReturnToSelection()
        {
            var state = savedReview;
            StopComparison();
            savedReview = null;
            ShowJournal(false, found == null);
            Tools.SelectedTab = analysisPage;
            if (state == null || count == 0) return;
            follow.Checked = state.Follow;
            allTime.Checked = state.All;
            spectrum.Checked = state.Spectrum;
            top = state.Top; bottom = state.All ? count - 1 : state.Bottom;
            left = state.Left; right = state.Right;
            SetBand(state.Low, state.High, false);
            SelectRows(state.First, state.Last, false);
            RequestFrame();
        }

        static void ValidateSource(SourceStamp source, object writer)
        {
            var now = SourceStamp.Read(source.Source);
            if (source.SnapshotLost || now.Journal != source.Journal ||
                (!source.Same(now) && !(writer != null && writer == WaterfallRecording.WriterSession(source.Source)
                    && source.CanReadPrefix(now)))) throw new IOException(Get("Retry"));
        }

        async void FindChanges()
        {
            if (finding != null) { finding.Cancel(); return; }
            if (stamp == null || count <= 0 || closed) return;
            long a = searchScope.SelectedIndex == 1 ? First : 0;
            long b = searchScope.SelectedIndex == 1 ? Last : count - 1;
            int lo = includeBand.Checked ? bandLow : -1, hi = includeBand.Checked ? bandHigh - 1 : -1;
            var version = stamp;
            object writer = WaterfallRecording.WriterSession(version.Source);
            var defaults = SearchDefaults;
            var options = StudySettings(writer != null);
            int selectedKind = searchKind.SelectedIndex;
            if (options.SeedFirst >= 0) { a = options.SeedFirst; b = count - 1; }
            analysisWriter = writer;
            var job = finding = new CancellationTokenSource();
            var token = job.Token;
            var progress = new Progress<int>(value =>
            {
                if (!closed && finding == job) searchProgress.Value = Math.Max(0, Math.Min(100, value));
            });
            findButton.Text = Get("CancelAnalysis");
            searchProgress.Value = 0;
            searchProgress.Visible = true;
            searchSummary.Text = Format("AnalysisRunning", a + 1, b + 1);
            try
            {
                var result = await Task.Run(() =>
                {
                    using (var file = version.OpenForExport(token))
                    {
                        var scan = WaterfallSearch.Study(file, a, b, lo, hi, token, ((IProgress<int>)progress).Report, options);
                        scan.Bytes = version.Size;
                        scan.Grid = version.Grid?.Id ?? 0;
                        scan.Digest = StudyHash(version, token);
                        ValidateSource(version, writer);
                        return scan;
                    }
                }, token);
                token.ThrowIfCancellationRequested();
                if (closed || finding != job || version.Source != SourcePath) return;
                variability.Checked = false;
                StopComparison();
                choices.Clear();
                ClearExternal();
                ClearResearch();
                hitFilter = null;
                found = result;
                archiveTools.Visible = true;
                driftResult = null;
                ShowScope();
                regimes.Items.Clear();
                foreach (var part in result.Regimes)
                    regimes.Items.Add(Format("AnalysisRegime", part.First + 1, part.Last + 1, part.Rate));
                goRegime.Enabled = regimes.Enabled = regimes.Items.Count > 0;
                if (regimes.Enabled) regimes.SelectedIndex = 0;
                searched = new Interval(a, b);
                analysisWriter = writer;
                searchSummary.Text = StudySummary(found);
                resultSummary.Text = searchSummary.Text;
                if (defaults != SearchDefaults) searchSummary.Text = Get("PreviousAnalysis");
                updatingReview = true;
                ShiftOption(filterHits,result.Settings.Model==0);
                filterHits.SelectedIndex = selectedKind>=0 && selectedKind<filterHits.Items.Count ? selectedKind : 0;
                updatingReview = false;
                ShowJournal(false);
                Tools.SelectedTab = eventPage;
                FillHits();
                if (hitList.Items.Count > 0) hitList.Focus();
                else { RequestFrame(); newSearch.Focus(); }
            }
            catch (Exception ex)
            {
                if (finding == job && !closed) searchSummary.Text = (token.IsCancellationRequested ? Get("Cancelled") : ex.Message)
                    + (found == null ? "" : Environment.NewLine + Get("PreviousAnalysis"));
            }
            finally
            {
                if (finding == job && !closed)
                {
                    finding = null;
                    findButton.Text = Get("FindChanges");
                    searchProgress.Visible = false;
                }
                job.Dispose();
            }
        }

        void PreviewHit(Hit hit, bool manual)
        {
            if (hit == null || stamp == null || hit.Last >= count) return;
            SaveReview();
            StopComparison();
            activeHit = hit;
            eventLibrary = LibraryTransitions();
            manualReview = manual;
            if (!choices.TryGetValue(hit, out choice))
            {
                choice = new ViewChoice { Reference = hit.BeforeFirst >= 0 ? 0 : 2, Layer=Math.Max(0,mapDisplay.SelectedIndex),
                    Plot = hit.ShiftOnly ? 1 : 0, Align = !hit.SpectrumShift };
                if (!RecordingNow && hit.BeforeFirst >= 0 && hit.AfterFirst >= 0) choice.Reference = 1;
                if (!manual && !hit.ShiftOnly && found!=null)
                {
                    bool leftUsable=hit.BeforeFirst>=0 && !found.Busy(hit.BeforeFirst,hit.BeforeLast);
                    bool rightUsable=hit.AfterFirst>=0 && !RecordingNow && !found.Busy(hit.AfterFirst,hit.AfterLast);
                    if(leftUsable!=rightUsable) choice.Reference=leftUsable ? 0 : 2;
                }
                if (!manual) choices.Add(hit, choice);
            }
            follow.Checked = false;
            if (!manual)
            {
                SetBand(hit.Low < 0 ? 0 : hit.Low, hit.High < 0 ? channels : hit.High + 1, false);
                left = 0; right = channels;
                top = 0; bottom = count - 1;
                allTime.Checked = true;
                SelectRows(hit.First, hit.Last, false);
            }
            spectrum.Checked = true;
            if (hit.StepHours > 0) UpdateReview(null);
            else SetReference();
            RequestFrame();
        }

        void FocusHit()
        {
            if (activeHit == null) return;
            long margin = Math.Max(2, (Last - First + 1) / 2);
            allTime.Checked = false;
            top = Math.Max(0, First - margin); bottom = Math.Min(count - 1, Last + margin);
            if (choice.Line >= 0 && comparison != null && choice.Line < comparison.Lines.Count)
                FocusLine(choice.Line);
            else Navigate();
        }

        void CompareSelection()
        {
            if (stamp == null || count == 0) return;
            long span = Last - First + 1;
            var hit = new Hit { First = First, Last = Last };
            if (First > 0) { hit.BeforeFirst = Math.Max(0, First - span); hit.BeforeLast = First - 1; }
            if (Last < count - 1) { hit.AfterFirst = Last + 1; hit.AfterLast = Math.Min(count - 1, Last + span); }
            TrimReference(hit,found);
            PreviewHit(hit, true);
            Tools.SelectedTab = eventPage;
            ShowJournal(true);
        }

        static void TrimReference(Hit hit, WaterfallSearch.Result found)
        {
            long First=hit.First, Last=hit.Last;
            // Trim each side to the nearest uninterrupted stretch that has
            // already passed the search mask. Never skip over a gap to find a reference.
            if (found!=null)
            {
                var part=found.Parts.FirstOrDefault(p=>p.First<=First && p.Last>=Last);
                if (part!=null)
                {
                    if(hit.BeforeFirst>=0) hit.BeforeFirst=Math.Max(hit.BeforeFirst,part.First);
                    if(hit.AfterFirst>=0) hit.AfterLast=Math.Min(hit.AfterLast,part.Last);
                    foreach(var e in found.BackgroundExclusions)
                    {
                        long end=Math.Max(e.Last,e.EpisodeLast);
                        if(hit.BeforeFirst>=0 && e.First<First) hit.BeforeFirst=Math.Max(hit.BeforeFirst,end+1);
                        if(hit.AfterFirst>=0 && end>Last) hit.AfterLast=Math.Min(hit.AfterLast,e.First-1);
                    }
                    if(hit.BeforeFirst>hit.BeforeLast) hit.BeforeFirst=hit.BeforeLast=-1;
                    if(hit.AfterFirst>hit.AfterLast) hit.AfterFirst=hit.AfterLast=-1;
                }
            }
        }

        Interval[] References()
        {
            var hit = activeHit;
            var ranges = new List<Interval>();
            if (choice.Reference == 3 && choice.Custom != null) ranges.Add(choice.Custom);
            if (choice.Reference <= 1 && hit.BeforeFirst >= 0) ranges.Add(new Interval(hit.BeforeFirst, hit.BeforeLast));
            if ((choice.Reference == 1 || choice.Reference == 2) && hit.AfterFirst >= 0 && !RecordingNow)
                ranges.Add(new Interval(hit.AfterFirst, hit.AfterLast));
            return ranges.ToArray();
        }

        static AswfSlice Combine(AswfSlice[] slices)
        {
            if (slices.Length == 1) return slices[0];
            var result = new AswfSlice { Counts = new long[slices[0].Counts.Length], Start = slices[0].Start,
                End = slices[slices.Length - 1].End, EstimatedStart = slices[0].EstimatedStart,
                SourceSize = slices[0].SourceSize, WriterSession = slices[0].WriterSession };
            foreach (var part in slices)
            {
                result.Rows += part.Rows;
                result.Seconds += part.Seconds;
                result.Total = checked(result.Total + part.Total);
                if (!string.IsNullOrEmpty(part.Warning)) result.Warning = part.Warning;
                for (int i = 0; i < result.Counts.Length; i++)
                    result.Counts[i] = checked(result.Counts[i] + part.Counts[i]);
            }
            return result;
        }

        static AswfSlice CleanSum(IWaterfallReader file, long start, long end, CancellationToken token)
        {
            var part = file.Sum(start, end, token);
            if (part.Rows != end - start + 1 || part.Seconds <= 0)
                throw new InvalidDataException(Get("AnalysisIncomplete"));
            return part;
        }

        static bool SearchDrift(Hit sample, WaterfallSearch.Result coverage) =>
            sample.Drift || coverage.Hits.Any(h => h.Drift && h.First <= sample.Last &&
                Math.Max(h.Last,h.EpisodeLast) >= sample.First);

        static AswfSlice[] TimeBlocks(IWaterfallReader file, long start, long end, CancellationToken token)
        {
            long rows=end-start+1;
            int count=(int)Math.Min(12,rows);
            var blocks=new AswfSlice[count];
            for(int i=0;i<count;i++)
            {
                token.ThrowIfCancellationRequested();
                blocks[i]=CleanSum(file,start+rows*i/count,start+rows*(i+1)/count-1,token);
            }
            return blocks;
        }

        async void SetReference(bool transfer = false, int command = 0)
        {
            if (activeHit == null || activeHit.StepHours > 0 || closed || stamp == null) return;
            comparing?.Cancel();
            var job = comparing = new CancellationTokenSource();
            var token = job.Token;
            var sample = activeHit;
            var ranges = References();
            var version = stamp;
            var writer = WaterfallRecording.WriterSession(version.Source);
            analysisWriter = writer;
            var scaleSnapshot = calibration;
            var search = found;
            var options = new PairOptions(choice);
            int reference = choice.Reference;
            bool live = RecordingNow;
            bool measurement = !transfer && sample.ShiftOnly && reference == 0;
            bool busy = false;
            var known = searched;
            var prior = analysisSample;
            var priorBg = analysisBackground;
            if (!transfer)
            {
                analysisSample = analysisBackground = shiftReference = null;
                manualCoverage = null;
                comparison = null;
                if(NeedsReference(mapDisplay.SelectedIndex)) RequestFrame();
                analysisRanges = null;
            }
            UpdateReview(Get("Reading"));
            try
            {
                if (ranges.Length == 0) throw new InvalidDataException(Get("NoAnalysisBackground"));
                long lo = sample.First, hi = sample.Last;
                foreach (var r in ranges)
                {
                    if (r.First < 0 || r.First > r.Last || r.Last >= count || r.First <= sample.Last && r.Last >= sample.First ||
                        writer != null && r.Last >= sample.First)
                        throw new InvalidDataException(Get("Overlap"));
                    busy |= search?.Busy(r.First,r.Last) == true;
                    lo = Math.Min(lo, r.First); hi = Math.Max(hi, r.Last);
                }
                var pair = await Task.Run(() =>
                {
                    using (var file = version.OpenForExport(token))
                    {
                        // Use the same search mask for manual before, after and both.
                        long start=lo,end=hi;
                        if(reference!=3 && sample.BeforeFirst>=0 && sample.AfterFirst>=0 && !live)
                        {
                            start=sample.BeforeFirst;
                            end=sample.AfterLast;
                        }
                        var coverage = search!=null && known!=null && known.First<=start && known.Last>=end ? search :
                            WaterfallSearch.Run(file,start,end,-1,-1,token,null);
                        bool previewOnly = busy || ranges.Any(r => coverage.Busy(r.First,r.Last));
                        if (previewOnly && !measurement)
                            throw new InvalidDataException(Get("AnalysisBusyRange"));
                        if (!coverage.Parts.Any(p => p.First <= lo && p.Last >= hi))
                            throw new InvalidDataException(Get("AnalysisIncomplete"));
                        bool suspect = SearchDrift(sample, coverage);
                        var blocks = TimeBlocks(file, sample.First, sample.Last, token);
                        var a = Combine(blocks);
                        var sides = ranges.Select(r => CleanSum(file, r.First, r.Last, token)).ToArray();
                        var b = Combine(sides);
                        var calculated = previewOnly ? null : options.Build(a,b,scaleSnapshot,suspect,blocks,sides);
                        var checks = previewOnly ? null : CheckEvent(file,coverage,sample,reference,options,a,blocks,calculated,sides,
                            scaleSnapshot,suspect,live,token);
                        ValidateSource(version, writer);
                        if(coverage!=search && !transfer)
                        {
                            coverage.Bytes=version.Size;
                            coverage.Grid=version.Grid?.Id??0;
                            coverage.Digest=StudyHash(version,token);
                            ValidateSource(version,writer);
                        }
                        return new { a, b, calculated, coverage, checks };
                    }
                }, token);
                token.ThrowIfCancellationRequested();
                if (closed || comparing != job || sample != activeHit || First != sample.First || Last != sample.Last) return;
                if (transfer && (!SameSlice(prior, pair.a) || !SameSlice(priorBg, pair.b))) throw new IOException(Get("Retry"));
                analysisSample = pair.a;
                analysisRanges = ranges;
                if (pair.calculated == null)
                {
                    shiftReference = pair.b;
                    choice.Layer = 0;
                    variability.Checked = false;
                }
                else analysisBackground = pair.b;
                comparison = pair.calculated;
                eventChecks = pair.checks;
                if(!transfer) manualCoverage=pair.coverage!=search ? pair.coverage : null;
                UpdateReview(null);
                if (transfer)
                {
                    var warnings = new[] { quality, pair.a.Warning, pair.b.Warning }.Where(w => !string.IsNullOrEmpty(w)).Distinct();
                    string message = string.Join(Environment.NewLine, warnings);
                    if (message.Length != 0 && !AppUi.AskYesNo(this, message + Environment.NewLine + Get("Proceed"),
                        Get("Title"), MessageBoxIcon.Warning, true)) return;
                    if (closed || comparing != job || sample != activeHit) return;
                    string note = RangeText() + Environment.NewLine + Path.GetFileName(SourcePath);
                    if (comparison.Aligned && command != 1)
                    {
                        if (!AppUi.AskYesNo(this, Get("AnalysisRawTransfer"), Get("Title"), MessageBoxIcon.Information, true)) return;
                        note += Environment.NewLine + Get("AnalysisTransferNote") + " " + TransformLabel(comparison);
                    }
                    if (closed || comparing != job || sample != activeHit) return;
                    var mode = command == 2 || command == 0 && choice.Plot == 2 ? BackgroundMode.Substract : BackgroundMode.Visible;
                    if (command == 1) OpenComparison?.Invoke(pair.a, null, Format("AnalysisRows", First+1, Last+1) +
                        Environment.NewLine + Path.GetFileName(SourcePath), mode);
                    else if (command == 3) OpenFsa?.Invoke(pair.a, pair.b, note, mode);
                    else OpenComparison?.Invoke(pair.a, pair.b, note, mode);
                }
            }
            catch (Exception ex)
            {
                if (comparing == job && !closed)
                {
                    analysisBackground = analysisSample = shiftReference = null;
                    comparison = null;
                    UpdateReview(ex.Message);
                }
            }
            finally
            {
                if (comparing == job && !closed)
                {
                    comparing = null;
                    openPair.Enabled = comparison != null && calibration != null;
                    UpdateCursorInfo(MapBounds());
                    if (mapDisplay.SelectedIndex != 0 || variability.Checked || frame?.View.Layer > 0) RequestFrame();
                    canvas.Invalidate();
                }
                job.Dispose();
            }
        }

        static bool SameSlice(AswfSlice a, AswfSlice b) => a != null && a.Seconds == b.Seconds && a.Rows == b.Rows &&
            a.Start == b.Start && a.End == b.End && a.Counts.SequenceEqual(b.Counts);
    }
}
