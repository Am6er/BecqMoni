using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Cache;
using System.Threading;

namespace BecquerelMonitor
{
    internal sealed class BoardWaterfallStatus
    {
        public bool Recording;
        public bool Persist;
        public bool FlashFull;
        public bool Ready;
        public int IntervalSeconds;
        public long TotalRows;
        public long SegmentCount;
        public long RowsLost;
        public long SegmentsEvicted;
        public long Session;
        public long StartedAt;

        internal static BoardWaterfallStatus Parse(string json)
        {
            object root;
            try
            {
                root = AtomSpectraJson.Parse(json);
            }
            catch (FormatException)
            {
                return null;
            }

            var o = root as Dictionary<string, object>;
            if (o == null) return null;
            if (!o.ContainsKey("interval_sec")) return null;
            if (!o.ContainsKey("status_ver")) return null;

            double ver = AtomSpectraJson.GetNumber(o, "status_ver", -1);
            if (ver < 6) return null;

            return new BoardWaterfallStatus
            {
                Recording = AtomSpectraJson.GetBool(o, "recording", false),
                Persist = AtomSpectraJson.GetBool(o, "persist", false),
                FlashFull = AtomSpectraJson.GetBool(o, "flash_full", false),
                Ready = AtomSpectraJson.GetBool(o, "ready", false),
                IntervalSeconds = (int)AtomSpectraJson.GetNumber(o, "interval_sec", 0),
                TotalRows = (long)AtomSpectraJson.GetNumber(o, "total_rows", 0),
                SegmentCount = (long)AtomSpectraJson.GetNumber(o, "seg_count", 0),
                RowsLost = (long)AtomSpectraJson.GetNumber(o, "rows_lost", 0),
                SegmentsEvicted = (long)AtomSpectraJson.GetNumber(o, "seg_evicted", 0),
                Session = (long)AtomSpectraJson.GetNumber(o, "rec_session", 0),
                StartedAt = (long)AtomSpectraJson.GetNumber(o, "started_at", 0),
            };
        }
    }

    internal sealed class BoardWaterfallSegment
    {
        public string Name;
        internal bool FromSd;

        // sd6 sd_archive.c: a dated prefix, session, owner and ten-digit segment number.
        internal static bool ValidArchiveName(string name)
        {
            return name != null && name.Length == 59 && System.Text.RegularExpressions.Regex.IsMatch(name,
                @"\AWF_[0-9]{8}_[0-9]{6}_S[0-9]{10}_[0-9A-F]{8}_seg_[0-9]{10}\.aswf\z");
        }
        public long Index;
        public long Bytes;
        public long Rows;
        public bool Finalized;
        public bool? Clean;
        public long StartedAt;
        public string RecordId;   // from the header of the segment; null on firmware that does not list it

        internal static List<BoardWaterfallSegment> ParseList(string json)
        {
            object root;
            try
            {
                root = AtomSpectraJson.Parse(json);
            }
            catch (FormatException)
            {
                return null;
            }

            var arr = root as List<object>;
            if (arr == null) return null;

            var list = new List<BoardWaterfallSegment>(arr.Count);
            for (int i = 0; i < arr.Count; i++)
            {
                var o = arr[i] as Dictionary<string, object>;
                if (o == null) return null;

                var name = AtomSpectraJson.GetString(o, "name");
                if (!ValidName(name)) return null;

                double idx = AtomSpectraJson.GetNumber(o, "idx", -1);
                if (idx < 0) return null;
                double byt = AtomSpectraJson.GetNumber(o, "bytes", -1);
                if (byt < 0) return null;
                double row = AtomSpectraJson.GetNumber(o, "rows", -1);
                if (row < 0) return null;

                bool? clean = null;
                if (o.ContainsKey("clean") && o["clean"] is bool)
                    clean = (bool)o["clean"];

                list.Add(new BoardWaterfallSegment
                {
                    Name = name,
                    Index = (long)idx,
                    Bytes = (long)byt,
                    Rows = (long)row,
                    Finalized = AtomSpectraJson.GetBool(o, "finalized", false),
                    Clean = clean,
                    StartedAt = (long)AtomSpectraJson.GetNumber(o, "started_at", 0),
                    RecordId = !o.TryGetValue("record_id", out object rid) || rid == null ? null
                        : rid is string rs ? (string.IsNullOrWhiteSpace(rs) ? null : rs)
                        : rid is double rd ? rd.ToString("R", System.Globalization.CultureInfo.InvariantCulture)
                        : Convert.ToString(rid, System.Globalization.CultureInfo.InvariantCulture),
                });
            }

            list.Sort((a, b) => a.Index.CompareTo(b.Index));
            return list;
        }

