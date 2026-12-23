using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Runtime.Serialization;
using System.Xml.Linq;
using BecquerelMonitor;
using BecquerelMonitor.EfficiencyMaker;
using BecquerelMonitor.Utils;
using BecquerelMonitor.FullSpectrumAnalysis;

static class OutputRiskTests
{
    const BindingFlags Instance = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
    static void Check(bool ok, string why) { if (!ok) throw new InvalidDataException(why); }
    static void Near(double expected, double actual, double tolerance, string why)
    {
        Check(!double.IsNaN(actual) && Math.Abs(expected - actual) <= tolerance,
            why + " expected " + expected.ToString("R", CultureInfo.InvariantCulture) + " got " + actual.ToString("R", CultureInfo.InvariantCulture));
    }
    static string Dir()
    {
        string p = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "output-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(p); return p;
    }
    static void Set(object obj, string field, object value)
    {
        var f = obj.GetType().GetField(field, Instance);
        if (f == null) throw new MissingFieldException(field);
        f.SetValue(obj, value);
    }
    static PolynomialEnergyCalibration Scale()
    {
        return new PolynomialEnergyCalibration { PolynomialOrder = 1, Coefficients = new[] { 0.0, 1.0 } };
    }
    static EnergySpectrum Spectrum(int[] counts, double live, double real)
    {
        return new EnergySpectrum(1, counts.Length) { Spectrum = counts, EnergyCalibration = Scale(),
            LiveTime = live, MeasurementTime = real, TotalPulseCount = counts.Sum(x => (long)x),
            ValidPulseCount = counts.Sum(x => (long)x) };
    }
    static EfficiencyConfigData Curve(double epsilon)
    {
        return new EfficiencyConfigData("synthetic") {
            Curve = new List<ROIEfficiencyData> {
                new ROIEfficiencyData { Energy = 100, Efficiency = epsilon, ErrorPercent = 0 },
                new ROIEfficiencyData { Energy = 1000, Efficiency = epsilon, ErrorPercent = 0 }
            }
        };
    }

    public static void TestActivityAndVolume()
    {
        var curve = Curve(0.1);
        var coeff = BecquerelCoefficient.ForLine(662, 50, curve);
        Check(coeff.Ok, "line coefficient refused");
        Near(20, coeff.Value, 1e-10, "line Bq per cps");
        // 100 foreground counts / 10 s minus 16 background counts / 20 s.
        double activity = ROIAriphmetics.CalculateActivity(coeff.Value, 100, 10, 16, 20);
        Near(184, activity, 1e-9, "net activity");
        var sample = new SampleInfoData { Volume = 4 };
        Near(46, activity / sample.Volume, 1e-9, "Bq per litre");
        Near(Math.Sqrt(100 + 0.25 * 16) * 2,
            ROIAriphmetics.CalculateActivityError(coeff.Value, 0, 100, 10, 16, 20, 1),
            1e-9, "Poisson activity uncertainty");
        var bad = BecquerelCoefficient.ForLine(1001, 50, curve);
        Check(!bad.Ok, "extrapolated activity");
    }

