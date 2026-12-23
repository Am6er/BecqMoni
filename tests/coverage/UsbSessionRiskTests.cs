using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Xml.Serialization;
using BecquerelMonitor;
using BecquerelMonitor.Utils;

// Exercise the real accumulator, poll, Clear and Stop, with the USB transport disconnected.
static class UsbSessionRiskTests
{
    const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;
    static void Check(bool ok, string detail)
    {
        if (!ok) throw new InvalidDataException(detail);
    }

    sealed class Session : IDisposable
    {
        internal readonly AmplitudaUsbDeviceController device = new AmplitudaUsbDeviceController();
        readonly AmplitudaUsbReader reader = new AmplitudaUsbReader(0, 0, "", 0, null);
        readonly AmplitudaUsbAccumulator frames;
        internal readonly ResultData Data;
        internal EnergySpectrum Spectrum => Data.EnergySpectrum;

        internal Session(int channels = 256, ResultData saved = null)
        {
            Data = saved ?? new ResultData { EnergySpectrum = new EnergySpectrum(1, channels) {
                EnergyCalibration = new PolynomialEnergyCalibration {
                    PolynomialOrder = 1, Coefficients = new[] { 0.25, 1.0 } }
            } };
            Data.ResultDataStatus.Recording = true;
            frames = (AmplitudaUsbAccumulator)reader.GetType().GetField("accumulator", Hidden).GetValue(reader);
            Set("reader", reader);
            Set("resultData", Data);
            Set("lowerThreshold", 16);
            Set("upperThreshold", 4079);
            Set("deadSeconds", 0.00001);
            Set("elapsedMicros", (long)Math.Round(Spectrum.MeasurementTime * 1000000));
        }

        internal void Set(string name, object value) => device.GetType().GetField(name, Hidden).SetValue(device, value);
        internal void Frame(params ushort[] codes) => frames.AddFrame(codes, codes.Length, 250000, 10);
        internal void Poll() => device.GetType().GetMethod("PollTimer_Tick", Hidden).Invoke(device, new object[] { null, EventArgs.Empty });
        internal void Clear()
        {
            device.ClearMeasurementResult(Data);
            Spectrum.Initialize();
        }
        internal void Stop() => device.StopMeasurement(Data);
        public void Dispose() { device.Dispose(); reader.Dispose(); }
    }

    static ResultData SaveRead(ResultData data)
    {
        string dir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "usb-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string path = Path.Combine(dir, "measurement.xml");
            var document = new ResultDataFile();
            document.InitFormatVersion();
            document.ResultDataList.Add(data);
            var serializer = new XmlSerializer(typeof(ResultDataFile));
            AtomicFileWriter.Write(path, s => serializer.Serialize(s, document));
            return DocumentManager.ReadResultDataFile(path).ResultDataList.Single();
        }
        finally { RiskTests.DeleteTestDirectory(dir); }
    }

    public static void TestFinalBatchXml()
    {
        foreach (int channels in new[] { 256, 512, 1024, 2048, 4096 })
        using (var session = new Session(channels))
        {
            session.Frame(15, 16, 16, 4079, 4080);
            session.Poll();
            session.Poll();
            session.Frame(0, 1024, 4095);
            session.Stop();
            session.Stop();
            Check(!session.Data.ResultDataStatus.Recording && session.Spectrum.TotalPulseCount == 8,
                "USB stop lost or repeated the final batch");
            var read = SaveRead(session.Data).EnergySpectrum;
            int width = 4096 / channels;
            var expected = new int[channels];
            expected[16 / width] = 2;
            expected[4079 / width]++;
            expected[1024 / width]++;
            Check(read.Spectrum.SequenceEqual(expected) && read.TotalPulseCount == 8 && read.ValidPulseCount == 4,
                "USB thresholds or XML mapping");
            // Two 250 ms frames plus eight 10 us busy periods. Times are below
            // one second, so 1e-12 s covers conversion to double and XML.
            Check(Math.Abs(read.MeasurementTime - 0.50008) < 1e-12 && Math.Abs(read.EffectiveLiveTime - 0.5) < 1e-12,
                "USB final live time");
        }
    }

    public static void TestClearDropsUnpublishedFrame()
    {
        using (var session = new Session())
        {
            session.Frame(64, 64);
            session.Poll();
            session.Frame(256, 256, 256);
            session.Clear();
            session.Frame(512, 4095);
            session.Stop();
            var s = session.Spectrum;
            Check(s.TotalPulseCount == 2 && s.ValidPulseCount == 1 && s.Spectrum.Sum() == 1 && s.Spectrum[32] == 1
                && Math.Abs(s.EffectiveLiveTime - 0.25) < 1e-12, "USB pre-clear events crossed the reset");
        }
    }

    public static void TestRepeatedResumeLedger()
    {
        const int seed = 271058;
        var random = new Random(seed);
        ResultData saved = null;
        var bins = new int[256];
        long total = 0, accepted = 0, frames = 0;
        for (int cycle = 0; cycle < 6; cycle++)
        using (var session = new Session(256, saved))
        {
            for (int i = 0; i < 40; i++)
            {
                var codes = new ushort[random.Next(1, 25)];
                for (int k = 0; k < codes.Length; k++)
                {
                    int adc = random.Next(4096);
                    codes[k] = (ushort)adc;
                    total++;
                    if (adc / 16 == 0 || adc / 16 == 255) continue;
                    accepted++;
                    bins[adc / 16]++;
                }
                frames++;
                session.Frame(codes);
                if (random.Next(3) == 0) session.Poll();
            }
            session.Stop();
            saved = SaveRead(session.Data);
            var s = saved.EnergySpectrum;
            // Expected time comes directly from the independent input ledger.
            Check(s.TotalPulseCount == total && s.ValidPulseCount == accepted && bins.SequenceEqual(s.Spectrum)
                && Math.Abs(s.MeasurementTime - (frames * 0.25 + total / 100000.0)) < 1e-10
                && Math.Abs(s.EffectiveLiveTime - frames * 0.25) < 1e-10,
                "USB resume ledger seed " + seed + " cycle " + cycle);
        }
    }

    public static void TestRefuseClockOverflowBeforeCounts()
    {
        using (var session = new Session())
        {
            session.Set("elapsedMicros", long.MaxValue / 10 - 1);
            session.Frame(1024, 1025);
            bool applied = (bool)typeof(AmplitudaUsbDeviceController).GetMethod("Drain", Hidden)
                .Invoke(session.device, null);
            Check(!applied && session.Spectrum.TotalPulseCount == 0 && session.Spectrum.ValidPulseCount == 0
                && session.Spectrum.Spectrum.All(n => n == 0), "USB clock overflow published counts");
        }
    }
}
