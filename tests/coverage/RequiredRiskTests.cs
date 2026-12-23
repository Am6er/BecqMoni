using System;
using System.Collections.Generic;
using System.Reflection;

// Stable baseline for RISKS.md. A renamed or removed method breaks the build.
// A changed discovery filter must also fail, even if another test replaces it.
static class RequiredRiskTests
{
    static readonly Action[] Required = {
        // 01. Spectrum files
        RiskTests.TestAtomicFailure,
        RiskTests.TestSnapshotXml,
        StorageRiskTests.TestAtomicProcessCrash,
        StorageRiskTests.TestLegacyIndependentXml,
        StorageRiskTests.TestMalformedXmlAndChannelLengths,
        StorageRiskTests.TestAutoSaveLockedPreservesPrevious,
        StorageRiskTests.TestDiskFullAndBackup,
        PipelineRiskTests.TestLateCsvFailureAndRetry,
        // 02. Device protocols
        BleRiskTests.TestRadiaCodeBlocks,
        BleRiskTests.TestObsidianPayload,
        DeviceRiskTests.TestUsbAtomicLimit,
        DeviceRiskTests.TestSerialAtomicLimit,
        RiskTests.TestUsbReplay,
        StreamContractRiskTests.TestRestFoldedChannelReplacement,
        StreamContractRiskTests.TestRestConcurrentSnapshotsAndEpoch,
        VcpRiskTests.TestVcpReplay,
        VcpRiskTests.TestVcpDisconnectBoundaries,
        VcpRiskTests.TestVcpLostStatusAndPrefix,
        VcpRiskTests.TestVcpNewPrefix,
        VcpRiskTests.TestVcpRawRegression,
        VcpRiskTests.TestFoldLimit,
        VcpRiskTests.TestQueuedSnapshot,
        VcpRiskTests.TestUnconfirmedClear,
        VcpRiskTests.TestTcpProbeAndDisconnect,
        VcpRiskTests.TestQueuedTcpSnapshot,
        // 03. Pulse detection
        AudioRiskTests.TestPulsePartitions,
        AudioRiskTests.TestClearDuringPulse,
        RiskTests.TestPulseEdges,
        StreamContractRiskTests.TestPulseShortBufferHistory,
        // 04. Accumulation
        AudioRiskTests.TestAudioStopOnLimit,
        DeviceRiskTests.TestDeferredLimitWarning,
        RiskTests.TestChannelLimit,
        StreamContractRiskTests.TestAudioTotalLimitBeforePublication,
        // 05. Energy calibration
        AnalysisRiskTests.TestCalibrationGrid,
        AnalysisRiskTests.TestCalibrationLimits,
        NumericalContractRiskTests.TestConcaveEnergyScale,
        // 06. FWHM
        RiskTests.TestWidthAndScale,
        NumericalContractRiskTests.TestQuadraticWidthRebin,
        // 07. Peak search
        AnalysisRiskTests.TestPeakRecovery,
        AnalysisRiskTests.TestPoissonPeakDiscrimination,
        NumericalContractRiskTests.TestPeakOnSlopedContinuum,
        // 08. FSA
        AnalysisRiskTests.TestFsaStatistics,
        AnalysisRiskTests.TestFsaUnreliableExposure,
        AnalysisRiskTests.TestFsaKnownMixture,
        AnalysisRiskTests.TestFsaBlank,
        AnalysisRiskTests.TestFsaSingleAndAbsentComponent,
        RiskTests.TestFsaUnits,
        NumericalContractRiskTests.TestFsaEfficiencyLineRatios,
        // 09. Spectrograms
        RecordingRiskTests.TestProcessCrashAndResume,
        RecordingRiskTests.TestCorruptRowPreservesFile,
        RecordingRiskTests.TestApplicationSumCancellation,
        RecordingRiskTests.TestDeviceClockStartup,
        RecordingRiskTests.TestApplicationRecordingRecoveryAndContinuation,
        StreamContractRiskTests.TestWaterfallObservedIdentity,
        StreamContractRiskTests.TestWaterfallDecreaseBeforeBoundary,
        // 10. Spectrum arithmetic
        ArithmeticRiskTests.TestCombineAtomic,
        ArithmeticRiskTests.TestCombineRefusals,
        ArithmeticRiskTests.TestCombineWithOverload,
        ArithmeticRiskTests.TestCombineDifferentScales,
        ArithmeticRiskTests.TestNormalizeLimit,
        ArithmeticRiskTests.TestResamplingLimit,
        ArithmeticRiskTests.TestQuadraticRebin,
        RiskTests.TestRebin,
        // 11. Background
        RiskTests.TestBackgroundNoise,
        StorageRiskTests.TestBackgroundTransaction,
        PipelineRiskTests.TestRebinThenSubtract,
        // 12. Live and dead time
        ExposureRiskTests.TestShortOverload,
        ExposureRiskTests.TestRestReplacement,
        ExposureRiskTests.TestHardwareExposure,
        ExposureRiskTests.TestExposureWindows,
        OutputRiskTests.TestSaturationDownstream,
        // 13. ROI
        OutputRiskTests.TestSelectionIncludesEdgeChannels,
        NumericalContractRiskTests.TestRoiBackgroundVariance,
        NumericalContractRiskTests.TestRoiDetectionLimits,
        // 14. Activity and dose
        OutputRiskTests.TestActivityAndVolume,
        OutputRiskTests.TestSelectionActivityAndVolume,
        OutputRiskTests.TestDoseMonoenergeticAndCurveChange,
        OutputRiskTests.TestDoseMixtureAndContinuum,
        OutputRiskTests.TestDoseChannelBoundaries,
        RiskTests.TestActivity,
        NumericalContractRiskTests.TestDoseDistanceAndExposure,
        // 15. Efficiency and response
        AnalysisRiskTests.TestEfficiencyAndMatrix,
        AnalysisRiskTests.TestMatrixBinding,
        NumericalContractRiskTests.TestEfficiencyFloorAndLineCoefficient,
        NumericalContractRiskTests.TestResponseMatrixInterpolatedFeatures,
        // 16. Configuration
        OutputRiskTests.TestLegacyConfigAndLockedReplacement,
        OutputRiskTests.TestFutureConfigSections,
        PipelineRiskTests.TestWarningConfigToMeasurement,
        // 17. Concurrency and cancellation
        DeviceRiskTests.TestCloseOvertakesStop,
        RecordingRiskTests.TestParallelSnapshotsAndCancellation,
        RiskTests.TestLeaseRace,
        StreamContractRiskTests.TestConcurrentDiagnosticLeaseSets,
        // 18. Reports and export
        ExportExposureRiskTests.TestExposureExportRoundTrip,
        OutputRiskTests.TestCsvWithBackgroundAndRetry,
        OutputRiskTests.TestMeasuredWorkbook,
        OutputRiskTests.TestWorkbookRowsAndRetry,
        PipelineRiskTests.TestCountsThroughNativeAndN42,
        PipelineRiskTests.TestInactiveBackgroundExportGuard,
    };

    internal static void Verify(HashSet<MethodInfo> executed, bool stress)
    {
        foreach (Action test in Required) Require(executed, test);
        if (stress) Require(executed, RecordingRiskTests.TestAcceleratedDay);
    }

    static void Require(HashSet<MethodInfo> executed, Action test)
    {
        if (!executed.Contains(test.Method))
            throw new InvalidOperationException("Missing required test: " +
                test.Method.DeclaringType.Name + "." + test.Method.Name);
    }
}
