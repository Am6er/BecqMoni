using System;
using System.IO;
using System.Xml.Serialization;
using BecquerelMonitor;
using BecquerelMonitor.EfficiencyMaker;
using BecquerelMonitor.Utils;

static class TimeChainRiskTests
{
    static void Check(bool ok, string detail)
    {
        if (!ok) throw new InvalidDataException(detail);
    }

    static EnergySpectrum Copy(EnergySpectrum s)
    {
        using (var stream = new MemoryStream())
        {
            var serializer = new XmlSerializer(typeof(EnergySpectrum));
            serializer.Serialize(stream, s);
            stream.Position = 0;
            return (EnergySpectrum)serializer.Deserialize(stream);
        }
    }

    public static void TestDeviceClockPendingAndRecovery()
    {
        var s = new EnergySpectrum(1, 2) { TotalPulseCount = 1 };
        s.SetDeviceLiveTime(0, 0);
        Check(s.Exposure.Status == LiveTimeStatus.Pending && s.HasUnreliableLiveTime &&
            s.EffectiveLiveTime == 0, "zero clock must stay pending");
        s.SetDeviceLiveTime(2, 0, 0.25);
        Check(s.Exposure.Status == LiveTimeStatus.Pending && s.EffectiveLiveTime == 0,
            "unreported clock must not fall back to real time");
        s.SetDeviceLiveTime(4, 3, 0.25);
        Check(s.Exposure.Status == LiveTimeStatus.HighDeadTime && s.EffectiveLiveTime == 3,
            "warning threshold recovery");
        s.Initialize();
        s.SetDeviceLiveTime(2, 2, 0.25);
        Check(s.Exposure.Status == LiveTimeStatus.Valid && s.EffectiveLiveTime == 2,
            "fresh clock remained pending");
    }

    public static void TestSeparatedOverloads()
    {
        var s = new EnergySpectrum(1, 2) { TotalPulseCount = 40 };
        s.SetCalculatedLiveTime(10, 0.125);
        s.TotalPulseCount = 48;
        s.SetCalculatedLiveTime(11, 0.125);
        s.SetCalculatedLiveTime(11, 0.125);
        s.TotalPulseCount = 49;
        s.SetCalculatedLiveTime(12, 0.125);
        s.TotalPulseCount = 57;
        s.SetCalculatedLiveTime(13, 0.125);
        var x = s.Exposure;
        Check(s.HasUnreliableLiveTime && s.EffectiveLiveTime == 0 &&
            x.OverloadIntervals == 2 && x.OverloadSeconds == 2 &&
            x.FirstOverloadSecond == 10 && x.LastOverloadSecond == 13,
            "separate overload windows lost or counted twice");
    }

    public static void TestXmlContinuation()
    {
        var s = new EnergySpectrum(1, 2) { TotalPulseCount = 8, ValidPulseCount = 6 };
        s.Spectrum[1] = 6;
        s.SetCalculatedLiveTime(4, 0.125);
        var read = Copy(s);
        Check(read.EffectiveLiveTime == 3 && read.Spectrum[1] == 6 &&
            read.Exposure.Source == LiveTimeSource.Calculated, "valid XML exposure");
        read.TotalPulseCount = 10;
        read.SetCalculatedLiveTime(5, 0.125);
        Check(read.EffectiveLiveTime == 3.75 && read.Exposure.Status == LiveTimeStatus.Valid,
            "continued valid exposure");
        read.TotalPulseCount = 18;
        read.SetCalculatedLiveTime(6, 0.125);
        Check(read.HasUnreliableLiveTime && read.Exposure.OverloadIntervals == 1 &&
            read.Exposure.FirstOverloadSecond == 5 && read.Exposure.LastOverloadSecond == 6,
            "continued overload window");
        var again = Copy(read);
        again.TotalPulseCount = 19;
        again.SetCalculatedLiveTime(7, 0.125);
        Check(again.HasUnreliableLiveTime && again.EffectiveLiveTime == 0 &&
            again.Exposure.Status == LiveTimeStatus.Saturated &&
            again.Exposure.OverloadIntervals == 1 && again.Exposure.OverloadSeconds == 1,
            "XML continuation lost or duplicated overload");
    }

