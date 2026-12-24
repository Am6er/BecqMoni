using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows.Forms;
using BecquerelMonitor;
using BecquerelMonitor.Properties;

// Opt-in STA check. The launcher creates a fresh portable build with its own config.
static class WindowChecks
{
    sealed class HiddenForm : MainForm
    {
        public HiddenForm() : base(new string[0]) { }
        protected override bool ShowWithoutActivation => true;
    }

    const BindingFlags Flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
    static object Field(object owner, string name)
    {
        return (owner is MainForm ? typeof(MainForm) : owner.GetType()).GetField(name, Flags).GetValue(owner);
    }
    static void Check(bool ok, string error)
    {
        if (!ok) throw new InvalidOperationException(error);
    }

    static void CheckBleStatus(MainForm form, ResultData data, ToolStripStatusLabel label,
        Type type, InputDeviceConfig config)
    {
        // Register an inert instance for the status lookup only. Constructors start BLE threads.
        var inert = System.Runtime.Serialization.FormatterServices.GetUninitializedObject(type);
        const BindingFlags statics = BindingFlags.Static | BindingFlags.NonPublic;
        var instances = (System.Collections.IList)type.GetField("instances", statics).GetValue(null);
        var gate = type.GetField("instancesLock", statics).GetValue(null);
        var oldConfig = data.DeviceConfig;
        var oldFeature = data.DetectorFeature;
        string id = Guid.NewGuid().ToString();
        type.GetField("guid", Flags).SetValue(inert, id);
        lock (gate) instances.Add(inert);
        try
        {
            data.DeviceConfig = new DeviceConfigInfo { Guid = id, InputDeviceConfig = config };
            data.DetectorFeature = "replay";
            type.GetMethod("setFailure", Flags).Invoke(inert, new object[] { Resources.ERRBleSnapshot });
            form.ShowDetectorFeature();
            Check(label.Text.Contains(Resources.ERRBleSnapshot), "BLE refusal missing " + type.Name);
            type.GetMethod("setFailure", Flags).Invoke(inert, new object[] { Resources.ERRBleClearInterrupted });
            form.ShowDetectorFeature();
            Check(label.Text.Contains(Resources.ERRBleClearInterrupted) && !label.Text.Contains(Resources.ERRBleSnapshot),
                "BLE interrupted Clear missing " + type.Name);
            type.GetMethod("clearFailure", Flags).Invoke(inert, null);
            form.ShowDetectorFeature();
            Check(label.Text.Contains("replay") && !label.Text.Contains(Resources.ERRBleSnapshot), "BLE recovery " + type.Name);
        }
        finally
        {
            lock (gate) instances.Remove(inert);
            data.DeviceConfig = oldConfig;
            data.DetectorFeature = oldFeature;
        }
    }

    sealed class ExitVcp : AtomSpectraDeviceController
    {
        internal AtomSpectraVCPIn Input;
        internal bool StoppedWithPort;
        public override void StopMeasurement(ResultData data)
        {
            StoppedWithPort = ReferenceEquals(Input, AtomSpectraVCPIn.tryGetInstance(data.DeviceConfig.Guid));
            data.ResultDataStatus.Recording = false;
        }
    }

    static void CheckVcpExit(MainForm form)
    {
        using (var first = new DocEnergySpectrum("first.xml"))
        using (var second = new DocEnergySpectrum("second.xml"))
        using (var a = new ExitVcp())
        using (var b = new ExitVcp())
        {
            Action<DocEnergySpectrum, ExitVcp> start = (doc, controller) =>
            {
                var data = new ResultData();
                data.DeviceConfig.Guid = Guid.NewGuid().ToString();
                doc.ResultDataFile = new ResultDataFile();
                doc.ResultDataFile.ResultDataList.Add(data);
                data.MeasurementController = new MeasurementController(doc, data) { DeviceController = controller };
                data.ResultDataStatus.Recording = true;
                controller.Input = AtomSpectraVCPIn.getInstance(data.DeviceConfig.Guid); // no COM port
            };
            start(first, a);
            start(second, b);
            form.StopDevicesForExit(new[] { first, second });
            Check(a.StoppedWithPort && b.StoppedWithPort && AtomSpectraVCPIn.tryGetInstance(a.Input.GUID) == null &&
                AtomSpectraVCPIn.tryGetInstance(b.Input.GUID) == null, "global VCP teardown preceded second Stop");
        }
    }

