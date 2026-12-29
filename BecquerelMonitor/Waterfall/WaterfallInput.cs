using System;
using System.Drawing;
using System.Windows.Forms;
using static BecquerelMonitor.WaterfallText;

namespace BecquerelMonitor
{
    internal sealed partial class DocWaterfall
    {
        enum Drag { None, Rows, Band, Pan }
        Drag drag;
        enum Edge { None, Top, Bottom, Left, Right }
        Edge hotEdge;
        Point? pointer;
        bool OnBandEdge => hotEdge == Edge.Left || hotEdge == Edge.Right;
        bool OnTimeEdge => hotEdge == Edge.Top || hotEdge == Edge.Bottom;
        long grabbedRow;
        int grabbedChannel;
        Point anchor;
        long anchorRow, panTop, beforeClickFirst, beforeClickLast;
        bool rowClick;
        int anchorChannel, panLeft;

        readonly HScrollBar channelScroll = new HScrollBar { Visible = false };
        readonly VScrollBar timeScroll = new VScrollBar { Visible = false };
        readonly WaterfallScrollFace channelFace, timeFace;

        internal void RefreshScrollColors()
        {
            var colors = WaterfallScrollPalette.Current();
            channelFace.Apply(colors);
            timeFace.Apply(colors);
        }

        int ChannelLimit => hideLast.Checked && channels > 1 ? channels - 1 : channels;

        // A WinForms scroll bar stops at Maximum - LargeChange + 1. Only very
        // long recordings need scaling. Keep room for a native page increment.
        static void SyncScroll(ScrollBar scroll, long total, long start, long visible)
        {
            if (scroll.Capture) return;
            total = Math.Max(1, total);
            visible = Math.Max(1, Math.Min(visible, total));
            int units = (int)Math.Min(total, 1000000000L);
            int page = visible == total ? units :
                Math.Max(1, Math.Min(units - 1, (int)Math.Round((decimal)visible * units / total)));
            long travel = total - visible;
            bool resized = scroll.Maximum != units - 1 || scroll.LargeChange != page;
            scroll.Maximum = units - 1;
            scroll.LargeChange = page;
            scroll.Value = travel == 0 ? 0 : (int)Math.Round(
                (decimal)Math.Min(start, travel) * (units - page) / travel);
            scroll.Visible = scroll.Enabled = travel > 0;
            if (resized) scroll.Invalidate(true);
        }

        void ScrollView(object sender, ScrollEventArgs e)
        {
            var scroll = (ScrollBar)sender;
            if (closed || count == 0 || !scroll.Enabled || e.Type == ScrollEventType.EndScroll) return;
            bool vertical = scroll == timeScroll;
            long total = vertical ? count : ChannelLimit;
            long visible = vertical ? bottom - top + 1 : Math.Min(ChannelLimit, right) - left;
            long start = vertical ? top : left;
            long travel = total - visible;
            int range = scroll.Maximum - scroll.LargeChange + 1;
            if (range <= 0 || travel <= 0) return;
            long next;
            switch (e.Type)
            {
                case ScrollEventType.SmallIncrement: next = start + 1; break;
                case ScrollEventType.SmallDecrement: next = start - 1; break;
                case ScrollEventType.LargeIncrement: next = start + visible; break;
                case ScrollEventType.LargeDecrement: next = start - visible; break;
                default: next = (long)Math.Round((decimal)e.NewValue * travel / range); break;
            }
            next = Math.Max(0, Math.Min(next, travel));
            e.NewValue = (int)Math.Round((decimal)next * range / travel);
            if (next == start) return;
            if (vertical)
            {
                follow.Checked = false;
                top = next;
                bottom = next + visible - 1;
            }
            else
            {
                left = (int)next;
                right = (int)(next + visible);
            }
            Navigate();
            if (e.Type == ScrollEventType.ThumbTrack)
                status.Text = vertical ? Format("ScrollRows", next + 1, next + visible, total) :
                    Format("ScrollChannels", next, next + visible - 1, total);
        }

