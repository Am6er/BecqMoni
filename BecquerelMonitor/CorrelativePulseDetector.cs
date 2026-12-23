using System;
using WinMM;

namespace BecquerelMonitor
{
    // Token: 0x02000096 RID: 150
    public class CorrelativePulseDetector : PulseDetector
    {
        // Token: 0x0600074A RID: 1866 RVA: 0x0002A1A8 File Offset: 0x000283A8
        public override void Initialize(AudioInputDeviceConfig config, WaveFormat waveFormat, long timeInSamples)
        {
            PRAHomageMethodConfig prahomageMethodConfig = (PRAHomageMethodConfig)config.PulseDetectionMethodConfig;
            this.lowerThreshold = prahomageMethodConfig.LowerThreshold;
            this.upperThreshold = prahomageMethodConfig.UpperThreshold;
            this.pulseShapeSize = prahomageMethodConfig.PulseShapeSize;
            this.peakIndex = prahomageMethodConfig.PeakIndex;
            this.correlationThreshold = prahomageMethodConfig.PulseThreshold;
            this.idealPulseShape = (double[])prahomageMethodConfig.PulseShape.Clone();
            this.pulseShape = new double[this.pulseShapeSize];
            this.peakPulseShape = new double[this.pulseShapeSize];
            this.goodPulseShape = new double[this.pulseShapeSize];
            this.badPulseShape = new double[this.pulseShapeSize];
            this.state = CorrelativePulseDetector.DetectionState.Ready;
            this.previousWaveData = null;
            base.Initialize(config, waveFormat, timeInSamples);
        }

        internal void ResetAfterClear()
        {
            this.state = DetectionState.Ready;
            this.previousWaveData = null;
            this.timeInSamples = 0;
        }

        // Token: 0x0600074B RID: 1867 RVA: 0x0002A274 File Offset: 0x00028474
        public override void DetectPulse(double[] waveData)
        {
            this.waveData = waveData;
            for (int i = -this.pulseShapeSize + 1; i <= waveData.Length - this.pulseShapeSize; i++)
            {
                if (i < 0)
                {
                    if (this.previousWaveData != null && this.previousWaveData.Length + i >= 0)
                    {
                        for (int j = 0; j < this.pulseShapeSize; j++)
                        {
                            if (i + j < 0)
                            {
                                this.pulseShape[j] = this.previousWaveData[this.previousWaveData.Length + i + j];
                            }
                            else
                            {
                                this.pulseShape[j] = waveData[i + j];
                            }
                        }
                        this.ProcessPulseTrigger();
                    }
                }
                else
                {
                    for (int k = 0; k < this.pulseShapeSize; k++)
                    {
                        this.pulseShape[k] = waveData[i + k];
                    }
                    this.ProcessPulseTrigger();
                }
                this.timeInSamples += 1L;
            }
            // A short final buffer can contain less than one template.
            // Retain the last size-1 samples even across several such buffers.
            int keep = Math.Min(this.previousWaveData?.Length ?? 0, Math.Max(0, this.pulseShapeSize - 1 - waveData.Length));
            int take = Math.Min(waveData.Length, this.pulseShapeSize - 1);
            double[] tail = new double[keep + take];
            if (keep > 0) Array.Copy(this.previousWaveData, this.previousWaveData.Length - keep, tail, 0, keep);
            Array.Copy(waveData, waveData.Length - take, tail, keep, take);
            this.previousWaveData = tail;
        }

        // Token: 0x0600074C RID: 1868 RVA: 0x0002A370 File Offset: 0x00028570
        void ProcessPulseTrigger()
        {
            this.height = this.PulseHeight(this.pulseShape);
            switch (this.state)
            {
                case CorrelativePulseDetector.DetectionState.Ready:
                    if (this.height >= this.lowerThreshold)
                    {
                        this.peakHeight = this.height;
                        this.width = 1;
                        this.pulseShape.CopyTo(this.peakPulseShape, 0);
                        this.state = CorrelativePulseDetector.DetectionState.Triggered;
                        return;
                    }
                    break;
                case CorrelativePulseDetector.DetectionState.Triggered:
                    if (this.height >= this.lowerThreshold)
                    {
                        if (this.height > this.peakHeight)
                        {
                            this.peakHeight = this.height;
                            this.pulseShape.CopyTo(this.peakPulseShape, 0);
                        }
                        this.width++;
                        return;
                    }
                    if (this.peakHeight < this.upperThreshold)
                    {
                        this.ProcessPulse();
                    }
                    else
                    {
                        // ⛔ П313 (15.10.2026). Импульс ВЫШЕ верхнего порога высоты (и
                        //    зашкаливший: его высота свёртки за 100) в спектр не идёт, но
                        //    детектор он занимал так же, как принятый, — значит, он
                        //    обязан попасть в TotalPulseCount: живое время звукового
                        //    входа — LiveTime.Calculate(T, TotalPulseCount, DeadTime()).
                        //    Прежде такой импульс не считался вовсе, его мёртвое время
                        //    терялось, живое время выходило больше настоящего, и
                        //    скорость счёта и Бк — меньше: замер P313AudioPulseProbe,
                        //    раздел U (порог 50, половина событий выше него) — линия
                        //    −7 % при 300 имп/с, −21 % при 1000 имп/с. Соглашение то же,
                        //    что у AmplitudaUSB («TotalPulseCount takes EVERY device
                        //    event, including those cut by the thresholds») и AtomSpectra
                        //    (sum + InvalidPulses): такой импульс виден на панели
                        //    «Invalid», как и отбракованный по форме.
                        this.energySpectrum.TotalPulseCount = checked(this.energySpectrum.TotalPulseCount + 1);
                    }
                    this.state = CorrelativePulseDetector.DetectionState.Ready;
                    break;
                default:
                    return;
            }
        }

