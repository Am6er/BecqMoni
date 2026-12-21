using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Windows.Forms;
using static BecquerelMonitor.WaterfallText;
using Hit = BecquerelMonitor.WaterfallSearch.Hit;
using Scan = BecquerelMonitor.WaterfallSearch;
using Pair = BecquerelMonitor.WaterfallComparison;

namespace BecquerelMonitor
{
    internal sealed partial class DocWaterfall
    {
        LibraryEntry[] eventLibrary = Array.Empty<LibraryEntry>();
        readonly Button concludeBand = ButtonFor("EventBandAction");
        EventChecks eventChecks;

        sealed class PairOptions
        {
            readonly bool align;
            readonly double energy;
            readonly double[] anchors, companions;
            readonly WaterfallCalibrationStudy.EdgeRole edge;

            internal PairOptions(ViewChoice view)
            {
                align=view.Align;
                energy=view.Energy;
                anchors=view.Anchors;
                companions=view.Companions;
                edge=view.Edge;
            }

            internal Pair Build(AswfSlice sample, AswfSlice reference, PolynomialEnergyCalibration scale,
                bool drift, AswfSlice[] blocks, AswfSlice[] sides, bool detail=true)
            {
                var pair=Pair.BuildDetailed(sample,reference,scale,align,drift,energy,anchors,edge,blocks,sides);
                if(detail) pair.AddLines(sample,reference,scale,companions);
                return pair;
            }
        }

        sealed class EventChecks
        {
            internal Pair[] Neighbours;
            internal WaterfallEventTrend.Result Trend;
            internal long Low, High;
            internal bool OtherHits;
        }

        static EventChecks CheckEvent(IWaterfallReader file, Scan.Result coverage, Hit h, int reference,
            PairOptions options, AswfSlice a, AswfSlice[] blocks, Pair current, AswfSlice[] sides,
            PolynomialEnergyCalibration scale, bool drift, bool live, CancellationToken token)
        {
            var checks=new EventChecks();
            if(live || reference==3 || h.BeforeFirst<0 || h.AfterFirst<0 ||
                !coverage.Parts.Any(p=>p.First<=h.BeforeFirst && p.Last>=h.AfterLast) ||
                coverage.Hits.Any(e=>e.First<=h.BeforeLast && Math.Max(e.Last,e.EpisodeLast)>=h.BeforeFirst ||
                    e.First<=h.AfterLast && Math.Max(e.Last,e.EpisodeLast)>=h.AfterFirst)) return checks;

            if(h.Low<0 && h.Exposure>0 && h.Model==0)
            {
                checks.Low=Math.Min(h.BeforeFirst,h.SearchLeft);
                checks.High=Math.Max(h.AfterLast,h.SearchRight);
                checks.OtherHits=coverage.Hits.Any(e=>e!=h && e.First<=checks.High &&
                    Math.Max(e.Last,e.EpisodeLast)>=checks.Low);
                checks.Trend=WaterfallEventTrend.Evaluate(coverage,h.First,h.Last,checks.Low,checks.High,token);
            }
            if(scale==null || drift || current.Lines.Count==0) return checks;
            // Each alternative gets its own scale decision, on the same sample.
            var left=reference==2 ? CleanSum(file,h.BeforeFirst,h.BeforeLast,token) : sides[0];
            var right=reference==0 ? CleanSum(file,h.AfterFirst,h.AfterLast,token) : sides[sides.Length-1];
            var pairs=new Pair[3];
            for(int i=0;i<3;i++)
            {
                token.ThrowIfCancellationRequested();
                var parts=i==1 ? new[]{left,right} : new[]{i==0 ? left : right};
                pairs[i]=i==reference ? current : options.Build(a,parts.Length==1 ? parts[0] : Combine(parts),
                    scale,drift,blocks,parts,false);
            }
            checks.Neighbours=pairs;
            return checks;
        }

