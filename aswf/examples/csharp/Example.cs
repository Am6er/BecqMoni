using System;
using Aswf;

internal static class Example
{
    private const string Metadata =
        "{\"kind\":\"export\",\"source\":\"native\",\"title\":\"SDK\",\"calibration\":[0,3],\"grids\":{" +
        "\"1\":{\"channels\":3,\"calibration\":[1,2.5]}},\"fields\":{}}";

    private static int Main(string[] args)
    {
        try
        {
            if (args.Length < 2)
                throw new ArgumentException("write PATH | read PATH | slice PATH START STOP | row PATH I");
            if (args[0] == "write" && args.Length == 2)
            {
                Write(args[1]);
                return 0;
            }
            if (args[0] == "live" || args[0] == "resume" || args[0] == "recover")
            {
                using (var writer = args[0] == "live" ? AswfWriter.CreateLive(args[1], 2) :
                                    args[0] == "resume" ? AswfWriter.Resume(args[1]) : AswfWriter.Recover(args[1]))
                {
                    int n = args[0] == "live" ? 513 : args[0] == "resume" ? 1 : 0;
                    for (int i = 0; i < n; ++i) writer.Write(new uint[] { 1, 0 }, 1000000);
                    writer.Complete();
                }
                return 0;
            }
            if (args[0] == "peek")
            {
                using (var reader = AswfReader.OpenLive(args[1]))
                {
                    if (reader.RowCount > 0) reader.ReadRow(reader.RowCount - 1);
                    Console.WriteLine("visible={0} closed={1}", reader.RowCount, reader.IsComplete ? 1 : 0);
                }
                return 0;
            }
            using (AswfReader reader = AswfReader.Open(args[1]))
            {
                if (args[0] == "copy" && args.Length == 3)
                {
                    using (var dst = AswfWriter.CreateLike(args[2], reader))
                    {
                        foreach (var spectrum in reader.ReadAll()) dst.Write(spectrum);
                        dst.Complete();
                    }
                    return 0;
                }
                System.Collections.Generic.IEnumerable<Spectrum> rows;
                if (args[0] == "read" && args.Length == 2)
                    rows = reader.ReadAll();
                else if (args[0] == "slice" && args.Length == 4)
                    rows = reader.ReadSlice(UInt64.Parse(args[2]), UInt64.Parse(args[3]));
                else if (args[0] == "row" && args.Length == 3)
                    rows = new[] { reader.ReadRow(UInt64.Parse(args[2])) };
                else
                    throw new ArgumentException("Invalid command.");
                ulong total = 0, count = 0;
                foreach (Spectrum row in rows)
                {
                    ulong sum = 0;
                    foreach (uint value in row.Counts)
                        sum += value;
                    total = checked(total + sum);
                    count++;
                    Console.WriteLine(
                        "row={0} N={1} grid={2} calibration={3} sum={4}", row.Index, row.Counts.Length,
                        row.Grid,
                        String.Join(",",
                                    Array.ConvertAll(
                                        row.Calibration,
                                        x => x.ToString(System.Globalization.CultureInfo.InvariantCulture))),
                        sum);
                }
                Console.WriteLine("rows={0} total={1}", count, total);
            }
            return 0;
        }
        catch (Exception e)
        {
            Console.Error.WriteLine(e.ToString());
            return 1;
        }
    }

    private static void Write(string path)
    {
        using (AswfWriter writer = AswfWriter.Create(path, 5, Metadata, new uint[] { 17, 0, 0, 0, 0 }, true))
        {
            writer.Write(new Spectrum { EndTicks = 10000000, DurationUs = 1000000, Session = 7, Sequence = 0,
                                        Grid = 0, Counts = new uint[] { 1, 0, 3, 4, 0 },
                                        Fields = { { 3, BitConverter.GetBytes(21.5f) } } });
            writer.Write(new Spectrum { EndTicks = 20000000, DurationUs = 1000000, Session = 7, Sequence = 1,
                                        Grid = 1, Counts = new uint[] { 0, UInt32.MaxValue, 2 } });
            byte[] pressure = System.Text.Encoding.UTF8.GetBytes(
                "{\"org.example.pressure.v1\":{\"value\":101325,\"unit\":\"Pa\"}}");
            Spectrum last = new Spectrum { EndTicks = 30000000,
                                           DurationUs = 1000000,
                                           Session = 7,
                                           Sequence = 2,
                                           Grid = 255,
                                           Counts = new uint[65],
                                           Calibration = new double[] { 0.25, 4.0 } };
            last.Counts[64] = 42;
            last.Fields.Add(8, pressure);
            writer.Write(last);
            writer.Complete();
        }
    }
}
