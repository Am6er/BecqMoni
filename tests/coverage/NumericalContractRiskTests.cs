using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using BecquerelMonitor;
using BecquerelMonitor.EfficiencyMaker;
using BecquerelMonitor.FullSpectrumAnalysis;
using BecquerelMonitor.FWHMPeakDetector;
using BecquerelMonitor.Utils;

static class NumericalContractRiskTests
{
    static void Check(bool ok, string why)
    {
        if (!ok) throw new InvalidOperationException(why);
    }

    static void Near(double expected, double actual, double tolerance, string why)
    {
        Check(!double.IsNaN(actual) && Math.Abs(expected - actual) <= tolerance,
            why + " expected " + expected.ToString("R", CultureInfo.InvariantCulture)
            + " got " + actual.ToString("R", CultureInfo.InvariantCulture));
    }

    public static void TestConcaveEnergyScale()
    {
        // E(c) = -12 + 0.4c - 0.000005cВІ is increasing up to c=40000.
        var scale = new PolynomialEnergyCalibration {
            PolynomialOrder = 2, Coefficients = new[] { -12.0, 0.4, -0.000005 }
        };
        Check(scale.CheckCalibration(8192), "concave scale rejected");
        foreach (double c in new[] { 0.0, 0.5, 37.25, 2048.125, 8191.5 })
        {
            double e = -12 + 0.4 * c - 0.000005 * c * c;
            Near(e, scale.ChannelToEnergy(c), 1e-10, "concave energy");
            // Near c=0 cancellation in the quadratic inverse costs a few ulps.
            Near(c, PolynomialEnergyCalibration.ChannelOf(scale, e, 8192), 1e-7, "concave inverse");
        }
        Check(!scale.CheckCalibration(41000), "folded scale accepted");
    }

    public static void TestQuadraticWidthRebin()
    {
        var width = new SqrtFwhmCalibration { Coefficients = new[] { 9.0, 0.125, 0.00025 } };
        // Original channel x = 4j + 1.5; widths in rebinned channels divide by 4.
        width.RescaleCoefficients(4, 1.5);
        foreach (double j in new[] { 0.0, 0.5, 32, 127.25, 511 })
        {
            double x = 4 * j + 1.5;
            double f = Math.Sqrt(9 + 0.125 * x + 0.00025 * x * x) / 4;
            Near(f, width.ChannelToFwhm(j), 1e-12, "rebinned FWHM");
            Near(j, width.FwhmToChannel(f), 1e-8, "rebinned inverse FWHM");
        }
    }

    static EfficiencyConfigData Curve(params ROIEfficiencyData[] points)
    {
        return new EfficiencyConfigData("synthetic") { Curve = points.ToList() };
    }

    static ROIEfficiencyData Point(double e, double v, double err)
    {
        return new ROIEfficiencyData { Energy = e, Efficiency = v, ErrorPercent = err };
    }

    public static void TestEfficiencyFloorAndLineCoefficient()
    {
        // Unsorted points and a duplicate test the same curve as consumed by activity.
        // On [100, 400] epsilon grows as EВІ; 25% of the maximum is at 200 keV.
        var config = Curve(Point(400, 0.16, 8), Point(100, 0.01, 2),
                           Point(400, 0.08, 30), Point(800, 0.08, 12));
        var curve = FsaEfficiency.FromConfig(config);
        Check(curve != null, "curve refused");
        Near(200, curve.FloorAtFraction(0.25), 1e-9, "first floor crossing");
        Near(100, curve.FloorAtFraction(0.01), 1e-9, "floor at first point");
        Near(0, curve.FloorAtFraction(0), 0, "invalid floor");
        double eps, error;
        Check(curve.TryEval(200, out eps, out error), "midpoint refused");
        Near(0.04, eps, 1e-14, "log-log efficiency");
        Near(5, error, 1e-12, "relative error interpolation");
        var coeff = BecquerelCoefficient.ForLine(200, 25, config);
        Check(coeff.Ok, "line coefficient refused");
        Near(100, coeff.Value, 1e-10, "Bq per cps");
        Near(5, coeff.Error, 1e-10, "Bq per cps uncertainty");
        Check(!BecquerelCoefficient.ForLine(801, 25, config).Ok, "activity extrapolated");
    }

