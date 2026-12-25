using System;
using System.Collections.Generic;
using System.Threading;

namespace BecquerelMonitor
{
    internal static partial class WaterfallSearch
    {
        internal sealed class Result
        {
            public List<Segment> Parts = new List<Segment>();
            public List<Segment> Regimes = new List<Segment>();
            public long Tests, Pending, Ready, Trained, Rejected, EmptyGroups;
            public double TrainingTime, ReadyTime;
            internal readonly List<Hit> Singles = new List<Hit>();
            internal double[] Previous;
            internal double PreviousSeconds;
            internal bool InitialUnstable, ShiftCompared;
            internal Settings Settings;
            internal int Groups, Channels;
            internal readonly List<Block> Blocks = new List<Block>();
            internal readonly List<Band> Bands = new List<Band>();
            internal readonly List<Gap> Gaps = new List<Gap>();
            // First row after a positive time gap; session changes remain independent.
            internal readonly Dictionary<long, double> Pauses = new Dictionary<long, double>();
            internal string Digest = "";
            internal long Bytes;
            internal int Grid;
            internal bool Limited;
            internal double[] Calibration;
            public List<Anchor> Anchors = new List<Anchor>();
            public List<Hit> Hits = new List<Hit>();
            public long Valid, Skipped, SessionChanges;
            public int Segments;
            internal WaterfallCpsOverview Overview;
            internal readonly List<Hit> Rises = new List<Hit>();
            internal readonly List<Hit> Shifts = new List<Hit>();
            internal IEnumerable<Hit> BackgroundExclusions
            {
                get
                {
                    foreach(var h in Hits) yield return h;
                    foreach(var h in Shifts) yield return h;
                }
            }

            internal bool Busy(long first,long last)
            {
                foreach(var h in BackgroundExclusions)
                    if(h.First<=last && Math.Max(h.Last,h.EpisodeLast)>=first) return true;
                return false;
            }

            internal int EventCount => Hits.Count + Rises.Count + Shifts.Count;
            internal List<WaterfallCpsOverview.Period> Periods;
        }
        internal sealed class Segment { public long First, Last; public double Rate; }
        internal sealed class Anchor { public long First, Last; public double Center = double.NaN, Fwhm = double.NaN; internal bool Split; }
        internal sealed class Hit
        {
            public long First, Last, BeforeFirst = -1, BeforeLast = -1, AfterFirst = -1, AfterLast = -1;
            public int Low = -1, High = -1;
            public bool Drift, Shape, SpectrumShift, ShiftOnly;
            public int ShiftLines, StableLines, ProfilePairs;
            public bool ShiftEnergy;
            public string ProfileRows;
            // ShiftSource remains the extreme window for drill-down and matching.
            // Only a measurement spanning this exact interval can represent the whole.
            public Hit ShiftSource, ShiftEnvelope;
            public bool AsymmetricShift;
            internal Hit ShiftSummary => ShiftEnvelope ?? ShiftSource ?? this;
            internal bool TentativeShift => AsymmetricShift || ProfilePairs<2;
            public List<Hit> ShiftWindows;

            // Keep the measured windows separate from the episode summary.
            internal Hit NewEpisode()
            {
                var episode=(Hit)MemberwiseClone();
                episode.ShiftWindows=new List<Hit> { this };
                episode.ShiftSource=this;
                episode.Support=new List<Evidence>();
                return episode;
            }
            public double ShiftPercent = double.NaN;
            public double Observed, Expected, Score;
            public double Exposure, ReferenceSeconds, ReferenceCounts, LocalP = double.NaN;
            public long SearchLeft, SearchRight;
            public int Model;
            internal int StepHours, Restarts;
            public long EpisodeLast = -1;
            internal List<Evidence> Support = new List<Evidence>();
            public DateTime Start, End;
        }

        // Blocks retain a bounded set of channel groups. Source rows are never split.
        internal sealed class Block
        {
            public long First, Last;
            public DateTime Start, End;
            public double Seconds;
            public double[] Counts, PeakBins;
            public int Part;
            public double Temperature = double.NaN, Center = double.NaN, Fwhm = double.NaN;
            public double TemperatureTime;
            public Forecast Prediction;
        }

        internal static Result Run(IWaterfallReader reader, long first, long last, int low, int high,
            CancellationToken token, Action<int> progress)
        {
            return Study(reader, first, last, low, high, token, progress, new Settings());
        }

