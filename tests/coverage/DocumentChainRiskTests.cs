using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Serialization;
using System.Xml.Linq;
using System.Xml.Serialization;
using BecquerelMonitor;
using BecquerelMonitor.Utils;

static class DocumentChainRiskTests
{
    static void Check(bool ok, string detail)
    {
        if (!ok) throw new InvalidDataException(detail);
    }

    static void Isolated(Action<string> test)
    {
        string dir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "doc-chain-" + Guid.NewGuid().ToString("N"));
        var field = typeof(GlobalConfigManager).GetField("instance", BindingFlags.Static | BindingFlags.NonPublic);
        object previous = field.GetValue(null);
        Directory.CreateDirectory(dir);
        try
        {
            var config = new GlobalConfigManager { GlobalConfig = new GlobalConfigInfo() };
            typeof(GlobalConfigManager).GetField("isLoaded", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(config, true);
            field.SetValue(null, config);
            test(dir);
        }
        finally
        {
            field.SetValue(null, previous);
            RiskTests.DeleteTestDirectory(dir);
        }
    }

    static ResultDataFile Fixture()
    {
        var file = new ResultDataFile();
        file.InitFormatVersion();
        for (int i = 1; i <= 3; i++)
        {
            var date = new DateTime(2020, 3, i, 12, 0, 0, DateTimeKind.Utc);
            var fg = new EnergySpectrum(1, 4) {
                Spectrum = new[] { i, 2 * i, 3 * i, 4 * i },
                EnergyCalibration = new PolynomialEnergyCalibration {
                    PolynomialOrder = 1, Coefficients = new[] { (double)i, 2.0 * i } },
                MeasurementTime = 20 + i, LiveTime = 18 + i,
                ValidPulseCount = 10 * i, TotalPulseCount = 10 * i + 2
            };
            var bg = new EnergySpectrum(1, 4) {
                Spectrum = new[] { 4 * i, 3 * i, 2 * i, i },
                EnergyCalibration = new PolynomialEnergyCalibration {
                    PolynomialOrder = 1, Coefficients = new[] { 2.0 * i, 3.0 * i } },
                MeasurementTime = 40 + i, LiveTime = 36 + i,
                ValidPulseCount = 10 * i, TotalPulseCount = 10 * i + 1
            };
            file.ResultDataList.Add(new ResultData {
                StartTime = date, EndTime = date.AddSeconds(20 + i),
                EnergySpectrum = fg, BackgroundEnergySpectrum = bg,
                SampleInfo = new SampleInfoData {
                    Name = "sample-" + i, Location = "site-" + i, Note = "note-" + i, Time = date.AddDays(-1),
                    Weight = i * 0.125, Volume = i * 0.25, WeightEntered = true, VolumeEntered = i != 2
                },
                DeviceConfigReference = new DeviceConfigReference { Name = "device-" + i, Guid = "guid-" + i },
                Efficiency = new EfficiencyConfigData {
                    Name = "curve-" + i, Guid = "curve-id-" + i, ComputeStamp = "stamp-" + i,
                    Curve = new System.Collections.Generic.List<ROIEfficiencyData> {
                        new ROIEfficiencyData { Energy = 100 * i, Efficiency = 0.125 / i, ErrorPercent = 2 * i },
                        new ROIEfficiencyData { Energy = 200 * i, Efficiency = 0.0625 / i, ErrorPercent = 3 * i }
                    }
                }
            });
        }
        return file;
    }

    static void Save(string path, ResultDataFile file)
    {
        var serializer = new XmlSerializer(typeof(ResultDataFile));
        AtomicFileWriter.Write(path, stream => serializer.Serialize(stream, file));
    }

