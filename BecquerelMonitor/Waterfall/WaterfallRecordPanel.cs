using System;
using System.ComponentModel;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Windows.Forms;

namespace BecquerelMonitor
{
    public partial class DCControlPanel
    {
        readonly ComponentResourceManager waterfallRecordText =
            new ComponentResourceManager(typeof(DCControlPanel));
        Label waterfallIntervalLabel;
        InvariantNumericUpDown waterfallRecordInterval;
        GroupBox selectionGroup;
        TextBox selectionStart, selectionEnd, selectionLive, selectionCounts, selectionRows, selectionChannels;
        int originalGroupTop, originalGroupHeight;
        Size originalScrollSize;
        Control[] spectrumFields, acquisitionFields;

        string RecordText(string name) => waterfallRecordText.GetString(name) ?? name;

        void InitializeWaterfallRecordPanel()
        {
            groupBox1.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
            originalGroupTop = groupBox1.Top;
            originalGroupHeight = groupBox1.Height;
            originalScrollSize = AutoScrollMinSize;
            spectrumFields = new Control[] {
                efficiencyLbl, efficiencyComboBox, clearEfficiencyBtn, bachgroundLbl, textBox1, selectBgBtn, clearBgBtn,
                saveWhenFinishedCheckBox, clearBtn, totalCntLbl, totalCntTextBox, validCntLbl, validCntTextBox,
                countRateLbl, countRateTextBox, invalidCntLbl, invalidCountsTextBox, deadTimeLbl, deadTimetextBox,
                liveTimeLbl, liveTimetextBox
            };
            acquisitionFields = new Control[] {
                saveToLbl, spectrumNameLbl, spectrumSaveBtn, deviceConfigLbl, devConfigComboBox, devConfigEditBtn,
                reloadFromConfigBtn, groupBox1
            };
            InitializeSelectionGroup();
            // ASWF is written continuously. Reuse the XML autosave row.
            waterfallIntervalLabel = new Label
            {
                AutoSize = true, Text = RecordText("WaterfallRecordInterval"),
                Location = new Point(groupBox1.Left, saveWhenFinishedCheckBox.Top + 1),
                Visible = false
            };
            waterfallRecordInterval = new InvariantNumericUpDown
            {
                Minimum = 1, Maximum = ushort.MaxValue, Value = 60,
                Width = 96, TextAlign = HorizontalAlignment.Right,
                Location = new Point(spectrumNameLbl.Left, saveWhenFinishedCheckBox.Top - 2),
                TabIndex = saveWhenFinishedCheckBox.TabIndex, Visible = false
            };
            Controls.Add(waterfallIntervalLabel);
            Controls.Add(waterfallRecordInterval);
            string tip = RecordText("WaterfallRecordIntervalTip");
            toolTip1.SetToolTip(waterfallIntervalLabel, tip);
            toolTip1.SetToolTip(waterfallRecordInterval, tip);
            foreach (Control part in waterfallRecordInterval.Controls) toolTip1.SetToolTip(part, tip);
            waterfallRecordInterval.ValueChanged += (sender, e) =>
            {
                var recording = mainForm.ActiveWaterfall?.Acquisition?.ActiveResultData.MeasurementController.Waterfall;
                if (SetBoardInterval()) return;
                if (!formUpdating && recording != null && !recording.Busy && mainForm.ActiveWaterfall.SourcePath == null)
                {
                    recording.IntervalSeconds = decimal.ToInt32(waterfallRecordInterval.Value);
                    SpectrogramSettings.Current.IntervalSeconds = recording.IntervalSeconds;
                }
            };
        }

