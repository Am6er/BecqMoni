using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Serialization;
using System.Threading;
using System.Xml;
using System.Xml.Serialization;
using BecquerelMonitor;
using BecquerelMonitor.Utils;

static class StorageRiskTests
{
    sealed class ConfigScope : IDisposable
    {
        readonly FieldInfo singleton = typeof(GlobalConfigManager).GetField("instance", BindingFlags.Static | BindingFlags.NonPublic);
        readonly object previous;
        public ConfigScope()
        {
            previous = singleton.GetValue(null);
            var config = new GlobalConfigManager { GlobalConfig = new GlobalConfigInfo() };
            typeof(GlobalConfigManager).GetField("isLoaded", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(config, true);
            singleton.SetValue(null, config);
        }
        public void Dispose() { singleton.SetValue(null, previous); }
    }
    static void Check(bool ok, string detail) { if (!ok) throw new InvalidDataException(detail); }
    static string Dir()
    {
        string p = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "storage-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(p);
        File.WriteAllText(Path.Combine(p, ".storage-test"), "BecqMoni synthetic storage v1");
        return p;
    }
    static ResultDataFile Document()
    {
        var file = new ResultDataFile(); file.InitFormatVersion();
        foreach (int i in new[] { 1, 2 })
        {
            var fg = new EnergySpectrum(1, 3) {
                Spectrum = new[] { i, int.MaxValue, 7 },
                EnergyCalibration = new PolynomialEnergyCalibration {
                    PolynomialOrder = 1, Coefficients = new[] { 0.5, 2.0 }
                },
                MeasurementTime = 15.25 + i, LiveTime = 10.5 + i,
                TotalPulseCount = (long)int.MaxValue + i + 7, ValidPulseCount = (long)int.MaxValue + i + 7
            };
            var bg = new EnergySpectrum(1, 3) {
                Spectrum = new[] { 4, i, 6 }, EnergyCalibration = fg.EnergyCalibration.Clone(),
                MeasurementTime = 40, LiveTime = 30, TotalPulseCount = 10 + i, ValidPulseCount = 10 + i
            };
            file.ResultDataList.Add(new ResultData { EnergySpectrum = fg, BackgroundEnergySpectrum = bg });
        }
        return file;
    }
    static void Save(string path, ResultDataFile data)
    {
        AtomicFileWriter.Write(path, s => new XmlSerializer(typeof(ResultDataFile)).Serialize(s, data));
    }
    static void Verify(string path)
    {
        var doc = DocumentManager.ReadResultDataFile(path);
        Check(doc.ResultDataList.Count == 2, "spectrum count");
        for (int j = 0; j < 2; ++j)
        {
            int i = j + 1;
            var fg = doc.ResultDataList[j].EnergySpectrum;
            var bg = doc.ResultDataList[j].BackgroundEnergySpectrum;
            Check(fg.Spectrum.SequenceEqual(new[] { i, int.MaxValue, 7 }) &&
                fg.TotalPulseCount == (long)int.MaxValue + i + 7 && fg.ValidPulseCount == fg.TotalPulseCount,
                "32-bit channel and 64-bit total");
            Check(fg.MeasurementTime == 15.25 + i && fg.LiveTime == 10.5 + i &&
                fg.EnergyCalibration.ChannelToEnergy(2) == 4.5, "foreground scale/time");
            Check(bg.Spectrum.SequenceEqual(new[] { 4, i, 6 }) && bg.LiveTime == 30 &&
                bg.MeasurementTime == 40, "background scale/time");
        }
    }

    public static void TestAtomicProcessCrash() { using (new ConfigScope()) AtomicProcessCrash(); }
    public static void TestLegacyIndependentXml() { using (new ConfigScope()) LegacyIndependentXml(); }
    public static void TestMalformedXmlAndChannelLengths() { using (new ConfigScope()) MalformedXmlAndChannelLengths(); }
    public static void TestAutoSaveLockedPreservesPrevious() { using (new ConfigScope()) AutoSaveLockedPreservesPrevious(); }

