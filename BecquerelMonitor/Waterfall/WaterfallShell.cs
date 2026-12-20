using System;
using System.Globalization;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Resources;
using System.Threading.Tasks;
using System.Windows.Forms;
using WeifenLuo.WinFormsUI.Docking;

namespace BecquerelMonitor
{
    internal static class WaterfallText
    {
        static readonly ResourceManager resources = new ResourceManager(
            "BecquerelMonitor.Waterfall.Strings", typeof(WaterfallText).Assembly);

        public static string Get(string key) => resources.GetString(key) ?? key;
        public static string Format(string key, params object[] args) =>
            string.Format(CultureInfo.InvariantCulture, Get(key), args);
    }

    internal sealed class WaterfallPanel : DockContent
    {
        internal WaterfallPanel()
        {
            Text = WaterfallText.Get("Title");
            HideOnClose = true;
            ShowHint = DockState.DockRight;
            DockAreas = DockAreas.DockLeft | DockAreas.DockRight | DockAreas.Float;
        }
    }

    public partial class DocEnergySpectrum
    {
        internal bool StartWaterfallFsa() => RequestFsaMode(true);
    }

    public partial class MainForm
    {
        WaterfallPanel waterfallTools;
        ToolStripMenuItem waterfallMenu;

        WaterfallPanel WaterfallTools
        {
            get
            {
                if (waterfallTools == null || waterfallTools.IsDisposed)
                    waterfallTools = new WaterfallPanel();
                return waterfallTools;
            }
        }

        void InitializeWaterfallMenu()
        {
            var file = fileFToolStripMenuItem.DropDownItems;
            file.Insert(file.IndexOf(newSpectrumNToolStripMenuItem) + 1,
                new ToolStripMenuItem(WaterfallText.Get("NewSpectrogram"), null, (s, e) => CreateSpectrogram())
                { Name = "newSpectrogramMenuItem" });

            var imports = importIToolStripMenuItem.DropDownItems;
            imports.Insert(imports.IndexOf(AtomSpectraStripMenuItem) + 1,
                new ToolStripMenuItem(WaterfallText.Get("ImportAtom"), null, (s, e) => ImportAtomSpectrogram())
                {
                    Name = "importAtomSpectrogramMenuItem",
                    ToolTipText = AppUi.WrapTip(WaterfallText.Get("ImportAtomTip"))
                });

            // The graph need not have keyboard focus when the pointer is over it.
            KeyPreview = true;
            dockPanel1.SizeChanged += (s, e) => ScheduleWaterfallLayout();
            KeyDown += WaterfallModifierChanged;
            KeyUp += WaterfallModifierChanged;
            Deactivate += (s, e) => (dockPanel1.ActiveDocument as DocWaterfall)?.ShowModifiers(Keys.None);
            waterfallMenu = new ToolStripMenuItem(WaterfallText.Get("Title"), null, (s, e) => BindWaterfall());
            waterfallMenu.ToolTipText = AppUi.WrapTip(WaterfallText.Get("ToolsTip"));
            waterfallMenu.Enabled = false;
            var view = viewTToolStripMenuItem.DropDownItems;
            view.Insert(view.IndexOf(toolStripSeparator8), waterfallMenu);

            var graphsCsv = new ToolStripMenuItem(WaterfallText.Get("CSV"), null,
                (s, e) => (dockPanel1.ActiveDocument as DocWaterfall)?.ExportGraphs()) { Available = false };
            graphsCsv.ToolTipText = AppUi.WrapTip(WaterfallText.Get("CsvTip"));
            ToolStripMenuItem AddRcspgItem(bool android)
            {
                var item = new ToolStripMenuItem(DocWaterfall.RcspgTitle(android), null,
                    (s, e) => ActiveWaterfall?.ExportRcspg(android))
                {
                    Name = android ? "exportRcspgAndroidMenuItem" : "exportRcspgIosMenuItem",
                    Available = false,
                    ToolTipText = AppUi.WrapTip(WaterfallText.Get("ExportRcTip"))
                };
                exportEToolStripMenuItem.DropDownItems.Add(item);
                return item;
            }
            var iosRcspg = AddRcspgItem(android: false);
            var androidRcspg = AddRcspgItem(android: true);
            exportEToolStripMenuItem.DropDownItems.Add(graphsCsv);
            fileFToolStripMenuItem.DropDownOpening += (s, e) =>
            {
                var doc = dockPanel1.ActiveDocument as DocWaterfall;
                iosRcspg.Available = androidRcspg.Available = graphsCsv.Available = doc != null;
                iosRcspg.Enabled = androidRcspg.Enabled = doc != null && doc.CanExportRcspg;
                graphsCsv.Enabled = doc != null && doc.CanExportGraphs;
                N42ExpStripMenuItem.Available = AtomSpectraExpStripMenuItem.Available =
                    cSVCToolStripMenuItem.Available = ECSVToolStripMenuItem.Available =
                    exportReportMenuItem.Available = doc == null;
            };
        }