    public static void TestSelectionActivityAndVolume()
    {
        var cal = new PolynomialEnergyCalibration { PolynomialOrder = 1, Coefficients = new[] { 600.0, 1.0 } };
        var fg = Spectrum(new int[128], 10, 15);
        var bg = Spectrum(Enumerable.Repeat(40, 128).ToArray(), 20, 30);
        fg.EnergyCalibration = cal; bg.EnergyCalibration = cal;
        for (int i = 0; i < 128; ++i)
            fg.Spectrum[i] = 100 + (int)Math.Round(1000 * Math.Exp(-0.5 * Math.Pow((i - 64) / 4.0, 2)));
        var data = new ResultData { EnergySpectrum = fg, BackgroundEnergySpectrum = bg, Visible = true, Efficiency = Curve(0.1) };
        data.SampleInfo.Volume = 4;
        data.DetectedPeaks.Add(new Peak { Energy = 664, Channel = 64, Count = 1000, FWHM = 9.42,
            Nuclide = new NuclideDefinition { Name = "Cs-137", Energy = 664, Intencity = 50, Visible = true,
                Sets = new HashSet<Guid>() } });
        var view = (EnergySpectrumView)FormatterServices.GetUninitializedObject(typeof(EnergySpectrumView));
        Set(view, "energySpectrum", fg); Set(view, "backgroundEnergySpectrum", bg);
        Set(view, "energyCalibration", cal); Set(view, "baseEnergyCalibration", cal);
        Set(view, "backgroundEnergyCalibration", cal); Set(view, "backgroundNumberOfChannels", 128);
        Set(view, "selectionStart", 40); Set(view, "selectionEnd", 88);
        Set(view, "peakMode", PeakMode.Visible); Set(view, "backgroundMode", BackgroundMode.Invisible);
        Set(view, "activeResultData", data); Set(view, "selectionAnalyticsDirty", true);
        Set(view, "globalConfigManager", new GlobalConfigManager { GlobalConfig = new GlobalConfigInfo() });
        Set(view, "nuclideManager", new NuclideDefinitionManager {
            NuclideDefinitionFile = new NuclideDefinitionFile {
                NuclideDefinitions = new List<NuclideDefinition>(), NuclideSets = new List<NuclideSet>()
            }
        });
        typeof(EnergySpectrumView).GetMethod("EnsureSelectionAnalytics", Instance).Invoke(view, null);
        var analytics = typeof(EnergySpectrumView).GetField("selectionAnalytics", Instance).GetValue(view);
        Func<string, double> number = name => (double)analytics.GetType().GetProperty(name).GetValue(analytics);
        double gross = fg.Spectrum.Skip(40).Take(49).Sum(x => (double)x);
        double background = 49 * 40;
        double expected = (gross / 10 - background / 20) * 20;
        Near(expected, number("Activity"), expected * 1e-10, "selection Bq");
        Near(expected / 4, number("ActivityByVolume"), expected * 1e-10, "selection Bq/l");
        Near(number("ActivityError") / 4, number("ActivityByVolumeError"), 1e-10, "selection Bq/l error");
    }

    // AMBER35 and the 05.10.2026 decision. This characterizes the discontinuity,
    // not the physical validity of a rate at or above saturation.
    public static void TestSaturationDownstream()
    {
        var config = new DeviceConfigInfo { InputDeviceConfig = new AtomSpectraDeviceConfig { DeadTimeValue = 0.125 } };
        var curve = CurveWithGeometry(new GeometryModel { SourceType = GeometrySourceType.Point,
            PointDistance = 100, CrystalHeight = 30, CrystalDiameter = 30 }, 0.1);
        var manager = new DoseRateManager(new GlobalConfigManager { GlobalConfig = new GlobalConfigInfo() });
        var bg = Spectrum(new int[1024], 2, 2);
        bg.Spectrum[600] = 16;
        bg.ValidPulseCount = bg.TotalPulseCount = 16;
        foreach (int n in new[] { 15, 16, 17 })
        {
            var bins = new int[1024]; bins[600] = n;
            var s = Spectrum(bins, 99, 99);
            MeasurementController.SetSpectrumTimes(s, 2, config, false);
            var dose = manager.Calculate(new ResultData { EnergySpectrum = s, Efficiency = curve }, DoseRateInput.Of(curve, null));
            if (n == 15)
            {
                // All times are exact binary fractions. 15 / (2 - 15/8) = 120 cps.
                Check(s.LiveTime == 0.125 && s.EffectiveLiveTime == 0.125, "below limit");
                Near(560, ROIAriphmetics.CalculateActivity(5, n, s.EffectiveLiveTime, 16, 2), 1e-12, "net activity");
                Check(new SpectrumAriphmetics(s).Substract(bg).Spectrum[600] == 14, "background scaling");
                Check(dose != null && string.IsNullOrEmpty(dose.Refusal) && dose.Rate > 0, "valid dose");
                s.TotalPulseCount = 16;
                MeasurementController.SetSpectrumTimes(s, 2, config, false);
                Check(s.HasUnreliableLiveTime && s.ValidPulseCount == 15, "rejected event missing from exposure");
                dose = manager.Calculate(new ResultData { EnergySpectrum = s, Efficiency = curve }, DoseRateInput.Of(curve, null));
            }
            Check(s.LiveTime == 0 && s.EffectiveLiveTime == 0 && s.HasUnreliableLiveTime,
                "saturation exposure");
            Check(s.ObservedCountRate == n / 2.0 && new SpectrumAriphmetics(s).Substract(bg).Spectrum[600] == n,
                "preserve raw counts");
            Check(dose != null && !string.IsNullOrEmpty(dose.Refusal), "saturated dose accepted");
        }
    }

