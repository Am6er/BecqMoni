using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Serialization;
using System.Xml.Linq;
using System.Xml.Serialization;
using BecquerelMonitor;

static class ExportExposureRiskTests
{
    static void Check(bool ok, string why)
    {
        if (!ok) throw new InvalidDataException(why);
    }

    static EnergySpectrum Spectrum()
    {
        return new EnergySpectrum(1, 3) {
            Spectrum = new[] { 4, 12, 4 },
            EnergyCalibration = new PolynomialEnergyCalibration {
                PolynomialOrder = 1, Coefficients = new[] { 0.0, 1.0 }
            },
            MeasurementTime = 10, LiveTime = 0, TotalPulseCount = 20, ValidPulseCount = 20,
            Exposure = new LiveTimeRecord { Status = LiveTimeStatus.Saturated }
        };
    }

    static DocEnergySpectrum Document(EnergySpectrum spectrum)
    {
        var doc = (DocEnergySpectrum)FormatterServices.GetUninitializedObject(typeof(DocEnergySpectrum));
        doc.ResultDataFile = new ResultDataFile();
        doc.ResultDataFile.InitFormatVersion();
        doc.ResultDataFile.ResultDataList.Add(new ResultData { EnergySpectrum = spectrum });
        return doc;
    }

    static void Refuses(Action action, string why)
    {
        try { action(); }
        catch (InvalidOperationException) { return; }
        throw new InvalidDataException(why);
    }

    public static void TestExposureExportRoundTrip()
    {
        string dir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "exposure-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var singleton = typeof(GlobalConfigManager).GetField("instance", BindingFlags.Static | BindingFlags.NonPublic);
        object previous = singleton.GetValue(null);
        try
        {
            var config = new GlobalConfigManager { GlobalConfig = new GlobalConfigInfo() };
            typeof(GlobalConfigManager).GetField("isLoaded", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(config, true);
            singleton.SetValue(null, config);
            var source = Spectrum();
            Check(source.HasUnreliableLiveTime && source.EffectiveLiveTime == 0, "fixture did not refuse exposure");
            var doc = Document(source);
            var dm = new DocumentManager();

            // Native XML must retain both the raw counts and the explicit status.
            string xml = Path.Combine(dir, "measurement.xml");
            using (var stream = File.Create(xml))
                new XmlSerializer(typeof(ResultDataFile)).Serialize(stream, doc.ResultDataFile);
            var read = DocumentManager.ReadResultDataFile(xml).ResultDataList[0].EnergySpectrum;
            Check(read.HasUnreliableLiveTime && read.EffectiveLiveTime == 0
                && read.Spectrum.SequenceEqual(source.Spectrum) && read.MeasurementTime == 10, "XML lost exposure status or data");

            // Legacy files without Exposure and with zero live time keep the old fallback.
            var old = XDocument.Load(xml);
            old.Descendants("Exposure").Remove();
            old.Save(xml);
            read = DocumentManager.ReadResultDataFile(xml).ResultDataList[0].EnergySpectrum;
            Check(!read.HasUnreliableLiveTime && read.EffectiveLiveTime == 10, "legacy XML fallback changed");

            string csv = Path.Combine(dir, "measurement.csv");
            dm.WriteCsvFile(doc, csv);
            Check(File.ReadAllLines(csv)[0].Contains("[LiveTimeUnreliable]"), "CSV missing exposure warning");
            var target = Document(new EnergySpectrum(1, 3));
            dm.ImportCsvToDocument(target, 0, csv);
            read = target.ActiveResultData.EnergySpectrum;
            Check(read.HasUnreliableLiveTime && read.EffectiveLiveTime == 0
                && read.Spectrum.SequenceEqual(source.Spectrum) && read.MeasurementTime == 10, "CSV lost exposure status or data");

            dm.WriteEnergyCsvFile(doc, csv, BackgroundMode.Visible, SmoothingMethod.None);
            target = Document(new EnergySpectrum(1, 3));
            dm.ImportCsvEnergyToDocument(target, 0, csv);
            read = target.ActiveResultData.EnergySpectrum;
            Check(read.HasUnreliableLiveTime && read.Spectrum.SequenceEqual(source.Spectrum), "energy CSV lost exposure");
            Refuses(() => dm.WriteEnergyCsvFile(doc, csv, BackgroundMode.Visible, SmoothingMethod.SimpleMovingAverage),
                "smoothed invalid exposure exported");

            // Unsupported formats must refuse before replacing an existing file.
            File.WriteAllText(csv, "original");
            Refuses(() => dm.WriteN42File(doc, csv), "N42 accepted unreliable exposure");
            Refuses(() => dm.WriteLsrmSpeFile(doc, csv), "LSRM accepted unreliable exposure");
            Refuses(() => dm.WriteAtomSpectraFile(doc, csv), "Atom Spectra accepted unreliable exposure");
            Check(File.ReadAllText(csv) == "original", "refused export replaced existing file");

            // Report totals must explicitly mark live time unavailable.
            var sheet = new SpectrumReportSheet("test");
            typeof(SpectrumReportData).GetMethod("SpectrumTotals", BindingFlags.Static | BindingFlags.NonPublic)
                .Invoke(null, new object[] { sheet, source });
            Check(sheet.Rows.Any(row => row.Length > 1 && Equals(row[1], BecquerelMonitor.Properties.Resources.LiveTimeUnavailable)),
                "report omitted unavailable live time");
        }
        finally
        {
            singleton.SetValue(null, previous);
            RiskTests.DeleteTestDirectory(dir);
        }
    }
}
