using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Threading;
using AmplitudaSerialTests;
using BecquerelMonitor;
using BecquerelMonitor.Properties;

static class DeviceRiskTests
{
    static void Check(bool ok, string error)
    {
        if (!ok) throw new InvalidOperationException(error);
    }

    sealed class Pending : SynchronizationContext
    {
        internal Action Show;
        public override void Post(SendOrPostCallback d, object state) { Show = () => d(state); }
    }

    public static void TestDeferredLimitWarning()
    {
        var previous = MainForm.originalContext;
        var probe = AppUi.Probe;
        var closing = typeof(MainForm).GetProperty("ApplicationClosing", BindingFlags.Static | BindingFlags.Public);
        bool original = MainForm.ApplicationClosing;
        try
        {
            int reports = 0;
            AppUi.Probe = (kind, message, caption) => { ++reports; return false; };
            var pending = new Pending();
            MainForm.originalContext = pending;
            MeasurementController.ReportChannelLimit();
            Check(reports == 0 && pending.Show != null, "limit warning blocked save");
            pending.Show();
            Check(reports == 1, "limit warning missing");
            pending.Show = null;
            MeasurementController.ReportChannelLimit();
            closing.SetValue(null, true);
            pending.Show();
            pending.Show = null;
            MeasurementController.ReportChannelLimit();
            Check(reports == 1 && pending.Show == null, "modal warning at shutdown");
        }
        finally
        {
            closing.SetValue(null, original);
            MainForm.originalContext = previous;
            AppUi.Probe = probe;
        }
    }

    sealed class UiQueue : SynchronizationContext
    {
        internal readonly BlockingCollection<Action> Callbacks = new BlockingCollection<Action>();
        public override void Post(SendOrPostCallback d, object state) { Callbacks.Add(() => d(state)); }
        internal Action Take()
        {
            Action a;
            if (!Callbacks.TryTake(out a, 5000)) throw new TimeoutException("device completion not dispatched");
            return a;
        }
    }

    sealed class LastBatchDevice : DeviceController
    {
        internal readonly DeferredDeviceStop Stop = new DeferredDeviceStop();
        internal ManualResetEventSlim Finish;
        internal int Published;
        internal override bool DeferredStopPending => Stop.Pending;
        internal override bool BeginDeferredStop(ResultData data, Action completion)
        {
            if (Finish == null || Stop.Pending) return false;
            Stop.Begin(() => Finish.Wait(5000), completion);
            return true;
        }
        internal override bool CompleteDeferredStop() => Stop.Complete();
        public override void StopMeasurement(ResultData data)
        {
            Finish?.Set(); // Only release the last poll when close enters StopMeasurement.
            Check(Stop.Pending && Stop.Result, "last batch missing");
            Stop.Reset();
            data.EnergySpectrum.Spectrum[1] += 7;
            data.EnergySpectrum.ValidPulseCount += 7;
            data.EnergySpectrum.TotalPulseCount += 7;
            Published++;
        }
        public override bool StartMeasurement(ResultData data) => true;
        public override bool AttachToDevice(ResultData data) => true;
        public override void DetachFromDevice(ResultData data) { throw new Exception("detach during stop"); }
        public override void ClearMeasurementResult(ResultData data) { throw new Exception("clear during stop"); }
    }

    // Called only inside the isolated STA window harness. Exercise the real preset
    // completion and named-document writer while the last poll is still pending.
    internal static void VerifyPresetSave(string path)
    {
        var old = SynchronizationContext.Current;
        var queue = new UiQueue();
        using (var doc = new DocEnergySpectrum(path))
        using (var finish = new ManualResetEventSlim())
        {
            var data = new ResultData { EnergySpectrum = new EnergySpectrum(1, 16) {
                MeasurementTime = 10, LiveTime = 9, EnergyCalibration = new PolynomialEnergyCalibration() } };
            doc.ResultDataFile = new ResultDataFile();
            doc.ResultDataFile.InitFormatVersion();
            doc.ResultDataFile.ResultDataList.Add(data);
            var device = new LastBatchDevice { Finish = finish };
            var owner = new MeasurementController(doc, data) { DeviceController = device, SaveOnMeasurementEnd = true };
            data.MeasurementController = owner;
            try
            {
                SynchronizationContext.SetSynchronizationContext(queue);
                var preset = typeof(MeasurementController).GetMethod("TryStopAtPreset", BindingFlags.Instance | BindingFlags.NonPublic);
                Check(!(bool)preset.Invoke(owner, null) && owner.DeferredStopPending && !System.IO.File.Exists(path),
                    "preset saved before final poll");
                Check(owner.TryStopRecording(true) && device.Published == 1, "preset close completion");
                Check(System.IO.File.Exists(path), "preset did not save XML");
                byte[] saved = System.IO.File.ReadAllBytes(path);
                queue.Take()();
                var result = DocumentManager.ReadResultDataFile(path).ResultDataList.Single().EnergySpectrum;
                Check(result.Spectrum[1] == 7 && result.TotalPulseCount == 7 && result.ValidPulseCount == 7 &&
                    result.LiveTime == 9 && device.Published == 1 && saved.SequenceEqual(System.IO.File.ReadAllBytes(path)),
                    "preset lost final poll or duplicate save");
            }
            finally { finish.Set(); SynchronizationContext.SetSynchronizationContext(old); }
        }
    }

