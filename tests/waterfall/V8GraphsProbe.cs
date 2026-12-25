using System;
using System.IO;
using System.Drawing;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using System.Diagnostics;
using BecquerelMonitor;

// Run beside an isolated Release build, with a private copy of config.
// Arguments: a fresh output directory.
static class V8GraphsProbe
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

    delegate bool WindowVisitor(IntPtr hwnd, IntPtr param);

    [DllImport("kernel32.dll")]
    static extern uint GetCurrentThreadId();

    [DllImport("user32.dll")]
    static extern bool EnumThreadWindows(uint id, WindowVisitor visit, IntPtr param);

    static ContextMenuStrip VisibleMenu()
    {
        ContextMenuStrip result = null;
        EnumThreadWindows(GetCurrentThreadId(), (hwnd, param) =>
        {
            if (Control.FromHandle(hwnd) is ContextMenuStrip menu && menu.Visible) result = menu;
            return result == null;
        }, IntPtr.Zero);
        return result;
    }

    // Exercise the WinForms modal filter without moving the user's mouse or
    // sending input outside this probe. A plain PerformClick on a detached item
    // never executes ToolStripDropDown.SetVisibleCore(false).
    static void CloseByClick(ContextMenuStrip menu, Control target)
    {
        const int WmLeftButtonDown = 0x0201;
        var click = Message.Create(target.Handle, WmLeftButtonDown, (IntPtr)1, (IntPtr)0x00050005);
        Application.FilterMessage(ref click);
        Check(!menu.Visible, "outside click did not close the menu");
        Pump(() => menu.IsDisposed);
        Console.WriteLine("PASS outside click on " + target.GetType().Name);
    }

    static void CheckMenus(Form doc, Button picker)
    {
        picker.PerformClick();
        var menu = VisibleMenu();
        Check(menu != null, "graph picker did not open");
        CloseByClick(menu, picker);
        picker.PerformClick();
        menu = VisibleMenu();
        Check(menu != null, "graph picker did not reopen");
        var total = menu.Items.OfType<ToolStripMenuItem>().Single(x => (string)x.Tag == "Total");
        total.PerformClick();
        Check(menu.Visible && !total.Checked, "multi-select closed the menu");
        total.PerformClick();
        Check(menu.Visible && total.Checked, "multi-select did not restore the total");
        CloseByClick(menu, doc);
        picker.PerformClick();
        menu = VisibleMenu();
        Check(menu != null, "graph picker after selection");
        menu.Close(ToolStripDropDownCloseReason.Keyboard);
        Pump(() => menu.IsDisposed);
        Console.WriteLine("PASS keyboard close");
        Pump(() => Field<object>(doc, "render") == null && Field<object>(doc, "sum") == null);
        var grids = Field<ToolStripButton>(doc, "gridMenu");
        Check(grids.Available && grids.Enabled, "grid button unavailable");
        Check(SynchronizationContext.Current is WindowsFormsSynchronizationContext, "missing UI context");
        grids.PerformClick();
        Pump(() => Field<object>(doc, "indexing") == null);
        var gridPopup = VisibleMenu();
        Check(gridPopup != null, "grid menu did not open");
        CloseByClick(gridPopup, doc);
        Console.WriteLine("PASS graph picker, repeated click, multi-select, outside click, keyboard and grid menu");
    }

    static void Capture(Control control, string path)
    {
        using (var image = new Bitmap(control.Width, control.Height))
        {
            control.DrawToBitmap(image, control.ClientRectangle);
            image.Save(path, System.Drawing.Imaging.ImageFormat.Png);
        }
    }

    static void Create(string path, int major)
    {
        using (var writer = major == 8 ? Aswf.AswfWriter.CreateLiveV8(path, 1024) : Aswf.AswfWriter.CreateLive(path, 1024))
        {
            for (int i = 0; i < 512; i++)
            {
                var row = new Aswf.Spectrum { Counts = new uint[1024], Session = 1, Sequence = (uint)i,
                    DurationUs = 1000000, EndTicks = (1700000000L + i) * TimeSpan.TicksPerSecond };
                row.Counts[100 + i % 30] = 4;
                var f = row.Fields;
                f[1] = new byte[16];
                if (major == 8)
                {
                    f[2] = BitConverter.GetBytes(0.125f);
                    f[3] = BitConverter.GetBytes(20f);
                }
                f[4] = new byte[8];
                f[5] = BitConverter.GetBytes(row.EndTicks - TimeSpan.TicksPerSecond);
                f[7] = BitConverter.GetBytes(1000000UL);
                f[8] = System.Text.Encoding.UTF8.GetBytes("{\"test.humidity\":{\"value\":52,\"unit\":\"%\"}}");
                f[11] = f[13] = f[15] = f[19] = BitConverter.GetBytes(1f);
                f[12] = BitConverter.GetBytes(0.17f);
                f[14] = BitConverter.GetBytes(row.EndTicks);
                f[16] = BitConverter.GetBytes((float)(-3 + 5 * Math.Sin(i / 40.0)));
                f[17] = BitConverter.GetBytes(i % 5f);
                if (i < 200 || i > 300) f[18] = BitConverter.GetBytes(752f + (i % 40) / 5f);
                f[20] = new byte[] { 1 };
                writer.Write(row);
            }
            writer.Complete();
        }
    }

    static void Inspect(string path, int major, string dir)
    {
        GlobalConfigManager.GetInstance().GlobalConfig.Spectrogram = new SpectrogramSettings();
        using (var doc = (Form)Activator.CreateInstance(Doc, All, null, new object[] { path }, null))
        using (var host = new Form())
        {
            var tabs = Field<TabControl>(doc, "Tools");
            var picker = Field<Button>(doc, "graphPicker");
            host.Controls.Add(tabs);
            host.ClientSize = new Size(454, 590);
            doc.ClientSize = new Size(1200, 780);
            foreach (var form in new[] { host, doc })
            {
                form.ShowInTaskbar = false;
                form.StartPosition = FormStartPosition.Manual;
                form.Location = new Point(-16000, -16000);
                form.Show();
            }
            Control page = picker.Parent;
            while (page != null && !(page is TabPage)) page = page.Parent;
            Check(page is TabPage, "Graph picker inside tools tab");
            tabs.SelectedTab = (TabPage)page;
            void Wait()
            {
                Pump(() => Field<string>(doc, "error") != null || (Field<object>(doc, "Selection") != null &&
                    Field<object>(doc, "frame") != null && Field<object>(doc, "render") == null));
                Check(Field<string>(doc, "error") == null, Field<string>(doc, "error"));
            }
            Wait();
            var active = Field<System.Collections.Generic.List<string>>(doc, "selectedTracks");
            Check(picker.Visible && active.SequenceEqual(new[] { "Band", "Total" }), "default tracks");
            Check(picker.Parent is TableLayoutPanel layout && layout.Parent == page &&
                layout.GetControlFromPosition(0, 0) == picker, "Graph picker must be first, without a second header");
            void CheckOptions(Control parent)
            {
                foreach (Control child in parent.Controls)
                {
                    if (child is CheckBox)
                        Check(child == Field<CheckBox>(doc, "common") || child == Field<CheckBox>(doc, "graphsFromZero"),
                            "Unexpected graph shortcut outside the menu: " + child.Text);
                    else if (child is TableLayoutPanel) CheckOptions(child);
                }
            }
            CheckOptions(page);
            var config = GlobalConfigManager.GetInstance().GlobalConfig;
            config.Spectrogram.AdditionalGraphs = new[] { "RowStart", "sensor:test.humidity", "GpsTime", "Pressure" };
            Doc.GetMethod("ApplyPreferences", All).Invoke(doc, null);
            Check(active.SequenceEqual(major == 8 ? new[] { "Band", "Total", "Pressure" } : new[] { "Band", "Total" }),
                "retired graphs restored or supported selection lost");
            config.Spectrogram.AdditionalGraphs = null;
            Doc.GetMethod("ApplyPreferences", All).Invoke(doc, null);
            CheckMenus(doc, picker);
            Wait();
            var language = Thread.CurrentThread.CurrentUICulture.Name;
            using (var menu = (ContextMenuStrip)Doc.GetMethod("BuildGraphMenu", All).Invoke(doc, null))
            {
                var expected = new[] { "Band", "Total", "Dose", "DoseComp", "Temp", "Pressure", "HeightGps",
                    "GroundSpeed", "StudyDrift", "StudyWidth", "StudyPrediction" };
                var entries = menu.Items.OfType<ToolStripMenuItem>().ToArray();
                Check(entries.Select(x => (string)x.Tag).SequenceEqual(expected), "graph list or order");
                Check(menu.Items.OfType<ToolStripSeparator>().Count() == 3, "graph groups");
                var items = entries.ToDictionary(x => (string)x.Tag);
                foreach (string key in expected.Skip(2).Take(6))
                    Check(items[key].Enabled == (major == 8), "measurement availability: " + key);
                foreach (string key in expected.Take(2).Concat(expected.Skip(8)))
                    Check(items[key].Enabled, "base or analysis track: " + key);
                menu.CreateControl();
                menu.PerformLayout();
                Capture(menu, Path.Combine(dir, language + (major == 7 ? "-missing.png" : "-menu.png")));
                if (major == 7) return;
                Capture(tabs, Path.Combine(dir, language + "-defaults.png"));
                items["Pressure"].PerformClick();
                items["HeightGps"].PerformClick();
                Check(!items["GroundSpeed"].Enabled && items["Total"].Enabled && active.Count == 4, "four tracks");
                Doc.GetMethod("ToggleTrack", All).Invoke(doc, new object[] { "StudyWidth" });
                Check(active.Count == 4, "fifth track");
                items["Total"].PerformClick();
                Check(items["GroundSpeed"].Enabled, "free slot");
                items["GroundSpeed"].PerformClick();
                Wait();
                var xml = new System.Xml.Serialization.XmlSerializer(typeof(SpectrogramSettings));
                using (var buffer = new MemoryStream())
                {
                    xml.Serialize(buffer, config.Spectrogram);
                    buffer.Position = 0;
                    config.Spectrogram = (SpectrogramSettings)xml.Deserialize(buffer);
                }
                var saved = active.ToArray();
                active.Clear();
                Doc.GetMethod("ApplyPreferences", All).Invoke(doc, null);
                Check(active.SequenceEqual(saved), "restored selection");
                var data = Field<object>(Field<object>(doc, "frame"), "Data");
                double[] Values(string key) => (double[])Doc.GetMethod("TrackValues", All).Invoke(doc, new object[] { data, key, -1 });
                var pressure = Values("Pressure");
                Check(pressure.Any(double.IsNaN) && pressure.Any(n => n >= 752 && n < 760), "pressure and gaps");
                Check(Values("HeightGps").Min() < 0 && Values("GpsTime").Max() == 1700000511 &&
                    Values("sensor:test.humidity").All(x => x == 52), "negative altitude, UTC, telemetry");
                Capture(tabs, Path.Combine(dir, language + "-selection.png"));
                Capture(Field<Control>(doc, "canvas"), Path.Combine(dir, language + "-map.png"));
            }
        }
    }

    [STAThread]
    static void Main(string[] args)
    {
        Application.EnableVisualStyles();
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
        AppUi.Probe = (kind, message, title) => { throw new Exception(message); };
        var dir = Path.GetFullPath(args[0]);
        Directory.CreateDirectory(dir);
        foreach (var major in new[] { 7, 8 })
        {
            string path = Path.Combine(dir, "graphs" + major + ".aswf");
            Create(path, major);
            foreach (string language in new[] { "en-US", "ru-RU" })
            {
                Thread.CurrentThread.CurrentUICulture = new System.Globalization.CultureInfo(language);
                System.Globalization.CultureInfo.DefaultThreadCurrentUICulture = Thread.CurrentThread.CurrentUICulture;
                using (var dispatcher = new Control())
                {
                    dispatcher.CreateControl();
                    dispatcher.BeginInvoke((Action)(() =>
                    {
                        try { Inspect(path, major, dir); }
                        finally { Application.ExitThread(); }
                    }));
                    Application.Run();
                }
                Console.WriteLine("PASS ASWF " + major + " " + language);
            }
        }
    }
}
