using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using BecquerelMonitor;

static partial class BoardProbe
{
    sealed class FakeBoard : IDisposable
    {
        public bool Recording;
        public int Interval = 5;
        public uint Session = 77;
        public bool ObeyCommands = true;
        public int PostStatus = 200;
        public bool StatusFails;
        public string Calibration = "[1.5,0.25]";
        public string Mac = "AA:BB:CC:DD:EE:01";
        public int ConfigValue;
        public List<byte[]> Segments = new List<byte[]>();
        public List<int> Rows = new List<int>();
        public readonly Board Http;

        public FakeBoard()
        {
            Http = new Board();
            Http.Handler = Handle;
        }

        public void Dispose()
        {
            Http.Dispose();
        }

        public Reply Handle(string path)
        {
            if (path == "/api/csrf-token")
                return Json("{\"token\":\"t\"}");

            if (path == "/api/device")
                return Json("{\"valid\":true,\"serial\":\"SN1\",\"calib_set\":true,\"calibration\":" + Calibration + ",\"mac\":\"" + Mac + "\"}");

            if (path == "/api/waterfall/status")
            {
                if (StatusFails)
                {
                    var r = new Reply();
                    r.Status = 500;
                    return r;
                }
                string rec = Recording ? "true" : "false";
                int totalRows = Rows.Sum();
                return Json("{\"recording\":" + rec + ",\"persist\":true,\"flash_full\":false,\"ready\":true,\"interval_sec\":" + Interval + ",\"total_rows\":" + totalRows + ",\"seg_count\":" + Segments.Count + ",\"rows_lost\":0,\"seg_evicted\":0,\"status_ver\":6,\"rec_session\":" + Session + ",\"started_at\":1700000000}");
            }

            if (path == "/api/waterfall/segments")
            {
                var sb = new StringBuilder("[");
                for (int i = 0; i < Segments.Count; i++)
                {
                    if (i > 0)
                        sb.Append(',');
                    string name = string.Format("seg_{0:D5}.aswf", i + 1);
                    sb.Append("{\"name\":\"" + name + "\",\"idx\":" + (i + 1) + ",\"bytes\":" + Segments[i].Length + ",\"rows\":" + Rows[i] + ",\"finalized\":true,\"clean\":true,\"started_at\":1700000000}");
                }
                sb.Append(']');
                return Json(sb.ToString());
            }

            if (path.StartsWith("/api/waterfall/segment?"))
            {
                int eqIdx = path.IndexOf("name=");
                if (eqIdx < 0)
                {
                    var r = new Reply();
                    r.Status = 404;
                    return r;
                }
                string name = path.Substring(eqIdx + 5);
                for (int i = 0; i < Segments.Count; i++)
                {
                    string segName = string.Format("seg_{0:D5}.aswf", i + 1);
                    if (segName == name)
                        return new Reply { Body = Segments[i] };
                }
                var nf = new Reply();
                nf.Status = 404;
                return nf;
            }

            if (path == "/api/waterfall/start" || path == "/api/waterfall/stop" || path == "/api/waterfall/config")
            {
                if (PostStatus != 200)
                {
                    var r = new Reply();
                    r.Status = PostStatus;
                    r.Body = Encoding.UTF8.GetBytes("{\"error\":\"no\"}");
                    return r;
                }
                if (ObeyCommands)
                {
                    if (path == "/api/waterfall/start")
                    {
                        Recording = true;
                        Session++;
                    }
                    else if (path == "/api/waterfall/stop")
                    {
                        Recording = false;
                    }
                    else
                    {
                        Interval = ConfigValue;
                    }
                }
                return Json("{\"ok\":true}");
            }

            var r404 = new Reply();
            r404.Status = 404;
            return r404;
        }

        public AtomSpectraTcpDeviceConfig Config()
        {
            return new AtomSpectraTcpDeviceConfig
            {
                Host = "127.0.0.1",
                RestPort = Http.Port,
                Transport = AtomSpectraTransport.Rest,
                RestUrl = "",
                RestNoProxy = true
            };
        }

        public string[] Posts()
        {
            return Http.Log().Where(e => e.StartsWith("POST ")).ToArray();
        }
    }

    static object MakeBoard(FakeBoard fake, bool observe = false)
    {
        var cfg = fake.Config();
        cfg.RestObserveOnly = observe;
        object board = New("BoardWaterfallBoard", cfg);
        Set(board, "StatusTries", 2);
        Set(board, "StatusPauseMs", 10);
        return board;
    }