        internal static Result Study(IWaterfallReader reader, long first, long last, int low, int high,
            CancellationToken token, Action<int> progress, Settings settings)
        {
            if (reader == null) throw new ArgumentNullException(nameof(reader));
            if (first < 0 || last < first || last >= reader.Count) throw new ArgumentOutOfRangeException();
            int channels = reader.ChannelCount;
            if (channels < 2 || ((low != -1 || high != -1) && (low < 0 || high < low || high >= channels)))
                throw new ArgumentOutOfRangeException();
            var result = new Result { Settings = settings, Channels = channels, Calibration = reader.Calibration };
            // Limit block storage independent of archive length. Long recordings use longer blocks.
            double rowsPerBlock = Math.Max(1, Math.Ceiling((last - first + 1.0) / 8192));
            int groups = Math.Min(256, channels);
            result.Groups = groups;
            ConfigureBands(result, low, high);
            int dimensions = groups + 1 + result.Bands.Count;
            var prefix = new double[channels + 1];
            var blocks = new List<Block>();
            int peakLo = -1, peakHi = -1;
            var cal = reader.Calibration;
            if (cal != null && cal.Length >= 2 && cal.Length <= 8)
            {
                double previous = double.NegativeInfinity;
                bool monotonic = true;
                for (int c = 0; c < channels; c++)
                {
                    double energy = 0;
                    for (int k = cal.Length - 1; k >= 0; k--) energy = energy * c + cal[k];
                    if (double.IsNaN(energy) || double.IsInfinity(energy) || energy <= previous) { monotonic = false; break; }
                    previous = energy;
                    if (energy >= 1250 && energy <= 1660)
                    { if (peakLo < 0) peakLo = c; peakHi = c; }
                }
                if (!monotonic || peakHi - peakLo < 32) peakLo = peakHi = -1;
            }
            var bins = new int[channels];
            // Legacy short rows have whole-second wall times with acquisition
            // jitter. Use minute bins on long runs, preserving each row's live time.
            var legacy = reader as AswfReader;
            bool minuteGrid = legacy != null && legacy.Version <= 5 && legacy.IntervalSeconds < 60 &&
                (last - first + 1.0) * legacy.IntervalSeconds >= 60 * 16;
            long timeBin = minuteGrid ? Math.Max(60L, (long)rowsPerBlock * legacy.IntervalSeconds) * TimeSpan.TicksPerSecond : 0;
            long origin = 0;
            var v7 = reader as AswfV7Reader;
            var ids = v7 != null && v7.Indexed ? new Dictionary<ulong, ulong>() : null;
            Block current = null;
            DateTime previousEnd = DateTime.MinValue;
            uint previousSequence = 0;
            uint previousSession = 0;
            int lastProgress = -1;
            long rowsInBlock = 0;
            int segmentStart = 0;
            var online = settings.Model > 0;
            var shifts = online ? null : new ShiftMonitor(result,token);
            if (!online) result.Overview = new WaterfallCpsOverview();
            var monitor = online ? new Monitor(result, dimensions, token) : null;
            var recent = new List<Block>(5);
            void FinishBlock()
            {
                if (current == null) return;
                if (online)
                {
                    current.Part = result.Segments;
                    recent.Add(current);
                    var anchor=PeakAnchor(recent,0,recent.Count,peakLo,peakHi);
                    current.Center=anchor.Center;
                    current.Fwhm=anchor.Fwhm;
                    if (result.Anchors.Count<16384) result.Anchors.Add(anchor);
                    if (recent.Count==5) { recent[0].PeakBins=null; recent.RemoveAt(0); }
                    monitor.Observe(current);
                }
                else blocks.Add(current);
                current = null;
            }
            void EndPart()
            {
                FinishBlock();
                if (online)
                {
                    foreach (var block in recent) block.PeakBins=null;
                    recent.Clear();
                    monitor.Break();
                }
                else
                {
                    shifts.Break();
                    Analyze(blocks, segmentStart, blocks.Count, result, low, high, groups, channels, peakLo, peakHi, token);
                    blocks.Clear();
                }
            }
            for (long i = first; i <= last; i++)
            {
                token.ThrowIfCancellationRequested();
                int pct = (int)(90.0 * (i - first) / (last - first + 1.0));
                if (pct != lastProgress) { progress?.Invoke(pct); lastProgress = pct; }
                AswfRow row;
                uint[] wide = null;
                bool ok;
                if (v7 != null)
                {
                    wide = v7.OverviewRow(i, out row, out bool duplicate, out bool added, ids: ids);
                    ok = wide != null && !duplicate && !added;
                }
                else ok = reader.ReadRow(i, bins, out row);
                double seconds = ok ? row.LiveSeconds : 0;
                long ticks = ok ? row.UtcTicks : 0;
                if (ticks <= 0 && ok && row.Timestamp != 0)
                {
                    try { ticks = DateTimeOffset.FromUnixTimeSeconds(row.Timestamp).UtcTicks; }
                    catch (ArgumentOutOfRangeException) { ticks = 0; }
                }
                bool valid = ok && row.HasDate && !row.NominalDuration && seconds > 0 && !double.IsInfinity(seconds) &&
                    ticks > 0 && ticks <= DateTime.MaxValue.Ticks && row.StartUtcTicks <= ticks &&
                    seconds <= ticks / (double)TimeSpan.TicksPerSecond && (row.RowFlags & 0x9005) == 0;
                if (valid && wide == null) for (int c = 0; c < channels; c++) if (bins[c] < 0) { valid = false; break; }
                if (!valid)
                {
                    result.Skipped++;
                    RecordGap(result, i, !ok ? "StudyRead" : !row.HasDate ? "StudyTime" :
                        row.NominalDuration || seconds <= 0 ? "StudyDuration" : "StudyQuality");
                    EndPart();
                    previousEnd = DateTime.MinValue;
                    continue;
                }
                DateTime end = new DateTime(ticks, DateTimeKind.Utc);
                DateTime start = row.StartUtcTicks > 0 ? new DateTime(row.StartUtcTicks, DateTimeKind.Utc)
                    : end.AddTicks(-(long)(seconds * TimeSpan.TicksPerSecond));
                double tolerance = (online ? legacy != null && legacy.Version <= 5 && legacy.IntervalSeconds < 60 : minuteGrid) ? Math.Max(2, Math.Min(30, 2 * legacy.IntervalSeconds)) :
                    Math.Max(2, seconds * 0.1);
                bool broken = previousEnd != DateTime.MinValue &&
                    (end <= previousEnd || Math.Abs((start - previousEnd).TotalSeconds) > tolerance ||
                     (previousSession != 0 && row.Session != 0 && (row.Session != previousSession || row.Sequence != unchecked(previousSequence + 1))) || (row.RowFlags & 0xB0) != 0);
                bool sessionChanged = !online && previousEnd != DateTime.MinValue &&
                    previousSession != 0 && row.Session != 0 && row.Session != previousSession;
                if (broken)
                {
                    if (sessionChanged) result.SessionChanges++;
                    if (!online && (start - previousEnd).TotalSeconds > tolerance)
                    {
                        if (result.Pauses.Count < 16384) result.Pauses.Add(i, (start - previousEnd).TotalSeconds);
                        else result.Limited = true;
                    }
                    RecordGap(result, i, sessionChanged ? "StudySessionBreak" : "StudyBreak");
                    EndPart();
                }
                if (minuteGrid && !online)
                {
                    if (previousEnd == DateTime.MinValue || broken) origin = ticks;
                    if (current != null && (ticks - origin) / timeBin != (current.End.Ticks - origin) / timeBin)
                    {
                        FinishBlock();
                    }
                }
                if (current == null)
                {
                    current = new Block { First = i, Start = start, Counts = new double[dimensions] };
                    rowsInBlock = 0;
                }
                if (peakLo >= 0 && current.PeakBins == null) current.PeakBins = new double[64];
                current.Last = i;
                current.End = end;
                current.Seconds += seconds;
                if (!double.IsNaN(row.Temperature) && !double.IsInfinity(row.Temperature))
                {
                    current.Temperature = ((current.TemperatureTime == 0 ? 0 : current.Temperature * current.TemperatureTime)
                        + row.Temperature * seconds) / (current.TemperatureTime + seconds);
                    current.TemperatureTime += seconds;
                }
                for (int c = 0; c < channels; c++)
                {
                    double n = wide == null ? bins[c] : (double)wide[c];
                    if (peakLo >= 0 && c >= peakLo && c <= peakHi)
                    {
                        // Each group covers exactly 1/64 of the anchor range. Assigning
                        // whole channels creates peaks even on a flat 137-channel input.
                        int span = peakHi - peakLo + 1;
                        long start64 = (long)(c - peakLo) * 64, end64 = start64 + 64;
                        for (int j = (int)(start64 / span); (long)j * span < end64; j++)
                        {
                            long overlap = Math.Min(end64, (long)(j + 1) * span) - Math.Max(start64, (long)j * span);
                            current.PeakBins[j] += n * (overlap / 64.0);
                        }
                    }
                    current.Counts[(int)((long)c * groups / channels)] += n;
                    current.Counts[groups] += n;
                    prefix[c + 1] = prefix[c] + n;
                }
                for (int j = 0; j < result.Bands.Count; j++)
                {
                    var band = result.Bands[j];
                    current.Counts[groups + 1 + j] += prefix[band.High + 1] - prefix[band.Low];
                }
                if (!online)
                {
                    shifts.Observe(i,start,end,seconds,prefix[channels],bins,wide);
                    // Only the overview may retain a short pause across a session restart.
                    // The detector and its reference always respect the original breaks.
                    double pause = (start - previousEnd).TotalSeconds;
                    bool restart = sessionChanged && end > previousEnd && pause >= -2 && pause <= 60 &&
                        (row.RowFlags & 0xB0) == 0;
                    bool split = previousEnd == DateTime.MinValue || (broken && !restart);
                    result.Overview.Add(i, start, end, seconds, prefix[channels], sessionChanged, split);
                }
                if (settings.SingleChannels) CheckChannels(result, i, prefix, seconds, start, end, broken || previousEnd == DateTime.MinValue);
                result.Valid++;
                rowsInBlock++;
                previousEnd = end;
                previousSession = row.Session;
                previousSequence = row.Sequence;
                if (online ? current.Seconds >= settings.BlockSeconds || i == settings.SeedLast : (!minuteGrid && rowsInBlock >= rowsPerBlock)) FinishBlock();
            }
            if (online && current != null && settings.Live)
            {
                result.Pending = current.Last - current.First + 1;
                current = null;
            }
            EndPart();
            if (!online)
            {
                result.Periods = result.Overview.Finish(token);
                // These can span several search windows. Keep the disjoint
                // reference mask and the calibration of the local tests intact.
                result.Rises.AddRange(result.Overview.Rises);
            }
            FinalizeSearch(result, token);
            shifts?.Mark(result.Hits);
            shifts?.Mark(result.Rises);
            result.Hits.Sort((a,b) => a.First.CompareTo(b.First));
            progress?.Invoke(100);
            return result;
        }



        // Multiscale box filter. Scores rank local maxima only; they are not
        // corrected probabilities. Each accepted feature owns both side bands.
        internal sealed class Peak
        {
            internal double Center, Error, Score;
            internal int Radius;
        }

