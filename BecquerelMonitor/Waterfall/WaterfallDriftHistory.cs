using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using static BecquerelMonitor.WaterfallText;

namespace BecquerelMonitor
{
    internal sealed class WaterfallDriftPoint
    {
        public long First, Last;
        public DateTime Start, End;
        public double Energy, Channel = double.NaN, EnergyCenter = double.NaN, Error = double.NaN;
        public double Percent = double.NaN, Fwhm = double.NaN, AreaRate = double.NaN, Temperature = double.NaN;
        public double Skew=double.NaN, Residual=double.NaN, AreaError=double.NaN;
        public bool ReadFailed, AfterReadFailure, RowTooLong, Extended;
        public double OriginalNet=double.NaN, OriginalSignificance=double.NaN;
        // A pooled fit must also have local support at the measured position.
        public bool OriginalPositionSupported;
        public bool Supported => !Extended || OriginalSignificance>=2 && OriginalPositionSupported;
        public bool HasTime => !ReadFailed && Start!=DateTime.MinValue && End!=DateTime.MinValue && End>=Start;
        public double PlotRow => First+1.0+0.5*(Last-First);
        public int PlotPrevious=-1;
        public bool Rejected, BreakBefore, IdentityUncertain, Calibrated, Plotted;
        public long OriginalFirst, OriginalLast;
        public int Segment, ReferenceIndex=-1;
        public double DeltaChannel=double.NaN, RelativePercent=double.NaN;
        internal double Sigma, Gain=double.NaN;
        public double Seconds, Significance=double.NaN;
    }
    internal static class WaterfallDriftHistory
    {
        static bool Finite(double x) => !double.IsNaN(x) && !double.IsInfinity(x);
        static bool NewPart(long[] first,long[] last,int i) =>
            i==0 || first[i]>last[i-1] || first[i]<first[i-1] || last[i]<last[i-1];

        internal static int[] BuildShifts(WaterfallDriftPoint[] points, long[] first, long[] last,
            out double[] delta, out double[] percent)
        {
            int n = points.Length, reference = -1, segment=0;
            if (first.Length != n || last.Length != n) throw new ArgumentException();
            var references = new int[n];
            delta = new double[n];
            percent = new double[n];
            for (int i = 0; i < n; i++)
            {
                // PeakAnchor windows overlap within each part. Read may extend a rejected
                // window backwards, so continuity must use the original bounds.
                var p = points[i];
                if(NewPart(first,last,i) || p!=null && p.BreakBefore)
                {
                    if(p!=null) p.BreakBefore=i>0;
                    reference=-1;
                    segment++;
                }
                delta[i] = percent[i] = double.NaN;
                if (p != null && !p.Rejected && p.Supported && Finite(p.Channel) && p.Channel > 0)
                {
                    if (reference < 0) reference = i;
                    double channel = points[reference].Channel;
                    double shift = 100 * (p.Channel / channel - 1);
                    if (Finite(shift))
                    {
                        delta[i] = p.Channel - channel;
                        percent[i] = shift;
                    }
                }
                references[i] = reference;
                if(p!=null)
                {
                    p.OriginalFirst=first[i]; p.OriginalLast=last[i];
                    p.Segment=segment; p.ReferenceIndex=reference;
                    p.DeltaChannel=delta[i]; p.RelativePercent=percent[i];
                }
            }
            return references;
        }

        internal static int[] BuildPlotIndices(WaterfallDriftPoint[] points, int[] references, double[] shifts)
        {
            if (references.Length != points.Length || shifts.Length != points.Length) throw new ArgumentException();
            // Keep the first row for each measured interval, including the reference itself.
            var seen = new HashSet<Tuple<int, long, long>>();
            var indices = new List<int>();
            int previous=-1;
            for (int i = 0; i < points.Length; i++)
            {
                var p = points[i];
                if(p!=null) { p.Plotted=false; p.PlotPrevious=-1; }
                if(p==null || p.Rejected || references[i]<0 || !Finite(shifts[i]) ||
                    !p.Supported)
                {
                    previous=-1;
                    continue;
                }
                if(!seen.Add(Tuple.Create(references[i],p.First,p.Last))) continue;
                // Preserve adjacency in source order before sorting by measured midpoint.
                if(previous>=0 && references[previous]==references[i] && points[previous].PlotRow<p.PlotRow)
                    p.PlotPrevious=previous;
                p.Plotted=true;
                indices.Add(i);
                previous=i;
            }
            return indices.OrderBy(i=>points[i].PlotRow).ToArray();
        }

        // Test the first moment about the pooled centre against a local line
        // of the fitted width. Include counting noise from both side estimates.
        // A single occupied bin contains no width information of its own.
        internal static bool LocalPosition(long[] original,int a,int b,int side,
            double center,double sigma,double net)
        {
            if(!(net>0) || !(sigma>0)) return false;
            double left=0,right=0;
            for(int i=0;i<side;i++)
            {
                left+=original[a+i];
                right+=original[b-1-i];
            }
            left/=side; right/=side;
            double moment=0,variance=net*sigma*sigma,l=0,r=0;
            int occupied=0,only=-1;
            for(int i=a+side;i<b-side;i++)
            {
                double dx=i-center, u=(i-a-0.5*(side-1))/(b-a-side);
                double background=left*(1-u)+right*u;
                if(original[i]>0) { occupied++; only=i; }
                moment+=(original[i]-background)*dx;
                variance+=background*dx*dx;
                l+=dx*(1-u); r+=dx*u;
            }
            if(occupied==1) return Math.Abs(only-center)<=0.5;
            variance+=(l*l*left+r*r*right)/side;
            return occupied>1 && Math.Abs(moment)<=2*Math.Sqrt(variance);
        }