    public static void TestClockRollbackAcrossModelSwitch()
    {
        var s = new EnergySpectrum(1, 2);
        s.SetDeviceLiveTime(20, 16);
        s.SetCalculatedLiveTime(21, 0);
        s.SetDeviceLiveTime(22, 14);
        Check(s.Exposure.Status == LiveTimeStatus.Invalid && s.EffectiveLiveTime == 0,
            "device rollback across model switch");
        s.SetDeviceLiveTime(23, 18);
        Check(s.HasUnreliableLiveTime && s.EffectiveLiveTime == 0, "invalid clock not latched");
        s.Initialize();
        s.SetDeviceLiveTime(3, 2);
        Check(s.Exposure.Status == LiveTimeStatus.Valid && s.EffectiveLiveTime == 2,
            "new acquisition inherited clock rollback");
    }

    public static void TestCombinedOverloadOffsets()
    {
        var a = new EnergySpectrum(1, 2) { TotalPulseCount = 8 };
        a.SetCalculatedLiveTime(4, 0.125);
        var b = new EnergySpectrum(1, 2) { TotalPulseCount = 8 };
        b.SetCalculatedLiveTime(1, 0.125);
        var combined = LiveTimeRecord.Combine(a, b);
        Check(combined.Source == LiveTimeSource.Combined && combined.Status == LiveTimeStatus.Saturated &&
            combined.OverloadIntervals == 1 && combined.OverloadSeconds == 1 &&
            combined.FirstOverloadSecond == 4 && combined.LastOverloadSecond == 5,
            "combined overload timestamp not offset");
        Check(b.Exposure.FirstOverloadSecond == 0 && b.Exposure.LastOverloadSecond == 1,
            "combine changed input exposure");
    }

    public static void TestSavedOverloadBlocksConsumers()
    {
        var sample = new EnergySpectrum(1, 1024) {
            TotalPulseCount = 7, ValidPulseCount = 7,
            EnergyCalibration = new PolynomialEnergyCalibration()
        };
        sample.Spectrum[600] = 7;
        sample.SetCalculatedLiveTime(1, 0.125);
        var curve = new EfficiencyConfigData("synthetic") {
            Curve = new System.Collections.Generic.List<ROIEfficiencyData> {
                new ROIEfficiencyData { Energy = 100, Efficiency = 0.1 },
                new ROIEfficiencyData { Energy = 1000, Efficiency = 0.1 }
            },
            Geometry = new GeometryModel { SourceType = GeometrySourceType.Point, PointDistance = 100,
                CrystalHeight = 30, CrystalDiameter = 30 }
        };
        var manager = new DoseRateManager(new GlobalConfigManager { GlobalConfig = new GlobalConfigInfo() });
        var input = DoseRateInput.Of(curve, null);
        var healthyDose = manager.Calculate(new ResultData { EnergySpectrum = sample }, input);
        Check(healthyDose != null && string.IsNullOrEmpty(healthyDose.Refusal) && healthyDose.Rate > 0,
            "healthy dose refused");
        sample.TotalPulseCount = 8;
        sample.SetCalculatedLiveTime(1, 0.125);
        var restored = Copy(sample);
        var roi = new MeasurementResultCollection {
            ResultData = new ResultData { EnergySpectrum = restored }, MeasurementTime = 1, LiveTime = 1
        };
        Check(roi.CountingTime == 0 && restored.EffectiveLiveTime == 0,
            "saved overload accepted by ROI");
        var bg = new EnergySpectrum(1, 1024) { MeasurementTime = 2, LiveTime = 2,
            EnergyCalibration = sample.EnergyCalibration.Clone() };
        bg.Spectrum[600] = 3;
        var net = new SpectrumAriphmetics(restored).Substract(bg);
        Check(net.Spectrum[600] == 7 && net.TotalPulseCount == 8,
            "saved overload subtracted background");
        var dose = manager.Calculate(new ResultData { EnergySpectrum = restored }, input);
        Check(dose != null && !string.IsNullOrEmpty(dose.Refusal), "saved overload accepted by dose");
    }
}
