using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Windows.Forms;
using BecquerelMonitor;

static partial class BoardProbe
{
    private sealed class Opener
    {
        public string Path;
        public object Link;
        public bool Answer = true;
        public int Count;

        public bool Open(string path, object link)
        {
            Path = path;
            Link = link;
            Count++;
            return Answer;
        }
    }

    static void Pump(Func<bool> done, string what)
    {
        var deadline = DateTime.UtcNow.AddSeconds(20);
        while (DateTime.UtcNow < deadline)
        {
            Application.DoEvents();
            Thread.Sleep(10);
            if (done()) return;
        }
        Check(false, what + " timed out");
    }

    static void Shot(Form form, string name)
    {
        Application.DoEvents();
        var size = form.Size;
        using (var bmp = new Bitmap(size.Width, size.Height))
        {
            form.DrawToBitmap(bmp, new Rectangle(Point.Empty, size));
            bmp.Save(Path.Combine(Dir, name), System.Drawing.Imaging.ImageFormat.Png);
        }
    }

    static bool IsIdle(Form form, object link)
    {
        if ((bool)Get(form, "busy")) return false;
        if (link != null)
        {
            var state = Get(link, "State");
            if (state != null && state.ToString() == "Refreshing") return false;
        }
        return true;
    }

    static Form MakeWindow(FakeBoard fake, Opener opener, Func<string> pathSource, List<string> savedMacs)
    {
        var host = New("BoardWaterfallHost");
        Set(host, "PcRecording", (Func<bool>)(() => fake.Recording));
        Set(host, "PcLimited", (Func<bool>)(() => false));
        Set(host, "SavePlace", (Action<AtomSpectraTcpDeviceConfig>)(cfg => savedMacs.Add(cfg.BoardMac)));
        Set(host, "ChooseFile", (Func<string, string>)(existing => pathSource()));
        var openType = typeof(Func<,,>).MakeGenericType(typeof(string), T("BoardWaterfallLink"), typeof(bool));
        var openDel = Delegate.CreateDelegate(openType, opener, typeof(Opener).GetMethod("Open"));
        Set(host, "OpenFile", openDel);
        var board = MakeBoard(fake);
        var form = (Form)New("BoardWaterfallForm", "Probe device", board, host);
        form.StartPosition = FormStartPosition.Manual;
        form.Location = new Point(-3000, -3000);
        return form;
    }

    static void ArchiveWindow(string culture)
    {
        using (var fake = new FakeBoard())
        {
            var bytes = Segment(13, 0, 4, channels: 8192);
            const string name = "WF_20261219_123456_S0000000013_012345AB_seg_0000000001.aswf";
            bool archiveEnabled = true;
            int archiveRequests = 0;
            fake.Http.Handler = path =>
            {
                if (path == "/api/system") return Json("{\"board_type\":\"another-board\",\"capabilities\":["
                    + (archiveEnabled ? "\"sd_archive\"" : "") + "]}");
                if (path.StartsWith("/api/storage?")) archiveRequests++;
                if (path == "/api/storage?action=segments&offset=0")
                    return Json("{\"ok\":true,\"state\":\"ready\",\"files\":[{\"name\":\"" + name + "\",\"bytes\":" + bytes.Length + ",\"active\":false}]}");
                if (path == "/api/storage?name=" + name) return new Reply { Body = bytes };
                return fake.Handle(path);
            };
            var identity = MakeBoard(fake);
            Check((bool)Call(identity, "Connect"), "learn sd6");
            string saved = fake.Mac;
            fake.Mac = "";
            Check(!(bool)Call(identity, "Connect") && Get(identity, "Client") == null, "sd6 needs identity");
            fake.Mac = saved;
            Check((bool)Call(identity, "Connect"), "sd6 identity restored");
            var opener = new Opener();
            using (var form = MakeWindow(fake, opener, () => Path.Combine(Dir, "sd-" + culture + ".aswf"), new List<string>()))
            {
                form.Show();
                var archive = (RadioButton)Get(form, "rbArchive");
                var fetch = (Button)Get(form, "btnFetch");
                Pump(() => IsIdle(form, null) && archive.Visible, "sd6 detected");
                Check(!fetch.Enabled, "empty Flash");
                archive.Checked = true;
                Check(fetch.Enabled, "SD-only fetch");
                Shot(form, "sd6-" + culture + ".png");
                fetch.PerformClick();
                Pump(() => opener.Count == 1 && IsIdle(form, opener.Link), "open SD archive");
                Check(Convert.ToInt64(Get(Get(opener.Link, "File"), "Rows")) == 4 && fake.Posts().Length == 0, "SD-only import");
                int previous = archiveRequests;
                archiveEnabled = false;
                var refresh = (System.Threading.Tasks.Task)Call(opener.Link, "RefreshAsync");
                Pump(() => refresh.IsCompleted, "refresh after capability removal");
                refresh.GetAwaiter().GetResult();
                Check(archiveRequests == previous && Get(Get(opener.Link, "Last"), "Warning") != null,
                    "no archive request after firmware change");
                ((IDisposable)opener.Link).Dispose();
                form.Close();
            }
        }
    }

