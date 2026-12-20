using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;

namespace BecquerelMonitor
{
    internal sealed class BoardWaterfallSyncResult
    {
        internal string Warning;
        public int Rows;
        public int Segments;
        public int Gone;
        public List<string> Rejected = new List<string>();
        public bool Busy;
        public bool Cancelled;
        public string Error;
        public bool Complete => !Busy && !Cancelled && Error == null;
    }

    internal sealed class BoardWaterfallSync
    {
        private AtomSpectraWaterfallClient _client;
        private readonly BoardWaterfallFile _file;
        private readonly string _workFolder;
        private readonly HashSet<string> _taken = new HashSet<string>();
        private int _generation;
        private long _lastIndex;
        private long? _resumeAfter;

        private const int BrokenLimit = 3;

        // the board may answer at another address at the next refresh
        internal AtomSpectraWaterfallClient Client { set { _client = value; } }
        internal bool IncludeSd;
        private readonly Dictionary<string, string> closedRecords = new Dictionary<string, string>();
        internal int BusyTries = 3;
        internal int BusyPauseMs = 3000;
        internal int PauseMs = 500;
        internal Action<int, int> Progress;

        public BoardWaterfallSync(AtomSpectraWaterfallClient client, BoardWaterfallFile file, string workFolder)
        {
            _client = client;
            _file = file;
            _workFolder = workFolder;
        }

        internal BoardWaterfallSyncResult Run(CancellationToken token)
        {
            var result = new BoardWaterfallSyncResult();

            if (token.IsCancellationRequested) { result.Cancelled = true; return result; }
            var allSegments = _client.GetSegments();
            if (allSegments == null)
            {
                result.Error = _client.Error ?? "";
                return result;
            }

            try
            {
                _file.Check(token);
            }
            catch (OperationCanceledException)
            {
                result.Cancelled = true;
                return result;
            }
            catch (IOException e)
            {
                result.Error = e.Message;
                return result;
            }
            catch (UnauthorizedAccessException e)
            {
                result.Error = e.Message;
                return result;
            }

            long last = 0;
            foreach (var seg in allSegments)
                if (seg.Index > last) last = seg.Index;

            // rows were lost on the PC, or the board was erased and its names start again
            if (_file.Generation != _generation || last < _lastIndex)
            {
                _taken.Clear();
                closedRecords.Clear();
                _resumeAfter = null;
            }
            _generation = _file.Generation;
            _lastIndex = last;

            if (IncludeSd)
            {
                try
                {
                    var archive = _client.GetArchive(token);
                    if (archive == null || _client.ArchiveWarning) result.Warning = WaterfallText.Get("BoardSdUnavailable");
                    if (archive != null)
                    {
                        // Directory order is arbitrary. Prefer Flash when both stores carry an index.
                        allSegments = allSegments.Concat(archive.OrderBy(s => s.Name, StringComparer.Ordinal))
                            .OrderBy(s => s.Index).ToList();
                    }
                }
                catch (OperationCanceledException) { result.Cancelled = true; return result; }
            }

            // Build the work list: only segments we have not already taken.
            var work = new List<BoardWaterfallSegment>();
            foreach (var seg in allSegments)
            {
                if (seg.StartedAt > 0 && seg.StartedAt < _file.Since) continue;   // by time: the numbers start again after an erase
                if (!seg.FromSd && seg.Rows <= 0) continue;
                // After a flash erase the board can reuse both name and size between polls.
                // With no identity, only another GET can prove the content is unchanged.
                if (CanCache(seg) && _taken.Contains(Key(seg))) continue;
                work.Add(seg);
            }

            // An unavailable segment must not starve newer data.
            // Resume after the failed request, then wrap around to retry it.
            int start = 0;
            if (_resumeAfter.HasValue)
            {
                long after = _resumeAfter.Value;
                start = Math.Max(0, work.FindIndex(item => item.Index > after));
                _resumeAfter = null;
            }
            int broken = 0;
            for (int i = 0; i < work.Count; i++)
            {
                if (token.IsCancellationRequested)
                {
                    result.Cancelled = true;
                    return result;
                }

                if (Progress != null)
                    Progress(i + 1, work.Count);

                // Let the board finish saving its spectrum before the next transfer.
                if (i > 0)
                    token.WaitHandle.WaitOne(PauseMs);

                var segment = work[(start + i) % work.Count];
                string tempPath = Path.Combine(_workFolder, Guid.NewGuid().ToString("N") + ".aswf");

                try
                {
                    BoardWaterfallFetch fetch;
                    int attempts = 0;

                    while (true)
                    {
                        attempts++;
                        fetch = _client.Fetch(segment, tempPath, token);
                        if (fetch != BoardWaterfallFetch.Busy) break;
                        if (attempts >= BusyTries) break;
                        token.WaitHandle.WaitOne(BusyPauseMs);
                    }

                    if (segment.FromSd && fetch != BoardWaterfallFetch.Done && fetch != BoardWaterfallFetch.Cancelled)
                    {
                        result.Warning = WaterfallText.Get("BoardSdUnavailable");
                        if (fetch == BoardWaterfallFetch.Gone) result.Gone++;
                        continue;
                    }
                    if (fetch == BoardWaterfallFetch.Busy)
                    {
                        broken = 0;
                        _resumeAfter = segment.Index;
                        result.Busy = true;
                        return result;
                    }
                    if (fetch == BoardWaterfallFetch.Cancelled)
                    {
                        broken = 0;
                        result.Cancelled = true;
                        return result;
                    }
                    if (fetch == BoardWaterfallFetch.Broken)
                    {
                        // several in a row: the board is gone
                        if (result.Error == null) result.Error = _client.Error ?? "";
                        broken++;
                        if (broken >= BrokenLimit)
                        {
                            _resumeAfter = segment.Index;
                            return result;
                        }
                        continue;
                    }
                    if (fetch == BoardWaterfallFetch.Gone)
                    {
                        broken = 0;
                        result.Gone++;
                        continue;
                    }

                    broken = 0;

                    // Done: append the segment to the target file.
                    try
                    {
                        // An SD filename and length are not an identity. Verify the actual closed ASWF
                        // even on a later poll (the card may have changed while the panel was open).
                        string identity = null, digest = null;
                        if (IncludeSd && segment.Finalized)
                        {
                            using (var reader = global::Aswf.AswfReader.OpenLive(tempPath))
                            {
                                if (segment.FromSd && (!reader.IsComplete || reader.HasAmbiguousTail || reader.Mask != 31))
                                    throw new BoardWaterfallRejected("NotSegment");
                                reader.Metadata.TryGetValue("record_id", out object id);
                                identity = id as string;
                                if (segment.RecordId != null && segment.RecordId != identity)
                                    throw new BoardWaterfallRejected("Conflict");
                            }
                            using (var stream = File.OpenRead(tempPath))
                            using (var sha = System.Security.Cryptography.SHA256.Create())
                                digest = Convert.ToBase64String(sha.ComputeHash(stream));
                            if (string.IsNullOrEmpty(identity)) identity = "sha256:" + digest;
                            if (closedRecords.TryGetValue(identity, out string previous))
                            {
                                if (previous != digest) throw new BoardWaterfallRejected("Conflict");
                                continue;
                            }
                        }
                        long read;
                        int rows = _file.Append(tempPath, token, out read);
                        if (rows > 0) { result.Rows += rows; result.Segments++; }
                        if (segment.Finalized && read < segment.Rows)
                        {
                            // a damaged tail: the readable rows are in the file, the segment itself is kept aside
                            if (!HandleBadSegment(segment, tempPath, result)) return result;
                        }
                        else
                        {
                            if (identity != null) closedRecords[identity] = digest;
                            if (CanCache(segment)) _taken.Add(Key(segment));
                        }
                    }
                    catch (OperationCanceledException)
                    {
                        result.Cancelled = true;
                        return result;
                    }
                    catch (IOException e)
                    {
                        result.Error = e.Message;
                        return result;
                    }
                    catch (UnauthorizedAccessException e)
                    {
                        result.Error = e.Message;
                        return result;
                    }
                    catch (Exception e) when (e is BoardWaterfallRejected || e is InvalidDataException || e is FormatException || e is OverflowException || e is ArgumentException)
                    {
                        if (!HandleBadSegment(segment, tempPath, result))
                            return result;
                    }
                }
                finally
                {
                    try { File.Delete(tempPath); }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
                }
            }

            return result;
        }

