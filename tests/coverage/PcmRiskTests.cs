using System;
using System.IO;
using System.Linq;
using BecquerelMonitor;
using WinMM;

static class PcmRiskTests
{
    static void Check(bool ok, string detail)
    {
        if (!ok) throw new InvalidDataException(detail);
    }

    sealed class Capture : PulseDetector
    {
        internal double[] Samples;
        public override void DetectPulse(double[] samples) { Samples = samples; }
    }

    static WaveFormat Format(int bits) => new WaveFormat {
        FormatTag = WaveFormatTag.Pcm, BitsPerSample = (short)bits, Channels = 1, SamplesPerSecond = 48000
    };

    static byte[] Pcm(int bits, params int[] signed)
    {
        // Windows PCM stores the low bytes of the signed integer least significant first.
        return signed.SelectMany(x => BitConverter.GetBytes(x).Take(bits / 8)).ToArray();
    }

    public static void TestSignedPcmExtrema()
    {
        foreach (int bits in new[] { 16, 24, 32 })
        foreach (bool negative in new[] { false, true })
        {
            long full = 1L << (bits - 1);
            int[] codes = { (int)-full, -257, -1, 0, 1, 257, (int)(full - 1) };
            var detector = new Capture();
            detector.Initialize(new AudioInputDeviceConfig { NegativePolarity = negative }, Format(bits), 0);
            detector.ProcessWaveData(Pcm(bits, codes));
            // All ADC denominators are powers of two. Even the largest numerator
            // times 100 has fewer than 53 significant bits.
            Check(detector.Samples.SequenceEqual(codes.Select(x => x * (negative ? -100.0 : 100.0) / full)),
                "PCM sign extension or gain " + bits);
        }
    }

    static CorrelativePulseDetector Create(int bits, bool negative)
    {
        var config = new AudioInputDeviceConfig { NegativePolarity = negative };
        var shape = (PRAHomageMethodConfig)config.PulseDetectionMethodConfig;
        shape.PulseShapeSize = 3;
        shape.PeakIndex = 1;
        shape.PulseShape = new double[] { 0, 1, 0 };
        shape.LowerThreshold = 10;
        shape.UpperThreshold = 75;
        shape.PulseThreshold = 0.9;
        var d = new CorrelativePulseDetector { Pulses = new PulseCollection(), EnergySpectrum = new EnergySpectrum(1, 100) };
        d.Initialize(config, Format(bits), 0);
        return d;
    }

    public static void TestPcmPartitionsAndPolarity()
    {
        const int seed = 271063;
        foreach (int bits in new[] { 16, 24, 32 })
        foreach (int sign in new[] { -1, 1 })
        {
            var rng = new Random(seed);
            var detector = Create(bits, sign == -1);
            int quarter = sign * (1 << (bits - 3));
            // One filtered small pulse, two accepted events, one clipped by the upper threshold.
            var input = Enumerable.Repeat(new[] { 0, quarter / 4, 0, 0, quarter, 0, 0, 2 * quarter, 0, 0, 3 * quarter, 0, 0 }, 64)
                .SelectMany(row => row).ToArray();
            for (int i = 0; i < input.Length;)
            {
                int n = Math.Min(input.Length - i, rng.Next(1, 19));
                detector.ProcessWaveData(Pcm(bits, input.Skip(i).Take(n).ToArray()));
                i += n;
            }
            var sp = detector.EnergySpectrum;
            Check(sp.Spectrum[25] == 64 && sp.Spectrum[50] == 64 && sp.Spectrum.Sum() == 128 &&
                sp.TotalPulseCount == 192 && sp.ValidPulseCount == 128 && detector.TimeInSamples == input.Length &&
                detector.Pulses.Pulses.Count == 128, "PCM event ledger seed " + seed + " bits " + bits);
        }
    }

    public static void TestPileUpAndBaseline()
    {
        // Pearson's correlation rejects a flat-topped pair. After at least one
        // valley both narrow peaks have a complete three-sample template.
        for (int distance = 1; distance <= 10; distance++)
        foreach (double baseline in new[] { 0.0, 2.0, 4.0 })
        {
            var detector = Create(16, false);
            var input = Enumerable.Repeat(baseline, distance + 7).ToArray();
            input[2] += 20;
            input[2 + distance] += 20;
            detector.DetectPulse(input);
            var sp = detector.EnergySpectrum;
            int accepted = distance == 1 ? 0 : 2;
            Check(sp.TotalPulseCount == (distance == 1 ? 1 : 2) && sp.ValidPulseCount == accepted &&
                sp.Spectrum[20 + (int)baseline] == accepted && detector.Pulses.Pulses.Count == accepted,
                "pile-up separation " + distance);
        }
    }

    public static void TestClearWhileTriggered()
    {
        var d = Create(16, false);
        var input = new AudioInputDeviceController { PulseDetector = d };
        var data = new ResultData { EnergySpectrum = d.EnergySpectrum, PulseCollection = d.Pulses };
        for (int i = 0; i < 32; i++)
        {
            d.DetectPulse(new double[] { 0, 60, 0 });
            input.ClearAudioSpectrum(data);
            d.DetectPulse(new double[] { 0, 0, 0, 25, 0, 0 });
            Check(d.TimeInSamples == 6 && d.EnergySpectrum.TotalPulseCount == 1 && d.Pulses.Pulses.Count == 1 &&
                d.EnergySpectrum.Spectrum[25] == 1 && d.EnergySpectrum.Spectrum[60] == 0,
                "unfinished trigger survived reset");
        }
    }
}
