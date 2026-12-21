using System;
using System.Drawing;
using System.IO;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using static BecquerelMonitor.WaterfallText;

namespace BecquerelMonitor
{
    internal sealed partial class DocWaterfall
    {
        sealed class Canvas : Control
        {
            public Canvas()
            {
                DoubleBuffered = true;
                ResizeRedraw = true;
                TabStop = true;
            }
        }

        // A single, immutable request crosses the UI/worker boundary. No controls on the worker.
        sealed class View
        {
            internal long Top, End;
            internal Rectangle Map;

            internal WaterfallDisplayGrid Grid;
            internal bool SameGrid(View other) => Grid?.Count == other.Grid?.Count &&
                Grid?.Channels == other.Grid?.Channels && Grid?.Limit == other.Grid?.Limit;

            internal bool SameData(View other) => SameProjection(other) &&
                Top == other.Top && End == other.End && Height == other.Height;
            internal bool SameProjection(View other) => SameGrid(other) &&
                Left == other.Left && Right == other.Right && Width == other.Width && Mean == other.Mean &&
                BandLow == other.BandLow && BandHigh == other.BandHigh;
            internal int Left, Right, Width, Height, BandLow, BandHigh, Palette, Radius;
            internal bool Mean;
            internal int Layer;
            internal AswfSlice Reference;
            internal double[] ReferenceRates;
            internal double DisplayBinWidth;
            internal string Scale;
            internal double Gain, Gamma, Clip;
        }

        sealed class Frame
        {
            internal View View;
            internal Bitmap Bitmap;
            internal WaterfallOverview Data;
            internal double Limit;
            internal bool Saturated;
            internal float[] Display;
            internal double[] Profile;
            internal int Height => Data.Rate.Length;
            internal long Row(int line) => Data.Bounds[line];

            // Group visible markers only. Keep every original boundary for CPS and smoothing.
            internal int EventEnd(int start)
            {
                string code = Data.Events[start];
                int end = start + 1;
                if (code != null)
                    while (end < Height && Data.Events[end] == code) end++;
                return end;
            }
        }

        static readonly SemaphoreSlim completeScan = new SemaphoreSlim(1);
        static readonly Color[][] palettes =
        {
            new[] { Color.FromArgb(8,26,52), Color.FromArgb(5,79,123), Color.FromArgb(0,177,200),
                Color.FromArgb(113,216,169), Color.FromArgb(252,226,124), Color.FromArgb(243,107,80) },
            new[] { Color.FromArgb(20,14,53), Color.DarkSlateBlue, Color.MediumVioletRed, Color.OrangeRed, Color.Gold, Color.White },
            new[] { Color.Black, Color.White }
        };

        static Color Ramp(int palette, double level)
        {
            Color[] stops = palettes[palette];
            double t = Math.Min(1, Math.Max(0, level)) * (stops.Length - 1);
            int i = Math.Min(stops.Length - 2, (int)t);
            Color a = stops[i], b = stops[i + 1];
            t -= i;
            return Color.FromArgb((int)(a.R + (b.R - a.R) * t), (int)(a.G + (b.G - a.G) * t), (int)(a.B + (b.B - a.B) * t));
        }

        static double Transfer(double value, string mode)
        {
            if (mode == "LOG") return Math.Log10(1 + 999 * value) / 3;
            return mode == "POW" ? Math.Sqrt(value) : value;
        }

        // Apply the display scale after subtraction. Zero stays on the baseline
        // and equal positive and negative deviations have equal heights.
        static double PlotFraction(double value, double maximum, string mode)
        {
            if (!(maximum > 0) || value == 0) return 0;
            double height = Transfer(Math.Min(1, Math.Abs(value) / maximum), mode);
            return value < 0 ? -height : height;
        }

