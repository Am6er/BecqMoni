using System;
using System.IO;
using System.Linq;
using System.Reflection;
using BecquerelMonitor;
using BecquerelMonitor.EfficiencyMaker;
using BecquerelMonitor.FullSpectrumAnalysis;
using BecquerelMonitor.Utils;

static class EfficiencyChainRiskTests
{
    static void Check(bool ok, string detail)
    {
        if (!ok) throw new InvalidOperationException(detail);
    }
    static void Near(double expected, double actual, double tolerance, string detail)
    {
        Check(!double.IsNaN(actual) && Math.Abs(expected - actual) <= tolerance,
            detail + " expected " + expected + " actual " + actual);
    }
    static ROIEfficiencyData Point(double e, double v, double err)
    {
        return new ROIEfficiencyData { Energy = e, Efficiency = v, ErrorPercent = err };
    }
    static EfficiencyConfigData Curve(params ROIEfficiencyData[] p)
    {
        return new EfficiencyConfigData { Curve = p.ToList() };
    }
    static ResponseMatrix Matrix(GeometryModel geometry, float value)
    {
        var channels = new float[EfficiencySimulator.ResponseChannelCount][][];
        for (int c = 0; c < channels.Length; c++)
            channels[c] = new[] { new float[5], new float[9] };
        channels[0][0][2] = value;
        channels[0][1][4] = value;
        var options = new ResponseMatrixOptions();
        var m = new ResponseMatrix { Energies = new[] { 4.0, 8.0 }, BinKev = 1,
            ChannelRows = channels, Options = options, Normalization = ResponseMatrix.NormalizationOf(geometry),
            Stamp = ResponseMatrix.ComputeStamp(geometry, options), TransferByChannel = true };
        m.RebuildTotals();
        return m;
    }
    static GeometryModel Geometry()
    {
        return new GeometryModel { SourceType = GeometrySourceType.Point, PointDistance = 100,
            CrystalHeight = 30, CrystalDiameter = 30 };
    }

    public static void TestDisjointCurvesAndStrictEdges()
    {
        var a = FsaEfficiency.FromConfig(Curve(Point(100, 0.16, 2), Point(400, 0.04, 8)));
        var b = FsaEfficiency.FromConfig(Curve(Point(50, 0.02, 3), Point(200, 0.32, 7)));
        double v, err;
        Check(a.TryEval(200, out v, out err), "A midpoint missing");
        Near(0.08, v, 1e-14, "A midpoint");
        Near(5, err, 1e-12, "A error");
        Check(b.TryEval(100, out v, out err), "B midpoint missing");
        Near(0.08, v, 1e-14, "B midpoint");
        Near(5, err, 1e-12, "B error");
        Check(!a.TryEval(50, out v, out err) && !b.TryEval(400, out v, out err),
            "different curve ranges merged");
        Check(a.TryEval(100, out v, out err) && a.TryEval(400, out v, out err), "closed endpoints");
        Near(0.04, a.Eval(800), 1e-14, "soft edge");
    }

    public static void TestInvalidCurveAndNormalization()
    {
        string refusal;
        var invalid = Curve(Point(10, double.NaN, 1), Point(20, -1, 1), Point(30, 0.3, 1), Point(30, 0.4, 2));
        Check(FsaEfficiency.FromConfig(invalid, out refusal) == null, "one distinct valid node accepted");
        var above = Curve(Point(100, 2, 1), Point(200, 3, 2));
        Check(FsaEfficiency.FromConfig(above, out refusal) == null && !string.IsNullOrEmpty(refusal),
            "fraction above unity accepted");
        above.ComputeStamp = "norm=fluence";
        var fluence = FsaEfficiency.FromConfig(above, out refusal);
        Check(fluence != null && fluence.IsPerUnitFluence, "fluence normalization lost");
        double v, err;
        Check(fluence.TryEval(100, out v, out err), "fluence endpoint");
        Near(2, v, 1e-12, "fluence area");
        var coeff = BecquerelCoefficient.ForLine(100, 50, above);
        Check(!coeff.Ok, "fluence treated as activity efficiency");
    }

