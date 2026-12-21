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
            internal bool InitialUnstable;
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
            internal int EventCount => Hits.Count + Rises.Count;
            internal List<WaterfallCpsOverview.Period> Periods;
        }
        internal sealed class Segment { public long First, Last; public double Rate; }
        internal sealed class Anchor { public long First, Last; public double Center = double.NaN, Fwhm = double.NaN; internal bool Split; }
        internal sealed class Hit
        {
            public long First, Last, BeforeFirst = -1, BeforeLast = -1, AfterFirst = -1, AfterLast = -1;
            public int Low = -1, High = -1;
            public bool Drift, Shape;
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
            result.Hits.Sort((a,b) => a.First.CompareTo(b.First));
            progress?.Invoke(100);
            return result;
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
