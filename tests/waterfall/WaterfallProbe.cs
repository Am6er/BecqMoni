using System;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Windows.Forms;
using BecquerelMonitor;

// Compile beside an isolated Release build and pass the fixture directory as argv[0].
class WaterfallProbe
{
    static readonly Type Reader = typeof(MainForm).Assembly.GetType("BecquerelMonitor.AswfReader", true);
    static readonly Type Charts = typeof(MainForm).Assembly.GetType("BecquerelMonitor.WaterfallOverview", true);
    const BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;

    static T Field<T>(object instance, string name) => (T)instance.GetType().GetField(name, All).GetValue(instance);
    static IDisposable Open(string path) => (IDisposable)Activator.CreateInstance(Reader, path);
    static object Sum(object file, long first, long last) =>
        file.GetType().GetMethod("Sum", All).Invoke(file, new object[] { first, last, CancellationToken.None });

    static object View(object file, long rows, bool mean, bool quick, CancellationToken token) =>
        Charts.GetMethod("Build", All).Invoke(null, new object[] {
            file, 0L, rows - 1, 0, 8192, 1024, 420, 100, 101, mean, quick, token, false });

    static void Check(bool success, string label)
    {
        if (!success) throw new Exception(label);
    }

    static void Reject<T>(Action body) where T : Exception
    {
        try { body(); }
        catch (TargetInvocationException ex) when (ex.GetBaseException() is T) { return; }
        throw new Exception("Expected " + typeof(T).Name);
    }

    static void Measure(string path, long rows)
    {
        var process = Process.GetCurrentProcess();
        long baseline = process.PrivateMemorySize64, peak = baseline;
        using (var sampler = new System.Threading.Timer(_ => {
            process.Refresh();
            long current = process.PrivateMemorySize64;
            if (current > peak) peak = current;
        }, null, 0, 20))
        using (var file = Open(path))
        {
            var clock = Stopwatch.StartNew();
            var first = View(file, rows, false, true, CancellationToken.None);
            long quick = clock.ElapsedMilliseconds;
            clock.Restart();
            var full = View(file, rows, false, false, CancellationToken.None);
            long cold = clock.ElapsedMilliseconds;
            clock.Restart();
            var warm = View(file, rows, true, true, CancellationToken.None);
            long repeat = clock.ElapsedMilliseconds;
            Check(Field<float[]>(full, "Values").Max() == 97, "missing short peak");
            Check(Field<double[]>(full, "Temperature").All(v => v == 21), "NaN temperature");
            long[] bounds = Field<long[]>(full, "Bounds");
            var band = Field<double[]>(full, "Band");
            var rate = Field<double[]>(full, "Rate");
            for (int i = 0; i < band.Length; i++)
            {
                double extra = bounds[i] <= 17 && bounds[i + 1] > 17 ? 94 : 0;
                long length = bounds[i + 1] - bounds[i];
                Check(Math.Abs(band[i] - (3 + extra / length)) < 1e-8, "band");
                Check(Math.Abs(rate[i] - (5 + extra / length)) < 1e-8, "total");
            }
            if (rows >= 100000)
            {
                Check(Field<bool>(warm, "Cached"), "no cache hit");
                Check(Field<double[]>(warm, "Band").SequenceEqual(band), "warm totals changed");
                Check(Math.Abs(Field<float[]>(warm, "Values")[12] - band[0] / 8) < 1e-5, "weighted mean");
            }
            if (rows > 128)
            {
                var preview = Charts.GetMethod("Build", All).Invoke(null, new object[] {
                    file, 0L, rows - 1, 0, 8192, 1024, 420, 100, 101, false, true, CancellationToken.None, true });
                var span = Field<long[]>(preview, "Bounds");
                Check(Field<bool>(preview, "Sampled") && span.Length == 129 && span[0] == 0 &&
                    span.Last() == rows, "bounded navigation preview covers entire viewport");
            }
            Reject<OperationCanceledException>(() => View(file, rows, false, false, new CancellationToken(true)));
            Console.WriteLine("{0} first={1} ms sampled={2}, full={3} ms, repeat={4} ms, privateDelta={5} MiB",
                rows, quick, Field<bool>(first, "Sampled"), cold, repeat, (peak - baseline) / 1048576);
        }
    }

    static void CheckCompressedGrid()
    {
        var gridType = Reader.Assembly.GetType("BecquerelMonitor.WaterfallDisplayGrid", true);
        using (var file = Open("segment-good.aswf"))
        {
            float[] Project(int left, int right, int width, int limit, bool mean)
            {
                var grid = Activator.CreateInstance(gridType, All, null,
                    new object[] { 8192, 5120, limit, left, right, width }, null);
                var view = Charts.GetMethod("BuildDisplay", All).Invoke(null, new object[] {
                    file, 0L, 0L, left, right, width, 1, 100, 101, mean, false, CancellationToken.None, false, grid });
                Check(Field<double[]>(view, "Band")[0] == 3 && Field<double[]>(view, "Rate")[0] == 5,
                    "compression changed CPS");
                return Field<float[]>(view, "Values");
            }
            foreach (bool mean in new[] { false, true })
            {
                var values = Project(0, 8192, 5120, 8192, mean);
                Check(Math.Abs(values.Sum() - 5) < 1e-5 && Math.Abs(values[62] - 2.4) < 1e-5 &&
                    Math.Abs(values[63] - 0.6) < 1e-5 && values.Last() == 2, "fractional bin boundaries");
                var zoom = Project(100, 101, 100, 8192, mean);
                Check(zoom.Take(80).All(v => v == values[62]) && zoom.Skip(80).All(v => v == values[63]),
                    "zoom moved fractional boundaries");
                Check(Project(8190, 8191, 100, 8191, mean).All(v => v == 0), "hidden channel leaked into view");
            }
        }
        Console.WriteLine("PASS fractional channel compression, zoom and hidden last channel");
    }

