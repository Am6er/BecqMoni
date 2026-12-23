using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.Serialization;
using BecquerelMonitor;
using BecquerelMonitor.Properties;
using BecquerelMonitor.Utils;

static class ArithmeticRiskTests
{
    static void Check(bool ok, string error)
    {
        if (!ok) throw new InvalidOperationException(error);
    }

    static EnergySpectrum Make(int[] bins, double step = 1, double live = 9)
    {
        long sum = bins.Sum(x => (long)x);
        return new EnergySpectrum(1, bins.Length) {
            Spectrum = bins, ValidPulseCount = sum, TotalPulseCount = sum + 3,
            LiveTime = live, MeasurementTime = 10,
            EnergyCalibration = new PolynomialEnergyCalibration { Coefficients = new[] { 0.0, step } }
        };
    }

    static DocEnergySpectrum Doc(EnergySpectrum spectrum)
    {
        var doc = (DocEnergySpectrum)FormatterServices.GetUninitializedObject(typeof(DocEnergySpectrum));
        var file = new ResultDataFile();
        file.ResultDataList.Add(new ResultData { EnergySpectrum = spectrum, PulseCollection = new PulseCollection() });
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        typeof(DocEnergySpectrum).GetField("resultDataFile", flags).SetValue(doc, file);
        typeof(DocEnergySpectrum).GetField("activeResultDataIndex", flags).SetValue(doc, 0);
        return doc;
    }

    public static void TestCombineAtomic()
    {
        var a = Make(new[] { 2, 0, int.MaxValue - 1, 0 });
        var b = Make(new[] { 1, 0, 2, 0 });
        var target = Doc(a);
        var source = Doc(b);
        source.ActiveResultData.PulseCollection.Add(new Pulse(1, 2, 1));
        var op = new SpectrumAriphmetics(target);
        var probe = AppUi.Probe;
        int warnings = 0;
        try
        {
            AppUi.Probe = (kind, message, caption) =>
            {
                if (message == Resources.ERRChannelLimit) ++warnings;
                return false;
            };
            Check(op.CombineWith(source) == null && warnings == 1, "combine overflow accepted");
            Check(a.Spectrum.SequenceEqual(new[] { 2, 0, int.MaxValue - 1, 0 }) && a.MeasurementTime == 10 &&
                a.LiveTime == 9 && a.ValidPulseCount == int.MaxValue + 1L && a.TotalPulseCount == int.MaxValue + 4L &&
                target.ActiveResultData.PulseCollection.Pulses.Count == 0, "partial combine");
            b.Spectrum[2] = 1;
            b.TotalPulseCount--;
            b.ValidPulseCount--;
            target.ActiveResultData.ResultDataStatus.TotalTime = TimeSpan.MaxValue;
            source.ActiveResultData.ResultDataStatus.TotalTime = TimeSpan.FromTicks(1);
            Check(op.CombineWith(source) == null && warnings == 2 && a.Spectrum[0] == 2 &&
                a.MeasurementTime == 10 && target.ActiveResultData.PulseCollection.Pulses.Count == 0, "partial time overflow");
            target.ActiveResultData.ResultDataStatus.TotalTime = TimeSpan.Zero;
            Check(op.CombineWith(source) == target && a.Spectrum[2] == int.MaxValue && a.Spectrum[0] == 3 &&
                a.LiveTime == 18 && a.MeasurementTime == 20 && a.ValidPulseCount == int.MaxValue + 3L &&
                a.TotalPulseCount == int.MaxValue + 9L && target.ActiveResultData.PulseCollection.Pulses.Count == 1 &&
                !ReferenceEquals(target.ActiveResultData.PulseCollection[0], source.ActiveResultData.PulseCollection[0]),
                "successful combine counters");
        }
        finally { AppUi.Probe = probe; op.Dispose(); }
    }

    public static void TestCombineRefusals()
    {
        var old = AppUi.Probe;
        try
        {
            int warnings = 0;
            AppUi.Probe = (kind, message, caption) => { ++warnings; return false; };
            var target = Doc(Make(new[] { 4 }, 2));
            var source = Doc(Make(new[] { 3 }, 1));
            var op = new SpectrumAriphmetics(target);
            Check(op.CombineWith(source) == null && warnings == 1, "one channel rebin accepted");
            var status = target.ActiveResultData.ResultDataStatus;
            status.Recording = true;
            source = Doc(Make(new[] { 3 }, 2));
            Check(op.CombineWith(source) == null && warnings == 2 &&
                target.ActiveResultData.EnergySpectrum.Spectrum[0] == 4 &&
                target.ActiveResultData.EnergySpectrum.MeasurementTime == 10, "combined live target");
            status.Recording = false;
            Check(op.CombineWith(source) == target && target.ActiveResultData.EnergySpectrum.Spectrum[0] == 7,
                "combine after stop");
            op.Dispose();
        }
        finally { AppUi.Probe = old; }
    }

