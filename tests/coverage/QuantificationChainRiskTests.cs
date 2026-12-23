using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.Serialization;
using BecquerelMonitor;
using BecquerelMonitor.Utils;
using BecquerelMonitor.EfficiencyMaker;

static class QuantificationChainRiskTests
{
    const BindingFlags Flags = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
    static void Check(bool ok, string detail) { if (!ok) throw new InvalidOperationException(detail); }
    static void Near(double a, double b, string detail)
    {
        Check(!double.IsNaN(b) && Math.Abs(a - b) <= 1e-10 * Math.Max(1, Math.Abs(a)), detail + " actual=" + b);
    }
    static PolynomialEnergyCalibration Scale()
    {
        return new PolynomialEnergyCalibration { PolynomialOrder = 1, Coefficients = new[] { 600.0, 1.0 } };
    }
    static EnergySpectrum Spectrum(int[] counts, double live, double real)
    {
        long total = counts.Sum(x => (long)x);
        return new EnergySpectrum(1, counts.Length) { Spectrum = counts, EnergyCalibration = Scale(),
            LiveTime = live, MeasurementTime = real, TotalPulseCount = total, ValidPulseCount = total };
    }
    static EfficiencyConfigData Curve(double eps)
    {
        return new EfficiencyConfigData("synthetic") { Geometry = new GeometryModel { SourceType = GeometrySourceType.Point, PointDistance = 100, CrystalHeight = 30, CrystalDiameter = 30 }, Curve = new List<ROIEfficiencyData> {
            new ROIEfficiencyData { Energy = 100, Efficiency = eps, ErrorPercent = 0 },
            new ROIEfficiencyData { Energy = 1000, Efficiency = eps, ErrorPercent = 0 } } };
    }
    static void Set(object o, string field, object value) { o.GetType().GetField(field, Flags).SetValue(o, value); }
    static object Analytics(EnergySpectrumView view)
    {
        typeof(EnergySpectrumView).GetMethod("EnsureSelectionAnalytics", Flags).Invoke(view, null);
        return typeof(EnergySpectrumView).GetField("selectionAnalytics", Flags).GetValue(view);
    }
    static double Number(object o, string field) => (double)o.GetType().GetProperty(field).GetValue(o);
    static EnergySpectrumView View(ResultData data)
    {
        var v = (EnergySpectrumView)FormatterServices.GetUninitializedObject(typeof(EnergySpectrumView));
        Set(v, "energySpectrum", data.EnergySpectrum);
        Set(v, "energyCalibration", data.EnergySpectrum.EnergyCalibration);
        Set(v, "baseEnergyCalibration", data.EnergySpectrum.EnergyCalibration);
        Set(v, "backgroundEnergySpectrum", data.BackgroundEnergySpectrum);
        Set(v, "backgroundEnergyCalibration", data.BackgroundEnergySpectrum?.EnergyCalibration);
        Set(v, "backgroundNumberOfChannels", data.BackgroundEnergySpectrum?.NumberOfChannels ?? 0);
        Set(v, "activeResultData", data); Set(v, "backgroundMode", BackgroundMode.Invisible);
        Set(v, "globalConfigManager", new GlobalConfigManager { GlobalConfig = new GlobalConfigInfo() });
        Set(v, "nuclideManager", new NuclideDefinitionManager { NuclideDefinitionFile = new NuclideDefinitionFile {
            NuclideDefinitions = new List<NuclideDefinition>(), NuclideSets = new List<NuclideSet>() } });
        v.SelectionStart = 0; v.SelectionEnd = 3;
        return v;
    }

    public static void TestNetCountAndVarianceTimeRatios()
    {
        Near(60, ROIAriphmetics.CalculateNetCount(100, 10, 80, 20), "net counts");
        Near(2 * Math.Sqrt(120), ROIAriphmetics.CalculateNetCountError(100, 10, 80, 20, 2), "net sigma");
        Near(-20, ROIAriphmetics.CalculateNetCount(20, 10, 80, 20), "negative net retained");
        Near(100, ROIAriphmetics.CalculateNetCount(100, 10, 80, 0), "missing background");
    }

    public static void TestActivityCoefficientUncertainty()
    {
        var c = Curve(0.1);
        c.Curve[0].ErrorPercent = c.Curve[1].ErrorPercent = 10;
        var k = BecquerelCoefficient.ForLine(600, 50, c);
        Check(k.Ok, "line coefficient refused");
        Near(20, k.Value, "line coefficient"); Near(2, k.Error, "coefficient sigma");
        Near(120, ROIAriphmetics.CalculateActivity(k.Value, 100, 10, 80, 20), "activity");
        Near(2 * Math.Sqrt(480 + 144), ROIAriphmetics.CalculateActivityError(k.Value, k.Error, 100, 10, 80, 20, 2),
            "activity combined sigma");
    }

    public static void TestLimitsIndependentReference()
    {
        double z = 1.645, bg = 80, ft = 10, bt = 20;
        double lc = z * Math.Sqrt(bg / bt / bt * (1 + bt / ft)) * ft;
        double ld = z * z + 2 * lc;
        double lu = 60 + z * Math.Sqrt(100 + 20);
        Near(lc, ROIAriphmetics.CalculateLc(bg, bt, ft, z), "critical level");
        Near(ld, ROIAriphmetics.CalculateLd(bg, bt, ft, z), "detection limit");
        Near(lu, ROIAriphmetics.CalculateLu(100, ft, bg, bt, z), "upper net count");
        Near(lu / ft * (20 + z * 2), ROIAriphmetics.CalculateActivityUpperLimit(20, 2, 100, ft, bg, bt, z),
            "upper activity");
    }

