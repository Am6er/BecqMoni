using System;
using System.Linq;
using System.Reflection;
using System.Threading;
using BecquerelMonitor;
using BecquerelMonitor.Properties;
using WinMM;

static class AudioRiskTests
{
    static void Check(bool ok, string error)
    {
        if (!ok) throw new InvalidOperationException(error);
    }

    static CorrelativePulseDetector Detector()
    {
        var config = new AudioInputDeviceConfig { NegativePolarity = false };
        var shape = (PRAHomageMethodConfig)config.PulseDetectionMethodConfig;
        shape.PulseShapeSize = 3;
        shape.PeakIndex = 1;
        shape.PulseShape = new double[] { 0, 1, 0 };
        shape.LowerThreshold = 10;
        shape.UpperThreshold = 50;
        shape.PulseThreshold = 0.9;
        var d = new CorrelativePulseDetector { Pulses = new PulseCollection(), EnergySpectrum = new EnergySpectrum(1, 100) };
        d.Initialize(config, new WaveFormat { FormatTag = WaveFormatTag.Pcm, BitsPerSample = 16, Channels = 1, SamplesPerSecond = 48000 }, 0);
        return d;
    }

    public static void TestPulsePartitions()
    {
        // Unit template reads the middle sample. Upper bound excluded. Two
        // adjacent high samples form one trigger, rejected by correlation.
        double[] input = { 0, 10, 0, 0, 9.99, 0, 0, 49.99, 0, 0, 50, 0, 0, 14, 18, 0, 0, 0 };
        for (int step = input.Length; step >= 1; step--)
        {
            var d = Detector();
            for (int i = 0; i < input.Length; i += step)
                d.DetectPulse(input.Skip(i).Take(step).ToArray());
            var sp = d.EnergySpectrum;
            Check(sp.TotalPulseCount == 4 && sp.ValidPulseCount == 2 && sp.Spectrum[10] == 1 &&
                sp.Spectrum[49] == 1 && sp.Spectrum.Sum() == 2 && d.Pulses.Pulses.Count == 2 &&
                d.TimeInSamples == input.Length && d.Pulses[0].Time == 3 && d.Pulses[1].Time == 9,
                "pulse partition " + step + " total " + sp.TotalPulseCount + " valid " + sp.ValidPulseCount);
        }
    }

    public static void TestClearDuringPulse()
    {
        var detector = Detector();
        var input = new AudioInputDeviceController { PulseDetector = detector };
        var data = new ResultData { EnergySpectrum = detector.EnergySpectrum, PulseCollection = detector.Pulses };
        var callback = typeof(AudioInputDeviceController).GetMethod("waveIn_DataReady", BindingFlags.Instance | BindingFlags.NonPublic);
        var buffer = new DataReadyEventArgs(new byte[] { 0, 0, 0, 32, 0, 0, 0, 0, 0, 32, 0, 0 });
        System.Threading.Tasks.Task worker, clear;
        using (var entered = new ManualResetEventSlim())
        {
            lock (detector.Pulses.Pulses)
            {
                // Add is blocked between bin publication and TotalPulseCount.
                worker = System.Threading.Tasks.Task.Run(() => callback.Invoke(input, new object[] { null, buffer }));
                Check(SpinWait.SpinUntil(() => Volatile.Read(ref data.EnergySpectrum.Spectrum[25]) == 1, 3000), "pulse barrier");
                clear = System.Threading.Tasks.Task.Run(() => { entered.Set(); input.ClearAudioSpectrum(data); });
                Check(entered.Wait(3000) && !clear.Wait(50), "clear overtook audio buffer");
            }
            Check(System.Threading.Tasks.Task.WaitAll(new[] { worker, clear }, 3000), "clear deadlock");
        }
        detector.DetectPulse(new double[] { 0, 0, 0, 0 });
        Check(data.EnergySpectrum.TotalPulseCount == 0 && data.EnergySpectrum.ValidPulseCount == 0 &&
            data.EnergySpectrum.Spectrum.Sum() == 0 && data.PulseCollection.Pulses.Count == 0 && detector.TimeInSamples == 4,
            "pulse crossed clear");
    }

