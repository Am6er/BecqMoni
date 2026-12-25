using System;
using System.IO;
using System.Drawing;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Windows.Forms;
using System.Diagnostics;
using BecquerelMonitor;
using WeifenLuo.WinFormsUI.Docking;

// Run beside an isolated Release build, with a private copy of config.
// Arguments: complete v6 fixture and a fresh output directory.
static class V7WindowProbe
{
    const BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;
    static readonly Type Doc = typeof(MainForm).Assembly.GetType("BecquerelMonitor.DocWaterfall", true);
    static T Field<T>(object instance, string name) =>
        (T)instance.GetType().GetField(name, All).GetValue(instance);
    static void Check(bool ok, string detail)
    {
        if (!ok) throw new Exception(detail);
    }

    static void Pump(Func<bool> ready)
    {
        var clock = Stopwatch.StartNew();
        do
        {
            Application.DoEvents();
            Thread.Sleep(10);
            if (clock.ElapsedMilliseconds > 30000) throw new TimeoutException("waterfall");
        } while (!ready());
    }

    static void Open(string source, string destination, bool accept, bool legacy, string screen, bool fail = false)
    {
        int questions = 0, selections = 0, reports = 0, resume = 0;
        uint header = 0;
        AppUi.Probe = (kind, message, title) =>
        {
            Console.WriteLine("{0}: {1}", kind, message);
            if (kind == "ask") questions++; else reports++;
            return accept;
        };
        using (var doc = (Form)Activator.CreateInstance(Doc, All, null, new object[] { source }, null))
        {
            Doc.GetField("RecordingOpened", All).SetValue(doc,
                new Action<long, uint, int>((n, crc, interval) => { resume = interval; header = crc; }));
            Doc.GetField("ChooseConversionFile", All).SetValue(doc,
                new Func<string, string>(input => { selections++; return destination; }));
            doc.ShowInTaskbar = false;
            doc.StartPosition = FormStartPosition.Manual;
            doc.Location = new Point(-16000, -16000);
            doc.ClientSize = new Size(1200, 780);
            doc.Show();
            Pump(() => Field<string>(doc, "error") != null ||
                (Field<object>(doc, "Selection") != null && Field<object>(doc, "frame") != null &&
                 Field<object>(doc, "render") == null && !Field<bool>(doc, "reading")));
            Check(Field<string>(doc, "error") == null, Field<string>(doc, "error"));
            var expected = accept && destination != null && !fail ? destination : source;
            Check((string)Doc.GetProperty("SourcePath", All).GetValue(doc) == expected, "opened wrong file");
            Check(questions == (legacy ? 1 : 0) && selections == (legacy && accept ? 1 : 0) &&
                reports == (fail ? 1 : 0), "unexpected prompt");
            if (screen != null && Path.GetFileName(screen) == "converted.png")
            {
                using (var file = Aswf.AswfReader.Open(expected))
                    if (file.Metadata.ContainsKey("org.becqmoni.history") || file.Metadata.ContainsKey("org.becqmoni.v6_rows"))
                        Check(resume > 0 && file.Mask == 15 && (string)file.Metadata["source"] == "native" &&
                            !Field<bool>(doc, "requiresNativeHistory"), "converted copy not ready for direct resume");
            }
            if (screen != null && Path.GetFileName(screen) == "device31.png")
                Check(resume > 0 && !Field<bool>(doc, "requiresNativeHistory"), "device resume unavailable");
            var data = Field<object>(doc, "Selection");
            if (doc.Text == "duplicates-v7.aswf")
                Check(Field<long>(data, "Total") == 5 && Field<double>(data, "Seconds") == 1, "duplicate counted twice");
            Console.WriteLine("PASS {0} rows={1} pulses={2} seconds={3}", doc.Text,
                Field<long>(doc, "count"), Field<long>(data, "Total"), Field<double>(data, "Seconds"));
            if (screen != null)
            {
                using (var bitmap = new Bitmap(doc.Width, doc.Height))
                {
                    doc.DrawToBitmap(bitmap, doc.ClientRectangle);
                    bitmap.Save(screen, System.Drawing.Imaging.ImageFormat.Png);
                }
            }
            if (screen != null && Path.GetFileName(screen) == "converted.png" &&
                resume > 0)
            {
                var recType = Doc.Assembly.GetType("BecquerelMonitor.WaterfallRecording", true);
                var recording = Activator.CreateInstance(recType, true);
                recType.GetMethod("BindCompleted", All).Invoke(recording, new object[] {
                    expected, Field<long>(doc, "count"), header, resume });
                var bytes = File.ReadAllBytes(expected);
                int choices = 0;
                Doc.GetField("ChooseHistoryFile", All).SetValue(doc,
                    new Func<string, string>(input => { choices++; return null; }));
                for (int attempt = 0; attempt < 2; attempt++)
                {
                    var job = (System.Threading.Tasks.Task<FileStream>)Doc.GetMethod("CheckBeforeResumeAsync", All)
                        .Invoke(doc, new object[] { recording });
                    Pump(() => job.IsCompleted);
                    using (var stream = job.GetAwaiter().GetResult())
                        Check(stream != null && stream.Name == expected, "native resume stream");
                    Check((string)Doc.GetProperty("SourcePath", All).GetValue(doc) == expected, "wrong document on resume");
                }
                Check(choices == 0 && bytes.SequenceEqual(File.ReadAllBytes(expected)), "extra dialog or changed bytes");
                Check(reports == 0, "native history error");
                Console.WriteLine("PASS same-file resume twice without a second file dialog");
            }
            if (Path.GetFileName(source) == "sdk.aswf")
            {
                object stamp = Field<object>(doc, "stamp");
                using (var file = (IDisposable)stamp.GetType().GetMethod("Open", All)
                    .Invoke(stamp, new object[] { CancellationToken.None }))
                {
                    var grids = (System.Collections.IList)file.GetType().GetMethod("Grids", All)
                        .Invoke(file, new object[] { CancellationToken.None });
                    Check(grids.Count == 3, "registered and inline grids");
                    foreach (int i in new[] { 1, 2, 0 })
                    {
                        Doc.GetMethod("SelectGrid", All).Invoke(doc, new[] { Field<object>(doc, "stamp"), grids[i] });
                        Pump(() => !Field<bool>(doc, "reading") && Field<object>(doc, "Selection") != null &&
                            Field<object>(doc, "render") == null);
                        var sum = Field<object>(doc, "Selection");
                        Check(Field<long>(sum, "Total") == new long[] { 8, 4294967297L, 42 }[i] &&
                            Field<double>(sum, "Seconds") == 1, "grid sum " + i);
                        var overview = Field<object>(Field<object>(doc, "frame"), "Data");
                        var rates = Field<double[]>(overview, "Rate");
                        Check(rates[i] == Field<long>(sum, "Total") && double.IsNaN(rates[(i + 1) % 3]), "grid CPS");
                    }
                    Console.WriteLine("PASS switching grids without mixing counts or exposure");
                }
            }
            doc.Close();
        }
    }