    public static void TestBackgroundLiveTimeSubtraction()
    {
        var fg = Spectrum(new[] { 20, 50, 8, 10 }, 10, 15);
        var bg = Spectrum(new[] { 8, 20, 30, 2 }, 20, 60);
        var net = new SpectrumAriphmetics(fg).Substract(bg);
        Check(net.Spectrum.SequenceEqual(new[] { 16, 40, 0, 9 }) && net.ValidPulseCount == 65,
            "live-time background subtraction");
        Check(fg.Spectrum.SequenceEqual(new[] { 20, 50, 8, 10 }) &&
            bg.Spectrum.SequenceEqual(new[] { 8, 20, 30, 2 }), "background input changed");
    }

    public static void TestSelectionRefreshAndBackgroundSwitch()
    {
        var fg = Spectrum(new[] { 10, 20, 30, 40 }, 10, 15);
        var bg = Spectrum(new[] { 2, 4, 6, 8 }, 20, 60);
        var data = new ResultData { EnergySpectrum = fg, BackgroundEnergySpectrum = bg, Visible = true };
        var v = View(data);
        var a = Analytics(v);
        Near(100, Number(a, "GrossCounts"), "selection gross");
        Near(10, Number(a, "AdjBgCounts"), "selection scaled background");
        v.SelectionStart = 1; v.SelectionEnd = 2;
        a = Analytics(v);
        Near(50, Number(a, "GrossCounts"), "changed bounds gross");
        Near(5, Number(a, "AdjBgCounts"), "changed bounds background");
        var replacement = Spectrum(new[] { 4, 8, 12, 16 }, 10, 30);
        var next = new ResultData { EnergySpectrum = fg, BackgroundEnergySpectrum = replacement, Visible = true };
        using (var horizontal = new System.Windows.Forms.HScrollBar())
        using (var vertical = new System.Windows.Forms.VScrollBar())
        {
            Set(v, "hScrollBar1", horizontal);
            Set(v, "vScrollBar1", vertical);
            v.ResultDataList = new List<ResultData> { data, next };
            v.ActiveResultDataIndex = 0;
            typeof(EnergySpectrumView).GetMethod("PrepareDrawingData", Flags).Invoke(v, new object[] { false });
            a = Analytics(v);
            Near(5, Number(a, "AdjBgCounts"), "original prepared background");
            v.ActiveResultDataIndex = 1;
            typeof(EnergySpectrumView).GetMethod("PrepareDrawingData", Flags).Invoke(v, new object[] { false });
            a = Analytics(v);
            Near(50, Number(a, "GrossCounts"), "replacement gross");
            Near(20, Number(a, "AdjBgCounts"), "replacement background");
        }
    }

    public static void TestUnreliableBackgroundInvalidatesSelection()
    {
        var fg = Spectrum(new[] { 10, 20, 30, 40 }, 10, 15);
        var bg = Spectrum(new[] { 2, 4, 6, 8 }, 20, 60);
        var data = new ResultData { EnergySpectrum = fg, BackgroundEnergySpectrum = bg, Visible = true };
        var v = View(data);
        Near(100, Number(Analytics(v), "GrossCounts"), "positive selection");
        bg.SetCalculatedLiveTime(1, 1);
        var refused = Analytics(v);
        Check(bg.HasUnreliableLiveTime && Number(refused, "GrossCounts") == 0, "unreliable background accepted");
    }

    public static void TestDoseCacheStampAndCurveChange()
    {
        var manager = new DoseRateManager(new GlobalConfigManager { GlobalConfig = new GlobalConfigInfo() });
        var c = Curve(0.1);
        var first = manager.InputOf(c);
        Check(ReferenceEquals(first, manager.InputOf(c)), "dose cache miss");
        c.UseResponseMatrix = !c.UseResponseMatrix;
        var changed = manager.InputOf(c);
        Check(!ReferenceEquals(first, changed), "dose cache ignored matrix setting");
        var other = manager.InputOf(Curve(0.2));
        double x = first.EfficiencyAt(600), y = other.EfficiencyAt(600);
        Near(0.1, x, "original efficiency"); Near(0.2, y, "replacement efficiency");
    }

    public static void TestDoseLiveTimeAndSpectrumReplacement()
    {
        var manager = new DoseRateManager(new GlobalConfigManager { GlobalConfig = new GlobalConfigInfo() });
        var c = Curve(0.1);
        c.Geometry = new GeometryModel { SourceType = GeometrySourceType.Point, PointDistance = 100,
            CrystalHeight = 30, CrystalDiameter = 30 };
        var bins = new int[1024]; bins[600] = 1000;
        var s = Spectrum(bins, 10, 20); s.EnergyCalibration = new PolynomialEnergyCalibration { PolynomialOrder = 1, Coefficients = new[] { 0.0, 1.0 } };
        var data = new ResultData { EnergySpectrum = s, Efficiency = c };
        var input = manager.InputOf(c);
        var first = manager.Calculate(data, input);
        Check(first != null && string.IsNullOrEmpty(first.Refusal) && first.Rate > 0, "initial dose refused");
        data.EnergySpectrum = Spectrum((int[])bins.Clone(), 20, 30); data.EnergySpectrum.EnergyCalibration = s.EnergyCalibration;
        var second = manager.Calculate(data, input);
        Check(second != null && string.IsNullOrEmpty(second.Refusal), "replacement dose refused");
        Near(first.Rate / 2, second.Rate, "dose live time scaling");
    }
}