        void SetupCanvas()
        {
            canvas.Controls.Add(cursorInfo);
            cursorInfo.Paint += DrawCursorInfo;
            canvas.Paint += PaintView;
            canvas.Resize += (s, e) => RenderFrame(RenderMode.Resize);
            canvas.MouseWheel += (s, e) =>
            {
                if (frame == null) return;
                var map = MapBounds();
                double factor = e.Delta > 0 ? WheelStep : 1 / WheelStep;
                if (e.Y > map.Bottom || (ModifierKeys & Keys.Control) != 0)
                    ZoomX(factor, Fraction(e.X, map.Left, map.Width));
                else ZoomTime(factor, Fraction(e.Y, map.Top, map.Height));
            };
            canvas.MouseDown += MouseStart;
            canvas.MouseMove += MouseUpdate;
            canvas.MouseUp += MouseFinish;
            canvas.MouseLeave += (s, e) => UpdatePointer(null, MapBounds());
            canvas.MouseCaptureChanged += (s, e) =>
            {
                if (canvas.Capture || drag == Drag.None) return;
                var interrupted = drag;
                drag = Drag.None;
                UpdatePointer(null, MapBounds());
                if (interrupted == Drag.Rows && !pickingReference) SelectRows(First, Last);
                if (interrupted == Drag.Band) RequestFrame();
            };
            SetupContextMenu();
        }

        void SetupContextMenu()
        {
            var menu = canvas.ContextMenuStrip = new ContextMenuStrip { ShowItemToolTips = true };
            double focusX = 0.5, focusTime = 0.5;
            void Command(string key, string tip, Action run, Func<bool> enabled, string gesture = null)
            {
                var item = new ToolStripMenuItem(Get(key), null, (s, e) => run()) { Name = key };
                if (gesture != null) item.ShortcutKeyDisplayString = Get(gesture);
                SetItemTip(item, tip);
                menu.Items.Add(item);
                menu.Opening += (s, e) => item.Enabled = enabled();
            }

            menu.Opening += (s, e) =>
            {
                var point = canvas.PointToClient(Cursor.Position);
                var map = MapBounds();
                focusX = point.X >= map.Left && point.X < map.Right ? Fraction(point.X, map.Left, map.Width) : 0.5;
                focusTime = point.Y >= map.Top && point.Y < map.Bottom ? Fraction(point.Y, map.Top, map.Height) : 0.5;
            };
            Command("AnalysisSelected", "AnalysisPageTip", AnalyzeSelection, () => count > 0);
            Command("DriftCorrection", "DriftHint", OpenDriftCorrection, () => count > 0 && !RecordingNow);
            Command("AnalysisManual", "AnalysisPageTip", CompareSelection, () => count > 0);
            Command("Create", "CreateTip", ExportSelection, () => create.Enabled);
            Command("MenuPin", "PinTip", PinBackground, () => pin.Enabled);
            Command("Clear", "ClearTip", ClearBackground, () => Background != null);
            menu.Items.Add(new ToolStripSeparator());
            Command("FitRows", "FitRowsTip", FitRows, () => fitSelection.Enabled, "DoubleClick");
            Command("MenuFitBand", "BandZoomTip", FitBand, () => fitBand.Enabled);
            Command("All", "AllTip", allTime.PerformClick, () => allTime.Enabled && !allTime.Checked);
            Command("FitX", "FitXTip", FitChannels, () => fitChannels.Enabled);
            menu.Items.Add(new ToolStripSeparator());
            Command("MenuTimeIn", "ZoomTimeInTip", () => ZoomTime(WheelStep, focusTime), () => zoomTimeIn.Enabled, "WheelUp");
            Command("MenuTimeOut", "ZoomTimeOutTip", () => ZoomTime(1 / WheelStep, focusTime), () => zoomTimeOut.Enabled, "WheelDown");
            Command("MenuXIn", "HorizontalTip", () => ZoomX(WheelStep, focusX), () => zoomXIn.Enabled, "CtrlWheelUp");
            Command("MenuXOut", "HorizontalTip", () => ZoomX(1 / WheelStep, focusX), () => zoomXOut.Enabled, "CtrlWheelDown");
        }