    static void CheckCommands()
    {
        // 1. Refresh
        using (var fake = new FakeBoard())
        {
            object board = MakeBoard(fake, false);
            Check((bool)Call(board, "Refresh"), "1: refresh returns true");
            Check(Get(board, "Status") != null, "1: status not null");
            Check((string)Get(Get(board, "Config"), "BoardMac") == "AA:BB:CC:DD:EE:01", "1: board mac");
            Check(fake.Posts().Length == 0, "1: no posts");
        }

        // 2. Start on an idle board
        using (var fake = new FakeBoard())
        {
            object board = MakeBoard(fake, false);
            Check(Call(board, "Start").ToString() == "Done", "2: start done");
            string[] posts = fake.Posts();
            Check(posts.Length == 1 && posts[0] == "POST /api/waterfall/start", "2: posts");
        }

        // 3. Start when Recording = true
        using (var fake = new FakeBoard { Recording = true })
        {
            object board = MakeBoard(fake, false);
            Check(Call(board, "Start").ToString() == "Refused", "3: refused");
            Check(fake.Posts().Length == 0, "3: no posts");
        }

        // 4. Start when ObeyCommands = false
        using (var fake = new FakeBoard { ObeyCommands = false })
        {
            object board = MakeBoard(fake, false);
            Check(Call(board, "Start").ToString() == "Refused", "4: refused");
            Check(fake.Posts().Length == 1, "4: one post");
        }

        // 5. Stop of a running recording
        using (var fake = new FakeBoard { Recording = true })
        {
            object board = MakeBoard(fake, false);
            Check(Call(board, "Stop").ToString() == "Done", "5: stop done");
            string[] posts = fake.Posts();
            Check(posts.Length == 1 && posts[0] == "POST /api/waterfall/stop", "5: posts");
            Check(!fake.Recording, "5: not recording");
        }

        // 6. SetInterval(30) with ConfigValue = 30
        using (var fake = new FakeBoard { ConfigValue = 30 })
        {
            object board = MakeBoard(fake, false);
            Check(Call(board, "SetInterval", 30).ToString() == "Done", "6: done");
            string[] posts = fake.Posts();
            Check(posts.Length == 1 && posts[0] == "POST /api/waterfall/config {\"interval\":30}", "6: posts");
        }

        // 7. SetInterval(30) with ConfigValue = 10
        using (var fake = new FakeBoard { ConfigValue = 10 })
        {
            object board = MakeBoard(fake, false);
            Check(Call(board, "SetInterval", 30).ToString() == "Refused", "7: refused");
        }

        // 8. SetInterval(30) while Recording
        using (var fake = new FakeBoard { Recording = true, ConfigValue = 30 })
        {
            object board = MakeBoard(fake, false);
            Check(Call(board, "SetInterval", 30).ToString() == "Refused", "8: refused");
            Check(fake.Posts().Length == 0, "8: no posts");
        }

        // 9. SetInterval out of range
        using (var fake = new FakeBoard())
        {
            object board = MakeBoard(fake, false);
            Check(Throws(() => Call(board, "SetInterval", 4)).StartsWith("ArgumentOutOfRangeException"), "9a: throw 4");
            Check(Throws(() => Call(board, "SetInterval", 3601)).StartsWith("ArgumentOutOfRangeException"), "9b: throw 3601");
            Check(fake.Posts().Length == 0, "9: no posts");
        }

        // 10. PostStatus = 500
        using (var fake = new FakeBoard { PostStatus = 500 })
        {
            object board = MakeBoard(fake, false);
            Check(Call(board, "Start").ToString() == "Refused", "10: refused");
            Check(fake.Posts().Length == 1, "10: one post");
        }

        // 11. StatusFails = true
        using (var fake = new FakeBoard { StatusFails = true })
        {
            object board = MakeBoard(fake, false);
            Check(Call(board, "Start").ToString() == "NotSent", "11: not sent");
            Check(fake.Posts().Length == 0, "11: no posts");
        }

        // 12. observe = true
        using (var fake = new FakeBoard())
        {
            object board = MakeBoard(fake, true);
            Check(Throws(() => Call(board, "Start")).StartsWith("InvalidOperationException"), "12a: start throws");
            Check(Throws(() => Call(board, "Stop")).StartsWith("InvalidOperationException"), "12b: stop throws");
            Check(Throws(() => Call(board, "SetInterval", 30)).StartsWith("InvalidOperationException"), "12c: interval throws");
            Check(fake.Posts().Length == 0, "12: no posts");
        }

        // 13. Another board
        using (var fake = new FakeBoard())
        {
            var cfg = fake.Config();
            cfg.RestObserveOnly = false;
            cfg.BoardMac = "AA:BB:CC:DD:EE:02";
            object board = New("BoardWaterfallBoard", cfg);
            Set(board, "StatusTries", 2);
            Set(board, "StatusPauseMs", 10);
            object oldBrowse = Get(T("AtomSpectraBoardLocator"), "Browse");
            try
            {
                Set(T("AtomSpectraBoardLocator"), "Browse", new Func<List<AtomSpectraBoardEntry>>(() => new List<AtomSpectraBoardEntry>()));
                Check(Call(board, "Stop").ToString() == "OtherBoard", "13: other board");
                Check(fake.Posts().Length == 0, "13: no posts");
            }
            finally
            {
                Set(T("AtomSpectraBoardLocator"), "Browse", oldBrowse);
            }
        }
    }
}
