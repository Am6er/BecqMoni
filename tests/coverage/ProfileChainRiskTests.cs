using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Xml.Linq;
using System.Xml.Serialization;
using BecquerelMonitor;

static class ProfileChainRiskTests
{
    const BindingFlags Flags = BindingFlags.Instance | BindingFlags.NonPublic;
    static void Check(bool ok, string detail) { if (!ok) throw new InvalidDataException(detail); }

    static void Isolated(Action<string> action)
    {
        string dir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "profiles-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var culture = CultureInfo.CurrentCulture;
        var probe = AppUi.Probe;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("ru-RU");
            AppUi.Probe = (kind, message, caption) => false;
            action(dir);
        }
        finally
        {
            AppUi.Probe = probe;
            CultureInfo.CurrentCulture = culture;
            RiskTests.DeleteTestDirectory(dir);
        }
    }

    static XDocument Legacy(string id)
    {
        var old = new DeviceConfigInfo_097b { Guid = id, Name = "Legacy", NumberOfChannels = 128,
            ChannelPitch = 0.125, EnergyOffset = 1.25, EnergyCoefficient = 2.5,
            SamplesPerSecond = 48000, BitsPerSample = 24, Volume = 73, NegativePolarity = true };
        var xml = new XDocument();
        using (var writer = xml.CreateWriter()) new XmlSerializer(typeof(DeviceConfigInfo_097b)).Serialize(writer, old);
        return xml;
    }

    static DeviceConfigManager Load(string dir)
    {
        var manager = new DeviceConfigManager();
        typeof(DeviceConfigManager).GetField("userDirectoryConfigDevice", Flags).SetValue(manager, dir + Path.DirectorySeparatorChar);
        typeof(DeviceConfigManager).GetField("userDirectoryConfigDeviceDir", Flags).SetValue(manager, dir);
        manager.LoadAllConfigFiles();
        return manager;
    }

    static void VerifyLegacy(DeviceConfigInfo d)
    {
        var cal = d.EnergyCalibration as PolynomialEnergyCalibration;
        var audio = d.InputDeviceConfig as AudioInputDeviceConfig;
        Check(d.FormatVersion == "120920" && d.Guid == "legacy" && d.NumberOfChannels == 128 &&
            d.ChannelPitch == 0.125 && cal != null && cal.ChannelToEnergy(4) == 11.25,
            "legacy energy migration");
        Check(audio != null && audio.SamplesPerSecond == 48000 && audio.BitsPerSample == 24 &&
            audio.Volume == 73 && audio.NegativePolarity, "legacy audio migration");
    }

    public static void TestLegacyProfileInvariantCulture()
    {
        Isolated(dir => {
            var xml = Legacy("legacy");
            string path = Path.Combine(dir, "legacy.xml");
            xml.Save(path);
            byte[] before = File.ReadAllBytes(path);
            var manager = Load(dir);
            Check(manager.DeviceConfigMap.Count == 1, "legacy profile missing");
            var d = manager.DeviceConfigMap["legacy"];
            VerifyLegacy(d);
            Check(d.Filename == "legacy.xml" && before.SequenceEqual(File.ReadAllBytes(path)), "migration rewrote source");
            var current = new XDocument();
            using (var writer = current.CreateWriter()) new XmlSerializer(typeof(DeviceConfigInfo)).Serialize(writer, d);
            Check(current.Descendants("ChannelPitch").Single().Value == "0.125", "profile decimal culture");
            File.Delete(path);
            current.Save(path);
            VerifyLegacy(Load(dir).DeviceConfigMap["legacy"]);
        });
    }

    public static void TestMixedLegacyRejectedWithoutBlockingOthers()
    {
        Isolated(dir => {
            var mixed = Legacy("mixed");
            mixed.Root.Add(new XElement("UnrecognizedCalibration", "7.5"));
            string bad = Path.Combine(dir, "mixed.xml");
            mixed.Save(bad);
            Legacy("legacy").Save(Path.Combine(dir, "valid.xml"));
            byte[] before = File.ReadAllBytes(bad);
            var manager = Load(dir);
            Check(manager.DeviceConfigMap.Count == 1 && manager.DeviceConfigMap.ContainsKey("legacy") &&
                !manager.DeviceConfigMap.ContainsKey("mixed"), "mixed profile accepted");
            Check(before.SequenceEqual(File.ReadAllBytes(bad)), "mixed profile modified");
        });
    }

    public static void TestUnknownVersionAndMissingCalibration()
    {
        Isolated(dir => {
            var future = Legacy("future");
            future.Root.AddFirst(new XElement("FormatVersion", "999999"));
            future.Save(Path.Combine(dir, "future.xml"));
            var incomplete = Legacy("incomplete");
            incomplete.Root.Element("EnergyCoefficient").Remove();
            incomplete.Save(Path.Combine(dir, "incomplete.xml"));
            var manager = Load(dir);
            Check(manager.DeviceConfigMap.Count == 0, "invalid version or calibration accepted");
        });
    }

    public static void TestReferenceDoesNotSelectUnrelatedDevice()
    {
        var a = new DeviceConfigInfo { Guid = "a", Name = "same" };
        var b = new DeviceConfigInfo { Guid = "b", Name = "same" };
        var map = new Dictionary<string, DeviceConfigInfo> { { "a", a }, { "b", b } };
        Check(SelectDeviceDialog.PreselectGuid(a.CreateReference(), map) == "a" &&
            SelectDeviceDialog.PreselectGuid(b.CreateReference(), map) == "b", "profile reference identity");
        Check(SelectDeviceDialog.PreselectGuid(new DeviceConfigReference { Name = "same", Guid = "missing" }, map) == null &&
            SelectDeviceDialog.PreselectGuid(null, map) == null &&
            SelectDeviceDialog.PreselectGuid(new DeviceConfigReference { Name = "same" }, map) == null,
            "missing profile silently selected");
    }

    public static void TestNestedProfileSettingsToExposure()
    {
        Isolated(dir => {
            var d = new DeviceConfigInfo { FormatVersion = "120920", Guid = "atom", Name = "Atom",
                NumberOfChannels = 4, ChannelPitch = 0.125, LiveTimeWarningFraction = 0.25,
                InputDeviceConfig = new AtomSpectraDeviceConfig { DeadTimeValue = 0.125 },
                EnergyCalibration = new PolynomialEnergyCalibration { PolynomialOrder = 1, Coefficients = new[] { 1.5, 2.0 } } };
            string path = Path.Combine(dir, "atom.xml");
            using (var file = File.Create(path)) new XmlSerializer(typeof(DeviceConfigInfo)).Serialize(file, d);
            var loaded = Load(dir).DeviceConfigMap["atom"];
            var input = loaded.InputDeviceConfig as AtomSpectraDeviceConfig;
            Check(input != null && input.DeadTimeValue == 0.125 && loaded.LiveTimeWarningFraction == 0.25 &&
                loaded.EnergyCalibration.ChannelToEnergy(3) == 7.5, "nested profile settings lost");
            var spectrum = new EnergySpectrum(1, 4);
            for (int i = 0; i < 4; i++) { spectrum.TotalPulseCount++; spectrum.Increment(i); }
            MeasurementController.SetSpectrumTimes(spectrum, 2, loaded, false);
            Check(spectrum.EffectiveLiveTime == 1.5 && spectrum.Exposure.Status == LiveTimeStatus.HighDeadTime &&
                spectrum.ValidPulseCount == 4, "loaded profile exposure");
        });
    }
}
