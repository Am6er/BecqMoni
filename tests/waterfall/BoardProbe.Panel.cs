using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Forms;
using BecquerelMonitor;

static partial class BoardProbe
{
    // Verify the embedded board panel: show, fetch, tab-switch, PC/board toggle, start.
    static void CheckPanel(List<string> asked)
    {
        using (var fake = new FakeBoard())
        {
            // One 63-row segment at 10 s
            fake.Interval = 10;
            fake.Segments.Add(Segment(10, 0, 63));
            fake.Rows.Add(63);

            // REST transport config + device profile
            var config = fake.Config();
            config.Transport = AtomSpectraTransport.Rest;
            var profile = new DeviceConfigInfo
            {
                Name = "Panel board",
                Guid = Guid.NewGuid().ToString(),
                DeviceType = "AtomSpectraTCP",
                InputDeviceConfig = config
            };

            var manager = DeviceConfigManager.GetInstance();

            using (var main = new MainForm(new string[0]))
            {
                // Off-screen 1500x1000 window
                main.StartPosition = FormStartPosition.Manual;
                main.Location = new Point(-4000, -4000);
                main.Size = new Size(1500, 1000);
                main.Show();
                Application.DoEvents();

                try
                {
                    // Register profile so the UI can resolve it
                    manager.DeviceConfigList.Add(profile);
                    manager.DeviceConfigMap[profile.Guid] = profile;

                    // Create a new spectrogram and attach the panel
                    Call(main, "CreateSpectrogram");
                    Application.DoEvents();

                    var panel = (Control)Get(main, "dcControlPanel");
                    object tab = Get(main, "ActiveWaterfall");
                    object data = Get(Get(tab, "Acquisition"), "ActiveResultData");
                    Set(data, "DeviceConfig", profile);
                    Call(panel, "ShowDocumentStatus");

                    // Board embedded and ready
                    var board = (Form)Get(panel, "boardEmbedded");
                    Check(board != null && board.Parent == panel, "panel: board shown");
                    Pump(() => IsIdle(board, Get(board, "link")) && ((Button)Get(board, "btnFetch")).Enabled, "panel state");
                    PanelShot(panel, "panel-1.png");

                    // Interval matches segment; PC group hidden
                    var interval = (NumericUpDown)Get(panel, "waterfallRecordInterval");
                    Check(interval.Value == 10, "panel: board interval");
                    Check(!((Control)Get(panel, "groupBox1")).Visible, "panel: PC block hidden");

                    // Pick a file path, then fetch
                    string path = Path.Combine(Dir, "panel-" + Guid.NewGuid().ToString("N") + ".aswf");
                    Set(Get(Get(data, "MeasurementController"), "Waterfall"), "FilePath", path);
                    ((Button)Get(board, "btnFetch")).PerformClick();
                    Pump(() => !ReferenceEquals(Get(main, "ActiveWaterfall"), tab) && IsIdle(board, Get(board, "link")), "panel fetch");

                    // Verify file, same board on new tab, no source row, link present
                    Check(File.Exists(path), "panel: file of the field");
                    Check(ReferenceEquals(Get(panel, "boardEmbedded"), board), "panel: same board on the new tab");
                    Check(!((Control)Get(panel, "boardSourceRow")).Visible, "panel: no choice on a downloaded tab");
                    Check(Get(board, "link") != null, "panel: link of the tab");
                    PanelShot(panel, "panel-2.png");

                    // Back to first tab; link released
                    ((Form)tab).Activate();
                    Application.DoEvents();
                    Call(panel, "ShowDocumentStatus");
                    Check(Get(board, "link") == null, "panel: link let go");

                    // Switch to PC source; board gone, PC block visible
                    ((RadioButton)Get(panel, "boardSourcePc")).PerformClick();
                    Check(Get(panel, "boardEmbedded") == null && ((Control)Get(panel, "groupBox1")).Visible, "panel: PC block back");
                    PanelShot(panel, "panel-3.png");

                    // Switch back to board; refresh and confirm idle + start enabled
                    ((RadioButton)Get(panel, "boardSourceBoard")).PerformClick();
                    fake.Recording = false;
                    ((Button)Get(board, "btnRefresh")).PerformClick();
                    Pump(() => IsIdle(board, null) && ((Button)Get(board, "btnStart")).Enabled, "panel idle board");
                    Check(interval.Enabled, "panel: interval enabled");

                    // Bump interval to 30, start recording, verify it propagated
                    interval.Value = 30;
                    fake.ConfigValue = 30;
                    ((Button)Get(board, "btnStart")).PerformClick();
                    Pump(() => fake.Recording && IsIdle(board, null), "panel start");
                    Check(fake.Interval == 30, "panel: interval sent");
                }
                finally
                {
                    // Remove profile from manager
                    manager.DeviceConfigList.Remove(profile);
                    manager.DeviceConfigMap.Remove(profile.Guid);
                }
            }
        }
    }

    // Snapshot the panel to a PNG in Dir.
    static void PanelShot(Control main, string name)
    {
        Application.DoEvents();
        using (var bmp = new Bitmap(main.Width, main.Height))
        {
            main.DrawToBitmap(bmp, new Rectangle(0, 0, main.Width, main.Height));
            bmp.Save(Path.Combine(Dir, name)); // extension .png infers format
        }
    }
}
