using System;
using System.Collections.Generic;
using System.Linq;
using BecquerelMonitor;
using BecquerelMonitor.FullSpectrumAnalysis;
using BecquerelMonitor.EfficiencyMaker;
using BecquerelMonitor.FWHMPeakDetector;

static class AnalysisRiskTests
{
    static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    static void Near(double expected, double actual, double tolerance, string message)
    {
        Check(!double.IsNaN(actual) && Math.Abs(expected - actual) <= tolerance,
            message + ": expected " + expected + ", got " + actual);
    }

    public static void TestCalibrationGrid()
    {
        // Independent quadratic E(c) = 2 + 3c + c²/64, strictly increasing on [0, 2048].
        var scale = new PolynomialEnergyCalibration {
            PolynomialOrder = 2, Coefficients = new[] { 2.0, 3.0, 1.0 / 64 }
        };
        var width = new SimpleSqrtFwhmCalibration { Coefficients = new[] { 16.0, 0.25 } };
        for (int c = 0; c <= 2048; c += 8)
        {
            double e = 2 + 3 * c + c * (double)c / 64;
            Near(e, scale.ChannelToEnergy(c), 1e-8, "forward calibration");
            Near(c, scale.EnergyToChannel(e), 1e-7, "inverse calibration");
            double f = Math.Sqrt(16 + c / 4.0);
            Near(f, width.ChannelToFwhm(c), 1e-12, "FWHM");
            Near(c, width.FwhmToChannel(f), 1e-9, "inverse FWHM");
        }
    }

    public static void TestCalibrationLimits()
    {
        var fit = new SimpleSqrtFwhmCalibration();
        foreach (int i in new[] { 64, 256, 512, 1024, 1536 })
            fit.CalibrationPeaks.Add(new CalibrationPeak { Channel = i, FWHM = Math.Sqrt(16 + i * 0.25) });
        Check(fit.PerformCalibration(2048), "FWHM fit refused");
        Near(12, fit.ChannelToFwhm(512), 1e-8, "FWHM fit at anchor");
        Near(Math.Sqrt(96), fit.ChannelToFwhm(320), 1e-8, "FWHM between anchors");
        var folded = new PolynomialEnergyCalibration {
            PolynomialOrder = 2, Coefficients = new[] { 0.0, 3.0, -0.001 }
        };
        Check(folded.CheckCalibration(1024) && !folded.CheckCalibration(2048), "energy extremum inside range");
    }

    public static void TestEfficiencyAndMatrix()
    {
        var curve = FsaEfficiency.FromConfig(new EfficiencyConfigData {
            Curve = new List<ROIEfficiencyData> {
                new ROIEfficiencyData { Energy = 100, Efficiency = 0.16, ErrorPercent = 2 },
                new ROIEfficiencyData { Energy = 400, Efficiency = 0.04, ErrorPercent = 8 }
            }
        });
        Check(curve != null, "curve missing");
        foreach (double e in new[] { 100.0, 125, 200, 320, 400 })
        {
            double eff, error;
            Check(curve.TryEval(e, out eff, out error), "curve rejected " + e);
            // The input is exactly epsilon(E) = 16/E. Log interpolation is linear in log(E).
            Near(16 / e, eff, 1e-14, "efficiency");
            Near(2 + 6 * Math.Log(e / 100) / Math.Log(4), error, 1e-12, "efficiency uncertainty");
        }
        double x, y;
        Check(!curve.TryEval(99, out x, out y) && !curve.TryEval(401, out x, out y), "curve extrapolated");
        var a = new float[129]; var b = new float[129];
        a[25] = 0.25f; a[50] = 0.75f; b[50] = 0.5f; b[100] = 0.5f;
        var matrix = new ResponseMatrix { Energies = new[] { 50.0, 100.0 }, BinKev = 1, Rows = new[] { a, b } };
        var row = matrix.Evaluate(75, 129);
        Near(1, row.Sum(), 1e-12, "matrix area");
        // Scaled node rows both land at E/2 and E, with weights averaged at the midpoint.
        Near(0.375, row[37] + row[38], 1e-12, "matrix lower feature");
        Near(0.625, row[75], 1e-12, "matrix upper feature");
        // Evaluate clamps below the grid; FSA separately rejects such library lines.
    }

