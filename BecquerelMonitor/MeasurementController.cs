using BecquerelMonitor.Properties;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Media;
using System.Windows.Forms;
using WinMM;

namespace BecquerelMonitor
{
    // Token: 0x02000083 RID: 131
    public class MeasurementController
    {
        internal WaterfallRecording Waterfall { get; } = new WaterfallRecording();

        // Exclusive device ownership: one physical device (device config GUID) can be
        // recorded by at most one MeasurementController at a time. Without this two
        // ResultData could subscribe to the same singleton input; Stop from one sent a
        // physical stop while the other stayed with Recording == true.
        static readonly Dictionary<string, MeasurementController> deviceLeases = new Dictionary<string, MeasurementController>();
        static readonly object deviceLeaseLock = new object();
        string audioLeaseGuid;
        string activeVcpPortKey;

        bool AcquireDeviceLease()
        {
            string guid = this.resultData != null && this.resultData.DeviceConfig != null
                ? this.resultData.DeviceConfig.Guid
                : null;
            if (guid == null)
            {
                return true;
            }
            string vcpPortKey = null;
            if (this.resultData.DeviceConfig.InputDeviceConfig is AtomSpectraDeviceConfig vcp)
            {
                if (DeviceConfigManager.GetInstance().DeviceConfigMap.TryGetValue(guid, out var saved)
                    && saved?.InputDeviceConfig is AtomSpectraDeviceConfig savedVcp)
                {
                    vcp = savedVcp;
                }
                vcpPortKey = VcpProbePortKey(vcp.ComPortName);
            }
            lock (deviceLeaseLock)
            {
                MeasurementController owner;
                if ((vcpPortKey != null && deviceLeases.ContainsKey(vcpPortKey))
                    || (deviceLeases.TryGetValue(guid, out owner) && owner != this))
                {
                    return false;
                }
                deviceLeases[guid] = this;
                this.activeVcpPortKey = vcpPortKey;
                if (this.resultData.DeviceConfig.InputDeviceConfig is AudioInputDeviceConfig)
                {
                    this.audioLeaseGuid = guid;
                }
                return true;
            }
        }

        void ReleaseDeviceLease()
        {
            Waterfall.Stop(this.resultData?.EnergySpectrum);
            if (this.resultData?.ResultDataStatus.AudioStartCleanupPending == true)
            {
                return;
            }
            string guid = this.audioLeaseGuid ?? this.resultData?.DeviceConfig?.Guid;
            if (guid == null)
            {
                return;
            }
            lock (deviceLeaseLock)
            {
                MeasurementController owner;
                if (deviceLeases.TryGetValue(guid, out owner) && owner == this)
                {
                    deviceLeases.Remove(guid);
                }
                this.audioLeaseGuid = null;
                this.activeVcpPortKey = null;
            }
        }

        // A null lease owner reserves the device for diagnostics.
        internal static bool TryAcquireTroubleshootLease(string guid)
        {
            return TryAcquireTroubleshootLease(guid, out _);
        }

        internal static bool TryAcquireTroubleshootLease(string guid, out bool diagnosticsAlreadyRunning)
        {
            lock (deviceLeaseLock)
            {
                if (deviceLeases.TryGetValue(guid, out MeasurementController owner))
                {
                    diagnosticsAlreadyRunning = owner == null;
                    return false;
                }
                diagnosticsAlreadyRunning = false;
                deviceLeases.Add(guid, null);
                return true;
            }
        }
        internal static bool HasTroubleshootLease(string guid)
        {
            if (string.IsNullOrEmpty(guid))
            {
                return false;
            }
            lock (deviceLeaseLock)
            {
                return deviceLeases.TryGetValue(guid, out MeasurementController owner) && owner == null;
            }
        }

        internal static void ReleaseTroubleshootLease(string guid)
        {
            lock (deviceLeaseLock)
            {
                if (deviceLeases.TryGetValue(guid, out MeasurementController owner) && owner == null)
                {
                    deviceLeases.Remove(guid);
                }
            }
        }

        internal static bool TryAcquireTroubleshootLeases(HashSet<string> guids)
        {
            lock (deviceLeaseLock)
            {
                foreach (string guid in guids)
                {
                    if (deviceLeases.ContainsKey(guid)) return false;
                }
                foreach (MeasurementController owner in deviceLeases.Values)
                {
                    if (owner?.activeVcpPortKey != null && guids.Contains(owner.activeVcpPortKey)) return false;
                }
                foreach (string guid in guids)
                {
                    deviceLeases.Add(guid, null);
                }
                return true;
            }
        }

        internal static bool TryAcquireRecordingVcpPort(AtomSpectraVCPIn device, string profile,
            string port, int baudRate, HashSet<string> guids, out string leaseKey)
        {
            leaseKey = null;
            if (string.IsNullOrEmpty(profile)
                || device.GUID != profile || device.BaudRate != baudRate || device.PortLost
                || !string.Equals(device.COMPort, port, StringComparison.OrdinalIgnoreCase)) return false;

            string key = VcpProbePortKey(port);
            lock (deviceLeaseLock)
            {
                if (key == null || !deviceLeases.TryGetValue(profile, out var owner) || owner == null
                    || owner.activeVcpPortKey != key || owner.DeferredStopPending
                    || !owner.resultData.ResultDataStatus.Recording) return false;
                if (guids != null)
                {
                    foreach (string guid in guids)
                        if (guid != profile && deviceLeases.ContainsKey(guid)) return false;
                }
                foreach (var other in deviceLeases.Values)
                    if (other != owner && other?.activeVcpPortKey == key) return false;
                // Reserve only the port. The measurement keeps its GUID throughout.
                return TryAcquireVcpCommandLease(profile, port, owner, out leaseKey);
            }
        }

        internal static string VcpProbePortKey(string port)
        {
            return string.IsNullOrWhiteSpace(port) ? null : "AtomSpectraVCP:" + port.ToUpperInvariant();
        }

        internal static bool IsVcpPortBeingProbed(string port)
        {
            return HasTroubleshootLease(VcpProbePortKey(port));
        }

        internal static bool TryAcquireVcpCommandLease(string guid, string port, MeasurementController self, out string leaseKey)
        {
            leaseKey = null;
            lock (deviceLeaseLock)
            {
                if (deviceLeases.TryGetValue(guid, out MeasurementController owner) && (owner == null || owner != self))
                {
                    return false;
                }
                string portKey = VcpProbePortKey(port);
                if (portKey == null && owner != null) return true;
                leaseKey = portKey ?? guid;
                if (deviceLeases.ContainsKey(leaseKey))
                {
                    leaseKey = null;
                    return false;
                }
                deviceLeases.Add(leaseKey, null);
                return true;
            }
        }

