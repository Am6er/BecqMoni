using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Serialization;
using BecquerelMonitor;

// A REST response is indivisible: publish only a parsed, guard-approved snapshot.
static class DeviceChainRiskTests
{
    const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;
    static void Check(bool ok, string detail)
    {
        if (!ok) throw new InvalidDataException(detail);
    }
    sealed class Chain
    {
        internal readonly AtomSpectraRestGuard Guard = new AtomSpectraRestGuard();
        internal readonly EnergySpectrum Spectrum = new EnergySpectrum(1, 4);
        internal readonly ResultData Data;
        internal readonly AtomSpectraTcpDeviceController Controller = new AtomSpectraTcpDeviceController();
        internal readonly AtomSpectraRestSession Session;
        internal Chain()
        {
            Data = new ResultData { EnergySpectrum = Spectrum, DeviceConfig = new DeviceConfigInfo {
                NumberOfChannels = 4, InputDeviceConfig = new AtomSpectraDeviceConfig { DeadTimeValue = 0.125 } } };
            Data.MeasurementController = new MeasurementController(null, Data) { DeviceController = Controller };
            Session = (AtomSpectraRestSession)FormatterServices.GetUninitializedObject(typeof(AtomSpectraRestSession));
            typeof(AtomSpectraRestSession).GetField("replaced", Hidden).SetValue(Session, true);
        }
        internal AtomSpectraRestBoardSample Parse(int[] bins, int time, int epoch, double live, int lost)
        {
            string json = "{\"channels\":4,\"bins\":[" + string.Join(",", bins) +
                "],\"time\":" + time + ",\"live\":" + live.ToString(System.Globalization.CultureInfo.InvariantCulture) +
                ",\"lost\":" + lost + ",\"boot_id\":" + epoch + ",\"hist_ok\":" + bins.Sum() + "}";
            string error;
            var packet = AtomSpectraRestSpectrum.Parse(json, 4, out error);
            Check(packet != null, "parse: " + error);
            return AtomSpectraRestSpectrum.ToSample(packet, time * 1000L);
        }
        internal void Publish(AtomSpectraRestBoardSample sample)
        {
            typeof(AtomSpectraRestSession).GetField("lastProbe", Hidden).SetValue(Session, sample);
            typeof(AtomSpectraTcpDeviceController).GetMethod("TakeBoardSpectrum", Hidden)
                .Invoke(Controller, new object[] { Data, Session, 4 });
        }
        internal void AssertState(int[] bins, int time, double live, int lost)
        {
            Check(Spectrum.Spectrum.SequenceEqual(bins) && Spectrum.ValidPulseCount == bins.Sum(x => (long)x)
                && Spectrum.TotalPulseCount == bins.Sum(x => (long)x) + lost
                && Data.ResultDataStatus.ElapsedTime.TotalSeconds == time
                && Data.ResultDataStatus.TotalTime.TotalSeconds == time
                && Spectrum.EffectiveLiveTime == live, "published state differs from independent ledger");
        }
    }

    public static void TestSeededRestDocumentLedger()
    {
        var c = new Chain();
        var rng = new Random(27102);
        var bins = new[] { 5, 8, 13, 21 };
        var first = c.Parse(bins, 10, 7, 8, 2);
        c.Guard.BeginFrom(first, first.Bins, true);
        c.Publish(first);
        c.AssertState(bins, 10, 8, 2);
        for (int i = 1; i <= 40; ++i)
        {
            bins = bins.Select(x => x + rng.Next(0, 9)).ToArray();
            int time = 10 + i * 2, lost = 2 + i;
            double live = time - 2;
            var next = c.Parse(bins, time, 7, live, lost);
            Check(c.Guard.Check(next) == AtomSpectraRestUpdate.Apply, "growth rejected " + i);
            c.Publish(next);
            c.AssertState(bins, time, live, lost);
            // Cached duplicate must replace, never add to the document.
            Check(c.Guard.Check(next) == AtomSpectraRestUpdate.Apply, "duplicate rejected " + i);
            c.Publish(next);
            c.AssertState(bins, time, live, lost);
        }
    }

