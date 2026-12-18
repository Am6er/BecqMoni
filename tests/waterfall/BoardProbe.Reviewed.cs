using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using BecquerelMonitor;

static partial class BoardProbe
{
    static void CheckReviewed()
    {
        ErasedBoard();
        ErasedSameName();
        OldCopy();
        ForeignFile();
        Conflict();
        BrokenSegment();
        AllBroken();
        ShortSegment();
        SecondBadName();
        Identity();
        UnprovedBoard();
        RenewedConfig();
        SettingsForm();
    }

    static void ErasedBoard()
    {
        using (var c = new Case(1700000000))
        {
            c.Add(5, true, Segment(10, 0, 63), 63);
            var r = c.Run();
            Check((int)Get(r, "Rows") == 63, "erased: first rows");

            c.Clear();
            c.Add(1, true, Segment(11, 0, 20), 20);
            var r2 = c.Run();
            Check((int)Get(r2, "Rows") == 20, "erased: second rows");
            Check((bool)Get(r2, "Complete"), "erased: complete");
            Check(c.Asked(1) == 1, "erased: asked once");
        }
    }

    static void ErasedSameName()
    {
        using (var c = new Case())
        {
            c.Add(1, true, Segment(10, 0, 63), 63);
            c.Add(2, true, Segment(10, 63, 63), 63);
            c.SetStarted(1, 0);
            c.SetStarted(2, 0);
            var r = c.Run();
            Check((int)Get(r, "Rows") == 126, "same-name: first rows");

            c.Clear();
            c.Add(1, true, Segment(11, 0, 63), 63);
            c.SetStarted(1, 0);
            var r2 = c.Run();
            Check((int)Get(r2, "Rows") == 63, "same-name: second rows");
        }
    }

    static void OldCopy()
    {
        using (var c = new Case())
        {
            c.Add(1, true, Segment(10, 0, 63), 63);
            c.Run();

            byte[] old = File.ReadAllBytes(c.TargetPath);

            c.Add(2, true, Segment(10, 63, 63), 63);
            var r = c.Run();
            Check((int)Get(r, "Rows") == 63, "oldcopy: append rows");

            File.WriteAllBytes(c.TargetPath, old);
            var r2 = c.Run();
            Check((int)Get(r2, "Rows") == 63, "oldcopy: restored rows");
            Check((long)Get(c.FileObj, "Rows") == 126, "oldcopy: file rows");

            using (var reader = global::Aswf.AswfReader.OpenLive(c.TargetPath))
                Check(reader.RowCount == 126UL, "oldcopy: live rowcount");
        }
    }

    static void ForeignFile()
    {
        string pathA = Path.Combine(Dir, Guid.NewGuid().ToString());
        string pathB = Path.Combine(Dir, Guid.NewGuid().ToString());

        var a = NewFile(pathA);
        Check(Append(a, Segment(10, 0, 5)) == 5, "foreign: a append");

        var b = NewFile(pathB);
        Check(Append(b, Segment(20, 0, 5)) == 5, "foreign: b append");

        File.Copy(pathB, pathA, true);
        byte[] kept = File.ReadAllBytes(pathA);

        string err = Throws(() => Append(a, Segment(10, 5, 5)));
        Check(err.StartsWith("IOException"), "foreign: ioexception");

        byte[] now = File.ReadAllBytes(pathA);
        Check(now.SequenceEqual(kept), "foreign: bytes unchanged");
    }

    static void Conflict()
    {
        using (var c = new Case())
        {
            c.Add(1, true, Segment(10, 0, 5), 5);
            var r = c.Run();
            Check((int)Get(r, "Rows") == 5, "conflict: first rows");

            c.Add(2, true, Segment(10, 0, 5, true, 1024, 100), 5);
            var r2 = c.Run();
            Check((int)Get(r2, "Rows") == 0, "conflict: zero rows");
            var rej = (List<string>)Get(r2, "Rejected");
            Check(rej.Count == 1, "conflict: one rejected");
            string dir = Path.GetDirectoryName(c.TargetPath);
            Check(File.Exists(Path.Combine(dir, rej[0])), "conflict: rejected file exists");
            Check((long)Get(c.FileObj, "Rows") == 5, "conflict: file rows preserved");

            c.Add(3, true, Segment(10, 0, 5), 5);
            var r3 = c.Run();
            Check((int)Get(r3, "Rows") == 0, "conflict: repeat zero rows");
            var rej3 = (List<string>)Get(r3, "Rejected");
            Check(rej3.Count == 0, "conflict: repeat no reject");
        }
    }