        void WaterfallModifierChanged(object sender, KeyEventArgs e)
        {
            if (e.KeyCode == Keys.ControlKey || e.KeyCode == Keys.ShiftKey)
                (dockPanel1.ActiveDocument as DocWaterfall)?.ShowModifiers(e.Modifiers);
        }

        DocWaterfall NewWaterfall(string path)
        {
            var doc = new DocWaterfall(path);
            if (path != null) doc.ChooseConversionFile = source =>
                dcControlPanel.ChooseWaterfallRecordFile(source, true, conversion: true);
            if (path != null) doc.ChooseHistoryFile = source =>
                dcControlPanel.ChooseWaterfallRecordFile(source, true, history: true);
            if (path != null) doc.ChooseRecoveryFile = source =>
                dcControlPanel.ChooseWaterfallRecordFile(source, true, recovery: true);
            if (path != null) doc.RecordingOpened = (rows, crc, interval) =>
            {
                if (mainFormClosing || doc.IsDisposed) return;
                var acquisition = documentManager.CreateDocument();
                if (acquisition == null) return;
                AttachWaterfallAcquisition(doc, acquisition);
                acquisition.ActiveResultData.MeasurementController.Waterfall.BindCompleted(doc.SourcePath, rows, crc, interval);
                if (doc.SourcePath != path) SetWaterfallTitle(doc, doc.SourcePath);
                if (ActiveWaterfall != doc) return;
                dcControlPanel.ShowDocumentStatus();
                UpdateSaveCommands();
                ScheduleWaterfallLayout();
            };
            doc.RecordingTimeChanged = () =>
            {
                if (!mainFormClosing && ActiveWaterfall == doc && !dcControlPanel.IsDisposed)
                    dcControlPanel.ShowRecordingStatus();
            };
            doc.SelectionChanged = () =>
            {
                if (!mainFormClosing && ActiveWaterfall == doc && !dcControlPanel.IsDisposed)
                    dcControlPanel.ShowWaterfallSelection(doc);
            };
            doc.CreateSpectrum = () => ShowResult(null, null, null, BackgroundMode.Visible);
            doc.OpenComparison = ShowResult;
            doc.OpenFsa = (a,b,note,mode) =>
            {
                if (dockPanel1.ActiveDocument != doc) return;
                ShowResult(a,b,note,mode);
                if (dockPanel1.ActiveDocument is DocEnergySpectrum opened)
                {
                    if (opened.StartWaterfallFsa()) ShowFsaReportView(true);
                    else MessageBox.Show(opened, WaterfallText.Get("StudyNeedPeaks"));
                }
            };
            void ShowResult(AswfSlice sample, AswfSlice reference, string intervals, BackgroundMode mode)
            {
                if (dockPanel1.ActiveDocument != doc) return;
                var spectrum = documentManager.CreateWaterfallPair(doc, sample, reference, intervals, mode);
                spectrum.DockAreas = DockAreas.Document;
                SubscribeDocumentEvent(spectrum);
                spectrum.Show(dockPanel1);
                spectrum.SetDefaultHorizontalScale();
                ShowMeasurementResult(true);
            }
            return doc;
        }

