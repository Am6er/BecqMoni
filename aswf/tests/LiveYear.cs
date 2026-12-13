using System;
using System.Diagnostics;
using System.IO;
using Aswf;

// Build with Aswf.cs and Live.cs to count bytes requested by the SDK, independent
// of OS caching and physical read-ahead. Timings are descriptive, not pass limits.
static class LiveYear
{
    sealed class Counter : FileStream
    {
        public long Bytes, Data, Earliest;
        public Counter(string path, bool write = false) : base(path, FileMode.Open,
            write ? FileAccess.ReadWrite : FileAccess.Read, write ? FileShare.Read : FileShare.ReadWrite) {}
        public override int Read(byte[] data, int pos, int n)
        {
            if (Earliest != 0 && Position >= Data && Position < Earliest)
            {
                // Older BLK7 headers are allowed for link checks, older spectra are not.
                long relative = Position - Data;
                Check(n == 32 && (relative == 0 || (relative+76) % (256*65+108) == 0));
            }
            int read = base.Read(data, pos, n);
            Bytes += read;
            return read;
        }
    }

    static void Check(bool ok)
    {
        if (!ok) throw new InvalidDataException("Unexpected recording state.");
    }

    static void Window(string path, int seconds)
    {
        var clock = Stopwatch.StartNew();
        using (var stream = new Counter(path))
        using (var snapshot = new AswfReader(stream, true))
        {
            ulong count = snapshot.RowCount;
            ulong n = Math.Min((ulong)(600 / seconds), count);
            ulong row = count - n;
            foreach (var spectrum in snapshot.ReadSlice(row, count))
            {
                Check(spectrum.Index == row && spectrum.Counts[7] == 1);
                ++row;
            }
            Check(row == count && stream.Bytes < 131072);
            Console.WriteLine("window_rows={0} visible={1} window_us={2} bytes_requested={3} peak_working_set={4}",
                n, count, clock.ElapsedTicks*1000000/Stopwatch.Frequency,
                stream.Bytes, Process.GetCurrentProcess().PeakWorkingSet64);
        }
    }

    static void CheckInAnotherProcess(string path, int seconds)
    {
        var info = new ProcessStartInfo(
            System.Reflection.Assembly.GetExecutingAssembly().Location,
            "\"" + path + "\" " + seconds.ToString(System.Globalization.CultureInfo.InvariantCulture) + " peek");
        info.UseShellExecute = false;
        info.CreateNoWindow = true;
        using (var child = Process.Start(info))
        {
            if (!child.WaitForExit(30000))
            {
                child.Kill();
                throw new TimeoutException("Independent reader stalled.");
            }
            Check(child.ExitCode == 0);
        }
    }

    static void CheckResume(string path, int seconds, int rows)
    {
        const int trials = 11;
        var times = new long[trials];
        long read = 0;
        var clock = Stopwatch.StartNew();
        using (var initial = AswfWriter.Resume(path))
            Check(initial.RowCount == (ulong)rows && initial.NextSequence == (uint)rows);
        long cold = clock.ElapsedTicks;
        for (int i = 0; i < trials; ++i)
        {
            clock.Restart();
            using (var counter = new Counter(path, true))
            using (var writer = new AswfWriter(counter, false))
            {
                times[i] = clock.ElapsedTicks;
                Check(writer.RowCount == (ulong)rows && writer.NextSequence == (uint)rows);
                Check(i == 0 || read == counter.Bytes);
                read = counter.Bytes;
                Check(read < 65536);
            }
        }
        Array.Sort(times);
        uint[] channels = new uint[1024];
        channels[7] = 1;
        using (var old = AswfReader.Open(path))
        {
            clock.Restart();
            using (var writer = AswfWriter.Resume(path))
            {
                writer.Write(channels, (ulong)seconds * 1000000);
                long first = clock.ElapsedTicks;
                Console.WriteLine("step={0} rows={1} cold_us={2} median_us={3} max_us={4} read_bytes={5} first_write_us={6}",
                    seconds, rows, Micros(cold), Micros(times[trials/2]), Micros(times[trials-1]), read, Micros(first));
                using (var current = AswfReader.OpenLive(path))
                    Check(current.RowCount == (ulong)rows + 1 && !current.IsComplete &&
                          current.ReadRow((ulong)rows).Counts[7] == 1);
                writer.Complete();
            }
            Check(old.RowCount == (ulong)rows && old.ReadRow((ulong)rows - 1).Sequence == (uint)rows - 1);
        }
    }

