using System;
using BecquerelMonitor;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Forms;

static partial class BoardProbe
{
    // Points 2-6 of the review of PR 45 (17.12): each case fails on the code of 9c1ad29c.
    static void CheckReview45()
    {
        ReplacedSameSize();
        RefusedCalibrationScale();
        SameKeyOtherEndTicksAndFields();
        ErasedSameNameNoStart();
        RestPortInPlace();
    }

    // 2. A file replaced by another one of the same size and time stays untouched.
    static void ReplacedSameSize()
    {
        using (var c = new Case())
        {
            c.Add(1, true, Segment(10, 0, 5), 5);
            Check((int)Get(c.Run(), "Rows") == 5, "r2: first rows");
            DateTime stamp = File.GetLastWriteTimeUtc(c.TargetPath);
            string other = Path.Combine(Dir, Guid.NewGuid().ToString("N") + ".aswf");
            Append(NewFile(other), Segment(10, 0, 5));
            byte[] foreign = File.ReadAllBytes(other);
            Check(foreign.Length == new FileInfo(c.TargetPath).Length, "r2: the same size");
            File.WriteAllBytes(c.TargetPath, foreign);
            File.SetLastWriteTimeUtc(c.TargetPath, stamp);
            c.Add(2, true, Segment(10, 5, 5), 5);
            var r = c.Run();
            Check((string)Get(r, "Error") != null, "r2: the replacement is reported");
            Check(File.ReadAllBytes(c.TargetPath).SequenceEqual(foreign), "r2: the other file was written to");
        }
    }

    // 3. A refused calibration still keeps the segments of another scale apart.
    static void RefusedCalibrationScale()
    {
        string path = Path.Combine(Dir, Guid.NewGuid().ToString("N") + ".aswf");
        object file = NewFile(path, new double[0]);
        Call(file, "KeepScale", new double[] { 1.5, 0.25 });
        Check(Append(file, Segment(10, 0, 5)) == 5, "r3: own scale accepted");
        Check(Throws(() => Append(file, Segment(10, 5, 5, true, 1024, 0, "2.0,0.25"))).Contains("Calibration"), "r3: other scale");
        object opened = Call(T("BoardWaterfallFile"), "Open", path, CancellationToken.None);
        Check(Throws(() => Append(opened, Segment(10, 5, 5, true, 1024, 0, "2.0,0.25"))).Contains("Calibration"), "r3: other scale after reopening");
        Check(Append(opened, Segment(10, 5, 5)) == 5, "r3: own scale after reopening");
    }

    // 4. The same session and sequence with other end ticks or other sensor fields is a conflict.
    static void SameKeyOtherEndTicksAndFields()
    {
        using (var c = new Case())
        {
            c.Add(1, true, Segment(10, 0, 5), 5);
            c.Add(2, true, Segment(10, 0, 5, true, 1024, 0, "1.5,0.25", 1L), 5);
            var r = c.Run();
            Check((int)Get(r, "Rows") == 5, "r4: rows once");
            Check(((List<string>)Get(r, "Rejected")).Count == 1, "r4: end ticks conflict");
        }
        using (var c = new Case())
        {
            // the SDK does not count the row flags as part of the row: the same rows with other flags are one measurement
            c.Add(1, true, SensorSegment(10, 0, 5, "C", 0x0001), 5);
            c.Add(2, true, SensorSegment(10, 0, 5, "C", 0x0002), 5);
            var r = c.Run();
            Check((int)Get(r, "Rows") == 5 && ((List<string>)Get(r, "Rejected")).Count == 0, "r4: other row flags are no conflict");
        }
        using (var c = new Case())
        {
            c.Add(1, true, SensorSegment(10, 0, 5, "C"), 5);
            c.Add(2, true, SensorSegment(10, 0, 5, "K"), 5);
            var r = c.Run();
            Check((int)Get(r, "Rows") == 5, "r4: sensor rows once");
            Check(((List<string>)Get(r, "Rejected")).Count == 1, "r4: sensor fields conflict");
        }
    }

    // 5. After a flash erase a segment of the same name and size with no start time is read again.
    static void ErasedSameNameNoStart()
    {
        using (var c = new Case())
        {
            c.Add(1, true, Segment(10, 0, 5), 5);
            c.SetStarted(1, 0);
            Check((int)Get(c.Run(), "Rows") == 5, "r5: first rows");
            c.SetEntry(1, Segment(11, 0, 5), 5);
            Check((int)Get(c.Run(), "Rows") == 0 && c.Asked(1) == 1, "r5: the timer reads a taken segment again");
            Set(c.Sync, "Recheck", true);
            Check((int)Get(c.Run(), "Rows") == 5, "r5: rows after the erase");
            Check((long)Get(c.FileObj, "Rows") == 10, "r5: file rows");
            Check(c.Asked(1) == 2, "r5: asked again");
        }
        using (var c = new Case())
        {
            c.Add(1, true, Segment(10, 0, 5), 5);
            c.SetStarted(1, 0);
            c.SetRecordId(1, "a1");
            Check((int)Get(c.Run(), "Rows") == 5, "r5: first rows with a record id");
            c.SetEntry(1, Segment(11, 0, 5), 5);
            c.SetRecordId(1, "b2");
            Check((int)Get(c.Run(), "Rows") == 5, "r5: another record id is read at the timer");
            Check((int)Get(c.Run(), "Rows") == 0 && c.Asked(1) == 2, "r5: the same record id is not read again");
        }
    }

    // 6. The address of the profile includes the REST port.
    static void RestPortInPlace()
    {
        using (var fake = new FakeBoard())
        {
            var board = MakeBoard(fake);
            var form = (Form)New("BoardWaterfallForm", "Probe device", board, New("BoardWaterfallHost"));
            var cfg = (AtomSpectraTcpDeviceConfig)Get(board, "Config");
            string before = (string)Call(form, "PlaceKey");
            cfg.RestPort = cfg.RestPort + 1;
            Check((string)Call(form, "PlaceKey") != before, "r6: the port is part of the place");
            form.Dispose();
        }
    }
}
