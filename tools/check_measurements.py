"""T271. Build the actual application in a fresh lane, without instruments or Coverlet."""
import argparse
from pathlib import Path
import subprocess
import sys
import tempfile
from xml.sax.saxutils import quoteattr

ROOT = Path(__file__).resolve().parents[1]
SUITE = ROOT / "tests" / "coverage"
WORK = Path("D:/BqMoni_Claude")
POWERSHELL = "C:/Program Files/PowerShell/7/pwsh.exe"

# One substitution per build. Require the intended assertion, not just a nonzero exit.
MUTATIONS = [
    ("EnergySpectrum.cs", "occupied >= duration", "occupied > duration",
     "ExposureRiskTests.TestShortOverload", "missed local overload"),
    ("EnergySpectrum.cs", "HasUnreliableLiveTime ? 0 : Utils.LiveTime.Effective",
     "false ? 0 : Utils.LiveTime.Effective", "OutputRiskTests.TestSaturationDownstream", "saturation exposure"),
    ("FullSpectrumAnalysis/FsaAnalyzer.cs", "spectrum.HasUnreliableLiveTime || backgroundSpectrum?.HasUnreliableLiveTime == true",
     "spectrum.HasUnreliableLiveTime", "AnalysisRiskTests.TestFsaUnreliableExposure", "FSA exposure refusal"),
    ("Utils/AtomicFileWriter.cs", "writeAction(fileStream);",
     "if (File.Exists(path)) File.WriteAllBytes(path, new byte[0]); writeAction(fileStream);", "TestAtomicFailure", "lost previous file"),
    ("AtomSpectraDeviceController.cs", "sum + e.InvalidPulses;", "sum;",
     "TestSnapshotXml", "snapshot totals"),
    ("EnergySpectrum.cs", "checked(this.validPulseCount + 1)", "checked(this.validPulseCount + 2)",
     "TestPulseEdges", "pulse boundaries"),
    ("Utils/SpectrumAriphmetics.cs", "value * overlap / width", "Math.Truncate(value * overlap / width)",
     "TestRebin", "fractional overlap"),
    ("Utils/SpectrumAriphmetics.cs", "k * (1.0 + k)", "k * k",
     "TestBackgroundNoise", "background variance"),
    ("Utils/ROIAriphmetics.cs", "netCps * bqCoeff;", "netCps / bqCoeff;",
     "TestActivity", "activity Bq"),
    ("PowerFwhmCalibration.cs", "Math.Pow(channel, coefficients[1])", "channel",
     "TestWidthAndScale", "FWHM in channels"),
    ("MeasurementResultManager.cs", "error2 = resultBqError / resultData.SampleInfo.Weight;",
     "error2 = resultBq == 0 ? 0 : resultBqError / resultData.SampleInfo.Weight;",
     "TestFsaUnits", "zero amplitude uncertainty"),
    ("AmplitudaUsbAccumulator.cs", "filling.LiveMicros += liveMicros;",
     "filling.LiveMicros += liveMicros + 1;", "TestUsbReplay", "USB ledger"),
    ("MeasurementController.cs", "if (deviceLeases.ContainsKey(guid)) return false;",
     "if (deviceLeases.ContainsKey(guid)) return true;", "TestLeaseRace", "partial reservation"),
    ("EnergySpectrum.cs", "checked(this.spectrum[(int)channel] + 1)",
     "unchecked(this.spectrum[(int)channel] + 1)", "TestChannelLimit", "channel overflow accepted"),
    ("AtomSpectraVCPIn.cs", "bool complete = filled == hystogram.Length;",
     "bool complete = true;", "VcpRiskTests.TestVcpReplay", "VCP first suffix published"),
    ("EnergySpectrum.cs", "long events = TotalPulseCount;",
     "long events = ValidPulseCount;", "OutputRiskTests.TestSaturationDownstream", "rejected event missing"),
    ("AtomSpectraVCPIn.cs", "if (filled == hystogram.Length)", "if (filled > hystogram.Length)",
     "VcpRiskTests.TestVcpLostStatusAndPrefix", "VCP stale prefix published"),
    ("AtomSpectraVCPIn.cs", "if (offset == 0) filled = 0;", "",
     "VcpRiskTests.TestVcpNewPrefix", "VCP new prefix lost"),
    ("FullSpectrumAnalysis/FsaAnalyzer.cs", "result.Components.Add(component);",
     'if (component.Name != "A") result.Components.Add(component);', "AnalysisRiskTests.TestFsaStatistics", "FSA strong A missing"),
    ("DoseRateManager.cs", "double seconds = energySpectrum.EffectiveLiveTime;",
     "double seconds = energySpectrum.MeasurementTime;", "OutputRiskTests.TestDoseMixtureAndContinuum", "dose spectral integral"),
    ("Utils/AtomicFileWriter.cs", "writeAction(fileStream);",
     "if (backupPath != null) File.Delete(backupPath); writeAction(fileStream);",
     "StorageRiskTests.TestDiskFullAndBackup", "disk full lost generation"),
    ("DeviceController.cs", "if (ReferenceEquals(work, current)) Complete();", "Complete();",
     "DeviceRiskTests.TestCloseOvertakesStop", "stale callback stopped new run"),
    ("GlobalConfigInfo.cs", "[XmlAnyElement]", "[XmlIgnore]",
     "OutputRiskTests.TestLegacyConfigAndLockedReplacement", "lost future root setting"),
    ("RadiaCodeIn.cs", "if (result < 0)", "if (result < int.MinValue)",
     "BleRiskTests.TestRadiaCodeBlocks", "RadiaCode negative delta accepted"),
    ("ObsidianIn.cs", "if (value > int.MaxValue)", "if (value > uint.MaxValue)",
     "BleRiskTests.TestObsidianPayload", "Obsidian unsigned overflow accepted"),
    ("AtomSpectraVCPIn.cs", "if (hystogram[i] < previousRaw[i])",
     "if (false)", "VcpRiskTests.TestVcpRawRegression", "fold hid a VCP decrease"),
    ("AtomSpectraDeviceController.cs", "if (CurrentFrame(sender, e)) update_hystogram(e);",
     "update_hystogram(e);", "VcpRiskTests.TestQueuedSnapshot", "queued VCP snapshot crossed reset"),
    ("AtomSpectraTcpSession.cs", "if (!guardArmed || guardTripped || a != acquisition) return false;",
     "if (guardTripped || a != acquisition) return false;", "VcpRiskTests.TestTcpProbeAndDisconnect", "TCP delivered a probe before start"),
    ("AtomSpectraTcpSession.cs", "guardBins = probeBins ?? DocumentBins;", "guardBins = probeBins;",
     "VcpRiskTests.TestTcpProbeAndDisconnect", "TCP hidden channel loss at start"),
    ("AtomSpectraTcpDeviceController.cs", "if (startingTcp) pendingStartSnapshot = e;",
     "if (startingTcp) pendingStartSnapshot = null;", "VcpRiskTests.TestQueuedTcpSnapshot", "modal wait lost last TCP snapshot"),
    ("AtomSpectraTcpAcquisition.cs", "if (sum > int.MaxValue || sum < 0) return null;",
     "", "VcpRiskTests.TestFoldLimit", "fold overflow"),
    ("CorrelativePulseDetector.cs", "this.peakHeight < this.upperThreshold",
     "this.peakHeight <= this.upperThreshold", "AudioRiskTests.TestPulsePartitions", "pulse partition"),
    ("AmplitudaUsbAccumulator.cs", "checked(next[channel] + 1)",
     "unchecked(next[channel] + 1)", "DeviceRiskTests.TestUsbAtomicLimit", "USB channel overflow accepted"),
    ("AmplitudaSerialSession.cs", "(long)baseChannels[i] + block[i] > int.MaxValue",
     "false", "DeviceRiskTests.TestSerialAtomicLimit", "serial channel overflow"),
    ("Utils/SpectrumAriphmetics.cs", "checked(next[i] + incoming[i])",
     "unchecked(next[i] + incoming[i])", "ArithmeticRiskTests.TestCombineAtomic", "combine overflow accepted"),
    ("Utils/SpectrumAriphmetics.cs", "if (Math.Round(normChannelValue) > int.MaxValue)",
     "if (Math.Round(normChannelValue) >= int.MaxValue)", "ArithmeticRiskTests.TestNormalizeLimit", "OverflowException"),
    ("SimpleSqrtFwhmCalibration.cs", "coefficients[0] + coefficients[1] * channel",
     "coefficients[0] - coefficients[1] * channel", "AnalysisRiskTests.TestCalibrationGrid", "FWHM: expected"),
    ("FWHMPeakDetector/PeakFinder.cs", "this.centroids = new[] { xpeak };",
     "this.centroids = new[] { xpeak + 3 };", "AnalysisRiskTests.TestPeakRecovery", "single peak centroid"),
    ("FullSpectrumAnalysis/FsaAnalyzer.cs", "result.Components.Add(component);",
     "if (component.Name != \"B\") result.Components.Add(component);", "AnalysisRiskTests.TestFsaKnownMixture", "FSA missed a known component"),
    ("EnergySpectrumView.cs", "analytics.ActivityByVolume = analytics.Activity / this.activeResultData.SampleInfo.Volume;",
     "analytics.ActivityByVolume = analytics.Activity;", "OutputRiskTests.TestSelectionActivityAndVolume", "selection Bq/l"),
    ("DoseRateManager.cs", "end = x1 > 0.0 ? (x1 < length ? (int)x1 : length) : 0;",
     "end = x1 > 0.0 ? (x1 < length ? (int)x1 : length - 1) : 0;", "OutputRiskTests.TestDoseChannelBoundaries", "full span must include final channel"),
    ("Utils/SpectrumAriphmetics.cs", "double norm_coeff = fgTime / bgTime;",
     "double norm_coeff = this.EnergySpectrum.MeasurementTime / bgenergySpectrum.MeasurementTime;", "OutputRiskTests.TestCsvWithBackgroundAndRetry", "CSV energy/background/live scaling"),
    ("Utils/AtomicFileWriter.cs", "writeAction(fileStream);",
     "if (File.Exists(path)) File.Delete(path); writeAction(fileStream);", "StorageRiskTests.TestAtomicProcessCrash", "crash destroyed previous XML"),
    ("SpectrumReportData.cs", 'Field(sheet, "RejectedPulses", spectrum.TotalPulseCount - spectrum.ValidPulseCount);',
     'Field(sheet, "RejectedPulses", spectrum.TotalPulseCount);', "OutputRiskTests.TestMeasuredWorkbook", "workbook measurement fields"),
    ("DoseRateManager.cs", "doseRate.Rate = rate;",
     "doseRate.Rate = rate * 2;", "OutputRiskTests.TestDoseMonoenergeticAndCurveChange", "monoenergetic dose uSv/h"),
    ("AtomSpectraDeviceController.cs", 'confirmed = device.waitForAnswer("-ok", 1000);',
     'confirmed = device.waitForAnswer("-ok", 1000); confirmed = true;', "VcpRiskTests.TestUnconfirmedClear", "unconfirmed VCP reset"),
    ("DocumentManager.cs", "data.BackgroundSpectrumFile = Path.GetFileName(path);",
     'data.BackgroundSpectrumFile = "wrong";', "StorageRiskTests.TestBackgroundTransaction", "background retry"),
    ("../aswf/sdk/csharp/Aswf.cs", "Format.U64(b, 24, row.DurationUs);",
     "Format.U64(b, 24, row.DurationUs + 1);", "RecordingRiskTests.TestProcessCrashAndResume", "duration at 0"),
]


