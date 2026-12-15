// Compiled only by benchmark.ps1, with the production file codecs and a private entry point.
using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;

namespace BecquerelMonitor
{
    internal sealed class FormatBenchmark : IWaterfallReader
    {
        const int Channels = 1024, Width = 10, Step = 60;
        const long Epoch = 1735689600;
        static readonly CancellationToken Token = CancellationToken.None;
        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
        public int ChannelCount => Channels;
        public long Count { get; private set; }
        public string FormatName => "Benchmark";
        public string Serial => "TEST";
        public string Warning => null;
        public double[] Calibration { get; } = new double[] { 0, 3 };
        public void Dispose() { }
        public AswfSlice Sum(long first, long last, CancellationToken token) => throw new NotSupportedException();

        static long End(long i) => Epoch + Step * (i + 1);
        static void Fill(long i, int[] bins)
        {
            Array.Clear(bins, 0, bins.Length);
            for (int j = 0; j < 64; j++)
                bins[(i * 37 + j * 151) % Channels] = (int)((i + j) % 9) + 1;
        }

        public bool ReadRow(long i, int[] bins, out AswfRow row)
        {
            Fill(i, bins);
            row = new AswfRow { Duration = Step, HasDate = true, Timestamp = End(i),
                UtcTicks = DateTimeOffset.FromUnixTimeSeconds(End(i)).UtcTicks };
            return true;
        }

        string kind;
        static uint V7Mask(string format) => format == "v7" ? 15U : format == "v7-31" ? 31U : 0U;
        string Extension => kind == "txt" ? ".txt" : kind == "ios" || kind == "android" ? ".rcspg" : ".aswf";
        void Write(string path, int rows, bool recording = false)
        {
            Count = rows;
            var bins = new int[Channels];
            if (kind == "ios" || kind == "android")
            {
                new RcspgWriter(this, kind == "android").Save(this, rows, path, Token, null);
                return;
            }
            if (V7Mask(kind) != 0)
            {
                const string metadata = "{\"kind\":\"export\",\"source\":\"native\",\"serial\":\"TEST\",\"calibration\":[0,3]}";
                using (var w = V7Mask(kind) == 31
                    ? Aswf.AswfWriter.CreateAppendOnly(path, Channels, metadata)
                    : Aswf.AswfWriter.CreateLive(path, Channels, metadata))
                {
                    var values = new uint[Channels];
                    for (int i = 0; i < rows; i++)
                    {
                        Fill(i, bins);
                        Buffer.BlockCopy(bins, 0, values, 0, Channels * 4);
                        w.Write(values, Step * 1000000, End(i) * TimeSpan.TicksPerSecond);
                    }
                    w.Complete();
                }
                return;
            }
            using (var f = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read, 32768))
            {
                if (kind == "v6")
                {
                    // Bulk file creation and the live recorder differ in their sync policy.
                    var w = new AswfWriter(f, Channels, Step, Calibration, Serial);
                    for (int i = 0; i < rows; i++)
                    {
                        Fill(i, bins);
                        w.Write(bins, Step, End(i), Step * 1000000L);
                        if (recording) f.Flush(true);
                    }
                    w.Finish(End(rows - 1));
                }
                else throw new ArgumentException(kind);
                f.Flush(true);
            }
        }

