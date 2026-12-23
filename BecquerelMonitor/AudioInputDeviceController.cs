using BecquerelMonitor.Properties;
using CoreAudioApi;
using System.Globalization;
using System;
using System.Diagnostics;
using System.Windows.Forms;
using System.Threading;
using WinMM;

namespace BecquerelMonitor
{
    // Token: 0x020000C4 RID: 196
    public class AudioInputDeviceController : DeviceController
    {
        private double? measurementDeadTime;
        private double warningFraction;

        // Token: 0x17000295 RID: 661
        // (get) Token: 0x0600096E RID: 2414 RVA: 0x000373D8 File Offset: 0x000355D8
        // (set) Token: 0x0600096F RID: 2415 RVA: 0x000373E0 File Offset: 0x000355E0
        public PulseDetector PulseDetector
        {
            get
            {
                return this.pulseDetector;
            }
            set
            {
                this.pulseDetector = value;
            }
        }

        /// <summary>
        /// ⛔ Все пять бед этого метода — СТАРТ измерения, и все пять без окон
        /// ОТКАЗЫВАЮТ броском (остаток `S100`, 28.08.2026). Данных ещё нет, терять
        /// нечего, а <c>false</c> читателя не имеет: см. разбор у
        /// <c>MeasurementController.StartRecording</c> — оконный вызывающий его
        /// игнорирует. Молчаливый <c>false</c> здесь означает спектр из одних
        /// нулей, поданный как измерение.
        ///
        /// ⚠ Бросок отсюда ловит <c>catch</c> в <c>MeasurementController.StartRecording</c>;
        /// он тоже переведён и без окон ПЕРЕБРАСЫВАЕТ, а не подменяет причину
        /// сообщением про Bluetooth.
        ///
        /// В окнах ничего не меняется: текст, заголовок и значок прежние.
        /// </summary>
        // Token: 0x06000970 RID: 2416 RVA: 0x000373EC File Offset: 0x000355EC
        public override bool StartMeasurement(ResultData resultData)
        {
            ResultDataStatus resultDataStatus = resultData.ResultDataStatus;
            if (resultDataStatus.Recording && resultDataStatus.WaveIn != null)
            {
                return false;
            }

            DeviceConfigInfo deviceConfig = resultData.DeviceConfig;
            if (!(deviceConfig.InputDeviceConfig is AudioInputDeviceConfig))
            {
                if (!AppUi.HasWindows)
                {
                    throw new InvalidOperationException(
                        "BecqMoni: audio input device \"" + deviceConfig.Name + "\" carries a "
                        + (deviceConfig.InputDeviceConfig == null
                            ? "<none>" : deviceConfig.InputDeviceConfig.GetType().Name)
                        + " instead of an AudioInputDeviceConfig - the measurement cannot start.");
                }
                AppUi.Report(Resources.ERRDeviceMismatchConfiguration, Resources.ErrorExclamation, MessageBoxIcon.None);
                return false;
            }

            AudioInputDeviceConfig audioInputDeviceConfig = (AudioInputDeviceConfig)deviceConfig.InputDeviceConfig;
            if (!PulseDetector.SupportsBitDepth(audioInputDeviceConfig.BitsPerSample))
            {
                string message = string.Format(CultureInfo.InvariantCulture, Resources.ERRPulseAudioBitDepth,
                    audioInputDeviceConfig.BitsPerSample);
                if (!AppUi.HasWindows) throw new InvalidOperationException(message);
                AppUi.Report(message, "", MessageBoxIcon.None);
                return false;
            }

            // A refused start can leave the previous input owned if its close also failed.
            ClosePreviousInput(resultDataStatus);
            WaveFormat waveFormat = this.ConstructWaveFormat(audioInputDeviceConfig);
            int deviceId = -1;
            WaveIn waveIn = null;
            try
            {
                deviceId = audioInputDeviceConfig.AudioInputDevice.DeviceId;
                waveIn = new WaveIn(deviceId);
            }
            catch (Exception ex)
            {
                if (!AppUi.HasWindows)
                {
                    throw new InvalidOperationException(
                        "BecqMoni: the audio input device could not be opened (id " + deviceId.ToString(CultureInfo.InvariantCulture) + ", "
                        + ex.GetType().Name + "): " + ex.Message
                        + " The measurement cannot start.", ex);
                }
                AppUi.Report(Resources.ERRAudioDeviceNotFound, "", MessageBoxIcon.None);
                return false;
            }
            resultDataStatus.WaveIn = waveIn;
            waveIn.BufferSize = waveFormat.SamplesPerSecond / 50 * 2;
            waveIn.BufferQueueSize = 50;
            try
            {
                if (!waveIn.SupportsFormat(waveFormat))
                {
                    if (!AppUi.HasWindows)
                    {
                        waveIn.Dispose();
                        throw new InvalidOperationException(
                            "BecqMoni: the audio input device does not support the requested format ("
                            + waveFormat.SamplesPerSecond + " Hz, " + waveFormat.BitsPerSample + " bit, "
                            + waveFormat.Channels + " ch) - the measurement cannot start.");
                    }
                    AppUi.Report(Resources.ERRNotSupportedWavFormat, "", MessageBoxIcon.None);
                    waveIn.Dispose();
                    return false;
                }
            }
            catch (MMSystemException ex)
            {
                if (!AppUi.HasWindows)
                {
                    waveIn.Dispose();
                    throw new InvalidOperationException(
                        "BecqMoni: the audio input device refused the format enquiry (MMSystemException): "
                        + ex.Message + " The measurement cannot start.", ex);
                }
                AppUi.Report(ex.Message, "", MessageBoxIcon.None);
                waveIn.Dispose();
                return false;
            }
            // An ASWF tab needs only channel counts. Retaining individual
            // pulses would grow a second, unbounded history for the entire run.
            this.pulseDetector.Pulses = resultData.MeasurementController?.Waterfall.Standalone == true
                ? null : resultData.PulseCollection;
            this.pulseDetector.Initialize(audioInputDeviceConfig, waveFormat, resultDataStatus.TimeInSamples);
            this.pulseDetector.EnergySpectrum = resultData.EnergySpectrum;
            double deadTime = audioInputDeviceConfig.DeadTime();
            if (audioInputDeviceConfig.AutoVolumeSetting)
            {
                try
                {
                    AudioEndpointVolume endpointVolume = this.audioVolumeController.FindDevice(deviceId)?.AudioEndpointVolume;
                    if (endpointVolume != null)
                    {
                        float previousVolume = endpointVolume.MasterVolumeLevelScalar;
                        endpointVolume.MasterVolumeLevelScalar = (float)audioInputDeviceConfig.Volume / 100f;
                        resultDataStatus.PreviousAudioVolume = previousVolume;
                        resultDataStatus.AudioVolumeEndpoint = endpointVolume;
                    }
                }
                catch (Exception)
                {
                }
            }
            try
            {
                waveIn.Open(waveFormat);
            }
            catch (Exception ex2)
            {
                RestoreInputVolume(resultDataStatus);
                if (!(ex2 is MMSystemException))
                {
                    throw;
                }
                if (!AppUi.HasWindows)
                {
                    waveIn.Dispose();
                    throw new InvalidOperationException(
                        "BecqMoni: the audio input device could not be opened for recording (MMSystemException): "
                        + ex2.Message + " The measurement cannot start.", ex2);
                }
                AppUi.Report(ex2.Message, "", MessageBoxIcon.None);
                waveIn.Dispose();
                return false;
            }
            // The open input and the pulse detector already use the settings selected at Start.
            this.measurementDeadTime = deadTime;
            warningFraction = resultData.DeviceConfig?.LiveTimeWarningFraction ?? 0;
            return this.BeginRecording(resultData, waveIn, deviceId);
        }