        const double WheelStep = 0.65;
        void FitBand()
        {
            if (bandLow >= ChannelLimit) return;
            left = bandLow;
            right = bandHigh;
            Navigate();
        }
        void FitChannels() { left = 0; right = channels; Navigate(); }
        void FitTime()
        {
            if (!allTime.Checked || count == 0) return;
            top = 0;
            bottom = count - 1;
            Navigate();
        }

        static double Fraction(int pos, int start, int span) =>
            Math.Min(1, Math.Max(0, (double)(pos - start) / span));

        // Interior boundaries may be aligned to cache blocks. Use the same piecewise
        // transform for pointing, drag handles and highlights, including partial end blocks.
        long HitRow(int y, Rectangle map)
        {
            double pos = Fraction(y, map.Top, map.Height) * frame.Height;
            int bin = Math.Min(frame.Height - 1, (int)pos);
            long start = frame.Row(bin), end = frame.Row(bin + 1);
            return Math.Min(end - 1, start + (long)((pos - bin) * (end - start)));
        }

        int RowY(long row, Rectangle map)
        {
            if (row <= frame.View.Top) return map.Top;
            if (row >= frame.View.End) return map.Bottom;
            int bin = Array.BinarySearch(frame.Data.Bounds, row);
            if (bin < 0) bin = ~bin - 1;
            double offset = (row - frame.Row(bin)) / (double)(frame.Row(bin + 1) - frame.Row(bin));
            return map.Top + (int)Math.Round((bin + offset) * map.Height / frame.Height);
        }

        int HitChannel(int x, Rectangle map) => Math.Min(frame.View.Right - 1, frame.View.Left +
            (int)(Fraction(x, map.Left, map.Width) * (frame.View.Right - frame.View.Left)));

        // Use the rendered coordinates, including the exclusive end of each range.
        // At crossings the nearest visible edge wins. Shift always starts a new band.
        Edge EdgeAt(Point point, Rectangle map)
        {
            if (frame == null || (ModifierKeys & Keys.Shift) != 0) return Edge.None;
            var view = frame.View;
            int radius = ScalePixels(5);
            int distance = radius + 1;
            Edge edge = Edge.None;
            void Consider(Edge candidate, int delta)
            {
                // Two boundaries can occupy the same pixel at overview zoom.
                // Approach from either side to choose the corresponding edge.
                bool farSide = delta > 0 && ((edge == Edge.Top && candidate == Edge.Bottom) ||
                    (edge == Edge.Left && candidate == Edge.Right));
                if (Math.Abs(delta) > distance || (Math.Abs(delta) == distance && !farSide)) return;
                distance = Math.Abs(delta);
                edge = candidate;
            }
            if (point.X >= map.Left && point.X <= ChartRight)
            {
                if (First >= view.Top && First < view.End)
                    Consider(Edge.Top, point.Y - RowY(First, map));
                if (Last >= view.Top && Last < view.End)
                    Consider(Edge.Bottom, point.Y - RowY(Last + 1, map));
            }
            var plot = SpectrumBounds(map);
            if ((point.Y >= map.Top && point.Y <= map.Bottom) ||
                (HasPlot && point.Y >= plot.Top && point.Y <= plot.Bottom))
            {
                if (bandLow >= view.Left && bandLow < view.Right)
                    Consider(Edge.Left, point.X - BandX(bandLow, map));
                if (bandHigh > view.Left && bandHigh <= view.Right)
                    Consider(Edge.Right, point.X - BandX(bandHigh, map));
            }
            return edge;
        }