    static void CheckWindow()
    {
        // an error in a handler must fail the probe, not open a dialog
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
        // DoEvents outside of Application.Run would remove the context
        WindowsFormsSynchronizationContext.AutoInstall = false;
        SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
        var asked = new List<string>();
        try
        {
            AppUi.Probe = (kind, text, caption) => { asked.Add(text); return true; };
            foreach (var culture in new[] { "en", "ru" })
            {
                Thread.CurrentThread.CurrentUICulture = CultureInfo.GetCultureInfo(culture);
                WindowCase(culture, asked);
                ArchiveWindow(culture);
            }
            MissingDeviceCalibration();
            CloseDuringFetch(asked);
            CheckReviewedWindow();
            CheckPanel(asked);
        }
        finally
        {
            AppUi.Probe = null;
        }
    }

    static void WindowCase(string culture, List<string> asked)
    {
        var fake = new FakeBoard();
        fake.Segments.Add(Segment(10, 0, 63));
        fake.Rows.Add(63);
        fake.Recording = true;

        var opener = new Opener();
        var savedMacs = new List<string>();
        string filePath = null;
        Func<string> pathSource = () =>
        {
            filePath = Path.Combine(Dir, "wf-" + culture + "-" + Guid.NewGuid().ToString("N") + ".aswf");
            return filePath;
        };

        var form = MakeWindow(fake, opener, pathSource, savedMacs);
        form.Show();

        try
        {
            var stateLabel = (Label)Get(form, "stateLabel");
            var btnStart = (Button)Get(form, "btnStart");
            var btnStop = (Button)Get(form, "btnStop");
            var btnFetch = (Button)Get(form, "btnFetch");
            var btnRefresh = (Button)Get(form, "btnRefresh");
            var chkAuto = (CheckBox)Get(form, "chkAuto");
            var periodBox = (NumericUpDown)Get(form, "periodBox");

            Pump(() => IsIdle(form, Get(form, "link")) && !string.IsNullOrEmpty(stateLabel.Text), "step 1 idle");
            Check(btnStop.Enabled, "btnStop enabled");
            Check(btnFetch.Enabled, "btnFetch enabled");
            Check(!btnStart.Enabled, "btnStart disabled");
            Check(!chkAuto.Enabled, "chkAuto not enabled");
            Check(savedMacs.Count >= 1, "SavePlace called");
            Check(savedMacs[0] == "AA:BB:CC:DD:EE:01", "MAC is AA:BB:CC:DD:EE:01");
            Shot(form, "window-" + culture + "-1.png");

            var askedBefore = asked.Count;
            btnFetch.PerformClick();
            Pump(() => opener.Count == 1 && IsIdle(form, Get(form, "link")), "step 2 fetch");
            Check(opener.Path == filePath, "opener path matches");
            Check(File.Exists(filePath), "file exists");
            Check(asked.Count == askedBefore + 1, "asked grew by one");
            Check(asked[asked.Count - 1].Contains("0.25"), "calibration text contains 0.25");
            Check(chkAuto.Enabled, "chkAuto enabled after fetch");
            Shot(form, "window-" + culture + "-2.png");
            using (var reader = Aswf.AswfReader.OpenLive(filePath))
            {
                Check(reader.RowCount == 63UL, "63 rows after fetch");
            }

            var link = Get(form, "link");
            chkAuto.Checked = true;
            Check((int)Get(link, "PeriodMinutes") == (int)periodBox.Value, "PeriodMinutes equals periodBox");
            fake.Segments.Add(Segment(10, 63, 7));
            fake.Rows.Add(7);
            btnRefresh.PerformClick();
            Pump(() =>
            {
                var l = Get(form, "link");
                if (l == null || Get(l, "State").ToString() != "Done") return false;
                using (var r = Aswf.AswfReader.OpenLive(filePath))
                    return r.RowCount == 70UL;
            }, "step 3 refresh done");
            Check(chkAuto.Checked, "chkAuto still checked");

            fake.Calibration = "[2,0.5]";
            fake.Segments.Add(Segment(10, 70, 5));
            fake.Rows.Add(5);
            btnRefresh.PerformClick();
            Pump(() =>
            {
                var l = Get(form, "link");
                return l != null && Get(l, "State").ToString() == "CalibrationChanged";
            }, "step 4 calibration changed");
            using (var reader = Aswf.AswfReader.OpenLive(filePath))
            {
                Check(reader.RowCount == 70UL, "still 70 rows after calibration");
            }
            Check((int)Get(link, "PeriodMinutes") == 0, "PeriodMinutes is 0");
            Check(!chkAuto.Checked, "chkAuto unchecked after calibration");

            form.Close();
            Check(!form.IsDisposed, "form not disposed after Close");
            Check(!form.Visible, "form not visible after Close");
            Call(form, "Release", link);
            Check(form.IsDisposed, "form disposed after Release");
            Call(link, "Dispose");
            Call(link, "Dispose");

            Check(fake.Posts().Length == 0, "no posts recorded");
        }
        finally
        {
            if (!form.IsDisposed) form.Dispose();
            fake.Dispose();
        }
    }