        void InitializeSelectionGroup()
        {
            selectionGroup = new GroupBox
            {
                Text = WaterfallText.Get("Summary"), Visible = false, TabStop = false,
                Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
                Left = groupBox1.Left, Width = groupBox1.Width,
                Height = 4 * Font.Height + 3 * totalCntTextBox.Height + 32,
                Padding = new Padding(7, 3, 7, 5)
            };
            var viewport = new Panel { Dock = DockStyle.Fill, AutoScroll = true };
            var table = new TableLayoutPanel
            {
                Dock = DockStyle.Top, ColumnCount = 2, RowCount = 12, AutoSize = true
            };
            table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            for (int i = 0; i < 6; i++)
            {
                table.RowStyles.Add(new RowStyle(SizeType.AutoSize));
                table.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            }
            TextBox ValueField(string key, int column, int row)
            {
                var label = new Label
                {
                    Text = WaterfallText.Get(key), AutoSize = true, Margin = new Padding(3, 1, 0, 0)
                };
                var field = new TextBox
                {
                    ReadOnly = true, TabStop = false, Dock = DockStyle.Top, Text = "—",
                    Multiline = row == 0, WordWrap = true, Height = totalCntTextBox.Height,
                    AccessibleName = label.Text, TextAlign = row == 0 ? HorizontalAlignment.Left : HorizontalAlignment.Right,
                    Margin = new Padding(3, 1, 3, 2)
                };
                string tip = AppUi.WrapTip(WaterfallText.Get(key + "Tip"));
                toolTip1.SetToolTip(label, tip);
                toolTip1.SetToolTip(field, tip);
                table.Controls.Add(label, column, row * 2);
                table.Controls.Add(field, column, row * 2 + 1);
                return field;
            }
            selectionStart = ValueField("SelectionStart", 0, 0);
            selectionEnd = ValueField("SelectionEnd", 1, 0);
            selectionLive = ValueField("SelectionLive", 0, 1);
            selectionCounts = ValueField("SelectionCounts", 1, 1);
            selectionRows = ValueField("SelectionRows", 0, 2);
            selectionChannels = ValueField("SelectionChannels", 1, 2);
            toolTip1.SetToolTip(selectionGroup, AppUi.WrapTip(WaterfallText.Get("SummaryTip")));
            // Use the whole pane for the breakpoint. A scrollbar appearing
            // inside the summary must not trigger another column change.
            bool stacked = false, arranging = false;
            void ArrangeSelection(object sender, EventArgs e)
            {
                if (arranging) return;
                arranging = true;
                try
                {
                    var pane = selectionGroup.Parent ?? this;
                    bool narrow = pane.Width <= (249 * pane.DeviceDpi + 48) / 96;
                    if (narrow != stacked)
                    {
                        viewport.AutoScrollPosition = Point.Empty;
                        table.SuspendLayout();
                        for (int i = 0; i < table.Controls.Count; i++)
                        {
                            var cell = table.Controls[i];
                            int column = narrow ? 0 : i / 2 % 2;
                            int row = narrow ? i : i / 4 * 2 + i % 2;
                            table.SetColumnSpan(cell, narrow ? 2 : 1);
                            table.SetCellPosition(cell, new TableLayoutPanelCellPosition(column, row));
                        }
                        stacked = narrow;
                        table.ResumeLayout(true);
                    }
                    // Reserve space for the scrollbar before deciding whether
                    // the timestamp needs two lines. Keep its copied text intact.
                    int width = (viewport.Width - SystemInformation.VerticalScrollBarWidth) / (narrow ? 1 : 2);
                    int needed = TextRenderer.MeasureText("0000-00-00 00:00:00", selectionStart.Font).Width + 12;
                    int fieldHeight = totalCntTextBox.Height;
                    int extra = width < needed ? selectionStart.Font.Height + 2 : 0;
                    selectionStart.Height = selectionEnd.Height = fieldHeight + extra;
                    int full = table.GetPreferredSize(new Size(Math.Max(1, table.Width), 0)).Height
                        + selectionGroup.Height - selectionGroup.DisplayRectangle.Height + 2;
                    selectionGroup.Height = Math.Min(full, Math.Max(80, pane.ClientSize.Height - 10));
                }
                finally { arranging = false; }
            }
            viewport.Controls.Add(table);
            selectionGroup.Controls.Add(viewport);
            Controls.Add(selectionGroup);
            // Docking can resize the pane while the group is already laying
            // out its children. Finish the last resize after that layout pass.
            bool pending = false;
            void ResizeSelection(object sender, EventArgs e)
            {
                if (pending || IsDisposed || Disposing) return;
                if (!IsHandleCreated) { ArrangeSelection(sender, e); return; }
                pending = true;
                BeginInvoke((Action)(() =>
                {
                    pending = false;
                    if (IsDisposed || Disposing || selectionGroup.IsDisposed) return;
                    ArrangeSelection(null, EventArgs.Empty);
                    selectionGroup.PerformLayout();
                    viewport.PerformLayout();
                }));
            }
            SizeChanged += ResizeSelection;
            selectionGroup.VisibleChanged += ResizeSelection;
            selectionStart.FontChanged += ResizeSelection;
            ArrangeSelection(null, EventArgs.Empty);
        }

        internal int WaterfallHeight => selectionGroup.Bottom - AutoScrollPosition.Y + 8;

        internal void ShowWaterfallSelection(DocWaterfall doc)
        {
            var data = doc.Selection;
            string Time(DateTime value) => value == DateTime.MinValue ? "—" :
                value.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
            selectionGroup.Text = WaterfallText.Get("Summary") +
                (doc.Summing ? " · " + WaterfallText.Get("Calculating") : "");
            selectionStart.Text = data == null ? "—" : Time(data.Start);
            selectionEnd.Text = data == null ? "—" : Time(data.End);
            selectionLive.Text = data?.Seconds.ToString(CultureInfo.InvariantCulture) ?? "—";
            selectionCounts.Text = data?.Total.ToString(CultureInfo.InvariantCulture) ?? "—";
            selectionRows.Text = data?.Rows.ToString(CultureInfo.InvariantCulture) ?? "—";
            selectionChannels.Text = data?.Counts.Length.ToString(CultureInfo.InvariantCulture) ?? "—";
        }