        internal static List<Peak> Locate(long[] counts, double[] prefix, int low, int high,
            int minRadius, int maxRadius, double threshold, CancellationToken token = default(CancellationToken))
        {
            token.ThrowIfCancellationRequested();
            int n = counts.Length;
            low = Math.Max(0, low);
            high = Math.Min(n-1, high);
            var candidates = new List<Peak>();
            int start = Math.Max(0, low - 2*maxRadius - 1);
            prefix[start] = 0;
            for (int i=start; i<=Math.Min(n-1, high+2*maxRadius+1); i++)
                prefix[i+1] = prefix[i] + counts[i];
            for (int r=minRadius; r<=maxRadius; r=Math.Max(r+1, r*3/2))
            {
                token.ThrowIfCancellationRequested();
                int step=Math.Max(1,r/4);
                double Score(int i)
                {
                    double left=prefix[i-r]-prefix[i-2*r];
                    double right=prefix[i+2*r+1]-prefix[i+r+1];
                    double mid=prefix[i+r+1]-prefix[i-r];
                    double scale=(2*r+1.0)/(2*r);
                    if (mid<=0 || mid<=2*scale*Math.Max(left,right)) return 0;
                    return (mid-scale*(left+right))/Math.Sqrt(mid+scale*scale*(left+right));
                }
                int end=Math.Min(high,n-1-2*r);
                double previous=0;
                for (int i=Math.Max(low,2*r); i<=end; i+=step)
                {
                    if(((i/step)&255)==0) token.ThrowIfCancellationRequested();
                    double score=Score(i);
                    // Quantised lines can have a flat maximum, especially one-bin peaks.
                    bool top=score>=threshold && score>=previous && (i+step>end || score>=Score(i+step));
                    previous=score;
                    if (!top) continue;
                    double left=(prefix[i-r]-prefix[i-2*r])/r;
                    double right=(prefix[i+2*r+1]-prefix[i+r+1])/r;
                    double sum=0, moment=0, noise=0, lx=0, rx=0;
                    for (int d=-r; d<=r; d++)
                    {
                        double t=0.5+d/(3.0*r+1);
                        double net=counts[i+d]-left*(1-t)-right*t;
                        sum+=net;
                        moment+=net*d;
                        noise+=counts[i+d]*(double)d*d;
                        lx+=d*(1-t);
                        rx+=d*t;
                    }
                    if (!(sum>0) || Math.Abs(moment)>0.55*r*sum) continue;
                    double center=i+moment/sum;
                    if (center<low || center>high) continue;
                    candidates.Add(new Peak { Center=center, Radius=r, Score=score,
                        Error=Math.Max(0.03,Math.Sqrt(noise+(left*lx*lx+right*rx*rx)/r)/sum) });
                }
            }
            candidates.Sort((a,b)=>a.Score==b.Score ? a.Radius.CompareTo(b.Radius) : b.Score.CompareTo(a.Score));
            var peaks=new List<Peak>();
            foreach (var peak in candidates)
            {
                token.ThrowIfCancellationRequested();
                bool overlap=false;
                foreach (var other in peaks)
                    if (Math.Abs(other.Center-peak.Center)<=2*(peak.Radius+other.Radius))
                    { overlap=true; break; }
                if (!overlap) peaks.Add(peak);
                if (peaks.Count>=24) break;
            }
            return peaks;
        }

        // Compare non-overlapping live-time windows with the first usable
        // reference. Short windows borrow a completed longer reference.
        // Never carry spectra across EndPart.
        sealed class ShiftMonitor
        {
            sealed class Window
            {
                internal long First, Last;
                internal DateTime Start, End;
                internal double Seconds, Total;
                internal List<Peak> Lines;
                internal long[] Spectrum;
                internal int QuietWindows;
                internal string ProfileRows;
                internal long ProfileLast;
                internal Window PreviousProfile;
                internal static string Rows(Window w) =>
                    string.Format(System.Globalization.CultureInfo.InvariantCulture,"{0}–{1}",w.First+1,w.Last+1);
                internal void Seed(long[] counts)
                {
                    Spectrum=(long[])counts.Clone();
                    ProfileRows=Rows(this);
                    ProfileLast=Last;
                    QuietWindows=1;
                }
                internal void Pool(Window w,long[] counts)
                {
                    // A fast window may straddle the latest profile update.
                    PreviousProfile=null;
                    PreviousProfile=(Window)MemberwiseClone();
                    Spectrum=(long[])Spectrum.Clone();
                    for(int i=0;i<counts.Length;i++) Spectrum[i]+=counts[i];
                    ProfileRows+=", "+Rows(w);
                    ProfileLast=w.Last;
                    QuietWindows++;
                }
            }
            sealed class Track
            {
                internal readonly long[] Counts;
                internal readonly double Duration;
                internal Window Current, Reference;
                internal bool Borrowed;
                internal readonly List<Hit> Mixtures=new List<Hit>();
                internal Track(int channels, double duration)
                {
                    Counts=new long[channels];
                    Duration=duration;
                }
            }
            readonly Result result;
            readonly Track[] tracks;
            readonly Track[] fast;
            readonly CancellationToken token;
            double pendingSeconds;
            readonly double[] prefix;
            readonly List<Hit> candidates=new List<Hit>();
            readonly Track[] scales;
            readonly double[] axis;

            internal ShiftMonitor(Result search, CancellationToken token)
            {
                result=search;
                int n=search.Channels;
                this.token=token;
                prefix=new double[n+1];
                fast=new[]{new Track(n,30),new Track(n,120)};
                tracks=new[]{new Track(n,300),new Track(n,1800),new Track(n,3600)};
                scales=new[]{fast[0],fast[1],tracks[0],tracks[1],tracks[2]};
                var cal=search.Calibration;
                if (cal==null || cal.Length<2 || cal.Length>8) return;
                var energy=new double[n];
                for(int i=0;i<n;i++)
                {
                    for(int k=cal.Length-1;k>=0;k--) energy[i]=energy[i]*i+cal[k];
                    if(double.IsNaN(energy[i]) || double.IsInfinity(energy[i]) ||
                        i>0 && energy[i]<=energy[i-1]) return;
                }
                axis=energy;
            }

            double Position(double channel)
            {
                if(axis==null) return channel;
                int i=(int)channel;
                return axis[i]+(axis[i+1]-axis[i])*(channel-i);
            }

            static Peak Nearest(List<Peak> lines, Peak target)
            {
                Peak best=null;
                foreach(var p in lines)
                    if(best==null || Math.Abs(p.Center-target.Center)<Math.Abs(best.Center-target.Center)) best=p;
                return best;
            }

            // Estimate the odd residual after fitting a Gaussian and a local
            // straight background. Project out position as well as width:
            // a centroid error alone must not be evidence for a doublet.
            bool Profile(long[] counts, Peak p, out double skew, out double width)
            {
                skew=width=0;
                if(p.Radius<4 || p.Score<10) return false;
                int lo=Math.Max(0,(int)Math.Round(p.Center)-2*p.Radius);
                int hi=Math.Min(counts.Length-1,(int)Math.Round(p.Center)+2*p.Radius);
                double center=p.Center, sigma=p.Radius/2.5;
                double background=0, slope=0, amplitude=0;
                var m=new double[6,8];
                var basis=new double[6];
                for(int pass=0;pass<6;pass++)
                {
                    token.ThrowIfCancellationRequested();
                    int n=pass==5 ? 6 : 5;
                    Array.Clear(m,0,m.Length);
                    for(int i=lo;i<=hi;i++)
                    {
                        double u=(i-center)/sigma;
                        double g=Math.Exp(-0.5*u*u);
                        basis[0]=1; basis[1]=u; basis[2]=g;
                        basis[3]=g*u; basis[4]=g*u*u; basis[5]=g*u*u*u;
                        double weight=1/Math.Max(1,background+slope*u+amplitude*g);
                        for(int j=0;j<n;j++)
                        {
                            double v=weight*basis[j];
                            for(int k=0;k<n;k++) m[j,k]+=v*basis[k];
                            m[j,6]+=v*counts[i];
                        }
                    }
                    // Last column gives the variance of the cubic coefficient.
                    m[5,7]=1;
                    for(int j=0;j<n;j++)
                    {
                        double pivot=m[j,j];
                        if(!(pivot>1e-12)) return false;
                        for(int k=j;k<8;k++) m[j,k]/=pivot;
                        for(int r=0;r<n;r++) if(r!=j)
                        {
                            double factor=m[r,j];
                            for(int k=j;k<8;k++) m[r,k]-=factor*m[j,k];
                        }
                    }
                    background=m[0,6]; slope=m[1,6]; amplitude=m[2,6];
                    if(!(amplitude>0)) return false;
                    if(n==6)
                    {
                        if(!(m[5,7]>0)) return false;
                        skew=m[5,6]/Math.Sqrt(m[5,7]);
                        width=sigma;
                        return !double.IsNaN(skew) && !double.IsInfinity(skew);
                    }
                    double dx=m[3,6]/amplitude, ds=m[4,6]/amplitude;
                    if(pass==4 && (Math.Abs(dx)>0.12 || Math.Abs(ds)>0.12)) return false;
                    center+=sigma*Math.Max(-0.6,Math.Min(0.6,dx));
                    sigma*=1+Math.Max(-0.25,Math.Min(0.25,ds));
                    if(!(sigma>=0.18*p.Radius && sigma<=0.72*p.Radius) ||
                        Math.Abs(center-p.Center)>0.45*p.Radius) return false;
                }
                return false;
            }

