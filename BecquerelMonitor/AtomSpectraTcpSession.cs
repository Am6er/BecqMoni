// The command life cycle of one AtomSpectra TCP measurement (start, stop, clear, detach) over one
// AtomSpectraTcpAcquisition, kept free of WinForms so tests drive it against a mock board.
// The board serves ONE client: the hosts held by this process are registered, and a second
// measurement on the same board is refused at once instead of being turned away by the board.
// Spectrum resets: -rst is sent only by a new document's Start and by an explicit Clear; the
// automatic reconnect sends only -sta (or the deferred -sto), never -rst.
// A drop of the board's counters that is not our own -rst (a reset from the web page, the button, a power cycle) is never
// written over the document: the snapshots stop and BoardReset is raised (as REST, AtomSpectraRestGuard).

using BecquerelMonitor.Properties;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Threading;

namespace BecquerelMonitor
{
    public enum AtomSpectraTcpBeginOutcome
    {
        Started,
        NoHost,
        HostBusy,
        ConnectFailed,
        NoAnswer,
        LinkClosed,
        Cancelled,      // REST: "Cancel" in the Start dialog
        Refused         // REST: a headless run cannot ask, and the board holds less than the document
    }

    // What the probe at Start saw of the board (the stream of the bridge, no command sent).
    public enum AtomSpectraTcpBoardState
    {
        NotProbed,      // no probe: an explicit Clear waits
        Silent,         // no complete cycle in ProbeMs: nothing is known about the board
        Uncertain,      // one sample, or two close ones with the same time: counting or stopped is not known
        Counting,
        Stopped
    }

    // Why a Start without a window was refused (the controller picks the text).
    public enum AtomSpectraTcpRefusal
    {
        None,
        StoppedWithData,
        Unknown,        // the bridge did not show the analyzer's state (Silent / Uncertain)
        BehindDocument,
        ClearPending,   // a Clear waits for this Start, but the board holds an acquisition that Clear did not see (counted on, reset since)
        IncompatibleChannels,
        ChannelOverflow,
        AcquisitionChanged
    }

    // The board's counters went down without our -rst: the numbers before and after (Channel: the first channel that went down, -1: none).
    public sealed class AtomSpectraTcpBoardResetArgs : EventArgs
    {
        public long TimeBefore { get; private set; }
        public long TimeNow { get; private set; }
        public long TotalBefore { get; private set; }
        public long TotalNow { get; private set; }
        public int Channel { get; private set; }

        public AtomSpectraTcpBoardResetArgs(long timeBefore, long timeNow, long totalBefore, long totalNow, int channel)
        {
            TimeBefore = timeBefore;
            TimeNow = timeNow;
            TotalBefore = totalBefore;
            TotalNow = totalNow;
            Channel = channel;
        }

        public string LogText()
        {
            return "time " + TimeBefore.ToString(CultureInfo.InvariantCulture) + " -> " + TimeNow.ToString(CultureInfo.InvariantCulture)
                + " s, total " + TotalBefore.ToString(CultureInfo.InvariantCulture) + " -> " + TotalNow.ToString(CultureInfo.InvariantCulture)
                + (Channel >= 0 ? ", channel " + Channel.ToString(CultureInfo.InvariantCulture) + " went down" : "");
        }
    }

    public enum AtomSpectraTcpStopOutcome
    {
        NotRunning,
        Stopped,
        StoppedAfterReconnect,
        Deferred,
        Detached,       // REST: joined or observe-only acquisition, -sto not sent, polling stopped
        Unconfirmed     // -sto was sent but no clear answer came back; not repeated
    }

    public sealed partial class AtomSpectraTcpSession : IAtomSpectraSession
    {
        // IAtomSpectraSession. "Continue" on a counting board joins it (no command); the stream carries
        // the board's ACCUMULATED histogram and time (AtomSpectraTcpDeviceController.UpdateHistogram copies them), so joining is real.
        public string TransportName { get { return "TCP"; } }
        public bool JoinedRunning { get { return joinedRunning; } }
        public double ElapsedAtBeginSeconds { get { return elapsedAtBegin; } }

        // A Start on a board with data, or into a document with data, asks "Continue / Start over / Replace / Cancel" (the REST dialog);
        // null = no window to ask (headless runs, the TCP suite): the REST rules without windows: a counting board is joined
        // (nothing sent), a stopped board with data is refused (HeadlessAsk, nothing sent), an empty board gets -sta only; no reset without an answer.
        public Func<AtomSpectraRestStartQuestion, AtomSpectraRestStartChoice> Ask { get; set; }
        public const int ProbeMs = 2500;   // the bridge sends a status packet about once a second
        // Two samples this far apart with the same board time = a stopped board; closer ones (or one) tell nothing.
        public const int ProbeSpanMs = 1500;
        // Four probe windows = about ten cycles of the bridge (one a second): no complete cycle for this long while the socket
        // stays open is a lost link (the acquisition reconnects as on any loss). The same span bounds our own reset: a drop of
        // the counters this long after a -rst we sent is a reset from outside.
        public const int NoDataLinkLostMs = 4 * ProbeMs;
        public const int OwnResetWindowMs = 4 * ProbeMs;
        bool joinedRunning;
        bool replaced;   // "Replace document spectrum": the guard starts from the board as the probe saw it, not from the document
        double elapsedAtBegin;
        public bool ReplacedDocument { get { return replaced; } }
        // "Replace": the board's snapshot the Start question showed (the last one of the probe), taken into the document at once; null otherwise
        public AtomSpectraTcpDataReadyArgs ReplacedSnapshot { get { return replaced ? probeSnapshot : null; } }

        // What the document holds at Start (set by the controller, as REST): the question shows it, "Continue" is refused
        // when the board holds less, and the document is the first reference of the reset guard.
        public long DocumentSeconds { get; set; }
        internal int[] DocumentBins { get; set; }
        internal bool CanFinishStart
        {
            get { lock (guardLock) return acquisition != null && guardArmed && !guardTripped; }
        }
        public long DocumentCounts { get; set; }
        public AtomSpectraTcpBoardState BoardState { get; private set; }
        public AtomSpectraTcpRefusal Refusal { get; private set; }
        // Stop sent -sto on a live link and got no answer (the controller says so instead of "no connection").
        public bool StopUnanswered { get; private set; }

