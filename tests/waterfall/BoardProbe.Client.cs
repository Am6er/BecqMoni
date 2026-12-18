using System;
using System.Collections;
using System.IO;
using System.Threading;

static partial class BoardProbe
{
    static void CheckClient()
    {
        byte[] seg1 = Segment(10, 0, 63);
        byte[] seg2 = Segment(10, 63, 7, false);
        int n1 = seg1.Length;
        int n2 = seg2.Length;

        string statusJson = "{\"recording\":true,\"persist\":true,\"flash_full\":false,\"ready\":true,\"interval_sec\":5,\"total_rows\":70,\"seg_count\":2,\"rows_lost\":0,\"seg_evicted\":0,\"status_ver\":6,\"rec_session\":77,\"started_at\":1700000000}";
        string segsJson = "[{\"name\":\"seg_00002.aswf\",\"idx\":2,\"bytes\":" + n2 + ",\"rows\":7,\"finalized\":false,\"clean\":null,\"started_at\":null},{\"name\":\"seg_00001.aswf\",\"idx\":1,\"bytes\":" + n1 + ",\"rows\":63,\"finalized\":true,\"clean\":true,\"started_at\":1700000000}]";

        Reply segReply = Json("{}");

        using (Board board = new Board())
        {
            board.Handler = path =>
            {
                if (path == "/api/waterfall/status")
                    return Json(statusJson);
                if (path == "/api/waterfall/segments")
                    return Json(segsJson);
                if (path.StartsWith("/api/waterfall/segment?name="))
                    return segReply;
                return Json("{}");
            };

            object client = New("AtomSpectraWaterfallClient", Client(board));

            object status = Call(client, "GetStatus");
            Check((bool)Get(status, "Recording"), "status.Recording");
            Check((int)Get(status, "IntervalSeconds") == 5, "status.IntervalSeconds");
            Check((long)Get(status, "Session") == 77L, "status.Session");

            IList segs = (IList)Call(client, "GetSegments");
            Check(segs.Count == 2, "segments count");
            Check((long)Get(segs[0], "Index") == 1L, "first segment index");

            string file1 = Path.Combine(Dir, "t1.aswf");
            if (File.Exists(file1))
                File.Delete(file1);

            segReply = new Reply { Body = seg1 };
            object r1 = Call(client, "Fetch", segs[0], file1, CancellationToken.None);
            Check(r1.ToString() == "Done", "fetch seg1 done");

            byte[] fb1 = File.ReadAllBytes(file1);
            bool same1 = fb1.Length == seg1.Length;
            for (int i = 0; same1 && i < seg1.Length; i++)
                same1 = fb1[i] == seg1[i];
            Check(same1, "fetch seg1 file matches");

            segReply = new Reply { Body = seg1 };
            object r1b = Call(client, "Fetch", segs[0], file1, CancellationToken.None);
            Check(r1b.ToString() == "Broken", "fetch seg1 exists broken");

            byte[] fb1b = File.ReadAllBytes(file1);
            bool same1b = fb1b.Length == seg1.Length;
            for (int i = 0; same1b && i < seg1.Length; i++)
                same1b = fb1b[i] == seg1[i];
            Check(same1b, "fetch seg1 file still matches");

            string file2 = Path.Combine(Dir, "t2.aswf");
            if (File.Exists(file2))
                File.Delete(file2);

            segReply = new Reply { Body = Segment(10, 63, 17) };
            object r2 = Call(client, "Fetch", segs[1], file2, CancellationToken.None);
            Check(r2.ToString() == "Done", "fetch seg2 grown done");

            string fileA = Path.Combine(Dir, "tA.aswf");
            if (File.Exists(fileA))
                File.Delete(fileA);
            segReply = new Reply { Body = seg1, Cut = seg1.Length / 2 };
            object rA = Call(client, "Fetch", segs[0], fileA, CancellationToken.None);
            Check(rA.ToString() == "Broken", "cut broken");
            Check(!File.Exists(fileA), "cut no file");

            string fileB = Path.Combine(Dir, "tB.aswf");
            if (File.Exists(fileB))
                File.Delete(fileB);
            byte[] longBody = new byte[seg1.Length + 10];
            Array.Copy(seg1, longBody, seg1.Length);
            segReply = new Reply { Body = longBody };
            object rB = Call(client, "Fetch", segs[0], fileB, CancellationToken.None);
            Check(rB.ToString() == "Broken", "long broken");
            Check(!File.Exists(fileB), "long no file");

            string fileC = Path.Combine(Dir, "tC.aswf");
            if (File.Exists(fileC))
                File.Delete(fileC);
            segReply = new Reply { Status = 404, Body = new byte[0] };
            object rC = Call(client, "Fetch", segs[0], fileC, CancellationToken.None);
            Check(rC.ToString() == "Gone", "404 gone");
            Check(!File.Exists(fileC), "404 no file");

            string fileD = Path.Combine(Dir, "tD.aswf");
            if (File.Exists(fileD))
                File.Delete(fileD);
            segReply = new Reply { Status = 503, Body = new byte[0] };
            object rD = Call(client, "Fetch", segs[0], fileD, CancellationToken.None);
            Check(rD.ToString() == "Busy", "503 busy");
            Check(!File.Exists(fileD), "503 no file");

            string fileE = Path.Combine(Dir, "tE.aswf");
            if (File.Exists(fileE))
                File.Delete(fileE);
            segReply = new Reply { Status = 500, Body = new byte[0] };
            object rE = Call(client, "Fetch", segs[0], fileE, CancellationToken.None);
            Check(rE.ToString() == "Broken", "500 broken");
            Check(!File.Exists(fileE), "500 no file");
            string err = (string)Get(client, "Error");
            Check(!string.IsNullOrEmpty(err), "500 error not empty");

            string fileF = Path.Combine(Dir, "tF.aswf");
            if (File.Exists(fileF))
                File.Delete(fileF);
            int logBefore = board.Log().Length;
            segReply = new Reply { Body = seg1 };
            using (CancellationTokenSource cts = new CancellationTokenSource())
            {
                cts.Cancel();
                object rF = Call(client, "Fetch", segs[0], fileF, cts.Token);
                Check(rF.ToString() == "Cancelled", "cancelled");
            }
            Check(!File.Exists(fileF), "cancelled no file");
            Check(board.Log().Length == logBefore, "cancelled log not grown");

            foreach (string entry in board.Log())
                Check(entry.StartsWith("GET /api/waterfall/"), "log entry: " + entry);
        }
    }
}
