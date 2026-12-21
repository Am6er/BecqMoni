using System;
using System.Collections.Generic;
using System.Threading;

namespace BecquerelMonitor
{
    // Sustained increases of total CPS. The bin width is not a recurrence period.
    internal sealed class WaterfallCpsOverview
    {
        internal sealed class Period
        {
            internal long First, Last;
            internal DateTime Start, End;
            internal double Counts, Seconds;
            internal int Sessions, Hours;
            internal int FirstBin, EndBin;
            internal bool BreakBefore, SessionBefore;
            internal double Rate => Counts / Seconds;
        }

        internal sealed class Bin
        {
            internal long First, Last, Rows;
            internal DateTime Start, End;
            internal double Counts, Seconds;
            internal double Coverage;
            internal const int Parts = 12;
            internal readonly double[] PartCounts = new double[Parts], PartSeconds = new double[Parts];
            internal int Sessions;
            internal bool SessionBefore, BreakBefore;
            internal double Rate => Counts / Seconds;
        }

        private readonly Scale hourly = new Scale(1);
        private readonly Scale daily = new Scale(24);
        private readonly Scale weekly = new Scale(168);
        internal IReadOnlyList<Bin> ChartBins(int stepHours) =>
            (stepHours == 1 ? hourly : stepHours == 24 ? daily : weekly).bins;

        internal bool HourlyLimited => hourly.Limited;
        internal bool DailyLimited => daily.Limited;
        internal bool WeeklyLimited => weekly.Limited;
        internal bool Limited => HourlyLimited || DailyLimited || WeeklyLimited;
        internal bool Available => hourly.Available || daily.Available || weekly.Available;
        internal bool PoissonFallback => hourly.PoissonFallback || daily.PoissonFallback || weekly.PoissonFallback;
        // Coverage of the hourly periods returned by Finish.
        internal double OmittedSeconds => hourly.OmittedSeconds;
        internal long OmittedRows => hourly.OmittedRows;
        internal List<WaterfallSearch.Hit> Rises { get; private set; } = new List<WaterfallSearch.Hit>();

        internal void Add(long row, DateTime start, DateTime end, double seconds,
            double counts, bool sessionChange, bool hardBreak)
        {
            // Feed original rows to each scale, including rows beyond a finer scale's limit.
            hourly.Add(row, start, end, seconds, counts, sessionChange, hardBreak);
            daily.Add(row, start, end, seconds, counts, sessionChange, hardBreak);
            weekly.Add(row, start, end, seconds, counts, sessionChange, hardBreak);
        }

        internal List<Period> Finish(CancellationToken token)
        {
            var found = new List<WaterfallSearch.Hit>();
            var seen = new HashSet<Tuple<long, long>>();
            var periods = hourly.Finish(token);
            // Keep the finest resolution for identical source row ranges.
            Collect(periods, hourly, seen, found, token);
            Collect(daily.Finish(token), daily, seen, found, token);
            Collect(weekly.Finish(token), weekly, seen, found, token);
            found.Sort((a, b) => a.First != b.First ? a.First.CompareTo(b.First) : a.Last.CompareTo(b.Last));
            token.ThrowIfCancellationRequested();
            Rises = found;
            return periods;
        }

