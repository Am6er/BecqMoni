"""T271. Build the actual application in a fresh lane, without instruments or Coverlet."""
import argparse
from concurrent.futures import ThreadPoolExecutor
import json
import os
import re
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
    ('AtomSpectraRestPolicy.cs', 'int down = FirstDecrease(lastBins, s.Bins);',
     'int down = -1;',
     'StreamContractRiskTests.TestRestFoldedChannelReplacement', 'folded replacement not detected'),
    ('AtomSpectraRestPolicy.cs', 'if (change != null && !ownReset)',
     'if (false && change != null && !ownReset)',
     'StreamContractRiskTests.TestRestConcurrentSnapshotsAndEpoch', 'new epoch accepted after concurrent polls'),
    ('CorrelativePulseDetector.cs', 'int keep = Math.Min(this.previousWaveData?.Length ?? 0, Math.Max(0, this.pulseShapeSize - 1 - waveData.Length));',
     'int keep = 0;',
     'StreamContractRiskTests.TestPulseShortBufferHistory', 'short buffer history lost or duplicated pulses'),
    ('Waterfall/WaterfallRecording.cs', 'if (value < latest[i]) throw new InvalidDataException(Get("RecordDecreased"));',
     'if (false && value < latest[i]) throw new InvalidDataException(Get("RecordDecreased"));',
     'StreamContractRiskTests.TestWaterfallDecreaseBeforeBoundary', 'decrease hidden by aggregate increase before boundary'),
    ('PolynomialEnergyCalibration.cs', 'return polynomial.EnrgToChannel(energy, maxCh: channels, clampBelowZero: false);',
     'return polynomial.EnrgToChannel(energy, maxCh: channels, clampBelowZero: true);',
     'NumericalContractRiskTests.TestConcaveEnergyScale', 'concave inverse'),
    ('SqrtFwhmCalibration.cs', 'coefficients[1] = (c1 + 2.0 * c2 * shift) / mul;',
     'coefficients[1] = c1 / mul;',
     'NumericalContractRiskTests.TestQuadraticWidthRebin', 'rebinned FWHM'),
    ('Utils/ROIAriphmetics.cs', 'adjBgSigma = bgSigma * fgTime / bgTime;',
     'adjBgSigma = bgSigma;',
     'NumericalContractRiskTests.TestRoiBackgroundVariance', 'net uncertainty'),
    ('Utils/BecquerelCoefficient.cs', 'result.Value = 100.0 / (eps * intensityPercent);',
     'result.Value = 100.0 / eps;',
     'NumericalContractRiskTests.TestEfficiencyFloorAndLineCoefficient', 'Bq per cps'),
    ('FullSpectrumAnalysis/FsaAnalyzer.cs', 'plans.Add(new[] { p, fwhm, weight, full0, full1 });',
     'plans.Add(new[] { p, fwhm, line.Intensity / 100.0, full0, full1 });',
     'NumericalContractRiskTests.TestFsaEfficiencyLineRatios', 'FSA efficiency line ratio'),
    ('DocumentManager.cs', '|| channel != list.Count)',
     '|| channel < 0)',
     'PipelineRiskTests.TestLateCsvFailureAndRetry', 'late CSV corruption accepted'),
    ('EnergySpectrum.cs', 'long events = TotalPulseCount;',
     'long events = ValidPulseCount;',
     'PipelineRiskTests.TestCountsThroughNativeAndN42', 'lost rejected events or live time in XML'),
    ('N42/Util.cs', 'LiveTimeDuration = N42Duration(data.BackgroundEnergySpectrum.EffectiveLiveTime)',
     'LiveTimeDuration = N42Duration(data.BackgroundEnergySpectrum.MeasurementTime)',
     'PipelineRiskTests.TestCountsThroughNativeAndN42', 'N42 independent exposure Background'),
    ('DeviceConfigInfo.cs', 'LiveTimeWarningFraction = info.LiveTimeWarningFraction;',
     'LiveTimeWarningFraction = 0;',
     'PipelineRiskTests.TestWarningConfigToMeasurement', 'device warning lost on clone'),
    ('Utils/SpectrumAriphmetics.cs', 'double net = this.EnergySpectrum.Spectrum[i] - norm_coeff * bgInScale[i];',
     'double net = this.EnergySpectrum.Spectrum[i] - norm_coeff * Math.Round(bgInScale[i]);',
     'PipelineRiskTests.TestRebinThenSubtract', 'net after fractional rebin'),
    ('Utils/SpectrumAriphmetics.cs', 'long rounded = (long)Math.Round(cumulative);',
     'long rounded = (long)Math.Floor(cumulative);',
     'PipelineRiskTests.TestRebinThenSubtract', 'rounded prefix'),
    ('AtomSpectraRestPolicy.cs', 'else if (lastGrowthMs < 0)',
     'else',
     'StreamContractRiskTests.TestRestConcurrentSnapshotsAndEpoch', 'repeated snapshots moved growth clock'),
    ('Waterfall/WaterfallRecording.cs', 'if (Busy || crc != headerCrc || count <= Rows) return;',
     'if (Busy || count <= Rows) return;',
     'StreamContractRiskTests.TestWaterfallObservedIdentity', 'foreign or older recording adopted'),
    ('DoseRateManager.cs', 'double seconds = energySpectrum.EffectiveLiveTime;',
     'double seconds = energySpectrum.MeasurementTime;',
     'NumericalContractRiskTests.TestDoseDistanceAndExposure', 'dose uses live time'),
    ('CorrelativePulseDetector.cs', 'long total = checked(this.energySpectrum.TotalPulseCount + 1);',
     'long total = unchecked(this.energySpectrum.TotalPulseCount + 1);',
     'StreamContractRiskTests.TestAudioTotalLimitBeforePublication', 'total overflow published a partial pulse'),
    ('N42/Util.cs', 'rad.EnergyCalibration[j] = AddCalibration(doc.ResultDataFile.ResultDataList[i].BackgroundEnergySpectrum, calibrationId);',
     'rad.EnergyCalibration[j] = AddCalibration(doc.ResultDataFile.ResultDataList[i].BackgroundEnergySpectrum, calibrationId); calibrationId = "SpectrumCalibration-0";',
     'PipelineRiskTests.TestCountsThroughNativeAndN42', 'N42 edge polynomial Background'),
    ('Utils/ROIAriphmetics.cs', 'double Ld = LdCps * fgTime;',
     'double Ld = LdCps * bgTime;',
     'NumericalContractRiskTests.TestRoiDetectionLimits', 'detection count'),
    ('EfficiencyMaker/ResponseMatrix.cs', 'double scale = lineEnergy / nodeEnergy;',
     'double scale = 1.0;',
     'NumericalContractRiskTests.TestResponseMatrixInterpolatedFeatures', 'scaled lower feature'),
    ('FWHMPeakDetector/PeakFinder.cs', 'this.centroids = this.centroids.Append(xpeak).ToArray();',
     'this.centroids = this.centroids.Append(xpeak + 2.0).ToArray();',
     'NumericalContractRiskTests.TestPeakOnSlopedContinuum', 'peak on continuum'),
    ('DocumentManager.cs', 'if (spectrum != null && spectrum.HasUnreliableLiveTime)',
     'if (spectrum != null && spectrum.HasUnreliableLiveTime && spectrum.ValidPulseCount == 0)',
     'PipelineRiskTests.TestInactiveBackgroundExportGuard', 'inactive background overwrote N42'),
    ('MeasurementController.cs', 'if (deviceLeases.ContainsKey(guid)) return false;',
     'if (deviceLeases.ContainsKey(guid)) { foreach (string key in guids) deviceLeases[key] = null; return false; }',
     'StreamContractRiskTests.TestConcurrentDiagnosticLeaseSets', 'failed acquisition left a partial lease'),
    ('Waterfall/WaterfallRecording.cs', 'try { Capture(spectrum, false); }',
     'try { try { Capture(spectrum, false); } catch (InvalidDataException) { return; } }',
     'StreamContractRiskTests.TestWaterfallDecreaseBeforeBoundary', 'decrease hidden by aggregate increase before boundary'),
    ('N42/Util.cs', 'idMeasurement = "BackgroundMeasurement-" + i.ToString(CultureInfo.InvariantCulture);',
     'idMeasurement = "BackgroundMeasurement-" + (SpectrumCount - 1 - i).ToString(CultureInfo.InvariantCulture);',
     'PipelineRiskTests.TestInactiveBackgroundExportGuard', 'N42 edge polynomial Background'),
    ('AmplitudaSerialAcquisition.cs', 'if (TimeSpan.FromTicks(clock).TotalSeconds >= presetSeconds)',
     'if (TimeSpan.FromTicks(clock).TotalSeconds >= presetSeconds + 30)',
     'MomentTests.TestPresetStopFollowsTheClock', 'no check with the clock past the preset went by without a stop'),
]


