using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using static BecquerelMonitor.WaterfallText;
using Hit = BecquerelMonitor.WaterfallSearch.Hit;
using PeakLine = BecquerelMonitor.WaterfallComparison.Line;

namespace BecquerelMonitor
{
    internal sealed partial class DocWaterfall
    {
        readonly Label hitPreview = Caption(), findingSummary = Caption(), correctionSummary = Caption(),
            correctionDetails = Caption(), samplePeriod = Caption(), referenceSummary = Caption();
        readonly TabControl reviewPages = new TabControl { Dock = DockStyle.Fill };
        readonly TableLayoutPanel archiveTools = Section();
        readonly Label lineTitle = LabelFor("FlowLineTitle"), libraryHint = LabelFor("FlowLibraryHint"),
            scaleLine = Caption();
        readonly Button openScale = ButtonFor("FlowCheckScale");
        readonly Button showEvidence = ButtonFor("FlowEvidence");
        readonly Button saveEvent = ButtonFor("FlowSave");
        readonly Button reviewNuclide = ButtonFor("FlowNuclide");

        static string EventTime(Hit h)
        {
            var a = h.Start.ToLocalTime();
            var b = h.End.ToLocalTime();
            string clock = (h.End - h.Start).TotalMinutes < 2 ? "HH:mm:ss" : "HH:mm";
            return a.ToString("dd.MM " + clock, Inv) + "–" +
                b.ToString(a.Date == b.Date ? clock : "dd.MM " + clock, Inv);
        }

        static string ExposureText(double seconds)
        {
            if (seconds < 60) return Format("FlowSeconds", seconds);
            long rounded = (long)Math.Round(seconds);
            if (rounded < 3600) return Format("FlowMinutes", rounded / 60, rounded % 60);
            long minutes = (long)Math.Round(seconds / 60);
            return Format("FlowHours", minutes / 60, minutes % 60);
        }

        static string RateChange(double value, double expected)
        {
            if (!(expected > 0)) return Get("FlowNoRate");
            double delta = 100 * (value - expected) / expected;
            if (delta == 0) return "0%";
            if (Math.Abs(delta) < 0.01) return delta > 0 ? "+<0.01%" : "−<0.01%";
            return delta.ToString("+0.##;-0.##;0", Inv) + "%";
        }

        sealed class HitItem
        {
            internal Hit Hit;
            internal string Period, Duration, Subject, Change;
            public override string ToString() => Period + " · " + Duration + " · " + Subject + " · " + Change;
        }

        string EventBand(Hit h)
        {
            if (h.Low < 0) return Get("AnalysisTotal");
            if (calibration == null) return Format("AnalysisChannels", h.Low, h.High);
            return Format("FlowBand", calibration.ChannelToEnergy(h.Low), calibration.ChannelToEnergy(h.High));
        }

        HitItem DescribeHit(Hit h)
        {
            string subject = EventBand(h);
            if (h.Shape) subject = Format("FlowFraction", subject);
            if (h.Drift) subject = Get("AnalysisShift") + " · " + subject;
            return new HitItem { Hit = h, Period = EventTime(h), Duration = ExposureText(h.Exposure),
                Subject = subject, Change = RateChange(h.Observed, h.Expected) };
        }

        void SetUpJournal()
        {
            hitList.AccessibleName = Get("AnalysisFound");
            hitList.DrawMode = DrawMode.OwnerDrawFixed;
            void SizeRows()
            {
                hitList.ItemHeight = 2 * hitList.Font.Height + 12;
                hitList.Height = 6 * hitList.ItemHeight + 4;
            }
            SizeRows();
            hitList.FontChanged += (s,e) => SizeRows();
            hitList.DrawItem += (s,e) =>
            {
                e.DrawBackground();
                if (e.Index < 0 || e.Index >= hitList.Items.Count) return;
                var item = (HitItem)hitList.Items[e.Index];
                var rect = e.Bounds;
                bool selected = (e.State & DrawItemState.Selected) != 0;
                var ink = selected || SystemInformation.HighContrast ? e.ForeColor : Color.MidnightBlue;
                var flags = TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine |
                    TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis;
                void Row(int y, string left, string right, Color color)
                {
                    int w = Math.Min(rect.Width / 2, TextRenderer.MeasureText(e.Graphics, right, e.Font).Width + 4);
                    var box = new Rectangle(rect.Left + 6, y, Math.Max(1, rect.Width - 16 - w), rect.Height / 2 - 1);
                    TextRenderer.DrawText(e.Graphics, left, e.Font, box, color, flags);
                    box.X = rect.Right - w - 6;
                    box.Width = w;
                    TextRenderer.DrawText(e.Graphics, right, e.Font, box, color, flags | TextFormatFlags.Right);
                }
                Row(rect.Top, item.Period, item.Duration, e.ForeColor);
                Row(rect.Top + rect.Height / 2, item.Subject, item.Change, ink);
                e.Graphics.DrawLine(SystemPens.ControlLight, rect.Left, rect.Bottom-1, rect.Right, rect.Bottom-1);
                e.DrawFocusRectangle();
            };
        }

