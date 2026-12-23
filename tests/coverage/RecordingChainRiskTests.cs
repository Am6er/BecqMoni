using System;
using System.Collections.Concurrent;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using BecquerelMonitor;
using AswfReader = Aswf.AswfReader;

static class RecordingChainRiskTests
{
    const BindingFlags Flags = BindingFlags.Instance | BindingFlags.NonPublic;

    static void Check(bool ok, string detail)
    {
        if (!ok) throw new InvalidDataException(detail);
    }

    static void WithRecorder(Action<WaterfallRecording, EnergySpectrum, string> action)
    {
        string dir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "record-chain-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        string path = Path.Combine(dir, "record.aswf");
        var spectrum = new EnergySpectrum(1, 4) {
            EnergyCalibration = new PolynomialEnergyCalibration { PolynomialOrder = 1, Coefficients = new[] { 0.1, 0.5 } },
            MeasurementTime = 10, LiveTime = 8, Spectrum = new[] { 4, 8, 2, 0 }
        };
        var recorder = new WaterfallRecording { FilePath = path, IntervalSeconds = 5, Enabled = true };
        var probe = AppUi.Probe;
        try
        {
            AppUi.Probe = (kind, message, caption) => false;
            Check(recorder.Prepare(new ResultData { EnergySpectrum = spectrum }), "record preparation");
            recorder.Begin(spectrum, WaterfallReference.BoardSnapshot);
            action(recorder, spectrum, path);
        }
        finally
        {
            try
            {
                if (recorder.Busy) recorder.Stop(spectrum);
                Check(SpinWait.SpinUntil(() => !recorder.Busy, 10000), "record writer did not close");
                RiskTests.DeleteTestDirectory(dir);
            }
            finally { AppUi.Probe = probe; }
        }
    }

    static void Tick(WaterfallRecording r, EnergySpectrum s, double real, double live, params int[] bins)
    {
        s.MeasurementTime = real;
        s.LiveTime = live;
        Array.Copy(bins, s.Spectrum, bins.Length);
        r.Tick(s);
    }

    static void Finish(WaterfallRecording r, EnergySpectrum s)
    {
        r.Stop(s);
        Check(SpinWait.SpinUntil(() => !r.Busy, 10000) && r.HasSavedRows,
            "record did not finish: " + r.LastError);
    }

    public static void TestIrregularIntervalsBalance()
    {
        WithRecorder((r, s, path) => {
            Tick(r, s, 11.25, 8.5, 5, 8, 4, 0);
            Tick(r, s, 16.25, 12.125, 9, 10, 5, 3);
            Tick(r, s, 22.5, 17, 12, 14, 8, 4);
            s.MeasurementTime = 23; s.LiveTime = 17.25;
            s.Spectrum = new[] { 13, 16, 8, 7 };
            Finish(r, s);
            using (var reader = AswfReader.Open(path))
            {
                var rows = reader.ReadAll().ToArray();
                Check(rows.Length == 3 && rows[0].DurationUs == 4125000 &&
                    rows[1].DurationUs == 4875000 && rows[2].DurationUs == 250000,
                    "irregular interval durations");
                uint[][] expected = { new uint[] { 5, 2, 3, 3 }, new uint[] { 3, 4, 3, 1 }, new uint[] { 1, 2, 0, 3 } };
                for (int i = 0; i < rows.Length; i++)
                    Check(rows[i].Counts.SequenceEqual(expected[i]), "irregular row channel balance");
                for (int c = 0; c < 4; c++)
                    Check(rows.Sum(row => (long)row.Counts[c]) == s.Spectrum[c] - new[] { 4, 8, 2, 0 }[c],
                        "irregular total channel balance " + c);
                Check(rows.Sum(row => (long)row.DurationUs) == 9250000, "irregular total exposure");
            }
        });
    }

    public static void TestFractionalDurationNoDrift()
    {
        WithRecorder((r, s, path) => {
            Tick(r, s, 15, 12.1234564, 5, 8, 2, 0);
            Tick(r, s, 20, 16.2469128, 6, 8, 2, 0);
            Tick(r, s, 25, 20.3703692, 7, 8, 2, 0);
            Finish(r, s);
            using (var reader = AswfReader.Open(path))
            {
                var rows = reader.ReadAll().ToArray();
                Check(rows.Select(row => row.DurationUs).SequenceEqual(new ulong[] { 4123456, 4123457, 4123456 }),
                    "fractional cumulative rounding");
                Check(rows.Sum(row => (long)row.DurationUs) == 12370369, "fractional total drift");
            }
        });
    }

    public static void TestClockRollbackStopsRecording()
    {
        WithRecorder((r, s, path) => {
            Tick(r, s, 15, 12, 6, 8, 2, 0);
            Tick(r, s, 16, 11, 7, 8, 2, 0);
            Check(!r.Enabled && r.LastError == WaterfallText.Get("RecordClock"), "clock rollback not rejected");
            Check(SpinWait.SpinUntil(() => !r.Busy, 10000), "clock rollback did not close");
            using (var reader = AswfReader.Open(path))
                Check(reader.ReadAll().Single().DurationUs == 4000000, "clock rollback changed saved duration");
        });
    }