MUTATIONS.extend(json.loads((SUITE / "mutations.json").read_text(encoding="utf-8")))
DAY = "RecordingRiskTests.TestAcceleratedDay"


def validate_registry():
    manifest = (SUITE / "RequiredRiskTests.cs").read_text(encoding="utf-8-sig")
    risks = (SUITE / "RISKS.md").read_text(encoding="utf-8-sig")
    declared = {p.stem + "." + method for p in SUITE.glob("*RiskTests.cs")
                for method in re.findall(r"public static void (Test\w+)\(\)", p.read_text(encoding="utf-8-sig"))}
    controls = {c[3] if "." in c[3] else "RiskTests." + c[3] for c in MUTATIONS}
    validate_map(manifest, risks, declared, controls)
    # Positive controls for the gate itself, without modifying the checkout.
    for bad_map, bad_controls in [(risks + "\n|P0|unmapped|", controls), (risks, controls - {DAY})]:
        try:
            validate_map(manifest, bad_map, declared, bad_controls)
        except ValueError:
            continue
        raise RuntimeError("Risk registry accepted an incomplete map")
    return declared


def validate_map(manifest, risks, declared, controls):
    groups = re.split(r"(?m)^\s*// (\d\d)\. .*?$", manifest)
    ids = [f"{i:02}" for i in range(1, 19)]
    if groups[1::2] != ids or re.findall(r"(?m)^\|(\d\d) P[01] ", risks) != ids:
        raise ValueError("Expected 18 ordered risk groups in RISKS.md and RequiredRiskTests.cs")
    registered = [DAY]
    for key, block in zip(ids, groups[2::2]):
        names = re.findall(r"(?m)^\s*(\w*RiskTests\.Test\w+),\s*$", block)
        if not names:
            raise ValueError("No required tests for " + key)
        registered.extend(names)
    missing = (declared ^ set(registered)) | (declared ^ {t for t in controls if "RiskTests." in t})
    if missing or len(set(registered)) != len(registered):
        raise ValueError(f"Unregistered, repeated or uncontrolled tests: {sorted(missing)}")
    for row in risks.splitlines():
        if re.match(r"^\|P[01]\b", row):
            ref = re.match(r"^\|P[01] `(\w+\.Test\w+)`\|", row)
            if not ref or ref[1] not in declared:
                raise ValueError("Unprotected risk: " + row[:100])


