using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;

static partial class BoardProbe
{
    // Builds a small ASWF file in memory and returns its raw bytes.
    static byte[] SensorSegment(uint session, uint first, int rows, string unit, ushort? flags = null)
    {
        string path = Path.Combine(Dir, Guid.NewGuid().ToString("N") + ".aswf");
        global::Aswf.AswfWriter writer = global::Aswf.AswfWriter.CreateAppendOnly(path, 1024);
        for (int i = 0; i < rows; i++)
        {
            var row = new global::Aswf.Spectrum
            {
                Session = session,
                Sequence = first + (uint)i,
                DurationUs = 5000000,
                EndTicks = (long)(first + (uint)i + 1u) * 50000000L,
                Counts = new uint[1024]
            };
            row.Counts[7] = first + (uint)i + 1;
            row.Fields[8] = Encoding.UTF8.GetBytes(
                "{\"org.example.t\":{\"value\":20,\"unit\":\"" + unit + "\"}}");
            if (flags != null) row.Fields[4] = new byte[] { (byte)flags.Value, (byte)(flags.Value >> 8), 0, 0, 0, 0, 0, 0 };
            writer.Write(row);
        }
        writer.Complete();
        writer.Dispose();
        return File.ReadAllBytes(path);
    }

    // Entry point for the reviewed-again suite.
    static void CheckReviewedAgain()
    {
        RefusedRow();
        RefusedOpenSegment();
        ExactCalibration();
    }

    // Unit-mismatch rows are rejected on the second append.
    static void RefusedRow()
    {
        using (var c = new Case())
        {
            // First append: all "C" rows accepted.
            c.Add(1, true, SensorSegment(10, 0, 5, "C"), 5);
            var r1 = c.Run();
            Check((int)Get(r1, "Rows") == 5, "refused: first run rows");
            Check((bool)Get(r1, "Complete"), "refused: first run complete");

            // Mix units: "K" row should be rejected.
            c.Add(2, true, SensorSegment(10, 5, 5, "K"), 5);
            c.Add(3, true, SensorSegment(10, 10, 5, "C"), 5);
            var r2 = c.Run();
            Check((int)Get(r2, "Rows") == 5, "refused: second run rows");
            var rejected = (List<string>)Get(r2, "Rejected");
            Check(rejected.Count == 1, "refused: one rejected");
            Check((string)Get(r2, "Error") == null, "refused: no error");
            // Rejected segment file must exist next to the target.
            string folder = Path.GetDirectoryName(c.TargetPath);
            Check(File.Exists(Path.Combine(folder, rejected[0])), "refused: rejected file on disk");

            // Third refresh: nothing new, no rejections.
            var r3 = c.Run();
            Check((int)Get(r3, "Rows") == 0, "refused: third run rows");
            Check(((List<string>)Get(r3, "Rejected")).Count == 0, "refused: third run no rejects");
            Check(c.Asked(1) == 1, "refused: seg1 asked once");
            Check(c.Asked(2) == 1, "refused: seg2 asked once");
            Check(c.Asked(3) == 1, "refused: seg3 asked once");

            // File-level row count.
            Check((long)Get(c.FileObj, "Rows") == 10, "refused: file rows == 10");

            // Verify via the live reader.
            using (var reader = global::Aswf.AswfReader.OpenLive(c.TargetPath))
            {
                Check((ulong)Get(reader, "RowCount") == 10UL, "refused: reader row count");
            }
        }
    }

    // A corrupted segment header surfaces a descriptive error.
    static void RefusedOpenSegment()
    {
        using (var c = new Case())
        {
            // Zero out the first four bytes to break the header.
            byte[] bad = Segment(10, 0, 5);
            bad[0] = bad[1] = bad[2] = bad[3] = 0;
            c.Add(1, false, bad, 5);
            c.Add(2, true, Segment(10, 5, 5), 5);

            var r = c.Run();
            Check((int)Get(r, "Rows") == 5, "badhdr: rows from valid seg");
            string err = (string)Get(r, "Error");
            Check(err != null && err.Contains("seg_00001"), "badhdr: error mentions seg_00001");
            Check(((List<string>)Get(r, "Rejected")).Count == 0, "badhdr: no rejections");
            Check(!(bool)Get(r, "Complete"), "badhdr: not complete");
        }
    }

    // Calibration vector survives a round-trip through the file.
    static void ExactCalibration()
    {
        double v = double.Parse("0.0041473174454398996", System.Globalization.CultureInfo.InvariantCulture);
        string path = Path.Combine(Dir, Guid.NewGuid().ToString("N") + ".aswf");
        object file = NewFile(path, new double[] { 1.5, v });
        Append(file, Segment(10, 0, 5, true, 1024, 0, "1.5,0.0041473174454398996"));

        object opened = Call(T("BoardWaterfallFile"), "Open", path, CancellationToken.None);
        double[] cal = (double[])Get(opened, "Calibration");
        Check(cal[1] == v, "calib: value preserved exactly");
    }
}