        // Device controllers need a spectrum accumulator. Keep it out of the
        // XML document list and the analysis views, but poll and stop it like
        // every other acquisition, even while a different tab is active.
        internal DocWaterfall ActiveWaterfall => dockPanel1?.ActiveDocument as DocWaterfall;
        internal DocEnergySpectrum MeasurementDocument => activeDocument ?? ActiveWaterfall?.Acquisition;
        IEnumerable<DocEnergySpectrum> MeasurementDocuments => documentManager.DocumentList.Concat(
            dockPanel1.Documents.OfType<DocWaterfall>().Select(d => d.Acquisition).Where(d => d != null));

        void CreateSpectrogram()
        {
            var acquisition = documentManager.CreateDocument();
            if (acquisition == null) return;
            var doc = NewWaterfall(null);
            AttachWaterfallAcquisition(doc, acquisition);
            doc.Text = Path.ChangeExtension(acquisition.Filename, ".aswf");
            doc.Show(dockPanel1);
        }

        void AttachWaterfallAcquisition(DocWaterfall doc, DocEnergySpectrum acquisition)
        {
            documentManager.DocumentList.Remove(acquisition);
            acquisition.AutoSave = false;
            var controller = acquisition.ActiveResultData.MeasurementController;
            controller.SaveOnMeasurementEnd = false;
            controller.Waterfall.Standalone = true;
            controller.Waterfall.IntervalSeconds = SpectrogramSettings.Current.IntervalSeconds;
            doc.Acquisition = acquisition;
            controller.MeasurementTerminated += WaterfallMeasurementTerminated;
            doc.FormClosing += (s, e) =>
            {
                if (doc.Saving)
                {
                    e.Cancel = true;
                    AppUi.Report(WaterfallText.Get("RecordSaving"), WaterfallText.Get("Title"), MessageBoxIcon.Information);
                    return;
                }
                if (!e.Cancel && !mainFormClosing && e.CloseReason != CloseReason.MdiFormClosing)
                    e.Cancel = !StopRecordingOrTesting(acquisition, true);
            };
            doc.FormClosed += (s, e) =>
            {
                controller.MeasurementTerminated -= WaterfallMeasurementTerminated;
                if (!mainFormClosing)
                {
                    DestroyVCPThreads(acquisition);
                    DestroyRCThreads(acquisition);
                    DestroyObsidianThreads(acquisition);
                }
                CleanupMeasurementController(controller);
                doc.Acquisition = null;
                acquisition.Dispose();
            };
        }

        void WaterfallMeasurementTerminated(object sender, EventArgs e)
        {
            if (!mainFormClosing && ActiveWaterfall?.Acquisition?.ActiveResultData.MeasurementController == sender)
            {
                UpdateSaveCommands();
                dcControlPanel.ShowDocumentStatus();
            }
        }

        async Task SaveWaterfallAsync(DocWaterfall doc, string destination)
        {
            if (!doc.CanSave) return;
            doc.Saving = true;
            UpdateSaveCommands();
            if (doc == ActiveWaterfall) dcControlPanel.UpdateWaterfallRecordPanel();
            try
            {
                await doc.SaveRecordingAsync(destination);
                if (destination != null && !doc.IsDisposed)
                {
                    SetWaterfallTitle(doc, destination);
                }
            }
            catch (Exception ex)
            {
                AppUi.Report(WaterfallText.Format("RecordSaveError", ex.Message),
                    WaterfallText.Get("Title"), MessageBoxIcon.Error);
            }
            finally
            {
                doc.Saving = false;
                UpdateSaveCommands();
                if (doc == ActiveWaterfall) dcControlPanel.UpdateWaterfallRecordPanel();
            }
        }

        internal void SetWaterfallTitle(DocWaterfall doc, string path)
        {
            doc.Text = Path.GetFileName(path);
            if (ActiveWaterfall == doc) UpdateApplicationTitle();
        }

        void ImportAtomSpectrogram()
        {
            using (var dialog = new OpenFileDialog
            {
                Title = WaterfallText.Get("ImportAtom"),
                Filter = WaterfallText.Get("AtomFilter"),
                DefaultExt = "txt", RestoreDirectory = true, Multiselect = true
            })
            {
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                foreach (string path in dialog.FileNames)
                {
                    if (WaterfallImportStore.IsAtomSpectra(path))
                        NewWaterfall(path).Show(dockPanel1);
                    else
                        AppUi.Report(WaterfallText.Get("AtomFilterError"), dialog.Title, MessageBoxIcon.Warning);
                }
            }
        }

