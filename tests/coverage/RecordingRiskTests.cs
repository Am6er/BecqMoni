using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Aswf;

// End-to-end tests use synthetic data only. Expected values are computed from
// the input index, independently of the ASWF encoder and decoder.
static class RecordingRiskTests
{
    const int Channels = 16;
    static void Check(bool ok, string detail)
    {
        if (!ok) throw new InvalidDataException(detail);
    }
    static string DirectoryForTest()
    {
        string p = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "aswf-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(p);
        return p;
    }
    static uint[] Counts(int index)
    {
        var a = new uint[Channels];
        for (int c = 0; c < a.Length; ++c) a[c] = (uint)((index * 17L + c * 13 + 7) % 997);
        return a;
    }
    static ulong Duration(int index) { return 1000000UL + (ulong)(index % 7) * 125000UL; }
    static void Write(AswfWriter w, int first, int stop)
    {
        for (int i = first; i < stop; ++i) w.Write(Counts(i), Duration(i));
    }
    static void Verify(string path, int rows, bool oneSecondRows = false)
    {
        using (var r = AswfReader.Open(path))
        {
            Check(r.IsComplete && r.RowCount == (ulong)rows && r.Channels == Channels, "closed dimensions");
            var actual = new ulong[Channels];
            var expected = new ulong[Channels];
            ulong time = 0, expectedTime = 0;
            int i = 0;
            foreach (var row in r.ReadAll())
            {
                Check(i < rows && row.Index == (ulong)i && row.Sequence == (uint)i, "missing or repeated row " + i);
                ulong expectedDuration = oneSecondRows ? 1000000UL : Duration(i);
                Check(row.DurationUs == expectedDuration, "duration at " + i);
                var counts = Counts(i);
                Check(row.Counts.Length == Channels, "channel count");
                for (int c = 0; c < Channels; ++c)
                {
                    Check(row.Counts[c] == counts[c], "channel " + c + " at " + i);
                    actual[c] += row.Counts[c];
                    expected[c] += counts[c];
                }
                time += row.DurationUs;
                expectedTime += expectedDuration;
                ++i;
            }
            Check(i == rows && time == expectedTime && actual.SequenceEqual(expected), "aggregate mismatch");
        }
    }