    public static void TestCombineWithOverload()
    {
        var a = Make(new[] { 4, 0 });
        var b = Make(new[] { 8, 0 });
        b.SetCalculatedLiveTime(1, 0.125);
        Check(new SpectrumAriphmetics(a).Substract(b).HasUnreliableLiveTime, "invalid subtraction lost marker");
        var target = Doc(a);
        var op = new SpectrumAriphmetics(target);
        Check(op.CombineWith(Doc(b)) == target, "combine raw spectra");
        op.Dispose();
        Check(a.Spectrum[0] == 12 && a.EffectiveLiveTime == 0 && a.Exposure.FirstOverloadSecond == 10 &&
            a.Exposure.LastOverloadSecond == 11 && b.Exposure.FirstOverloadSecond == 0, "combined overload history");
    }

    public static void TestCombineDifferentScales()
    {
        // Source centres 1 and 3 lie exactly on target edges. Each splits 5+5.
        var a = Make(new int[4], 2);
        var b = Make(new[] { 0, 10, 20, 10 }, 1, 0);
        var target = Doc(a);
        var other = Doc(b);
        other.ActiveResultData.PulseCollection.Add(new Pulse(1, 1, 1));
        var op = new SpectrumAriphmetics(target);
        Check(op.CombineWith(other) == target && a.Spectrum.SequenceEqual(new[] { 5, 30, 5, 0 }) &&
            a.ValidPulseCount == 40 && a.TotalPulseCount == 46 && a.LiveTime == 0 && a.EffectiveLiveTime == 20 &&
            target.ActiveResultData.PulseCollection.Pulses.Count == 0,
            "combine centre mismatch " + string.Join(",", a.Spectrum));
        op.Dispose();
    }

    static void MustRefuse(Action action, string message)
    {
        try { action(); }
        catch (OverflowException) { return; }
        throw new Exception(message);
    }

    public static void TestNormalizeLimit()
    {
        var curve = new EfficiencyConfigData { Curve = new List<ROIEfficiencyData> {
            new ROIEfficiencyData { Energy = 1, Efficiency = 1 },
            new ROIEfficiencyData { Energy = 2, Efficiency = 0.5 },
            new ROIEfficiencyData { Energy = 4, Efficiency = 0.25 }
        } };
        var a = Make(new[] { 5, int.MaxValue, 13, 0, 10, 5 });
        var norm = SpectrumAriphmetics.NormalizeSpectrum(a, curve);
        Check(norm.Spectrum.SequenceEqual(new[] { 0, int.MaxValue, 26, 0, 40, 0 }) &&
            norm.ValidPulseCount == int.MaxValue + 66L && a.Spectrum[0] == 5, "normalization boundary");
        a.Spectrum[4] = int.MaxValue;
        MustRefuse(() => SpectrumAriphmetics.NormalizeSpectrum(a, curve), "normalized overflow hidden");
        Check(a.Spectrum[4] == int.MaxValue, "changed input on normalization refusal");
    }

    public static void TestResamplingLimit()
    {
        var a = Make(new[] { 10, 2, 4, 0 });
        var merged = SpectrumAriphmetics.ConcatSpectrum(a, 2);
        var expanded = SpectrumAriphmetics.RestoreSpectrum(merged, 4);
        Check(merged.Spectrum.SequenceEqual(new[] { 12, 4 }) && expanded.Spectrum.SequenceEqual(new[] { 6, 6, 2, 2 }) &&
            merged.ValidPulseCount == 16 && expanded.ValidPulseCount == 16 && expanded.TotalPulseCount == 19 &&
            expanded.LiveTime == 9, "resampling rejected events");
        var huge = Make(new[] { int.MaxValue, int.MaxValue, 0, 0 });
        MustRefuse(() => SpectrumAriphmetics.ConcatSpectrum(huge, 2), "folded bin wrapped");
        MustRefuse(() => SpectrumAriphmetics.BackgroundInScaleOf(huge, Make(new int[2], 2)), "background bin wrapped");
        huge.LiveTime = 1;
        Check(new SpectrumAriphmetics(a).Substract(huge).Spectrum.SequenceEqual(new[] { 0, 0, 4, 0 }),
            "large negative net");
    }

    public static void TestQuadraticRebin()
    {
        // E(i) = i² + i. Centres 0, 2, 6, 12 give edges -1, 1, 4, 9, 15.
        // 30 counts on [1,4] and 50 on [4,9] give a uniform density of 10.
        var from = new PolynomialEnergyCalibration { PolynomialOrder = 2, Coefficients = new[] { 0.0, 1, 1 } };
        var to = new PolynomialEnergyCalibration { Coefficients = new[] { 0.0, 2 } };
        var actual = SpectrumAriphmetics.RebinByEnergy(new[] { 0, 30, 50, 0 }, from, to, 6);
        Check(actual.SequenceEqual(new double[] { 0, 20, 20, 20, 20, 0 }), "quadratic overlap");
    }
}