    static void MissingDeviceCalibration()
    {
        using (var fake = new FakeBoard())
        {
            fake.Http.Handler = path => path == "/api/device"
                ? Json("{\"valid\":true,\"serial\":\"SN1\",\"calib_set\":false,\"mac\":\"" + fake.Mac + "\"}")
                : fake.Handle(path);
            fake.Segments.Add(Segment(1, 0, 2));
            fake.Segments.Add(Segment(2, 0, 2, cal: "9,0.5"));
            fake.Rows.AddRange(new[] { 2, 2 });
            var opener = new Opener();
            string target = Path.Combine(Dir, "scale-" + Guid.NewGuid().ToString("N") + ".aswf");
            using (var form = MakeWindow(fake, opener, () => target, new List<string>()))
            {
                form.Show();
                var fetch = (Button)Get(form, "btnFetch");
                Pump(() => IsIdle(form, null) && fetch.Enabled, "scale: load");
                fetch.PerformClick();
                Pump(() => opener.Count == 1 && IsIdle(form, opener.Link), "scale: download");
                using ((IDisposable)opener.Link)
                using (var reader = Aswf.AswfReader.OpenLive(target))
                {
                    Check(reader.RowCount == 2, "scale: only compatible rows");
                    var rejected = (List<string>)Get(Get(opener.Link, "Last"), "Rejected");
                    Check(rejected.Count == 1 && File.Exists(Path.Combine(Dir, rejected[0])), "scale: saved separately");
                    Check(((Label)Get(form, "resultLabel")).Text.Contains(rejected[0]), "scale: file name shown");
                    Shot(form, "scale-rejected.png");
                }
            }
        }
    }

    static void CloseDuringFetch(List<string> asked)
    {
        var fake = new FakeBoard();
        fake.Segments.Add(Segment(10, 0, 63));
        fake.Rows.Add(63);
        fake.Recording = true;

        var opener = new Opener();
        var savedMacs = new List<string>();
        string filePath = null;
        Func<string> pathSource = () =>
        {
            filePath = Path.Combine(Dir, "wf-close-" + Guid.NewGuid().ToString("N") + ".aswf");
            return filePath;
        };

        var form = MakeWindow(fake, opener, pathSource, savedMacs);
        form.Show();

        try
        {
            Pump(() => IsIdle(form, Get(form, "link")), "close during fetch idle");
            var btnFetch = (Button)Get(form, "btnFetch");
            int before = asked.Count;
            btnFetch.PerformClick();
            form.Dispose();

            var deadline = DateTime.UtcNow.AddSeconds(1);
            while (DateTime.UtcNow < deadline)
            {
                Application.DoEvents();
                Thread.Sleep(10);
            }

            Check(opener.Count == 0, "opener not called");
            Check(asked.Count == before, "a closed window asks nothing");
        }
        finally
        {
            if (!form.IsDisposed) form.Dispose();
            fake.Dispose();
        }
    }
}