    static void CheckEventRuns(Form doc, object data, long[] bounds)
    {
        var list = Field<ListBox>(doc, "events");
        var codes = Field<string[]>(data, "Events");
        Check(codes.All(code => code == "WaterfallEventClock"), "fixture needs undated rows");
        Check(list.Items.Count == 1 && list.Items[0].ToString().Contains("1–1001"),
            "repeated clock warnings should form one range");
        list.SelectedIndex = 0;
        Check(Field<long>(doc, "First") == 0 && Field<long>(doc, "Last") == 1000, "incomplete event selection");
        Pump(() => Field<object>(doc, "sum") == null);
        Check(Field<string>(doc, "error") == null, "event selection failed");

        // Changing only the marker colour must leave the entire map and both CPS tracks intact.
        var canvas = Field<Control>(doc, "canvas");
        var map = (Rectangle)Doc.GetMethod("MapBounds", All).Invoke(doc, null);
        int[] ScanLine(string code)
        {
            for (int i = 0; i < codes.Length; i++) codes[i] = code;
            Doc.GetMethod("UpdateEvents", All).Invoke(doc, null);
            using (var image = new Bitmap(canvas.Width, canvas.Height))
            {
                canvas.DrawToBitmap(image, canvas.ClientRectangle);
                return Enumerable.Range(0, canvas.Width)
                    .Select(x => image.GetPixel(x, map.Top + map.Height / 2).ToArgb()).ToArray();
            }
        }
        var crc = ScanLine("WaterfallEventCrcError");
        var clock = ScanLine("WaterfallEventClock");
        Check(!clock.Take(map.Left).SequenceEqual(crc.Take(map.Left)), "missing warning colour");
        Check(clock.Skip(map.Left).SequenceEqual(crc.Skip(map.Left)), "marker overlaps the chart");

        // Distinct codes and clean rows must both split adjacent runs.
        codes[0] = null;
        codes[3] = codes[4] = "WaterfallEventCrcError";
        codes[6] = null;
        codes[7] = "WaterfallEventGap";
        Doc.GetMethod("UpdateEvents", All).Invoke(doc, null);
        void Range(int index, int first, int end)
        {
            object item = list.Items[index];
            Check(Field<long>(item, "Start") == bounds[first] && Field<long>(item, "End") == bounds[end] - 1,
                "wrong event range " + index);
        }
        Check(list.Items.Count == 6, "merged different warnings or skipped a clean row");
        Range(0, 0, 1); // start of view
        Range(1, 1, 3);
        Range(2, 3, 5);
        Range(3, 5, 6);
        Range(4, 6, 8); // gap includes the preceding bin
        Range(5, 8, codes.Length);
        Console.WriteLine("PASS event grouping, selection and gap context");
    }

    // The asynchronous document handlers must finish on the WinForms thread.
    static void RunWindowCheck(Action check)
    {
        Exception failure = null;
        using (var dispatcher = new Control())
        {
            dispatcher.CreateControl();
            dispatcher.BeginInvoke((Action)(() =>
            {
                try { check(); }
                catch (Exception ex) { failure = ex; }
                finally { Application.ExitThread(); }
            }));
            Application.Run();
        }
        if (failure != null) throw new Exception("window check failed", failure);
    }

    static void ReadyDocument(Form doc)
    {
        Pump(() => Field<string>(doc, "error") != null || (!Field<bool>(doc, "reading") &&
            Field<object>(doc, "render") == null && Field<object>(doc, "frame") != null &&
            Field<object>(doc, "Selection") != null));
        Check(Field<string>(doc, "error") == null, Field<string>(doc, "error"));
    }

    static TabPage ToolPage(Control control)
    {
        for (Control node = control.Parent; node != null; node = node.Parent)
            if (node is TabPage page) return page;
        throw new Exception("No tab page for " + control);
    }

    static void ShowTools(Form panel, Form doc, Button button)
    {
        var tools = Field<TabControl>(doc, "Tools");
        panel.Controls.Add(tools);
        tools.SelectedTab = ToolPage(button);
        Check(button.CanSelect && button.Enabled, "unavailable button " + button.Text);
    }

    const string SelectionMetadata = "{\"kind\":\"export\",\"source\":\"native\",\"calibration\":[0,3]}";

    static void CheckSelectionDefaults(string path)
    {
        RunWindowCheck(() =>
        {
            foreach (int channels in new[] { 128, 1 })
            {
                int rows = channels > 1 ? 257 : 1;
                string file = channels > 1 ? path : path + ".single.aswf";
                using (var writer = Aswf.AswfWriter.CreateLive(file, channels, SelectionMetadata))
                using (var doc = (Form)Activator.CreateInstance(Doc, All, null, new object[] { file }, null))
                using (var panel = new Form())
                {
                    void Add(int row)
                    {
                        var bins = new uint[channels];
                        bins[0] = 3;
                        bins[channels - 1] += (uint)row;
                        writer.Write(bins, 1000000);
                    }
                    for (int row = 1; row <= rows; row++) Add(row);
                    doc.ClientSize = new Size(1200, 780);
                    panel.ClientSize = new Size(320, 720);
                    foreach (var form in new[] { doc, panel })
                    {
                        form.ShowInTaskbar = false;
                        form.StartPosition = FormStartPosition.Manual;
                        form.Location = new Point(-16000, -16000);
                        form.Show();
                    }
                    Field<System.Windows.Forms.Timer>(doc, "poll").Stop();
                    ReadyDocument(doc);
                    var from = Field<NumericUpDown>(doc, "from");
                    var to = Field<NumericUpDown>(doc, "to");
                    var hide = Field<CheckBox>(doc, "hideLast");
                    var all = Field<Button>(doc, "selectAllRows");
                    ShowTools(panel, doc, all);
                    void Verify(int first, int last)
                    {
                        ReadyDocument(doc);
                        var selection = Field<object>(doc, "Selection");
                        var expected = new long[channels];
                        for (int row = first; row <= last; row++)
                        {
                            expected[0] += 3;
                            expected[channels - 1] += row;
                        }
                        Check(Field<long>(doc, "First") == first - 1 && Field<long>(doc, "Last") == last - 1 &&
                            from.Value == first && to.Value == last, "row boundaries");
                        var spectrum = (EnergySpectrum)Doc.GetMethod("ToSpectrum", All).Invoke(doc, new[] { selection });
                        var calibration = spectrum.EnergyCalibration as PolynomialEnergyCalibration;
                        Check(calibration != null && calibration.PolynomialOrder == 1 &&
                            calibration.Coefficients.SequenceEqual(new[] { 0d, 3d }), "exported energy calibration");
                        Check(Field<long[]>(selection, "Counts").SequenceEqual(expected) &&
                            Field<long>(selection, "Total") == expected.Sum() &&
                            spectrum.Spectrum.Select(n => (long)n).SequenceEqual(expected), "selection and exported counts");
                    }
                    Verify(1, rows);
                    Check(hide.Checked == (channels > 1) && hide.Enabled == (channels > 1), "initial last channel");
                    if (rows > 1)
                    {
                        from.Value = 2;
                        to.Value = 3;
                        Verify(2, 3);
                        Doc.GetMethod("FitRows", All).Invoke(doc, null);
                        ReadyDocument(doc);
                        Check(Field<long>(doc, "top") == 1 && Field<long>(doc, "bottom") == 2, "zoom to manual rows");
                        all.PerformClick();
                        Verify(1, rows);
                        Check(hide.Checked && Field<long>(doc, "top") == 1 && Field<long>(doc, "bottom") == 2,
                            "select all changed viewport or last channel");
                        hide.Checked = false;
                        // CheckSource defers appends while the new map is rendering.
                        ReadyDocument(doc);
                    }
                    Add(rows + 1);
                    var poll = Field<System.Windows.Forms.Timer>(doc, "poll");
                    poll.Start();
                    Doc.GetMethod("CheckSource", All).Invoke(doc, null);
                    Pump(() => Field<string>(doc, "error") != null || Field<long>(doc, "count") == rows + 1);
                    poll.Stop();
                    Verify(1, rows);
                    Check(Field<long>(doc, "count") == rows + 1, "append not indexed");
                    all.PerformClick();
                    Verify(1, rows + 1);
                    Check(!hide.Checked && hide.Enabled == (channels > 1), "selection changed last channel");
                    writer.Complete();
                }
            }
        });
        Console.WriteLine("PASS initial and manual rows, select all outside zoom, append, one channel and export");
    }