    // Child is deliberately killed with a live writer, without Dispose or Complete.
    public static void TestProcessCrashAndResume()
    {
        string dir = DirectoryForTest();
        string path = Path.Combine(dir, "crash.aswf"), ready = Path.Combine(dir, "ready");
        try
        {
            File.WriteAllText(Path.Combine(dir, ".becq-recording-crash"), "BecqMoni synthetic crash v1");
            var psi = new ProcessStartInfo(typeof(RecordingRiskTests).Assembly.Location,
                "--recording-worker crash \"" + path + "\" \"" + ready + "\"") {
                UseShellExecute = false, CreateNoWindow = true
            };
            using (var child = Process.Start(psi))
            {
                try
                {
                    var wait = Stopwatch.StartNew();
                    while (!File.Exists(ready) && !child.HasExited && wait.ElapsedMilliseconds < 30000)
                        Thread.Sleep(20);
                    Check(File.Exists(ready), "crash worker did not become ready");
                }
                finally
                {
                    if (!child.HasExited) child.Kill();
                    Check(child.WaitForExit(10000), "crash worker did not exit");
                }
            }
            // Simulate a torn final row in addition to the process termination.
            using (var file = File.OpenWrite(path)) file.SetLength(file.Length - 13);
            using (var live = AswfReader.OpenLive(path))
                Check(live.RowCount == 260 && live.IncompleteTailBytes > 0, "torn row visibility");
            using (var w = AswfWriter.Recover(path))
            {
                Check(w.RowCount == 260 && w.NextSequence == 260, "recovery position");
                Write(w, 260, 520);
                w.Complete();
            }
            using (var w = AswfWriter.Resume(path))
            {
                Check(w.NextSequence == 520, "resume position");
                Write(w, 520, 530);
                w.Complete();
            }
            Verify(path, 530);
            // All file handles must be released after recovery and verification.
            using (File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { }
        }
        finally { RiskTests.DeleteTestDirectory(dir); }
    }

    public static void TestCorruptRowPreservesFile()
    {
        string dir = DirectoryForTest(), path = Path.Combine(dir, "bad.aswf");
        try
        {
            using (var w = AswfWriter.CreateLive(path, Channels)) { Write(w, 0, 3); w.Complete(); }
            byte[] data = File.ReadAllBytes(path);
            int header = checked(32 + (int)BitConverter.ToUInt32(data, 8) + 96);
            // Corrupt a byte in the first block's row payload, leaving its CRC unchanged.
            data[header + 32 + 76 + 45] ^= 1;
            File.WriteAllBytes(path, data);
            bool rejected = false;
            try { using (var w = AswfWriter.Recover(path)) w.Complete(); }
            catch (InvalidDataException) { rejected = true; }
            Check(rejected && data.SequenceEqual(File.ReadAllBytes(path)), "corrupt file was accepted or modified");
        }
        finally { RiskTests.DeleteTestDirectory(dir); }
    }

    public static void TestParallelSnapshotsAndCancellation()
    {
        string dir = DirectoryForTest(), path = Path.Combine(dir, "parallel.aswf");
        try
        {
            using (var writer = AswfWriter.CreateLive(path, Channels))
            {
                Write(writer, 0, 8);
                using (var cancel = new CancellationTokenSource())
                using (var started = new CountdownEvent(3))
                using (var middle = new CountdownEvent(3))
                {
                    var readers = Enumerable.Range(0, 3).Select(_ => Task.Run(() => {
                        int last = 0;
                        bool announcedStart = false, announcedMiddle = false;
                        while (true)
                        {
                            cancel.Token.ThrowIfCancellationRequested();
                            using (var r = AswfReader.OpenLive(path))
                            {
                                int n = checked((int)r.RowCount);
                                Check(n >= last && n >= 8, "snapshot went backwards");
                                var row = r.ReadRow((ulong)(n - 1));
                                Check(row.Sequence == n - 1 && row.Counts.SequenceEqual(Counts(n - 1)), "snapshot last row");
                                last = n;
                                if (!announcedStart) { announcedStart = true; started.Signal(); }
                                if (n >= 64 && !announcedMiddle) { announcedMiddle = true; middle.Signal(); }
                                if (n >= 128) return last;
                            }
                        }
                    }, cancel.Token)).ToArray();
                    try
                    {
                        Check(started.Wait(10000), "readers did not open initial snapshot");
                        Write(writer, 8, 64);
                        Check(middle.Wait(10000), "readers did not observe intermediate snapshot");
                        Write(writer, 64, 128);
                        Check(Task.WaitAll(readers, 30000), "reader timeout");
                        Check(readers.All(t => t.Result == 128), "reader did not reach final snapshot");
                    }
                    finally
                    {
                        cancel.Cancel();
                        try { Task.WaitAll(readers, 10000); } catch (AggregateException e) {
                            if (e.Flatten().InnerExceptions.Any(x => !(x is OperationCanceledException))) throw;
                        }
                    }
                }
                writer.Complete();
            }
            Verify(path, 128);
            using (File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { }
        }
        finally { RiskTests.DeleteTestDirectory(dir); }
    }

    public static void TestApplicationSumCancellation()
    {
        string dir = DirectoryForTest(), path = Path.Combine(dir, "sum.aswf");
        try
        {
            using (var w = AswfWriter.CreateLive(path, Channels)) { Write(w, 0, 20); w.Complete(); }
            using (var r = new BecquerelMonitor.AswfV7Reader(path))
            using (var cts = new CancellationTokenSource())
            {
                var result = r.Sum(0, 19, CancellationToken.None);
                Check(result.Rows == 20 && result.Seconds == 27.125, "application sum time");
                for (int c = 0; c < Channels; ++c)
                {
                    long expected = 0;
                    for (int i = 0; i < 20; ++i) expected += Counts(i)[c];
                    Check(result.Counts[c] == expected, "application sum channel " + c);
                }
                cts.Cancel();
                bool cancelled = false;
                try { r.Sum(0, 19, cts.Token); }
                catch (OperationCanceledException) { cancelled = true; }
                Check(cancelled, "application Sum ignored cancellation");
            }
            using (File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { }
        }
        finally { RiskTests.DeleteTestDirectory(dir); }
    }

    public static void TestDeviceClockStartup()
    {
        string dir = DirectoryForTest();
        string path = Path.Combine(dir, "clock.aswf");
        try
        {
            var s = new BecquerelMonitor.EnergySpectrum(1, Channels) {
                EnergyCalibration = new BecquerelMonitor.PolynomialEnergyCalibration {
                    PolynomialOrder = 1, Coefficients = new[] { 0.1, 0.5 }
                }
            };
            var recorder = new BecquerelMonitor.WaterfallRecording { FilePath = path, IntervalSeconds = 5, Enabled = true };
            Check(recorder.Prepare(new BecquerelMonitor.ResultData { EnergySpectrum = s }), "device clock prepare");
            recorder.Begin(s, BecquerelMonitor.WaterfallReference.Reset);
            s.Spectrum[1] = 4;
            s.SetDeviceLiveTime(0.5, 0);
            recorder.FirstPacket(s);
            s.Spectrum[1] = 17;
            s.SetDeviceLiveTime(5, 4);
            recorder.Tick(s);
            recorder.Stop(s);
            Check(SpinWait.SpinUntil(() => !recorder.Busy, 10000) && recorder.HasSavedRows,
                "device clock prematurely stopped");
            using (var r = AswfReader.Open(path))
            {
                var row = r.ReadAll().Single();
                Check(row.DurationUs == 4000000 && row.Counts[1] == 17, "device clock lost counts or duration");
            }
        }
        finally { RiskTests.DeleteTestDirectory(dir); }
    }

    public static void TestVcpStoppedWaterfall()
    {
        string dir = DirectoryForTest();
        try
        {
            foreach (int deadUs in new[] { 0, 14 })
            {
                string path = Path.Combine(dir, "stop" + deadUs + ".aswf");
                var s = new BecquerelMonitor.EnergySpectrum(1, Channels);
                var data = new BecquerelMonitor.ResultData { EnergySpectrum = s };
                data.DeviceConfig.InputDeviceConfig = new BecquerelMonitor.AtomSpectraDeviceConfig {
                    BaudRate = 600000, DeadTimeValue = deadUs / 1e6
                };
                var recorder = new BecquerelMonitor.WaterfallRecording { FilePath = path, IntervalSeconds = 1, Enabled = true };
                Action<int, int> frame = (second, counts) =>
                {
                    s.Spectrum[1] = counts;
                    s.ValidPulseCount = s.TotalPulseCount = counts;
                    BecquerelMonitor.MeasurementController.SetSpectrumTimes(s, second, data.DeviceConfig, false);
                };
                Check(recorder.Prepare(data), "VCP record prepare");
                recorder.Begin(s, BecquerelMonitor.WaterfallReference.FirstPacket);
                frame(119, 1000);
                recorder.FirstPacket(s);
                frame(120, 1100);
                recorder.Tick(s);
                frame(121, 1300);
                recorder.Tick(s);
                // The post-stop response has 128 additional counts at the same board second.
                frame(121, 1428);
                recorder.Tick(s);
                recorder.Stop(s);
                Check(SpinWait.SpinUntil(() => !recorder.Busy, 10000) && recorder.LastError == null,
                    "VCP final interval refused " + recorder.LastError);
                using (var r = AswfReader.Open(path))
                {
                    var rows = r.ReadAll().ToArray();
                    Check(rows.Length == 2 && rows[0].Counts[1] == 100 && rows[1].Counts[1] == 328 &&
                        rows[0].DurationUs == (ulong)(1000000 - 100 * deadUs) &&
                        rows[1].DurationUs == (ulong)(1000000 - 328 * deadUs), "VCP final interval lost counts or live time");
                }
            }
        }
        finally { RiskTests.DeleteTestDirectory(dir); }
    }

    public static void TestApplicationRecordingRecoveryAndContinuation()
    {
        string dir = DirectoryForTest();
        string original = Path.Combine(dir, "original.aswf"), interrupted = Path.Combine(dir, "interrupted.aswf");
        string recovered = Path.Combine(dir, "recovered.aswf");
        try
        {
            var spectrum = new BecquerelMonitor.EnergySpectrum(1, Channels) {
                LiveTime = 8, MeasurementTime = 10,
                EnergyCalibration = new BecquerelMonitor.PolynomialEnergyCalibration {
                    PolynomialOrder = 1, Coefficients = new[] { 0.1, 0.5 }
                }
            };
            var data = new BecquerelMonitor.ResultData { EnergySpectrum = spectrum };
            var recorder = new BecquerelMonitor.WaterfallRecording {
                FilePath = original, IntervalSeconds = 5, Enabled = true
            };
            Check(recorder.Prepare(data), "application prepare");
            recorder.Begin(spectrum, BecquerelMonitor.WaterfallReference.BoardSnapshot);
            spectrum.Spectrum[1] = 17;
            spectrum.Spectrum[7] = 4;
            spectrum.MeasurementTime = 15; spectrum.LiveTime = 12.5;
            recorder.Tick(spectrum);
            spectrum.Spectrum[1] += 3;
            spectrum.MeasurementTime = 20; spectrum.LiveTime = 17;
            recorder.Tick(spectrum);
            recorder.Stop(spectrum);
            Check(SpinWait.SpinUntil(() => !recorder.Busy, 10000) && recorder.HasSavedRows,
                "application recording did not close");
            string metadata;
            using (var r = AswfReader.Open(original))
            {
                Check(r.RowCount == 2, "application initial rows");
                metadata = r.MetadataJson;
                // Recreate the same application rows without the closing publication.
                using (var w = AswfWriter.CreateLiveV8(interrupted, Channels, metadata))
                    foreach (var row in r.ReadAll()) w.Write(row);
            }
            byte[] before = File.ReadAllBytes(interrupted);
            uint header;
            using (var r = AswfReader.OpenLive(interrupted)) header = r.HeaderChecksum;
            WaterfallRecover(interrupted, recovered, header);
            Check(before.SequenceEqual(File.ReadAllBytes(interrupted)), "application recovery changed source");
            using (var r = new BecquerelMonitor.AswfV7Reader(recovered))
            {
                var sum = r.Sum(0, 1, CancellationToken.None);
                Check(r.IsComplete && sum.Counts[1] == 20 && sum.Counts[7] == 4 &&
                    sum.Total == 24 && sum.Seconds == 9, "application recovered values");
                recorder = new BecquerelMonitor.WaterfallRecording {
                    Enabled = true, Append = true, FilePath = recovered
                };
                recorder.BindCompleted(recovered, r.Count, r.Header, 5);
            }
            Check(recorder.Prepare(data), "application resume prepare");
            recorder.Begin(spectrum, BecquerelMonitor.WaterfallReference.BoardSnapshot);
            spectrum.Spectrum[1] += 5; spectrum.Spectrum[7] += 2;
            spectrum.MeasurementTime = 25; spectrum.LiveTime = 21.5;
            recorder.Tick(spectrum);
            recorder.Stop(spectrum);
            Check(SpinWait.SpinUntil(() => !recorder.Busy, 10000) && recorder.HasSavedRows,
                "application continuation did not close");
            using (var r = new BecquerelMonitor.AswfV7Reader(recovered))
            {
                var sum = r.Sum(0, 2, CancellationToken.None);
                Check(r.IsComplete && r.Count == 3 && sum.Counts[1] == 25 && sum.Counts[7] == 6 &&
                    sum.Total == 31 && sum.Seconds == 13.5, "application continuation values");
            }
            using (File.Open(recovered, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { }
        }
        finally { RiskTests.DeleteTestDirectory(dir); }
    }

    static void WaterfallRecover(string source, string destination, uint header)
    {
        var info = new FileInfo(source);
        BecquerelMonitor.WaterfallRecording.Recover(source, destination, info.Length,
            info.LastWriteTimeUtc.Ticks, header, CancellationToken.None);
    }

    public static void TestAcceleratedDay()
    {
        if (!RiskTests.Stress) return;
        string dir = DirectoryForTest(), path = Path.Combine(dir, "day.aswf");
        try
        {
            const int rows = 86400;
            using (var w = AswfWriter.CreateLive(path, Channels))
            {
                for (int i = 0; i < 43200; ++i) w.Write(Counts(i), 1000000UL);
                w.Complete();
            }
            using (var w = AswfWriter.Resume(path))
            {
                for (int i = 43200; i < rows; ++i) w.Write(Counts(i), 1000000UL);
                w.Complete();
            }
            Verify(path, rows, true);
        }
        finally { RiskTests.DeleteTestDirectory(dir); }
    }

    public static int Worker(string[] args)
    {
        // crash <path> <ready>, or soak <path> <seconds> <interval-ms>.
        if (args.Length != 4 && args.Length != 5) throw new ArgumentException("recording worker arguments");
        string path = Path.GetFullPath(args[2]);
        string directory = Path.GetDirectoryName(path);
        if (args[1] == "crash")
        {
            string marker = Path.Combine(directory, ".becq-recording-crash");
            Check(Path.GetFileName(path) == "crash.aswf" && File.Exists(marker) &&
                File.ReadAllText(marker) == "BecqMoni synthetic crash v1" &&
                Path.GetFullPath(args[3]) == Path.Combine(directory, "ready") &&
                !File.Exists(path) && !File.Exists(args[3]), "unowned crash destination");
            using (var w = AswfWriter.CreateLive(path, Channels))
            {
                Write(w, 0, 261);
                File.WriteAllText(args[3], "ready");
                Thread.Sleep(Timeout.Infinite);
            }
            return 0;
        }
        if (args[1] != "soak" || args.Length != 5) throw new ArgumentException("unknown worker");
        int seconds = int.Parse(args[3], CultureInfo.InvariantCulture);
        int interval = int.Parse(args[4], CultureInfo.InvariantCulture);
        Check(seconds > 0 && interval > 0, "positive duration and interval required");
        string owner = Path.Combine(directory, ".becq-recording-soak");
        Check(Path.GetFileName(path) == "recording.aswf" && File.Exists(owner) &&
            File.ReadAllText(owner) == "BecqMoni synthetic recording soak v1", "unowned soak destination");
        const string metadata = "{\"kind\":\"export\",\"source\":\"native\",\"org.becqmoni.test\":\"recording-risk-soak-v1\"}";
        if (File.Exists(path))
        {
            using (var existing = AswfReader.OpenLive(path))
            {
                object tag;
                Check(existing.Channels == Channels && existing.Metadata.TryGetValue("org.becqmoni.test", out tag) &&
                    Equals(tag, "recording-risk-soak-v1"), "existing recording is not a synthetic soak");
            }
        }
        AswfWriter writer = File.Exists(path) ? AswfWriter.Recover(path) : AswfWriter.CreateLive(path, Channels, metadata);
        int count = checked((int)writer.RowCount);
        int previousRows = count;
        var timer = Stopwatch.StartNew();
        using (writer)
        {
            while (timer.Elapsed.TotalSeconds < seconds)
            {
                Write(writer, count, count + 1);
                ++count;
                Thread.Sleep(interval);
            }
            writer.Complete();
        }
        Verify(path, count);
        Console.WriteLine(string.Format(CultureInfo.InvariantCulture,
            "verified_rows={0} elapsed_seconds={1:F3} previous_rows={2}", count, timer.Elapsed.TotalSeconds, previousRows));
        return 0;
    }
}
