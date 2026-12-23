using System;
using System.IO;
using System.Reflection;
using System.Runtime.Serialization;
using System.Xml.Serialization;
using BecquerelMonitor;

static class ExposureRiskTests
{
    static void Check(bool ok, string error)
    {
        if (!ok) throw new InvalidDataException(error);
    }

    public static void TestShortOverload()
    {
        var s = new EnergySpectrum(1, 4) { EnergyCalibration = new PolynomialEnergyCalibration() };
        // One 10 s overload in an hour. Overall occupancy is only 10/3600.
        s.SetCalculatedLiveTime(3590, 0.125);
        s.TotalPulseCount = 80;
        s.ValidPulseCount = s.Spectrum[1] = 60;
        s.SetCalculatedLiveTime(3600, 0.125);
        s.SetCalculatedLiveTime(3600, 0.125);
        s.SetCalculatedLiveTime(3601, 0.125);
        Check(s.HasUnreliableLiveTime && s.EffectiveLiveTime == 0, "missed local overload");
        var x = s.Exposure;
        Check(x.Source == LiveTimeSource.Calculated && x.Status == LiveTimeStatus.Saturated &&
            x.PeakDeadFraction == 1 && x.OverloadIntervals == 1 && x.OverloadSeconds == 10 &&
            x.FirstOverloadSecond == 3590 && x.LastOverloadSecond == 3600, "interval accounting");
        var collection = new MeasurementResultCollection { ResultData = new ResultData { EnergySpectrum = s },
            MeasurementTime = 3601, LiveTime = 0 };
        Check(collection.CountingTime == 0, "ROI accepted overloaded exposure");
        var clone = s.Clone();
        clone.SetCalculatedLiveTime(3602, 0);
        Check(clone.HasUnreliableLiveTime && clone.Spectrum[1] == 60 &&
            !ReferenceEquals(clone.Exposure, x), "lost history during clone or correction");
        using (var stream = new MemoryStream())
        {
            var serializer = new XmlSerializer(typeof(EnergySpectrum));
            serializer.Serialize(stream, s);
            stream.Position = 0;
            var saved = (EnergySpectrum)serializer.Deserialize(stream);
            Check(saved.HasUnreliableLiveTime && saved.Exposure.OverloadSeconds == 10 &&
                saved.Exposure.FirstOverloadSecond == 3590 && saved.TotalPulseCount == 80, "lost XML history");
        }
        s.Initialize();
        s.SetCalculatedLiveTime(1, 0.125);
        Check(s.EffectiveLiveTime == 1 && s.Exposure.OverloadIntervals == 0 && !s.HasUnreliableLiveTime,
            "clear did not recover");
    }

    public static void TestRestReplacement()
    {
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var controller = new AtomSpectraTcpDeviceController();
        var type = typeof(AtomSpectraRestSession);
        var session = (AtomSpectraRestSession)FormatterServices.GetUninitializedObject(type);
        type.GetField("replaced", flags).SetValue(session, true);
        var sp = new EnergySpectrum(1, 2);
        var data = new ResultData { EnergySpectrum = sp, DeviceConfig = new DeviceConfigInfo {
            NumberOfChannels = 2, InputDeviceConfig = new AtomSpectraDeviceConfig { DeadTimeValue = 0.125 } } };
        data.MeasurementController = new MeasurementController(null, data) { DeviceController = controller };
        foreach (string field in new[] { ",\"live\":8", ",\"live\":0", ",\"live\":null", ",\"live\":nan", ",\"live\":\"oops\"", "" })
        {
            string error;
            var packet = AtomSpectraRestSpectrum.Parse("{\"channels\":2,\"time\":10,\"lost\":1,\"bins\":[3,4]" +
                field + "}", 2, out error);
            Check(packet != null, "REST parse " + error);
            var sample = AtomSpectraRestSpectrum.ToSample(packet, 1);
            type.GetField("lastProbe", flags).SetValue(session, sample);
            sp.Exposure = new LiveTimeRecord { Status = LiveTimeStatus.Saturated };
            controller.GetType().GetMethod("TakeBoardSpectrum", flags).Invoke(controller, new object[] { data, session, 2 });
            Check(sp.ValidPulseCount == 7 && sp.TotalPulseCount == 8 && sp.MeasurementTime == 10, "REST replacement counts");
            bool model = field == "" || field.EndsWith("nan");
            double expected = model ? 9 : field.EndsWith("8") ? 8 : 0;
            Check(sp.EffectiveLiveTime == expected && sp.HasUnreliableLiveTime == (expected == 0) &&
                sp.Exposure.Source == (model ? LiveTimeSource.Calculated : LiveTimeSource.DeviceMeasured),
                "REST replacement exposure " + field);
        }
    }