    static void CheckDisplayTabs(string path)
    {
        RunWindowCheck(() =>
        {
            using (var host = new Form { ShowInTaskbar = false, StartPosition = FormStartPosition.Manual,
                Location = new Point(-16000, -16000), ClientSize = new Size(1400, 800) })
            using (var tools = new Form { ShowInTaskbar = false, StartPosition = FormStartPosition.Manual,
                Location = new Point(-16000, -16000), ClientSize = new Size(320, 720) })
            {
                var dock = new DockPanel { Dock = DockStyle.Fill, DocumentStyle = DocumentStyle.DockingWindow,
                    Theme = new VS2015LightTheme() };
                host.Controls.Add(dock);
                host.Show();
                tools.Show();
                DockContent OpenTab(string file, int channels)
                {
                    using (var writer = Aswf.AswfWriter.CreateLive(file, channels, SelectionMetadata))
                    {
                        var bins = new uint[channels];
                        bins[channels - 1] = 9;
                        for (int i = 0; i < 3; i++) writer.Write(bins, 1000000);
                        writer.Complete();
                    }
                    var doc = (DockContent)Activator.CreateInstance(Doc, All, null, new object[] { file }, null);
                    doc.Show(dock, DockState.Document);
                    ReadyDocument(doc);
                    return doc;
                }
                var a = OpenTab(path, 128);
                var first = Field<CheckBox>(a, "hideLast");
                Check(first.Checked, "first tab startup");
                first.Checked = false;
                Field<NumericUpDown>(a, "from").Value = 2;
                ReadyDocument(a);
                var b = OpenTab(path + ".b.aswf", 128);
                var second = Field<CheckBox>(b, "hideLast");
                Check(!first.Checked && second.Checked, "opening another tab changed last channel");
                Field<ComboBox>(b, "palette").SelectedIndex = 1;
                Check(Field<ComboBox>(a, "palette").SelectedIndex == 1 && !first.Checked && second.Checked,
                    "palette shared last-channel state");
                Field<NumericUpDown>(a, "gain").Value = 2;
                Check(Field<NumericUpDown>(b, "gain").Value == 2 && !first.Checked && second.Checked,
                    "gain shared last-channel state");
                first.Checked = true;
                second.Checked = false;
                Check(first.Checked && !second.Checked, "manual change shared across tabs");
                var single = OpenTab(path + ".single.aswf", 1);
                var only = Field<CheckBox>(single, "hideLast");
                Field<CheckBox>(single, "relative").Checked = true;
                Check(!only.Enabled && !only.Checked && first.Checked && !second.Checked &&
                    Field<CheckBox>(a, "relative").Checked, "single-channel time preference");
                var reset = Field<Button>(single, "resetDisplay");
                ShowTools(tools, single, reset);
                reset.PerformClick();
                ReadyDocument(single);
                Check(!first.Checked && !second.Checked && !only.Checked && !only.Enabled &&
                    Field<ComboBox>(a, "palette").SelectedIndex == 0 && Field<NumericUpDown>(b, "gain").Value == 1 &&
                    !Field<CheckBox>(a, "relative").Checked, "explicit reset across tabs");
                a.Activate();
                ReadyDocument(a);
                Check(Field<int>(Field<object>(Field<object>(a, "frame"), "View"), "Right") == 128 &&
                    Field<long>(a, "First") == 1 && Field<long>(a, "Last") == 2 &&
                    Field<long>(Field<object>(a, "Selection"), "Total") == 18, "reactivated tab view and manual rows");
            }
        });
        Console.WriteLine("PASS independent last channels, shared palette, gain, time, global reset and manual rows");
    }