        public static WaterfallDriftPoint[] Read(IWaterfallReader reader, long[] first, long[] last,
            PolynomialEnergyCalibration scale, double energy, CancellationToken token)
        {
            var points = new List<WaterfallDriftPoint>();
            var bins = new int[reader.ChannelCount];
            var axis=scale==null ? null : Enumerable.Range(0,reader.ChannelCount).Select(i=>scale.ChannelToEnergy(i)).ToArray();
            if(first.Length!=last.Length) throw new ArgumentException();
            var prefix=new double[reader.ChannelCount+1];
            var counts=new long[reader.ChannelCount];
            var original=new long[counts.Length];
            var edges=first.Concat(last.Select(i=>i+1)).Distinct().OrderBy(i=>i).ToArray();
            var history=new LinkedList<Tuple<long,AswfSlice>>();
            double retained=0;
            long failedThrough=-1;
            WaterfallDriftPoint previous=null;
            double gain=double.NaN;
            bool competing=false;
            AswfSlice Sum(long begin,long end)
            {
                token.ThrowIfCancellationRequested();
                var part=reader.Sum(begin,end,token);
                if(part.Rows!=end-begin+1 || !(part.Seconds>0) || !Finite(part.Seconds))
                    throw new System.IO.InvalidDataException();
                return part;
            }
            void Retain(long begin,long end,WaterfallDriftPoint point)
            {
                var part=Sum(begin,end);
                if(part.Seconds>3600)
                {
                    if(begin==end)
                    {
                        history.Clear();
                        retained=0;
                        point.BreakBefore=point.RowTooLong=true;
                        return;
                    }
                    long mid=begin+(end-begin)/2;
                    Retain(begin,mid,point);
                    Retain(mid+1,end,point);
                    return;
                }
                // Compact even when the next anchor starts inside a chunk.
                // Split it on demand at the exact requested row below.
                if(history.Count>=256)
                {
                    var pair=history.First;
                    double shortest=double.PositiveInfinity;
                    for(var node=history.First;node.Next!=null;node=node.Next)
                    {
                        double length=node.Value.Item2.Seconds+node.Next.Value.Item2.Seconds;
                        if(length<shortest) { shortest=length; pair=node; }
                    }
                    var x=pair.Value.Item2;
                    var y=pair.Next.Value.Item2;
                    var merged=new AswfSlice { Start=x.Start, End=y.End, Seconds=shortest,
                        Counts=new long[counts.Length], Rows=x.Rows+y.Rows };
                    for(int i=0;i<counts.Length;i++) merged.Counts[i]=checked(x.Counts[i]+y.Counts[i]);
                    pair.Value=Tuple.Create(pair.Value.Item1,merged);
                    history.Remove(pair.Next);
                }
                history.AddLast(Tuple.Create(begin,part));
                retained+=part.Seconds;
                // Keep the chunk straddling the hour boundary for a partial sum.
                while(history.Count>1 && retained-history.First.Value.Item2.Seconds>=3600)
                {
                    retained-=history.First.Value.Item2.Seconds;
                    history.RemoveFirst();
                }
            }
            bool validAxis=axis==null || axis.All(Finite) && axis.Zip(axis.Skip(1),(x,y)=>x<y).All(x=>x);
            int Index(double value)
            {
                if(axis==null) return (int)Math.Max(0,Math.Min(reader.ChannelCount,value));
                int j=Array.BinarySearch(axis,value);
                return j<0 ? ~j : j;
            }
            double At(double x)
            {
                int j=(int)x;
                return axis==null ? x : axis[j]+(x-j)*(axis[j+1]-axis[j]);
            }
            WaterfallSearch.Peak Find(double target,double spread,double predicted,bool tracking=false)
            {
                int lo=Index(target*(1-spread)), hi=Index(target*(1+spread));
                double width=axis==null ? Math.Max(6,0.02*counts.Length) : 0.07*Math.Sqrt(662*target);
                int span=Math.Max(3,Index(target+width/2)-Index(target-width/2));
                var peaks=WaterfallSearch.Locate(counts,prefix,lo,hi,Math.Max(1,span/5),span,4.5,token);
                double Rank(WaterfallSearch.Peak x) => x.Score/(1+Math.Pow((At(x.Center)-predicted)/width,2));
                if(tracking && previous!=null)
                {
                    predicted=At(previous.Channel);
                    if(Finite(previous.Gain) && Finite(gain)) predicted*=gain/previous.Gain;
                }
                var best=peaks.OrderByDescending(Rank).FirstOrDefault();
                if(tracking) competing=best!=null && peaks.Any(x=>x!=best && Rank(x)>=0.5*Rank(best));
                return best;
            }
            double Predicted()
            {
                gain=double.NaN;
                if(axis==null) return energy;
                var gains=new List<double>();
                foreach(double line in new double[]{352,609,1120,1461,1764,2615})
                {
                    if(Math.Abs(energy-line)<0.14*line || line>axis[axis.Length-1]) continue;
                    var peak=Find(line,0.075,line);
                    if(peak!=null && peak.Score>=6) gains.Add(At(peak.Center)/line);
                }
                if(gains.Count==0) return energy;
                gains.Sort();
                double median=(gains[(gains.Count-1)/2]+gains[gains.Count/2])/2;
                if(gains.Count(g=>Math.Abs(g-median)<=0.0065)>=2) gain=median;
                return energy*median;
            }
            for(int k=0;k<first.Length;k++)
            {
                token.ThrowIfCancellationRequested();
                var p=new WaterfallDriftPoint { First=first[k], Last=last[k], Energy=energy, Calibrated=scale!=null };
                points.Add(p);
                try
                {
                    if(!validAxis || energy<=0 || !Finite(energy)) { p.Rejected=true; continue; }
                    bool reset=NewPart(first,last,k);
                    if(reset) { history.Clear(); retained=0; previous=null; failedThrough=-1; }
                    // Never bridge a failed read. Only the suffix after the
                    // failed window is available until the anchors move past it.
                    p.AfterReadFailure=first[k]<=failedThrough;
                    long next=reset ? first[k] : last[k-1]+1;
                    for(int j=Array.BinarySearch(edges,next); next<=last[k]; j++)
                    {
                        Retain(next,edges[j+1]-1,p);
                        next=edges[j+1];
                    }
                    if(p.BreakBefore) previous=null;
                    // An overlapping anchor can have no new rows after a failed
                    // read. Only Retain can establish that a row exceeds 3600 s.
                    if(history.Count==0) { p.Rejected=true; continue; }
                    Array.Clear(counts,0,counts.Length);
                    var cursor=history.Last;
                    var slice=new AswfSlice { Counts=counts,End=cursor.Value.Item2.End };
                    void Include(long begin,AswfSlice chunk)
                    {
                        p.First=begin;
                        p.Temperature=double.NaN;
                        slice.Start=chunk.Start;
                        slice.Seconds+=chunk.Seconds;
                        for(int i=0;i<counts.Length;i++) counts[i]=checked(counts[i]+chunk.Counts[i]);
                    }
                    void Extend()
                    {
                        Include(cursor.Value.Item1,cursor.Value.Item2);
                        cursor=cursor.Previous;
                    }
                    void IncludeHourTail()
                    {
                        // Add only whole rows. Probe disjoint accepted subranges
                        // without modifying any of the cached spectra.
                        long lo=cursor.Value.Item1;
                        while(lo+1<p.First && slice.Seconds<3600)
                        {
                            long mid=lo+(p.First-lo)/2;
                            var tail=Sum(mid,p.First-1);
                            if(slice.Seconds+tail.Seconds<=3600) Include(mid,tail);
                            else lo=mid;
                        }
                        cursor=null;
                    }
                    while(cursor!=null && (slice.Seconds==0 || p.First>first[k]))
                    {
                        if(cursor.Value.Item1<first[k])
                        {
                            long begin=cursor.Value.Item1;
                            var tail=Sum(first[k],begin+cursor.Value.Item2.Rows-1);
                            // The current anchor starts inside a compacted chunk.
                            // Keep a local prefix for optional backward extension.
                            var head=Sum(begin,first[k]-1);
                            var local=new LinkedList<Tuple<long,AswfSlice>>();
                            for(var node=cursor.Previous;node!=null;node=node.Previous) local.AddFirst(node.Value);
                            local.AddLast(Tuple.Create(begin,head));
                            local.AddLast(Tuple.Create(first[k],tail));
                            cursor=local.Last;
                        }
                        if(slice.Seconds+cursor.Value.Item2.Seconds<=3600) Extend();
                        else IncludeHourTail();
                    }
                    if(!(slice.Seconds>0)) { p.Rejected=true; continue; }
                    long originalFirst=p.First;
                    bool Measure()
                    {
                        p.Extended=p.First<originalFirst;
                        p.OriginalNet=p.OriginalSignificance=double.NaN;
                        p.Start=slice.Start; p.End=slice.End; p.Seconds=slice.Seconds;
                        if(slice.Seconds>3600) return false;
                        double predicted=Predicted();
                        var seed=Find(energy,0.08,predicted,true);
                        if(seed==null) return false;
                        double target=At(seed.Center);
                        if(Math.Abs(target-energy)>0.08*energy) return false;
                        AswfRow row;
                        p.Temperature=reader.ReadRow(p.First,bins,out row) ? row.Temperature : double.NaN;
                        int n=slice.Counts.Length, a=0, b=n;
                        double f=scale==null ? Math.Max(6,0.02*n) : 0.07*Math.Sqrt(662*energy);
                        double Axis(int i)=>scale==null ? i : scale.ChannelToEnergy(i);
                        double width=Axis((int)seed.Center+seed.Radius)-Axis((int)seed.Center-seed.Radius);
                        f=Math.Max(4*(Axis((int)seed.Center+1)-Axis((int)seed.Center)),Math.Min(f*1.3,width*0.85));
                        a=Index(target-1.5*f);
                        b=Index(target+1.5*f);
                        if(b-a<12 || a==0 || b==n) return false;
                        int side=Math.Max(2,(b-a)/5);
                        double left=0,right=0,sum=0,m=0;
                        for(int i=0;i<side;i++) { left+=slice.Counts[a+i]; right+=slice.Counts[b-1-i]; }
                        left/=side; right/=side;
                        double FractionAt(int i)=>(i-a-0.5*(side-1))/(b-a-side);
                        double Baseline(int i)=>left+(right-left)*FractionAt(i);
                        for(int i=a+side;i<b-side;i++)
                        {
                            double net=slice.Counts[i]-Baseline(i);
                            sum+=net; m+=i*net;
                        }
                        if(sum<=0) return false;
                        double center=m/sum, variance=0, noise=0, totalNoise=0, skew=0;
                        double l=0,r=0,lc=0,rc=0;
                        if(!Finite(center) || center<a+side || center>=b-side) return false;
                        for(int i=a+side;i<b-side;i++)
                        {
                            double dx=i-center, u=FractionAt(i), net=slice.Counts[i]-Baseline(i);
                            variance+=net*dx*dx;
                            skew+=net*dx*dx*dx;
                            noise+=slice.Counts[i]*dx*dx;
                            totalNoise+=slice.Counts[i];
                            l+=1-u; r+=u; lc+=dx*(1-u); rc+=dx*u;
                        }
                        // Each side estimate is shared by all central bins.
                        noise+=(lc*lc*left+rc*rc*right)/side;
                        totalNoise+=(l*l*left+r*r*right)/side;
                        if(sum<5*Math.Sqrt(totalNoise) || variance<=0) return false;
                        double sigma=Math.Sqrt(variance/sum);
                        if(sigma<0.5 || 2.35482*sigma>0.6*(b-a)) return false;
                        double residual=0;
                        for(int i=a+side;i<b-side;i++)
                        {
                            double expected=Baseline(i)+sum*Math.Exp(-0.5*Math.Pow((i-center)/sigma,2))/(sigma*Math.Sqrt(2*Math.PI));
                            residual+=Math.Pow(slice.Counts[i]-expected,2)/Math.Max(1,expected);
                        }
                        if(Math.Abs(At(center)-target)>0.4*f || Math.Abs(At(center)-energy)>0.08*energy ||
                            Math.Abs(skew/(sum*sigma*sigma*sigma))>1.5 || Math.Sqrt(noise)/sum>0.4*sigma) return false;
                        // Require continuity within a measured line width. A larger
                        // jump needs independent lines predicting the new centre.
                        double tolerance=previous==null ? 0 : Math.Max(1,2.35482*Math.Min(previous.Sigma,sigma));
                        bool jump=previous!=null && Math.Abs(previous.Channel-center)>tolerance;
                        bool supported=jump && Finite(gain) && Finite(previous.Gain) &&
                            Math.Abs(At(center)-At(previous.Channel)*gain/previous.Gain)<=
                                tolerance*(Axis((int)center+1)-Axis((int)center));
                        if(competing || jump && !supported)
                        {
                            p.IdentityUncertain=true;
                            return false;
                        }
                        if(p.Extended)
                        {
                            // The linear baseline integrates to the mean of the two
                            // sidebands times the width of the symmetric central band.
                            decimal sides=0, middle=0;
                            for(int i=0;i<side;i++) sides+=(decimal)original[a+i]+original[b-1-i];
                            for(int i=a+side;i<b-side;i++) middle+=original[i];
                            p.OriginalNet=(double)(middle-sides*(b-a-2*side)/(2*side));
                            double weight=(b-a-2*side)/(2.0*side);
                            double originalNoise=(double)middle+weight*weight*(double)sides;
                            p.OriginalPositionSupported=LocalPosition(original,a,b,side,center,sigma,p.OriginalNet);
                            if(originalNoise>0) p.OriginalSignificance=p.OriginalNet/Math.Sqrt(originalNoise);
                        }
                        p.Sigma=sigma; p.Gain=gain;
                        p.Significance=sum/Math.Sqrt(totalNoise);
                        p.Channel=center;
                        if(scale!=null) p.EnergyCenter=scale.ChannelToEnergy(center);
                        p.Percent=100*((scale==null ? center : p.EnergyCenter)-energy)/energy;
                        p.Error=Math.Sqrt(noise)/sum;
                        double half=axis==null ? double.NaN : WaterfallCalibrationStudy.HalfHeight(slice.Counts,axis,center,p.EnergyCenter);
                        p.Fwhm=Finite(half) && half>=2 ? half : double.NaN;
                        p.AreaRate=sum/slice.Seconds;
                        p.AreaError=Math.Sqrt(totalNoise)/slice.Seconds;
                        p.Skew=skew/(sum*sigma*sigma*sigma);
                        p.Residual=Math.Sqrt(residual/(b-a-2*side));
                        return true;
                    }
                    p.Rejected=!Measure();
                    if(p.Rejected && !p.IdentityUncertain && cursor!=null)
                        Array.Copy(counts,original,counts.Length);
                    // Increase exposure only into contiguous earlier windows. A gap
                    // or incompatible part is represented by a break in the arrays.
                    foreach(double duration in new double[]{600,1800,3600})
                    {
                        if(!p.Rejected || p.IdentityUncertain || cursor==null) break;
                        double before=slice.Seconds;
                        while(cursor!=null && slice.Seconds+cursor.Value.Item2.Seconds<=duration) Extend();
                        if(duration==3600 && cursor!=null && slice.Seconds<3600) IncludeHourTail();
                        if(slice.Seconds>before) p.Rejected=!Measure();
                    }
                    if(!p.Rejected && p.Supported) previous=p;
                }
                catch(OperationCanceledException) { throw; }
                catch(System.IO.InvalidDataException)
                {
                    history.Clear(); retained=0; previous=null;
                    failedThrough=last[k];
                    p.ReadFailed=p.Rejected=p.BreakBefore=true;
                    p.Seconds=0;
                    p.First=first[k];
                    p.Temperature=double.NaN;
                    p.Start=p.End=default(DateTime);
                }
            }
            var data=points.ToArray();
            var references=BuildShifts(data,first,last,out var delta,out var shifts);
            BuildPlotIndices(data,references,shifts);
            return data;
        }
    }

