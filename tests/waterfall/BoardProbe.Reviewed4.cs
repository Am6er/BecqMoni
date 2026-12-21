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
        SegmentScaleWithoutDevice();
        DistinctTlvBoundaries();
        NonContiguousRepeats();
        RecheckProgress();
        RejectedSerial();
        LateSerial();
        SerialAfterReopen();
        BusyIdentifiedSegment();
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
            Check((int)Get(c.Run(), "Rows") == 5, "r5: automatic refresh after erase");
            Check((long)Get(c.FileObj, "Rows") == 10, "r5: file rows");
            Check(c.Asked(1) == 2, "r5: asked again");
            byte[] saved = File.ReadAllBytes(c.TargetPath);
            Check((int)Get(c.Run(), "Rows") == 0 && c.Asked(1) == 3, "r5: rechecked, no duplicates");
            Check(File.ReadAllBytes(c.TargetPath).SequenceEqual(saved), "r5: unchanged on repeat");
            c.SetStatus(1, 503);
            Check(!(bool)Get(c.Run(), "Complete"), "r5: a failed recheck is not success");
            c.SetStatus(1, 200);
            c.SetEntry(1, Segment(12, 0, 5), 5);
            Check((int)Get(c.Run(), "Rows") == 5, "r5: retry after busy");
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

    static void RecheckProgress()
    {
        foreach (int status in new[] { 503, 500 })
        {
            using (var c = new Case())
            {
                int count = status == 503 ? 1 : 3;
                for (int i = 1; i <= count; i++)
                {
                    c.Add(i, true, Segment((uint)i, 0, 1), 1);
                    c.SetStarted(i, 0);
                }
                Check((int)Get(c.Run(), "Rows") == count, "retry: initial sync");
                for (int i = 1; i <= count; i++) c.SetStatus(i, status);
                c.Add(count + 1, true, Segment(20, 0, 2), 2);
                c.SetStarted(count + 1, 0);
                Check(!(bool)Get(c.Run(), "Complete"), "retry: first poll incomplete");
                var next = c.Run();
                Check((int)Get(next, "Rows") == 2 && !(bool)Get(next, "Complete"), "retry: new data despite old failure");
                for (int i = 1; i <= count; i++) c.SetStatus(i, 200);
                c.SetEntry(1, Segment(21, 0, 1), 1);
                var recovered = c.Run();
                Check((int)Get(recovered, "Rows") == 1 && (bool)Get(recovered, "Complete"), "retry: back to first");
            }
        }
    }

    static void BusyIdentifiedSegment()
    {
        using (var c = new Case())
        {
            c.Add(1, true, Segment(1, 0, 2), 2);
            c.Add(2, true, Segment(2, 0, 2), 2);
            c.SetStatus(1, 503);
            Check((bool)Get(c.Run(), "Busy"), "identified: busy");
            var next = c.Run();
            Check((int)Get(next, "Rows") == 2 && (bool)Get(next, "Busy"), "identified: retry reaches next segment");
            c.SetStatus(1, 200);
            Check((int)Get(c.Run(), "Rows") == 2 && c.Asked(2) == 1, "identified: no repeat download");
        }
    }

    static void SerialAfterReopen()
    {
        string path = Path.Combine(Dir, Guid.NewGuid().ToString("N") + ".aswf");
        byte[] first = Segment(10, 0, 1, serial: "A");
        Check(Append(NewFile(path), first) == 1, "serial: first segment");
        var file = Call(T("BoardWaterfallFile"), "Open", path, CancellationToken.None);
        Check(Append(file, first) == 0, "serial: repeat");
        Check(Throws(() => Append(file, Segment(11, 0, 1, serial: "B"))).Contains("Serial"), "serial: bound after reopen");
        Check(Append(file, Segment(10, 1, 1, serial: "A")) == 1, "serial: same device after reopen");
    }

    static void LateSerial()
    {
        string path = Path.Combine(Dir, Guid.NewGuid().ToString("N") + ".aswf");
        var file = NewFile(path);
        Check(Append(file, Segment(10, 0, 1)) == 1, "late serial: unknown device");
        byte[] before = File.ReadAllBytes(path);
        Check(Throws(() => Append(file, Segment(11, 0, 1, serial: "A"))).Contains("Serial"), "late serial: no guess");
        file = Call(T("BoardWaterfallFile"), "Open", path, CancellationToken.None);
        Check(Throws(() => Append(file, Segment(12, 0, 1, serial: "B"))).Contains("Serial"), "late serial: after reopen");
        Check(File.ReadAllBytes(path).SequenceEqual(before), "late serial: unchanged");
        Check(Append(file, Segment(10, 1, 1)) == 1, "late serial: original stream");
    }

    static void RejectedSerial()
    {
        string path = Path.Combine(Dir, Guid.NewGuid().ToString("N") + ".aswf");
        var file = NewFile(path);
        Call(file, "KeepScale", new double[] { 1.5, 0.25 });
        byte[] other = Segment(11, 0, 1, cal: "9,0.5", serial: "B");
        Check(Throws(() => Append(file, other)).Contains("Calibration"), "serial: rejected scale");
        Check(Append(file, Segment(12, 0, 1, serial: "A")) == 1, "serial: accept A after B rejected");
        Check(Throws(() => Append(file, Segment(13, 0, 1, serial: "B"))).Contains("Serial"), "serial: now bound to A");
    }

    static void SegmentScaleWithoutDevice()
    {
        string path = Path.Combine(Dir, Guid.NewGuid().ToString("N") + ".aswf");
        object file = NewFile(path);
        Check(Append(file, Segment(10, 0, 2)) == 2, "scale: first segment");
        byte[] before = File.ReadAllBytes(path);
        byte[] other = Segment(11, 0, 2, true, 1024, 0, "9,0.5");
        Check(Throws(() => Append(file, other)).Contains("Calibration"), "scale: mixed scales");
        object opened = Call(T("BoardWaterfallFile"), "Open", path, CancellationToken.None);
        Check(((double[])Get(opened, "Calibration")).Length == 0, "scale: no display calibration");
        Check(Throws(() => Append(opened, other)).Contains("Calibration"), "scale: mixed after reopen");
        Check(File.ReadAllBytes(path).SequenceEqual(before), "scale: no write on rejection");
        Check(Append(opened, Segment(12, 0, 2)) == 2, "scale: matching after reopen");

        string unknown = Path.Combine(Dir, Guid.NewGuid().ToString("N") + ".aswf");
        var raw = NewFile(unknown);
        Check(Append(raw, SensorSegment(20, 0, 2, "C")) == 2, "scale: raw segment");
        raw = Call(T("BoardWaterfallFile"), "Open", unknown, CancellationToken.None);
        Check(Throws(() => Append(raw, other)).Contains("Calibration"), "scale: cannot label old raw rows");
        Check(Append(raw, SensorSegment(20, 2, 1, "C")) == 1, "scale: raw continuation");
    }

    static byte[] ExtensionSegment(bool split)
    {
        string path = Path.Combine(Dir, Guid.NewGuid().ToString("N") + ".aswf");
        using (var writer = Aswf.AswfWriter.CreateAppendOnly(path, 1024))
        {
            var row = new Aswf.Spectrum { Session = 3, Sequence = 0, DurationUs = 5000000,
                EndTicks = 1350000000, Counts = new uint[1024] };
            row.Counts[7] = 1;
            row.Fields[11] = split ? new byte[] { 1 } : new byte[] { 1, 12, 2 };
            if (split) row.Fields[12] = new byte[] { 2 };
            writer.Write(row);
            writer.Complete();
        }
        return File.ReadAllBytes(path);
    }

    static void DistinctTlvBoundaries()
    {
        using (var c = new Case())
        {
            c.Add(1, true, ExtensionSegment(false), 1);
            Check((int)Get(c.Run(), "Rows") == 1, "TLV: first row");
            using (var file = Aswf.AswfReader.OpenLive(c.TargetPath))
                Check(file.Major == 7, "TLV: keep opaque v7 fields");
            byte[] before = File.ReadAllBytes(c.TargetPath);
            c.Add(2, true, ExtensionSegment(false), 1);
            Check(((List<string>)Get(c.Run(), "Rejected")).Count == 0, "TLV: identical repeat");
            byte[] split = ExtensionSegment(true);
            c.Add(3, true, split, 1);
            var rejected = (List<string>)Get(c.Run(), "Rejected");
            Check(rejected.Count == 1, "TLV: field boundaries matter");
            Check(File.ReadAllBytes(Path.Combine(Path.GetDirectoryName(c.TargetPath), rejected[0])).SequenceEqual(split),
                  "TLV: conflicting segment preserved");
            Check(File.ReadAllBytes(c.TargetPath).SequenceEqual(before), "TLV: target unchanged");
        }
    }

    static void NonContiguousRepeats()
    {
        string path = Path.Combine(Dir, Guid.NewGuid().ToString("N") + ".aswf");
        var file = NewFile(path);
        Check(Append(file, Segment(10, 0, 257), Segment(11, 0, 2), Segment(10, 259, 2)) == 261, "gaps: seed");
        file = Call(T("BoardWaterfallFile"), "Open", path, CancellationToken.None);
        Check(Append(file, Segment(10, 255, 7)) == 3, "gaps: compare across blocks, skip other session");
        Check(Append(file, Segment(10, 255, 7)) == 0, "gaps: reordered repeats");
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