            enum ShapeCheck { Unresolved, Mixed, Clear, Asymmetric }

            // Distinguish a reversal between populated bins from the
            // translation of isolated single-bin peaks onto empty support.
            static bool SharedBins(long[] a,long[] b,Peak p,Peak q)
            {
                int x=(int)Math.Round(p.Center), y=(int)Math.Round(q.Center);
                if(x==y) return true;
                if(!(a[x]>a[y] && b[y]>b[x] && a[y]>0 && b[x]>0)) return false;
                // Even a weak component can be resolved on empty support:
                // a common empty bin separates the two occupied centres.
                if(a[y]<Math.Sqrt(a[x]) || b[x]<Math.Sqrt(b[y]))
                {
                    bool separated=false;
                    for(int i=Math.Min(x,y)+1;i<Math.Max(x,y);i++)
                        if(a[i]==0 && b[i]==0) { separated=true; break; }
                    if(!separated) return false;
                }
                // A translated narrow peak may cover both centres. Compare
                // the flanks at equal offsets, allowing a common rate change.
                // Allow one count of rounding on populated flanks. The
                // comparison radius also includes the distance travelled,
                // so it must not control this tolerance. Keep empty bins exact.
                int r=Math.Max(Math.Abs(y-x),Math.Max(p.Radius,q.Radius));
                if(Math.Min(x,y)<r || Math.Max(x,y)+r>=a.Length) return true;
                // Estimate each continuum from the flanks, excluding both
                // the maximum and the two endpoints (one can be the other line).
                // A remaining shoulder is evidence of two occupied components.
                double baseA=0, baseB=0;
                if(r>1)
                {
                    for(int i=1;i<r;i++)
                    {
                        baseA+=(double)a[x-i]+a[x+i];
                        baseB+=(double)b[y-i]+b[y+i];
                    }
                    baseA/=2*(r-1);
                    baseB/=2*(r-1);
                }
                double heightA=a[x]-baseA, heightB=b[y]-baseB;
                for(int i=-r;i<=r;i++)
                {
                    if(i==0) continue;
                    double u=a[x+i],v=b[y+i];
                    double raw=u*b[y]-v*a[x];
                    if(u==v || raw==0) continue;
                    if(u>0 && v>0 && Math.Abs(raw)<=Math.Max(a[x],b[y])) continue;
                    if(r==1 || heightA<=0 || heightB<=0) return true;
                    // Allow different additive offsets as well as peak scale.
                    // Keep changes of support exact on a zero continuum.
                    double residual=(u-baseA)*heightB-(v-baseB)*heightA;
                    if(residual==0) continue;
                    if(u==0 || v==0 || Math.Abs(residual)>Math.Max(heightA,heightB)) return true;
                }
                return false;
            }

            struct Vote
            {
                internal Peak From, To;
                internal double Transfer;
            }

            ShapeCheck Mixture(Window a, long[] counts, double shift, Vote[] votes, int index, int size, out int paired)
            {
                // As weight moves to the other member of a close pair, its
                // shoulder appears on the leading side in the reference,
                // then on the trailing side. During a ramp the line broadens.
                paired=0;
                double before=0, after=0, broadening=0;
                int fitted=0, shared=0;
                for(int i=index;i<index+size;i++)
                {
                    var p=votes[i].From;
                    var q=votes[i].To;
                    if(Math.Max(p.Radius,q.Radius)<4 && SharedBins(a.Spectrum,counts,p,q)) shared++;
                    if(Math.Abs(q.Center-p.Center)>1.5*p.Radius) continue;
                    if(!Profile(a.Spectrum,p,out double left,out double width)) continue;
                    before+=Math.Max(-4,Math.Min(4,left))*Math.Sign(shift);
                    fitted++;
                    if(!Profile(counts,q,out double right,out double width2)) continue;
                    after-=Math.Max(-4,Math.Min(4,right))*Math.Sign(shift);
                    broadening+=Math.Max(-0.3,Math.Min(0.3,width2/width-1));
                    paired++;
                }
                return ClassifyProfiles(fitted,paired,shared,before,after,broadening);
            }

            static ShapeCheck ClassifyProfiles(int fitted,int paired,int shared,double before,double after,double broadening)
            {
                if(shared>=2) return ShapeCheck.Mixed;
                if(fitted<2) return ShapeCheck.Unresolved;
                double leading=before/Math.Sqrt(fitted);
                if(paired>=2)
                {
                    double trailing=after/Math.Sqrt(paired);
                    if(leading>1.5 && broadening>0.09*paired) return ShapeCheck.Mixed;
                    if(leading>1 && trailing>1 && leading+trailing>4.6) return ShapeCheck.Mixed;
                    // A persistent tail on the same side is compatible with
                    // a translating asymmetric peak.
                    if(trailing < -2 && broadening<0.06*paired) return ShapeCheck.Clear;
                    // A leading shoulder alone does not establish a change of
                    // composition. Retain the candidate, explicitly tentative,
                    // if all fitted profiles are paired, the aggregate tail
                    // stays on the same side and the peaks do not widen overall.
                    if(leading>3.2 && shared==0 && paired==fitted && trailing<0 && broadening<=0)
                        return ShapeCheck.Asymmetric;
                }
                return leading>3.2 ? ShapeCheck.Mixed : paired>=2 ? ShapeCheck.Clear : ShapeCheck.Unresolved;
            }

            // Weak peaks need independent evidence of redistribution between
            // two disjoint bands. Condition on the counts in both bands so
            // that a common rate change contributes no evidence.
            static double Transfer(Window a,long[] counts,Peak p,Peak q)
            {
                int x=(int)Math.Round(p.Center), y=(int)Math.Round(q.Center);
                int r=Math.Min((Math.Abs(y-x)-1)/2,Math.Min(p.Radius,q.Radius)*2/3);
                if(r<2 || r<Math.Max(p.Radius,q.Radius)/3) return 0;
                double ax=0,ay=0,bx=0,by=0;
                for(int i=-r;i<=r;i++)
                {
                    ax+=a.Spectrum[x+i]; ay+=a.Spectrum[y+i];
                    bx+=counts[x+i]; by+=counts[y+i];
                }
                if(!(ax>ay && by>bx)) return 0;
                return Gain(ax,bx,ax+ay,bx+by)+Gain(ay,by,ax+ay,bx+by);
            }

