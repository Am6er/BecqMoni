using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;
using static BecquerelMonitor.WaterfallText;

namespace BecquerelMonitor
{
    internal sealed partial class DocWaterfall
    {
        static readonly Color Ink = Color.FromArgb(234, 241, 252);
        static readonly Color[] Lines = { Color.Gold, Color.SpringGreen, Color.DeepSkyBlue, Color.Coral, Color.Khaki, Color.Plum, Color.Aquamarine };
        static readonly Color Grid = Color.FromArgb(80, 102, 130);
        int LineHeight => canvas.Font.Height + 4;
        int ChartRight => canvas.Width - 12;
        int TimeBarSpace => timeScroll.Visible ? ScalePixels(4) + timeScroll.Width : 0;
        int TracksLeft(Rectangle map) => map.Right + TimeBarSpace;

        int ChannelBarSpace => channelScroll.Visible ? ScalePixels(4) + channelScroll.Height : 0;
        // Reuse the gap above the title, leaving three pixels on each side of the text.
        int SpectrumGap => Math.Max(2 * LineHeight, ChannelBarSpace + LineHeight + 6);

        void PositionScrollBars()
        {
            if (!timeScroll.Visible && !channelScroll.Visible) return;
            var map = MapBounds();
            if (timeScroll.Visible)
                timeScroll.SetBounds(canvas.Left + TracksLeft(map) - timeScroll.Width,
                    canvas.Top + map.Top, timeScroll.Width, map.Height);
            if (channelScroll.Visible)
                channelScroll.SetBounds(canvas.Left + map.Left, canvas.Top + map.Bottom + ScalePixels(4),
                    map.Width, channelScroll.Height);
        }

        bool HasPlot => spectrum.Checked && canvas.Height >= 16 * LineHeight;
        int TrackCount => graphs.Checked ? selectedTracks.Count : 0;

        Rectangle MapBounds()
        {
            int header = LineHeight * 2 + 5;
            int spectrumSpace = HasPlot ? Math.Max(7 * LineHeight, canvas.Height / 3) - 2 * LineHeight : 0;
            int x = LineHeight * 5;
            int width = Math.Max(1, ChartRight - x - TimeBarSpace);
            int side = Math.Min(width * 2 / 5, TrackCount * LineHeight * 7);
            return new Rectangle(x, header, width - side, Math.Max(1, canvas.Height - header - SpectrumGap - spectrumSpace));
        }

        Rectangle SpectrumBounds(Rectangle map) => new Rectangle(map.Left, map.Bottom + SpectrumGap,
            map.Width, Math.Max(1, canvas.Height - map.Bottom - SpectrumGap - LineHeight - 4));

        int ScalePixels(int pixels) => Math.Max(1, (pixels * canvas.DeviceDpi + 48) / 96);

        int BandX(int channel, Rectangle plot)
        {
            var v = frame.View;
            int visible = Math.Max(v.Left, Math.Min(v.Right, channel));
            return plot.Left + (visible - v.Left) * plot.Width / (v.Right - v.Left);
        }

        string TimeLabel(int row)
        {
            long t = frame.Data.Times[row];
            if (t <= 0 || t > 253402300799L) return "#" + (frame.Row(row) + 1).ToString(Inv);
            if (relative.Checked && frame.Data.Times[0] > 0)
                return (t - frame.Data.Times[0]).ToString(Inv) + " s";
            bool days = Math.Abs(frame.Data.Times[frame.Height - 1] - frame.Data.Times[0]) >= 86400;
            return DateTimeOffset.FromUnixTimeSeconds(t).LocalDateTime.ToString(days ? "dd.MM HH:mm" : "HH:mm:ss", Inv);
        }

        void TextAt(Graphics g, string value, Color color, int x, int y, int width, TextFormatFlags align = TextFormatFlags.Left)
        {
            if (width <= 0) return;
            TextRenderer.DrawText(g, value, canvas.Font, new Rectangle(x, y, width, LineHeight), color,
                align | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis |
                TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);
        }