def inject(work, source, before, after):
    original = ROOT / "BecquerelMonitor" / source
    data = original.read_bytes()
    if data.count(before.encode()) != 1:
        raise ValueError(f"Mutation location changed: {source}: {before}")
    copy = work / original.name
    copy.write_bytes(data.replace(before.encode(), after.encode()))
    relative = str(Path(source))
    (work / "Mutation.targets").write_text(
        f'<Project><Import Project={quoteattr(str(SUITE / "Friend.targets"))}/>'
        f'<ItemGroup><Compile Remove={quoteattr(relative)}/>'
        f'<Compile Include={quoteattr(str(copy))}/></ItemGroup></Project>', encoding="utf-8")


def run(stress=False, mutation=None, channel_limit=False, window=False):
    WORK.mkdir(parents=True, exist_ok=True)
    with tempfile.TemporaryDirectory(dir=WORK, prefix="t271-") as directory:
        work = Path(directory)
        if mutation:
            inject(work, *mutation[:3])
        subprocess.run([POWERSHELL, "-NoProfile", "-File", SUITE / "Measure-BecqCoverage.ps1",
                        "-RiskBuild", work], cwd=ROOT, check=True, timeout=300)
        args = [work / "bin" / "CoverageTests.exe", "--risk"]
        if window:
            (work / "bin" / ".t271-window-copy").touch()
            args = [args[0], "--window"]
        if channel_limit:
            args = [args[0], "--channel-limit"]
        if stress:
            args.append("--stress")
        if mutation:
            test = mutation[3]
            args = [args[0], "--one", test if "." in test else "RiskTests." + test]
        result = subprocess.run(args, cwd=work, stdout=subprocess.PIPE, stderr=subprocess.STDOUT,
                                timeout=180)
        output = result.stdout.decode("utf-8", errors="replace").replace("\r\n", "\n")
        if not mutation:
            print(output, flush=True)
            if result.returncode:
                sys.exit(result.returncode)
            return
        test, message = mutation[3:]
        if result.returncode != 1 or not any(
                line.startswith(f"{args[2]}: ") and message in line for line in output.splitlines()):
            sys.exit(f"Missing expected failure in {test}:\n{output}")
        print(f"Detected {test}: {message}", flush=True)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--mutations", action="store_true")
    parser.add_argument("--window", action="store_true", help="check the real WinForms window in a disposable portable copy")
    parser.add_argument("--stress", action="store_true")
    parser.add_argument("--channel-limit", action="store_true", help="verify checked single-bin refusal separately")
    options = parser.parse_args()
    if options.window:
        if options.stress or options.mutations or options.channel_limit:
            parser.error("--window runs separately")
        run(window=True)
        sys.exit(0)
    if options.channel_limit:
        if options.stress or options.mutations:
            parser.error("--channel-limit runs separately")
        run(channel_limit=True)
        sys.exit(0)
    if options.stress:
        subprocess.run([sys.executable, SUITE / "test_soak.py"], cwd=ROOT, check=True, timeout=30)
    run(options.stress)
    if options.mutations:
        for case in MUTATIONS:
            run(mutation=case)