    public static void TestBrokenRestResponsePreservesDocument()
    {
        var c = new Chain();
        int[] bins = { 4, 9, 2, 7 };
        var first = c.Parse(bins, 12, 3, 10, 1);
        c.Guard.BeginFrom(first, first.Bins, true);
        c.Publish(first);
        foreach (string json in new[] {
            "{\"channels\":4,\"time\":13,\"bins\":[5,9",
            "{\"channels\":4,\"time\":13,\"bins\":[5,9,-1,7]}",
            "{\"channels\":4,\"time\":13,\"bins\":[5,9,2]}",
            "{\"channels\":4,\"bins\":[5,9,2,7]}" })
        {
            string error;
            var packet = AtomSpectraRestSpectrum.Parse(json, 4, out error);
            Check(packet == null && !string.IsNullOrEmpty(error), "broken response accepted");
            c.AssertState(bins, 12, 10, 1);
        }
        int[] recovered = { 5, 10, 2, 8 };
        var next = c.Parse(recovered, 14, 3, 12, 2);
        Check(c.Guard.Check(next) == AtomSpectraRestUpdate.Apply, "recovery rejected");
        c.Publish(next);
        c.AssertState(recovered, 14, 12, 2);
    }

    public static void TestRestChannelRollbackKeepsLastDocument()
    {
        var c = new Chain();
        int[] bins = { 20, 10, 3, 7 };
        var first = c.Parse(bins, 20, 1, 18, 3);
        c.Guard.BeginFrom(first, first.Bins, true);
        c.Publish(first);
        var replacement = c.Parse(new[] { 19, 40, 4, 9 }, 22, 1, 20, 4);
        Check(c.Guard.Check(replacement) == AtomSpectraRestUpdate.Decreased, "channel rollback accepted");
        c.AssertState(bins, 20, 18, 3);
        Check(c.Guard.Check(c.Parse(new[] { 21, 41, 5, 10 }, 23, 1, 21, 5))
            == AtomSpectraRestUpdate.Decreased, "trip did not latch");
        c.AssertState(bins, 20, 18, 3);
    }

    public static void TestRestEpochChangeAndNewDocument()
    {
        var c = new Chain();
        int[] old = { 12, 3, 8, 5 };
        var first = c.Parse(old, 15, 11, 13, 2);
        c.Guard.BeginFrom(first, first.Bins, true);
        c.Publish(first);
        // Even a new boot with larger counters is a different measurement.
        var newBoot = c.Parse(new[] { 20, 6, 9, 8 }, 18, 12, 16, 3);
        Check(c.Guard.Check(newBoot) == AtomSpectraRestUpdate.Decreased && c.Guard.EpochChanges == 1,
            "new boot accepted into old document");
        c.AssertState(old, 15, 13, 2);
        var nextDocument = new Chain();
        nextDocument.Guard.BeginFrom(newBoot, newBoot.Bins, true);
        nextDocument.Publish(newBoot);
        nextDocument.AssertState(new[] { 20, 6, 9, 8 }, 18, 16, 3);
        c.AssertState(old, 15, 13, 2);
    }

    public static void TestRestOwnResetRejectsCachedSnapshot()
    {
        var c = new Chain();
        int[] old = { 20, 10, 3, 7 };
        var first = c.Parse(old, 20, 4, 18, 3);
        c.Guard.BeginFrom(first, first.Bins, true);
        Check(c.Guard.Check(first) == AtomSpectraRestUpdate.Apply, "initial poll");
        c.Publish(first);
        c.Guard.ExpectOwnReset(20000);
        c.Guard.ConfirmOwnReset(20, 40);
        Check(c.Guard.Check(first) == AtomSpectraRestUpdate.Stale, "cached pre-reset data accepted");
        c.AssertState(old, 20, 18, 3);
        int[] fresh = { 1, 0, 2, 1 };
        var next = c.Parse(fresh, 2, 5, 1, 0);
        Check(c.Guard.Check(next) == AtomSpectraRestUpdate.Apply, "confirmed reset rejected");
        c.Publish(next);
        c.AssertState(fresh, 2, 1, 0);
    }

    public static void TestRestCancelledResetDoesNotPermitRollback()
    {
        var c = new Chain();
        int[] old = { 8, 6, 4, 2 };
        var first = c.Parse(old, 10, 2, 9, 1);
        c.Guard.BeginFrom(first, first.Bins, true);
        c.Publish(first);
        c.Guard.ExpectOwnReset(10000);
        c.Guard.CancelOwnReset();
        var unexpected = c.Parse(new[] { 1, 1, 0, 0 }, 1, 3, 1, 0);
        Check(c.Guard.Check(unexpected) == AtomSpectraRestUpdate.Decreased, "cancelled reset authorized new acquisition");
        c.AssertState(old, 10, 9, 1);
    }
}