def inject(work, source, before, after):
    original = ROOT / "BecquerelMonitor" / source
    data = original.read_bytes()
    newline = "\r\n" if b"\r\n" in data else "\n"
    before, after = (s.replace("\r\n", "\n").replace("\n", newline) for s in (before, after))
    if data.count(before.encode()) != 1:
        raise ValueError(f"Mutation location changed: {source}: {before}")
    copy = work / original.name
    copy.write_bytes(data.replace(before.encode(), after.encode()))
    relative = str(Path(source))
    (work / "Mutation.targets").write_text(
        f'<Project><Import Project={quoteattr(str(SUITE / "Friend.targets"))}/>'
        f'<ItemGroup><Compile Remove={quoteattr(relative)}/>'
        f'<Compile Include={quoteattr(str(copy))}/></ItemGroup></Project>', encoding="utf-8")


def run_bounded(args, *, timeout, **kwargs):
    """Stop only this Windows process tree if a build or a child test hangs."""
    with subprocess.Popen(args, **kwargs) as proc:
        try:
            stdout, stderr = proc.communicate(timeout=timeout)
        except (subprocess.TimeoutExpired, KeyboardInterrupt):
            if proc.poll() is None:
                kill = Path(os.environ["SystemRoot"]) / "System32/taskkill.exe"
                subprocess.run([kill, "/PID", str(proc.pid), "/T", "/F"], check=False, timeout=30)
                if proc.poll() is None:
                    proc.kill()
            raise
        return subprocess.CompletedProcess(args, proc.returncode, stdout, stderr)


def run(stress=False, mutation=None, channel_limit=False, window=False):
    WORK.mkdir(parents=True, exist_ok=True)
    with tempfile.TemporaryDirectory(dir=WORK, prefix="t271-") as directory:
        work = Path(directory)
        if mutation:
            inject(work, *mutation[:3])
        run_bounded([POWERSHELL, "-NoProfile", "-File", SUITE / "Measure-BecqCoverage.ps1",
                     "-RiskBuild", work], cwd=ROOT, timeout=300).check_returncode()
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
        result = run_bounded(args, cwd=work, stdout=subprocess.PIPE, stderr=subprocess.STDOUT,
                             timeout=180)
        output = result.stdout.decode("utf-8", errors="replace").replace("\r\n", "\n")
        if not mutation:
            print(output, flush=True)
            if result.returncode:
                sys.exit(result.returncode)
            return
        test, message = mutation[3:]
        # The standalone Amplituda assertions accumulate failures instead of throwing.
        lines = output.splitlines()
        prefix = "  FAIL: " if test == "MomentTests.TestPresetStopFollowsTheClock" else f"{args[2]}: "
        if result.returncode != 1 or args[2] not in lines or not any(
                line.startswith(prefix) and message in line for line in lines):
            sys.exit(f"Missing expected failure in {test}:\n{output}")
        # Emit the newline in the same write so parallel results keep their own lines.
        sys.stdout.write(f"Detected {test}: {message}\n")
        sys.stdout.flush()


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--mutations", action="store_true")
    parser.add_argument("--jobs", type=int, choices=range(1, 7), default=1,
                        help="parallel mutation builds in independent temporary directories")
    parser.add_argument("--window", action="store_true", help="check the real WinForms window in a disposable portable copy")
    parser.add_argument("--stress", action="store_true")
    parser.add_argument("--channel-limit", action="store_true", help="verify checked single-bin refusal separately")
    options = parser.parse_args()
    validate_registry()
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
        with ThreadPoolExecutor(max_workers=options.jobs) as pool:
            jobs = [pool.submit(run, mutation=case) for case in MUTATIONS]
            failed = 0
            for case, job in zip(MUTATIONS, jobs):
                try:
                    job.result()
                except (Exception, SystemExit) as exc:
                    print(f"FAILED {case[3]}: {exc}", flush=True)
                    failed += 1
        print(f"Controls detected: {len(jobs) - failed}/{len(jobs)}")
        sys.exit(int(failed != 0))