    static void CheckCompression(string dir, string language)
    {
        Thread.CurrentThread.CurrentUICulture = new System.Globalization.CultureInfo(language);
        string path = Path.Combine(dir, "display-" + language + ".aswf");
        using (var writer = Aswf.AswfWriter.CreateLive(path, 1024, "{\"kind\":\"export\",\"source\":\"native\",\"calibration\":[0,3]}"))
        {
            var bins = new uint[1024];
            bins[100] = 8;
            bins[101] = 3;
            bins[500] = 9;
            bins[1023] = 1;
            writer.Write(bins, 1000000);
            bins[100] = 0;
            bins[101] = 10;
            writer.Write(bins, 1000000);
            writer.Complete();
        }
        using (var doc = (Form)Activator.CreateInstance(Doc, All, null, new object[] { path }, null))
        using (var panel = new Form())
        {
            var tools = Field<TabControl>(doc, "Tools");
            panel.Controls.Add(tools);
            panel.ClientSize = new Size(305, 710);
            doc.ClientSize = new Size(1200, 780);
            foreach (var form in new[] { panel, doc })
            {
                form.ShowInTaskbar = false;
                form.StartPosition = FormStartPosition.Manual;
                form.Location = new Point(-16000, -16000);
                form.Show();
            }
            var box = Field<ComboBox>(doc, "displayChannels");
            tools.SelectedTab = ToolPage(box);
            object Frame()
            {
                Pump(() => Field<object>(doc, "Selection") != null && Field<object>(doc, "frame") != null &&
                    Field<object>(doc, "render") == null);
                return Field<object>(doc, "frame");
            }
            Frame();
            Check(box.Visible && box.Items.Cast<int>().SequenceEqual(new[] { 1024, 512 }) &&
                (int)box.SelectedItem == 1024, "1024 default and choices");
            var hide = Field<CheckBox>(doc, "hideLast");
            Check(hide.Checked, "last channel visible at startup");
            box.SelectedItem = 512;
            var hidden = Frame();
            var hiddenView = Field<object>(hidden, "View");
            var pixels = Field<float[]>(Field<object>(hidden, "Data"), "Values");
            int width = Math.Min(1920, Field<Rectangle>(hiddenView, "Map").Width);
            Check(Field<int>(hiddenView, "Width") == width && Field<int>(hiddenView, "Right") == 1023 &&
                width > 512 && pixels.Length == 2 * width, "hidden channel viewport");
            // At screen resolution the centre of each pixel samples a pair of channels.
            for (int x = 0; x < width; x++)
            {
                int pair = (int)((x + 0.5) * 1023 / width / 2);
                float expected = pair == 250 ? 9 : 0;
                Check(pixels[x] == (pair == 50 ? 11 : expected) &&
                    pixels[width + x] == (pair == 50 ? 10 : expected), "hidden channel pixel " + x);
            }
            box.SelectedItem = 1024;
            hide.Checked = false;
            var original = Frame();
            var data = Field<object>(original, "Data");
            var selection = Field<object>(doc, "Selection");
            var counts = (long[])Field<long[]>(selection, "Counts").Clone();
            var canvas = Field<Control>(doc, "canvas");
            var map = (Rectangle)Doc.GetMethod("MapBounds", All).Invoke(doc, null);
            var plot = (Rectangle)Doc.GetMethod("SpectrumBounds", All).Invoke(doc, new object[] { map });
            int[] Spectrum()
            {
                using (var bitmap = new Bitmap(canvas.Width, canvas.Height))
                {
                    canvas.DrawToBitmap(bitmap, canvas.ClientRectangle);
                    return Enumerable.Range(plot.Left, plot.Width)
                        .Select(x => bitmap.GetPixel(x, plot.Top + plot.Height / 2).ToArgb()).ToArray();
                }
            }
            var before = Spectrum();
            box.SelectedItem = 512;
            var compressed = Frame();
            var view = Field<object>(compressed, "View");
            var result = Field<object>(compressed, "Data");
            Check(Field<int>(view, "Width") == 512 && Field<float[]>(result, "Values")[50] == 11 &&
                Field<float[]>(result, "Values")[512 + 50] == 10, "compressed row sums");
            Check(!before.SequenceEqual(Spectrum()), "unchanged spectrum plot");
            foreach (string key in new[] { "Rate", "Band" })
                Check(Field<double[]>(data, key).SequenceEqual(Field<double[]>(result, key)), "changed " + key);
            var extracted = (EnergySpectrum)Doc.GetMethod("ToSpectrum", All).Invoke(doc, new[] { selection });
            Check(selection == Field<object>(doc, "Selection") && counts.SequenceEqual(extracted.Spectrum.Select(n => (long)n)),
                "extracted spectrum must keep the original channels");
            using (var bitmap = new Bitmap(tools.Width, tools.Height))
            {
                tools.DrawToBitmap(bitmap, tools.ClientRectangle);
                bitmap.Save(Path.Combine(dir, language + "-display.png"));
            }
            var grid = Field<object>(view, "Grid");
            using (var file = (IDisposable)Field<object>(doc, "stamp").GetType().GetMethod("Open", All)
                .Invoke(Field<object>(doc, "stamp"), new object[] { CancellationToken.None }))
            {
                var build = result.GetType().GetMethod("BuildDisplay", All);
                foreach (bool mean in new[] { false, true })
                {
                    var merged = build.Invoke(null, new object[] { file, 0L, 1L, 0, 1024, 512, 1, 100, 101,
                        mean, false, CancellationToken.None, false, grid });
                    Check(Field<float[]>(merged, "Values")[50] == (mean ? 10.5f : 11f) &&
                        Field<double[]>(merged, "Band")[0] == 4, "time aggregation and original band");
                }
            }
            Field<Button>(doc, "resetDisplay").PerformClick();
            Check(Field<object>(Field<object>(Frame(), "View"), "Grid") == null && before.SequenceEqual(Spectrum()),
                "display reset failed");
            doc.Close();
        }
        Console.WriteLine("PASS {0} channel compression, plots, time aggregation, extraction and reset", language);
    }

    static void CheckCreateSpectrum(string dir, string language)
    {
        Thread.CurrentThread.CurrentUICulture = new System.Globalization.CultureInfo(language);
        string path = Path.Combine(dir, "selection-" + language + ".aswf");
        var manager = DocumentManager.GetInstance();
        var config = GlobalConfigManager.GetInstance().GlobalConfig.ChartViewConfig;
        bool fsa = config.FsaModeEnabled;
        var peaks = config.DefaultPeakMode;
        var probe = AppUi.Probe;
        try
        {
            config.FsaModeEnabled = true;
            config.DefaultPeakMode = PeakMode.Visible;
            const string metadata = "{\"kind\":\"export\",\"source\":\"native\",\"calibration\":[0,3]}";
            var bins = new uint[1024];
            void WriteRows(Aswf.AswfWriter output, int changed = -1)
            {
                for (int i = 0; i < 9; i++)
                {
                    bins[100] = i == changed ? 999U : i == 1 ? 7U : 23U;
                    output.Write(bins, i == 1 ? 1500000UL : 2250000UL, 17970000000000000 + i * 22500000L);
                }
                bins[100] = 10000;
            }
            using (var doc = (Form)Activator.CreateInstance(Doc, All, null, new object[] { path }, null))
            using (var panel = new Form())
            using (var writer = Aswf.AswfWriter.CreateLive(path, 1024, metadata))
            {
                WriteRows(writer);
                panel.Controls.Add(Field<TabControl>(doc, "Tools"));
                foreach (var form in new[] { panel, doc })
                {
                    form.ShowInTaskbar = false;
                    form.StartPosition = FormStartPosition.Manual;
                    form.Location = new Point(-16000, -16000);
                    form.Show();
                }
                Field<System.Windows.Forms.Timer>(doc, "poll").Stop();
                Pump(() => Field<object>(doc, "Selection") != null && Field<object>(doc, "frame") != null);
                void Select(long row)
                {
                    Doc.GetMethod("SelectRows", All).Invoke(doc, new object[] { row, row, true });
                    Pump(() => Field<object>(doc, "Selection") != null);
                }
                Select(1);
                var create = Field<Button>(doc, "create");
                Field<Button>(doc, "pin").PerformClick();
                Check(!create.Enabled, "overlap allowed");
                Select(3);
                int questions = 0, created = 0;
                AppUi.Probe = (kind, message, title) => { questions++; return false; };
                var preview = Field<ComboBox>(doc, "preview");
                var modes = new[] { BackgroundMode.Visible, BackgroundMode.Substract, BackgroundMode.Invisible };
                Doc.GetField("CreateSpectrum", All).SetValue(doc, new Action(() =>
                {
                    using (var spectrum = (DocEnergySpectrum)typeof(DocumentManager).GetMethod("CreateFromWaterfall", All)
                        .Invoke(manager, new object[] { doc }))
                    {
                        manager.DocumentList.Remove(spectrum);
                        var data = spectrum.ActiveResultData;
                        Check(spectrum.EnergySpectrumView.BackgroundMode == modes[preview.SelectedIndex] &&
                            config.FsaModeEnabled, "wrong background mode or global FSA changed");
                        Check(data.EnergySpectrum.Spectrum[100] == 23 && data.EnergySpectrum.LiveTime == 2.25 &&
                            data.BackgroundEnergySpectrum.Spectrum[100] == 7 && data.BackgroundEnergySpectrum.LiveTime == 1.5 &&
                            data.BackgroundSpectrumFile == Field<string>(doc, "BackgroundName"), "sample or background changed");
                        Check(((string)data.SampleInfo.Note).Split('\n').Length >= 3, "missing provenance");
                        created++;
                    }
                }));
                void Click()
                {
                    Check(create.CanSelect, "create unavailable");
                    create.PerformClick();
                    Pump(() => Field<object>(doc, "creatingSpectrum") == null);
                }
                // Append before the timer can see the new row. It must not enter either sum.
                writer.Write(bins, 1000000);
                for (int i = 0; i < modes.Length; i++)
                {
                    preview.SelectedIndex = i;
                    Click();
                    Check(questions == 0 && created == i + 1, "live selection refused: " + Field<string>(doc, "error"));
                }

                // A genuine quality warning still needs consent. Poll while the question is open.
                Doc.GetField("quality", All).SetValue(doc, "warning");
                Click();
                Check(questions == 1 && created == 3, "ignored refusal");
                AppUi.Probe = (kind, message, title) =>
                {
                    questions++;
                    writer.Write(bins, 1000000);
                    Doc.GetMethod("CheckSource", All).Invoke(doc, null);
                    Pump(() => !Field<bool>(doc, "reading"));
                    return true;
                };
                Click();
                Check(questions == 2 && created == 4 && Field<long>(doc, "count") == 11, "poll cancelled selection");
                writer.Complete();

                // The five checkpoints for 11 rows skip both row indices 1 and 3.
                // Rewrite in place with a longer, valid file. First keep both sums as a control.
                foreach (int changed in new[] { -1, 1, 3 })
                {
                    string other = path + "." + changed;
                    using (var replacement = Aswf.AswfWriter.CreateLive(other, 1024, metadata))
                    {
                        WriteRows(replacement, changed);
                        for (int i = 0; i < 3; i++) replacement.Write(bins, 1000000);
                        replacement.Complete();
                    }
                    File.WriteAllBytes(path, File.ReadAllBytes(other));
                    Doc.GetField("error", All).SetValue(doc, null);
                    Click();
                    Check(created == 5 && (Field<string>(doc, "error") != null) == (changed >= 0),
                        "wrong result for rewrite at " + changed + ": " + Field<string>(doc, "error"));
                }
                using (var stream = File.OpenWrite(path)) stream.SetLength(0);
                Doc.GetField("error", All).SetValue(doc, null);
                Click();
                Check(created == 5 && Field<string>(doc, "error") != null, "truncated source accepted");
            }
        }
        finally
        {
            AppUi.Probe = probe;
            config.FsaModeEnabled = fsa;
            config.DefaultPeakMode = peaks;
        }
        Console.WriteLine("PASS {0} live selection, background, confirmation and truncation", language);
    }

