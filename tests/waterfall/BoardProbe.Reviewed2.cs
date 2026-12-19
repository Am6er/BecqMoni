using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using BecquerelMonitor;

static partial class BoardProbe
{
    static void CheckReviewedPlace()
    {
        var t = T("AtomSpectraBoardLocator");
        var oldReadMac = Get(t, "ReadMac");
        var oldBrowse = Get(t, "Browse");
        var oldSystem = Get(t, "ReadSystem");
        var oldStatus = Get(t, "ReadStatus");

        try
        {
            // Browse: always one entry at 192.0.2.9 with MacA
            Set(t, "Browse", new Func<List<AtomSpectraBoardEntry>>(() =>
            {
                var list = new List<AtomSpectraBoardEntry>();
                list.Add(Entry("192.0.2.9", MacA));
                return list;
            }));

            // Case 1: null answer, expect Unknown / host unchanged
            var cfg1 = Cfg("myboard", MacA, "", AtomSpectraTransport.TcpBridge);
            Set(t, "ReadMac", new Func<AtomSpectraRestClient, string>(c => null));
            var r1 = Call(t, "Locate", cfg1);
            Check(r1.ToString() == "Unknown", "place1 status");
            Check((string)Get(cfg1, "Host") == "myboard", "place1 host");

            // Case 2: answer MacB, expect Moved / host is 192.0.2.9
            var cfg2 = Cfg("myboard", MacA, "", AtomSpectraTransport.TcpBridge);
            Set(t, "ReadMac", new Func<AtomSpectraRestClient, string>(c => MacB));
            var r2 = Call(t, "Locate", cfg2);
            Check(r2.ToString() == "Moved", "place2 status");
            Check((string)Get(cfg2, "Host") == "192.0.2.9", "place2 host");

            // Case 3: IP-based RestUrl, OtherBoard, RestUrl unchanged
            var cfg3 = Cfg("192.0.2.5", MacA, "http://192.0.2.5:8080/", AtomSpectraTransport.Rest);
            Set(t, "ReadMac", new Func<AtomSpectraRestClient, string>(c => MacB));
            var r3 = Call(t, "Locate", cfg3);
            Check(r3.ToString() == "OtherBoard", "place3 status");
            Check((string)Get(cfg3, "RestUrl") == "http://192.0.2.5:8080/", "place3 resturl");

            // Case 4: non-board hostname, OtherBoard, RestUrl unchanged
            var cfg4 = Cfg("192.0.2.5", MacA, "http://nas/", AtomSpectraTransport.Rest);
            Set(t, "ReadMac", new Func<AtomSpectraRestClient, string>(c => MacB));
            var r4 = Call(t, "Locate", cfg4);
            Check(r4.ToString() == "OtherBoard", "place4 status");
            Check((string)Get(cfg4, "RestUrl") == "http://nas/", "place4 resturl");

            // Case 5: board-like hostname, Moved, RestUrl host becomes 192.0.2.9
            var cfg5 = Cfg("192.0.2.5", MacA, "http://board1.local/", AtomSpectraTransport.Rest);
            Set(t, "ReadMac", new Func<AtomSpectraRestClient, string>(c => MovedDevice(c, MacB)));
            Set(t, "ReadSystem", new Func<AtomSpectraRestClient, string>(c => null));
            Set(t, "ReadStatus", new Func<AtomSpectraRestClient, string>(c => null));
            var r5 = Call(t, "Locate", cfg5);
            Check(r5.ToString() == "Moved", "place5 status");
            Check(new Uri((string)Get(cfg5, "RestUrl")).Host == "192.0.2.9", "place5 resturl host");
        }
        finally
        {
            Set(t, "ReadMac", oldReadMac);
            Set(t, "Browse", oldBrowse);
            Set(t, "ReadSystem", oldSystem);
            Set(t, "ReadStatus", oldStatus);
        }
    }

    static void CheckReviewedWindow()
    {
        LinkOtherDevice();
        LimitedByPc();
        TabOfAnotherWindow();
    }