        /// <summary>
        /// Занят ли прибор с этим `guid` идущим измерением.
        ///
        /// ⛔ `A17`. Признак не выдуман: аренда <c>deviceLeases</c> заводится в
        /// <see cref="StartRecording"/> / <see cref="AttachToDevice"/> и
        /// снимается на остановке, закрытии документа и удалении спектра. Здесь
        /// у неё появляется ВТОРОЙ читатель — кнопка «Troubleshoot» настройки
        /// прибора, которая прежде убивала занятый прибор, не спрашивая
        /// (<c>RadiaCodeIn.TryClaimForTroubleshoot</c> и близнец у Obsidian).
        ///
        /// ⚠ Чтение, и только чтение: аренду этот метод не берёт и не отдаёт.
        /// </summary>
        public static bool IsDeviceBusy(string guid)
        {
            if (string.IsNullOrEmpty(guid))
            {
                return false;
            }
            lock (deviceLeaseLock)
            {
                return deviceLeases.ContainsKey(guid);
            }
        }

        /// <summary>
        /// Прибор с этим `guid` пишет ДРУГОЙ спектр — аренда у контроллера, а
        /// не у <paramref name="self"/>.
        ///
        /// ⛔ П267 (14.10.2026). Экземпляр прибора (<c>AtomSpectraVCPIn</c>,
        /// <c>RadiaCodeIn</c>, <c>ObsidianIn</c>) один на `guid` конфигурации, и
        /// контроллер остановленного спектра остаётся на него подписан. «Очистить»
        /// на таком спектре слал прибору сброс НАКОПИТЕЛЯ — того самого, который в
        /// этот миг набирает другой спектр: AtomSpectra — всегда, RadiaCode и
        /// Obsidian — по статусу «Recording», который остановленный слышит от
        /// чужого набора. Идущий набор терял всё набранное, без слова. Читатель —
        /// <c>ClearMeasurementResult</c> трёх контроллеров: при чужой аренде
        /// очищается только документ, прибор не трогается.
        ///
        /// ⚠ Только чтение, как <see cref="IsDeviceBusy"/>.
        /// </summary>
        internal static bool IsDeviceLeasedByOther(string guid, MeasurementController self)
        {
            if (string.IsNullOrEmpty(guid))
            {
                return false;
            }
            lock (deviceLeaseLock)
            {
                MeasurementController owner;
                return deviceLeases.TryGetValue(guid, out owner) && (owner == null || owner != self);
            }
        }

        /// <summary>
        /// Время спектра — полное и живое — из полного времени
        /// <paramref name="measurementSeconds"/>. Одно правило на два места: такт
        /// <see cref="OnTimer"/> и <c>update_hystogram</c> приборов, отдающих
        /// накопленную гистограмму целиком (AtomSpectra, RadiaCode, Obsidian).
        ///
        /// ⛔ П267 (14.10.2026). Эти приборы кладут отсчёты в спектр из
        /// <c>update_hystogram</c> (поток окон, через <c>Post</c>), а время
        /// спектра ставил только такт (100 мс). «Стоп», нажатый между пакетом и
        /// тактом, оставлял в файле отсчёты пакета N со временем пакета N−1:
        /// скорость счёта и Бк завышены на долю одного пакета (раз в 1–2 с; набор
        /// 60 с — до +2–3 %), а после «Стопа» такт спектр уже не обслуживает.
        /// Теперь время пишется вместе с отсчётами того же пакета.
        ///
        /// <paramref name="liveFromDevice"/> — живое время меряет сам прибор
        /// (<see cref="IDeviceLiveTimeSource"/>): его не трогать.
        /// </summary>
        internal static void SetSpectrumTimes(EnergySpectrum spectrum, double measurementSeconds,
                                              DeviceConfigInfo deviceConfig, bool liveFromDevice)
        {
            if (liveFromDevice)
                spectrum.MeasurementTime = measurementSeconds;
            else
                spectrum.SetCalculatedLiveTime(measurementSeconds, deviceConfig.InputDeviceConfig.DeadTime(),
                    deviceConfig.LiveTimeWarningFraction);
        }

        // Idempotent lease release for teardown paths (document close / spectrum delete).
        // The lease used to be released only from StopRecording()/DetachFromDevice(), both
        // of which the close/delete callers skip once ResultDataStatus.Recording has been
        // flipped to false by a device Stopped/Faulted/Disconnected status. That orphaned
        // the GUID in deviceLeases until process restart.
        public void ReleaseLeaseIfHeld()
        {
            if (!this.audioOperationInProgress)
            {
                this.ReleaseDeviceLease();
            }
        }

        /// <summary>
        /// ⛔ П300 (14.10.2026). ВРЕМЯ ПРОБЫ С МЕТКОЙ «НЕИЗВЕСТНО» СЛЕДУЕТ ЗА
        /// НАЧАЛОМ НАБОРА — одно правило всем приборам.
        ///
        /// Документ, открытый из файла без начала, времени пробы и конца, несёт
        /// метку <see cref="ResultData.UnknownStartTime"/> (1970, `A207`) в обоих
        /// полях. Прибор ставил ему НАЧАЛО «сейчас» — чистый «Пуск» после
        /// «Очистить» у всех семи, первый «Пуск» вообще у AtomSpectra (COM и TCP),
        /// RadiaCode, Obsidian и звукового входа, «Очистить» у AtomSpectra (COM и
        /// TCP), RadiaCode и Obsidian, — а время пробы
        /// оставалось 1970, и поправка на распад к дате отбора
        /// (<c>MeasurementResultManager.DecayToSamplingFactor</c>) считала задержку
        /// пробы ≈ 56.8 года: Cs-137 ×3.70, Co-60 ×1758. Найдено полосой П298
        /// (контроль S2 её пробы).
        ///
        /// Правило — умолчание распорядителя по уже принятым решениям, не новое
        /// решение Amber: П263 «времени пробы нет — время начала»
        /// (<c>DocumentManager.FillAbsentTimes</c>) и П298 (проба с меткой следует
        /// за началом при продолжении, <c>AmplitudaSerialDeviceController.ResumeUnknownStart</c>).
        /// Начало известно, проба — метка: проба = начало. ⛔ Известное время пробы
        /// не трогается НИКОГДА; начало само с меткой — следовать не за чем, обе
        /// метки остаются.
        ///
        /// Место одно — этот класс: прибор ставит начало только в своих
        /// <c>StartMeasurement</c> / <c>AttachToDevice</c> / <c>ClearMeasurementResult</c>,
        /// а их зовут только <see cref="StartRecording"/>, <see cref="AttachToDevice"/>
        /// и <see cref="ClearMeasurementResult"/>. Правило — ПОСЛЕ прибора и в
        /// <c>finally</c>: AtomSpectra ставит начало «сейчас» и тогда, когда прибор
        /// не ответил и пуск отказан. ⚠ П305 (14.10.2026): у RadiaCode и Obsidian
        /// начало ставит первый пакет данных — там и второй вызов правила
        /// (<see cref="StartSetByFirstPacket"/>), а у двери оно в это время молчит.
        /// </summary>
        internal static void SampleTimeFollowsStart(ResultData resultData)
        {
            if (resultData == null || resultData.SampleInfo == null)
            {
                return;
            }
            if (resultData.StartTime == ResultData.UnknownStartTime
                || resultData.SampleInfo.Time != ResultData.UnknownStartTime)
            {
                return;
            }
            resultData.SampleInfo.Time = resultData.StartTime;
        }