        /// <summary>
        /// ⛔ П305 (14.10.2026), решение Amber вопросником «По первому пакету данных
        /// (Рекомендую)» — «заодно так же звуковой вход». НАЧАЛО — ТОЛЬКО ПОСЛЕ
        /// ПРИНЯТОГО <c>waveIn.Start()</c>. Прежде «сейчас» ставилось до него, и
        /// отказ старта (`waveInStart`, находка П303 к `A321` (в)) оставлял
        /// загруженному файлу его отсчёты при начале «Пуска».
        ///
        /// Момент — сразу после <c>waveIn.Start()</c>, а не первый буфер: у звукового
        /// входа начало — ещё и ОТСЧЁТ ВРЕМЕНИ набора (такт окна считает
        /// <c>DateTime.Now − StartTime + TotalTime</c>, «Стоп» прибавляет
        /// <c>Now − StartTime</c>), а первые отсчёты первого буфера взяты с мига
        /// <c>waveInStart</c>; первый буфер пришёл бы на его длину позже (1/50 с) и
        /// с потока буферов.
        ///
        /// ⚠ Отказ <c>Start()</c> обязан и снять набор: с прежним, файловым началом
        /// такт окна счёл бы прошедшим всё время от начала файла (годы), уставка
        /// остановила бы «набор», и «Стоп» прибавил бы эти годы ко времени спектра.
        /// Снятие — тем же порядком, что у <see cref="StopMeasurement"/>, без
        /// времени; отказ уходит двери (<c>MeasurementController.StartRecording</c>)
        /// как был.
        /// </summary>
        bool BeginRecording(ResultData resultData, WaveIn waveIn, int deviceId)
        {
            ResultDataStatus resultDataStatus = resultData.ResultDataStatus;
            resultDataStatus.TimeInSamples = resultData.EnergySpectrum.NumberOfSamples;
            resultDataStatus.Recording = true;
            Interlocked.Exchange(ref limitTicks, 0);
            waveIn.DataReady += this.waveIn_DataReady;
            try
            {
                waveIn.Start();
            }
            catch (Exception)
            {
                resultDataStatus.AudioStartCleanupPending = true;
                resultDataStatus.Recording = false;
                this.measurementDeadTime = null;
                waveIn.DataReady -= this.waveIn_DataReady;
                try
                {
                    ClosePreviousInput(resultDataStatus);
                }
                catch (Exception ex)
                {
                    try
                    {
                        Trace.WriteLine("WaveIn cleanup after a refused start failed for input "
                            + deviceId.ToString(CultureInfo.InvariantCulture) + ": " + ex.Message);
                    }
                    catch (Exception)
                    {
                        // Keep the original Start error even if the trace listener fails.
                    }
                }
                RestoreInputVolume(resultDataStatus);
                throw;
            }
            resultData.StartTime = DateTime.Now;
            return true;
        }