    public static void TestCloseOvertakesStop()
    {
        var old = SynchronizationContext.Current;
        var queue = new UiQueue();
        var data = new ResultData { EnergySpectrum = new EnergySpectrum(1, 16) };
        string id = data.DeviceConfig.Guid = Guid.NewGuid().ToString();
        var device = new LastBatchDevice();
        var owner = new MeasurementController(null, data) { DeviceController = device };
        var acquire = typeof(MeasurementController).GetMethod("AcquireDeviceLease", BindingFlags.NonPublic | BindingFlags.Instance);
        int saved = 0;
        owner.MeasurementTerminated += (sender, e) => {
            ++saved;
            Check(data.EnergySpectrum.Spectrum[1] == 7 * saved && device.Published == saved, "saved before last batch");
        };
        try
        {
            SynchronizationContext.SetSynchronizationContext(queue);
            int cycles = RiskTests.Stress ? 512 : 8;
            for (int i = 0; i < cycles; i++)
            {
                Check((bool)acquire.Invoke(owner, null), "start after close");
                device.Stop.Begin(() => true, () => owner.TryStopRecording(false));
                owner.DetachFromDevice();
                Check(!owner.ConfirmClearAsking(() => true) && !MeasurementController.TryAcquireTroubleshootLease(id),
                    "pending stop lost exclusivity");
                var delayed = queue.Take();
                Check(owner.TryStopRecording(true) && saved == i * 2 + 1, "close missed completion");
                Check(MeasurementController.TryAcquireTroubleshootLease(id), "close left device reserved");
                MeasurementController.ReleaseTroubleshootLease(id);
                Check((bool)acquire.Invoke(owner, null), "reopen device");
                device.Stop.Begin(() => true, () => owner.TryStopRecording(false));
                delayed();
                Check(owner.DeferredStopPending && saved == i * 2 + 1, "stale callback stopped new run");
                queue.Take()();
                Check(!owner.DeferredStopPending && saved == i * 2 + 2, "wrong final publication count");
            }
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(old);
            owner.ReleaseLeaseIfHeld();
            MeasurementController.ReleaseTroubleshootLease(id);
        }
    }

    public static void TestTwoIndependentStopsInReverseOrder()
    {
        var old = SynchronizationContext.Current;
        var ui = new UiQueue();
        var left = new ResultData { EnergySpectrum = new EnergySpectrum(1, 4) };
        var right = new ResultData { EnergySpectrum = new EnergySpectrum(1, 4) };
        var a = new LastBatchDevice();
        var b = new LastBatchDevice();
        var first = new MeasurementController(null, left) { DeviceController = a };
        var second = new MeasurementController(null, right) { DeviceController = b };
        try
        {
            SynchronizationContext.SetSynchronizationContext(ui);
            a.Stop.Begin(() => true, () => first.TryStopRecording(false));
            var delayed = ui.Take();
            b.Stop.Begin(() => true, () => second.TryStopRecording(false));
            var recent = ui.Take();
            recent();
            Check(a.Stop.Pending && !b.Stop.Pending && left.EnergySpectrum.TotalPulseCount == 0 &&
                right.EnergySpectrum.TotalPulseCount == 7, "completion crossed documents");
            delayed();
            recent();
            delayed();
            Check(a.Published == 1 && b.Published == 1 && !a.Stop.Pending && !b.Stop.Pending &&
                left.EnergySpectrum.Spectrum[1] == 7 && right.EnergySpectrum.Spectrum[1] == 7,
                "independent stop lost or repeated publication");
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(old);
            first.ReleaseLeaseIfHeld();
            second.ReleaseLeaseIfHeld();
            ui.Callbacks.Dispose();
        }
    }

    public static void TestUsbAtomicLimit()
    {
        var bins = new[] { 10, int.MaxValue - 1 };
        ushort[] codes = { 0, 1, 1 };
        try
        {
            AmplitudaUsbAccumulator.Apply(bins, codes, 3, 0, 0, 4095);
            throw new Exception("USB channel overflow accepted");
        }
        catch (OverflowException) { }
        Check(bins[0] == 10 && bins[1] == int.MaxValue - 1, "partial USB batch");
        Check(AmplitudaUsbAccumulator.Apply(bins, codes, 2, 0, 0, 4095) == 2 &&
            bins[0] == 11 && bins[1] == int.MaxValue, "USB last counts");
        CheckUsbStop(false);
        CheckUsbStop(true);
    }

