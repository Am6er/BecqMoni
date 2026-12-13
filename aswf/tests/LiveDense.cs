using System;
using System.IO;
using Aswf;

// Exercise 64-bit addresses using actual data, including two new blocks above 2 GiB.
static class LiveDense
{
    static void Check(bool ok)
    {
        if (!ok) throw new InvalidDataException("Incorrect dense spectrum.");
    }

    static void Main(string[] args)
    {
        const int rows = 8449;
        var counts = new uint[65536];
        for (int j = 0; j < counts.Length; ++j) counts[j] = uint.MaxValue;
        string path = args[0];
        using (var w = AswfWriter.CreateLive(path, counts.Length))
        {
            for (int i = 0; i < rows; ++i)
            {
                counts[0] = (uint)i;
                w.Write(counts, 1000000);
            }
            using (var view = AswfReader.OpenLive(path))
            {
                Check(!view.IsComplete && view.RowCount == rows);
                foreach (uint index in new uint[] { 0, 255, 256, 4095, 8191, 8192, 8448 })
                {
                    var r = view.ReadRow(index);
                    Check(r.Counts[0] == index && r.Counts[65535] == uint.MaxValue);
                }
            }
            w.Complete();
        }
        Check(new FileInfo(path).Length > int.MaxValue);
        using (var w = AswfWriter.Resume(path))
        {
            Check(w.RowCount == rows);
            counts[0] = rows;
            w.Write(counts, 1000000);
            w.Complete();
        }
        using (var r = AswfReader.Open(path))
        {
            int n = 0;
            foreach (var row in r.ReadAll())
            {
                Check(row.Counts[0] == n && row.Counts.Length == 65536 && row.Counts[65535] == uint.MaxValue);
                ++n;
            }
            Check(n == rows+1);
            Console.WriteLine("PASS dense rows={0}, bytes={1}", n, new FileInfo(path).Length);
        }
    }
}