        // The reset guard: the last snapshot given to the document; armed by a successful Begin, disarmed by Stop/Detach/Close.
        readonly object guardLock = new object();
        bool guardArmed, guardTripped, guardHasLast;
        AtomSpectraTcpAcquisition.ClearRequest clearRequest;
        bool clearObserved;
        long guardTime, guardTotal;
        int[] guardBins;
        int[] guardRaw;
        bool continuousSample;
        long guardAtMs;
        int guardInvalid;
        // The board as the probe saw it at Start (the first reference of the guard, for every plan but Restart), and the last
        // board numbers known (the probe, then every snapshot given to the document).
        long probeTime, probeTotal, boardTime, boardTotal;
        int[] probeBins;
        AtomSpectraTcpDataReadyArgs lastBeforeStart;
        bool startChanged, awaitingChoice;
        AtomSpectraTcpDataReadyArgs probeSnapshot;   // the last snapshot of the probe (ReplacedSnapshot)
        // What the board held when a Clear that is not sent now was asked for (the last board numbers known then): the reset waits for
        // the next Start and goes without a question only to a board that still holds that (ClearStillHolds)
        long clearSeenTime, clearSeenTotal;

        // The board's counters went down without our -rst: raised once, on the reader thread; no snapshot is given after it.
        public event EventHandler<AtomSpectraTcpBoardResetArgs> BoardReset;

        // The board's last known time and counts (the Clear question shows them).
        public long BoardSeconds { get { lock (guardLock) return boardTime; } }
        public long BoardCounts { get { lock (guardLock) return boardTotal; } }

        // True when Clear sends nothing now (no open acquisition): the reset waits for the next Start (resetOnNextStart, see Clear).
        public bool ClearDeferred { get { return acquisition == null; } }

        public const int ConnectTimeoutMs = 1500;
        public const int StopReconnectWaitMs = ConnectTimeoutMs + AtomSpectraTcpAcquisition.ReconnectStopReplyMs + 200;
        public const int DefaultReconnectDelayMs = 60000;

        static readonly object registryLock = new object();
        static readonly Dictionary<string, int> hostsInUse = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        static readonly HashSet<string> hostsStarting = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        static readonly List<KeyValuePair<string, AtomSpectraTcpAcquisition>> orphans = new List<KeyValuePair<string, AtomSpectraTcpAcquisition>>();

        readonly string host;
        readonly int port;
        readonly int reconnectDelayMs;
        readonly int keepAliveMs;
        readonly Func<IAtomSpectraTcpTransport> transportFactory;

        AtomSpectraTcpAcquisition acquisition;
        bool registered;
        bool resetOnNextStart;
        bool disposed;
        string lastError;

        public AtomSpectraTcpSession(string host, int port, int reconnectDelayMs, int keepAliveMs, Func<IAtomSpectraTcpTransport> transportFactory)
        {
            this.host = (host ?? string.Empty).Trim();
            this.port = port;
            this.reconnectDelayMs = reconnectDelayMs;
            this.keepAliveMs = keepAliveMs;

            if (transportFactory == null)
            {
                string h = this.host;
                int p = this.port;
                transportFactory = () => new AtomSpectraTcpTransport(h, p, ConnectTimeoutMs);
            }
            this.transportFactory = transportFactory;
        }

        public string Host
        {
            get { return host; }
        }

        public int Port
        {
            get { return port; }
        }

        public bool IsConnected
        {
            get { return acquisition != null && acquisition.IsConnected; }
        }

        public bool IsLinkLost
        {
            get { return acquisition != null && acquisition.IsLinkLost; }
        }

        public bool IsOpen
        {
            get { return acquisition != null; }
        }

        public string LastError
        {
            get { return lastError; }
        }

        public bool ResetOnNextStart
        {
            get { return resetOnNextStart; }
        }

        // The controller hands over a reset that a closed session of the same document still owed, with what the board held at that
        // Clear (ClearSeenSeconds / ClearSeenCounts of the closed session): the next Start resets a board that still holds it, asks otherwise.
        public void RequestResetOnNextStart(long seenSeconds, long seenCounts)
        {
            resetOnNextStart = true;
            lock (guardLock)
            {
                clearSeenTime = seenSeconds;
                clearSeenTotal = seenCounts;
            }
        }

        // What the board held when the Clear that waits for the next Start was asked for (carried with that reset to a new session).
        public long ClearSeenSeconds { get { lock (guardLock) return clearSeenTime; } }
        public long ClearSeenCounts { get { lock (guardLock) return clearSeenTotal; } }

        // The time by which a board stopped by our -sto may be ahead of the last snapshot we saw (-sto goes after it, up to a cycle of the
        // bridge later): the board still holds what the Clear saw within it.
        public const int ClearSlackSeconds = 5;

        void RememberClear()
        {
            lock (guardLock)
            {
                clearSeenTime = boardTime;
                clearSeenTotal = boardTotal;
            }
        }

        // O3: the reset a Clear left for this Start goes without a question only to a board that still holds what that Clear saw: a silent
        // bridge (nothing is known, the Clear was the user's own word), an empty board, or a board that stands at the numbers of the Clear -
        // its time not lower and at most ClearSlackSeconds later, its counts not lower and grown at most as in that time at the rate seen.
        // A board that counts, counted on since or was reset since holds an acquisition the Clear never saw (someone else's, or one resumed
        // meanwhile; a Clear before any Start saw nothing at all): the Start question decides, without a window nothing is sent.
        bool ClearStillHolds(AtomSpectraRestBoardSample board)
        {
            if (BoardState == AtomSpectraTcpBoardState.Silent || !AtomSpectraRestPolicy.BoardHasData(board)) return true;
            long seenTime, seenTotal;
            lock (guardLock)
            {
                seenTime = clearSeenTime;
                seenTotal = clearSeenTotal;
            }
            long later = board.Time - seenTime;
            long rate = seenTotal / Math.Max(1L, seenTime) + 1;   // counts a second, at least 1
            return BoardState == AtomSpectraTcpBoardState.Stopped && later >= 0 && later <= ClearSlackSeconds
                && board.Total >= seenTotal && board.Total - seenTotal <= 2 * rate * (later + 1);
        }

        public event EventHandler<AtomSpectraTcpDataReadyArgs> DataReady;
        public event EventHandler LinkLost;

        public static string HostKey(string host, int port)
        {
            return (host ?? string.Empty).Trim() + ":" + port.ToString(CultureInfo.InvariantCulture);
        }

        static readonly List<AtomSpectraTcpSession> liveSessions = new List<AtomSpectraTcpSession>();