    static void BrokenSegment()
    {
        using (var c = new Case())
        {
            c.Add(1, true, Segment(10, 0, 63), 63);
            c.Add(2, true, Segment(10, 63, 63), 63);
            c.Add(3, true, Segment(10, 126, 10), 10);
            c.SetStatus(1, 500);

            var r = c.Run();
            Check((int)Get(r, "Rows") == 73, "broken: partial rows");
            Check(Get(r, "Error") != null, "broken: error set");
            Check(!(bool)Get(r, "Complete"), "broken: not complete");

            c.SetStatus(1, 200);
            var r2 = c.Run();
            Check((int)Get(r2, "Rows") == 63, "broken: recovered rows");
            Check(Get(r2, "Error") == null, "broken: error cleared");
            Check((bool)Get(r2, "Complete"), "broken: complete");
        }
    }

    static void AllBroken()
    {
        using (var c = new Case())
        {
            c.Add(1, true, Segment(10, 0, 3), 3);
            c.Add(2, true, Segment(10, 3, 3), 3);
            c.Add(3, true, Segment(10, 6, 3), 3);
            c.Add(4, true, Segment(10, 9, 3), 3);
            c.Add(5, true, Segment(10, 12, 3), 3);
            c.SetStatus(1, 500);
            c.SetStatus(2, 500);
            c.SetStatus(3, 500);
            c.SetStatus(4, 500);
            c.SetStatus(5, 500);

            var r = c.Run();
            Check(Get(r, "Error") != null, "allbroken: error");
            Check(c.Asked(4) == 0, "allbroken: seg4 not asked");
        }
    }

    static void ShortSegment()
    {
        using (var c = new Case())
        {
            byte[] seg = Segment(10, 0, 20);
            c.Add(1, true, seg, 30);

            var r = c.Run();
            Check((int)Get(r, "Rows") == 20, "short: rows read");
            var rej = (List<string>)Get(r, "Rejected");
            Check(rej.Count == 1, "short: one rejected");

            string dir = Path.GetDirectoryName(c.TargetPath);
            string path = Path.Combine(dir, rej[0]);
            Check(File.Exists(path), "short: rejected exists");
            Check(new FileInfo(path).Length == (long)seg.Length, "short: same length");
        }
    }

    static void SecondBadName()
    {
        using (var c = new Case())
        {
            byte[] bad1 = Segment(10, 0, 63);
            for (int i = 0; i < 4; i++) bad1[i] = 0;
            c.Add(1, true, bad1, 63);
            var r = c.Run();
            var rej1 = (List<string>)Get(r, "Rejected");
            Check(rej1.Count == 1, "badname: first rejected");

            c.Clear();

            byte[] bad2 = Segment(11, 0, 20);
            for (int i = 0; i < 4; i++) bad2[i] = 0;
            c.Add(1, true, bad2, 20);
            c.SetStarted(1, 1700000500);
            var r2 = c.Run();
            var rej2 = (List<string>)Get(r2, "Rejected");
            Check(rej2.Count == 1, "badname: second rejected");
            Check(rej1[0] != rej2[0], "badname: names differ");

            string dir = Path.GetDirectoryName(c.TargetPath);
            Check(File.Exists(Path.Combine(dir, rej1[0])), "badname: first file exists");
            Check(File.Exists(Path.Combine(dir, rej2[0])), "badname: second file exists");
        }
    }

