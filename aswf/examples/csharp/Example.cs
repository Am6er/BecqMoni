using System;
using Aswf;

internal static class Example
{
    private const string Metadata =
        "{\"kind\":\"export\",\"source\":\"native\",\"title\":\"SDK\",\"calibration\":[0,3],\"grids\":{" +
        "\"1\":{\"channels\":3,\"calibration\":[1,2.5]}},\"fields\":{}}";

    // Three live blocks. Write consumes the current counts synchronously.
    private static void Demo(string path)
    {
        var counts = new uint[1033];
        using (var writer = AswfWriter.CreateLive(path, counts.Length))
        {
            writer.Write(counts, 1000000);
            foreach (uint value in new uint[] { 255, 65535, uint.MaxValue })
            {
                for (int i = 0; i < counts.Length; ++i) counts[i] = value;
                writer.Write(counts, 1000000);
            }
            // Six bit widths, eight and nine sparse hits, partial final byte.
            Array.Clear(counts, 0, counts.Length);
            uint[] levels = { 1, 3, 15, 255, 65535, uint.MaxValue };
            for (int i = 0; i < levels.Length * 64; ++i) counts[i] = levels[i / 64];
            for (int i = 1; i < 8; ++i) counts[384 + i] = 1;
            for (int i = 1; i < 9; ++i) counts[448 + i] = 1;
            counts[384] = counts[448] = uint.MaxValue;
            for (int i = 1024; i < counts.Length; ++i) counts[i] = 1;
            writer.Write(counts, 1000000);
            Array.Clear(counts, 0, counts.Length);
            counts[7] = 1;
            for (int i = 5; i < 513; ++i) writer.Write(counts, 1000000);
            using (var snapshot = AswfReader.OpenLive(path))
            {
                ulong sum = 0;
                foreach (var row in snapshot.ReadSlice(255, 258)) sum += row.Counts[7];
                if (snapshot.RowCount != 513 || snapshot.IsComplete || sum != 3)
                    throw new InvalidOperationException("unexpected live snapshot");
            }
            writer.Complete();
        }
    }

    private static void Demo8(string path)
    {
        var row = new Spectrum { Counts = new uint[] { 1, 2 }, DurationUs = 1000000,
                                 Session = 1, EndTicks = 17000000000000000L };
        var gps = new byte[16];
        BitConverter.GetBytes(55.75).CopyTo(gps, 0);
        BitConverter.GetBytes(37.625).CopyTo(gps, 8);
        var fields = row.Fields;
        fields.Add(1, gps);
        fields.Add(2, BitConverter.GetBytes(.125f));
        fields.Add(11, BitConverter.GetBytes(5f));
        fields.Add(12, BitConverter.GetBytes(.25f));
        fields.Add(13, BitConverter.GetBytes(4f));
        fields.Add(14, BitConverter.GetBytes(row.EndTicks - 5000000L));
        fields.Add(15, BitConverter.GetBytes(3f));
        fields.Add(16, BitConverter.GetBytes(150f));
        fields.Add(17, BitConverter.GetBytes(2f));
        fields.Add(18, BitConverter.GetBytes(760f));
        fields.Add(19, BitConverter.GetBytes(.5f));
        fields.Add(20, new byte[] { 1 });
        using (var dst = AswfWriter.CreateLiveV8(path, 2))
        {
            dst.Write(row);
            dst.Complete();
        }
        using (var src = AswfReader.Open(path))
        {
            var data = src.ReadRow(0).Fields;
            Console.WriteLine("ASWF {0} pressure={1} mmHg provider={2}",
                src.Major, BitConverter.ToSingle(data[18], 0), data[20][0]);
        }
    }

    private static int Main(string[] args)
    {
        try
        {
            if (args.Length < 2)
                throw new ArgumentException("demo|demo8|write|read|live|live31|peek|status|recover PATH | resume PATH [CHANNELS] | slice PATH START STOP | row PATH I | copy INPUT OUTPUT");
            if (args[0] == "demo8" && args.Length == 2)
            {
                Demo8(args[1]);
                return 0;
            }
            if (args[0] == "demo" && args.Length == 2)
            {
                Demo(args[1]);
                return 0;
            }
            if (args[0] == "write" && args.Length == 2)
            {
                Write(args[1]);
                return 0;
            }
            if (args[0] == "live31" || args[0] == "live" || args[0] == "resume" || args[0] == "recover")
            {
                int channels = args[0] == "resume" && args.Length == 3 ? int.Parse(args[2], System.Globalization.CultureInfo.InvariantCulture) : 2;
                if (channels < 1 || channels > 65536) throw new ArgumentOutOfRangeException("channels");
                using (var writer = args[0] == "live31" ? AswfWriter.CreateAppendOnly(args[1], channels) :
                                    args[0] == "live" ? AswfWriter.CreateLive(args[1], 2) :
                                    args[0] == "resume" ? AswfWriter.Resume(args[1]) : AswfWriter.Recover(args[1]))
                {
                    int n = args[0] == "live31" ? 256 : args[0] == "live" ? 513 : args[0] == "resume" ? 1 : 0;
                    uint[] counts = new uint[channels];
                    counts[0] = 1;
                    for (int i = 0; i < n; ++i) writer.Write(counts, 1000000);
                    writer.Complete();
                }
                return 0;
            }
            if (args[0] == "status")
            {
                using (var r = AswfReader.OpenLive(args[1]))
                    Console.WriteLine("visible={0} confirmed={1} tail={2} ambiguous={3}",
                        r.RowCount, r.ConfirmedRowCount, r.IncompleteTailBytes, r.HasAmbiguousTail ? 1 : 0);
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
