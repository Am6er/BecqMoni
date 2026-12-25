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
            using(var dialog=new WaterfallAnalysisForm { Text=Get("AnalysisStability"), ClientSize=new Size(850,480), StartPosition=FormStartPosition.CenterParent })
            using(var cancel=new CancellationTokenSource())
            {
                var bar=new FlowLayoutPanel { Dock=DockStyle.Top, AutoSize=true, AutoSizeMode=AutoSizeMode.GrowAndShrink };
                var energy=new ComboBox { Name="DriftEnergyInput", Width=110, DropDownStyle=ComboBoxStyle.DropDown };
                energy.Items.AddRange(new object[]{352,609,662,1120,1461,1764,2204,2615});
                energy.Text=scale==null ? ((bandLow+bandHigh)/2).ToString(Inv) : "1461";
                if(scale==null) { energy.Items.Clear(); energy.Text=((bandLow+bandHigh)/2).ToString(Inv); }
                if(driftResult?.Length>0) energy.Text=driftResult[0].Energy.ToString("R",Inv);
                var run=new Button { Name="DriftCalculate", Text=Get("DriftCalculate"), AutoSize=true };
                var graph=new Button { Name="DriftPlotButton", Text=Get("DriftPlotButton"), AutoSize=true, Enabled=false };
                var quick=new Button { Text=Get("DriftQuick"), AutoSize=true };
                var grid=new DataGridView { RowTemplate=new AnalysisRow(), Dock=DockStyle.Fill, ReadOnly=true, AllowUserToAddRows=false,
                    VirtualMode=true, AllowUserToDeleteRows=false,
                    SelectionMode=DataGridViewSelectionMode.FullRowSelect, AutoSizeColumnsMode=DataGridViewAutoSizeColumnsMode.DisplayedCells };
                grid.Name="DriftGrid";
                foreach(string key in new[]{"DriftRows","DriftTime","DriftChannel","DriftDeltaChannel","DriftRelativePercent","DriftReferenceRows","DriftEnergy","DriftPercent","DriftError","DriftFwhm","DriftArea","DriftTemperature","DriftStatus","DriftAreaError","DriftSkew","DriftResidual","StudyExposure","ShiftSignal"})
                    grid.Columns.Add(AnalysisColumn(key,Get(key)));
                var status=new Label { Text=Get(scale==null ? "DriftRawHint":"StudyDriftHint"), Dock=DockStyle.Bottom, AutoSize=false, Height=25 };
                bar.Controls.Add(new Label { Text=Get(scale==null ? "DriftChannel" : "AnalysisKeV"),AutoSize=true });
                string hint=status.Text;
                bar.Controls.Add(energy); bar.Controls.Add(run); bar.Controls.Add(graph); bar.Controls.Add(quick);
                var scope = LabelFor("FlowDriftInfo");
                scope.Name="DriftReference";
                scope.Dock = DockStyle.Top;
                dialog.Controls.Add(grid); dialog.Controls.Add(status); dialog.Controls.Add(scope); dialog.Controls.Add(bar);
                WaterfallDriftPoint[] points=null;
                int[] references=null, plotIndices=null;
                double[] shifts=null;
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
                    references=plotIndices=null;
                    shifts=null;
                    graph.Enabled=false;
                    grid.RowCount=0;
                    scope.Text=driftResult?.Length>0 ? DriftSaved(driftResult[0]) : Get("FlowDriftInfo");
                    status.Text=hint;
                }
                void Display(WaterfallDriftPoint[] data)
                {
                    references=data.Select(p=>p.ReferenceIndex).ToArray();
                    shifts=data.Select(p=>p.RelativePercent).ToArray();
                    plotIndices=Enumerable.Range(0,data.Length).Where(i=>data[i].Plotted).OrderBy(i=>data[i].PlotRow).ToArray();
                    bool comparable=plotIndices.Any(i=>references[i]!=i);
                    int initial=-1, count=0;
                    foreach(int i in plotIndices)
                        if(references[i]==i) { if(initial<0) initial=i; count++; }
                    scope.Text=initial<0 ? Get("DriftNoReference") : Format("DriftReference",PlotReference(data[initial]),count);
                    if(!comparable) status.Text=Get("DriftTooFew");
                    points=data;
                    grid.RowCount=data.Length;
                    graph.Enabled=comparable;
                    string report=DriftReportScope(data,initial>=0);
                    if(report.Length>0) scope.Text+=Environment.NewLine+report;
                }
                if(driftResult?.Length>0) Display(driftResult);
                energy.TextChanged+=(s,e)=>ResetResults();
                graph.Click+=(s,e)=>
                {
                    if(points==null || found!=search || closed) return;
                    int index=ShowShiftPlot(dialog,points,first,last,references,shifts,plotIndices);
                    if(index<0 || points==null || index>=grid.Rows.Count) return;
                    grid.CurrentCell=grid.Rows[index].Cells[0];
                    grid.Focus();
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
                dialog.Shown+=(s,e)=> { if (driftResult==null && scale!=null && first.Length<=1000) run.PerformClick(); };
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

        static int ShowShiftPlot(Form owner, WaterfallDriftPoint[] data, long[] first, long[] last,
            int[] references, double[] shifts, int[] valid)
        {
            if (!valid.Any(i=>references[i]!=i)) return -1;
            using (var dialog = new WaterfallAnalysisForm {
                Name="DriftPlotDialog", Text=Format("DriftPlotTitle",PlotReference(data[references[valid[0]]])),
                StartPosition=FormStartPosition.CenterParent, ClientSize=new Size(860,440), MinimumSize=new Size(480,300) })
            {
                var plot = new Canvas { Name="DriftPlot", Dock=DockStyle.Fill, BackColor=Color.White };
                var info = new Label { Name="DriftPlotInfo", Dock=DockStyle.Bottom, Height=3*dialog.Font.Height,
                    TextAlign=ContentAlignment.MiddleCenter, Text=Get("DriftPlotHint") };
                dialog.Controls.Add(plot);
                dialog.Controls.Add(info);
                int selected=-1;
                double left=first.Min()+1, right=last.Max()+1;
                double begin=left, span=Math.Max(1,right-left);
                double low=valid.Min(i=>shifts[i]), high=valid.Max(i=>shifts[i]);
                double padding=high==low ? 0.01 : (high-low)*0.08;
                low-=padding;
                high+=padding;
                var area=Rectangle.Empty;
                var positions=new PointF[data.Length];
                // Query only the screen cells within one selection radius.
                var cells=new Dictionary<Point,List<int>>();
                int radius=Math.Max(1,plot.Font.Height);
                int Hit(Point mouse)
                {
                    int best=-1;
                    double distance=radius*radius;
                    for(int x=mouse.X/radius-1;x<=mouse.X/radius+1;x++)
                    for(int y=mouse.Y/radius-1;y<=mouse.Y/radius+1;y++)
                    {
                        if(!cells.TryGetValue(new Point(x,y),out var indices)) continue;
                        foreach(int i in indices)
                        {
                            var p=positions[i];
                            double dx=p.X-mouse.X, dy=p.Y-mouse.Y, d=dx*dx+dy*dy;
                            if(d<distance) { distance=d; best=i; }
                        }
                    }
                    return best;
                }
                plot.MouseMove+=(s,e)=>
                {
                    int i=Hit(e.Location);
                    plot.Cursor=i<0 ? Cursors.Default : Cursors.Hand;
                    info.Text=i<0 ? Get("DriftPlotHint") : Format("DriftPlotValue",DriftRange(data[i]),
                        NumberText(shifts[i]),PlotReference(data[references[i]]))+
                        (data[i].Extended ? Environment.NewLine+DriftState(data[i]) : "");
                };
                plot.MouseLeave+=(s,e)=>info.Text=Get("DriftPlotHint");
                plot.MouseClick+=(s,e)=>
                {
                    if (e.Button==MouseButtons.Right) { begin=left; span=Math.Max(1,right-left); plot.Invalidate(); }
                    if (e.Button==MouseButtons.Left && (selected=Hit(e.Location))>=0) dialog.Close();
                };
                plot.MouseWheel+=(s,e)=>
                {
                    if (!area.Contains(e.Location)) return;
                    double width=Math.Max(1,Math.Min(right-left,span*(e.Delta>0 ? 0.5 : 2)));
                    begin=Math.Max(left,Math.Min(right-width,begin+(span-width)*(e.X-area.Left)/area.Width));
                    span=width;
                    plot.Invalidate();
                };
                dialog.Shown+=(s,e)=>plot.Focus();
                plot.Paint+=(s,e)=>
                {
                    cells.Clear();
                    var g=e.Graphics;
                    int h=plot.Font.Height;
                    area=new Rectangle(7*h,2*h,plot.Width-10*h,plot.Height-6*h);
                    if (area.Width<1 || area.Height<1) return;
                    float Y(double v) => area.Top+(float)((high-v)/(high-low)*area.Height);
                    void Label(string text,int x,int y,TextFormatFlags align) =>
                        TextRenderer.DrawText(g,text,plot.Font,new Rectangle(x,y,6*h,2*h),Color.FromArgb(43,60,76),
                            align|TextFormatFlags.VerticalCenter|TextFormatFlags.SingleLine);
                    TextRenderer.DrawText(g,Get("DriftRelativePercent"),plot.Font,new Point(area.Left,2),Color.DarkSlateGray);
                    TextRenderer.DrawText(g,Get("DriftPlotAxis"),plot.Font,new Rectangle(0,area.Bottom+2*h,plot.Width,2*h),
                        Color.DarkSlateGray,TextFormatFlags.HorizontalCenter|TextFormatFlags.VerticalCenter);
                    int ticks=Math.Max(1,Math.Min((int)Math.Min(span,10),area.Width/(8*h)));
                    for (int j=0;j<=ticks;j++)
                    {
                        double row=begin+span*j/ticks;
                        int x=area.Left+(int)Math.Round((double)j*(area.Width-1)/ticks);
                        g.DrawLine(Pens.Gainsboro,x,area.Top,x,area.Bottom);
                        Label(row.ToString(span/ticks<2 ? "0.#" : "0",Inv),x-3*h,area.Bottom,TextFormatFlags.HorizontalCenter);
                    }
                    int steps=Math.Max(2,Math.Min(8,area.Height/(2*h)));
                    for (int j=0;j<=steps;j++)
                    {
                        double value=low+(high-low)*j/steps;
                        int y=(int)Math.Round(Y(value));
                        if (Math.Abs(y-Y(0))<h*1.2) continue;
                        g.DrawLine(Pens.Gainsboro,area.Left,y,area.Right,y);
                        Label(NumberText(value),0,y-h,TextFormatFlags.Right);
                    }
                    g.DrawLine(Pens.SlateGray,area.Left,Y(0),area.Right,Y(0));
                    Label("0",0,(int)Y(0)-h,TextFormatFlags.Right);
                    g.SmoothingMode=System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                    using (var line=new Pen(Color.Teal,2))
                    {
                        int previous=-1;
                        foreach (int i in valid)
                        {
                            double row=data[i].PlotRow;
                            if (row<begin || row>begin+span) { positions[i]=PointF.Empty; previous=-1; continue; }
                            var p=new PointF(area.Left+(float)((row-begin)/span*(area.Width-1)),Y(shifts[i]));
                            positions[i]=p;
                            var cell=new Point((int)p.X/radius,(int)p.Y/radius);
                            if(!cells.TryGetValue(cell,out var indices)) cells.Add(cell,indices=new List<int>());
                            indices.Add(i);
                            if(previous>=0 && data[i].PlotPrevious==previous)
                                g.DrawLine(line,positions[previous],p);
                            g.FillEllipse(i==references[i] ? Brushes.DarkOrange : data[i].Extended ? Brushes.MediumPurple : Brushes.Teal,p.X-3,p.Y-3,6,6);
                            previous=i;
                        }
                    }
                };
                dialog.ShowDialog(owner);
                return selected;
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