        /// <summary>
        /// ⛔ П305 (14.10.2026). Правило П300 у двери — только если начало уже
        /// поставлено: у RadiaCode и Obsidian «Пуск» нового документа и «Очистить»
        /// начало больше не ставят, его ставит первый пакет данных
        /// (<see cref="StartSetByFirstPacket"/>), и правило П300 зовётся там — с
        /// ИТОГОВЫМ началом. Здесь, у двери, оно увидело бы прежнее начало, и проба
        /// с меткой 1970 застыла бы на нём; а отказ до первого пакета оставил бы
        /// документ уже не тем, что был.
        /// </summary>
        static bool StartAwaitsPacket(DeviceController deviceController)
        {
            IDeviceStartsOnFirstPacket device = deviceController as IDeviceStartsOnFirstPacket;
            return device != null && device.StartAwaitsPacket;
        }

        /// <summary>
        /// ⛔ П307 (14.10.2026). Начало этого набора ждёт первого пакета данных
        /// (П305: «Пуск» нового документа или «Очистить» у RadiaCode и Obsidian).
        /// Читатель — такт окна <c>MainForm.OnTimer</c>: пока признак стоит, конец
        /// набора за часами не идёт. У прочих приборов признака нет — ложь.
        /// </summary>
        internal bool StartAwaitsFirstPacket
        {
            get { return StartAwaitsPacket(this.deviceController); }
        }

        /// <summary>
        /// ⛔ П305 (14.10.2026), решение Amber вопросником, дословно: «По первому
        /// пакету данных (Рекомендую)». НАЧАЛО НАБОРА RadiaCode И Obsidian СТАВИТ
        /// ПЕРВЫЙ ПАКЕТ ДАННЫХ ЭТОГО НАБОРА, а не нажатие «Пуск»/«Очистить».
        ///
        /// Пуск у BLE принимается сразу, а прибор отвечает потом, статусом. Прежде
        /// начало ставилось «сейчас» на нажатии, и отказ до первого пакета
        /// («Faulted», «Стоп» по бесконечному переподключению) оставлял загруженному
        /// файлу файловые отсчёты при начале «Пуска»: Cs-137 при известной пробе
        /// ×1.0638 вместо ×1.00001 (находка П303).
        ///
        /// Момент — «приход пакета − время, которое прибор насчитал в нём»
        /// (<paramref name="deviceSeconds"/>, поле времени пакета прибора). Пакет
        /// несёт НАКОПИТЕЛЬ прибора целиком со дня его последнего сброса, а время
        /// набора документа — его же время (<c>update_hystogram</c>): начало, у
        /// которого «начало + время набора = миг пакета», — единственное, что
        /// согласно с отсчётами в документе и с интервалом набора, по которому
        /// <c>MeasurementResultManager.DecayToSamplingFactor</c> усредняет распад.
        /// Сразу после «Очистить» (сброс прибора) это миг сброса; у прибора с
        /// накопленным за сутки — сутки назад, и это правда о том, что лежит в
        /// спектре. Время пакета не положительно — «приход».
        ///
        /// После начала — правило П300 (<see cref="SampleTimeFollowsStart(ResultData)"/>)
        /// и вкладка пробы: <c>MainForm.SaveActiveDocument</c> пишет время пробы
        /// ИЗ ПОЛЯ вкладки (<c>DCSampleInfoView.SaveFormContents</c>), и поле с
        /// прежней меткой 1970 вернуло бы её в документ при первом «Сохранить».
        /// Зовёт поток окон (<c>update_hystogram</c> приборов через <c>Post</c>).
        /// </summary>
        internal static void StartSetByFirstPacket(ResultData resultData, DateTime received, int deviceSeconds)
        {
            resultData.StartTime = deviceSeconds > 0 ? received.AddSeconds(-deviceSeconds) : received;
            // П307: конец — тем же движением. Пока начало ждало пакета, такт окна конец
            // не двигал (`MainForm.OnTimer`), и до следующего такта (до 100 мс) окно,
            // перерисовка или копия спектра видели бы новое начало при прежнем конце —
            // у загруженного файла конец 2024 года, то есть конец раньше начала. Миг
            // пакета: начало + время прибора = конец; дальше конец идёт за часами.
            resultData.EndTime = received;
            SampleTimeFollowsStart(resultData);
            if (!AppUi.HasWindows)
            {
                return;
            }
            MainForm shown = null;
            foreach (Form form in Application.OpenForms)
            {
                MainForm main = form as MainForm;
                if (main != null && main.ActiveDocument != null
                    && ReferenceEquals(main.ActiveDocument.ActiveResultData, resultData))
                {
                    shown = main;
                    break;
                }
            }
            if (shown != null)
            {
                shown.UpdateSampleInfo();
            }
        }

        // Device-initiated termination: the device reported a terminal status
        // (Stopped/Faulted/Disconnected) on its own — e.g. its BLE connection was taken over by
        // the Troubleshoot session while a measurement was running. The device side is already
        // torn down, so we must NOT re-issue a Stop command (StopMeasurement would call
        // ObsidianIn.getInstance and resurrect a disposed instance). We only release the lease,
        // clear the recording flag, and raise MeasurementTerminated so the Measurement Control
        // panel leaves the recording state (Start re-enabled, Stop disabled). Idempotent.
        public void NotifyMeasurementStoppedByDevice()
        {
            this.ReleaseDeviceLease();
            if (this.resultData != null && this.resultData.ResultDataStatus != null)
            {
                this.resultData.ResultDataStatus.Recording = false;
            }
            if (this.MeasurementTerminated != null)
            {
                this.MeasurementTerminated(this, new EventArgs());
            }
        }

