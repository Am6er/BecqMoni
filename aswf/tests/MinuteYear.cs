using System;
using System.IO;
using Aswf;

// One sparse 1024-channel spectrum per minute for a non-leap year.
static class MinuteYear
{
    static void Check(bool ok, string step)
    {
        if (!ok) throw new InvalidDataException(step);
    }

    static void Main(string[] args)
    {
        const int rows = 365 * 24 * 60;
        var counts = new uint[1024];
        counts[7] = 1;
        string folder = Directory.CreateDirectory(args[0]).FullName;
        string path = Path.Combine(folder, "recording.aswf");
        using (var writer = AswfWriter.Create(path, counts.Length))
        using (var peer = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
        {
            long header = peer.Length;
            for (int i = 0; i < rows; i++)
            {
                if (i == rows - 1)
                {
                    long before = peer.Length;
                    bool rejected = false;
                    try { writer.Write(new uint[2], 60000000); }
                    catch (ArgumentException) { rejected = true; }
                    Check(rejected && peer.Length == before, "invalid row changed the file");
                }
                writer.Write(counts, 60000000);
                // The selected sparse spectrum produces a 65-byte ROW7.
                if (i % 8192 == 0 || i == rows - 1)
                    Check(peer.Length == header + 65L * (i + 1), "unexpected length");
            }
            Check(Directory.GetFiles(folder).Length == 1, "unexpected auxiliary file");
            writer.Complete();
        }
        using (var reader = AswfReader.Open(path))
        {
            int n = 0;
            foreach (var row in reader.ReadAll())
            {
                Check(row.Sequence == (uint)n && row.Index == (ulong)n && row.Counts[7] == 1,
                      "incorrect row");
                n++;
            }
            Check(n == rows, "incorrect row count");
            Console.WriteLine("PASS minute year: {0} rows, {1} bytes", n, new FileInfo(path).Length);
        }
    }
}