        // The open session of this bridge, if any (the settings console sends commands through it instead of a second connection).
        public static AtomSpectraTcpSession FindLive(string host, int port)
        {
            string key = HostKey(host, port);
            lock (registryLock)
            {
                return liveSessions.FirstOrDefault(s => HostKey(s.host, s.port) == key && s.IsConnected);
            }
        }

        public static bool IsHostInUse(string host, int port)
        {
            string key = HostKey(host, port);
            lock (registryLock)
            {
                return hostsInUse.ContainsKey(key);
            }
        }

        public static int OrphanCount(string host, int port)
        {
            string key = HostKey(host, port);
            List<AtomSpectraTcpAcquisition> toDispose = new List<AtomSpectraTcpAcquisition>();
            int count = 0;

            lock (registryLock)
            {
                for (int i = orphans.Count - 1; i >= 0; i--)
                {
                    if (orphans[i].Key != key)
                    {
                        continue;
                    }

                    AtomSpectraTcpAcquisition a = orphans[i].Value;
                    if (a.WaitExit(0))
                    {
                        toDispose.Add(a);
                        orphans.RemoveAt(i);
                    }
                    else
                    {
                        count++;
                    }
                }
            }

            foreach (AtomSpectraTcpAcquisition a in toDispose)
            {
                try
                {
                    a.Dispose();
                }
                catch (Exception ex)
                {
                    Trace.WriteLine("Orphan dispose failed: " + ex.Message);
                }
            }

            return count;
        }

        public AtomSpectraTcpBeginOutcome Begin(bool newDocument, int commandTimeoutMs)
        {
            DisarmGuard();
            Refusal = AtomSpectraTcpRefusal.None;
            StopUnanswered = false;
            if (host.Length == 0)
            {
                return AtomSpectraTcpBeginOutcome.NoHost;
            }

            string key = HostKey(host, port);
            lock (registryLock)
            {
                if (!hostsStarting.Add(key)) return AtomSpectraTcpBeginOutcome.HostBusy;
            }
            try
            {
                return BeginWithDeferredStop(newDocument, commandTimeoutMs);
            }
            finally
            {
                lock (registryLock) hostsStarting.Remove(key);
            }
        }

        private AtomSpectraTcpBeginOutcome BeginWithDeferredStop(bool newDocument, int commandTimeoutMs)
        {
            bool pendingReset = TakeOrphans(out bool pendingStop);
            if (pendingReset)
            {
                resetOnNextStart = true;
            }

            bool started = false;
            try
            {
                var outcome = BeginAcquisition(newDocument, commandTimeoutMs);
                started = outcome == AtomSpectraTcpBeginOutcome.Started;
                return outcome;
            }
            catch
            {
                Close();
                throw;
            }
            finally
            {
                if (pendingStop)
                {
                    if (started)
                    {
                        AtomSpectraTcpLog.Info("Session", "a successful Start superseded the deferred -sto for " + HostKey(host, port));
                    }
                    else
                    {
                        RestoreDeferredStop(pendingReset);
                    }
                }
            }
        }

        private AtomSpectraTcpBeginOutcome BeginAcquisition(bool newDocument, int commandTimeoutMs)
        {
            if (acquisition == null || !acquisition.IsConnected)
            {
                Close();

                if (IsHostInUse(host, port))
                {
                    AtomSpectraTcpLog.Warn("Session", "board busy: " + HostKey(host, port) + " is already used by another measurement");
                    lastError = "busy";
                    return AtomSpectraTcpBeginOutcome.HostBusy;
                }

                acquisition = new AtomSpectraTcpAcquisition(transportFactory, reconnectDelayMs, keepAliveMs, HostKey(host, port));
                acquisition.DataReady += OnData;
                acquisition.ConnectionLost += OnLost;
                acquisition.Start();

                string key = HostKey(host, port);
                lock (registryLock)
                {
                    int current;
                    if (hostsInUse.TryGetValue(key, out current))
                    {
                        hostsInUse[key] = current + 1;
                    }
                    else
                    {
                        hostsInUse[key] = 1;
                    }
                    liveSessions.Add(this);   // the settings console sends through an open session (FindLive)
                }
                registered = true;

                if (!acquisition.WaitFirstAttempt(ConnectTimeoutMs + 500))
                {
                    lastError = acquisition.LastError ?? string.Format(CultureInfo.InvariantCulture, Resources.AtomSpectraTcpErrTimeout, ConnectTimeoutMs + 500);
                    Close();
                    return AtomSpectraTcpBeginOutcome.ConnectFailed;
                }
            }

            bool accepted = true;
            lock (guardLock)
            {
                lastBeforeStart = null;
                startChanged = awaitingChoice = false;
            }
            AtomSpectraRestStartPlan plan = PlanTcpStart(newDocument);   // was "-sto, -rst for every new document"
            if (plan == AtomSpectraRestStartPlan.Cancel)
            {
                Close();
                return AtomSpectraTcpBeginOutcome.Cancelled;
            }
            if (plan == AtomSpectraRestStartPlan.Ask)
            {
                // no window to ask in and the board is stopped with data (or its state is not known): refused, nothing is sent to it
                if (Refusal == AtomSpectraTcpRefusal.None) Refusal = AtomSpectraTcpRefusal.StoppedWithData;
                lastError = Refusal == AtomSpectraTcpRefusal.Unknown
                    ? "the bridge did not show the state of the analyzer, and there is no window to ask what to do; nothing was sent to the board"
                    : Refusal == AtomSpectraTcpRefusal.ClearPending
                    ? "a Clear waits for this Start, but the analyzer holds an acquisition that Clear did not see, and there is no window to ask whether to reset it; nothing was sent to the board"
                    : "the analyzer is stopped and holds a measurement, and there is no window to ask what to do with it; nothing was sent to the board";
                AtomSpectraTcpLog.Warn("Session", "TCP Start refused: " + lastError);
                Close();
                return AtomSpectraTcpBeginOutcome.Refused;
            }
            if (plan == AtomSpectraRestStartPlan.RefuseHeadless)
            {
                // the board holds less than the document and there is no window to ask: refused, nothing is sent to it
                if (Refusal == AtomSpectraTcpRefusal.IncompatibleChannels || Refusal == AtomSpectraTcpRefusal.ChannelOverflow)
                {
                    Close();
                    return AtomSpectraTcpBeginOutcome.Refused;
                }
                Refusal = AtomSpectraTcpRefusal.BehindDocument;
                lastError = "the analyzer holds less than the document, and there is no window to ask what to do; nothing was sent to the board";
                AtomSpectraTcpLog.Warn("Session", "TCP Start refused: " + lastError);
                Close();
                return AtomSpectraTcpBeginOutcome.Refused;
            }
            if (StartChanged()) return RefuseChangedStart();
            if (plan == AtomSpectraRestStartPlan.Restart)
            {
                accepted = Command("-sto", commandTimeoutMs);
                lock (guardLock)
                {
                    awaitingChoice = false;
                    lastBeforeStart = null; // the following reset is ours
                }
                if (StartChanged()) return RefuseChangedStart();
                if (accepted) accepted = Command("-rst", commandTimeoutMs);
                if (accepted)
                {
                    resetOnNextStart = false;
                }
            }

            lock (guardLock) awaitingChoice = false;
            if (StartChanged()) return RefuseChangedStart();
            if (accepted && plan != AtomSpectraRestStartPlan.Join) accepted = Command("-sta", commandTimeoutMs);   // Join: the board is not touched

            if (!accepted)
            {
                AtomSpectraTcpBeginOutcome outcome = acquisition.IsLinkLost ? AtomSpectraTcpBeginOutcome.LinkClosed : AtomSpectraTcpBeginOutcome.NoAnswer;
                lastError = acquisition.LastError;
                Close();
                return outcome;
            }

            if (StartChanged()) return RefuseChangedStart();
            resetOnNextStart = false;   // done by Restart, or answered otherwise in the Start question (O3): the Clear is settled

            // never -rst on an automatic reconnect
            acquisition.CommandOnReconnect = "-sta";
            if (plan == AtomSpectraRestStartPlan.Join) acquisition.CommandOnReconnect = null;   // a joined acquisition is not touched on reconnect either
            // The probe runs before the user's choice and before the reply to -sta.
            // Publish its last accepted snapshot once, before arming delivery on the
            // reader thread. Restart discards the probe. Replace has its own handoff.
            if (plan != AtomSpectraRestStartPlan.Restart && !replaced && probeSnapshot != null
                && probeTime >= DocumentSeconds && probeTotal >= DocumentCounts)
                DataReady?.Invoke(this, probeSnapshot);
            ArmGuard();
            joinedRunning = plan == AtomSpectraRestStartPlan.Join;
            acquisition.NoDataLimitMs = NoDataLinkLostMs;
            return AtomSpectraTcpBeginOutcome.Started;
        }

