using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using BecquerelMonitor;

// Real measurement controller, simulated cumulative device snapshots. Run in
// an isolated build with a copy of config. No device I/O or config changes.
public sealed class RecordingProbe : DeviceController, IDeviceLiveTimeSource
{
    const BindingFlags All = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
    static readonly Type Reader = typeof(MainForm).Assembly.GetType("BecquerelMonitor.AswfReader", true);
    static T Get<T>(object instance, string name) =>
        (T)instance.GetType().GetProperty(name, All).GetValue(instance);
    static void Set(object instance, string name, object value) =>
        instance.GetType().GetProperty(name, All).SetValue(instance, value);
    static T Field<T>(object instance, string name) =>
        (T)instance.GetType().GetField(name, All).GetValue(instance);
    static void Check(bool ok, string description)
    {
        if (!ok) throw new Exception(description);
    }
    sealed class StalledDisk : FileStream
    {
        internal readonly ManualResetEvent Entered = new ManualResetEvent(false);
        internal readonly ManualResetEvent Resume = new ManualResetEvent(false);
        internal StalledDisk(string path) : base(path, FileMode.Open, FileAccess.ReadWrite, FileShare.Read) { }
        public override void Write(byte[] buffer, int offset, int count)
        {
            Entered.Set();
            if (!Resume.WaitOne(8000)) throw new IOException("Timeout waiting for disk test");
            base.Write(buffer, offset, count);
        }
    }

    static void WaitForClose(object rec)
    {
        Check(SpinWait.SpinUntil(() => { System.Windows.Forms.Application.DoEvents(); return !Get<bool>(rec, "Busy"); }, 5000), "worker not closed");
    }

    public bool Refuse;
    public int Starts;
    public override bool StartMeasurement(ResultData d)
    {
        Starts++;
        return d.ResultDataStatus.Recording = !Refuse;
    }
    public override void StopMeasurement(ResultData d) => d.ResultDataStatus.Recording = false;
    public override bool AttachToDevice(ResultData d) => StartMeasurement(d);
    public override void DetachFromDevice(ResultData d) => StopMeasurement(d);
    public override void ClearMeasurementResult(ResultData d) => Array.Clear(d.EnergySpectrum.Spectrum, 0, d.EnergySpectrum.Spectrum.Length);

    internal static ResultData Bind(DocEnergySpectrum document, int n)
    {
        var d = new ResultData
        {
            DeviceConfig = new DeviceConfigInfo { DeviceType = "RecordingProbe", Guid = Guid.NewGuid().ToString(), NumberOfChannels = n },
            EnergySpectrum = new EnergySpectrum(1, n)
            {
                LiveTime = 100, MeasurementTime = 100, SerialNumber = "Test\"01", EnergyCalibration = new PolynomialEnergyCalibration
                { PolynomialOrder = 1, Coefficients = new[] { 0.1, 0.5 } }
            }
        };
        d.EnergySpectrum.Spectrum[n - 1] = 123;
        d.ResultDataStatus.PresetTime = 7200;
        d.ResultDataStatus.ElapsedTime = TimeSpan.FromSeconds(100);
        d.MeasurementController = new MeasurementController(document, d) { DeviceController = new RecordingProbe() };
        DeviceType.DeviceTypeMap["RecordingProbe"] = new DeviceType { Id = "RecordingProbe", DeviceControllerType = typeof(RecordingProbe) };
        DeviceConfigManager.GetInstance().DeviceConfigMap[d.DeviceConfig.Guid] = d.DeviceConfig;
        return d;
    }

    static object Arm(ResultData d, string path)
    {
        var rec = Get<object>(d.MeasurementController, "Waterfall");
        Set(rec, "FilePath", path);
        Set(rec, "IntervalSeconds", 5);
        Set(rec, "Enabled", true);
        return rec;
    }

    static void Feed(ResultData d, double live, int add, double? measured = null)
    {
        var sp = d.EnergySpectrum;
        sp.LiveTime = live;
        sp.Spectrum[sp.Spectrum.Length - 1] += add;
        d.ResultDataStatus.ElapsedTime = TimeSpan.FromSeconds(measured ?? live);
        d.MeasurementController.OnTimer(null, EventArgs.Empty);
    }

    static void Verify(string path, int n, long rows, double seconds, long pulses, bool complete)
    {
        bool v7;
        using (var probe = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
        {
            bool prefix = probe.ReadByte() == 'A' && probe.ReadByte() == 'S' && probe.ReadByte() == 'W';
            int digit = probe.ReadByte();
            v7 = prefix && (digit == '7' || digit == '8');
        }
        if (v7)
        {
            using (var file = Aswf.AswfReader.OpenLive(path))
            {
                Check(file.Channels == n && file.RowCount == (ulong)rows, "v7 shape");
                Check(file.IsComplete == complete && file.IncompleteTailBytes == 0, "v7 completion");
                var metadata = file.Metadata;
                Check((string)metadata["source"] == "native" && (string)metadata["kind"] == "export", "v7 provenance");
                Check((string)metadata["serial"] == "Test\"01", "v7 serial");
                var calibration = ((object[])metadata["calibration"]).Select(x => Convert.ToDouble(x, System.Globalization.CultureInfo.InvariantCulture));
                Check(calibration.SequenceEqual(new[] { 0.1, 0.5 }), "v7 scale");
                if (rows == 0) return;
                long total = 0;
                long duration = 0;
                foreach (var row in file.ReadAll())
                {
                    Check(row.Counts.Length == n, "v7 row channels");
                    total = checked(total + row.Counts.Sum(x => (long)x));
                    duration = checked(duration + (long)row.DurationUs);
                }
                Check(total == pulses, "v7 pulse sum");
                Check(Math.Abs(duration / 1000000.0 - seconds) < 0.000001, "v7 live time");
            }
            return;
        }
        using (var file = (IDisposable)Activator.CreateInstance(Reader, path))
        {
            Check(Get<int>(file, "ChannelCount") == n && Get<long>(file, "Count") == rows, "shape");
            Check(Get<bool>(file, "TrailerValid") == complete && string.IsNullOrEmpty(Get<string>(file, "Warning")), "trailer");
            Check(Get<string>(file, "Serial") == "Test\"01", "serial");
            Check(Get<double[]>(file, "Calibration").SequenceEqual(new[] { 0.1, 0.5 }), "scale");
            if (rows == 0) return;
            object sum = Reader.GetMethod("Sum", All).Invoke(file, new object[] { 0L, rows - 1, CancellationToken.None });
            long[] bins = Field<long[]>(sum, "Counts");
            Check(bins.Length == n && bins[n - 1] == pulses && bins.Sum() == pulses, "pulse sum");
            Check(Field<double>(sum, "Seconds") == seconds, "live time");
        }
    }

    // Use the same accepted pulse with and without the XML pulse history.
    // Skipping storage for ASWF must not suppress the histogram increment.
    static void CheckPulseHistory()
    {
        var detector = new CorrelativePulseDetector { EnergySpectrum = new EnergySpectrum(1, 1024) };
        var shape = new double[] { 0, 1, 0 };
        var type = detector.GetType();
        type.GetField("pulseShapeSize", All).SetValue(detector, shape.Length);
        type.GetField("peakPulseShape", All).SetValue(detector, shape);
        type.GetField("idealPulseShape", All).SetValue(detector, shape);
        type.GetField("peakHeight", All).SetValue(detector, 21.0);
        var process = type.GetMethod("ProcessPulse", All);
        var pulses = new PulseCollection();
        detector.Pulses = pulses;
        process.Invoke(detector, null);
        Check(pulses.Pulses.Count == 1 && detector.EnergySpectrum.Spectrum[21] == 1, "ordinary pulse history");
        detector.Pulses = null;
        process.Invoke(detector, null);
        Check(pulses.Pulses.Count == 1 && detector.EnergySpectrum.Spectrum[21] == 2, "counts without pulse history");
        Console.WriteLine("PASS audio spectrum and ASWF pulse handling");
    }

    sealed class ShortWriteDisk : FileStream
    {
        bool fail = true;
        internal ShortWriteDisk(string path) : base(path, FileMode.Open, FileAccess.ReadWrite, FileShare.Read) { }
        public override void Write(byte[] buffer, int offset, int count)
        {
            if (!fail) { base.Write(buffer, offset, count); return; }
            fail = false;
            base.Write(buffer, offset, 128);
            Flush(true);
            throw new IOException("Short write");
        }
    }

    static string CheckRecovery(string path, int channels, byte[] original)
    {
        string copy = Path.ChangeExtension(path, "recovered.aswf");
        string broken = Path.ChangeExtension(path, "partial.aswf");
        var recover = Reader.Assembly.GetType("BecquerelMonitor.WaterfallRecording", true)
            .GetMethod("Recover", BindingFlags.Static | BindingFlags.NonPublic);
        bool Offer()
        {
            using (var file = (IDisposable)Activator.CreateInstance(Reader, broken))
                return (bool)Reader.GetMethod("CanOfferRecovery", All).Invoke(file, null);
        }
        void Run(string output, bool ok, bool cancel = false)
        {
            var info = new FileInfo(broken);
            try
            {
                recover.Invoke(null, new object[] { broken, output, info.Length, info.LastWriteTimeUtc.Ticks,
                    (long)BitConverter.ToUInt32(original, original.Length - 64 + 28), new CancellationToken(cancel) });
                Check(ok, "recovery unexpectedly succeeded");
            }
            catch (TargetInvocationException ex) when (!ok && (cancel ? ex.InnerException is OperationCanceledException :
                ex.InnerException is IOException || ex.InnerException is InvalidDataException)) { }
        }
        var body = original.Take(original.Length - 64).ToArray();
        File.WriteAllBytes(broken, original);
        Check(!Offer(), "no recovery for valid file");
        File.WriteAllBytes(broken, body);
        using (var busy = File.Open(broken, FileMode.Open, FileAccess.Write, FileShare.Read))
        {
            Check(!Offer(), "live writer excluded");
            Run(copy, false);
        }
        Check(Offer(), "missing trailer");
        Run(path, false);
        Run(broken, false);
        Run(copy, false, true);
        Check(File.ReadAllBytes(path).SequenceEqual(original) && File.ReadAllBytes(broken).SequenceEqual(body),
            "source and existing destination preserved");
        var damaged = (byte[])body.Clone();
        damaged[4104 + 16426] ^= 1;
        File.WriteAllBytes(broken, damaged);
        Run(copy, false);
        Check(!File.Exists(copy), "corrupted row not published");
        var fragment = body.Concat(new byte[127]).ToArray();
        File.WriteAllBytes(broken, fragment);
        Run(copy, true);
        Check(File.ReadAllBytes(broken).SequenceEqual(fragment), "partial tail preserved in original");
        Check(File.ReadAllBytes(copy).Take(body.Length).SequenceEqual(body), "original rows recovered verbatim");
        Verify(copy, channels, 3, 14, 20, true);
        File.Delete(broken);
        Console.WriteLine("PASS recovery, active writer, CRC, cancellation, partial tail and no overwrite");
        return copy;
    }

    static void CheckResume(string path, int channels)
    {
        byte[] prefix = File.ReadAllBytes(path);
        using (var disk = new ShortWriteDisk(path))
        using (var file = (IDisposable)Activator.CreateInstance(Reader, path))
        {
            var writerType = Reader.Assembly.GetType("BecquerelMonitor.AswfWriter", true);
            var writer = writerType.GetConstructor(All, null, new[] { typeof(FileStream), Reader }, null)
                .Invoke(new object[] { disk, file });
            try
            {
                writerType.GetMethod("Write", All).Invoke(writer, new object[] { new int[channels], 5, 1800000000L, 5000000L });
                throw new Exception("write failure ignored");
            }
            catch (TargetInvocationException ex) when (ex.InnerException is IOException)
            {
                Check(Get<bool>(writer, "RestoredCheckpoint"), "previous trailer restored");
            }
        }
        Check(prefix.SequenceEqual(File.ReadAllBytes(path)), "short append rolled back byte for byte");
        var data = Bind(null, channels);
        var controller = data.MeasurementController;
        var device = (RecordingProbe)controller.DeviceController;
        var rec = Get<object>(controller, "Waterfall");
        using (var file = (IDisposable)Activator.CreateInstance(Reader, path))
            rec.GetType().GetMethod("BindCompleted", All).Invoke(rec, new object[] {
                path, Get<long>(file, "Count"), (uint)Get<long>(file, "HdrCrc"), Get<int>(file, "IntervalSeconds") });
        Set(rec, "Append", true);
        Set(rec, "Enabled", true);
        var corrupt = (byte[])prefix.Clone();
        corrupt[4104 + 16426] ^= 1;
        File.WriteAllBytes(path, corrupt);
        try
        {
            rec.GetType().GetMethod("SaveCompleted", All).Invoke(rec, new object[] { path, null });
            throw new Exception("Save accepted a damaged middle row");
        }
        catch (TargetInvocationException ex) when (ex.InnerException is InvalidDataException) { }
        string rejected = path + ".rejected.aswf";
        try
        {
            rec.GetType().GetMethod("SaveCompleted", All).Invoke(rec, new object[] { path, rejected });
            throw new Exception("Save As accepted a damaged middle row");
        }
        catch (TargetInvocationException ex) when (ex.InnerException is InvalidDataException) { }
        Check(!File.Exists(rejected) && !controller.StartRecording() && device.Starts == 0 &&
            File.ReadAllBytes(path).SequenceEqual(corrupt), "corrupted recording copied or resumed");
        File.WriteAllBytes(path, prefix);
        data.EnergySpectrum.SerialNumber = null;
        data.DeviceConfig.InputDeviceConfig = new RadiaCodeDeviceConfig { DeviceSerial = "Test\"01" };
        DeviceConfigManager.GetInstance().DeviceConfigMap[data.DeviceConfig.Guid] = new DeviceConfigInfo
            { InputDeviceConfig = new RadiaCodeDeviceConfig { DeviceSerial = "Other" } };
        Check(!controller.StartRecording() && device.Starts == 0, "managed device serial mismatch");
        DeviceConfigManager.GetInstance().DeviceConfigMap[data.DeviceConfig.Guid] = data.DeviceConfig;
        data.DeviceConfig.InputDeviceConfig = null;
        data.EnergySpectrum.SerialNumber = "Other";
        Check(!controller.StartRecording() && device.Starts == 0, "serial mismatch");
        data.EnergySpectrum.SerialNumber = "Test\"01";
        using (var busy = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.Read))
            Check(!controller.StartRecording() && device.Starts == 0, "second writer");
        device.Refuse = true;
        Check(!controller.StartRecording() && device.Starts == 1, "resume refused");
        device.Refuse = false;
        Check(controller.StartRecording(), "resume empty");
        controller.StopRecording();
        WaitForClose(rec);
        Check(prefix.SequenceEqual(File.ReadAllBytes(path)), "no mutation on refusal or no data");

        Set(rec, "Enabled", true);
        Check(controller.StartRecording(), "resume start");
        Feed(data, 105, 9);
        Check(SpinWait.SpinUntil(() => Get<long>(rec, "Rows") == 4, 5000), "resume first flush");
        Verify(path, channels, 4, 19, 29, true);
        Feed(data, 107, 3);
        controller.StopRecording();
        WaitForClose(rec);
        Verify(path, channels, 5, 21, 32, true);
        Check(prefix.Take(prefix.Length - 64).SequenceEqual(File.ReadAllBytes(path).Take(prefix.Length - 64)),
            "resume preserves header and old rows");
        Set(rec, "Enabled", true);
        Check(controller.StartRecording(), "resume again");
        Feed(data, 108, 6);
        controller.StopRecording();
        WaitForClose(rec);
        Verify(path, channels, 6, 22, 38, true);
        Console.WriteLine("PASS resume, lock, refusal, empty, original rows and repeated continuation");
    }