        private static void Collect(List<Period> periods, Scale scale, HashSet<Tuple<long, long>> seen,
            List<WaterfallSearch.Hit> found, CancellationToken token)
        {
            int stepHours = scale.StepHours;
            int i = 1, previousEnd = 0;
            while (i < periods.Count)
            {
                token.ThrowIfCancellationRequested();
                Period reference = periods[i - 1], start = periods[i];
                if (reference.FirstBin < previousEnd && previousEnd < start.FirstBin)
                    reference = scale.Summary(previousEnd, start.FirstBin);
                if (start.BreakBefore || reference.Hours < 2 * stepHours || start.Rate <= reference.Rate)
                {
                    i++;
                    continue;
                }
                // Short peaks may precede the first sustained plateau above the reference.
                int onset = i;
                bool hasPlateau = false;
                double counts = 0, seconds = 0;
                int hours = 0, restarts = 0;
                do
                {
                    Period level = periods[i++];
                    counts += level.Counts;
                    seconds += level.Seconds;
                    hours += level.Hours;
                    if (level.Hours >= 2 * stepHours) hasPlateau = true;
                    restarts += level.Sessions + (level.SessionBefore ? 1 : 0);
                } while (i < periods.Count && !periods[i].BreakBefore &&
                    (periods[i].Rate > periods[i - 1].Rate ||
                     (periods[i].Rate > reference.Rate && (!hasPlateau ||
                        // Retain a falling shoulder only when a further drop is observed.
                        // Leave a local minimum as the reference for the next rise.
                        (i + 1 < periods.Count && !periods[i + 1].BreakBefore &&
                         periods[i + 1].Rate < periods[i].Rate)))));

                Period end = periods[i - 1];
                if (hours < 2 * stepHours || !scale.Sustained(start.FirstBin, end.EndBin, reference.Rate))
                {
                    // A train of short pulses can precede an independent sustained step.
                    i = onset + 1;
                    continue;
                }
                int a = start.FirstBin, b = end.EndBin;
                int left = scale.Shoulder(a, 1, a - reference.FirstBin, b - a);
                int right = i < periods.Count && !periods[i].BreakBefore && periods[i].Rate < end.Rate
                    ? scale.Shoulder(b, -1, periods[i].EndBin - b, b - a) : 0;
                if (left + right > 0)
                {
                    Period background = scale.Summary(reference.FirstBin, a - left);
                    Period wave = scale.Summary(a - left, b + right);
                    // Persistence is required in the original core. Near the
                    // endpoints a smooth signal can be below this threshold.
                    if (wave.Rate > background.Rate && scale.Sustained(a, b, background.Rate))
                    {
                        reference = background;
                        start = end = wave;
                        counts = wave.Counts;
                        seconds = wave.Seconds;
                        restarts = wave.Sessions + (wave.SessionBefore ? 1 : 0);
                    }
                }
                // Re-evaluate both tails against their own background.
                // Do not change the segmentation used to detect the next rise.
                previousEnd = end.EndBin;
                int first = start.FirstBin, last = end.EndBin;
                int low = first - reference.FirstBin;
                int high = i < periods.Count && !periods[i].BreakBefore ? periods[i].EndBin - last : 0;
                int trimLeft = scale.Trim(first, 1, low, last - first, reference.Rate);
                int trimRight = scale.Trim(last, -1, high, last - first, reference.Rate);
                // A neighbouring raised sample on a rising slope can reveal a
                // truncated onset. Keep two bins for the reference either way.
                int extraLeft = scale.Continuation(first, 1, low, last - first);
                int extraRight = i + 1 < periods.Count && !periods[i + 1].BreakBefore ? 0 :
                    scale.Continuation(last, -1, high, last - first);
                // Conflicting requests cancel rather than reversing the direction.
                if (trimLeft > 0 && extraLeft > 0) trimLeft = extraLeft = 0;
                if (trimRight > 0 && extraRight > 0) trimRight = extraRight = 0;
                int removed = trimLeft + trimRight;
                if (removed <= (last - first) / 2 && removed + extraLeft + extraRight > 0)
                {
                    Period background = scale.Summary(reference.FirstBin, first + trimLeft - extraLeft);
                    Period wave = scale.Summary(first + trimLeft - extraLeft, last - trimRight + extraRight);
                    bool evidence = wave.Rate > background.Rate &&
                        scale.Sustained(Math.Max(a, wave.FirstBin), Math.Min(b, wave.EndBin), background.Rate);
                    if (removed == 0 ? evidence : CanTrim(first, last, trimLeft, trimRight, evidence))
                    {
                        reference = background;
                        start = end = wave;
                        counts = wave.Counts;
                        seconds = wave.Seconds;
                        restarts = wave.Sessions + (wave.SessionBefore ? 1 : 0);
                    }
                }
                if (!seen.Add(Tuple.Create(start.First, end.Last))) continue;
                found.Add(new WaterfallSearch.Hit
                {
                    First = start.First, Last = end.Last, Start = start.Start, End = end.End,
                    Observed = counts, Exposure = seconds, Expected = reference.Rate * seconds,
                    ReferenceCounts = reference.Counts, ReferenceSeconds = reference.Seconds,
                    SearchLeft = reference.First, SearchRight = end.Last,
                    StepHours = stepHours, Restarts = restarts
                });
            }
        }