    static void Identity()
    {
        string path = Path.Combine(Dir, Guid.NewGuid().ToString());
        var f = NewFile(path, new double[] { 1.5, 0.25 }, "SN1", "AA:BB:CC:DD:EE:01", 1700000000);
        Append(f, Segment(10, 0, 5));

        var g = Call(T("BoardWaterfallFile"), "Open", path, CancellationToken.None);
        Check((string)Get(g, "Serial") == "SN1", "identity: serial");
        Check((string)Get(g, "Mac") == "AA:BB:CC:DD:EE:01", "identity: mac");
        Check((long)Get(g, "Since") == 1700000000L, "identity: since");
        Check((long)Get(g, "Rows") == 5L, "identity: rows");

        Check(Append(g, Segment(10, 5, 5)) == 5, "identity: append ok");
    }

    static void UnprovedBoard()
    {
        using (var fake = new FakeBoard())
        {
            fake.Mac = "";
            var board = MakeBoard(fake);
            var cfg = (AtomSpectraTcpDeviceConfig)Get(board, "Config");
            cfg.BoardMac = "AA:BB:CC:DD:EE:01";

            Type locType = T("AtomSpectraBoardLocator");
            object origReadMac = Get(locType, "ReadMac");
            object origBrowse = Get(locType, "Browse");
            try
            {
                Set(locType, "ReadMac", new Func<AtomSpectraRestClient, string>(cl => null));
                Set(locType, "Browse", new Func<List<AtomSpectraBoardEntry>>(() => new List<AtomSpectraBoardEntry>()));

                Check(Call(board, "Start").ToString() == "NotSent", "unproved: notsent");
                Check(fake.Posts().Length == 0, "unproved: no posts");
            }
            finally
            {
                Set(locType, "ReadMac", origReadMac);
                Set(locType, "Browse", origBrowse);
            }
        }
    }

    static void RenewedConfig()
    {
        using (var a = new FakeBoard())
        using (var b = new FakeBoard())
        {
            a.Mac = b.Mac;
            var board = MakeBoard(a);
            Set(board, "Source", new Func<AtomSpectraTcpDeviceConfig>(() => b.Config()));
            Call(board, "Renew");
            Check(Call(board, "Start").ToString() == "Done", "renew: done");
            Check(a.Posts().Length == 0, "renew: a no posts");
            Check(b.Posts().Length == 1, "renew: b one post");

            var cfg2 = b.Config();
            Set(cfg2, "RestObserveOnly", true);
            Set(board, "Source", new Func<AtomSpectraTcpDeviceConfig>(() => cfg2));
            Call(board, "Renew");
            string err = Throws(() => Call(board, "Start"));
            Check(err.StartsWith("InvalidOperationException"), "renew: observe throws");
            Check(b.Posts().Length == 1, "renew: b still one post");
        }
    }

    static void SettingsForm()
    {
        var baselineCfg = new AtomSpectraTcpDeviceConfig();
        Set(baselineCfg, "Host", "192.0.2.5");
        Set(baselineCfg, "BoardMac", "");

        var cloneCfg = new AtomSpectraTcpDeviceConfig();
        Set(cloneCfg, "Host", "192.0.2.5");
        Set(cloneCfg, "BoardMac", "");

        var recordCfg = new AtomSpectraTcpDeviceConfig();
        Set(recordCfg, "Host", "192.0.2.9");
        Set(recordCfg, "BoardMac", "AA:BB:CC:DD:EE:01");

        var baseline = new DeviceConfigInfo { InputDeviceConfig = baselineCfg };
        var clone = new DeviceConfigInfo { InputDeviceConfig = cloneCfg };
        var record = new DeviceConfigInfo { InputDeviceConfig = recordCfg };

        Call(T("DeviceConfigForm"), "AdoptOutsideChanges", clone, baseline, record);
        Check((string)Get(cloneCfg, "Host") == "192.0.2.9", "form: host adopted");
        Check((string)Get(cloneCfg, "BoardMac") == "AA:BB:CC:DD:EE:01", "form: mac adopted");

        // Second part: user-typed host is preserved
        Set(cloneCfg, "Host", "192.0.2.7");
        Set(cloneCfg, "BoardMac", "");
        Call(T("DeviceConfigForm"), "AdoptOutsideChanges", clone, baseline, record);
        Check((string)Get(cloneCfg, "Host") == "192.0.2.7", "form: user host kept");
        Check((string)Get(cloneCfg, "BoardMac") == "", "form: mac empty");
    }
}
