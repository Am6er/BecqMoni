using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using BecquerelMonitor;

// No serial port is selected. Exercise the same byte stream and delivery path as ReadPort.
static class VcpRiskTests
{
    static void Check(bool ok, string error)
    {
        if (!ok) throw new InvalidDataException(error);
    }

    static byte[] Wire(byte[] body, bool corrupt = false)
    {
        int crc = 65535;
        foreach (byte value in body)
        {
            crc ^= value;
            for (int bit = 0; bit < 8; bit++)
                crc = (crc >> 1) ^ ((crc & 1) == 1 ? 0xa001 : 0);
        }
        if (corrupt) crc ^= 1;
        var bytes = new List<byte> { 255, 254 };
        foreach (byte value in body.Concat(new byte[] { (byte)crc, (byte)(crc >> 8) }))
        {
            if (value == 253 || value == 254 || value == 165)
            {
                bytes.Add(253);
                bytes.Add((byte)~value);
            }
            else bytes.Add(value);
        }
        bytes.Add(165);
        return bytes.ToArray();
    }

    // Independent single-response ledger. Check the original CRC and escape bytes
    // by re-encoding each body, then feed the original transport bytes to the application.
    static void CheckWire(byte[] wire)
    {
        int cursor = 0;
        var bins = new List<int>();
        int seconds = -1, rejected = -1, block82 = -1;
        bool acknowledged = false;
        for (int block = 0; block <= 128; block++)
        {
            while (cursor < wire.Length && wire[cursor] == 255) ++cursor;
            int start = cursor;
            Check(cursor < wire.Length && wire[cursor++] == 254, "VCP wire start at " + block);
            var body = new List<byte>();
            while (cursor < wire.Length && wire[cursor] != 165)
            {
                byte b = wire[cursor++];
                if (b == 253)
                {
                    Check(cursor < wire.Length, "VCP truncated escape");
                    b = (byte)~wire[cursor++];
                }
                body.Add(b);
            }
            Check(cursor < wire.Length && body.Count >= 3, "VCP incomplete block " + block);
            ++cursor;
            byte[] p = body.Take(body.Count - 2).ToArray();
            Check(Wire(p).Skip(1).SequenceEqual(new ArraySegment<byte>(wire, start, cursor - start)), "VCP wire CRC " + block);
            if (block == 0 && !acknowledged && p[0] == 3)
            {
                string line = System.Text.Encoding.ASCII.GetString(p, 1, p.Length - 1).TrimEnd('\r', '\n');
                Check(line == "-ok stopped" || line == "-ok collecting", "VCP unexpected acknowledgement");
                acknowledged = true;
                --block;
                continue;
            }
            if (block == 128)
            {
                Check(p[0] == 4 && p.Length >= 15, "VCP wire status");
                seconds = BitConverter.ToInt32(p, 1) & 0x7ffffff;
                rejected = BitConverter.ToInt32(p, 11);
            }
            else
            {
                Check(p.Length == 259 && p[0] == 1 && BitConverter.ToUInt16(p, 1) == bins.Count, "VCP wire gap " + block);
                if (block == 82) block82 = start;
                for (int j = 3; j < p.Length; j += 4) bins.Add(BitConverter.ToInt32(p, j) & 0x7ffffff);
            }
        }
        Check(cursor == wire.Length, "extra bytes after VCP status");
        using (var reader = new Reader())
        {
            reader.FeedBytes(wire.Skip(block82).ToArray());
            Check(reader.Frames.Count == 0 && reader.Input.SnapshotRejected, "VCP original suffix accepted");
            reader.FeedBytes(wire);
            var frame = reader.Frames.Single();
            Check(frame.ElapsedTime == seconds && frame.InvalidPulses == rejected && frame.Hystogram.SequenceEqual(bins),
                "VCP original wire ledger");
        }
        Console.WriteLine("VCP wire bytes={0} valid={1} invalid={2} seconds={3}", wire.Length,
            bins.Sum(x => (long)x), rejected, seconds);
    }

    public static int ReplayWire(string path)
    {
        Check(new FileInfo(path).Length <= 131072, "VCP capture too large");
        CheckWire(File.ReadAllBytes(path));
        return 0;
    }

    public static int CaptureWire(string name)
    {
        Check(System.Text.RegularExpressions.Regex.IsMatch(name, @"\ACOM[1-9][0-9]*\z"), "explicit VCP port required");
        var bytes = new byte[131072];
        int count = 0;
        using (var port = new System.IO.Ports.SerialPort(name, 600000) {
            ReadBufferSize = bytes.Length, ReadTimeout = 500, WriteTimeout = 1000 })
        {
            port.Open();
            Thread.Sleep(500);
            Check(port.BytesToRead == 0, "VCP already streaming");
            byte[] request = Wire(new byte[] { 3, 45, 115, 104, 111 }); // -sho only
            port.Write(request, 0, request.Length);
            var watch = System.Diagnostics.Stopwatch.StartNew();
            while (watch.ElapsedMilliseconds < 5000 && count < bytes.Length)
            {
                try { count += port.Read(bytes, count, bytes.Length - count); }
                catch (TimeoutException) { if (count > 0) break; }
            }
        }
        Check(count > 0 && count < bytes.Length, "VCP response missing or oversized");
        // Keep even a failed transfer for local diagnosis, never overwrite a prior capture.
        string directory = Directory.CreateDirectory(Path.Combine("D:/BqMoni_Claude",
            "t271-wire-" + Guid.NewGuid().ToString("N"))).FullName;
        string path = Path.Combine(directory, "response.wire");
        using (var f = new FileStream(path, FileMode.CreateNew, FileAccess.Write)) f.Write(bytes, 0, count);
        Console.WriteLine("Local VCP recording: " + path);
        return ReplayWire(path);
    }