        // Token: 0x14000019 RID: 25
        // (add) Token: 0x060006A0 RID: 1696 RVA: 0x00027F40 File Offset: 0x00026140
        // (remove) Token: 0x060006A1 RID: 1697 RVA: 0x00027F7C File Offset: 0x0002617C
        public event EventHandler MeasurementTerminated;

        // Token: 0x170001FA RID: 506
        // (get) Token: 0x060006A2 RID: 1698 RVA: 0x00027FB8 File Offset: 0x000261B8
        // (set) Token: 0x060006A3 RID: 1699 RVA: 0x00027FC0 File Offset: 0x000261C0
        public DocEnergySpectrum Document
        {
            get
            {
                return this.document;
            }
            set
            {
                this.document = value;
            }
        }

        // Token: 0x170001FB RID: 507
        // (get) Token: 0x060006A4 RID: 1700 RVA: 0x00027FCC File Offset: 0x000261CC
        // (set) Token: 0x060006A5 RID: 1701 RVA: 0x00027FD4 File Offset: 0x000261D4
        public ResultData ResultData
        {
            get
            {
                return this.resultData;
            }
            set
            {
                this.resultData = value;
            }
        }

        // Token: 0x170001FC RID: 508
        // (get) Token: 0x060006A6 RID: 1702 RVA: 0x00027FE0 File Offset: 0x000261E0
        // (set) Token: 0x060006A7 RID: 1703 RVA: 0x00027FE8 File Offset: 0x000261E8
        public bool SaveOnMeasurementEnd
        {
            get
            {
                return this.saveOnMeasurementEnd;
            }
            set
            {
                this.saveOnMeasurementEnd = value;
            }
        }

        // Token: 0x170001FD RID: 509
        // (get) Token: 0x060006A8 RID: 1704 RVA: 0x00027FF4 File Offset: 0x000261F4
        // (set) Token: 0x060006A9 RID: 1705 RVA: 0x00027FFC File Offset: 0x000261FC
        public DeviceController DeviceController
        {
            get
            {
                return this.deviceController;
            }
            set
            {
                this.deviceController = value;
            }
        }

        // Token: 0x060006AA RID: 1706 RVA: 0x00028008 File Offset: 0x00026208
        public MeasurementController(DocEnergySpectrum document, ResultData resultData)
        {
            this.document = document;
            this.resultData = resultData;
        }

        /// <summary>
        /// ⛔ `AMBER173` (05.10.2026, решение Amber вопросником: «Свой контроллер
        /// (Рекомендую)»). СВОЙ КОНТРОЛЛЕР КАЖДОМУ СПЕКТРУ.
        ///
        /// Контроллер привязан к спектру в конструкторе, а спектры, заведённые
        /// импортом (SpecUtils со второго, N42-2012 — все) и «отделением фона»,
        /// получали ЧУЖОЙ — контроллер шаблона. «Пуск» на таком спектре ставил
        /// набор спектру шаблона (а у N42-2012 — выброшенному шаблону, которого
        /// в документе уже нет), такт окна выбранный спектр не обслуживал, а
        /// «Стоп» выходил раньше: у выбранного спектра `Recording` не стоял.
        ///
        /// Брат получает от шаблона то, ради чего контроллер наследовался по
        /// `A239`: документ, подписчиков <see cref="MeasurementTerminated"/> (их
        /// ставит окно при открытии документа — без копии новый спектр остался бы
        /// без подписки, «как у прочих») и галку «сохранить по окончании».
        /// Прибор (<see cref="DeviceController"/>) НЕ наследуется: он заводится
        /// на «Пуск» самим контроллером, а аренда прибора у каждого своя — два
        /// спектра одного прибора одновременно не пишутся (`ERRDeviceBusy`).
        /// </summary>
        internal MeasurementController CreateSibling(ResultData resultData)
        {
            MeasurementController sibling = new MeasurementController(this.document, resultData);
            sibling.saveOnMeasurementEnd = this.saveOnMeasurementEnd;
            sibling.MeasurementTerminated = this.MeasurementTerminated;
            return sibling;
        }