    public static void TestRoiBackgroundVariance()
    {
        // Independent Poisson counts. Background is scaled by 3/2 in counts,
        // hence its variance by (3/2)^2. Negative net counts remain observable.
        Near(-20, ROIAriphmetics.CalculateNetCount(100, 30, 80, 20), 1e-12, "negative net");
        Near(1.96 * Math.Sqrt(100 + 2.25 * 80),
            ROIAriphmetics.CalculateNetCountError(100, 30, 80, 20, 1.96), 1e-12, "net uncertainty");
        Near(-4, ROIAriphmetics.CalculateActivity(6, 100, 30, 80, 20), 1e-12, "negative activity");
        double expectedError = 1.96 * Math.Sqrt(36 * 280 / 900.0 + Math.Pow((-20 / 30.0) * 0.3, 2));
        Near(expectedError, ROIAriphmetics.CalculateActivityError(6, 0.3, 100, 30, 80, 20, 1.96),
            1e-12, "activity uncertainty");
        Near(100, ROIAriphmetics.CalculateNetCount(100, 30, 80, 0), 0, "no background time");
        Near(10, ROIAriphmetics.CalculateNetCountError(100, 30, 80, 0, 1), 0, "no background variance");
    }

    public static void TestRoiDetectionLimits()
    {
        // For bg=80 over 20s, fg=30s, variance under null is 120 + 180 = 300.
        double z = 1.645, sigma = Math.Sqrt(300);
        Near(z * sigma, ROIAriphmetics.CalculateLc(80, 20, 30, z), 1e-11, "critical count");
        Near(z * z + 2 * z * sigma, ROIAriphmetics.CalculateLd(80, 20, 30, z), 1e-11, "detection count");
        Near(-20 + z * Math.Sqrt(280), ROIAriphmetics.CalculateLu(100, 30, 80, 20, z) * 1.0,
            1e-11, "upper count limit");
    }

    public static void TestPeakOnSlopedContinuum()
    {
        var spectrum = new EnergySpectrum(1, 256);
        // Linear continuum has no local maximum; sigma=6/sqrt(8 ln 2).
        double sigma = 6 / Math.Sqrt(8 * Math.Log(2));
        for (int c = 0; c < 256; c++)
            spectrum.Spectrum[c] = (int)Math.Round(30 + c * 0.25
                + 180 * Math.Exp(-0.5 * Math.Pow((c + 0.5 - 72) / sigma, 2))
                + 80 * Math.Exp(-0.5 * Math.Pow((c + 0.5 - 172) / sigma, 2)));
        var filter = new PeakFilter(new SimpleSqrtFwhmCalibration { Coefficients = new[] { 36.0, 0.0 } });
        var finder = new PeakFinder(new Spectrum(spectrum), filter, 5);
        finder.find_peaks(20, 230, 3, 10);
        Check(finder.centroids != null && finder.centroids.Length == 2, "sloped continuum peak count");
        var centers = finder.centroids.OrderBy(x => x).ToArray();
        Near(72, centers[0], 1, "first peak on continuum");
        Near(172, centers[1], 1, "weak peak on continuum");
    }

    public static void TestResponseMatrixInterpolatedFeatures()
    {
        // Distinct line and continuum positions must scale together between incident energies.
        var low = new float[129]; var high = new float[129];
        low[20] = 0.25f; low[40] = 0.75f;
        high[40] = 0.5f; high[80] = 0.5f;
        var matrix = new ResponseMatrix { Energies = new[] { 40.0, 80.0 }, BinKev = 1,
            Rows = new[] { low, high } };
        var row = matrix.Evaluate(60, 129);
        Near(1, row.Sum(), 1e-12, "interpolated response area");
        Near(0.375, row[30], 1e-12, "scaled lower feature");
        Near(0.625, row[60], 1e-12, "scaled full energy feature");
        Near(0, row[40], 1e-12, "unscaled feature absent");
    }