            void Compare(Window a, Window b, Track track, bool borrowed, bool weak)
            {
                var counts=track.Counts;
                var votes=new double[a.Lines.Count];
                var matches=new Vote[a.Lines.Count];
                int count=0;
                int stable=0, matched=0;
                foreach(var p in a.Lines)
                {
                    var q=Nearest(b.Lines,p);
                    if(q==null || Nearest(a.Lines,q)!=p ||
                        Math.Max(p.Radius,q.Radius)>2.5*Math.Min(p.Radius,q.Radius)) continue;
                    double origin=Position(p.Center);
                    if(!(origin>0)) continue;
                    double shift=100*(Position(q.Center)-origin)/origin;
                    double uncertainty=Math.Sqrt(p.Error*p.Error+q.Error*q.Error);
                    double delta=Math.Abs(q.Center-p.Center);
                    if(Math.Abs(shift)>14) continue;
                    // A comparison is possible even below the reporting threshold.
                    matched++;
                    if(delta<=2*uncertainty || Math.Abs(shift)<0.35) { stable++; continue; }
                    double transfer=weak ? Transfer(a,counts,p,q) : 0;
                    bool needsTransfer=q.Score<6 || delta<4*uncertainty;
                    if(needsTransfer && (transfer<16 || delta<2.5*uncertainty)) continue;
                    if(delta<0.12*Math.Max(p.Radius,q.Radius) || Math.Abs(shift)<0.7) continue;
                    votes[count]=shift;
                    matches[count]=new Vote { From=p, To=q, Transfer=needsTransfer ? -transfer : transfer };
                    count++;
                }
                if(matched>=2) result.ShiftCompared=true;
                // Pool only the first undisturbed windows for the reference
                // profile. Neither peak positions nor event exposure changes.
                if(!borrowed && a.QuietWindows<6)
                {
                    if(count==0 && stable>=Math.Max(2,a.Lines.Count/2))
                    {
                        a.Pool(b,counts);
                    }
                    else a.QuietWindows=6;
                }
                if(count<2) return;
                Array.Sort(votes,matches,0,count);
                int best=0, index=0;
                for(int i=0;i<count;i++)
                {
                    int j=i+1;
                    while(j<count && Math.Sign(votes[j])==Math.Sign(votes[i]) &&
                        votes[j]-votes[i]<=Math.Max(GroupingFloor,0.25*Math.Min(Math.Abs(votes[i]),Math.Abs(votes[j])))) j++;
                    if(j-i>best) { best=j-i; index=i; }
                }
                if(best<2 || best<=stable || best*2<=count) return;
                if(weak)
                {
                    // Negative entries identify votes requiring an extra
                    // transfer test. Consider only peaks in the winning group.
                    double first=0, second=0;
                    bool needed=false;
                    for(int k=index;k<index+best;k++)
                    {
                        if(matches[k].Transfer<0) needed=true;
                        double value=Math.Abs(matches[k].Transfer);
                        if(value>first) { second=first; first=value; }
                        else if(value>second) second=value;
                    }
                    if(needed && (second<16 || first+second<64)) return;
                }
                double median=(votes[index+(best-1)/2]+votes[index+best/2])/2;
                var shape=Mixture(a,counts,median,matches,index,best,out int pairs);
                // Near zero, a brief redistribution within unresolved peaks
                // can mimic agreement: the tolerance bands around a stationary
                // and a moving group overlap up to twice the grouping tolerance.
                // Only in this ambiguous region require two fast displacements
                // of at least one initial profile sigma. Wider shifts should
                // not be lost solely because the peaks themselves are broad.
                bool ambiguous=pairs<2 && track.Duration<300 && Math.Abs(median)<=2*GroupingFloor;
                int separated=0;
                if(ambiguous)
                {
                    for(int k=index;k<index+best;k++)
                    {
                        var p=matches[k].From;
                        var q=matches[k].To;
                        if(Math.Abs(q.Center-p.Center)>=Math.Min(p.Radius,q.Radius)/2.5) separated++;
                    }
                }
                if(shape==ShapeCheck.Mixed || shape==ShapeCheck.Unresolved && stable>0)
                {
                    track.Mixtures.Add(new Hit { First=b.First,Last=b.Last,BeforeFirst=a.First,
                        BeforeLast=a.Last,ShiftPercent=median });
                    return;
                }
                // Missing support is not evidence of a mixture. Do not veto
                // an independently measured shift on a different time scale.
                if(ambiguous && separated<2) return;
                candidates.Add(new Hit { First=b.First,Last=b.Last,Start=b.Start,End=b.End,
                    Exposure=b.Seconds,Observed=b.Total,Expected=a.Total*b.Seconds/a.Seconds,
                    BeforeFirst=a.First,BeforeLast=a.Last,ReferenceSeconds=a.Seconds,ReferenceCounts=a.Total,
                    SearchLeft=a.First,SearchRight=b.Last,Score=double.NaN,ShiftOnly=true,SpectrumShift=true,
                    ShiftLines=best,ShiftPercent=median,ShiftEnergy=axis!=null,
                    AsymmetricShift=shape==ShapeCheck.Asymmetric,
                    StableLines=stable,ProfilePairs=pairs,ProfileRows=a.ProfileRows });
            }

            const double GroupingFloor=0.65; // Percentage points.
            static bool Consistent(double x,double y)
            {
                return Math.Sign(x)==Math.Sign(y) &&
                    Math.Abs(x-y)<=Math.Max(GroupingFloor,0.25*Math.Min(Math.Abs(x),Math.Abs(y)));
            }

            // A new reference may already contain a measured shift. Keep
            // the original reference only if at least two of its lines in
            // the aggregate agree with the motion seen inside that window.
            Window InitialReference(Window w)
            {
                foreach(var t in fast)
                {
                    var early=t.Reference;
                    if(early==null || early.First!=w.First || early.Last>=w.Last) continue;
                    foreach(var h in candidates)
                    {
                        token.ThrowIfCancellationRequested();
                        if(h.BeforeFirst!=early.First || h.BeforeLast!=early.Last ||
                            h.First<=early.Last || h.Last>w.Last || WithinMixture(h)) continue;
                        int moving=0;
                        foreach(var p in early.Lines)
                        {
                            var q=Nearest(w.Lines,p);
                            if(q==null || Nearest(early.Lines,q)!=p) continue;
                            double origin=Position(p.Center);
                            if(!(origin>0) || !Consistent(h.ShiftPercent,100*(Position(q.Center)/origin-1))) continue;
                            if(++moving>=2) return early;
                        }
                    }
                }
                return null;
            }

            // A long first window can average two different line ratios.
            // Require two disjoint observations against the same earlier
            // reference. Reuse that reference for both directions, including
            // the apparent reverse motion when the original ratio returns.
            Window EarlierReference(Window w)
            {
                var early=tracks[0].Reference;
                if(early==null || early.First!=w.First || early.Last>=w.Last) return null;
                foreach(var scale in scales)
                {
                    bool positive=false, negative=false;
                    foreach(var m in scale.Mixtures)
                    {
                        token.ThrowIfCancellationRequested();
                        if(m.BeforeFirst!=early.First || m.BeforeLast!=early.Last ||
                            m.First<=early.Last || m.Last>w.Last) continue;
                        if(m.ShiftPercent>0 ? positive : negative) return early;
                        if(m.ShiftPercent>0) positive=true; else negative=true;
                    }
                }
                return null;
            }

            void Finish(Track t)
            {
                var w=t.Current;
                if(w==null) return;
                w.Lines=Locate(t.Counts,prefix,1,t.Counts.Length-2,1,Math.Max(1,t.Counts.Length/16),6,token);
                if(w.Lines.Count>=2)
                {
                    if(t.Reference==null)
                    {
                        t.Reference=EarlierReference(w) ?? InitialReference(w);
                        t.Borrowed=t.Reference!=null;
                        if(t.Reference==null)
                        {
                            w.Seed(t.Counts);
                            t.Reference=w;
                        }
                    }
                    else Compare(t.Reference,w,t,t.Borrowed,false);
                }
                Array.Clear(t.Counts,0,t.Counts.Length);
                t.Current=null;
            }

            void FinishFast(Track t)
            {
                var w=t.Current;
                if(w==null) return;
                var reference=tracks[0].Reference;
                bool weak=t.Duration>30;
                if(weak && reference!=null && reference.Lines.Count<4)
                    for(int i=1;i<tracks.Length;i++)
                    {
                        var longer=tracks[i].Reference;
                        if(longer!=null && longer.Last<w.First && longer.First==reference.First)
                            reference=longer;
                    }
                // Bootstrap from a local reference until a longer one is available.
                if(reference==null || reference.Last>=w.First) reference=t.Reference;
                if(reference!=null && reference.ProfileLast>=w.First) reference=reference.PreviousProfile;
                bool usable=w.Seconds>=0.75*t.Duration ||
                    !weak && w.First==w.Last && w.Seconds>=t.Duration/2;
                if(reference==null && usable)
                {
                    w.Lines=Locate(t.Counts,prefix,1,t.Counts.Length-2,1,Math.Max(1,t.Counts.Length/16),6,token);
                    if(w.Lines.Count>=2)
                    {
                        t.Reference=InitialReference(w);
                        if(t.Reference==null) { w.Seed(t.Counts); t.Reference=w; }
                    }
                }
                else if(reference!=null && reference.ProfileLast<w.First && usable)
                {
                    // Preserve strong matches. If a short window has no decision,
                    // try the same two-line transfer test as at 120 seconds.
                    int found=candidates.Count, veto=t.Mixtures.Count;
                    w.Lines=Locate(t.Counts,prefix,1,t.Counts.Length-2,1,Math.Max(1,t.Counts.Length/16),3.7,token);
                    if(!weak)
                    {
                        var all=w.Lines;
                        w.Lines=all.FindAll(p=>p.Score>=6);
                        if(w.Lines.Count>=2) Compare(reference,w,t,true,false);
                        w.Lines=all;
                    }
                    if(w.Lines.Count>=2 && candidates.Count==found && t.Mixtures.Count==veto)
                        Compare(reference,w,t,true,true);
                }
                Array.Clear(t.Counts,0,t.Counts.Length);
                t.Current=null;
            }