    public static void TestChangedScaleStopsRecording()
    {
        WithRecorder((r, s, path) => {
            Tick(r, s, 15, 12, 6, 8, 2, 0);
            s.EnergyCalibration = new PolynomialEnergyCalibration { PolynomialOrder = 1, Coefficients = new[] { 0.2, 0.5 } };
            Tick(r, s, 20, 16, 7, 8, 2, 0);
            Check(!r.Enabled && r.LastError == WaterfallText.Get("RecordScaleChanged"), "changed scale not rejected");
            Check(SpinWait.SpinUntil(() => !r.Busy, 10000), "scale change did not close");
            using (var reader = AswfReader.Open(path))
                Check(reader.ReadAll().Single().Counts[0] == 2, "changed scale published");
        });
    }

    // Capture alone leaves its baseline intact. Tick ends recording on this error.
    public static void TestFullQueueRefusesWithoutLosingRetry()
    {
        WithRecorder((r, s, path) => {
            Tick(r, s, 15, 12, 6, 8, 2, 0);
            Check(SpinWait.SpinUntil(() => r.Rows == 1, 10000), "first row not written");
            var field = typeof(WaterfallRecording).GetField("queue", Flags);
            object original = field.GetValue(r);
            Type queueType = original.GetType();
            object full = Activator.CreateInstance(queueType, new object[] { 1 });
            Type sampleType = queueType.GetGenericArguments()[0];
            object item = Activator.CreateInstance(sampleType, true);
            queueType.GetMethod("Add", new[] { sampleType }).Invoke(full, new[] { item });
            s.MeasurementTime = 20; s.LiveTime = 16; s.Spectrum[1] = 10;
            try
            {
                // Drain is already consuming the original queue. Exercise Capture
                // against a full bounded queue without blocking that writer.
                field.SetValue(r, full);
                bool refused = false;
                try { typeof(WaterfallRecording).GetMethod("Capture", Flags).Invoke(r, new object[] { s, false }); }
                catch (TargetInvocationException ex) {
                    refused = ex.InnerException is InvalidDataException &&
                        ex.InnerException.Message == WaterfallText.Get("RecordQueue");
                }
                Check(refused, "full queue accepted snapshot");
            }
            finally { field.SetValue(r, original); ((IDisposable)full).Dispose(); }
            r.Tick(s);
            Finish(r, s);
            using (var reader = AswfReader.Open(path))
            {
                var rows = reader.ReadAll().ToArray();
                Check(rows.Length == 2 && rows[1].Counts.SequenceEqual(new uint[] { 0, 2, 0, 0 }) &&
                    rows[1].DurationUs == 4000000, "queue retry lost or duplicated row");
            }
        });
    }

    public static void TestFullQueueStopsRecordingWithoutPublishing()
    {
        WithRecorder((r, s, path) => {
            Tick(r, s, 15, 12, 6, 8, 2, 0);
            Check(SpinWait.SpinUntil(() => r.Rows == 1, 10000), "first row not written");
            var field = typeof(WaterfallRecording).GetField("queue", Flags);
            object original = field.GetValue(r);
            Type queueType = original.GetType();
            object full = Activator.CreateInstance(queueType, new object[] { 1 });
            Type sampleType = queueType.GetGenericArguments()[0];
            queueType.GetMethod("Add", new[] { sampleType }).Invoke(full,
                new[] { Activator.CreateInstance(sampleType, true) });
            var completeOriginal = queueType.GetMethod("CompleteAdding");
            try
            {
                field.SetValue(r, full);
                Tick(r, s, 20, 16, 8, 8, 2, 0);
                Check(!r.Enabled && r.LastError == WaterfallText.Get("RecordQueue"), "full queue did not stop");
            }
            finally
            {
                if (r.Enabled)
                {
                    field.SetValue(r, original);
                    r.Stop(s);
                }
                else completeOriginal.Invoke(original, null);
                Check(SpinWait.SpinUntil(() => !r.Busy, 10000), "full queue writer did not close");
                ((IDisposable)original).Dispose();
            }
            using (var reader = AswfReader.Open(path))
            {
                var rows = reader.ReadAll().ToArray();
                Check(rows.Length == 1 && rows[0].DurationUs == 4000000 &&
                    rows[0].Counts.SequenceEqual(new uint[] { 2, 0, 0, 0 }), "full queue published partial row");
            }
        });
    }
    public static void TestSnapshotBeforeClear()
    {
        WithRecorder((r, s, path) => {
            s.MeasurementTime = 13; s.LiveTime = 10.5; s.Spectrum[1] = 11;
            var before = r.SnapshotBeforeClear(s);
            Check(before != null && !ReferenceEquals(before.Spectrum, s.Spectrum), "clear snapshot shared bins");
            s.Initialize();
            s.EnergyCalibration = null;
            r.Stop(before);
            Check(SpinWait.SpinUntil(() => !r.Busy, 10000) && r.HasSavedRows, "clear stop did not finish");
            using (var reader = AswfReader.Open(path))
            {
                var row = reader.ReadAll().Single();
                Check(row.DurationUs == 2500000 && row.Counts.SequenceEqual(new uint[] { 0, 3, 0, 0 }),
                    "clear lost final partial interval");
            }
        });
    }
}
