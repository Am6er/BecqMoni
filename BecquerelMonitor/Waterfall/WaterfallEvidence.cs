using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using static BecquerelMonitor.WaterfallText;
using Scan = BecquerelMonitor.WaterfallSearch;

namespace BecquerelMonitor
{
    internal sealed partial class DocWaterfall
    {
        Func<Scan.Hit,bool> hitFilter;
        internal Action<AswfSlice,AswfSlice,string,BackgroundMode> OpenFsa;

        void FilterJournal()
        {
            if (found == null) return;
            using (var dialog = StudyDialog("StudyFilter",540,360))
            {
                var layout = Section();
                var start = Number(); var end = Number();
                start.Maximum = end.Maximum = count;
                start.Value = 1; end.Value = count;
                var low = Adjust(0,0,999999);
                var high = Adjust(0,0,999999);
                var seconds = Adjust(0,0,999999999,0);
                var maxP = Adjust(1,0,1,6);
                var apply = ButtonFor("StudyOK");
                var reset = ButtonFor("StudyReset");
                Line(layout,LabelFor("StudyRows"),Actions(start,end));
                Line(layout,LabelFor("StudyFilterEnergy"),Actions(low,high));
                Line(layout,LabelFor("StudyMinTime"),seconds);
                Line(layout,LabelFor("StudyMaxP"),maxP);
                Line(layout,LabelFor("StudyEstimate"));
                Line(layout,apply,reset);
                dialog.Controls.Add(layout);
                apply.DialogResult = DialogResult.OK;
                reset.DialogResult = DialogResult.Retry;
                var answer = dialog.ShowDialog(this);
                if (closed || found == null) return;
                if (answer == DialogResult.Retry) hitFilter = null;
                else if (answer == DialogResult.OK)
                {
                    long a=(long)start.Value-1,b=(long)end.Value-1;
                    double l=(double)low.Value,r=(double)high.Value, t=(double)seconds.Value,p=(double)maxP.Value;
                    var scale = calibration;
                    if (a>b || r>0 && l>r || (r>0 || l>0) && scale==null)
                    { MessageBox.Show(this,Get("StudyInvalid")); return; }
                    hitFilter = h => h.First<=b && Math.Max(h.Last,h.EpisodeLast)>=a && h.Exposure>=t &&
                        (p==1 || h.LocalP<=p) && ((l==0 && r==0) || h.Low>=0 && scale.ChannelToEnergy(h.High)>=l &&
                        (r==0 || scale.ChannelToEnergy(h.Low)<=r));
                }
                else return;
                FillHits();
            }
        }

        void TransferStudy(int command)
        {
            if (command==1 && comparison==null && Selection!=null && calibration!=null && comparing==null) {ExportCheckedSelection(true);return;}
            if (comparison==null || comparing!=null || calibration==null) { reviewValue.Text=Get("StudyInspect");return; }
            if (command==3 && !AppUi.AskYesNo(this,Get("StudyGlobalFsa"),Get("StudyFsa"),MessageBoxIcon.Information,true)) return;
            SetReference(true,command);
        }

        void SelectCompanions()
        {
            if (choice==null || calibration==null) return;
            var library = eventLibrary.GroupBy(x=>x.Name).OrderBy(g=>g.Key).ToArray();
            if (library.Length==0) { lineInfo.Text=Get("NoLines");return; }
            using(var form=StudyDialog("StudyNuclide",500,340))
            {
                var list = new ListBox { Dock=DockStyle.Fill };
                foreach(var group in library) list.Items.Add(group.Key+"  ("+group.Count().ToString(Inv)+")");
                list.SelectedIndex=Math.Max(0,Array.FindIndex(library,g=>g.Key==choice.Candidate));
                var apply=ButtonFor("StudyOK"); apply.Dock=DockStyle.Bottom;
                apply.DialogResult=DialogResult.OK;
                list.DoubleClick+=(s,e)=>form.DialogResult=DialogResult.OK;
                var help = LabelFor("FlowChoose");
                help.Dock = DockStyle.Top;
                form.Controls.Add(list);form.Controls.Add(apply);form.Controls.Add(help);
                if (form.ShowDialog(this)!=DialogResult.OK || closed || choice==null || list.SelectedIndex<0) return;
                var selected=library[list.SelectedIndex];
                choice.Candidate=selected.Key;
                choice.Companions=selected.OrderByDescending(x=>x.Intensity).Select(x=>x.Energy).Distinct().Take(32).ToArray();
                choice.Line=-1;
                reviewPages.SelectedIndex=0;
                SetReference();
            }
        }