        // Layout restoration precedes command-line activation. Explicit
        // File/Open requests can still create independent views of one file.
        bool ActivateRestoredWaterfall(string path)
        {
            if (!DocWaterfall.Supports(path)) return false;
            path = Path.GetFullPath(path);
            var restored = dockPanel1.Documents.OfType<DocWaterfall>().FirstOrDefault(d =>
                !d.IsDisposed && string.Equals(d.SourcePath, path, StringComparison.OrdinalIgnoreCase));
            if (restored == null) return false;
            restored.Activate();
            return true;
        }

        bool OpenWaterfall(string path)
        {
            if (!DocWaterfall.Supports(path))
                return false;
            NewWaterfall(Path.GetFullPath(path)).Show(dockPanel1);
            return true;
        }

        readonly List<DockContent> hiddenTools = new List<DockContent>();
        bool restoreHiddenControlPanel;

        void RestoreSpectrumTools()
        {
            if (restoreHiddenControlPanel && !dcControlPanel.IsDisposed) dcControlPanel.Hide();
            restoreHiddenControlPanel = false;
            var restore = hiddenTools.ToArray();
            hiddenTools.Clear();
            foreach (var panel in restore)
                if (!panel.IsDisposed && panel.DockPanel == dockPanel1 && panel.IsHidden) panel.Show();
        }

        double? waterfallSplit;
        bool splitAdjustedByUser, layoutScheduled;

        void ScheduleWaterfallLayout()
        {
            if (layoutScheduled || !initialized || mainFormClosing || !IsHandleCreated ||
                splitAdjustedByUser || ActiveWaterfall == null) return;
            // Wait for DockPanel to finish resizing and activating its panes.
            layoutScheduled = true;
            BeginInvoke((Action)FitWaterfallPanels);
        }

        void FitWaterfallPanels()
        {
            layoutScheduled = false;
            if (mainFormClosing || IsDisposed || ActiveWaterfall == null || splitAdjustedByUser) return;
            var lower = waterfallTools?.Pane;
            var upper = dcControlPanel.Pane;
            if (lower == null || upper == null || lower == upper || lower.Contents.Count != 1 ||
                !dcControlPanel.Visible || !waterfallTools.Visible) return;
            var layout = lower.NestedDockingStatus;
            if (layout.PreviousPane != upper || layout.Alignment != DockAlignment.Bottom) return;
            // Do not move a splitter that the user has dragged.
            if (waterfallSplit.HasValue && Math.Abs(layout.Proportion - waterfallSplit.Value) > 0.001)
            {
                splitAdjustedByUser = true;
                return;
            }
            int height = upper.Height + lower.Height + layout.SplitterBounds.Height;
            if (height <= 0) return;
            int needed = dcControlPanel.WaterfallHeight + upper.Height - dcControlPanel.ClientSize.Height;
            double proportion = Math.Max(0.35, Math.Min(0.85, 1.0 - (double)needed / height));
            lower.SetNestedDockingProportion(proportion);
            waterfallSplit = layout.Proportion;
        }