    public static void TestAudioStartFailure()
    {
        var data = new ResultData { StartTime = new DateTime(2026, 1, 2) };
        var input = new AudioInputDeviceController();
        var mc = new MeasurementController(null, data) { DeviceController = input };
        var status = data.ResultDataStatus;
        var saved = AppUi.Probe;
        string report = null;
        try
        {
            AppUi.Probe = (kind, message, title) => { report = message; return false; };
            var fault = new InvalidOperationException("waveInStart test");
            status.AudioStartCleanupPending = true;
            mc.ReportStartFailure(fault);
            Check(report == Resources.ERRAudioStopPending + Environment.NewLine + fault.Message,
                "audio cleanup warning lost");
            status.WaveIn = new WaveIn(-1); // never opened, no audio endpoint or volume change
            AudioInputDeviceController.ClosePreviousInput(status);
            mc.ReportStartFailure(fault);
            Check(!status.AudioStartCleanupPending && status.WaveIn == null && !status.Recording &&
                report == Resources.ERRAudioStartFailed + Environment.NewLine + fault.Message &&
                !string.IsNullOrEmpty(Resources.ERRAudioStartFailed) && !report.Contains(Resources.ERRBTNotSupportedByOS),
                "audio failure blamed Bluetooth");
        }
        finally
        {
            AppUi.Probe = saved;
            status.WaveIn?.Dispose();
        }
    }

    public static void TestAudioStopOnLimit()
    {
        var detector = Detector();
        var input = new AudioInputDeviceController { PulseDetector = detector };
        var sp = detector.EnergySpectrum;
        sp.Spectrum[25] = int.MaxValue;
        sp.ValidPulseCount = sp.TotalPulseCount = int.MaxValue;
        var data = new ResultData { EnergySpectrum = sp, StartTime = DateTime.Now.AddSeconds(-5) };
        var mc = new MeasurementController(null, data) { DeviceController = input };
        data.MeasurementController = mc;
        var status = data.ResultDataStatus;
        status.Recording = true;
        status.WaveIn = new WaveIn(-1); // unopened, no audio driver acquisition
        int reports = 0, stopped = 0;
        mc.MeasurementTerminated += (sender, e) => stopped++;
        var saved = AppUi.Probe;
        try
        {
            AppUi.Probe = (kind, message, caption) =>
            {
                if (message == Resources.ERRChannelLimit && !status.Recording && status.WaveIn == null) reports++;
                return false;
            };
            var callback = typeof(AudioInputDeviceController).GetMethod("waveIn_DataReady", BindingFlags.Instance | BindingFlags.NonPublic);
            var buffer = new DataReadyEventArgs(new byte[] { 0, 0, 0, 32, 0, 0, 0, 0 }); // 25% of 16-bit full scale
            var args = new object[] { status.WaveIn, buffer };
            System.Threading.Tasks.Task.Run(() => callback.Invoke(input, args)).GetAwaiter().GetResult();
            long processed = detector.TimeInSamples;
            DateTime latest = DateTime.Now;
            callback.Invoke(input, args);
            Check(status.Recording && processed == 3 && detector.TimeInSamples == processed && reports == 0,
                "audio worker did not latch limit");
            mc.OnTimer(null, EventArgs.Empty);
            mc.OnTimer(null, EventArgs.Empty);
            Check(reports == 1 && stopped == 1 && !status.Recording && status.WaveIn == null &&
                data.EndTime <= latest && sp.MeasurementTime == (data.EndTime - data.StartTime).TotalSeconds &&
                sp.MeasurementTime >= 5 && sp.NumberOfSamples == processed, "audio stop time or report");
            Check(sp.Spectrum[25] == int.MaxValue && sp.ValidPulseCount == int.MaxValue &&
                sp.TotalPulseCount == int.MaxValue && detector.Pulses.Pulses.Count == 0, "partially counted audio event");
        }
        finally
        {
            AppUi.Probe = saved;
            status.WaveIn?.Dispose();
        }
    }
}