        // One step in coordinates pointing from the reference towards the peak.
        // The falling side uses the same rule with reversed bin indices.
        internal static int ExtendLeft(int baseline, int first, int end, bool gap, bool raised)
        {
            if (baseline >= 0 && baseline < first && first < end && !gap && raised &&
                first - baseline >= 3) return first - 1;
            return first;
        }

        internal static bool CanTrim(int first, int end, int left, int right, bool evidence)
        {
            if (first < 0 || first >= end) return false;
            long removed = (long)left + right;
            return left >= 0 && right >= 0 && removed > 0 && removed <= (end - first) / 2 && evidence;
        }

        private sealed class Scale
        {
            // Bound both retained data and worst-case work of exact segmentation.
            internal readonly int StepHours;
            private readonly int stepSeconds;
            private readonly long stepTicks;

            internal Scale(int stepHours)
            {
                StepHours = stepHours;
                stepSeconds = stepHours * 3600;
                stepTicks = stepHours * TimeSpan.TicksPerHour;
            }

            private const int MaxBins = 8192;
            internal readonly List<Bin> bins = new List<Bin>();
            private Bin current;
            private long origin, index;
            private double spill;
            private bool breakPending;
            internal bool Limited { get; private set; }
            internal bool Available { get; private set; }
            internal bool PoissonFallback { get; private set; }
            internal double OmittedSeconds { get; private set; }
            internal long OmittedRows { get; private set; }

            internal void Add(long row, DateTime start, DateTime end, double seconds,
                double counts, bool sessionChange, bool hardBreak)
            {
                if (hardBreak || seconds > stepSeconds)
                {
                    CloseBin();
                    breakPending = true;
                    spill = 0;
                }
                if (seconds > stepSeconds || Limited)
                {
                    OmittedRows++;
                    OmittedSeconds += seconds;
                    return;
                }
                if (current == null) origin = start.Ticks;
                long midpoint = start.Ticks + (end.Ticks - start.Ticks) / 2;
                long next = (midpoint - origin) / stepTicks;
                // Keep counts and exposure together by row midpoint. Only the coverage
                // test apportions a straddling row to its two physical intervals.
                long left = origin + next * stepTicks;
                double duration = end.Ticks - start.Ticks;
                double before = duration > 0 ? seconds * Math.Max(0, left - start.Ticks) / duration : 0;
                double after = duration > 0 ? seconds * Math.Max(0, end.Ticks - left - stepTicks) / duration : 0;
                if (current != null && next != index)
                {
                    if (next == index + 1) current.Coverage += before;
                    else spill = 0;
                    CloseBin();
                    if (next != index + 1) breakPending = true;
                }
                if (Limited)
                {
                    OmittedRows++;
                    OmittedSeconds += seconds;
                    return;
                }
                if (current == null)
                {
                    index = next;
                    current = new Bin { First = row, Start = start, BreakBefore = breakPending, Coverage = spill,
                        SessionBefore = sessionChange };
                    spill = 0;
                    breakPending = false;
                }
                else if (sessionChange) current.Sessions++;
                current.Last = row;
                current.End = end;
                current.Rows++;
                current.Counts += counts;
                current.Seconds += seconds;
                current.Coverage += seconds - before - after;
                spill += after;
                int part = (int)((midpoint - left) / (stepTicks / Bin.Parts));
                current.PartCounts[part] += counts;
                current.PartSeconds[part] += seconds;
            }