        bool StartChanged()
        {
            lock (guardLock) return startChanged || acquisition == null;
        }

        AtomSpectraTcpBeginOutcome RefuseChangedStart()
        {
            Refusal = AtomSpectraTcpRefusal.AcquisitionChanged;
            replaced = false;
            lastError = "TCP acquisition changed during start";
            AtomSpectraTcpLog.Warn("Session", lastError);
            Close();
            return AtomSpectraTcpBeginOutcome.Refused;
        }

        // Status samples of the stream (board time, counts) until two are >= 1.5 s apart or waitMs passes; no command is sent.
        private AtomSpectraRestBoardSample[] ProbeBoard(int waitMs)
        {
            var samples = new List<AtomSpectraRestBoardSample>();
            var snapshots = new List<AtomSpectraTcpDataReadyArgs>();
            Stopwatch sw = Stopwatch.StartNew();
            EventHandler<AtomSpectraTcpDataReadyArgs> h = (o, e) =>
            {
                // the channels too: the guard starts from them, Replace takes them, the question checks that they fold into the document
                lock (samples)
                {
                    samples.Add(new AtomSpectraRestBoardSample { HasData = true, Time = e.ElapsedTime, Total = e.Histogram.Sum(x => (long)x), AtMs = sw.ElapsedMilliseconds, Bins = e.Histogram });
                    snapshots.Add(e);
                    lock (guardLock) lastBeforeStart = e;
                }
            };
            acquisition.DataReady += h;
            try
            {
                while (sw.ElapsedMilliseconds < waitMs)
                {
                    lock (samples) if (samples.Count >= 2 && samples[samples.Count - 1].AtMs - samples[0].AtMs >= 1500) break;
                    System.Threading.Thread.Sleep(50);
                }
            }
            finally { acquisition.DataReady -= h; }
            lock (samples)
            {
                probeSnapshot = snapshots.Count > 0 ? snapshots[snapshots.Count - 1] : null;   // the snapshot of the last sample returned
                return samples.ToArray();
            }
        }

