using System;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using static BecquerelMonitor.WaterfallText;

namespace BecquerelMonitor
{
    internal sealed partial class DocWaterfall
    {
        string AnalysisPlotTitle()
        {
            if (frame.Profile != null) return Get("AnalysisProfile");
            return Get(choice.Plot == 2 ? "AnalysisNetPlot" : choice.Plot == 1 ? "AnalysisOverlayPlot" : "AnalysisSample")
                + "  ·  " + Get(comparison.Aligned ? "AnalysisCorrected" : "AnalysisUncorrected");
        }

        void DrawComparison(Graphics g, Rectangle plot)
        {
            var v = frame.View;
            if (choice.Line >= 0 && choice.Line < comparison.Lines.Count && !comparison.Suspect)
            {
                var line = comparison.Lines[choice.Line];
                using (var shade = new SolidBrush(Color.FromArgb(45, Color.SkyBlue)))
                {
                    void Side(int a, int b)
                    {
                        int x = BandX(a, plot);
                        g.FillRectangle(shade, x, plot.Top, BandX(b, plot) - x, plot.Height);
                    }
                    Side(line.A, line.B); Side(line.C, line.D);
                }
            }
            DrawPair(g, plot, v.Left, v.Right, choice.Plot, v.Scale, analysisSample, analysisBackground, comparison.Reference);
        }

        // A shared vertical scale for sample and background. Each point is a rate
        // per original channel, even when several channels fit in a screen pixel.
        void DrawPair(Graphics g, Rectangle area, int lo, int hi, int mode, string intensity,
            AswfSlice sample, AswfSlice reference, double[] aligned)
        {
            int n = Math.Min(hi - lo, area.Width);
            if (n < 2 || area.Height < 3) return;
            var a = new PointF[n];
            var b = new PointF[n];
            double max = 0;
            for (int i = 0; i < n; i++)
            {
                int l = lo + (int)((long)i * (hi - lo) / n), h = lo + (int)((long)(i + 1) * (hi - lo) / n);
                double x = 0, y = 0;
                for (int j = l; j < h; j++)
                {
                    x += sample.Counts[j];
                    y += aligned == null ? reference.Counts[j] : aligned[j];
                }
                x /= sample.Seconds;
                y /= reference.Seconds;
                if (mode == 2) x -= y;
                x /= h - l;
                y /= h - l;
                max = Math.Max(max, Math.Max(Math.Abs(x), mode == 1 ? y : 0));
                a[i] = new PointF(area.Left + (i + 0.5f) * area.Width / n, (float)x);
                b[i] = new PointF(a[i].X, (float)y);
            }
            int baseY = mode == 2 ? area.Top + area.Height / 2 : area.Bottom;
            float Y(float value) => baseY - (float)((baseY - area.Top) * PlotFraction(value, max, intensity));
            for (int i = 0; i < n; i++)
            {
                a[i].Y = Y(a[i].Y);
                if (mode == 1) b[i].Y = Y(b[i].Y);
            }
            g.DrawLine(Pens.SlateGray, area.Left, baseY, area.Right, baseY);
            TextAt(g, NumberText(max), Ink, 0, area.Top, area.Left - 3, TextFormatFlags.Right);
            if (mode == 2) TextAt(g, NumberText(-max), Ink, 0, area.Bottom - LineHeight, area.Left - 3, TextFormatFlags.Right);
            if (mode == 1) g.DrawLines(Pens.Cyan, b);
            g.DrawLines(mode == 2 ? Pens.Gold : Pens.PaleGreen, a);
        }

        void AddLibraryLine()
        {
            if (comparison == null || comparison.Suspect) return;
            if (!(nuclideLine.SelectedItem is NuclideDefinition selected))
            {
                Tools.SelectedIndex = 1;
                nuclideLine.Focus();
                nuclideLine.DroppedDown = nuclideLine.Enabled;
                return;
            }
            choice.Energy = selected.Energy;
            choice.Line = -1;
            SetReference();
        }

