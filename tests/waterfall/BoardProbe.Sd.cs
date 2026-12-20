using System;
using System.IO;
using System.Linq;
using System.Threading;

static partial class BoardProbe
{
    static void CheckSd()
    {
        const string first = "WF_20261219_123000_S4294967294_ABCDEF01_seg_0000000001.aswf";
        const string second = "WF_20261219_124000_S4294967294_ABCDEF01_seg_0000000002.aswf";
        byte[] old = Segment(4294967294u, 0, 3);
        byte[] recent = Segment(4294967294u, 3, 2);
        byte[] tail = Segment(4294967294u, 5, 1, false);
        string a = "{\"ok\":true,\"state\":\"ready\",\"files\":[{\"name\":\"" + second
            + "\",\"bytes\":" + recent.Length + ",\"active\":false}],\"next\":1}";
        string b = "{\"ok\":true,\"state\":\"ready\",\"files\":[{\"name\":\"" + first
            + "\",\"bytes\":" + old.Length + ",\"active\":false}]}";
        string page = a;
        using (var board = new Board())
        {
            board.Handler = path =>
            {
                if (path == "/api/waterfall/segments")
                    return Json("[{\"name\":\"seg_00002.aswf\",\"idx\":2,\"rows\":2,\"finalized\":true,\"bytes\":" +
                        recent.Length + "},{\"name\":\"seg_00003.aswf\",\"idx\":3,\"rows\":1,\"finalized\":false,\"bytes\":" + tail.Length + "}]");
                if (path == "/api/waterfall/segment?name=seg_00002.aswf" || path == "/api/storage?name=" + second)
                    return new Reply { Body = recent };
                if (path == "/api/waterfall/segment?name=seg_00003.aswf") return new Reply { Body = tail };
                if (path == "/api/storage?action=segments&offset=0") return Json(page);
                if (path == "/api/storage?action=segments&offset=1") return Json(b);
                if (path == "/api/storage?name=" + first) return new Reply { Body = old };
                return new Reply { Status = 404 };
            };
            var client = New("AtomSpectraWaterfallClient", Client(board));
            var target = NewFile(Path.Combine(Dir, Guid.NewGuid() + ".aswf"));
            var sync = New("BoardWaterfallSync", client, target, Dir);
            Set(sync, "PauseMs", 0);
            Set(sync, "IncludeSd", true);
            var result = Call(sync, "Run", CancellationToken.None);
            Check((int)Get(result, "Rows") == 6 && (int)Get(result, "Segments") == 3
                && Get(result, "Warning") == null && (bool)Get(result, "Complete"), "SD + flash + tail");
            Check((int)Get(Call(sync, "Run", CancellationToken.None), "Rows") == 0, "SD repeat");
            var original = old;
            old = Segment(4294967294u, 0, 3, extra: 1);
            b = b.Replace(original.Length.ToString() + ",", old.Length.ToString() + ",");
            result = Call(sync, "Run", CancellationToken.None);
            Check((int)Get(result, "Rows") == 0 && ((System.Collections.IList)Get(result, "Rejected")).Count == 1,
                "SD conflicting rows kept separately");
            old = original.Take(original.Length - 1).ToArray();
            result = Call(sync, "Run", CancellationToken.None);
            Check(Get(result, "Warning") != null && (int)Get(result, "Rows") == 0, "SD truncated download");
            page = a.Replace("{\"ok\"", "{\"warning\":\"copy_error\",\"ok\"");
            Check(Call(client, "GetArchive", CancellationToken.None) != null && (bool)Get(client, "ArchiveWarning"), "SD warning keeps files");
            page = a.Replace("\"next\":1", "\"next\":0");
            Check(Call(client, "GetArchive", CancellationToken.None) == null, "SD offset loop");
            page = b.Replace(first, first.Replace("WF_", "../"));
            Check(Call(client, "GetArchive", CancellationToken.None) == null, "SD path");
            page = "{\"ok\":true,\"state\":\"absent\"}";
            tail = Segment(4294967294u, 5, 2, false);
            result = Call(sync, "Run", CancellationToken.None);
            Check(Get(result, "Warning") != null && (int)Get(result, "Rows") == 1, "SD absent, Flash continues");
            Check((bool)Get(Call(sync, "Run", new CancellationToken(true)), "Cancelled"), "SD cancellation");
            Check(board.Log().All(line => line.StartsWith("GET ")), "SD read only");
        }
    }
}