        static StudyTable LineTable(string title, WaterfallComparison pair, string candidate, double[] companions, string[] names,LibraryEntry[] library)
        {
            var t=new StudyTable(title,Get("FlowCandidate"),Get("AnalysisKeV"),"A/B/C/D [ch)",Get("AnalysisSample"),
                Get("Background"),"Δ "+Get("Cps"),"u(Δ)","%",Get("StudyBandsA"),Get("StudyBandsB"),Get("EventQuality"),Get("StudyLimit"),"LineStatus");
            for (int i=0; i<pair.Lines.Count; i++)
            {
                var l=pair.Lines[i];
                string status=WindowStatus(pair,l,library);
                bool overlap=status.Length>0;
                string quality=!pair.CanInterpret ? Get("ScaleTempRaw")+" "+ScaleReason(pair) : overlap ? WindowNote(status) :
                    l.Error<=0 || Math.Abs(l.Difference)<2*l.Error ? Get("EventWeak") : Get("EventIndicator");
                t.Add(-1,-1,names[i],l.Energy,
                    string.Join("/",new[]{l.A,l.B,l.C,l.D}),l.SampleRate,l.BackgroundRate,l.Difference,l.Error,l.Percent,
                    string.Join(" / ",l.SampleAreas.Select(N)),string.Join(" / ",l.BackgroundAreas.Select(N)),quality,overlap || !pair.CanInterpret ? double.NaN : l.DetectionLimit,
                    !pair.CanInterpret ? "DiagnosticOnly" : overlap ? status :
                    l.Error<=0 || Math.Abs(l.Difference)<2*l.Error ? "Weak" : "Indicator");
            }
            foreach(double en in companions.Concat(new[]{pair.RequestedEnergy}).Distinct().Where(e=>e>0 && !pair.Lines.Any(l=>l.Energy==e)))
                t.Add(-1,-1,companions.Contains(en)?candidate:"",en,"—","—","—","—","—","—","—","—",Get("EventUnavailable"),"—","Unavailable");
            return t;
        }

        static StudyTable[] Evidence(WaterfallComparison pair,AswfSlice a,AswfSlice b,
            PolynomialEnergyCalibration scale,Scan.Hit hit,Scan.Result scan,string candidate,double[] companions,bool external,string[] names,LibraryEntry[] library)
        {
            var t=new StudyTable(Get("StudyHypotheses"),Get("StudyHypotheses"),Get("StudyEvidence"),Get("StudyCaution"));
            var bands=new StudyTable(Get("Band"),Get("Band"),"ch [a,b)",Get("AnalysisSample"),Get("Background"),
                "Δ "+Get("Cps")+" · "+Get("AnalysisRaw"),"Δ "+Get("Cps")+" · "+Get("StudyMode"));
            int n=a.Counts.Length;
            string Band(string title,int lo,int hi)
            {
                if (lo<0 || hi>n || hi<=lo) return "—";
                double x=0,y=0,z=0;
                for(int i=lo;i<hi;i++){ x+=a.Counts[i]; y+=b.Counts[i]; z+=pair.Reference[i]; }
                double net=x/a.Seconds-z/b.Seconds;
                bands.Add(-1,-1,title,lo.ToString(Inv)+"–"+hi.ToString(Inv),x,y,x/a.Seconds-y/b.Seconds,net);
                return N(net);
            }
            string Range(int lo,int hi)
            {
                if (scale==null || scale.ChannelToEnergy(0)>lo || scale.ChannelToEnergy(n-1)<hi) return "—";
                int i=0,j=0;
                while(i<n && scale.ChannelToEnergy(i)<lo) i++;
                while(j<n && scale.ChannelToEnergy(j)<hi) j++;
                return Band(lo.ToString(Inv)+"–"+hi.ToString(Inv),i,j);
            }
            string total=Band(Get("AnalysisTotal"),0,n);
            string low=Range(100,500),high=Range(1000,2500);
            Range(2600,2750);
            string tail=Range(2750,2900),wide=Range(2750,3000);
            Range(2900,3000);
            string last=Band("ch "+(n-1).ToString(Inv),n-1,n);
            var f=new Scan.Forecast();
            Scan.ShapeDistances(a.Counts.Select(v=>(double)v).ToArray(),pair.Reference,
                pair.Study?.Edge==WaterfallCalibrationStudy.EdgeRole.Regular ? n : n-1,f);
            string Ratios(params double[] energies)
            {
                return string.Join("   ",energies.Select(e=>
                {
                    var line=pair.Lines.FirstOrDefault(l=>l.Energy==e);
                    return N(e)+"  "+(line==null || line.Error<=0 || !pair.CanInterpret ? "—" : N(line.Difference/line.Error));
                }));
            }
            void CheckCause(string key,string measured) => t.Add(-1,-1,Get("Cause"+key),measured,Get("Limit"+key));
            var s=pair.Study;
            CheckCause("Noise",hit.Exposure>0 ? "p = "+N(hit.LocalP)+"   n = "+hit.Support.Count.ToString(Inv) : "—");
            CheckCause("Gain",ScaleReason(pair)+" "+TransformLabel(pair));
            CheckCause("Offset","Δ c = "+N(s?.Offset??double.NaN));
            var k40=s?.Peaks.FirstOrDefault(p=>p.Accepted && Math.Abs(p.Energy-1461)<2);
            CheckCause("Width","FWHM K-40  "+N(k40?.BackgroundFwhm??pair.BackgroundFwhm)+" → "+N(k40?.SampleFwhm??pair.SampleFwhm));
            CheckCause("Mix",s==null ? "—" : ModelScores(s));
            var blocks=scan?.Blocks.Where(q=>q.First<=hit.Last && q.Last>=hit.First && q.Prediction!=null).ToArray();
            CheckCause("Rows",blocks==null || blocks.Length==0 ? "—" :
                "X = 0  "+blocks.Sum(q=>q.Prediction.Empty).ToString(Inv)+"   X > μ + 5√μ  "+blocks.Sum(q=>q.Prediction.Surplus).ToString(Inv));
            CheckCause("Natural","Δ/u   "+Ratios(1461,2615));
            CheckCause("Rn","Δ/u   "+Ratios(352,609,1120,1764,2204));
            CheckCause("Source","Δ/u   "+Ratios(662)+"  "+candidate+"  "+Ratios(companions));
            CheckCause("Shield","Δ "+Get("Cps")+"   100–500  "+low+"   1000–2500  "+high);
            CheckCause("Pile","Δ "+Get("Cps")+"   Σ "+total+"   2750–2900  "+tail+"   2750–3000  "+wide);
            CheckCause("Cosmic","Δ "+Get("Cps")+"   ch "+(n-1).ToString(Inv)+"  "+last+"  "+Get(external?"StudyExternal":"ExternalNone"));
            CheckCause("Shape","L₁ "+N(f.L1)+"   H "+N(f.Hellinger)+"   JS "+N(f.JensenShannon)+"   D "+N(f.Deviance));
            return new[]{t,LineTable(Get("AnalysisLines"),pair,candidate,companions,names,library),bands,PeakTable(pair),TimeTable(pair)};
        }

