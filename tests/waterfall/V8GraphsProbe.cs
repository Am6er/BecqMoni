using System;
using System.IO;
using System.Drawing;
using System.Linq;
using System.Reflection;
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
                f[2] = BitConverter.GetBytes(0.125f);
                f[3] = BitConverter.GetBytes(20f);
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
            tabs.SelectedTab = (TabPage)picker.Parent.Parent;
            void Wait()
            {
                Pump(() => Field<string>(doc, "error") != null || (Field<object>(doc, "Selection") != null &&
                    Field<object>(doc, "frame") != null && Field<object>(doc, "render") == null));
                Check(Field<string>(doc, "error") == null, Field<string>(doc, "error"));
            }
            Wait();
            var active = Field<System.Collections.Generic.List<string>>(doc, "selectedTracks");
            Check(picker.Visible && active.SequenceEqual(new[] { "Band", "Total" }), "default tracks");
            var language = Thread.CurrentThread.CurrentUICulture.Name;
            using (var menu = (ContextMenuStrip)Doc.GetMethod("BuildGraphMenu", All).Invoke(doc, null))
            {
                var items = menu.Items.OfType<ToolStripMenuItem>().ToDictionary(x => (string)x.Tag);
                Check(items["Pressure"].Enabled == (major == 8), "opaque v7 pressure");
                Check(items["sensor:test.humidity"].Enabled && items["RowStart"].Enabled && items["Elapsed"].Enabled,
                    "standard and named fields");
                if (major == 7) return;
                Capture(tabs, Path.Combine(dir, language + "-defaults.png"));
                foreach (var key in new[] { "DoseComp", "GpsTime", "HeightGps", "GroundSpeed", "Pressure", "Provider" })
                    Check(items[key].Enabled, key);
                Check(items.Count == 21, "coordinates or uncertainties in menu");
                menu.CreateControl();
                menu.PerformLayout();
                Capture(menu, Path.Combine(dir, language + "-menu.png"));
                items["Pressure"].PerformClick();
                items["HeightGps"].PerformClick();
                Check(!items["GroundSpeed"].Enabled && items["Total"].Enabled && active.Count == 4, "four tracks");
                Doc.GetMethod("ToggleTrack", All).Invoke(doc, new object[] { "StudyWidth" });
                Check(active.Count == 4, "fifth track");
                items["Total"].PerformClick();
                Check(items["GpsTime"].Enabled, "free slot");
                items["GpsTime"].PerformClick();
                Wait();
                var xml = new System.Xml.Serialization.XmlSerializer(typeof(SpectrogramSettings));
                var config = GlobalConfigManager.GetInstance().GlobalConfig;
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
                Inspect(path, major, dir);
                Console.WriteLine("PASS ASWF " + major + " " + language);
            }
        }
    }
}
