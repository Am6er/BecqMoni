using BecquerelMonitor.Properties;
using System;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Windows.Forms;

namespace BecquerelMonitor
{
    class AtomSpectraDeviceController : DeviceController, IDisposable
    {
        private PulseDetector pulseDetector = new PulseDetector();
        private ResultDataStatus resultDataStatus = null;
        private bool new_document_created = false;
        internal bool ResetAtStart { get; private set; }
        private string deviceGuid;
        private ResultData resultData;
        private AtomSpectraVCPIn subscribedInput;
        private AtomSpectraVCPInDataReadyArgs latestSnapshot;
        private readonly DeferredDeviceStop deferredStop = new DeferredDeviceStop();
        private DateTime stopSentAt;
        private bool missingStoppedSnapshot;

        public override bool StopInProgress => deferredStop.Pending;
        internal override bool DeferredStopPending => deferredStop.Pending;

        public AtomSpectraDeviceController()
        {
            new_document_created = true;
        }

        private object snapshotLock;
        private object SnapshotLock => LazyInitializer.EnsureInitialized(ref snapshotLock);

        private void SubscribeToData(AtomSpectraVCPIn input)
        {
            lock (SnapshotLock)
            {
                if (subscribedInput != null) subscribedInput.DataReady -= DataIn_DataReady;
                latestSnapshot = null;
                subscribedInput = input;
                if (input == null) return;
                input.BeginSeries();
                input.DataReady += DataIn_DataReady;
            }
        }

        public double getCPS()
        {
            if (deviceGuid != null)
            {
                return AtomSpectraVCPIn.getInstance(deviceGuid).CPS;
            }
            return 0;
        }

        public string getTemp()
        {
            if (deferredStop.Pending) return "--";
            if (deviceGuid != null)
            {
                // `AMBER166`: у потерянного порта ответа не будет — не ждать
                //   его 4 с на потоке окна.
                if (AtomSpectraVCPIn.IsPortLost(deviceGuid))
                {
                    return "--";
                }
                try
                {
                    var device = AtomSpectraVCPIn.getInstance(deviceGuid);
                    if (!Monitor.TryEnter(device.CommandSync)) return "--";
                    try
                    {
                        if (!MeasurementController.TryAcquireVcpCommandLease(deviceGuid, device.COMPort,
                            this.resultData?.MeasurementController, out string leaseKey)) return "--";
                        try
                        {
                            device.sendCommand("-inf");
                            string response = device.ReadQueryReply("-inf", 4000);
                            return response.Split(new string[] { "T1 " }, StringSplitOptions.None)[1].Split(' ')[0];
                        }
                        finally
                        {
                            if (leaseKey != null) MeasurementController.ReleaseTroubleshootLease(leaseKey);
                        }
                    }
                    finally { Monitor.Exit(device.CommandSync); }
                } catch (Exception)
                {
                    return "--";
                }
            }
            return "--";
        }