    static void CheckRowTiming(string dir)
    {
        var data = Bind(null, 8192);
        data.EnergySpectrum.LiveTime = 90;
        var path = Path.Combine(dir, "timing.aswf");
        var rec = Arm(data, path);
        Set(rec, "IntervalSeconds", 1);
        Check(data.MeasurementController.StartRecording(), "timing start");
        Feed(data, 90.999741, 201, 101);
        Feed(data, 90.999741, 0, 101); // repeat of the same snapshot
        Feed(data, 91.999486, 178, 102);
        Feed(data, 92.999187, 219, 103);
        Feed(data, 94.998590, 440, 105); // no snapshot at 104
        Feed(data, 95.998300, 225, 106);
        Feed(data, 96.248255, 54, 106.25);
        data.MeasurementController.StopRecording();
        WaitForClose(rec);
        Check(Get<string>(rec, "LastError") == null, "timing stop");
        using (var file = Aswf.AswfReader.Open(path))
        {
            var rows = file.ReadAll().ToArray();
            Check(rows.Select(r => r.DurationUs).SequenceEqual(new ulong[] {
                999741, 999745, 999701, 1999403, 999710, 249955 }),
                "row exposure (us): " + string.Join(", ", rows.Select(r => r.DurationUs)));
            Check(rows.Select(r => r.Counts[8191]).SequenceEqual(new uint[] { 201, 178, 219, 440, 225, 54 }),
                "counts must stay with their snapshots");
        }
        Console.WriteLine("PASS one-second cadence, exact live microseconds, delayed packet and partial stop");
    }

    // Exercise the in-memory encoding independently of file compression.
    static void CheckPackedSummaries()
    {
        object New(string name, params object[] args) => Activator.CreateInstance(
            Reader.Assembly.GetType("BecquerelMonitor." + name, true), All, null, args, null);
        long[] Counts(object b) => Field<long[]>(b, "Counts");
        float[] Peaks(object b) => Field<float[]>(b, "Peak");
        const ulong exposure = 333333;
        double live = exposure / 1000000.0;
        var row = New("AswfRow");
        row.GetType().GetField("ExposureUs", All).SetValue(row, exposure);
        var run = New("WaterfallSummaryTree+Run");
        run.GetType().GetField("Head", All).SetValue(run, row);

        foreach (bool peaks in new[] { false, true })
        foreach (string kind in new[] { "zero", "mixed", "partial", "large", "dense" })
        {
            int n = kind == "partial" ? 129 : 128;
            object Block() => New("WaterfallCache+Block", n);
            var input = Block();
            if (kind != "zero")
            {
                // Empty group, non-aligned widths, a full 32-bit lane, and
                // an escaped rate which cannot be represented by a count.
                for (int i = 32; i < n; i++)
                {
                    Counts(input)[i] = i;
                    if (peaks) Peaks(input)[i] = (float)((i % 7) / live);
                }
                Counts(input)[95] = 0xffffff;
                if (peaks)
                {
                    Peaks(input)[95] = (float)(254 / live);
                    Peaks(input)[127] = 0.125f;
                }
                if (kind == "large") Counts(input)[n - 1] = long.MaxValue - 1;
                if (kind == "dense")
                    for (int i = 0; i < n; i++)
                    {
                        Counts(input)[i] = 65534;
                        if (peaks) Peaks(input)[i] = (float)(254 / live);
                    }
            }
            var control = Block();
            var first = Block();
            var replay = Block();
            foreach (var target in new[] { control, first, replay })
            {
                Counts(target)[n - 1] = 1;
                Peaks(target)[33] = 100;
            }
            control.GetType().GetMethod("AddChannels", All).Invoke(control, new[] { input });
            var node = New("WaterfallSummaryTree+Node");
            node.GetType().GetField("Run", All).SetValue(node, run);
            var scratch = new uint[n];
            node.GetType().GetMethod("PackAndAdd", All).Invoke(node, new object[] { input, peaks, first, scratch });
            Array.Clear(scratch, 0, n);
            bool compact = kind == "zero" || kind == "mixed";
            Check((Field<uint[]>(node, "packed") != null) == compact && Get<bool>(node, "HasPeaks") == peaks,
                "unexpected summary representation " + kind);
            var add = node.GetType().GetMethod("Add", All);
            add.Invoke(node, new[] { replay });
            foreach (var actual in new[] { first, replay })
                Check(Counts(actual).SequenceEqual(Counts(control)) && Peaks(actual).SequenceEqual(Peaks(control)),
                    "summary round trip " + kind);
            if (kind == "mixed")
            {
                Counts(replay)[95] = long.MaxValue;
                try { add.Invoke(node, new[] { replay }); throw new Exception("unchecked summary overflow"); }
                catch (TargetInvocationException ex) when (ex.InnerException is OverflowException) { }
            }
        }
        Console.WriteLine("PASS packed summaries, exact rates, fallback and checked overflow");
    }