            // A narrow pulse can straddle the bin boundary. Require the typical
            // subinterval to be elevated. Sparse rows supply only their own exposure.
            internal bool Sustained(int first, int end, double reference)
            {
                double above = 0, total = 0;
                for (int i = first; i < end; i++)
                {
                    Bin bin = bins[i];
                    for (int q = 0; q < Bin.Parts; q++)
                    {
                        double seconds = bin.PartSeconds[q];
                        total += seconds;
                        // One Poisson standard deviation is a persistence margin, not a p-value.
                        double expected = reference * seconds;
                        if (expected > 0 ? bin.PartCounts[q] >= expected + Math.Sqrt(expected)
                                         : bin.PartCounts[q] > 0) above += seconds;
                    }
                }
                return above > total / 2;
            }

            private void CloseBin()
            {
                if (current == null) return;
                bool valid = Math.Abs(current.Coverage - stepSeconds) <= stepSeconds * 0.05;
                if (valid && bins.Count == MaxBins) Limited = true;
                if (valid && !Limited) bins.Add(current);
                else
                {
                    OmittedRows += current.Rows;
                    OmittedSeconds += current.Seconds;
                    breakPending = true;
                }
                current = null;
            }

            internal List<Period> Finish(CancellationToken token)
            {
                token.ThrowIfCancellationRequested();
                CloseBin();
                var result = new List<Period>();
                for (int first = 0; first < bins.Count;)
                {
                    token.ThrowIfCancellationRequested();
                    int end = first + 1;
                    while (end < bins.Count && !bins[end].BreakBefore) end++;
                    if (end - first >= 4) Available = true;
                    Split(first, end - first, result, token);
                    first = end;
                }
                token.ThrowIfCancellationRequested();
                return result;
            }

            private static double Median(double[] values)
            {
                Array.Sort(values);
                return (values[(values.Length - 1) / 2] + values[values.Length / 2]) / 2;
            }

            private void Split(int first, int n, List<Period> result, CancellationToken token)
            {
                var rates = new double[n];
                double counts = 0, seconds = 0;
                bool constant = true;
                for (int i = 0; i < n; i++)
                {
                    Bin h = bins[first + i];
                    rates[i] = h.Rate;
                    if (rates[i] != rates[0]) constant = false;
                    counts += h.Counts;
                    seconds += h.Seconds;
                }
                if (constant || n < 4)
                {
                    Append(first, first + n, result);
                    return;
                }
                var diff = new double[n - 1];
                for (int i = 0; i < diff.Length; i++) diff[i] = rates[i + 1] - rates[i];
                double center = Median(diff);
                for (int i = 0; i < diff.Length; i++) diff[i] = Math.Abs(diff[i] - center);
                // Two opposite edges can occupy half the differences in five bins.
                // Use the lower median in that tie so the step cannot set its own noise floor.
                double mad = Median(diff);
                if (diff.Length == 4) mad = diff[1]; // Median sorts in place.
                double scale = 1.4826 * mad / Math.Sqrt(2);
                // A short or quantized series can underestimate ordinary counting noise.
                double noise = Math.Sqrt(counts / seconds / stepSeconds);
                if (scale < noise)
                {
                    PoissonFallback = true;
                    scale = noise;
                }
                double baseline = rates[0];
                for (int i = 0; i < n; i++) rates[i] = (rates[i] - baseline) / scale;

                // Exact penalized SSE. Accumulate variance about the running mean
                // to avoid subtracting nearly equal sums of squares on plateaus.
                const double penalty = 16;
                var best = new double[n + 1];
                var back = new int[n + 1];
                best[0] = -penalty;
                for (int end = 1; end <= n; end++)
                {
                    token.ThrowIfCancellationRequested();
                    double mean = 0, sse = 0, min = double.PositiveInfinity;
                    for (int i = end - 1; i >= 0; i--)
                    {
                        double delta = rates[i] - mean;
                        mean += delta / (end - i);
                        sse += delta * (rates[i] - mean);
                        double cost = best[i] + sse;
                        if (cost <= min)
                        {
                            min = cost;
                            back[end] = i;
                        }
                    }
                    best[end] = min + penalty;
                }
                // Every optimal split saves at least the penalty. Test the
                // independent local contrast at those original boundaries only.
                var cuts = new Stack<int>();
                for (int k = back[n]; k > 0; k = back[k])
                    if (Contrast(rates, k)) cuts.Push(k);
                int left = first;
                foreach (int k in cuts)
                {
                    Append(left, first + k, result);
                    left = first + k;
                }
                Append(left, first + n, result);
            }