    public static void TestDiskFullAndBackup()
    {
        using (new ConfigScope())
        {
            string dir = Dir(), path = Path.Combine(dir, "measurement.xml"), backup = path + ".bak";
            try
            {
                Save(path, Document());
                byte[] original = File.ReadAllBytes(path);
                var next = Document();
                next.ResultDataList[1].EnergySpectrum.MeasurementTime = 314.25;
                byte[] payload;
                using (var buffer = new MemoryStream())
                {
                    new XmlSerializer(typeof(ResultDataFile)).Serialize(buffer, next);
                    payload = buffer.ToArray();
                }
                foreach (int cut in new[] { 0, 1, payload.Length / 2, payload.Length - 1, payload.Length })
                {
                    byte[] previousBackup = { 7, 3, 5 };
                    File.WriteAllBytes(backup, previousBackup);
                    var full = new IOException("injected ERROR_DISK_FULL", unchecked((int)0x80070070));
                    try
                    {
                        AtomicFileWriter.Write(path, s => {
                            s.Write(payload, 0, cut);
                            s.Flush();
                            Check(File.ReadAllBytes(path).SequenceEqual(original), "premature XML publication");
                            throw full;
                        }, true, backup);
                        throw new Exception("disk full ignored");
                    }
                    catch (IOException e) { Check(e == full, "disk error replaced"); }
                    Check(File.Exists(path) && File.Exists(backup) && File.ReadAllBytes(path).SequenceEqual(original) &&
                        File.ReadAllBytes(backup).SequenceEqual(previousBackup) &&
                        Directory.GetFiles(dir, "*.tmp").Length == 0, "disk full lost generation");
                    Verify(path);
                }
                AtomicFileWriter.Write(path, s => s.Write(payload, 0, payload.Length), true, backup);
                Verify(backup);
                Check(File.ReadAllBytes(backup).SequenceEqual(original) &&
                    DocumentManager.ReadResultDataFile(path).ResultDataList[1].EnergySpectrum.MeasurementTime == 314.25,
                    "disk full retry or backup");
            }
            finally { RiskTests.DeleteTestDirectory(dir); }
        }
    }

    public static void TestBackgroundTransaction()
    {
        using (new ConfigScope())
        {
            string dir = Dir(), path = Path.Combine(dir, "replacement.xml");
            var probe = AppUi.Probe;
            try
            {
                int warnings = 0, questions = 0;
                AppUi.Probe = (kind, message, caption) =>
                {
                    if (kind == "ask") questions++;
                    if (message.Contains(BecquerelMonitor.Properties.Resources.ERRChannelLimit)) warnings++;
                    return true; // even consenting to repair cannot fix an overflowing bin
                };
                var manager = new DocumentManager();
                var current = Document().ResultDataList[0];
                var before = current.BackgroundEnergySpectrum;
                current.BackgroundSpectrumPathname = "old.xml";
                current.BackgroundSpectrumFile = "old.xml";
                var file = Document();
                var first = file.ResultDataList[0];
                var large = new EnergySpectrum(1, 6) {
                    EnergyCalibration = new PolynomialEnergyCalibration { Coefficients = new[] { 0.0, 1.0 } },
                    Spectrum = new[] { int.MaxValue, 1, 2, 0, 0, 0 }, MeasurementTime = 10,
                    ValidPulseCount = 2147483650L, TotalPulseCount = 2147483650L
                };
                first.BackgroundEnergySpectrum = large;
                Save(path, file);
                Check(!manager.TrySelectBackground(current, path) && questions == 0 && warnings == 1,
                    "embedded background overflow offered repair " + questions + "/" + warnings);
                first.BackgroundEnergySpectrum = null;
                first.EnergySpectrum = large;
                Save(path, file);
                Check(!manager.TrySelectBackground(current, path) && warnings == 2 &&
                    current.BackgroundSpectrumFile == "old.xml" && current.BackgroundSpectrumPathname == "old.xml" &&
                    ReferenceEquals(before, current.BackgroundEnergySpectrum), "failed background changed metadata");
                large.Spectrum[0] = 10;
                large.TotalPulseCount = large.ValidPulseCount = 13;
                Save(path, file);
                Check(manager.TrySelectBackground(current, path) && current.BackgroundSpectrumFile == "replacement.xml" &&
                    current.BackgroundSpectrumPathname == path &&
                    current.BackgroundEnergySpectrum.Spectrum.SequenceEqual(new[] { 11, 2, 0 }), "background retry");
            }
            finally { AppUi.Probe = probe; RiskTests.DeleteTestDirectory(dir); }
        }
    }