        void DescribeSelection(Hit h)
        {
            string kind = Get(h.Shape ? "FlowShape" : h.Model != 0 ? "FlowForecast" : "FlowNeighbour");
            hitPreview.Text = Format("FlowCounts", h.Observed, h.Expected) + Environment.NewLine +
                Format("FlowExposure", h.Exposure, kind);
            if (h.Low >= 0) hitPreview.Text += " · " + Format("AnalysisChannels", h.Low, h.High);
            if (h.EpisodeLast > h.Last) hitPreview.Text += Environment.NewLine + Format("FlowContinues",h.EpisodeLast+1);
        }

        // Library labels describe the nominal window, not a detected isotope.
        // Match integer presets at their displayed precision, exact transitions at their own energy.
        sealed class LibraryEntry
        {
            internal double Energy;
            internal string Name, Chain;
        }

        static LibraryEntry[] LibraryTransitions() =>
            NuclideDefinitionManager.GetInstance().NuclideDefinitions
                .Where(n => n != null && n.Visible && n.Energy > 0 && !string.IsNullOrWhiteSpace(n.NuclideName))
                .Select(n => new LibraryEntry { Energy=n.Energy, Name=n.NuclideName, Chain=n.Chain }).ToArray();

        static string[] LibraryLabels(WaterfallComparison pair, LibraryEntry[] library = null)
        {
            if (pair == null || pair.Lines.Count == 0) return Array.Empty<string>();
            if (library == null) library = LibraryTransitions();
            return pair.Lines.Select(line => string.Join(", ", library
                .Where(n => line.Energy == Math.Truncate(line.Energy)
                    ? Math.Round(n.Energy, MidpointRounding.AwayFromZero) == line.Energy : n.Energy == line.Energy)
                .OrderBy(n => Math.Abs(n.Energy - line.Energy)).Select(n => n.Name)
                .Distinct(StringComparer.OrdinalIgnoreCase))).ToArray();
        }

        static bool WindowOverlap(WaterfallComparison pair, PeakLine line) =>
            pair.Lines.Any(other => other != line && Math.Abs(other.Energy-line.Energy) > 0.6 &&
                other.B < line.D && other.C > line.A);

        static string LineLabel(PeakLine l, string name) =>
            (string.IsNullOrEmpty(name) ? "" : name + " ") + NumberText(l.Energy);

        static string SignalSummary(WaterfallComparison pair, string[] names, LibraryEntry[] library)
        {
            if (pair.Suspect) return Get("FlowUnresolved") + " " + Get("AnalysisMixed");
            if (pair.Lines.Count == 0) return Get("FlowNoLines");
            var strong = pair.Lines.Select((line,i) => new { line, name = names[i] })
                .Where(x => x.line.Error > 0 && Math.Abs(x.line.Difference) >= 2*x.line.Error)
                .OrderByDescending(x => Math.Abs(x.line.Difference / x.line.Error)).ToArray();
            // A library transition may also be present as a rounded preset.
            // Count the same integration window only once in the summary.
            var distinct = strong.GroupBy(x => new { x.line.B, x.line.C }).Select(g => g.First()).ToArray();
            var separate = distinct.Where(x => !WindowOverlap(pair,x.line)).ToArray();
            var independent = separate.Take(3)
                .Select(x => (x.line.Difference > 0 ? "↑ " : "↓ ") + LineLabel(x.line,x.name)).ToArray();
            var overlap = distinct.Where(x => WindowOverlap(pair,x.line)).Select(x => NumberText(x.line.Energy)).Take(3).ToArray();
            var text = independent.Length == 0 ? Get("FlowWeak") : Format("FlowSignals", string.Join(" · ", independent));
            // Only describe a library relationship between unambiguous names in
            // distinct rising windows. No isotope identification or activity fit.
            var rising = separate.Where(x => x.line.Difference > 0).Select(x => x.name).Distinct().ToArray();
            var family = library.Where(n => rising.Contains(n.Name))
                .GroupBy(n => n.Name).Where(g => g.Select(n => n.Chain).Distinct().Count() == 1)
                .Select(g => g.First()).Where(n => !string.IsNullOrWhiteSpace(n.Chain))
                .GroupBy(n => n.Chain).FirstOrDefault(g => g.Count() >= 2);
            if (family != null)
                text = Format("FlowFamily",string.Join(", ",family.Select(n => n.Name)),family.Key) +
                    Environment.NewLine + text;
            if (overlap.Length != 0) text += Environment.NewLine + Format("FlowOverlap",string.Join(", ",overlap));
            return text;
        }

        static string ScaleState(WaterfallComparison pair)
        {
            if (pair == null) return "";
            if (pair.Aligned) return Get("FlowAligned");
            return Get(pair.CanAlign ? "FlowOff" : "FlowRaw");
        }

        string EventResult(Hit h)
        {
            double sample = analysisSample.Total / analysisSample.Seconds;
            double background = analysisBackground.Total / analysisBackground.Seconds;
            string Rates(string band, double a, double b) =>
                Format("FlowRates", band, RateChange(a,b), a, b);
            string total = Rates(Get("FlowTotal"), sample, background);
            if (manualReview) return total;
            string initial = Format("FlowSearchDelta", RateChange(h.Observed,h.Expected));
            if (h.Low < 0 || comparison.Suspect) return total + Environment.NewLine + initial;
            double x=0, y=0;
            for (int i=h.Low; i<=h.High; i++)
            {
                x += analysisSample.Counts[i];
                y += comparison.Reference[i];
            }
            return Rates(EventBand(h), x/analysisSample.Seconds, y/analysisBackground.Seconds) +
                Environment.NewLine + total + Environment.NewLine + initial;
        }
    }
}
