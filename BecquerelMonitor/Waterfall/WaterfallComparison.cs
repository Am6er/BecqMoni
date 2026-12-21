using System;
using System.Collections.Generic;
using System.Linq;

namespace BecquerelMonitor
{
    internal sealed class WaterfallComparison
    {
        internal static readonly double[] Presets = { 352, 609, 662, 1120, 1461, 1764, 2204, 2615 };
        internal double RequestedEnergy;
        public double[] Reference;
        public WaterfallCalibrationStudy.Result Study;
        public bool Aligned, Suspect, CanAlign;
        public bool CanInterpret => CanAlign && !Study.SingleAnchor && !Study.OffCenter &&
            (Aligned || Study.State==WaterfallCalibrationStudy.Decision.Stable);
        public double LostLow, LostHigh;
        public double SampleCenter = double.NaN, BackgroundCenter = double.NaN;
        public double SampleFwhm = double.NaN, BackgroundFwhm = double.NaN;
        public List<Line> Lines = new List<Line>();

        internal sealed class Line
        {
            public double Energy, SampleRate, BackgroundRate, Difference, Error, Percent, BackgroundVariance;
            public int A, B, C, D;
            public double DetectionLimit = double.NaN;
            public double[] SampleAreas = new double[3], BackgroundAreas = new double[3];
        }

        static bool Finite(double x) { return !double.IsNaN(x) && !double.IsInfinity(x); }

        // Energy at bin centres, with edges halfway between adjacent centres.
        static double[] Energies(PolynomialEnergyCalibration scale, int n)
        {
            if (scale == null || n < 3) return null;
            var e = new double[n + 1];
            for (int i = 0; i <= n; i++)
            {
                e[i] = scale.ChannelToEnergy(i - 0.5);
                if (!Finite(e[i]) || (i > 0 && e[i] <= e[i - 1])) return null;
            }
            return e;
        }

        static int Lower(double[] e, double x)
        {
            int lo = 0, hi = e.Length - 1;
            while (lo < hi)
            {
                int m = lo + (hi - lo) / 2;
                if (e[m] < x) lo = m + 1; else hi = m;
            }
            return lo;
        }

        // Estimate the peak after subtracting a straight continuum between window edges.
        static bool Peak(long[] counts, double[] e, out double center, out double width, out bool complex)
        {
            center = width = double.NaN;
            complex = false;
            int a = Lower(e, 1320), b = Math.Min(counts.Length, Lower(e, 1600));
            if (b - a < 9 || a < 2) return false;
            double left = 0, right = 0;
            for (int j = 0; j < 3; j++) { left += counts[a + j]; right += counts[b - 1 - j]; }
            left /= 3; right /= 3;
            var net = new double[b - a];
            double sum = 0, moment = 0, variance = 0;
            for (int i = a; i < b; i++)
            {
                double baseline = left + (right - left) * (i - a) / (b - a - 1);
                net[i - a] = Math.Max(0, counts[i] - baseline);
                double x = i;
                sum += net[i - a]; moment += x * net[i - a];
                variance += counts[i] + baseline;
            }
            if (sum < 5 * Math.Sqrt(variance) || sum <= 0) return false;
            center = moment / sum;
            double v = 0;
            for (int i = a; i < b; i++) v += net[i - a] * (i - center) * (i - center);
            width = 2.35482 * Math.Sqrt(v / sum);
            if (!Finite(width) || width < 1) return false;
            double slope = (e[Math.Min(e.Length - 1, (int)center + 1)] - e[(int)center]);
            if (slope <= 0 || width * slope > 0.13 * 1461 || width > (b - a) / 2.5) { complex = true; return false; }
            // Smooth over a fraction of the width and look for separated significant maxima.
            int radius = Math.Max(1, (int)(width / 8));
            var smooth = new double[net.Length];
            for (int i = 0; i < net.Length; i++)
            {
                int l = Math.Max(0, i - radius), r = Math.Min(net.Length - 1, i + radius);
                for (int j = l; j <= r; j++) smooth[i] += net[j];
                smooth[i] /= r - l + 1;
            }
            int top = 0;
            for (int i = 1; i < smooth.Length; i++) if (smooth[i] > smooth[top]) top = i;
            for (int i = 1; i + 1 < smooth.Length; i++)
            {
                if (Math.Abs(i - top) < width * 0.65 || smooth[i] < smooth[top] * 0.55 ||
                    smooth[i] < smooth[i - 1] || smooth[i] < smooth[i + 1]) continue;
                double valley = smooth[i];
                for (int j = Math.Min(i, top); j <= Math.Max(i, top); j++) valley = Math.Min(valley, smooth[j]);
                if (valley < smooth[i] * 0.8) { complex = true; return false; }
            }
            return true;
        }