    static PeakFinder Find(double[] centers, double[] heights)
    {
        var spectrum = new EnergySpectrum(1, 256);
        for (int i = 0; i < spectrum.Spectrum.Length; i++)
        {
            double v = 25;
            for (int j = 0; j < centers.Length; j++)
                v += heights[j] * Math.Exp(-0.5 * Math.Pow((i + 0.5 - centers[j]) / 2.55, 2));
            spectrum.Spectrum[i] = (int)Math.Round(v);
        }
        var filter = new PeakFilter(new SimpleSqrtFwhmCalibration { Coefficients = new[] { 36.0, 0.0 } });
        var finder = new PeakFinder(new Spectrum(spectrum), filter, 5);
        finder.find_peaks(20, 230, 3, 10);
        return finder;
    }

    public static void TestPeakRecovery()
    {
        var single = Find(new[] { 80.0 }, new[] { 160.0 });
        Check(single.centroids != null && single.centroids.Length == 1, "single peak count");
        Near(80, single.centroids[0], 1.0, "single peak centroid");
        Near(6, single.fwhms[0], 1.5, "single peak FWHM");
        var pair = Find(new[] { 80.0, 90.0, 150.0 }, new[] { 300.0, 150.0, 45.0 });
        Check(pair.centroids != null && pair.centroids.Length == 3, "doublet and weak peak count");
        for (int i = 0; i < 3; i++)
            Near(new[] { 80.0, 90.0, 150.0 }[i], pair.centroids[i], 1.0, "peak centroid");
        var blank = Find(new double[0], new double[0]);
        Check(blank.centroids == null || blank.centroids.Length == 0, "flat background peaks");
        // A flat continuum has zero filter response in the interior.
        Check(blank.snr.Skip(30).Take(190).All(v => Math.Abs(v) < 1e-8), "flat background response");
    }
    public static void TestPoissonPeakDiscrimination()
    {
        const int seed = 27123;
        var rng = new Random(seed);
        int falsePeaks = 0, recovered = 0;
        for (int run = 0; run < 32; run++)
        {
            var sp = new EnergySpectrum(1, 256);
            for (int i = 0; i < sp.Spectrum.Length; i++)
            {
                // Independent Poisson(25) background by Knuth's product method.
                double product = rng.NextDouble();
                while (product > Math.Exp(-25)) { product *= rng.NextDouble(); sp.Spectrum[i]++; }
            }
            for (int signal = 0; signal < 2; signal++)
            {
                if (signal == 1)
                    for (int i = 0; i < sp.Spectrum.Length; i++)
                        sp.Spectrum[i] += (int)Math.Round(100 * Math.Exp(-0.5 * Math.Pow((i + 0.5 - 120) / 2.55, 2)));
                var filter = new PeakFilter(new SimpleSqrtFwhmCalibration { Coefficients = new[] { 36.0, 0.0 } });
                var finder = new PeakFinder(new Spectrum(sp), filter, 5);
                finder.find_peaks(20, 230, 5, 10);
                var peaks = finder.centroids ?? Array.Empty<double>();
                if (signal == 0) falsePeaks += peaks.Length;
                else if (peaks.Count(c => Math.Abs(c - 120) <= 1) == 1) recovered++;
            }
        }
        // At five sigma allow two spurious peaks in 6720 scanned bins and
        // one miss of a strong line (centroid within one ADC channel).
        Console.WriteLine("Peak seed {0}: blank FP={1}, recovered={2}/32", seed, falsePeaks, recovered);
        Check(falsePeaks <= 2 && recovered >= 31, "Poisson peak discrimination seed 27123");
    }

    static int Poisson(Random rng, double mean)
    {
        // Knuth's product method, split into independent means <= 20 to avoid underflow.
        int n = 0;
        while (mean > 0)
        {
            double limit = Math.Exp(-Math.Min(mean, 20)), p = rng.NextDouble();
            while (p > limit) { n++; p *= rng.NextDouble(); }
            mean -= 20;
        }
        return n;
    }

