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
        internal StalledDisk(string path) : base(path, FileMode.Open, FileAccess.Write, FileShare.Read) { }
        public override void Write(byte[] buffer, int offset, int count)
        {
            Entered.Set();
            if (!Resume.WaitOne(8000)) throw new IOException("Timeout waiting for disk test");
            base.Write(buffer, offset, count);
        }
    }

    static void WaitForClose(object rec)
    {
        Check(SpinWait.SpinUntil(() => !Get<bool>(rec, "Busy"), 5000), "worker not closed");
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

    static void Feed(ResultData d, double live, int add)
    {
        var sp = d.EnergySpectrum;
        sp.LiveTime = live;
        sp.Spectrum[sp.Spectrum.Length - 1] += add;
        d.ResultDataStatus.ElapsedTime = TimeSpan.FromSeconds(live);
        d.MeasurementController.OnTimer(null, EventArgs.Empty);
    }

    static void Verify(string path, int n, long rows, double seconds, long pulses, bool complete)
    {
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
        using (var file = (IDisposable)Activator.CreateInstance(Reader, path))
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
    }

    [STAThread]
    public static void Main(string[] args)
    {
        AppUi.Probe = (kind, msg, caption) => { Console.WriteLine("Notice " + msg); return true; };
        DeviceType.InitializeDeviceTypes();
        CheckPulseHistory();
        string dir = Path.GetFullPath(args[0]);
        Directory.CreateDirectory(dir);
        CheckRates(dir);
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
            CheckResume(CheckRecovery(path, n, original), n);
            Check(File.ReadAllBytes(path).SequenceEqual(original), "resume touched only the recovered copy");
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
        Verify(target, 1024, 1, 5, 65535, true);
        Check(Get<long>(recording, "LostCounts") == 4465, "saturation");
        Console.WriteLine("PASS no overwrite, refusal, retry, saturation, device stop");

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
        sp.LiveTime = 6;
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
        using (var file = (IDisposable)Activator.CreateInstance(Reader, target))
            Check(Get<long>(file, "Count") == 1 && !Get<bool>(file, "TrailerValid") &&
                !string.IsNullOrEmpty(Get<string>(file, "Warning")), "interrupted export");
        Console.WriteLine("PASS I/O failure leaves readable prefix and explicit warning");
    }
}