            internal void Observe(long row,DateTime start,DateTime end,double seconds, double total,
                int[] bins,uint[] wide)
            {
                pendingSeconds+=seconds;
                if(pendingSeconds>=tracks[tracks.Length-1].Duration)
                {
                    Drain(row);
                    pendingSeconds=0;
                }
                foreach(var track in fast)
                {
                    if(track.Current!=null && track.Current.Seconds+seconds>track.Duration) FinishFast(track);
                    // Keep consecutive indivisible rows on the same track,
                    // even when their durations straddle the 120 s boundary.
                    // Large windows are built independently below.
                    bool single=track==fast[0] && seconds>=track.Duration/2 && seconds<=tracks[tracks.Length-1].Duration;
                    if(single && track.Current!=null) FinishFast(track);
                    if(!single && seconds>track.Duration) { track.Reference=null; continue; }
                    Append(track,row,start,end,seconds,total,bins,wide);
                    if(single || track.Current.Seconds>=track.Duration) FinishFast(track);
                }
                // Flush already propagated previous rows to every longer track.
                // A long row must enter each eligible track exactly once.
                var t=tracks[0];
                if(seconds>t.Duration)
                {
                    if(seconds>tracks[tracks.Length-1].Duration) { Break(); return; }
                    Flush();
                    foreach(var track in tracks)
                    {
                        if(seconds>track.Duration) { Finish(track); track.Reference=null; continue; }
                        if(track.Current!=null && track.Current.Seconds+seconds>track.Duration) Finish(track);
                        Append(track,row,start,end,seconds,total,bins,wide);
                        if(track.Current.Seconds>=track.Duration) Finish(track);
                    }
                    return;
                }
                if(t.Current!=null && t.Current.Seconds+seconds>t.Duration) Flush();
                Append(t,row,start,end,seconds,total,bins,wide);
                if(t.Current.Seconds>=t.Duration) Flush();
            }

            static void Append(Track t,long row,DateTime start,DateTime end,double seconds,double total,
                int[] bins,uint[] wide)
            {
                var w=t.Current ?? (t.Current=new Window { First=row,Start=start });
                w.Last=row; w.End=end; w.Seconds+=seconds; w.Total+=total;
                if(wide==null) for(int i=0;i<bins.Length;i++) t.Counts[i]+=bins[i];
                else for(int i=0;i<t.Counts.Length;i++) t.Counts[i]+=wide[i];
            }

            void Flush()
            {
                var w=tracks[0].Current;
                if(w==null) return;
                for(int j=1;j<tracks.Length;j++)
                {
                    var t=tracks[j];
                    if(t.Current!=null && t.Current.Seconds+w.Seconds>t.Duration) Finish(t);
                    var v=t.Current ?? (t.Current=new Window { First=w.First,Start=w.Start });
                    v.Last=w.Last; v.End=w.End; v.Seconds+=w.Seconds; v.Total+=w.Total;
                    for(int i=0;i<t.Counts.Length;i++) t.Counts[i]+=tracks[0].Counts[i];
                    if(v.Seconds>=t.Duration) Finish(t);
                }
                Finish(tracks[0]);
            }

            bool WithinMixture(Hit h)
            {
                // A shorter spectrum may not resolve the shoulders. Require
                // full containment, the same reference and compatible motion.
                foreach(var scale in scales)
                {
                    // Windows at each individual scale are disjoint.
                    var list=scale.Mixtures;
                    int lo=0, hi=list.Count;
                    while(lo<hi)
                    {
                        int mid=lo+(hi-lo)/2;
                        if(list[mid].Last<h.Last) lo=mid+1; else hi=mid;
                    }
                    if(lo==list.Count) continue;
                    var m=list[lo];
                    if(m.First<=h.First && m.BeforeFirst==h.BeforeFirst && m.BeforeLast==h.BeforeLast &&
                        Consistent(m.ShiftPercent,h.ShiftPercent)) return true;
                }
                return false;
            }

            // Keep a measured envelope when compatible shorter observations
            // span both halves. Nested measurements are evidence, not extra
            // counts or exposure. Never join opposite directions or parts.
            static void Cover(List<Hit> accepted,int start,Hit enclosing)
            {
                int end=start, agreeing=0;
                long middle=enclosing.First+(enclosing.Last-enclosing.First)/2;
                bool left=false, right=false;
                while(end<accepted.Count && accepted[end].First<=enclosing.Last)
                {
                    var h=accepted[end++];
                    if(h.First<enclosing.First || h.Last>enclosing.Last ||
                        Math.Sign(h.ShiftPercent)!=Math.Sign(enclosing.ShiftPercent)) return;
                    // Compare the measured interval, not its most displaced child.
                    var measured=h.ShiftWindows==null ? h : h.ShiftWindows[0];
                    if(!Consistent(measured.ShiftPercent,enclosing.ShiftPercent)) continue;
                    agreeing++;
                    if(h.First<=middle) left=true;
                    if(h.Last>middle) right=true;
                }
                if(!left || !right || agreeing<2 || 2*agreeing<=end-start) return;
                var episode=enclosing.NewEpisode();
                for(int i=start;i<end;i++) IncludeEvidence(episode,accepted[i]);
                accepted.RemoveRange(start,end-start);
                episode.ShiftEnvelope=enclosing;
                accepted.Insert(start,episode);
            }

            static void IncludeEvidence(Hit episode,Hit h)
            {
                if(h.ShiftWindows==null) episode.ShiftWindows.Add(h);
                else episode.ShiftWindows.AddRange(h.ShiftWindows);
                var peak=h.ShiftSource ?? h;
                if(Math.Abs(peak.ShiftPercent)>Math.Abs(episode.ShiftPercent)) Attribute(episode,peak);
            }

            internal void Break()
            {
                token.ThrowIfCancellationRequested();
                foreach(var t in fast) { FinishFast(t); t.Reference=null; }
                Flush();
                foreach(var t in tracks) { Finish(t); t.Reference=null; }
                Drain(long.MaxValue);
                pendingSeconds=0;
            }

            // Resolve at most a few hours of candidates at a time. Keep any
            // interval that could still be covered by an unfinished window.
            void Drain(long boundary)
            {
                token.ThrowIfCancellationRequested();
                foreach(var scale in scales)
                    if(scale.Current!=null) boundary=Math.Min(boundary,scale.Current.First);
                long cutoff=boundary;
                foreach(var h in candidates) if(h.Last>=boundary) cutoff=Math.Min(cutoff,h.First);
                // Prefer the shortest supported windows. Do not count the same
                // displacement a second time at a coarser time scale.
                candidates.Sort((a,b)=>a.Exposure==b.Exposure ? a.First.CompareTo(b.First) : a.Exposure.CompareTo(b.Exposure));
                var accepted=new List<Hit>();
                foreach(var h in candidates)
                {
                    token.ThrowIfCancellationRequested();
                    if(WithinMixture(h)) continue;
                    int lo=0, hi=accepted.Count;
                    while(lo<hi)
                    {
                        int mid=lo+(hi-lo)/2;
                        if(accepted[mid].Last<h.First) lo=mid+1; else hi=mid;
                    }
                    if(lo<accepted.Count && accepted[lo].First<=h.Last)
                    {
                        Cover(accepted,lo,h);
                        continue;
                    }
                    accepted.Insert(lo,h);
                }
                long through=-1;
                foreach(var h in accepted)
                {
                    token.ThrowIfCancellationRequested();
                    if(h.Last>=cutoff) break;
                    AddWindow(h);
                    through=h.Last;
                }
                candidates.RemoveAll(h=>h.Last<cutoff || h.First<=through);
                foreach(var scale in scales) scale.Mixtures.RemoveAll(h=>h.Last<cutoff);
            }

            static void Attribute(Hit target,Hit source)
            {
                target.SpectrumShift=true;
                target.ShiftSource=source;
                target.ShiftEnvelope=null;
                target.AsymmetricShift=source.AsymmetricShift;
                target.ShiftLines=source.ShiftLines;
                target.ShiftPercent=source.ShiftPercent;
                target.ShiftEnergy=source.ShiftEnergy;
                target.ProfileRows=source.ProfileRows;
                target.ProfilePairs=source.ProfilePairs;
                target.StableLines=source.StableLines;
            }