        // One dock window, with a different set of controls (and selection) per document.
        void BindWaterfall()
        {
            if (mainFormClosing || IsDisposed || Disposing) return;
            var doc = dockPanel1.ActiveDocument as DocWaterfall;
            foreach (var tab in dockPanel1.Documents.OfType<DocWaterfall>())
                tab.RefreshRenderPriority();
            waterfallMenu.Enabled = doc != null;
            if (waterfallTools != null && !waterfallTools.IsDisposed)
            {
                waterfallTools.Controls.Clear();
                if (doc == null) waterfallTools.Hide();
            }
            if (doc == null || doc.IsDisposed)
            {
                RestoreSpectrumTools();
                return;
            }
            dcControlPanel.Enabled = true;
            dcControlPanel.ShowDocumentStatus();
            WaterfallTools.Controls.Add(doc.Tools);
            if (!initialized) return;
            if (dcControlPanel.IsHidden) restoreHiddenControlPanel = true;
            if (dcControlPanel.Pane == null) dcControlPanel.Show(dockPanel1);
            else dcControlPanel.Show();

            // Keep selection inputs and their totals visible at the same time.
            // Reuse a separate docked pane if the user already arranged one.
            var pane = dcControlPanel.Pane;
            if ((WaterfallTools.Pane == null || WaterfallTools.Pane == pane) &&
                pane != null && (pane.DockState == DockState.DockRight || pane.DockState == DockState.DockLeft))
                WaterfallTools.Show(pane, DockAlignment.Bottom, 0.48);
            else if (WaterfallTools.Pane == null && dcPeakDetectionView.Pane?.DockState == DockState.DockRight)
                WaterfallTools.Show(dcPeakDetectionView.Pane, null);
            else
                WaterfallTools.Show(dockPanel1);
            if (hiddenTools.Count == 0)
            {
                // Keep the user's groups and tab order. Only suppress tools unrelated to this document.
                var visible = dockPanel1.Contents.OfType<DockContent>()
                    .Where(p => p != WaterfallTools && p.DockState != DockState.Document && !p.IsHidden &&
                        (p == dcFsaReportView || p == dcEnergyCalibrationView ||
                         p == dcSampleInfoView || p == dcSpectrumListView || p == dcCountRateView ||
                         p == dcPulseView || p == dcPeakDetectionView || p is DCResultView))
                    .OrderBy(p => p.Visible).ToArray();
                hiddenTools.AddRange(visible);
                foreach (var tool in visible) tool.Hide();
            }
            doc.Activate();
            ScheduleWaterfallLayout();
        }
    }

    public partial class DocumentManager
    {
        internal DocEnergySpectrum CreateFromWaterfall(DocWaterfall source)
        {
            return CreateWaterfallPair(source, null, null, null, BackgroundMode.Visible);
        }

        internal DocEnergySpectrum CreateWaterfallPair(DocWaterfall source, AswfSlice pairSample,
            AswfSlice reference, string intervals, BackgroundMode mode)
        {
            var sample = pairSample ?? source.Selection;
            var background = pairSample == null ? source.Background : reference;
            string label = Path.GetFileNameWithoutExtension(source.SourcePath) + "_" +
                (source.First + 1).ToString(CultureInfo.InvariantCulture) + "-" +
                (source.Last + 1).ToString(CultureInfo.InvariantCulture);
            var result = new ResultData { FromWaterfall = true };
            ResetSpectrumConfig(result, sample.Counts.Length);
            result.EnergySpectrum = source.ToSpectrum(sample);
            result.SampleInfo.Name = label;
            var parts = intervals?.Split(new[] { Environment.NewLine }, 2, StringSplitOptions.None);
            result.SampleInfo.Note = pairSample == null ? source.Provenance() : background == null ? intervals :
                WaterfallText.Format("AnalysisData", source.First + 1, source.Last + 1, sample.Total, sample.Seconds,
                    parts[0], background.Total, background.Seconds) +
                    (parts.Length > 1 ? Environment.NewLine + parts[1] : "");
            result.StartTime = sample.Start == DateTime.MinValue ? ResultData.UnknownStartTime : sample.Start;
            result.EndTime = sample.End == DateTime.MinValue ? ResultData.UnknownStartTime : sample.End;
            result.ResultDataStatus.TotalTime = result.ResultDataStatus.ElapsedTime = TimeSpan.FromSeconds(sample.Seconds);
            if (background != null)
            {
                result.BackgroundEnergySpectrum = source.ToSpectrum(background);
                result.BackgroundSpectrumFile = pairSample == null ? source.BackgroundName : WaterfallText.Get("Background") + " " + parts[0];
                result.BackgroundSpectrumPathname = pairSample == null ? source.BackgroundPath ?? "" : "";
            }

            var doc = new DocEnergySpectrum(label + ".xml");
            try
            {
                result.MeasurementController = new MeasurementController(doc, result);
                doc.ResultDataFile.ResultDataList[0] = result;
                doc.ActiveResultDataIndex = 0;
                doc.IsNamed = false;
                doc.Dirty = true;
                if (result.BackgroundEnergySpectrum != null)
                    doc.SetInitialBackgroundMode(pairSample == null ? source.SpectrumBackgroundMode : mode);
                doc.UpdateEnergySpectrum();
                DocumentList.Add(doc);
                return doc;
            }
            catch
            {
                doc.Dispose();
                throw;
            }
        }
    }
}