        static void RestoreInputVolume(ResultDataStatus status)
        {
            AudioEndpointVolume endpointVolume = status.AudioVolumeEndpoint;
            status.AudioVolumeEndpoint = null;
            if (endpointVolume == null)
            {
                return;
            }

            try
            {
                // The input configuration or WinMM device IDs may have changed during recording.
                endpointVolume.MasterVolumeLevelScalar = status.PreviousAudioVolume;
            }
            catch (Exception ex)
            {
                try
                {
                    Trace.WriteLine("Audio input volume restore failed: " + ex.Message);
                }
                catch (Exception)
                {
                    // Preserve the outcome of the recording operation if logging also fails.
                }
            }
        }

        internal static void ClosePreviousInput(ResultDataStatus status)
        {
            if (status.WaveIn != null)
            {
                CloseInput(status.WaveIn);
            }
            status.WaveIn = null;
            status.AudioStartCleanupPending = false;
        }

        static void CloseInput(WaveIn waveIn)
        {
            try
            {
                waveIn.Stop();
                waveIn.Dispose();
            }
            catch (InvalidHandleException)
            {
                // A disconnected device can already have lost its handle.
                if (!waveIn.TryDiscardInvalidHandle())
                {
                    throw;
                }
                waveIn.Dispose();
            }
        }

        public override bool AttachToDevice(ResultData resultData)
        {
            return false;
        }

        public override void DetachFromDevice(ResultData resultData)
        {
            throw new NotImplementedException();
        }

        // Token: 0x06000971 RID: 2417 RVA: 0x000375D8 File Offset: 0x000357D8
        public WaveFormat ConstructWaveFormat(AudioInputDeviceConfig audioConfig)
        {
            return new WaveFormat
            {
                FormatTag = WaveFormatTag.Pcm,
                SamplesPerSecond = audioConfig.SamplesPerSecond,
                BitsPerSample = (short)audioConfig.BitsPerSample,
                Channels = 1
            };
        }

        // Stop joins the audio worker. Only the UI thread may perform it.
        private readonly object bufferLock = new object();
        private long limitTicks;
        internal bool LimitReached => Interlocked.Read(ref limitTicks) != 0;

        // Token: 0x06000972 RID: 2418 RVA: 0x00037618 File Offset: 0x00035818
        void waveIn_DataReady(object sender, DataReadyEventArgs e)
        {
            lock (bufferLock)
            {
                if (LimitReached) return;
                try
                {
                    this.pulseDetector.ProcessWaveData(e.Data);
                }
                catch (OverflowException)
                {
                    Interlocked.CompareExchange(ref limitTicks, DateTime.Now.Ticks, 0);
                }
            }
        }