        string Sensitivity(Pair[] pairs)
        {
            if(pairs==null) return Get("EventNoSides");
            var titles=new[]{Get("AnalysisBefore"),Get("AnalysisBoth"),Get("AnalysisAfter")};
            // Prefer a change losing support under an alternative reference.
            // Reusing the sample cannot provide independent replication.
            var family=pairs.Select(p=>Family(p,eventLibrary)).ToArray();
            var usable=Enumerable.Range(0,3).Where(i=>pairs[i].CanInterpret).ToArray();
            string Members(int i) => family[i]==null ? "" : family[i].Key+" "+string.Join(",",
                family[i].Select(n=>n.Name).OrderBy(n=>n,StringComparer.Ordinal));
            bool revised=usable.Select(Members).Distinct().Count()>1;
            var subject=family[1]??family.FirstOrDefault(g=>g!=null);
            string best=null;
            string shared=null;
            double priority=-1;
            foreach(double energy in Pair.Presets)
            {
                var lines=pairs.Select(p=>p.Lines.FirstOrDefault(l=>l.Energy==energy)).ToArray();
                var valid=Enumerable.Range(0,3).Where(i=>pairs[i].CanInterpret && lines[i]!=null &&
                    lines[i].Error>0 && Independent(pairs[i],lines[i])).ToArray();
                if(valid.Length==0)
                {
                    if(shared==null && usable.Length>=2 && usable.All(i=>lines[i]!=null && lines[i].Error>0 &&
                        lines[i].Difference>=2*lines[i].Error && !Independent(pairs[i],lines[i])))
                        shared=Format("EventShared",energy,string.Join(" · ",usable.Select(i=>
                            titles[i]+" "+Format("EventDelta",lines[i].Difference,lines[i].Error))));
                    continue;
                }
                double Z(int i) => lines[i].Difference/lines[i].Error;
                int State(int i) => Math.Abs(Z(i))<2 ? 0 : Math.Sign(Z(i));
                bool changed=valid.Select(State).Distinct().Count()>1;
                double strongest=valid.Max(i=>Math.Abs(Z(i)));
                if(strongest<2) continue;
                bool supports=subject!=null && Matches(energy,eventLibrary).Any(m=>subject.Any(n=>n.Name==m.Name));
                double rank=(changed ? 4 : 0)+(supports ? 2 : 0)+(valid.Contains(1) && State(1)!=0 ? 1 : 0)+
                    (changed ? 1/(1+valid.Min(i=>Math.Abs(Z(i)))) : strongest/(1+strongest));
                if(rank<=priority) continue;
                priority=rank;
                string Measure(int i) => titles[i]+" "+(valid.Contains(i) ?
                    Format("EventDelta",lines[i].Difference,lines[i].Error) : Get("EventDiagnostic"));
                best=Format("EventSensitivity",energy,string.Join(" · ",new[]{1,0,2}.Select(Measure)))+
                    (revised ? "" : " "+Get(changed ? "EventDependent" : valid.Length<3 ? "EventLimited" : "EventSame"));
            }
            string verdict=best ?? Get(usable.Length<2 ? "EventNoSides" : "EventNoStrong");
            if(revised) verdict+=" "+Format("EventFamilyChange",subject.Key,
                string.Join(", ",usable.Where(i=>family[i]?.Key==subject.Key).Select(i=>titles[i])));
            if(shared!=null) verdict+=Environment.NewLine+shared;
            return verdict;
        }

        string Conclusion()
        {
            var text=SignalSummary(comparison,LibraryLabels(comparison,eventLibrary),eventLibrary);
            if(comparison.CanInterpret && comparison.Lines.Count>0)
                text+=Environment.NewLine+Sensitivity(eventChecks?.Neighbours);
            if(!manualReview && activeHit.Low<0)
            {
                var t=eventChecks?.Trend;
                text+=Environment.NewLine+(t==null ? Get("EventNoTrend") :
                    Format("EventTrend",RowSpan(eventChecks.Low,eventChecks.High),t.Difference,t.Error)+
                    " "+Get(Math.Abs(t.Difference)<2*Math.Max(t.Error,t.CountingError) ? "EventNoStep" : "EventStep")+
                    (t.CountingError>t.Error ? " "+Format("EventFloor",t.CountingError) : "")+
                    (eventChecks.OtherHits ? " "+Get("EventOther") : ""));
            }
            return text;
        }

