using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;

static partial class BoardProbe
{
    static void CheckSync()
    {
        CheckReviewed();
        CheckReviewedAgain();
        Case1();
        Case2();
        Case3();
        Case4();
        Case5();
        Case6();
        Case7();
    }

    private static void Case1()
    {
        using (var c = new Case())
        {
            c.Add(1, true, Segment(10, 0, 63), 63);
            c.Add(2, false, Segment(10, 63, 7, false), 7);
            var r = c.Run();
            Check((int)Get(r, "Rows") == 70, "c1 rows");
            Check((int)Get(r, "Segments") == 2, "c1 segs");
            Check((bool)Get(r, "Complete"), "c1 complete");

            c.SetEntry(2, Segment(10, 63, 17), 17);
            var r2 = c.Run();
            Check((int)Get(r2, "Rows") == 10, "c1b rows");
            Check(c.Asked(1) == 1, "c1b seg1 once");
            Check(Directory.GetFiles(c.WorkFolder).Length == 0, "c1b work empty");
            c.CheckLog();
        }
    }

    private static void Case2()
    {
        using (var c = new Case())
        {
            c.Add(1, true, Segment(10, 0, 63), 63);
            c.Add(2, true, Segment(10, 63, 63), 63);
            c.Add(3, true, Segment(10, 126, 63), 63);
            c.SetStatus(2, 503);
            Set(c.Sync, "BusyTries", 2);
            var r = c.Run();
            Check((bool)Get(r, "Busy"), "c2 busy");
            Check(!(bool)Get(r, "Complete"), "c2 not complete");
            Check((long)Get(c.FileObj, "Rows") == 63, "c2 file rows");
            Check(c.Asked(2) == 2, "c2 seg2 twice");
            Check(c.Asked(3) == 0, "c2 seg3 zero");

            c.SetStatus(2, 200);
            var r2 = c.Run();
            Check((int)Get(r2, "Rows") == 126, "c2b rows");
            Check((bool)Get(r2, "Complete"), "c2b complete");
            c.CheckLog();
        }
    }

    private static void Case3()
    {
        using (var c = new Case())
        {
            c.Add(1, true, Segment(10, 0, 63), 63);
            c.Add(2, true, Segment(10, 63, 63), 63);
            c.SetStatus(1, 404);
            var r = c.Run();
            Check((int)Get(r, "Gone") == 1, "c3 gone");
            Check((int)Get(r, "Rows") == 63, "c3 rows");
            Check((bool)Get(r, "Complete"), "c3 complete");
            c.CheckLog();
        }
    }

    private static void Case4()
    {
        using (var c = new Case())
        {
            byte[] seg1 = Segment(10, 0, 63);
            byte[] damaged = (byte[])seg1.Clone();
            damaged[0] = 0;
            damaged[1] = 0;
            damaged[2] = 0;
            damaged[3] = 0;
            c.Add(1, true, damaged, 63);
            c.Add(2, true, Segment(10, 63, 63), 63);
            var r = c.Run();
            var rejected = (List<string>)Get(r, "Rejected");
            Check(rejected.Count == 1 && rejected[0] == Path.GetFileNameWithoutExtension(c.TargetPath) + ".seg_00001.aswf", "c4 rejected");

            string dir = Path.GetDirectoryName(c.TargetPath);
            string baseName = Path.GetFileNameWithoutExtension(c.TargetPath);
            string rejectedPath = Path.Combine(dir, baseName + ".seg_00001.aswf");
            byte[] fileBytes = File.ReadAllBytes(rejectedPath);
            Check(fileBytes.Length == damaged.Length, "c4 len");
            bool same = true;
            for (int i = 0; i < damaged.Length; i++)
            {
                if (fileBytes[i] != damaged[i]) { same = false; break; }
            }
            Check(same, "c4 bytes");
            Check((int)Get(r, "Rows") == 63, "c4 rows");

            var r2 = c.Run();
            Check(c.Asked(1) == 1, "c4 seg1 not re-asked");
            c.CheckLog();
        }
    }

    private static void Case5()
    {
        using (var c = new Case(1700000000))
        {
            c.Add(1, true, Segment(10, 0, 63), 63);
            c.Add(2, true, Segment(10, 63, 63), 63);
            c.SetStarted(1, 1600000000);
            var r = c.Run();
            Check(c.Asked(1) == 0, "c5 seg1 not asked");
            Check((int)Get(r, "Rows") == 63, "c5 rows");
            c.CheckLog();
        }
    }

    private static void Case6()
    {
        using (var c = new Case())
        {
            c.Add(1, true, Segment(10, 0, 63), 63);
            var r1 = c.Run();

            File.WriteAllBytes(c.TargetPath, new byte[100]);
            c.Add(2, true, Segment(10, 63, 63), 63);
            var r2 = c.Run();
            Check(Get(r2, "Error") != null, "c6 error");
            var rejected = (List<string>)Get(r2, "Rejected");
            Check(rejected.Count == 0, "c6 rejected empty");
            byte[] tb = File.ReadAllBytes(c.TargetPath);
            Check(tb.Length == 100, "c6 len");
            bool allZero = true;
            for (int i = 0; i < tb.Length; i++)
            {
                if (tb[i] != 0) { allZero = false; break; }
            }
            Check(allZero, "c6 zeros");
            c.CheckLog();
        }
    }