            void AddWindow(Hit h)
            {
                var shifts=result.Shifts;
                int last=shifts.Count-1;
                var previous=last<0 ? null : shifts[last];
                if(previous==null || previous.Last+1!=h.First ||
                    previous.BeforeFirst!=h.BeforeFirst || previous.BeforeLast!=h.BeforeLast ||
                    previous.ShiftEnergy!=h.ShiftEnergy || !Consistent(previous.ShiftPercent,h.ShiftPercent))
                {
                    shifts.Add(h);
                    return;
                }
                if(previous.ShiftWindows==null) shifts[last]=previous=previous.NewEpisode();
                IncludeEvidence(previous,h);
                // An appended measurement extends beyond the old envelope.
                previous.ShiftEnvelope=null;
                previous.Last=previous.SearchRight=h.Last;
                previous.End=h.End;
                previous.Exposure+=h.Exposure;
                previous.Observed+=h.Observed;
                previous.Expected+=h.Expected;
            }

            static int FirstOverlap(List<Hit> sorted,long first)
            {
                int lo=0, hi=sorted.Count;
                while(lo<hi)
                {
                    int mid=lo+(hi-lo)/2;
                    if(sorted[mid].Last<first) lo=mid+1; else hi=mid;
                }
                return lo;
            }

            void Match(Hit h,List<Hit> windows)
            {
                for(int i=FirstOverlap(windows,h.First);i<windows.Count && windows[i].First<=h.Last;i++)
                {
                    token.ThrowIfCancellationRequested();
                    var episode=windows[i];
                    var peak=episode.ShiftSource ?? episode;
                    if(h.SpectrumShift && Math.Abs(h.ShiftPercent)>=Math.Abs(peak.ShiftPercent)) continue;
                    // Use the cached maximum only if its actual window
                    // intersects the hit, never just its extended episode.
                    if(peak.Last>=h.First && peak.First<=h.Last)
                    {
                        Attribute(h,peak);
                        if(h.First==episode.First && h.Last==episode.Last)
                            h.ShiftEnvelope=episode.ShiftEnvelope;
                    }
                    else if(episode.ShiftWindows!=null)
                    {
                        // Nested windows overlap. Only the episode list is disjoint.
                        foreach(var w in episode.ShiftWindows)
                        {
                            token.ThrowIfCancellationRequested();
                            if(w.First<=h.Last && w.Last>=h.First &&
                                (!h.SpectrumShift || Math.Abs(w.ShiftPercent)>Math.Abs(h.ShiftPercent))) Attribute(h,w);
                        }
                    }
                }
            }

            internal void Mark(List<Hit> hits)
            {
                foreach(var h in hits)
                {
                    token.ThrowIfCancellationRequested();
                    Match(h,result.Shifts);
                }
            }
        }

        sealed class Candidate
        {
            public int A, B, Lo, Hi, Left, Right;
            public double Score, Observed, Expected;
            public bool Shape;
            public double ReferenceCounts, ReferenceTime, Seconds;
            public List<Evidence> Support = new List<Evidence>();
        }

        // Twice the Poisson log likelihood gain of two rates over one pooled
        // rate. Both exposures are finite, including for an empty reference.
        static double Gain(double x, double y, double t, double u)
        {
            if (x + y <= 0 || t <= 0 || u <= 0) return 0;
            double pooled = (x + y) / (t + u);
            double sum = x > 0 ? x * Math.Log(x / (pooled * t)) : 0;
            if (y > 0) sum += y * Math.Log(y / (pooled * u));
            return Math.Max(0, 2 * sum);
        }

        static Anchor PeakAnchor(List<Block> b, int begin, int end, int peakLoForAnchor, int peakHiForAnchor)
        {
            var anchor = new Anchor
            {
                First = b[begin].First, Last = b[end - 1].Last
            };
            if (b[begin].PeakBins != null)
            {

                var v = new double[64];
                for (int q = begin; q < end; q++)
                    if (b[q].PeakBins != null)
                        for (int j = 0; j < 64; j++) v[j] += b[q].PeakBins[j];
                var smooth = new double[64];
                for (int j = 1; j < 63; j++) smooth[j] = (v[j - 1] + v[j] + v[j + 1]) / 3;
                v = smooth;
                int m = 5;
                for (int j = 6; j <= 58; j++) if (v[j] > v[m]) m = j;
                if (v[m] > v[m - 1] && v[m] >= v[m + 1])
                {
                    double baseline = (v[m - 4] + v[m + 4]) / 2;
                    double prominence = v[m] - baseline;
                    for (int j = 5; j < 59; j++)
                    {
                        if (Math.Abs(j - m) < 6 || v[j] < v[j - 1] || v[j] < v[j + 1]) continue;
                        double floor = (v[j - 4] + v[j + 4]) / 2;
                        double valley = double.MaxValue;
                        for (int k = Math.Min(j, m); k <= Math.Max(j, m); k++) valley = Math.Min(valley, v[k]);
                        if (v[j] - floor > 3 * Math.Sqrt(Math.Max(1, (v[j] + floor) / 3)) &&
                            valley < 0.8 * Math.Min(v[j], v[m])) anchor.Split = true;
                    }
                    if (prominence > 3 * Math.Sqrt(Math.Max(1, (v[m] + baseline) / 3)))
                    {
                        double weight = 0, firstMoment = 0, second = 0;
                        for (int j = m - 3; j <= m + 3; j++)
                        {
                            double bg = v[m - 4] + (v[m + 4] - v[m - 4]) * (j - m + 4) / 8;
                            double w = Math.Max(0, v[j] - bg);
                            weight += w; firstMoment += w * (j + 0.5); second += w * (j + 0.5) * (j + 0.5);
                        }
                        if (weight > 0)
                        {
                            double scale = (peakHiForAnchor - peakLoForAnchor + 1.0) / 64;
                            anchor.Center = peakLoForAnchor - 0.5 + firstMoment / weight * scale;
                            anchor.Fwhm = 2.355 * Math.Sqrt(Math.Max(0, second / weight - Math.Pow(firstMoment / weight, 2))) * scale;
                        }
                    }
                }
            }
            return anchor;
        }