        static void DrawPalette(Graphics g, Rectangle area, int index)
        {
            if (area.Width < 2 || area.Height < 1) return;
            using (var pen = new Pen(Color.Empty))
                for (int i = 0; i < area.Width; i++)
                {
                    pen.Color = index < 0 ? SignedColor(2.0 * i / (area.Width - 1) - 1) : Ramp(index, (double)i / (area.Width - 1));
                    g.DrawLine(pen, area.Left + i, area.Top, area.Left + i, area.Bottom - 1);
                }
        }

        static string MapUnit(int layer)
        {
            switch(layer)
            {
                case 11: return Get("MapCountsUnit");
                case 0: return Get("Cps");
                case 1: case 3: case 9: case 10: return Get("Cps");
                case 2: case 5: return "SDU";
                case 6: return "q";
                case 4: return "%";
                case 7: return Get("MapDevianceUnit");
                case 8: return Get("MapFractionUnit");
                default: return "";
            }
        }
        string LimitText => (AnalysisSigned(frame.View.Layer) ? "±" : "≤") + frame.Limit.ToString("G4", Inv) + " " + MapUnit(frame.View.Layer);
        internal string MapHint(Point point,Rectangle map)
        {
            if(frame==null || !map.Contains(point)) return Get("MapTip");
            var v=frame.View;var data=frame.Data;
            int x=Math.Min(v.Width-1,(int)(Fraction(point.X,map.Left,map.Width)*v.Width));
            int y=Math.Min(frame.Height-1,(int)(Fraction(point.Y,map.Top,map.Height)*frame.Height));
            AnalysisCell(v,data,x,y,out double observed,out double expected,out double value);
            double seconds=data.Exposure[y];
            int a=AnalysisStart(v,x), b=a+AnalysisWidth(v,x);
            double low=a,high=b;
            if(v.Grid!=null)
            {
                low=v.Grid.First[x]*v.DisplayBinWidth;
                high=Math.Min(v.Grid.Limit,v.Grid.End[x]*v.DisplayBinWidth);
                a=(int)Math.Floor(low);b=(int)Math.Ceiling(high);
            }
            string F(double z) => double.IsNaN(z)||double.IsInfinity(z) ? "—" : z.ToString("G5",Inv);
            string time=TimeLabel(y);
            if(data.Times[y]>0 && data.Times[y]<=253402300799L)
                time=DateTimeOffset.FromUnixTimeSeconds(data.Times[y]).UtcDateTime.ToString("yyyy-MM-dd HH:mm:ss",Inv)+" UTC";
            string energyText=calibration==null ? "" : "\nkeV "+F(calibration.ChannelToEnergy(a))+"–"+F(calibration.ChannelToEnergy(Math.Max(a,b-1)));
            if (v.Layer==0) return time+" · "+Get(v.Mean ? "Mean":"Maximum")+"  "+F(data.Values[y*v.Width+x])+" "+Get("Cps")+energyText+"\n"+Get("MapTip");
            string quality=comparison==null ? Get("MapNoCorrection") : comparison.Suspect ? Get("MapSuspect") :
                v.Layer==10 && comparison.Aligned ? Get("MapAligned") : Get("MapNoCorrection");
            return time+" | "+Get("MapExposure")+" "+F(seconds)+" s\n"+Get("CursorChannel")+" "+F(low)+"–"+F(high)
                +energyText+"\n"+Get("MapObserved")+" "+F(observed)+" | "+Get("MapExpected")+" "+F(expected)
                +"\n"+Get("MapDifference")+" "+F((observed-expected)/seconds)+" "+Get("Cps")
                +" | "+F(value)+" "+MapUnit(v.Layer)+"\n"+Get("MapQuantity")+" "+Get(MapKeys[v.Layer])
                +" | "+Get("MapSum")+" | "+quality+(frame.Saturated ? " | "+Get("MapSaturated") : "");
        }
        static readonly string[] MapKeys = { "MapStandard", "MapDelta", "MapSdu", "MapRate", "MapRelative", "MapPearson", "MapPositive", "MapPoisson", "MapShape", "MapBackground", "MapCorrected", "MapRaw" };
        void UpdatePaletteScale()
        {
            // Keep the scale in sync with the displayed frame while a new one is rendering.
            paletteScale.Text = frame == null ? "—" : LimitText + (frame.Saturated ? "  ≥" : "") + "  ·  " + Get(frame.View.Layer == 0 ? (frame.View.Mean ? "Mean" : "Maximum") : "MapSum");
            paletteScale.AccessibleName = Get("Palette") + "  0 – " + paletteScale.Text;
            paletteScale.Invalidate();
        }

