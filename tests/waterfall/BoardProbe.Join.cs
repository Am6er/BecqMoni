using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using Aswf;

static partial class BoardProbe
{
    static void CheckJoin()
    {
        {
            string p = Path.Combine(Dir, "versions.aswf");
            var f = NewFile(p, new double[] { 1.5, 0.25 });
            Append(f, Segment(1, 0, 1));
            byte[] original = File.ReadAllBytes(p);
            bool rejected = false;
            try { Append(f, Segment(1, 1, 3, pressure: true)); }
            catch (Exception e) when (e.GetType().Name == "BoardWaterfallRejected") { rejected = true; }
            Check(rejected && System.Linq.Enumerable.SequenceEqual(original, File.ReadAllBytes(p)),
                "v7 opaque field in final row must reject whole segment");
            Check(Append(f, Segment(1, 1, 3, pressure: true, v8: true)) == 3, "v8 segment");
            using (var r = AswfReader.OpenLive(p))
                Check(r.Major == 8 && BitConverter.ToSingle(r.ReadRow(3).Fields[18], 0) == 760, "v8 pressure");
        }
        {
            // a segment recorded under another calibration must not get the scale of this file
            string p = Path.Combine(Dir, "othercal.aswf");
            var f = NewFile(p, new double[] { 1.5, 0.25 });
            string got = "accepted";
            try { Append(f, Segment(1, 0, 3, true, 1024, 0, "9,0.5")); }
            catch (Exception e) { got = e.GetType().Name; }
            Check(got == "BoardWaterfallRejected", "other calibration: " + got);
            Check(!File.Exists(p), "other calibration: nothing written");
        }
        string path = Path.Combine(Dir, "join1.aswf");
        object file = NewFile(path, new double[] { 1.5, 0.25 }, "SN\"1");
        int appended = Append(file, Segment(10, 0, 63), Segment(10, 63, 7, false));
        Check(appended == 70, "1 append==70");

        using (var r = AswfReader.OpenLive(path))
        {
            Check(r.IsComplete, "1 IsComplete");
            Check(r.RowCount == 70UL, "1 RowCount==70");
            Check((string)r.Metadata["kind"] == "stitched", "1 kind");
            Check((string)r.Metadata["source"] == "native", "1 source");
            Check((string)r.Metadata["serial"] == "SN\"1", "1 serial");
            int i = 0;
            foreach (var s in r.ReadAll())
            {
                Check(s.Session == 10, "1 sess " + i);
                Check(s.Sequence == i, "1 seq " + i);
                Check(s.Counts[7] == (uint)(i + 1), "1 cnt7 " + i);
                Check(s.DurationUs == 5000000UL, "1 dur " + i);
                Check(s.EndTicks == (long)(i + 1) * 50000000L, "1 ticks " + i);
                i++;
            }
            Check(i == 70, "1 read count");
        }

        appended = Append(file, Segment(10, 63, 17));
        Check(appended == 10, "2 grown==10");
        using (var r = AswfReader.OpenLive(path))
            Check(r.RowCount == 80UL, "2 RowCount==80");
        long bBefore = new FileInfo(path).Length;
        appended = Append(file, Segment(10, 63, 17));
        Check(appended == 0, "2 repeat==0");
        Check(new FileInfo(path).Length == bBefore, "2 bytes unchanged");

        appended = Append(file, Segment(11, 0, 5));
        Check(appended == 5, "3 append==5");

        object file2 = Call(T("BoardWaterfallFile"), "Open", path, CancellationToken.None);
        Check((long)Get(file2, "Rows") == 85L, "4 Rows==85");
        double[] cal2 = (double[])Get(file2, "Calibration");
        Check(cal2.Length == 2 && cal2[0] == 1.5 && cal2[1] == 0.25, "4 calibration");
        Check(Append(file2, Segment(10, 0, 63), Segment(10, 63, 7, false), Segment(10, 63, 17), Segment(11, 0, 5)) == 0, "4 all==0");

        byte[] good = Segment(12, 0, 3);
        byte[] bad = (byte[])Segment(12, 3, 3).Clone();
        bad[0] = 0; bad[1] = 0; bad[2] = 0; bad[3] = 0;
        bBefore = new FileInfo(path).Length;
        Check(Throws(() => Append(file, bad)).Length > 0, "5 throws");
        Check(new FileInfo(path).Length == bBefore, "5 bytes unchanged");
        Check(Append(file, good) == 3, "5 good==3");

        bBefore = new FileInfo(path).Length;
        string err6 = Throws(() => Append(file, Segment(14, 0, 2, true, 2048)));
        Check(err6.StartsWith("BoardWaterfallRejected"), "6 rejected");
        Check(new FileInfo(path).Length == bBefore, "6 bytes unchanged");

        bBefore = new FileInfo(path).Length;
        string err7a = Throws(() => NewFile(path, new double[] { 1.5, 0.25 }, "SN\"1"));
        Check(err7a.StartsWith("IOException"), "7a IOException");
        Check(new FileInfo(path).Length == bBefore, "7a bytes unchanged");

        string otherPath = Path.Combine(Dir, "join7b.aswf");
        using (var w = AswfWriter.CreateLive(otherPath, 1024))
        {
            w.Write(new Spectrum { Session = 1, Sequence = 0, DurationUs = 1000UL, EndTicks = 10000L, Counts = new uint[1024] });
            w.Complete();
        }
        string err7b = Throws(() => Call(T("BoardWaterfallFile"), "Open", otherPath, CancellationToken.None));
        Check(err7b.StartsWith("BoardWaterfallRejected"), "7b rejected");

        string latePath = Path.Combine(Dir, "join8.aswf");
        object late = NewFile(latePath);
        File.WriteAllBytes(latePath, new byte[10]);
        Check(Throws(() => Append(late, Segment(10, 0, 3))).Length > 0, "8 throws");
        Check(new FileInfo(latePath).Length == 10, "8 bytes still 10");

        string gonePath = Path.Combine(Dir, "join9.aswf");
        object gone = NewFile(gonePath);
        Check(Append(gone, Segment(10, 0, 3)) == 3, "9 first==3");
        string movedPath = Path.Combine(Dir, "join9_moved.aswf");
        File.Move(gonePath, movedPath);
        Check(Throws(() => Append(gone, Segment(10, 3, 3))).Length > 0, "9 second throws");
        Check(!File.Exists(gonePath), "9 gonePath missing");

        string copyPath = Path.Combine(Dir, "join10.aswf");
        File.Copy(path, copyPath);
        ulong joinedRows;
        using (var r = AswfReader.OpenLive(path))
            joinedRows = r.RowCount;

        using (var w = AswfWriter.Resume(copyPath))
        {
            w.Write(new Spectrum
            {
                Session = 10,
                Sequence = 500,
                DurationUs = 5000000UL,
                EndTicks = 501L * 50000000L,
                Counts = new uint[1024]
            });
        }

        object file10 = Call(T("BoardWaterfallFile"), "Open", copyPath, CancellationToken.None);
        Check(Append(file10, Segment(13, 0, 3)) == 3, "10 append==3");
        using (var r = AswfReader.OpenLive(copyPath))
        {
            Check(r.IsComplete, "10 IsComplete");
            bool found = false;
            foreach (var s in r.ReadAll())
            {
                if (s.Session == 10 && s.Sequence == 500)
                    found = true;
            }
            Check(found, "10 has (10,500)");
            Check(r.RowCount == joinedRows + 1UL + 3UL, "10 rowCount");
        }
    }

    static object NewFile(string path, double[] calibration = null, string serial = null, string mac = null, long since = 0)
    {
        return Call(T("BoardWaterfallFile"), "New", path, calibration, serial, mac, since);
    }

    static int Append(object file, params byte[][] segments)
    {
        int rows = 0;
        foreach (var segment in segments)
            rows += (int)Call(file, "Append", Save(segment), CancellationToken.None, 0L);
        return rows;
    }
}