        static void Analyze(List<Block> b, int begin, int end, Result r, int low, int high,
            int groups, int channels, int peakLoForAnchor, int peakHiForAnchor, CancellationToken token)
        {
            int n = end - begin;
            if (n <= 0) return;
            r.Segments++;
            r.Parts.Add(new Segment { First = b[begin].First, Last = b[end - 1].Last });
            var localAnchors = new Anchor[n];
            for (int i = begin; i < end; i++)
            {
                var block = b[i];
                var anchor = PeakAnchor(b, Math.Max(begin,i-2), Math.Min(end,i+3), peakLoForAnchor, peakHiForAnchor);
                block.Part = r.Segments - 1;
                block.Center = anchor.Center;
                block.Fwhm = anchor.Fwhm;
                if (r.Blocks.Count < 16384) r.Blocks.Add(block);
                else r.Limited = true;
                localAnchors[i - begin] = anchor;
                if (r.Anchors.Count < 16384) r.Anchors.Add(anchor); else r.Limited = true;
            }
            for (int i=begin;i<end;i++) b[i].PeakBins=null;
            if (n < 3) return;
            int dims = b[begin].Counts.Length;
            var sums = new double[n + 1, dims];
            var seconds = new double[n + 1];
            for (int i = 0; i < n; i++)
            {
                token.ThrowIfCancellationRequested();
                seconds[i + 1] = seconds[i] + b[begin + i].Seconds;
                for (int c = 0; c < dims; c++) sums[i + 1, c] = sums[i, c] + b[begin + i].Counts[c];
            }
            var candidates = new List<Candidate>();
            void Compare(int a, int z, int l, int h)
            {
                double duration = seconds[z] - seconds[a];
                double refTime = seconds[a] - seconds[l] + seconds[h] - seconds[z];
                if (duration <= 0 || refTime <= 0) return;
                double total = sums[z, groups] - sums[a, groups];
                double refTotal = sums[a, groups] - sums[l, groups] + sums[h, groups] - sums[z, groups];
                double best = 0, obs = 0, exp = 0;
                int lo = -1, hi = -1;
                bool byShape = false;
                double refCounts = 0;
                // Search complete spectrum, contiguous groups and optional exact ROI.
                for (int band = -1; band < dims - 1; band++)
                {
                    int c = band < 0 ? groups : band >= groups ? band + 1 : band;
                    double x = sums[z, c] - sums[a, c];
                    double y = sums[a, c] - sums[l, c] + sums[h, c] - sums[z, c];
                    double expected = y * duration / refTime;
                    double score = Gain(x, y, duration, refTime);
                    bool shape = false;
                    r.Tests++;
                    // Shape comparison conditions on total counts, removing rate changes.
                    if (band >= 0 && band < groups && total > 0 && refTotal > 0)
                    {
                        double shapeExpected = total * y / refTotal;
                        double shapeScore = Gain(x, y, total, refTotal);
                        r.Tests++;
                        if (shapeScore > score) { score = shapeScore; expected = shapeExpected; shape = true; }
                    }
                    if (score <= best) continue;
                    best = score; byShape = shape; obs = x; exp = expected; refCounts = y;
                    if (band == -1) { lo = -1; hi = -1; }
                    else if (band >= groups) { lo = r.Bands[band - groups].Low; hi = r.Bands[band - groups].High; }
                    else
                    {
                        lo = (int)Math.Ceiling((double)band * channels / groups);
                        hi = Math.Min(channels - 1, (int)Math.Ceiling((double)(band + 1) * channels / groups) - 1);
                    }
                }
                // Screening threshold only, not a significance claim.
                if (best >= r.Settings.Threshold * r.Settings.Threshold)
                    candidates.Add(new Candidate { A = a, B = z - 1, Lo = lo, Hi = hi, Left = l, Right = h - 1, Score = Math.Sqrt(best), Shape = byShape, Observed = obs, Expected = exp, ReferenceCounts = refCounts, ReferenceTime = refTime, Seconds = duration });
            }

            // Include one-sided transitions without a return to the previous level.
            for (int width = 1; width <= n / 2; width *= 2)
            {
                for (int a = width; a + width <= n; a += Math.Max(1, width / 2))
                {
                    token.ThrowIfCancellationRequested();
                    Compare(a, a + width, a - width, a + width);
                }
            }

            // Dyadic windows cover short bursts and persistent changes.
            for (int width = 1; width <= n / 3; width *= 2)
            {
                for (int a = width; a + 2 * width <= n; a += Math.Max(1, width / 2))
                {
                    token.ThrowIfCancellationRequested();
                    Compare(a, a + width, a - width, a + 2 * width);
                }
                if (width > n / 4) break;
            }

            if (r.Settings.Extended)
                TimedWindows(seconds, Compare, token);

            // Greedy archive partition, on the twice-log-likelihood scale.
            int bands = Math.Min(32, groups);
            var coarse = new double[n + 1, bands];
            for (int i = 1; i <= n; i++)
                for (int j = 0; j < groups; j++)
                    coarse[i, j * bands / groups] += sums[i, j];
            var ranges = new List<Tuple<int, int>> { Tuple.Create(0, n) };
            for (int iteration = 0; iteration < 11; iteration++)
            {
                // The reference penalty 2K ln(n) is defined on log L, while Gain returns twice that scale.
                double bestGain = 4 * bands * Math.Log(n);
                int rangeIndex = -1, cut = -1;
                for (int ri = 0; ri < ranges.Count; ri++)
                {
                    int l = ranges[ri].Item1, h = ranges[ri].Item2;
                    double all = sums[h, groups] - sums[l, groups], time = seconds[h] - seconds[l];
                    if (all <= 0 || time <= 0) continue;
                    for (int k = l + 8; k <= h - 8; k++)
                    {
                        token.ThrowIfCancellationRequested();
                        double gain = 0;
                        for (int j = 0; j < bands; j++)
                            gain += Gain(coarse[k, j] - coarse[l, j], coarse[h, j] - coarse[k, j],
                                seconds[k] - seconds[l], seconds[h] - seconds[k]);
                        if (gain > bestGain) { bestGain = gain; rangeIndex = ri; cut = k; }
                    }
                }
                if (rangeIndex < 0) break;
                var old = ranges[rangeIndex];
                ranges[rangeIndex] = Tuple.Create(old.Item1, cut);
                ranges.Insert(rangeIndex + 1, Tuple.Create(cut, old.Item2));
            }
            if (ranges.Count > 1)
            {
                foreach (var range in ranges)
                {
                    int a = range.Item1, z = range.Item2;
                    r.Regimes.Add(new Segment { First = b[begin + a].First, Last = b[begin + z - 1].Last,
                        Rate = (sums[z, groups] - sums[a, groups]) / (seconds[z] - seconds[a]) });
                    Compare(a, z, Math.Max(0, 2 * a - z), Math.Min(n, 2 * z - a));
                }
            }
            candidates.Sort((x,y) => y.Score.CompareTo(x.Score));
            var merged = new List<Candidate>();
            // Keep the strongest window when scales overlap. Its counts and exposure
            // remain directly reproducible from the reported source rows.
            foreach (var c in candidates)
            {
                bool overlaps = false;
                foreach (var kept in merged)
                {
                    int gap = Math.Max(c.A - kept.B - 1, kept.A - c.B - 1);
                    int reach = Math.Max(c.B - c.A + 1, kept.B - kept.A + 1);
                    // Opposite-sign flanks arise when the stronger episode itself
                    // supplied the local background. Do not report those as new events.
                    bool sameBand = c.Lo == kept.Lo && c.Hi == kept.Hi;
                    bool sameDirection = (c.Observed >= c.Expected) == (kept.Observed >= kept.Expected);
                    bool contaminated = c.Left <= kept.B && c.Right >= kept.A;
                    if (gap < 0 || sameBand && (sameDirection ? gap <= reach : contaminated))
                    {
                        kept.Support.Add(Proof(b, begin, c));
                        overlaps = true; break;
                    }
                }
                if (!overlaps) merged.Add(c);
            }
            merged.Sort((x,y) => x.A.CompareTo(y.A));
            for (int i = 0; i < merged.Count; i++)
            {
                var c = merged[i];
                int left = i == 0 ? 0 : merged[i - 1].B + 1;
                int right = i + 1 == merged.Count ? n : merged[i + 1].A;
                int ba = Math.Max(left, c.A - (c.B - c.A + 1));
                int az = Math.Min(right, c.B + 1 + (c.B - c.A + 1));
                var hit = new Hit
                {
                    First = b[begin + c.A].First, Last = b[begin + c.B].Last,
                    Start = b[begin + c.A].Start, End = b[begin + c.B].End,
                    Low = c.Lo, High = c.Hi, Score = c.Observed < c.Expected ? -c.Score : c.Score,
                    Observed = c.Observed, Expected = c.Expected, Shape = c.Shape,
                    Exposure = c.Seconds, ReferenceSeconds = c.ReferenceTime, ReferenceCounts = c.ReferenceCounts,
                    SearchLeft = b[begin + c.Left].First, SearchRight = b[begin + c.Right].Last, Support = c.Support
                };
                Anchor target = null, reference = null;
                int middle = (c.A + c.B) / 2;
                for (int d = 0; d <= Math.Min(16, c.B - c.A + 2); d++)
                {
                    int x = middle - d, y = middle + d;
                    if (x >= c.A && localAnchors[x].First >= hit.First && localAnchors[x].Last <= hit.Last && !double.IsNaN(localAnchors[x].Center)) { target = localAnchors[x]; break; }
                    if (y <= c.B && localAnchors[y].First >= hit.First && localAnchors[y].Last <= hit.Last && !double.IsNaN(localAnchors[y].Center)) { target = localAnchors[y]; break; }
                }
                for (int d = 1; d <= 16; d++)
                {
                    int x = c.A - d, y = c.B + d;
                    if (x >= ba && localAnchors[x].First >= b[begin + ba].First && localAnchors[x].Last < hit.First && !double.IsNaN(localAnchors[x].Center)) { reference = localAnchors[x]; break; }
                    if (y < az && localAnchors[y].First > hit.Last && localAnchors[y].Last <= b[begin + az - 1].Last && !double.IsNaN(localAnchors[y].Center)) { reference = localAnchors[y]; break; }
                }
                hit.Drift = target != null && (target.Split || reference != null &&
                    Math.Abs(target.Center - reference.Center) > 0.5 * Math.Max(target.Fwhm, reference.Fwhm));
                if (ba < c.A) { hit.BeforeFirst = b[begin + ba].First; hit.BeforeLast = b[begin + c.A - 1].Last; }
                if (az > c.B + 1) { hit.AfterFirst = b[begin + c.B + 1].First; hit.AfterLast = b[begin + az - 1].Last; }
                r.Hits.Add(hit);
            }
        }
    }
}