        internal void UpdateWaterfallRecordPanel()
        {
            var doc = mainForm.ActiveWaterfall;
            var data = doc?.Acquisition?.ActiveResultData;
            if (data != null && doc.SourcePath != null)
            {
                doc.ReleaseEmptyRecording();
                if (doc.SourcePath == null) mainForm.SetWaterfallTitle(doc, Path.ChangeExtension(doc.Acquisition.Filename, ".aswf"));
            }
            bool recordingTab = data != null;
            bool archive = doc != null && !recordingTab;
            bool resume = recordingTab && doc.SourcePath != null;
            startBtn.Text = resume ? WaterfallText.Get("Resume") : RecordText("startBtn.Text");
            startBtn.ImageIndex = resume ? -1 : 0;
            toolTip1.SetToolTip(startBtn, resume ? WaterfallText.Get("ResumeTip") : RecordText("startBtn.ToolTip"));
            SuspendLayout();
            try
            {
                foreach (var control in spectrumFields) control.Visible = doc == null;
                foreach (var control in acquisitionFields) control.Visible = !archive;
                waterfallIntervalLabel.Visible = waterfallRecordInterval.Visible = recordingTab;
                groupBox1.Top = recordingTab ? devConfigComboBox.Bottom + 2 : originalGroupTop + AutoScrollPosition.Y;
                groupBox1.Height = recordingTab ? startBtn.Bottom + 6 : originalGroupHeight;
                selectionGroup.Top = archive ? 5 + AutoScrollPosition.Y : groupBox1.Bottom + 3;
                selectionGroup.Visible = doc != null;
                AutoScrollMinSize = archive ? Size.Empty : originalScrollSize;
                if (doc != null) ShowWaterfallSelection(doc);
                LayoutBoardSource(doc, recordingTab, archive);
            }
            finally { ResumeLayout(true); }
            if (!recordingTab)
            {
                spectrumSaveBtn.Enabled = attachBtn.Enabled = true;
                toolTip1.SetToolTip(spectrumNameLbl, null);
                toolTip1.SetToolTip(spectrumSaveBtn, RecordText("spectrumSaveBtn.ToolTip"));
                return;
            }

            var recording = data.MeasurementController.Waterfall;
            bool ready = doc.CanStartRecording;
            spectrumNameLbl.Text = doc.Text;
            toolTip1.SetToolTip(spectrumNameLbl, doc.SourcePath ?? recording.FilePath ?? RecordText("WaterfallRecordPathTip"));
            toolTip1.SetToolTip(spectrumSaveBtn, RecordText("WaterfallRecordPathTip"));
            if (ready && !resume) recording.IntervalSeconds = SpectrogramSettings.Current.IntervalSeconds;
            if (boardEmbedded == null) waterfallRecordInterval.Value = recording.IntervalSeconds;
            waterfallRecordInterval.Enabled = spectrumSaveBtn.Enabled = ready && !resume;
            startBtn.Enabled = ready;
            devConfigComboBox.Enabled = reloadFromConfigBtn.Enabled = ready;
            attachBtn.Enabled = ready || data.ResultDataStatus.Recording;
            ShowBoardInterval();
            clearEfficiencyBtn.Enabled = false;
        }

        bool SelectWaterfallPath(DocWaterfall doc)
        {
            if (doc.SourcePath != null || doc.Acquisition == null) return false;
            var recording = doc.Acquisition.ActiveResultData.MeasurementController.Waterfall;
            if (recording.Busy) return false;
            string path = ChooseWaterfallRecordFile(recording.FilePath, false);
            if (path == null || doc != mainForm.ActiveWaterfall || recording.Busy) return false;
            recording.FilePath = path;
            mainForm.SetWaterfallTitle(doc, recording.FilePath);
            UpdateWaterfallRecordPanel();
            return true;
        }

        bool WaterfallLimitReached(ResultDataStatus status)
        {
            var doc = mainForm.ActiveWaterfall;
            if (doc?.SourcePath == null || doc.Acquisition == null) return false;
            double seconds = doc.Acquisition.ActiveResultData.MeasurementController.Waterfall.LimitSeconds(status);
            if (double.IsNaN(seconds)) return true;
            if (seconds < PresetTime) return false;
            AppUi.Report(WaterfallText.Format("ResumeLimit", (long)seconds),
                WaterfallText.Get("Title"), MessageBoxIcon.Information);
            realTimeLimitTextBox.Focus();
            realTimeLimitTextBox.SelectAll();
            return true;
        }