        /// <summary>
        /// ⛔ ЧТО ЗНАЧИТ «БЕЗ ОКОН» НА ПУТИ ИЗМЕРЕНИЯ (остаток `S100`, 28.08.2026).
        ///
        /// Здесь беды двух разных пород, и одной меркой их мерить нельзя:
        ///
        /// 1. Прибор НЕ ОТКРЫЛСЯ на СТАРТЕ (занят, конфигурации нет, тип чужой,
        ///    порт молчит). Данных ещё нет; продолжать нельзя. Без окон —
        ///    ОТКАЗ БРОСКОМ, а не <c>false</c>.
        ///
        ///    ⚠ Довод не общий, а измеренный: у <c>false</c> ЧИТАТЕЛЯ НЕТ.
        ///    Единственный оконный вызывающий, <c>DCControlPanel.StartMeasurement</c>
        ///    (<c>DCControlPanel.cs:144</c>), возвращаемое значение
        ///    <c>StartRecording()</c> ПРОСТО ИГНОРИРУЕТ — и дальше метит документ
        ///    <c>Dirty</c>, зовёт <c>UpdateSampleInfo</c> и <c>ShowDocumentStatus</c>,
        ///    как будто набор пошёл. Безоконный прогон на «просто false» ведёт себя
        ///    так же: пишет ПУСТОЙ спектр и выдаёт его за измерение. Читатель у
        ///    отказа обязан быть, и здесь это код возврата прогона.
        ///
        /// 2. Прибор отвалился ПОСРЕДИ набора. Данные уже есть, и бросок их теряет:
        ///    такие места живут в контроллерах приборов (обработчики
        ///    <c>port_failure_stop</c>, <c>update_hystogram</c>, поток буферов
        ///    <c>WaveIn.MaintainBuffers</c>) и переведены на <see cref="AppUi.Report"/>,
        ///    а не на бросок. См. пояснения там же.
        ///
        /// В окнах НИЧЕГО не меняется: <see cref="AppUi.Report"/> поднимает то же
        /// модальное окно, с тем же текстом, тем же заголовком и той же значковой
        /// частью, что и прежний <c>MessageBox.Show</c>.
        /// </summary>
        // Token: 0x060006AB RID: 1707 RVA: 0x00028040 File Offset: 0x00026240
        public bool StartRecording()
        {
            ResultDataStatus resultDataStatus = this.resultData.ResultDataStatus;
            // The lease permits its current owner to enter again. Check before it
            // can replace the audio controller or release the old lease.
            if (this.audioOperationInProgress || (resultDataStatus.Recording && resultDataStatus.WaveIn != null)
                || this.DeferredStopPending)
            {
                return false;
            }
            if (resultDataStatus.AudioStartCleanupPending && !this.TryStopRecording(true))
            {
                return false;
            }

            if (Waterfall.Busy) return false;
            if (!this.AcquireDeviceLease())
            {
                string busy = string.Format(Resources.ERRDeviceBusy, this.resultData.DeviceConfig.Name);
                if (!AppUi.HasWindows)
                {
                    throw new InvalidOperationException(
                        "BecqMoni: the measurement cannot start - the device is already being recorded by another "
                        + "spectrum: " + busy + " A headless run must not continue here: nothing would be acquired, "
                        + "and the empty spectrum would be presented as a measurement.");
                }
                AppUi.Report(busy, "", MessageBoxIcon.None);
                return false;
            }
            if (!this.CreateDeviceController() || !Waterfall.Prepare(this.resultData))
            {
                this.ReleaseDeviceLease();
                return false;
            }
            try
            {
                this.audioOperationInProgress = this.deviceController is AudioInputDeviceController;
                bool result = this.deviceController.StartMeasurement(this.resultData);
                if (!result)
                {
                    this.ReleaseDeviceLease();
                    return false;
                }
            } catch (Exception ex)
            {
                // ⛔ Без окон этот `catch` НЕ ГЛОТАЕТ. Он ловит всё подряд и
                //    подменяет причину одним и тем же «Bluetooth не поддержан
                //    операционной системой» — то есть отказ звукового входа или
                //    последовательного порта доехал бы до человека чужим текстом,
                //    а до безоконного прогона не доехал бы вовсе.
                if (!AppUi.HasWindows)
                {
                    this.ReleaseDeviceLease();
                    throw new InvalidOperationException(
                        "BecqMoni: the device failed at the start of the measurement (" + ex.GetType().Name + "): "
                        + ex.Message + " A headless run must not continue: the spectrum would stay empty.", ex);
                }
                ReportStartFailure(ex);
                this.ReleaseDeviceLease();
                return false;
            }
            finally
            {
                this.audioOperationInProgress = false;
                // П300: и на отказе — прибор мог сдвинуть начало до него.
                // П305: начало, которое поставит первый пакет, правило увидит там.
                if (!resultDataStatus.AudioStartCleanupPending && !StartAwaitsPacket(this.deviceController))
                {
                    SampleTimeFollowsStart(this.resultData);
                }
            }

            if (Waterfall.Busy)
            {
                var reference = WaterfallReference.Document;
                if (deviceController is IDeviceStartsOnFirstPacket) reference = WaterfallReference.FirstPacket;
                else if (deviceController is AtomSpectraTcpDeviceController tcp) reference = tcp.RecordingReference;
                else if (deviceController is AtomSpectraDeviceController vcp && vcp.ResetAtStart)
                    reference = WaterfallReference.Reset;
                Waterfall.Begin(resultData.EnergySpectrum, reference);
            }
            return true;
        }

        internal void ReportStartFailure(Exception error)
        {
            bool pending = resultData.ResultDataStatus.AudioStartCleanupPending;
            if (pending || deviceController is AudioInputDeviceController)
            {
                string message = pending ? Resources.ERRAudioStopPending : Resources.ERRAudioStartFailed;
                AppUi.Report(message + Environment.NewLine + error.Message, Resources.ErrorDialogTitle, MessageBoxIcon.Error);
                return;
            }
            AppUi.Report(Resources.ERRBTNotSupportedByOS, "", MessageBoxIcon.None);
        }

        public bool AttachToDevice()
        {
            ResultDataStatus resultDataStatus = this.resultData.ResultDataStatus;
            if (this.audioOperationInProgress || resultDataStatus.AudioStartCleanupPending
                || (resultDataStatus.Recording && resultDataStatus.WaveIn != null)
                || this.DeferredStopPending)
            {
                return false;
            }
            if (Waterfall.Busy) return false;
            if (!this.AcquireDeviceLease())
            {
                string busy = string.Format(Resources.ERRDeviceBusy, this.resultData.DeviceConfig.Name);
                if (!AppUi.HasWindows)
                {
                    throw new InvalidOperationException(
                        "BecqMoni: cannot attach to the device - it is already being recorded by another spectrum: "
                        + busy + " A headless run must not continue: nothing would be acquired.");
                }
                AppUi.Report(busy, "", MessageBoxIcon.None);
                return false;
            }
            if (!this.CreateDeviceController() || !Waterfall.Prepare(this.resultData))
            {
                this.ReleaseDeviceLease();
                return false;
            }
            bool attached;
            try
            {
                attached = this.deviceController.AttachToDevice(this.resultData);
            }
            catch
            {
                this.ReleaseDeviceLease();
                throw;
            }
            finally
            {
                SampleTimeFollowsStart(this.resultData);    // П300, см. там
            }
            if (!attached)
            {
                this.ReleaseDeviceLease();
            }
            else Waterfall.Begin(this.resultData.EnergySpectrum, WaterfallReference.FirstPacket);
            return attached;
        }