    static void AtomicProcessCrash()
    {
        string dir = Dir(), path = Path.Combine(dir, "measurement.xml"), ready = Path.Combine(dir, "ready");
        try
        {
            Save(path, Document());
            byte[] original = File.ReadAllBytes(path);
            var psi = new ProcessStartInfo(typeof(StorageRiskTests).Assembly.Location,
                "--storage-worker atomic \"" + path + "\" \"" + ready + "\"") {
                UseShellExecute = false, CreateNoWindow = true
            };
            using (var p = Process.Start(psi))
            {
                try
                {
                    var clock = Stopwatch.StartNew();
                    while (!File.Exists(ready) && !p.HasExited && clock.ElapsedMilliseconds < 30000) Thread.Sleep(20);
                    Check(File.Exists(ready), "atomic child not ready");
                }
                finally
                {
                    if (!p.HasExited) p.Kill();
                    Check(p.WaitForExit(10000), "atomic child still running");
                }
            }
            Check(File.Exists(path) && original.SequenceEqual(File.ReadAllBytes(path)), "crash destroyed previous XML");
            Check(Directory.GetFiles(dir, "*.tmp").Length == 1, "interrupted temp missing");
            Verify(path);
            Save(path, Document());
            Verify(path);
        }
        finally { RiskTests.DeleteTestDirectory(dir); }
    }