        void ConcludeBand()
        {
            if(comparison==null || choice==null || comparing!=null) return;
            choice.BandLow=bandLow;
            choice.BandHigh=bandHigh;
            reviewValue.Text=EventResult(activeHit);
        }

        string RawBand(int lo,int hi,bool share)
        {
            long x=0,y=0;
            for(int i=lo;i<hi;i++) { x+=analysisSample.Counts[i]; y+=analysisBackground.Counts[i]; }
            double expected=y*analysisSample.Seconds/analysisBackground.Seconds;
            var region=Format("AnalysisChannels",lo,hi-1);
            if(calibration!=null) region+=" · "+Format("FlowBand",calibration.ChannelToEnergy(lo),calibration.ChannelToEnergy(hi));
            var text=region+Environment.NewLine+Format("EventRaw",x,y,expected,RateChange(x,expected));
            if(comparison.Aligned && comparison.CanInterpret && !share)
            {
                double mapped=0;
                for(int i=lo;i<hi;i++) mapped+=comparison.Reference[i];
                text+=Environment.NewLine+Format("FlowRates",Get("EventAligned"),
                    RateChange(x/analysisSample.Seconds,mapped/analysisBackground.Seconds),
                    x/analysisSample.Seconds,mapped/analysisBackground.Seconds);
            }
            if(share && analysisSample.Total>0 && analysisBackground.Total>0)
            {
                double a=100.0*x/analysisSample.Total,b=100.0*y/analysisBackground.Total;
                text+=Environment.NewLine+Format("EventShare",a,b,RateChange(a,b));
            }
            else if(share) text+=Environment.NewLine+Get("EventNoShare");
            if(calibration==null || !comparison.CanInterpret) text+=" "+Get("EventNoEnergy");
            return text;
        }

        string EventResult(Hit h)
        {
            var lines=new List<string>();
            if(!manualReview)
            {
                string kind=Get(h.Shape ? "FlowShape" : h.Model!=0 ? "FlowForecast" : "FlowNeighbour");
                string subject=h.Low<0 ? Get("AnalysisTotal") : Format("AnalysisChannels",h.Low,h.High);
                lines.Add(Format("EventSearch",subject,kind,h.Observed,h.Expected,RateChange(h.Observed,h.Expected),h.Exposure));
                if(!double.IsNaN(h.LocalP) && found!=null && found.Tests>0)
                {
                    double adjusted=Math.Min(1,h.LocalP*found.Tests);
                    lines.Add(Format("EventP",h.LocalP,found.Tests,adjusted)+" "+
                        Get(adjusted>=0.05 ? "EventNotConfirmed" : "EventScreen"));
                }
                else lines.Add(Get("EventNoP"));
                if(h.Low>=0) lines.Add(RawBand(h.Low,h.High+1,h.Shape));
            }
            if(choice.BandHigh>choice.BandLow)
                lines.Add(Get("EventChosen")+" "+RawBand(choice.BandLow,choice.BandHigh,false));
            if(manualReview && choice.BandHigh>choice.BandLow)
                lines.Add(Format("EventLive",analysisSample.Seconds,analysisBackground.Seconds));
            double sample=analysisSample.Total/analysisSample.Seconds;
            double background=analysisBackground.Total/analysisBackground.Seconds;
            lines.Add(Format("FlowRates",Get("FlowTotal"),RateChange(sample,background),sample,background));
            return string.Join(Environment.NewLine,lines);
        }
    }
}