    private static void Case7()
    {
        using (var c = new Case())
        {
            c.Add(1, true, Segment(10, 0, 63), 63);
            var cts = new CancellationTokenSource();
            cts.Cancel();
            var r = c.Run(cts.Token);
            Check((bool)Get(r, "Cancelled"), "c7 cancelled");
            Check(!File.Exists(c.TargetPath), "c7 no target");
            c.CheckLog();
        }
    }

    private class Case : IDisposable
    {
        private class Entry
        {
            public int Index;
            public bool Finalized;
            public byte[] Bytes;
            public int Rows;
            public int Status = 200;
            public long Started = 1700000000;
            public string RecordId;
        }

        private Board board;
        private string targetPath;
        private string workFolder;
        private object sync;
        private object fileObj;
        private List<Entry> entries = new List<Entry>();

        public string WorkFolder { get { return workFolder; } }
        public string TargetPath { get { return targetPath; } }
        public object Sync { get { return sync; } }
        public object FileObj { get { return fileObj; } }

        public Case(long since = 0)
        {
            string uid = Guid.NewGuid().ToString("N");
            workFolder = Path.Combine(Dir, "work_" + uid);
            Directory.CreateDirectory(workFolder);
            targetPath = Path.Combine(Dir, "wf_" + uid + ".aswf");

            board = new Board
            {
                Handler = Handle
            };

            object client = New("AtomSpectraWaterfallClient", Client(board));
            fileObj = NewFile(targetPath, null, null, null, since);
            sync = New("BoardWaterfallSync", client, fileObj, workFolder);
            Set(sync, "PauseMs", 10);
            Set(sync, "BusyPauseMs", 10);
        }

        public void Add(int index, bool finalized, byte[] bytes, int rows)
        {
            entries.Add(new Entry { Index = index, Finalized = finalized, Bytes = bytes, Rows = rows, Status = 200 });
        }

        public void SetEntry(int index, byte[] bytes, int rows)
        {
            Entry e = entries.First(x => x.Index == index);
            e.Bytes = bytes;
            e.Rows = rows;
        }

        public void SetStatus(int index, int status)
        {
            Entry e = entries.First(x => x.Index == index);
            e.Status = status;
        }

        public void SetRecordId(int index, string id)
        {
            entries.First(x => x.Index == index).RecordId = id;
        }

        public void SetStarted(int index, long started)
        {
            entries.First(x => x.Index == index).Started = started;
        }

        public void Clear()
        {
            entries.Clear();
        }

        public object Run()
        {
            return Call(sync, "Run", CancellationToken.None);
        }

        public object Run(CancellationToken token)
        {
            return Call(sync, "Run", token);
        }

        public int Asked(int index)
        {
            string name = "seg_" + index.ToString("00000") + ".aswf";
            string prefix = "GET /api/waterfall/segment?name=" + name;
            return board.Log().Count(l => l.StartsWith(prefix));
        }

        public void CheckLog()
        {
            foreach (string entry in board.Log())
            {
                Check(entry.StartsWith("GET /api/waterfall/segment"), "log: " + entry);
            }
        }

        private Reply Handle(string path)
        {
            if (path == "/api/waterfall/segments")
            {
                StringBuilder sb = new StringBuilder("[");
                for (int i = 0; i < entries.Count; i++)
                {
                    Entry e = entries[i];
                    if (i > 0) sb.Append(',');
                    sb.Append("{\"name\":\"seg_");
                    sb.Append(e.Index.ToString("00000"));
                    sb.Append(".aswf\",\"idx\":");
                    sb.Append(e.Index.ToString());
                    sb.Append(",\"bytes\":");
                    sb.Append(e.Bytes.Length.ToString());
                    sb.Append(",\"rows\":");
                    sb.Append(e.Rows.ToString());
                    sb.Append(",\"finalized\":");
                    sb.Append(e.Finalized ? "true" : "false");
                    sb.Append(",\"clean\":true,\"started_at\":" + e.Started);
                    sb.Append((e.RecordId == null ? "" : ",\"record_id\":\"" + e.RecordId + "\"") + "}");
                }
                sb.Append(']');
                return Json(sb.ToString());
            }

            const string segPrefix = "/api/waterfall/segment?name=";
            if (path.StartsWith(segPrefix))
            {
                string name = path.Substring(segPrefix.Length);
                Entry e = entries.FirstOrDefault(x => "seg_" + x.Index.ToString("00000") + ".aswf" == name);
                if (e == null)
                    return new Reply { Status = 404 };
                if (e.Status != 200)
                    return new Reply { Status = e.Status };
                return new Reply { Status = 200, Body = e.Bytes };
            }

            return new Reply { Status = 404 };
        }

        public void Dispose()
        {
            board.Dispose();
        }
    }
}