        internal void ClearAudioSpectrum(ResultData data)
        {
            // Serialize the entire reset, including an unfinished trigger, with
            // the callback. Never hold this lock while joining the worker.
            lock (bufferLock)
            {
                data.EnergySpectrum.Initialize();
                data.PulseCollection.Clear();
                if (pulseDetector is CorrelativePulseDetector detector) detector.ResetAfterClear();
                data.ResultDataStatus.TimeInSamples = 0;
                data.StartTime = DateTime.Now;
            }
        }

        // Token: 0x06000973 RID: 2419 RVA: 0x0003762C File Offset: 0x0003582C
        public override void StopMeasurement(ResultData resultData)
        {
            ResultDataStatus status = resultData.ResultDataStatus;
            if (!status.Recording)
            {
                return;
            }

            WaveIn waveIn = status.WaveIn;
            if (!status.AudioStopRequestedAt.HasValue)
            {
                status.AudioStopRequestedAt = DateTime.Now;
            }
            DateTime stopRequestedAt = status.AudioStopRequestedAt.Value;

            // Keep the subscription and the input until the final buffer has been
            // processed and the device has closed. A failed Stop can be retried.
            CloseInput(waveIn);
            waveIn.DataReady -= this.waveIn_DataReady;

            long limit = Interlocked.Read(ref limitTicks);
            if (limit != 0 && limit < stopRequestedAt.Ticks)
                stopRequestedAt = new DateTime(Math.Max(limit, resultData.StartTime.Ticks), DateTimeKind.Local);
            status.TotalTime += stopRequestedAt - resultData.StartTime;
            status.ElapsedTime = status.TotalTime;
            status.TimeInSamples = this.pulseDetector.TimeInSamples;
            resultData.EndTime = stopRequestedAt;
            resultData.EnergySpectrum.NumberOfSamples = status.TimeInSamples;
            this.SetMeasurementTimes(resultData.EnergySpectrum, status.TotalTime.TotalSeconds);
            status.Recording = false;
            status.WaveIn = null;
            status.AudioStopRequestedAt = null;
            RestoreInputVolume(status);
        }

        internal void SetMeasurementTimes(EnergySpectrum spectrum, double measurementSeconds)
        {
            spectrum.SetCalculatedLiveTime(measurementSeconds,
                this.measurementDeadTime.GetValueOrDefault(), warningFraction);
        }

        internal double? GetMeasurementDeadTime(EnergySpectrum spectrum)
        {
            return ReferenceEquals(this.pulseDetector?.EnergySpectrum, spectrum) ? this.measurementDeadTime : null;
        }

        // Token: 0x06000974 RID: 2420 RVA: 0x0003772C File Offset: 0x0003592C
        /// <summary>
        /// ⛔ `AMBER163`, 05.10.2026. «Очистить» во время набора обязано сбросить
        /// НАЧАЛО ОТСЧЁТА ВРЕМЕНИ, а не только счёт. Прежде метод был пуст:
        /// <c>DCControlPanel.ClearMeasurementResult</c> обнулял
        /// <c>TotalTime</c>/<c>ElapsedTime</c>, но следующий же такт
        /// (<c>MeasurementController.OnTimer</c>) считал время звукового входа
        /// как <c>DateTime.Now - StartTime + TotalTime</c> — снова от Start.
        /// Start, 10 мин, Clear, ещё 10 мин, Stop давали отсчёты за 10 мин при
        /// <c>MeasurementTime</c> 20 мин: cps и Бк занижены вдвое, и число
        /// уходило в файл. У AtomSpectra, RadiaCode и Obsidian сброс
        /// <c>StartTime</c> стоял здесь всегда.
        ///
        /// ⚠ Только во время набора: остановленный набор время не копит, а
        /// следующий Start ставит <c>StartTime</c> сам (<see cref="StartMeasurement"/>).
        /// </summary>
        public override void ClearMeasurementResult(ResultData resultData)
        {
            if (resultData != null && resultData.ResultDataStatus != null && resultData.ResultDataStatus.Recording)
            {
                resultData.StartTime = DateTime.Now;
            }
        }

        // Token: 0x04000543 RID: 1347
        AudioVolumeController audioVolumeController = new AudioVolumeController();

        // Token: 0x04000544 RID: 1348
        PulseDetector pulseDetector = new CorrelativePulseDetector();
    }
}