    public static void TestDocumentMetadataRoundTrip()
    {
        Isolated(dir => {
            string path = Path.Combine(dir, "samples.xml");
            Save(path, Fixture());
            var file = DocumentManager.ReadResultDataFile(path);
            Check(file.ResultDataList.Count == 3, "document record count");
            for (int n = 0; n < 3; n++)
            {
                int i = n + 1;
                var row = file.ResultDataList[n];
                var date = new DateTime(2020, 3, i, 12, 0, 0, DateTimeKind.Utc);
                Check(row.StartTime == date && row.EndTime == date.AddSeconds(20 + i) &&
                    row.SampleInfo.Time == date.AddDays(-1), "sample times " + i);
                Check((string)row.SampleInfo.Name == "sample-" + i && row.SampleInfo.Location == "site-" + i &&
                    (string)row.SampleInfo.Note == "note-" + i && row.SampleInfo.Weight == i * 0.125 &&
                    row.SampleInfo.Volume == i * 0.25 && row.SampleInfo.WeightEntered &&
                    row.SampleInfo.VolumeEntered == (i != 2), "sample metadata " + i);
                Check(row.DeviceConfigReference.Name == "device-" + i &&
                    row.DeviceConfigReference.Guid == "guid-" + i, "device binding " + i);
                var curve = row.Efficiency;
                Check(curve != null && curve.Name == "curve-" + i && curve.Guid == "curve-id-" + i &&
                    curve.ComputeStamp == "stamp-" + i && curve.Curve.Count == 2, "curve binding " + i);
                Check(curve.Curve[0].Energy == 100 * i && curve.Curve[0].Efficiency == 0.125 / i &&
                    curve.Curve[1].Energy == 200 * i && curve.Curve[1].ErrorPercent == 3 * i, "curve values " + i);
                Check(row.EnergySpectrum.Spectrum.SequenceEqual(new[] { i, 2*i, 3*i, 4*i }) &&
                    row.BackgroundEnergySpectrum.Spectrum.SequenceEqual(new[] { 4*i, 3*i, 2*i, i }) &&
                    row.EnergySpectrum.EnergyCalibration.ChannelToEnergy(2) == 5*i &&
                    row.BackgroundEnergySpectrum.EnergyCalibration.ChannelToEnergy(2) == 8*i &&
                    row.EnergySpectrum.LiveTime == 18+i && row.BackgroundEnergySpectrum.LiveTime == 36+i,
                    "foreground/background association " + i);
            }
        });
    }

    public static void TestDocumentCloneBeforeSourceChanges()
    {
        Isolated(dir => {
            var source = Fixture().ResultDataList[1];
            source.FileEfficiency = source.Efficiency;
            var snapshot = source.Clone();
            Check(ReferenceEquals(snapshot.FileEfficiency, snapshot.Efficiency) &&
                !ReferenceEquals(snapshot.Efficiency, source.Efficiency), "native curve identity");
            source.EnergySpectrum.Spectrum[0] = 900;
            source.BackgroundEnergySpectrum.Spectrum[0] = 901;
            source.SampleInfo.Weight = 999;
            source.Efficiency.Curve[0].Efficiency = 0.9;
            source.EnergySpectrum.EnergyCalibration = new PolynomialEnergyCalibration {
                PolynomialOrder = 1, Coefficients = new[] { 100.0, 100.0 } };
            var file = new ResultDataFile(); file.InitFormatVersion();
            file.ResultDataList.Add(snapshot);
            string path = Path.Combine(dir, "snapshot.xml");
            Save(path, file);
            var read = DocumentManager.ReadResultDataFile(path).ResultDataList.Single();
            Check(read.EnergySpectrum.Spectrum[0] == 2 && read.BackgroundEnergySpectrum.Spectrum[0] == 8 &&
                read.SampleInfo.Weight == 0.25 && read.Efficiency.Curve[0].Efficiency == 0.0625 &&
                read.EnergySpectrum.EnergyCalibration.ChannelToEnergy(2) == 10, "snapshot followed source mutation");
        });
    }