        async void ResumeWaterfall(DocWaterfall doc, bool attach)
        {
            if (!doc.CanStartRecording) return;
            var recording = doc.Acquisition.ActiveResultData.MeasurementController.Waterfall;
            string previous = doc.SourcePath;
            var check = doc.CheckBeforeResumeAsync(recording);
            mainForm.UpdateSaveCommands();
            UpdateWaterfallRecordPanel();
            var stream = await check;
            if (!doc.IsDisposed && doc.SourcePath != previous) mainForm.SetWaterfallTitle(doc, doc.SourcePath);
            if (doc.IsDisposed || MainForm.ApplicationClosing || mainForm.ActiveWaterfall != doc)
            {
                stream?.Dispose();
                return;
            }
            mainForm.UpdateSaveCommands();
            UpdateWaterfallRecordPanel();
            if (stream == null) return;
            recording.StartVerified(stream, () =>
            {
                ShowRecordingStatus();
                if (attach) AttachToDevice();
                else if (PresetTime >= 0 && !WaterfallLimitReached(doc.Acquisition.ActiveResultData.ResultDataStatus))
                    StartWaterfall(doc, false);
            });
        }

        bool StartWaterfall(DocWaterfall doc, bool attach)
        {
            if (!doc.CanStartRecording) return false;
            var data = doc.Acquisition.ActiveResultData;
            var controller = data.MeasurementController;
            var recording = controller.Waterfall;
            if (recording.Busy || data.ResultDataStatus.NeedsDeviceStop) return false;
            if (doc.SourcePath == null && (string.IsNullOrEmpty(recording.FilePath) || File.Exists(recording.FilePath)) &&
                !SelectWaterfallPath(doc)) return false;
            if (doc.IsDisposed || doc != mainForm.ActiveWaterfall) return false;
            if (BoardWaterfallForm.IsInFlight(recording.FilePath))
            {
                AppUi.Report(WaterfallText.Get("BoardFileBusy"), WaterfallText.Get("Title"), MessageBoxIcon.Exclamation);
                return false;
            }
            recording.Append = doc.SourcePath != null;
            recording.Enabled = true;
            bool started = attach ? controller.AttachToDevice() : controller.StartRecording();
            if (started) doc.WatchRecording(recording.FilePath);
            mainForm.UpdateSaveCommands();
            ShowDocumentStatus();
            return started;
        }

        internal string ChooseWaterfallRecordFile(string previous, bool saveAs, bool recovery = false, bool conversion = false, bool history = false)
        {
            string directory = !string.IsNullOrWhiteSpace(previous) ? Path.GetDirectoryName(previous) : null;
            if (string.IsNullOrEmpty(directory) || !Directory.Exists(directory))
                directory = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
            string timestamp = DateTime.Now.ToString("yyyy-MM-dd_HHmmss", CultureInfo.InvariantCulture);
            string stem = saveAs ? Path.GetFileNameWithoutExtension(previous) : "spectrogram_" + timestamp;
            string title = saveAs ? WaterfallText.Get("RecordSaveAs") : RecordText("WaterfallRecordTitle");
            if (history)
            {
                stem += "_continued";
                title = WaterfallText.Get("NativeHistoryTitle");
            }
            else if (conversion)
            {
                stem += "_v8";
                title = WaterfallText.Get("ConvertTitle");
            }
            else if (recovery)
            {
                stem += "_recovered";
                title = WaterfallText.Get("RecoverTitle");
            }
            string filename = stem + ".aswf";
            for (int suffix = 2; File.Exists(Path.Combine(directory, filename)); suffix++)
                filename = stem + "_" + suffix.ToString("D2", CultureInfo.InvariantCulture) + ".aswf";
            using (var dialog = new SaveFileDialog
            {
                Title = title,
                Filter = RecordText("WaterfallRecordFilter"),
                DefaultExt = "aswf",
                AddExtension = true,
                CheckPathExists = true,
                OverwritePrompt = false,
                InitialDirectory = directory,
                FileName = filename,
                RestoreDirectory = true
            })
            {
                while (dialog.ShowDialog(this) == DialogResult.OK)
                {
                    if (!File.Exists(dialog.FileName) &&
                        string.Equals(Path.GetExtension(dialog.FileName), ".aswf", StringComparison.OrdinalIgnoreCase))
                        return dialog.FileName;
                    AppUi.Report(File.Exists(dialog.FileName) ? RecordText("WaterfallRecordExists") :
                        WaterfallText.Get("RecordPath"), title, MessageBoxIcon.Exclamation);
                }
                return null;
            }
        }

    }
}