    static byte[] Status(int seconds, int? rejected)
    {
        var data = new List<byte> { 4 };
        data.AddRange(BitConverter.GetBytes(seconds));
        data.AddRange(new byte[] { 33, 0, 7, 0, 0, 0 });
        if (rejected.HasValue) data.AddRange(BitConverter.GetBytes(rejected.Value));
        return data.ToArray();
    }

    static List<byte[]> Packets(int[] bins, int seconds = 51, int? rejected = 17)
    {
        var list = new List<byte[]>();
        for (int offset = 0; offset < bins.Length; offset += 64)
        {
            var data = new List<byte> { 1, (byte)offset, (byte)(offset >> 8) };
            for (int i = offset; i < offset + 64; i++)
                data.AddRange(BitConverter.GetBytes(bins[i]));
            list.Add(data.ToArray());
        }
        list.Add(Status(seconds, rejected));
        return list;
    }

    sealed class Reader : IDisposable
    {
        internal readonly AtomSpectraVCPIn Input = AtomSpectraVCPIn.getInstance(Guid.NewGuid().ToString());
        internal int Channels = 8192;
        internal readonly List<AtomSpectraVCPInDataReadyArgs> Frames = new List<AtomSpectraVCPInDataReadyArgs>();
        internal Reader() { Input.DataReady += (sender, e) => Frames.Add(e); }
        internal void Feed(IEnumerable<byte[]> packets)
        {
            foreach (var p in packets) FeedBytes(Wire(p));
        }
        internal void FeedBytes(byte[] bytes)
        {
            // Fragment packets including escapes. Bytes beyond count are stale buffer contents.
            var buffer = Enumerable.Repeat((byte)254, 113).ToArray();
            for (int i = 0; i < bytes.Length;)
            {
                int n = Math.Min(bytes.Length - i, (i % 97) + 1);
                Array.Copy(bytes, i, buffer, 0, n);
                Input.ReceiveBytes(buffer, n, () => Channels);
                i += n;
            }
        }
        public void Dispose() { Input.Dispose(); }
    }

    static void Verify(List<byte[]> packets, int[] bins, int seconds, int rejected)
    {
        using (var r = new Reader())
        {
            // The first historical snapshot had exactly the integral of blocks 82..127.
            r.Feed(packets.Skip(82));
            Check(r.Frames.Count == 0 && r.Input.SnapshotRejected && r.Input.RejectedSnapshots == 1, "VCP first suffix published");
            r.Feed(packets);
            Check(r.Input.RejectedSnapshots == 1 && !r.Input.SnapshotRejected, "VCP rejection history lost");
            var first = r.Frames.Single();
            Check(first.Hystogram.SequenceEqual(bins) && first.ElapsedTime == seconds &&
                first.InvalidPulses == rejected, "VCP ledger");
            r.Feed(packets.Where((p, i) => i != 63));
            Check(r.Frames.Count == 1 && r.Input.SnapshotRejected, "missing VCP block");
            r.Feed(packets.Skip(1));
            r.Feed(packets.Take(64));
            r.Input.OnReadFailure(new IOException("unplug"));
            Check(r.Input.PortLost, "port loss");
            r.Input.OnPortOpened();
            r.Feed(packets.Skip(64));
            Check(!r.Input.PortLost && r.Frames.Count == 1, "prefix survived reconnect");
            r.Feed(packets.Take(65));
            r.Feed(packets.Skip(64)); // identical repeated block
            r.Feed(packets.Skip(128)); // repeated status
            Check(r.Frames.Count == 2 && r.Frames.Last().Hystogram.SequenceEqual(bins), "duplicate data");
            r.Feed(packets.Take(17));
            r.FeedBytes(Wire(packets[17], true));
            r.Feed(packets.Skip(18));
            Check(r.Frames.Count == 2, "accepted bad CRC");
            r.Feed(packets.Take(63));
            r.Feed(packets.Skip(64).Take(1));
            r.Feed(packets.Skip(63));
            Check(r.Frames.Count == 2, "accepted gap and reordering");
            r.Feed(packets);
            Check(!r.Input.SnapshotRejected && r.Frames.Count == 3 && first.Hystogram.SequenceEqual(bins)
                && !ReferenceEquals(first.Hystogram, r.Frames.Last().Hystogram), "VCP recovery");
        }
    }