    // Independent of the reader: the synthetic fixtures have 65-byte rows
    // and a 76-byte full state in every nonzero block.
    const int LagBlocks = 16;
    static void CheckRecovery(string path, int seconds, int rows, int lag)
    {
        const int trials = 11;
        var times = new long[trials];
        long read = 0;
        var clock = Stopwatch.StartNew();
        using (var initial = AswfWriter.Recover(path))
        {
            Check(initial.RowCount == (ulong)rows && initial.NextSequence == (uint)rows);
            Check(initial.IncompleteTailBytes == 31);
        }
        long cold = clock.ElapsedTicks;
        int confirmed = (rows/256 - lag)*256;
        long first = 0, data = 0;
        using (var input = new BinaryReader(File.OpenRead(path)))
        {
            input.BaseStream.Position = 8;
            data = 32 + input.ReadUInt32() + 96;
            first = data + (confirmed/256-1)*(256L*65+108)-76;
        }
        for (int i = 0; i < trials; ++i)
        {
            clock.Restart();
            using (var counter = new Counter(path, true) { Data = data, Earliest = first })
            using (var writer = new AswfWriter(counter, true))
            {
                times[i] = clock.ElapsedTicks;
                Check(writer.RowCount == (ulong)rows && writer.NextSequence == (uint)rows);
                Check(writer.IncompleteTailBytes == 31);
                Check(i == 0 || read == counter.Bytes);
                read = counter.Bytes;
                Check(read < 196608L + 256L * (rows-confirmed));
            }
        }
        Array.Sort(times);
        var spectrum = new uint[1024];
        spectrum[7] = 1;
        clock.Restart();
        using (var writer = AswfWriter.Recover(path))
        {
            writer.Write(spectrum, (ulong)seconds * 1000000);
            long firstWrite = clock.ElapsedTicks;
            Check(writer.IncompleteTailBytes == 0);
            writer.Complete();
            Console.WriteLine("recover step={0} lag_blocks={1} rows={2} tail={3} first_us={4} median_us={5} max_us={6} read_bytes={7} first_write_us={8}",
                seconds, lag, rows, rows-confirmed, Micros(cold), Micros(times[trials/2]),
                Micros(times[trials-1]), read, Micros(firstWrite));
        }
        using (var r = AswfReader.Open(path))
            Check(r.RowCount == (ulong)rows+1 && r.ReadRow((ulong)rows).Sequence == (uint)rows);
    }