    public static void TestFsaStatistics()
    {
        int trials = RiskTests.Stress ? 64 : 4;
        foreach (int separation in new[] { 48, 6 })
        foreach (int height in new[] { 0, 6, 15, 50 })
        {
            int seed = 2712300 + separation * 100 + height;
            var rng = new Random(seed);
            int a = 0, b = 0;
            for (int i = 0; i < trials; i++)
            {
                var result = AnalyzeMixture(200, height, rng, 64 + separation);
                Check(result?.Components != null, "FSA statistics refused");
                if (result.Components.Any(c => c.Name == "A" && c.PeakCounts > 0)) a++;
                if (result.Components.Any(c => c.Name == "B" && c.PeakCounts > 0)) b++;
            }
            Console.WriteLine("FSA seed={0} separation={1} B={2} trials={3} A_found={4} B_FP={5} B_FN={6}",
                seed, separation, height, trials, a, height == 0 ? b : 0, height > 0 ? trials - b : 0);
            // The strong B line has >300 expected counts in total over a flat 20/bin continuum.
            // The weak line is deliberately near threshold, so report its power separately.
            Check(a == trials, "FSA strong A missing");
            if (height == 50) Check(b == trials, "FSA strong B missing");
            if (height == 15 && RiskTests.Stress) Check(b >= trials / 2, "FSA intermediate B sensitivity");
            if (height == 0) Check(b <= trials / 16, "FSA false B");
        }
    }

    static FsaResult AnalyzeMixture(double first, double second, Random rng = null, int center = 160, int overloaded = 0)
    {
        const int channels = 256;
        var spectrum = new EnergySpectrum(1, channels) {
            EnergyCalibration = new PolynomialEnergyCalibration(), LiveTime = 100
        };
        // Independently sampled Gaussian lines, sigma = 6 / sqrt(8 ln 2).
        double sigma = 6 / Math.Sqrt(8 * Math.Log(2));
        for (int c = 0; c < channels; c++)
        {
            double value = 20 + first * Math.Exp(-0.5 * Math.Pow((c - 64) / sigma, 2))
                              + second * Math.Exp(-0.5 * Math.Pow((c - center) / sigma, 2));
            spectrum.Spectrum[c] = rng == null ? (int)Math.Round(value) : Poisson(rng, value);
        }
        var a = new float[channels]; var b = new float[channels];
        a[64] = 1; b[center] = 1;
        var matrix = new ResponseMatrix { Energies = new[] { 64.0, (double)center }, BinKev = 1, Rows = new[] { a, b } };
        var analyzer = new FsaAnalyzer {
            MinEnergy = 30, MaxEnergy = 220, RequireGeometry = false,
            CascadeSumming = false, CascadeSumPeaks = false, Backscatter = false, PileUp = false,
            PartialResidualGate = false, RefitZ = 0, HuberM = 0
        };
        if (rng != null) analyzer.RefitZ = 3;
        FsaMatrixBinding.Bind(analyzer, null, matrix);
        var ca = new FsaComponent("A", FsaComponentKind.Single);
        var cb = new FsaComponent("B", FsaComponentKind.Single);
        ca.Lines.Add(new FsaLine("A", 64, 100));
        cb.Lines.Add(new FsaLine("B", center, 100));
        EnergySpectrum background = overloaded == 2 ? spectrum.Clone() : null;
        if (overloaded != 0)
        {
            var invalid = background ?? spectrum;
            invalid.TotalPulseCount = 1000;
            invalid.SetCalculatedLiveTime(100, 0.125);
        }
        var result = analyzer.Analyze(spectrum, background,
            new SimpleSqrtFwhmCalibration { Coefficients = new[] { 36.0, 0.0 } },
            new List<FsaComponent> { ca, cb }, null);
        if (overloaded != 0) Check(analyzer.Refusal == FsaRefusal.NoLiveTime, "FSA exposure refusal");
        return result;
    }