    public static void TestVcpReplay()
    {
        int[] bins = Enumerable.Range(1, 8192).ToArray();
        bins[0] = 0xfefda5;
        var packets = Packets(bins);
        Verify(packets, bins, 51, 17);
        var wire = packets.SelectMany(p => Wire(p)).ToArray();
        CheckWire(wire);
        wire[12] ^= 1;
        bool rejected = false;
        try { CheckWire(wire); }
        catch (InvalidDataException e) when (e.Message == "VCP wire CRC 0") { rejected = true; }
        Check(rejected, "corrupt wire accepted");
        using (var r = new Reader())
        {
            r.Feed(packets);
            r.Feed(packets.Take(64));
            var conflict = (byte[])packets[63].Clone();
            conflict[3] ^= 1;
            r.Feed(new[] { conflict });
            r.Feed(packets.Skip(64));
            r.Feed(packets.Take(128));
            r.Feed(new[] { Status(52, 18).Take(13).ToArray() });
            r.Feed(Packets(bins, 50));
            r.Feed(Packets(bins, 52, 16));
            bins[5]--;
            bins[20] += 1000;
            r.Feed(Packets(bins, 53));
            Check(r.Frames.Count == 1 && r.Input.SnapshotRejected, "VCP counter regression");
            r.Input.BeginSeries();
            r.Feed(Packets(bins, 1, null));
            Check(r.Frames.Count == 2 && r.Frames[1].InvalidPulses == 0 &&
                r.Frames[1].ElapsedTime == 1 && r.Frames[0].Hystogram[5] == 6, "VCP legacy status after reset");
        }
    }

    public static void TestVcpDisconnectBoundaries()
    {
        var bins = Enumerable.Range(1, 8192).Select(i => i + 0xa4).ToArray();
        var packets = Packets(bins);
        var bytes = packets.Select(p => Wire(p)).ToArray();
        using (var r = new Reader())
        {
            r.Feed(packets);
            for (int cut = 1; cut <= 128; cut++)
            {
                for (int i = 0; i < cut; i++) r.FeedBytes(bytes[i]);
                r.Input.OnReadFailure(new IOException("USB interrupted"));
                r.Input.OnPortOpened();
                for (int i = cut; i < bytes.Length; i++) r.FeedBytes(bytes[i]);
                Check(r.Frames.Count == 1 && r.Input.SnapshotRejected, "VCP joined across port at " + cut);
            }
            // Mid-escape and mid-word. Retaining parser state could complete the old first block.
            foreach (int split in new[] { Array.IndexOf(bytes[0], (byte)253) + 1, 7 })
            {
                Check(split > 0, "missing escape fixture");
                r.FeedBytes(bytes[0].Take(split).ToArray());
                r.Input.OnPortOpened();
                r.FeedBytes(bytes[0].Skip(split).ToArray());
                r.Feed(packets.Skip(1));
                Check(r.Frames.Count == 1, "VCP joined inside packet");
            }
            var restarted = Enumerable.Repeat(1, 8192).ToArray();
            r.Feed(Packets(restarted, 1, 0));
            Check(r.Frames.Count == 1 && r.Input.SnapshotRejected, "VCP restart accepted");
            r.Feed(packets.Take(82));
            r.Input.BeginSeries();
            r.Feed(Packets(restarted, 1, 0).Skip(82));
            Check(r.Frames.Count == 1, "VCP crossed series");
            r.Feed(Packets(restarted, 1, 0));
            Check(r.Frames.Count == 2 && r.Frames.Last().Hystogram.SequenceEqual(restarted)
                && r.Frames.First().Hystogram.SequenceEqual(bins), "VCP restart recovery");
        }
    }

    public static void TestVcpLostStatusAndPrefix()
    {
        int[] bins = Enumerable.Range(1, 8192).ToArray();
        var a = Packets(bins);
        bins[0] += 300;
        var b = Packets(bins, 52);
        foreach (bool damagedStatus in new[] { false, true })
        using (var r = new Reader())
        {
            r.Feed(a.Take(128));
            if (damagedStatus) r.FeedBytes(Wire(a.Last(), true));
            r.Feed(b.Skip(82));
            Check(r.Frames.Count == 0 && r.Input.SnapshotRejected, "VCP stale prefix published under newer status");
            r.Feed(b);
            Check(r.Frames.Count == 1 && r.Frames[0].Hystogram.SequenceEqual(bins) && r.Frames[0].ElapsedTime == 52 &&
                r.Frames[0].InvalidPulses == 17, "VCP damaged status recovery");
        }
        using (var r = new Reader())
        {
            r.Feed(a.Take(82));
            r.FeedBytes(Wire(a.Last(), true));
            r.Feed(b.Skip(82));
            Check(r.Frames.Count == 0, "VCP ignored damaged boundary");
            r.Feed(b);
            Check(r.Frames.Count == 1 && r.Frames[0].Hystogram.SequenceEqual(bins) && r.Frames[0].ElapsedTime == 52 &&
                r.Frames[0].InvalidPulses == 17, "VCP partial recovery");
        }
    }

    public static void TestVcpNewPrefix()
    {
        using (var r = new Reader())
        {
            r.Feed(Packets(Enumerable.Repeat(700, 8192).ToArray()).Take(82));
            int[] replacement = Enumerable.Range(1, 8192).ToArray();
            r.Feed(Packets(replacement, 52, 18));
            Check(r.Frames.Count == 1 && r.Frames[0].Hystogram.SequenceEqual(replacement) &&
                r.Frames[0].ElapsedTime == 52 && r.Frames[0].InvalidPulses == 18, "VCP new prefix lost");
        }
    }

    public static void TestVcpRawRegression()
    {
        var bins = new int[8192];
        bins[0] = 100;
        bins[1] = 10;
        using (var r = new Reader())
        {
            r.Channels = 4096;
            r.Feed(Packets(bins));
            bins[0] = 0;
            bins[1] = 111;
            r.Feed(Packets(bins, 52));
            Check(r.Input.SnapshotRejected && r.Frames.Count == 1 && r.Frames[0].Hystogram[0] == 110,
                "fold hid a VCP decrease");
        }
    }