    static void LinkOtherDevice()
    {
        // Two mismatched cases: wrong serial, then wrong mac
        var cases = new[]
        {
            new { Serial = "SN9", Mac = (string)null },
            new { Serial = (string)null, Mac = "AA:BB:CC:DD:EE:99" }
        };

        foreach (var c in cases)
        {
            var fake = new FakeBoard();
            var board = MakeBoard(fake);
            var path = Path.Combine(Dir, Guid.NewGuid().ToString("N") + ".aswf");
            var seg = Segment(10, 0, 5);
            fake.Segments.Add(seg);
            fake.Rows.Add(5);

            var file = NewFile(path, null, c.Serial, c.Mac);
            var link = New("BoardWaterfallLink", board, new SemaphoreSlim(1, 1), file);
            var task = (Task)Call(link, "RefreshAsync");
            Pump(() => task.IsCompleted, "link other " + (c.Serial ?? c.Mac));

            Check(Get(link, "State").ToString() == "OtherDevice", "link other state");
            Check((long)Get(file, "Rows") == 0, "link other rows zero");

            Call(link, "Dispose");
            fake.Dispose();
        }

        using (var fake = new FakeBoard())
        {
            fake.Mac = "";
            var board = MakeBoard(fake);
            fake.Segments.Add(Segment(10, 0, 5));
            fake.Rows.Add(5);
            var file = NewFile(Path.Combine(Dir, Guid.NewGuid().ToString("N") + ".aswf"), null, null, MacA);
            var link = New("BoardWaterfallLink", board, new SemaphoreSlim(1, 1), file);
            var task = (Task)Call(link, "RefreshAsync");
            Pump(() => task.IsCompleted, "link missing board identity");
            Check(Get(link, "State").ToString() == "OtherDevice" && (long)Get(file, "Rows") == 0, "unproved file owner");
            Call(link, "Dispose");
        }

        // Matching identity: serial SN1 + mac AA:BB:CC:DD:EE:01 -> Done, 5 rows
        {
            var fake = new FakeBoard();
            var board = MakeBoard(fake);
            var path = Path.Combine(Dir, Guid.NewGuid().ToString("N") + ".aswf");
            var seg = Segment(10, 0, 5);
            fake.Segments.Add(seg);
            fake.Rows.Add(5);

            var file = NewFile(path, null, "SN1", "AA:BB:CC:DD:EE:01");
            var link = New("BoardWaterfallLink", board, new SemaphoreSlim(1, 1), file);
            var task = (Task)Call(link, "RefreshAsync");
            Pump(() => task.IsCompleted, "link match");

            Check(Get(link, "State").ToString() == "Done", "link match state");
            Check((long)Get(file, "Rows") == 5L, "link match rows");

            Call(link, "Dispose");
            fake.Dispose();
        }
    }

    static void LimitedByPc()
    {
        var fake = new FakeBoard { Recording = false };
        var opener = new Opener();
        var savedMacs = new List<string>();
        var form = MakeWindow(fake, opener, () => null, savedMacs);

        try
        {
            // Set PcLimited before Show
            bool limited = true;
            Set(Get(form, "host"), "PcLimited", (Func<bool>)(() => limited));

            form.Show();

            // Wait until idle with a visible state
            Pump(() => IsIdle(form, Get(form, "link"))
                && !string.IsNullOrEmpty(((Label)Get(form, "stateLabel")).Text),
                "limited initial");

            // btnStart disabled, warning shown
            Check(!((Button)Get(form, "btnStart")).Enabled, "limited start disabled");
            string with = ((Label)Get(form, "warningLabel")).Text;
            Check(!string.IsNullOrEmpty(with), "limited warn text");

            // Unlock PC limit, refresh
            limited = false;
            ((Button)Get(form, "btnRefresh")).PerformClick();
            Pump(() => IsIdle(form, Get(form, "link"))
                && ((Button)Get(form, "btnStart")).Enabled,
                "limited unlock");

            // Re-lock; start should still be enabled (nothing auto-refreshed)
            limited = true;
            ((Button)Get(form, "btnStart")).PerformClick();

            // Give the message loop 300 ms
            for (int i = 0; i < 30; i++)
            {
                Application.DoEvents();
                Thread.Sleep(10);
            }

            Check(fake.Posts().Length == 0, "limited no posts");
            Check(!((Button)Get(form, "btnStart")).Enabled, "limited start disabled after click");
        }
        finally
        {
            if (!form.IsDisposed) form.Dispose();
            fake.Dispose();
        }
    }

    static void TabOfAnotherWindow()
    {
        var fake = new FakeBoard();
        var opener = new Opener();
        var savedMacs = new List<string>();
        var path = Path.Combine(Dir, Guid.NewGuid().ToString("N") + ".aswf");
        var otherPath = Path.Combine(Dir, Guid.NewGuid().ToString("N") + ".aswf");
        var form = MakeWindow(fake, opener, () => path, savedMacs);

        object own = null;
        object foreign = null;

        try
        {
            // Populate fake with one segment
            var seg = Segment(10, 0, 5);
            fake.Segments.Add(seg);
            fake.Rows.Add(5);

            form.Show();
            Pump(() => IsIdle(form, Get(form, "link"))
                && !string.IsNullOrEmpty(((Label)Get(form, "stateLabel")).Text),
                "tab initial");

            // Fetch -> opener count becomes 1
            ((Button)Get(form, "btnFetch")).PerformClick();
            Pump(() => opener.Count == 1 && IsIdle(form, Get(form, "link")),
                "tab fetch");

            own = Get(form, "link");

            // Close form: not disposed, not visible
            form.Close();
            Check(!form.IsDisposed, "tab close not disposed");
            Check(!form.Visible, "tab close not visible");

            // Create a foreign link and try to attach it
            object board2 = MakeBoard(fake);
            var file2 = NewFile(otherPath, null, null, null);
            foreign = New("BoardWaterfallLink", board2, new SemaphoreSlim(1, 1), file2);

            Call(form, "Release", foreign);
            Check(!form.IsDisposed, "tab release foreign not disposed");
            Check(ReferenceEquals(Get(form, "link"), own), "tab link unchanged");

            // Release the own link -> form disposed
            Call(form, "Release", own);
            Check(form.IsDisposed, "tab release own disposed");
        }
        finally
        {
            if (own != null) Call(own, "Dispose");
            if (foreign != null) Call(foreign, "Dispose");
            if (!form.IsDisposed) form.Dispose();
            fake.Dispose();
        }
    }
}