    static void CheckSummaryIndex()
    {
        const BindingFlags stat = BindingFlags.Static | BindingFlags.NonPublic;
        var type = Reader.Assembly.GetType("BecquerelMonitor.WaterfallSummaryTree", true);
        var block = Reader.Assembly.GetType("BecquerelMonitor.WaterfallCache+Block", true);
        object Block() => Activator.CreateInstance(block, All, null, new object[] { 32 }, null);
        var store = type.GetMethod("StoreAndAdd", All);
        var remove = type.GetMethod("Remove", stat);
        var budget = type.GetField("used", stat);
        var gate = type.GetField("roots", stat).GetValue(null);
        long before = (long)budget.GetValue(null);
        using (var tree = (IDisposable)Activator.CreateInstance(type, All, null, new object[] { 262144L, 32 }, null))
        {
            var run = Activator.CreateInstance(type.GetNestedType("Run", BindingFlags.NonPublic), true);
            var input = Block();
            var output = Block();
            var scratch = new uint[32];
            for (long i = 0; i < 4096; i++)
                store.Invoke(tree, new object[] { 64 * i, 64 * i + 32, run, input, true, false, output, scratch });

            // Simulate evictions from another tab without allocating 480 MiB.
            var index = Field<System.Collections.IDictionary>(tree, "index");
            long bytes = Get<long>(tree, "Bytes");
            object Entry(long i) => index[(64 * i, 64 * i + 32)];
            var survivor = Entry(3072);
            lock (gate)
                for (int i = 0; i < 3072; i++)
                    remove.Invoke(null, new[] { Entry(i) });
            var smaller = Field<System.Collections.IDictionary>(tree, "index");
            Check(!ReferenceEquals(smaller, index) && smaller.Count == 1024 &&
                ReferenceEquals(smaller[(196608L, 196640L)], survivor) &&
                ReferenceEquals(Get<object>(survivor, "Next"), Entry(3073)), "summary index rebuild changed LRU");
            Check(Get<long>(tree, "Bytes") == bytes / 4 && (long)budget.GetValue(null) == before + bytes / 4,
                "summary index accounting");
        }
        Check((long)budget.GetValue(null) == before, "summary budget after index disposal");
        Console.WriteLine("PASS summary index compaction, eviction order and shared budget");
    }

    static void CheckSummaryTree(IDisposable file, int rows, int channels, object grouped, int uncached = 0)
    {
        const BindingFlags stat = BindingFlags.Static | BindingFlags.NonPublic;
        var treeType = Reader.Assembly.GetType("BecquerelMonitor.WaterfallSummaryTree", true);
        var build = Reader.Assembly.GetType("BecquerelMonitor.WaterfallOverview", true).GetMethod("BuildWithTree", stat);
        var tree = (IDisposable)Activator.CreateInstance(treeType, All, null, new object[] { (long)rows, channels }, null);
        using (tree)
        {
            object Frame(object cache, bool mean, long start, long stop, int height, object grid, CancellationToken token) =>
                build.Invoke(null, new object[] { file, start, stop - 1, 0, channels, channels, height, 5, 6, mean,
                    false, token, false, grid, null, cache });
            long Compare(bool mean, long start, long stop, int height, object grid = null)
            {
                var control = Frame(null, mean, start, stop, height, grid, CancellationToken.None);
                var actual = Frame(tree, mean, start, stop, height, grid, CancellationToken.None);
                long Clock(object map) => (long)map.GetType().GetMethod("RecordingTime", All)
                    .Invoke(map, new object[] { (long)rows });
                Check(Clock(actual) == Clock(control) && (Clock(actual) >= 0) == (start == 0 && stop == rows),
                    "summary time or zoom clock");
                foreach (string key in new[] { "Bounds", "Values", "Rate", "Band", "Times", "Temperature", "Dose" })
                {
                    byte[] Bits(object data)
                    {
                        var a = Field<Array>(data, key);
                        var bytes = new byte[Buffer.ByteLength(a)];
                        Buffer.BlockCopy(a, 0, bytes, 0, bytes.Length);
                        return bytes;
                    }
                    Check(Bits(control).SequenceEqual(Bits(actual)), "summary tree changed " + key);
                }
                Check(Field<string[]>(control, "Events").SequenceEqual(Field<string[]>(actual, "Events")),
                    "summary tree changed events");
                double[] Pressure(object data) => Field<Array>(data, "Measurements").Cast<System.Collections.IDictionary>()
                    .Select(x => x != null && x.Contains("Pressure") ? Field<double>(x["Pressure"], "Value") : double.NaN).ToArray();
                var expectedPressure = Pressure(control);
                var actualPressure = Pressure(actual);
                Check(expectedPressure.Zip(actualPressure, (x, y) => x.Equals(y) || Math.Abs(x - y) < 1e-8).All(x => x),
                    "summary tree changed pressure");
                return Field<long>(actual, "SummaryHits");
            }
            long covered = rows - uncached;
            Check(Compare(true, 0, rows, 16) == 0 && Compare(true, 0, rows, 16) == covered, "mean tree");
            Check(Compare(false, 0, rows, 16) == 0 && Compare(false, 0, rows, 16) == covered, "maximum tree");
            Check(Compare(true, 0, rows, 32, grouped) == covered && Compare(false, 0, rows, 32, grouped) == 0,
                "grouped peaks must bypass native summaries");
            Check(Compare(false, rows / 2, rows, 8) == rows / 2, "first row has no session predecessor");
            // The middle line crosses 255/256. Its two partial leaves
            // supply two-row details for a new, misaligned viewport.
            Compare(false, 136, 376, 5);
            Check(Compare(false, 250, 262, 6) == 12, "two-row details across 255/256");
            Check(Compare(true, 226, 286, 2) == 48, "shifted zoom with two uncached edges");
            Check(Compare(false, 136, 376, 5) == 240, "retained original zoom");
            if (uncached != 0)
            {
                Compare(false, 0, 48, 1);
                Check(Compare(false, 4, 12, 4) == 6, "mixed pair inside a refined leaf");
            }
            Compare(false, rows / 2 - 120, rows / 2 + 120, 5);
            Check(Compare(false, rows / 2 - 6, rows / 2 + 6, 6) == 12, "session at focus");
            long partial = Compare(false, 113, rows - 19, 53);
            Check(partial > 0 && partial < rows - 132 && Compare(false, 113, rows - 19, 53) == rows - 132,
                "partial leaves, shifted window");
            try
            {
                Frame(tree, false, 0, rows, 16, null, new CancellationToken(true));
                throw new Exception("ignored tree cancellation");
            }
            catch (TargetInvocationException ex) when (ex.InnerException is OperationCanceledException) { }
            Check(Get<long>(tree, "Bytes") > 0, "tree empty");
        }
        Check(Get<long>(tree, "Bytes") == 0, "tree retained after close");
    }

    static void CheckSummaryScalars(string dir)
    {
        const int channels = 128, rows = 8192;
        // A general v8 fixture with zero exposure is not a device recording.
        string fixtures = Directory.CreateDirectory(Path.Combine(dir, "overview")).FullName;
        string path = Path.Combine(fixtures, "summary-scalars.aswf");
        using (var writer = Aswf.AswfWriter.CreateLiveV8(path, channels))
        {
            var bins = new uint[channels];
            for (int i = 0; i < rows; i++)
            {
                int group = i / 128;
                bins[5] = i % 2 == 0 ? uint.MaxValue : 65535;
                bins[6] = (uint)(i % 7);
                var row = new Aswf.Spectrum
                {
                    Counts = bins, Session = 1, Sequence = (uint)i,
                    // One mixed leaf must be re-read while its siblings come
                    // from cache. Its contribution must enter the line once.
                    DurationUs = i == 7 ? 100001UL : group % 7 == 0 ? 0UL : group % 2 == 0 ? 100001UL : 5730000UL,
                    EndTicks = i == 511 ? -1 : (1800000000L + i) * TimeSpan.TicksPerSecond
                };
                row.Fields.Add(2, BitConverter.GetBytes(0.13f + group));
                row.Fields.Add(3, BitConverter.GetBytes(-8.2f + group));
                row.Fields.Add(18, BitConverter.GetBytes(700f + i % 87));
                writer.Write(row);
            }
            writer.Complete();
        }
        var source = Reader.Assembly.GetType("BecquerelMonitor.AswfV7Reader", true);
        var gridType = Reader.Assembly.GetType("BecquerelMonitor.WaterfallDisplayGrid", true);
        var grid = Activator.CreateInstance(gridType, All, null,
            new object[] { channels, 96, channels, 0, channels, channels }, null);
        using (var file = (IDisposable)Activator.CreateInstance(source, All, null, new object[] { path }, null))
        {
            CheckSummaryTree(file, rows, channels, grid, 32);
            long expected;
            using (var sdk = Aswf.AswfReader.OpenLive(path))
                expected = sdk.ReadAll().Sum(row => (long)row.DurationUs);
            var overview = Reader.Assembly.GetType("BecquerelMonitor.WaterfallOverview", true);
            foreach (bool quick in new[] { true, false })
            {
                var full = overview.GetMethod("Build", BindingFlags.Static | BindingFlags.NonPublic)
                    .Invoke(null, new object[] { file, 0L, (long)rows - 1, 0, channels, channels, 33, 5, 6,
                        false, quick, CancellationToken.None, false });
                long us = (long)overview.GetMethod("RecordingTime", All).Invoke(full, new object[] { (long)rows });
                Check(us == (quick ? -1 : expected), "preview or exact recording time");
            }
            var build = Reader.Assembly.GetType("BecquerelMonitor.WaterfallOverview", true)
                .GetMethod("Build", BindingFlags.Static | BindingFlags.NonPublic);
            var map = build.Invoke(null, new object[] { file, 0L, 511L, 0, channels, channels, 1, 5, 6,
                false, false, CancellationToken.None, false });
            Check(Field<long[]>(map, "Times")[0] == -1, "negative fractional UTC must round down");
        }
        Console.WriteLine("PASS summary tree, exact fractional exposure and sensor sums, zero exposure, wide peaks");
    }

