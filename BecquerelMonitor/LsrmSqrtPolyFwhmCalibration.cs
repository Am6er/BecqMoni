using System;
using System.Globalization;
using System.Collections.Generic;
using System.Xml.Serialization;

namespace BecquerelMonitor
{
    public class LsrmSqrtPolyFwhmCalibration : FwhmCalibration
    {
        private double[] coefficients;
        private double[] energyCoefficients;
        private int channels;
        private List<CalibrationPeak> peaks;

        private int peakType;
        private double expGaussExpLeftTail;
        private double expGaussExpRightTail;
        private double voigtSigma;
        private double voigtGamma;
        private double gaussianChi2Total;
        private double expGaussExpChi2Total;
        private double voigtChi2Total;
        private double chi2pNdp;

        public LsrmSqrtPolyFwhmCalibration()
        {
            coefficients = new double[7];
            energyCoefficients = new double[] { 0.0, 1.0 };
            channels = 1024;
            peaks = new List<CalibrationPeak>();

            peakType = 0;
            expGaussExpLeftTail = 1.0;
            expGaussExpRightTail = 1.0;
            voigtSigma = 1.0;
            voigtGamma = 1.0;
            gaussianChi2Total = -1.0;
            expGaussExpChi2Total = -1.0;
            voigtChi2Total = -1.0;
            chi2pNdp = -1.0;
        }

        [XmlArrayItem("Coefficient")]
        public override double[] Coefficients
        {
            get { return coefficients; }
            set { coefficients = value ?? new double[7]; }
        }

        [XmlArrayItem("Coefficient")]
        public double[] EnergyCoefficients
        {
            get { return energyCoefficients; }
            set { energyCoefficients = value ?? new double[] { 0.0, 1.0 }; }
        }

        public int Channels
        {
            get { return channels; }
            set { channels = value; }
        }

        [XmlArrayItem("Peak")]
        public override List<CalibrationPeak> CalibrationPeaks
        {
            get { return peaks; }
            set { peaks = value ?? new List<CalibrationPeak>(); }
        }

        public override int PeakType
        {
            get { return peakType; }
            set { peakType = value; }
        }

        public override double ExpGaussExpLeftTail
        {
            get { return expGaussExpLeftTail; }
            set { expGaussExpLeftTail = value; }
        }

        public override double ExpGaussExpRightTail
        {
            get { return expGaussExpRightTail; }
            set { expGaussExpRightTail = value; }
        }

        public override double VoigtSigma
        {
            get { return voigtSigma; }
            set { voigtSigma = value; }
        }

        public override double VoigtGamma
        {
            get { return voigtGamma; }
            set { voigtGamma = value; }
        }

        public override double GaussianChi2Total
        {
            get { return gaussianChi2Total; }
            set { gaussianChi2Total = value; }
        }

        public override double ExpGaussExpChi2Total
        {
            get { return expGaussExpChi2Total; }
            set { expGaussExpChi2Total = value; }
        }

        public override double VoigtChi2Total
        {
            get { return voigtChi2Total; }
            set { voigtChi2Total = value; }
        }

        public override double Chi2pNdp
        {
            get { return chi2pNdp; }
            set { chi2pNdp = value; }
        }

        public static LsrmSqrtPolyFwhmCalibration Create(double[] lsrmCoefficients, double[] energyCoefficients, int channels)
        {
            var inst = new LsrmSqrtPolyFwhmCalibration();
            // Модель вычисляет весь полином. Ограничение на семь коэффициентов
            // относится только к записи файла и проверяется до его замены.
            inst.coefficients = lsrmCoefficients != null ? (double[])lsrmCoefficients.Clone() : new double[7];
            inst.energyCoefficients = energyCoefficients != null ? (double[])energyCoefficients.Clone() : new double[] { 0.0, 1.0 };
            inst.channels = channels;
            inst.peakType = GaussianPeakType;
            return inst;
        }