    static void LegacyIndependentXml()
    {
        string dir = Dir(), path = Path.Combine(dir, "legacy.xml");
        try
        {
            // Hand-authored 0.97b XML. No current serializer generates this fixture.
            File.WriteAllText(path, @"<ResultDataFile><ResultDataList>
<ResultData><EnergySpectrum><NumberOfChannels>3</NumberOfChannels><EnergyOffset>2.5</EnergyOffset><EnergyCoefficient>1.5</EnergyCoefficient><MeasurementTime>12.5</MeasurementTime><ValidPulseCount>10</ValidPulseCount><TotalPulseCount>10</TotalPulseCount><Spectrum><DataPoint>1</DataPoint><DataPoint>2</DataPoint><DataPoint>7</DataPoint></Spectrum></EnergySpectrum></ResultData>
<ResultData><EnergySpectrum><NumberOfChannels>2</NumberOfChannels><EnergyOffset>1</EnergyOffset><EnergyCoefficient>3</EnergyCoefficient><MeasurementTime>25</MeasurementTime><Spectrum><DataPoint>4</DataPoint><DataPoint>9</DataPoint></Spectrum></EnergySpectrum></ResultData>
</ResultDataList></ResultDataFile>");
            var current = DocumentManager.ReadResultDataFile(path);
            var dm = new DocumentManager();
            var method = typeof(DocumentManager).GetMethod("TryReadFormat097b", BindingFlags.Instance | BindingFlags.NonPublic);
            var converted = (ResultDataFile)method.Invoke(dm, new object[] { path, current });
            Check(converted != null && converted.ResultDataList.Count == 2, "legacy format not converted");
            var a = converted.ResultDataList[0].EnergySpectrum;
            var b = converted.ResultDataList[1].EnergySpectrum;
            Check(a.Spectrum.SequenceEqual(new[] {1, 2, 7}) && a.MeasurementTime == 12.5 &&
                a.EnergyCalibration.ChannelToEnergy(2) == 5.5, "legacy first");
            Check(b.Spectrum.SequenceEqual(new[] {4, 9}) && b.MeasurementTime == 25 &&
                b.EnergyCalibration.ChannelToEnergy(1) == 4, "legacy second");
            string copy = Path.Combine(dir, "converted.xml");
            Save(copy, converted);
            Check(DocumentManager.ReadResultDataFile(copy).ResultDataList[1].EnergySpectrum.Spectrum[1] == 9,
                "legacy re-save");
        }
        finally { RiskTests.DeleteTestDirectory(dir); }
    }

    static void MalformedXmlAndChannelLengths()
    {
        string dir = Dir(), path = Path.Combine(dir, "measurement.xml");
        try
        {
            Save(path, Document());
            string valid = File.ReadAllText(path);
            File.WriteAllText(path, valid.Substring(0, valid.Length / 2));
            bool refused = false;
            try { DocumentManager.ReadResultDataFile(path); }
            catch (InvalidOperationException) { refused = true; }
            Check(refused, "truncated XML accepted");
            Save(path, Document());
            var xml = new XmlDocument { XmlResolver = null };
            xml.Load(path);
            xml.SelectSingleNode("/ResultDataFile/ResultDataList/ResultData/EnergySpectrum/NumberOfChannels").InnerText = "100";
            xml.Save(path);
            byte[] malformed = File.ReadAllBytes(path);
            var data = DocumentManager.ReadResultDataFile(path);
            Check(data.ResultDataList[0].EnergySpectrum.NumberOfChannels == 100, "malformed fixture not read");
            var check = typeof(DocumentManager).GetMethod("CheckDocument", BindingFlags.Instance | BindingFlags.NonPublic);
            // The application normalizes declared channel count to the actual array length.
            check.Invoke(new DocumentManager(), new object[] { data, false });
            Check(data.ResultDataList[0].EnergySpectrum.NumberOfChannels == 3 &&
                data.ResultDataList[0].EnergySpectrum.Spectrum[1] == int.MaxValue, "length normalization lost counts");
            Check(malformed.SequenceEqual(File.ReadAllBytes(path)), "validation changed source XML");
        }
        finally { RiskTests.DeleteTestDirectory(dir); }
    }

    static void AutoSaveLockedPreservesPrevious()
    {
        string dir = Dir(), path = Path.Combine(dir, "measurement.xml");
        try
        {
            Save(path, Document());
            byte[] before = File.ReadAllBytes(path);
            var doc = (DocEnergySpectrum)FormatterServices.GetUninitializedObject(typeof(DocEnergySpectrum));
            typeof(DocEnergySpectrum).GetField("filename", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(doc, path);
            doc.ResultDataFile = Document();
            bool failed = false;
            using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                try { new DocumentManager().SaveAfterMeasurementStop(doc, true); }
                catch (InvalidOperationException) { failed = true; }
            }
            Check(failed && before.SequenceEqual(File.ReadAllBytes(path)), "autosave replaced locked XML");
            Verify(path);
        }
        finally { RiskTests.DeleteTestDirectory(dir); }
    }

    public static int Worker(string[] args)
    {
        Check(args.Length == 4 && args[1] == "atomic", "storage worker arguments");
        string path = Path.GetFullPath(args[2]), ready = Path.GetFullPath(args[3]);
        string dir = Path.GetDirectoryName(path), marker = Path.Combine(dir, ".storage-test");
        Check(Path.GetFileName(path) == "measurement.xml" && ready == Path.Combine(dir, "ready") &&
            File.Exists(marker) && File.ReadAllText(marker) == "BecqMoni synthetic storage v1" &&
            File.Exists(path) && !File.Exists(ready), "unowned storage destination");
        AtomicFileWriter.Write(path, stream => {
            byte[] partial = System.Text.Encoding.UTF8.GetBytes("<ResultDataFile><partial>");
            stream.Write(partial, 0, partial.Length);
            ((FileStream)stream).Flush(true);
            File.WriteAllText(ready, "ready");
            Thread.Sleep(Timeout.Infinite);
        });
        return 0;
    }
}