        void Append(string path, int rows)
        {
            var bins = new int[Channels];
            Fill(rows, bins);
            if (V7Mask(kind) != 0)
            {
                using (var w = Aswf.AswfWriter.Resume(path))
                {
                    var values = new uint[Channels];
                    Buffer.BlockCopy(bins, 0, values, 0, Channels * 4);
                    w.Write(values, Step * 1000000, End(rows) * TimeSpan.TicksPerSecond);
                    w.Complete();
                }
                return;
            }
            if (kind != "v6") throw new NotSupportedException();
            using (var f = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.Read, 32768))
            {
                using (var r = new AswfReader(path)) r.CheckCompletedRecording(null, Token);
                using (var r = new AswfReader(path))
                {
                    var w = new AswfWriter(f, r);
                    w.Write(bins, Step, End(rows), Step * 1000000L);
                    w.Finish(End(rows));
                    f.Flush(true);
                }
            }
        }

        sealed class View : IDisposable
        {
            readonly IWaterfallReader file;
            readonly WaterfallImportStore store;
            readonly Aswf.AswfReader live;
            readonly int[] bins = new int[Channels];
            readonly int[] expected = new int[Channels];
            internal View(string path, string format, int n)
            {
                try
                {
                    if (V7Mask(format) != 0)
                    {
                        live = Aswf.AswfReader.Open(path);
                        if (live.Mask != V7Mask(format) || live.Minor != 4)
                            throw new InvalidDataException("Unexpected ASWF profile for " + format);
                        if (live.RowCount != (ulong)n || live.Channels != Channels)
                            throw new InvalidDataException("v7 shape");
                    }
                    else
                    {
                        if (format == "v6") file = new AswfReader(path);
                        else
                        {
                            store = new WaterfallImportStore(path, Token);
                            file = store.Open();
                        }
                        if (file.Count != n || file.ChannelCount != Channels) throw new InvalidDataException("shape");
                    }
                }
                catch { Dispose(); throw; }
            }

            // The import streams use DeleteOnClose. Inspect the live handles, not directory entries.
            internal long TempBytes()
            {
                if (store == null) return 0;
                long bytes = 0;
                foreach (var field in typeof(WaterfallImportStore).GetFields(
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic))
                    if (field.GetValue(store) is FileStream f) bytes += f.Length;
                if (bytes == 0) throw new InvalidDataException("Missing import files");
                return bytes;
            }

            internal void Slice(int first, bool verify = false)
            {
                int i = first;
                if (live != null)
                {
                    foreach (var row in live.ReadSlice((ulong)first, (ulong)(first + Width)))
                    {
                        if (verify)
                        {
                            if (row.Index != (ulong)i || row.Counts.Length != Channels ||
                                row.EndTicks != End(i)*TimeSpan.TicksPerSecond || row.DurationUs != Step*1000000)
                                throw new InvalidDataException("v7 time or index");
                            Fill(i, expected);
                            for (int j = 0; j < Channels; j++)
                                if (row.Counts[j] != expected[j]) throw new InvalidDataException("v7 counts");
                        }
                        i++;
                    }
                    if (i != first + Width) throw new InvalidDataException("short slice");
                }
                else for (; i < first + Width; i++)
                {
                    if (!file.ReadRow(i, bins, out var row)) throw new InvalidDataException("row");
                    if (!verify) continue;
                    if (row.Timestamp != End(i) || row.Duration != Step || row.Microseconds != 0)
                        throw new InvalidDataException("time " + i + " " + row.Timestamp + " " + row.Duration);
                    Fill(i, expected);
                    for (int j = 0; j < Channels; j++)
                        if (bins[j] != expected[j]) throw new InvalidDataException("counts");
                }
            }

            public void Dispose() { live?.Dispose(); file?.Dispose(); store?.Dispose(); }
        }

        [StructLayout(LayoutKind.Sequential)]
        struct Io { internal ulong Reads, Writes, Other, BytesRead, BytesWritten, OtherBytes; }
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool GetProcessIoCounters(IntPtr process, out Io counters);
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool GetProcessTimes(IntPtr process, out long created, out long exited, out long kernel, out long user);
        static readonly Process Self = Process.GetCurrentProcess();
        static Io Counters()
        {
            if (!GetProcessIoCounters(Self.Handle, out Io c)) throw new System.ComponentModel.Win32Exception();
            return c;
        }
        static long Cpu()
        {
            if (!GetProcessTimes(Self.Handle, out _, out _, out long k, out long u))
                throw new System.ComponentModel.Win32Exception();
            return k + u;
        }
        static string Measure(string op, string format, int n, int start, int repetitions, Action<int> run)
        {
            var elapsed = new long[repetitions];
            GC.Collect();
            GC.WaitForPendingFinalizers();
            var before = Counters();
            long cpuStart = Cpu(), ticks = 0;
            for (int k = 0; k < repetitions; k++)
            {
                long t = Stopwatch.GetTimestamp();
                run(k);
                elapsed[k] = Stopwatch.GetTimestamp() - t;
                ticks += elapsed[k];
            }
            long cpu = Cpu() - cpuStart;
            var after = Counters();
            Self.Refresh();
            long peak = Self.PeakWorkingSet64;
            Array.Sort(elapsed);
            double seconds = (double)ticks / Stopwatch.Frequency;
            double count = repetitions;
            ulong reads = after.Reads - before.Reads, writes = after.Writes - before.Writes;
            return string.Format(Inv, "{0},{1},{2},{3},{4},{5:F6},{6},{7:F6},{8:F3},{9:F3},{10:F3},{11:F3},{12:F2},{13:F2},{14}",
                format, n, op, start, repetitions, 1000 * seconds / count,
                repetitions < 20 ? "" : (1000.0 * elapsed[(int)Math.Ceiling(count*.95)-1] / Stopwatch.Frequency).ToString("F6", Inv),
                cpu / 10000.0 / count, cpu / 100000.0 / seconds, reads / count, writes / count,
                (reads + writes) / seconds, (after.BytesRead-before.BytesRead)/count,
                (after.BytesWritten-before.BytesWritten)/count, peak);
        }

        static void Main(string[] args)
        {
            CultureInfo.CurrentCulture = Inv;
            var bench = new FormatBenchmark { kind = args[0] };
            int n = int.Parse(args[1], Inv), first = int.Parse(args[3], Inv);
            string mode = args[2], root = args[4], ext = bench.Extension;
            string path = Path.Combine(root, "data" + ext);
            string warm = Path.Combine(root, "warm" + ext);
            string result;
            long temp = 0;
            Counters(); Cpu(); Stopwatch.GetTimestamp();
            if (mode == "check-txt")
            {
                using (var view = new View(path, "txt", n + 1024))
                {
                    view.Slice(n - Width / 2, true);
                    view.Slice(n + 1024 - Width, true);
                }
                return;
            }
            if (mode == "write")
            {
                bench.Write(warm, 60);
                int repeat = n == 60 ? (bench.kind == "v6" ? 64 : 128) : 1;
                result = Measure(mode, bench.kind, n, -1, repeat, k =>
                    bench.Write(k == 0 ? path : Path.Combine(root, k.ToString("D4") + ext), n));
            }
            else if (mode == "record")
            {
                path = Path.Combine(root, "record" + ext);
                bench.Write(Path.Combine(root, "init" + ext), 60, true);
                result = Measure(mode, bench.kind, n, -1, 4, k => bench.Write(
                    k == 0 ? path : Path.Combine(root, "record" + k + ext), n, true));
                using (var view = new View(path, bench.kind, n)) view.Slice(n - Width, true);
            }
            else if (mode == "append")
            {
                bench.Append(warm, 60);
                // Resume scans the whole history for mask 31, as does opening it below.
                int repeat = n == 60 || V7Mask(bench.kind) == 15 ? 64 : 1;
                // Reopen for each append. Small trials have separate identical-length inputs.
                result = Measure(mode, bench.kind, n, n, repeat, k =>
                    bench.Append(n == 60 && k > 0 ? Path.Combine(root, k.ToString("D4") + ext) : path,
                        n == 60 ? n : n + k));
                int end = n + (n == 60 ? 1 : repeat);
                using (var view = new View(path, bench.kind, end)) view.Slice(end - Width, true);
            }
            else
            {
                using (var view = new View(warm, bench.kind, 60)) view.Slice(25, true);
                // Keep one view for repeated slices, including the actual import index.
                int repeat = n == 60 ? 256 : bench.kind == "v6" || V7Mask(bench.kind) == 15 ? 128 : 1;
                View current = null;
                try
                {
                    result = Measure("first", bench.kind, n, first, repeat, k =>
                    {
                        current = new View(path, bench.kind, n);
                        current.Slice(first);
                        if (k + 1 < repeat) { current.Dispose(); current = null; }
                    });
                    temp = current.TempBytes();
                    current.Slice(first, true);
                    long bytes = new FileInfo(path).Length;
                    string suffix = "," + bytes + "," + temp;
                    string ready = Measure("ready", bench.kind, n, first,
                        bench.kind == "v6" || V7Mask(bench.kind) != 0 ? 1024 : 65536, k => current.Slice(first));
                    current.Slice(first, true);
                    Console.WriteLine(result + suffix);
                    Console.WriteLine(ready + suffix);
                    return;
                }
                finally { current?.Dispose(); }
            }
            Console.WriteLine(result + "," + new FileInfo(path).Length + "," + temp);
        }
    }
}