        public bool SameAs(LsrmSqrtPolyFwhmCalibration other)
        {
            if (other == null) return false;
            if (coefficients.Length != other.coefficients.Length) return false;
            for (int i = 0; i < coefficients.Length; i++)
            {
                if (coefficients[i] != other.coefficients[i]) return false;
            }
            return true;
        }

        private double Energy(double ch)
        {
            double r = 0.0;
            for (int i = energyCoefficients.Length - 1; i >= 0; i--)
            {
                r = r * ch + energyCoefficients[i];
            }
            return r;
        }

        private double EnergyDerivative(double ch)
        {
            double r = 0.0;
            for (int i = energyCoefficients.Length - 1; i >= 1; i--)
            {
                r = r * ch + i * energyCoefficients[i];
            }
            return r;
        }

        private double WidthKeV(double e)
        {
            if (e <= 0) return 0.0;
            double z = Math.Sqrt(e);
            double r = 0.0;
            for (int i = coefficients.Length - 1; i >= 0; i--)
            {
                r = r * z + coefficients[i];
            }
            return r;
        }

        private double RawWidthChannels(double ch)
        {
            double e = Energy(ch);
            double d = EnergyDerivative(ch);
            if (!(d > 0) || !(e > 0)) return -1.0;
            double w = WidthKeV(e);
            if (double.IsNaN(w) || double.IsInfinity(w)) return -1.0;
            return w / d;
        }

        private sealed class RangeState
        {
            public double[] Key;
            public int Lo;
            public int Hi;
        }

        private volatile RangeState rangeState;

        private RangeState GetRange()
        {
            int keyLen = coefficients.Length + energyCoefficients.Length + 1;
            double[] key = new double[keyLen];
            int idx = 0;
            for (int i = 0; i < coefficients.Length; i++) key[idx++] = coefficients[i];
            for (int i = 0; i < energyCoefficients.Length; i++) key[idx++] = energyCoefficients[i];
            key[idx] = (double)channels;

            RangeState s = rangeState;
            if (s != null)
            {
                if (s.Key.Length == keyLen)
                {
                    bool match = true;
                    for (int i = 0; i < keyLen; i++)
                    {
                        if (s.Key[i] != key[i])
                        {
                            match = false;
                            break;
                        }
                    }
                    if (match) return s;
                }
            }

            int lo, hi;
            ComputeRange(out lo, out hi);
            RangeState newState = new RangeState { Key = key, Lo = lo, Hi = hi };
            rangeState = newState;
            return newState;
        }

        private void ComputeRange(out int lo, out int hi)
        {
            if (channels <= 0)
            {
                lo = 0;
                hi = -1;
                return;
            }

            int bestIdx = -1;
            double bestVal = 0.0;
            for (int ch = 0; ch < channels; ch++)
            {
                double v = RawWidthChannels(ch);
                if (v > 0.0)
                {
                    // Для постоянной ширины и плато берём правую границу максимума.
                    if (bestIdx == -1 || v >= bestVal)
                    {
                        bestVal = v;
                        bestIdx = ch;
                    }
                }
            }

            if (bestIdx == -1)
            {
                lo = channels;
                hi = -1;
                return;
            }

            hi = bestIdx;
            lo = 0;
            double prev = RawWidthChannels(hi);
            for (int ch = hi - 1; ch >= 0; ch--)
            {
                double v = RawWidthChannels(ch);
                if (!(v > 0.0) || v > prev + 1e-12 * Math.Max(1.0, prev))
                {
                    lo = ch + 1;
                    break;
                }
                prev = v;
            }
        }

        [XmlIgnore]
        public int FirstValidChannel
        {
            get { return GetRange().Lo; }
        }

        [XmlIgnore]
        public int LastValidChannel
        {
            get { return GetRange().Hi; }
        }

        public const double MaxInvalidFraction = 0.1; // полином может быть непригоден не более чем на этой доле каналов снизу
        public const double MinValidTopShare = 0.5; // полином должен быть пригоден как минимум до половины шкалы