        // the REST rules (AtomSpectraRestPolicy) on what the board's own stream says before any command.
        private AtomSpectraRestStartPlan PlanTcpStart(bool newDocument)
        {
            // the board alone cannot tell our acquisition from someone else's: the session remembers that its last Start only joined
            // (it lives in the controller from Stop to Start), and the same document stays joined then
            bool wasJoined = joinedRunning && !newDocument;
            replaced = false;
            elapsedAtBegin = 0;
            probeTime = probeTotal = 0;
            probeBins = null;
            probeSnapshot = null;
            BoardState = AtomSpectraTcpBoardState.NotProbed;
            // an explicit Clear that waits for this Start (resetOnNextStart) is decided AFTER the probe (O3): it was sent blind before it, and
            // a board used meanwhile (hours of someone else's acquisition) was erased without a question
            // the same document is probed as well (as REST): a board behind the document gets nothing before the answer
            AtomSpectraRestBoardSample[] s = ProbeBoard(ProbeMs);   // with or without a window; no question possible = the REST rules without windows
            bool grew = s.Length >= 2 && s[s.Length - 1].Time > s[0].Time;
            // counting only when the board time grew, stopped only when it stood still over ProbeSpanMs; no sample, one sample or
            // two close ones tell nothing (a slow bridge): the board is then not taken as counting, so "Continue" sends -sta
            // (harmless on a counting analyzer, the reconnect sends it too) and Stop sends -sto
            bool known = grew || (s.Length >= 2 && s[s.Length - 1].AtMs - s[0].AtMs >= ProbeSpanMs);
            BoardState = s.Length == 0 ? AtomSpectraTcpBoardState.Silent : !known ? AtomSpectraTcpBoardState.Uncertain
                : grew ? AtomSpectraTcpBoardState.Counting : AtomSpectraTcpBoardState.Stopped;
            bool counting = grew;
            AtomSpectraRestBoardSample board = s.Length > 0 ? s[s.Length - 1] : AtomSpectraRestBoardSample.NoData(0);
            if (board.HasData && DocumentBins != null && DocumentBins.Length > 0 &&
                (board.Bins == null || board.Bins.Length < DocumentBins.Length ||
                AtomSpectraTcpAcquisition.Compress(board.Bins, DocumentBins.Length) == null))
            {
                Refusal = board.Bins != null && board.Bins.Length >= DocumentBins.Length && board.Bins.Length % DocumentBins.Length == 0
                    ? AtomSpectraTcpRefusal.ChannelOverflow : AtomSpectraTcpRefusal.IncompatibleChannels;
                lastError = "TCP snapshot cannot be folded into the document without loss";
                AtomSpectraTcpLog.Warn("Session", lastError);
                return AtomSpectraRestStartPlan.RefuseHeadless;
            }
            int below = board.HasData ? FirstDecrease(DocumentBins, board.Bins) : -1;
            AtomSpectraRestStartPlan plan = AtomSpectraRestPolicy.PlanStart(false, Ask != null, counting, board, DocumentSeconds, DocumentCounts, below >= 0);
            // a silent bridge says nothing about the board, its spectrum included: never a blind -sta - a question, or a refusal without a window
            if (BoardState == AtomSpectraTcpBoardState.Silent) plan = AtomSpectraRestStartPlan.Ask;
            // ... except the same document after its own Stop ("pause - continue"): a silent bridge gets -sta at once, as before; Uncertain keeps the question
            if (BoardState == AtomSpectraTcpBoardState.Silent && !newDocument && !wasJoined) plan = AtomSpectraRestStartPlan.StartNew;
            if (!known && Ask == null && plan == AtomSpectraRestStartPlan.Ask) Refusal = AtomSpectraTcpRefusal.Unknown;
            bool continueAllowed = !AtomSpectraRestPolicy.BoardBehindDocument(board, DocumentSeconds, DocumentCounts) && below < 0;
            // the same document after its own Stop ("pause - continue"): a board seen clearly, not behind the document, gets -sta as before, no question.
            // Join too: without a window PlanStart joins a counting board at once, and the same document became "joined" (no -sta on the
            // reconnect, Stop only detached, Clear asked as for someone else's acquisition) - PR #38 review, TCP suite of PR #37 20/24.
            // A document whose last Start only joined stays joined: a counting board is joined again, a stopped one is asked about
            // (otherwise the next Stop and Clear sent -sto and -rst into someone else's acquisition without a question)
            if ((plan == AtomSpectraRestStartPlan.Ask || plan == AtomSpectraRestStartPlan.Join) && !newDocument && known && board.HasData && continueAllowed)
                plan = !wasJoined ? AtomSpectraRestStartPlan.StartNew : counting ? AtomSpectraRestStartPlan.Join : AtomSpectraRestStartPlan.Ask;
            if (resetOnNextStart)
            {
                // the Clear that waits for this Start: a board that still holds what the Clear saw is reset as promised (-sto, -rst, -sta),
                // any other gets the Start question with its numbers (the document is empty after Clear: "Start over" is offered) - and
                // without a window nothing is sent (O3)
                bool holds = ClearStillHolds(board);
                plan = holds ? AtomSpectraRestStartPlan.Restart : AtomSpectraRestStartPlan.Ask;
                Refusal = holds || Ask != null ? AtomSpectraTcpRefusal.None : AtomSpectraTcpRefusal.ClearPending;
                AtomSpectraTcpLog.Info("Session", "TCP Start: a Clear waits for it (the board then " + ClearSeenSeconds.ToString(CultureInfo.InvariantCulture) + " s, "
                    + ClearSeenCounts.ToString(CultureInfo.InvariantCulture) + " counts); " + (holds ? "the board still holds that: reset" : "the board holds another acquisition: asked, not reset blind"));
            }
            if (plan == AtomSpectraRestStartPlan.Ask && Ask != null)
            {
                AtomSpectraRestStartQuestion q = new AtomSpectraRestStartQuestion
                {
                    Counting = counting,
                    Board = board,
                    DocumentSeconds = DocumentSeconds,
                    DocumentCounts = DocumentCounts,
                    ContinueAllowed = continueAllowed,
                    ChannelBelow = below,
                    ReplaceAllowed = AtomSpectraRestPolicy.ReplaceAllowed(board, DocumentSeconds, DocumentCounts, continueAllowed)
                };
                lock (guardLock) awaitingChoice = true;
                AtomSpectraRestStartChoice choice = Ask(q);
                plan = AtomSpectraRestPolicy.PlanChoice(choice, counting, continueAllowed, AtomSpectraRestPolicy.BoardHasData(board));
                replaced = choice == AtomSpectraRestStartChoice.Replace && plan != AtomSpectraRestStartPlan.Cancel;
            }
            if (plan == AtomSpectraRestStartPlan.Restart && (DocumentSeconds > 0 || DocumentCounts > 0))
            {
                // the reset would make the new acquisition overwrite this document's data (the dialog does not offer it either)
                AtomSpectraTcpLog.Warn("Session", "TCP Start over refused: the document holds data");
                plan = AtomSpectraRestStartPlan.Cancel;
            }
            if (plan == AtomSpectraRestStartPlan.Join || plan == AtomSpectraRestStartPlan.Resume)
            {
                elapsedAtBegin = board.Time;
            }
            if (plan != AtomSpectraRestStartPlan.Restart)
            {
                // the first reference of the guard is the board as the probe saw it, StartNew of the same document too (T6): the probe has
                // taken the snapshots before the Start, and from the document's numbers alone a board reset meanwhile (smaller counters
                // after a reconnect) would pass for ours. Restart: our own -rst, the guard starts from zero
                probeTime = board.Time;
                probeTotal = board.Total;
                probeBins = board.Bins;
            }
            lock (guardLock)
            {
                boardTime = board.Time;
                boardTotal = board.Total;
            }
            AtomSpectraTcpLog.Info("Session", "TCP Start: board " + BoardState + " (" + s.Length.ToString(CultureInfo.InvariantCulture) + " samples), time "
                + board.Time.ToString(CultureInfo.InvariantCulture) + " s, counts " + board.Total.ToString(CultureInfo.InvariantCulture)
                + ", document " + DocumentSeconds.ToString(CultureInfo.InvariantCulture) + " s, " + DocumentCounts.ToString(CultureInfo.InvariantCulture) + " counts -> " + plan
                + (replaced ? " (the document's spectrum is replaced by the board's)" : ""));
            return plan;
        }

        public AtomSpectraTcpStopOutcome Stop(int commandTimeoutMs)
        {
            return StopWithWait(commandTimeoutMs, work => work());
        }

