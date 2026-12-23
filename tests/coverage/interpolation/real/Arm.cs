// Compiled only into the isolated experiment. Original FSA and dose methods are the control.
using System;
using System.IO;
using System.Linq;
using System.Globalization;
using System.Collections.Generic;
using System.Security.Cryptography;
using BecquerelMonitor.FullSpectrumAnalysis;
using BecquerelMonitor.EfficiencyMaker;
using MathNet.Numerics;

namespace BecquerelMonitor
{
    internal static class RealArm
    {
        internal static readonly string Mode = Environment.GetEnvironmentVariable("BQ_REAL_ARM") ?? "N";
        internal static Func<double,double> Build(double[] x, double[] y, bool fsa)
        {
            if (Mode == "N" || (fsa ? Mode == "A" : Mode == "B")) return null;
            if (Mode == "B" || Mode == "D")
            {
                var fit = Mode == "B" && x.Length >= 3
                    ? Interpolate.CubicSplineMonotone(x, y) : Interpolate.Linear(x, y);
                return fit.Interpolate;
            }
            if (Mode != "C" && Mode != "A") throw new ArgumentException(Mode);
            double[] lx = x.Select(v => Math.Log(v)).ToArray(), ly = y.Select(v => Math.Log(v)).ToArray();
            if (Mode == "C" && x.Length >= 3)
            {
                var cubic = Interpolate.CubicSplineMonotone(lx, ly);
                return energy => Math.Exp(cubic.Interpolate(Math.Log(energy)));
            }
            return energy => {
                double z = Math.Log(energy);
                int i = 1;
                while (i < lx.Length - 1 && lx[i] < z) i++;
                double f = (z - lx[i-1]) / (lx[i] - lx[i-1]);
                return Math.Exp(ly[i-1] + f * (ly[i] - ly[i-1]));
            };
        }

        [ThreadStatic] internal static int Depth;
        static readonly object Gate = new object();
        internal static void Record(EnergySpectrum s, FwhmCalibration width, FsaEfficiency eff, FsaResult r)
        {
            var path = Environment.GetEnvironmentVariable("BQ_REAL_TRACE");
            if (string.IsNullOrEmpty(path)) return;
            var bytes = new byte[4*s.Spectrum.Length];
            Buffer.BlockCopy(s.Spectrum, 0, bytes, 0, bytes.Length);
            string id;
            using (var h = SHA256.Create()) id = BitConverter.ToString(h.ComputeHash(bytes)).Replace("-", "").ToLowerInvariant();
            var cfg = eff.StudyConfig;
            var rd = new ResultData { EnergySpectrum = s, FwhmCalibration = width, Efficiency = cfg };
            FsaMeasurementResult.HiddenReason why;
            bool scale = FsaMeasurementResult.AbsoluteScale(rd, r, out why);
            string rate = "", reason = "";
            bool full = Environment.GetEnvironmentVariable("BQ_REAL_FULL") == "1";
            try
            {
                var matrix = full ? ResponseMatrixStore.Load(cfg.Guid) : null;
                if (full && (matrix == null || !matrix.IsValidFor(cfg.Geometry)))
                    throw new InvalidDataException("missing or incompatible matrix");
                var input = DoseRateInput.Of(cfg, matrix);
                var manager = new DoseRateManager(new GlobalConfigManager { GlobalConfig = new GlobalConfigInfo() });
                var dose = manager.Calculate(rd, input);
                if (!String.IsNullOrEmpty(dose.Refusal)) reason = dose.Refusal;
                else if (dose.Approximate == full) throw new InvalidDataException("dose mode mismatch");
                else rate = dose.Rate.ToString("R", CultureInfo.InvariantCulture);
            }
            catch (DoseRateRefusalException e) { reason = e.Message; }
            lock (Gate)
            using (var output = new StreamWriter(path, true, new System.Text.UTF8Encoding(false)))
            {
                output.WriteLine(String.Join("\t", "R", id, Mode, cfg.Guid, cfg.Curve.Count, s.EffectiveLiveTime.ToString("R", CultureInfo.InvariantCulture),
                    r.ResponseMatrixUsed, r.EfficiencyUsed, scale, why, rate, reason.Replace("\n"," ").Replace("\r"," ").Replace("\t"," ")));
                foreach (var c in r.Components)
                    output.WriteLine(String.Join("\t", "C", id, c.Name, c.Kind, c.CountRate.ToString("R", CultureInfo.InvariantCulture),
                        c.Z.ToString("R", CultureInfo.InvariantCulture), c.SharePercent.ToString("R", CultureInfo.InvariantCulture)));
            }
        }
    }
}