    static void CheckSummaryLease(string dir)
    {
        string path = Path.Combine(dir, "summary.tmp");
        File.WriteAllBytes(path, new byte[128]);
        var type = Reader.Assembly.GetType("BecquerelMonitor.WaterfallReadLease", true);
        IDisposable Open() => (IDisposable)type.GetMethod("TryOpen", BindingFlags.Static | BindingFlags.NonPublic)
            .Invoke(null, new object[] { path });
        bool Current(IDisposable lease) => (bool)type.GetMethod("Current", All).Invoke(lease, new object[] { path });
        using (var lease = Open())
        {
            if (lease == null) { Console.WriteLine("SKIP filesystem has no read lease"); return; }
            Check(Current(lease), "new lease");
            var stamp = File.GetLastWriteTimeUtc(path);
            using (var edit = File.Open(path, FileMode.Open, FileAccess.Write, FileShare.Read))
            {
                edit.Position = 37;
                edit.WriteByte(11);
            }
            File.SetLastWriteTimeUtc(path, stamp);
            Check(!Current(lease), "same-size rewrite with original timestamp");
        }
        using (var lease = Open())
        {
            Check(lease != null && Current(lease), "reacquire after write");
            File.Move(path, path + ".old");
            File.WriteAllBytes(path, new byte[128]);
            Check(!Current(lease), "same-size replacement");
        }
        using (var lease = Open())
        {
            Check(lease != null && Current(lease), "reacquire after replacement");
            using (var edit = File.Open(path, FileMode.Open, FileAccess.Write, FileShare.Read)) edit.SetLength(64);
            Check(!Current(lease), "truncation");
        }
        Console.WriteLine("PASS summary lease invalidation and release");
    }

