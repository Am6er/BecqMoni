using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.Serialization;
using BecquerelMonitor;
using BecquerelMonitor.Utils;

static class ArithmeticChainRiskTests
{
    static void Check(bool ok, string detail)
    {
        if (!ok) throw new InvalidOperationException(detail);
    }

    static EnergySpectrum Make(int[] bins, double step = 1, double live = 8, double real = 10)
    {
        long n = bins.Sum(x => (long)x);
        return new EnergySpectrum(1, bins.Length) {
            Spectrum = bins, ValidPulseCount = n, TotalPulseCount = n + 2,
            MeasurementTime = real, LiveTime = live,
            EnergyCalibration = new PolynomialEnergyCalibration {
                PolynomialOrder = 1, Coefficients = new[] { 0.0, step }
            }
        };
    }

    static DocEnergySpectrum Doc(EnergySpectrum s)
    {
        var doc = (DocEnergySpectrum)FormatterServices.GetUninitializedObject(typeof(DocEnergySpectrum));
        var file = new ResultDataFile();
        file.ResultDataList.Add(new ResultData { EnergySpectrum = s, PulseCollection = new PulseCollection() });
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        typeof(DocEnergySpectrum).GetField("resultDataFile", flags).SetValue(doc, file);
        typeof(DocEnergySpectrum).GetField("activeResultDataIndex", flags).SetValue(doc, 0);
        return doc;
    }

    public static void TestSequentialCombinePreservesInputs()
    {
        var a = Make(new[] { 1, 2, 3 });
        var b = Make(new[] { 4, 5, 6 }, live: 6, real: 9);
        var c = Make(new[] { 7, 8, 9 }, live: 3, real: 5);
        var target = Doc(a);
        var op = new SpectrumAriphmetics(target);
        {
            Check(op.CombineWith(Doc(b)) == target && op.CombineWith(Doc(c)) == target, "sequential combine refused");
            Check(a.Spectrum.SequenceEqual(new[] { 12, 15, 18 }) && a.ValidPulseCount == 45 &&
                a.TotalPulseCount == 51 && a.LiveTime == 17 && a.MeasurementTime == 24, "sequential totals");
            Check(b.Spectrum.SequenceEqual(new[] { 4, 5, 6 }) && c.Spectrum.SequenceEqual(new[] { 7, 8, 9 }) &&
                b.LiveTime == 6 && c.MeasurementTime == 5, "source changed");
        }
    }

    public static void TestEnergyClippingAndBackground()
    {
        var source = Make(new[] { 0, 10, 20, 10 }, 1, 4);
        var target = Make(new[] { 20, 40 }, 2, 8);
        var mapped = SpectrumAriphmetics.BackgroundInScaleOf(source, target);
        Check(mapped.Spectrum.SequenceEqual(new[] { 5, 30 }) && mapped.ValidPulseCount == 35 &&
            mapped.LiveTime == 4 && mapped.MeasurementTime == 10, "energy clipping balance");
        var net = new SpectrumAriphmetics(target).Substract(source);
        Check(net.Spectrum.SequenceEqual(new[] { 10, 0 }) && net.ValidPulseCount == 10 &&
            source.Spectrum.SequenceEqual(new[] { 0, 10, 20, 10 }) &&
            target.Spectrum.SequenceEqual(new[] { 20, 40 }), "scaled background subtraction");
    }

    public static void TestNonIntegralChannelResampling()
    {
        var source = Make(new[] { 1, 2, 3, 4, 5 });
        var small = SpectrumAriphmetics.ConcatSpectrum(source, 3);
        var large = SpectrumAriphmetics.RestoreSpectrum(small, 7);
        Check(small.Spectrum.SequenceEqual(new[] { 2, 5, 8 }) && small.ValidPulseCount == 15 &&
            large.Spectrum.SequenceEqual(new[] { 1, 1, 1, 3, 2, 4, 3 }) && large.ValidPulseCount == 15 && large.TotalPulseCount == 17 &&
            large.LiveTime == 8 && large.MeasurementTime == 10, "nonintegral channel conservation");
        Check(source.Spectrum.SequenceEqual(new[] { 1, 2, 3, 4, 5 }) &&
            small.Spectrum.SequenceEqual(new[] { 2, 5, 8 }), "resampling modified input");
    }

    public static void TestOverflowLeavesBothSpectraIntact()
    {
        var a = Make(new[] { 1, int.MaxValue, 0 });
        var b = Make(new[] { 2, 1, 0 });
        var target = Doc(a);
        var probe = AppUi.Probe;
        try
        {
            AppUi.Probe = (kind, message, caption) => false;
            var op = new SpectrumAriphmetics(target);
            Check(op.CombineWith(Doc(b)) == null, "overflow accepted");
            Check(a.Spectrum.SequenceEqual(new[] { 1, int.MaxValue, 0 }) &&
                b.Spectrum.SequenceEqual(new[] { 2, 1, 0 }) && a.ValidPulseCount == int.MaxValue + 1L &&
                a.LiveTime == 8 && a.MeasurementTime == 10, "overflow partially published");
        }
        finally { AppUi.Probe = probe; }
    }

    public static void TestNormalizationThenResampling()
    {
        var curve = new EfficiencyConfigData { Curve = new List<ROIEfficiencyData> {
            new ROIEfficiencyData { Energy = 1, Efficiency = 0.5 },
            new ROIEfficiencyData { Energy = 2, Efficiency = 0.5 },
            new ROIEfficiencyData { Energy = 4, Efficiency = 0.5 }
        } };
        var source = Make(new[] { 9, 2, 3, 4, 5, 9 });
        var norm = SpectrumAriphmetics.NormalizeSpectrum(source, curve);
        var reduced = SpectrumAriphmetics.ConcatSpectrum(norm, 3);
        Check(norm.Spectrum.SequenceEqual(new[] { 0, 4, 6, 8, 10, 0 }) &&
            reduced.Spectrum.SequenceEqual(new[] { 4, 14, 10 }) && reduced.ValidPulseCount == 28 &&
            reduced.LiveTime == 8 && source.Spectrum.SequenceEqual(new[] { 9, 2, 3, 4, 5, 9 }),
            "normalization and resampling");
    }

    public static void TestCombinedExposureSurvivesRebin()
    {
        var a = Make(new[] { 1, 2, 3, 4 });
        var b = Make(new[] { 2, 3, 4, 5 });
        b.SetCalculatedLiveTime(1, 0.125);
        var target = Doc(a);
        var op = new SpectrumAriphmetics(target);
            Check(op.CombineWith(Doc(b)) == target, "overloaded combine refused");
        var reduced = SpectrumAriphmetics.ConcatSpectrum(a, 2);
        Check(reduced.Spectrum.SequenceEqual(new[] { 8, 16 }) && reduced.HasUnreliableLiveTime &&
            reduced.EffectiveLiveTime == 0 && reduced.MeasurementTime == 11 &&
            reduced.Exposure != null && !ReferenceEquals(reduced.Exposure, a.Exposure), "rebin lost exposure");
    }
}
