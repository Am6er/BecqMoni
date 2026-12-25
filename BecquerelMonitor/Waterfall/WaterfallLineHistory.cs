using System;
using System.Drawing;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using static BecquerelMonitor.WaterfallText;

namespace BecquerelMonitor
{
    internal sealed partial class DocWaterfall
    {
        sealed class LinePoint
        {
            public long First, Last;
            public double Delta, Error;
            public DateTime End;
            public string TimeText => End==DateTime.MinValue ? "—" : End.ToString("dd.MM HH:mm:ss", Inv);
        }

        // Every point uses the same side bands and the same measured reference as the card.
        // The shared background error is correlated across time, so never average these errors.
        static LinePoint[,] ReadHistory(IWaterfallReader input, WaterfallComparison pair,
            long start, long end, CancellationToken token)
        {
            long length = end - start + 1;
            int n = (int)Math.Min(96, length);
            var points = new LinePoint[pair.Lines.Count, n];
            for (int i = 0; i < n; i++)
            {
                token.ThrowIfCancellationRequested();
                long first = start + length * i / n, last = start + length * (i + 1) / n - 1;
                var slice = CleanSum(input, first, last, token);
                for (int k = 0; k < pair.Lines.Count; k++)
                {
                    var line = pair.Lines[k];
                    double w = (double)(line.C - line.B) / (line.B - line.A + line.D - line.C);
                    double sum = 0, variance = 0;
                    for (int j = line.A; j < line.D; j++)
                    {
                        double factor = j < line.B || j >= line.C ? -w : 1;
                        sum += factor * slice.Counts[j];
                        variance += factor * factor * slice.Counts[j];
                    }
                    points[k, i] = new LinePoint
                    {
                        First = first, Last = last, End = slice.End,
                        Delta = sum / slice.Seconds - line.BackgroundRate,
                        Error = Math.Sqrt(variance / slice.Seconds / slice.Seconds + line.BackgroundVariance)
                    };
                }
            }
            return points;
        }

        void ShowHistory()
        {
            var pair = comparison;
            if (pair == null || pair.Suspect || pair.Lines.Count == 0 || stamp == null) return;
            var version = stamp;
            long a = First, b = Last;
            object writer = WaterfallRecording.WriterSession(version.Source);
            using (var dialog = new WaterfallAnalysisForm { Text = Get("AnalysisHistory"), ClientSize = new Size(820, 580),
                StartPosition = FormStartPosition.CenterParent, MinimumSize = new Size(500, 420) })
            using (var cancel = new CancellationTokenSource())
            {
                var token = cancel.Token;
                var plot = new Canvas { Dock = DockStyle.Fill, BackColor = canvas.BackColor };
                var info = Caption();
                info.Dock = DockStyle.Bottom;
                info.Text = Get("Reading");
                var hint = LabelFor("AnalysisHistoryHint");
                hint.Dock = DockStyle.Top;
                hint.MaximumSize = new Size(dialog.ClientSize.Width, 0);
                dialog.Resize += (s,e) => hint.MaximumSize = new Size(dialog.ClientSize.Width, 0);
                dialog.Controls.Add(plot);
                dialog.Controls.Add(info);
                dialog.Controls.Add(hint);
                LinePoint[,] points = null;
                int rows = pair.Lines.Count, cols = 0;
                int x0 = 110, selected = -1;
                int Row(int y) => Math.Max(0, Math.Min(rows - 1, y * rows / Math.Max(1, plot.Height)));
                int Column(int x) => Math.Max(0, Math.Min(cols - 1, (x - x0) * cols / Math.Max(1, plot.Width - x0 - 8)));
                plot.MouseMove += (s,e) =>
                {
                    if (points == null) return;
                    int k = Row(e.Y);
                    selected = Column(e.X);
                    var p = points[k, selected];
                    info.Text = p.TimeText + "   " + Format("AnalysisRows", p.First + 1, p.Last + 1) + "   " +
                        Format("AnalysisDifference", pair.Lines[k].Energy, p.Delta, p.Error);
                    plot.Invalidate();
                };
                plot.MouseClick += (s,e) =>
                {
                    if (points != null && e.Button == MouseButtons.Left) { dialog.Tag = Row(e.Y); dialog.Close(); }
                };
                plot.Paint += (s,e) =>
                {
                    if (points == null) return;
                    var g = e.Graphics;
                    float step = (plot.Width - x0 - 8f) / cols;
                    for (int k = 0; k < rows; k++)
                    {
                        int topY = k * plot.Height / rows, h = plot.Height / rows;
                        float zero = topY + h / 2f;
                        double max = 0;
                        for (int i = 0; i < cols; i++)
                            max = Math.Max(max, Math.Abs(points[k,i].Delta) + points[k,i].Error);
                        TextAt(g, "≈ " + NumberText(pair.Lines[k].Energy) + " " + Get("AnalysisKeV"), Ink, 6, topY + 2, x0 - 8);
                        TextAt(g, "±" + NumberText(max), Color.LightBlue, 6, topY + 3 + LineHeight, x0 - 8);
                        g.DrawLine(Pens.SlateGray, x0, zero, plot.Width - 8, zero);
                        float scaleY = (float)((h / 2.0 - 3) / Math.Max(1e-12, max));
                        for (int i = 0; i < cols; i++)
                        {
                            var p = points[k, i];
                            float x = x0 + (i + 0.5f) * step;
                            float y = zero - (float)p.Delta * scaleY, err = (float)p.Error * scaleY;
                            g.DrawLine(Pens.LightSteelBlue, x, y - err, x, y + err);
                            g.FillEllipse(p.Delta >= 0 ? Brushes.Gold : Brushes.DeepSkyBlue, x - 2, y - 2, 4, 4);
                        }
                    }
                    if (selected >= 0)
                    {
                        float x = x0 + (selected + 0.5f) * step;
                        g.DrawLine(Pens.White, x, 0, x, plot.Height);
                    }
                };
                dialog.Shown += async (s,e) =>
                {
                    try
                    {
                        var data = await Task.Run(() =>
                        {
                            using (var file = version.OpenForExport(token))
                            {
                                var history = ReadHistory(file, pair, a, b, token);
                                ValidateSource(version, writer);
                                return history;
                            }
                        }, token);
                        if (token.IsCancellationRequested) return;
                        points = data;
                        cols = data.GetLength(1);
                        info.Text = Format("AnalysisRows", a + 1, b + 1) + "      " +
                            points[0, 0].TimeText + " → " +
                            points[0, cols - 1].TimeText;
                        plot.Invalidate();
                    }
                    catch (Exception ex) { if (!token.IsCancellationRequested) info.Text = ex.Message; }
                };
                dialog.FormClosing += (s,e) => cancel.Cancel();
                dialog.ShowDialog(this);
                if (dialog.Tag is int index && comparison == pair)
                {
                    linesView.Items[index].Selected = true;
                    linesView.EnsureVisible(index);
                }
            }
        }
    }
}
