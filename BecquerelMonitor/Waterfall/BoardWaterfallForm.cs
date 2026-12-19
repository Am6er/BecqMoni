using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace BecquerelMonitor
{
    internal sealed class BoardWaterfallHost
    {
        public Func<bool> PcRecording;
        public Func<bool> PcLimited;
        public Action<AtomSpectraTcpDeviceConfig> SavePlace;
        public Func<string, string> ChooseFile;
        public Func<string, BoardWaterfallLink, bool> OpenFile;
    }

    internal sealed partial class BoardWaterfallForm : Form
    {
        private readonly BoardWaterfallBoard board;
        private readonly BoardWaterfallHost host;
        private readonly SemaphoreSlim gate = new SemaphoreSlim(1, 1);
        private readonly string deviceName;

        private BoardWaterfallLink link;
        private bool busy;
        private bool updating;

        private Label stateLabel;
        private Label warningLabel;
        private TableLayoutPanel table;
        private Button btnStart;
        private Button btnStop;
        private Label storedLabel;
        private RadioButton rbLatest;
        private RadioButton rbAll, rbArchive;
        private Button btnFetch;
        private Button btnRefresh;
        private CheckBox chkAuto;
        private InvariantNumericUpDown periodBox;
        private Label lblMinutes;
        private Label resultLabel;

        public BoardWaterfallForm(string deviceName, BoardWaterfallBoard board, BoardWaterfallHost host)
        {
            this.deviceName = deviceName;
            this.board = board;
            this.host = host;

            Text = WaterfallText.Format("BoardTitle", deviceName);
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterParent;
            AutoSize = true;
            AutoSizeMode = AutoSizeMode.GrowAndShrink;
            AutoScaleMode = AutoScaleMode.Font;

            BuildLayout();
        }

        private void BuildLayout()
        {
            table = new TableLayoutPanel
            {
                AutoSize = true,
                ColumnCount = 1,
                Padding = new Padding(10),
                Dock = DockStyle.Fill
            };

            stateLabel = MakeLabel();
            warningLabel = MakeLabel();
            warningLabel.ForeColor = Color.DarkRed;
            warningLabel.Visible = false;

            storedLabel = MakeLabel();

            resultLabel = MakeLabel();

            var flowStartStop = MakeFlow();
            btnStart = new Button
            {
                Text = WaterfallText.Get("BoardStart"),
                AutoSize = true,
                Margin = new Padding(3, 3, 3, 3)
            };
            btnStart.Click += BtnStart_Click;
            btnStop = new Button
            {
                Text = WaterfallText.Get("BoardStop"),
                AutoSize = true,
                Margin = new Padding(3, 3, 3, 3)
            };
            btnStop.Click += BtnStop_Click;
            flowStartStop.Controls.Add(btnStart);
            flowStartStop.Controls.Add(btnStop);

            var flowRadios = MakeFlow();
            rbLatest = new RadioButton
            {
                Text = WaterfallText.Get("BoardLatest"),
                AutoSize = true,
                Checked = true,
                Margin = new Padding(3, 4, 3, 4)
            };
            rbAll = new RadioButton
            {
                Text = WaterfallText.Get("BoardAll"),
                AutoSize = true,
                Margin = new Padding(3, 4, 3, 4)
            };
            flowRadios.Controls.Add(rbLatest);
            flowRadios.Controls.Add(rbAll);
            rbArchive = new RadioButton
            {
                Text = WaterfallText.Get("BoardArchive"),
                AutoSize = true,
                Visible = false,
                Margin = rbAll.Margin
            };
            flowRadios.Controls.Add(rbArchive);
            rbArchive.CheckedChanged += (sender, args) => UpdateControls();

            var flowFetch = MakeFlow();
            btnFetch = new Button
            {
                Text = WaterfallText.Get("BoardFetch"),
                AutoSize = true,
                Margin = new Padding(3, 3, 3, 3)
            };
            btnFetch.Click += BtnFetch_Click;
            btnRefresh = new Button
            {
                Text = WaterfallText.Get("BoardRefresh"),
                AutoSize = true,
                Margin = new Padding(3, 3, 3, 3)
            };
            btnRefresh.Click += BtnRefresh_Click;
            flowFetch.Controls.Add(btnFetch);
            flowFetch.Controls.Add(btnRefresh);

            var flowAuto = MakeFlow();
            chkAuto = new CheckBox
            {
                Text = WaterfallText.Get("BoardAuto"),
                AutoSize = true,
                Margin = new Padding(3, 4, 3, 4)
            };
            chkAuto.CheckedChanged += ChkAuto_CheckedChanged;
            periodBox = new InvariantNumericUpDown
            {
                Minimum = 1,
                Maximum = 1440,
                Value = 10,
                Margin = new Padding(3, 3, 3, 3)
            };
            periodBox.ValueChanged += PeriodBox_ValueChanged;
            lblMinutes = new Label
            {
                Text = WaterfallText.Get("BoardMinutes"),
                AutoSize = true,
                Margin = new Padding(3, 6, 3, 3)
            };
            flowAuto.Controls.Add(chkAuto);
            flowAuto.Controls.Add(periodBox);
            flowAuto.Controls.Add(lblMinutes);

            table.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            table.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            table.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            table.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            table.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            table.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            table.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            table.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            table.RowStyles.Add(new RowStyle(SizeType.AutoSize));

            table.Controls.Add(stateLabel, 0, 0);
            table.Controls.Add(warningLabel, 0, 1);
            table.Controls.Add(flowStartStop, 0, 3);
            table.Controls.Add(storedLabel, 0, 4);
            table.Controls.Add(flowRadios, 0, 5);
            table.Controls.Add(flowFetch, 0, 6);
            table.Controls.Add(flowAuto, 0, 7);
            table.Controls.Add(resultLabel, 0, 8);

            Controls.Add(table);
        }

        private static Label MakeLabel()
        {
            return new Label
            {
                AutoSize = true,
                MaximumSize = new Size(440, 0),
                Margin = new Padding(3, 3, 3, 3)
            };
        }

        private static FlowLayoutPanel MakeFlow()
        {
            return new FlowLayoutPanel
            {
                AutoSize = true,
                WrapContents = true,
                Margin = new Padding(0, 3, 0, 3)
            };
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            ReadState();
        }

        internal async void ReadState()
        {
            string text = await Run(() =>
            {
                board.Refresh();
                return null;
            });
            if (!IsDisposed && text != null) // the result of the last download, also a failed one, stays
                resultLabel.Text = text ?? "";
        }

        private async Task<string> Run(Func<string> work)
        {
            if (busy) return null;
            busy = true;
            UpdateControls();
            await gate.WaitAsync();
            string text = null;
            try
            {
                board.Renew();   // the configuration may have been changed since the last request
                text = await Task.Run(work);
            }
            catch (Exception ex)
            {
                text = ex.Message;
            }
            finally
            {
                gate.Release();
            }

            if (IsDisposed)
            {
                busy = false;
                return text;
            }

            SavePlaceIfFound();
            placeShown = PlaceKey();
            busy = false;
            ShowState();
            UpdateControls();
            return text;
        }

        internal object IntervalTab;   // the tab on which WantedInterval was typed

        private string Where => board.Address.Length == 0 ? deviceName : deviceName + " — " + board.Address;

        // paths of downloads in progress: the file appears on disk only with its first row
        private static readonly HashSet<string> InFlight = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        internal static bool IsInFlight(string path) => !string.IsNullOrEmpty(path) && InFlight.Contains(path);

        private void SavePlaceIfFound()
        {
            if (board.Place != AtomSpectraBoardLocator.Place.OtherBoard && board.Place != AtomSpectraBoardLocator.Place.Unknown)
            {   // also Known: an address found by the previous request may be not saved yet
                if (host.SavePlace != null)
                    host.SavePlace(board.Config);
            }
        }

        private void ShowState()
        {
            Text = WaterfallText.Format("BoardTitle", board.Address.Length == 0 ? deviceName : deviceName + " — " + board.Address);

            if (board.Status == null)
            {
                if (board.Place == AtomSpectraBoardLocator.Place.OtherBoard)
                    stateLabel.Text = WaterfallText.Get("BoardOther");
                else if (string.IsNullOrEmpty(board.Error))
                    stateLabel.Text = WaterfallText.Get("BoardUnsupported");
                else
                    stateLabel.Text = WaterfallText.Format("BoardNoAnswer", board.Error);
            }
            else
            {
                string onOff = WaterfallText.Get(board.Status.Recording ? "BoardOn" : "BoardOff");
                stateLabel.Text = WaterfallText.Format("BoardState", onOff, board.Status.IntervalSeconds, board.Status.RowsLost);
            }

            if (!TopLevel) stateLabel.Text = Where + Environment.NewLine + stateLabel.Text;   // the embedded window has no title bar

            if (board.Segments != null)
            {
                long totalRows = 0;
                long totalBytes = 0;
                for (int i = 0; i < board.Segments.Count; i++)
                {
                    totalRows += board.Segments[i].Rows;
                    totalBytes += board.Segments[i].Bytes;
                }
                double mb = totalBytes / 1048576.0;
                storedLabel.Text = WaterfallText.Format(board.Config.HasSdArchive ? "BoardStoredFlash" : "BoardStored", board.Segments.Count, totalRows, mb.ToString("0.0", CultureInfo.InvariantCulture));
            }
            else
            {
                storedLabel.Text = "";
            }

            // Warning lines
            var warnings = new List<string>();
            if (board.Status != null)
            {
                if (!board.Status.Persist)
                    warnings.Add(WaterfallText.Get("BoardNoPersist"));
                if (board.Status.FlashFull)
                    warnings.Add(WaterfallText.Get("BoardFlashFull"));
                if (board.Status.SegmentsEvicted > 0)
                    warnings.Add(WaterfallText.Format("BoardEvicted", board.Status.SegmentsEvicted));
                if (board.Status.StartedAt <= 0 && board.Status.Recording)
                    warnings.Add(WaterfallText.Get("BoardNoClock"));
            }
            if (host.PcRecording != null && host.PcRecording())
                warnings.Add(WaterfallText.Get("BoardPcRecording"));
            if (host.PcLimited != null && host.PcLimited())
                warnings.Add(WaterfallText.Get("BoardPcLimited"));
            if (board.ObserveOnly)
                warnings.Add(WaterfallText.Get("BoardObserve"));

            if (warnings.Count > 0)
            {
                warningLabel.Text = string.Join("\n", warnings);
                warningLabel.Visible = true;
            }
            else
            {
                warningLabel.Text = "";
                warningLabel.Visible = false;
            }
        }

        private void UpdateControls()
        {
            bool known = board.Status != null && !busy
                && (link == null || link.State != BoardWaterfallLinkState.Refreshing);

            btnStart.Enabled = known && !board.ObserveOnly && !board.Status.Recording
                && !(host.PcLimited != null && host.PcLimited());
            btnStop.Enabled = known && !board.ObserveOnly && board.Status.Recording;

            bool hasRows = false;
            if (board.Segments != null)
            {
                for (int i = 0; i < board.Segments.Count; i++)
                {
                    if (board.Segments[i].Rows > 0) { hasRows = true; break; }
                }
            }
            bool archive = board.Config.HasSdArchive;
            if (!archive && rbArchive.Checked) rbLatest.Checked = true;
            rbArchive.Visible = archive;
            rbAll.Text = WaterfallText.Get(archive ? "BoardFlash" : "BoardAll");
            rbLatest.Enabled = rbAll.Enabled = rbArchive.Enabled = known && (TopLevel || link == null);
            btnFetch.Enabled = known && (hasRows || (archive && rbArchive.Checked && board.Segments != null)) && (TopLevel || link == null);   // the tab of a downloaded file has "Refresh"

            btnRefresh.Enabled = !busy && (link == null || link.State != BoardWaterfallLinkState.Refreshing);

            chkAuto.Enabled = link != null;
            periodBox.Enabled = link != null;

            // Period box maximum depends on the board interval.
            if (board.Status != null)
            {
                updating = true;
                periodBox.Maximum = Math.Max(1, BoardWaterfallLink.MaxPeriodMinutes(board.Status.IntervalSeconds, 750));
                updating = false;
                if (link != null && link.PeriodMinutes > periodBox.Maximum) link.PeriodMinutes = (int)periodBox.Maximum;
            }
            RaiseStateShown();
        }

        private string OutcomeText(BoardWaterfallOutcome outcome)
        {
            switch (outcome)
            {
                case BoardWaterfallOutcome.Done:
                    return null;
                case BoardWaterfallOutcome.NotSent:
                    return WaterfallText.Format("BoardNotSent", board.Error);
                case BoardWaterfallOutcome.Refused:
                    return WaterfallText.Format("BoardRefused", board.Error);
                case BoardWaterfallOutcome.Unknown:
                    return WaterfallText.Format("BoardUnknown", board.Error);
                case BoardWaterfallOutcome.OtherBoard:
                    return WaterfallText.Get("BoardOther");
            }
            return null;
        }

        private async void BtnStart_Click(object sender, EventArgs e)
        {
            if (host.PcLimited != null && host.PcLimited())   // the recording on the PC may have begun after the last refresh
            {
                ShowState();
                UpdateControls();
                return;
            }

            var shown = board.Status;   // a refresh of another tab may have cleared it
            if (shown == null) { ShowState(); UpdateControls(); return; }
            int? typed = WantedInterval;   // nothing typed: the interval of the board stays as it is
            string place = AskedPlace();
            if (place == null) return;
            if (!AppUi.AskYesNo(this, WaterfallText.Get("BoardStartAsk") + "\n\n" + Where, WaterfallText.Get("Title"), MessageBoxIcon.Question, false))
                return;

            string text = await Run(() =>
            {
                if (PlaceKey() != place) return WaterfallText.Get("BoardAddressChanged");
                board.Refresh();   // a failed list of segments does not stop a command: only the status is needed
                if (board.Status == null) return WaterfallText.Format("BoardNoAnswer", board.Error);
                // compared with a fresh status: the interval may have been changed on the board
                BoardWaterfallOutcome outcome = typed == null || typed.Value == board.Status.IntervalSeconds ? BoardWaterfallOutcome.Done : board.SetInterval(typed.Value);
                if (outcome == BoardWaterfallOutcome.Done) outcome = board.Start();
                if (outcome == BoardWaterfallOutcome.Done) WantedInterval = null;
                string result = OutcomeText(outcome);
                board.Refresh();
                return result;
            });
            if (!IsDisposed)
                resultLabel.Text = text ?? "";
        }

        private string placeShown;   // the address of the profile at the last request the panel has shown

        private string PlaceKey() => board.Config.Host + "|" + (string.IsNullOrWhiteSpace(board.Config.RestUrl) ? board.Config.RestPort.ToString(CultureInfo.InvariantCulture) : board.Config.RestUrl);

        // null: the address in the profile has changed since the panel was read, a command must not go
        private string AskedPlace()
        {
            board.Renew();
            string now = PlaceKey();
            if (placeShown == null || placeShown == now) return now;
            ReadState();
            AppUi.Report(WaterfallText.Get("BoardAddressChanged"), WaterfallText.Get("Title"), MessageBoxIcon.Exclamation);
            return null;
        }

        private async void BtnStop_Click(object sender, EventArgs e)
        {
            string place = AskedPlace();
            if (place == null) return;
            if (!AppUi.AskYesNo(this, WaterfallText.Get("BoardStopAsk") + "\n\n" + Where, WaterfallText.Get("Title"), MessageBoxIcon.Warning, true))
                return;

            string text = await Run(() =>
            {
                if (PlaceKey() != place) return WaterfallText.Get("BoardAddressChanged");
                BoardWaterfallOutcome outcome = board.Stop();
                string result = OutcomeText(outcome);
                board.Refresh();
                return result;
            });
            if (!IsDisposed)
                resultLabel.Text = text ?? "";
        }

        private async void BtnRefresh_Click(object sender, EventArgs e)
        {
            if (link != null)
            {
                await link.RefreshAsync();
            }
            else
            {
                string text = await Run(() =>
                {
                    board.Refresh();
                    return null;
                });
                if (!IsDisposed)
                    resultLabel.Text = text ?? "";
            }
        }

        private async void BtnFetch_Click(object sender, EventArgs e)
        {
            string suggested = "board_" + DateTime.Now.ToString("yyyy-MM-dd_HHmmss", CultureInfo.InvariantCulture) + ".aswf";
            string path = host.ChooseFile != null ? host.ChooseFile(suggested) : null;
            if (path == null) return;
            if (!InFlight.Add(path))
            {
                resultLabel.Text = WaterfallText.Get("BoardFileBusy");
                return;
            }
            try { await FetchTo(path); }
            finally { InFlight.Remove(path); }
        }

        private async Task FetchTo(string path)
        {
            bool includeSd = rbArchive.Checked;
            BoardWaterfallFile file = null;

            if (File.Exists(path))
            {
                string text = await Run(() =>
                {
                    try
                    {
                        file = BoardWaterfallFile.Open(path, CancellationToken.None);
                        if (includeSd && file.Since != 0) return WaterfallText.Get("BoardArchiveNew");
                        return null;
                    }
                    catch (BoardWaterfallRejected)
                    {
                        throw new Exception(WaterfallText.Format("BoardForeignFile", Path.GetFileName(path)));
                    }
                });
                if (IsDisposed) return;
                resultLabel.Text = text ?? "";
                if (text != null) return;
                // another board has answered, the window says so
                if (board.Status == null || board.Segments == null) return;
            }
            else
            {
                double[] calibration = null, boardScale = null;
                string serial = null;
                string text = await Run(() =>
                {
                    if (!board.ReadDevice(out calibration, out serial))
                        throw new Exception(WaterfallText.Format("BoardNoAnswer", board.Error));
                    return null;
                });
                if (IsDisposed) return;
                resultLabel.Text = text ?? "";
                if (text != null) return;
                // another board has answered, the window says so
                if (board.Status == null || board.Segments == null) return;

                if (calibration != null && calibration.Length > 0)
                {
                    var parts = new string[calibration.Length];
                    for (int i = 0; i < calibration.Length; i++)
                        parts[i] = calibration[i].ToString("G6", CultureInfo.InvariantCulture);
                    string coeffs = string.Join("; ", parts);
                    boardScale = calibration;   // kept even when the user does not want it as the calibration
                    if (!AppUi.AskYesNo(this, WaterfallText.Format("BoardCalibrationAsk", coeffs), WaterfallText.Get("Title"), MessageBoxIcon.Question, false))
                        calibration = null;
                }

                long since = rbLatest.Checked ? BoardWaterfallLink.LatestSince(board.Status, board.Segments) : 0;
                try
                {
                    double[] cal = calibration ?? new double[0];
                    file = BoardWaterfallFile.New(path, cal, serial, board.Config.BoardMac, since);
                    file.KeepScale(boardScale);
                }
                catch (Exception ex)
                {
                    resultLabel.Text = ex.Message;
                    return;
                }
            }

            // Let go the old link without disposing it; it belongs to its tab.
            Attach(null);

            var newLink = new BoardWaterfallLink(board, gate, file) { IncludeSd = includeSd };
            Attach(newLink);

            await newLink.RefreshAsync();

            // the window may have been closed during the download
            if (IsDisposed || newLink.File.Rows == 0 || host.OpenFile == null || !host.OpenFile(path, newLink))
            {
                newLink.Dispose();
                if (!IsDisposed && ReferenceEquals(link, newLink)) Attach(null);
                if (!IsDisposed && TopLevel && !Visible) Close();   // hidden and nothing to keep it for
            }
        }

        private void Attach(BoardWaterfallLink value)
        {
            if (link != null)
                link.Changed -= LinkChanged;

            link = value;

            if (link != null)
                link.Changed += LinkChanged;

            updating = true;
            chkAuto.Checked = false;
            updating = false;

            UpdateControls();
        }

        internal void Release(BoardWaterfallLink closed)
        {
            if (!ReferenceEquals(closed, link)) return;   // a tab of another window
            Attach(null);
            if (TopLevel && !Visible) Close();
        }

        // The link of an open tab goes on: the hidden window keeps the queue of requests to the board that they share.
        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (e.CloseReason == CloseReason.UserClosing && Visible && (link != null || busy))
            {
                e.Cancel = true;
                Hide();
            }
            base.OnFormClosing(e);
        }

        private void LinkChanged()
        {
            if (IsDisposed) return;
            if (InvokeRequired)
            {
                BeginInvoke(new Action(LinkChanged));
                return;
            }
            if (link == null) return;   // the link was let go while the call was waiting

            string text = "";
            switch (link.State)
            {
                case BoardWaterfallLinkState.Refreshing:
                    text = WaterfallText.Format("BoardProgress", link.Done, link.Total);
                    break;
                case BoardWaterfallLinkState.Done:
                    text = WaterfallText.Format("BoardDone",
                        link.LastTime.Value.ToString("HH:mm:ss", CultureInfo.InvariantCulture),
                        link.Last.Rows,
                        link.File.Rows);
                    if (link.File.Rows == 0 && link.Last.Gone == 0 && (link.Last.Rejected == null || link.Last.Rejected.Count == 0)) text = WaterfallText.Get("BoardNoRows");
                    if (!string.IsNullOrEmpty(link.Last.Warning)) text += "\n" + link.Last.Warning;
                    if (link.Last.Gone > 0)
                        text += "\n" + WaterfallText.Format("BoardGone", link.Last.Gone);
                    if (link.Last.Rejected != null && link.Last.Rejected.Count > 0)
                        text += "\n" + WaterfallText.Format("BoardRejected", string.Join(", ", link.Last.Rejected));
                    break;
                case BoardWaterfallLinkState.NoAnswer:
                    text = WaterfallText.Format("BoardNoAnswer", link.Error);
                    break;
                case BoardWaterfallLinkState.OtherBoard:
                    text = WaterfallText.Get("BoardOther");
                    break;
                case BoardWaterfallLinkState.CalibrationChanged:
                case BoardWaterfallLinkState.OtherDevice:
                    text = WaterfallText.Get(link.State == BoardWaterfallLinkState.OtherDevice ? "BoardOtherDevice" : "BoardCalibrationChanged");
                    updating = true;
                    chkAuto.Checked = false;
                    updating = false;
                    break;
                case BoardWaterfallLinkState.Failed:
                    text = link.Error == null
                        ? WaterfallText.Get("BoardBusy")
                        : WaterfallText.Format("BoardFailed", link.Error);
                    break;
                case BoardWaterfallLinkState.Idle:
                    text = "";
                    break;
            }

            resultLabel.Text = text;

            if (link.State != BoardWaterfallLinkState.Refreshing)
            {
                SavePlaceIfFound();
                ShowState();
            }

            UpdateControls();
        }

        private void ChkAuto_CheckedChanged(object sender, EventArgs e)
        {
            if (updating) return;
            if (link != null)
                link.PeriodMinutes = chkAuto.Checked ? (int)periodBox.Value : 0;
        }

        private void PeriodBox_ValueChanged(object sender, EventArgs e)
        {
            if (updating) return;
            if (link != null && chkAuto.Checked)
                link.PeriodMinutes = (int)periodBox.Value;
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            if (link != null)
                link.Changed -= LinkChanged;
            // Do not dispose the link; it belongs to its tab.
            base.OnFormClosed(e);
        }
    }
}