        static Frame Raster(View view, WaterfallOverview data, CancellationToken token)
        {
            int w = view.Width, h = data.Rate.Length;
            float[] values = AnalysisValues(view, data, token, out var profile);
            double limit = view.Clip > 0 ? view.Clip : view.Layer == 2 || view.Layer == 5 || view.Layer == 7 ? 4 : 0;
            if (AnalysisSigned(view.Layer) && limit == 0)
                foreach (float v in values) if (Math.Abs(v) > limit && !float.IsInfinity(v)) limit = Math.Abs(v);
            if (limit == 0)
                foreach (float v in values) if (v > limit && !float.IsInfinity(v)) limit = v;
            limit = (limit > 0 ? limit : 1) / view.Gain;
            // Some RadiaCode recordings combine fractions of a count per second
            // with peaks in the thousands. A linear 12-bit lookup would quantize
            // those weak signals to zero before the log transform.
            bool wideLog = view.Scale == "LOG" && limit > 10;
            double range = limit * 100;
            const int levels = 4095;
            bool signed = AnalysisSigned(view.Layer);
            int center = signed ? levels : 0;
            int[] colors = new int[center + levels + 1];
            for (int i = 0; i <= levels; i++)
            {
                double x = (double)i / levels;
                double mapped = wideLog ? Math.Log(1 + range * x * x) / Math.Log(1 + range) : Transfer(x, view.Scale);
                if (signed)
                {
                    colors[center + i] = SignedColor(mapped).ToArgb();
                    colors[center - i] = SignedColor(-mapped).ToArgb();
                }
                else colors[i] = Ramp(view.Palette, Math.Pow(mapped, 1 / view.Gamma)).ToArgb();
            }
            int[] pixels = new int[w * h];
            for (int y = 0; y < h; y++)
            {
                token.ThrowIfCancellationRequested();
                int start = y, end = y;
                while (start > 0 && y - start < view.Radius && data.Events[start] == null) start--;
                while (end + 1 < h && end - y < view.Radius && data.Events[end + 1] == null) end++;
                for (int x = 0; x < w; x++)
                {
                    int i = y * w + x;
                    if (float.IsNaN(values[i]))
                    {
                        pixels[i] = ((x + y) % 8 < 4 ? Color.SlateGray : Color.DarkSlateGray).ToArgb();
                        continue;
                    }
                    double total = 0;
                    int n = 0;
                    for (int j = start; j <= end; j++)
                    {
                        float v = values[j * w + x];
                        if (!float.IsNaN(v)) { total += v; n++; }
                    }
                    double level = Math.Min(1, Math.Abs(total / n / limit));
                    int step = (int)((wideLog ? Math.Sqrt(level) : level) * levels);
                    pixels[i] = colors[center + (signed && total < 0 ? -step : step)];
                }
            }
            var bitmap = new Bitmap(w, h, PixelFormat.Format32bppArgb);
            try
            {
                var bits = bitmap.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.WriteOnly, bitmap.PixelFormat);
                try { Marshal.Copy(pixels, 0, bits.Scan0, pixels.Length); }
                finally { bitmap.UnlockBits(bits); }
                return new Frame { View = view, Bitmap = bitmap, Data = data, Limit = limit, Display = values, Profile = profile, Saturated = Array.Exists(values, v => !float.IsNaN(v) && Math.Abs(v) > limit) };
            }
            catch { bitmap.Dispose(); throw; }
        }

        void SetFrame(Frame next)
        {
            var previous = frame?.View;
            bool scaleChanged = frame?.Limit != next?.Limit || previous?.Palette != next?.View.Palette ||
                previous?.Mean != next?.View.Mean || previous?.Layer != next?.View.Layer;
            frame?.Bitmap.Dispose();
            frame = next;
            if (closed) return;
            if (next != null) DiscoverTracks(next.Data);
            if (scaleChanged || next!=null) UpdatePaletteScale();
            mapWarning.Text=Get("StudyFallback");
            mapWarning.Visible=next!=null && next.View.Layer==0 && mapDisplay.SelectedIndex>0;
            UpdatePointer(pointer, MapBounds());
            UpdateEvents();
            // The summed spectrum uses the selection, independent of the visible time window.
            var view = next?.View;
            if (previous != null && view != null && previous.Layer == 0 && view.Layer == 0 && HasPlot && previous.Map == view.Map && previous.SameGrid(view) &&
                previous.Left == view.Left && previous.Right == view.Right && previous.Scale == view.Scale &&
                previous.BandLow == view.BandLow && previous.BandHigh == view.BandHigh)
                canvas.Invalidate(new Rectangle(0, 0, canvas.Width, view.Map.Bottom + LineHeight + 2));
            else canvas.Invalidate();
        }

        bool colorsPending;

        // Finish a running render and take the latest slider values once.
        // Continuous dragging must not keep cancelling the underlying file read.
        void RequestColors()
        {
            if (render != null && !render.IsCancellationRequested) colorsPending = true;
            else RequestFrame();
        }

        enum RenderMode { Normal, Navigate, Follow, Resize }
        bool previewing, navigationPending;
        int? lastNavigation;

        // A single step need not wait for another wheel event. During a
        // burst, still let superseded full scans expire before opening a file.
        int NavigationDelay(long rows)
        {
            int now = Environment.TickCount;
            bool burst = lastNavigation.HasValue && unchecked((uint)(now - lastNavigation.Value)) < 150;
            lastNavigation = now;
            if (!burst || rows <= 512) return 0;
            return rows <= 8192 ? 25 : 90;
        }

        // Finish one bounded preview while the thumb or wheel moves. The viewport
        // fields hold only the newest destination, never a queue of intermediate steps.
        void Navigate()
        {
            if (previewing && render != null && !render.IsCancellationRequested)
                navigationPending = true;
            else RenderFrame(RenderMode.Navigate);
        }