    public static void TestFsaEfficiencyLineRatios()
    {
        const int n = 256;
        var spectrum = new EnergySpectrum(1, n) {
            EnergyCalibration = new PolynomialEnergyCalibration(), LiveTime = 100
        };
        double sigma = 6 / Math.Sqrt(8 * Math.Log(2));
        for (int c = 0; c < n; c++)
            spectrum.Spectrum[c] = (int)Math.Round(20
                + 1000 * Math.Exp(-0.5 * Math.Pow((c - 64) / sigma, 2))
                + 4000 * Math.Exp(-0.5 * Math.Pow((c - 160) / sigma, 2)));
        var component = new FsaComponent("double", FsaComponentKind.Single);
        component.Lines.Add(new FsaLine("double", 64, 100));
        component.Lines.Add(new FsaLine("double", 160, 100));
        var efficiency = FsaEfficiency.FromConfig(Curve(Point(64, 0.1, 0), Point(160, 0.4, 0)));
        var analyzer = new FsaAnalyzer {
            MinEnergy = 30, MaxEnergy = 220, RequireGeometry = false,
            CascadeSumming = false, CascadeSumPeaks = false, Backscatter = false, PileUp = false,
            PartialResidualGate = false, RefitZ = 0, HuberM = 0
        };
        var result = analyzer.Analyze(spectrum, null,
            new SimpleSqrtFwhmCalibration { Coefficients = new[] { 36.0, 0.0 } },
            new List<FsaComponent> { component }, efficiency);
        Check(result != null && result.Components != null, "FSA efficiency fit refused");
        var fitted = result.Components.Single(c => c.Name == "double").Curve;
        double low = fitted.Skip(45).Take(39).Sum();
        double high = fitted.Skip(141).Take(39).Sum();
        Check(low > 1000, "FSA low line absent");
        // Equal emission probabilities, efficiencies 0.1 and 0.4. Both peaks
        // have the same width, so their integrated areas must be in ratio 1:4.
        Near(4, high / low, 1e-8, "FSA efficiency line ratio");
    }

    public static void TestDoseDistanceAndExposure()
    {
        var config = Curve(Point(100, 0.1, 0), Point(1000, 0.1, 0));
        config.Geometry = new GeometryModel {
            SourceType = GeometrySourceType.Point, PointDistance = 100,
            CrystalHeight = 30, CrystalDiameter = 30
        };
        var spectrum = new EnergySpectrum(1, 1024) {
            EnergyCalibration = new PolynomialEnergyCalibration(), LiveTime = 10, MeasurementTime = 20
        };
        spectrum.Spectrum[600] = 1000;
        spectrum.TotalPulseCount = spectrum.ValidPulseCount = 1000;
        var data = new ResultData { EnergySpectrum = spectrum, Efficiency = config };
        var manager = new DoseRateManager(new GlobalConfigManager { GlobalConfig = new GlobalConfigInfo() });
        var first = manager.Calculate(data, DoseRateInput.Of(config, null));
        Check(first != null && string.IsNullOrEmpty(first.Refusal) && first.Rate > 0, "near dose refused");
        config.Geometry.PointDistance = 200;
        var far = manager.Calculate(data, DoseRateInput.Of(config, null));
        Check(far != null && string.IsNullOrEmpty(far.Refusal), "far dose refused");
        // Point distances are measured to the front face. The crystal centre
        // is 1.5 cm farther away, so the fluence scales as (11.5 / 21.5)^2.
        Near(first.Rate * Math.Pow(11.5 / 21.5, 2), far.Rate, first.Rate * 1e-10, "point dose distance");
        spectrum.LiveTime = 20;
        var longer = manager.Calculate(data, DoseRateInput.Of(config, null));
        Check(longer != null && string.IsNullOrEmpty(longer.Refusal), "long exposure dose refused");
        Near(far.Rate / 2, longer.Rate, far.Rate * 1e-10, "dose uses live time");
    }
}