            private static bool Contrast(double[] x, int k)
            {
                for (int w = 1; w <= 8 && w <= k && w <= x.Length - k; w *= 2)
                {
                    double delta = 0;
                    for (int j = 0; j < w; j++) delta += x[k + j] - x[k - 1 - j];
                    if (Math.Abs(delta) / Math.Sqrt(2 * w) >= 4 - 1e-8) return true;
                }
                return false;
            }

            private void Append(int first, int end, List<Period> result) => result.Add(Summary(first, end));

            // Compare an abrupt transition (one free mixed bin) with a linear
            // or half-cosine shoulder. Fit only the adjacent period and the
            // near side of the peak. Never move the edge inside a detected core.
            internal int Shoulder(int edge, int direction, int available, int width)
            {
                int outside = Math.Min(12, available);
                if (outside < 3 || width < 4) return 0;
                Bin At(int j) => bins[direction > 0 ? edge + j : edge - 1 - j];
                int peak = 0;
                for (int j = 1; j < Math.Min(width, 12); j++)
                    if (At(j).Rate > At(peak).Rate) peak = j;
                if (peak < 1) return 0;

                // Weighted residuals in squared units of counting noise.
                double noise = Math.Max(1, At(peak).Rate * stepSeconds);
                double Cost(int begin, int top, bool cosine, bool abrupt)
                {
                    double w = 0, x = 0, y = 0, xx = 0, xy = 0, yy = 0;
                    double originRate = At(-outside).Rate;
                    for (int j = -outside; j <= peak; j++)
                    {
                        if (abrupt && j == begin) continue;
                        double t = j < begin ? 0 : j >= top ? 1 :
                            (j + 0.5 - begin) / (top - begin);
                        if (cosine) t = 0.5 - 0.5 * Math.Cos(Math.PI * t);
                        var b = At(j);
                        double weight = b.Seconds * stepSeconds / noise;
                        double v = b.Rate - originRate;
                        w += weight;
                        x += weight * t;
                        y += weight * v;
                        xx += weight * t * t;
                        xy += weight * t * v;
                        yy += weight * v * v;
                    }
                    double cov = xy - x * y / w, variance = xx - x * x / w;
                    if (variance <= 0 || cov <= 0) return double.PositiveInfinity;
                    return Math.Max(0, yy - y * y / w - cov * cov / variance);
                }

                int limit = Math.Min(Math.Min(width / 2, 6), outside - 2);
                double step = double.PositiveInfinity, best = double.PositiveInfinity;
                int extra = 0;
                for (int mixed = -limit; mixed <= 0; mixed++)
                    step = Math.Min(step, Cost(mixed, mixed + 1, false, true));
                for (int begin = 0; begin >= -limit; begin--)
                {
                    for (int top = Math.Max(1, begin + 3); top <= peak + 1; top++)
                    {
                        double loss = Math.Min(Cost(begin, top, false, false), Cost(begin, top, true, false));
                        if (loss < best) { best = loss; extra = -begin; }
                    }
                }
                // Require evidence of a gradual flank, not a poor fit to both models.
                if (extra == 0 || best > 4 * (outside + peak - 1) || best + 6 >= step) return 0;

                // Compare the entire proposed flank with the remaining local
                // baseline. A fitted curve alone must not add flat background.
                double low = 0, lowTime = 0, flank = 0, flankTime = 0;
                for (int j = -outside; j < 0; j++)
                {
                    var bin = At(j);
                    if (j < -extra) { low += bin.Counts; lowTime += bin.Seconds; }
                    else { flank += bin.Counts; flankTime += bin.Seconds; }
                }
                double floor = low / lowTime;
                double margin = Math.Sqrt(floor * (1 / lowTime + 1 / flankTime));
                bool supported = flank / flankTime > floor + margin;
                int first = outside;
                while (first > outside - extra)
                {
                    int j = first - outside;
                    bool gap = direction > 0 ? At(j).BreakBefore : At(j - 1).BreakBefore;
                    int next = ExtendLeft(0, first, outside + peak + 1, gap, supported);
                    if (next == first) break;
                    first = next;
                }
                return outside - first;
            }