        /// <summary>
        /// ⛔ `AMBER127` (П170, 28.09.2026): МЁРТВОЕ ВРЕМЯ — ИЗ ПРИБОРА ПРИ
        /// ПОДКЛЮЧЕНИИ, А НЕ ТОЛЬКО КНОПКОЙ. Умолчание конфигурации — 0, и
        /// пока человек не нажал «Обновить мёртвое время», живое время
        /// считалось равным полному (<c>LiveTime.Calculate</c> при τ = 0):
        /// активности, дозы и скорости занижены на R·τ — у ASN16 с τ = 14 мкс
        /// при 608 имп/с −0.85 %, при 10 кимп/с −14 % (`CalibPeaksProbeP170
        /// --dt`). В корпусе у 10 спектров AtomSpectra LT = T.
        ///
        /// Ответ `-inf` прибор даёт и во время набора (тем же вызовом берёт
        /// температуру <see cref="getTemp"/>), поэтому вопрос задаётся сразу
        /// после принятого старта. Годный ответ ставит τ конфигурации
        /// документа — её читают живое время (<c>MeasurementController</c>),
        /// доля мёртвого времени и FSA; живое время пересчитывается целиком от
        /// начала набора, так что поправка ложится на всё измерение. Отказ
        /// (нет ответа, ответ не того вида) τ НЕ трогает: остаётся прежнее,
        /// нажатое кнопкой, и причина уходит в Trace.
        /// </summary>
        void RefreshDeadTimeFromDevice(ResultData resultData)
        {
            try
            {
                AtomSpectraDeviceConfig config = resultData.DeviceConfig.InputDeviceConfig as AtomSpectraDeviceConfig;
                if (config == null)
                {
                    return;
                }
                AtomSpectraVCPIn device = AtomSpectraVCPIn.getInstance(resultData.DeviceConfig.Guid);
                string reply;
                lock (device.CommandSync)
                {
                    device.sendCommand("-inf");
                    reply = device.ReadQueryReply("-inf", 2000);
                }
                double tau = AtomSpectraDeviceConfig.DeadTimeFromInfo(reply, out string why);
                if (double.IsNaN(tau))
                {
                    System.Diagnostics.Trace.WriteLine("AtomSpectra: dead time not read at connect, kept "
                        + config.DeadTimeValue.ToString("R", System.Globalization.CultureInfo.InvariantCulture) + " s: " + why);
                    return;
                }
                if (tau != config.DeadTimeValue)
                {
                    System.Diagnostics.Trace.WriteLine("AtomSpectra: dead time from device "
                        + tau.ToString("R", System.Globalization.CultureInfo.InvariantCulture) + " s (was "
                        + config.DeadTimeValue.ToString("R", System.Globalization.CultureInfo.InvariantCulture) + " s)");
                    config.DeadTimeValue = tau;
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Trace.WriteLine("AtomSpectra: dead time not read at connect: " + ex.Message);
            }
        }

        internal bool UpdatesPaused { get; private set; }

        public override void ClearMeasurementResult(ResultData resultData)
        {
            TryClearMeasurementResult(resultData);
        }

        internal override bool TryClearMeasurementResult(ResultData resultData)
        {
            if (deferredStop.Pending) return false;
            if (deviceGuid == null) return true;
            // P267: a stopped document must never reset a neighbour's acquisition.
            bool switched = !string.Equals(deviceGuid, resultData.DeviceConfig?.Guid, StringComparison.Ordinal);
            if (switched || MeasurementController.IsDeviceLeasedByOther(deviceGuid, resultData.MeasurementController))
            {
                // A local Clear explicitly discards the old document. A reset
                // still in doubt on A cannot block a subsequent start on B.
                if (switched) UpdatesPaused = false;
                resultData.StartTime = DateTime.Now;
                return true;
            }

            var device = AtomSpectraVCPIn.tryGetInstance(deviceGuid);
            bool recording = resultData.ResultDataStatus.Recording;
            if (recording) SubscribeToData(null);
            bool confirmed = false;
            if (device != null && !device.PortLost)
            {
                lock (device.CommandSync)
                {
                    if (MeasurementController.TryAcquireVcpCommandLease(deviceGuid, device.COMPort,
                        resultData.MeasurementController, out string leaseKey))
                    {
                        try
                        {
                            device.sendCommand("-rst");
                            confirmed = device.waitForAnswer("-ok", 1000);
                        }
                        finally
                        {
                            if (leaseKey != null) MeasurementController.ReleaseTroubleshootLease(leaseKey);
                        }
                    }
                }
            }

            // A missing acknowledgement can mean either a lost command or a lost
            // reply. Neither a reset nor a continuation is safe to assume.
            UpdatesPaused = !confirmed;
            if (!confirmed)
            {
                AppUi.Report(Resources.ERRVcpResetUnconfirmed, Resources.ErrorDialogTitle, MessageBoxIcon.Warning);
                return false;
            }
            if (recording) SubscribeToData(device);
            resultData.StartTime = DateTime.Now;
            return true;
        }

        private bool CanStart()
        {
            if (deferredStop.Pending) return false;
            if (!UpdatesPaused) return true;
            AppUi.Report(Resources.ERRVcpResetUnconfirmed, Resources.ErrorDialogTitle, MessageBoxIcon.Warning);
            return false;
        }

        public override bool StartMeasurement(ResultData resultData)
        {
            if (!CanStart()) return false;
            SubscribeToData(null);
            ResultDataStatus resultDataStatus = resultData.ResultDataStatus;
            this.resultData = resultData;
            deviceGuid = resultData.DeviceConfig?.Guid;
            this.resultDataStatus = resultDataStatus;
            if (resultData.DeviceConfig?.InputDeviceConfig?.GetType() == typeof(AtomSpectraDeviceConfig))
            {
                this.pulseDetector.Pulses = resultData.PulseCollection;
                this.pulseDetector.EnergySpectrum = resultData.EnergySpectrum;
                AtomSpectraDeviceConfig deviceConfig = (AtomSpectraDeviceConfig)resultData.DeviceConfig.InputDeviceConfig;
                DeviceConfigInfo dci;
                // (`AMBER201`, подозрение полосы 3) прибор могли удалить в форме приборов — голый индексатор бросал KeyNotFoundException, а сторож ниже ждал null
                DeviceConfigManager.GetInstance().DeviceConfigMap.TryGetValue(resultData.DeviceConfig.Guid ?? "", out dci);
                if (!CheckChannelCount(resultData, dci))
                    return false;
                if (dci != null && (dci.InputDeviceConfig is AtomSpectraDeviceConfig))
                {
                    AtomSpectraDeviceConfig dc = (AtomSpectraDeviceConfig)dci.InputDeviceConfig;
                    AtomSpectraVCPIn.getInstance(deviceGuid).setPort(dc.ComPortName, dc.BaudRate);
                }
                else
                {
                    AtomSpectraVCPIn.getInstance(resultData.DeviceConfig.Guid).setPort(deviceConfig.ComPortName, deviceConfig.BaudRate);
                }

                //AtomSpectraVCPIn.getInstance(resultData.DeviceConfig.Guid).PortFailure += AtomSpectraDeviceController_PortFailure;
                // ⛔ `AMBER166` (05.10.2026, решение Amber «Статус «порт потерян»»): подписка
                //   остаётся снятой — обрыв порта набор НЕ останавливает; признак
                //   `AtomSpectraVCPIn.IsPortLost` читает строка состояния окна.
                bool commands_accepted = true;
                ResetAtStart = new_document_created;
                if (new_document_created)
                {
                    AtomSpectraVCPIn.getInstance(resultData.DeviceConfig.Guid).sendCommand("-sto");
                    commands_accepted &= AtomSpectraVCPIn.getInstance(resultData.DeviceConfig.Guid).waitForAnswer("-ok", 1000);
                    AtomSpectraVCPIn.getInstance(resultData.DeviceConfig.Guid).sendCommand("-rst");
                    commands_accepted &= AtomSpectraVCPIn.getInstance(resultData.DeviceConfig.Guid).waitForAnswer("-ok", 1000); 
                }
                SubscribeToData(AtomSpectraVCPIn.getInstance(deviceGuid));
                AtomSpectraVCPIn.getInstance(resultData.DeviceConfig.Guid).sendCommand("-sta");
                // Slow baudrates support
                // Expected: "Warning: silent mode forced due to low interface speed-ok"
                AtomSpectraDeviceConfig devconfig = (AtomSpectraDeviceConfig)resultData.DeviceConfig.InputDeviceConfig;
                if (devconfig.BaudRate == 38400 || devconfig.BaudRate == 115200)
                {
                    commands_accepted &= AtomSpectraVCPIn.getInstance(resultData.DeviceConfig.Guid).waitForAnswer("Warning: silent mode forced due to low interface speed-ok", 2000);
                } else
                {
                    commands_accepted &= AtomSpectraVCPIn.getInstance(resultData.DeviceConfig.Guid).waitForAnswer("-ok", 1000);
                }
                // ⛔ П303 (14.10.2026): НАЧАЛО — ТОЛЬКО ПРИНЯТОМУ ПУСКУ. Прежде «сейчас»
                //    ставилось и тогда, когда прибор не ответил и пуск отказан, — у
                //    загруженного файла известное начало переписывалось, отсчёты же
                //    оставались файловыми (проба П300, случай A6: Cs-137 ×1.063838 вместо
                //    ×1.000009), и после «Сохранить» настоящее начало терялось. Отказ
                //    документ не трогает; принятый пуск — как был, побайтно
                //    (`RefusedStartProbeP303`). Продолжение (`new_document_created == false`)
                //    не тронуто: решение Amber 14.10.2026 «Оставить как есть».
                if (new_document_created && commands_accepted)
                {
                    resultData.StartTime = DateTime.Now;
                    new_document_created = false;
                }
                resultDataStatus.Recording = commands_accepted;
                if (commands_accepted)
                {
                    this.RefreshDeadTimeFromDevice(resultData);
                    return true;
                }
            }
            // СТАРТ измерения: порт не ответил, либо конфигурация не та вовсе.
            // Данных ещё нет; без окон — ОТКАЗ, а не `false` (см. разбор у
            // `MeasurementController.StartRecording`: `false` тут никто не читает).
            if (!AppUi.HasWindows)
            {
                throw new InvalidOperationException(
                    "BecqMoni: AtomSpectra did not start the measurement on \""
                    + (resultData.DeviceConfig == null ? "<none>" : resultData.DeviceConfig.Name)
                    + "\": the port gave no expected answer, or the configuration is a "
                    + (resultData.DeviceConfig == null || resultData.DeviceConfig.InputDeviceConfig == null
                        ? "<none>" : resultData.DeviceConfig.InputDeviceConfig.GetType().Name)
                    + " and not an AtomSpectraDeviceConfig. A headless run must not continue with an empty spectrum.");
            }
            AppUi.Report(Resources.ERRReadDataFromPort_Empty, Resources.ErrorString, MessageBoxIcon.Error);
            return false;
        }

        public override bool AttachToDevice(ResultData resultData)
        {
            if (!CanStart()) return false;
            SubscribeToData(null);
            ResultDataStatus resultDataStatus = resultData.ResultDataStatus;
            this.resultData = resultData;
            deviceGuid = resultData.DeviceConfig?.Guid;
            this.resultDataStatus = resultDataStatus;
            if (resultData.DeviceConfig?.InputDeviceConfig?.GetType() == typeof(AtomSpectraDeviceConfig))
            {
                this.pulseDetector.Pulses = resultData.PulseCollection;
                this.pulseDetector.EnergySpectrum = resultData.EnergySpectrum;
                AtomSpectraDeviceConfig deviceConfig = (AtomSpectraDeviceConfig)resultData.DeviceConfig.InputDeviceConfig;
                DeviceConfigInfo dci;
                // (`AMBER201`, подозрение полосы 3) прибор могли удалить в форме приборов — голый индексатор бросал KeyNotFoundException, а сторож ниже ждал null
                DeviceConfigManager.GetInstance().DeviceConfigMap.TryGetValue(resultData.DeviceConfig.Guid ?? "", out dci);
                if (!CheckChannelCount(resultData, dci))
                    return false;
                if (dci != null && (dci.InputDeviceConfig is AtomSpectraDeviceConfig))
                {
                    AtomSpectraDeviceConfig dc = (AtomSpectraDeviceConfig)dci.InputDeviceConfig;
                    AtomSpectraVCPIn.getInstance(deviceGuid).setPort(dc.ComPortName, dc.BaudRate);
                }
                else
                {
                    AtomSpectraVCPIn.getInstance(resultData.DeviceConfig.Guid).setPort(deviceConfig.ComPortName, deviceConfig.BaudRate);
                }

                //AtomSpectraVCPIn.getInstance(resultData.DeviceConfig.Guid).PortFailure += AtomSpectraDeviceController_PortFailure;
                // ⛔ `AMBER166` (05.10.2026, решение Amber «Статус «порт потерян»»): подписка
                //   остаётся снятой — обрыв порта набор НЕ останавливает; признак
                //   `AtomSpectraVCPIn.IsPortLost` читает строка состояния окна.
                bool commands_accepted = true;
                SubscribeToData(AtomSpectraVCPIn.getInstance(deviceGuid));
                AtomSpectraVCPIn.getInstance(resultData.DeviceConfig.Guid).sendCommand("-sta");
                // Slow baudrates support
                // Expected: "Warning: silent mode forced due to low interface speed-ok"
                AtomSpectraDeviceConfig devconfig = (AtomSpectraDeviceConfig)resultData.DeviceConfig.InputDeviceConfig;
                if (devconfig.BaudRate == 38400 || devconfig.BaudRate == 115200)
                {
                    commands_accepted &= AtomSpectraVCPIn.getInstance(resultData.DeviceConfig.Guid).waitForAnswer("Warning: silent mode forced due to low interface speed-ok", 2000);
                }
                else
                {
                    commands_accepted &= AtomSpectraVCPIn.getInstance(resultData.DeviceConfig.Guid).waitForAnswer("-ok", 1000);
                }
                // П303: как в `StartMeasurement` — отказанное подключение начало не трогает.
                if (new_document_created && commands_accepted)
                {
                    resultData.StartTime = DateTime.Now;
                    new_document_created = false;
                }
                resultDataStatus.Recording = commands_accepted;
                if (commands_accepted)
                {
                    this.RefreshDeadTimeFromDevice(resultData);
                    return true;
                }
            }
            // То же, что в `StartMeasurement`: подключение к прибору — это старт.
            if (!AppUi.HasWindows)
            {
                throw new InvalidOperationException(
                    "BecqMoni: AtomSpectra did not attach on \""
                    + (resultData.DeviceConfig == null ? "<none>" : resultData.DeviceConfig.Name)
                    + "\": the port gave no expected answer, or the configuration is a "
                    + (resultData.DeviceConfig == null || resultData.DeviceConfig.InputDeviceConfig == null
                        ? "<none>" : resultData.DeviceConfig.InputDeviceConfig.GetType().Name)
                    + " and not an AtomSpectraDeviceConfig. A headless run must not continue with an empty spectrum.");
            }
            AppUi.Report(Resources.ERRReadDataFromPort_Empty, Resources.ErrorString, MessageBoxIcon.Error);
            return false;
        }

        static bool CheckChannelCount(ResultData resultData, DeviceConfigInfo currentConfig)
        {
            int documentChannels = resultData.EnergySpectrum.Spectrum.Length;
            int profileChannels = currentConfig?.NumberOfChannels ?? resultData.DeviceConfig.NumberOfChannels;
            if (documentChannels == profileChannels && AtomSpectraRestSpectrum.ChannelsSupported(profileChannels))
                return true;

            resultData.ResultDataStatus.Recording = false;
            string message = string.Format(CultureInfo.InvariantCulture, Resources.ERRAtomSpectraVcpChannels,
                profileChannels, documentChannels);
            if (!AppUi.HasWindows)
                throw new InvalidOperationException(message);
            AppUi.Report(message, Resources.ErrorString, MessageBoxIcon.Error);
            return false;
        }

        void AtomSpectraDeviceController_PortFailure(object sender, EventArgs e)
        {
            if (MainForm.originalContext != null)
            {
                MainForm.originalContext.Post(d => port_failure_stop(), null);
            }
        }

        private void port_failure_stop()
        {
            if (resultData != null)
            {
                resultData.MeasurementController.StopRecording();
                resultData.ResultDataStatus.Recording = false;
            }
        }

        private void DataIn_DataReady(object sender, AtomSpectraVCPInDataReadyArgs e)
        {
            lock (SnapshotLock)
            {
                if (!CurrentFrame(sender, e)) return;
                latestSnapshot = e;
            }
            MainForm.originalContext?.Post(d =>
            {
                // A posted callback can outlive Clear, Stop, or a switch of device.
                if (CurrentFrame(sender, e)) update_hystogram(e);
            }, null);
        }

        private bool CurrentFrame(object sender, AtomSpectraVCPInDataReadyArgs e)
        {
            return ReferenceEquals(sender, subscribedInput) && (subscribedInput == null || subscribedInput.Series == e.Series);
        }

        private void update_hystogram(AtomSpectraVCPInDataReadyArgs e)
        {
            if (this.resultDataStatus.Recording)
            {
                if (e.Hystogram.Length != this.pulseDetector.EnergySpectrum.Spectrum.Length)
                {
                    // ⛔ ПОСРЕДИ НАБОРА, и потому НЕ бросок (остаток `S100`).
                    //    Три довода, каждый сам по себе достаточный:
                    //    1. отсчёты уже набраны — бросок их теряет;
                    //    2. метод исполняется на потоке ОКОН, через
                    //       `MainForm.originalContext.Post` из `DataIn_DataReady`;
                    //       обработчика над ним нет, и исключение свалило бы
                    //       приложение вместе с несохранённым спектром;
                    //    3. читатель у беды уже есть и остаётся прежним — набор
                    //       тут же останавливается.
                    // ⛔ П267 (14.10.2026): СПЕРВА ОСТАНОВИТЬ, ПОТОМ СООБЩИТЬ. Окно
                    //    стояло ДО остановки, а модальное окно крутит свой цикл
                    //    сообщений: следующий пакет (раз в секунду), доехавший через
                    //    `Post`, заставал `Recording` ещё поднятым и открывал второе
                    //    окно поверх первого, затем третье — пока человек не нажмёт
                    //    «ОК» на всех (замер `DeviceIngestProbeP267`, плечо 3: три
                    //    пакета в очереди — три вложенных окна). Так же устроен
                    //    `port_failure_stop` у RadiaCode и Obsidian.
                    resultData.MeasurementController.StopRecording();
                    resultData.ResultDataStatus.Recording = false;
                    AppUi.Report(Resources.ERRIncompatibleChannelParameters, "", MessageBoxIcon.None);
                    return;
                }
                ApplyHistogram(e);
            }
        }

        private void ApplyHistogram(AtomSpectraVCPInDataReadyArgs e)
        {
            EnergySpectrum spectrum = this.pulseDetector.EnergySpectrum;
            e.Hystogram.CopyTo(spectrum.Spectrum, 0);
            long sum = e.Hystogram.Sum(x => (long)x);
            spectrum.TotalPulseCount = sum + e.InvalidPulses;
            spectrum.ValidPulseCount = sum;
            spectrum.ChannelPitch = 1;
            if (this.resultData != null)
            {
                TimeSpan elapsed = TimeSpan.FromSeconds(e.ElapsedTime);
                resultData.ResultDataStatus.TotalTime = elapsed;
                resultData.ResultDataStatus.ElapsedTime = elapsed;
                // П267: отсчёты и время относятся к одному снимку.
                MeasurementController.SetSpectrumTimes(spectrum, elapsed.TotalSeconds, resultData.DeviceConfig, false);
                resultData.MeasurementController?.Waterfall.FirstPacket(spectrum);
            }
        }

        internal override bool BeginDeferredStop(ResultData resultData, Action complete)
        {
            if (deviceGuid == null || !deferredStop.CanBegin) return false;
            AtomSpectraVCPIn device = AtomSpectraVCPIn.getInstance(deviceGuid);
            bool presetReached = PresetReached(resultData);
            deferredStop.Begin(() => StopBoard(device, presetReached), complete);
            return true;
        }

        internal override bool CompleteDeferredStop() => deferredStop.Complete();

        private static bool PresetReached(ResultData data)
        {
            ResultDataStatus status = data.ResultDataStatus;
            return (data.MeasurementController?.Waterfall.LimitSeconds(status) ?? status.ElapsedTime.TotalSeconds) >= status.PresetTime;
        }

        private bool StopBoard(AtomSpectraVCPIn device, bool presetReached)
        {
            if (presetReached)
            {
                // Allow a last snapshot on an attached AtomSpectra Pro.
                Thread.Sleep(3100);
            }
            lock (device.CommandSync)
            {
                missingStoppedSnapshot = false;
                device.sendCommand("-sto");
                stopSentAt = DateTime.Now;
                bool acknowledged = device.waitForAnswer("-ok", 1000);
                // At streaming speeds the last periodic frame predates the physical stop.
                // Keep the existing polling path for slow links (38400 and 115200).
                if (acknowledged && device.BaudRate > 115200 && ReferenceEquals(device, subscribedInput))
                {
                    // 8192 32-bit bins, ten serial bits per byte plus framing and latency.
                    int budget = 1000 + 400000000 / device.BaudRate;
                    missingStoppedSnapshot = !device.ReadStoppedSnapshot(budget, pulseDetector.EnergySpectrum.Spectrum.Length);
                }
                return acknowledged;
            }
        }

        public override void StopMeasurement(ResultData resultData)
        {
            if (deviceGuid == null) return;
            bool acknowledged;
            try
            {
                acknowledged = deferredStop.Pending ? deferredStop.Result
                    : StopBoard(AtomSpectraVCPIn.getInstance(deviceGuid), PresetReached(resultData));
                // Closing can wait synchronously while the reader's last Post is
                // still queued. Publish its snapshot before saving the document.
                AtomSpectraVCPInDataReadyArgs snapshot;
                lock (SnapshotLock)
                {
                    snapshot = latestSnapshot;
                    SubscribeToData(null);
                }
                if (snapshot != null && ReferenceEquals(this.resultData, resultData) && resultData.ResultDataStatus.Recording
                    && snapshot.Hystogram.Length == this.pulseDetector?.EnergySpectrum?.Spectrum?.Length)
                {
                    ApplyHistogram(snapshot);
                }
                resultData.EndTime = stopSentAt;
                if (!acknowledged)
                {
                    System.Diagnostics.Trace.WriteLine("AtomSpectra: no -ok answer to -sto, stopping locally anyway");
                }
            }
            finally
            {
                resultData.ResultDataStatus.Recording = false;
                SubscribeToData(null);
                deferredStop.Reset();
            }
            if (!acknowledged || missingStoppedSnapshot)
            {
                string message = acknowledged ? Resources.ERRVcpFinalSnapshot : Resources.ERRVcpStopUnconfirmed;
                // Do not block lease release, the ASWF flush or preset autosave on a modal warning.
                var ui = MainForm.originalContext;
                if (ui != null && !MainForm.ApplicationClosing)
                    ui.Post(_ => AppUi.Report(message, Resources.ErrorDialogTitle, MessageBoxIcon.Warning), null);
                else
                    System.Diagnostics.Trace.WriteLine(message);
            }
        }

        public override void DetachFromDevice(ResultData resultData)
        {
            SubscribeToData(null);
            ResultDataStatus resultDataStatus = resultData.ResultDataStatus;
            if (deviceGuid != null)
            {
                resultData.EndTime = DateTime.Now;
                resultDataStatus.Recording = false;
            }
        }

        public void applicationCLose()
        {
            AtomSpectraVCPIn.finishAll();
        }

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

        #region IDisposable Members

        public void Dispose()
        {
            if (deferredStop.Pending && this.resultData != null) StopMeasurement(this.resultData);
            SubscribeToData(null);
        }

        #endregion
    }
}