        // Resolve ownership on the caller thread. Only the transport waits run on a worker.
        internal AtomSpectraTcpStopOutcome StopWithWait(int commandTimeoutMs,
            Func<Func<AtomSpectraTcpStopOutcome>, AtomSpectraTcpStopOutcome> wait)
        {
            if (stopQuestionOpen)
            {
                // a second Stop (the preset, the timer) while the user is still answering the first: the answer decides, this one does nothing
                AtomSpectraTcpLog.Info("Session", "Stop refused: the Stop question of " + HostKey(host, port) + " is still open");
                return AtomSpectraTcpStopOutcome.NotRunning;
            }
            StopUnanswered = false;
            if (acquisition == null)
            {
                return AtomSpectraTcpStopOutcome.NotRunning;
            }

            if (joinedRunning)
            {
                // the guard stays armed while the Stop question is on the screen (T2): the snapshots still go to the document then, and a
                // reset from outside meanwhile must not write a smaller spectrum over it
                bool stopOnBoard = StopJoinedOnBoard();
                if (acquisition == null)
                {
                    // the question runs a modal loop: a reset from outside (BoardReset, the controller detached) or the program closing
                    // closed the acquisition meanwhile (T3) - nothing is sent, the answer has nothing left to act on
                    joinedRunning = true;   // not stopped by us: the acquisition on the board is still not ours
                    AtomSpectraTcpLog.Info("Session", "Stop of a joined acquisition on " + HostKey(host, port) + ": the acquisition was closed while the Stop question was open (a reset from outside or the program closing); nothing sent");
                    return AtomSpectraTcpStopOutcome.Detached;
                }
                DisarmGuard();
                if (!stopOnBoard)
                {
                    // a joined acquisition is not ours to stop (as REST): no -sto, the board keeps counting
                    AtomSpectraTcpLog.Info("Session", "Stop of a joined acquisition on " + HostKey(host, port) + ": detached, -sto not sent");
                    Close();
                    return AtomSpectraTcpStopOutcome.Detached;
                }
            }
            else
            {
                DisarmGuard();
            }

            var source = acquisition;
            if (source == null || guardTripped)
            {
                Close();
                return AtomSpectraTcpStopOutcome.Detached;
            }
            var outcome = wait(() => StopTransport(source, commandTimeoutMs));
            // A modal wait can dispatch a detach or shutdown. Do not close a replacement.
            if (source != acquisition) return AtomSpectraTcpStopOutcome.Detached;
            if (outcome == AtomSpectraTcpStopOutcome.Deferred) Orphan();
            else Close();
            return outcome;
        }

        AtomSpectraTcpStopOutcome StopTransport(AtomSpectraTcpAcquisition acquisition, int commandTimeoutMs)
        {
            if (acquisition.IsConnected)
            {
                acquisition.CommandOnReconnect = null;
                if (Command("-sto", commandTimeoutMs, acquisition))
                    return AtomSpectraTcpStopOutcome.Stopped;

                // A live socket and no answer: the stop is not confirmed, so it is not "Stopped". The link is dropped and -sto goes
                // again on a new connection; if that does not happen at once it stays deferred, as with no link, and the user is told.
                StopUnanswered = true;
                AtomSpectraTcpLog.Warn("Session", "no answer to -sto from " + HostKey(host, port) + ": the link is dropped to send it again on a new connection");
                acquisition.ConnectionLost -= OnLost;   // this drop is ours, not a lost link to announce
                acquisition.NoDataLimitMs = 0;
                acquisition.ReconnectAndSend("-sto");
            }
            else
            {
                acquisition.CommandOnReconnect = "-sto";
                acquisition.ExitAfterReconnectCommand = true;
                acquisition.ReconnectNow();
            }

            if (acquisition.WaitExit(StopReconnectWaitMs))
            {
                bool acknowledged = acquisition.ReconnectStopAcknowledged;
                return acknowledged ? AtomSpectraTcpStopOutcome.StoppedAfterReconnect : AtomSpectraTcpStopOutcome.Unconfirmed;
            }

            // The analyzer may keep counting until the deferred -sto reaches it.
            AtomSpectraTcpLog.Warn("Session", "no link at Stop: -sto deferred until " + HostKey(host, port) + " answers");
            return AtomSpectraTcpStopOutcome.Deferred;
        }

        public void Clear(int commandTimeoutMs)
        {
            TryClear(commandTimeoutMs);
        }

        internal bool TryClear(int commandTimeoutMs)
        {
            // The ONLY place that asks for a spectrum reset besides a new document's Start
            // (the user's explicit "Clear").
            if (acquisition == null)
            {
                resetOnNextStart = true;
                RememberClear();   // what the board held at this Clear: the next Start resets only a board that still holds it (O3)
                return true;
            }

            if (acquisition.IsConnected)
            {
                return ObserveClear(acquisition, Math.Max(commandTimeoutMs, ProbeMs));
            }
            else
            {
                // Sent once on the next connection; resetOnNextStart stays false, so a later
                // continuation Start does not reset again.
                acquisition.QueueOnReconnect("-rst");
                RememberClear();   // a -rst that never reaches the board becomes the reset of the next Start (Close, TakeOrphans)
                AtomSpectraTcpLog.Warn("Session", "Clear without a link: -rst queued for the next connection");
                return true;
            }
        }

        bool ObserveClear(AtomSpectraTcpAcquisition source, int timeoutMs)
        {
            lock (guardLock)
            {
                if (clearRequest != null || source != acquisition)
                    return false;
                AtomSpectraTcpAcquisition.ClearRequest request = source.RequestClear();
                clearRequest = request;
                clearObserved = false;
                try
                {
                    // The reader matches the command reply in stream order. A
                    // complete spectrum and status after that reply must show a reset.
                    Stopwatch wait = Stopwatch.StartNew();
                    int remaining;
                    while (!clearObserved && !request.Cancelled && (remaining = timeoutMs - (int)wait.ElapsedMilliseconds) > 0)
                        Monitor.Wait(guardLock, remaining);
                    AtomSpectraTcpLog.Info("Session", clearObserved
                        ? "Clear: reset observed in a fresh spectrum"
                        : "Clear: reset not observed in a fresh spectrum");
                    return clearObserved;
                }
                finally
                {
                    request.Cancelled = true;
                    clearRequest = null;
                }
            }
        }

        public void Detach()
        {
            // No -sto: the analyzer keeps collecting.
            Close();
        }