        // Token: 0x0600074D RID: 1869 RVA: 0x0002A454 File Offset: 0x00028654
        void ProcessPulse()
        {
            long total = checked(this.energySpectrum.TotalPulseCount + 1);
            bool flag = this.Discriminate(this.peakPulseShape, this.pulseShapeSize);
            if (flag)
            {
                this.energySpectrum.Increment(this.peakHeight);
                this.pulses?.Add(new Pulse(this.timeInSamples, this.peakHeight, this.width));
            }
            this.energySpectrum.TotalPulseCount = total;
            if (this.doUpdatePulseView)
            {
                if (flag)
                {
                    this.peakPulseShape.CopyTo(this.goodPulseShape, 0);
                    if (this.pulseView != null)
                    {
                        this.pulseView.PulseShape = this.goodPulseShape;
                        this.pulseView.PulseShapeSize = this.pulseShapeSize;
                        this.pulseView.PeakIndex = this.peakIndex;
                        this.pulseView.PulseHeight = this.peakHeight;
                        this.pulseView.IsValidPulse = true;
                        return;
                    }
                }
                else
                {
                    this.peakPulseShape.CopyTo(this.badPulseShape, 0);
                    if (this.ngPulseView != null)
                    {
                        this.ngPulseView.PulseShape = this.badPulseShape;
                        this.ngPulseView.PulseShapeSize = this.pulseShapeSize;
                        this.ngPulseView.PeakIndex = this.peakIndex;
                        this.ngPulseView.PulseHeight = this.peakHeight;
                        this.ngPulseView.IsValidPulse = false;
                    }
                }
            }
        }

        // Token: 0x0600074E RID: 1870 RVA: 0x0002A5B4 File Offset: 0x000287B4
        double PulseHeight(double[] shape)
        {
            double restored_summ = 0.0;
            for (int i = 0; i < this.pulseShapeSize; i++)
            {
                restored_summ += shape[i] * this.idealPulseShape[i];
            }
            return restored_summ;
        }

        // Token: 0x0600074F RID: 1871 RVA: 0x0002A5F8 File Offset: 0x000287F8
        double CalcExamination(double[] pulseShape, int offset, int size)
        {
            double num = 0.0;
            for (int i = 0; i < this.pulseShapeSize; i++)
            {
                double num2 = (i + offset < size) ? pulseShape[i + offset] : 0.0;
                double num3 = this.idealPulseShape[i];
                double num4 = (num2 - num3) * (num2 - num3);
                num += num4;
            }
            return num;
        }

        // Calculate Pearson correlation coefficient and compare it with correlationThreshold
        bool Discriminate(double[] pulseShape, int size)
        {
            double med_pulseShape = 0.0;
            double med_idealPulseShape = 0.0;
            for (int i = 0; i < this.pulseShapeSize; i++)
            {
                med_pulseShape += (i < size) ? pulseShape[i] : 0.0;
                med_idealPulseShape += this.idealPulseShape[i];
            }
            med_pulseShape /= (double)this.pulseShapeSize;
            med_idealPulseShape /= (double)this.pulseShapeSize;
            double covariance = 0.0;
            double variance_pulseShape = 0.0;
            double variance_idealPulseShape = 0.0;
            for (int j = 0; j < this.pulseShapeSize; j++)
            {
                covariance += (pulseShape[j] - med_pulseShape) * (this.idealPulseShape[j] - med_idealPulseShape);
                variance_pulseShape += (pulseShape[j] - med_pulseShape) * (pulseShape[j] - med_pulseShape);
                variance_idealPulseShape += (this.idealPulseShape[j] - med_idealPulseShape) * (this.idealPulseShape[j] - med_idealPulseShape);
            }
            double pearson_corr_coeff = 0.0;
            if (variance_pulseShape != 0.0 && variance_idealPulseShape != 0.0)
            {
                pearson_corr_coeff = covariance / Math.Sqrt(variance_pulseShape) / Math.Sqrt(variance_idealPulseShape);
            }
            return pearson_corr_coeff > this.correlationThreshold;
        }

        // Token: 0x040003AF RID: 943
        CorrelativePulseDetector.DetectionState state;

        // Token: 0x040003B0 RID: 944
        double lowerThreshold = 1.0;

        // Token: 0x040003B1 RID: 945
        double upperThreshold = 100.0;

        // Token: 0x040003B2 RID: 946
        double correlationThreshold = 0.60000002384185791;

        // Token: 0x040003B3 RID: 947
        int pulseShapeSize = 16;

        // Token: 0x040003B4 RID: 948
        int peakIndex = 8;

        // Token: 0x040003B5 RID: 949
        double[] idealPulseShape;

        // Token: 0x040003B6 RID: 950
        double[] waveData;

        // Token: 0x040003B7 RID: 951
        double[] previousWaveData;

        // Token: 0x040003B8 RID: 952
        double[] pulseShape;

        // Token: 0x040003B9 RID: 953
        double[] peakPulseShape;

        // Token: 0x040003BA RID: 954
        double[] goodPulseShape;

        // Token: 0x040003BB RID: 955
        double[] badPulseShape;

        // Token: 0x040003BC RID: 956
        double height;

        // Token: 0x040003BD RID: 957
        double peakHeight;

        // Token: 0x040003BE RID: 958
        int width;

        // Token: 0x02000223 RID: 547
        enum DetectionState
        {
            // Token: 0x04000D89 RID: 3465
            Ready,
            // Token: 0x04000D8A RID: 3466
            Triggered
        }
    }
}
