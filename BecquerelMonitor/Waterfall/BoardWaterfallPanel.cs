using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace BecquerelMonitor
{
    public partial class MainForm
    {
        // Tracks which device-profile Guid a downloaded waterfall tab belongs to.
        internal readonly Dictionary<DocWaterfall, string> boardDocs = new Dictionary<DocWaterfall, string>();

        // Returns (or creates) an embedded BoardWaterfallForm for the given profile.
        internal BoardWaterfallForm EmbeddedBoardWindow(DeviceConfigInfo profile)
        {
            // Reuse an existing live form for this Guid.
            if (boardWindows.TryGetValue(profile.Guid, out var existing) && !existing.IsDisposed)
                return existing;

            // Clone the TCP device config and build the board.
            var cfg = (AtomSpectraTcpDeviceConfig)profile.InputDeviceConfig;
            var board = new BoardWaterfallBoard((AtomSpectraTcpDeviceConfig)cfg.Clone());

            // Declare the form reference before the host so the getWindow closure can return it.
            BoardWaterfallForm form = null;
            var host = CreateBoardWaterfallHost(profile.Guid, board, () => form);
            form = new BoardWaterfallForm(profile.Name, board, host);

            // Configure as a child panel (not a top-level window).
            form.TopLevel = false;
            form.FormBorderStyle = FormBorderStyle.None;
            // Visible stays false; the caller decides when to show it.

            // Clean up the boardWindows entry only if it still points to this form.
            form.FormClosed += (s, e) =>
            {
                if (boardWindows.TryGetValue(profile.Guid, out var stored) && ReferenceEquals(stored, form))
                    boardWindows.Remove(profile.Guid);
            };

            boardWindows[profile.Guid] = form;
            return form;
        }

        // Resolves the board profile for an archived waterfall doc, or null.
        internal DeviceConfigInfo BoardProfileFor(DocWaterfall doc)
        {
            if (!boardDocs.TryGetValue(doc, out var guid)) return null;
            if (!boardLinks.ContainsKey(doc)) return null;

            var map = DeviceConfigManager.GetInstance().DeviceConfigMap;
            if (!map.TryGetValue(guid, out var prof)) return null;

            return prof.InputDeviceConfig is AtomSpectraTcpDeviceConfig ? prof : null;
        }
    }

    public partial class DCControlPanel
    {
        // Lazily-created source-selection row and its radio buttons.
        private FlowLayoutPanel boardSourceRow;
        private RadioButton boardSourceBoard, boardSourcePc;

        // The currently-embedded board form (or null).
        private BoardWaterfallForm boardEmbedded;

        // Re-entrancy guard for LayoutBoardSource.
        private bool boardLayoutBusy;

        // The choice of the user: true = the board records, false = this PC.
        private readonly Dictionary<DocWaterfall, bool> boardSource = new Dictionary<DocWaterfall, bool>();

        // Adjusts the board-source row and embedded board to match the current tab.
        private void LayoutBoardSource(DocWaterfall doc, bool recordingTab, bool archive)
        {
            if (boardLayoutBusy) return;
            boardLayoutBusy = true;
            try
            {
                // --- 2. Prune disposed tabs from bookkeeping collections. ---
                foreach (var d in boardSource.Keys.Where(k => k.IsDisposed).ToList()) boardSource.Remove(d);
                var disposed = mainForm.boardDocs.Where(kvp => kvp.Key.IsDisposed).Select(kvp => kvp.Key).ToList();
                foreach (var d in disposed)
                    mainForm.boardDocs.Remove(d);

                // --- 3. Create the source-selection row on first use. ---
                if (boardSourceRow == null)
                {
                    boardSourceRow = new FlowLayoutPanel { AutoSize = true, WrapContents = false };

                    var lbl = new Label
                    {
                        Text = WaterfallText.Get("BoardSource"),
                        AutoSize = true,
                        Margin = new Padding(3, 6, 3, 3)
                    };

                    boardSourceBoard = new RadioButton { Text = WaterfallText.Get("BoardSourceBoard"), AutoSize = true };
                    boardSourcePc = new RadioButton { Text = WaterfallText.Get("BoardSourcePc"), AutoSize = true };

                    boardSourceBoard.Click += (s, e) =>
                    {
                        var formDoc = mainForm.ActiveWaterfall;
                        if (formDoc != null)
                        {
                            boardSource[formDoc] = true;
                            UpdateWaterfallRecordPanel();
                        }
                    };

                    boardSourcePc.Click += (s, e) =>
                    {
                        var formDoc = mainForm.ActiveWaterfall;
                        if (formDoc != null)
                        {
                            boardSource[formDoc] = false;
                            UpdateWaterfallRecordPanel();
                        }
                    };

                    boardSourceRow.Controls.Add(lbl);
                    boardSourceRow.Controls.Add(boardSourceBoard);
                    boardSourceRow.Controls.Add(boardSourcePc);
                    Controls.Add(boardSourceRow);
                }

                // --- 4. Determine profile, whether to show the row, and whether to show the board. ---
                DeviceConfigInfo profile = null;
                bool choice = false;
                bool showBoard = false;

                if (recordingTab)
                {
                    var data = doc.Acquisition.ActiveResultData;
                    if (data.DeviceConfig != null
                        && data.DeviceConfig.InputDeviceConfig is AtomSpectraTcpDeviceConfig
                        && DeviceConfigManager.GetInstance().DeviceConfigMap.TryGetValue(data.DeviceConfig.Guid, out var mapEntry))
                    {
                        profile = mapEntry;
                        choice = true;
                        if (!boardSource.TryGetValue(doc, out var board))
                            board = ((AtomSpectraTcpDeviceConfig)profile.InputDeviceConfig).Transport == AtomSpectraTransport.Rest;   // over plain TCP there is nothing to ask
                        showBoard = board
                                   && !data.ResultDataStatus.Recording
                                   && doc.SourcePath == null;
                    }
                }
                else if (archive)
                {
                    profile = mainForm.BoardProfileFor(doc);
                    showBoard = profile != null;
                }

                // --- 5. Toggle row visibility and radio state. ---
                boardSourceRow.Visible = choice;
                if (choice)
                {
                    boardSourceBoard.Checked = showBoard;
                    boardSourcePc.Checked = !showBoard;

                    if (recordingTab)
                    {
                        var data = doc.Acquisition.ActiveResultData;
                        boardSourceBoard.Enabled = !data.ResultDataStatus.Recording && doc.SourcePath == null;
                    }
                }

                // --- 6. Swap the embedded board if the desired one changed. ---
                BoardWaterfallForm wanted = showBoard ? mainForm.EmbeddedBoardWindow(profile) : null;

                if (boardEmbedded != null && !ReferenceEquals(boardEmbedded, wanted))
                {
                    if (!boardEmbedded.IsDisposed)
                    {
                        boardEmbedded.Hide();
                        Controls.Remove(boardEmbedded);
                    }
                    boardEmbedded = null;
                }

                // --- 7. Vertical layout. ---
                int scroll = AutoScrollPosition.Y;

                if (choice)
                    { boardSourceRow.Left = groupBox1.Left; boardSourceRow.Size = boardSourceRow.PreferredSize; }   // AutoSize waits for the suspended layout

                // Row visible but no board: park the row where the summary group was.
                if (!showBoard)
                {
                    if (choice)
                    {
                        boardSourceRow.Top = devConfigComboBox.Bottom + 4;
                        groupBox1.Top = boardSourceRow.Bottom + 2;
                        selectionGroup.Top = groupBox1.Bottom + 3;
                    }
                    return;
                }

                // --- showBoard path: hide standard bottom controls and place the board. ---
                groupBox1.Visible = false;

                int y;
                if (recordingTab)
                {
                    y = devConfigComboBox.Bottom + 4;
                    boardSourceRow.Top = y;
                    y = boardSourceRow.Bottom + 2;
                }
                else
                {
                    y = 5 + scroll;
                }

                // Attach the board form to this panel if it isn't already a child.
                if (wanted.Parent != this)
                {
                    Controls.Add(wanted);
                    wanted.SizeChanged -= BoardEmbeddedSizeChanged;
                    wanted.SizeChanged += BoardEmbeddedSizeChanged;
                    wanted.StateShown -= ShowBoardInterval;
                    wanted.StateShown += ShowBoardInterval;
                    bool again = wanted.Tag != null;   // Shown comes only once in the life of a form
                    wanted.Tag = this;
                    wanted.Show();
                    if (again) wanted.ReadState();
                }
                else if (boardEmbedded != wanted)   // Visible is false whenever the panel itself is hidden
                {
                    wanted.Show();
                    wanted.ReadState();
                }

                boardEmbedded = wanted;
                wanted.FitWidth(groupBox1.Width);
                mainForm.FollowBoardTab(wanted, doc);
                ShowBoardInterval();
                wanted.Location = new Point(groupBox1.Left, y);
                selectionGroup.Top = wanted.Bottom + 3;
                AutoScrollMinSize = new Size(260, selectionGroup.Bottom - scroll + 10);
            }
            finally
            {
                boardLayoutBusy = false;
            }
        }

        // Keeps the selection group and scroll size in sync when the board resizes.
        private void BoardEmbeddedSizeChanged(object sender, EventArgs e)
        {
            if (boardEmbedded == null || boardEmbedded.IsDisposed || sender != boardEmbedded)
                return;

            selectionGroup.Top = boardEmbedded.Bottom + 3;
            AutoScrollMinSize = new Size(260, selectionGroup.Bottom - AutoScrollPosition.Y + 10);
        }
    }

    public partial class MainForm
    {
        internal void FollowBoardTab(BoardWaterfallForm form, DocWaterfall doc)
        {
            // The buttons act on the file of the active tab. A download that has no tab yet is left alone.
            if (!ReferenceEquals(form.IntervalTab, doc)) { form.IntervalTab = doc; form.WantedInterval = null; }
            boardLinks.TryGetValue(doc, out var own);
            if (own != null
                || (form.CurrentLink != null && boardLinks.ContainsValue(form.CurrentLink)))
                form.Follow(own);
        }
    }

    public partial class DCControlPanel
    {
        private void ShowBoardInterval()
        {
            // the interval field shows and sets the interval of the board
            if (boardEmbedded == null || boardEmbedded.IsDisposed || !waterfallRecordInterval.Visible)
                return;
            int? seconds = boardEmbedded.WantedInterval ?? boardEmbedded.BoardInterval;
            bool old = formUpdating;
            formUpdating = true;
            try
            {
                if (seconds != null)
                    waterfallRecordInterval.Value = Math.Max(
                        BoardWaterfallBoard.MinInterval,
                        Math.Min(BoardWaterfallBoard.MaxInterval, seconds.Value));
            }
            finally
            {
                formUpdating = old;
            }
            waterfallRecordInterval.Enabled = boardEmbedded.CanSetInterval;
        }

        private bool SetBoardInterval()
        {
            // true when the field belongs to the board now
            if (boardEmbedded == null)
                return false;
            if (!formUpdating)
            {
                boardEmbedded.WantedInterval = Math.Max(BoardWaterfallBoard.MinInterval, Math.Min(BoardWaterfallBoard.MaxInterval, decimal.ToInt32(waterfallRecordInterval.Value)));
                ShowBoardInterval();   // the field shows what the board will be sent
            }
            return true;
        }
    }

    internal partial class BoardWaterfallForm
    {
        internal event Action StateShown;

        internal void RaiseStateShown() => StateShown?.Invoke();

        internal int? WantedInterval { get; set; } // typed by the user, sent at the start of a recording

        internal int? BoardInterval => board.Status?.IntervalSeconds;

        internal bool CanSetInterval
            => board.Status != null && !busy && !board.ObserveOnly && !board.Status.Recording;

        internal BoardWaterfallLink CurrentLink => link;

        internal void Follow(BoardWaterfallLink value)
        {
            if (ReferenceEquals(value, link)) return;
            Attach(value);
            if (value == null)
            {
                resultLabel.Text = "";
                return;
            }
            if (value.PeriodMinutes > 0)
            {
                updating = true;
                periodBox.Value = Math.Max(periodBox.Minimum,
                    Math.Min(periodBox.Maximum, value.PeriodMinutes));
                chkAuto.Checked = true;
                updating = false;
            }
            LinkChanged();
        }

        internal void FitWidth(int width)
        {
            table.Padding = new Padding(0);   // inside the panel the window margins are not needed
            foreach (Control c in table.Controls)
                c.MaximumSize = new Size(width - 16, 0);
        }
    }
}