    public static void TestMissingTimesAcrossRecords()
    {
        Isolated(dir => {
            string path = Path.Combine(dir, "times.xml");
            Save(path, Fixture());
            var xml = XDocument.Load(path);
            var rows = xml.Descendants("ResultData").ToArray();
            Check(rows.Length == 3, "date fixture");
            rows[0].Element("StartTime").Remove(); rows[0].Element("EndTime").Remove();
            rows[1].Element("StartTime").Remove(); rows[1].Element("SampleInfo").Element("Time").Remove();
            rows[2].Element("StartTime").Remove(); rows[2].Element("EndTime").Remove();
            rows[2].Element("SampleInfo").Element("Time").Remove();
            xml.Save(path);
            var file = DocumentManager.ReadResultDataFile(path);
            Check(DocumentManager.FillAbsentTimes(file) == 1, "unknown date count");
            var first = file.ResultDataList[0];
            var second = file.ResultDataList[1];
            var third = file.ResultDataList[2];
            var sample = new DateTime(2020, 3, 1, 12, 0, 0, DateTimeKind.Utc).AddDays(-1);
            var end = new DateTime(2020, 3, 2, 12, 0, 0, DateTimeKind.Utc).AddSeconds(22);
            Check(first.StartTime == sample && first.EndTime == sample.AddSeconds(21), "sample time fallback");
            Check(second.StartTime == end.AddSeconds(-22) && second.SampleInfo.Time == end.AddSeconds(-22) &&
                second.EndTime == end, "end time fallback");
            Check(third.StartTime == ResultData.UnknownStartTime && third.SampleInfo.Time == ResultData.UnknownStartTime,
                "unknown time must remain unknown");
        });
    }

    public static void TestEmptyTimeAndMalformedDate()
    {
        Isolated(dir => {
            string path = Path.Combine(dir, "empty.xml");
            Save(path, Fixture());
            var xml = XDocument.Load(path);
            var row = xml.Descendants("ResultData").First();
            row.Element("StartTime").Value = " ";
            row.Element("EndTime").Value = "";
            xml.Save(path);
            var file = DocumentManager.ReadResultDataFile(path);
            Check(!file.ResultDataList[0].StartTimeInFile && !file.ResultDataList[0].EndTimeInFile &&
                file.ResultDataList[1].StartTimeInFile && file.ResultDataList[1].EndTimeInFile,
                "empty time must not erase valid neighbouring times");
            Check(DocumentManager.FillAbsentTimes(file) == 0 &&
                file.ResultDataList[0].StartTime == file.ResultDataList[0].SampleInfo.Time, "empty time fallback");
            row.Element("StartTime").Value = "not-a-date";
            xml.Save(path);
            byte[] original = File.ReadAllBytes(path);
            bool failed = false;
            try { DocumentManager.ReadResultDataFile(path); }
            catch (InvalidOperationException) { failed = true; }
            Check(failed && original.SequenceEqual(File.ReadAllBytes(path)), "invalid date silently accepted or file changed");
        });
    }

    public static void TestDeferredSaveWaitsForEveryRecord()
    {
        Isolated(dir => {
            string path = Path.Combine(dir, "deferred.xml");
            Save(path, Fixture());
            byte[] original = File.ReadAllBytes(path);
            var doc = (DocEnergySpectrum)FormatterServices.GetUninitializedObject(typeof(DocEnergySpectrum));
            doc.ResultDataFile = Fixture();
            typeof(DocEnergySpectrum).GetField("filename", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(doc, path);
            var rows = doc.ResultDataFile.ResultDataList;
            rows[1].ResultDataStatus.AudioStopRequestedAt = DateTime.UtcNow;
            rows[2].ResultDataStatus.AudioStopRequestedAt = DateTime.UtcNow;
            var manager = new DocumentManager();
            manager.SaveAfterMeasurementStop(doc, true);
            Check(doc.SaveAfterPendingMeasurements && original.SequenceEqual(File.ReadAllBytes(path)), "saved during two pending stops");
            rows[1].ResultDataStatus.AudioStopRequestedAt = null;
            manager.SaveAfterMeasurementStop(doc, false);
            Check(doc.SaveAfterPendingMeasurements && original.SequenceEqual(File.ReadAllBytes(path)), "saved before last stop");
            rows[2].ResultDataStatus.AudioStopRequestedAt = null;
            // A lock proves that the deferred request reached the writer only after both stops.
            bool attempted = false;
            using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                try { manager.SaveAfterMeasurementStop(doc, false); }
                catch (InvalidOperationException) { attempted = true; }
            }
            Check(attempted && !doc.SaveAfterPendingMeasurements && original.SequenceEqual(File.ReadAllBytes(path)),
                "last stop did not attempt an atomic save");
        });
    }
}