    public static void TestDoseMonoenergeticAndCurveChange()
    {
        var counts = new int[1024]; counts[600] = 1000;
        var data = new ResultData { EnergySpectrum = Spectrum(counts, 10, 20) };
        var curve = Curve(0.1);
        curve.Geometry = new GeometryModel { SourceType = GeometrySourceType.Point, PointDistance = 100,
            CrystalHeight = 30, CrystalDiameter = 30 };
        data.Efficiency = curve;
        var manager = new DoseRateManager(new GlobalConfigManager { GlobalConfig = new GlobalConfigInfo() });
        var first = manager.Calculate(data, DoseRateInput.Of(curve, null));
        Check(first != null && string.IsNullOrEmpty(first.Refusal), "dose refused: " + first?.Refusal);
        // 100 counts/s; 10 cm to front face plus 1.5 cm to crystal centre.
        // At the 600 keV node: NIST dry air mu_en/rho = 0.02953 cm²/g
        // https://physics.nist.gov/PhysRefData/XrayMassCoef/ComTab/air.html
        // Times J/photon, g/kg and 1.21 Sv/Gy (ICRP 74 A.21). Allow 1% for
        // 1 keV binning, rounded tabulated factors and the air data interpolation.
        double perFluence = 600000 * 1.602176634e-19 * 0.02953 * 1000 * 1.21;
        double expected = (1000.0 / 10 / 0.1) / (4 * Math.PI * 11.5 * 11.5) * perFluence * 3600 * 1e6;
        Near(expected, first.Rate, expected * 0.01, "monoenergetic dose uSv/h");
        Check(first.Approximate, "peak-only dose marker");
        var second = manager.Calculate(data, DoseRateInput.Of(CurveWithGeometry(curve.Geometry, 0.2), null));
        Check(string.IsNullOrEmpty(second.Refusal), "changed curve refused");
        Near(first.Rate / 2, second.Rate, first.Rate * 1e-10, "changed efficiency dose");
    }
    static EfficiencyConfigData CurveWithGeometry(GeometryModel geometry, double eps)
    {
        var c = Curve(eps); c.Geometry = geometry; return c;
    }

    // Independent per-channel sum, without DoseRateManager's range grouping or its interpolation.
    // NIST dry air, https://physics.nist.gov/PhysRefData/XrayMassCoef/ComTab/air.html
    // and ICRP 74 table A.21. Linear interpolation only between the four published nodes.
    static double DoseReference(int[] bins, double distanceCm, bool dense)
    {
        int[] energies = { 400, 500, 600, 800 };
        double[] absorption = { 0.02949, 0.02966, 0.02953, 0.02882 };
        double[] ambient = { 1.26, 1.23, 1.21, 1.19 };
        double sum = 0;
        for (int e = 400; e <= 800; e++)
        {
            int i = e < 500 ? 0 : e < 600 ? 1 : 2;
            double f = (double)(e - energies[i]) / (energies[i+1] - energies[i]);
            double mu = absorption[i] * (1-f) + absorption[i+1] * f;
            double h = ambient[i] * (1-f) + ambient[i+1] * f;
            double photons = bins[e] / 10.0 / (dense ? 20.0 / e : 0.22 - 0.0002 * e);
            sum += photons * e * 1.602176634e-16 * mu * 1000 * h;
        }
        return sum * 3.6e9 / (4 * Math.PI * distanceCm * distanceCm);
    }