    internal sealed partial class DocWaterfall
    {
        static string DriftState(WaterfallDriftPoint p)
        {
            if(p.ReadFailed) return Get("DriftReadFailed");
            string state=p.IdentityUncertain ? Get("DriftIdentity") : p.Rejected ? Get("DriftRejected") : "";
            if(p.RowTooLong) state=Get("DriftLongRow")+(state.Length==0 ? "" : " · "+state);
            if(p.Extended)
            {
                string detail=Format("DriftExtended",RowSpan(p.OriginalFirst,p.OriginalLast),N(p.OriginalNet),N(p.OriginalSignificance));
                if(!p.Rejected && !p.Supported) detail+=" · "+Get(p.OriginalSignificance>=2 ? "DriftPositionMismatch" : "DriftNoContribution");
                state=detail+(state.Length==0 ? "" : " · "+state);
            }
            return p.AfterReadFailure ? Get("DriftPartial")+(state.Length==0 ? "" : " · "+state) : state;
        }

        static string DriftSaved(WaterfallDriftPoint p) => Format("DriftSaved",
            Get(p.Calibrated ? "DriftNominalEnergy" : "DriftNominalChannel"),p.Energy.ToString("R",Inv));

        string DriftReportScope(WaterfallDriftPoint[] data, bool hasReference)
        {
            int failed=data.Count(p=>p.ReadFailed);
            if(hasReference && (failed==0 || driftResult==null))
                driftResult=data;
            string current=Format("DriftReadCount",failed);
            if(driftResult==data)
                return failed==0 ? "" : current+" · "+Get("DriftExportCurrent");
            if(driftResult==null) return current+" · "+Get("DriftExportNone");
            return current+Environment.NewLine+Get("DriftExportPrevious")+" · "+
                DriftSaved(driftResult[0])+" · "+Format("DriftReadCount",driftResult.Count(p=>p.ReadFailed));
        }