        // Token: 0x060006AC RID: 1708 RVA: 0x00028070 File Offset: 0x00026270
        bool CreateDeviceController()
        {
            DeviceConfigInfo deviceConfig = this.resultData.DeviceConfig;
            if (deviceConfig == null || deviceConfig.Guid == null || !this.deviceConfigManager.DeviceConfigMap.ContainsKey(deviceConfig.Guid))
            {
                // Старт измерения: см. пояснение у `StartRecording`.
                if (!AppUi.HasWindows)
                {
                    throw new InvalidOperationException(
                        "BecqMoni: the spectrum names a device configuration that is not among the loaded ones ("
                        + (deviceConfig == null ? "<none>" : "GUID " + (deviceConfig.Guid ?? "<none>"))
                        + "); loaded: "
                        + this.deviceConfigManager.DeviceConfigMap.Count.ToString(CultureInfo.InvariantCulture)
                        + ". The measurement cannot start, and a headless run must not continue with an empty spectrum.");
                }
                AppUi.Report(Resources.ERRDeviceConfigNotSelected, "", MessageBoxIcon.None);
                return false;
            }
            DeviceType deviceType = null;
            DeviceType.DeviceTypeMap.TryGetValue(this.resultData.DeviceConfig.DeviceType, out deviceType);
            if (deviceType == null)
            {
                if (!AppUi.HasWindows)
                {
                    throw new InvalidOperationException(
                        "BecqMoni: the device configuration names a device type that is not registered: \""
                        + (this.resultData.DeviceConfig.DeviceType ?? "<none>") + "\". The measurement cannot start, "
                        + "and a headless run must not continue with an empty spectrum.");
                }
                AppUi.Report(Resources.ERRInvalidDeviceType, "", MessageBoxIcon.None);
                return false;
            }
            // A controller left over from a device config of another type must not be reused:
            // the branches below only create one when there is none.
            if (this.deviceController != null && this.deviceController.GetType() != deviceType.DeviceControllerType)
            {
                IDisposable stale = this.deviceController as IDisposable;
                if (stale != null)
                {
                    stale.Dispose();
                }
                this.deviceController = null;
            }
            if (deviceType.DeviceControllerType == typeof(AudioInputDeviceController))
            {
                this.deviceController = (DeviceController)Activator.CreateInstance(deviceType.DeviceControllerType);
            }
            else if (deviceType.DeviceControllerType == typeof(AtomSpectraDeviceController))
            {
                //if (this.deviceController != null)
                //{
                //    ((AtomSpectraDeviceController)this.deviceController).SuspendThread();
                //    deviceController = null;
                //}
                if (this.deviceController == null)
                {
                    this.deviceController = (DeviceController)Activator.CreateInstance(deviceType.DeviceControllerType);
                }
            }
            else if (deviceType.DeviceControllerType == typeof(RadiaCodeDeviceController))
            {
                if (this.deviceController == null)
                {
                    this.deviceController = (DeviceController)Activator.CreateInstance(deviceType.DeviceControllerType);
                }
            }
            else if (deviceType.DeviceControllerType == typeof(ObsidianDeviceController))
            {
                if (this.deviceController == null)
                {
                    this.deviceController = (DeviceController)Activator.CreateInstance(deviceType.DeviceControllerType);
                }
            }
            else if (deviceType.DeviceControllerType == typeof(AmplitudaUsbDeviceController))
            {
                if (this.deviceController == null)
                {
                    this.deviceController = (DeviceController)Activator.CreateInstance(deviceType.DeviceControllerType);
                }
            }
            else if (deviceType.DeviceControllerType == typeof(AmplitudaSerialDeviceController))
            {
                if (this.deviceController == null)
                {
                    this.deviceController = (DeviceController)Activator.CreateInstance(deviceType.DeviceControllerType);
                }
            }
            else if (deviceType.DeviceControllerType == typeof(AtomSpectraTcpDeviceController))
            {
                if (this.deviceController == null)
                {
                    this.deviceController = (DeviceController)Activator.CreateInstance(deviceType.DeviceControllerType);
                }
            }
            if (this.deviceController == null)
            {
                // Сюда попадает зарегистрированный тип прибора, у которого
                // `DeviceControllerType` не совпал ни с одним из семи выше.
                // Сегодня таких в реестре нет — но это и есть та ветка, которая
                // молча промолчит при добавлении восьмого прибора.
                if (!AppUi.HasWindows)
                {
                    throw new InvalidOperationException(
                        "BecqMoni: device type \"" + (this.resultData.DeviceConfig.DeviceType ?? "<none>")
                        + "\" is registered, but no controller was built for it (controller type "
                        + (deviceType.DeviceControllerType == null ? "<none>" : deviceType.DeviceControllerType.Name)
                        + "). The measurement cannot start.");
                }
                AppUi.Report(Resources.ERRInvalidDeviceType, "", MessageBoxIcon.None);
                return false;
            }
            return true;
        }

        // Token: 0x060006AD RID: 1709 RVA: 0x00028110 File Offset: 0x00026310
        public void StopRecording()
        {
            this.StopRecording(false);
        }

        // manual: the user's own "Stop" - the only Stop that may ask a question (see DeviceController.StopMeasurement)
        public void StopRecording(bool manual)
        {
            this.TryStopRecording(manual);
        }

        // Stop is followed by saving the document. Never put a modal dialog
        // between these operations or in the shutdown path.
        internal static void ReportChannelLimit()
        {
            System.Diagnostics.Trace.WriteLine(Resources.ERRChannelLimit);
            if (MainForm.ApplicationClosing) return;
            var context = MainForm.originalContext;
            if (context == null || !AppUi.HasWindows)
            {
                AppUi.Report(Resources.ERRChannelLimit, Resources.ErrorDialogTitle, MessageBoxIcon.Error);
                return;
            }
            context.Post(_ =>
            {
                if (!MainForm.ApplicationClosing)
                    AppUi.Report(Resources.ERRChannelLimit, Resources.ErrorDialogTitle, MessageBoxIcon.Error);
            }, null);
        }

