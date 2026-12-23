using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using BecquerelMonitor;
using WinMM;

static class StreamContractRiskTests
{
    static void Check(bool ok, string detail)
    {
        if (!ok) throw new InvalidOperationException(detail);
    }

    static AtomSpectraRestBoardSample Sample(int[] bins, long time, long epoch = 1)
    {
        return new AtomSpectraRestBoardSample {
            HasData = true, Time = time, Total = bins.Sum(x => (long)x),
            HistOk = bins.Sum(x => (long)x), Bins = bins, AtMs = time * 1000,
            Epoch = new AtomSpectraRestEpoch { BootId = epoch }
        };
    }

    public static void TestRestFoldedChannelReplacement()
    {
        var guard = new AtomSpectraRestGuard();
        var original = Sample(new[] { 10, 20 }, 5);
        guard.BeginFrom(original, original.Bins, true);
        // Equal total and increasing time cannot hide replacement of a channel.
        var next = Sample(new[] { 3, 6, 12, 9 }, 6);
        Check(guard.Check(next) == AtomSpectraRestUpdate.Decreased &&
            guard.Tripped && guard.TripReason.Contains("channel 0") && guard.TripReason.Contains("10 -> 9"),
            "folded replacement not detected: " + guard.TripReason);
        Check(guard.Check(Sample(new[] { 20, 20, 20, 20 }, 8)) == AtomSpectraRestUpdate.Decreased,
            "trip did not latch");
    }

    public static void TestRestConcurrentSnapshotsAndEpoch()
    {
        var guard = new AtomSpectraRestGuard();
        var first = Sample(new[] { 7, 11 }, 4);
        guard.BeginFrom(first, first.Bins, true);
        var next = Sample(new[] { 8, 13 }, 5);
        Check(guard.Check(next) == AtomSpectraRestUpdate.Apply, "first growth rejected");
        Parallel.For(0, 64, i => {
            var duplicate = Sample(new[] { 8, 13 }, 5);
            duplicate.AtMs = 5100 + i;
            if (guard.Check(duplicate) != AtomSpectraRestUpdate.Apply)
                throw new InvalidOperationException("identical concurrent snapshot rejected");
        });
        Check(!guard.Stalled(5999, 1000) && guard.Stalled(6000, 1000), "repeated snapshots moved growth clock");
        Check(guard.Check(Sample(new[] { 9, 14 }, 6, 2)) == AtomSpectraRestUpdate.Decreased &&
            guard.EpochChanges == 1 && guard.LastEpochChange.Contains("boot_id"),
            "new epoch accepted after concurrent polls");
        Check(guard.Check(next) == AtomSpectraRestUpdate.Decreased && guard.EpochChanges == 1,
            "epoch trip not latched");
    }

    public static void TestPulseShortBufferHistory()
    {
        var config = new AudioInputDeviceConfig { NegativePolarity = false };
        var shape = (PRAHomageMethodConfig)config.PulseDetectionMethodConfig;
        shape.PulseShapeSize = 5;
        shape.PeakIndex = 2;
        shape.PulseShape = new double[] { 0, 0, 1, 0, 0 };
        shape.LowerThreshold = 10;
        shape.UpperThreshold = 50;
        shape.PulseThreshold = 0.9;
        var d = new CorrelativePulseDetector { Pulses = new PulseCollection(), EnergySpectrum = new EnergySpectrum(1, 100) };
        d.Initialize(config, new WaveFormat { FormatTag = WaveFormatTag.Pcm, BitsPerSample = 16, Channels = 1, SamplesPerSecond = 48000 }, 0);
        double[] input = { 0, 0, 15, 0, 0, 0, 0, 31, 0, 0, 0, 0, 60, 0, 0, 0, 0 };
        foreach (double value in input) d.DetectPulse(new[] { value });
        var spectrum = d.EnergySpectrum;
        Check(spectrum.TotalPulseCount == 3 && spectrum.ValidPulseCount == 2 &&
            spectrum.Spectrum[15] == 1 && spectrum.Spectrum[31] == 1 &&
            spectrum.Spectrum.Sum() == 2 && d.Pulses.Pulses.Count == 2 && d.TimeInSamples == input.Length,
            "short buffer history lost or duplicated pulses");
    }

    public static void TestWaterfallObservedIdentity()
    {
        var recorder = new WaterfallRecording();
        recorder.BindCompleted("synthetic.aswf", 7, 123, 5);
        Check(recorder.RestoreTime(7, 123, 12500000) && recorder.RecordedSeconds == 12.5, "restore time");
        recorder.ObserveCompleted(9, 456);
        recorder.ObserveCompleted(6, 123);
        Check(recorder.Rows == 7 && recorder.RecordedSeconds == 12.5, "foreign or older recording adopted");
        recorder.ObserveCompleted(9, 123);
        Check(recorder.Rows == 9 && double.IsNaN(recorder.RecordedSeconds), "new rows retained obsolete duration");
        Check(!recorder.RestoreTime(7, 123, 13000000) &&
            !recorder.RestoreTime(9, 456, 13000000) &&
            !recorder.RestoreTime(9, 123, -1) &&
            recorder.RestoreTime(9, 123, 13000000) && recorder.RecordedSeconds == 13,
            "stale or invalid duration restored");
    }