        void ShowDriftDialog()
        {
            if(stamp==null || found==null || found.Anchors.Count==0)
            { MessageBox.Show(this,Get("AnalysisNoAnchor"),Get("AnalysisStability")); return; }
            var search=found;
            var version=stamp;
            var windows=found.Anchors.ToArray();
            var first=windows.Select(x=>x.First).ToArray();
            var last=windows.Select(x=>x.Last).ToArray();
            var scale=calibration;
            object writer=WaterfallRecording.WriterSession(version.Source);
            using(var dialog=new WaterfallAnalysisForm { Name="DriftPlotDialog", Text=Get("AnalysisStability"), ClientSize=new Size(990,650), MinimumSize=new Size(700,520), StartPosition=FormStartPosition.CenterParent })
            using(var cancel=new CancellationTokenSource())
            {
                var bar=new FlowLayoutPanel { Dock=DockStyle.Top, AutoSize=true, AutoSizeMode=AutoSizeMode.GrowAndShrink };
                var energy=new ComboBox { Name="DriftEnergyInput", Width=110, DropDownStyle=ComboBoxStyle.DropDown };
                energy.Items.AddRange(new object[]{352,609,662,1120,1461,1764,2204,2615});
                energy.Text=scale==null ? ((bandLow+bandHigh)/2).ToString(Inv) : "1461";
                if(scale==null) { energy.Items.Clear(); energy.Text=((bandLow+bandHigh)/2).ToString(Inv); }
                if(driftResult?.Length>0) energy.Text=driftResult[0].Energy.ToString("R",Inv);
                var run=new Button { Name="DriftCalculate", Text=Get("DriftCalculate"), AutoSize=true };
                var table=new Button { Name="DriftTableButton", Text=Get("DriftTable"), AutoSize=true };
                var quick=new Button { Name="DriftQuick", Text=Get("DriftQuick"), AutoSize=true };
                var navigator=new DriftNavigator(first.Min()+1.0,last.Max()+1.0);
                var grid=new DataGridView { RowTemplate=new AnalysisRow(), Dock=DockStyle.Fill, ReadOnly=true, AllowUserToAddRows=false,
                    VirtualMode=true, AllowUserToDeleteRows=false,
                    SelectionMode=DataGridViewSelectionMode.FullRowSelect, AutoSizeColumnsMode=DataGridViewAutoSizeColumnsMode.DisplayedCells };
                grid.Name="DriftGrid";
                grid.Visible=false;
                grid.MultiSelect=false;
                foreach(string key in new[]{"DriftRows","DriftTime","DriftChannel","DriftDeltaChannel","DriftRelativePercent","DriftReferenceRows","DriftEnergy","DriftPercent","DriftError","DriftFwhm","DriftArea","DriftTemperature","DriftStatus","DriftAreaError","DriftSkew","DriftResidual","StudyExposure","ShiftSignal"})
                    grid.Columns.Add(AnalysisColumn(key,Get(key)));
                var status=new Label { Name="DriftStatus", Text=Get(scale==null ? "DriftRawHint":"StudyDriftHint"), Dock=DockStyle.Bottom, AutoSize=true, Padding=new Padding(5) };
                bar.Controls.Add(new Label { Text=Get(scale==null ? "DriftChannel" : "AnalysisKeV"),AutoSize=true });
                string hint=status.Text;
                bar.Controls.Add(energy); bar.Controls.Add(run); bar.Controls.Add(quick); bar.Controls.Add(table);
                var scope = LabelFor("FlowDriftInfo");
                scope.Name="DriftReference";
                scope.Dock = DockStyle.Top;
                dialog.ClientSizeChanged+=(s,e)=>scope.MaximumSize=status.MaximumSize=new Size(dialog.ClientSize.Width,0);
                scope.MaximumSize=status.MaximumSize=new Size(dialog.ClientSize.Width,0);
                dialog.Controls.Add(navigator); dialog.Controls.Add(grid); dialog.Controls.Add(status); dialog.Controls.Add(scope); dialog.Controls.Add(bar);
                WaterfallDriftPoint[] points=null;
                grid.CellValueNeeded+=(s,e)=>
                {
                    if(points==null || e.RowIndex<0 || e.RowIndex>=points.Length) return;
                    var p=points[e.RowIndex];
                    switch(e.ColumnIndex)
                    {
                        case 0: e.Value=DriftRange(p); break;
                        case 1: e.Value=p.HasTime ? p.End.ToString("dd.MM HH:mm:ss",Inv) : "—"; break;
                        case 2: e.Value=NumberText(p.Channel); break;
                        case 3: e.Value=NumberText(p.DeltaChannel); break;
                        case 4: e.Value=NumberText(p.RelativePercent); break;
                        case 5: e.Value=p.ReferenceIndex<0 ? "—" : DriftRange(points[p.ReferenceIndex]); break;
                        case 6: e.Value=NumberText(p.EnergyCenter); break;
                        case 7: e.Value=NumberText(p.Percent); break;
                        case 8: e.Value=NumberText(p.Error); break;
                        case 9: e.Value=NumberText(p.Fwhm); break;
                        case 10: e.Value=NumberText(p.AreaRate); break;
                        case 11: e.Value=NumberText(p.Temperature); break;
                        case 12: e.Value=DriftState(p); break;
                        case 13: e.Value=N(p.AreaError); break;
                        case 14: e.Value=N(p.Skew); break;
                        case 15: e.Value=N(p.Residual); break;
                        case 16: e.Value=N(p.Seconds); break;
                        case 17: e.Value=N(p.Significance); break;
                    }
                };
                void ResetResults()
                {
                    points=null;
                    navigator.SetPoints(null);
                    grid.RowCount=0;
                    scope.Text=driftResult?.Length>0 ? DriftSaved(driftResult[0]) : Get("FlowDriftInfo");
                    status.Text=hint;
                }
                void Display(WaterfallDriftPoint[] data)
                {
                    navigator.SetPoints(data);
                    int initial=-1, count=0;
                    bool comparable=false;
                    foreach(int i in navigator.Indices)
                        if(data[i].ReferenceIndex==i) { if(initial<0) initial=i; count++; }
                        else comparable=true;
                    scope.Text=initial<0 ? Get("DriftNoReference") : Format("DriftReference",PlotReference(data[initial]),count);
                    if(!comparable) status.Text=Get("DriftTooFew");
                    points=data;
                    grid.RowCount=data.Length;
                    if(grid.Visible) SelectTableRow();
                    string report=DriftReportScope(data,initial>=0);
                    if(report.Length>0) scope.Text+=Environment.NewLine+report;
                }
                if(driftResult?.Length>0) Display(driftResult);
                energy.TextChanged+=(s,e)=>ResetResults();
                void SelectTableRow()
                {
                    int index=navigator.SelectedIndex;
                    if(index>=0 && index<grid.RowCount)
                    {
                        grid.CurrentCell=grid.Rows[index].Cells[0];
                        grid.Rows[index].Selected=true;
                    }
                    // Keep the keyboard cursor, but only a selected row represents a point.
                    else grid.ClearSelection();
                }
                grid.CellMouseDown+=(s,e)=>
                {
                    if(e.Button==MouseButtons.Left && e.RowIndex>=0 && grid.CurrentRow?.Index==e.RowIndex)
                        grid.CurrentRow.Selected=true;
                };
                grid.KeyDown+=(s,e)=>
                {
                    if(e.KeyCode!=Keys.Space || grid.CurrentRow==null) return;
                    grid.CurrentRow.Selected=true;
                    e.SuppressKeyPress=true;
                };
                table.Click+=(s,e)=>
                {
                    bool showTable=navigator.Visible;
                    navigator.Visible=!showTable;
                    grid.Visible=showTable;
                    table.Text=Get(showTable ? "DriftPlotButton" : "DriftTable");
                    if(showTable) { grid.Focus(); SelectTableRow(); }
                    else
                    {
                        if(grid.CurrentRow?.Selected==true) navigator.SelectRow(grid.CurrentRow.Index);
                        navigator.FocusPlot();
                    }
                };
                quick.Enabled=scale!=null;
                quick.Click+=(s,e)=>ShowQuickStability();
                run.Click+=async (s,e)=>
                {
                    ResetResults();
                    string input=energy.Text;
                    double en;
                    if(!double.TryParse(input,System.Globalization.NumberStyles.Float,Inv,out en) || !(en>0) || double.IsInfinity(en))
                    { status.Text=Get("DriftInvalidInput"); return; }
                    energy.Enabled=run.Enabled=false;
                    status.Text=Get("DriftCalculating");
                    try
                    {
                        var token=cancel.Token;
                        var data=await Task.Run(()=>
                        {
                            using(var file=version.OpenForExport(token))
                            {
                                var result=WaterfallDriftHistory.Read(file,first,last,scale,en,token);
                                ValidateSource(version,writer);
                                return result;
                            }
                        },token);
                        if(token.IsCancellationRequested || dialog.IsDisposed || closed || found!=search || input!=energy.Text) return;
                        status.Text=hint;
                        Display(data);
                    }
                    catch(Exception ex) { if(!cancel.IsCancellationRequested && !dialog.IsDisposed) { ResetResults(); status.Text=ex.Message; } }
                    finally { if(!dialog.IsDisposed) energy.Enabled=run.Enabled=true; }
                };
                grid.CellDoubleClick+=(s,e)=>
                {
                    if(points==null || e.RowIndex<0 || e.RowIndex>=points.Length) return;
                    dialog.Tag=points[e.RowIndex]; dialog.Close();
                };
                dialog.FormClosing+=(s,e)=>cancel.Cancel();
                dialog.Shown+=(s,e)=>
                {
                    navigator.FocusPlot();
                    if(points==null) run.PerformClick();
                };
                dialog.ShowDialog(this);
                if(!closed && found==search && dialog.Tag is WaterfallDriftPoint selected)
                {
                    if(savedReview!=null) ReturnToSelection();
                    SelectRows(selected.First,selected.Last); FitRows();
                }
            }
        }
        static string DriftRange(WaterfallDriftPoint p) => (p.First+1)+"–"+(p.Last+1);