        // In Docking MDI an inactive tab can still report Visible. A
        // separate split pane, on the other hand, really is on screen.
        bool OnScreen => Visible && (Pane == null || Pane.ActiveContent == this);
        RenderMode currentMode;
        RenderMode? pendingMode;

        void YieldRender()
        {
            if (closed || render == null || render.IsCancellationRequested) return;
            pendingMode = currentMode;
            render.Cancel();
        }

        internal void RefreshRenderPriority()
        {
            if (!started || closed) return;
            if (!OnScreen)
            {
                YieldRender();
                if (frame != null)
                {
                    pendingMode = RenderMode.Normal;
                    SetFrame(null);
                }
            }
            // Visible split panes must resume a deferred Follow without
            // inserting a sampled frame or changing the CPS scale.
            else if (pendingMode.HasValue) RenderFrame(pendingMode.Value);
        }

        void RequestFrame() => RenderFrame(RenderMode.Normal);

        async void RenderFrame(RenderMode mode)
        {
            if (closed || !started || count == 0 || stamp == null) return;
            var active = DockPanel?.ActiveDocument as DocWaterfall;
            if (!OnScreen || (active != null && active != this && active.render != null))
            {
                pendingMode = mode;
                render?.Cancel();
                return;
            }
            pendingMode = null;
            currentMode = mode;
            // Keep the single full-scan budget. Let a user request preempt
            // background scans, then refresh visible splits on their next poll.
            if (active == this && mode != RenderMode.Follow && DockPanel.DocumentsCount > 1)
                foreach (var document in DockPanel.Documents)
                    if (document is DocWaterfall other && other != this) other.YieldRender();
            bool navigating = mode == RenderMode.Navigate;
            long rows = bottom - top + 1;
            int delay = navigating ? NavigationDelay(rows) : 0;
            colorsPending = navigationPending = false;
            previewing = navigating;
            render?.Cancel();
            var job = render = new CancellationTokenSource();
            var token = job.Token;
            int end = Math.Min(ChannelLimit, right);
            if (end <= left) left = Math.Max(0, end - 1);
            // Scroll bar visibility determines the remaining map area.
            UpdateBarState();
            var map = MapBounds();
            var snapshot = stamp;
            var view = new View
            {
                Top = top, End = bottom + 1, Left = left, Right = end, Map = map,
                Width = Math.Min(1920, Math.Min(end - left, map.Width)),
                Height = (int)Math.Min(1080, Math.Min(bottom - top + 1, map.Height)),
                BandLow = bandLow, BandHigh = bandHigh, Mean = aggregate.SelectedIndex == 1,
                Radius = smoothing.Value, Palette = palette.SelectedIndex, Gain = (double)gain.Value,
                Gamma = (double)gamma.Value, Clip = (double)clip.Value, Scale = scale.Text
            };
            view.Layer = variability.Checked ? 2 : Math.Max(0,mapDisplay.SelectedIndex);
            // A selected reference is usable only after its comparison has completed.
            if (NeedsReference(view.Layer) &&
                (analysisBackground == null || comparison == null ||
                 view.Layer == 10 && (!comparison.Aligned || comparison.Suspect))) view.Layer = 0;
            if (view.Layer != 0)
            {
                view.Mean = true;
                view.Radius = 0;
            }
            if (analysisBackground != null)
            {
                view.Reference = analysisBackground;
                if (analysisBackground != null && analysisBackground.Seconds > 0)
                {
                    var counts = view.Layer == 10 && comparison?.Reference != null ? comparison.Reference
                        : Array.ConvertAll(analysisBackground.Counts, v => (double)v);
                    if (view.Layer != 10 || comparison?.Aligned == true && !comparison.Suspect)
                        view.ReferenceRates = Array.ConvertAll(counts, v => v / analysisBackground.Seconds);
                }
            }
            int displayCount = view.Layer == 0 ? (int)displayChannels.SelectedItem : channels;
            if (displayCount < channels)
            {
                // A zoomed viewport can cut through a bin. Sample it at screen
                // resolution so its edges still line up with the original axis.
                view.Width = Math.Min(1920, map.Width);
                if (left == 0 && end == channels) view.Width = Math.Min(view.Width, displayCount);
                view.DisplayBinWidth = (double)channels / displayCount;
                view.Grid = new WaterfallDisplayGrid(channels, displayCount, ChannelLimit, left, end, view.Width);
            }
            // Keep the entire displayed frame (including its coordinate system) until
            // the next one is ready. Equal pixel dimensions alone do not imply equal data.
            var reusable = frame != null && !frame.Data.Sampled && view.SameData(frame.View) ? frame.Data : null;
            bool keepRows = !navigating && (follow.Checked || allTime.Checked);
            var candidate = frame != null && !frame.Data.Sampled && view.SameProjection(frame.View)
                ? frame.Data : null;
            bool shift = navigating && reusable == null && completeScan.CurrentCount != 0 &&
                candidate?.CanShift(WaterfallRecording.WriterSession(snapshot.Source), snapshot.Rows,
                    view.Top, view.End, view.Height) == true;
            var prior = mode == RenderMode.Follow || shift ? candidate : null;
            try
            {
                if (reusable == null && (mode == RenderMode.Normal || mode == RenderMode.Resize))
                {
                    // Start a blank overview immediately. Still coalesce resize
                    // events inside Dock layout, where setting the label resets its width.
                    if (mode == RenderMode.Resize || frame != null || !snapshot.CanSummarize)
                        await Task.Delay(70, token);
                    status.Text = Get("Reading");
                }
                // Follow already has a frame. Sampling individual rows would briefly
                // change both the map intensity and the CPS scales on every append.
                // For short windows a sequential exact read is cheaper than
                // 128 seeks followed by a second scan. Keep coalescing input
                // until this bounded frame completes. If busy, preview first.
                bool shortScan = navigating && rows <= 512 && completeScan.CurrentCount != 0;
                bool quick = view.Layer == 0 && mode != RenderMode.Follow && !shortScan && !shift;
                if (quick && reusable == null && (view.Mean || view.Grid == null) &&
                    completeScan.CurrentCount != 0 &&
                    snapshot.Tree?.CanSkipPreview(view.Top, view.End, view.Height, !view.Mean) == true)
                    quick = previewing = false;
                bool defer = false;
                while (true)
                {
                    Frame next = await Task.Run(async () =>
                    {
                        // Allow navigation to settle while the UI paints the
                        // preview. A busy UI must not delay starting the scan.
                        if (defer) await Task.Delay(delay, token).ConfigureAwait(false);
                        if (reusable != null) return snapshot.Unchanged ? Raster(view, reusable, token) : null;
                        if (!quick) completeScan.Wait(token);
                        try
                        {
                            var tree = !quick && prior == null && (view.Mean || view.Grid == null)
                                ? snapshot.PrepareTree() : null;
                            bool bulkRead = tree != null && (tree.Bytes == 0 && view.Top == 0 && view.End == snapshot.Rows ||
                                view.End - view.Top < snapshot.Rows / 8);
                            using (var file = snapshot.OpenReader(token, bulkRead))
                            {
                                // The reader denies rename until disposed. Validate
                                // identity before looking up or storing even one node.
                                if (!snapshot.Unchanged) return null;
                                if (file.Count < view.End)
                                    throw new IOException(Get("Replaced"));
                                var data = WaterfallOverview.BuildView(file, view.Top, view.End - 1,
                                    view.Left, view.Right, view.Width, view.Height, view.BandLow, view.BandHigh,
                                    view.Mean, quick, token, navigating && quick, view.Grid, prior, tree, keepRows);
                                token.ThrowIfCancellationRequested();
                                return Raster(view, data, token);
                            }
                        }
                        finally { if (!quick) completeScan.Release(); }
                    }, token);
                    if (next == null || token.IsCancellationRequested || snapshot.Broken)
                    {
                        next?.Bitmap.Dispose();
                        if (!token.IsCancellationRequested) CheckSource();
                        return;
                    }
                    SetFrame(next);
                    var recording = Acquisition?.ActiveResultData.MeasurementController.Waterfall;
                    if (snapshot == stamp && !snapshot.Incomplete && recording != null)
                    {
                        long us = next.Data.RecordingTime(snapshot.Rows);
                        if (us >= 0) Interlocked.Exchange(ref snapshot.RecordedUs, us);
                        if (recording.RestoreTime(snapshot.Rows, (uint)snapshot.Header, us))
                            RecordingTimeChanged?.Invoke();
                    }
                    if (navigationPending) break;
                    previewing = false;
                    readyStatus = next.Data.Sampled ? Get("Sampled") : Format("Ready", count, view.Top + 1, view.End, formatName);
                    status.Text = readyStatus;
                    UpdateCursorInfo(MapBounds());
                    if (!next.Data.Sampled) break;
                    // Defer the full scan, never the first visual response.
                    defer = delay != 0;
                    quick = false;
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { if (!token.IsCancellationRequested) ShowError(ex); }
            finally
            {
                bool current = render == job && !token.IsCancellationRequested;
                bool move = current && navigationPending;
                bool repeat = current && colorsPending && frame != null && !frame.Data.Sampled;
                if (render == job)
                {
                    render = null;
                    previewing = false;
                    if (!move && !repeat) UpdateBarState();
                }
                job.Dispose();
                if (move) Navigate();
                else if (repeat) RequestFrame();
            }
        }
    }
}