        void PaintPaletteScale(object sender, PaintEventArgs e)
        {
            var size = paletteScale.ClientSize;
            var font = paletteScale.Font;
            int y = size.Height - font.Height;
            DrawPalette(e.Graphics, new Rectangle(0, 0, size.Width, y - 2),
                frame != null && AnalysisSigned(frame.View.Layer) ? -1 : frame?.View.Palette ?? Math.Max(0, palette.SelectedIndex));
            const TextFormatFlags flags = TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix;
            TextRenderer.DrawText(e.Graphics, frame != null && AnalysisSigned(frame.View.Layer) ? "−" : "0", font, new Point(0, y), paletteScale.ForeColor, flags);
            TextRenderer.DrawText(e.Graphics, paletteScale.Text, font,
                new Rectangle(font.Height, y, Math.Max(0, size.Width - font.Height), font.Height),
                paletteScale.ForeColor, flags | TextFormatFlags.Right | TextFormatFlags.EndEllipsis);
        }

        void PaintView(object sender, PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            var map = MapBounds();
            if (frame == null)
            {
                if (SourcePath == null)
                    TextRenderer.DrawText(g, Get("StartHint"), Font, Rectangle.Inflate(canvas.ClientRectangle, -20, -12),
                        Ink, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.WordBreak);
                else TextAt(g, error ?? status.Text, Ink, 12, 12, canvas.Width - 24);
                return;
            }
            int h = LineHeight;
            var view = frame.View;
            bool mapOnly = map.Contains(e.ClipRectangle);
            if (!mapOnly)
            {
                if (e.ClipRectangle.Top < map.Top)
                {
                    DrawGestureHints(g, map);
                    if (e.ClipRectangle.Bottom < map.Top - ScalePixels(2)) return;
                }
                TextAt(g, relative.Checked ? "Δt" : Get("Time"), Ink, 2, h, map.Left - 4);
            }
            g.InterpolationMode = InterpolationMode.NearestNeighbor;
            g.PixelOffsetMode = PixelOffsetMode.Half;
            g.DrawImage(frame.Bitmap, map, 0, 0, frame.Bitmap.Width, frame.Bitmap.Height, GraphicsUnit.Pixel);
            g.PixelOffsetMode = PixelOffsetMode.Default;
            g.DrawRectangle(Pens.SlateGray, map);
            if (!mapOnly)
            {
                if (TrackCount > 0) DrawTracks(g, map);
                DrawTimeAxis(g, map);
            }

            DrawRange(g, map, First, Last, false);
            if (pickingReference) DrawRange(g, map, (long)pickFirst.Value - 1, (long)pickLast.Value - 1, true);
            else if (analysisBackground != null || shiftReference != null)
            {
                foreach (var range in analysisRanges) DrawRange(g, map, range.First, range.Last, true, shiftReference != null);
            }
            else if (Background != null && BackgroundPath == null) DrawRange(g, map, bgFirst, bgLast, true);
            DrawBand(g, map);
            if (OnTimeEdge)
            {
                if (First >= view.Top && First < view.End)
                    DrawGrip(g, map, RowY(First, map), true);
                if (Last >= view.Top && Last < view.End)
                    DrawGrip(g, map, RowY(Last + 1, map), true);
            }
            if (pointer.HasValue && map.Contains(pointer.Value))
                DrawCrosshair(g, map, pointer.Value);
            if (mapOnly) return;
            int axisY = map.Bottom + ChannelBarSpace + 3;
            if (HasPlot)
            {
                var plot = SpectrumBounds(map);
                if (frame.Profile != null || comparison != null)
                    TextAt(g, AnalysisPlotTitle(), Ink, plot.Left, plot.Top - LineHeight - 3, plot.Width);
                else if (shiftReference != null)
                    TextAt(g, Format("ShiftOverlay",RangeText()), Ink, plot.Left, plot.Top - LineHeight - 3, plot.Width);
                else if (Selection != null)
                    TextAt(g, Get(Subtract ? "Net" : "Sum") + "   ·   " + Get(cps.Checked ? "Cps" : "Counts") +
                        (Background != null && preview.SelectedIndex == 0 ? "    + " + Get("Background") : ""),
                        Ink, plot.Left, plot.Top - LineHeight - 3, plot.Width);
                if (e.ClipRectangle.Bottom <= plot.Top - LineHeight / 2) return;
                if (frame.Profile != null) DrawVariability(g, plot);
                else if (comparison != null) DrawComparison(g, plot);
                else if (shiftReference != null)
                    DrawPair(g, plot, view.Left, view.Right, 1, view.Scale, analysisSample, shiftReference, null);
                else DrawSpectrum(g, plot);
                DrawBand(g, plot);
                axisY = plot.Bottom + 1;
                if (ChartRight - TracksLeft(map) > 135) DrawStats(g, map);
            }
            int ticks = Math.Max(1, Math.Min(8, map.Width / 90));
            for (int i = 0; i <= ticks; i++)
            {
                int c = view.Left + (view.Right - 1 - view.Left) * i / ticks;
                int x = map.Left + map.Width * i / ticks;
                TextAt(g, Axis(c).ToString("0.#", Inv), Ink, x - 38, axisY, 76, TextFormatFlags.HorizontalCenter);
            }
            TextAt(g, kev.Text, Ink, 3, axisY, map.Left - 12);
        }


