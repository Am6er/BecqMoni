using System;
using System.Globalization;
using MathNet.Numerics;
using static BecquerelMonitor.WaterfallText;

namespace BecquerelMonitor
{
    internal static class WaterfallConfidence
    {
        // Conditional on X+Y, X is binomial with odds (rate ratio)*t/u.
        // Invert equal tails (Clopper-Pearson), as in R stats::poisson.test.
        // Find the smaller coordinate to avoid subtracting a quantile near 1.
        static double LowerOdds(double x, double y, double tail)
        {
            if (x == 0) return 0;
            double a = x, b = y + 1;
            bool invert = a > b && SpecialFunctions.BetaRegularized(a, b, 0.5) < tail;
            if (invert) { a = y + 1; b = x; }
            double target = invert ? 1 - tail : tail;
            double left = 0, right = 0.5;
            // The same count limit as Conditional keeps the smallest positive
            // quantile above 5e-12. 80 halvings suffice even at that endpoint.
            for (int i = 0; i < 80; i++)
            {
                double mid = (left + right) / 2;
                if (mid == left || mid == right) break;
                double cdf = SpecialFunctions.BetaRegularized(a, b, mid);
                if (!(cdf >= 0 && cdf <= 1)) return double.NaN;
                if (cdf < target) left = mid;
                else right = mid;
            }
            return invert ? (1 - right) / right : right / (1 - right);
        }

        internal static bool Interval(double x, double y, double t, double u, decimal level,
            out double lower, out double upper)
        {
            lower = upper = double.NaN;
            if (!(x >= 0 && y >= 0 && x + y > 0 && x + y <= 100000000 &&
                x == Math.Truncate(x) && y == Math.Truncate(y) && t > 0 && u > 0 &&
                !double.IsInfinity(t) && !double.IsInfinity(u) && level >= 0.1m && level <= 99.9m)) return false;
            double tail = (double)((100m - level) / 200m);
            try
            {
                lower = (u / t) * LowerOdds(x, y, tail);
                upper = y == 0 ? double.PositiveInfinity : (u / t) / LowerOdds(y, x, tail);
                return lower >= 0 && (x == 0 || lower > 0) && lower < upper &&
                    (y == 0 || !double.IsInfinity(upper));
            }
            catch (NonConvergenceException) { return false; }
        }

        static string Number(double x) => double.IsPositiveInfinity(x) ? "∞" : x.ToString("G7", CultureInfo.InvariantCulture);

        internal static string Describe(WaterfallSearch.Result r, WaterfallSearch.Hit h)
        {
            // CheckChannels compares measured rows even during a forecast search.
            if (r?.Settings == null || h == null || h.Model != 0 ||
                h.Shape || h.ShiftOnly || h.StepHours > 0) return "";
            decimal level = r.Settings.ConfidencePercent;
            if (!Interval(h.Observed, h.ReferenceCounts, h.Exposure, h.ReferenceSeconds, level,
                out double lo, out double hi)) return "";
            string text = Format("RateInterval", level.ToString("0.#", CultureInfo.InvariantCulture), Number(lo), Number(hi));
            if (h.LocalP > 0 && h.LocalP <= 1 && r.Tests > 0)
            {
                double adjusted = Math.Min(1, h.LocalP * r.Tests);
                double alpha = (double)((100m - level) / 100m);
                text += " " + Format("RateP", Number(h.LocalP), Number(adjusted), r.Tests) +
                    " " + Format(adjusted <= alpha ? "RatePass" : "RateFail", Number(alpha));
            }
            else text += " " + Get("RateMissing");
            return text + " " + Get("RateCaveat");
        }
    }
}