        internal static bool ValidName(string name)
        {
            if (name == null) return false;
            int len = name.Length;
            // seg_ + 5..10 digits + .aswf  =>  14..19 chars
            if (len < 14 || len > 19) return false;
            if (name[0] != 's' || name[1] != 'e' || name[2] != 'g' || name[3] != '_') return false;
            if (name[len - 5] != '.' || name[len - 4] != 'a' || name[len - 3] != 's'
                || name[len - 2] != 'w' || name[len - 1] != 'f') return false;
            for (int i = 4; i < len - 5; i++)
            {
                if (name[i] < '0' || name[i] > '9') return false;
            }
            return true;
        }
    }

    internal enum BoardWaterfallFetch
    {
        Done,
        Gone,
        Busy,
        Broken,
        Cancelled
    }

    internal sealed class AtomSpectraWaterfallClient
    {
        private readonly AtomSpectraRestClient rest;

        internal const int RequestMs = 10000;
        internal const int StallMs = 15000;
        internal const long MaxSegmentBytes = 4L << 20;
        private const string Group = "waterfall";

        internal string Error { get; private set; }

        internal AtomSpectraWaterfallClient(AtomSpectraRestClient rest)
        {
            this.rest = rest;
        }

        internal BoardWaterfallStatus GetStatus()
        {
            var resp = rest.Get("/api/waterfall/status", RequestMs, Group);
            if (!resp.Ok)
            {
                Error = resp.UserError;
                return null;
            }
            var status = BoardWaterfallStatus.Parse(resp.Body);
            if (status == null)
            {
                Error = "";
                return null;
            }
            Error = null;
            return status;
        }

        internal List<BoardWaterfallSegment> GetSegments()
        {
            var resp = rest.Get("/api/waterfall/segments", RequestMs, Group);
            if (!resp.Ok)
            {
                Error = resp.UserError;
                return null;
            }
            var list = BoardWaterfallSegment.ParseList(resp.Body);
            if (list == null)
            {
                Error = "";
                return null;
            }
            Error = null;
            return list;
        }

        internal bool ArchiveWarning { get; private set; }

        internal List<BoardWaterfallSegment> GetArchive(CancellationToken token)
        {
            ArchiveWarning = false;
            var segments = new List<BoardWaterfallSegment>();
            var names = new HashSet<string>(StringComparer.Ordinal);
            int offset = 0;
            while (true)
            {
                token.ThrowIfCancellationRequested();
                var response = rest.Get("/api/storage?action=segments&offset=" +
                    offset.ToString(CultureInfo.InvariantCulture), RequestMs, Group);
                token.ThrowIfCancellationRequested();
                if (!response.Ok || string.IsNullOrEmpty(response.Body)) return null;

                Dictionary<string, object> page;
                try { page = AtomSpectraJson.Parse(response.Body) as Dictionary<string, object>; }
                catch (FormatException) { return null; }
                if (!AtomSpectraJson.GetBool(page, "ok", false) ||
                    AtomSpectraJson.GetString(page, "state") != "ready") return null;
                if (!string.IsNullOrEmpty(AtomSpectraJson.GetString(page, "warning"))) ArchiveWarning = true;
                var files = AtomSpectraJson.GetArray(page, "files");
                if (files == null || files.Count > 24) return null;
                foreach (var entry in files)
                {
                    var file = entry as Dictionary<string, object>;
                    string name = AtomSpectraJson.GetString(file, "name");
                    double size = AtomSpectraJson.GetNumber(file, "bytes", -1);
                    if (!BoardWaterfallSegment.ValidArchiveName(name) || !names.Add(name) ||
                        !(size > 0 && size <= MaxSegmentBytes && size == Math.Truncate(size)) ||
                        !file.TryGetValue("active", out object active) || !(active is bool)) return null;
                    if ((bool)active) continue;
                    segments.Add(new BoardWaterfallSegment
                    {
                        Name = name, FromSd = true, Finalized = true, Bytes = (long)size,
                        Index = long.Parse(name.Substring(44, 10), CultureInfo.InvariantCulture)
                    });
                }
                if (!page.ContainsKey("next")) return segments;
                // A disappearing entry can invalidate an offset. Never trust a repeated or skipped page.
                if (files.Count == 0 || offset > int.MaxValue - files.Count) return null;
                offset += files.Count;
                if (AtomSpectraJson.GetNumber(page, "next", -1) != offset) return null;
            }
        }

        // Saves a segment to a new file. Only reads: the board keeps the segment.
        internal BoardWaterfallFetch Fetch(BoardWaterfallSegment segment, string file, CancellationToken token)
        {
            Error = null;
            var result = Download(segment, file, token);
            // an aborted request ends as an ordinary network error
            if (result != BoardWaterfallFetch.Done && token.IsCancellationRequested) result = BoardWaterfallFetch.Cancelled;
            if (result != BoardWaterfallFetch.Broken) Error = null;
            return result;
        }