        void DrawTimeAxis(Graphics g, Rectangle map)
        {
            int nextLabel = 0, h = LineHeight;
            for (int i = 0; i < frame.Height; i++)
            {
                int y = map.Top + i * map.Height / frame.Height;
                if (y < nextLabel) continue;
                TextAt(g, TimeLabel(i), Ink, 1, y - h / 2, map.Left - ScalePixels(7), TextFormatFlags.Right);
                nextLabel = y + Math.Max(2 * h, map.Height / 9);
            }

            // Keep even dense, alternating warnings outside both the map and the tracks.
            for (int i = 0, end; i < frame.Height; i = end)
            {
                end = frame.EventEnd(i);
                string code = frame.Data.Events[i];
                if (code == null) continue;
                int y = map.Top + i * map.Height / frame.Height;
                int bottom = map.Top + end * map.Height / frame.Height;
                bool single = end == i + 1;
                int width = ScalePixels(single ? 5 : 3);
                int height = single ? Math.Min(ScalePixels(2), map.Bottom - y) : bottom - y;
                var brush = code == "WaterfallEventCrcError" ? Brushes.Salmon : Brushes.Khaki;
                g.FillRectangle(brush, map.Left - ScalePixels(2) - width, y, width, Math.Max(1, height));
            }
        }

        static void DrawCrosshair(Graphics g, Rectangle map, Point point)
        {
            // Alternating dark and light strokes stay visible on both ends of the palette.
            using (var shade = new Pen(Color.FromArgb(86, 0, 12, 32)))
            using (var dots = new Pen(Color.FromArgb(185, Color.White)) { DashPattern = new[] { 2f, 4f } })
            {
                g.DrawLine(shade, map.Left, point.Y, map.Right - 1, point.Y);
                g.DrawLine(shade, point.X, map.Top, point.X, map.Bottom - 1);
                g.DrawLine(dots, map.Left, point.Y, map.Right - 1, point.Y);
                g.DrawLine(dots, point.X, map.Top, point.X, map.Bottom - 1);
            }
        }