    public static void TestDoseMixtureAndContinuum()
    {
        var manager = new DoseRateManager(new GlobalConfigManager { GlobalConfig = new GlobalConfigInfo() });
        foreach (bool continuum in new[] { false, true })
        foreach (bool dense in new[] { false, true })
        {
            var counts = new int[1024];
            if (continuum)
                for (int i = 400; i <= 800; i++) counts[i] = 801 - i;
            else { counts[400] = 4800; counts[600] = 1600; counts[800] = 900; }
            foreach (int mm in new[] { 100, 215 })
            {
                var curve = CurveWithGeometry(new GeometryModel { SourceType = GeometrySourceType.Point,
                    PointDistance = mm, CrystalHeight = 30, CrystalDiameter = 30 }, 0.2);
                // DoseRateEstimator uses a straight line for two nodes (unlike FsaEfficiency).
                curve.Curve[1].Efficiency = 0.02;
                if (dense)
                    curve.Curve = Enumerable.Range(1, 100).Select(i => new ROIEfficiencyData {
                        Energy = i * 10, Efficiency = 2.0 / i }).Skip(9).ToList();
                var input = DoseRateInput.Of(curve, null);
                double fsa, error;
                Check(BecquerelMonitor.FullSpectrumAnalysis.FsaEfficiency.FromConfig(curve).TryEval(600, out fsa, out error),
                    "FSA efficiency missing");
                Near(1.0 / 30, fsa, 1e-12, "FSA log-log efficiency");
                Near(dense ? 1.0 / 30 : 0.1, input.EfficiencyAt(600), 1e-12, "dose efficiency at 600");
                var data = new ResultData { EnergySpectrum = Spectrum(counts, 10, 30), Efficiency = curve };
                var dose = manager.Calculate(data, input);
                Check(dose != null && string.IsNullOrEmpty(dose.Refusal) && dose.Approximate, "dose spectrum refused");
                Near(counts.Sum(), dose.Ranges.Sum(r => r.Counts), 0, "dose count conservation");
                double expected = DoseReference(counts, mm / 10.0 + 1.5, dense);
                Console.WriteLine(string.Format(CultureInfo.InvariantCulture,
                    "Dose continuum={0} distance={1} mm expected={2:R} actual={3:R} dense={4}", continuum, mm, expected, dose.Rate, dense));
                // 1% at the tabulated nodes as for the single line. Allow one further
                // percent for linear interpolation and range centroids across the band.
                Near(expected, dose.Rate, expected * (continuum ? 0.02 : 0.01), "dose spectral integral");
            }
        }
    }

    public static void TestDoseChannelBoundaries()
    {
        var m = typeof(DoseRateManager).GetMethod("ChannelSpan", BindingFlags.Static | BindingFlags.NonPublic);
        object[] args = { Scale(), 4, 4, -10.0, 100.0, 0, 0 };
        m.Invoke(null, args);
        Check((int)args[5] == 0 && (int)args[6] == 4, "full span must include final channel");
        args = new object[] { Scale(), 4, 4, 3.0, 4.0, 0, 0 };
        m.Invoke(null, args);
        Check((int)args[5] == 3 && (int)args[6] == 4, "last channel span");
        args = new object[] { Scale(), 4, 4, 0.0, 1.0, 0, 0 };
        m.Invoke(null, args);
        Check((int)args[5] == 0 && (int)args[6] == 1, "first channel span");
    }

    public static void TestSelectionIncludesEdgeChannels()
    {
        var cal = Scale();
        var fg = Spectrum(new[] { 11, 2, 3, 29 }, 10, 12);
        fg.EnergyCalibration = cal;
        var data = new ResultData { EnergySpectrum = fg, Visible = true };
        var view = (EnergySpectrumView)FormatterServices.GetUninitializedObject(typeof(EnergySpectrumView));
        Set(view, "energySpectrum", fg); Set(view, "energyCalibration", cal);
        Set(view, "baseEnergyCalibration", cal); Set(view, "activeResultData", data);
        Set(view, "backgroundMode", BackgroundMode.Invisible);
        Set(view, "globalConfigManager", new GlobalConfigManager { GlobalConfig = new GlobalConfigInfo() });
        foreach (var range in new[] { new[] { 0, 0, 11 }, new[] { 3, 3, 29 }, new[] { 0, 3, 45 } })
        {
            Set(view, "selectionStart", range[0]); Set(view, "selectionEnd", range[1]);
            Set(view, "selectionAnalyticsDirty", true);
            typeof(EnergySpectrumView).GetMethod("EnsureSelectionAnalytics", Instance).Invoke(view, null);
            var analytics = typeof(EnergySpectrumView).GetField("selectionAnalytics", Instance).GetValue(view);
            double gross = (double)analytics.GetType().GetProperty("GrossCounts").GetValue(analytics);
            Check(gross == range[2], "selection edge " + range[0] + ".." + range[1]);
        }
    }