    // A silent transport forces the full command timeout without using a socket.
    // The timer must be dispatched inside the wait, while Stop still owns the session.
    static void CheckTcpStop(bool reconnect)
    {
        using (var s = new AtomSpectraTcpSession("offline", 1, 1000, 1000, null))
        using (var source = new AtomSpectraTcpAcquisition(null, 1000, 1000, "offline"))
        using (var controller = new AtomSpectraTcpDeviceController())
        using (var timer = new Timer { Interval = 30 })
        {
            var data = new ResultData();
            data.ResultDataStatus.Recording = true;
            source.GetType().GetField("isConnected", Flags).SetValue(source, !reconnect);
            using (var finish = new System.Threading.ManualResetEventSlim())
            {
                var reader = new System.Threading.Thread(() => finish.Wait(8000)) { IsBackground = true };
                if (reconnect)
                {
                    source.GetType().GetField("thread", Flags).SetValue(source, reader);
                    reader.Start();
                }
                try
                {
                    s.GetType().GetField("acquisition", Flags).SetValue(s, source);
                    controller.GetType().GetField("session", Flags).SetValue(controller, s);
                    bool nested = false;
                    timer.Tick += (sender, e) =>
                    {
                        if (!controller.StopInProgress || !Application.OpenForms.Cast<Form>()
                            .Any(f => f.Visible && f.Text == Resources.AtomSpectraRestWait)) return;
                        timer.Stop();
                        controller.StopMeasurement(data, false);
                        nested = controller.StopInProgress && data.ResultDataStatus.Recording;
                    };
                    timer.Start();
                    controller.StopMeasurement(data, false);
                    timer.Stop();
                    Check(nested && s.StopUnanswered == !reconnect && !controller.StopInProgress &&
                        !data.ResultDataStatus.Recording && Field(s, "acquisition") == null,
                        "TCP timeout blocked UI or allowed nested Stop");
                    Application.DoEvents();
                }
                finally
                {
                    finish.Set();
                    if (reconnect) Check(reader.Join(2000), "TCP mock reader stuck");
                }
            }
            if (reconnect)
            {
                object[] args = { false };
                s.GetType().GetMethod("TakeOrphans", Flags).Invoke(s, args);
                Check((bool)args[0], "no deferred TCP stop after timeout");
            }
            Console.WriteLine("Window: TCP " + (reconnect ? "deferred" : "unanswered") + " Stop, timer and nested Stop OK");
        }
    }