        static string PlotReference(WaterfallDriftPoint p) =>
            p.Calibrated && !double.IsNaN(p.EnergyCenter) && !double.IsInfinity(p.EnergyCenter)
                ? Format("DriftMeasured",DriftRange(p),p.EnergyCenter.ToString("0.###",Inv),p.Energy.ToString("0.###",Inv))
                : DriftRange(p);

        sealed class DriftNavigator : Panel
        {
            readonly Canvas plot=new Canvas { Name="DriftPlot", Dock=DockStyle.Fill, BackColor=Color.White };
            readonly Canvas overview=new Canvas { Name="DriftOverview", Dock=DockStyle.Bottom, BackColor=Color.White };
            readonly CheckBox regular=new CheckBox { Name="DriftRegular", Checked=true, AutoSize=true, ForeColor=Color.Teal, Text="●  "+Get("DriftRegular") };
            readonly CheckBox extended=new CheckBox { Name="DriftExtendedCheck", Checked=true, AutoSize=true, ForeColor=Color.FromArgb(104,66,183), Text="■  "+Get("DriftExtendedCheck") };
            readonly CheckBox autoY=new CheckBox { Name="DriftAutoY", Checked=true, AutoSize=true, Text=Get("DriftAutoY"), Margin=new Padding(8,6,4,0) };
            readonly Label info=new Label { Name="DriftPlotInfo", Dock=DockStyle.Bottom, TextAlign=ContentAlignment.MiddleLeft, Padding=new Padding(8,0,8,0), BackColor=Color.FromArgb(242,246,251) };
            readonly Label range=new Label { Name="DriftRangeInfo", AutoSize=true, Margin=new Padding(8,8,3,3) };
            readonly double left, total;
            double begin, span, low, high, globalLow, globalHigh, anchor;
            bool[] connected, dashed;
            WaterfallDriftPoint[] data;
            public int[] Indices { get; private set; }
            // Positions in this filtered, sorted array are distinct from source grid rows.
            int[] visible;
            int selected=-1;
            public int SelectedIndex => selected<0 ? -1 : visible[selected];
            double Row(int k) => data[visible[k]].PlotRow;
            readonly ToolTip hover=new ToolTip { ShowAlways=true, InitialDelay=250 };
            int hovered=-1;
            Bitmap preview;
            enum Drag { None, Plot, Move, Left, Right }
            Drag drag;
            Point origin;
            bool moved;
            double start, width;

            public DriftNavigator(double first,double last)
            {
                Name="DriftNavigator";
                Dock=DockStyle.Fill;
                BackColor=Color.White;
                ForeColor=Color.FromArgb(25,46,68);
                left=first;
                total=Math.Max(1,last-first);
                overview.Height=7*Font.Height;
                info.Height=4*Font.Height;
                var top=new FlowLayoutPanel { Dock=DockStyle.Top, AutoSize=true, Padding=new Padding(6,2,6,2) };
                var bottom=new FlowLayoutPanel { Dock=DockStyle.Bottom, AutoSize=true, Padding=new Padding(5,0,5,0) };
                top.Controls.Add(new Label { AutoSize=true, Text=Get("DriftNavigator"), Margin=new Padding(4,7,24,0) });
                regular.Margin=extended.Margin=new Padding(6,6,8,0);
                top.Controls.Add(regular);
                top.Controls.Add(extended);
                top.Controls.Add(new Label { AutoSize=true, Text="◆  "+Get("DriftAnchor"), ForeColor=Color.FromArgb(171,90,0), Margin=new Padding(8,7,18,0) });
                void AddButton(FlowLayoutPanel bar,string key,string symbol,Action action)
                {
                    var button=new Button { Name=key, AccessibleName=Get(key), Text=symbol ?? Get(key),
                        AutoSize=symbol==null, Width=34, Height=2*Font.Height, UseVisualStyleBackColor=true };
                    button.Click+=(s,e)=> { action(); FocusPlot(); };
                    bar.Controls.Add(button);
                }
                AddButton(top,"DriftFullRange",null,ResetView);
                AddButton(bottom,"DriftZoomOut","−",()=>Zoom(2));
                AddButton(bottom,"DriftZoomIn","+",()=>Zoom(0.5));
                AddButton(bottom,"DriftPrev","‹",()=>Step(-1));
                AddButton(bottom,"DriftNext","›",()=>Step(1));
                bottom.Controls.Add(autoY);
                bottom.Controls.Add(range);
                Controls.Add(plot);
                Controls.Add(overview);
                Controls.Add(info);
                Controls.Add(bottom);
                Controls.Add(top);
                regular.CheckedChanged+=Filter;
                extended.CheckedChanged+=Filter;
                autoY.CheckedChanged+=(s,e)=>Place(begin,span);
                overview.FontChanged+=(s,e)=>ClearPreview();
                overview.DpiChangedAfterParent+=(s,e)=>ClearPreview();
                plot.Paint+=(s,e)=>Draw(e.Graphics);
                overview.Paint+=DrawOverview;
                overview.SizeChanged+=(s,e)=>ClearPreview();
                foreach(var canvas in new[]{plot,overview})
                {
                    canvas.MouseDown+=StartDrag;
                    canvas.MouseMove+=MoveDrag;
                    canvas.MouseUp+=EndDrag;
                    canvas.MouseCaptureChanged+=(s,e)=> { if(!canvas.Capture) drag=Drag.None; };
                    canvas.PreviewKeyDown+=(s,e)=> { if(e.KeyCode==Keys.Left || e.KeyCode==Keys.Right) e.IsInputKey=true; };
                    canvas.KeyDown+=Navigate;
                }
                plot.MouseLeave+=(s,e)=>Hover(-1);
                plot.MouseWheel+=(s,e)=>
                {
                    var box=Area(false);
                    if(drag==Drag.None && box.Width>0 && box.Contains(e.Location))
                        Zoom(e.Delta>0 ? 0.5 : 2,(double)(e.X-box.Left)/box.Width);
                };
                SetPoints(null);
            }