        void DrawRange(Graphics g, Rectangle map, long start, long last, bool bg, bool overlay = false)
        {
            if (last < frame.View.Top || start >= frame.View.End) return;
            int y = RowY(start, map);
            int y2 = RowY(last + 1, map);
            int height = Math.Max(1, y2 - y);
            var color = bg ? Color.Cyan : Color.Orange;
            using (var pen = new Pen(color, ScalePixels(bg ? 2 : 3)))
            using (var brush = new SolidBrush(Color.FromArgb(48, color)))
            {
                if (bg) pen.DashStyle = DashStyle.Dash;
                g.DrawRectangle(pen, map.X, y, map.Width, height);
                int tracksLeft = TracksLeft(map);
                g.FillRectangle(brush, tracksLeft, y, Math.Max(0, ChartRight - tracksLeft), height);
                if (height >= LineHeight && map.Width > 150)
                    TextAt(g, (bg ? Get(overlay ? "ShiftMapReference" : "Background") + " " : "") + Format("Rows", start + 1, last + 1),
                        color, map.Right - 185, y + 1, 180, TextFormatFlags.Right);
            }
        }

        void DrawGrip(Graphics g, Rectangle plot, int position, bool horizontal)
        {
            int length = Math.Min(ScalePixels(52), horizontal ? plot.Width : plot.Height);
            int thickness = ScalePixels(6);
            if (horizontal)
                g.FillRectangle(Brushes.Orange, plot.Left + (plot.Width - length) / 2,
                    position - thickness / 2, length, thickness);
            else
                g.FillRectangle(Brushes.Gold, position - thickness / 2,
                    plot.Top + (plot.Height - length) / 2, thickness, length);
        }

        void DrawBand(Graphics g, Rectangle plot)
        {
            var v = frame.View;
            bool full = bandHigh - bandLow == channels;
            if (bandHigh <= v.Left || bandLow >= v.Right || (full && !OnBandEdge)) return;
            int a = BandX(bandLow, plot), b = BandX(bandHigh, plot);
            if (!full)
                using (var brush = new SolidBrush(Color.FromArgb(35, Color.Gold)))
                    g.FillRectangle(brush, a, plot.Top, b - a, plot.Height);
            using (var pen = new Pen(Color.Gold, ScalePixels(3)))
            {
                if (bandLow >= v.Left) g.DrawLine(pen, a, plot.Top, a, plot.Bottom);
                if (bandHigh <= v.Right) g.DrawLine(pen, b, plot.Top, b, plot.Bottom);
            }
            if (OnBandEdge)
            {
                if (bandLow >= v.Left) DrawGrip(g, plot, a, false);
                if (bandHigh <= v.Right) DrawGrip(g, plot, b, false);
            }
        }

        void DrawTracks(Graphics g, Rectangle map)
        {
            var d = frame.Data;
            int index = 0;
            foreach (string key in selectedTracks)
            {
                int k = Array.IndexOf(BaseTracks, key);
                var series = TrackValues(d, key, k);
                var color = k >= 0 ? Lines[k] : Lines[2 + index];
                int width = (ChartRight - TracksLeft(map)) / TrackCount;
                int x = TracksLeft(map) + width * index++ + 6;
                width -= 10;
                if (width < 10) continue;
                TextAt(g, TrackLabel(key), color, x, 0, width, TextFormatFlags.HorizontalCenter);
                TextAt(g, TrackUnit(key), Ink, x, LineHeight, width, TextFormatFlags.HorizontalCenter);
                if (!series.Any(value => !double.IsNaN(value) && !double.IsInfinity(value)))
                {
                    TextAt(g, "—", color, x, map.Bottom + 2, width, TextFormatFlags.HorizontalCenter);
                    continue;
                }
                var range = common.Checked && (k == 0 || k == 1) ? d.Band.Concat(d.Rate) : series;
                var values = range.Where(v => !double.IsNaN(v) && !double.IsInfinity(v));
                double min = values.Min(), max = values.Max();
                if (graphsFromZero.Checked)
                {
                    // Include zero without clipping sub-zero temperatures.
                    min = Math.Min(0, min);
                    max = Math.Max(0, max);
                }
                using (var grid = new Pen(Grid))
                using (var pen = new Pen(color, 1.5f))
                {
                    for (int j = 0; j <= 2; j++) g.DrawLine(grid, x + width * j / 2, map.Top, x + width * j / 2, map.Bottom);
                    PointF? prior = null;
                    for (int i = 0; i < frame.Height; i++)
                    {
                        double value = series[i];
                        if (double.IsNaN(value) || double.IsInfinity(value)) { prior = null; continue; }
                        double fraction = max != min ? (value - min) / (max - min) : graphsFromZero.Checked ? 0 : 0.5;
                        var point = new PointF(x + (float)(fraction * width),
                            map.Top + (i + 0.5f) * map.Height / frame.Height);
                        if (prior.HasValue && d.Events[i] == null) g.DrawLine(pen, prior.Value, point);
                        else g.DrawEllipse(pen, point.X - 1, point.Y - 1, 2, 2);
                        prior = point;
                    }
                }
                TextAt(g, TrackRange(key, min, max),
                    color, x, map.Bottom + 2, width, TextFormatFlags.HorizontalCenter);
            }
        }

