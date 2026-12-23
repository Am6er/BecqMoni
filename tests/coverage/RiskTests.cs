using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Serialization;
using BecquerelMonitor;
using BecquerelMonitor.Utils;

static class RiskTests
{
    internal static bool Stress;

    static void Check(bool ok, string detail)
    {
        if (!ok) throw new InvalidOperationException(detail);
    }

    // Only for short floating point calculations (square roots, division).
    static void Near(double expected, double actual, string detail)
    {
        Check(Math.Abs(expected - actual) <= 1e-12 * Math.Max(1, Math.Abs(expected)),
            detail + " expected " + expected + ", got " + actual);
    }

    static PolynomialEnergyCalibration Scale(double offset, double step)
    {
        return new PolynomialEnergyCalibration { Coefficients = new[] { offset, step } };
    }

    static EnergySpectrum Spectrum(int[] counts, double live, double offset = 0, double step = 1)
    {
        long sum = counts.Sum(x => (long)x);
        return new EnergySpectrum(1, counts.Length) {
            Spectrum = counts, EnergyCalibration = Scale(offset, step),
            ValidPulseCount = sum, TotalPulseCount = sum, MeasurementTime = 100, LiveTime = live
        };
    }

    static void InDirectory(Action<string> test)
    {
        string dir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try { test(Path.Combine(dir, "measurement.xml")); }
        finally { DeleteTestDirectory(dir); }
    }

    internal static void DeleteTestDirectory(string dir)
    {
        // Windows can return ERROR_DIR_NOT_EMPTY while a deleted file is
        // still pending removal. Only retry removing the empty directory.
        for (int attempt = 0; ; attempt++)
        {
            try { Directory.Delete(dir, recursive: attempt == 0); break; }
            catch (IOException ex) when (ex.HResult == unchecked((int)0x80070091) && attempt < 5)
            {
                Thread.Sleep(20 << attempt);
            }
        }
    }