            public void FocusPlot() => plot.Focus();

            public void SetPoints(WaterfallDriftPoint[] points)
            {
                data=points ?? Array.Empty<WaterfallDriftPoint>();
                Indices=Enumerable.Range(0,data.Length).Where(i=>data[i].Plotted).OrderBy(i=>data[i].PlotRow).ToArray();
                ScaleY(Indices,0,Indices.Length,out globalLow,out globalHigh);
                begin=anchor=left;
                span=total;
                Filter(null,EventArgs.Empty);
            }

            void ScaleY(int[] indices,int first,int end,out double min,out double max)
            {
                min=max=first<end ? data[indices[first]].RelativePercent : 0;
                for(int k=first+1;k<end;k++)
                {
                    double value=data[indices[k]].RelativePercent;
                    min=Math.Min(min,value);
                    max=Math.Max(max,value);
                }
                double pad=min==max ? 0.01 : (max-min)*0.08;
                min-=pad;
                max+=pad;
            }

            bool Shown(int i) => data[i].ReferenceIndex==i || (data[i].Extended ? extended.Checked : regular.Checked);

            // Follow source links, never infer continuity from the sorted display order.
            bool CanJoin(int a,int b)
            {
                while(b>a)
                {
                    var point=data[b];
                    int prev=point.PlotPrevious;
                    if(prev<a || prev>=b || !data[prev].Plotted || point.BreakBefore ||
                        point.ReferenceIndex!=data[prev].ReferenceIndex || point.PlotRow<=data[prev].PlotRow)
                        return false;
                    if(prev==a) return true;
                    if(Shown(prev)) return false;
                    b=prev;
                }
                return false;
            }

            void Filter(object sender,EventArgs e)
            {
                visible=Indices.Where(Shown).ToArray();
                connected=new bool[visible.Length];
                dashed=new bool[visible.Length];
                if(regular.Checked || extended.Checked)
                {
                    // Neighbours in the filtered plot can share a reference without a continuous measurement.
                    for(int k=1;k<visible.Length;k++)
                    {
                        int a=visible[k-1], b=visible[k];
                        connected[k]=data[a].ReferenceIndex==data[b].ReferenceIndex && data[a].Segment==data[b].Segment;
                        dashed[k]=connected[k] && !CanJoin(a,b);
                    }
                }
                selected=-1;
                ClearPreview();
                Place(begin,span);
            }

            int Bound(double row,bool after=false)
            {
                int a=0,b=visible.Length;
                while(a<b)
                {
                    int m=a+(b-a)/2;
                    if(Row(m)<row || after && Row(m)==row) a=m+1;
                    else b=m;
                }
                return a;
            }

            void Place(double from,double length)
            {
                span=Math.Max(1,Math.Min(total,length));
                begin=Math.Max(left,Math.Min(left+total-span,from));
                int a=Bound(begin), b=Bound(begin+span,true);
                if(autoY.Checked && a<b) ScaleY(visible,a,b,out low,out high);
                else { low=globalLow; high=globalHigh; }
                if(selected<a || selected>=b)
                {
                    selected=-1;
                    if(a<b)
                    {
                        selected=Math.Max(a,Math.Min(b-1,Bound(anchor)));
                        if(selected>a && Math.Abs(Row(selected-1)-anchor)<Math.Abs(Row(selected)-anchor)) selected--;
                    }
                }
                Hover(-1);
                ReportSelection();
                plot.Invalidate();
                overview.Invalidate();
            }

            void ResetView() => Place(left,total);

            void Zoom(double factor,double? fraction=null)
            {
                double next=Math.Max(1,Math.Min(total,span*factor));
                double at=fraction ?? (selected<0 ? 0.5 : (Row(selected)-begin)/span);
                Place(begin+(span-next)*at,next);
            }

            void Choose(int k)
            {
                if(k<0 || k>=visible.Length) return;
                selected=k;
                anchor=Row(k);
                Place(anchor<begin || anchor>begin+span ? anchor-span/2 : begin,span);
            }

            public void SelectRow(int index)
            {
                if(index<0 || index>=data.Length || index==SelectedIndex) return;
                var p=data[index];
                if(!p.Plotted)
                {
                    selected=-1;
                    ReportSelection();
                    info.Text=Format("DriftNotPlotted",DriftRange(p));
                    plot.Invalidate();
                    return;
                }
                // Only an explicit choice of a plotted row may enable a hidden series.
                if(p.ReferenceIndex!=index) (p.Extended ? extended : regular).Checked=true;
                int k=Bound(p.PlotRow);
                while(k<visible.Length && Row(k)==data[index].PlotRow)
                {
                    if(visible[k]==index) { Choose(k); return; }
                    k++;
                }
            }

            void Step(int delta) => Choose(selected>=0 ? selected+delta : delta>0 ? Bound(begin+span,true) : Bound(begin)-1);

            void Navigate(object sender,KeyEventArgs e)
            {
                if(e.Control || e.Alt) return;
                switch(e.KeyCode)
                {
                    case Keys.Left: Step(-1); break;
                    case Keys.Right: Step(1); break;
                    case Keys.Home: ResetView(); break;
                    case Keys.Add: case Keys.Oemplus: Zoom(0.5); break;
                    case Keys.Subtract: case Keys.OemMinus: Zoom(2); break;
                    default: return;
                }
                e.SuppressKeyPress=true;
            }

            string PointText(int k,bool showHint)
            {
                var p=data[visible[k]];
                string text=Format("DriftPlotValue",DriftRange(p),NumberText(p.RelativePercent),PlotReference(data[p.ReferenceIndex]));
                string detail=DriftState(p);
                if(detail.Length==0 && showHint) detail=Get("DriftPlotHint");
                return detail.Length>0 ? text+Environment.NewLine+detail : text;
            }

            void Hover(int k)
            {
                if(k==hovered) return;
                hovered=k;
                hover.SetToolTip(plot,k<0 ? null : PointText(k,false));
            }

            void ReportSelection()
            {
                int k=selected;
                string type=Get("DriftEmpty");
                string text=Get("DriftPlotHint");
                if(k>=0)
                {
                    var p=data[visible[k]];
                    type=Get(p.ReferenceIndex==visible[k] ? "DriftAnchor" : p.Extended ? "DriftExtendedCheck" : "DriftRegular");
                    text=PointText(k,true);
                }
                info.Text=text;
                range.Text=Format("DriftWindow",begin.ToString("0.#",Inv),(begin+span).ToString("0.#",Inv),type,(total/span).ToString("0.#",Inv));
            }

            Rectangle Area(bool mini)
            {
                int h=Font.Height;
                var canvas=mini ? overview : plot;
                if(mini) return new Rectangle(6*h,h,canvas.Width-10*h,canvas.Height-3*h);
                return new Rectangle(6*h,2*h,canvas.Width-10*h,canvas.Height-6*h);
            }

            float Y(Rectangle box,double value) => ProjectY(box,value,low,high);
            static float ProjectY(Rectangle box,double value,double min,double max) =>
                box.Top+(float)((max-value)/(max-min)*box.Height);
            float X(Rectangle box,double row,bool mini) => box.Left+(float)((row-(mini ? left : begin))/(mini ? total : span)*box.Width);