    internal static int Run()
    {
        var package = new Package();
        var dir = new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory);
        Check(package.IsStandAlone && new DirectoryInfo(package.UserDirectory).FullName.TrimEnd('\\')
            .Equals(dir.FullName.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)
            && File.Exists(Path.Combine(dir.FullName, ".t271-window-copy"))
            && File.Exists(Path.Combine(dir.FullName, "config", "BecquerelMonitor.xml")), "portable copy required");
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
        Application.EnableVisualStyles();
        AppUi.Probe = (kind, message, caption) => { Console.WriteLine(kind + " " + message); return false; };
        using (var form = new HiddenForm())
        {
            form.StartPosition = FormStartPosition.Manual;
            form.ShowInTaskbar = false;
            form.Opacity = 0;
            form.Show();
            Application.DoEvents();
            ((Timer)Field(form, "timer")).Stop();
            form.WindowState = FormWindowState.Normal;
            form.Bounds = new Rectangle(-6000, -4000, 1400, 900);
            if (form.ActiveDocument == null)
                Check((bool)typeof(MainForm).GetMethod("CreateDocument", Flags).Invoke(form, null), "document creation");
            Application.DoEvents();
            VcpRiskTests.VerifyAttachedPreset();
            Console.WriteLine("Window: VCP attached preset uses the last queued snapshot OK");
            CheckTcpStop(false);
            CheckTcpStop(true);
            var doc = form.ActiveDocument;
            var data = doc.ActiveResultData;
            var status = data.ResultDataStatus;
            var menu = (ToolStripMenuItem)Field(form, "CombineSpectrasToolStripMenuItem");
            var refresh = typeof(MainForm).GetMethod("fileFToolStripMenuItem_DropDownOpening", Flags);
            var update = typeof(MainForm).GetMethod("ShowAtomSpectraPortState", Flags);
            var label = (ToolStripStatusLabel)Field(form, "toolStripStatusLabel2");
            CheckBleStatus(form, data, label, typeof(RadiaCodeIn), new RadiaCodeDeviceConfig());
            CheckBleStatus(form, data, label, typeof(ObsidianIn), new ObsidianDeviceConfig());
            Console.WriteLine("Window: RadiaCode and Obsidian refusal/recovery OK");
            var config = data.DeviceConfig;
            string key = Guid.NewGuid().ToString();
            using (var reader = AtomSpectraVCPIn.getInstance(key))
            {
                try
                {
                    data.DeviceConfig = new DeviceConfigInfo { Guid = key,
                        InputDeviceConfig = new AtomSpectraDeviceConfig { ComPortName = "TEST" } };
                    status.Recording = true;
                    refresh.Invoke(form, new object[] { null, EventArgs.Empty });
                    Check(!menu.Enabled, "Combine enabled during recording");
                    // Only the status is injected. No port is selected on the reader.
                    var rejected = typeof(AtomSpectraVCPIn).GetField("snapshotRejected", Flags);
                    rejected.SetValue(reader, true);
                    update.Invoke(form, new object[] { data });
                    Check(label.Text == string.Format(Resources.ERRAtomSpectraSnapshot, "TEST"), "snapshot warning");
                    Console.WriteLine("VCP warning: " + label.Text);
                    reader.OnReadFailure(new IOException("test disconnect"));
                    update.Invoke(form, new object[] { data });
                    Check(label.Text == string.Format(Resources.ERRAtomSpectraPortLost, "TEST"), "port priority");
                    reader.OnPortOpened();
                    rejected.SetValue(reader, false);
                    update.Invoke(form, new object[] { data });
                    Check(!label.Text.Contains("TEST"), "stale port warning");
                }
                finally
                {
                    status.Recording = false;
                    data.DeviceConfig = config;
                }
            }
            refresh.Invoke(form, new object[] { null, EventArgs.Empty });
            Check(menu.Enabled, "Combine disabled after stop");
            var view = doc.EnergySpectrumView;
            var sp = data.EnergySpectrum;
            int n = sp.NumberOfChannels;
            Check(n >= 2 && sp.Spectrum.All(v => v == 0), "need an empty synthetic document");
            sp.EnergyCalibration = new PolynomialEnergyCalibration { Coefficients = new[] { 0.5, 2.0 } };
            var bg = new EnergySpectrum(1, n * 2) {
                EnergyCalibration = new PolynomialEnergyCalibration { Coefficients = new[] { 0.0, 1.0 } },
                MeasurementTime = 10, LiveTime = 10
            };
            bg.Spectrum[0] = int.MaxValue;
            bg.Spectrum[1] = 1;
            data.BackgroundEnergySpectrum = bg;
            view.BackgroundMode = BackgroundMode.Visible;
            view.PrepareViewData();
            Check((string)Field(view, "backgroundCalibrationRefusal") == Resources.ERRChannelLimit &&
                Field(view, "backgroundEnergySpectrum") == null, "view did not refuse overflowing background");
            view.Refresh();
            bg.Spectrum[0] = 11;
            view.PrepareViewData();
            Check(Field(view, "backgroundCalibrationRefusal") == null &&
                ((EnergySpectrum)Field(view, "backgroundEnergySpectrum")).Spectrum[0] == 12, "background retry in view");
            // Exercise the real spectrum view and status bar on a synthetic document.
            var bad = new EnergySpectrum(1, n)
            {
                EnergyCalibration = sp.EnergyCalibration.Clone(),
                MeasurementTime = 10, TotalPulseCount = 1000, ValidPulseCount = 1000
            };
            bad.Spectrum[1] = 1000;
            bad.SetCalculatedLiveTime(10, 0.02);
            var high = new EnergySpectrum(1, n)
            {
                MeasurementTime = 10, TotalPulseCount = 1000, ValidPulseCount = 1000
            };
            high.SetCalculatedLiveTime(10, 0.005, 0.4);
            Check(!high.HasUnreliableLiveTime && high.EffectiveLiveTime == 5,
                "high dead time must remain usable");
            var warningMethod = typeof(EnergySpectrumView).GetMethod("LiveTimeWarning",
                BindingFlags.Static | BindingFlags.NonPublic);
            string highWarning = (string)warningMethod.Invoke(null, new object[] { high });
            Check(highWarning != null && highWarning.Contains("50.0"), "high dead-time peak warning");
            string history = (string)warningMethod.Invoke(null, new object[] { bad });
            Check(history.Contains(Resources.LiveTimeUnreliable) && history.Contains("10.00"),
                "overload history missing");

            try
            {
                data.BackgroundEnergySpectrum = null;
                data.EnergySpectrum = bad;
                Check(bad.HasUnreliableLiveTime && bad.EffectiveLiveTime == 0, "saturated test input");
                view.PrepareViewData();
                Check(((string)typeof(EnergySpectrumView).GetProperty("LiveTimeRefusal", Flags).GetValue(view))
                    .Contains(Resources.LiveTimeUnreliable), "live-time warning missing");
                typeof(EnergySpectrumView).GetMethod("EnsureSelectionAnalytics", Flags).Invoke(view, null);
                object selection = Field(view, "selectionAnalytics");
                Check(!(bool)selection.GetType().GetProperty("HasSelection").GetValue(selection), "stale selection");
                using (var image = new Bitmap(Math.Max(1, view.Width), Math.Max(1, view.Height)))
                {
                    view.DrawToBitmap(image, new Rectangle(0, 0, image.Width, image.Height));
                    bool warningPainted = false;
                    for (int y = 0; y < Math.Min(28, image.Height) && !warningPainted; y++)
                        for (int x = 0; x < image.Width && !warningPainted; x++)
                        {
                            Color pixel = image.GetPixel(x, y);
                            warningPainted = pixel.R > 90 && pixel.R > pixel.G * 1.5 && pixel.R > pixel.B * 1.5;
                        }
                    Check(warningPainted, "warning was not painted");
                }
                form.ShowDoseRate();
                var doseLabel = (ToolStripStatusLabel)Field(form, "toolStripStatusLabel3");
                Check(doseLabel.Text.Contains(Resources.LiveTimeUnavailable), "dose not refused");
                data.EnergySpectrum = sp;
                data.BackgroundEnergySpectrum = bad;
                view.PrepareViewData();
                Check(((string)typeof(EnergySpectrumView).GetProperty("LiveTimeRefusal", Flags).GetValue(view))
                    .Contains(Resources.LiveTimeBackgroundUnreliable), "unreliable background accepted");
                view.BackgroundMode = BackgroundMode.Invisible;
                view.PrepareViewData();
                Check(view.LiveTimeRefusal == null && !view.CanCompareExposure(new ResultData { EnergySpectrum = bad }),
                    "hidden background or comparison");
                view.BackgroundMode = BackgroundMode.Substract;
                Check(!view.CanCompareExposure(new ResultData { EnergySpectrum = sp, BackgroundEnergySpectrum = bad }),
                    "comparison background accepted");
                data.BackgroundEnergySpectrum = bg;
                view.BackgroundMode = BackgroundMode.Visible;
                view.PrepareViewData();
                Check(typeof(EnergySpectrumView).GetProperty("LiveTimeRefusal", Flags).GetValue(view) == null,
                    "live-time warning persisted after recovery");
                form.ShowDoseRate();
                Check(!doseLabel.Text.Contains(Resources.LiveTimeUnavailable), "stale dose refusal");
            }
            finally
            {
                data.EnergySpectrum = sp;
                data.BackgroundEnergySpectrum = bg;
            }
            Console.WriteLine("Window: live-time refusal, background and recovery OK");
            Console.WriteLine("Window: menu, recovery, warning priority, background refusal and retry OK");
            GlobalConfigManager.GetInstance().GlobalConfig.SoundConfig.MeasurementCompletion = "";
            DeviceRiskTests.VerifyPresetSave(Path.Combine(dir.FullName, "preset-final.xml"));
            Console.WriteLine("Window: close pending preset, last poll and XML replay OK");
            CheckVcpExit(form);
            Console.WriteLine("Window: two VCP documents stopped before port shutdown OK");
        }
        return 0;
    }
}