    public static void TestFoldLimit()
    {
        Check(AtomSpectraTcpAcquisition.Compress(new[] { 1, 2, 3 }, 2) == null, "fold discarded a tail");
        int[] full = Enumerable.Repeat(0x7ffffff, 8192).ToArray();
        using (var r = new Reader())
        {
            r.Channels = 512;
            r.Feed(Packets(full));
            Check(r.Frames.Single().Hystogram.All(x => x == 2147483632), "VCP fold near limit");
            r.Channels = 256;
            r.Feed(Packets(full));
            Check(r.Input.SnapshotRejected && r.Frames.Count == 1, "fold overflow");
        }
        var packet = new AtomSpectraTcpDataReadyArgs(full, 0, 1, 0, 0);
        Check(AtomSpectraTcpDeviceController.BuildArgs(packet, 256, 0) == null &&
            !AtomSpectraTcpDeviceController.SnapshotFits(full, 256, 256), "unsafe TCP replacement");
        Check(AtomSpectraTcpDeviceController.BuildArgs(packet, 512, 0).Histogram[511] == 2147483632,
            "TCP fold near limit");
    }

    sealed class Pending : SynchronizationContext
    {
        internal readonly Queue<Action> Work = new Queue<Action>();
        public override void Post(SendOrPostCallback d, object state) { Work.Enqueue(() => d(state)); }
    }