    static void CheckSerialPageAdjustment()
    {
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var spectrum = new EnergySpectrum(1, 2);
        var acq = new AmplitudaSerialAcquisition(null, 0, 2, 100, new int[2], 0, 0);
        acq.Session.SetZero(0);
        using (var controller = new AmplitudaSerialDeviceController())
        {
            var type = controller.GetType();
            type.GetField("resultData", flags).SetValue(controller, new ResultData { EnergySpectrum = spectrum });
            type.GetField("channels", flags).SetValue(controller, 2);
            type.GetField("sessionHadData", flags).SetValue(controller, true);
            var field = type.GetField("acquisition", flags);
            field.SetValue(controller, acq);
            Action<double> publish = seconds =>
            {
                acq.GetType().GetField("realAtLastGood", flags).SetValue(acq, seconds);
                Check((bool)type.GetMethod("Publish", flags).Invoke(controller, new object[] { true }), "serial publish");
            };
            try
            {
                Check(acq.Session.Apply(new[] { 10, 20 }, 50, true) == AmplitudaSerialVerdict.Ok, "serial start");
                acq.Session.AdjustOpenLive(4);
                publish(60);
                Check(spectrum.EffectiveLiveTime == 54.5, "serial page correction");
                Check(acq.Session.Apply(new[] { 11, 20 }, 49, true) == AmplitudaSerialVerdict.BlockReset,
                    "serial clock rollback accepted");
                Check(acq.Session.Apply(new[] { 11, 20 }, 51, false) == AmplitudaSerialVerdict.BlockStopped,
                    "serial stop");
                acq.Session.Pour();
                publish(61);
                Check(!spectrum.HasUnreliableLiveTime && spectrum.EffectiveLiveTime == 51.5 &&
                    spectrum.TotalPulseCount == 31, "serial final corrected exposure rejected");
            }
            finally { field.SetValue(controller, null); }
        }
    }

    public static void TestHardwareExposure()
    {
        CheckSerialPageAdjustment();
        var s = new EnergySpectrum(1, 4) { TotalPulseCount = 20 };
        s.SetDeviceLiveTime(0.5, 0);
        Check(s.HasUnreliableLiveTime && s.EffectiveLiveTime == 0, "device zero treated as unknown");
        s.SetDeviceLiveTime(2, 1);
        Check(s.EffectiveLiveTime == 1 && s.Exposure.Source == LiveTimeSource.DeviceMeasured, "device did not recover");
        s.SetDeviceLiveTime(3, 5);
        Check(s.HasUnreliableLiveTime && s.EffectiveLiveTime == 0, "impossible device time");
        s.Initialize();
        s.SetDeviceLiveTime(100, 80);
        s.SetDeviceLiveTime(200, 40);
        Check(s.HasUnreliableLiveTime, "hardware clock rollback");
        s.Initialize();
        s.SetDeviceLiveTime(100, 80);
        s.SetCalculatedLiveTime(101, 0);
        s.SetDeviceLiveTime(102, 40);
        Check(s.HasUnreliableLiveTime, "rollback after unavailable clock");
        foreach (double tau in new[] { -1.0, double.NaN, double.PositiveInfinity })
        {
            s.Initialize();
            s.SetCalculatedLiveTime(10, tau);
            Check(s.HasUnreliableLiveTime && s.EffectiveLiveTime == 0, "invalid tau");
        }
        s.Initialize();
        s.TotalPulseCount = 8;
        s.SetCalculatedLiveTime(2, 0);
        Check(s.Exposure.Source == LiveTimeSource.AssumedRealTime && s.EffectiveLiveTime == 2, "zero tau");
    }

    public static void TestExposureWindows()
    {
        var rng = new Random(271401);
        var s = new EnergySpectrum(1, 4);
        var config = new DeviceConfigInfo { InputDeviceConfig = new AtomSpectraDeviceConfig { DeadTimeValue = 0.125 },
            LiveTimeWarningFraction = 0.75 };
        double peak = 0;
        for (int i = 1; i <= 3600; i++)
        {
            int n = rng.Next(8);
            peak = Math.Max(peak, n / 8.0);
            s.TotalPulseCount += n;
            MeasurementController.SetSpectrumTimes(s, i, config, false);
            MeasurementController.SetSpectrumTimes(s, i, config, false);
            // The analytic result is dyadic. Allow two rounding steps of relative size 2^-52.
            Check(Math.Abs(s.EffectiveLiveTime - (i - s.TotalPulseCount / 8.0)) < 5e-16 * i &&
                !s.HasUnreliableLiveTime && s.Exposure.PeakDeadFraction == peak, "window drift");
        }
        Check(s.Exposure.Status == LiveTimeStatus.HighDeadTime && peak == 0.875, "advisory not retained");
    }
}