        internal bool TryStopRecording(bool manual)
        {
            if (this.audioOperationInProgress)
            {
                return false;
            }
            // A close can overtake a stop begun by the panel or preset. Run its
            // original completion so publication, saving and UI updates stay paired.
            if (this.deviceController?.CompleteDeferredStop() == true)
            {
                return true;
            }

            ResultDataStatus status = this.resultData.ResultDataStatus;
            bool cleanupFailedStart = status.AudioStartCleanupPending;
            if (this.deviceController == null && !cleanupFailedStart)
            {
                return true;
            }
            bool audio = cleanupFailedStart || this.deviceController is AudioInputDeviceController;
            if (audio && !status.NeedsDeviceStop)
            {
                return true;
            }
            // A Stop entered while the device's own Stop still runs (AtomSpectra TCP/REST: its Stop question is open): the first Stop ends
            // the run and tells the views; this one only gives the device its turn - no second lease release, no second MeasurementTerminated
            // (the views, a save after it). The program closing is not held back by it. Other devices never report StopInProgress.
            bool nested = !cleanupFailedStart && !this.DeferredStopPending
                && this.deviceController.StopInProgress && !MainForm.ApplicationClosing;
            bool closing = MainForm.ApplicationClosing;
            try
            {
                // Join can pump sent window messages on the UI thread.
                this.audioOperationInProgress = audio;
                if (cleanupFailedStart)
                {
                    AudioInputDeviceController.ClosePreviousInput(status);
                }
                else
                {
                    this.deviceController.StopMeasurement(this.resultData, manual);
                }
            }
            catch (Exception ex) when (audio && (cleanupFailedStart || status.AudioStopRequestedAt.HasValue)
                && (ex is TimeoutException || ex is MMSystemException || ex is InvalidHandleException))
            {
                if (!AppUi.HasWindows)
                {
                    throw;
                }
                try
                {
                    System.Diagnostics.Trace.WriteLine("Audio measurement stop is pending: " + ex.Message);
                }
                catch (Exception)
                {
                    // A failed log writer must not prevent the caller from deferring completion.
                }
                if (manual)
                {
                    AppUi.Report(Resources.ERRAudioStopPending + Environment.NewLine + ex.Message, Resources.ErrorDialogTitle, MessageBoxIcon.Error);
                }
                return false;
            }
            finally
            {
                this.audioOperationInProgress = false;
            }

            if (cleanupFailedStart)
            {
                this.ReleaseDeviceLease();
                return true;
            }
            if (nested)
            {
                return true;
            }
            bool overflow = this.deviceController is AudioInputDeviceController input && input.LimitReached;
            if (audio)
            {
                this.retryPresetAudioStop = false;
            }
            this.ReleaseDeviceLease();
            if (MainForm.ApplicationClosing && !closing)
            {
                // the program began to close while this Stop asked its question (a modal loop): its forms are being torn down,
                // there are no views left to tell
                return true;
            }
            if (this.MeasurementTerminated != null)
            {
                this.MeasurementTerminated(this, new EventArgs());
            }
            if (overflow) ReportChannelLimit();
            return true;
        }

        public void DetachFromDevice()
        {
            ResultDataStatus status = this.resultData.ResultDataStatus;
            if (this.deviceController == null || this.audioOperationInProgress
                || status.AudioStartCleanupPending || status.AudioStopRequestedAt.HasValue
                || this.DeferredStopPending)
            {
                return;
            }
            this.deviceController.DetachFromDevice(this.resultData);
            this.ReleaseDeviceLease();
            if (this.MeasurementTerminated != null)
            {
                this.MeasurementTerminated(this, new EventArgs());
            }
        }

        // The one question before "Clear" (#BM-22); false = the user declined, nothing is to be cleared.
        public bool ConfirmClear()
        {
            return this.ConfirmClearAsking(null);
        }

        // ask = the window question of the caller (DCControlPanel: the release MessageBox without owner); used by every device except AtomSpectra TCP/REST.
        public bool ConfirmClearAsking(Func<bool> ask)
        {
            ResultDataStatus status = this.resultData.ResultDataStatus;
            if (status.AudioStartCleanupPending || status.AudioStopRequestedAt.HasValue || this.DeferredStopPending)
            {
                return false;
            }
            return this.deviceController != null ? this.deviceController.ConfirmClear(this.resultData, ask) : (ask != null ? ask() : DeviceController.AskClearDocument());
        }

        // "Clear" for the panel (#BM-22): one question, then the device is cleared. The caller clears the DOCUMENT only when this
        // returns true: after "No" neither the document nor the device is touched.
        public bool ConfirmAndClear()
        {
            return this.ConfirmAndClearAsking(null);
        }

        public bool ConfirmAndClearAsking(Func<bool> ask)
        {
            if (!this.ConfirmClearAsking(ask))
            {
                return false;
            }
            return this.TryClearMeasurementResult();
        }

        // Token: 0x060006AE RID: 1710 RVA: 0x0002814C File Offset: 0x0002634C
        public void ClearMeasurementResult()
        {
            this.TryClearMeasurementResult();
        }

        private bool TryClearMeasurementResult()
        {
            ResultDataStatus status = this.resultData.ResultDataStatus;
            if (status.AudioStartCleanupPending || status.AudioStopRequestedAt.HasValue || this.DeferredStopPending)
                return false;
            if (this.deviceController == null)
                return true;

            bool cleared = false;
            try
            {
                var beforeClear = Waterfall.SnapshotBeforeClear(this.resultData.EnergySpectrum);
                cleared = this.deviceController.TryClearMeasurementResult(this.resultData);
                if (cleared && beforeClear != null && Waterfall.Running)
                    Waterfall.Stop(beforeClear, WaterfallText.Get("RecordClear"));
                return cleared;
            } catch (Exception ex)
            {
                // Сброс накопителя ПРИБОРА. Метод `void`, читателя у неудачи нет
                // вовсе, а цена молчания та же, что у пустого спектра: не
                // обнулённые отсчёты прибора приедут в следующем же обновлении
                // (`update_hystogram` копирует НАКОПЛЕННУЮ гистограмму целиком) и
                // будут посчитаны как свежие. Без окон — отказ.
                if (!AppUi.HasWindows)
                {
                    throw new InvalidOperationException(
                        "BecqMoni: the device refused to clear its accumulated result (" + ex.GetType().Name + "): "
                        + ex.Message + " A headless run must not continue: counts that were not zeroed come back "
                        + "with the next update and look like a fresh measurement.", ex);
                }
                AppUi.Report(Resources.ERRBTNotSupportedByOS, "", MessageBoxIcon.None);
                return false;
            }
            finally
            {
                // П300: «Очистить» у AtomSpectra ставит начало «сейчас» и на
                // остановленном наборе. П305: у RadiaCode и Obsidian начало после
                // «Очистить» ставит первый пакет — правило зовётся там.
                if (cleared && !StartAwaitsPacket(this.deviceController))
                {
                    SampleTimeFollowsStart(this.resultData);
                }
            }
        }