    // Real attach and deferred preset stop in a WinForms message loop. No port is selected.
    internal static void VerifyAttachedPreset()
    {
        var previous = SynchronizationContext.Current;
        var context = MainForm.originalContext;
        var pending = new Pending();
        try
        {
            MainForm.originalContext = pending;
            using (var r = new Reader())
            using (var c = new AtomSpectraDeviceController())
            {
                var data = new ResultData { EnergySpectrum = new EnergySpectrum(1, 8192) };
                data.DeviceConfig.Guid = r.Input.GUID;
                data.DeviceConfig.NumberOfChannels = 8192;
                data.DeviceConfig.InputDeviceConfig = new AtomSpectraDeviceConfig { ComPortName = null, BaudRate = 600000 };
                data.ResultDataStatus.PresetTime = 120;
                var wire = (System.Collections.Concurrent.ConcurrentQueue<byte>)r.Input.GetType()
                    .GetField("outcomming", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(r.Input);
                Action<string, string> answer = (command, text) =>
                {
                    Check(SpinWait.SpinUntil(() => wire.Contains((byte)165), 6000), "missing " + command);
                    string packet = System.Text.Encoding.ASCII.GetString(wire.ToArray());
                    Check(packet.Contains(command) && !packet.Contains("-rst"), "unexpected command at " + command);
                    while (wire.TryDequeue(out _)) { }
                    r.Input.OnLineReceived(text);
                };
                var reply = System.Threading.Tasks.Task.Run(() =>
                {
                    answer("-sta", "-ok");
                    answer("-inf", "FALL 5 F 1048576 RISE 2");
                });
                Check(c.AttachToDevice(data), "attach refused");
                reply.GetAwaiter().GetResult();
                var bins = Enumerable.Repeat(4, 8192).ToArray();
                r.Feed(Packets(bins, 120, 10));
                pending.Work.Dequeue()();
                bool done = false;
                SynchronizationContext.SetSynchronizationContext(new System.Windows.Forms.WindowsFormsSynchronizationContext());
                var stop = System.Threading.Tasks.Task.Run(() =>
                {
                    answer("-sto", "-ok");
                    answer("-sho", "-ok stopped");
                    var final = (int[])bins.Clone();
                    final[37] += 128; // Same whole second, more counts than the last streaming snapshot.
                    r.Feed(Packets(final, 121, 13));
                });
                Check(c.BeginDeferredStop(data, () => { c.StopMeasurement(data); done = true; }),
                    "preset did not defer");
                bins[37] += 11;
                r.Feed(Packets(bins, 121, 12));
                Check(pending.Work.Count == 1 && data.EnergySpectrum.ValidPulseCount == 32768, "last frame not queued");
                var watch = System.Diagnostics.Stopwatch.StartNew();
                while (!done && watch.ElapsedMilliseconds < 8000)
                {
                    System.Windows.Forms.Application.DoEvents();
                    Thread.Sleep(10);
                }
                stop.GetAwaiter().GetResult();
                bins[37] += 128;
                Check(done && !data.ResultDataStatus.Recording && data.EnergySpectrum.Spectrum.SequenceEqual(bins) &&
                    data.EnergySpectrum.ValidPulseCount == 32907 && data.EnergySpectrum.TotalPulseCount == 32920 &&
                    data.EnergySpectrum.MeasurementTime == 121, "preset lost last attached frame");
                while (pending.Work.Count > 0) pending.Work.Dequeue()();
                Check(data.EnergySpectrum.ValidPulseCount == 32907 && !c.StopInProgress, "late preset callback");
            }
        }
        finally
        {
            MainForm.originalContext = context;
            SynchronizationContext.SetSynchronizationContext(previous);
        }
    }

    public static void TestQueuedSnapshot()
    {
        var context = MainForm.originalContext;
        var pending = new Pending();
        try
        {
            MainForm.originalContext = pending;
            using (var r = new Reader())
            using (var c = new AtomSpectraDeviceController())
            {
                var data = new ResultData();
                data.ResultDataStatus.Recording = true;
                var spectrum = new EnergySpectrum { Spectrum = new int[8192] };
                c.PulseDetector.EnergySpectrum = spectrum;
                const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
                var type = c.GetType();
                type.GetField("resultData", flags).SetValue(c, data);
                type.GetField("resultDataStatus", flags).SetValue(c, data.ResultDataStatus);
                Action subscribe = () => type.GetMethod("SubscribeToData", flags).Invoke(c, new object[] { r.Input });
                subscribe();
                r.Feed(Packets(Enumerable.Repeat(9, 8192).ToArray()));
                subscribe();
                r.Feed(Packets(Enumerable.Repeat(2, 8192).ToArray(), 3, 5));
                pending.Work.Dequeue()();
                Check(spectrum.ValidPulseCount == 0, "queued VCP snapshot crossed reset");
                pending.Work.Dequeue()();
                Check(spectrum.ValidPulseCount == 16384 && spectrum.TotalPulseCount == 16389 &&
                    spectrum.MeasurementTime == 3 && pending.Work.Count == 0, "new VCP snapshot after reset");

                // Keep the same subscription and the local spectrum across a USB failure.
                var next = Enumerable.Repeat(2, 8192).ToArray();
                next[8191] += 7;
                var packets = Packets(next, 9, 6);
                r.Feed(packets.Take(82));
                r.Input.OnReadFailure(new IOException("USB interrupted"));
                r.Input.OnPortOpened();
                r.Feed(packets.Skip(82));
                r.Feed(Packets(Enumerable.Repeat(1, 8192).ToArray(), 1, 0));
                Check(pending.Work.Count == 0 && spectrum.ValidPulseCount == 16384 &&
                    spectrum.MeasurementTime == 3, "VCP reconnect overwrote document");
                r.Feed(packets);
                pending.Work.Dequeue()();
                Check(spectrum.Spectrum.SequenceEqual(next) && spectrum.ValidPulseCount == 16391 &&
                    spectrum.TotalPulseCount == 16397 && spectrum.MeasurementTime == 9 &&
                    data.ResultDataStatus.ElapsedTime.TotalSeconds == 9 && data.ResultDataStatus.Recording,
                    "VCP growing snapshot after reconnect");
            }
        }
        finally { MainForm.originalContext = context; }
    }

    public static void TestStoppedSnapshot()
    {
        var old = MainForm.originalContext;
        var probe = AppUi.Probe;
        try
        {
            foreach (string mode in new[] { "complete", "retry", "unmarked", "partial", "offline", "unanswered" })
            using (var r = new Reader())
            using (var c = new AtomSpectraDeviceController())
            {
                const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
                var pending = new Pending();
                MainForm.originalContext = pending;
                string warning = null;
                AppUi.Probe = (kind, message, caption) => { warning = message; return false; };
                var data = new ResultData { EnergySpectrum = new EnergySpectrum(1, 8192) };
                data.DeviceConfig.Guid = r.Input.GUID;
                data.DeviceConfig.InputDeviceConfig = new AtomSpectraDeviceConfig();
                data.ResultDataStatus.Recording = true;
                data.ResultDataStatus.PresetTime = 500;
                c.PulseDetector.EnergySpectrum = data.EnergySpectrum;
                c.GetType().GetField("resultData", flags).SetValue(c, data);
                c.GetType().GetField("deviceGuid", flags).SetValue(c, r.Input.GUID);
                c.GetType().GetField("resultDataStatus", flags).SetValue(c, data.ResultDataStatus);
                c.GetType().GetMethod("SubscribeToData", flags).Invoke(c, new object[] { r.Input });
                var bins = Enumerable.Repeat(1, 8192).ToArray();
                r.Feed(Packets(bins, 51, 2));
                pending.Work.Dequeue()();
                var wire = (System.Collections.Concurrent.ConcurrentQueue<byte>)r.Input.GetType()
                    .GetField("outcomming", flags).GetValue(r.Input);
                Action<string> expect = command =>
                {
                    Check(SpinWait.SpinUntil(() => wire.Contains((byte)165), 3000), "missing VCP " + command);
                    Check(System.Text.Encoding.ASCII.GetString(wire.ToArray()).Contains(command), "wrong VCP command");
                    while (wire.TryDequeue(out _)) { }
                };
                var board = System.Threading.Tasks.Task.Run(() =>
                {
                    expect("-sto");
                    if (mode == "unanswered") return;
                    r.Input.OnLineReceived("-ok");
                    expect("-sho");
                    bins[42] += 128;
                    if (mode != "unmarked") r.Input.OnLineReceived("-ok stopped");
                    var packets = Packets(bins, 51, 4);
                    if (mode == "partial" || mode == "retry") r.Feed(packets.Skip(1));
                    else if (mode == "offline") r.Input.OnReadFailure(new IOException("USB interrupted"));
                    else r.Feed(packets);
                    if (mode == "retry")
                    {
                        expect("-sho");
                        r.Input.OnLineReceived("-ok stopped");
                        r.Feed(packets);
                    }
                });
                c.StopMeasurement(data);
                board.GetAwaiter().GetResult();
                Check(warning == null && !data.ResultDataStatus.Recording, "VCP warning blocked stop " + mode);
                while (pending.Work.Count != 0) pending.Work.Dequeue()();
                bool ok = mode == "complete" || mode == "retry";
                var s = data.EnergySpectrum;
                Check(s.MeasurementTime == 51 && s.ValidPulseCount == (ok ? 8320 : 8192) &&
                    s.TotalPulseCount == (ok ? 8324 : 8194) && s.Spectrum[42] == (ok ? 129 : 1),
                    "VCP stopped counts " + mode);
                if (mode == "partial") expect("-sho");
                if (mode == "unmarked")
                {
                    int received = r.Frames.Count;
                    r.Input.BeginSeries();
                    r.Input.OnLineReceived("-ok stopped");
                    r.Feed(Packets(bins, 51, 4));
                    r.Input.OnLineReceived("-ok");
                    Check(r.Input.waitForAnswer("-ok", 100) && r.Frames.Count == received, "VCP late stopped reply");
                    r.Feed(Packets(new int[8192], 1, 0));
                    Check(r.Frames.Count == received + 1, "VCP new series suppressed");
                }
                Check(wire.All(b => b == 0xff), "unexpected extra VCP command " + mode);
                string expected = mode == "unanswered" ? BecquerelMonitor.Properties.Resources.ERRVcpStopUnconfirmed
                    : BecquerelMonitor.Properties.Resources.ERRVcpFinalSnapshot;
                Check(ok ? warning == null : warning == expected && !string.IsNullOrEmpty(expected), "VCP stop warning " + mode);
            }
        }
        finally { MainForm.originalContext = old; AppUi.Probe = probe; }
    }

    public static void TestUnconfirmedClear()
    {
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var probe = AppUi.Probe;
        var context = MainForm.originalContext;
        var pending = new Pending();
        try
        {
            int warnings = 0;
            AppUi.Probe = (kind, message, caption) =>
            {
                if (message == BecquerelMonitor.Properties.Resources.ERRVcpResetUnconfirmed) warnings++;
                return false;
            };
            MainForm.originalContext = pending;
            using (var r = new Reader())
            using (var c = new AtomSpectraDeviceController())
            {
                var old = new DateTime(2026, 1, 1);
                var data = new ResultData { StartTime = old, EnergySpectrum = new EnergySpectrum(1, 8192) };
                data.DeviceConfig.Guid = r.Input.GUID;
                data.DeviceConfig.InputDeviceConfig = new AtomSpectraDeviceConfig();
                data.MeasurementController = new MeasurementController(null, data) { DeviceController = c };
                data.ResultDataStatus.Recording = true;
                c.PulseDetector.EnergySpectrum = data.EnergySpectrum;
                var type = c.GetType();
                type.GetField("resultData", flags).SetValue(c, data);
                type.GetField("deviceGuid", flags).SetValue(c, r.Input.GUID);
                type.GetField("resultDataStatus", flags).SetValue(c, data.ResultDataStatus);
                type.GetMethod("SubscribeToData", flags).Invoke(c, new object[] { r.Input });
                var packets = Packets(Enumerable.Repeat(4, 8192).ToArray());
                r.Feed(packets);
                pending.Work.Dequeue()();
                r.Feed(packets);
                // Only an in-memory queue is used. No COM port is configured.
                var wire = (System.Collections.Concurrent.ConcurrentQueue<byte>)r.Input.GetType()
                    .GetField("outcomming", flags).GetValue(r.Input);
                Func<string, bool> clear = answer =>
                {
                    while (wire.TryDequeue(out _)) { }
                    var reply = System.Threading.Tasks.Task.Run(() =>
                    {
                        Check(SpinWait.SpinUntil(() => wire.Contains((byte)165), 3000), "reset command missing");
                        if (answer != null) r.Input.OnLineReceived(answer);
                    });
                    bool result = data.MeasurementController.ConfirmAndClearAsking(() => true);
                    reply.GetAwaiter().GetResult();
                    return result;
                };
                Check(!clear("-error") && !clear(null) && c.UpdatesPaused && warnings == 2, "unconfirmed VCP reset");
                pending.Work.Dequeue()();
                r.Input.OnPortOpened();
                r.Feed(packets);
                Check(data.StartTime == old && data.EnergySpectrum.ValidPulseCount == 32768 && pending.Work.Count == 0,
                    "ambiguous VCP reset changed document");
                c.DetachFromDevice(data);
                Check(!c.StartMeasurement(data) && !c.AttachToDevice(data) && c.UpdatesPaused &&
                    data.EnergySpectrum.ValidPulseCount == 32768, "unconfirmed VCP reset allowed restart");
                data.ResultDataStatus.Recording = true;
                Check(clear("-ok") && !c.UpdatesPaused && data.StartTime != old, "confirmed VCP reset");
                r.Feed(Packets(new int[8192], 0, 0));
                pending.Work.Dequeue()();
                Check(data.EnergySpectrum.ValidPulseCount == 0, "VCP reset did not resume");
                Check(!clear("-error") && c.UpdatesPaused, "second reset refusal");
                c.DetachFromDevice(data);
                data.DeviceConfig.Guid = Guid.NewGuid().ToString();
                // Check the start gate without configuring a real serial port.
                Check(c.TryClearMeasurementResult(data) && !c.UpdatesPaused &&
                    (bool)type.GetMethod("CanStart", flags).Invoke(c, null), "previous device blocked local clear");
            }
        }
        finally { MainForm.originalContext = context; AppUi.Probe = probe; }
    }

    public static void TestTcpProbeAndDisconnect()
    {
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        using (var s = new AtomSpectraTcpSession("offline", 1, 1000, 1000, null))
        using (var source = new AtomSpectraTcpAcquisition(null, 1000, 1000, "offline"))
        using (var prior = new AtomSpectraTcpAcquisition(null, 1000, 1000, "old"))
        {
            var type = s.GetType();
            var active = type.GetField("acquisition", flags);
            var receive = type.GetMethod("OnData", flags);
            var times = new List<int>();
            int resets = 0;
            s.DataReady += (sender, frame) => times.Add(frame.ElapsedTime);
            s.BoardReset += (sender, reset) => ++resets;
            Action<AtomSpectraTcpAcquisition, int> send = (device, t) => receive.Invoke(s, new object[] {
                device, new AtomSpectraTcpDataReadyArgs(new[] { 10 * t, 3 }, 0, t, 0, 0) });
            active.SetValue(s, source);
            try
            {
                send(source, 3);
                send(source, 1); // reconnect before Start has been accepted
                Check(times.Count == 0 && resets == 0, "TCP delivered a probe before start");
                type.GetMethod("ArmGuard", flags).Invoke(s, null);
                Check(s.CanFinishStart, "TCP valid start rejected");
                send(prior, 10);
                send(source, 3);
                send(source, 1);
                send(source, 4);
                Check(times.SequenceEqual(new[] { 3 }) && resets == 1, "TCP reset or retired connection");
                type.GetMethod("DisarmGuard", flags).Invoke(s, null);
                send(source, 5);
                Check(times.Count == 1 && !s.CanFinishStart, "TCP delivered a snapshot after stop");
                // Silent bridge: compare the very first snapshot to the document, folded by two.
                s.DocumentBins = new[] { 100, 10 };
                s.DocumentCounts = 110;
                type.GetMethod("ArmGuard", flags).Invoke(s, null);
                receive.Invoke(s, new object[] { source,
                    new AtomSpectraTcpDataReadyArgs(new[] { 0, 0, 100, 11 }, 0, 10, 0, 0) });
                Check(!s.CanFinishStart && times.Count == 1 && resets == 2, "TCP hidden channel loss at start");
            }
            finally { active.SetValue(s, null); }
        }
    }

    public static void TestTcpChannelWrap()
    {
        const int range = 1 << 27;
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        using (var s = new AtomSpectraTcpSession("offline", 1, 1000, 1000, null))
        using (var source = new AtomSpectraTcpAcquisition(null, 1000, 1000, "offline"))
        {
            var type = s.GetType();
            var active = type.GetField("acquisition", flags);
            var receive = type.GetMethod("OnData", flags);
            var frames = new List<AtomSpectraTcpDataReadyArgs>();
            int resets = 0;
            s.DataReady += (sender, frame) => frames.Add(frame);
            s.BoardReset += (sender, reset) => ++resets;
            Action<int, int, int, int> send = (bin, other, time, rejected) => receive.Invoke(s, new object[] {
                source, new AtomSpectraTcpDataReadyArgs(new[] { bin, other }, 17, time, rejected, 19) });
            Action arm = () => {
                frames.Clear();
                resets = 0;
                type.GetMethod("ArmGuard", flags).Invoke(s, null);
                send(range - 2, 20, 20000, 7);
            };
            active.SetValue(s, source);
            try
            {
                arm();
                send(3, 21, 20001, 8);
                send(5, 23, 20002, 8);
                Check(resets == 0 && frames.Count == 3 && frames[0].Histogram[0] == range - 2 &&
                    frames[1].Histogram[0] == range + 3 && frames[2].Histogram[0] == range + 5 &&
                    frames[1].CpuLoad == 17 && frames[1].InvalidPulses == 8 && frames[1].Cps == 19 &&
                    s.BoardCounts == range + 28 && s.BoardSeconds == 20002, "TCP wrap ledger");
                send(4, 28, 20003, 9);
                Check(resets == 1 && frames.Count == 3, "TCP masked loss after wrap");
                arm();
                send(3, 21, 20001, 8);
                var request = new AtomSpectraTcpAcquisition.ClearRequest();
                var clear = type.GetField("clearRequest", flags);
                clear.SetValue(s, request);
                Action<int, int> ack = (bin, t) => receive.Invoke(s, new object[] { source,
                    new AtomSpectraTcpDataReadyArgs(new[] { bin, 21 }, 0, t, 8, 0)
                    { WrittenClear = request, ClearAcknowledged = true } });
                ack(3, 20001);
                Check(frames.Count == 2 && s.BoardCounts == range + 24 &&
                    !(bool)type.GetField("clearObserved", flags).GetValue(s), "TCP raw frame confirmed clear");
                ack(1, 1);
                Check(frames.Count == 3 && s.BoardCounts == 22 && resets == 0 &&
                    (bool)type.GetField("clearObserved", flags).GetValue(s), "TCP clear retained wrap");
                clear.SetValue(s, null);

                arm();
                int second = 20000;
                for (int cycle = 1; cycle <= 15; cycle++)
                {
                    send(0, 20, ++second, 7);
                    for (int i = 1; i < 128; i++) send(i * (range / 128), 20, ++second, 7);
                    send(range - 1, 20, ++second, 7);
                }
                Check(resets == 0 && frames.Last().Histogram[0] == int.MaxValue, "TCP exact channel limit");
                int published = frames.Count;
                send(0, 20, ++second, 7);
                Check(resets == 1 && frames.Count == published && s.BoardCounts == (long)int.MaxValue + 20,
                    "TCP wrap overflow published");
                foreach (var bad in new Action[] {
                    () => send(1, 22, 1, 8), () => send(1, 19, 20001, 8),
                    () => send(1, 20, 20001, 0), () => send(range / 2, 20, 20001, 7),
                    () => send(1, 21, 20099, 7),
                    () => { type.GetMethod("OnLost", flags).Invoke(s, new object[] { source, EventArgs.Empty });
                            send(1, 20, 20001, 7); } })
                {
                    arm();
                    bad();
                    Check(resets == 1 && frames.Count == 1 && !s.CanFinishStart, "TCP ambiguous rollback accepted");
                }
            }
            finally { active.SetValue(s, null); }
        }
    }

    public static void TestQueuedTcpSnapshot()
    {
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var context = MainForm.originalContext;
        var pending = new Pending();
        try
        {
            MainForm.originalContext = pending;
            var data = new ResultData { EnergySpectrum = new EnergySpectrum(1, 2) };
            data.ResultDataStatus.Recording = true;
            data.DeviceConfig.Guid = Guid.NewGuid().ToString();
            data.DeviceConfig.NumberOfChannels = 2;
            using (var old = new AtomSpectraTcpSession("offline", 1, 1000, 1000, null))
            using (var current = new AtomSpectraTcpSession("offline", 1, 1000, 1000, null))
            {
                var c = new AtomSpectraTcpDeviceController();
                var session = c.GetType().GetField("session", flags);
                var receive = c.GetType().GetMethod("Acquisition_DataReady", flags);
                c.GetType().GetField("resultData", flags).SetValue(c, data);
                session.SetValue(c, old);
                var overflow = new AtomSpectraTcpDataReadyArgs(new[] { int.MaxValue, 1, 0, 0 }, 0, 1, 0, 0);
                receive.Invoke(c, new object[] { old, overflow });
                session.SetValue(c, current);
                pending.Work.Dequeue()();
                receive.Invoke(c, new object[] { current, overflow });
                Check(c.TryClearMeasurementResult(data), "local clear");
                pending.Work.Dequeue()();
                Check(data.ResultDataStatus.Recording && data.EnergySpectrum.ValidPulseCount == 0, "old TCP post stopped session");
                receive.Invoke(c, new object[] { current, new AtomSpectraTcpDataReadyArgs(new[] { 4, 7 }, 0, 8, 3, 0) });
                pending.Work.Dequeue()();
                Check(data.EnergySpectrum.TotalPulseCount == 14 && data.EnergySpectrum.ValidPulseCount == 11,
                    "new TCP snapshot lost");
                var reset = c.GetType().GetMethod("Session_BoardReset", flags);
                reset.Invoke(c, new object[] { current, new AtomSpectraTcpBoardResetArgs(8, 1, 11, 0, 0) });
                Check(c.TryClearMeasurementResult(data), "invalidate pending reset");
                pending.Work.Dequeue()();
                Check(data.ResultDataStatus.Recording, "delayed reset stopped another recording");
                data.ResultDataStatus.Recording = false;
                c.GetType().GetField("startingTcp", flags).SetValue(c, true);
                foreach (var t in new[] { 11, 12 })
                {
                    receive.Invoke(c, new object[] { current,
                        new AtomSpectraTcpDataReadyArgs(new[] { 5, t }, 0, t, 3, 0) });
                    pending.Work.Dequeue()();
                }
                Check(data.EnergySpectrum.ValidPulseCount == 11, "pending TCP start changed document");
                data.ResultDataStatus.Recording = true;
                c.GetType().GetMethod("FinishPendingSnapshot", flags).Invoke(c, null);
                Check(data.EnergySpectrum.ValidPulseCount == 17 && data.EnergySpectrum.Spectrum[1] == 12,
                    "modal wait lost last TCP snapshot");
                session.SetValue(c, null);
            }
        }
        finally { MainForm.originalContext = context; }
    }

    // One read-only -sho response. Each record: Int32 LE byte length, command, decoded payload.
    // The capturing reader already checked CRC. Re-frame independently for replay and fault injection.
    internal static int Replay(string path)
    {
        var packets = new List<byte[]>();
        var bins = new List<int>();
        using (var f = new BinaryReader(File.OpenRead(path)))
        {
            for (int index = 0; index <= 128; index++)
            {
                int length = f.ReadInt32();
                Check(index == 128 ? length >= 15 && length <= 1024 : length == 259, "record length");
                byte[] p = f.ReadBytes(length);
                Check(p.Length == length && p[0] == (index == 128 ? 4 : 1), "record command");
                packets.Add(p);
                if (index == 128) break;
                Check(BitConverter.ToUInt16(p, 1) == bins.Count, "record offset");
                for (int j = 3; j < length; j += 4) bins.Add(BitConverter.ToInt32(p, j) & 0x7ffffff);
            }
            Check(f.BaseStream.Position == f.BaseStream.Length, "unexpected trailing records");
        }
        int seconds = BitConverter.ToInt32(packets.Last(), 1) & 0x7ffffff;
        int rejected = BitConverter.ToInt32(packets.Last(), 11);
        Verify(packets, bins.ToArray(), seconds, rejected);
        Console.WriteLine("VCP replay OK: {0} channels, {1} counts, {2} s, {3} rejected", bins.Count,
            bins.Sum(x => (long)x), seconds, rejected);
        return 0;
    }
}