        public string Query(string command, int timeoutMs)
        {
            if (acquisition == null || !acquisition.IsConnected)
            {
                return null;
            }

            acquisition.SendCommand(command);
            string answer = acquisition.GetCommandOutput(timeoutMs);
            AtomSpectraTcpLog.Info("TCP", "sent " + command + ": " + (answer == null ? "no answer" : answer.Length.ToString(CultureInfo.InvariantCulture) + " chars"));
            if (answer != null)   // the text itself only at Debug (hidden by default): -inf may carry the serial
                AtomSpectraTcpLog.Debug("TCP", "answer to " + command + ": " + answer.Trim().Replace("\r\n", " | ").Replace("\n", " | ").Replace("\r", " | "));
            return answer;
        }

        public void Dispose()
        {
            if (disposed)
            {
                return;
            }
            disposed = true;
            Close();
        }

        bool Command(string command, int timeoutMs, AtomSpectraTcpAcquisition source = null)
        {
            source = source ?? acquisition;
            Stopwatch sw = Stopwatch.StartNew();
            source.SendCommand(command);
            bool ok = source.WaitForAnswer("-ok", timeoutMs);
            string text = "sent " + command + " to " + HostKey(host, port) + ": " + (ok ? "-ok" : "no answer") + " in " + sw.ElapsedMilliseconds.ToString(CultureInfo.InvariantCulture) + " ms";
            if (ok) AtomSpectraTcpLog.Info("TCP", text); else AtomSpectraTcpLog.Warn("TCP", text);
            return ok;
        }

        void OnData(object sender, AtomSpectraTcpDataReadyArgs e)
        {
            AtomSpectraTcpBoardResetArgs reset;
            if (!Accept(ref e, sender as AtomSpectraTcpAcquisition, out reset))
            {
                if (reset != null)
                {
                    AtomSpectraTcpAcquisition a = acquisition;
                    if (a != null) a.CommandOnReconnect = null;   // the board's acquisition is not ours any more: no -sta on a reconnect
                    AtomSpectraTcpLog.Error("Session", "the counters of " + HostKey(host, port) + " went down without our -rst (" + reset.LogText()
                        + "): reset from outside; the snapshots no longer go to the document");
                    EventHandler<AtomSpectraTcpBoardResetArgs> resetHandler = BoardReset;
                    if (resetHandler != null) resetHandler(this, reset);
                }
                return;
            }

            EventHandler<AtomSpectraTcpDataReadyArgs> handler = DataReady;
            if (handler != null)
            {
                handler(this, e);
            }
        }

        // The first reference of the guard is the document at Start (its time and counts) or what the probe saw if that is more
        // (the probe's channels too); then every snapshot given to the document.
        void ArmGuard()
        {
            lock (guardLock)
            {
                lastBeforeStart = null;
                guardRaw = null;
                continuousSample = false;
                guardArmed = true;
                guardTripped = false;
                // Replace: the document's numbers are given up, the board's smaller spectrum is no reset from outside
                guardTime = replaced ? probeTime : Math.Max(DocumentSeconds, probeTime);
                guardTotal = replaced ? probeTotal : Math.Max(DocumentCounts, probeTotal);
                guardHasLast = guardTime > 0 || guardTotal > 0;
                guardBins = probeBins ?? DocumentBins;   // a silent bridge must still match the document
            }
        }

        void DisarmGuard()
        {
            lock (guardLock)
            {
                guardArmed = awaitingChoice = false;
                lastBeforeStart = null;
                CancelPendingClear();
            }
        }

        // false: the snapshot does not go to the document (reset != null: just found out that the board was reset from outside).
        // A drop of the time, of the total or of any channel is a reset; it is ours when a -rst went to the board
        // OwnResetWindowMs before at most (Clear, Start over, a queued Clear on the reconnect, the console).
        bool Accept(ref AtomSpectraTcpDataReadyArgs e, AtomSpectraTcpAcquisition a, out AtomSpectraTcpBoardResetArgs reset)
        {
            reset = null;
            long total = e.Histogram.Sum(x => (long)x);
            bool ownReset = false;
            lock (guardLock)
            {
                if (!guardArmed && a == acquisition && (lastBeforeStart != null || awaitingChoice))
                {
                    // Latch a drop even if counters catch up before the answer. A silent
                    // board beginning to send data changes the question as well.
                    if (lastBeforeStart == null || e.ElapsedTime < lastBeforeStart.ElapsedTime
                        || (awaitingChoice && BoardState == AtomSpectraTcpBoardState.Stopped &&
                            (e.ElapsedTime != lastBeforeStart.ElapsedTime || !e.Histogram.SequenceEqual(lastBeforeStart.Histogram)))
                        || FirstDecrease(lastBeforeStart.Histogram, e.Histogram) >= 0)
                        startChanged = true;
                    lastBeforeStart = e;
                }
                var rawBins = e.Histogram;
                bool unfolded = guardRaw != null && !ReferenceEquals(guardRaw, guardBins);
                int channel = guardHasLast ? FirstDecrease(guardBins, e.Histogram) : -1;
                bool dropped = guardHasLast && (e.ElapsedTime < guardTime || total < guardTotal || channel >= 0);
                bool confirmedClear = false;
                if (clearRequest != null && !clearObserved)
                {
                    bool empty = e.ElapsedTime == 0 && total == 0;
                    // A raw frame after a wrap is always below its extended document.
                    // An acknowledgement at the same second cannot prove a clear then.
                    bool countersReset = guardHasLast && (unfolded
                        ? e.ElapsedTime < guardTime
                        : e.ElapsedTime <= guardTime && (total < guardTotal || channel >= 0));
                    if (a != acquisition || e.WrittenClear != clearRequest || !e.ClearAcknowledged || clearRequest.Cancelled || guardTripped
                        || (!empty && !countersReset))
                        return false;
                    confirmedClear = true;
                    clearObserved = true;
                    Monitor.PulseAll(guardLock);
                }
                if (!guardArmed || guardTripped || a != acquisition) return false;
                if (channel >= 0 && TryExtendCounters(a, ref e, out long extended))
                {
                    total = extended;
                    dropped = false;
                }
                if (dropped)
                {
                    long resetAt = a == null ? long.MinValue : a.ResetWrittenAtMs;
                    // A late reset after a rejected Clear must leave the document intact.
                    ownReset = confirmedClear || (e.WrittenClear == null && (!unfolded || e.ElapsedTime < guardTime)
                        && resetAt != long.MinValue && a.ClockMs - resetAt <= OwnResetWindowMs);
                    if (!ownReset)
                    {
                        guardTripped = true;
                        reset = new AtomSpectraTcpBoardResetArgs(guardTime, e.ElapsedTime, guardTotal, total, channel);
                        return false;
                    }
                }
                guardRaw = rawBins;
                continuousSample = true;
                guardAtMs = a == null ? 0 : a.ClockMs;
                guardInvalid = e.InvalidPulses;
                guardHasLast = true;
                guardTime = boardTime = e.ElapsedTime;
                guardTotal = boardTotal = total;
                guardBins = e.Histogram;
            }
            if (ownReset) AtomSpectraTcpLog.Info("Session", "counters went down after our -rst: the new acquisition of " + HostKey(host, port) + " goes on");
            return true;
        }