        public override double ChannelToFwhm(double channel)
        {
            RangeState r = GetRange();
            if (r.Hi < r.Lo) return 0.0;
            double ch = channel < r.Lo ? r.Lo : (channel > r.Hi ? r.Hi : channel);
            double v = RawWidthChannels(ch);
            return v > 0 ? v : 0.0;
        }

        public bool IsMonotonic()
        {
            RangeState r = GetRange();
            return r.Hi >= r.Lo && r.Lo <= MaxInvalidFraction * channels && r.Hi >= MinValidTopShare * (channels - 1);
        }

        public override double FwhmToChannel(double fwhm)
        {
            double lo = 0.0;
            double hi = channels - 1;
            double fLo = ChannelToFwhm(lo);
            double fHi = ChannelToFwhm(hi);
            if (fwhm <= fLo) return 0.0;
            if (fwhm >= fHi) return hi;
            for (int i = 0; i < 60; i++)
            {
                double mid = (lo + hi) / 2.0;
                double fMid = ChannelToFwhm(mid);
                if (fMid < fwhm) lo = mid;
                else hi = mid;
            }
            return (lo + hi) / 2.0;
        }

        public override bool NotCalibrated()
        {
            for (int i = 0; i < coefficients.Length; i++)
            {
                if (coefficients[i] != 0.0) return false;
            }
            return true;
        }

        public override int MinPeaksRequirement()
        {
            return int.MaxValue;
        }

        public override string GetFormula()
        {
            return "FWHM(E), кэВ = Σ cₖ·√Eᵏ (ЛСРМ); " + ToString();
        }

        public override string ToString()
        {
            var parts = new List<string>();
            foreach (double c in coefficients) parts.Add(c.ToString("R", CultureInfo.InvariantCulture));
            return "LSRM: " + string.Join("; ", parts.ToArray());
        }

        public override bool PerformCalibration(int maxchannels)
        {
            if (maxchannels > 0 && channels <= 0)
            {
                channels = maxchannels;
            }
            if (!CoefficientsFinite(coefficients, coefficients.Length))
            {
                LastCheck = FwhmCheckResult.NotFinite;
                return false;
            }
            if (!IsMonotonic())
            {
                LastCheck = FwhmCheckResult.Rejected;
                return false;
            }
            LastCheck = FwhmCheckResult.Ok;
            return true;
        }

        public override void RescaleCoefficients(double mul)
        {
            RescaleCoefficients(mul, 0.0);
        }

        public override void RescaleCoefficients(double mul, double shift)
        {
            int n = energyCoefficients.Length;
            // q(j) = p(mul*j + shift), схема Горнера: result = result*(mul*j + shift) + p[i]
            double[] result = new double[n];
            for (int i = n - 1; i >= 0; i--)
            {
                double[] next = new double[n];
                for (int k = 0; k < n; k++)
                {
                    next[k] += result[k] * shift;
                    if (k + 1 < n) next[k + 1] += result[k] * mul;
                }
                next[0] += energyCoefficients[i];
                result = next;
            }
            energyCoefficients = result;
            channels = Math.Max(1, (int)Math.Round(channels / mul));
        }

        public override FwhmCalibration Clone()
        {
            var c = new LsrmSqrtPolyFwhmCalibration
            {
                coefficients = (double[])coefficients.Clone(),
                energyCoefficients = (double[])energyCoefficients.Clone(),
                channels = channels,
                peaks = CalibrationPeak.ClonePeaks(peaks),
                peakType = peakType,
                expGaussExpLeftTail = expGaussExpLeftTail,
                expGaussExpRightTail = expGaussExpRightTail,
                voigtSigma = voigtSigma,
                voigtGamma = voigtGamma,
                gaussianChi2Total = gaussianChi2Total,
                expGaussExpChi2Total = expGaussExpChi2Total,
                voigtChi2Total = voigtChi2Total,
                chi2pNdp = chi2pNdp
            };
            return c;
        }
    }
}