    public static void TestFsaUnreliableExposure()
    {
        var prior = AnalyzeMixture(1000, 500);
        var session = FsaAnalysisSession.ForReportImage(prior, false);
        var source = new ResultData { EnergySpectrum = new EnergySpectrum(1, 4) { TotalPulseCount = 8 } };
        const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
        typeof(FsaAnalysisSession).GetField("resultSource", flags).SetValue(session, source);
        Check(session.Result != null, "healthy cached FSA");
        source.BackgroundEnergySpectrum = new EnergySpectrum(1, 4) { TotalPulseCount = 8 };
        source.BackgroundEnergySpectrum.SetCalculatedLiveTime(1, 0.125);
        Check(session.Result != null, "unused background blocked independent fit");
        typeof(FsaAnalysisSession).GetField("resultUsesBackground", flags).SetValue(session, true);
        Check(session.Result == null, "overloaded background retained old FSA");
        source.BackgroundEnergySpectrum = null;
        source.EnergySpectrum.SetCalculatedLiveTime(1, 0.125);
        Check(session.Result == null, "overload retained old FSA");
        Check(AnalyzeMixture(1000, 500, overloaded: 1) == null, "FSA saturated sample");
        Check(AnalyzeMixture(1000, 500, overloaded: 2) == null, "FSA saturated background");
    }

    public static void TestFsaKnownMixture()
    {
        var result = AnalyzeMixture(1000, 500);
        Check(result != null && result.Components != null, "FSA mixture refused");
        var a = result.Components.SingleOrDefault(c => c.Name == "A");
        var b = result.Components.SingleOrDefault(c => c.Name == "B");
        Check(a != null && b != null, "FSA missed a known component");
        // Gaussian area = height * sigma * sqrt(2 pi). Rounded integer samples
        // and fitted continuum introduce small deviations from the analytic area.
        double area = 1000 * 6 * Math.Sqrt(Math.PI / (4 * Math.Log(2)));
        Near(area, a.Curve.Sum(), area * 0.04, "A area");
        Near(area / 2, b.Curve.Sum(), area * 0.02, "B area");
        Check(result.Components.All(c => c.Name == "A" || c.Name == "B"), "unexpected identity");
    }

    public static void TestFsaBlank()
    {
        var result = AnalyzeMixture(0, 0);
        Check(result != null && result.Components != null && result.Components.All(c => c.Curve != null), "FSA blank refused");
        double area = result.Components.Sum(c => c.Curve.Sum());
        // A flat continuum contains no line area. Allow a small numerical residue.
        Near(0, area, 1, "FSA blank false signal");
    }
    public static void TestFsaSingleAndAbsentComponent()
    {
        foreach (bool firstOnly in new[] { true, false })
        {
            var result = AnalyzeMixture(firstOnly ? 800 : 0, firstOnly ? 0 : 800);
            Check(result != null && result.Components != null, "FSA single refused");
            string present = firstOnly ? "A" : "B";
            string absent = firstOnly ? "B" : "A";
            var found = result.Components.SingleOrDefault(c => c.Name == present);
            var missing = result.Components.SingleOrDefault(c => c.Name == absent);
            Check(found != null && found.Curve != null, "FSA single missed");
            double expected = 800 * 6 * Math.Sqrt(Math.PI / (4 * Math.Log(2)));
            Near(expected, found.Curve.Sum(), expected * 0.04, "single area");
            Check(missing == null || (missing.Curve != null && missing.Curve.Sum() < 1),
                "FSA invented absent component");
        }
    }

    public static void TestMatrixBinding()
    {
        var geometry = new GeometryModel { SourceType = GeometrySourceType.Point, PointDistance = 100,
            CrystalHeight = 30, CrystalDiameter = 30 };
        var options = new ResponseMatrixOptions();
        var stamped = new ResponseMatrix { Normalization = ResponseMatrix.NormalizationOf(geometry), Options = options,
            Stamp = ResponseMatrix.ComputeStamp(geometry, options) };
        Check(stamped.IsValidFor(geometry), "matching matrix refused");
        geometry.CrystalHeight = 50;
        Check(!stamped.IsValidFor(geometry), "foreign geometry accepted");

        var analyzer = new FsaAnalyzer();
        var matrix = new ResponseMatrix();
        FsaMatrixBinding.Bind(analyzer, null, matrix);
        Check(object.ReferenceEquals(analyzer.ResponseMatrix, matrix), "matrix not bound");
        Check(!analyzer.BackscatterWithMatrix, "no geometry has no shield");
        FsaMatrixBinding.Bind(analyzer, null, null);
        Check(object.ReferenceEquals(analyzer.ResponseMatrix, matrix), "null binding replaced matrix");
    }
}