        void UpdatePointer(Point? point, Rectangle map)
        {
            // Moving the guide needs only the old and new strips of the rendered map.
            void InvalidateGuides(Point? position)
            {
                if (frame == null || !position.HasValue || !map.Contains(position.Value)) return;
                canvas.Invalidate(new Rectangle(map.Left, position.Value.Y, map.Width, 1));
                canvas.Invalidate(new Rectangle(position.Value.X, map.Top, 1, map.Height));
            }
            if (point != pointer)
            {
                InvalidateGuides(pointer);
                pointer = point;
                InvalidateGuides(pointer);
            }
            var edge = drag != Drag.None ? hotEdge :
                point.HasValue ? EdgeAt(point.Value, map) : Edge.None;
            SetHotEdge(edge, map);
            UpdateCursorInfo(map);
        }

        void SetHotEdge(Edge next, Rectangle map)
        {
            if (hotEdge != next)
            {
                hotEdge = next;
                canvas.Invalidate();
            }
            bool onMap = frame != null && pointer.HasValue && map.Contains(pointer.Value);
            var cursor = OnTimeEdge ? Cursors.SizeNS : OnBandEdge ? Cursors.SizeWE :
                onMap ? Cursors.Cross : Cursors.Default;
            if (canvas.Cursor != cursor) canvas.Cursor = cursor;
        }

        // Keep the grab offset within the hit area. A click without movement
        // must never round an edge to a different row or channel.
        long DragRow(int y, Rectangle map)
        {
            if (!OnTimeEdge) return HitRow(y, map);
            if (y == anchor.Y) return grabbedRow;
            int edge = hotEdge == Edge.Top ? RowY(grabbedRow, map) : RowY(grabbedRow + 1, map) - 1;
            return HitRow(edge + y - anchor.Y, map);
        }

        int DragChannel(int x, Rectangle map)
        {
            if (!OnBandEdge) return HitChannel(x, map);
            var view = frame.View;
            int delta = (int)Math.Round((x - anchor.X) * (double)(view.Right - view.Left) / map.Width);
            return Math.Max(view.Left, Math.Min(view.Right - 1, grabbedChannel + delta));
        }

        void MouseStart(object sender, MouseEventArgs e)
        {
            canvasTips.Active = false;
            bool secondRowClick = rowClick && e.Clicks == 2 && e.Button == MouseButtons.Left;
            rowClick = false;
            if (frame == null || e.Button == MouseButtons.Right) return;
            canvas.Focus();
            var map = MapBounds();
            // The first click has already selected one row. Zoom to the interval
            // that existed before that click, and ignore the second mouse-up.
            if (secondRowClick && e.Y <= map.Bottom && (ModifierKeys & Keys.Shift) == 0)
            {
                if (activeHit == null) SelectRows(beforeClickFirst, beforeClickLast);
                FitRows();
                return;
            }
            UpdatePointer(e.Location, map);
            if (e.Button != MouseButtons.Left) SetHotEdge(Edge.None, map);
            anchor = e.Location;
            anchorChannel = HitChannel(e.X, map);
            anchorRow = HitRow(e.Y, map);
            if (e.Button == MouseButtons.Middle)
            {
                panTop = top; panLeft = left;
                drag = Drag.Pan;
            }
            else if (OnBandEdge || (!OnTimeEdge && (e.Y > map.Bottom || (ModifierKeys & Keys.Shift) != 0)))
            {
                drag = Drag.Band;
                if (OnBandEdge)
                {
                    anchorChannel = hotEdge == Edge.Left ? bandHigh - 1 : bandLow;
                    grabbedChannel = hotEdge == Edge.Left ? bandLow : bandHigh - 1;
                }
            }
            else
            {
                if (!pickingReference && activeHit != null && card.Visible)
                {
                    rowClick = true;
                    return;
                }
                rowClick = e.Button == MouseButtons.Left;
                beforeClickFirst = First;
                beforeClickLast = Last;
                drag = Drag.Rows;
                if (OnTimeEdge)
                {
                    anchorRow = hotEdge == Edge.Top ? Last : First;
                    grabbedRow = hotEdge == Edge.Top ? First : Last;
                }
            }
            canvas.Capture = true;
        }