        // Only unfold adjacent live samples. A probe, folded document, reconnect or reset
        // does not establish a wrap. Reject ambiguity rather than inventing a whole cycle.
        bool TryExtendCounters(AtomSpectraTcpAcquisition a, ref AtomSpectraTcpDataReadyArgs e, out long extended)
        {
            const int modulus = 1 << 27;
            const int mask = modulus - 1;
            // Deliberately narrow edge window (1/128 of the range). Outside it the
            // normal reset guard wins, even if an exceptionally fast run could wrap.
            const int edge = modulus / 128;
            extended = 0;
            if (a == null || !continuousSample || guardBins.Length != e.Histogram.Length ||
                e.ElapsedTime < guardTime || e.InvalidPulses < guardInvalid || clearRequest != null ||
                (a.ResetWrittenAtMs != long.MinValue && a.ClockMs - a.ResetWrittenAtMs <= OwnResetWindowMs))
                return false;

            int[] bins = new int[guardBins.Length];
            bool crossed = false;
            for (int i = 0; i < bins.Length; ++i)
            {
                int previous = guardBins[i], raw = e.Histogram[i];
                if (raw < 0 || raw > mask) return false;
                int delta = raw - guardRaw[i];
                if (delta < 0)
                {
                    if (crossed || delta + modulus > edge || guardTime <= NoDataLinkLostMs / 1000 ||
                        e.ElapsedTime == guardTime || e.ElapsedTime - guardTime > 3 ||
                        a.ClockMs - guardAtMs > NoDataLinkLostMs) return false;
                    delta += modulus;
                    crossed = true;
                }
                if (delta > edge || previous > int.MaxValue - delta) return false;
                bins[i] = previous + delta;
                extended += bins[i];
            }

            e = new AtomSpectraTcpDataReadyArgs(bins, e.CpuLoad, e.ElapsedTime, e.InvalidPulses, e.Cps)
            {
                WrittenClear = e.WrittenClear, ClearAcknowledged = e.ClearAcknowledged
            };
            return true;
        }

        static int FirstDecrease(int[] before, int[] now)
        {
            return AtomSpectraRestPolicy.ChannelBelow(before, now);
        }

        void OnLost(object sender, EventArgs e)
        {
            lock (guardLock)
            {
                if (sender == acquisition)
                {
                    continuousSample = false;
                    if (awaitingChoice) startChanged = true;
                    CancelPendingClear();
                }
            }
            EventHandler handler = LinkLost;
            if (handler != null)
            {
                handler(this, e);
            }
        }

        void CancelPendingClear()
        {
            if (clearRequest != null)
            {
                clearRequest.Cancelled = true;
                Monitor.PulseAll(guardLock);
            }
        }

        void Close()
        {
            if (acquisition == null)
            {
                return;
            }

            DisarmGuard();
            if (acquisition.PendingOneShot("-rst"))
            {
                // The user's Clear did not reach the device.
                resetOnNextStart = true;
            }

            acquisition.DataReady -= OnData;
            acquisition.ConnectionLost -= OnLost;
            acquisition.CommandOnReconnect = null;

            try
            {
                acquisition.Dispose();
            }
            catch (Exception ex)
            {
                Trace.WriteLine("Acquisition dispose failed: " + ex.Message);
            }

            Unregister();
            acquisition = null;
        }

        void Unregister()
        {
            if (!registered)
            {
                return;
            }

            string key = HostKey(host, port);
            lock (registryLock)
            {
                int current;
                if (hostsInUse.TryGetValue(key, out current))
                {
                    if (current <= 1)
                    {
                        hostsInUse.Remove(key);
                    }
                    else
                    {
                        hostsInUse[key] = current - 1;
                    }
                }
                liveSessions.Remove(this);
            }
            registered = false;
        }

        void Orphan()
        {
            DisarmGuard();
            acquisition.DataReady -= OnData;
            acquisition.ConnectionLost -= OnLost;
            acquisition.NoDataLimitMs = 0;

            string key = HostKey(host, port);
            lock (registryLock)
            {
                orphans.Add(new KeyValuePair<string, AtomSpectraTcpAcquisition>(key, acquisition));
            }

            Unregister();
            acquisition = null;
        }

        // Removes and disposes the orphans of THIS board; true if one of them still held an unsent Clear (-rst).
        bool TakeOrphans(out bool pendingStop)
        {
            List<AtomSpectraTcpAcquisition> toDispose = new List<AtomSpectraTcpAcquisition>();
            bool anyPendingRst = false;
            pendingStop = false;

            lock (registryLock)
            {
                string key = HostKey(host, port);
                for (int i = orphans.Count - 1; i >= 0; i--)
                {
                    if (orphans[i].Key != key)
                    {
                        continue;
                    }
                    AtomSpectraTcpAcquisition a = orphans[i].Value;
                    toDispose.Add(a);
                    orphans.RemoveAt(i);
                }
            }

            foreach (AtomSpectraTcpAcquisition a in toDispose)
            {
                try
                {
                    bool withdrew = a.WithdrawReconnectStop();
                    a.Dispose();
                    pendingStop |= withdrew && a.WithdrawnStopWasUnsent;
                    anyPendingRst |= a.PendingOneShot("-rst");
                }
                catch (Exception ex)
                {
                    Trace.WriteLine("Orphan dispose failed: " + ex.Message);
                }
            }

            return anyPendingRst;
        }

        private void RestoreDeferredStop(bool pendingReset)
        {
            string key = HostKey(host, port);
            var retry = new AtomSpectraTcpAcquisition(transportFactory, reconnectDelayMs, keepAliveMs, key)
            {
                CommandOnReconnect = "-sto",
                ExitAfterReconnectCommand = true
            };
            if (pendingReset) retry.QueueOnReconnect("-rst");
            lock (registryLock)
            {
                retry.Start();
                orphans.Add(new KeyValuePair<string, AtomSpectraTcpAcquisition>(key, retry));
            }
            AtomSpectraTcpLog.Info("Session", "Start did not complete; deferred -sto remains queued for " + key);
        }
    }
}