    static void CheckLegacy()
    {
        Reject<InvalidDataException>(() => Open("wrong-stride.aswf"));
        using (var file = Open("v1.aswf"))
        {
            var s = Sum(file, 0, 1);
            Check(Field<double>(s, "Seconds") == 14 && Field<long>(s, "Total") == 10, "v1 interval");
        }
        using (var file = Open("v2.aswf"))
        {
            var s = Sum(file, 1, 1);
            var expected = DateTimeOffset.FromUnixTimeSeconds(1800000007).LocalDateTime;
            Check(Field<DateTime>(s, "Start") == expected && Field<double>(Sum(file, 0, 1), "Seconds") == 9, "v2 fallback");
        }
        using (var file = Open("v3early.aswf"))
        {
            var s = Sum(file, 257, 259);
            var expected = DateTimeOffset.FromUnixTimeSeconds(1800000513).LocalDateTime;
            Check(Field<DateTime>(s, "Start") == expected && Field<long>(s, "Total") == 15 &&
                Field<double>(s, "Seconds") == 6, "v3 time index");
            Check(Field<double>(Sum(file, 0, 0), "Seconds") == 1, "v3 seek back");
        }
        using (var file = Open("v3.aswf"))
        {
            var v = View(file, 2, false, false, CancellationToken.None);
            Check(Field<double[]>(v, "Dose").All(x => x == 0.125) &&
                Field<double[]>(v, "Temperature").All(double.IsNaN), "v3 sensors");
        }
        using (var file = Open("v5.aswf"))
        {
            var s = Sum(file, 0, 2);
            Check(Field<double>(s, "Seconds") == 8 && Field<long>(s, "Total") == 10 &&
                Field<DateTime>(s, "End") == DateTime.MinValue, "v5 CRC, fallback and clock reset");
            Reject<InvalidDataException>(() => Sum(file, 1, 1));
        }
        using (var file = Open("v5cache.aswf"))
            foreach (bool warm in new[] { false, true })
            {
                var view = Charts.GetMethod("Build", All).Invoke(null, new object[] {
                    file, 0L, 4096L, 0, 8192, 1024, 1, 100, 101, false, warm, CancellationToken.None, false });
                Check(Field<bool>(view, "Cached") && Field<double[]>(view, "Rate")[0] == 5 &&
                    Field<double[]>(view, "Band")[0] == 3, "v5 cache and uncached tail");
            }
        Console.WriteLine("PASS ASWF v1, v2, both v3 layouts, v5, CRC, nominal time, cache");
    }

    static readonly Type Store = Reader.Assembly.GetType("BecquerelMonitor.WaterfallImportStore", true);
    static IDisposable Import(string path, CancellationToken token) =>
        (IDisposable)Activator.CreateInstance(Store, All, null, new object[] { path, token }, null);

