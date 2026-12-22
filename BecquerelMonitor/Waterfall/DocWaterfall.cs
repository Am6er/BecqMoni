using System;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using WeifenLuo.WinFormsUI.Docking;
using static BecquerelMonitor.WaterfallText;

namespace BecquerelMonitor
{
    internal sealed partial class DocWaterfall : DockContent
    {
        internal string SourcePath { get; private set; }
        internal DocEnergySpectrum Acquisition { get; set; }

        internal Action<long, uint, int> RecordingOpened;
        internal Action RecordingTimeChanged;
        internal Func<string, string> ChooseRecoveryFile, ChooseConversionFile, ChooseHistoryFile;
        bool requiresNativeHistory;
        AswfV7Reader.Grid selectedGrid;
        internal bool CanStartRecording
        {
            get
            {
                var data = Acquisition?.ActiveResultData;
                return !closed && !Saving && data != null && !data.ResultDataStatus.NeedsDeviceStop &&
                    !data.MeasurementController.Waterfall.Busy && (SourcePath == null || CanSave);
            }
        }

        internal bool Saving { get; set; }
        internal bool CanSave
        {
            get
            {
                var data = Acquisition?.ActiveResultData;
                var recording = data?.MeasurementController.Waterfall;
                return !closed && !Saving && verifying == null && SourcePath != null && recording != null &&
                    !data.ResultDataStatus.NeedsDeviceStop && recording.HasSavedRows;
            }
        }

        CancellationTokenSource verifying;

        internal async Task<FileStream> CheckBeforeResumeAsync(WaterfallRecording recording)
        {
            string path = SourcePath;
            using (var job = verifying = new CancellationTokenSource())
            {
                var token = job.Token;
                status.Text = Get("RecordVerifying");
                UpdateBarState();
                try
                {
                    if (requiresNativeHistory)
                    {
                        string destination = ChooseHistoryFile?.Invoke(path);
                        if (string.IsNullOrEmpty(destination) || closed || path != SourcePath) return null;
                        destination = Path.GetFullPath(destination);
                        var crc = await Task.Run(() => recording.CreateNativeHistory(path, destination, token), token);
                        if (closed || token.IsCancellationRequested || path != SourcePath) return null;
                        recording.BindCompleted(destination, recording.Rows, crc, recording.IntervalSeconds);
                        requiresNativeHistory = false;
                        path = destination;
                        Text = Path.GetFileName(path);
                        WatchRecording(path);
                    }
                    var snapshot = stamp;
                    var stream = await Task.Run(() => recording.VerifyForResume(path, token,
                        () => snapshot?.VerifiedTime(path) ?? -1), token);
                    if (!closed && !token.IsCancellationRequested && path == SourcePath && Visible) return stream;
                    stream.Dispose();
                    if (!closed) status.Text = Get("Cancelled");
                }
                catch (OperationCanceledException) { if (!closed) status.Text = Get("Cancelled"); }
                catch (Exception ex)
                {
                    if (!closed) AppUi.Report(Format("RecordStartError", ex.Message), Get("Title"), MessageBoxIcon.Error);
                }
                finally
                {
                    verifying = null;
                    if (!closed && status.Text == Get("RecordVerifying")) status.Text = readyStatus ?? "";
                    UpdateBarState();
                }
                return null;
            }
        }

        internal async Task SaveRecordingAsync(string destination)
        {
            var recording = Acquisition.ActiveResultData.MeasurementController.Waterfall;
            string source = SourcePath;
            string previous = status.Text;
            status.Text = Get("RecordSaving");
            SourceStamp copy;
            try
            {
                copy = await Task.Run(() =>
                {
                    recording.SaveCompleted(source, destination);
                    return destination == null ? null : SourceStamp.Read(destination);
                });
            }
            catch
            {
                if (!closed) status.Text = previous;
                throw;
            }
            if (closed) return;
            if (copy != null)
            {
                // Publish the new path and its snapshot together. The view may
                // still be a few rows behind Stop, so keep its indexed extent.
                DiscardAnalysis();
                SourcePath = copy.Source;
                recording.UseCopy(SourcePath);
                if (stamp != null)
                {
                    copy.Size = stamp.Size;
                    copy.V7 = stamp.V7;
                    copy.Incomplete = stamp.Incomplete;
                    copy.Grid = stamp.Grid;
                    copy.Header = stamp.Header;
                    copy.Rows = stamp.Rows;
                    copy.Checkpoints = stamp.Checkpoints;
                    stamp.ReleaseTree();
                    stamp = copy;
                    if (Summing) SelectRows(First, Last, false);
                    if (render != null) { render.Cancel(); RequestFrame(); }
                }
                CheckSource();
            }
            status.Text = Format(recording.LastError == null ? "RecordSaved" : "RecordPartialSaved", SourcePath);
        }

