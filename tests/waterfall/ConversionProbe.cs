using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using Aswf;

internal static class ConversionProbe
{
    static readonly Type Converter = Assembly.LoadFrom("BecquerelMonitor.exe")
        .GetType("BecquerelMonitor.AswfConversion", true);
    static readonly MethodInfo ConvertMethod = Converter.GetMethod("Convert",
        BindingFlags.Static | BindingFlags.NonPublic);

    static void Check(bool value, string message)
    {
        if (!value) throw new Exception(message);
    }

    static void InvokeConversion(string source, string destination, CancellationToken token)
    {
        try { ConvertMethod.Invoke(null, new object[] { source, destination, token }); }
        catch (TargetInvocationException ex) { throw ex.GetBaseException(); }
    }

    static void Verify(string source, string destination, int rows, long total,
                       string sourceKind, int sourceVersion)
    {
        InvokeConversion(source, destination, CancellationToken.None);
        using (var result = AswfReader.Open(destination))
        {
            Check(result.Major == 8 && result.RowCount == (ulong)rows, "row count " + Path.GetFileName(source));
            Check((string)result.Metadata["kind"] == (sourceVersion == 6 ? sourceKind : "export"), "kind");
            Check((string)result.Metadata["source"] == (sourceVersion == 6 ? "aswf6" : "native"), "source");
            var original = (System.Collections.Generic.IDictionary<string, object>)result.Metadata["original"];
            Check(Convert.ToInt32(original["version"], System.Globalization.CultureInfo.InvariantCulture) == sourceVersion,
                "original version");
            if (sourceVersion == 6)
            {
                Check((string)original["kind"] == sourceKind, "original kind");
                if (sourceKind == "stitched")
                    Check(result.Metadata.ContainsKey("org.becqmoni.unverified_segments"), "missing journal warning metadata");
            }
            long actual = 0;
            int seen = 0;
            foreach (Spectrum row in result.ReadAll())
            {
                actual = checked(actual + row.Counts.Sum(x => (long)x));
                if (sourceVersion == 6)
                {
                    Check(row.Fields.ContainsKey(4) && row.Fields[4].Length == 8, "v6 flags TLV");
                    Check(row.Fields.ContainsKey(6) && row.Fields[6].Length == 20, "v6 raw-time TLV");
                }
                seen++;
            }
            Check(seen == rows && actual == total, "count totals");
        }
    }

    static void Reject(Action action, string message)
    {
        try { action(); }
        catch (Exception) { return; }
        throw new Exception("Expected failure: " + message);
    }