    static void CheckRcspgExport()
    {
        var type = Reader.Assembly.GetType("BecquerelMonitor.RcspgWriter", true);
        string dir = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        string path = Path.Combine(dir, "test.rcspg");
        void Export(object source, long n, bool android, CancellationToken token)
        {
            object exporter = Activator.CreateInstance(type, All, null, new object[] { source, android }, null);
            type.GetMethod("Save", All).Invoke(exporter, new object[] { source, n, path, token, null });
        }
        try
        {
            foreach (bool android in new[] { false, true })
            {
                using (var file = Open("v5cache.aswf"))
                    Export(file, 18, android, CancellationToken.None);
                using (var store = Import(path, CancellationToken.None))
                using (var reader = (IDisposable)Store.GetMethod("Open", All).Invoke(store, null))
                {
                    var r = reader.GetType();
                    Check((long)r.GetProperty("Count").GetValue(reader) == 18, "export stops at snapshot");
                    var scale = (double[])r.GetProperty("Calibration").GetValue(reader);
                    Check(scale[0] == 1.75 && scale[1] == 4, "channel centre calibration");
                    var s = Sum(reader, 0, 17);
                    var bins = Field<long[]>(s, "Counts");
                    Check(bins.Length == 1024 && bins[12] == 54 && bins[1023] == 36 &&
                        Field<long>(s, "Total") == 90, "8192 to 1024 preserves counts including last channel");
                }
                using (var store = Import("android.rcspg", CancellationToken.None))
                using (var file = (IDisposable)Store.GetMethod("Open", All).Invoke(store, null))
                    Export(file, 3, android, CancellationToken.None);
                using (var store = Import(path, CancellationToken.None))
                using (var file = (IDisposable)Store.GetMethod("Open", All).Invoke(store, null))
                {
                    var sum = Sum(file, 0, 2);
                    var bins = Field<long[]>(sum, "Counts");
                    Check(bins.Length == 1024 && bins[0] == 70003 && bins.Last() == 5 &&
                        Field<double>(sum, "Seconds") == 4 && Field<long>(sum, "Total") == 70008,
                        "1024 unchanged, no baseline, empty row and large counts");
                }
            }
            foreach (int channels in new[] { 512, 1536, 2048, 4096, 8192 })
            {
                string json = "{\"channelCount\":" + channels.ToString(CultureInfo.InvariantCulture) +
                    ",\"spectrums\":[{\"timestamp\":1800000000123,\"collectTime\":1,\"pulses\":[7,5,4,2]}]}";
                File.WriteAllText(path, json);
                using (var store = Import(path, CancellationToken.None))
                using (var file = (IDisposable)Store.GetMethod("Open", All).Invoke(store, null))
                    Export(file, 1, false, CancellationToken.None);
                Check(File.ReadAllText(path).Contains("1800000000123"), "preserve milliseconds");
                using (var store = Import(path, CancellationToken.None))
                using (var file = (IDisposable)Store.GetMethod("Open", All).Invoke(store, null))
                {
                    var bins = Field<long[]>(Sum(file, 0, 0), "Counts");
                    Check(bins.Length == Math.Min(channels, 1024) && bins.Sum() == 18, "channel count or integral");
                    if (channels == 512) Check(bins[0] == 7 && bins[1] == 5, "no upsampling");
                    if (channels == 2048) Check(bins[0] == 12 && bins[1] == 6, "channel pairs");
                }
            }
            // The tab still knows about one row when the writer flushes the second.
            string live = Path.Combine(dir, "live.aswf");
            try
            {
                File.Copy("live.aswf", live);
                var stampType = Reader.Assembly.GetType("BecquerelMonitor.DocWaterfall+SourceStamp", true);
                var stamp = stampType.GetMethod("Read", All).Invoke(null, new object[] { live });
                using (var file = Open(live))
                {
                    stampType.GetField("Rows", All).SetValue(stamp, 1L);
                    stampType.GetField("Header", All).SetValue(stamp, Reader.GetProperty("HdrCrc").GetValue(file));
                    stampType.GetField("Checkpoints", All).SetValue(stamp,
                        Reader.GetMethod("Checkpoints", All).Invoke(file, new object[] { 1L }));
                }
                IDisposable Snapshot() => (IDisposable)stampType.GetMethod("OpenForExport", All)
                    .Invoke(stamp, new object[] { CancellationToken.None });
                using (var output = File.Open(live, FileMode.Append))
                using (var append = File.OpenRead("append.aswf")) append.CopyTo(output);
                using (var file = Snapshot())
                {
                    long rows = (long)Reader.GetProperty("Count").GetValue(file);
                    Check(rows == 2, "export sees all rows flushed before the next poll");
                    Export(file, rows, false, CancellationToken.None);
                }
                using (var store = Import(path, CancellationToken.None))
                using (var file = (IDisposable)Store.GetMethod("Open", All).Invoke(store, null))
                    Check(Field<long>(Sum(file, 0, 1), "Total") == 10, "new row exported exactly once");
                using (var output = File.OpenWrite(live)) output.SetLength(4104);
                Reject<IOException>(() => Snapshot());
            }
            finally { File.Delete(live); }
            string txt = Path.Combine(dir, "constant.txt");
            try
            {
                File.WriteAllText(txt, "FORMAT: 3\nnote\n0\n0\n0\n0\nname\nid\n0\n2\n0\n0\n0\n0\n1800000000000\n0\n0\n2\n1\t2\n");
                using (var store = Import(txt, CancellationToken.None))
                using (var file = (IDisposable)Store.GetMethod("Open", All).Invoke(store, null))
                {
                    Reject<InvalidDataException>(() => Export(file, 1, true, CancellationToken.None));
                    Export(file, 1, false, CancellationToken.None);
                }
                using (var store = Import(path, CancellationToken.None))
                using (var file = (IDisposable)Store.GetMethod("Open", All).Invoke(store, null))
                    Check(Field<long>(Sum(file, 0, 0), "Total") == 3 &&
                        file.GetType().GetProperty("Calibration").GetValue(file) == null, "constant scale treated as uncalibrated");
            }
            finally { File.Delete(txt); }
            File.WriteAllText(path, "previous");
            using (var file = Open("issues.aswf"))
            {
                Reject<InvalidDataException>(() => Export(file, 4, false, CancellationToken.None));
                Reject<OperationCanceledException>(() => Export(file, 4, false, new CancellationToken(true)));
            }
            Check(File.ReadAllText(path) == "previous" && Directory.GetFiles(dir).Length == 1,
                "CRC and cancellation preserve existing destination and clean temp file");
        }
        finally { File.Delete(path); Directory.Delete(dir); }
        Console.WriteLine("PASS RCSPG export, both formats, channel compression, calibration, CRC and cancellation");
    }

