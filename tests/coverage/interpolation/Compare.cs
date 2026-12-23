// Standalone probe only. Use the actual BecqMoni assembly for both shipping paths.
using System;
using System.Linq;
using System.Globalization;
using BecquerelMonitor;
using BecquerelMonitor.FullSpectrumAnalysis;
using MathNet.Numerics;

static class Compare
{
    static double[] Parse(string text) => text.Split(',').Select(double.Parse).ToArray();

    static void Main()
    {
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        string line;
        while ((line = Console.ReadLine()) != null)
        {
            var fields = line.Split('\t');
            var x = Parse(fields[0]);
            var y = Parse(fields[1]);
            var config = new EfficiencyConfigData("comparison") {
                Curve = x.Select((e, i) => new ROIEfficiencyData { Energy = e, Efficiency = y[i] }).ToList()
            };
            var fsa = FsaEfficiency.FromConfig(config);
            var dose = DoseRateEstimator.CurveOf(config.Curve);
            var logCubic = x.Length > 2 ? Interpolate.CubicSplineMonotone(
                x.Select(v => Math.Log(v)).ToArray(), y.Select(v => Math.Log(v)).ToArray()) : null;
            var linear = Interpolate.Linear(x, y);
            foreach (double e in Parse(fields[2]))
            {
                double a, error;
                if (!fsa.TryEval(e, out a, out error)) throw new InvalidOperationException("Rejected energy " + e);
                double b = dose.At(e);
                double c = logCubic == null ? a : Math.Exp(logCubic.Interpolate(Math.Log(e)));
                double d = linear.Interpolate(e);
                Console.WriteLine("{0:G17},{1:G17},{2:G17},{3:G17},{4:G17}", a, b, c, d,
                    DoseRateCoefficients.DoseRatePerFluenceRate(e));
            }
        }
    }
}