            int Hit(Point mouse)
            {
                var box=Area(false);
                if(box.Width<1 || box.Height<1) return -1;
                int radius=Font.Height;
                double row=begin+span*(mouse.X-box.Left)/box.Width, margin=span*radius/box.Width;
                int best=-1, end=Bound(Math.Min(begin+span,row+margin),true);
                double distance=radius*radius;
                for(int k=Bound(Math.Max(begin,row-margin));k<end;k++)
                {
                    double dx=X(box,Row(k),false)-mouse.X,dy=Y(box,data[visible[k]].RelativePercent)-mouse.Y;
                    double d=dx*dx+dy*dy;
                    if(d<distance) { distance=d; best=k; }
                }
                return best;
            }

            // Keep space to pan even if the exact span is narrower than a pixel.
            static float HandleOffset(float width) => width<28 ? 10 : 0;

            void StartDrag(object sender,MouseEventArgs e)
            {
                var canvas=(Canvas)sender;
                canvas.Focus();
                Hover(-1);
                if(e.Button==MouseButtons.Right) { drag=Drag.None; ResetView(); return; }
                if(e.Button!=MouseButtons.Left || drag!=Drag.None) return;
                bool mini=canvas==overview;
                var box=Area(mini);
                if(box.Width<1 || box.Height<1) return;
                origin=e.Location;
                moved=false;
                start=begin;
                width=span;
                drag=Drag.Plot;
                if(mini)
                {
                    float l=X(box,begin,true), r=X(box,begin+span,true);
                    float offset=HandleOffset(r-l);
                    float dl=Math.Abs(e.X-(l-offset)), dr=Math.Abs(e.X-(r+offset));
                    if(Math.Min(dl,dr)<=6)
                        drag=dl<dr ? Drag.Left : Drag.Right;
                    else
                    {
                        drag=Drag.Move;
                        if(e.X<l-offset || e.X>r+offset)
                        {
                            Place(left+total*(e.X-box.Left)/box.Width-width/2,width);
                            start=begin;
                        }
                    }
                }
                canvas.Capture=true;
            }

            void MoveDrag(object sender,MouseEventArgs e)
            {
                bool mini=sender==overview;
                if(drag==Drag.None)
                {
                    if(mini) { overview.Cursor=Cursors.SizeWE; return; }
                    int k=Hit(e.Location);
                    plot.Cursor=k>=0 ? Cursors.Hand : span<total ? Cursors.SizeWE : Cursors.Default;
                    Hover(k);
                    return;
                }
                if((drag==Drag.Plot && mini) || (drag!=Drag.Plot && !mini)) return;
                int pixels=Area(mini).Width;
                if(pixels<1) return;
                int dx=e.X-origin.X;
                if(drag==Drag.Plot && !moved && Math.Abs(dx)<4 && Math.Abs(e.Y-origin.Y)<4) return;
                moved=true;
                double delta=total*dx/pixels;
                switch(drag)
                {
                    case Drag.Plot: Place(start-width*dx/pixels,width); break;
                    case Drag.Move: Place(start+delta,width); break;
                    case Drag.Left:
                        double l=Math.Max(left,Math.Min(start+width-1,start+delta));
                        Place(l,start+width-l);
                        break;
                    case Drag.Right: Place(start,Math.Min(left+total-start,width+delta)); break;
                }
            }

            void EndDrag(object sender,MouseEventArgs e)
            {
                if(e.Button!=MouseButtons.Left || drag==Drag.None) return;
                MoveDrag(sender,e);
                bool click=drag==Drag.Plot && !moved;
                drag=Drag.None;
                ((Canvas)sender).Capture=false;
                if(click) Choose(Hit(e.Location));
            }

            void ClearPreview()
            {
                preview?.Dispose();
                preview=null;
            }

            protected override void Dispose(bool disposing)
            {
                if(disposing)
                {
                    ClearPreview();
                    hover.Dispose();
                }
                base.Dispose(disposing);
            }

