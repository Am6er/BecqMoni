// Independent check on the original build and energy-bin contributions.
using System;
using System.IO;
using System.Globalization;
using System.Linq;
using System.Xml.Serialization;
using BecquerelMonitor;
using BecquerelMonitor.EfficiencyMaker;
using BecquerelMonitor.FullSpectrumAnalysis;

static class Bands
{
    static string R(double v) => v.ToString("R",CultureInfo.InvariantCulture);
    static void Main(string[] args)
    {
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        var serializer = new XmlSerializer(typeof(ResultDataFile));
        var manager = new DoseRateManager(new GlobalConfigManager { GlobalConfig = new GlobalConfigInfo() });
        using (var output = new StreamWriter(args[0]))
        foreach (var key in args[2].Split(','))
        {
            if (key.StartsWith("ASN16_Cs137",StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException(key);
            ResultData data;
            using (var input = File.OpenRead(Path.Combine(args[1],"spectra",key+".xml")))
                data = ((ResultDataFile)serializer.Deserialize(input)).ResultDataList[0];
            var cfg = data.Efficiency;
            double floor = FsaEfficiency.FromConfig(cfg).FloorAtFraction(FsaBand.DefaultFloorFraction);
            foreach (var mode in new[]{"curve","matrix"})
            {
                if (mode == "matrix" && args[3] != "N") continue;
                var matrix = mode == "curve" ? null : ResponseMatrixStore.Load(cfg.Guid);
                if (mode == "matrix" && (matrix == null || !matrix.IsValidFor(cfg.Geometry))) throw new InvalidDataException(key);
                var dose = manager.Calculate(data, DoseRateInput.Of(cfg, matrix));
                if (!String.IsNullOrEmpty(dose.Refusal)) {
                    output.WriteLine(String.Join("\t","R",key,mode,R(floor),"refused"));
                    continue;
                }
                output.WriteLine(String.Join("\t","R",key,mode,R(floor),R(dose.Rate),R(dose.Coverage),R(dose.Error)));
                double sum = 0;
                foreach (var bin in dose.Ranges.AsEnumerable().Reverse())
                {
                    if (bin.Skipped || !(bin.Attributed>0)) continue;
                    sum += bin.DoseRate;
                    output.WriteLine(String.Join("\t","B",key,mode,R(bin.LowKev),R(bin.HighKev),R(bin.RepresentativeKev),
                        R(bin.Efficiency),R(bin.Counts),R(bin.DoseRate),R(bin.Weight),R(bin.CenterKev),
                        R(bin.FluenceRate),R(bin.DoseRatePerFluenceRate)));
                }
                if (Math.Abs(sum-dose.Rate)>1e-12*dose.Rate) throw new InvalidDataException("sum " + key);
            }
        }
    }
}
