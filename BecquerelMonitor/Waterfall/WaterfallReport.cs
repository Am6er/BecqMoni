using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using static BecquerelMonitor.WaterfallText;
using Scan = BecquerelMonitor.WaterfallSearch;

namespace BecquerelMonitor
{
    internal sealed partial class DocWaterfall
    {
        CancellationTokenSource reporting;

        sealed class ReportData
        {
            internal WaterfallDriftPoint[] Drift;
            internal string File, Summary, Range, Candidate, Background;
            internal Scan.Result Search;
            internal Scan.Hit Hit;
            internal WaterfallComparison Pair;
            internal AswfSlice Sample, Reference;
            internal PolynomialEnergyCalibration Scale;
            internal double[] Companions, Anchors;
            internal string[] LineNames;
            internal LibraryEntry[] Library;
            internal string Outcome, LibraryFingerprint;
            internal EventChecks Checks;
            internal int BandLow, BandHigh;
            internal WaterfallResearch.Result Research;
            internal WaterfallExternal.Result External;
        }

        // All referenced arrays and study results have finished calculation.
        // Capture document state on the UI thread, never read controls on the worker.
        static string LibraryFingerprint(LibraryEntry[] library)
        {
            using(var sha=System.Security.Cryptography.SHA256.Create())
            {
                var entries=library.Select(e=>e.Energy.ToString("R",Inv)+"\t"+e.Name+"\t"+e.Chain+"\t"+e.Intensity.ToString("R",Inv))
                    .OrderBy(x=>x,StringComparer.Ordinal);
                return BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(string.Join("\n",entries)))).Replace("-","");
            }
        }

        ReportData ReportSnapshot()
        {
            var search=manualCoverage??found;
            if (search==null) throw new InvalidOperationException(Get("StudyChoose"));
            var library = eventLibrary;
            var names = LibraryLabels(comparison, library);
            return new ReportData {
                Drift=manualCoverage==null ? driftResult : null,File=Path.GetFileName(SourcePath),
                Range=manualCoverage==null ? searched.ToString() : RowSpan(search.Parts.First().First,search.Parts.Last().Last),
                Summary=manualCoverage==null ? StudySummary(found) : Get("StudyManualScope"),
                Outcome=comparison==null ? null : string.Join(Environment.NewLine,
                    EventResult(activeHit), Conclusion(), ScaleState(comparison),
                    !comparison.CanInterpret || comparison.Lines.Count == 0 ? "" : Get("FlowLibraryHint")),
                LibraryFingerprint=LibraryFingerprint(library),Checks=eventChecks,
                BandLow=choice?.BandLow??0,BandHigh=choice?.BandHigh??0,
                LineNames=names,Library=library,Search=search,Hit=activeHit,Pair=comparison,Sample=analysisSample,Reference=analysisBackground,
                Scale=calibration,Companions=choice?.Companions,Candidate=choice?.Candidate,Anchors=choice?.Anchors,
                Background=analysisBackground==null || analysisRanges==null ? "" : RangeText(),Research=manualCoverage==null ? researchResult : null,External=manualCoverage==null ? externalResult : null
            };
        }

        async void ExportStudy()
        {
            if (reporting!=null) { reporting.Cancel();return; }
            if (found==null && manualCoverage==null || comparing!=null) { MessageBox.Show(this,Get(found==null?"StudyChoose":"Reading"));return; }
            string path;
            using(var dialog=new SaveFileDialog { Filter="HTML (*.html)|*.html|CSV (*.csv)|*.csv",AddExtension=true,
                FileName=Path.GetFileNameWithoutExtension(SourcePath)+"-analysis",OverwritePrompt=true })
            {
                if(dialog.ShowDialog(this)!=DialogResult.OK || closed || (manualCoverage??found)==null || comparing!=null) return;
                path=dialog.FileName;
            }
            var snapshot=ReportSnapshot();
            var savedSummary=searchSummary.Text;
            using(var job=reporting=new CancellationTokenSource())
            {
                var token=job.Token;
                searchSummary.Text=Get("StudyReportBusy");
                saveEvent.Text=Get("FlowCancelReport");
                try
                {
                    await Task.Run(()=>WriteReport(snapshot,path,token),token);
                    if(!closed && (manualCoverage??found)==snapshot.Search) MessageBox.Show(this,Get("StudyReportDone")+Environment.NewLine+path);
                }
                catch(OperationCanceledException) { }
                catch(Exception ex) { if(!closed) MessageBox.Show(this,ex.Message); }
                finally
                {
                    reporting=null;
                    if(!closed) saveEvent.Text=Get("FlowSave");
                    if(!closed && searchSummary.Text==Get("StudyReportBusy")) searchSummary.Text=savedSummary;
                }
            }
        }

        static string JoinValues(double[] values) => string.Join(" ",(values??Array.Empty<double>()).Select(x=>x.ToString("R",Inv)));

        static StudyTable ShiftMeasurementTable() => new StudyTable(Get("ShiftMeasurements"),"ID",Get("ShiftWindow"),
                "UTC start","UTC end","s","X",Get("ShiftScale"),Get("ShiftValue"),Get("DriftReferenceRows"),
                Get("ShiftProfile"),Get("ShiftLines"),Get("ShiftStable"),Get("ShiftPairs"),Get("ShiftAssessment"));

        static void AddShiftMeasurement(StudyTable measurements,int id,Scan.Hit w)
        {
            string Utc(DateTime t) => t==DateTime.MinValue ? "" : t.ToString("O",Inv);
            measurements.Add(w.First,w.Last,id,RowSpan(w.First,w.Last),Utc(w.Start),
                        Utc(w.End),w.Exposure,w.Observed,ShiftScale(w),w.ShiftPercent,
                        RowSpan(w.BeforeFirst,w.BeforeLast),w.ProfileRows,w.ShiftLines,w.StableLines,w.ProfilePairs,ShiftStatus(w));
        }

        static StudyTable EpisodeMeasurements(int id,Scan.Hit episode)
        {
            var table=ShiftMeasurementTable();
            if(episode.ShiftWindows==null) AddShiftMeasurement(table,id,episode);
            else foreach(var w in episode.ShiftWindows) AddShiftMeasurement(table,id,w);
            return table;
        }

        static IEnumerable<StudyTable> ReportTables(ReportData d,CancellationToken token)
        {
            var r=d.Search;
            var options=r.Settings;
            var meta=new StudyTable(Get("StudyReportSettings"),Get("StudyConfigure"),Get("StudyReportValue"));
            void Property(string name,object value) => meta.Add(-1,-1,name,value);
            Property("BecqMoni",typeof(DocWaterfall).Assembly.GetName().Version);
            Property("Algorithm","AMBER346/2");
            if(d.Drift?.Length>0) Property(Get("AnalysisStability"),DriftSaved(d.Drift[0]));
            Property(Get("SpectrumShift"),options.Model==0 ? "v5" : Get("ShiftUnavailable"));
            if (options.Model == 0 || options.SingleChannels)
                Property("ConfidencePercent", options.ConfidencePercent);
            if (options.Model == 0)
            {
                Property("CPS trend", "1/24/168 h · v1");
                Property(Get("CpsRise"), r.Rises.Count);
                Property(Get("ShiftCount"), r.Shifts.Count);
                if(!r.ShiftCompared) Property(Get("DriftStatus"),Get("ShiftNoComparison"));
                Property(Get("CpsStatistics"), Get("CpsRiseHint"));
            }
            Property("File",d.File);Property("SHA-256",r.Digest);Property("Bytes",r.Bytes);Property("Grid",r.Grid);
            Property(Get("StudyRows"),d.Range);Property("Live",options.Live);Property("Channels",r.Channels);
            Property("E(c) [keV], c^0…",JoinValues(r.Calibration));Property("Groups",r.Groups);
            Property(Get("StudyMode"),ModelName(options.Model));Property("Threshold",options.Threshold);
            if (options.DetectionPercent > 0)
            {
                Property(Get("StudyDetection"),options.DetectionPercent);
                Property(Get("StudyFalseRate"),options.FalseEpisodesPerHour);
                Property(Get("StudyByCriteria"),options.ByCriteria);
                Property(Get("StudyReference"),Get("StudyReferenceSignal")+" "+Get("StudyCriteriaNote"));
                if (options.Model != 0 && options.Model != 4 || options.Extended || options.SingleChannels ||
                    r.Bands.Count != 0 || options.SeedFirst >= 0 || r.Groups != 256 || r.Segments != 1 ||
                    r.Blocks.Any(b=>Math.Abs(b.Seconds-600)>0.001) ||
                    options.Model == 4 && (options.Warmup != 60 || options.FastHours != 1 || options.BlockSeconds != 60))
                    Property(Get("StudyCriteria"), Get("StudyOffGrid"));
            }
            Property("Block [s]",options.BlockSeconds);Property("Warm-up",options.Warmup);Property("Restart",options.Restart);
            Property("Seed",options.SeedFirst<0 ? "—" : RowSpan(options.SeedFirst,options.SeedLast));
            Property("Fast [h]",options.FastHours);Property("Slow [h]",options.SlowHours);
            Property("Extended",options.Extended);Property("Channels, individual",options.SingleChannels);
            Property("Library [keV]",JoinValues(options.Library));Property("Tests",r.Tests);
            Property("Seconds, train",r.TrainingTime);Property("Seconds, ready",r.ReadyTime);
            Property("Truncated",r.Limited);Property("Rows pending",r.Pending);
            if(d.Pair!=null)
            {
                Property(Get("FlowResult"),d.Outcome);
                Property("Visible transitions SHA-256",d.LibraryFingerprint);
                if(d.BandHigh>d.BandLow)
                {
                    Property("Selected channels [start,end)",d.BandLow.ToString(Inv)+"–"+d.BandHigh.ToString(Inv));
                    long x=0,y=0;
                    for(int i=d.BandLow;i<d.BandHigh;i++) { x+=d.Sample.Counts[i]; y+=d.Reference.Counts[i]; }
                    Property("Selected counts",x); Property("Selected reference counts",y);
                    Property("Selected expected counts",y*d.Sample.Seconds/d.Reference.Seconds);
                }
                if(d.Checks?.Trend!=null)
                {
                    Property("Trend rows",RowSpan(d.Checks.Low,d.Checks.High));
                    Property("Trend blocks",d.Checks.Trend.Blocks);
                    Property("Newey-West lags",d.Checks.Trend.Lags);
                    Property("Step [cps]",d.Checks.Trend.Difference);
                    Property("Step uncertainty [cps]",d.Checks.Trend.Error);
                    Property("Step counting error [cps]",d.Checks.Trend.CountingError);
                }
                Property(Get("AnalysisSample"),RowSpan(d.Hit.First,d.Hit.Last));Property(Get("Background"),d.Background);
                Property("Live [s], sample",d.Sample.Seconds);Property("Live [s], reference",d.Reference.Seconds);
                Property("Anchors [keV]",d.Anchors==null ? "auto" : JoinValues(d.Anchors));
                Property("Applied",d.Pair.Aligned);Property("Lost, low",d.Pair.LostLow);Property("Lost, high",d.Pair.LostHigh);
                Property("Gain",d.Pair.Aligned ? d.Pair.Study.Gain : 1);
                Property("Offset",d.Pair.Aligned && d.Pair.Study.CanAlign ? d.Pair.Study.Offset : 0);
                var study=d.Pair.Study;
                if(study!=null)
                {
                    Property("Scale decision",study.State);Property("Model",study.Model);
                    Property("Suspect",study.Suspect);Property("CanAlign",study.CanAlign);
                    Property("Single anchor",study.SingleAnchor);Property("IsMixture",study.IsMixture);
                    Property("Search drift",study.SearchDrift);Property("Centre mismatch",study.CenterMismatch);
                    Property("Width change",study.WidthChange);Property("Unresolved shape",study.UnresolvedShape);
                    Property("Last channel",study.Edge);Property("Edge outlier",study.OverflowLike);
                    Property("Edge sample [cps]",study.EdgeSample);Property("Edge reference [cps]",study.EdgeReference);
                    Property("Edge score change",study.EdgeEffect);Property("Edge sensitive",study.EdgeSensitive);
                    Property("Single gain",study.SingleGain);Property("Single offset",study.SingleOffset);
                    Property("Additional sigma at full scale [ch]",study.Broadening);
                    Property("Can interpret lines",d.Pair.CanInterpret);Property("Off-centre sample",study.OffCenter);
                    Property("Profile broadening",study.ProfileWidth);Property("D stable",study.StableScore);
                    Property("D gain",study.GainScore);Property("D affine",study.AffineScore);
                    Property("D single",study.ValidationDeviance);Property("D drift",study.DriftDeviance);
                    Property("D mixture",study.MixtureDeviance);Property("D anchors",study.PeakValidationDeviance);
                    Property("Gain A",study.MixtureBase);Property("Gain B",study.MixtureGain);
                    Property("Fraction B",study.MixtureFraction);Property("Drift min",study.DriftFrom);
                    Property("Drift max",study.DriftTo);Property("Time pattern",study.TimePattern);
                    Property("Time shift, relative",study.TimeSpanGain);Property("Reference sides disagree",study.SidesDisagree);
                }
                Property(Get("StudyScales"),ScaleSummary(d.Pair));Property(Get("StudyEvidence"),Get("StudyEvidenceHint"));Property(Get("StudyLimit"),Get("StudyLimitHint"));
            }
            var ext=d.External;
            if(ext!=null)
            {
                Property(Get("StudyExternal"),ext.Source.Name);Property("Units",ext.Source.Units);Property("Zone",ext.Source.Zone);
                Property("Location",ext.Source.Location);Property("Sensitivity",ext.Source.Sensitivity);
                Property("Resolution [s]",ext.Source.ResolutionSeconds);Property("Clock [s]",ext.Source.ClockSeconds);
                Property("Match ± [s]",ext.WindowSeconds);Property("Coverage",ext.Coverage);Property("Missing",ext.Missing);
                Property("r",ext.R);Property("r (control)",ext.ControlR);Property(Get("StudyCaution"),Get("ExternalCaution"));
            }
            yield return meta;
            string Timestamp(DateTime t) => t==DateTime.MinValue ? "" : t.ToString("O",Inv);
            var events=new StudyTable(Get("AnalysisFound"),"ID","UTC start","UTC end",Get("StudyRows"),Get("StudyEpisode"),
                "ch min","ch max","X","μ","s","X ref","s ref","√D","p","p × N",Get("StudyMode"),Get("StudyQuality"),
                "Search ±","Before","After",Get("CpsStatistics"),Get("SpectrumShift"),
                Get("ShiftScale"),Get("ShiftValue"),Get("ShiftWindow"),Get("DriftReferenceRows"),Get("ShiftProfile"),
                Get("ShiftLines"),Get("ShiftStable"),Get("ShiftPairs"),Get("ShiftRateChange"),Get("ShiftShareChange"));
            var proof=new StudyTable(Get("StudyWindows"),"ID",Get("StudyRows"),"ch min","ch max","s","X","μ","√D","Search ±","Shape");
            int id=0;
            foreach(var h in r.Hits.Concat(r.Shifts))
            {
                token.ThrowIfCancellationRequested();
                var shift=h.SpectrumShift ? h.ShiftSummary : null;
                events.Add(h.First,h.Last,++id,Timestamp(h.Start),Timestamp(h.End),RowSpan(h.First,h.Last),
                    Math.Max(h.Last,h.EpisodeLast)+1,h.Low,h.High,h.Observed,h.Expected,h.Exposure,
                    h.Model==0 ? (object)h.ReferenceCounts : null,h.Model==0 ? (object)h.ReferenceSeconds : null,
                    h.Score,h.LocalP,Math.Min(1,h.LocalP*r.Tests),h.ShiftOnly ? Get("SpectrumShift") : h.Shape ? Get("AnalysisByShape") : ModelName(h.Model),
                    h.Drift ? Get("AnalysisShift") : h.Expected==0 && h.Observed>0 ? Get("StudyUnsupported") : Get("StudyEstimate"),
                    RowSpan(h.SearchLeft,h.SearchRight),h.BeforeFirst<0 ? "—" : RowSpan(h.BeforeFirst,h.BeforeLast),
                    h.AfterFirst<0 ? "—" : RowSpan(h.AfterFirst,h.AfterLast),
                    WaterfallConfidence.Describe(r,h),h.SpectrumShift ? ShiftText(h) : "",
                    shift==null ? "" : ShiftScale(shift),shift?.ShiftPercent,
                    shift==null ? "" : RowSpan(shift.First,shift.Last),
                    shift==null ? "" : RowSpan(shift.BeforeFirst,shift.BeforeLast),
                    shift?.ProfileRows,shift?.ShiftLines,shift?.StableLines,shift?.ProfilePairs,
                    h.Shape ? BandRateChange(h) : h.SpectrumShift ? RateChange(h.Observed,h.Expected) : "",
                    h.Shape ? RateChange(h.Observed,h.Expected) : "");
                foreach(var e in h.Support) proof.Add(e.First,e.Last,id,RowSpan(e.First,e.Last),e.Low,e.High,e.Seconds,e.Observed,
                    e.Expected,Math.Sign(e.Observed-e.Expected)*Math.Abs(e.Score),RowSpan(e.Left,e.Right),e.Shape);
            }
            yield return events;
            // Export the exact source of every episode maximum, including
            // weaker windows that may be the only overlap of a count event.
            var measurements=ShiftMeasurementTable();
            id=r.Hits.Count;
            foreach(var episode in r.Shifts)
            {
                id++;
                int count=episode.ShiftWindows?.Count ?? 1;
                for(int i=0;i<count;i++)
                {
                    token.ThrowIfCancellationRequested();
                    var w=episode.ShiftWindows==null ? episode : episode.ShiftWindows[i];
                    AddShiftMeasurement(measurements,id,w);
                    if(measurements.Rows.Count==4096) { yield return measurements; measurements=ShiftMeasurementTable(); }
                }
            }
            if(measurements.Rows.Count>0) yield return measurements;
            if(d.Pair!=null)
            {
                foreach(var t in Evidence(d.Pair,d.Sample,d.Reference,d.Scale,d.Hit,r,d.Candidate,d.Companions,ext!=null,d.LineNames,d.Library)) yield return t;
                var spectrum=new StudyTable(Get("StudyReportNet"),"ch","keV",Get("AnalysisSample"),Get("Background"),
                    Get("StudyReportFit"),"Δ raw [cps]","Δ [cps]","u raw [cps]");
                for(int i=0;i<d.Sample.Counts.Length;i++)
                {
                    double x=d.Sample.Counts[i],y=d.Reference.Counts[i],z=d.Pair.Reference[i],a=d.Sample.Seconds,b=d.Reference.Seconds;
                    spectrum.Add(-1,-1,i,d.Scale?.ChannelToEnergy(i),d.Sample.Counts[i],d.Reference.Counts[i],z,
                        x/a-y/b,x/a-z/b,Math.Sqrt(x/a/a+y/b/b));
                }
                yield return spectrum;
            }
            yield return proof;
            var bands=new StudyTable(Get("Band"),"ID",Get("Band"),"ch min","ch max");
            for(int i=0;i<r.Bands.Count;i++) bands.Add(-1,-1,i,r.Bands[i].Name,r.Bands[i].Low,r.Bands[i].High);
            yield return bands;
            foreach(var table in AuditTables(r)) yield return table;
            var parts=new StudyTable(Get("StudyReportMask"),"Part",Get("StudyRows"));
            for(int i=0;i<r.Parts.Count;i++) parts.Add(-1,-1,i,RowSpan(r.Parts[i].First,r.Parts[i].Last));
            yield return parts;
            if(d.Drift!=null && d.Drift.Length>0)
            {
                var history=new StudyTable(Get("AnalysisStability"),Get("DriftRows"),"UTC",
                    Get(d.Drift[0].Calibrated ? "DriftNominalEnergy" : "DriftNominalChannel"),Get("DriftChannel"),
                    Get("DriftEnergy"),Get("DriftPercent"),Get("DriftError"),Get("DriftFwhm"),Get("DriftArea"),"°C",
                    Get("DriftStatus"),Get("DriftAreaError"),Get("DriftSkew"),Get("DriftResidual"),Get("StudyExposure"),
                    Get("ShiftSignal"),Get("DriftOriginal"),Get("DriftSegment"),Get("DriftBreak"),Get("DriftReferenceRows"),
                    Get("DriftDeltaChannel"),Get("DriftRelativePercent"),Get("DriftPlotted"),"ID",Get("DriftReferenceId"));
                int pointId=0;
                foreach(var p in d.Drift)
                {
                    token.ThrowIfCancellationRequested();
                    history.Add(p.First,p.Last,RowSpan(p.First,p.Last),p.HasTime ? UTC(p.End) : "",p.Energy,p.Channel,p.EnergyCenter,
                        p.Percent,p.Error,p.Fwhm,p.AreaRate,p.Temperature,DriftState(p),p.AreaError,p.Skew,p.Residual,
                        p.Seconds,p.Significance,RowSpan(p.OriginalFirst,p.OriginalLast),p.Segment,p.BreakBefore,
                        p.ReferenceIndex<0 ? "—" : DriftRange(d.Drift[p.ReferenceIndex]),p.DeltaChannel,p.RelativePercent,
                        p.Plotted,++pointId,p.ReferenceIndex<0 ? null : (object)(p.ReferenceIndex+1));
                }
                yield return history;
            }
            if(d.Research!=null)
            {
                var research=d.Research;
                var corr=new StudyTable(Get("StudyReportCorr"),"X","Y","Lag [blocks]","N","r","r detrended");
                foreach(var c in research.Correlations) corr.Add(-1,-1,research.Series[c.X].Name,research.Series[c.Y].Name,c.Lag,c.N,c.R,c.Detrended);
                yield return corr;
                var periods=new StudyTable(Get("StudyReportSignals"),"Series","h","Power","Validation","Coverage","Cycles");
                foreach(var p in research.Periods) periods.Add(-1,-1,research.Series[p.Series].Name,p.Hours,p.Power,p.ValidationPower,p.Coverage,p.Cycles);
                yield return periods;
                var models=new StudyTable(Get("StudyReportResearch"),"Method","Rank","Seed","Error","SSE","Stability","k","Shape","Weight","Residual");
                foreach(var m in research.Models)
                {
                    int k=0;
                    foreach(var c in m.Components) models.Add(-1,-1,m.Method,m.Rank,m.Seed,m.Error,m.SSE,m.Stability,
                        ++k,JoinValues(c.Shape),JoinValues(c.Weight),JoinValues(c.Residual));
                    if(k==0) models.Add(-1,-1,m.Method,m.Rank,m.Seed,m.Error,m.SSE,m.Stability);
                }
                yield return models;
            }
            if(ext!=null)
            {
                var observations=new StudyTable(Get("StudyReportSource"),"UTC",ext.Source.Name,ext.Source.Units);
                foreach(var point in ext.Source.Rows) observations.Add(-1,-1,Timestamp(point.Utc),point.Value,ext.Source.Units);
                yield return observations;
                var matched=new StudyTable(Get("StudyExternal"),"UTC","Part","Control",Get("Cps"),ext.Source.Units);
                foreach(var p in ext.Pairs) matched.Add(-1,-1,Timestamp(p.Utc),p.Part,p.Control,p.Detector,p.External);
                yield return matched;
            }
        }

        static string CsvField(string field)
        {
            string value=field??"", trim=value.TrimStart();
            if(trim.Length>0 && "=+-@".IndexOf(trim[0])>=0 && !double.TryParse(trim,NumberStyles.Float,Inv,out _)) value="'"+value;
            return "\""+value.Replace("\"","\"\"")+"\"";
        }

        static void WriteReport(ReportData d,string path,CancellationToken token)
        {
            bool html=path.EndsWith(".html",StringComparison.OrdinalIgnoreCase);
            if(!html && !path.EndsWith(".csv",StringComparison.OrdinalIgnoreCase)) throw new IOException(Get("StudyReportFormat"));
            string tmp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
            string H(string s)=>WebUtility.HtmlEncode(s);
            try
            {
                token.ThrowIfCancellationRequested();
                using(var output=new StreamWriter(new FileStream(tmp,FileMode.CreateNew,FileAccess.Write,FileShare.None),new UTF8Encoding(true)))
                {
                    string title=Get("StudyReportTitle")+" · "+d.File;
                    if(html)
                    {
                        output.WriteLine("<!doctype html><meta charset=utf-8><title>"+H(title)+"</title><style>"+
                            "body{font:15px Segoe UI,sans-serif;color:#142942;margin:3vw}h1{font-size:26px}p{white-space:pre-line;max-width:80em}"+
                            "details{margin:12px 0;border:1px solid #c9d8e6}summary{cursor:pointer;background:#e8f3fb;padding:10px;font-weight:600}"+
                            "section{overflow:auto;max-height:62vh}table{border-collapse:collapse;font:13px Consolas,monospace}th,td{padding:5px 9px;border:1px solid #dee5ec;max-width:60em;overflow-wrap:anywhere;white-space:pre-line}"+
                            "th{position:sticky;top:0;background:#163653;color:white}tr:nth-child(even){background:#f5f8fc}svg{width:100%;max-height:300px}"+
                            "</style><h1>"+H(title)+"</h1><p>"+H(d.Summary)+"</p><p>"+H(Get("StudyReportNote"))+"</p>");
                        if(d.Pair!=null)
                        {
                            output.WriteLine("<h2>"+H(Get("FlowResult"))+"</h2><p>"+H(d.Outcome)+"</p>");
                            int n=d.Sample.Counts.Length;
                            var delta=Enumerable.Range(0,n).Select(i=>d.Sample.Counts[i]/d.Sample.Seconds-d.Pair.Reference[i]/d.Reference.Seconds).ToArray();
                            double peak=Math.Max(1e-12,delta.Max(x=>Math.Abs(x)));
                            output.WriteLine("<h2>"+H(Get("StudyReportNet"))+" · "+H(RowSpan(d.Hit.First,d.Hit.Last))+"</h2><p>± "+
                                N(peak)+" "+H(Get("Cps"))+" · ch 0–"+(n-1).ToString(Inv)+"</p><svg viewBox='0 0 1200 220'><path stroke='#97afc4' d='M0 110H1200'/>"+
                                "<polyline fill='none' stroke='#00787b' stroke-width='1.2' points='");
                            for(int i=0;i<n;i++) output.Write(N(i*1200.0/(n-1))+","+N(110-105*delta[i]/peak)+" ");
                            output.WriteLine("'/></svg>");
                        }
                    }
                    else output.WriteLine(CsvField(title)+","+CsvField(d.Summary)+","+CsvField(Get("StudyReportNote")));
                    int index=0;
                    foreach(var table in ReportTables(d,token))
                    {
                        token.ThrowIfCancellationRequested();
                        if(html) output.WriteLine("<details"+(++index<=3 ? " open" : "")+"><summary>"+H(table.Title)+" ("+
                            table.Rows.Count.ToString(Inv)+")</summary><section><table><thead><tr>"+
                            string.Concat(table.Columns.Select(c=>"<th>"+H(c)+"</th>"))+"</tr></thead><tbody>");
                        else output.WriteLine(CsvField(table.Title)+","+string.Join(",",table.Columns.Select(CsvField)));
                        foreach(var row in table.Rows)
                        {
                            token.ThrowIfCancellationRequested();
                            if(html) output.WriteLine("<tr>"+string.Concat(row.Select(c=>"<td>"+H(c)+"</td>"))+"</tr>");
                            else output.WriteLine(CsvField(table.Title)+","+string.Join(",",row.Select(CsvField)));
                        }
                        if(html) output.WriteLine("</tbody></table></section></details>");
                    }
                }
                token.ThrowIfCancellationRequested();
                if(File.Exists(path)) File.Replace(tmp,path,null);
                else File.Move(tmp,path);
            }
            finally { if(File.Exists(tmp)) File.Delete(tmp); }
        }
    }
}