        void MouseUpdate(object sender, MouseEventArgs e)
        {
            var map = MapBounds();
            UpdatePointer(e.Location, map);
            if (frame == null) return;
            UpdateCanvasTip(e.Location, map);
            if (drag == Drag.Rows)
            {
                long row = DragRow(e.Y, map);
                if (pickingReference) { DragReference(row); return; }
                follow.Checked = false;
                if (activeHit != null) { StopComparison(); ShowJournal(false); RequestFrame(); }
                First = Math.Min(anchorRow, row); Last = Math.Max(anchorRow, row);
                sum?.Cancel(); Selection = null;
                RefreshTools();
                canvas.Invalidate();
            }
            else if (drag == Drag.Band)
            {
                int ch = DragChannel(e.X, map);
                bandLow = Math.Min(anchorChannel, ch); bandHigh = Math.Max(anchorChannel, ch) + 1;
                UpdateBandFields();
                canvas.Invalidate();
            }
        }

        void MouseFinish(object sender, MouseEventArgs e)
        {
            var action = drag;
            drag = Drag.None;
            canvas.Capture = false;
            if (frame == null) { UpdatePointer(e.Location, MapBounds()); return; }
            if (action == Drag.None) return;
            var map = MapBounds();
            if (action == Drag.Rows)
            {
                long row = DragRow(e.Y, map);
                if (HitRow(anchor.Y, map) != row) rowClick = false;
                if (pickingReference) DragReference(row);
                else SelectRows(anchorRow, row);
            }
            if (action == Drag.Band)
            {
                int channel = DragChannel(e.X, map);
                if (!OnBandEdge || channel != grabbedChannel || frame.View.BandLow != bandLow || frame.View.BandHigh != bandHigh)
                    SetBand(Math.Min(channel, anchorChannel), Math.Max(channel, anchorChannel) + 1);
            }
            if (action == Drag.Pan)
            {
                long n = bottom - top + 1;
                int width = Math.Min(ChannelLimit, right) - left;
                top = Math.Max(0, Math.Min(count - n, panTop + (anchor.Y - e.Y) * n / map.Height));
                left = Math.Max(0, Math.Min(ChannelLimit - width, panLeft + (anchor.X - e.X) * width / map.Width));
                bottom = top + n - 1;
                right = width == ChannelLimit ? channels : left + width;
                follow.Checked = false;
                Navigate();
            }
            UpdatePointer(e.Location, map);
        }

        void FitRows()
        {
            if (count == 0) return;
            follow.Checked = false;
            allTime.Checked = false;
            top = First; bottom = Last;
            Navigate();
        }

        void ZoomTime(double factor, double focus)
        {
            if (count == 0) return;
            long old = bottom - top + 1;
            long rows = Math.Max(1, Math.Min(count, (long)Math.Round(old * factor)));
            if (rows != old) allTime.Checked = false;
            top = Math.Max(0, Math.Min(count - rows, top + (long)Math.Round(focus * (old - rows))));
            bottom = top + rows - 1;
            follow.Checked = false;
            Navigate();
        }

        void ZoomX(double factor, double focus)
        {
            int old = Math.Min(ChannelLimit, right) - left;
            int width = Math.Max(1, Math.Min(ChannelLimit, (int)Math.Round(old * factor)));
            left = Math.Max(0, Math.Min(ChannelLimit - width, left + (int)Math.Round(focus * (old - width))));
            right = width == ChannelLimit ? channels : left + width;
            Navigate();
        }
    }
}
