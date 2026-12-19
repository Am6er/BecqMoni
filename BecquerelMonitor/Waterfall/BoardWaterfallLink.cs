using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace BecquerelMonitor
{
    internal enum BoardWaterfallLinkState
    {
        Idle,
        Refreshing,
        Done,
        NoAnswer,
        OtherBoard,
        CalibrationChanged,
        OtherDevice,
        Failed
    }

    internal sealed class BoardWaterfallLink : IDisposable
    {
        private sealed class WorkOutcome
        {
            public BoardWaterfallLinkState State = BoardWaterfallLinkState.Failed;
            public string Error;
            public BoardWaterfallSyncResult Result;
        }

        private readonly BoardWaterfallBoard _board;
        private readonly SemaphoreSlim _gate;
        private readonly BoardWaterfallFile _file;
        private readonly SynchronizationContext _syncContext;

        private readonly CancellationTokenSource _cts;
        private BoardWaterfallSync _sync;
        private string _workFolder;
        private System.Windows.Forms.Timer _timer;
        private int _periodMinutes;
        private bool _disposed;
        private bool _refreshing;

        internal BoardWaterfallLink(
            BoardWaterfallBoard board,
            SemaphoreSlim gate,
            BoardWaterfallFile file)
        {
            _board = board;
            _gate = gate;
            _file = file;
            _syncContext = SynchronizationContext.Current;
            _cts = new CancellationTokenSource();
        }

        internal BoardWaterfallFile File
        {
            get { return _file; }
        }

        internal bool IncludeSd { get; set; }

        internal BoardWaterfallLinkState State { get; private set; }

        internal string Error { get; private set; }

        internal BoardWaterfallSyncResult Last { get; private set; }

        internal DateTime? LastTime { get; private set; }

        internal int Done { get; private set; }

        internal int Total { get; private set; }

        internal event Action Changed;

        internal int PeriodMinutes
        {
            get { return _periodMinutes; }
            set
            {
                if (value < 0 || value > 1440)
                    throw new ArgumentOutOfRangeException();
                _periodMinutes = value;
                RestartTimer();
            }
        }

        internal static int MaxPeriodMinutes(int intervalSeconds, int historyRows)
        {
            int minutes = (int)(0.4 * intervalSeconds * historyRows / 60);
            if (minutes < 1)
                minutes = 1;
            if (minutes > 1440)
                minutes = 1440;
            return minutes;
        }

        // The board time from which the rows of its last recording begin, 0: not known, take everything.
        internal static long LatestSince(BoardWaterfallStatus status, List<BoardWaterfallSegment> segments)
        {
            if (status.StartedAt <= 0)
                return 0;
            for (int i = 0; i < segments.Count; i++)
            {
                if (segments[i].StartedAt <= 0 || segments[i].StartedAt >= status.StartedAt)
                    return status.StartedAt;
            }
            return 0;
        }

        internal async Task RefreshAsync()
        {
            if (_disposed || _refreshing)
                return;

            _refreshing = true;
            State = BoardWaterfallLinkState.Refreshing;
            Done = 0;
            Total = 0;
            RaiseChanged();

            // One sync and one folder per link, created at the first refresh.
            if (_sync == null)
            {
                _workFolder = Path.Combine(Path.GetTempPath(), "BecqMoni-" + Guid.NewGuid().ToString("N"));
                _sync = new BoardWaterfallSync(_board.Client, _file, _workFolder) { IncludeSd = IncludeSd };
                _sync.Progress = (done, total) =>
                {
                    if (_disposed)
                        return;
                    _syncContext.Post(_ =>
                    {
                        if (_disposed)
                            return;
                        Done = done;
                        Total = total;
                        RaiseChanged();
                    }, null);
                };
            }

            BoardWaterfallLinkState newState = BoardWaterfallLinkState.Failed;
            string newError = null;
            BoardWaterfallSyncResult newLast = null;

            try
            {
                await _gate.WaitAsync(_cts.Token);
                try
                {
                    _board.Renew();
                    WorkOutcome outcome = await Task.Run(() => DoWork(_cts.Token), _cts.Token);

                    if (outcome.Result != null)
                    {
                        newLast = outcome.Result;
                        if (outcome.Result.Complete)
                            newState = BoardWaterfallLinkState.Done;
                        else if (outcome.Result.Cancelled)
                            newState = BoardWaterfallLinkState.Idle;
                        else
                        {
                            newState = BoardWaterfallLinkState.Failed;
                            newError = outcome.Result.Error;   // null: the board was only busy
                        }
                    }
                    else
                    {
                        newState = outcome.State;
                        newError = outcome.Error;
                    }
                }
                finally
                {
                    _gate.Release();
                }
            }
            catch (OperationCanceledException)
            {
                newState = BoardWaterfallLinkState.Idle;
            }
            catch (Exception ex)
            {
                newState = BoardWaterfallLinkState.Failed;
                newError = ex.Message;
            }
            finally
            {
                _refreshing = false;
            }

            if (_disposed)
            {
                // The folder is deleted here because it was still in use at Dispose time.
                if (_workFolder != null)
                {
                    DeleteFolder(_workFolder);
                    _workFolder = null;
                }
                return;
            }

            State = newState;
            Error = newError;
            Last = newLast;
            LastTime = DateTime.Now;

            if (newState == BoardWaterfallLinkState.CalibrationChanged || newState == BoardWaterfallLinkState.OtherDevice)
                PeriodMinutes = 0;

            RaiseChanged();
        }

        public void Dispose()
        {
            if (_disposed)
                return;
            _disposed = true;

            _cts.Cancel();   // not disposed: the worker thread may still wait on its token

            if (_timer != null)
            {
                _timer.Stop();
                _timer.Dispose();
                _timer = null;
            }

            Changed = null;

            // Delete the folder here only when no refresh is still running.
            if (!_refreshing && _workFolder != null)
            {
                DeleteFolder(_workFolder);
                _workFolder = null;
            }
        }

        private WorkOutcome DoWork(CancellationToken token)
        {
            // Step 1: read the board state.
            if (!_board.Refresh())
            {
                if (_board.Place == AtomSpectraBoardLocator.Place.OtherBoard)
                    return new WorkOutcome { State = BoardWaterfallLinkState.OtherBoard, Error = _board.Error };
                return new WorkOutcome { State = BoardWaterfallLinkState.NoAnswer, Error = _board.Error };
            }

            // Step 2: the file goes on only with its own board, spectrometer and calibration.
            if (!string.IsNullOrEmpty(_file.Mac) &&
                (_board.Place == AtomSpectraBoardLocator.Place.Unknown ||
                 AtomSpectraBoardMac.Compare(_file.Mac, _board.Config.BoardMac) != AtomSpectraBoardMac.Match.Same))
                return new WorkOutcome { State = BoardWaterfallLinkState.OtherDevice };
            if (!string.IsNullOrEmpty(_file.Serial) || _file.Calibration.Length > 0)
            {
                double[] cal;
                string serial;
                if (!_board.ReadDevice(out cal, out serial))
                    return new WorkOutcome { State = BoardWaterfallLinkState.NoAnswer, Error = _board.Error };

                if (!string.IsNullOrEmpty(_file.Serial) && !string.IsNullOrEmpty(serial) && serial != _file.Serial)
                    return new WorkOutcome { State = BoardWaterfallLinkState.OtherDevice };

                // A null or empty answer means the spectrometer is not attached; not a change.
                if (_file.Calibration.Length > 0 && cal != null && cal.Length > 0 && !BoardWaterfallFile.SameCalibration(cal, _file.Calibration))
                    return new WorkOutcome { State = BoardWaterfallLinkState.CalibrationChanged };
            }

            // Step 3: hand the current client to the sync and run.
            Directory.CreateDirectory(_workFolder);
            _sync.Client = _board.Client;
            // A firmware change can revoke archive access while this tab remains open.
            _sync.IncludeSd = IncludeSd && _board.Config.HasSdArchive;
            BoardWaterfallSyncResult result = _sync.Run(token);
            if (IncludeSd && !_sync.IncludeSd) result.Warning = WaterfallText.Get("BoardSdUnavailable");
            return new WorkOutcome { Result = result };
        }

        private void RestartTimer()
        {
            if (_timer != null)
            {
                _timer.Stop();
                _timer.Dispose();
                _timer = null;
            }

            if (_periodMinutes > 0 && !_disposed)
            {
                _timer = new System.Windows.Forms.Timer();
                _timer.Interval = _periodMinutes * 60 * 1000;
                _timer.Tick += OnTimerTick;
                _timer.Start();
            }
        }

        private void OnTimerTick(object sender, EventArgs e)
        {
            if (!_disposed && !_refreshing)
                _ = RefreshAsync();
        }

        private void RaiseChanged()
        {
            Action handler = Changed;
            if (handler != null)
                handler();
        }

        private static void DeleteFolder(string path)
        {
            try
            {
                Directory.Delete(path, true);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }
}