        // Token: 0x060006AF RID: 1711 RVA: 0x0002816C File Offset: 0x0002636C
        public void OnTimer(object sender, EventArgs e)
        {
            ResultDataStatus resultDataStatus = this.resultData.ResultDataStatus;
            if (resultDataStatus.Recording && this.deviceController is AudioInputDeviceController input && input.LimitReached)
            {
                if (!this.audioOperationInProgress
                    && (!resultDataStatus.AudioStopRequestedAt.HasValue || !resultDataStatus.WaveIn.BufferWorkerRunning)
                    && TryStopRecording(false) && this.document != null)
                {
                    this.document.UpdateSpectrum = this.document.ResultDataFile.ResultDataList.Exists(
                        data => data.ResultDataStatus.Recording);
                    this.documentManager.SaveAfterMeasurementStop(this.document, this.saveOnMeasurementEnd);
                }
                return;
            }
            if (resultDataStatus.AudioStopRequestedAt.HasValue)
            {
                // A preset stop gets one automatic retry once the worker has exited.
                // The UI timer must not wait for a busy worker on every tick.
                if (this.retryPresetAudioStop && !this.audioOperationInProgress && !resultDataStatus.WaveIn.BufferWorkerRunning)
                {
                    this.retryPresetAudioStop = false;
                    this.TryStopAtPreset();
                }
                return;
            }
            if (resultDataStatus.Recording)
            {
                DeviceController controller = this.resultData.MeasurementController.DeviceController;
                if (controller is AtomSpectraDeviceController)
                {
                    //resultDataStatus.ElapsedTime = resultDataStatus.TotalTime;
                    AtomSpectraDeviceConfig devconfig = (AtomSpectraDeviceConfig)resultData.DeviceConfig.InputDeviceConfig;
                    if (!controller.StopInProgress && (devconfig.BaudRate == 38400 || devconfig.BaudRate == 115200))
                    {
                        // ⛔ `AMBER166` (05.10.2026): запрос `-sho` БЕЗ ожидания на
                        //    потоке окна. Здесь стояло `sendCommand("-sho")` +
                        //    `waitForAnswer("-ok collecting", 1000)` — такт окна
                        //    (100 мс) ждал ответа до секунды, а при выдернутом
                        //    кабеле — полную секунду на каждом такте. Ответ ловит
                        //    поток чтения; новый запрос уходит, когда прежний
                        //    отвечен или истёк его срок — темп опроса прежний.
                        AtomSpectraVCPIn.getInstance(this.resultData.DeviceConfig.Guid).RequestShow();
                    }
                }

                if (controller is AudioInputDeviceController audio)
                {
                    resultDataStatus.ElapsedTime = DateTime.Now - this.resultData.StartTime + resultDataStatus.TotalTime;
                    audio.SetMeasurementTimes(this.resultData.EnergySpectrum, resultDataStatus.ElapsedTime.TotalSeconds);
                }
                else
                {
                    // A device that measures live time itself writes it from its controller.
                    SetSpectrumTimes(this.resultData.EnergySpectrum, resultDataStatus.ElapsedTime.TotalSeconds,
                                     this.resultData.DeviceConfig, controller is IDeviceLiveTimeSource);
                }
                Waterfall.Tick(this.resultData.EnergySpectrum);
            }
            else
            {
                bool testing = resultDataStatus.Testing;
            }
            // Preset time elapsed
            if (resultDataStatus.Recording && Waterfall.LimitSeconds(resultDataStatus) >= (double)resultDataStatus.PresetTime)
            {
                if (this.deviceController != null && this.deviceController.StopInProgress)
                {
                    // the device's first Stop still runs (AtomSpectra: its Stop question is open): that Stop ends the run, the preset
                    // does not end it again (no second save, no completion sound)
                    return;
                }
                if (!this.TryStopAtPreset())
                {
                    this.retryPresetAudioStop = resultDataStatus.AudioStopRequestedAt.HasValue;
                }
            }
        }

        bool audioOperationInProgress;
        bool retryPresetAudioStop;

        internal bool DeferredStopPending => this.deviceController?.DeferredStopPending == true;

        bool TryStopAtPreset()
        {
            if (this.deviceController?.BeginDeferredStop(this.resultData, () => this.TryStopAtPreset()) == true)
            {
                return false;
            }
            if (!this.TryStopRecording(false))
            {
                return false;
            }
            this.document.UpdateSpectrum = this.document.ResultDataFile.ResultDataList.Exists(
                data => data.ResultDataStatus.Recording);
            this.documentManager.SaveAfterMeasurementStop(this.document, this.saveOnMeasurementEnd);
            GlobalConfigInfo globalConfig = GlobalConfigManager.GetInstance().GlobalConfig;
            string measurementCompletion = globalConfig.SoundConfig.MeasurementCompletion;
            if (measurementCompletion != null && measurementCompletion != "")
            {
                MeasurementController.PlayCompletionSound(measurementCompletion);
            }
            return true;
        }

        /// <summary>
        /// (П316, Н21) Звук конца набора. Файл, выбранный когда-то в настройках, мог
        /// быть переименован, удалён или не быть WAV — тогда <c>SoundPlayer.Play</c>
        /// бросал ровно в момент конца долгого набора (после остановки и записи
        /// документа), и человек получал окно необработанного исключения. Звук — не
        /// повод для окна: отказ уходит строкой в журнал (<see cref="AppLog"/>).
        /// </summary>
        internal static void PlayCompletionSound(string path)
        {
            try
            {
                if (!System.IO.File.Exists(path))
                {
                    System.Diagnostics.Trace.WriteLine("MeasurementController: completion sound file not found: " + path);
                    return;
                }
                SoundPlayer soundPlayer = new SoundPlayer(path);
                soundPlayer.Play();
            }
            catch (Exception ex)
            {
                System.Diagnostics.Trace.WriteLine("MeasurementController: completion sound not played: " + path
                    + ": " + AppUi.Reason(ex));
            }
        }

        // Token: 0x04000377 RID: 887
        DeviceConfigManager deviceConfigManager = DeviceConfigManager.GetInstance();

        // Token: 0x04000379 RID: 889
        DocumentManager documentManager = DocumentManager.GetInstance();

        // Token: 0x0400037A RID: 890
        ResultData resultData;

        // Token: 0x0400037B RID: 891
        DocEnergySpectrum document;

        // Token: 0x0400037C RID: 892
        DeviceController deviceController;

        // Token: 0x0400037D RID: 893
        bool saveOnMeasurementEnd;
    }

    /// <summary>
    /// ⛔ П305 (14.10.2026). Прибор, у которого начало набора ставит ПЕРВЫЙ ПАКЕТ
    /// ДАННЫХ, а не нажатие (RadiaCode, Obsidian; разбор у
    /// <see cref="MeasurementController.StartSetByFirstPacket"/>). Читатель — двери
    /// <see cref="MeasurementController"/>: пока начало ждёт пакета, правило П300
    /// у двери не зовётся; и такт окна <c>MainForm.OnTimer</c> (П307) — конец
    /// набора за часами не идёт (<see cref="MeasurementController.StartAwaitsFirstPacket"/>).
    /// </summary>
    internal interface IDeviceStartsOnFirstPacket
    {
        /// <summary>Начало ждёт первого пакета этого набора.</summary>
        bool StartAwaitsPacket { get; }
    }
}