        bool Subtract => Background != null && preview.SelectedIndex == 1;
        double BackgroundTime => externalTime ?? Background.Seconds;

        void DrawSpectrum(Graphics g, Rectangle plot)
        {
            if (Selection == null) return;
            var v = frame.View;
            var displayGrid = v.Grid;
            int bins = displayGrid == null ? Math.Min(plot.Width, v.Right - v.Left) : v.Width;
            bool subtract = Subtract, overlay = Background != null && preview.SelectedIndex == 0;
            double sampleTime = Selection.Seconds;
            double backgroundTime = Background == null ? 1 : BackgroundTime;
            double displayTime = cps.Checked ? 1 : sampleTime;
            var sample = new double[bins];
            var bg = new double[bins];
            double max = 0;
            for (int i = 0; i < bins; i++)
            {
                int a = displayGrid == null ? v.Left + i * (v.Right - v.Left) / bins : displayGrid.First[i];
                int b = displayGrid == null ? v.Left + (i + 1) * (v.Right - v.Left) / bins : displayGrid.End[i];
                for (int c = a; c < b; c++)
                {
                    double n = displayGrid?.Sum(c, Selection.Counts) ?? Selection.Counts[c];
                    double backRate = Background == null ? 0 :
                        (displayGrid?.Sum(c, Background.Counts) ?? Background.Counts[c]) / backgroundTime;
                    // Divide both measurements independently before subtraction.
                    // A rounded time ratio could turn equal rates into a full-height spike.
                    if (subtract) sample[i] += (n / sampleTime - backRate) * displayTime / (b - a);
                    else sample[i] = Math.Max(sample[i], cps.Checked ? n / sampleTime : n);
                    if (overlay) bg[i] = Math.Max(bg[i], backRate * displayTime);
                }
                max = Math.Max(max, Math.Max(Math.Abs(sample[i]), bg[i]));
            }
            int zero = subtract ? plot.Top + plot.Height / 2 : plot.Bottom;
            double half = subtract ? plot.Height / 2.0 : plot.Height;
            using (var grid = new Pen(Grid))
            {
                for (int i = 0; i <= 6; i++) g.DrawLine(grid, plot.Left + i * plot.Width / 6, plot.Top, plot.Left + i * plot.Width / 6, plot.Bottom);
                g.DrawLine(grid, plot.Left, zero, plot.Right, zero);
                g.DrawLine(grid, plot.Left, plot.Top, plot.Right, plot.Top);
            }
            TextAt(g, max.ToString("G4", Inv), Ink, 0, plot.Top - LineHeight / 2, plot.Left - 6, TextFormatFlags.Right);
            TextAt(g, "0", Ink, 0, zero - LineHeight / 2, plot.Left - 6, TextFormatFlags.Right);
            if (subtract) TextAt(g, (-max).ToString("G4", Inv), Ink, 0, plot.Bottom - LineHeight, plot.Left - 6, TextFormatFlags.Right);
            if (max == 0) return;
            var points = new PointF[bins + 2];
            var over = new PointF[bins];
            for (int i = 0; i < bins; i++)
            {
                float x = plot.Left + (i + 0.5f) * plot.Width / bins;
                points[i + 1] = new PointF(x, zero - (float)(half * PlotFraction(sample[i], max, v.Scale)));
                over[i] = new PointF(x, zero - (float)(half * PlotFraction(bg[i], max, v.Scale)));
            }
            points[0] = new PointF(plot.Left, zero);
            points[bins + 1] = new PointF(plot.Right, zero);
            using (var fill = new SolidBrush(Color.FromArgb(165, Color.LimeGreen))) g.FillPolygon(fill, points);
            g.DrawLines(Pens.PaleGreen, points);
            if (overlay && bins > 1) g.DrawLines(Pens.Cyan, over);
        }

