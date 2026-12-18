using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Forms;

namespace BecquerelMonitor
{
    public partial class MainForm
    {
        private readonly Dictionary<string, BoardWaterfallForm> boardWindows
            = new Dictionary<string, BoardWaterfallForm>();
        private readonly Dictionary<DocWaterfall, BoardWaterfallLink> boardLinks
            = new Dictionary<DocWaterfall, BoardWaterfallLink>();

        private BoardWaterfallHost CreateBoardWaterfallHost(string guid, BoardWaterfallBoard board, Func<BoardWaterfallForm> getWindow)
        {
            // Baseline address; SavePlace refuses to overwrite a user-edited address
            AtomSpectraTcpDeviceConfig baseline = null;
            board.Source = () =>
            {
                if (!DeviceConfigManager.GetInstance().DeviceConfigMap.TryGetValue(guid, out var saved)
                    || !(saved.InputDeviceConfig is AtomSpectraTcpDeviceConfig tcp)) return null;
                baseline = (AtomSpectraTcpDeviceConfig)tcp.Clone();
                return (AtomSpectraTcpDeviceConfig)tcp.Clone();
            };

            var host = new BoardWaterfallHost();

            host.PcRecording = () =>
            {
                foreach (var doc in MeasurementDocuments)
                {
                    var ard = doc != null ? doc.ActiveResultData : null;
                    if (ard != null && ard.DeviceConfig != null
                        && ard.DeviceConfig.Guid == guid && ard.ResultDataStatus.Recording)
                        return true;
                }
                return false;
            };

            host.PcLimited = () =>
            {
                foreach (var doc in MeasurementDocuments)
                {
                    var ard = doc != null ? doc.ActiveResultData : null;
                    if (ard != null && ard.DeviceConfig != null
                        && ard.DeviceConfig.Guid == guid && ard.ResultDataStatus.Recording
                        && ard.DeviceConfig.InputDeviceConfig is AtomSpectraTcpDeviceConfig tcp
                        && tcp.Transport == AtomSpectraTransport.Rest && tcp.RestLimitSeconds > 0)   // the limit this PC gave the board
                        return true;
                }
                return false;
            };

            host.SavePlace = (found) =>
            {
                var m = DeviceConfigManager.GetInstance();
                if (!m.DeviceConfigMap.TryGetValue(guid, out var profile) || profile == null) return;
                var tcp = profile.InputDeviceConfig as AtomSpectraTcpDeviceConfig;
                if (tcp == null) return;
                if (tcp.SamePlace(found) || baseline == null || !tcp.SamePlace(baseline)) return;
                m.SaveBoardPlace(profile, found);
                baseline = (AtomSpectraTcpDeviceConfig)found.Clone();
            };

            host.ChooseFile = (name) =>
            {
                string chosen = ActiveWaterfall?.Acquisition?.ActiveResultData.MeasurementController.Waterfall.FilePath;   // "Save to" of the panel
                if (!string.IsNullOrEmpty(chosen) && !File.Exists(chosen) && !BoardWaterfallForm.IsInFlight(chosen)) return chosen;
                var window = getWindow();
                while (true)
                {
                    using (var dlg = new SaveFileDialog())
                    {
                        dlg.Title = WaterfallText.Get("BoardFetch");
                        dlg.Filter = "ASWF|*.aswf";
                        dlg.DefaultExt = "aswf";
                        dlg.AddExtension = true;
                        dlg.CheckPathExists = true;
                        dlg.OverwritePrompt = false;
                        dlg.InitialDirectory =
                            Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
                        dlg.FileName = name;
                        dlg.RestoreDirectory = true;

                        if (dlg.ShowDialog(window) != DialogResult.OK)
                            return null;

                        string ext = Path.GetExtension(dlg.FileName);
                        if (!ext.Equals(".aswf", StringComparison.OrdinalIgnoreCase))
                        {
                            AppUi.Report(WaterfallText.Get("RecordPath"),
                                WaterfallText.Get("BoardFetch"), MessageBoxIcon.Exclamation);
                            continue;
                        }
                        return dlg.FileName;
                    }
                }
            };

            host.OpenFile = (path, link) =>
            {
                if (mainFormClosing) return false;

                DocWaterfall target = null;
                foreach (var tab in dockPanel1.Documents.OfType<DocWaterfall>())
                {
                    if (tab.SourcePath != null
                        && string.Equals(tab.SourcePath, path, StringComparison.OrdinalIgnoreCase))
                    {
                        target = tab;
                        break;
                    }
                }

                bool isNew = false;
                if (target == null)
                {
                    target = NewWaterfall(path);
                    isNew = true;
                }

                BoardWaterfallLink old;
                bool wasTracked = boardLinks.TryGetValue(target, out old);
                boardLinks[target] = link;
                boardDocs[target] = guid;
                if (wasTracked)
                {
                    old.Dispose();
                    foreach (var w in boardWindows.Values.ToList())
                        if (!w.IsDisposed) w.Release(old);   // the same board may have another window
                }

                if (!wasTracked)
                {
                    target.FormClosed += (s, e) =>
                    {
                        BoardWaterfallLink cur;
                        if (!boardLinks.TryGetValue(target, out cur)) return;
                        boardLinks.Remove(target);
                        cur.Dispose();
                        foreach (var w in boardWindows.Values.ToList())
                        {
                            if (!w.IsDisposed)
                                w.Release(cur);
                        }
                    };
                }

                if (isNew)
                    target.Show(dockPanel1);
                else
                    target.Activate();

                return true;
            };

            return host;
        }
    }
}