    public static void TestCsvWithBackgroundAndRetry()
    {
        string dir = Dir(), path = Path.Combine(dir, "spectrum.csv");
        var singleton = typeof(GlobalConfigManager).GetField("instance", BindingFlags.Static | BindingFlags.NonPublic);
        object previous = singleton.GetValue(null);
        try
        {
            var config = new GlobalConfigManager { GlobalConfig = new GlobalConfigInfo() };
            Set(config, "isLoaded", true);
            singleton.SetValue(null, config);
            var fg = Spectrum(new[] { 10, 40, 6 }, 10, 15.25);
            // Real-time ratio 1/4 and live-time ratio 1/2 must stay
            // distinguishable even after integer rounding.
            var bg = Spectrum(new[] { 4, 20, 2 }, 20, 61);
            var data = new ResultData { EnergySpectrum = fg, BackgroundEnergySpectrum = bg };
            var doc = (DocEnergySpectrum)FormatterServices.GetUninitializedObject(typeof(DocEnergySpectrum));
            doc.ResultDataFile = new ResultDataFile(); doc.ResultDataFile.ResultDataList.Add(data);
            var dm = new DocumentManager();
            dm.WriteEnergyCsvFile(doc, path, BackgroundMode.Substract, SmoothingMethod.None);
            string[] lines = File.ReadAllLines(path);
            Check(lines.Length == 4 && lines[0] == "Channel,Energy,Counts (TotalTime=15.25s)" &&
                lines[1] == "0,0,8" && lines[2] == "1,1,30" && lines[3] == "2,2,5", "CSV energy/background/live scaling");
            byte[] before = File.ReadAllBytes(path);
            bool failed = false;
            using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                try { dm.WriteCsvFile(doc, path); }
                catch (IOException) { failed = true; }
            }
            Check(failed && before.SequenceEqual(File.ReadAllBytes(path)), "locked CSV changed");
            dm.WriteCsvFile(doc, path);
            lines = File.ReadAllLines(path);
            Check(lines[0] == "Channel,Counts (TotalTime=15.25s)" &&
                lines.Skip(1).SequenceEqual(new[] { "0,10", "1,40", "2,6" }), "CSV retry");
            Check(fg.Spectrum.SequenceEqual(new[] { 10, 40, 6 }) && bg.Spectrum.SequenceEqual(new[] { 4, 20, 2 }), "CSV mutated input");
        }
        finally { singleton.SetValue(null, previous); RiskTests.DeleteTestDirectory(dir); }
    }

    static byte[] ImageStub() => Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+/lS8AAAAASUVORK5CYII=");

    // Use the entire report builder and the saved SpreadsheetML. The fit is an
    // independent input in Bq, with Z = activity / one standard deviation.
    static Dictionary<string, string>[] Workbook(bool saturated = false, bool relative = false)
    {
        string dir = Dir(), path = Path.Combine(dir, "all.xlsx");
        var flags = BindingFlags.Static | BindingFlags.NonPublic;
        var global = typeof(GlobalConfigManager).GetField("instance", flags);
        var library = typeof(NuclideDefinitionManager).GetField("instance", flags);
        object previous = global.GetValue(null), oldLibrary = library.GetValue(null);
        try
        {
            var config = new GlobalConfigManager { GlobalConfig = new GlobalConfigInfo() };
            Set(config, "isLoaded", true);
            global.SetValue(null, config);
            var definitions = new NuclideDefinitionManager { NuclideDefinitionFile = new NuclideDefinitionFile() };
            Set(definitions, "isLoaded", true);
            library.SetValue(null, definitions);
            var fg = Spectrum(new[] { 10, 40, 6 }, 10, 15.25);
            var bg = Spectrum(new[] { 4, 20, 2 }, 20, 61);
            var data = new ResultData { EnergySpectrum = fg, BackgroundEnergySpectrum = bg };
            data.SampleInfo.Weight = 2;
            data.SampleInfo.Volume = 0.25;
            if (saturated) fg.SetCalculatedLiveTime(1, 0.125);
            var doc = (DocEnergySpectrum)FormatterServices.GetUninitializedObject(typeof(DocEnergySpectrum));
            doc.ResultDataFile = new ResultDataFile();
            doc.ResultDataFile.ResultDataList.Add(data);
            Set(doc, "fsaSession", new FsaAnalysisSession());
            Set(doc, "view", FormatterServices.GetUninitializedObject(typeof(DocEnergySpectrum).GetField("view", Instance).FieldType));
            var fit = new FsaResult {
                ResponseMatrixUsed = !relative, LiveTime = 10, BackgroundUsed = true, BackgroundScale = 0.5,
                Components = new List<FsaComponentResult> {
                    new FsaComponentResult { Name = "Co-60", Kind = FsaComponentKind.Single,
                        Curve = new[] { 0.0, 30.0, 0.0 }, CountRate = 12, Z = 6, PeakCounts = 30,
                        DetectionLimitRate = 3 }
                }
            };
            var sheets = SpectrumReportData.Build(doc, fit, new DoseRate { Rate = 0.75, Error = 0.125 },
                ResultCorrection.Nothing);
            SpectrumReportWriter.Write(path, true, sheets, ImageStub(), null);
            using (var zip = ZipFile.OpenRead(path))
            {
                XNamespace ns = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
                return Enumerable.Range(1, 8).Select(i => {
                    using (var input = zip.GetEntry("xl/worksheets/sheet" + i + ".xml").Open())
                        return XDocument.Load(input).Descendants(ns + "c").ToDictionary(
                            c => (string)c.Attribute("r"), c => c.Value);
                }).ToArray();
            }
        }
        finally
        {
            global.SetValue(null, previous);
            library.SetValue(null, oldLibrary);
            RiskTests.DeleteTestDirectory(dir);
        }
    }

    public static void TestReportActivityUnits()
    {
        var row = Workbook()[1];
        Check(row["A2"] == "Co-60" && row["E2"] == "12" && row["H2"] == "6" && row["K2"] == "48",
            "report activity units");
        // These are exact multiples of powers of two, including the volume.
        double sigma = 2 * double.Parse(row["D2"], CultureInfo.InvariantCulture);
        Check(sigma > 0 && double.Parse(row["F2"], CultureInfo.InvariantCulture) == sigma &&
            double.Parse(row["I2"], CultureInfo.InvariantCulture) == sigma / 2 &&
            double.Parse(row["L2"], CultureInfo.InvariantCulture) == sigma * 4, "report uncertainty units");
        Check(row["G2"] == "3" && row["J2"] == "1.5" && row["M2"] == "12", "report detection limits");
    }

    public static void TestReportBackgroundAndDose()
    {
        var sheets = Workbook();
        Check(sheets[3]["B5"] == "0.5" && sheets[3]["B8"] == "61" && sheets[3]["B9"] == "20"
            && sheets[3]["B11"] == "26", "report background timing");
        Check(sheets[6]["B2"] == "0.75" && sheets[6]["B3"] == "0.125", "report dose values");
    }

    public static void TestReportOverloadSuppressesStaleValues()
    {
        var sheets = Workbook(saturated: true);
        Check(!sheets[1].ContainsKey("E2") && !sheets[6].ContainsKey("B3") &&
            sheets[6]["B2"] != "0.75" && !sheets[7].Values.Contains("Co-60"), "stale report results");
    }

    public static void TestReportRelativeFitNoActivity()
    {
        var row = Workbook(relative: true)[1];
        Check(row["A2"] == "Co-60" && !"EFGHIJKLM".Any(col => row.ContainsKey(col + "2")),
            "relative fit published Bq");
    }

    public static void TestMeasuredWorkbook()
    {
        string dir = Dir(), path = Path.Combine(dir, "measurement.xlsx");
        var culture = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("en-US");
            var spectrum = Spectrum(new[] { 1500000000, 0, 1500000000 }, 10.25, 16);
            spectrum.TotalPulseCount += 7;
            var sheet = new SpectrumReportSheet("Measurement");
            sheet.Add("Field", "Value");
            typeof(SpectrumReportData).GetMethod("SpectrumTotals", BindingFlags.Static | BindingFlags.NonPublic)
                .Invoke(null, new object[] { sheet, spectrum });
            SpectrumReportWriter.Write(path, true, new[] { sheet }, ImageStub(), null);
            using (var zip = ZipFile.OpenRead(path))
            using (var stream = zip.GetEntry("xl/worksheets/sheet1.xml").Open())
            {
                var xml = XDocument.Load(stream);
                XNamespace ns = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
                var rows = xml.Descendants(ns + "row").Skip(1).ToDictionary(
                    row => row.Descendants(ns + "t").First().Value,
                    row => row.Descendants(ns + "v").Single().Value);
                Check(rows["Measurement time (s)"] == "16" && rows["Live time (s)"] == "10.25" &&
                    rows["Total pulses"] == "3000000007" && rows["Accepted pulses"] == "3000000000" &&
                    rows["Rejected pulses"] == "7" && rows["Average accepted count rate (pulses/s)"] == "187500000",
                    "workbook measurement fields");
            }
        }
        finally { CultureInfo.CurrentUICulture = culture; RiskTests.DeleteTestDirectory(dir); }
    }

    public static void TestWorkbookRowsAndRetry()
    {
        string dir = Dir(), path = Path.Combine(dir, "report.xlsx");
        try
        {
            var sheet = new SpectrumReportSheet("Counts");
            sheet.Add("Channel", "Energy", "Counts", "Label");
            sheet.Add(0, 0.5, 12L, "=literal");
            sheet.Add(1, 1.5, 23L, "Cs-137");
            var sheets = new[] { sheet };
            byte[] png = ImageStub();
            SpectrumReportWriter.Write(path, true, sheets, png, null);
            using (var zip = ZipFile.OpenRead(path))
            {
                using (var stream = zip.GetEntry("xl/worksheets/sheet1.xml").Open())
                {
                    var xml = XDocument.Load(stream);
                    XNamespace ns = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
                    var cells = xml.Descendants(ns + "c").ToDictionary(c => (string)c.Attribute("r"));
                    Func<string, string> value = address => cells[address].Descendants(ns + "v").Select(x => x.Value)
                        .Concat(cells[address].Descendants(ns + "t").Select(x => x.Value)).Single();
                    Check(value("A1") == "Channel" && value("D1") == "Label" &&
                        value("A2") == "0" && value("B2") == "0.5" && value("C2") == "12" &&
                        value("D2") == "=literal" && value("A3") == "1" && value("C3") == "23" &&
                        value("D3") == "Cs-137" && !xml.Descendants(ns + "f").Any(), "XLSX cells");
                }
            }
            byte[] before = File.ReadAllBytes(path);
            bool failed = false;
            using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                try { SpectrumReportWriter.Write(path, true, sheets, png, null); }
                catch (IOException) { failed = true; }
            }
            Check(failed && before.SequenceEqual(File.ReadAllBytes(path)), "locked workbook changed");
            sheet.Add(2, 2.5, 34L, "retry");
            SpectrumReportWriter.Write(path, true, sheets, png, null);
            using (var zip = ZipFile.OpenRead(path))
            using (var stream = zip.GetEntry("xl/worksheets/sheet1.xml").Open())
            {
                XNamespace ns = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
                var xml = XDocument.Load(stream);
                Check(xml.Descendants(ns + "row").Count() == 4 &&
                    xml.Descendants(ns + "c").Single(c => (string)c.Attribute("r") == "C4").Value == "34",
                    "workbook retry rows");
            }
        }
        finally { RiskTests.DeleteTestDirectory(dir); }
    }

    public static void TestLegacyConfigAndLockedReplacement()
    {
        string dir = Dir(), path = Path.Combine(dir, "BecquerelMonitor.xml");
        var probe = AppUi.Probe;
        try
        {
            File.WriteAllText(path, "<?xml version=\"1.0\"?><GlobalConfigInfo><Language>ru-RU</Language><MainFormTop>123</MainFormTop><UnknownFutureSetting>42</UnknownFutureSetting></GlobalConfigInfo>");
            var config = new GlobalConfigManager();
            Set(config, "becqMoniMainConfig", path);
            config.LoadConfigFile();
            Check(config.GlobalConfig.Language == "ru-RU" && config.GlobalConfig.MainFormTop == 123, "legacy config fields");
            byte[] before = File.ReadAllBytes(path);
            int reports = 0;
            AppUi.Probe = (kind, message, caption) => { ++reports; return false; };
            using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read))
                config.SaveConfigFile();
            Check(reports > 0 && before.SequenceEqual(File.ReadAllBytes(path)), "locked config replacement");
            config.GlobalConfig.MainFormTop = 321;
            config.SaveConfigFile();
            var xml = XDocument.Load(path);
            Check(xml.Root.Element("Language").Value == "ru-RU" && xml.Root.Element("MainFormTop").Value == "321",
                "config retry");
            Check((string)xml.Root.Element("UnknownFutureSetting") == "42", "lost future root setting");
        }
        finally { AppUi.Probe = probe; RiskTests.DeleteTestDirectory(dir); }
    }

    public static void TestFutureConfigSections()
    {
        string dir = Dir(), path = Path.Combine(dir, "BecquerelMonitor.xml");
        try
        {
            XNamespace future = "urn:becqmoni:future-test";
            string[] sections = { "MeasurementConfig", "SoundConfig", "ColorConfig", "ChartViewConfig",
                "FsaCalculation", "Spectrogram" };
            Func<string, XElement> section = name => new XElement(name, new XAttribute(future + "v", "2"),
                new XElement(future + "option", new XElement("key", name)), new XElement(future + "option", "B"));
            var root = section("GlobalConfigInfo");
            root.Add(new XAttribute(XNamespace.Xmlns + "t", "urn:future-types"),
                new XAttribute(future + "kind", "t:Profile"));
            foreach (string name in sections) root.Add(section(name));
            root.Element("Spectrogram").Add(section("Search"));
            root.Element("FsaCalculation").Add(new XElement("ChainEquilibrium", false));
            root.Add(new XElement("MainFormTop", 101));
            root.Save(path);
            for (int pass = 0; pass < 2; pass++)
            {
                var config = new GlobalConfigManager();
                Set(config, "becqMoniMainConfig", path);
                config.LoadConfigFile();
                Check(!config.GlobalConfig.FsaCalculation.ChainEquilibrium &&
                    config.GlobalConfig.MainFormTop == 101 + pass, "future config typed values");
                ++config.GlobalConfig.MainFormTop;
                config.SaveConfigFile();
                var saved = XElement.Load(path);
                Check(saved.GetNamespaceOfPrefix("t") == "urn:future-types" &&
                    (string)saved.Attribute(future + "kind") == "t:Profile", "future config namespace");
                Check(saved.Elements("MainFormTop").Single().Value == (102 + pass).ToString(CultureInfo.InvariantCulture),
                    "future config known update");
                foreach (var node in sections.Select(n => saved.Element(n)).Concat(new[] {
                    saved, saved.Element("Spectrogram")?.Element("Search") }))
                {
                    Check(node != null && (string)node.Attribute(future + "v") == "2" &&
                        node.Elements(future + "option").Select(e => e.Value).SequenceEqual(new[] { node.Name.LocalName, "B" }) &&
                        node.Element(future + "option").Element("key") != null, "future config subtree");
                }
            }
        }
        finally { RiskTests.DeleteTestDirectory(dir); }
    }
}
