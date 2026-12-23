using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Serialization;
using System.Text;
using System.Xml.Linq;
using BecquerelMonitor;
using BecquerelMonitor.Utils;

static class FormatChainRiskTests
{
    static void Check(bool ok, string detail)
    {
        if (!ok) throw new InvalidDataException(detail);
    }
    static void Isolated(Action<string> test)
    {
        string dir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "format-chain-" + Guid.NewGuid().ToString("N"));
        var field = typeof(GlobalConfigManager).GetField("instance", BindingFlags.Static | BindingFlags.NonPublic);
        object old = field.GetValue(null);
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
            field.SetValue(null, old);
            CultureInfo.CurrentCulture = culture;
            RiskTests.DeleteTestDirectory(dir);
        }
    }
    static DocEnergySpectrum Document()
    {
        var device = new DeviceConfigInfo { Name = "Synthetic", Guid = "00000000-0000-0000-0000-000000000001",
            InputDeviceConfig = new AtomSpectraDeviceConfig { DeadTimeValue = 0.125 }, LiveTimeWarningFraction = 0.25 };
        var s = new EnergySpectrum(1, 3) { EnergyCalibration = new PolynomialEnergyCalibration {
            PolynomialOrder = 1, Coefficients = new[] { 1.0, 2.0 } } };
        s.Spectrum[0] = 2; s.Spectrum[1] = 5; s.Spectrum[2] = 7;
        s.ValidPulseCount = 14; s.TotalPulseCount = 14;
        MeasurementController.SetSpectrumTimes(s, 10, device, false);
        var doc = new DocEnergySpectrum();
        doc.ResultDataFile = new ResultDataFile();
        doc.ResultDataFile.InitFormatVersion();
        doc.ResultDataFile.ResultDataList.Add(new ResultData { DeviceConfig = device, EnergySpectrum = s });
        return doc;
    }
    static void Bins(DocEnergySpectrum doc, int[] expected, double time)
    {
        var s = doc.ActiveResultData.EnergySpectrum;
        Check(s.Spectrum.SequenceEqual(expected) && s.ValidPulseCount == expected.Sum(x => (long)x)
            && s.TotalPulseCount == expected.Sum(x => (long)x) && s.MeasurementTime == time,
            "imported counts or time differ");
    }
    public static void TestIndependentLsrmBytes()
    {
        byte[] head = Encoding.ASCII.GetBytes("SHIFR=TEST\r\nTLIVE=7.25\r\nTREAL=10\r\nSPECTRSIZE=3\r\nENERGY=1,1.5,2\r\nSPECTR=");
        byte[] bytes = head.Concat(new byte[] { 1,0,0,0, 0,1,0,0, 3,2,1,0 }).ToArray();
        var parsed = LsrmSpeFile.Parse(bytes);
        Check(parsed.Counts.SequenceEqual(new uint[] { 1, 256, 66051 }) && parsed.HasLiveTime
            && parsed.LiveTime == 7.25 && parsed.RealTime == 10 && parsed.Shifr == "TEST"
            && parsed.EnergyCoefficients.SequenceEqual(new[] { 1.5, 2.0 }), "LSRM external bytes");
        try { LsrmSpeFile.Parse(bytes.Take(bytes.Length - 1).ToArray()); }
        catch (LsrmSpeFormatException e) { Check(e.Failure == LsrmSpeFailure.Truncated, "wrong LSRM failure"); return; }
        throw new InvalidDataException("truncated LSRM accepted");
    }
    public static void TestLsrmExportBinaryLayout()
    {
        var data = new LsrmSpeData { Counts = new uint[] { 0x01020304, 17, 0 }, LiveTime = 7.25,
            HasLiveTime = true, RealTime = 10, EnergyCoefficients = new[] { 1.5, 2.0 }, Shifr = "TEST" };
        byte[] bytes = LsrmSpeFile.Build(data);
        byte[] marker = Encoding.ASCII.GetBytes("SPECTR=");
        int at = -1;
        for (int i = 0; i <= bytes.Length - marker.Length; i++)
            if (bytes.Skip(i).Take(marker.Length).SequenceEqual(marker)) { at = i; break; }
        Check(at > 0 && bytes.Skip(at + marker.Length).SequenceEqual(new byte[] { 4,3,2,1, 17,0,0,0, 0,0,0,0 }),
            "LSRM little-endian payload");
        string header = Encoding.GetEncoding(1251).GetString(bytes, 0, at);
        Check(header.Contains("TLIVE=7.25") && header.Contains("TREAL=10.00")
            && header.Contains("SPECTRSIZE=3") && header.Contains("ENERGY=1,1.5,2,"), "LSRM invariant header");
    }
    public static void TestAtomExternalImport()
    {
        Isolated(dir => {
            var doc = Document();
            string path = Path.Combine(dir, "atom.txt");
            File.WriteAllText(path, "FORMAT: 3\nsummary\n1700000000000\n0\n0\n0\nTest\nDetector\n12.5\n3\n1\n1.5\n2\n3\n7\n11\n");
            new DocumentManager().ImportDocumentAtomSpectra(doc, path);
            Bins(doc, new[] { 3, 7, 11 }, 12.5);
            Check(((PolynomialEnergyCalibration)doc.ActiveResultData.EnergySpectrum.EnergyCalibration)
                .Coefficients.SequenceEqual(new[] { 1.5, 2.0 }), "Atom calibration");
        });
    }
    public static void TestGbsExternalImport()
    {
        Isolated(dir => {
            var doc = Document();
            string path = Path.Combine(dir, "gbs.spe");
            File.WriteAllText(path, "$SPEC_ID:\nSynthetic\n$DATE_MEA:\n11/30/2024 21:02:07\n$MEAS_TIM:\n8.5  10\n" +
                "$DATA:\n0 2\n3\n7\n11\n$ENER_DATA_X:\n2\n0 1.5\n2 5.5\n$COUNTS:\n21\n");
            new DocumentManager().ImportDocumentGBS(doc, path);
            Bins(doc, new[] { 3, 7, 11 }, 10);
            var s = doc.ActiveResultData.EnergySpectrum;
            Check(s.LiveTime == 8.5 && Math.Abs(s.EnergyCalibration.ChannelToEnergy(1) - 3.5) < 1e-8,
                "GBS live time or calibration");
        });
    }
    public static void TestCsvExternalImport()
    {
        Isolated(dir => {
            var doc = Document();
            string path = Path.Combine(dir, "counts.csv");
            File.WriteAllText(path, "Channel,Counts (TotalTime=12.5s)\n0,3\n1,7\n2,11\n");
            new DocumentManager().ImportCsvToDocument(doc, 0, path);
            Bins(doc, new[] { 3, 7, 11 }, 12.5);
        });
    }
    public static void TestN42ImportKeepsForegroundAndCalibration()
    {
        Isolated(dir => {
            var source = Document();
            string path = Path.Combine(dir, "measurement.n42");
            var manager = new DocumentManager();
            manager.WriteN42File(source, path);
            var xml = XDocument.Load(path);
            var spectrum = xml.Descendants().Single(e => e.Name.LocalName == "Spectrum");
            Check(spectrum.Descendants().Single(e => e.Name.LocalName == "ChannelData").Value.Trim() == "2 5 7",
                "N42 channel payload");
            var target = Document();
            target.ActiveResultData.EnergySpectrum.Spectrum[0] = 99;
            manager.ImportDocumentN42(target, path);
            Bins(target, new[] { 2, 5, 7 }, 10);
            NearEnergy(target.ActiveResultData.EnergySpectrum.EnergyCalibration.ChannelToEnergy(1), 3);
        });
    }
    static void NearEnergy(double actual, double expected)
    {
        Check(Math.Abs(actual - expected) < 1e-8, "N42 center calibration");
    }
}