        void ShowCalculations()
        {
            if (comparison == null) return;
            string description = Format("AnalysisData", First + 1, Last + 1, analysisSample.Total, analysisSample.Seconds,
                RangeText(), analysisBackground.Total, analysisBackground.Seconds);
            description += Environment.NewLine + Format("AnalysisCenters", NumberText(comparison.SampleCenter),
                NumberText(comparison.SampleFwhm), NumberText(comparison.BackgroundCenter), NumberText(comparison.BackgroundFwhm));
            if (!manualReview && found != null)
            {
                if (activeHit.SpectrumShift) description += Environment.NewLine + ShiftText(activeHit);
                if (!activeHit.ShiftOnly)
                    description += Environment.NewLine + Format("AnalysisScore", activeHit.Observed, activeHit.Expected, activeHit.Score)
                        + Environment.NewLine + Format("AnalysisTests", Get(activeHit.Shape ? "AnalysisByShape" : "AnalysisByTime"), found.Tests);
            }
            if (comparison.Aligned)
                description += Environment.NewLine + Format("AnalysisLost", comparison.LostLow, comparison.LostHigh);
            if (choice.Line >= 0 && choice.Line < comparison.Lines.Count && !comparison.Suspect)
            {
                var l = comparison.Lines[choice.Line];
                string Areas(double[] counts) => string.Join(" / ", counts.Select(x => x.ToString("0.###", Inv)));
                description += Environment.NewLine + Format("AnalysisFormula", l.A, l.B, l.C, l.D,
                    Areas(l.SampleAreas), Areas(l.BackgroundAreas), (double)(l.C - l.B) / (l.D - l.C + l.B - l.A),
                    l.Difference, l.Error);
            }
            MessageBox.Show(this, description + Environment.NewLine + Get("AnalysisLineHint"), Get("AnalysisDetails"),
                MessageBoxButtons.OK, MessageBoxIcon.Information);
        }

        void ShowPeaks()
        {
            if (comparison == null || calibration == null) return;
            var sample = analysisSample;
            var reference = analysisBackground;
            using (var dialog = new WaterfallAnalysisForm { Text = Get("AnalysisPeaks"), StartPosition = FormStartPosition.CenterParent,
                ClientSize = new Size(720, 470), MinimizeBox = false, MinimumSize = new Size(410, 290) })
            {
                var plot = new Canvas { Dock = DockStyle.Fill, BackColor = canvas.BackColor };
                dialog.Controls.Add(plot);
                var intensity = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, AccessibleName = Get("ScaleTip") };
                intensity.Items.AddRange(IntensityModes);
                intensity.SelectedItem = scale.Text;
                intensity.SelectedIndexChanged += (s,e) =>
                {
                    ChooseIntensityScale((string)intensity.SelectedItem);
                    plot.Invalidate();
                };
                int Index(double energy)
                {
                    int l = 0, h = sample.Counts.Length;
                    while (l < h)
                    {
                        int m = (l + h) / 2;
                        if (calibration.ChannelToEnergy(m) < energy) l = m + 1;
                        else h = m;
                    }
                    return l;
                }
                int[] edges = { Index(1250), Index(1710), Index(2330), Index(2980) };
                plot.Paint += (s,e) =>
                {
                    for (int i = 0; i < 2; i++)
                    {
                        int y = i * plot.Height / 2;
                        int a = edges[2 * i], b = edges[2 * i + 1];
                        string label = i == 0 ? "K-40" : "Tl-208";
                        TextAt(e.Graphics, label + "   " + (b > a ? Format("AnalysisChannels", a, b - 1) : "—") +
                            "   " + Get("AnalysisOverlayPlot"), Ink, 9, y + 6, plot.Width - 16);
                        DrawPair(e.Graphics, new Rectangle(70, y + 2 * LineHeight, plot.Width - 82, plot.Height / 2 - 3 * LineHeight),
                            a, b, 1, intensity.Text, sample, reference, null);
                    }
                };
                var bar = Actions(AnalysisButton("AnalysisK", () => { dialog.Tag = 0; dialog.Close(); }),
                    AnalysisButton("AnalysisTl", () => { dialog.Tag = 2; dialog.Close(); }), intensity);
                bar.Dock = DockStyle.Bottom;
                dialog.Controls.Add(bar);
                dialog.ShowDialog(this);
                if (dialog.Tag is int k && edges[k] < edges[k + 1] && analysisSample == sample)
                {
                    choice.Line = -1;
                    SetBand(edges[k], edges[k + 1], false);
                    FitBand();
                }
            }
        }

        void ShowStability() { ShowDriftDialog(); }
    }
}
