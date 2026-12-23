using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml.Serialization;
using BecquerelMonitor;
using BecquerelMonitor.Utils;

static class CalibrationChainRiskTests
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
    // Independent power sum, deliberately distinct from the application's Horner evaluation.
    static double Energy(double[] coefficients, double channel)
    {
        double result = 0;
        for (int k = 0; k < coefficients.Length; k++) result += coefficients[k] * Math.Pow(channel, k);
        return result;
    }
    static List<CalibrationPoint> Points(double[] coefficients, int[] channels)
    {
        return channels.Select(c => new CalibrationPoint(0, 0, 0) { Channel = c,
            Energy = (decimal)Energy(coefficients, c), Count = 100 }).ToList();
    }

    public static void TestGuardedQuadraticFromAnchors()
    {
        double[] truth = { 1.25, 0.75, 0.000002 };
        var points = Points(truth, new[] { 0, 100, 400, 900, 1600, 2500, 4000 });
        int order;
        var fitted = CalibrationSolver.SolveGuarded(points, 2, 4096, false, out order);
        Check(fitted != null && order == 2, "quadratic downgraded");
        foreach (double c in new[] { 0.0, 19, 650, 2048, 4096 })
            Near(Energy(truth, c), Energy(fitted, c), 1e-6, "quadratic at " + c);
    }

    public static void TestHighOrderScaleAndInverse()
    {
        // The sixth-order term contributes 0.64 keV at channel 2000.
        double[] truth = { 2, 0.8, 1e-5, 1e-9, 1e-13, 1e-17, 1e-20 };
        var scale = new PolynomialEnergyCalibration { PolynomialOrder = 6, Coefficients = truth.ToArray() };
        Check(scale.CheckCalibration(4096), "sixth order rejected");
        foreach (double c in new[] { 0.0, 1, 128, 777, 2000, 4095 })
        {
            double e = Energy(truth, c);
            Near(e, scale.ChannelToEnergy(c), 1e-9, "sixth-order energy");
            Near(c, scale.EnergyToChannel(e, 4096), 1e-5, "sixth-order inverse");
        }
    }

    public static void TestDegenerateAnchorsAndLimits()
    {
        var repeated = new List<CalibrationPoint> {
            new CalibrationPoint(0, 0, 0) { Channel = 100, Energy = 20 },
            new CalibrationPoint(0, 0, 0) { Channel = 100, Energy = 21 },
            new CalibrationPoint(0, 0, 0) { Channel = 100, Energy = 22 }
        };
        Check(CalibrationSolver.SolveWeighted(repeated, 2) == null, "singular zero-weight fit accepted");
        Check(!new PolynomialEnergyCalibration { PolynomialOrder = 1,
            Coefficients = new[] { double.NaN, 1.0 } }.CheckCalibration(64), "NaN scale accepted");
        Check(!new PolynomialEnergyCalibration { PolynomialOrder = 2,
            Coefficients = new[] { 0.0, 2.0, -0.02 } }.CheckCalibration(100), "turning scale accepted");
        var straight = new PolynomialEnergyCalibration { PolynomialOrder = 2, Coefficients = new[] { 1.0, 2.0, 0.0 } };
        Check(straight.CheckCalibration(100) && !straight.CheckCalibration(0), "linear quadratic limits");
        Near(0, straight.EnergyToChannel(-100, 100), 0, "lower clamp");
        Near(100, straight.EnergyToChannel(999, 100), 0, "upper clamp");
    }

    public static void TestPolynomialReopenAndCache()
    {
        var original = new PolynomialEnergyCalibration { PolynomialOrder = 3,
            Coefficients = new[] { 2.0, 0.5, 1e-5, 1e-10 } };
        Check(original.CheckCalibration(12000), "original scale rejected");
        double target = Energy(original.Coefficients, 9000);
        Near(9000, original.EnergyToChannel(target, 12000), 1e-5, "original inverse");
        var serializer = new XmlSerializer(typeof(PolynomialEnergyCalibration));
        var buffer = new StringWriter();
        serializer.Serialize(buffer, original);
        var reopened = (PolynomialEnergyCalibration)serializer.Deserialize(new StringReader(buffer.ToString()));
        Check(reopened.CheckCalibration(12000), "reopened scale rejected");
        Near(target, reopened.ChannelToEnergy(9000), 1e-9, "reopened energy");
        Near(9000, reopened.EnergyToChannel(target, 12000), 1e-5, "reopened inverse");
        reopened.Coefficients = new[] { 4.0, 1.0, 1e-5, 1e-10 };
        double newEnergy = Energy(reopened.Coefficients, 9000);
        Near(9000, reopened.EnergyToChannel(newEnergy, 12000), 1e-5, "cache invalidation");
        double lo = 0, hi = 12000;
        for (int i = 0; i < 80; i++)
        {
            double mid = (lo + hi) / 2;
            if (Energy(reopened.Coefficients, mid) < target) lo = mid; else hi = mid;
        }
        Near((lo + hi) / 2, reopened.EnergyToChannel(target, 12000), 1e-5, "cached energy after edit");
        Near(target, original.ChannelToEnergy(9000), 1e-9, "original changed");
    }

    public static void TestFwhmModelsFromIndependentPeaks()
    {
        var simple = new SimpleSqrtFwhmCalibration();
        var quadratic = new SqrtFwhmCalibration();
        var power = new PowerFwhmCalibration();
        foreach (int c in new[] { 16, 64, 144, 256, 400 })
        {
            simple.CalibrationPeaks.Add(new CalibrationPeak { Channel = c, FWHM = Math.Sqrt(9 + 0.125 * c) });
            quadratic.CalibrationPeaks.Add(new CalibrationPeak { Channel = c, FWHM = Math.Sqrt(9 + 0.125 * c + 0.0005 * c * c) });
            power.CalibrationPeaks.Add(new CalibrationPeak { Channel = c, FWHM = 0.75 * Math.Sqrt(c) });
        }
        Check(simple.PerformCalibration(512) && quadratic.PerformCalibration(512) && power.PerformCalibration(512),
            "FWHM fit rejected");
        foreach (double c in new[] { 16.0, 81, 225, 490 })
        {
            double s = Math.Sqrt(9 + 0.125 * c);
            double q = Math.Sqrt(9 + 0.125 * c + 0.0005 * c * c);
            double p = 0.75 * Math.Sqrt(c);
            Near(s, simple.ChannelToFwhm(c), 1e-7, "simple width");
            Near(q, quadratic.ChannelToFwhm(c), 1e-7, "quadratic width");
            Near(p, power.ChannelToFwhm(c), 1e-7, "power width");
            Near(c, simple.FwhmToChannel(s), 1e-5, "simple inverse");
            Near(c, quadratic.FwhmToChannel(q), 1e-5, "quadratic inverse");
            Near(c, power.FwhmToChannel(p), 1e-5, "power inverse");
        }
    }

    public static void TestFwhmScaleAndShift()
    {
        var simple = new SimpleSqrtFwhmCalibration { Coefficients = new[] { 16.0, 0.25 } };
        var quadratic = new SqrtFwhmCalibration { Coefficients = new[] { 16.0, 0.25, 0.001 } };
        var power = new PowerFwhmCalibration { Coefficients = new[] { 0.8, 0.6 } };
        simple.RescaleCoefficients(4, 1.5);
        quadratic.RescaleCoefficients(4, 1.5);
        power.RescaleCoefficients(4);
        foreach (double c in new[] { 0.0, 1, 42, 1000 })
        {
            double old = 4 * c + 1.5;
            Near(Math.Sqrt(16 + 0.25 * old) / 4, simple.ChannelToFwhm(c), 1e-10, "simple rebin");
            Near(Math.Sqrt(16 + 0.25 * old + 0.001 * old * old) / 4, quadratic.ChannelToFwhm(c), 1e-10, "quadratic rebin");
            Near(0.8 * Math.Pow(4 * c, 0.6) / 4, power.ChannelToFwhm(c), 1e-10, "power rebin");
        }
    }

    public static void TestLsrmEnergyScaleShift()
    {
        // Constant 4 keV FWHM with E(ch)=2+0.5*ch gives 8 channels.
        var model = LsrmSqrtPolyFwhmCalibration.Create(new[] { 4.0 }, new[] { 2.0, 0.5 }, 2048);
        Near(8, model.ChannelToFwhm(100), 1e-10, "LSRM width before rebin");
        model.RescaleCoefficients(4, 1.5);
        foreach (double c in new[] { 0.0, 10, 100, 400 })
            Near(2, model.ChannelToFwhm(c), 1e-9, "LSRM width after rebin");
        var variable = LsrmSqrtPolyFwhmCalibration.Create(new[] { 4.0, 0.1 }, new[] { 2.0, 0.5 }, 2048);
        variable.RescaleCoefficients(4, 1.5);
        foreach (double c in new[] { 10.0, 100, 400 })
        {
            double width = (4 + 0.1 * Math.Sqrt(2 + 0.5 * (4 * c + 1.5))) / 2;
            Near(width, variable.ChannelToFwhm(c), 1e-9, "LSRM shifted width");
            Near(c, variable.FwhmToChannel(width), 1e-5, "LSRM shifted inverse");
        }
    }

    public static void TestSixthDegreeFitFromAnchors()
    {
        double[] truth = { 2, 1, 0, 0, 0, 0, 0.0001 };
        var points = Points(truth, new[] { 0, 1, 2, 3, 4, 5, 6, 7, 8 });
        var fit = CalibrationSolver.Solve(points, 6);
        Check(fit != null && fit.Length == 7, "sixth-degree fit missing");
        foreach (double c in new[] { 0.0, 0.5, 2.5, 5.5, 7.5, 8 })
            Near(Energy(truth, c), Energy(fit, c), 1e-6, "sixth-degree fitted energy");
    }
}
