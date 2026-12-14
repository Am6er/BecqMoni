// Run beside a private standalone build with its own config and layout.
// Use the real MDI windows and message boxes, without a ClickOnce deployment.
using System;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;
using BecquerelMonitor;
using BecquerelMonitor.Properties;

internal static class UpdateRestartProbe
{
    const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;
    [DllImport("user32.dll")] static extern IntPtr GetActiveWindow();
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern int GetDlgItemText(IntPtr dialog, int id, StringBuilder text, int length);
    [DllImport("user32.dll")] static extern bool PostMessage(IntPtr hwnd, int message, IntPtr w, IntPtr l);

    static void Check(bool ok, string detail)
    {
        if (!ok) throw new InvalidOperationException(detail);
    }

    // Only answer a dialog on this UI thread, with the expected localized text.
    static void Answer(string expected, DialogResult response)
    {
        var timer = new Timer { Interval = 100 };
        timer.Tick += (s, e) =>
        {
            var dialog = GetActiveWindow();
            var text = new StringBuilder(1024);
            GetDlgItemText(dialog, 65535, text, text.Capacity);
            if (text.ToString().Replace("\r", "") != expected.Replace("\r", "")) return;
            timer.Dispose();
            const int WM_CLOSE = 0x10, WM_COMMAND = 0x111;
            PostMessage(dialog, response == DialogResult.None ? WM_CLOSE : WM_COMMAND,
                (IntPtr)(int)response, IntPtr.Zero);
        };
        timer.Start();
    }

    static void Exercise(MainForm form)
    {
        var type = typeof(MainForm);
        var install = type.GetMethod("InstallUpdate", Hidden);
        bool Requested() => (bool)type.GetProperty("RestartAfterUpdate", Hidden).GetValue(form);
        void Update(bool result) => install.Invoke(form, new object[] { new Func<bool>(() => result) });

        type.GetMethod("newSpectrumNToolStripMenuItem_Click", Hidden).Invoke(form, new object[] { null, EventArgs.Empty });
        var spectrum = form.ActiveDocument;
        spectrum.Dirty = true;
        type.GetMethod("CreateSpectrogram", Hidden).Invoke(form, null);
        var waterfall = type.GetProperty("ActiveWaterfall", Hidden).GetValue(form);
        Check(waterfall != null, "No active spectrogram");

        Answer(string.Format(Resources.MSGNoNewVersion, Package.GetInstance().PackageVersion), DialogResult.None);
        Update(false);
        Check(!Requested() && !form.IsDisposed, "Restart after unsuccessful update");

        Answer(Resources.MSGRestartNeeded, DialogResult.Cancel);
        Update(true);
        Check(!Requested() && !form.IsDisposed, "Restart after Cancel");

        Answer(Resources.MSGRestartNeeded, DialogResult.OK);
        Answer(string.Format(Resources.MSGFileOverwriteConfirmation, Path.GetFileName(spectrum.Filename)), DialogResult.Cancel);
        Update(true);
        Check(!Requested() && !MainForm.ApplicationClosing && !spectrum.IsDisposed && spectrum.Dirty &&
            type.GetProperty("ActiveWaterfall", Hidden).GetValue(form) == waterfall, "Cancelled exit lost state");

        Answer(Resources.MSGRestartNeeded, DialogResult.OK);
        Answer(string.Format(Resources.MSGFileOverwriteConfirmation, Path.GetFileName(spectrum.Filename)), DialogResult.No);
        Update(true);
        Check(Requested() && form.IsDisposed, "A completed close must request a restart");
    }

    [STAThread]
    static void Main()
    {
        Check(Package.GetInstance().IsStandAlone && File.Exists(Path.Combine(Package.GetInstance().Config,
            "BecquerelMonitor.xml")), "Expected a private standalone build");
        using (var timeout = new System.Threading.Timer(_ => Environment.Exit(2), null, 30000, -1))
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
            var form = new MainForm(new string[0]);
            bool completed = false;
            form.Shown += (s, e) => form.BeginInvoke((Action)(() =>
            {
                Exercise(form);
                completed = true;
            }));
            Application.Run(form);
            Check(completed, "The form closed before the checks completed");
            Check(Application.OpenForms.Count == 0, "Windows remain after Application.Run");
            Console.WriteLine("PASS: no update, postpone, cancel save, confirm restart");
        }
    }
}
