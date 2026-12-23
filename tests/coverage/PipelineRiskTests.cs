using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Serialization;
using System.Xml;
using System.Xml.Linq;
using System.Xml.Serialization;
using BecquerelMonitor;
using BecquerelMonitor.Utils;

static class PipelineRiskTests
{
    static void Check(bool ok, string detail)
    {
        if (!ok) throw new InvalidDataException(detail);
    }

    static void Isolated(Action<string> test)
    {
        string dir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "pipeline-" + Guid.NewGuid().ToString("N"));
        var field = typeof(GlobalConfigManager).GetField("instance", BindingFlags.Static | BindingFlags.NonPublic);
        object previous = field.GetValue(null);
        var culture = CultureInfo.CurrentCulture;
        Directory.CreateDirectory(dir);
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("ru-RU");
            var manager = new GlobalConfigManager { GlobalConfig = new GlobalConfigInfo() };
            typeof(GlobalConfigManager).GetField("isLoaded", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(manager, true);
            field.SetValue(null, manager);
            test(dir);
        }
        finally
        {
            field.SetValue(null, previous);
            CultureInfo.CurrentCulture = culture;
            RiskTests.DeleteTestDirectory(dir);
        }
    }

    static DeviceConfigInfo Device()
    {
        return new DeviceConfigInfo {
            Name = "Synthetic", Guid = "00000000-0000-0000-0000-000000000001",
            InputDeviceConfig = new AtomSpectraDeviceConfig { DeadTimeValue = 0.125 },
            LiveTimeWarningFraction = 0.25
        };
    }

    static EnergySpectrum Measure(DeviceConfigInfo device, double seconds, params int[] pulses)
    {
        var s = new EnergySpectrum(1, 3) {
            EnergyCalibration = new PolynomialEnergyCalibration { PolynomialOrder = 1, Coefficients = new[] { 1.5, 2.0 } }
        };
        foreach (int pulse in pulses)
        {
            s.TotalPulseCount++;
            s.Increment(pulse);
        }
        MeasurementController.SetSpectrumTimes(s, seconds, device, false);
        return s;
    }

    static DocEnergySpectrum Document()
    {
        var doc = (DocEnergySpectrum)FormatterServices.GetUninitializedObject(typeof(DocEnergySpectrum));
        doc.ResultDataFile = new ResultDataFile();
        doc.ResultDataFile.InitFormatVersion();
        var device = Device();
        doc.ResultDataFile.ResultDataList.Add(new ResultData {
            DeviceConfig = device, EnergySpectrum = Measure(device, 10, 0, 1, 1, 1, 2, 2, 2, 2, 3, 5),
            BackgroundEnergySpectrum = Measure(device, 4, 2, 1, 3)
        });
        return doc;
    }

    public static void TestCountsThroughNativeAndN42()
    {
        Isolated(dir => {
            var doc = Document();
            doc.ActiveResultData.BackgroundEnergySpectrum.EnergyCalibration =
                new PolynomialEnergyCalibration { PolynomialOrder = 1, Coefficients = new[] { 3.25, 4.0 } };
            string xml = Path.Combine(dir, "source.xml"), n42 = Path.Combine(dir, "output.n42");
            var serializer = new XmlSerializer(typeof(ResultDataFile));
            AtomicFileWriter.Write(xml, stream => serializer.Serialize(stream, doc.ResultDataFile));
            doc.ResultDataFile = DocumentManager.ReadResultDataFile(xml);
            doc.ActiveResultData.DeviceConfig = Device();
            var fg = doc.ActiveResultData.EnergySpectrum;
            Check(fg.TotalPulseCount == 10 && fg.ValidPulseCount == 8 && fg.LiveTime == 8.75 &&
                fg.Exposure.Source == LiveTimeSource.Calculated, "lost rejected events or live time in XML");
            new DocumentManager().WriteN42File(doc, n42);
            var file = XDocument.Load(n42);
            var rows = file.Descendants().Where(x => x.Name.LocalName == "RadMeasurement").ToArray();
            Check(rows.Length == 2, "N42 pair count");
            // N42 uses edges, so the constant term is E(-1/2) for each linear scale.
            VerifyRow(rows, 0, "Foreground", 10, 8.75, "1 3 4", 10, 0.5, 2.0);
            VerifyRow(rows, 0, "Background", 4, 3.625, "0 1 1", 3, 1.25, 4.0);
        });
    }

    static string Value(XElement row, string name)
    {
        return row.Descendants().Single(x => x.Name.LocalName == name).Value.Trim();
    }

    static void VerifyRow(XElement[] rows, int index, string kind, double real, double live, string bins, int total, params double[] edges)
    {
        string prefix = kind == "Foreground" ? "Spectrum" : "Background";
        string suffix = "-" + index.ToString(CultureInfo.InvariantCulture);
        var row = rows.Single(x => (string)x.Attribute("id") == prefix + "Measurement" + suffix);
        Check(Value(row, "MeasurementClassCode") == kind, "N42 measurement class " + kind + suffix);
        var spectrum = row.Descendants().Single(x => x.Name.LocalName == "Spectrum");
        string id = (string)spectrum.Attribute("energyCalibrationReference");
        var curve = row.Document.Descendants().Single(x => x.Name.LocalName == "EnergyCalibration"
            && (string)x.Attribute("id") == id);
        Check(id == prefix + "Calibration" + suffix && Value(curve, "CoefficientValues")
            .Split((char[])null, StringSplitOptions.RemoveEmptyEntries)
            .Select(v => XmlConvert.ToDouble(v)).SequenceEqual(edges), "N42 edge polynomial " + kind);
        Check(XmlConvert.ToTimeSpan(Value(row, "RealTimeDuration")) == TimeSpan.FromSeconds(real)
            && XmlConvert.ToTimeSpan(Value(row, "LiveTimeDuration")) == TimeSpan.FromSeconds(live),
            "N42 independent exposure " + kind);
        Check(Value(row, "ChannelData") == bins && XmlConvert.ToInt64(Value(row, "TotalCounts")) == total,
            "N42 bins or gross counts " + kind);
    }

    public static void TestInactiveBackgroundExportGuard()
    {
        Isolated(dir => {
            var doc = Document();
            var second = Document().ActiveResultData;
            second.EnergySpectrum = Measure(Device(), 8, 0, 0, 2, 4);
            second.BackgroundEnergySpectrum = Measure(Device(), 6, 1, 1, 2, 2, 4);
            second.EnergySpectrum.EnergyCalibration =
                new PolynomialEnergyCalibration { PolynomialOrder = 1, Coefficients = new[] { 4.0, 6.0 } };
            second.BackgroundEnergySpectrum.EnergyCalibration =
                new PolynomialEnergyCalibration { PolynomialOrder = 1, Coefficients = new[] { 5.5, 8.0 } };
            doc.ResultDataFile.ResultDataList.Add(second);
            var dm = new DocumentManager();
            string path = Path.Combine(dir, "pair.n42");
            dm.WriteN42File(doc, path);
            var original = File.ReadAllBytes(path);
            var good = second.BackgroundEnergySpectrum;
            second.BackgroundEnergySpectrum = Measure(Device(), 0.25, 0, 2);
            Check(second.BackgroundEnergySpectrum.HasUnreliableLiveTime, "invalid background fixture");
            bool refused = false;
            try { dm.WriteN42File(doc, path); }
            catch (InvalidOperationException) { refused = true; }
            Check(refused && File.ReadAllBytes(path).SequenceEqual(original), "inactive background overwrote N42");
            second.BackgroundEnergySpectrum = good;
            good.Spectrum[1]--;
            good.Spectrum[0]++;
            dm.WriteN42File(doc, path);
            var rows = XDocument.Load(path).Descendants().Where(x => x.Name.LocalName == "RadMeasurement").ToArray();
            Check(rows.Length == 4, "N42 retry lost measurements");
            VerifyRow(rows, 0, "Foreground", 10, 8.75, "1 3 4", 10, 0.5, 2.0);
            VerifyRow(rows, 0, "Background", 4, 3.625, "0 1 1", 3, 0.5, 2.0);
            VerifyRow(rows, 1, "Foreground", 8, 7.5, "2 0 1", 4, 1.0, 6.0);
            VerifyRow(rows, 1, "Background", 6, 5.375, "1 1 2", 5, 1.5, 8.0);
        });
    }

    public static void TestLateCsvFailureAndRetry()
    {
        Isolated(dir => {
            var doc = Document();
            var dm = new DocumentManager();
            var old = doc.ActiveResultData;
            var bg = old.BackgroundEnergySpectrum;
            string path = Path.Combine(dir, "incoming.csv");
            const string prefix = "Channel,Counts (TotalTime=23.75s)\n0,1900000000\n1,1800000000\n";
            foreach (string tail in new[] { "1,4", "3,4", "2,2147483648", "2,broken", "2" })
            {
                File.WriteAllText(path, prefix + tail);
                bool refused = false;
                try { dm.ImportCsvToDocument(doc, 1, path); }
                catch (InvalidOperationException ex) { refused = ex.InnerException is ArgumentException; }
                var fg = doc.ActiveResultData.EnergySpectrum;
                Check(refused && doc.ActiveResultData == old && old.BackgroundEnergySpectrum == bg &&
                    bg.Spectrum.SequenceEqual(new[] { 0, 1, 1 }) && fg.Spectrum.SequenceEqual(new[] { 1, 3, 4 })
                    && fg.TotalPulseCount == 10 && fg.EffectiveLiveTime == 8.75, "late CSV corruption accepted: " + tail);
            }
            File.WriteAllText(path, prefix + "2,7");
            dm.ImportCsvToDocument(doc, 1, path);
            var read = doc.ActiveResultData.EnergySpectrum;
            Check(read.TotalPulseCount == 3700000007L && read.ValidPulseCount == 3700000007L &&
                read.Spectrum.SequenceEqual(new[] { 1900000000, 1800000000, 7 }) &&
                read.MeasurementTime == 23.75 && read.EffectiveLiveTime == 23.75, "CSV retry lost count or exposure");
        });
    }

    public static void TestWarningConfigToMeasurement()
    {
        Isolated(dir => {
            var serializer = new XmlSerializer(typeof(DeviceConfigInfo));
            var xml = new XDocument();
            using (var writer = xml.CreateWriter()) serializer.Serialize(writer, Device());
            var current = ((DeviceConfigInfo)serializer.Deserialize(xml.CreateReader())).Clone();
            // The rejected pulse occupies the electronics. At exactly 25% the rate remains usable.
            var at = Measure(current, 2, 0, 1, 2, 3);
            Check(at.Exposure.Status == LiveTimeStatus.HighDeadTime && at.EffectiveLiveTime == 1.5
                && at.ValidPulseCount == 3 && at.Exposure.PeakDeadFraction == 0.25, "device warning lost on clone");
            Check(Measure(current, 2, 0, 1, 2).Exposure.Status == LiveTimeStatus.Valid, "premature warning");
            xml.Descendants("LiveTimeWarningFraction").Single().Remove();
            var legacy = (DeviceConfigInfo)serializer.Deserialize(xml.CreateReader());
            var same = Measure(legacy, 2, 0, 1, 2, 3);
            Check(same.Exposure.Status == LiveTimeStatus.Valid && same.EffectiveLiveTime == 1.5,
                "legacy device threshold enabled");
            Check(Measure(legacy, 0.5, 0, 1, 2, 3).HasUnreliableLiveTime, "disabled warning masked saturation");
        });
    }

    public static void TestRebinThenSubtract()
    {
        const int seed = 2711223;
        var random = new Random(seed);
        for (int trial = 0; trial < 128; trial++)
        {
            // Each background bin covers eight unit cells. Assign each cell to
            // the nearest target centre, discarding cells beyond the outer edges.
            // Even integral centres put every boundary between cells. All eighths
            // and the live time ratio 3/2 are exact in binary arithmetic.
            int start = random.Next(0, 24), offset = 2 * random.Next(0, 24);
            int n = random.Next(3, 14), m = random.Next(3, 26);
            int[] centres = Enumerable.Range(0, n).Select(i => offset + 2 * i + 2 * i * i).ToArray();
            int[] source = Enumerable.Range(0, m).Select(i => random.Next(0, 80)).ToArray();
            int[] raw = Enumerable.Range(0, n).Select(i => random.Next(0, 240)).ToArray();
            var bg = new EnergySpectrum(1, m) {
                Spectrum = (int[])source.Clone(), ValidPulseCount = source.Sum(), TotalPulseCount = source.Sum(),
                MeasurementTime = 11, LiveTime = 6,
                EnergyCalibration = new PolynomialEnergyCalibration {
                    PolynomialOrder = 1, Coefficients = new[] { start + 4.0, 8.0 } }
            };
            var fg = new EnergySpectrum(1, n) {
                Spectrum = (int[])raw.Clone(), ValidPulseCount = raw.Sum(), TotalPulseCount = raw.Sum(),
                MeasurementTime = 12, LiveTime = 9,
                EnergyCalibration = new PolynomialEnergyCalibration {
                    PolynomialOrder = 2, Coefficients = new[] { (double)offset, 2.0, 2.0 } }
            };
            var eighths = new int[n];
            for (int cell = 0; cell < 8 * m; cell++)
            {
                double x = start + cell + 0.5;
                if (x < offset - 2 || x > centres[n - 1] + 2 * (n - 1)) continue;
                int closest = 0;
                for (int j = 1; j < n; j++)
                    if (Math.Abs(x - centres[j]) < Math.Abs(x - centres[closest])) closest = j;
                eighths[closest] += source[cell / 8];
            }
            var rounded = SpectrumAriphmetics.BackgroundInScaleOf(bg, fg);
            var net = new SpectrumAriphmetics(fg).Substract(bg);
            long prefix = 0, expectedTotal = 0;
            int units = 0;
            for (int i = 0; i < n; i++)
            {
                string where = " seed " + seed + " trial " + trial + " bin " + i;
                units += eighths[i];
                prefix += rounded.Spectrum[i];
                Check(prefix == Math.Round(units / 8.0), "rounded prefix" + where);
                int expected = (int)Math.Round(Math.Max(0, raw[i] - 3 * eighths[i] / 16.0));
                Check(net.Spectrum[i] == expected, "net after fractional rebin" + where);
                expectedTotal += expected;
            }
            Check(rounded.TotalPulseCount == prefix && rounded.ValidPulseCount == prefix &&
                net.TotalPulseCount == expectedTotal && net.ValidPulseCount == expectedTotal &&
                bg.Spectrum.SequenceEqual(source) && fg.Spectrum.SequenceEqual(raw), "rebin totals or input mutation");
        }
    }
}