        public static WaterfallComparison Build(AswfSlice sample, AswfSlice background,
            PolynomialEnergyCalibration scale, bool align, bool suspect, double extraEnergy = 0, double[] selectedAnchors = null)
        {
            return BuildDetailed(sample, background, scale, align, suspect, extraEnergy, selectedAnchors,
                WaterfallCalibrationStudy.EdgeRole.Unknown);
        }

        static bool EdgeOutlier(long[] counts)
        {
            var tail = counts.Skip(Math.Max(0, counts.Length - OverflowChannel.NeighbourWindow - 2))
                .Select(x => (int)Math.Min(int.MaxValue, x)).ToArray();
            return OverflowChannel.IsOverflow(tail, tail.Length - 1);
        }

        internal static WaterfallComparison BuildDetailed(AswfSlice sample, AswfSlice background,
            PolynomialEnergyCalibration scale, bool align, bool suspect, double extraEnergy,
            double[] selectedAnchors, WaterfallCalibrationStudy.EdgeRole role,
            AswfSlice[] blocks = null, AswfSlice[] sides = null)
        {
            var result = new WaterfallComparison { Suspect = suspect };
            if (sample == null || background == null || sample.Counts == null || background.Counts == null ||
                sample.Counts.Length != background.Counts.Length || !Finite(sample.Seconds) ||
                !Finite(background.Seconds) || sample.Seconds <= 0 || background.Seconds <= 0) return result;
            int n = sample.Counts.Length;
            result.Reference = new double[n];
            for (int i = 0; i < n; i++)
            {
                if (sample.Counts[i] < 0 || background.Counts[i] < 0) return new WaterfallComparison { Suspect = true };
                result.Reference[i] = background.Counts[i];
            }
            var e = Energies(scale, n);
            if (e == null) return result;
            // The historical K-40 width defines integration bands only.
            if (role != WaterfallCalibrationStudy.EdgeRole.Regular) Array.Resize(ref e, n);
            double sc, bc, sw, bw;
            bool sx, bx;
            bool sp = Peak(sample.Counts, e, out sc, out sw, out sx);
            bool bp = Peak(background.Counts, e, out bc, out bw, out bx);
            if (sp) { result.SampleCenter = sc; result.SampleFwhm = sw; }
            if (bp) { result.BackgroundCenter = bc; result.BackgroundFwhm = bw; }
            var study = result.Study = WaterfallCalibrationStudy.Assess(sample, background, scale, selectedAnchors, role);
            study.OverflowLike = EdgeOutlier(sample.Counts) || EdgeOutlier(background.Counts);
            study.SearchDrift = suspect;
            WaterfallCalibrationStudy.CheckTime(study, blocks, sides, scale);
            if (suspect && !study.Suspect) study.Block(WaterfallCalibrationStudy.Decision.Incompatible);
            result.Suspect = study.Suspect;
            result.CanAlign = study.CanAlign;
            if (align && result.CanAlign)
            {
                // Map each background bin to the sample channel scale about channel zero.
                // Distribute by overlap so counts are conserved within the recorded range.
                double ratio = result.Study.Gain;
                double offset = result.Study.Offset;
                var mapped = new double[n];
                int limit = role == WaterfallCalibrationStudy.EdgeRole.Regular ? n : n - 1;
                if (limit < n) mapped[limit] = background.Counts[limit];
                for (int i = 0; i < limit; i++)
                {
                    double l = (i - 0.5) * ratio + offset + 0.5, r = (i + 0.5) * ratio + offset + 0.5;
                    double span = r - l;
                    double low = Math.Max(0, Math.Min(r, 0) - l);
                    double high = Math.Max(0, r - Math.Max(l, limit));
                    result.LostLow += background.Counts[i] * low / span;
                    result.LostHigh += background.Counts[i] * high / span;
                    for (int j = Math.Max(0, (int)Math.Floor(l)); j < limit && j < r; j++)
                        mapped[j] += background.Counts[i] * Math.Max(0, Math.Min(r, j + 1) - Math.Max(l, j)) / span;
                }
                result.Reference = mapped;
                result.Aligned = true;
            }
            result.RequestedEnergy = extraEnergy;
            var requested = new List<double>(Presets);
            if (Finite(extraEnergy) && extraEnergy > 0 && !requested.Contains(extraEnergy)) requested.Add(extraEnergy);
            result.AddLines(sample, background, scale, requested);
            return result;
        }

