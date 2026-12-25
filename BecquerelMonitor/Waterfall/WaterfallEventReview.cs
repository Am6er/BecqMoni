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
            if(h.Start==DateTime.MinValue || h.End==DateTime.MinValue) return "—";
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

        // For a shape test Expected is normalized by total counts, not by time.
        static string BandRateChange(Hit h) => h.Exposure>0 && h.ReferenceSeconds>0
            ? RateChange(h.Observed/h.Exposure,h.ReferenceCounts/h.ReferenceSeconds) : "—";

        static string ShapeChanges(Hit h) =>
            Format("ShiftJournalShare",RateChange(h.Observed,h.Expected))+" · "+
            Format("ShiftJournalRate",BandRateChange(h));

        sealed class HitItem
        {
            internal Hit Hit;
            internal string Period, Duration, Subject, Change;
            public override string ToString() => Period + " · " + Duration + " · " + Subject + " · " + Change;
        }

        static string ShiftScale(Hit h) => Get(h.ShiftEnergy ? "ShiftEnergyScale" : "ShiftChannelScale");

        static string ShiftText(Hit h)
        {
            var source=h.ShiftSummary;
            string label=h.ShiftEnvelope!=null ? Get("ShiftWhole")+" · " :
                h.ShiftWindows!=null ? Get("ShiftPeak")+" · " : "";
            string text=label+Format("ShiftDetails",source.ShiftPercent.ToString("+0.##;-0.##;0",Inv),source.ShiftLines,
                ShiftScale(source),RowSpan(source.First,source.Last),RowSpan(source.BeforeFirst,source.BeforeLast),
                source.StableLines,ShiftStatus(source));
            var peak=h.ShiftSource;
            if(peak==null || peak==source) return text;
            return text+Environment.NewLine+Get("ShiftPeak")+" · "+
                Format("ShiftPeakDetails",peak.ShiftPercent.ToString("+0.##;-0.##;0",Inv),
                    RowSpan(peak.First,peak.Last),RowSpan(peak.BeforeFirst,peak.BeforeLast),ShiftStatus(peak));
        }

        static string ShiftStatus(Hit source)
        {
            string status=Get(source.AsymmetricShift ? "ShiftAsymmetric" :
                source.TentativeShift ? "ShiftUnresolved" : "ShiftChecked");
            return Get("ShiftPairCount")+" "+source.ProfilePairs.ToString(Inv)+" · "+status;
        }

        string EventBand(Hit h)
        {
            if (h.ShiftOnly) return Get("SpectrumShift");
            if (h.StepHours > 0) return Get("CpsRise");
            if (h.Low < 0) return Get("AnalysisTotal");
            if (calibration == null) return Format("AnalysisChannels", h.Low, h.High);
            return Format("FlowBand", calibration.ChannelToEnergy(h.Low), calibration.ChannelToEnergy(h.High));
        }

        HitItem DescribeHit(Hit h)
        {
            string subject = EventBand(h);
            if (h.Shape) subject = Format("FlowFraction", subject);
            if (h.SpectrumShift)
            {
                var source=h.ShiftSummary;
                subject=h.ShiftOnly ? Get("ShiftCandidate")+" · "+ShiftScale(source) :
                    Format("ShiftJournal",source.ShiftPercent.ToString("+0.##;-0.##;0",Inv),ShiftScale(source))+" · "+subject;
                if(source.TentativeShift) subject=Get("ShiftTentative")+" · "+subject;
            }
            else if (h.Drift) subject = Get("AnalysisShift") + " · " + subject;
            return new HitItem { Hit = h, Period = EventTime(h), Duration = ExposureText(h.Exposure),
                Subject = subject, Change = h.ShiftOnly ? h.ShiftSummary.ShiftPercent.ToString("+0.##;-0.##;0",Inv)+"%" :
                    h.Shape ? ShapeChanges(h) :
                    h.SpectrumShift ? Format("ShiftJournalRate",RateChange(h.Observed,h.Expected)) : RateChange(h.Observed,h.Expected) };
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
                if(item.Hit.Shape)
                {
                    Row(rect.Top, item.Period+" · "+item.Duration,
                        Format("ShiftJournalRate",BandRateChange(item.Hit)), e.ForeColor);
                    Row(rect.Top + rect.Height / 2, item.Subject,
                        Format("ShiftJournalShare",RateChange(item.Hit.Observed,item.Hit.Expected)), ink);
                }
                else
                {
                    Row(rect.Top, item.Period, item.Duration, e.ForeColor);
                    Row(rect.Top + rect.Height / 2, item.Subject, item.Change, ink);
                }
                e.Graphics.DrawLine(SystemPens.ControlLight, rect.Left, rect.Bottom-1, rect.Right, rect.Bottom-1);
                e.DrawFocusRectangle();
            };
        }

        static string RiseText(Hit h) => Format("CpsRiseRates", h.ReferenceCounts/h.ReferenceSeconds,
            h.Observed/h.Exposure, RateChange(h.Observed,h.Expected), h.StepHours) +
            (h.SpectrumShift ? Environment.NewLine + ShiftText(h) : "");

        void DescribeSelection(Hit h)
        {
            if (h.StepHours > 0)
            {
                hitPreview.Text = RiseText(h);
                return;
            }
            string kind = Get(h.Shape ? "FlowShape" : h.Model != 0 ? "FlowForecast" : "FlowNeighbour");
            hitPreview.Text = Format("FlowCounts", h.Observed, h.Expected) + Environment.NewLine +
                Format("FlowExposure", h.Exposure, kind);
            if (h.Shape) hitPreview.Text += Environment.NewLine + ShapeChanges(h);
            if (h.ShiftOnly) hitPreview.Text = ShiftText(h);
            else if (h.SpectrumShift) hitPreview.Text += Environment.NewLine + ShiftText(h);
            if (h.Low >= 0) hitPreview.Text += " · " + Format("AnalysisChannels", h.Low, h.High);
            if (h.EpisodeLast > h.Last) hitPreview.Text += Environment.NewLine + Format("FlowContinues",h.EpisodeLast+1);
        }

        // Library labels describe the nominal window, not a detected isotope.
        // Match integer presets at their displayed precision, exact transitions at their own energy.
        sealed class LibraryEntry
        {
            internal double Energy, Intensity;
            internal string Name, Chain;
        }

        static LibraryEntry[] LibraryTransitions() =>
            NuclideDefinitionManager.GetInstance().NuclideDefinitions
                .Where(n => n != null && n.Visible && n.Energy > 0 && !string.IsNullOrWhiteSpace(n.NuclideName))
                .Select(n => new LibraryEntry { Energy=n.Energy, Name=n.NuclideName, Chain=n.Chain, Intensity=n.Intencity }).ToArray();

        static string[] LibraryLabels(WaterfallComparison pair, LibraryEntry[] library)
        {
            if (pair == null || pair.Lines.Count == 0) return Array.Empty<string>();
            return pair.Lines.Select(line => string.Join(", ", library
                .Where(n => line.Energy == Math.Truncate(line.Energy)
                    ? Math.Round(n.Energy, MidpointRounding.AwayFromZero) == line.Energy : n.Energy == line.Energy)
                .OrderBy(n => Math.Abs(n.Energy - line.Energy)).Select(n => n.Name)
                .Distinct(StringComparer.OrdinalIgnoreCase))).ToArray();
        }

        static LibraryEntry[] Matches(double energy, LibraryEntry[] library) =>
            library.Where(n => Math.Round(n.Energy,MidpointRounding.AwayFromZero)==energy)
                .GroupBy(n=>new { n.Energy,n.Name,n.Chain }).Select(g=>g.First()).ToArray();

        // Only a unique library match links an exact transition to its preset.
        // Overlap is evaluated before applying the two-error display threshold.
        static string WindowStatus(WaterfallComparison pair, PeakLine line, LibraryEntry[] library)
        {
            double nominal=Math.Round(line.Energy,MidpointRounding.AwayFromZero);
            bool preset=WaterfallComparison.Presets.Contains(nominal) && pair.Lines.Any(l=>l.Energy==nominal);
            var matches=preset ? Matches(nominal,library) : Array.Empty<LibraryEntry>();
            if(matches.Length>1) return "Ambiguous";
            if(matches.Length==1 && line.Energy!=nominal && matches[0].Energy==line.Energy) return "Variant";
            if(pair.Lines.Any(other=>other!=line && other.A<line.D && other.D>line.A &&
                !(matches.Length==1 && line.Energy==nominal && other.Energy==matches[0].Energy)))
                return "Overlap";
            return "";
        }

        static string WindowNote(string status) => status=="Variant" ? Get("EventVariant") :
            status=="Ambiguous" ? Get("EventAmbiguous") : status=="Overlap" ? Get("StudyOverlap") : "";

        static bool Independent(WaterfallComparison pair, PeakLine line) =>
            !pair.Lines.Any(other => other != line && WaterfallComparison.Presets.Contains(other.Energy) &&
                other.A < line.D && other.D > line.A);

        static string LineLabel(PeakLine l, string name) =>
            (string.IsNullOrEmpty(name) ? "" : name + " ") + NumberText(l.Energy);

        static IGrouping<string,LibraryEntry> Family(WaterfallComparison pair, LibraryEntry[] library)
        {
            if(!pair.CanInterpret) return null;
            return pair.Lines.Where(l=>WaterfallComparison.Presets.Contains(l.Energy) && Independent(pair,l) &&
                    l.Error>0 && l.Difference>=2*l.Error)
                .Select(l=>Matches(l.Energy,library)).Where(m=>m.Length==1).Select(m=>m[0])
                .Where(n=>!string.IsNullOrWhiteSpace(n.Chain) &&
                    !library.Any(x=>x.Name==n.Name && x.Chain!=n.Chain))
                .GroupBy(n=>n.Name,StringComparer.OrdinalIgnoreCase).Select(g=>g.First())
                .GroupBy(n=>n.Chain).FirstOrDefault(g=>g.Count()>=2);
        }

        static string SignalSummary(WaterfallComparison pair, string[] names, LibraryEntry[] library)
        {
            if (pair.Suspect) return Get("FlowUnresolved") + " " + ScaleReason(pair);
            if (pair.Lines.Count>0 && !pair.CanInterpret)
                return Get("ScaleTempRaw") + " · " + ScaleReason(pair);
            if (pair.Lines.Count == 0) return Get("FlowNoLines");
            // The common conclusion always uses the same eight regions. Looking
            // up a candidate only adds diagnostic rows to the detailed table.
            var strong = pair.Lines.Select((line,i) => new { line, name = names[i] })
                .Where(x => WaterfallComparison.Presets.Contains(x.line.Energy) &&
                    x.line.Error > 0 && Math.Abs(x.line.Difference) >= 2*x.line.Error)
                .OrderByDescending(x => Math.Abs(x.line.Difference / x.line.Error)).ToArray();
            var separate = strong.Where(x => Independent(pair,x.line)).ToArray();
            var independent = separate.Take(3)
                .Select(x => (x.line.Difference > 0 ? "↑ " : "↓ ") + LineLabel(x.line,x.name)).ToArray();
            var overlap = strong.Where(x => !Independent(pair,x.line)).Select(x => NumberText(x.line.Energy)).Take(3).ToArray();
            var text = independent.Length == 0 ? Get("FlowWeak") : Format("FlowSignals", string.Join(" · ", independent));
            if(separate.Any(x=>Matches(x.line.Energy,library).Length>1))
                text+=" "+Get("EventAmbiguous");
            var family=Family(pair,library);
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

    }
}