    static void CrashControl(string path, int seconds, int rows, bool lost, string lagPath = null)
    {
        var spectrum = new uint[1024];
        spectrum[7] = 1;
        byte[] slots = null;
        long slotStart = 0;
        using (var w = AswfWriter.CreateLive(path, 1024))
        {
            for (int i = 0; i <= rows; ++i)
            {
                w.Write(spectrum, (ulong)seconds * 1000000);
                if (lagPath == null || i+1 != (rows/256-LagBlocks)*256) continue;
                using (var reader = new BinaryReader(File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite)))
                {
                    reader.BaseStream.Position = 8;
                    slotStart = 32 + reader.ReadUInt32();
                    reader.BaseStream.Position = slotStart;
                    slots = reader.ReadBytes(96);
                    Check(slots.Length == 96);
                }
            }
        }
        using (var f = File.Open(path, FileMode.Open, FileAccess.ReadWrite))
        {
            f.SetLength(f.Length-65+31);
            if (lost)
            {
                byte[] header = new byte[32];
                Check(f.Read(header, 0, 32) == 32);
                f.Position = 32 + BitConverter.ToUInt32(header, 8) + (rows/256%2)*48 + 44;
                int value = f.ReadByte();
                f.Position--;
                f.WriteByte((byte)(value ^ 1));
            }
        }
        // Keep real earlier CKP7 slots while all later full rows survive.
        if (lagPath != null)
        {
            if (lagPath != path) File.Copy(path, lagPath);
            using (var f = File.OpenWrite(lagPath))
            {
                f.Position = slotStart;
                f.Write(slots, 0, slots.Length);
            }
        }
    }

    static long Micros(long ticks) { return ticks * 1000000 / Stopwatch.Frequency; }

    static void Main(string[] args)
    {
        int seconds = int.Parse(args[1], System.Globalization.CultureInfo.InvariantCulture);
        Check(seconds == 1 || seconds == 10 || seconds == 60);
        bool hour = args.Length > 2 && args[2] == "hour";
        int rows = (hour ? 3600 : 365 * 24 * 3600) / seconds;
        if (args.Length > 2 && args[2] == "peek")
        {
            using (var view = AswfReader.OpenLive(args[0]))
            {
                Check(!view.IsComplete && view.RowCount == (ulong)rows);
                Check(view.ReadRow((ulong)rows-1).Counts[7] == 1);
                Check(view.ReadRow(0).Index == 0);
                Check(view.ReadRow((ulong)rows/2).Index == (ulong)rows/2);
            }
            Console.WriteLine("PASS independent reader during recording");
            return;
        }
        if (args.Length > 2 && args[2] == "control")
        {
            // Same tail and same skip distance as the year. Only the history differs.
            int lastBlock = (rows - 1) / 256;
            int shortBlock = lastBlock & -lastBlock;
            rows = shortBlock * 256 + (rows - 1) % 256 + 1;
            var data = new uint[1024];
            data[7] = 1;
            string control = Path.Combine(Directory.CreateDirectory(args[0]).FullName, "control.aswf");
            using (var w = AswfWriter.CreateLive(control, 1024))
            {
                for (int i = 0; i < rows; ++i) w.Write(data, (ulong)seconds * 1000000);
                w.Complete();
            }
            CheckResume(control, seconds, rows);
            return;
        }
        string folder = Directory.CreateDirectory(args[0]).FullName;
        string path = Path.Combine(folder, "live.aswf");
        if (args.Length > 2 && args[2].StartsWith("crash", StringComparison.Ordinal))
        {
            bool lost = args[2].Contains("loss");
            bool lagged = args[2].Contains("lag");
            if (args[2].Contains("control"))
            {
                rows = ((lagged ? 32 : 16) + rows/256%16)*256 + rows%256;
            }
            if (args[2] == "crash-fixture")
            {
                CrashControl(path, seconds, rows, false, args.Length > 3 ? args[3] : null);
                return;
            }
            if (args[2].Contains("control") || args[2].Contains("create"))
                CrashControl(path, seconds, rows, lost, lagged ? path : null);
            CheckRecovery(path, seconds, rows, lagged ? LagBlocks : lost ? 1 : 0);
            if (!lost && !lagged) Verify(path, folder, seconds, rows);
            return;
        }
        if (args.Length > 2 && args[2] == "resume")
        {
            CheckResume(path, seconds, rows);
            Verify(path, folder, seconds, rows);
            return;
        }
        uint[] channels = new uint[1024];
        channels[7] = 1;
        var timer = Stopwatch.StartNew();
        using (var writer = AswfWriter.CreateLive(path, 1024))
        {
            for (int i = 0; i < rows; ++i)
            {
                writer.Write(channels, (ulong)seconds * 1000000);
                if (i != 0 && i+1 != 3600 / seconds && i != rows - 1) continue;
                long write = timer.ElapsedMilliseconds;
                var clock = Stopwatch.StartNew();
                using (var stream = new Counter(path))
                using (var snapshot = new AswfReader(stream, true))
                {
                    Check(!snapshot.IsComplete && snapshot.RowCount == (ulong)(i+1));
                    Check(snapshot.ReadRow((ulong)i).Counts[7] == 1);
                    Console.WriteLine("rows={0} write_ms={1} tail_us={2} bytes_requested={3} peak_working_set={4}",
                        i+1, write, clock.ElapsedTicks*1000000/Stopwatch.Frequency,
                        stream.Bytes, Process.GetCurrentProcess().PeakWorkingSet64);
                    Check(stream.Bytes < 65536);
                    Check(snapshot.ReadRow(0).Index == 0);
                    Check(snapshot.ReadRow((ulong)i/2).Index == (ulong)i/2);
                }
                Window(path, seconds);
            }
            if (!hour) CheckInAnotherProcess(path, seconds);
            timer.Restart();
            writer.Complete();
            Console.WriteLine("close_ms={0} length={1}", timer.ElapsedMilliseconds, new FileInfo(path).Length);
        }
        if (hour)
        {
            if (args.Length > 3) Window(args[3], seconds);
            return;
        }
        CheckResume(path, seconds, rows);
        Verify(path, folder, seconds, rows);
    }

    static void Verify(string path, string folder, int seconds, int rows)
    {
        var timer = Stopwatch.StartNew();
        using (var r = AswfReader.Open(path))
        {
            int n = 0;
            foreach (var row in r.ReadAll())
            {
                Check(row.Sequence == (uint)n && row.Index == (ulong)n && row.Counts[7] == 1);
                ++n;
            }
            Check(n == rows+1 && Directory.GetFiles(folder).Length == 1);
            Console.WriteLine("PASS live year step={0} rows={1} verify_ms={2} peak_working_set={3}",
                seconds, n, timer.ElapsedMilliseconds, Process.GetCurrentProcess().PeakWorkingSet64);
        }
    }
}
