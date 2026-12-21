// Compile with csc /r:BecquerelMonitor.exe beside a private Release build.
using System;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Xml.Serialization;
using BecquerelMonitor;

static class ConfidenceProbe
{
    const BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;
    static Type BM(string name) => typeof(SpectrogramSearchSettings).Assembly.GetType("BecquerelMonitor." + name, true);
    static object New(string name) => Activator.CreateInstance(BM("WaterfallSearch+" + name), true);
    static void Set(object o, string name, object value) => o.GetType().GetField(name, All).SetValue(o, value);
    static readonly Type Confidence = BM("WaterfallConfidence");
    static void Check(bool ok, string label) { if (!ok) throw new Exception(label); }
    static double[] Bounds(double x, double y, double t, double u, decimal level, bool valid = true)
    {
        object[] data = { x, y, t, u, level, 0d, 0d };
        Check((bool)Confidence.GetMethod("Interval", All).Invoke(null, data) == valid, "interval status");
        return new[] { (double)data[5], (double)data[6] };
    }
    static void Close(double actual, double expected, double tol = 1e-9) =>
        Check(Math.Abs(actual / expected - 1) < tol, "expected " + expected + ", got " + actual);

    static void Main()
    {
        CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("en-US");
        var serializer = new XmlSerializer(typeof(SpectrogramSearchSettings));
        var prefs = (SpectrogramSearchSettings)serializer.Deserialize(new StringReader("<SpectrogramSearchSettings/>"));
        Check(prefs.ConfidencePercent == 95m, "legacy default");
        prefs.ConfidencePercent = 99.5m;
        var xml = new StringWriter(CultureInfo.InvariantCulture);
        serializer.Serialize(xml, prefs);
        prefs = (SpectrogramSearchSettings)serializer.Deserialize(new StringReader(xml.ToString()));
        Check(prefs.ConfidencePercent == 99.5m, "XML round trip");
        prefs.ConfidencePercent = 100m;
        prefs.GetType().GetMethod("Normalize", All).Invoke(prefs, null);
        Check(prefs.ConfidencePercent == 95m, "invalid level");

        // Closed forms from P(X=0) and P(X=n), using equal tails of 0.025.
        var lo = Bounds(0, 4, 2, 6, 95m);
        Check(lo[0] == 0, "zero event");
        Close(lo[1], 3 * (Math.Pow(40, 0.25) - 1));
        var hi = Bounds(4, 0, 6, 2, 95m);
        Check(double.IsPositiveInfinity(hi[1]), "zero reference");
        Close(hi[0], 1 / lo[1]);
        var both = Bounds(1, 1, 1, 1, 95m);
        Close(both[0], 1 / Math.Sqrt(0.975) - 1);
        Close(both[1], 1 / both[0]);
        var narrow = Bounds(1, 1, 1, 1, 90m);
        Check(narrow[0] > both[0] && narrow[1] < both[1], "confidence width");
        var large = Bounds(50000000, 50000000, 1, 1, 95m);
        Check(large[0] < 1 && large[1] > 1 && large[1] < 1.001, "large equal counts");
        var rare = Bounds(0, 100000000, 1, 1, 99.9m);
        Close(rare[1], Math.Pow(2000, 1e-8) - 1, 1e-5);
        Bounds(0, 0, 1, 1, 95m, false);
        Bounds(1, 1, 1, 0, 95m, false);
        Bounds(1, 1, 1, 1, 100m, false);
        Bounds(1.5, 2, 1, 1, 95m, false);
        Bounds(1, 100000000, 1, 1, 95m, false);

        var r = New("Result");
        var h = New("Hit");
        var settings = New("Settings");
        Set(r, "Settings", settings);
        Set(r, "Tests", 5L);
        Set(h, "Observed", 8d);
        Set(h, "ReferenceCounts", 0d);
        Set(h, "Exposure", 1d);
        Set(h, "ReferenceSeconds", 1d);
        Set(h, "LocalP", 2d / 256);
        string Describe() => (string)Confidence.GetMethod("Describe", All).Invoke(null, new[] { r, h });
        Check(Describe().Contains("Significant after correction") && Describe().Contains("0.0390625"), "95% decision");
        Set(h, "Low", 3);
        Set(h, "High", 3);
        string measured = Describe();
        Set(settings, "Model", 4);
        Check(measured.Contains("0.0390625") && Describe() == measured, "standalone measured channel during forecast search");
        Set(h, "Model", 4);
        Check(Describe() == "", "forecast hit even with a populated LocalP");
        Set(h, "Model", 0);
        Set(settings, "Model", 0);
        Set(settings, "ConfidencePercent", 99m);
        Check(Describe().Contains("Not significant") && Describe().Contains("99%"), "99% decision");
        Set(r, "Tests", 1000L);
        Check(Describe().Contains("Bonferroni p = 1 "), "p capped");
        Set(h, "LocalP", double.NaN);
        Check(Describe().Contains("unavailable"), "p unavailable");
        Set(h, "Shape", true); Check(Describe() == "", "shape");
        Set(h, "Shape", false); Set(h, "StepHours", 1); Check(Describe() == "", "sustained");
        Set(h, "StepHours", 0); Set(h, "Model", 1); Check(Describe() == "", "forecast");
        Console.WriteLine("PASS conditional confidence intervals");
    }
}