    public static void TestAtomicFailure()
    {
        InDirectory(path => {
            var original = new byte[] { 10, 20, 30, 40 };
            File.WriteAllBytes(path, original);
            foreach (bool unique in new[] { false, true })
            {
                var fault = new IOException("injected partial write");
                try
                {
                    AtomicFileWriter.Write(path, stream => {
                        stream.WriteByte(99);
                        throw fault;
                    }, unique);
                    throw new Exception("write failure swallowed");
                }
                catch (IOException e) { Check(e == fault, "lost original error"); }
                Check(File.ReadAllBytes(path).SequenceEqual(original), "lost previous file");
                Check(Directory.GetFiles(Path.GetDirectoryName(path)).Length == 1, "abandoned temporary");
            }
            // Windows must refuse the final replace while deletion is denied.
            bool written = false;
            using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                try
                {
                    AtomicFileWriter.Write(path, s => { s.WriteByte(7); written = true; });
                    throw new Exception("replaced a locked file");
                }
                catch (IOException) { Check(written, "failed before replace"); }
            }
            Check(File.ReadAllBytes(path).SequenceEqual(original), "locked file changed");
            Check(!File.Exists(path + ".tmp"), "temporary after failed replace");
            AtomicFileWriter.Write(path, s => s.WriteByte(7));
            Check(File.ReadAllBytes(path).SequenceEqual(new byte[] { 7 }), "retry after unlock");
        });
    }

    public static void TestSnapshotXml()
    {
        var sp = Spectrum(new int[4], 0, 3.5, 2);
        var data = new ResultData { EnergySpectrum = sp, BackgroundEnergySpectrum = Spectrum(new[] { 2, 4 }, 8) };
        string error;
        double dead = AtomSpectraDeviceConfig.DeadTimeFromInfo("FALL 5 F 1048576 RISE 2", out error);
        Check(error == null && dead == 1.0 / 131072, "device clock units");
        data.DeviceConfig.InputDeviceConfig = new AtomSpectraDeviceConfig { DeadTimeValue = dead };
        // Feed cumulative packets after decoding, without opening a COM port.
        using (var controller = new AtomSpectraDeviceController())
        {
            controller.PulseDetector.EnergySpectrum = sp;
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
            var type = controller.GetType();
            type.GetField("resultData", flags).SetValue(controller, data);
            var apply = type.GetMethod("ApplyHistogram", flags);
            var packet = new AtomSpectraVCPInDataReadyArgs(new[] { 1500000000, 2, 0, 1500000000 }, 0, 40000, 6);
            apply.Invoke(controller, new object[] { new AtomSpectraVCPInDataReadyArgs(new[] { 1, 0, 0, 0 }, 0, 2, 0) });
            apply.Invoke(controller, new object[] { packet });
            apply.Invoke(controller, new object[] { packet });
            packet.Hystogram[0] = 0;
        }
        Check(sp.ValidPulseCount == 3000000002L && sp.TotalPulseCount == 3000000008L, "snapshot totals");
        double live = 40000 - 3000000008L / 131072.0;
        Check(sp.MeasurementTime == 40000 && sp.LiveTime == live, "snapshot time");
        var doc = new ResultDataFile();
        doc.InitFormatVersion();
        doc.ResultDataList.Add(data);
        InDirectory(path => {
            var serializer = new XmlSerializer(typeof(ResultDataFile));
            AtomicFileWriter.Write(path, stream => serializer.Serialize(stream, doc));
            var read = DocumentManager.ReadResultDataFile(path).ResultDataList.Single();
            var fg = read.EnergySpectrum;
            Check(fg.Spectrum.SequenceEqual(new[] { 1500000000, 2, 0, 1500000000 }), "XML channels");
            Check(fg.TotalPulseCount == 3000000008L && fg.ValidPulseCount == 3000000002L, "XML totals");
            Check(fg.MeasurementTime == 40000 && fg.LiveTime == live && fg.EnergyCalibration.ChannelToEnergy(3) == 9.5, "XML scale/time");
            Check(read.BackgroundEnergySpectrum.Spectrum.SequenceEqual(new[] { 2, 4 }) &&
                read.BackgroundEnergySpectrum.LiveTime == 8, "XML background");
            using (var file = File.OpenWrite(path)) file.SetLength(file.Length / 2);
            try { DocumentManager.ReadResultDataFile(path); }
            catch (InvalidOperationException e) when (e.InnerException is System.Xml.XmlException) { return; }
            throw new Exception("accepted truncated XML");
        });
    }

    // Standalone and mandatory. Neither counter may advance on refusal.
    internal static int CheckChannelLimit()
    {
        var sp = new EnergySpectrum(1, 2) { ValidPulseCount = int.MaxValue - 1 };
        sp.Spectrum[1] = int.MaxValue - 1;
        sp.Increment(1);
        Check(sp.Spectrum[1] == int.MaxValue && sp.ValidPulseCount == int.MaxValue, "last valid count");
        try { sp.Increment(1); throw new Exception("channel overflow accepted"); }
        catch (OverflowException) { }
        Check(sp.Spectrum[1] == int.MaxValue && sp.ValidPulseCount == int.MaxValue, "partial channel increment");
        sp.ValidPulseCount = long.MaxValue;
        try { sp.Increment(0); throw new Exception("valid overflow accepted"); }
        catch (OverflowException) { }
        Check(sp.Spectrum[0] == 0 && sp.ValidPulseCount == long.MaxValue, "partial valid increment");
        return 0;
    }

    public static void TestChannelLimit() { CheckChannelLimit(); }

    public static void TestPulseEdges()
    {
        var sp = new EnergySpectrum(0.25, 4) { EnergyCalibration = Scale(1, 2), ValidPulseCount = int.MaxValue };
        foreach (double x in new[] { -0.01, 0, 0.125, 0.25, 0.999, 1, double.NaN, double.PositiveInfinity })
            sp.Increment(x);
        Check(sp.ValidPulseCount == 2147483651L && sp.Spectrum.SequenceEqual(new[] { 2, 1, 0, 1 }), "pulse boundaries");
        var copy = sp.Clone();
        sp.Increment(0);
        ((PolynomialEnergyCalibration)sp.EnergyCalibration).Coefficients[0] = 9;
        Check(copy.Spectrum[0] == 2 && copy.EnergyCalibration.ChannelToEnergy(0) == 1, "shared snapshot");
        sp.Initialize();
        Check(sp.ValidPulseCount == 0 && sp.Spectrum.All(v => v == 0), "reset counts");
        sp.EnergyCalibration = null;
        try { sp.Clone(); }
        catch (InvalidOperationException e) when (e.Message.Contains("EnergyCalibration")) { return; }
        throw new Exception("missing calibration must be diagnosed");
    }

    public static void TestRebin()
    {
        // One pulse over [0,4), with a clipped target covering [1,6).
        var quarters = SpectrumAriphmetics.RebinByEnergy(new[] { 1, 0 }, Scale(2, 4), Scale(1.5, 1), 5);
        Check(quarters.SequenceEqual(new[] { 0.25, 0.25, 0.25, 0, 0 }), "fractional overlap");
        const int seed = 271;
        var rng = new Random(seed);
        for (int n = 0; n < 256; n++)
        {
            // Integrate a unit-cell histogram. No production edge/overlap code in the oracle.
            int a = rng.Next(1, 9), b = rng.Next(1, 9), start = rng.Next(0, 16), target = rng.Next(0, 16);
            var source = new int[rng.Next(2, 40)];
            var expected = new int[rng.Next(2, 40)];
            for (int j = 0; j < source.Length; j++)
            {
                int density = rng.Next(0, 1000);
                source[j] = a * density;
                for (int x = start + a * j; x < start + a * (j + 1); x++)
                    if (x >= target && x < target + b * expected.Length)
                        expected[(x - target) / b] += density;
            }
            var actual = SpectrumAriphmetics.RebinByEnergy(source, Scale(start + a / 2.0, a),
                Scale(target + b / 2.0, b), expected.Length);
            Check(actual.SequenceEqual(expected.Select(x => (double)x)), "rebin seed " + seed + " case " + n);
        }
    }

    public static void TestBackgroundNoise()
    {
        var fg = Spectrum(new[] { 10, 2, 8, 1 }, 20, 0.5);
        var bg = Spectrum(new[] { 6, 8 }, 10, 1, 2);
        var arithmetic = new SpectrumAriphmetics(fg);
        var net = arithmetic.Substract(bg);
        Check(net.Spectrum.SequenceEqual(new[] { 4, 0, 0, 0 }) && net.TotalPulseCount == 4 && net.ValidPulseCount == 4, "net bins");
        // Before clipping, Var(F-kB) minus (F-kB) equals (k^2+k)B.
        Check(arithmetic.SubstractVarianceExcess(bg).SequenceEqual(new double[] { 18, 18, 24, 24 }), "background variance");
        var odd = Spectrum(new[] { 1, 1 }, 10, 1, 2);
        var rounded = SpectrumAriphmetics.BackgroundInScaleOf(odd, fg);
        Check(rounded.Spectrum.SequenceEqual(new[] { 0, 1, 1, 0 }) && rounded.TotalPulseCount == 2, "cumulative rounding");
        Check(odd.Spectrum.SequenceEqual(new[] { 1, 1 }) && fg.Spectrum[1] == 2, "inputs changed");
        var large = Spectrum(new[] { 1500000000, 1500000000 }, 0);
        var same = Spectrum(new[] { 1, 2 }, 50);
        Check(new SpectrumAriphmetics(large).Substract(same).TotalPulseCount == 2999999994L, "full time fallback and 64-bit sum");
    }

    public static void TestActivity()
    {
        var sp = Spectrum(new[] { 90, 10 }, 10);
        MeasurementController.SetSpectrumTimes(sp, 25, null, true);
        Check(sp.LiveTime == 10 && sp.MeasurementTime == 25, "device live time overwritten");
        Check(LiveTime.Calculate(2, 16, 0.125) == 0 && LiveTime.Calculate(2, 17, 0.125) == 0, "saturation");
        // F=100 in 10 live seconds, B=16 in 20, coefficient 5 +/- 0.25 Bq per cps.
        double t = sp.EffectiveLiveTime;
        Near(46, ROIAriphmetics.CalculateActivity(5, 100, t, 16, 20), "activity Bq");
        Near(2 * Math.Sqrt(104), ROIAriphmetics.CalculateNetCountError(100, t, 16, 20, 2), "net error");
        Near(Math.Sqrt(26 + 2.3 * 2.3), ROIAriphmetics.CalculateActivityError(5, 0.25, 100, t, 16, 20, 1), "activity error");
        Check(ROIAriphmetics.CalculateNetCount(1, t, 16, 20) == -7, "signed ROI");
    }

    public static void TestWidthAndScale()
    {
        var width = new PowerFwhmCalibration { Coefficients = new[] { 3.0, 0.5 } };
        var scale = Scale(2, 1.5);
        Near(12, width.ChannelToFwhm(16), "FWHM in channels");
        Near(16, width.FwhmToChannel(12), "inverse width");
        Near(18, scale.ChannelToEnergy(22) - scale.ChannelToEnergy(10), "FWHM in keV");
        Near(16, scale.EnergyToChannel(26), "inverse energy");
        scale.Coefficients = new[] { 2.0, 3.0 };
        Near(8, scale.EnergyToChannel(26), "stale inverse cache");
    }

    public static void TestFsaUnits()
    {
        // At the geometric midpoint 200 keV an inverse-energy curve halves.
        var config = new EfficiencyConfigData {
            Curve = new List<ROIEfficiencyData> {
                new ROIEfficiencyData { Energy = 100, Efficiency = 0.16, ErrorPercent = 2 },
                new ROIEfficiencyData { Energy = 400, Efficiency = 0.04, ErrorPercent = 8 }
            }
        };
        var curve = BecquerelMonitor.FullSpectrumAnalysis.FsaEfficiency.FromConfig(config);
        double eff, error;
        Check(curve.TryEval(200, out eff, out error), "no interpolation");
        Near(0.08, eff, "efficiency");
        Near(5, error, "relative error");
        Check(!curve.TryEval(401, out eff, out error) && !curve.TryEval(99, out eff, out error), "extrapolated efficiency");

        // A non-detection has zero amplitude but a nonzero uncertainty and detection limit.
        var input = new MeasurementResultCollection {
            ResultData = new ResultData { EnergySpectrum = Spectrum(new[] { 0, 0 }, 10) },
            LiveTime = 10, MeasurementTime = 100
        };
        input.ResultData.SampleInfo.Weight = 0.5;
        input.ResultList.Add(new MeasurementResult(new MeasurementLine { Coefficient = 1 }, 0, 3, 8));
        input.ResultList.Add(new MeasurementResult(new MeasurementLine { Coefficient = 0 }, 7, 1, 2));
        var manager = new MeasurementResultManager();
        var rows = manager.Translate(input, ResultTranslation.BecquerelsPerKilogram).ResultList;
        Check(rows[0].IsValid && rows[0].ResultValue == 0, "valid zero");
        Near(0.6, rows[0].ResultError, "zero amplitude uncertainty");
        Near(1.6, rows[0].MDA, "detection limit");
        Check(!rows[1].IsValid && !string.IsNullOrEmpty(rows[1].StatusText), "no coefficient looks like zero");
        input.ResultData.SampleInfo.Weight = 0;
        Check(!manager.Translate(input, ResultTranslation.BecquerelsPerKilogram).ResultList[0].IsValid, "missing weight");
    }

    public static void TestUsbReplay()
    {
        // Two events at both 12-bit edges, 10000 us. Corrupt the LAST code in frame two.
        byte[] frame = new byte[64];
        new byte[] { 0, 4, 16, 39, 0, 0, 255, 15 }.CopyTo(frame, 0);
        var codes = new ushort[30];
        var acc = new AmplitudaUsbAccumulator();
        var bins = new int[256];
        long live = 0, real = 0, malformed = 0, frames = 0;
        int runs = Stress ? 3000000 : 300;
        for (int i = 0; i < runs; i++)
        {
            frame[7] = (byte)(i % 3 == 1 ? 16 : 15);
            int count, micros;
            if (AmplitudaUsbProtocol.TryDecode(frame, frame.Length, codes, out count, out micros))
                acc.AddFrame(codes, count, micros, 14);
            else acc.AddMalformedFrame();
            if (i % 137 != 136 && i != runs - 1) continue;
            var batch = acc.TakeBatch();
            live += batch.LiveMicros;
            real += batch.RealMicros;
            frames += batch.Frames;
            malformed += batch.MalformedFrames;
            int accepted = AmplitudaUsbAccumulator.Apply(bins, batch.Codes, batch.Count, 4, 0, 4095);
            Check(accepted == 2 * batch.Frames, "dropped ADC event");
        }
        int good = runs / 3 * 2;
        Check(frames == good && malformed == runs / 3 && live == 10000L * good && real == 10028L * good, "USB ledger");
        Check(bins[0] == good && bins[255] == good && bins.Sum() == good * 2, "USB spectrum");
    }

    public static void TestLeaseRace()
    {
        string a = Guid.NewGuid().ToString(), b = Guid.NewGuid().ToString();
        try
        {
            using (var barrier = new Barrier(2))
            {
                Func<bool[]> contend = () => {
                    var acquired = new bool[64];
                    for (int i = 0; i < acquired.Length; i++)
                    {
                        if (!barrier.SignalAndWait(5000)) throw new TimeoutException("lease start");
                        acquired[i] = MeasurementController.TryAcquireTroubleshootLease(a);
                        if (!barrier.SignalAndWait(5000)) throw new TimeoutException("lease finish");
                        if (acquired[i] && i + 1 < acquired.Length) MeasurementController.ReleaseTroubleshootLease(a);
                    }
                    return acquired;
                };
                var other = Task.Factory.StartNew(contend, TaskCreationOptions.LongRunning);
                bool[] first = contend(), second = other.GetAwaiter().GetResult();
                for (int i = 0; i < first.Length; i++) Check(first[i] != second[i], "expected one owner");
            }
            var both = new HashSet<string> { b, a };
            Check(!MeasurementController.TryAcquireTroubleshootLeases(both) &&
                !MeasurementController.HasTroubleshootLease(b), "partial reservation");
            MeasurementController.ReleaseTroubleshootLease(a);
            Check(MeasurementController.TryAcquireTroubleshootLeases(both) &&
                MeasurementController.HasTroubleshootLease(a) && MeasurementController.HasTroubleshootLease(b), "cannot reacquire");
        }
        finally
        {
            MeasurementController.ReleaseTroubleshootLease(a);
            MeasurementController.ReleaseTroubleshootLease(b);
        }
    }
}