        // Keep this on a separate buffered surface. Combining its dirty rectangle
        // with the moving crosshair would redraw the summed spectrum on every move.
        readonly Canvas cursorInfo = new Canvas { Visible = false, Enabled = false, TabStop = false };
        string readyStatus, cursorStatus;
        int cursorRow, cursorColumn, cursorChannel;

        void UpdateCursorInfo(Rectangle map)
        {
            if (closed) return;
            int x = TracksLeft(map) + 12;
            int y = map.Bottom + SpectrumGap + (Background == null && analysisBackground == null ? 4 : 6) * LineHeight + ScalePixels(5);
            var bounds = Rectangle.FromLTRB(x, y, ChartRight, SpectrumBounds(map).Bottom);
            bool side = frame != null && HasPlot && bounds.Width >= ScalePixels(154) &&
                bounds.Height >= 5 * canvas.Font.Height + ScalePixels(4);
            var point = pointer.GetValueOrDefault();
            bool onMap = pointer.HasValue && map.Contains(point);
            if (side || (frame != null && onMap))
            {
                bool onTracks = pointer.HasValue && point.X >= TracksLeft(map) && point.X < ChartRight &&
                    point.Y >= map.Top && point.Y < map.Bottom;
                bool onSpectrum = pointer.HasValue && HasPlot && SpectrumBounds(map).Contains(point);
                cursorRow = onMap || onTracks ? Math.Min(frame.Height - 1,
                    (int)(Fraction(point.Y, map.Top, map.Height) * frame.Height)) : -1;
                cursorColumn = onMap ? Math.Min(frame.View.Width - 1,
                    (int)(Fraction(point.X, map.Left, map.Width) * frame.View.Width)) : -1;
                cursorChannel = onMap || onSpectrum ? HitChannel(point.X, map) : -1;
            }
            if (side)
            {
                cursorInfo.Bounds = bounds;
                cursorInfo.Invalidate();
            }
            cursorInfo.Visible = side;

            // The side block disappears with either plot. Never replace an
            // operation, warning or error with the compact readout.
            if (side && cursorStatus == null) return;
            if (readyStatus == null || (status.Text != readyStatus && status.Text != cursorStatus)) return;
            cursorStatus = !side && frame != null && onMap && !frame.Data.Sampled ?
                Format("StudyCursor", frame.Row(cursorRow) + 1, frame.Row(cursorRow + 1), TimeLabel(cursorRow),
                    cursorChannel, Axis(cursorChannel), kev.Text, frame.Display[cursorRow * frame.View.Width + cursorColumn],
                    frame.Data.Rate[cursorRow], frame.Data.Band[cursorRow],MapUnit(frame.View.Layer)) : null;
            status.Text = cursorStatus ?? readyStatus;
        }