    static void CheckUsbStop(bool atStop)
    {
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var probe = AppUi.Probe;
        try
        {
            using (var c = new AmplitudaUsbDeviceController())
            using (var reader = new AmplitudaUsbReader(0, 0, "", 0, null))
            {
                var a = (AmplitudaUsbAccumulator)reader.GetType().GetField("accumulator", flags).GetValue(reader);
                var sp = new EnergySpectrum(1, 4096) { TotalPulseCount = int.MaxValue, ValidPulseCount = int.MaxValue };
                sp.Spectrum[1] = int.MaxValue;
                var d = new ResultData { EnergySpectrum = sp };
                d.ResultDataStatus.Recording = true;
                Action<string, object> set = (name, value) => c.GetType().GetField(name, flags).SetValue(c, value);
                set("resultData", d);
                set("reader", reader);
                set("upperThreshold", 4095);
                set("elapsedMicros", 5000000L);
                int reports = 0;
                AppUi.Probe = (kind, message, caption) =>
                {
                    if (message == Resources.ERRChannelLimit && !d.ResultDataStatus.Recording) reports++;
                    return false;
                };
                Action poll = () => c.GetType().GetMethod("PollTimer_Tick", flags).Invoke(c, new object[] { null, EventArgs.Empty });
                a.AddFrame(new ushort[] { 3, 4 }, 2, 250000, 0);
                poll();
                Check(d.ResultDataStatus.ElapsedTime.TotalSeconds == 5.25 && sp.Spectrum[4] == 1, "USB good frame");
                a.AddFrame(new ushort[] { 4, 1 }, 2, 100000, 0);
                if (atStop) c.StopMeasurement(d);
                else poll();
                Check(reports == 1 && !d.ResultDataStatus.Recording && sp.MeasurementTime == 5.25 && sp.LiveTime == 5.25 &&
                    sp.Spectrum[4] == 1 && sp.Spectrum[1] == int.MaxValue && sp.ValidPulseCount == int.MaxValue + 2L &&
                    sp.TotalPulseCount == sp.ValidPulseCount && c.GetType().GetField("reader", flags).GetValue(c) == null,
                    "USB stop lost last good snapshot");
            }
        }
        finally { AppUi.Probe = probe; }
    }

    public static void TestSerialAtomicLimit()
    {
        var session = new AmplitudaSerialSession(new[] { 1, int.MaxValue - 4 }, 10);
        session.SetZero(0);
        Check(session.Apply(new[] { 3, 4 }, 1, true) == AmplitudaSerialVerdict.Ok, "serial last counts");
        double live = session.LiveSeconds;
        Check(session.Apply(new[] { 20, 3 }, 3, true) == AmplitudaSerialVerdict.BlockReset, "serial bin decreased");
        Check(session.Apply(new[] { 20, 5 }, 3, true) == AmplitudaSerialVerdict.ChannelLimit, "serial channel overflow");
        session.Pour();
        int[] composed = new int[2];
        session.Compose(composed);
        Check(composed[0] == 4 && composed[1] == int.MaxValue && session.LiveSeconds == live &&
            session.TotalCounts == int.MaxValue + 4L, "serial pour lost last reading");
        Simulate(false);
        Simulate(true);
    }

    static void Simulate(bool atStop)
    {
        var saved = AmplitudaSerialLine.PortFactory;
        var fake = new FakeBlockPort { GapMs = 20 };
        var block = new FakeBlock();
        fake.Blocks[0] = block;
        AmplitudaSerialLine line = null;
        try
        {
            AmplitudaSerialLine.PortFactory = settings => fake;
            string error;
            line = AmplitudaSerialLine.Acquire(new AmplitudaSerialSettings { PortName = "T271-REPLAY", GapMs = 20 }, out error);
            Check(line != null, "fake serial port " + error);
            var document = new int[1024];
            document[252] = int.MaxValue;
            var a = new AmplitudaSerialAcquisition(line, 0, 1024, 3000, document, 100, 150);
            a.Start();
            var clock = Stopwatch.StartNew();
            bool requested = false;
            while (!a.Finished && clock.Elapsed.TotalSeconds < 10)
            {
                a.Pump();
                fake.Advance(100);
                if (atStop && a.Running && !requested && block.Channels[252] > 0)
                {
                    a.RequestStop();
                    requested = true;
                }
                Thread.Sleep(1);
            }
            int[] current = new int[1024];
            a.Compose(current);
            Check(requested == atStop && a.Finished && a.Failure == AmplitudaSerialFailure.ChannelLimit &&
                a.LiveSeconds == 100 && a.RealSeconds == 150 && a.TotalCounts == int.MaxValue &&
                current.SequenceEqual(document), "serial overflow path " + atStop + " " + a.Failure);
        }
        finally
        {
            if (line != null) line.Release();
            AmplitudaSerialLine.PortFactory = saved;
        }
    }
}