    static void Main(string[] args)
    {
        if (args.Length == 3 && args[2] == "single")
        {
            InvokeConversion(Path.GetFullPath(args[0]), Path.GetFullPath(args[1]), CancellationToken.None);
            using (var converted = AswfReader.Open(Path.GetFullPath(args[1])))
            {
                ulong rows = 0;
                long pulses = 0;
                foreach (Spectrum row in converted.ReadAll())
                {
                    rows++;
                    pulses = checked(pulses + row.Counts.Sum(x => (long)x));
                }
                Console.WriteLine("PASS converted {0} rows and {1} counts", rows, pulses);
            }
            return;
        }
        string fixtures = Path.GetFullPath(args[0]);
        string output = Path.GetFullPath(args[1]);
        Directory.CreateDirectory(output);
        Verify(Path.Combine(fixtures, "v1.aswf"), Path.Combine(output, "v1-copy.aswf"), 2, 10, null, 1);
        Verify(Path.Combine(fixtures, "v2.aswf"), Path.Combine(output, "v2-copy.aswf"), 2, 10, null, 2);
        Verify(Path.Combine(fixtures, "v3.aswf"), Path.Combine(output, "v3-copy.aswf"), 2, 10, null, 3);
        Verify(Path.Combine(fixtures, "v3early.aswf"), Path.Combine(output, "v3early-copy.aswf"), 260, 1300, null, 3);
        Verify(Path.Combine(fixtures, "v4.aswf"), Path.Combine(output, "v4-copy.aswf"), 1, 5, null, 4);
        Reject(() => InvokeConversion(Path.Combine(fixtures, "v4bad.aswf"), Path.Combine(output, "v4bad.aswf"), CancellationToken.None), "bad v4 CRC");
        Verify(Path.Combine(fixtures, "v5good.aswf"), Path.Combine(output, "v5-copy.aswf"), 2, 10, null, 5);
        Verify(Path.Combine(fixtures, "1.aswf"), Path.Combine(output, "v6-copy.aswf"), 1, 5, "stitched", 6);
        Verify(Path.Combine(fixtures, "duplicates.aswf"), Path.Combine(output, "duplicates-copy.aswf"), 2, 10, "stitched", 6);

        const BindingFlags all = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
        var reader = Converter.Assembly.GetType("BecquerelMonitor.AswfV7Reader", true);
        var overview = Converter.Assembly.GetType("BecquerelMonitor.WaterfallOverview", true);
        string working = Path.Combine(output, "own-ok.aswf");
        InvokeConversion(Path.Combine(fixtures, "own-ok.aswf"), working, CancellationToken.None);
        using (var file = AswfReader.Open(working))
        {
            var first = file.ReadAll().Single();
            Check(file.IsComplete && file.Minor == 4 && file.Mask == 15 &&
                (string)file.Metadata["source"] == "native" && file.Metadata.ContainsKey("org.becqmoni.history") &&
                !file.Metadata.ContainsKey("aswt_hex") && !first.Fields.ContainsKey(6) &&
                first.Fields[16384].Length == 20, "direct v6 recording conversion");
        }
        foreach (var name in new[] { "segment-bad", "wrong-device", "own-seq", "own-interval" })
        {
            string target = Path.Combine(output, name + ".aswf");
            try
            {
                InvokeConversion(Path.Combine(fixtures, name + ".aswf"), target, CancellationToken.None);
                throw new Exception("accepted " + name);
            }
            catch (InvalidDataException) { }
            Check(!File.Exists(target), "published " + name);
        }
        foreach (var name in new[] { "segment-good", "mixed-duplicates" })
        {
            string target = Path.Combine(output, name + ".aswf");
            InvokeConversion(Path.Combine(fixtures, name + ".aswf"), target, CancellationToken.None);
            using (var snapshot = (IDisposable)Activator.CreateInstance(reader, all, null, new object[] { target }, null))
            {
                if (name == "segment-good")
                {
                    Check(((string)reader.GetProperty("Warning", all).GetValue(snapshot)).Contains("00000001"), "segment flags");
                    continue;
                }
                var graph = overview.GetMethod("Build", BindingFlags.NonPublic | BindingFlags.Static).Invoke(null,
                    new object[] { snapshot, 0L, 2L, 0, 8192, 1, 1, 0, 8192, true, false, CancellationToken.None, false });
                foreach (string field in new[] { "Rate", "Band" })
                    Check(((double[])overview.GetField(field, all).GetValue(graph))[0] == 50, "duplicate " + field);
            }
        }
        foreach (var extra in new[] { "\"recovered\":false", "\"start\":\"-0\"", "\"original\":null",
            "\"base_us\":\"01\"", "\"fields\":{\"1\":\"bad\"}", "\"aswt_hex\":\"abc\"" })
        {
            string path = Path.Combine(output, Guid.NewGuid().ToString() + ".aswf");
            using (var writer = AswfWriter.Create(path, 2, "{\"kind\":\"export\",\"source\":\"native\"," + extra + "}"))
            {
                writer.Write(new uint[2], 1000000);
                writer.Complete();
            }
            try
            {
                using (var snapshot = (IDisposable)Activator.CreateInstance(reader, all, null, new object[] { path }, null))
                    throw new Exception("accepted " + extra);
            }
            catch (TargetInvocationException e) when (e.InnerException is InvalidDataException) { }
        }
        string saturated = Path.Combine(output, "saturated.aswf");
        using (var writer = AswfWriter.Create(saturated, 65536, "{\"kind\":\"export\",\"source\":\"native\"}", null, true))
        {
            var row = new Spectrum { DurationUs = 1000000, Counts = new uint[65536] };
            row.Fields.Add(0x800a, new byte[] { 0, 0, 0, 0, 1, 0, 0, 0, 0, 0 });
            writer.Write(row);
            writer.Complete();
        }
        using (var snapshot = (IDisposable)Activator.CreateInstance(reader, all, null, new object[] { saturated }, null))
        {
            var sum = reader.GetMethod("Sum", all).Invoke(snapshot, new object[] { 0L, 0L, CancellationToken.None });
            Check(!string.IsNullOrEmpty((string)sum.GetType().GetField("Warning", all).GetValue(sum)), "65536 saturated channels");
        }
        Console.WriteLine("PASS baseline CRC, journal conflict, ASWT flags, 50 CPS, metadata rejection");
        string protectedPath = Path.Combine(output, "protected.aswf");
        File.WriteAllText(protectedPath, "keep");
        Reject(() => InvokeConversion(Path.Combine(fixtures, "v1.aswf"), protectedPath, CancellationToken.None), "no overwrite");
        Check(File.ReadAllText(protectedPath) == "keep", "existing output changed");
        string canceledPath = Path.Combine(output, "cancelled.aswf");
        Reject(() => InvokeConversion(Path.Combine(fixtures, "v1.aswf"), canceledPath, new CancellationToken(true)), "cancellation");
        Check(!File.Exists(canceledPath), "cancelled output published");
        Reject(() => InvokeConversion(Path.Combine(fixtures, "v5.aswf"), Path.Combine(output, "damaged.aswf"), CancellationToken.None), "bad row CRC");
        Check(!File.Exists(Path.Combine(output, "damaged.aswf")), "invalid conversion published");
        Reject(() => InvokeConversion(Path.Combine(fixtures, "conflict.aswf"), Path.Combine(output, "conflict-copy.aswf"), CancellationToken.None), "conflicting duplicate");
        Check(!File.Exists(Path.Combine(output, "conflict-copy.aswf")), "conflicting duplicate published");
        Console.WriteLine("PASS ASWF v1, v2, v3, v4, v5, v6 conversion, raw v6 fields, cancellation and no overwrite");
    }
}
