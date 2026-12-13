using System;
using System.Linq;
using System.Windows.Forms;
using System.Runtime.InteropServices;
using BecquerelMonitor;

// Compile against the standalone Debug build and WeifenLuo.WinFormsUI.Docking.dll.
// Run beside the exe with a copy of the default config and EN-US / RU-RU layouts.
// Preprocess WM_KEYDOWN on the real controls without sending input to other apps.
public sealed class MeasurementKeysProbe : DeviceController
{
    int starts;
    public override bool StartMeasurement(ResultData d) { starts++; return d.ResultDataStatus.Recording = true; }
    public override void StopMeasurement(ResultData d) => d.ResultDataStatus.Recording = false;
    public override bool AttachToDevice(ResultData d) => StartMeasurement(d);
    public override void DetachFromDevice(ResultData d) => StopMeasurement(d);
    public override void ClearMeasurementResult(ResultData d) { }
    [DllImport("user32.dll")] static extern bool SetKeyboardState(byte[] state);
    [DllImport("user32.dll")] static extern bool GetKeyboardState(byte[] state);

    static PreProcessControlState Press(Control target, Keys key)
    {
        var old = new byte[256];
        if (!GetKeyboardState(old)) throw new Exception("GetKeyboardState");
        try
        {
            var state = new byte[256];
            state[(int)Keys.ControlKey] = state[(int)key] = 128;
            if (!SetKeyboardState(state)) throw new Exception("SetKeyboardState");
            var msg = Message.Create(target.Handle, 0x100, (IntPtr)key, (IntPtr)1);
            return target.PreProcessControlMessage(ref msg);
        }
        finally { SetKeyboardState(old); }
    }

    [STAThread] public static int Main()
    {
        try
        {
            Application.EnableVisualStyles();
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
            if (!Package.GetInstance().IsStandAlone) throw new Exception("Standalone copy required");
            using (var form = new MainForm(new string[0]))
            {
                form.Show();
                Application.DoEvents();
                ToolStripMenuItem Item(string name) => (ToolStripMenuItem)form.MainMenuStrip.Items.Find(name, true).Single();
                var menu = Item("spectrumSToolStripMenuItem");
                void OpenMenu() { menu.ShowDropDown(); menu.HideDropDown(); }
                if (form.ActiveDocument != null) throw new Exception("Expected empty workspace");
                OpenMenu();
                Item("newSpectrumNToolStripMenuItem").PerformClick();
                Application.DoEvents();
                var doc = form.ActiveDocument;
                var data = doc.ActiveResultData;
                var fake = new MeasurementKeysProbe();
                const string id = "MeasurementKeysProbe";
                DeviceType.DeviceTypeMap[id] = new DeviceType { Id = id, DeviceControllerType = typeof(MeasurementKeysProbe) };
                data.DeviceConfig.DeviceType = id;
                data.MeasurementController.DeviceController = fake;
                var graph = doc.EnergySpectrumView;
                var editor = form.ControlPanel.Controls.Find("realTimeLimitTextBox", true).Single();
                void Check(int count, bool recording, string name)
                {
                    if (fake.starts != count || data.ResultDataStatus.Recording != recording)
                        throw new Exception(name + " starts=" + fake.starts + " recording=" + data.ResultDataStatus.Recording);
                    Console.WriteLine("PASS " + name);
                }

                var langs = InputLanguage.InstalledInputLanguages.Cast<InputLanguage>().ToArray();
                InputLanguage.CurrentInputLanguage = langs.First(l => l.Culture.Name == "en-US");
                graph.Focus();
                Press(graph, Keys.V);
                Check(0, false, "English Ctrl+V");
                Press(graph, Keys.M);
                Check(1, true, "Ctrl+M after opening menu without a document");
                Press(graph, Keys.M);
                Check(1, true, "no second start");
                Press(graph, Keys.P);
                Check(1, false, "Ctrl+P without reopening menu");
                Press(graph, Keys.M);
                Check(2, true, "restart");
                OpenMenu();
                form.ControlPanel.StopMeasurement();
                InputLanguage.CurrentInputLanguage = langs.First(l => l.Culture.Name == "ru-RU");
                editor.Focus();
                var paste = Press(editor, Keys.V);
                Check(2, false, "Russian Ctrl+V in preset editor");
                if (paste == PreProcessControlState.MessageProcessed) throw new Exception("Paste swallowed");
                graph.Focus();
                Press(graph, Keys.V);
                Check(3, true, "Russian Ctrl+V after stop from panel");
                Press(graph, Keys.V);
                Check(3, true, "no second start in Russian");
                Press(graph, Keys.P);
                Check(3, false, "stop in Russian");
                Press(graph, Keys.M);
                Check(4, true, "physical Ctrl+M in Russian");
                Press(graph, Keys.P);
                Check(4, false, "stop after physical Ctrl+M");
                var devices = form.ControlPanel.Controls.Find("devConfigComboBox", true).Single();
                devices.Focus();
                Press(devices, Keys.V);
                Check(5, true, "Russian Ctrl+V after selecting a device in a read-only list");
                Press(graph, Keys.P);
                Check(5, false, "final stop");
                return 0;
            }
        }
        catch (Exception e) { Console.Error.WriteLine(e); return 1; }
    }
}