    static void CheckAtomSpectra()
    {
        const string header = "FORMAT: 3\r\nnote\r\n1800000000000\r\n0\r\n0.0\r\n0.0\r\nname\r\nUSB: TEST\r\n" +
            "13.2\r\n4\r\n2\r\n-1.0\r\n0.5\r\n2e-6\r\n999\r\n0\r\n0\r\n0\r\n";
        const string first = "1800000014901\n0.0\n0.0\n14.900000\n70000\t0\t0\t149\t\n";
        const string second = "1800000020000\n0.0\n0.0\n0.250000\n0\t1\t0\t0";
        string path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".txt");
        try
        {
            File.WriteAllText(path, header + first + second, System.Text.Encoding.UTF8);
            Reject<OperationCanceledException>(() => Import(path, new CancellationToken(true)));
            using (var store = Import(path, CancellationToken.None))
            using (var reader = (IDisposable)Store.GetMethod("Open", All).Invoke(store, null))
            {
                var r = reader.GetType();
                Check((long)r.GetProperty("Count").GetValue(reader) == 2 &&
                    ((double[])r.GetProperty("Calibration").GetValue(reader)).SequenceEqual(new[] { -1, 0.5, 2e-6 }),
                    "AtomSpectra header and polynomial");
                var s = Sum(reader, 0, 1);
                Check(Field<long[]>(s, "Counts").SequenceEqual(new long[] { 70000, 1, 0, 149 }) &&
                    Field<double>(s, "Seconds") == 15.15 &&
                    Field<DateTime>(s, "Start") == DateTimeOffset.FromUnixTimeMilliseconds(1800000000001).LocalDateTime &&
                    Field<DateTime>(s, "End") == DateTimeOffset.FromUnixTimeMilliseconds(1800000020000).LocalDateTime,
                    "AtomSpectra excludes baseline, preserves timestamps and fractional live time");
                var single = Sum(reader, 1, 1);
                Check(Field<long>(single, "Total") == 1 && Field<double>(single, "Seconds") == 0.25 &&
                    Field<DateTime>(single, "Start") == DateTimeOffset.FromUnixTimeMilliseconds(1800000019750).LocalDateTime,
                    "AtomSpectra isolated slice after pause");
                var view = Charts.GetMethod("Build", All).Invoke(null, new object[] {
                    reader, 0L, 1L, 0, 4, 4, 2, 3, 4, false, false, CancellationToken.None, false });
                Check(Field<double[]>(view, "Band").SequenceEqual(new[] { 10.0, 0 }) &&
                    Field<double[]>(view, "Rate")[1] == 4 && Field<float[]>(view, "Values")[5] == 4,
                    "AtomSpectra fractional rate and band");
                var writer = Reader.Assembly.GetType("BecquerelMonitor.RcspgWriter", true);
                string target = path + ".rcspg";
                try
                {
                    File.WriteAllText(target, "previous");
                    foreach (bool android in new[] { false, true })
                    {
                        var exporter = Activator.CreateInstance(writer, All, null, new object[] { reader, android }, null);
                        Reject<InvalidDataException>(() => writer.GetMethod("Save", All).Invoke(exporter,
                            new object[] { reader, 2L, target, CancellationToken.None, null }));
                        Check(File.ReadAllText(target) == "previous", "no silent rounding on fractional RCSPG export");
                    }
                }
                finally { File.Delete(target); }
            }
            foreach (string invalid in new[] { header, header.Replace("FORMAT: 3", "FORMAT: 1") + first,
                header + first + second.Substring(0, second.Length - 2), header + first + second + "\t1",
                header + first.Replace("70000", "-1"), header + first.Replace("70000", "2147483648"),
                header + first.Replace("14.900000", "NaN"), header + first + "1800000000000\n0\n" })
            {
                File.WriteAllText(path, invalid);
                Reject<InvalidDataException>(() => Import(path, CancellationToken.None));
            }
        }
        finally { File.Delete(path); }
        Console.WriteLine("PASS AtomSpectra TXT deltas, subsecond time, calibration, rates, cancellation and invalid files");
    }

    static void CheckRadiaCode()
    {
        foreach (string path in new[] { "ios.rcpg", "android.rcspg" })
        {
            Reject<OperationCanceledException>(() => Import(path, new CancellationToken(true)));
            using (var store = Import(path, CancellationToken.None))
            using (var file = (IDisposable)Store.GetMethod("Open", All).Invoke(store, null))
            {
                var s = Sum(file, 0, 2);
                var bins = Field<long[]>(s, "Counts");
                Check(bins.Length == 1024 && bins[0] == 70003 && bins.Last() == 5 && bins.Sum() == 70008 &&
                    Field<double>(s, "Seconds") == 4 && Field<DateTime>(s, "Start") ==
                    DateTimeOffset.FromUnixTimeSeconds(1800000000).LocalDateTime, path + " sum");
                var view = Charts.GetMethod("Build", All).Invoke(null, new object[] {
                    file, 0L, 2L, 0, 1024, 1024, 3, 1023, 1024, false, false, CancellationToken.None, false });
                Check(Field<double[]>(view, "Band").SequenceEqual(new[] { 2.5, 0, 0 }) &&
                    Field<float[]>(view, "Values")[0] == 35000, path + " trimmed tail and 32-bit counts");
                Check(Field<long>(Sum(file, 1, 2), "Total") == 3, path + " second interval");
            }
        }
        foreach (string name in new[] { "negative", "wide", "missing" })
            Reject<InvalidDataException>(() => Import(name + ".rcspg", CancellationToken.None));
        Console.WriteLine("PASS RadiaCode TSV, JSON, 32-bit pulses, zero fill, baseline, cancellation and bad inputs");
    }

    static void CheckDisplayReset(Form doc)
    {
        var modes = new[] { "palette", "aggregate", "displayChannels" }.Select(k => Field<ComboBox>(doc, k)).ToArray();
        var values = new[] { "gain", "gamma", "clip" }
            .Select(k => Field<NumericUpDown>(doc, k)).ToArray();
        var flags = new[] { "relative", "hideLast" }.Select(k => Field<CheckBox>(doc, k)).ToArray();
        var defaults = values.Select(v => v.Value).ToArray();
        var range = new[] { "top", "bottom", "left", "right", "bandLow", "bandHigh" };
        var before = range.Select(k => Field<object>(doc, k)).ToArray();
        var gain = Field<TrackBar>(doc, "gainSlider");
        var gamma = Field<TrackBar>(doc, "gammaSlider");
        var smoothing = Field<TrackBar>(doc, "smoothing");
        var radius = Field<Label>(doc, "smoothingValue");
        Check(gain.Value == 100 && gamma.Value == 10 && smoothing.Value == 0 && radius.Text == "0",
            "slider defaults");
        foreach (int i in new[] { 0, 100, 200, 300 })
        {
            gain.Value = i;
            Check(values[0].Value == new[] { 0.1m, 1m, 10m, 100m }[i / 100], "logarithmic gain");
        }
        values[0].Value = 37.6m;
        Check(gain.Value == 258 && values[0].Value == 37.6m, "retain precise gain");
        for (int i = 1; i <= 50; i++)
        {
            gamma.Value = i;
            Check(values[1].Value == i / 10m, "linear gamma");
        }
        values[1].Value = 1.8m;
        Check(gamma.Value == 18, "typed gamma");
        for (int i = 0; i <= 5; i++)
        {
            smoothing.Value = i;
            Check(radius.Text == i.ToString(CultureInfo.InvariantCulture), "smoothing readout");
        }
        foreach (var mode in modes) mode.SelectedIndex = 1;
        foreach (var value in values) value.Value = value.Maximum;
        foreach (var flag in flags) flag.Checked = true;
        // PerformClick requires a visible parent. Raise Click on the unopened test form.
        typeof(Button).GetMethod("OnClick", All).Invoke(Field<Button>(doc, "resetDisplay"), new object[] { EventArgs.Empty });
        Check(modes.All(c => c.SelectedIndex == 0) && flags.All(c => !c.Checked) &&
            values.Select(v => v.Value).SequenceEqual(defaults), "display defaults");
        Check(before.SequenceEqual(range.Select(k => Field<object>(doc, k))), "display reset changed range");
        Check(gamma.Value == 10 && smoothing.Value == 0 && radius.Text == "0", "reset sliders");
        gain.Value = 101; // Rounds to 1.0, so resetting the field alone would not raise ValueChanged.
        typeof(Button).GetMethod("OnClick", All).Invoke(Field<Button>(doc, "resetDisplay"), new object[] { EventArgs.Empty });
        Check(gain.Value == 100 && values[0].Value == 1m, "canonical gain after repeated reset");
        Console.WriteLine("PASS display sliders and reset");
    }

    static Control ScrollFace(Form doc, ScrollBar bar) =>
        Field<Control>(doc, bar is VScrollBar ? "timeFace" : "channelFace");

    static void CheckScrollColors(Form doc, params ScrollBar[] bars)
    {
        var config = GlobalConfigManager.GetInstance().GlobalConfig;
        var saved = config.ColorConfig;
        void Apply() => doc.GetType().GetMethod("RefreshScrollColors", All).Invoke(doc, null);
        try
        {
            var colors = config.ColorConfig = new ColorConfig();
            colors.AxisBackgroundColor = Color.AliceBlue;
            colors.SelectionBorderColor = Color.MediumBlue;
            Apply();
            foreach (var bar in bars)
            {
                var palette = Field<object>(ScrollFace(doc, bar), "palette");
                Color Read(string name) => (Color)palette.GetType().GetProperty(name).GetValue(palette);
                Check(Read("Track").ToArgb() == Color.AliceBlue.ToArgb() &&
                    Read("Thumb").ToArgb() == Color.MediumBlue.ToArgb(), "user scroll palette");
            }
            colors.SelectionBorderColor = colors.AxisBackgroundColor = Color.Gray;
            Apply();
            foreach (var bar in bars)
            {
                var palette = Field<object>(ScrollFace(doc, bar), "palette");
                foreach (string key in new[] { "Thumb", "Hover", "Drag", "Arrow" })
                {
                    Color value = (Color)palette.GetType().GetProperty(key).GetValue(palette);
                    Check(value.ToArgb() != Color.Gray.ToArgb(), "scroll contrast " + key);
                }
            }
            Check(colors.SelectionBorderColor.Color.ToArgb() == Color.Gray.ToArgb(), "palette unchanged");
        }
        finally { config.ColorConfig = saved; Apply(); }
    }

    static void CheckScrolling(Form doc)
    {
        var type = doc.GetType();
        var time = Field<VScrollBar>(doc, "timeScroll");
        var x = Field<HScrollBar>(doc, "channelScroll");
        var hide = Field<CheckBox>(doc, "hideLast");
        bool prior = hide.Checked;
        hide.Checked = false; // Test the full 8192-channel scroll range first.
        void Set(string name, object value) => type.GetField(name, All).SetValue(doc, value);
        void Sync() => type.GetMethod("UpdateBarState", All).Invoke(doc, null);
        void Move(ScrollBar bar, ScrollEventType action, int pos)
        {
            var args = new ScrollEventArgs(action, bar.Value, pos);
            type.GetMethod("ScrollView", All).Invoke(doc, new object[] { bar, args });
            bar.Value = args.NewValue;
        }
        // An unopened form masks the Visible property on every child. Test the
        // actual plot panel on its own without showing a window or loading a file.
        var plot = x.Parent;
        var canvas = Field<Control>(doc, "canvas");
        doc.Controls.Remove(plot);
        try
        {
            plot.Size = new System.Drawing.Size(900, 600);
            void Layout(bool horizontal, bool vertical)
            {
                Sync();
                Check(x.Visible == horizontal && time.Visible == vertical, "independent auto-hide");
                foreach (var bar in new ScrollBar[] { x, time })
                {
                    var face = ScrollFace(doc, bar);
                    Check(face.Parent == plot && plot.Controls.GetChildIndex(face) < plot.Controls.GetChildIndex(bar),
                        "native tracking cannot paint over the scroll face");
                    Check(!face.Enabled && face.Visible == bar.Visible && face.Bounds == bar.Bounds,
                        "scroll face follows the bar and leaves native input enabled");
                }
                Check(canvas.Bounds == plot.ClientRectangle, "scroll bars leave canvas bounds unchanged");
                var map = (System.Drawing.Rectangle)type.GetMethod("MapBounds", All).Invoke(doc, null);
                int tracksLeft = (int)type.GetMethod("TracksLeft", All).Invoke(doc, new object[] { map });
                if (horizontal)
                {
                    var spectrum = (System.Drawing.Rectangle)type.GetMethod("SpectrumBounds", All).Invoke(doc, new object[] { map });
                    Check(x.Left == canvas.Left + map.Left && x.Width == map.Width, "channel bar matches map width");
                    Check(x.Top > canvas.Top + map.Bottom && x.Bottom + canvas.Font.Height + 4 <= canvas.Top + spectrum.Top,
                        "channel bar between map and spectrum title");
                    Check(plot.Controls.GetChildIndex(x) < plot.Controls.GetChildIndex(canvas), "channel bar above canvas");
                }
                if (vertical)
                {
                    Check(time.Top == canvas.Top + map.Top && time.Height == map.Height, "time bar matches map height");
                    Check(time.Left > canvas.Left + map.Right && time.Right == canvas.Left + tracksLeft &&
                        time.Right <= canvas.Right, "time bar between map and tracks");
                    Check(plot.Controls.GetChildIndex(time) < plot.Controls.GetChildIndex(canvas), "time bar above canvas");
                }
                else Check(tracksLeft == map.Right, "time bar leaves no gap when hidden");
            }
            Set("count", 82L);
            Set("bottom", 81L);
            Layout(false, false);
            Set("bottom", 35L);
            Layout(false, true);
            Set("left", 1408);
            Set("right", 1492);
            Layout(true, true);
            CheckScrollColors(doc, x, time);
            Set("bottom", 81L);
            Layout(true, false);
            Set("top", 24L);
            Set("bottom", 35L);
            Layout(true, true);
        }
        finally { doc.Controls.Add(plot); }
        Check(time.LargeChange == 12 && time.Value == 24 && x.LargeChange == 84 && x.Value == 1408, "visible ranges");
        Move(x, ScrollEventType.ThumbTrack, 2000);
        Check(Field<int>(doc, "left") == 2000 && Field<int>(doc, "right") == 2084, "live channel scroll");
        Move(x, ScrollEventType.ThumbPosition, 8108);
        Check(Field<int>(doc, "right") == 8192 && Field<long>(doc, "top") == 24, "last channel page");
        const long rows = 5000000001L;
        Set("count", rows);
        Sync();
        int last = time.Maximum - time.LargeChange + 1;
        Move(time, ScrollEventType.ThumbTrack, last);
        Check(Field<long>(doc, "top") == rows - 12, "scroll during thumb drag");
        Move(time, ScrollEventType.ThumbPosition, last);
        Check(Field<long>(doc, "bottom") == rows - 1 && Field<long>(doc, "top") == rows - 12, "last time page");
        Move(time, ScrollEventType.SmallDecrement, last - 1);
        Check(Field<long>(doc, "top") == rows - 13, "one row at 64-bit offset");
        Move(time, ScrollEventType.First, 0);
        Check(Field<long>(doc, "top") == 0 && Field<long>(doc, "bottom") == 11, "first time page");
        hide.Checked = true;
        Set("left", 0); Set("right", 8192);
        type.GetMethod("ZoomX", All).Invoke(doc, new object[] { 0.5, 1.0 });
        Check(Field<int>(doc, "right") == 8191 && Field<int>(doc, "left") == 4095, "right zoom excludes hidden bin");
        hide.Checked = prior;
        Console.WriteLine("PASS scrolling, including 64-bit row offsets and zoom with hidden last channel");
    }

    static void CheckGlobalPreferences()
    {
        var config = GlobalConfigManager.GetInstance().GlobalConfig;
        var previous = config.Spectrogram;
        var type = Reader.Assembly.GetType("BecquerelMonitor.DocWaterfall", true);
        Form NewDoc() => (Form)Activator.CreateInstance(type, All, null, new object[] { "probe.aswf" }, null);
        try
        {
            config.Spectrogram = new SpectrogramSettings { IntervalSeconds = 5, Temperature = false, DoseRate = true, HideLastChannel = false };
            using (var doc = NewDoc())
            {
                var prefs = config.Spectrogram;
                var follow = Field<ToolStripButton>(doc, "follow");
                var units = Field<ToolStripButton>(doc, "kev");
                var scale = Field<ToolStripDropDownButton>(doc, "scale");
                Check(prefs.ShowCountRate && prefs.UseEnergy && prefs.Follow && prefs.ShowSpectrum &&
                    prefs.ShowGraphs && scale.Text == "LOG", "legacy toolbar defaults");
                prefs.IntensityScale = "invalid";
                Check(prefs.IntensityScale == "LOG", "invalid scale fallback");
                follow.Checked = false;
                Check(prefs.Follow, "automatic pause must stay local");
                follow.Checked = true;
                units.Enabled = units.Checked = true;
                foreach (string key in new[] { "cps", "kev", "follow", "spectrum", "graphs" })
                    Field<ToolStripButton>(doc, key).PerformClick();
                scale.DropDownItems[2].PerformClick();
                Check(!prefs.ShowCountRate && !prefs.UseEnergy && !prefs.Follow && !prefs.ShowSpectrum &&
                    !prefs.ShowGraphs && prefs.IntensityScale == "POW", "explicit toolbar changes");
                var tracks = Field<System.Collections.Generic.List<string>>(doc, "selectedTracks");
                Check(tracks.SequenceEqual(new[] { "Band", "Total" }), "no sensor columns before load");
                foreach (string key in new[] { "Band", "Total" })
                    type.GetMethod("ToggleTrack", All).Invoke(doc, new object[] { key });
                Field<CheckBox>(doc, "common").Checked = true;
                var zero = Field<CheckBox>(doc, "graphsFromZero");
                Check(!zero.Checked, "default graph scales fit visible data");
                zero.Checked = true;
                Field<ComboBox>(doc, "palette").SelectedIndex = 2;
                Field<ComboBox>(doc, "aggregate").SelectedIndex = 1;
                var compression = Field<ComboBox>(doc, "displayChannels");
                Check(compression.Items.Cast<int>().SequenceEqual(Enumerable.Range(1, 8).Reverse().Select(i => i * 1024)) &&
                    (int)compression.SelectedItem == 8192, "native resolution and all steps");
                compression.SelectedItem = 3072;
                Field<NumericUpDown>(doc, "gain").Value = 37.6m;
                Field<NumericUpDown>(doc, "gamma").Value = 1.8m;
                Field<NumericUpDown>(doc, "clip").Value = 0.123m;
                Field<TrackBar>(doc, "smoothing").Value = 4;
                var hide = Field<CheckBox>(doc, "hideLast");
                Check(hide.Checked, "new tab must hide the last channel");
                hide.Checked = false;
                Field<CheckBox>(doc, "relative").Checked = true;
                var showTips = Field<CheckBox>(doc, "showCanvasTips");
                Check(showTips.Checked, "canvas tips enabled by default");
                Field<ToolTip>(doc, "canvasTips").Active = true;
                showTips.Checked = false;
                Check(!Field<ToolTip>(doc, "canvasTips").Active, "hide active canvas tip");
                Check(!hide.Checked && !prefs.HideLastChannel, "manual visibility before saving");
            }
            var serializer = new System.Xml.Serialization.XmlSerializer(typeof(GlobalConfigInfo));
            using (var buffer = new MemoryStream())
            {
                serializer.Serialize(buffer, config);
                buffer.Position = 0;
                var xml = new System.Xml.XmlDocument();
                xml.Load(buffer);
                Check(xml.SelectSingleNode("/GlobalConfigInfo/Spectrogram/HideLastChannel")?.InnerText == "false",
                    "missing or changed last-channel XML setting");
                buffer.Position = 0;
                config.Spectrogram = ((GlobalConfigInfo)serializer.Deserialize(buffer)).Spectrogram;
                Check(!config.Spectrogram.HideLastChannel, "last-channel XML round trip");
            }
            using (var doc = NewDoc())
            {
                Check(Field<CheckBox>(doc, "hideLast").Checked && !config.Spectrogram.HideLastChannel,
                    "new tab must hide the last channel without changing the saved false value");
                type.GetMethod("SetSensorAvailability", All).Invoke(doc, new object[] { true, true });
                Check(Field<System.Collections.Generic.List<string>>(doc, "selectedTracks").SequenceEqual(
                    new[] { "Dose" }) && Field<CheckBox>(doc, "common").Checked &&
                    Field<CheckBox>(doc, "graphsFromZero").Checked, "saved graph choices");
                Check((int)Field<ComboBox>(doc, "displayChannels").SelectedItem == 3072, "saved channel count");
                Check(Field<ComboBox>(doc, "palette").SelectedIndex == 2 && Field<ComboBox>(doc, "aggregate").SelectedIndex == 1 &&
                    Field<NumericUpDown>(doc, "gain").Value == 37.6m && Field<NumericUpDown>(doc, "gamma").Value == 1.8m &&
                    Field<NumericUpDown>(doc, "clip").Value == 0.123m && Field<TrackBar>(doc, "smoothing").Value == 4 &&
                    Field<CheckBox>(doc, "hideLast").Checked && Field<CheckBox>(doc, "relative").Checked, "saved display settings");
                var showTips = Field<CheckBox>(doc, "showCanvasTips");
                var canvasTips = Field<ToolTip>(doc, "canvasTips");
                Check(!showTips.Checked && !canvasTips.Active, "saved canvas tips disabled");
                var hover = type.GetMethod("UpdateCanvasTip", All);
                foreach (var point in new[] { new Point(50, 50), new Point(110, 50), new Point(50, 110) })
                {
                    hover.Invoke(doc, new object[] { point, new Rectangle(0, 0, 100, 100) });
                    Check(!canvasTips.Active, "hover must not reactivate disabled canvas tips");
                }
                typeof(Button).GetMethod("OnClick", All).Invoke(Field<Button>(doc, "resetDisplay"), new object[] { EventArgs.Empty });
                var saved = config.Spectrogram;
                Check(saved.DisplayChannels == 0 && (int)Field<ComboBox>(doc, "displayChannels").SelectedItem == 8192,
                    "reset to native resolution");
                Check(showTips.Checked && saved.ShowCanvasToolTips, "display reset enables canvas tips");
                Check(!Field<ToolStripButton>(doc, "cps").Checked && !Field<ToolStripButton>(doc, "follow").Checked &&
                    !Field<ToolStripButton>(doc, "spectrum").Checked && !Field<ToolStripButton>(doc, "graphs").Checked &&
                    !saved.UseEnergy && Field<ToolStripDropDownButton>(doc, "scale").Text == "POW",
                    "saved toolbar and isolated display reset");
                Check(saved.Gain == 1 && saved.Palette == 0 && !saved.Band && saved.SharedScale && saved.GraphsFromZero && saved.DoseRate &&
                    saved.IntervalSeconds == 5, "display reset isolation");
            }
        }
        finally { config.Spectrogram = previous; }
        Console.WriteLine("PASS global spectrogram preferences and XML round trip");
    }

    static void CheckSelectionSummary(Form doc)
    {
        using (var panel = new DCControlPanel(null))
        {
            var selection = doc.GetType().GetField("Selection", All);
            var sample = Activator.CreateInstance(selection.FieldType);
            void Set(string key, object value) => sample.GetType().GetField(key, All).SetValue(sample, value);
            string Value(string key) => Field<TextBox>(panel, "selection" + key).Text;
            void Update() => panel.GetType().GetMethod("ShowWaterfallSelection", All).Invoke(panel, new object[] { doc });
            Set("Counts", new long[1024]);
            Set("Start", new DateTime(2026, 12, 12, 17, 0, 0));
            Set("End", DateTime.MinValue);
            Set("Total", 9876543210L);
            Set("Seconds", 324.0);
            Set("Rows", 54L);
            selection.SetValue(doc, sample);
            Update();
            Check(Value("Start") == "2026-12-12 17:00:00" && Value("End") == "—" &&
                Value("Counts") == "9876543210" && Value("Live") == "324" &&
                Value("Rows") == "54" && Value("Channels") == "1024", "selected interval fields");
            selection.SetValue(doc, null);
            Update();
            var group = Field<GroupBox>(panel, "selectionGroup");
            var tips = Field<ToolTip>(panel, "toolTip1");
            var table = Field<TextBox>(panel, "selectionStart").Parent;
            Check(group.Contains(table), "selected interval table outside group");
            var cells = table.Controls.Cast<Control>().ToArray();
            Check(cells.Length == 12 && cells.All(c => !string.IsNullOrWhiteSpace(tips.GetToolTip(c)) &&
                !tips.GetToolTip(c).EndsWith("Tip", StringComparison.Ordinal)), "selected interval tooltips");
            Check(cells.OfType<TextBox>().All(c => c.ReadOnly && c.Text == "—"), "stale selection after clear");
        }
    }

    static void CheckHints(string language)
    {
        var previous = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(language);
            var type = Reader.Assembly.GetType("BecquerelMonitor.DocWaterfall", true);
            // No Show() and no file access. Inspect the same controls the document would display.
            using (var doc = (Form)Activator.CreateInstance(type, All, null, new object[] { "probe.aswf" }, null))
            {
                int count = 0;
                void Hint(string text, string name)
                {
                    Check(!string.IsNullOrWhiteSpace(text) && !text.EndsWith("Tip", StringComparison.Ordinal)
                        && !text.Contains("{0}"), language + " missing tooltip on " + name);
                    count++;
                }
                var tips = Field<ToolTip>(doc, "tips");
                var selectAll = Field<Button>(doc, "selectAllRows");
                bool ru = language == "ru-RU";
                Check(selectAll.Text == (ru ? "Выделить всё" : "Select all"), language + " select-all caption");
                string expectedTip = ru
                    ? "Выделить все строки документа, включая строки за пределами видимой области."
                    : "Select all rows in the document, including rows outside the current view.";
                Check(tips.GetToolTip(selectAll) == AppUi.WrapTip(expectedTip), language + " select-all tooltip");
                string hideLastTip = ru
                    ? "Скрыть последний канал на карте и нижнем графике. Импульсы этого канала учитываются в общей сумме и в создаваемом спектре."
                    : "Hide the last channel on the map and the spectrum plot below it. Its counts are included in the total and in the spectrum you create.";
                Check(tips.GetToolTip(Field<CheckBox>(doc, "hideLast")) == AppUi.WrapTip(hideLastTip),
                    language + " hide-last-channel tooltip");
                var tools = Field<TabControl>(doc, "Tools");
                Check(tools.ShowToolTips, "tab tips disabled");
                foreach (TabPage page in tools.TabPages)
                {
                    Hint(page.ToolTipText, page.Text);
                    foreach (Control control in page.Controls[0].Controls)
                    {
                        Hint(tips.GetToolTip(control), page.Text + " " + control);
                        if (control is NumericUpDown)
                            foreach (Control part in control.Controls) Hint(tips.GetToolTip(part), part.ToString());
                    }
                }
                var canvas = Field<Control>(doc, "canvas");
                Hint(Field<ToolTip>(doc, "canvasTips").GetToolTip(canvas), "map");
                Hint(tips.GetToolTip(Field<Label>(doc, "status")), "status");
                foreach (var scroll in canvas.Parent.Controls.OfType<ScrollBar>())
                    Hint(tips.GetToolTip(scroll), scroll.AccessibleName);
                void CheckStrip(ToolStrip strip)
                {
                    Check(strip.ShowItemToolTips, "menu tips disabled");
                    foreach (ToolStripItem item in strip.Items)
                    {
                        if (item is ToolStripSeparator) continue;
                        Hint(item.ToolTipText, item.Name);
                        if (item is ToolStripDropDownItem drop && drop.HasDropDownItems) CheckStrip(drop.DropDown);
                    }
                }
                CheckStrip(Field<ToolStrip>(doc, "bar"));
                CheckStrip(canvas.ContextMenuStrip);
                CheckSelectionSummary(doc);
                CheckScrolling(doc);
                CheckDisplayReset(doc);
                Console.WriteLine("PASS {0} waterfall hints on {1} UI elements", language, count);
            }
        }
        finally { CultureInfo.CurrentUICulture = previous; }
    }

    [STAThread]
    static void Main(string[] args)
    {
        CheckGlobalPreferences();
        var config = GlobalConfigManager.GetInstance().GlobalConfig;
        var previous = config.Spectrogram;
        try
        {
            config.Spectrogram = new SpectrogramSettings();
            CheckHints("en-US");
            CheckHints("ru-RU");
        }
        finally { config.Spectrogram = previous; }
        Directory.SetCurrentDirectory(args[0]);
        CheckCompressedGrid();
        CheckLegacy();
        CheckRadiaCode();
        CheckAtomSpectra();
        CheckRcspgExport();
        // Compare equal counts with and without a newly reported loss in a v6 row.
        using (var original = Open("live.aswf"))
        using (var flagged = Open("changed-flags.aswf"))
        {
            var sample = Sum(original, 0, 0);
            Check(Field<long[]>(sample, "Counts").SequenceEqual(Field<long[]>(Sum(flagged, 0, 0), "Counts")),
                "flag fixture changed counts");
            var verify = Reader.Assembly.GetType("BecquerelMonitor.DocWaterfall", true).GetMethod("VerifySlice", All);
            void Verify(object file) => verify.Invoke(null, new object[] { file, 1L, sample, 0L, 0L, CancellationToken.None });
            Verify(original);
            Reject<IOException>(() => Verify(flagged));
        }
        // The inverse mix of 1 and zero hash to the same bucket. Exercise both
        // ends of the disk-backed chain, including update of the older value.
        var index = Reader.Assembly.GetType("BecquerelMonitor.AswfIndex", true);
        using (var table = (IDisposable)Activator.CreateInstance(index, All, null, new object[] { CancellationToken.None }, null))
        {
            var put = index.GetMethod("Put", All);
            var find = index.GetMethod("TryGetValue", All);
            for (ulong i = 0; i <= 32768; i++) put.Invoke(table, new object[] { i, (long)i + 1000000000 });
            ulong collision = 17428512612121440476UL;
            put.Invoke(table, new object[] { collision, 456L });
            put.Invoke(table, new object[] { 0UL, 123L });
            object[] a = { 0UL, 0L }, b = { collision, 0L };
            Check((bool)find.Invoke(table, a) && (long)a[1] == 123L &&
                (bool)find.Invoke(table, b) && (long)b[1] == 456L, "disk index collision");
            Console.WriteLine("PASS disk index spill, collision and update");
        }
        Reject<InvalidDataException>(() => Open("badheader.aswf"));
        using (var file = Open("conflict.aswf"))
            Reject<InvalidDataException>(() => Sum(file, 0, 1));
        using (var file = Open("zero-conflict.aswf"))
            Reject<InvalidDataException>(() => Sum(file, 0, 1));
        using (var file = Open("issues.aswf"))
        {
            var s = Sum(file, 0, 4);
            Check(Field<double>(s, "Seconds") == 2 && Field<long>(s, "Total") == 10, "duplicate, CRC or duration");
            Reject<InvalidDataException>(() => Sum(file, 1, 2));
            Check((long)Reader.GetProperty("Count").GetValue(file) == 5, "truncated tail");
        }
        Console.WriteLine("PASS header CRC, duplicate, conflict, damaged row, zero duration, truncated tail");
        foreach (var size in args.Skip(1))
            Measure(size + ".aswf", long.Parse(size, CultureInfo.InvariantCulture));
        Console.WriteLine("PASS");
    }
}