        void ShowHypotheses()
        {
            if(comparison==null) {reviewValue.Text=Get("StudyInspect");return;}
            Tables("StudyHypotheses",Get("StudyEvidenceHint")+Environment.NewLine+Get("StudyLimitHint")+Environment.NewLine+ScaleSummary(comparison),
                Evidence(comparison,analysisSample,analysisBackground,calibration,activeHit,found,choice.Candidate,choice.Companions,externalResult!=null,LibraryLabels(comparison,eventLibrary),eventLibrary));
        }

        async void CompareNeighbors()
        {
            var h=activeHit;
            if(h==null || h.BeforeFirst<0 || h.AfterFirst<0 || RecordingNow || comparison==null || comparing!=null)
            { MessageBox.Show(this,Get("StudySideMissing"));return; }
            var original=found; var scan=manualCoverage??found; var version=stamp; var a=analysisSample; var scale=calibration; var current=choice;
            var labels = eventLibrary;
            var options=new PairOptions(current);
            var companions=current.Companions;
            using(var job=comparing=new CancellationTokenSource())
            {
                var token=job.Token;
                try
                {
                    var tables=await Task.Run(()=>
                    {
                        using(var file=version.OpenForExport(token))
                        {
                            var coverage=scan!=null && scan.Parts.Any(p=>p.First<=h.BeforeFirst && p.Last>=h.AfterLast)
                                ? scan : Scan.Run(file,h.BeforeFirst,h.AfterLast,-1,-1,token,null);
                            if(original?.Busy(h.BeforeFirst,h.BeforeLast)==true || original?.Busy(h.AfterFirst,h.AfterLast)==true ||
                                !coverage.Parts.Any(p=>p.First<=h.BeforeFirst && p.Last>=h.AfterLast) ||
                                coverage.Busy(h.BeforeFirst,h.BeforeLast) ||
                                coverage.Busy(h.AfterFirst,h.AfterLast))
                                throw new InvalidOperationException(Get("AnalysisBusyRange"));
                            var blocks=TimeBlocks(file,h.First,h.Last,token);
                            var left=CleanSum(file,h.BeforeFirst,h.BeforeLast,token);
                            var right=CleanSum(file,h.AfterFirst,h.AfterLast,token);
                            StudyTable Lines(AswfSlice x, AswfSlice y, string title)
                            {
                                token.ThrowIfCancellationRequested();
                                var pair=options.Build(x,y,scale,x==a && SearchDrift(h,coverage),
                                    x==a?blocks:TimeBlocks(file,h.AfterFirst,h.AfterLast,token),title=="AnalysisBoth"?new[]{left,right}:new[]{y});
                                return LineTable(Get(title)+" · "+Get(pair.Aligned?"AnalysisCorrected":"AnalysisUncorrected"),
                                    pair,current.Candidate,companions,LibraryLabels(pair,labels),labels);
                            }
                            var all=new[]{Lines(a,left,"AnalysisBefore"),Lines(a,right,"AnalysisAfter"),
                                Lines(a,Combine(new[]{left,right}),"AnalysisBoth"),Lines(right,left,"StudySides")};
                            ValidateSource(version,null);
                            return all;
                        }
                    },token);
                    if(!closed && comparing==job && h==activeHit && !token.IsCancellationRequested)
                        Tables("StudySides",Get("StudySideHint")+"  "+RowSpan(h.BeforeFirst,h.BeforeLast)+" / "+RowSpan(h.AfterFirst,h.AfterLast),tables);
                }
                catch(Exception ex) { if(!closed && !token.IsCancellationRequested) reviewValue.Text=ex.Message; }
                finally { if(comparing==job) comparing=null; }
            }
        }
    }
}