        internal void ReleaseEmptyRecording()
        {
            if (SourcePath == null || Acquisition == null) return;
            var data = Acquisition.ActiveResultData;
            var recording = data.MeasurementController.Waterfall;
            if (recording.Busy || recording.Rows != 0 || data.ResultDataStatus.NeedsDeviceStop) return;
            // Keep the original reservation on disk. A new measurement needs
            // a new file because its header will have a different start time.
            SourcePath = null;
            status.Text = recording.LastError ?? Get("NoRecordedRows");
            canvas.Invalidate();
        }

        internal void WatchRecording(string path)
        {
            SourcePath = path;
            if (count == 0) status.Text = Get("Empty");
            canvas.Invalidate();
            CheckSource();
        }
        internal readonly TabControl Tools = new TabControl { Dock = DockStyle.Fill };
        internal Action CreateSpectrum;
        internal Action SelectionChanged;
        internal bool Summing => sum != null && !sum.IsCancellationRequested && error == null && Selection == null;
        internal long First, Last;
        internal AswfSlice Selection, Background;
        internal string BackgroundName, BackgroundPath;
        double? externalTime;
        EnergySpectrum externalSpectrum;

        readonly System.Windows.Forms.Timer poll = new System.Windows.Forms.Timer { Interval = 1800 };
        CancellationTokenSource render, sum, indexing, creatingSpectrum;
        readonly Canvas canvas = new Canvas { Dock = DockStyle.Fill, BackColor = Color.FromArgb(41, 56, 83) };
        readonly Label status = new Label { Dock = DockStyle.Bottom, AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft };
        readonly ToolStrip bar = new ToolStrip { Dock = DockStyle.Bottom, GripStyle = ToolStripGripStyle.Hidden };
        long count, top, bottom, bgFirst, bgLast;
        int channels = 8192, left, right = 8192, bandLow, bandHigh = 8192;
        PolynomialEnergyCalibration calibration;
        string serial, quality, error, formatName;
        bool started, reading, syncing, closed;
        SourceStamp stamp, failedIndex;
        Frame frame;
        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        static bool IsRadiaCode(string path)
        {
            string extension = Path.GetExtension(path);
            return string.Equals(extension, ".rcspg", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(extension, ".rcpg", StringComparison.OrdinalIgnoreCase);
        }

        static bool IsImported(string path) => IsRadiaCode(path) || WaterfallImportStore.IsAtomSpectra(path);

        // TXT is ambiguous (it can be a single spectrum). Only File > Import
        // or a restored spectrogram tab routes it to this document.
        internal static bool Supports(string path) => IsRadiaCode(path) ||
            string.Equals(Path.GetExtension(path), ".aswf", StringComparison.OrdinalIgnoreCase);

        internal DocWaterfall(string path)
        {
            SourcePath = path;
            Text = Path.GetFileName(path);
            DockAreas = DockAreas.Document;
            status.Height = Font.Height + 7;
            // Keep the plot and its transient scroll bars above the fixed toolbar.
            var plot = new Panel { Dock = DockStyle.Fill };
            // Both scroll bars sit above the canvas, outside the exported bitmap.
            channelFace = new WaterfallScrollFace(channelScroll);
            timeFace = new WaterfallScrollFace(timeScroll);
            RefreshScrollColors();
            plot.Controls.Add(timeFace);
            plot.Controls.Add(channelFace);
            plot.Controls.Add(timeScroll);
            plot.Controls.Add(channelScroll);
            plot.Controls.Add(canvas);
            Controls.Add(plot);
            Controls.Add(bar);
            Controls.Add(status);
            BuildTools();
            hideLast.Text = Format("HideLast", channels - 1);
            BuildBar();
            SetupCanvas();
            channelScroll.Scroll += ScrollView;
            timeScroll.Scroll += ScrollView;
            status.Text = path == null ? "" : Get("Reading");
            if (path == null)
            {
                Tools.Enabled = bar.Enabled = false;
                RefreshTools();
            }
            poll.Tick += (s, e) =>
            {
                RefreshRenderPriority();
                CheckSource();
            };
            Shown += (s, e) =>
            {
                started = true;
                poll.Start();
                CheckSource();
            };
            VisibleChanged += (s, e) =>
            {
                if (!Visible) ShowModifiers(Keys.None);
                if (!started || closed) return;
                if (Visible) { CheckSource(); RequestFrame(); }
                else { verifying?.Cancel(); render?.Cancel(); SetFrame(null); }
            };
        }

        protected override string GetPersistString() => GetType() + "," + SourcePath + "," + Text;

        protected override void Dispose(bool disposing)
        {
            if (disposing && !closed)
            {
                closed = true;
                SearchPreferencesChanged -= LoadSearchPreferences;
                DiscardAnalysis();
                poll.Dispose();
                tips.Dispose();
                canvasTips.Dispose();
                verifying?.Cancel();
                exporting?.Cancel();
                creatingSpectrum?.Cancel();
                indexing?.Cancel();
                stamp?.Imported?.Dispose();
                render?.Cancel();
                stamp?.ReleaseTree();
                sum?.Cancel();
                Tools.Dispose();
                canvas.ContextMenuStrip?.Dispose();
                SetFrame(null);
            }
            base.Dispose(disposing);
        }

        // Detect truncation, rewrites and late sidecar updates independently of the visible frame.
        sealed class SourceStamp
        {
            internal string Source;
            internal long Size, Modified, Created, Journal, Header, Rows, Checkpoints;
            internal WaterfallImportStore Imported;
            internal AswfReader.TimeIndex Times;
            internal bool V7, Incomplete;
            internal AswfV7Reader.Grid Grid;
            internal bool CanSummarize;
            internal WaterfallSummaryTree Tree { get; private set; }
            volatile WaterfallReadLease lease;
            Aswf.LiveLayout.ReadSnapshot verified;
            AswfV7Reader.Prefix fingerprint;
            bool extended;
            bool retired;

            internal bool SnapshotLost => verified != null && Broken;

            internal AswfV7Reader OpenInitial(bool appendOnly, CancellationToken token, SourceStamp old)
            {
                if (appendOnly) lease = WaterfallReadLease.TryOpen(Source);
                bool growing = old?.verified != null && old.fingerprint?.Length == old.Size &&
                    Size > old.Size && Created == old.Created && Source == old.Source &&
                    Grid == old.Grid && Grid?.Id == 0 && lease?.SameFile(old.lease) == true;
                var reader = new AswfV7Reader(Source, Grid, false, token, lease, null,
                    growing ? old.fingerprint : null, growing ? old.verified : null);
                verified = reader.Verified;
                if (verified != null)
                {
                    fingerprint = reader.Fingerprint;
                    extended = reader.Extended;
                }
                if (verified == null)
                {
                    lease?.Dispose();
                    lease = null;
                }
                return reader;
            }
            internal long RecordedUs = -1;
            // Called only after taking the writer lock. Reuse an exact map
            // only if the same file was protected throughout the interval.
            internal long VerifiedTime(string path) =>
                path == Source && lease?.Current(path) == true ? Interlocked.Read(ref RecordedUs) : -1;

            internal bool Broken => lease?.Broken == true;
            internal bool Unchanged => lease?.Current(Source) ?? true;

            // Establish protection before opening the reader. A broken lease
            // belongs to the old generation and is never renewed in place.
            internal WaterfallSummaryTree PrepareTree()
            {
                // completeScan serializes creation. Mask 31 already holds the
                // lease from indexing. Never replace it with a new generation.
                if (!CanSummarize || Tree != null) return Tree;
                var acquired = lease == null ? WaterfallReadLease.TryOpen(Source) : null;
                lock (this)
                {
                    if (retired) { acquired?.Dispose(); return null; }
                    if (acquired != null) lease = acquired;
                    if (lease != null && !lease.Broken) Tree = new WaterfallSummaryTree(Rows, Grid.Channels);
                    return Tree;
                }
            }

            internal void InheritTree(SourceStamp old)
            {
                if (extended && CanSummarize && Rows > old.Rows && !Broken)
                    Tree = old.Tree?.Extend(Rows, Grid.Channels);
            }

            internal void ReleaseTree()
            {
                lock (this)
                {
                    retired = true;
                    fingerprint = null;
                    Tree?.Dispose();
                    Tree = null;
                    lease?.Dispose();
                }
            }

            internal bool Matches(IWaterfallReader source)
            {
                if (source.Count < Rows) return false;
                if (source is AswfV7Reader v7) return v7.Checkpoints(Rows) == Checkpoints;
                return !(source is AswfReader legacy) || legacy.Checkpoints(Rows) == Checkpoints;
            }

            internal IWaterfallReader Open(CancellationToken token = default) => OpenReader(token, false);

            internal IWaterfallReader OpenReader(CancellationToken token, bool bulkRead)
            {
                token.ThrowIfCancellationRequested();
                if (Imported != null) return Imported.Open();
                if (V7)
                {
                    var snapshot = new AswfV7Reader(Source, Grid, bulkRead, token, lease, verified);
                    if (snapshot.Header == Header) return snapshot;
                    snapshot.Dispose();
                    throw new IOException(Get("Replaced"));
                }
                var file = new AswfReader(Source, Times, token);
                if (file.HdrCrc == Header) return file;
                file.Dispose();
                throw new IOException(Get("Replaced"));
            }

            internal AswfSlice Sum(long first, long last, CancellationToken token)
            {
                using (var file = Open(token))
                {
                    if (last >= file.Count) throw new IOException(Get("Replaced"));
                    var data = file.Sum(first, last, token);
                    if (!CanReadPrefix(Read(Source)) || SnapshotLost)
                        throw new IOException(Get("Replaced"));
                    data.SourceSize = Size;
                    data.WriterSession = (file as AswfV7Reader)?.WriterSession;
                    return data;
                }
            }

            internal bool CanReadPrefix(SourceStamp now) => Imported != null ? Same(now) :
                now.Source == Source && now.Created == Created &&
                (now.Size > Size || (now.Size == Size && now.Modified == Modified));

            internal IWaterfallReader OpenForExport(CancellationToken token)
            {
                if (!CanReadPrefix(Read(Source)))
                    throw new IOException(Get("Replaced"));
                var source = Open(token);
                try
                {
                    if (!Matches(source))
                        throw new IOException(Get("Replaced"));
                    return source;
                }
                catch { source.Dispose(); throw; }
            }

            internal static SourceStamp Read(string path)
            {
                var file = new FileInfo(path);
                var log = new FileInfo(Path.ChangeExtension(path, ".segments.jsonl"));
                return new SourceStamp { Source = path, Size = file.Length, Modified = file.LastWriteTimeUtc.Ticks,
                    Created = file.CreationTimeUtc.Ticks, Journal = !IsImported(path) && log.Exists ? log.LastWriteTimeUtc.Ticks : 0 };
            }

            internal bool Same(SourceStamp other) => other != null && Source == other.Source && Size == other.Size &&
                Modified == other.Modified && Created == other.Created && Journal == other.Journal;
        }

        static PolynomialEnergyCalibration Scale(double[] coefficients, int channels)
        {
            if (coefficients == null || coefficients.Length < 2 || coefficients.Length > 5) return null;
            var scale = new PolynomialEnergyCalibration { PolynomialOrder = coefficients.Length - 1,
                Coefficients = (double[])coefficients.Clone() };
            if (!scale.CheckCalibration(channels)) return null;
            for (int i = 1; i < channels; i++)
                if (!(scale.ChannelToEnergy(i) > scale.ChannelToEnergy(i - 1))) return null;
            return scale;
        }

        async Task<string> OfferConversion(string source, int version, CancellationToken token)
        {
            var choose = ChooseConversionFile;
            ChooseConversionFile = null;
            if (!AppUi.AskYesNo(this, Format("ConvertQuestion", Path.GetFileName(source), version),
                Get("ConvertTitle"), MessageBoxIcon.Question, false)) return null;
            string destination = choose(source);
            if (destination == null) return null;
            status.Text = Get("Converting");
            try
            {
                await Task.Run(() => AswfConversion.Convert(source, destination, token), token);
                return destination;
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception ex)
            {
                if (!closed) AppUi.Report(Format("ConvertError", ex.Message), Get("ConvertTitle"), MessageBoxIcon.Error);
            }
            return null;
        }

        void OpenCopy(string path)
        {
            SourcePath = path;
            Text = Path.GetFileName(path);
            status.Text = Get("Reading");
            BeginInvoke((Action)CheckSource);
        }

        async Task<string> OfferRecovery(SourceStamp source, long tailBytes, CancellationToken token)
        {
            string question = Format("RecoverQuestion", Path.GetFileName(source.Source), source.Rows,
                tailBytes == 0 ? "" : Environment.NewLine + Format("RecoverTail", tailBytes));
            if (!AppUi.AskYesNo(this, question, Get("RecoverTitle"), MessageBoxIcon.Question, false)) return null;
            string destination = ChooseRecoveryFile(source.Source);
            if (destination == null) return null;
            status.Text = Get("Recovering");
            try
            {
                await Task.Run(() => WaterfallRecording.Recover(source.Source, destination,
                    source.Size, source.Modified, source.Header, token), token);
                return destination;
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception ex)
            {
                if (!closed) AppUi.Report(Format("RecoverError", ex.Message), Get("RecoverTitle"), MessageBoxIcon.Error);
            }
            return null;
        }

        async void CheckSource()
        {
            if (closed || reading || indexing != null || !Visible || drag != Drag.None || SourcePath == null) return;
            // Prepare reserves a zero-length file. Its header and first row
            // become readable together after the writer's first flush.
            var recording = Acquisition?.ActiveResultData.MeasurementController.Waterfall;
            if (recording != null && recording.Rows == 0)
            {
                if (!recording.Busy)
                {
                    status.Text = recording.LastError ?? Get("NoRecordedRows");
                    canvas.Invalidate();
                }
                return;
            }
            reading = true;
            SourceStamp pending = null;
            string path = SourcePath;
            bool imported = IsImported(path);
            try
            {
                var old = stamp;
                bool changed = false;
                var current = await Task.Run(() =>
                {
                    changed = old != null && !old.Unchanged;
                    return SourceStamp.Read(path);
                });
                bool gridChanged = old != null && selectedGrid != old.Grid;
                if (closed || path != SourcePath || (!gridChanged && !changed && current.Same(old)) || current.Same(failedIndex)) return;
                pending = current;
                indexing = new CancellationTokenSource();
                UpdateBarState();
                var token = indexing.Token;
                var info = await Task.Run(() =>
                {
                    bool replaced = imported;
                    if (imported) current.Imported = new WaterfallImportStore(path, token);
                    bool appendOnly = false;
                    current.V7 = !imported && AswfV7Reader.Probe(path, out appendOnly);
                    current.Grid = current.V7 && old?.Created == current.Created ? selectedGrid : null;
                    using (IWaterfallReader file = imported ? current.Imported.Open() :
                        current.V7 ? (IWaterfallReader)current.OpenInitial(appendOnly, token, old) : new AswfReader(path, null, token))
                    {
                        current.Rows = file.Count;
                        var v7 = file as AswfV7Reader;
                        if (v7 != null)
                        {
                            current.Incomplete = !v7.IsComplete;
                            current.CanSummarize = file.Count >= 8192 && v7.CanPartition && !v7.Indexed;
                            current.Header = v7.Header;
                            current.Checkpoints = v7.Checkpoints(file.Count);
                            replaced = old != null && (!old.V7 || !old.Matches(file));
                        }
                        if (file is AswfReader aswf)
                        {
                            current.Times = aswf.Times;
                            current.Header = aswf.HdrCrc;
                            current.Checkpoints = aswf.Checkpoints(file.Count);
                            replaced = old != null && (file.Count < old.Rows || aswf.Checkpoints(old.Rows) != old.Checkpoints);
                        }
                        long recoveryTail = old == null && ChooseRecoveryFile != null &&
                            file is AswfReader candidate && candidate.CanOfferRecovery()
                            ? candidate.Length - candidate.Offset - candidate.Count * candidate.RowStride : -1;
                        if (old == null && ChooseRecoveryFile != null && v7 != null && v7.CanOfferRecovery())
                            recoveryTail = v7.IncompleteTailBytes;
                        return new { current, replaced, recoveryTail, file.Count, file.Warning, file.Serial, file.ChannelCount,
                            RequiresNativeHistory = v7?.RequiresNativeHistory == true,
                            Legacy = (file as AswfReader)?.Version ?? 0,
                            Grid = v7?.SelectedGrid, CanChangeGrid = v7?.CanChangeGrid == true,
                            ResumeInterval = file is AswfReader native && native.RecordingTrailer != null
                                ? native.IntervalSeconds : v7?.ResumeInterval ?? 0,
                            file.FormatName, Temperature = (file as AswfReader)?.HasTemperature == true,
                            Dose = (file as AswfReader)?.HasDose == true, Scale = Scale(file.Calibration, file.ChannelCount) };
                    }
                });
                token.ThrowIfCancellationRequested();
                if (closed || path != SourcePath || drag != Drag.None || current.SnapshotLost) return;
                if (info.recoveryTail >= 0 && Acquisition == null && !token.IsCancellationRequested)
                {
                    if (!Visible) return;
                    string recovered = await OfferRecovery(current, info.recoveryTail, token);
                    if (closed || path != SourcePath) return;
                    ChooseRecoveryFile = null;
                    if (recovered == null) ChooseConversionFile = null;
                    if (recovered != null)
                    {
                        // Reopen through the usual reader and bind Resume only to the copy.
                        OpenCopy(recovered);
                        return;
                    }
                }
                if (info.Legacy > 0 && ChooseConversionFile != null && Acquisition == null &&
                    !WaterfallRecording.IsWriting(path) && !token.IsCancellationRequested)
                {
                    if (!Visible) return;
                    string converted = await OfferConversion(path, info.Legacy, token);
                    if (closed || path != SourcePath) return;
                    if (converted != null) { OpenCopy(converted); return; }
                }
                bool reset = gridChanged || old == null || info.replaced || old.Header != info.current.Header || old.Created != info.current.Created ||
                    info.current.Size < old.Size || (info.current.Size == old.Size && info.current.Modified != old.Modified) ||
                    (changed && info.Count <= count);
                // A recorder can append faster than a cold scan. Let that snapshot finish.
                if (!changed && !reset && render != null && info.Count >= count && info.Count > 0) return;
                if (!reset && stamp == old) current.InheritTree(old);
                if (reset || old != null && !old.Same(info.current) &&
                    (analysisWriter == null || analysisWriter != WaterfallRecording.WriterSession(path)))
                    DiscardAnalysis();
                stamp = info.current;
                pending = failedIndex = null;
                old?.Imported?.Dispose();
                old?.ReleaseTree();
                // Even with a verified prefix, rebuild the frame: pixel
                // boundaries and the last partial summary may have changed.
                if (changed && !reset)
                {
                    render?.Cancel();
                    SetFrame(null);
                }
                requiresNativeHistory = info.RequiresNativeHistory;
                formatName = info.FormatName;
                gridMenu.Available = info.CanChangeGrid;
                selectedGrid = info.Grid;
                stamp.Grid = selectedGrid;
                if (selectedGrid != null) gridMenu.Text = Format("GridName", selectedGrid.Id);
                int previousChannels = channels;
                channels = info.ChannelCount;
                serial = info.Serial;
                quality = info.Warning;
                calibration = info.Scale;
                long previous = count;
                count = info.Count;
                if (Acquisition == null && info.ResumeInterval != 0 && RecordingOpened != null)
                {
                    var opened = RecordingOpened;
                    RecordingOpened = null;
                    opened(count, (uint)current.Header, info.ResumeInterval);
                    if (closed) return;
                }
                if (Acquisition != null)
                {
                    if (info.ResumeInterval != 0 && !reset)
                        recording?.ObserveCompleted(count, (uint)current.Header);
                    Tools.Enabled = bar.Enabled = count > 0;
                }
                error = null;
                bool updateTime = allTime.Checked || follow.Checked;
                if (reset || previous == 0)
                {
                    render?.Cancel();
                    sum?.Cancel();
                    Selection = null;
                    ClearBackground();
                    SetFrame(null);
                    allTime.Checked = true;
                    top = First = 0;
                    bottom = Math.Max(0, count - 1);
                    Last = bottom;
                    left = 0;
                    right = channels;
                    hideLast.Text = Format("HideLast", channels - 1);
                    hideLast.Enabled = channels > 1;
                    restoring = true;
                    try
                    {
                        if (previousChannels == 1 || channels == 1) hideLast.Checked = channels > 1;
                        SetDisplayChannels(SpectrogramSettings.Current.DisplayChannels);
                        SetSensorAvailability(info.Temperature, info.Dose);
                    }
                    finally { restoring = false; }
                    kev.Checked = calibration != null && SpectrogramSettings.Current.UseEnergy;
                    kev.Enabled = calibration != null;
                    SetBand(0, channels, false);
                    RefreshLines(false);
                    if (!gridChanged && old != null && previous != 0) quality = Get("Replaced") + " " + quality;
                }
                else if (updateTime)
                {
                    top = allTime.Checked ? 0 : Math.Max(0, count - 1 - (bottom - top));
                    bottom = count - 1;
                }
                if (count == 0) { status.Text = Get("Empty"); RefreshTools(); return; }
                if (changed || reset || previous == 0 || old.Journal != stamp.Journal)
                {
                    if (!reset && Background != null && BackgroundPath == null) RefreshPinnedBackground();
                    SelectRows(First, Last, false);
                }
                if (reset || frame == null) RequestFrame();
                else if (previous != count && updateTime) RenderFrame(RenderMode.Follow);
                RefreshTools();
            }
            catch (AswfV7Reader.IndexChangedException)
            {
                // A writer resumed during the scan. Keep the current view and
                // let the next poll index the new generation.
            }
            catch (Exception ex)
            {
                if (closed || path != SourcePath) return;
                if (ex is OperationCanceledException && stamp != null)
                {
                    failedIndex = pending;
                    status.Text = Get("Cancelled");
                    return;
                }
                stamp?.Imported?.Dispose();
                if (imported || ex is OperationCanceledException) failedIndex = pending;
                stamp?.ReleaseTree();
                DiscardAnalysis();
                stamp = null;
                count = 0;
                render?.Cancel();
                sum?.Cancel();
                Selection = null;
                ClearBackground();
                SetFrame(null);
                ShowError(ex is OperationCanceledException ? new IOException(Get("Cancelled")) : ex);
            }
            finally
            {
                pending?.Imported?.Dispose();
                pending?.ReleaseTree();
                if (indexing != null)
                {
                    indexing.Dispose();
                    indexing = null;
                    if (!closed) UpdateBarState();
                }
                reading = false;
            }
        }

        void ShowError(Exception ex)
        {
            error = ex.GetBaseException().Message;
            status.Text = error;
            RefreshTools();
            canvas.Invalidate();
        }

        // The selection uses source rows only. Changing the palette, view or band never touches it.
        async void SelectRows(long a, long b, bool manual = true)
        {
            if (count == 0 || closed) return;
            if (manual)
            {
                follow.Checked = false;
                if (activeHit != null)
                {
                    StopComparison();
                    ShowJournal(false);
                }
            }
            First = Math.Max(0, Math.Min(a, b));
            Last = Math.Min(count - 1, Math.Max(a, b));
            if (First > Last) { First = Last = count - 1; }
            long start = First, end = Last;
            creatingSpectrum?.Cancel();
            sum?.Cancel();
            var job = sum = new CancellationTokenSource();
            var token = job.Token;
            var snapshot = stamp;
            Selection = null;
            error = null;
            RefreshTools();
            canvas.Invalidate();
            try
            {
                var result = await Task.Run(() => snapshot.Sum(start, end, token), token);
                if (!token.IsCancellationRequested)
                {
                    Selection = result;
                    RefreshTools();
                    canvas.Invalidate();
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { if (!token.IsCancellationRequested) ShowError(ex); }
            finally
            {
                if (sum == job) { sum = null; UpdateBarState(); }
                job.Dispose();
            }
        }

        internal EnergySpectrum ToSpectrum(AswfSlice data)
        {
            if (data == Background && externalSpectrum != null) return externalSpectrum.Clone();
            var spectrum = new EnergySpectrum(1, channels)
            {
                EnergyCalibration = calibration.Clone(),
                LiveTime = data == Background ? BackgroundTime : data.Seconds,
                MeasurementTime = data == Background ? BackgroundTime : data.Seconds, TotalPulseCount = data.Total,
                ValidPulseCount = data.Total, SerialNumber = serial ?? ""
            };
            for (int i = 0; i < channels; i++)
            {
                if (data.Counts[i] > int.MaxValue || data.Counts[i] < 0)
                    throw new InvalidDataException(Format("Overflow", i));
                spectrum.Spectrum[i] = (int)data.Counts[i];
            }
            return spectrum;
        }

        internal string Provenance() => Format("Note", Path.GetFileName(SourcePath), First + 1, Last + 1,
            Selection.Rows, Selection.Seconds, formatName) + Environment.NewLine + Warnings();

        bool Overlap => Background != null && BackgroundPath == null && First <= bgLast && Last >= bgFirst;

        // The open tail and an estimated start time do not affect counts or live time.
        // Keep both notices in the panel and provenance, without asking for confirmation.
        string Warnings(bool confirm = false) => string.Join(Environment.NewLine, new[] {
            !confirm && stamp?.Incomplete == true ? Get("V7Open") : null,
            quality, Selection?.Warning, calibration == null ? Get("NoScale") : null, Background?.Warning,
            !confirm && (Selection?.EstimatedStart == true || Background?.EstimatedStart == true) ? Get("V7Estimated") : null,
            Overlap ? Get("Overlap") : null }.Where(x => !string.IsNullOrWhiteSpace(x)).Distinct());

        internal BackgroundMode SpectrumBackgroundMode => preview.SelectedIndex == 1 ? BackgroundMode.Substract :
            preview.SelectedIndex == 2 ? BackgroundMode.Invisible : BackgroundMode.Visible;

        // An external writer can also rewrite rows between the sampled checkpoints.
        // Only the same exclusive BecqMoni writer can guarantee append-only growth.
        static void VerifySlice(IWaterfallReader file, long size, AswfSlice data, long first, long last, CancellationToken token)
        {
            if (size == data.SourceSize || (data.WriterSession != null &&
                data.WriterSession == (file as AswfV7Reader)?.WriterSession)) return;
            var current = file.Sum(first, last, token);
            if (current.Rows != data.Rows || current.Seconds != data.Seconds || current.Start != data.Start ||
                current.End != data.End || current.EstimatedStart != data.EstimatedStart ||
                current.RowWarnings != data.RowWarnings || !current.Counts.SequenceEqual(data.Counts))
                throw new IOException(Get("Replaced"));
        }

        void ExportSelection() => ExportCheckedSelection(false);

        async void ExportCheckedSelection(bool sampleOnly)
        {
            if (creatingSpectrum != null || Selection == null || !sampleOnly && Overlap || closed || calibration == null) return;
            var selected = Selection;
            var background = Background;
            var version = stamp;
            long first = First, last = Last, backgroundFirst = bgFirst, backgroundLast = bgLast;
            bool pinned = !sampleOnly && background != null && BackgroundPath == null;
            var job = creatingSpectrum = new CancellationTokenSource();
            var token = job.Token;
            create.Enabled = false;
            try
            {
                string warnings = Warnings(confirm: true);
                if (warnings.Length != 0 && !AppUi.AskYesNo(this, warnings + Environment.NewLine + Get("Proceed"),
                    Get("Title"), MessageBoxIcon.Warning, true)) return;

                // Polling can advance the stamp even while the dialog is open. A reset
                // invalidates the sums, whereas an append leaves both objects intact.
                bool Current() => !closed && selected == Selection && background == Background && version.Source == SourcePath;
                if (!Current()) return;
                var now = await Task.Run(() =>
                {
                    using (var file = version.OpenForExport(token))
                    {
                        long size = SourceStamp.Read(version.Source).Size;
                        VerifySlice(file, size, selected, first, last, token);
                        if (pinned) VerifySlice(file, size, background, backgroundFirst, backgroundLast, token);
                        return SourceStamp.Read(version.Source);
                    }
                }, token);
                if (!Current()) return;
                if (version.SnapshotLost || !version.CanReadPrefix(now) || now.Journal != version.Journal)
                {
                    CheckSource();
                    throw new IOException(Get("Retry"));
                }
                if(sampleOnly) OpenComparison?.Invoke(selected,null,Format("AnalysisRows",first+1,last+1)+Environment.NewLine+
                    Path.GetFileName(version.Source),BackgroundMode.Visible);
                else CreateSpectrum();
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception ex) { if (!closed && version.Source == SourcePath) ShowError(ex); }
            finally
            {
                creatingSpectrum = null;
                job.Dispose();
                if (!closed) RefreshTools();
            }
        }

        void ClearBackground()
        {
            Background = null;
            externalSpectrum = null;
            externalTime = null;
            BackgroundName = BackgroundPath = null;
            RefreshTools();
            canvas.Invalidate();
        }

        async void RefreshPinnedBackground()
        {
            long a = bgFirst, b = bgLast;
            var old = Background;
            var version = stamp;
            try
            {
                var checkedBg = await Task.Run(() => version.Sum(a, b, CancellationToken.None));
                if (closed || Background != old || stamp != version) return;
                Background = checkedBg;
                RefreshTools();
                canvas.Invalidate();
            }
            catch (Exception ex)
            {
                if (closed || Background != old || version.Source != SourcePath) return;
                ClearBackground();
                ShowError(ex);
            }
        }

        void PinBackground()
        {
            if (Selection == null) return;
            Background = Selection;
            externalSpectrum = null;
            externalTime = null;
            bgFirst = First;
            bgLast = Last;
            BackgroundPath = null;
            BackgroundName = Format("Rows", First + 1, Last + 1);
            RefreshTools();
            canvas.Invalidate();
        }

        async void ReadBackground(bool reload)
        {
            string path = BackgroundPath;
            if (!reload)
            {
                using (var dialog = new OpenFileDialog { Filter = Properties.Resources.SpectrumFileFilter })
                {
                    if (dialog.ShowDialog(this) != DialogResult.OK) return;
                    path = dialog.FileName;
                }
            }
            if (path == null) return;
            var version = stamp;
            var prior = Background;
            try
            {
                var file = await Task.Run(() => DocumentManager.ReadResultDataFile(path));
                if (closed || stamp != version || Background != prior) return;
                if (file.ResultDataList.Count != 1) throw new InvalidDataException(Format("Incompatible", channels));
                var sp = file.ResultDataList.Single().EnergySpectrum;
                if (sp?.Spectrum == null || sp.Spectrum.Length != channels || calibration == null ||
                    !(sp.EnergyCalibration is PolynomialEnergyCalibration) || !calibration.Equals(sp.EnergyCalibration) ||
                    !(sp.EffectiveLiveTime > 0) || double.IsInfinity(sp.EffectiveLiveTime) || sp.Spectrum.Any(v => v < 0))
                    throw new InvalidDataException(Format("Incompatible", channels));
                Background = new AswfSlice { Counts = Array.ConvertAll(sp.Spectrum, v => (long)v),
                    Total = sp.Spectrum.Sum(v => (long)v), Seconds = checked((long)sp.EffectiveLiveTime) };
                externalTime = sp.EffectiveLiveTime;
                externalSpectrum = sp;
                BackgroundPath = path;
                BackgroundName = Path.GetFileName(path);
                RefreshTools();
                canvas.Invalidate();
            }
            catch (Exception ex) { if (!closed) ShowError(ex); }
        }
    }
}