        void DrawCursorInfo(object sender, PaintEventArgs e)
        {
            if (frame == null) return;
            var g = e.Graphics;
            int w = cursorInfo.Width, h = cursorInfo.Height - ScalePixels(4);
            bool energy = kev.Checked && calibration != null;
            bool compact = h < (energy ? 8 : 7) * canvas.Font.Height;
            bool inline = h < 6 * canvas.Font.Height;
            int step = Math.Min(LineHeight + ScalePixels(2), h / (inline ? 5 : compact ? 6 : energy ? 8 : 7));
            int y = ScalePixels(4);
            using (var line = new Pen(Grid)) g.DrawLine(line, 0, 0, w, 0);
            int radius = ScalePixels(5), center = y + step / 2;
            using (var pen = new Pen(Color.SkyBlue))
            {
                g.DrawEllipse(pen, 2, center - radius, radius * 2, radius * 2);
                g.DrawLine(pen, 0, center, radius * 2 + 4, center);
                g.DrawLine(pen, radius + 2, center - radius - 2, radius + 2, center + radius + 2);
            }
            if (inline) y -= step;
            else TextAt(g, Get("CursorTitle"), Color.SkyBlue, ScalePixels(21), y + (step - LineHeight) / 2, w - ScalePixels(21));
            void Pair(string label, string value, Color color, int indent = 0)
            {
                y += step;
                int top = y + (step - LineHeight) / 2;
                int width = Math.Min(w, TextRenderer.MeasureText(g, value, canvas.Font, Size.Empty,
                    TextFormatFlags.NoPadding | TextFormatFlags.SingleLine).Width + 2);
                TextAt(g, label, color, indent, top, w - width - indent - 3);
                TextAt(g, value, color, w - width, top, width, TextFormatFlags.Right);
            }

            string rows = "—", time = "—", channel = "—", position = "—";
            if (cursorRow >= 0)
            {
                long first = frame.Row(cursorRow) + 1, last = frame.Row(cursorRow + 1);
                rows = first.ToString(Inv) + (first == last ? "" : "–" + last.ToString(Inv));
                time = TimeLabel(cursorRow);
            }
            if (cursorChannel >= 0)
            {
                channel = cursorChannel.ToString(Inv);
                if (energy) position = Axis(cursorChannel).ToString("0.##", Inv) + " " + kev.Text;
            }
            if (compact)
            {
                Pair(Get("CursorRows") + " " + rows, time, Ink, inline ? ScalePixels(21) : 0);
                if (energy) Pair(Get("CursorChannel") + " " + channel, position, Ink);
                else Pair(Get("CursorChannel"), channel, Ink);
            }
            else
            {
                Pair(Get("CursorRows"), rows, Ink);
                Pair(relative.Checked ? "Δt" : Get("TimeAxis"), time, Ink);
                Pair(Get("CursorChannel"), channel, Ink);
                if (energy) Pair(Get("EnergyAxis"), position, Ink);
            }
            string Rate(double value, string format) => double.IsNaN(value) || double.IsInfinity(value)
                ? "—" : value.ToString(format, Inv) + " " + Get("Cps");
            var data = frame.Data;
            double cell=cursorRow<0 || cursorColumn<0 ? double.NaN : frame.Display[cursorRow*frame.View.Width+cursorColumn];
            Pair(Get("CursorMap"), double.IsNaN(cell) || double.IsInfinity(cell) ? "—" : cell.ToString("G4",Inv)+" "+MapUnit(frame.View.Layer), Ink);
            Pair(Get("CursorTotal"), cursorRow < 0 ? "—" : Rate(data.Rate[cursorRow], "G5"), Lines[1]);
            Pair(Get("Band"), cursorRow < 0 ? "—" : Rate(data.Band[cursorRow], "G5"), Lines[0]);
        }

        void DrawStats(Graphics g, Rectangle map)
        {
            int x = TracksLeft(map) + 12, y = map.Bottom + SpectrumGap, w = ChartRight - x;
            TextAt(g, Get("Band") + "    " + Axis(bandLow).ToString("0.##", Inv) + " – " +
                Axis(bandHigh).ToString("0.##", Inv) + " " + kev.Text, Lines[0], x, y, w);
            if (Selection == null) return;
            var shownBg = shiftReference == null ? analysisBackground ?? Background : null;
            double seconds = analysisBackground?.Seconds ?? (Background == null ? 0 : BackgroundTime);
            long total = 0;
            double background = 0;
            for (int c = bandLow; c < bandHigh; c++)
            {
                total += Selection.Counts[c];
                if (shownBg != null) background += comparison?.Reference[c] ?? shownBg.Counts[c];
            }
            double rate = total / (double)Selection.Seconds;
            TextAt(g, Format("BandCounts", total), Ink, x, y + LineHeight, w);
            TextAt(g, Format("Rate", rate), Lines[0], x, y + LineHeight * 2, w);
            TextAt(g, Format("TotalRate", (double)Selection.Total / Selection.Seconds), Lines[1], x, y + LineHeight * 3, w);
            if (shownBg != null)
            {
                TextAt(g, Format("BgRate", background / seconds), Color.Cyan, x, y + LineHeight * 4, w);
                TextAt(g, Format("NetRate", rate - background / seconds), Ink, x, y + LineHeight * 5, w);
            }
        }
    }
}
