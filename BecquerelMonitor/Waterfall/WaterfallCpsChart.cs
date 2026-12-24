using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Windows.Forms;

namespace BecquerelMonitor
{
    internal sealed class WaterfallCpsChart : Control
    {
        private sealed class Sample
        {
            internal DateTime Start, End;
            internal double Counts, Seconds;
            internal bool Rise, Break;
            internal double Rate => Counts / Seconds;
        }

        private readonly List<Sample> samples = new List<Sample>();
        private double reference;
        internal bool HasData => samples.Count != 0;

        internal WaterfallCpsChart()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            TabStop = false;
            BackColor = Color.FromArgb(249, 251, 252);
            ForeColor = Color.FromArgb(77, 95, 111);
        }

        internal void Bind(WaterfallSearch.Result r, WaterfallSearch.Hit h)
        {
            samples.Clear();
            if (r == null || h == null || !Collect(r, h)) samples.Clear();
            Visible = HasData;
            Invalidate();
        }

        private bool Collect(WaterfallSearch.Result r, WaterfallSearch.Hit h)
        {
            if (r.Overview == null || h.StepHours <= 0 || !(h.ReferenceSeconds > 0)) return false;
            reference = h.ReferenceCounts / h.ReferenceSeconds;
            foreach (var bin in r.Overview.ChartBins(h.StepHours))
            {
                if (bin.First < h.SearchLeft || bin.Last > h.Last) continue;
                samples.Add(new Sample
                {
                    Start = bin.Start, End = bin.End, Counts = bin.Counts, Seconds = bin.Seconds,
                    Rise = bin.First >= h.First,
                    Break = samples.Count == 0 || bin.BreakBefore || bin.SessionBefore
                });
            }
            return samples.Count > 1 && samples[0].Start < samples[samples.Count - 1].End;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            if (!HasData) return;
            var g = e.Graphics;
            float scale = g.DpiX / 96f;
            double min = reference, max = reference;
            foreach (var s in samples)
            {
                min = Math.Min(min, s.Rate);
                max = Math.Max(max, s.Rate);
            }
            var culture = CultureInfo.InvariantCulture;
            string high = max.ToString("G5", culture), low = min.ToString("G5", culture);
            string unit = WaterfallText.Get("Cps");
            using (var font = new Font(Font.FontFamily, 8.5f))
            using (var label = new SolidBrush(ForeColor))
            using (var grid = new Pen(Color.FromArgb(219, 227, 233), scale))
            using (var baseline = new Pen(Color.FromArgb(110, 126, 140), scale) { DashStyle = DashStyle.Dash })
            using (var neutral = new Pen(Color.FromArgb(117, 132, 147), 1.6f * scale))
            using (var accent = new Pen(Color.FromArgb(8, 125, 120), 2f * scale))
            using (var grayDot = new SolidBrush(neutral.Color))
            using (var tealDot = new SolidBrush(accent.Color))
            {
                float WidthOf(string value) => g.MeasureString(value, font).Width;
                float pad = 6 * scale, line = font.GetHeight(g);
                float left = Math.Max(WidthOf(unit), Math.Max(WidthOf(high), WidthOf(low))) + 2 * pad;
                float right = ClientSize.Width - pad, top = 1.5f * line + pad, bottom = ClientSize.Height - line - 2 * pad;
                if (right - left < 60 * scale || bottom - top < 2 * line) return;
                var start = samples[0].Start;
                var end = samples[samples.Count - 1].End;
                float X(DateTime t) => left + (right - left) * (float)((t - start).TotalSeconds / (end - start).TotalSeconds);
                float Y(double rate) => min == max ? (top + bottom) / 2 :
                    bottom - (bottom - top) * (float)((rate - min) / (max - min));

                g.DrawString(unit, font, label, left - pad - WidthOf(unit), 0);
                g.DrawString(high, font, label, left - pad - WidthOf(high), Y(max) - line / 2);
                if (low != high) g.DrawString(low, font, label, left - pad - WidthOf(low), Y(min) - line / 2);
                for (int i = 0; i <= 4; i++)
                {
                    float y = top + i * (bottom - top) / 4;
                    g.DrawLine(grid, left, y, right, y);
                }
                g.DrawLine(grid, left, top, left, bottom);
                g.DrawLine(baseline, left, Y(reference), right, Y(reference));
                g.SmoothingMode = SmoothingMode.AntiAlias;
                PointF previous = PointF.Empty;
                foreach (var s in samples)
                {
                    var pen = s.Rise ? accent : neutral;
                    var point = new PointF((X(s.Start) + X(s.End)) / 2, Y(s.Rate));
                    if (!s.Break) g.DrawLine(pen, previous, point);
                    g.FillEllipse(s.Rise ? tealDot : grayDot, point.X - scale, point.Y - scale, 2 * scale, 2 * scale);
                    previous = point;
                }

                if(start==DateTime.MinValue || end==DateTime.MinValue) return;
                var localStart = start.ToLocalTime();
                var localEnd = end.ToLocalTime();
                string format = localStart.Date == localEnd.Date ? "HH:mm" : "dd.MM HH:mm";
                string a = localStart.ToString(format, culture), b = localEnd.ToString(format, culture);
                if (WidthOf(a) + WidthOf(b) + pad > right - left)
                {
                    a = localStart.ToString("dd.MM", culture);
                    b = localEnd.ToString("dd.MM", culture);
                }
                g.DrawString(a, font, label, left, bottom + pad);
                if (WidthOf(a) + WidthOf(b) + pad <= right - left)
                    g.DrawString(b, font, label, right - WidthOf(b), bottom + pad);
            }
        }
    }
}