    public static void TestWaterfallDecreaseBeforeBoundary()
    {
        string dir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "becq-stream-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        string path = Path.Combine(dir, "stream.aswf");
        var spectrum = new EnergySpectrum(1, 16) {
            LiveTime = 10, MeasurementTime = 10,
            EnergyCalibration = new PolynomialEnergyCalibration { PolynomialOrder = 1, Coefficients = new[] { 0.1, 0.5 } }
        };
        var recorder = new WaterfallRecording { FilePath = path, IntervalSeconds = 5, Enabled = true };
        var probe = AppUi.Probe;
        string warning = null;
        try
        {
            AppUi.Probe = (kind, message, caption) => {
                if (kind == "report") Interlocked.Exchange(ref warning, message);
                return false;
            };
            Check(recorder.Prepare(new ResultData { EnergySpectrum = spectrum }), "prepare synthetic recording");
            recorder.Begin(spectrum, WaterfallReference.BoardSnapshot);
            // Close a good row, then accumulate part of the next interval.
            spectrum.Spectrum[2] = 8; spectrum.MeasurementTime = 15; spectrum.LiveTime = 15;
            recorder.Tick(spectrum);
            spectrum.Spectrum[2] = 12; spectrum.MeasurementTime = 16; spectrum.LiveTime = 16;
            recorder.Tick(spectrum);
            // The total grows and channel 2 is still above the previous row.
            // Only the intermediate snapshot reveals the regression.
            spectrum.Spectrum[2] = 11; spectrum.Spectrum[3] = 3;
            spectrum.MeasurementTime = 17; spectrum.LiveTime = 17;
            recorder.Tick(spectrum);
            string reason = WaterfallText.Get("RecordDecreased");
            Check(!recorder.Enabled && recorder.LastError == reason,
                "decrease hidden by aggregate increase before boundary");
            Check(SpinWait.SpinUntil(() => Volatile.Read(ref warning) != null, 10000)
                && warning.Contains(reason) && !recorder.Busy && recorder.HasSavedRows,
                "recording did not stop and report the channel decrease");
            using (var reader = Aswf.AswfReader.Open(path))
            {
                var row = reader.ReadAll().Single();
                Check(row.DurationUs == 5000000 && row.Counts[2] == 8 && row.Counts[3] == 0,
                    "rejected snapshot leaked into row");
            }
        }
        finally
        {
            try
            {
                if (recorder.Busy) recorder.Stop(spectrum);
                if (SpinWait.SpinUntil(() => !recorder.Busy, 10000)) RiskTests.DeleteTestDirectory(dir);
            }
            finally { AppUi.Probe = probe; }
        }
    }

    public static void TestConcurrentDiagnosticLeaseSets()
    {
        string prefix = "synthetic-" + Guid.NewGuid().ToString("N");
        string shared = prefix + "-shared";
        var won = new bool[32];
        try
        {
            Parallel.For(0, won.Length, i => {
                won[i] = MeasurementController.TryAcquireTroubleshootLeases(
                    new System.Collections.Generic.HashSet<string> { prefix + "-" + i, shared });
            });
            Check(won.Count(x => x) == 1, "overlapping diagnostics acquired the same device");
            for (int i = 0; i < won.Length; i++)
                Check(MeasurementController.HasTroubleshootLease(prefix + "-" + i) == won[i],
                    "failed acquisition left a partial lease");
            Check(MeasurementController.HasTroubleshootLease(shared), "shared lease missing");
        }
        finally
        {
            MeasurementController.ReleaseTroubleshootLease(shared);
            for (int i = 0; i < won.Length; i++)
                MeasurementController.ReleaseTroubleshootLease(prefix + "-" + i);
        }
        Check(MeasurementController.TryAcquireTroubleshootLease(shared), "lease not released");
        MeasurementController.ReleaseTroubleshootLease(shared);
    }

    public static void TestAudioTotalLimitBeforePublication()
    {
        foreach (double height in new[] { 15.0, 60.0 })
        {
            var config = new AudioInputDeviceConfig { NegativePolarity = false };
            var shape = (PRAHomageMethodConfig)config.PulseDetectionMethodConfig;
            shape.PulseShapeSize = 3; shape.PeakIndex = 1;
            shape.PulseShape = new double[] { 0, 1, 0 };
            shape.LowerThreshold = 10; shape.UpperThreshold = 50; shape.PulseThreshold = 0.9;
            var spectrum = new EnergySpectrum(1, 100) { TotalPulseCount = long.MaxValue };
            var detector = new CorrelativePulseDetector { Pulses = new PulseCollection(), EnergySpectrum = spectrum };
            detector.Initialize(config, new WaveFormat { FormatTag = WaveFormatTag.Pcm, BitsPerSample = 16, Channels = 1, SamplesPerSecond = 48000 }, 0);
            bool rejected = false;
            try { detector.DetectPulse(new double[] { 0, height, 0, 0, 0 }); }
            catch (OverflowException) { rejected = true; }
            Check(rejected && spectrum.TotalPulseCount == long.MaxValue && spectrum.ValidPulseCount == 0 &&
                spectrum.Spectrum.Sum() == 0 && detector.Pulses.Pulses.Count == 0,
                "total overflow published a partial pulse at " + height);
        }
    }
}