    static void CheckParallelOverview(string dir)
    {
        const int channels = 128, rows = 8192;
        const BindingFlags stat = BindingFlags.Static | BindingFlags.NonPublic;
        var type = Reader.Assembly.GetType("BecquerelMonitor.WaterfallWorkers", true);
        int Workers(int cores, long size, int lines) =>
            (int)type.GetMethod("Count", stat).Invoke(null, new object[] { cores, size, lines });
        Check(Workers(1, 100000, 20) == 1 && Workers(6, 100000, 20) == 6 &&
            Workers(32, 100000, 20) == 16 && Workers(8, 100000, 3) == 3 &&
            Workers(8, 4096, 32) == 1, "worker limits");
        int available = (int)type.GetMethod("AvailableCores", stat).Invoke(null, null);
        Check(available >= 1 && available <= Environment.ProcessorCount, "core count");
        string path = Path.Combine(dir, "partitions.aswf");
        const string metadata = "{\"kind\":\"export\",\"source\":\"native\"," +
            "\"original\":{\"becqmoni_recording\":true,\"interval_sec\":1}}";
        using (var writer = Aswf.AswfWriter.CreateLive(path, channels, metadata))
        {
            var a = new uint[channels];
            for (int i = 0; i < rows; i++)
            {
                a[5] = i % 2 == 0 ? uint.MaxValue : 1;
                // Adjacent channels peak in different spectra. The first worker's last
                // peak must not leak into the next worker through its context row.
                a[10] = i % 2 == 0 ? 7U : 0U;
                a[11] = i == rows / 2 - 1 ? 42U : i % 2 == 0 ? 0U : 9U;
                writer.Write(new Aswf.Spectrum {
                    Counts = a, Session = i < rows / 2 ? 1U : 2U, Sequence = (uint)i,
                    DurationUs = 1000000, EndTicks = (1800000000L + i) * TimeSpan.TicksPerSecond
                });
            }
            writer.Complete();
        }
        var source = Reader.Assembly.GetType("BecquerelMonitor.AswfV7Reader", true);
        var build = Reader.Assembly.GetType("BecquerelMonitor.WaterfallOverview", true).GetMethod("BuildDisplay", stat);
        var gridType = Reader.Assembly.GetType("BecquerelMonitor.WaterfallDisplayGrid", true);
        object Grid(int count) => Activator.CreateInstance(gridType, All, null,
            new object[] { channels, count, channels, 0, channels, channels }, null);
        using (var file = (IDisposable)Activator.CreateInstance(source, All, null, new object[] { path }, null))
        {
            object Frame(bool navigating, CancellationToken token, bool mean, object grid = null, bool quick = false) =>
                build.Invoke(null, new object[] { file, 0L, (long)rows - 1, 0, channels, channels, 16, 5, 6,
                    mean, quick, token, navigating, grid });
            object Compare(bool mean, object grid = null)
            {
                var control = Frame(true, CancellationToken.None, mean, grid);
                var map = Frame(false, CancellationToken.None, mean, grid);
                Check(Get<int>(control, "Workers") == 1 && Get<int>(map, "Workers") == Math.Min(2, available),
                    "parallel scan was not exercised, mean=" + mean);
                foreach (var key in new[] { "Bounds", "Values", "Rate", "Band", "Times", "Temperature", "Dose", "Events" })
                    Check(Field<Array>(map, key).Cast<object>().SequenceEqual(Field<Array>(control, key).Cast<object>()),
                        "parallel frame changed " + key + ", mean=" + mean);
                Check(Field<string[]>(map, "Events")[8] == "WaterfallEventSession" &&
                    Field<double[]>(map, "Band").All(rate => rate == 2147483648d), "partition boundary");
                return control;
            }
            CheckSummaryTree(file, rows, channels, Grid(96));
            var average = Compare(true);
            var maximum = Compare(false);
            var native = Field<float[]>(maximum, "Values");
            Check(native[7 * channels + 11] == 42 && native[8 * channels + 11] == 9 &&
                native[8 * channels + 10] == 7 && native[8 * channels + 5] == (float)uint.MaxValue,
                "native G64 peaks lost or carried into the next line");
            var peaks = Field<float[]>(Compare(false, Grid(64)), "Values");
            Check(peaks[7 * channels + 10] == 42 && peaks[8 * channels + 10] == 9,
                "combined channels must be summed before taking the peak");
            Compare(false, Grid(96));
            var preview = Frame(false, CancellationToken.None, false, quick: true);
            Check(Get<int>(preview, "Workers") == 1 && Field<bool>(preview, "Sampled"), "parallel preview");
            foreach (bool mean in new[] { true, false })
            {
                try { Frame(false, new CancellationToken(true), mean); throw new Exception("ignored cancellation"); }
                catch (TargetInvocationException ex) when (ex.InnerException is OperationCanceledException) { }
            }

            // Reproduce an opener seeing CLOSED with the replaceable STA7
            // trailer already gone. A reader holding the old prefix can finish.
            var bytes = File.ReadAllBytes(path);
            int state = bytes.Length - 64 - 2 * 12; // two identity runs, no sensor units
            Check(BitConverter.ToUInt32(bytes, state) == 0x37415453U, "expected STA7");
            using (var change = new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.Read))
            {
                try
                {
                    change.SetLength(state);
                    change.Flush();
                    foreach (bool mean in new[] { true, false })
                    {
                        var fallback = Frame(false, CancellationToken.None, mean);
                        var control = mean ? average : maximum;
                        Check(Get<int>(fallback, "Workers") == 1 &&
                            Field<float[]>(fallback, "Values").SequenceEqual(Field<float[]>(control, "Values")),
                            "lost snapshot on resume");
                    }
                }
                finally
                {
                    change.Position = state;
                    change.Write(bytes, state, bytes.Length - state);
                }
                // Restore CLOSED and damage only the CRC of the very last row,
                // in the second worker's range. This failure must reach the caller.
                try
                {
                    change.Position = state - 1;
                    change.WriteByte((byte)(bytes[state - 1] ^ 1));
                    change.Flush();
                    foreach (bool mean in new[] { true, false })
                    {
                        try { Frame(false, CancellationToken.None, mean); throw new Exception("ignored row CRC"); }
                        catch (TargetInvocationException ex) when (ex.InnerException is InvalidDataException &&
                            ex.InnerException.Message.Contains("CRC")) { }
                    }
                }
                finally
                {
                    change.Position = state - 1;
                    change.WriteByte(bytes[state - 1]);
                }
            }
        }
        Console.WriteLine("PASS parallel overview, mean and peaks, grouped and fractional grids, core limits, 64-bit totals, session boundary, cancellation, resume and CRC");
    }

    static void CheckLiveOverview(string dir)
    {
        const int channels = 1024;
        string path = Path.Combine(dir, "live-overview.aswf");
        string metadata = "{\"kind\":\"export\",\"source\":\"native\",\"calibration\":[0.1,0.5]," +
            "\"original\":{\"becqmoni_recording\":true,\"interval_sec\":5}}";
        using (var writer = Aswf.AswfWriter.CreateLive(path, channels, metadata))
        {
            for (int i = 0; i < 521; i++)
            {
                var counts = new uint[channels];
                if (i % 7 != 1)
                {
                    counts[0] = (uint)(i + 1);
                    counts[(i * 13 + 1) % channels] = i % 9 == 0 ? uint.MaxValue : (uint)(i + 20);
                    counts[1023] = 65535;
                }
                writer.Write(counts, (ulong)(4999000 - i),
                    i % 17 == 0 ? long.MinValue : (1800000000L + i * 5) * TimeSpan.TicksPerSecond);
            }
            writer.Complete();
        }
        using (var file = Aswf.AswfReader.Open(path))
        {
            var a = file.ReadSlice(0, 3).ToArray();
            Check(a[0].Counts[1] == uint.MaxValue && a[1].Counts.All(c => c == 0) &&
                a[2].Counts[0] == 3 && a[0].Counts != a[2].Counts, "public SDK reused a counts buffer");
        }
        var source = Reader.Assembly.GetType("BecquerelMonitor.AswfV7Reader", true);
        var overview = Reader.Assembly.GetType("BecquerelMonitor.WaterfallOverview", true);
        var gridType = Reader.Assembly.GetType("BecquerelMonitor.WaterfallDisplayGrid", true);
        var build = overview.GetMethod("BuildView", BindingFlags.Static | BindingFlags.NonPublic);
        var data = Bind(null, channels);
        var rec = Get<object>(data.MeasurementController, "Waterfall");
        IDisposable Open() => (IDisposable)Activator.CreateInstance(source, All, null, new object[] { path }, null);
        using (var file = Open())
            rec.GetType().GetMethod("BindCompleted", All).Invoke(rec, new object[] {
                path, Get<long>(file, "Count"), Get<uint>(file, "Header"), 5 });
        Set(rec, "Append", true);
        Set(rec, "Enabled", true);
        object Frame(long start, long end, int height, bool mean, object grid, object prior, bool keepRows = true)
        {
            using (var file = Open())
                return build.Invoke(null, new object[] { file, start, end - 1, 0, 1023, 301, height, 37, 974,
                    mean, false, CancellationToken.None, false, grid, prior, null, keepRows });
        }
        void Equal(object warm, object full, bool hit = true)
        {
            Check(Field<bool>(warm, "Cached") == hit && !Field<bool>(full, "Cached"), "unexpected reuse or cold control");
            foreach (var key in new[] { "Bounds", "Values", "Rate", "Band", "Times", "Temperature", "Dose", "Events", "recordedUs" })
                Check(Field<Array>(warm, key).Cast<object>().SequenceEqual(Field<Array>(full, key).Cast<object>()),
                    "incremental frame changed " + key);
        }
        Check(data.MeasurementController.StartRecording(), "start live overview");
        object saved = null;
        try
        {
            var initial = Frame(0, 521, 31, true, null, null);
            var manual = Frame(0, 520, 52, true, null, null, false);
            Check(Field<object>(manual, "rows") == null, "manual frame retained live rows");
            var shifted = Frame(1, 521, 520, false, null, Frame(0, 520, 520, false, null, null, false), false);
            Equal(shifted, Frame(1, 521, 520, false, null, null, false));
            Feed(data, 105, 73717);
            Check(SpinWait.SpinUntil(() => Get<long>(rec, "Rows") == 522, 5000), "live overview flush");
            saved = Frame(0, 522, 31, true, null, initial);
            Equal(saved, Frame(0, 522, 31, true, null, null));
            var follow = Frame(0, 522, 52, true, null, manual);
            Equal(follow, Frame(0, 522, 52, true, null, null), false);
            Feed(data, 110, 269);
            Check(SpinWait.SpinUntil(() => Get<long>(rec, "Rows") == 523, 5000), "second live overview flush");
            Equal(Frame(0, 523, 52, true, null, follow), Frame(0, 523, 52, true, null, null));
            var fractional = Activator.CreateInstance(gridType, All, null,
                new object[] { channels, 768, 1023, 0, 1023, 301 }, null);
            foreach (var grid in new[] { null, fractional })
            foreach (bool mean in new[] { true, false })
            foreach (int height in new[] { 3, 31, 521 })
            {
                var prior = Frame(0, 521, height, mean, grid, null);
                Equal(Frame(1, 522, height, mean, grid, prior), Frame(1, 522, height, mean, grid, null));
            }
        }
        finally { data.MeasurementController.StopRecording(); WaitForClose(rec); }
        Check(!Field<bool>(Frame(0, 522, 31, true, null, saved), "Cached"), "cache survived writer close");
        Set(rec, "Enabled", true);
        Check(data.MeasurementController.StartRecording(), "restart live overview");
        try { Check(!Field<bool>(Frame(0, 522, 31, true, null, saved), "Cached"), "stale recording session"); }
        finally { data.MeasurementController.StopRecording(); WaitForClose(rec); }
        Console.WriteLine("PASS incremental live overview, moving boundaries, peaks, mean, fractional grid, SDK ownership and restart");
    }

    static void CheckRates(string dir)
    {
        var data = Bind(null, 1024);
        var path = Path.Combine(dir, "rates.aswf");
        var rec = Arm(data, path);
        Check(data.MeasurementController.StartRecording(), "rate start");
        for (int i = 1; i <= 4; ++i) Feed(data, 100 + i * 5.73, 30000);
        Feed(data, 123.17, 2500);
        data.MeasurementController.StopRecording();
        WaitForClose(rec);
        Verify(path, 1024, 5, 23.17, 122500, true);
        var sourceType = Reader.Assembly.GetType("BecquerelMonitor.AswfV7Reader", true);
        using (var file = (IDisposable)Activator.CreateInstance(sourceType, All, null, new object[] { path }, null))
        {
            var overview = Reader.Assembly.GetType("BecquerelMonitor.WaterfallOverview", true);
            var view = overview.GetMethod("Build", BindingFlags.Static | BindingFlags.NonPublic)
                .Invoke(null, new object[] { file, 0L, 4L, 0, 1024, 32, 5, 1023, 1024,
                    true, false, CancellationToken.None, false });
            foreach (string curve in new[] { "Rate", "Band" })
            {
                var rates = Field<double[]>(view, curve);
                for (int i = 0; i < 4; ++i)
                    Check(Math.Abs(rates[i] - 30000 / 5.73) < 1e-8, curve + " fractional exposure");
                Check(rates[4] == 10000, curve + " subsecond peak");
            }
        }
        Console.WriteLine("PASS fractional CPS, both curves and 250 ms peak");

        var binding = Reader.Assembly.GetType("BecquerelMonitor.AswfV7Reader", true);
        using (var snapshot = (IDisposable)Activator.CreateInstance(binding, All, null, new object[] { path }, null))
            rec.GetType().GetMethod("BindCompleted", All).Invoke(rec, new object[] {
                path, Get<long>(snapshot, "Count"), Get<uint>(snapshot, "Header"), Get<int>(snapshot, "ResumeInterval") });
        Set(rec, "Append", true);
        Set(rec, "Enabled", true);
        byte[] before = File.ReadAllBytes(path);
        Check(data.MeasurementController.StartRecording(), "v7 resume no-op start");
        data.MeasurementController.StopRecording();
        WaitForClose(rec);
        Check(before.SequenceEqual(File.ReadAllBytes(path)), "v7 no-op resume preserves bytes");
        Set(rec, "Enabled", true);
        Check(data.MeasurementController.StartRecording(), "v7 resume start");
        Feed(data, 128.9, 500);
        data.MeasurementController.StopRecording();
        WaitForClose(rec);
        Verify(path, 1024, 6, 28.9, 123000, true);
        string saveAs = Path.Combine(dir, "saved-v7.aswf");
        rec.GetType().GetMethod("SaveCompleted", All).Invoke(rec, new object[] { path, saveAs });
        Verify(saveAs, 1024, 6, 28.9, 123000, true);
        Check(before.SequenceEqual(File.ReadAllBytes(path)) == false, "v7 append changes source");
        Console.WriteLine("PASS v7 continuation and Save As");

        var delayed = Bind(null, 1024);
        delayed.ResultDataStatus.PresetTime = 100000;
        var longPath = Path.Combine(dir, "long-v7-packet.aswf");
        var longRec = Arm(delayed, longPath);
        Check(delayed.MeasurementController.StartRecording(), "long v7 packet start");
        Feed(delayed, 70100, 7000);
        delayed.MeasurementController.StopRecording();
        WaitForClose(longRec);
        Verify(longPath, 1024, 1, 70000, 7000, true);
        Console.WriteLine("PASS v7 packet longer than 65535 seconds");
    }

    static void CheckMigratedRecording(string dir, string source, byte[] original)
    {
        var path = Path.Combine(dir, "continued-v7.aswf");
        Reader.Assembly.GetType("BecquerelMonitor.AswfConversion", true).GetMethod("Convert", BindingFlags.Static | BindingFlags.NonPublic)
            .Invoke(null, new object[] { source, path, CancellationToken.None });
        var binding = Reader.Assembly.GetType("BecquerelMonitor.AswfV7Reader", true);
        using (var file = Aswf.AswfReader.Open(path))
        {
            Check(file.Major == 8 && file.Minor == 4 && file.Mask == 15 && file.RowCount == 3 && file.IsComplete, "working profile");
            Check((string)file.Metadata["source"] == "native" && file.Metadata.ContainsKey("org.becqmoni.history") &&
                !file.Metadata.ContainsKey("aswt_hex") && !file.Metadata.ContainsKey("org.becqmoni.v6_rows"),
                "conversion must produce a single native document");
        }
        var files = Directory.GetFiles(dir).OrderBy(x => x).ToArray();
        for (int pass = 0; pass < 2; pass++)
        {
            var data = Bind(null, 1024);
            var controller = data.MeasurementController;
            var rec = Get<object>(controller, "Waterfall");
            using (var snapshot = (IDisposable)Activator.CreateInstance(binding, All, null, new object[] { path }, null))
            {
                Check(!Get<bool>(snapshot, "RequiresNativeHistory") && Get<int>(snapshot, "ResumeInterval") == 5,
                    "conversion requires a second file");
                rec.GetType().GetMethod("BindCompleted", All).Invoke(rec, new object[] {
                    path, Get<long>(snapshot, "Count"), Get<uint>(snapshot, "Header"), 5 });
            }
            Set(rec, "Append", true);
            Set(rec, "Enabled", true);
            Check(controller.StartRecording(), "converted v6 resume");
            Check(Get<double>(rec, "RecordedSeconds") == (pass == 0 ? 14 : 19.73), "converted exact clock");
            Check(Get<string>(rec, "FilePath") == path, "changed recording path");
            data.ResultDataStatus.PresetTime = 100000;
            Feed(data, pass == 0 ? 105.73 : 70100, 70000);
            controller.StopRecording();
            WaitForClose(rec);
            using (var file = Aswf.AswfReader.Open(path))
            {
                var rows = file.ReadAll().ToArray();
                Check(rows.Length == 4 + pass && file.IsComplete, "converted v6 length");
                var history = (System.Collections.Generic.IDictionary<string, object>)file.Metadata["org.becqmoni.history"];
                Check((string)file.Metadata["source"] == "native" && !file.Metadata.ContainsKey("aswt_hex") &&
                    (string)history["source"] == "aswf6" &&
                    (string)history["aswt_hex"] == BitConverter.ToString(original, original.Length - 64)
                        .Replace("-", "").ToLowerInvariant(), "original ASWT");
                for (int i = 0; i < rows.Length; i++)
                {
                    var r = rows[i];
                    Check(r.Sequence == i && r.Session == rows[0].Session && !r.Fields.ContainsKey(6), "continued identity");
                    if (i < 3)
                    {
                        int offset = 4104 + i * 16426;
                        Check(r.Fields[4].SequenceEqual(original.Skip(offset + 16414).Take(8)) &&
                              r.Fields[16384].SequenceEqual(original.Skip(offset + 16386).Take(20)) &&
                              r.Counts[1023] == new uint[] { 5, 8, 7 }[i] &&
                              r.DurationUs == new ulong[] { 5000000, 5730000, 3270000 }[i], "prefix changed");
                    }
                    else Check(r.Counts[1023] == 70000 && r.DurationUs == (i == 3 ? 5730000UL : 70000000000UL) &&
                        r.EndTicks > 0 && !r.Fields.ContainsKey(16384), "v7 precision");
                }
            }
        }
        Check(files.SequenceEqual(Directory.GetFiles(dir).OrderBy(x => x)), "unexpected auxiliary file");
        string interrupted = Path.Combine(dir, "continued-interrupted.bin");
        string recovered = Path.Combine(dir, "continued-recovered.aswf");
        using (var file = Aswf.AswfReader.Open(path))
        using (var writer = Aswf.AswfWriter.CreateLive(interrupted, 1024,
            file.MetadataJson.Insert(1, " \"example\": {\"aswt_hex\":1.234567890123456789}, ")))
            foreach (var row in file.ReadAll()) writer.Write(row);
        var info = new FileInfo(interrupted);
        uint header;
        using (var snapshot = (IDisposable)Activator.CreateInstance(binding, All, null, new object[] { interrupted }, null))
            header = Get<uint>(snapshot, "Header");
        Reader.Assembly.GetType("BecquerelMonitor.WaterfallRecording", true)
            .GetMethod("Recover", BindingFlags.Static | BindingFlags.NonPublic).Invoke(null,
                new object[] { interrupted, recovered, info.Length, info.LastWriteTimeUtc.Ticks, (long)header, CancellationToken.None });
        using (var file = Aswf.AswfReader.Open(recovered))
        {
            Check(file.MetadataJson.Contains("1.234567890123456789") &&
                !file.Metadata.ContainsKey("aswt_hex") && (bool)file.Metadata["recovered"] &&
                file.ReadAll().Count() == 5, "recovered migrated metadata");
        }
        Check(original.SequenceEqual(File.ReadAllBytes(source)), "v6 original changed");
        CheckPriorArchive(dir, path, original, binding);
        Console.WriteLine("PASS converted v6 resumed twice, exact source rows and full-width v7 samples");
    }

    // Existing archives from older builds remain readable without allowing native rows in aswf6.
    static void CheckPriorArchive(string dir, string native, byte[] original, Type binding)
    {
        string archive = Path.Combine(dir, "prior-archive.aswf");
        string json = "{\"kind\":\"export\",\"source\":\"aswf6\",\"org.becqmoni.v6_rows\":3," +
            "\"aswt_hex\":\"" + BitConverter.ToString(original, original.Length - 64).Replace("-", "").ToLowerInvariant() +
            "\",\"original\":" + System.Text.Encoding.UTF8.GetString(original, 8, 4096).TrimEnd(' ', '\0') + "}";
        using (var file = Aswf.AswfReader.Open(native))
        using (var writer = Aswf.AswfWriter.CreateLive(archive, 1024, json))
        {
            foreach (var row in file.ReadAll().Take(3))
            {
                row.Fields.Add(6, row.Fields[16384]);
                row.Fields.Remove(16384);
                row.Calibration = null;
                writer.Write(row);
            }
            writer.Complete();
        }
        byte[] preserved = File.ReadAllBytes(archive);
        string path = Path.Combine(dir, "archive-compat-native.aswf");
        var maker = Get<object>(Bind(null, 1024).MeasurementController, "Waterfall");
        using (var snapshot = (IDisposable)Activator.CreateInstance(binding, All, null, new object[] { archive }, null))
        {
            Check(Get<bool>(snapshot, "RequiresNativeHistory"), "archive treated as native");
            maker.GetType().GetMethod("BindCompleted", All).Invoke(maker, new object[] {
                archive, Get<long>(snapshot, "Count"), Get<uint>(snapshot, "Header"), 5 });
        }
        try
        {
            using ((FileStream)maker.GetType().GetMethod("VerifyContinuation", All).Invoke(maker,
                new object[] { archive, CancellationToken.None })) throw new Exception("archive append accepted");
        }
        catch (TargetInvocationException e) when (e.InnerException is InvalidDataException) { }
        var copy = maker.GetType().GetMethod("CreateNativeHistory", All);
        try
        {
            copy.Invoke(maker, new object[] { archive, path, new CancellationToken(true) });
            throw new Exception("cancelled history published");
        }
        catch (TargetInvocationException e) when (e.InnerException is OperationCanceledException) { }
        Check(!File.Exists(path), "cancelled history left a file");
        try
        {
            copy.Invoke(maker, new object[] { archive, archive, CancellationToken.None });
            throw new Exception("archive overwrite accepted");
        }
        catch (TargetInvocationException e) when (e.InnerException is IOException) { }
        copy.Invoke(maker, new object[] { archive, path, CancellationToken.None });
        Check(preserved.SequenceEqual(File.ReadAllBytes(archive)), "v7 archive changed");
    }

    static void CheckV6Compatibility(string dir)
    {
        string path = Path.Combine(dir, "v6-reflection.aswf");
        var type = Reader.Assembly.GetType("BecquerelMonitor.AswfWriter", true);
        using (var stream = new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.Read))
        {
            var writer = Activator.CreateInstance(type, All, null,
                new object[] { stream, 1024, 5, new[] { 0.1, 0.5 }, "Test\"01" }, null);
            var write = type.GetMethod("Write", All, null,
                new[] { typeof(int[]), typeof(int), typeof(long), typeof(long) }, null);
            var counts = new int[1024];
            long firstEnd = DateTimeOffset.UtcNow.ToUnixTimeSeconds() - 60;
            counts[1023] = 5;
            write.Invoke(writer, new object[] { counts, 5, firstEnd, 5000000L });
            counts[1023] = 8;
            write.Invoke(writer, new object[] { counts, 6, firstEnd + 6, 5730000L });
            counts[1023] = 7;
            write.Invoke(writer, new object[] { counts, 3, firstEnd + 9, 3270000L });
            type.GetMethod("Finish", All).Invoke(writer, new object[] { firstEnd + 9 });
        }
        byte[] source = File.ReadAllBytes(path);
        CheckMigratedRecording(dir, path, source);
        string recovered = CheckRecovery(path, 1024, source);
        CheckResume(recovered, 1024);
        Verify(path, 1024, 3, 14, 20, true);
        Console.WriteLine("PASS v6 fractional compatibility, recovery and continuation through reflection");
    }

    static void CheckSdkRecovery(string dir, int major)
    {
        string source = Path.Combine(dir, "v" + major + "-interrupted.aswf");
        string target = Path.Combine(dir, "v" + major + "-recovered.aswf");
        string metadata = "{\"kind\":\"export\",\"source\":\"native\",\"calibration\":[0.1,0.5]," +
            "\"serial\":\"Test\\\"01\",\"original\":{\"becqmoni_recording\":true,\"interval_sec\":5}}";
        byte[] pressure = major == 8 ? BitConverter.GetBytes(760f) : new byte[] { 42 };
        using (var writer = major == 8 ? Aswf.AswfWriter.CreateLiveV8(source, 1024, metadata)
                                       : Aswf.AswfWriter.CreateLive(source, 1024, metadata))
        {
            var counts = new uint[1024];
            counts[1023] = 17;
            var row = new Aswf.Spectrum { Counts = counts, DurationUs = 5730000,
                EndTicks = 1800000000L * TimeSpan.TicksPerSecond, Session = 1 };
            row.Fields.Add(18, pressure);
            writer.Write(row);
        }
        byte[] before = File.ReadAllBytes(source);
        var type = Reader.Assembly.GetType("BecquerelMonitor.AswfV7Reader", true);
        using (var file = (IDisposable)Activator.CreateInstance(type, All, null, new object[] { source }, null))
            Check((bool)type.GetMethod("CanOfferRecovery", All).Invoke(file, null), "v" + major + " recovery offer");
        var info = new FileInfo(source);
        uint header;
        using (var file = (IDisposable)Activator.CreateInstance(type, All, null, new object[] { source }, null))
            header = Get<uint>(file, "Header");
        var recording = Reader.Assembly.GetType("BecquerelMonitor.WaterfallRecording", true);
        recording.GetMethod("Recover", BindingFlags.Static | BindingFlags.NonPublic).Invoke(null,
            new object[] { source, target, info.Length, info.LastWriteTimeUtc.Ticks, (long)header, CancellationToken.None });
        Verify(target, 1024, 1, 5.73, 17, true);
        using (var recovered = Aswf.AswfReader.Open(target))
        {
            Check(recovered.Major == major && recovered.ReadRow(0).Fields[18].SequenceEqual(pressure),
                "version and pressure/opaque bytes preserved");
            Check(recovered.Metadata.TryGetValue("recovered", out var recoveredFlag) &&
                recoveredFlag is bool && (bool)recoveredFlag, "v" + major + " recovery metadata flag");
            Check(recovered.Metadata.TryGetValue("recovery_reason", out var reason) &&
                reason is string && !string.IsNullOrWhiteSpace((string)reason), "v" + major + " recovery metadata reason");
        }
        using (var view = (IDisposable)Activator.CreateInstance(type, All, null, new object[] { target }, null))
        {
            object[] args = { 0L, new int[1024], null };
            type.GetMethod("ReadRow", All).Invoke(view, args);
            Check(Get<string>(view, "FormatName").Contains(major.ToString()) &&
                  Field<int>(args[2], "SourceMajor") == major &&
                  Field<System.Collections.Generic.IDictionary<ushort, byte[]>>(args[2], "Fields")[18].SequenceEqual(pressure),
                  "application version and field");
        }
        Check(before.SequenceEqual(File.ReadAllBytes(source)), "v" + major + " recovery preserves original");
        Console.WriteLine("PASS v" + major + " interrupted recording recovery copy");
    }

    static void CheckAppendOnly(string dir, string fixture)
    {
        Directory.CreateDirectory(dir);
        string path = Path.Combine(dir, "device31.aswf");
        if (fixture != null) File.Copy(fixture, path);
        else using (var writer = Aswf.AswfWriter.CreateAppendOnly(path, 1024))
        {
            writer.Write(new uint[1024], 1000000);
            writer.Complete();
        }
        var original = File.ReadAllBytes(path);
        var binding = Reader.Assembly.GetType("BecquerelMonitor.AswfV7Reader", true);
        int channels;
        ulong count;
        using (var file = Aswf.AswfReader.Open(path)) { channels = file.Channels; count = file.RowCount; }
        var data = Bind(null, channels);
        var rec = Get<object>(data.MeasurementController, "Waterfall");
        using (var view = (IDisposable)Activator.CreateInstance(binding, All, null, new object[] { path }, null))
        {
            int interval = Get<int>(view, "ResumeInterval");
            Check(interval > 0 && Get<bool>(view, "Recording"), "device segment not resumable");
            rec.GetType().GetMethod("BindCompleted", All).Invoke(rec, new object[] {
                path, Get<long>(view, "Count"), Get<uint>(view, "Header"), interval });
        }
        Set(rec, "Append", true);
        Set(rec, "Enabled", true);
        var stream = (FileStream)rec.GetType().GetMethod("VerifyContinuation", All)
            .Invoke(rec, new object[] { path, CancellationToken.None });
        rec.GetType().GetMethod("StartVerified", All).Invoke(rec, new object[] { stream,
            (Action)(() => Check(data.MeasurementController.StartRecording(), "device start")) });
        Feed(data, 105, 11);
        data.MeasurementController.StopRecording();
        WaitForClose(rec);
        Check(Get<string>(rec, "LastError") == null, "device write failed");
        var copy = Path.Combine(dir, "device-copy.aswf");
        rec.GetType().GetMethod("SaveCompleted", All).Invoke(rec, new object[] { path, copy });
        Check(original.SequenceEqual(File.ReadAllBytes(path).Take(original.Length)) &&
              File.ReadAllBytes(copy).SequenceEqual(File.ReadAllBytes(path)), "prefix or copy changed");
        using (var file = Aswf.AswfReader.Open(copy))
        {
            var last = file.ReadRow(count);
            Check(file.Mask == 31 && file.RowCount == count + 1 && last.Grid == 255 &&
                  last.Calibration.SequenceEqual(new double[] { 0.1, 0.5 }) &&
                  last.Counts[channels-1] == 11 && last.DurationUs == 5000000, "device continuation");
        }
        Console.WriteLine("PASS device mask 31, continuation, calibration, unchanged prefix and Save As");

        string partial = Path.Combine(dir, "partial.aswf");
        string recovered = Path.Combine(dir, "recovered.aswf");
        var dataBytes = File.ReadAllBytes(copy);
        var fragment = dataBytes.Take(dataBytes.Length - 1).ToArray();
        File.WriteAllBytes(partial, fragment);
        uint header;
        using (var view = (IDisposable)Activator.CreateInstance(binding, All, null, new object[] { partial }, null))
        {
            header = Get<uint>(view, "Header");
            Check((bool)binding.GetMethod("CanOfferRecovery", All).Invoke(view, null), "missing recovery offer");
        }
        var info = new FileInfo(partial);
        rec.GetType().GetMethod("Recover", BindingFlags.Static | BindingFlags.NonPublic).Invoke(null,
            new object[] { partial, recovered, info.Length, info.LastWriteTimeUtc.Ticks, (long)header, CancellationToken.None });
        using (var f = Aswf.AswfReader.Open(recovered))
            Check(f.ReadAll().Count() == (int)count + 1 && Equals(f.Metadata["kind"], "export") &&
                  Equals(f.Metadata["recovered"], true), "device recovery");
        Check(fragment.SequenceEqual(File.ReadAllBytes(partial)), "device source modified");
        dataBytes[dataBytes.Length - 1] ^= 1;
        File.WriteAllBytes(partial, dataBytes);
        using (var view = (IDisposable)Activator.CreateInstance(binding, All, null, new object[] { partial }, null))
            Check(!(bool)binding.GetMethod("CanOfferRecovery", All).Invoke(view, null) &&
                  Get<string>(view, "Warning").Contains((count+1).ToString()), "ambiguous tail diagnostics");
        Console.WriteLine("PASS device recovery export, ambiguous tail warning and refusal");
    }

    static void CheckResumeClock(string dir)
    {
        string path = Path.Combine(dir, "resume-clock.aswf");
        const string metadata = "{\"kind\":\"export\",\"source\":\"native\"," +
            "\"original\":{\"becqmoni_recording\":true,\"interval_sec\":1}}";
        void Write(ulong us)
        {
            using (var writer = Aswf.AswfWriter.CreateLive(path, 1024, metadata))
            {
                writer.Write(new uint[1024], us);
                writer.Complete();
            }
        }
        Write(10000001);
        var rec = Get<object>(Bind(null, 1024).MeasurementController, "Waterfall");
        Set(rec, "Standalone", true);
        uint crc;
        using (var file = Aswf.AswfReader.OpenLive(path)) crc = Get<uint>(file, "HeaderChecksum");
        rec.GetType().GetMethod("BindCompleted", All).Invoke(rec, new object[] { path, 1L, crc, 1 });
        Check(double.IsNaN(Get<double>(rec, "RecordedSeconds")), "pending duration was reported as known");
        foreach (ulong us in new ulong[] { 10000001, 80000002, 10000001 })
        {
            File.Delete(path);
            Write(us);
            var stream = (FileStream)rec.GetType().GetMethod("VerifyContinuation", All)
                .Invoke(rec, new object[] { path, CancellationToken.None });
            rec.GetType().GetMethod("StartVerified", All).Invoke(rec, new object[] { stream, (Action)(() =>
            {
                double seconds = Get<double>(rec, "RecordedSeconds");
                Check(seconds == us / 1e6 && (seconds >= 60) == (us >= 60000000), "stale resume time");
            }) });
        }
        Console.WriteLine("PASS resume before map and same-header replacements in both directions");
    }

    static void CheckOwnLimit(string dir)
    {
        const double board = 4000000;
        var data = Bind(new DocEnergySpectrum("limit.xml"), 1024);
        data.EnergySpectrum.LiveTime = board;
        data.EnergySpectrum.MeasurementTime = board;
        data.ResultDataStatus.ElapsedTime = TimeSpan.FromSeconds(board);
        data.ResultDataStatus.PresetTime = 30;
        var rec = Arm(data, Path.Combine(dir, "own-limit.aswf"));
        Set(rec, "Standalone", true);
        Check(data.MeasurementController.StartRecording(), "limit start");
        Feed(data, board + 10, 5);
        Check(data.ResultDataStatus.Recording, "board time reached the preset");
        Check(Math.Abs(Get<double>(rec, "RecordedSeconds") - 10) < 0.001, "own time while recording");
        Feed(data, board + 29.9, 5);
        Check(data.ResultDataStatus.Recording, "stopped before the preset");
        Feed(data, board + 30, 5);
        Check(!data.ResultDataStatus.Recording, "not stopped at the preset");
        WaitForClose(rec);
        Check(Math.Abs(Get<double>(rec, "RecordedSeconds") - 30) < 0.001, "own time after stop");
        data.EnergySpectrum.LiveTime = board + 1030;
        data.EnergySpectrum.MeasurementTime = board + 1030;
        data.ResultDataStatus.ElapsedTime = TimeSpan.FromSeconds(board + 1030);
        data.ResultDataStatus.PresetTime = 50;
        Set(rec, "Append", true);
        Set(rec, "Enabled", true);
        Check(data.MeasurementController.StartRecording(), "limit resume");
        Check(Math.Abs(Get<double>(rec, "RecordedSeconds") - 30) < 0.001, "own time restored on resume");
        Feed(data, board + 1049.9, 5);
        Check(data.ResultDataStatus.Recording, "resume stopped early");
        Feed(data, board + 1050, 5);
        Check(!data.ResultDataStatus.Recording, "resume not stopped at the preset");
        WaitForClose(rec);
        var plain = Bind(new DocEnergySpectrum("plain.xml"), 1024);
        plain.ResultDataStatus.PresetTime = 110;
        Check(plain.MeasurementController.StartRecording(), "spectrum start");
        Feed(plain, 109, 1);
        Check(plain.ResultDataStatus.Recording, "spectrum stopped early");
        Feed(plain, 110, 1);
        Check(!plain.ResultDataStatus.Recording, "spectrum not stopped at its elapsed time");
        Console.WriteLine("PASS the preset counts the spectrogram's own time");
    }

    [STAThread]
    public static void Main(string[] args)
    {
        AppUi.Probe = (kind, msg, caption) => { Console.WriteLine("Notice " + msg); return true; };
        DeviceType.InitializeDeviceTypes();
        CheckPulseHistory();
        string dir = Path.GetFullPath(args[0]);
        Directory.CreateDirectory(dir);
        CheckAppendOnly(Path.Combine(dir, "append-only"), args.Length > 1 ? args[1] : null);
        if (args.Length > 1) return;
        CheckRowTiming(dir);
        CheckRates(dir);
        CheckOwnLimit(dir);
        CheckResumeClock(dir);
        CheckLiveOverview(dir);
        CheckSummaryLease(dir);
        CheckPackedSummaries();
        CheckSummaryIndex();
        CheckSummaryScalars(dir);
        CheckParallelOverview(dir);
        CheckSdkRecovery(dir, 7);
        CheckSdkRecovery(dir, 8);
        CheckV6Compatibility(dir);
        foreach (int n in new[] { 1024, 2048, 4096, 8192 })
        {
            var d = Bind(null, n);
            var controller = d.MeasurementController;
            var path = Path.Combine(dir, "record-" + n + ".aswf");
            var rec = Arm(d, path);
            Check(controller.StartRecording(), "start");
            Feed(d, 104.9, 2);
            Check(Get<long>(rec, "Rows") == 0, "early row");
            Feed(d, 105, 3);
            Check(SpinWait.SpinUntil(() => Get<long>(rec, "Rows") == 1, 5000), "flush");
            Verify(path, n, 1, 5, 5, false);
            // The format stores UTC row ends at one-second resolution.
            Thread.Sleep(1050);
            Feed(d, 112.1, 8);
            Thread.Sleep(1050);
            Feed(d, 114, 7);
            controller.StopRecording();
            WaitForClose(rec);
            Check(!Get<bool>(rec, "Running") && !Get<bool>(rec, "Enabled") && Get<string>(rec, "LastError") == null, "stop");
            Verify(path, n, 3, 14, 20, true);
            Check(d.EnergySpectrum.Spectrum[n - 1] == 143, "original counts");
            var save = rec.GetType().GetMethod("SaveCompleted", All);
            var original = File.ReadAllBytes(path);
            var copy = Path.ChangeExtension(path, "copy.aswf");
            save.Invoke(rec, new object[] { path, null });
            save.Invoke(rec, new object[] { path, copy });
            Check(File.ReadAllBytes(copy).SequenceEqual(original), "complete copy including partial row");
            save.Invoke(rec, new object[] { copy, null });
            try
            {
                save.Invoke(rec, new object[] { copy, path });
                throw new Exception("Save As overwrote existing file");
            }
            catch (TargetInvocationException ex) when (ex.InnerException is IOException) { }
            Check(File.ReadAllBytes(path).SequenceEqual(original), "original unchanged");
            using (var truncated = File.OpenWrite(copy)) truncated.SetLength(original.Length - 1);
            try
            {
                save.Invoke(rec, new object[] { copy, null });
                throw new Exception("Save accepted incomplete trailer");
            }
            catch (TargetInvocationException ex) when (ex.InnerException is InvalidDataException) { }
            File.Delete(copy);
            Check(File.ReadAllBytes(path).SequenceEqual(original), "original unchanged after v7 Save As");
            Console.WriteLine("PASS channels " + n + ", live read, delayed snapshot, final partial row, baseline");
        }

        var managed = Bind(null, 1024);
        managed.EnergySpectrum.SerialNumber = null;
        managed.DeviceConfig.InputDeviceConfig = new AmplitudaUsbDeviceConfig { SerialNumber = "Test\"01" };
        var managedPath = Path.Combine(dir, "managed.aswf");
        var managedRec = Arm(managed, managedPath);
        Check(managed.MeasurementController.StartRecording(), "start with device serial only");
        Feed(managed, 105, 5);
        Feed(managed, 106, 10);
        Feed(managed, 107, -2);
        bool stopped = !Get<bool>(managedRec, "Running");
        managed.MeasurementController.StopRecording();
        WaitForClose(managedRec);
        Check(stopped && Get<string>(managedRec, "LastError") != null, "rollback inside interval");
        Verify(managedPath, 1024, 1, 5, 5, true);
        Console.WriteLine("PASS configured device serial and counter rollback between boundaries");

        var scaleData = Bind(null, 1024);
        var scalePath = Path.Combine(dir, "scale.aswf");
        var scaleRec = Arm(scaleData, scalePath);
        Check(scaleData.MeasurementController.StartRecording(), "start calibration test");
        Feed(scaleData, 105, 5);
        var poly = (PolynomialEnergyCalibration)scaleData.EnergySpectrum.EnergyCalibration;
        poly.Coefficients[1] = 0.6;
        Feed(scaleData, 106, 1);
        poly.Coefficients[1] = 0.5;
        bool scaleStopped = !Get<bool>(scaleRec, "Running");
        scaleData.MeasurementController.StopRecording();
        WaitForClose(scaleRec);
        Check(scaleStopped && Get<string>(scaleRec, "LastError") != null, "transient calibration change ignored");
        Verify(scalePath, 1024, 1, 5, 5, true);
        Console.WriteLine("PASS calibration change between interval boundaries");

        var source = Bind(null, 1024);
        var c = source.MeasurementController;
        var fake = (RecordingProbe)c.DeviceController;
        var existing = Path.Combine(dir, "existing.aswf");
        using (var f = new FileStream(existing, FileMode.CreateNew)) f.WriteByte(42);
        var recording = Arm(source, existing);
        Check(!c.StartRecording() && fake.Starts == 0 && File.ReadAllBytes(existing).SequenceEqual(new byte[] { 42 }), "existing file");
        var target = Path.Combine(dir, "cancel.aswf");
        Arm(source, target);
        fake.Refuse = true;
        Check(!c.StartRecording() && !File.Exists(target) && !Get<bool>(recording, "Busy"), "refused");
        fake.Refuse = false;
        Check(c.StartRecording(), "retry");
        Feed(source, 105, 70000);
        c.NotifyMeasurementStoppedByDevice();
        WaitForClose(recording);
        Verify(target, 1024, 1, 5, 70000, true);
        Check(Get<long>(recording, "LostCounts") == 0, "v7 full u32 counts");
        Console.WriteLine("PASS no overwrite, refusal, retry, full v7 counts, device stop");

        target = Path.Combine(dir, "reset.aswf");
        Arm(source, target);
        Check(c.StartRecording(), "reset start");
        Feed(source, 110, 9);
        Feed(source, 115, -3);
        Check(Get<string>(recording, "LastError") != null && !Get<bool>(recording, "Running") && source.ResultDataStatus.Recording, "decreasing count");
        c.StopRecording();
        WaitForClose(recording);
        Verify(target, 1024, 1, 5, 9, true);
        recording.GetType().GetMethod("SaveCompleted", All).Invoke(recording, new object[] { target, null });
        Check(Get<string>(recording, "LastError") != null, "partial recording warning retained");
        Console.WriteLine("PASS counter rollback leaves ordinary measurement running");

        target = Path.Combine(dir, "attached.aswf");
        Arm(source, target);
        Check(c.AttachToDevice(), "attach");
        Feed(source, 3600, 1000);
        recording.GetType().GetMethod("FirstPacket", All).Invoke(recording, new object[] { source.EnergySpectrum });
        Feed(source, 3605, 10);
        c.DetachFromDevice();
        WaitForClose(recording);
        Verify(target, 1024, 1, 5, 10, true);
        Console.WriteLine("PASS attachment excludes previous device history");

        target = Path.Combine(dir, "fraction.aswf");
        Arm(source, target);
        Check(c.StartRecording(), "fraction start");
        Feed(source, 3610.8, 24);
        c.StopRecording();
        WaitForClose(recording);
        Verify(target, 1024, 1, 5.8, 24, true);
        Console.WriteLine("PASS fractional packet at stop is counted once");

        target = Path.Combine(dir, "confirmed-clear.aswf");
        Arm(source, target);
        Check(c.StartRecording(), "clear start");
        Feed(source, 3613.8, 7);
        Check(!c.ConfirmAndClearAsking(() => false) && Get<bool>(recording, "Running"), "declined clear");
        Check(c.ConfirmAndClearAsking(() => true), "confirmed clear");
        WaitForClose(recording);
        Verify(target, 1024, 1, 3, 7, true);
        c.StopRecording();
        Console.WriteLine("PASS declined clear keeps recording, confirmed clear flushes the tail");

        target = Path.Combine(dir, "new-device.aswf");
        Arm(source, target);
        var type = recording.GetType();
        var reference = type.Assembly.GetType("BecquerelMonitor.WaterfallReference");
        var sp = source.EnergySpectrum;
        sp.Spectrum[1023] = 100000;
        Check((bool)type.GetMethod("Prepare", All).Invoke(recording, new object[] { source }), "prepare reset");
        type.GetMethod("Begin", All).Invoke(recording, new[] { sp, Enum.Parse(reference, "Reset") });
        type.GetMethod("Tick", All).Invoke(recording, new object[] { sp });
        sp.MeasurementTime = sp.LiveTime = 6;
        sp.Spectrum[1023] = 13;
        type.GetMethod("FirstPacket", All).Invoke(recording, new object[] { sp });
        type.GetMethod("Stop", All).Invoke(recording, new object[] { sp, null });
        WaitForClose(recording);
        Verify(target, 1024, 1, 6, 13, true);
        Console.WriteLine("PASS device reset ignores old document and includes first fresh packet");

        target = Path.Combine(dir, "stalled.aswf");
        Arm(source, target);
        Check(c.StartRecording(), "disk start");
        var output = type.GetField("output", All);
        ((FileStream)output.GetValue(recording)).Dispose();
        var disk = new StalledDisk(target);
        output.SetValue(recording, disk);
        try
        {
            Feed(source, 11, 1);
            Check(disk.Entered.WaitOne(3000), "worker must enter Write");
            var watch = System.Diagnostics.Stopwatch.StartNew();
            for (int i = 1; i <= 10; i++) Feed(source, 11 + i * 5, 2);
            Check(watch.ElapsedMilliseconds < 2000 && Get<bool>(recording, "Busy") &&
                !Get<bool>(recording, "Running") && source.ResultDataStatus.Recording, "blocked writer must not block measurement");
            c.StopRecording();
        }
        finally { disk.Resume.Set(); }
        WaitForClose(recording);
        Verify(target, 1024, 9, 45, 17, true);
        Console.WriteLine("PASS bounded backlog, responsive measurement, finalization after disk resumes");

        target = Path.Combine(dir, "io-error.aswf");
        Arm(source, target);
        Check(c.StartRecording(), "error start");
        Feed(source, 66, 3);
        Check(SpinWait.SpinUntil(() => Get<long>(recording, "Rows") == 1, 5000), "first row persisted");
        ((FileStream)output.GetValue(recording)).Dispose();
        Feed(source, 71, 3);
        Check(SpinWait.SpinUntil(() => Field<Exception>(recording, "failure") != null, 5000), "disk failure");
        Feed(source, 72, 1);
        WaitForClose(recording);
        Check(Get<string>(recording, "LastError") != null && source.ResultDataStatus.Recording, "I/O failure must not stop acquisition");
        c.StopRecording();
        using (var file = Aswf.AswfReader.OpenLive(target))
            Check(file.RowCount == 1 && !file.IsComplete, "interrupted v7 export");
        Console.WriteLine("PASS I/O failure leaves readable prefix and explicit warning");
    }
}