    static void CheckAppendOnlyWindow(string path)
    {
        SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
        var bins = new uint[128];
        bins[5] = 17;
        using (var writer = Aswf.AswfWriter.CreateAppendOnly(path, bins.Length))
        {
            for (int i = 0; i < 256; i++) writer.Write(bins, 1000000);
            writer.Complete();
        }
        using (var writer = Aswf.AswfWriter.Resume(path))
        {
            bins[5] = 31;
            for (int i = 256; i < 513; i++) writer.Write(bins, 1000000);
            writer.Complete();
        }
        using (var doc = (Form)Activator.CreateInstance(Doc, All, null, new object[] { path }, null))
        {
            object Stamp() => Field<object>(doc, "stamp");
            object Map() => Field<object>(Field<object>(doc, "frame"), "Data");
            void Ready()
            {
                Pump(() => Field<string>(doc, "error") != null || (!Field<bool>(doc, "reading") &&
                    Field<object>(doc, "render") == null && Field<object>(doc, "frame") != null &&
                    Field<object>(doc, "Selection") != null));
                Check(Field<string>(doc, "error") == null, Field<string>(doc, "error"));
            }
            IDisposable OpenCursor(object stamp) => (IDisposable)stamp.GetType().GetMethod("Open", All)
                .Invoke(stamp, new object[] { CancellationToken.None });
            doc.ShowInTaskbar = false;
            doc.StartPosition = FormStartPosition.Manual;
            doc.Location = new Point(-16000, -16000);
            doc.ClientSize = new Size(1200, 780);
            doc.Show();
            Field<System.Windows.Forms.Timer>(doc, "poll").Stop();
            Ready();
            object original = Stamp();
            var first = Field<float[]>(Map(), "Values");
            Check(Field<long>(doc, "First") == 0 && Field<long>(doc, "Last") == 512 &&
                Field<long>(Field<object>(doc, "Selection"), "Total") == 256 * 17 + 257 * 31, "mask 31 full selection");
            var to = Field<NumericUpDown>(doc, "to");
            to.Value = 256;
            Ready();
            Check(Field<long>(Field<object>(doc, "Selection"), "Total") == 256 * 17, "mask 31 selection");
            to.Value = 513;
            Ready();
            if (Field<object>(original, "verified") == null)
            {
                var lease = Doc.Assembly.GetType("BecquerelMonitor.WaterfallReadLease", true);
                using (var guard = (IDisposable)lease.GetMethod("TryOpen", All).Invoke(null, new object[] { path }))
                    Check(guard == null, "mask 31 missing snapshot on supported filesystem");
                Console.WriteLine("SKIP mask 31 reuse without read lease");
                return;
            }
            using (var a = OpenCursor(original))
            using (var b = OpenCursor(original))
            {
                var left = Field<Aswf.AswfReader>(a, "file");
                var right = Field<Aswf.AswfReader>(b, "file");
                Check(!ReferenceEquals(left, right) && Field<object>(Field<object>(left, "live"), "SavedIds") == null,
                    "mask 31 cursor unexpectedly rescanned");
                System.Threading.Tasks.Parallel.Invoke(
                    () => Check(left.ReadSlice(255, 258).Select(r => r.Counts[5]).SequenceEqual(new uint[] { 17, 31, 31 }),
                        "mask 31 checkpoint and close"),
                    () => Check(right.ReadAll().Sum(row => (long)row.Counts[5]) == 256 * 17 + 257 * 31, "mask 31 sum"));
            }
            Doc.GetMethod("SetFrame", All).Invoke(doc, new object[] { null });
            Doc.GetMethod("RequestFrame", All).Invoke(doc, null);
            Ready();
            Check(Field<float[]>(Map(), "Values").SequenceEqual(first), "mask 31 repeat changed map");
            using (var exporting = OpenCursor(original))
            {
                string target = path + ".rcspg";
                var type = Doc.Assembly.GetType("BecquerelMonitor.RcspgWriter", true);
                object exporter = Activator.CreateInstance(type, All, null, new object[] { exporting, false }, null);
                void Save() => type.GetMethod("Save", All).Invoke(exporter,
                    new object[] { exporting, 513L, target, CancellationToken.None, null });
                Save();
                Check(new FileInfo(target).Length > 0, "missing mask 31 export");
                File.WriteAllText(target, "previous export");
                using (var writer = Aswf.AswfWriter.Resume(path))
                {
                    bins[5] = 85;
                    writer.Write(bins, 1000000);
                    writer.Complete();
                }
                try { Save(); throw new Exception("stale mask 31 export"); }
                catch (TargetInvocationException e) when (e.InnerException is IOException) { }
                Check(File.ReadAllText(target) == "previous export", "stale export replaced destination");
            }
            void Reject(object old)
            {
                try { using (OpenCursor(old)) { } throw new Exception("stale mask 31 snapshot"); }
                catch (TargetInvocationException e) when (e.InnerException is IOException) { }
            }
            Reject(original);
            Doc.GetMethod("CheckSource", All).Invoke(doc, null);
            Ready();
            Check(Stamp() != original && Field<long>(doc, "count") == 514 &&
                Field<long[]>(Map(), "Bounds").Last() == 514, "append failed to invalidate mask 31");
            using (var cursor = OpenCursor(Stamp()))
                Check(Field<Aswf.AswfReader>(cursor, "file").ReadRow(513).Counts[5] == 85, "missing appended spectrum");
            var date = File.GetLastWriteTimeUtc(path);
            File.Copy(path, path + ".replacement");
            File.Replace(path + ".replacement", path, null);
            File.SetLastWriteTimeUtc(path, date);
            Reject(Stamp());
            Doc.GetMethod("CheckSource", All).Invoke(doc, null);
            Ready();
            Check(Field<long>(doc, "count") == 514, "replaced mask 31");
            using (var stream = File.Open(path, FileMode.Open, FileAccess.Write, FileShare.Read))
                stream.SetLength(stream.Length - 1);
            Reject(Stamp());
            Doc.GetMethod("CheckSource", All).Invoke(doc, null);
            Ready();
            Check(Field<object>(Stamp(), "verified") == null && Field<bool>(Stamp(), "Incomplete"),
                "truncated mask 31 cached");
        }
        using (File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { }
        Console.WriteLine("PASS mask 31 independent cursors, repeated map, append, replacement, truncation and close");
    }

    static void CheckAppendOnlyPartitions(string path, object stamp, int rows, int channels)
    {
        var workers = Doc.Assembly.GetType("BecquerelMonitor.WaterfallWorkers", true);
        int cores = (int)workers.GetMethod("AvailableCores", All).Invoke(null, null);
        int expected = (int)workers.GetMethod("Count", All).Invoke(null, new object[] { cores, (long)rows, 16 });
        var reader = Doc.Assembly.GetType("BecquerelMonitor.AswfV7Reader", true);
        var overview = Doc.Assembly.GetType("BecquerelMonitor.WaterfallOverview", true);
        var build = overview.GetMethod("BuildWithTree", All);
        var treeType = Doc.Assembly.GetType("BecquerelMonitor.WaterfallSummaryTree", true);
        using (var plain = (IDisposable)Activator.CreateInstance(reader, All, null, new object[] { path }, null))
        using (var source = (IDisposable)stamp.GetType().GetMethod("Open", All)
            .Invoke(stamp, new object[] { CancellationToken.None }))
        {
            foreach (bool mean in new[] { false, true })
            using (var tree = (IDisposable)Activator.CreateInstance(treeType, All, null,
                new object[] { (long)rows, channels }, null))
            {
                object Scan(object file, object cache) => build.Invoke(null, new object[] {
                    file, 0L, (long)rows - 1, 0, channels, channels, 16, 5, 6, mean, false,
                    CancellationToken.None, false, null, null, cache });
                int Count(object data) => (int)overview.GetProperty("Workers", All).GetValue(data);
                var serial = Scan(plain, tree);
                Check(Count(serial) == 1 && Field<long>(serial, "SummaryReads") == 0,
                    "unprotected mask 31 scan");
                // Cancel two real partitions after each has populated only
                // half its range. Reuse the surviving nodes on the next scan.
                int saved = 0;
                if (!mean && cores >= 2)
                using (var stop = new CancellationTokenSource())
                using (var ready = new CountdownEvent(2))
                {
                    Action<object, int, CancellationToken> work = (part, index, token) =>
                    {
                        long start = index * rows / 2;
                        var partial = build.Invoke(null, new object[] { part, start, start + rows / 4 - 1,
                            0, channels, channels, 4, 5, 6, mean, false, token, false, null, null, tree });
                        Check(Field<long>(partial, "SummaryReads") == rows / 4, "partial mask 31 scan");
                        if (ready.Signal()) stop.Cancel();
                        Check(token.WaitHandle.WaitOne(10000), "mask 31 cancellation timeout");
                        token.ThrowIfCancellationRequested();
                    };
                    try
                    {
                        workers.GetMethod("TryRun", All).Invoke(null, new object[] { source, 2, stop.Token, work });
                        throw new Exception("mask 31 scan ignored cancellation");
                    }
                    catch (TargetInvocationException e) when (e.InnerException is OperationCanceledException &&
                        stop.IsCancellationRequested && ready.IsSet) { }
                    saved = rows / 2;
                }
                var first = Scan(source, tree);
                var again = Scan(source, tree);
                Check(Count(first) == expected && Field<long>(first, "SummaryReads") == rows - saved &&
                    Field<long>(first, "SummaryHits") == saved &&
                    Field<long>(again, "SummaryHits") == rows && Field<long>(again, "SummaryReads") == 0,
                    "mask 31 worker count or summary coverage");
                foreach (var key in new[] { "Bounds", "Values", "Rate", "Band", "Times", "recordedUs",
                    "Temperature", "Dose", "Events" })
                foreach (var map in new[] { first, again })
                    Check(Field<Array>(serial, key).Cast<object>().SequenceEqual(Field<Array>(map, key).Cast<object>()),
                        "mask 31 summary/parallel mismatch in " + key + ", mean=" + mean);
            }
        }
        Console.WriteLine("PASS mask 31 serial, parallel and cached mean/max, workers=" + expected);
    }

    static void CheckSummaryWindow(string path, bool appendOnly = false)
    {
        SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
        const int rows = 16384;
        var bins = new uint[128];
        bins[5] = 17;
        int split = appendOnly ? rows / 2 + 19 : rows;
        using (var writer = appendOnly ? Aswf.AswfWriter.CreateAppendOnly(path, bins.Length) :
            Aswf.AswfWriter.CreateLive(path, bins.Length))
        {
            for (int i = 0; i < split; i++)
            {
                if (appendOnly) bins[6] = i == rows / 2 - 1 ? 999U : (uint)(i % 7);
                writer.Write(bins, 1000000);
            }
            writer.Complete();
        }
        if (appendOnly)
        using (var writer = Aswf.AswfWriter.Resume(path))
        {
            for (int i = split; i < rows; i++)
            {
                bins[6] = (uint)(i % 11);
                writer.Write(bins, 1000000);
            }
            writer.Complete();
        }
        using (var doc = (Form)Activator.CreateInstance(Doc, All, null, new object[] { path }, null))
        {
            object Data() => Field<object>(Field<object>(doc, "frame"), "Data");
            void Ready()
            {
                Pump(() => Field<string>(doc, "error") != null || (!Field<bool>(doc, "reading") &&
                    Field<object>(doc, "render") == null && Field<object>(doc, "frame") != null &&
                    Field<object>(doc, "Selection") != null));
                Check(Field<string>(doc, "error") == null, Field<string>(doc, "error"));
            }
            doc.ShowInTaskbar = false;
            doc.StartPosition = FormStartPosition.Manual;
            doc.Location = new Point(-16000, -16000);
            doc.ClientSize = new Size(1200, 780);
            doc.Show();
            Field<System.Windows.Forms.Timer>(doc, "poll").Stop();
            Ready();
            if (Field<long>(Data(), "SummaryReads") == 0)
            {
                if (appendOnly) Check(Field<object>(Field<object>(doc, "stamp"), "verified") == null,
                    "protected mask 31 did not build summaries");
                Console.WriteLine("SKIP summary window without read lease");
                return;
            }
            if (appendOnly) CheckAppendOnlyPartitions(path, Field<object>(doc, "stamp"), rows, bins.Length);
            Doc.GetMethod("SetFrame", All).Invoke(doc, new object[] { null });
            Doc.GetMethod("RequestFrame", All).Invoke(doc, null);
            Ready();
            Check(Field<long>(Data(), "SummaryHits") == rows, "summary did not rebuild the whole map");
            Field<ToolStripButton>(doc, "allTime").Checked = false;
            Field<ToolStripButton>(doc, "follow").Checked = false;
            // Issue several zooms before pumping messages. Only the last
            // destination may remain on screen after cancellation.
            for (int i = 0; i < 6; i++)
            {
                Doc.GetField("top", All).SetValue(doc, 255L + i);
                Doc.GetField("bottom", All).SetValue(doc, 2303L + i);
                Doc.GetMethod("Navigate", All).Invoke(doc, null);
            }
            Doc.GetField("top", All).SetValue(doc, 1024L);
            Doc.GetField("bottom", All).SetValue(doc, 8191L);
            Doc.GetMethod("Navigate", All).Invoke(doc, null);
            Ready();
            var zoom = Field<long[]>(Data(), "Bounds");
            Check(!Field<bool>(Data(), "Sampled") && zoom.First() == 1024 && zoom.Last() == 8192,
                "rapid navigation retained a stale frame");
            var first = Field<long>(doc, "First");
            var last = Field<long>(doc, "Last");
            // Another writer resumes and finishes before the next timer tick.
            using (var writer = Aswf.AswfWriter.Resume(path))
            {
                writer.Write(bins, 1000000);
                writer.Complete();
            }
            Doc.GetMethod("CheckSource", All).Invoke(doc, null);
            Ready();
            var bounds = Field<long[]>(Data(), "Bounds");
            Check(Field<long>(doc, "count") == rows + 1 && bounds.First() == 1024 && bounds.Last() == 8192 &&
                Field<long>(doc, "First") == first && Field<long>(doc, "Last") == last &&
                Field<long>(Data(), "SummaryReads") == (appendOnly ? 0 : 7168) &&
                Field<long>(Data(), "SummaryHits") == (appendOnly ? 7168 : 0),
                "lost zoom, selection or incorrect summary coverage on append");

            // Not one of the source checkpoints. Preserve length and timestamp.
            var time = File.GetLastWriteTimeUtc(path);
            byte[] bytes = File.ReadAllBytes(path);
            int pos = Enumerable.Range(0, bytes.Length - 16).First(i =>
                BitConverter.ToUInt32(bytes, i) == 0x37574f52U && BitConverter.ToUInt64(bytes, i + 8) == 1729);
            int crc = pos + BitConverter.ToInt32(bytes, pos + 4) - 1;
            if (appendOnly)
            {
                // A valid edit between checkpoints plus growth, with the old
                // timestamp restored. No node from the old tree is safe.
                using (var writer = Aswf.AswfWriter.Resume(path))
                {
                    writer.Write(bins, 1000000);
                    writer.Complete();
                }
                bytes[pos + 16] ^= 1;
                var method = Doc.Assembly.GetType("Aswf.Format", true).GetMethod("Crc", All, null,
                    new[] { typeof(byte[]), typeof(int), typeof(int) }, null);
                uint sum = (uint)method.Invoke(null, new object[] { bytes, pos, crc - 3 - pos });
                BitConverter.GetBytes(sum).CopyTo(bytes, crc - 3);
                using (var edit = File.Open(path, FileMode.Open, FileAccess.Write, FileShare.Read))
                {
                    edit.Position = pos;
                    edit.Write(bytes, pos, crc - pos + 1);
                }
                File.SetLastWriteTimeUtc(path, time);
                Doc.GetMethod("CheckSource", All).Invoke(doc, null);
                Ready();
                Check(Field<long>(doc, "count") == rows + 2 && Field<long>(Data(), "SummaryReads") == 7168 &&
                    Field<long>(Data(), "SummaryHits") == 0, "accepted a rewritten prefix on growth");
            }
            using (var edit = File.Open(path, FileMode.Open, FileAccess.Write, FileShare.Read))
            {
                edit.Position = crc;
                edit.WriteByte((byte)(bytes[crc] ^ 1));
            }
            File.SetLastWriteTimeUtc(path, time);
            Doc.GetMethod("CheckSource", All).Invoke(doc, null);
            Pump(() => !Field<bool>(doc, "reading") && Field<object>(doc, "render") == null);
            if (appendOnly)
            {
                // OpenLive exposes the valid prefix and marks the rest ambiguous.
                Ready();
                var current = Field<object>(doc, "stamp");
                Check(Field<bool>(current, "Incomplete") && Field<object>(current, "verified") == null &&
                    Field<long[]>(Data(), "Bounds").Last() == 1729 && Field<long>(Data(), "SummaryHits") == 0,
                    "mask 31 cached map hid a damaged row");
            }
            else Check(Field<string>(doc, "error")?.Contains("CRC") == true, "cached map hid a damaged row");
            Console.WriteLine("PASS summary rebuild, completed append, zoom, selection, CRC with restored timestamp");
        }
    }

    static void CheckFollow(string path)
    {
        using (var writer = Aswf.AswfWriter.CreateLive(path, 1024))
        using (var doc = (Form)Activator.CreateInstance(Doc, All, null, new object[] { path }, null))
        {
            var bins = new uint[1024];
            bins[100] = 10;
            for (int i = 0; i < 1000; i++) writer.Write(bins, 1000000);
            doc.ShowInTaskbar = false;
            doc.StartPosition = FormStartPosition.Manual;
            doc.Location = new Point(-16000, -16000);
            doc.ClientSize = new Size(1200, 780);
            var canvas = Field<Control>(doc, "canvas");
            object last = null;
            int previews = 0, complete = 0;
            canvas.Invalidated += (s, e) =>
            {
                var current = Field<object>(doc, "frame");
                if (current == null || current == last) return;
                last = current;
                if (Field<bool>(Field<object>(current, "Data"), "Sampled")) previews++;
                else complete++;
            };
            void WaitForFrame()
            {
                Pump(() => Field<string>(doc, "error") != null || (!Field<bool>(doc, "reading") &&
                    Field<object>(doc, "render") == null && Field<object>(doc, "frame") != null));
                Check(Field<string>(doc, "error") == null, Field<string>(doc, "error"));
            }
            doc.Show();
            Field<System.Windows.Forms.Timer>(doc, "poll").Stop();
            WaitForFrame();
            Check(previews == 1 && complete == 1, "expected initial preview and full frame");
            previews = complete = 0;
            bins[100] = 100;
            writer.Write(bins, 1000000);
            Doc.GetMethod("CheckSource", All).Invoke(doc, null);
            WaitForFrame();
            var data = Field<object>(last, "Data");
            long[] bounds = Field<long[]>(data, "Bounds");
            Check(bounds.Last() == 1001, "map missing appended row");
            long rows = bounds.Last() - bounds[bounds.Length - 2];
            double expected = (10 * rows + 90) / (double)rows;
            Check(Field<double[]>(data, "Rate").Last() == expected &&
                Field<double[]>(data, "Band").Last() == expected, "wrong CPS after append");
            Console.WriteLine("Follow: previews={0} complete={1}", previews, complete);
            Check(previews == 0 && complete == 1, "expected only a full frame on append");
            CheckEventRuns(doc, data, bounds);

            var allTime = Field<ToolStripButton>(doc, "allTime");
            var follow = Field<ToolStripButton>(doc, "follow");
            Check(allTime.CheckOnClick && allTime.Enabled && allTime.Checked && !follow.Checked,
                "selecting rows should pause scrolling but keep all time");
            void Window(long first, long end)
            {
                WaitForFrame();
                var view = Field<object>(Field<object>(doc, "frame"), "View");
                Check(Field<long>(view, "Top") == first && Field<long>(view, "End") == end,
                    "wrong time window, expected [" + first + ", " + end + ")");
            }
            void Append()
            {
                long before = Field<long>(doc, "count");
                writer.Write(bins, 1000000);
                Doc.GetMethod("CheckSource", All).Invoke(doc, null);
                WaitForFrame();
                Check(Field<long>(doc, "count") == before + 1, "append not observed");
            }
            Append();
            Window(0, 1002);
            follow.PerformClick();
            Window(0, 1002);
            allTime.PerformClick();
            Check(!allTime.Checked && follow.Checked, "time scale and scrolling must be independent");
            Window(0, 1002);
            Append();
            Window(1, 1003);
            follow.PerformClick();
            Append();
            Window(1, 1003);
            allTime.PerformClick();
            Window(0, 1004);
            Field<ToolStripButton>(doc, "zoomXIn").PerformClick();
            Window(0, 1004);
            Check(allTime.Checked && !follow.Checked, "horizontal zoom changed time controls");
            Field<ToolStripButton>(doc, "zoomTimeIn").PerformClick();
            Window(251, 753);
            Check(!allTime.Checked, "manual time zoom must release all time");
            canvas.ContextMenuStrip.Items["All"].PerformClick();
            Window(0, 1004);
            Check(allTime.Checked && !follow.Checked, "context menu must restore all time only");
            Field<ToolStripButton>(doc, "fitSelection").PerformClick();
            Window(0, 1001);
            Check(!allTime.Checked, "fitting the selection must release all time");
            Console.WriteLine("PASS all time, fixed scale, scrolling, zoom and context menu");
            doc.Close();
            writer.Complete();
        }
    }

    [STAThread]
    static void Main(string[] args)
    {
        Application.EnableVisualStyles();
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
        GlobalConfigManager.GetInstance().GlobalConfig.Spectrogram = new SpectrogramSettings();
        string source = Path.GetFullPath(args[0]);
        string dir = Path.GetFullPath(args[1]);
        Directory.CreateDirectory(dir);
        if (args.Length == 3 && args[2] == "--device31")
        {
            Open(source, null, false, false, Path.Combine(dir, "device31.png"));
            return;
        }
        var culture = Thread.CurrentThread.CurrentUICulture;
        try
        {
            foreach (string language in new[] { "en-US", "ru-RU" })
            {
                CheckCompression(dir, language);
                // Keep the asynchronous button handler and its document on the UI thread.
                using (var dispatcher = new Control())
                {
                    dispatcher.CreateControl();
                    dispatcher.BeginInvoke((Action)(() =>
                    {
                        try { CheckCreateSpectrum(dir, language); }
                        finally { Application.ExitThread(); }
                    }));
                    Application.Run();
                }
            }
        }
        finally { Thread.CurrentThread.CurrentUICulture = culture; }
        CheckSelectionDefaults(Path.Combine(dir, "selection-defaults.aswf"));
        CheckDisplayTabs(Path.Combine(dir, "display-tabs.aswf"));
        CheckFollow(Path.Combine(dir, "follow.aswf"));
        CheckAppendOnlyWindow(Path.Combine(dir, "reuse31.aswf"));
        CheckSummaryWindow(Path.Combine(dir, "summary.aswf"));
        CheckSummaryWindow(Path.Combine(dir, "summary31.aswf"), true);
        string destination = Path.Combine(dir, "converted.aswf");
        byte[] before = File.ReadAllBytes(source);
        Open(source, null, false, true, null);
        Open(source, null, true, true, null);
        Open(source, destination, true, true, Path.Combine(dir, "converted.png"));
        Open(destination, null, false, false, null);
        Open(source, destination, true, true, null, true);
        Check(before.SequenceEqual(File.ReadAllBytes(source)), "original was changed");
        string path = Path.Combine(dir, "live.aswf");
        using (var writer = Aswf.AswfWriter.CreateLive(path, 1024,
            "{\"kind\":\"export\",\"source\":\"native\",\"calibration\":[0,3]," +
            "\"original\":{\"becqmoni_recording\":true,\"interval_sec\":5}}"))
        {
            var bins = new uint[1024];
            bins[100] = 90000;
            writer.Write(bins, 5730000);
            Open(path, null, false, false, null);
            writer.Complete();
        }
        Open(path, null, false, false, null);
        if (args.Length > 2)
            foreach (string sample in Directory.GetFiles(args[2], "*.aswf"))
                Open(Path.GetFullPath(sample), null, false, false, Path.Combine(dir, Path.GetFileName(sample) + ".png"));
        if (args.Length > 3)
        {
            foreach (var name in new[] { "v1", "v2", "v3", "v3early", "v4", "v5good", "1", "duplicates" })
            {
                string input = Path.GetFullPath(Path.Combine(args[3], name + ".aswf"));
                Open(input, null, false, true, null);
                Open(input, Path.Combine(dir, name + "-v7.aswf"), true, true, null);
            }
        }
        AppUi.Probe = null;
    }
}
