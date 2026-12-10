using System;
using System.Collections.Generic;
using System.Globalization;
using BecquerelMonitor;

static class FsaClosureScales
{
    public static bool TryParse(string argument, List<double> scales)
    {
        foreach (string value in argument.Split(','))
        {
            if (!double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double scale)
                || !(scale > 0.0) || double.IsInfinity(scale))
            {
                Console.Error.WriteLine("--scale требует конечные положительные множители: " + value);
                return false;
            }
            scales.Add(scale);
        }
        return true;
    }

    public static bool ValidateTimes(EnergySpectrum spectrum, double scale)
    {
        double realTime = Math.Round(spectrum.MeasurementTime * scale);
        double liveTime = spectrum.EffectiveLiveTime * scale;
        if (realTime >= 0.0 && realTime <= int.MaxValue && liveTime > 0.0 && !double.IsInfinity(liveTime))
            return true;

        Console.Error.WriteLine(string.Format(CultureInfo.InvariantCulture,
            "--scale={0:R} даёт недопустимое время копии (полное {1:R} с, живое {2:R} с)", scale, realTime, liveTime));
        return false;
    }

    public static EnergySpectrum CreateCopy(EnergySpectrum source, double[] truth, double scale, bool exact, Random rng)
    {
        int channels = source.NumberOfChannels;
        int[] counts = new int[channels];
        long total = 0;
        for (int channel = 0; channel < channels; channel++)
        {
            double expected = Math.Max(truth[channel] * scale, 0.0);
            double count = exact ? Math.Round(expected) : Poisson(expected, rng);
            if (!(count >= 0.0 && count <= int.MaxValue))
            {
                Console.Error.WriteLine(string.Format(CultureInfo.InvariantCulture,
                    "--scale={0:R}: канал {1} содержит {2:R} отсчётов, допустимо от 0 до {3}",
                    scale, channel, count, int.MaxValue));
                return null;
            }
            counts[channel] = (int)count;
            total += counts[channel];
        }

        return new EnergySpectrum
        {
            NumberOfChannels = channels,
            Spectrum = counts,
            EnergyCalibration = source.EnergyCalibration,
            TotalPulseCount = total,
            ValidPulseCount = total,
            MeasurementTime = source.MeasurementTime,
            ChannelPitch = source.ChannelPitch
        };
    }

    // До 50 используем алгоритм Кнута, выше — нормальное приближение.
    static double Poisson(double mean, Random rng)
    {
        if (mean == 0.0 || double.IsNaN(mean) || double.IsInfinity(mean)) return mean;
        if (mean > 50.0)
        {
            double u1 = 1.0 - rng.NextDouble(), u2 = rng.NextDouble();
            double g = Math.Sqrt(-2.0 * Math.Log(u1)) * Math.Cos(2.0 * Math.PI * u2);
            double value = mean + Math.Sqrt(mean) * g;
            return value <= 0.0 ? 0.0 : Math.Floor(value + 0.5);
        }

        double target = -mean, sum = 0.0;
        int count = 0;
        while (true)
        {
            double u = rng.NextDouble();
            if (u <= 0.0) u = double.Epsilon;
            sum += Math.Log(u);
            if (sum <= target) return count;
            count++;
        }
    }

    public static EnergySpectrum DecimateSpectrum(EnergySpectrum s, int k, string what)
    {
        var cal = s.EnergyCalibration as PolynomialEnergyCalibration;
        if (cal == null) throw new InvalidOperationException("--decimate: нужна PolynomialEnergyCalibration у " + what);
        int n = s.NumberOfChannels, m = n / k;
        // E'(x) = E(k·x + h), h = (k−1)/2: коэффициенты композиции полинома (бином Ньютона) — точно для любого порядка
        double h = 0.5 * (k - 1);
        double[] c = cal.Coefficients;
        double[] d = new double[c.Length];
        for (int i = 0; i < c.Length; i++)
        {
            // c_i·(k·x + h)^i = c_i·Σ_j C(i,j)·k^j·x^j·h^(i−j)
            for (int j = 0; j <= i; j++)
            {
                double binom = 1.0; for (int t = 0; t < j; t++) binom = binom * (i - t) / (t + 1);
                d[j] += c[i] * binom * Math.Pow(k, j) * Math.Pow(h, i - j);
            }
        }
        var target = new PolynomialEnergyCalibration(cal);
        target.Coefficients = d;
        target.CheckCalibration(m);
        int[] counts = new int[m];
        long tot = 0, sumOld = 0;
        for (int i = 0; i < m; i++)
        {
            long sum = 0;
            for (int t = 0; t < k; t++) sum += s.Spectrum[k * i + t];
            if (sum > int.MaxValue || sum < int.MinValue)
                throw new OverflowException(string.Format(CultureInfo.InvariantCulture,
                    "{0}: канал {1} содержит {2} отсчётов после укрупнения", what, i, sum));
            counts[i] = (int)sum;
            tot += sum;
        }
        for (int i = 0; i < n; i++) sumOld += s.Spectrum[i];
        Console.WriteLine("{0} укрупнён точно ×{1}: каналов {2} → {3}, сумма {4} → {5}; E'(0) {6} = E({7}) {8}; E'(10) {9} = E({10}) {11} кэВ", what, k, n, m, sumOld, tot,
                          target.ChannelToEnergy(0).ToString("F3", CultureInfo.InvariantCulture), h.ToString("F1", CultureInfo.InvariantCulture), cal.ChannelToEnergy(h).ToString("F3", CultureInfo.InvariantCulture),
                          target.ChannelToEnergy(10).ToString("F3", CultureInfo.InvariantCulture), (10.0 * k + h).ToString("F1", CultureInfo.InvariantCulture), cal.ChannelToEnergy(10.0 * k + h).ToString("F3", CultureInfo.InvariantCulture));
        return new EnergySpectrum
        {
            NumberOfChannels = m, Spectrum = counts, EnergyCalibration = target, TotalPulseCount = tot, ValidPulseCount = tot,
            MeasurementTime = s.MeasurementTime, LiveTime = s.LiveTime, ChannelPitch = s.ChannelPitch * k
        };
    }
}