    public static void TestMatrixFileRoundTripAndDamage()
    {
        string dir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "eff-chain-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string path = Path.Combine(dir, "response.bqrm");
            var geometry = Geometry();
            var m = Matrix(geometry, 0.375f);
            m.Save(path);
            MatrixRefusal refusal;
            int format;
            var loaded = ResponseMatrix.Load(path, out refusal, out format);
            Check(loaded != null && refusal == MatrixRefusal.None && loaded.BodyFingerprintMatches
                && loaded.IsValidFor(geometry), "clean matrix rejected");
            var row = loaded.Evaluate(6, 12);
            Near(0.375, row.Sum(), 1e-12, "roundtrip area");
            Near(0.375, row[3], 1e-12, "roundtrip position");
            byte[] bytes = File.ReadAllBytes(path);
            byte[] needle = BitConverter.GetBytes(0.375f);
            int index = -1;
            for (int i = 0; i <= bytes.Length - 4; i++)
                if (bytes[i] == needle[0] && bytes[i+1] == needle[1] && bytes[i+2] == needle[2] && bytes[i+3] == needle[3])
                { index = i; break; }
            Check(index >= 0, "missing response payload");
            bytes[index] ^= 1;
            using (var stream = new MemoryStream(bytes))
            {
                var changed = ResponseMatrix.Load(stream, out refusal, out format);
                Check(changed != null && !changed.BodyFingerprintMatches, "altered body fingerprint accepted");
            }
            using (var stream = new MemoryStream(bytes.Take(bytes.Length / 2).ToArray()))
            {
                var truncated = ResponseMatrix.Load(stream, out refusal, out format);
                Check(truncated == null && refusal == MatrixRefusal.Unreadable, "truncated matrix accepted");
            }
        }
        finally { RiskTests.DeleteTestDirectory(dir); }
    }

    public static void TestGeometryAndOptionsStamp()
    {
        var geometry = Geometry();
        var m = Matrix(geometry, 0.5f);
        Check(m.IsValidFor(geometry), "matching geometry refused");
        geometry.PointDistance = 120;
        Check(!m.IsValidFor(geometry), "distance not in stamp");
        geometry.PointDistance = 100;
        geometry.CrystalDiameter = 40;
        Check(!m.IsValidFor(geometry), "crystal not in stamp");
        geometry.CrystalDiameter = 30;
        Check(m.IsValidFor(geometry), "restored geometry refused");
        m.Normalization = ResponseMatrixNormalization.PerUnitFluence;
        Check(!m.IsValidFor(geometry), "wrong normalization accepted");
    }

    public static void TestBindingReplacementAndTransferCache()
    {
        var geometry = Geometry();
        var first = Matrix(geometry, 0.25f);
        var second = Matrix(geometry, 0.75f);
        var analyzer = new FsaAnalyzer();
        var method = typeof(FsaAnalyzer).GetMethod("SumTransfer", BindingFlags.Instance | BindingFlags.NonPublic);
        FsaMatrixBinding.Bind(analyzer, geometry, first);
        var a = (ResponseMatrix.TransferCache)method.Invoke(analyzer, new object[] { analyzer.ResponseMatrix });
        var before = new double[12];
        a.AccumulateChannel(before, 6, 2, 0);
        var repeat = new double[12];
        a.AccumulateChannel(repeat, 6, 2, 0);
        Check(before.SequenceEqual(repeat) && a.Hits > 0, "cached response differs");
        Near(0.5, before.Sum(), 1e-12, "first matrix area");
        FsaMatrixBinding.Bind(analyzer, geometry, second);
        var b = (ResponseMatrix.TransferCache)method.Invoke(analyzer, new object[] { analyzer.ResponseMatrix });
        Check(!object.ReferenceEquals(a, b) && b.Serves(second) && !b.Serves(first), "stale matrix cache");
        var after = new double[12];
        b.AccumulateChannel(after, 6, 2, 0);
        Near(1.5, after.Sum(), 1e-12, "replacement matrix area");
        Near(0.5, before.Sum(), 1e-12, "previous result changed");
    }

    public static void TestResponseWeightedSuperposition()
    {
        var m = Matrix(Geometry(), 0.5f);
        var low = m.Evaluate(4, 12);
        var high = m.Evaluate(8, 12);
        var combined = new double[12];
        m.Accumulate(combined, 4, 3);
        m.Accumulate(combined, 8, 2);
        for (int i = 0; i < combined.Length; i++)
            Near(3 * low[i] + 2 * high[i], combined[i], 1e-12, "weighted bin " + i);
        Near(2.5, combined.Sum(), 1e-12, "weighted area");
    }

    public static void TestEnergyEightResponseAndTransfer()
    {
        // A fractional incident energy must preserve area and its centroid.
        var m = Matrix(Geometry(), 0.75f);
        var row = m.Evaluate(6.5, 12);
        Near(0.75, row.Sum(), 1e-12, "E8 area");
        Near(3.25, row.Select((v, i) => v * i).Sum() / row.Sum(), 1e-12, "E8 centroid");
        Near(0.234375, row[3], 1e-12, "E8 fractional bin");
        // Check the common stretch path separately. Both nodes put all energy
        // at half the incident energy, so bins 3 and 4 carry 75% and 25%.
        m.TransferByChannel = false;
        var stretched = m.Evaluate(6.5, 12);
        Near(0.5625, stretched[3], 1e-12, "common stretch bin");
        Near(0.1875, stretched[4], 1e-12, "common stretch neighbour");
        m.TransferByChannel = true;
        var direct = new double[12];
        var cache = new ResponseMatrix.TransferCache(m);
        m.AccumulateChannel(direct, 6.5, 2, 0);
        var cached = new double[12];
        cache.AccumulateChannel(cached, 6.5, 2, 0);
        for (int i = 0; i < direct.Length; i++) Near(direct[i], cached[i], 1e-12, "E8 cached bin " + i);
    }
}