            void DrawOverview(object sender,PaintEventArgs e)
            {
                var box=Area(true);
                if(box.Width<1 || box.Height<1) return;
                var g=e.Graphics;
                using(var labels=new Font(Font.FontFamily,Math.Max(9f,Font.SizeInPoints),FontStyle.Regular,GraphicsUnit.Point))
                    DrawAxes(g,true,box,labels);
                // Cache just the points. Text is rendered on the control at its current DPI.
                if(preview==null)
                {
                    preview=new Bitmap(overview.Width,overview.Height,System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
                    using(var background=Graphics.FromImage(preview))
                    {
                        for(int k=0;k<visible.Length;k++)
                            background.FillRectangle(Brushes.SlateGray,X(box,Row(k),true)-1,
                                ProjectY(box,data[visible[k]].RelativePercent,globalLow,globalHigh)-1,2,2);
                    }
                }
                g.DrawImage(preview,overview.ClientRectangle,0,0,preview.Width,preview.Height,GraphicsUnit.Pixel);
                float l=X(box,begin,true),r=X(box,begin+span,true);
                using(var shade=new SolidBrush(Color.FromArgb(32,20,117,222)))
                    g.FillRectangle(shade,l,box.Top,r-l,box.Height);
                g.DrawRectangle(Pens.RoyalBlue,l,box.Top,r-l,box.Height);
                float offset=HandleOffset(r-l);
                foreach(float x in new[]{l-offset,r+offset})
                {
                    int y=box.Top+box.Height/2;
                    if(offset>0) g.DrawLine(Pens.RoyalBlue,x,y,x<l ? l : r,y);
                    g.FillRectangle(Brushes.White,x-5,y-9,10,18);
                    g.DrawRectangle(Pens.RoyalBlue,x-5,y-9,10,18);
                    g.DrawLine(Pens.RoyalBlue,x-1,y-4,x-1,y+4);
                    g.DrawLine(Pens.RoyalBlue,x+1,y-4,x+1,y+4);
                }
            }

            void DrawAxes(Graphics g,bool mini,Rectangle box,Font labels)
            {
                int h=mini ? (int)Math.Ceiling(labels.GetHeight(g)) : Font.Height;
                double min=mini ? globalLow : low, max=mini ? globalHigh : high;
                const TextFormatFlags center=TextFormatFlags.HorizontalCenter|TextFormatFlags.VerticalCenter|TextFormatFlags.SingleLine;
                if(!mini)
                {
                    TextRenderer.DrawText(g,Get("DriftRelativePercent"),Font,new Point(10,2),ForeColor);
                    TextRenderer.DrawText(g,Get("DriftPlotAxis"),Font,new Rectangle(0,box.Bottom+2*h,plot.Width,2*h),ForeColor,center);
                }
                double from=mini ? left : begin, length=mini ? total : span;
                int ticks=Math.Max(1,Math.Min((int)Math.Min(length,10),box.Width/(8*h)));
                for(int j=0;j<=ticks;j++)
                {
                    double row=from+length*j/ticks;
                    int x=(int)Math.Round(X(box,row,mini));
                    g.DrawLine(Pens.Gainsboro,x,box.Top,x,box.Bottom);
                    TextRenderer.DrawText(g,row.ToString(length/ticks<2 ? "0.#" : "0",Inv),labels,
                        new Rectangle(x-4*h,box.Bottom,8*h,mini ? overview.Height-box.Bottom : 2*h),ForeColor,center);
                }
                int steps=Math.Max(1,Math.Min(8,box.Height/(h+h/2)));
                bool hasZero=min<=0 && max>=0;
                for(int j=0;j<=steps+(hasZero ? 1 : 0);j++)
                {
                    bool zero=j>steps;
                    double value=zero ? 0 : min+(max-min)*j/steps;
                    int y=(int)Math.Round(ProjectY(box,value,min,max));
                    if(!zero && hasZero && Math.Abs(y-ProjectY(box,0,min,max))<h*1.2) continue;
                    g.DrawLine(zero ? Pens.SlateGray : Pens.Gainsboro,box.Left,y,box.Right,y);
                    TextRenderer.DrawText(g,NumberText(value),labels,new Rectangle(0,y-h,box.Left-5,2*h),
                        ForeColor,TextFormatFlags.Right|TextFormatFlags.VerticalCenter|TextFormatFlags.SingleLine);
                }
            }

            // Clip in data coordinates before conversion to single-precision screen pixels.
            void DrawSegment(Graphics g,Pen regularLine,Pen extendedLine,Rectangle box,int k)
            {
                double x=Row(k-1), dx=Row(k)-x;
                double y=data[visible[k-1]].RelativePercent, dy=data[visible[k]].RelativePercent-y;
                double a=0, b=1;
                if(dx==0)
                {
                    if(x<begin || x>begin+span) return;
                }
                else
                {
                    a=Math.Max(0,(begin-x)/dx);
                    b=Math.Min(1,(begin+span-x)/dx);
                }
                if(dy!=0)
                {
                    double u=(low-y)/dy, v=(high-y)/dy;
                    a=Math.Max(a,Math.Min(u,v));
                    b=Math.Min(b,Math.Max(u,v));
                }
                else if(y<low || y>high) return;
                PointF At(double t) => new PointF(X(box,x+t*dx,false),Y(box,y+t*dy));
                if(a>=b) return;
                int startIndex=visible[k-1], endIndex=visible[k];
                var startPoint=data[startIndex];
                var endPoint=data[endIndex];
                Pen first=startPoint.Extended ? extendedLine : regularLine;
                Pen last=endPoint.Extended ? extendedLine : regularLine;
                if(startPoint.ReferenceIndex==startIndex) first=last;
                if(endPoint.ReferenceIndex==endIndex) last=first;
                // The midpoint belongs to the original segment, even when only a fraction is visible.
                if(first==last || b<=0.5) g.DrawLine(first,At(a),At(b));
                else if(a>=0.5) g.DrawLine(last,At(a),At(b));
                else
                {
                    var middle=At(0.5);
                    g.DrawLine(first,At(a),middle);
                    g.DrawLine(last,middle,At(b));
                }
            }

            void Draw(Graphics g)
            {
                var box=Area(false);
                if(box.Width<1 || box.Height<1) return;
                DrawAxes(g,false,box,Font);
                int first=Bound(begin), end=Bound(begin+span,true);
                if(first==end && !(end<visible.Length && connected[end]))
                    TextRenderer.DrawText(g,Get("DriftEmpty"),Font,box,ForeColor,
                        TextFormatFlags.HorizontalCenter|TextFormatFlags.VerticalCenter|TextFormatFlags.SingleLine);
                g.SmoothingMode=System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                PointF Position(int k) => new PointF(X(box,Row(k),false),Y(box,data[visible[k]].RelativePercent));
                float lineWidth=1.75f*g.DpiX/96f;
                using(var regularLine=new Pen(Color.Teal,lineWidth))
                using(var extendedLine=new Pen(Color.MediumPurple,lineWidth))
                using(var regularDash=new Pen(Color.Teal,lineWidth))
                using(var extendedDash=new Pen(Color.MediumPurple,lineWidth))
                {
                    // Start each clipped piece with ink, so even a short visible fragment has a stroke.
                    regularDash.DashPattern=extendedDash.DashPattern=new[]{4f,1.5f};
                    // Include a segment crossing either boundary, even with both markers outside.
                    for(int k=Math.Max(1,first);k<=end && k<visible.Length;k++)
                    {
                        if(!connected[k]) continue;
                        if(dashed[k]) DrawSegment(g,regularDash,extendedDash,box,k);
                        else DrawSegment(g,regularLine,extendedLine,box,k);
                    }
                }
                // Draw references last so coincident estimates cannot cover them.
                for(int pass=0;pass<2;pass++)
                for(int k=first;k<end;k++)
                {
                    int index=visible[k];
                    var p=data[index];
                    bool reference=p.ReferenceIndex==index;
                    if(reference!=(pass==1)) continue;
                    var pt=Position(k);
                    float x=pt.X,y=pt.Y;
                    if(reference)
                    {
                        var diamond=new[]{new PointF(x-6,y),new PointF(x,y-6),new PointF(x+6,y),new PointF(x,y+6)};
                        g.FillPolygon(Brushes.Orange,diamond);
                        g.DrawPolygon(Pens.DarkGoldenrod,diamond);
                    }
                    else if(p.Extended) g.FillRectangle(Brushes.MediumPurple,x-2.5f,y-2.5f,5,5);
                    else g.FillEllipse(Brushes.Teal,x-2.5f,y-2.5f,5,5);
                }
                if(selected>=first && selected<end)
                {
                    var point=Position(selected);
                    using(var pen=new Pen(Color.RoyalBlue,2)) g.DrawEllipse(pen,point.X-8,point.Y-8,16,16);
                }
            }
        }

        void ShowQuickStability()
        {
            if (found == null || !found.Anchors.Any(a => !double.IsNaN(a.Center)))
            {
                MessageBox.Show(this, Get("AnalysisNoAnchor"), Get("AnalysisStability"));
                return;
            }
            var anchors = found.Anchors.ToArray();
            using (var dialog = new WaterfallAnalysisForm { Text = Get("AnalysisStability"), ClientSize = new Size(670, 380),
                StartPosition = FormStartPosition.CenterParent, MinimumSize = new Size(420, 230) })
            {
                var plot = new Canvas { Dock = DockStyle.Fill, BackColor = canvas.BackColor };
                var info = Caption();
                info.Dock = DockStyle.Bottom;
                info.Text = Get("AnalysisStabilityHint");
                dialog.Controls.Add(plot);
                dialog.Controls.Add(info);
                int At(int x) => Math.Max(0, Math.Min(anchors.Length - 1, (int)((x - 70L) * anchors.Length / Math.Max(1, plot.Width - 85))));
                plot.MouseMove += (s,e) =>
                {
                    var p = anchors[At(e.X)];
                    info.Text = Format("AnalysisRows", p.First + 1, p.Last + 1) + "   K-40   " + NumberText(p.Center) + "   FWHM " + NumberText(p.Fwhm);
                };
                plot.MouseClick += (s,e) => { if (e.X >= 70) { dialog.Tag = At(e.X); dialog.Close(); } };
                plot.Paint += (s,e) =>
                {
                    for (int row = 0; row < 2; row++)
                    {
                        double[] values = anchors.Select(a => row == 0 ? a.Center : a.Fwhm).ToArray();
                        var valid = values.Where(x => !double.IsNaN(x)).ToArray();
                        if (valid.Length == 0) continue;
                        double min = valid.Min(), max = valid.Max();
                        int y = row * plot.Height / 2, h = plot.Height / 2 - 3 * LineHeight;
                        TextAt(e.Graphics, (row == 0 ? "K-40" : "FWHM") + "   " + Get("AnalysisStabilityHint"), Ink, 8, y + 4, plot.Width - 10);
                        y += 2 * LineHeight;
                        TextAt(e.Graphics, NumberText(max), Ink, 5, y, 60);
                        TextAt(e.Graphics, NumberText(min), Ink, 5, y + h - LineHeight, 60);
                        for (int i = 0; i < values.Length; i++)
                            if (!double.IsNaN(values[i]))
                                e.Graphics.FillRectangle(row == 0 ? Brushes.Gold : Brushes.Cyan,
                                    70 + (float)((i + 0.5) * (plot.Width - 85) / values.Length),
                                    y + (float)((max - values[i]) * h / Math.Max(0.001, max - min)), 3, 3);
                    }
                };
                dialog.ShowDialog(this);
                if (dialog.Tag is int index && found != null && found.Anchors.Contains(anchors[index]))
                {
                    var p = anchors[index];
                    if (savedReview != null) ReturnToSelection();
                    SelectRows(p.First, p.Last);
                    FitRows();
                }
            }
        }


    }
}