            // Test one additional bin without using it in its own baseline.
            // The edge must still be on the slope, not the top of a step.
            internal int Continuation(int edge, int direction, int available, int width)
            {
                if (available < 4 || width < 3) return 0;
                Bin At(int j) => bins[direction > 0 ? edge + j : edge - 1 - j];
                double counts = 0, seconds = 0;
                int outside = Math.Min(10, available);
                for (int j = -outside; j < -1; j++)
                {
                    counts += At(j).Counts;
                    seconds += At(j).Seconds;
                }
                double low = counts / seconds;
                if (!(low > 0)) return 0;
                double noise = Math.Sqrt(low / At(-1).Seconds);
                double near = At(-1).Rate - low, inside = At(0).Rate - low;
                if (inside < near || near < 0.5 * noise) return 0;
                int span = Math.Min(24, width);
                double peak = 0;
                for (int j = 0; j < span; j++) peak = Math.Max(peak, At(j).Rate - low);
                // A sharp step followed immediately by the plateau is not
                // evidence for an additional smooth shoulder.
                if (inside >= 0.85 * peak) return 0;
                int crest = 0;
                for (int j = 0; j < span; j++)
                    if (At(j).Rate - low > 0.8 * peak) crest++;
                if (2 * crest >= span) return 0;
                bool supported = near >= 2 * noise;
                if (!supported && span >= 5 && inside - near > 1.5 * noise &&
                    inside < 0.65 * peak && At(1).Rate > At(0).Rate && At(2).Rate > At(0).Rate)
                {
                    // For a narrow crest, require support from
                    // the next two bins before retaining the weak outer bin.
                    supported = 3 * crest <= span;
                }
                bool gap = direction > 0 ? At(0).BreakBefore : At(-1).BreakBefore;
                return outside - ExtendLeft(0, outside, outside + width, gap, supported);
            }