        // Returns true to continue, false to stop.
        private bool HandleBadSegment(BoardWaterfallSegment segment, string tempPath, BoardWaterfallSyncResult result)
        {
            // An open segment is tried again at the next refresh.
            if (!segment.Finalized)
            {
                if (result.Error == null) result.Error = WaterfallText.Format("BoardOpenSkipped", segment.Name);
                return true;
            }

            string dir = Path.GetDirectoryName(_file.Path);
            string stem = Path.GetFileNameWithoutExtension(_file.Path);
            string baseName = Path.GetFileNameWithoutExtension(segment.Name);

            try
            {
                string dest = Path.Combine(dir, stem + "." + segment.Name);
                int n = 2;
                while (File.Exists(dest) && !SameBytes(dest, tempPath))
                {
                    dest = Path.Combine(dir, stem + "." + baseName + "-" + n + ".aswf");
                    n++;
                }

                if (!File.Exists(dest))
                    File.Copy(tempPath, dest, false);

                if (CanCache(segment)) _taken.Add(Key(segment));
                result.Rejected.Add(Path.GetFileName(dest));
            }
            catch (Exception e)
            {
                result.Error = e.Message;
                return false;
            }

            return true;
        }

        private static bool SameBytes(string a, string b)
        {
            if (new FileInfo(a).Length != new FileInfo(b).Length)
                return false;
            return File.ReadAllBytes(a).SequenceEqual(File.ReadAllBytes(b));
        }

        private static bool CanCache(BoardWaterfallSegment segment) =>
            !segment.FromSd && segment.Finalized && (segment.StartedAt > 0 || segment.RecordId != null);

        private static string Key(BoardWaterfallSegment seg)
        {
            return seg.Name + "/"
                + seg.Bytes.ToString(CultureInfo.InvariantCulture) + "/"
                + seg.StartedAt.ToString(CultureInfo.InvariantCulture) + "/"
                + (seg.RecordId ?? "");
        }
    }
}