        private BoardWaterfallFetch Download(BoardWaterfallSegment segment, string file, CancellationToken token)
        {
            if (token.IsCancellationRequested) return BoardWaterfallFetch.Cancelled;
            if (!(segment.FromSd ? BoardWaterfallSegment.ValidArchiveName(segment.Name)
                                  : BoardWaterfallSegment.ValidName(segment.Name))) throw new ArgumentException("segment.Name");

            var url = rest.BaseUrl + (segment.FromSd ? "/api/storage?name=" : "/api/waterfall/segment?name=") + segment.Name;
            var request = (HttpWebRequest)WebRequest.Create(url);
            request.Method = "GET";
            request.Proxy = rest.UseSystemProxy ? WebRequest.DefaultWebProxy : null;
            request.KeepAlive = false;
            request.ConnectionGroupName = Group;
            request.AllowAutoRedirect = false;
            request.Timeout = StallMs;
            request.ReadWriteTimeout = StallMs;
            request.AutomaticDecompression = DecompressionMethods.None;
            request.CachePolicy = new HttpRequestCachePolicy(HttpRequestCacheLevel.NoCacheNoStore);
            var auth = rest.AuthorizationHeader();
            if (auth != null) request.Headers["Authorization"] = auth;

            var result = BoardWaterfallFetch.Broken;
            long byteCount = 0;
            bool fileCreated = false;

            using (token.Register(() => { try { request.Abort(); } catch (Exception) { } }))
            {
                try
                {
                    var response = (HttpWebResponse)request.GetResponse();
                    int status = (int)response.StatusCode;
                    if (segment.FromSd && status == 200 &&
                        !string.Equals((response.ContentType ?? "").Split(';')[0].Trim(), "application/octet-stream", StringComparison.OrdinalIgnoreCase))
                    {
                        // A removed card may return a JSON status document with HTTP 200.
                        response.Close();
                        Error = "microSD";
                    }
                    else if (status != 200)
                    {
                        Error = AtomSpectraRestClient.HttpText(status);
                        response.Close();
                    }
                    else
                    {
                        bool tooLarge = false;
                        using (response)
                        using (var fs = new FileStream(file, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                        using (var stream = response.GetResponseStream())
                        {
                            fileCreated = true;
                            var buf = new byte[65536];
                            int n;
                            while (!tooLarge && (n = stream.Read(buf, 0, buf.Length)) > 0)
                            {
                                byteCount += n;
                                if (byteCount > MaxSegmentBytes)
                                {
                                    tooLarge = true;
                                    break;
                                }
                                fs.Write(buf, 0, n);
                            }
                        }

                        if (tooLarge)
                        {
                            Error = "exceeds " + MaxSegmentBytes.ToString(CultureInfo.InvariantCulture) + " bytes";
                        }
                        else
                        {
                            var got = new FileInfo(file).Length;
                            bool sizeOk;
                            if (segment.Finalized)
                                sizeOk = (got == segment.Bytes);
                            else
                                sizeOk = (got >= segment.Bytes);

                            if (!sizeOk)
                            {
                                Error = "size " + got.ToString(CultureInfo.InvariantCulture) + " / " + segment.Bytes.ToString(CultureInfo.InvariantCulture);
                            }
                            else
                            {
                                byteCount = got;
                                Error = null;
                                result = BoardWaterfallFetch.Done;
                            }
                        }
                    }
                }
                catch (WebException ex)
                {
                    var httpResp = ex.Response as HttpWebResponse;
                    if (httpResp != null)
                    {
                        int s = (int)httpResp.StatusCode;
                        httpResp.Close();
                        if (s == 404)
                        {
                            result = BoardWaterfallFetch.Gone;
                        }
                        else if (s == 503)
                        {
                            result = BoardWaterfallFetch.Busy;
                        }
                        else
                        {
                            Error = AtomSpectraRestClient.HttpText(s);
                        }
                    }
                    else
                    {
                        Error = AtomSpectraRestClient.NetworkText(ex);
                    }
                }
                catch (Exception ex)
                {
                    Error = ex.Message;
                }
                finally
                {
                    // remove only the file this call created
                    if (fileCreated && result != BoardWaterfallFetch.Done)
                    {
                        try { File.Delete(file); } catch (Exception) { }
                    }
                    rest.CloseConnections(Group);
                }
            }

            AtomSpectraTcpLog.Info("REST", segment.Name + " " + result + " " + byteCount.ToString(CultureInfo.InvariantCulture));
            return result;
        }
    }
}