            // Recheck the support of the detected interval from the outside
            // in. Both directions use the same coordinates. Nothing downstream
            // of the local maximum can help locate this edge.
            internal int Trim(int edge, int direction, int available, int width, double reference)
            {
                if (width < 6 || available < 4) return 0;
                Bin At(int j) => bins[direction > 0 ? edge + j : edge - 1 - j];
                int span = Math.Min(width, 24);
                var adjacent = new double[Math.Min(10, available)];
                double counts = 0, seconds = 0;
                for (int j = 0; j < adjacent.Length; j++)
                {
                    var bin = At(-1 - j);
                    adjacent[j] = bin.Rate;
                    counts += bin.Counts;
                    seconds += bin.Seconds;
                }
                // Third highest level is insensitive to one or two spikes.
                var levels = new double[span];
                int peak = 1;
                for (int j = 0; j < span; j++)
                {
                    levels[j] = At(j).Rate;
                    if (j > 1 && levels[j] + levels[j-1] > levels[peak] + levels[peak-1]) peak = j;
                }
                Array.Sort(levels);
                double top = levels[span - 3];
                double floor = counts / seconds;
                if (!(floor > 0) || top <= floor) return 0;

                // A selected low period can bias the reference downwards.
                // Pool its near-background continuation for fitting only.
                double original = floor;
                double near = floor + (top - floor) / 4;
                for (int j = 0; j < span / 2 && At(j).Rate < near; j++)
                {
                    counts += At(j).Counts;
                    seconds += At(j).Seconds;
                }
                floor = counts / seconds;
                double amplitude = top - floor;
                int trim = 0;
                // At low contrast the fitted slope can start too early.
                // Require an outward fall towards background, and keep the
                // edge if the outer bins have no such ordering.
                double noiseFloor = Math.Sqrt(original / stepSeconds);
                double z0 = (At(0).Rate - original) / noiseFloor;
                double z1 = (At(1).Rate - original) / noiseFloor;
                if (z0 < z1 && z0 + z1 < 2.5 * Math.Sqrt(2) && levels[span - 1] > original + 5 * noiseFloor)
                {
                    trim = 1;
                    if (span >= 12 && Math.Max(z1, (At(2).Rate - original) / noiseFloor) < 2)
                        trim = 2;
                }
                if (peak >= 2 && amplitude >= 5 * Math.Sqrt(floor / stepSeconds))
                {
                    // Fit a ramp or half cosine up to a plateau. The first
                    // admissible onset wins ties, preserving the wider wave.
                    int fitted = 0;
                    double best = double.PositiveInfinity;
                    for (int first = 0; first <= Math.Min(peak, span / 2); first++)
                    for (int last = first + 1; last <= peak + 2; last++)
                    {
                        double linear = 0, cosine = 0;
                        for (int j = 0; j <= peak; j++)
                        {
                            double t = j < first ? 0 : j >= last ? 1 : (j + 0.5 - first) / (last - first);
                            Bin bin = At(j);
                            double y = bin.Rate - floor;
                            double l = y - amplitude * t;
                            double c = y - amplitude * (1 - Math.Cos(Math.PI * t)) / 2;
                            linear += l * l * bin.Seconds;
                            cosine += c * c * bin.Seconds;
                        }
                        double loss = Math.Min(linear, cosine);
                        if (loss < best) { best = loss; fitted = first; }
                    }
                    trim = Math.Max(trim, fitted);
                }

                // Bound the weak tail by the measured ramp
                // from 45% to 80% of the robust peak above the local median.
                double low = Median(adjacent);
                if (low > 0 && top - low >= 5 * Math.Sqrt(low / stepSeconds))
                {
                    double noise = Math.Sqrt(low / stepSeconds);
                    double Level(int j) => (At(j).Rate - low) / noise;
                    double high = (top - low) / noise;
                    int mid = 0, upper = 0;
                    while (mid < span / 2 && Level(mid) < Math.Max(3, 0.45 * high)) mid++;
                    while (upper <= span / 2 && Level(upper) < 0.8 * high) upper++;
                    // A broad high peak can hide one mixed transition bin.
                    // Require either two weak samples or an abrupt departure
                    // from a first sample consistent with local background.
                    if (mid >= 2 && mid < span / 2 && high >= 9 &&
                        (Level(0) + Level(1) < 3 || (Level(0) < 1 && Level(1) - Level(0) > 2.5)))
                        trim = Math.Max(trim, 1);
                    int tail = mid - Math.Max(1, upper - mid);
                    if (mid < span / 2 && upper <= span / 2 && tail > 0)
                    {
                        if (mid >= 4)
                        {
                            double sum = 0;
                            for (int j = 0; j < mid - 1; j++) sum += Level(j);
                            if (sum / (mid - 1) < Math.Min(2.5, high / 3))
                                trim = Math.Max(trim, Math.Max(1, tail / 2));
                        }
                        else if (Level(0) < 0.5 && high >= 8 && Level(mid) - Level(0) > 4)
                            trim = Math.Max(trim, 1);
                    }
                }

                // A distinct elevated plateau must not become background.
                if (trim > 0 && Sustained(direction > 0 ? edge : edge - trim,
                    direction > 0 ? edge + trim : edge, reference)) return 0;
                return trim;
            }

            internal Period Summary(int first, int end)
            {
                Bin a = bins[first], b = bins[end - 1];
                var period = new Period { First = a.First, Last = b.Last, Start = a.Start,
                    FirstBin = first, EndBin = end,
                    End = b.End, BreakBefore = a.BreakBefore, SessionBefore = a.SessionBefore,
                    Hours = (end - first) * StepHours };
                for (int i = first; i < end; i++)
                {
                    Bin h = bins[i];
                    period.Counts += h.Counts;
                    period.Seconds += h.Seconds;
                    period.Sessions += h.Sessions;
                    if (i > first && h.SessionBefore) period.Sessions++;
                }
                return period;
            }
        }
    }
}