        internal void AddLines(AswfSlice sample, AswfSlice background, PolynomialEnergyCalibration scale, IEnumerable<double> requested)
        {
            var result = this;
            int n = sample.Counts.Length;
            var e = Energies(scale, n);
            if (e == null || Reference == null) return;
            double sc = SampleCenter, sw = SampleFwhm, bc = BackgroundCenter;
            bool sp = Finite(sc) && Finite(sw);
            foreach (double energy in requested.Where(x => Finite(x) && x > 0).Distinct().Except(Lines.Select(l => l.Energy)).ToArray())
            {
                // Central band with two adjacent side bands.
                // Default NaI resolution is 7% FWHM at 662 keV, scaling with sqrt(E).
                double resolution = 0.07 * Math.Sqrt(662);
                if (sp)
                {
                    int k = Math.Min(n - 1, (int)sc);
                    resolution = sw * (e[k + 1] - e[k]) / Math.Sqrt(1461);
                }
                double fwhm = resolution * Math.Sqrt(energy);
                double half = fwhm / 2;
                int a = Lower(e, energy - 2 * half);
                int c = Lower(e, energy + half), d = Lower(e, energy + 2 * half);
                int p = Lower(e, energy - half);
                if (a == 0 || d >= n || !(a < p && p < c && c < d)) continue;
                var line = new Line { Energy = energy, A = a, B = p, C = c, D = d };
                // Side regions [a,p) and [c,d), peak [p,c). Use their combined density.
                double weight = (double)(c - p) / ((p - a) + (d - c));
                double s = 0, bg = 0, sv = 0, bv = 0;
                for (int i = a; i < d; i++)
                {
                    double w = i < p || i >= c ? -weight : i >= p ? 1 : 0;
                    int band = i < p ? 0 : i < c ? 1 : 2;
                    if (w == 0) continue;
                    double x = sample.Counts[i], y = result.Reference[i];
                    line.SampleAreas[band] += x; line.BackgroundAreas[band] += y;
                    s += w * x; bg += w * y;
                    sv += w * w * x;
                    // Rebinning correlates adjacent bins. Compute variance from original
                    // counts below using the same overlap weights when aligned.
                    if (!result.Aligned) bv += w * w * y;
                }
                if (result.Aligned)
                {
                    double ratio = result.Study.Gain;
                    double offset = result.Study.Offset;
                    int limit = result.Study.Edge == WaterfallCalibrationStudy.EdgeRole.Regular ? n : n - 1;
                    for (int i = 0; i < limit; i++)
                    {
                        double l = (i - 0.5) * ratio + offset + 0.5;
                        double r = (i + 0.5) * ratio + offset + 0.5;
                        double w = 0;
                        for (int j = Math.Max(a, (int)Math.Floor(l)); j < d && j < r; j++)
                        {
                            double q = j < p || j >= c ? -weight : j >= p ? 1 : 0;
                            w += q * Math.Max(0, Math.Min(r, j + 1) - Math.Max(l, j)) / (r - l);
                        }
                        bv += w * w * background.Counts[i];
                    }
                }
                line.SampleRate = s / sample.Seconds;
                line.BackgroundRate = bg / background.Seconds;
                line.Difference = line.SampleRate - line.BackgroundRate;
                line.BackgroundVariance = bv / background.Seconds / background.Seconds;
                line.Error = Math.Sqrt(sv / sample.Seconds / sample.Seconds + line.BackgroundVariance);
                // One-sided normal approximation at alpha=beta=0.05, fixed
                // windows and known response shape confined to the center.
                // Count uncertainty only; do not extrapolate to activity.
                if (result.CanInterpret && line.BackgroundAreas.All(x=>x>=25))
                {
                    const double k = 1.64485362695147;
                    double v0 = (line.BackgroundAreas[1] + weight*weight*(line.BackgroundAreas[0]+line.BackgroundAreas[2]))
                        / background.Seconds / sample.Seconds + line.BackgroundVariance;
                    line.DetectionLimit = 2*k*Math.Sqrt(v0)+k*k/sample.Seconds;
                }
                line.Percent = result.CanInterpret && bg > 3 * Math.Sqrt(bv) ? 100 * line.Difference / line.BackgroundRate : double.NaN;
                result.Lines.Add(line);
            }
        }
    }
}
