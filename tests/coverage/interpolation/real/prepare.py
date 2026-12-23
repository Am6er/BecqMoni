"""Only create disposable copies. Reuse the production input validation and range policy."""
from pathlib import Path
import sys
import xml.etree.ElementTree as ET

here = Path(__file__).resolve().parent
app = here.parents[3] / 'BecquerelMonitor'
trial = Path(sys.argv[1]).resolve()
assert trial.parent.is_relative_to(Path('D:/BqMoni_Claude')) and trial.name == 'trial'
trial.mkdir(parents=True, exist_ok=False)
targets = ET.Element('Project')
items = ET.SubElement(targets, 'ItemGroup')
ET.SubElement(items, 'Compile', Include=str(here/'Arm.cs'))


def copy(source, *changes):
    name = Path(source).name
    data = (app/source).read_text(encoding='utf-8-sig')
    for before, after in changes:
        if data.count(before) != 1:
            raise ValueError((source, before, data.count(before)))
        data = data.replace(before, after)
    (trial/name).write_text(data, encoding='utf-8-sig')
    ET.SubElement(items, 'Compile', Remove=source.replace('/', chr(92)))
    ET.SubElement(items, 'Compile', Include=str(trial/name))


copy('FullSpectrumAnalysis/FsaEfficiency.cs',
     ('readonly double[] errorPercent;', '''readonly double[] errorPercent;
        internal EfficiencyConfigData StudyConfig;
        readonly Func<double,double> alternate;'''),
     ('List<double> errors = new List<double>(points.Count);', '''List<double> errors = new List<double>(points.Count);
            var originalX = new List<double>();
            var originalY = new List<double>();'''),
     ('energies.Add(logEnergy);', '''originalX.Add(point.Energy);
                originalY.Add(Math.Max(point.Efficiency, 1e-12));
                energies.Add(logEnergy);'''),
     ('this.errorPercent = errors.ToArray();', '''this.errorPercent = errors.ToArray();
            if (originalX.Count >= 2) alternate = RealArm.Build(originalX.ToArray(), originalY.ToArray(), true);'''),
     ('curve.HasGeometry = config.HasGeometry;', '''curve.StudyConfig = config;
                curve.HasGeometry = config.HasGeometry;'''),
     ('efficiency = Math.Exp(this.logEfficiency[hi - 1]', 'efficiency = alternate != null ? alternate(energy) : Math.Exp(this.logEfficiency[hi - 1]'),
     ('return Math.Exp(this.logEfficiency[hi - 1] + f *', 'return alternate != null ? alternate(energy) : Math.Exp(this.logEfficiency[hi - 1] + f *'))
if '--coupled-floor' in sys.argv:
    path = trial/'FsaEfficiency.cs'
    s = path.read_text(encoding='utf-8-sig')
    before = "double t = (want - this.logEfficiency[i - 1])"
    assert s.count(before) == 1
    s = s.replace(before, """if (alternate != null)
                        {
                            double left = Math.Exp(this.logEnergy[i - 1]), right = Math.Exp(this.logEnergy[i]);
                            double target = Math.Exp(want);
                            for (int step = 0; step < 52; step++)
                            {
                                double middle = (left + right) / 2;
                                if (alternate(middle) < target) left = middle;
                                else right = middle;
                            }
                            return (left + right) / 2;
                        }
                        """ + before)
    path.write_text(s, encoding='utf-8-sig')
copy('DoseRate.cs',
     ('internal DoseRateCurve(IInterpolation interpolation, double minKev, double maxKev, int count)', '''internal Func<double,double> alternate;
        internal DoseRateCurve(IInterpolation interpolation, double minKev, double maxKev, int count)'''),
     ('return this.interpolation.Interpolate(energyKev);', 'return alternate != null ? alternate(energyKev) : this.interpolation.Interpolate(energyKev);'),
     ('energies[0], energies[energies.Count - 1], energies.Count);',
      '''energies[0], energies[energies.Count - 1], energies.Count)
                { alternate = RealArm.Build(energies.ToArray(), values.ToArray(), false) };'''))
sig = """        public FsaResult Analyze(
            EnergySpectrum spectrum,
            EnergySpectrum backgroundSpectrum,
            FwhmCalibration fwhmCalibration,
            List<FsaComponent> originalLibrary,
            FsaEfficiency efficiency)
        {"""
copy('FullSpectrumAnalysis/FsaAnalyzer.cs', (sig, sig+"""
            RealArm.Depth++;
            try {
                var fit = StudyAnalyze(spectrum, backgroundSpectrum, fwhmCalibration, originalLibrary, efficiency);
                if (RealArm.Depth == 1 && fit != null) RealArm.Record(spectrum, fwhmCalibration, efficiency, fit);
                return fit;
            } finally { RealArm.Depth--; }
        }

"""+sig.replace('public FsaResult Analyze(', 'private FsaResult StudyAnalyze(')))
ET.ElementTree(targets).write(trial/'Real.targets', encoding='utf-8', xml_declaration=True)
