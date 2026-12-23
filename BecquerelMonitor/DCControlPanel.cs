using BecquerelMonitor.Properties;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace BecquerelMonitor
{
    // Token: 0x02000030 RID: 48
    public partial class DCControlPanel : ToolWindow
    {
        // Token: 0x17000120 RID: 288
        // (get) Token: 0x06000288 RID: 648 RVA: 0x0000B384 File Offset: 0x00009584
        // (set) Token: 0x06000289 RID: 649 RVA: 0x0000B3B0 File Offset: 0x000095B0
        public int PresetTime
        {
            get
            {
                int result;
                if (!UserNumber.TryParseInt(this.realTimeLimitTextBox.Text, out result))
                {
                    return -1;
                }
                return result;
            }
            set
            {
                this.realTimeLimitTextBox.Text = value.ToString(CultureInfo.InvariantCulture);
            }
        }

        // Token: 0x0600028A RID: 650 RVA: 0x0000B3C4 File Offset: 0x000095C4
        public DCControlPanel(MainForm mainForm)
        {
            this.InitializeComponent();
            this.InitializeWaterfallRecordPanel();
            // (`AMBER319`, 08.11.2026) Список «Геометрия» рисуется своими руками: перед
            // геометрией со старой кривой или старой матрицей — та же метка «!» на красной
            // подложке, что во вкладке «Эффективность» конфигурации прибора, и тем же
            // правилом (`EfficiencyStaleMark`). Метки считает `UpdateEfficiencyList`.
            this.efficiencyComboBox.DrawMode = DrawMode.OwnerDrawFixed;
            this.efficiencyComboBox.DrawItem += this.efficiencyComboBox_DrawItem;
            // (`AMBER264`) Подсказки из resx — блоком по ширине `AppUi.TipWidth`.
            AppUi.WrapToolTips(this.toolTip1, this);
            this.mainForm = mainForm;
            this.startBtn.Enabled = true;
            this.stopBtn.Enabled = false;
            this.reloadFromConfigBtn.Enabled = true;
            this.attachBtn.Text = Resources.Attach_BTN;
            this.attachBtn.Visible = false;
            this.UpdateDeviceConfigList();
            this.deviceConfigManager.DeviceConfigListChanged += this.manager_DeviceConfigChanged;
            // (П315, 15.10.2026) Подписка на одиночку снимается вместе с панелью. Смена
            // раскладки («User layout» / «Expert layout») закрывает панель и ставит новую
            // (`MainForm.InitializeToolViews`), а событие `DeviceConfigManager` держало
            // каждую прежнюю до конца программы и звало её обработчик на закрытых
            // элементах. Мерено `P315GdiLeakProbe --mode=layout`: после 8 смен живы все
            // 8 прежних панелей, подписчиков 9.
            this.Disposed += this.DCControlPanel_Disposed;
        }

        void DCControlPanel_Disposed(object sender, EventArgs e)
        {
            this.deviceConfigManager.DeviceConfigListChanged -= this.manager_DeviceConfigChanged;
        }

        // Token: 0x0600028B RID: 651 RVA: 0x0000B468 File Offset: 0x00009668
        void manager_DeviceConfigChanged(object sender, DeviceConfigChangedEventArgs e)
        {
            if (this.mainForm.MeasurementDocument == null)
            {
                return;
            }
            this.UpdateDeviceConfigList();
            this.ShowDocumentStatus();
        }

        // Token: 0x0600028D RID: 653 RVA: 0x0000B4D4 File Offset: 0x000096D4
        void UpdateDeviceConfigList()
        {
            this.devConfigComboBox.Items.Clear();
            for (int i = 0; i < this.deviceConfigManager.DeviceConfigList.Count; i++)
            {
                DeviceConfigInfo deviceConfigInfo = this.deviceConfigManager.DeviceConfigList[i];
                this.devConfigComboBox.Items.Add(deviceConfigInfo.Name);
            }
        }

        // Token: 0x0600028F RID: 655 RVA: 0x0000B5BC File Offset: 0x000097BC
        void button1_Click(object sender, EventArgs e)
        {
            this.StartMeasurement();
        }

        void button11_Click(object sender, EventArgs e)
        {
            if (this.attachBtn.Text == Resources.Attach_BTN)
            {
                if (this.mainForm.ActiveWaterfall?.SourcePath != null)
                {
                    ResumeWaterfall(this.mainForm.ActiveWaterfall, true);
                    return;
                }
                bool result = this.AttachToDevice();
                if (!result) return;
                this.attachBtn.Text = Resources.Detach_BTN;
            } else
            {
                this.DetachFromDevice();
                this.attachBtn.Text = Resources.Attach_BTN;
            }
            
        }

        // Token: 0x06000290 RID: 656 RVA: 0x0000B5C4 File Offset: 0x000097C4
        // replacing (AtomSpectra "Replace document spectrum"): the document's time goes away with its spectrum, it is not held against the preset
        public void StartMeasurement(bool replacing = false)
        {
            DocEnergySpectrum activeDocument = this.mainForm.MeasurementDocument;
            if (activeDocument == null)
            {
                return;
            }
            ResultData activeResultData = activeDocument.ActiveResultData;
            ResultDataStatus resultDataStatus = activeResultData.ResultDataStatus;
            if (resultDataStatus.Recording && resultDataStatus.WaveIn != null)
            {
                return;
            }
            if (this.PresetTime < 0)
            {
                MessageBox.Show(Resources.ERRInvalidPresetTime, Resources.InvalidValueDialogTitle, MessageBoxButtons.OK, MessageBoxIcon.Exclamation); // П319 Н6: заголовок и значок
                return;
            }
            resultDataStatus.PresetTime = this.PresetTime;
            // Defer the resume decision until the file is locked and its clock verified.
            if (this.mainForm.ActiveWaterfall?.SourcePath != null)
            {
                ResumeWaterfall(this.mainForm.ActiveWaterfall, false);
                return;
            }
            if (!replacing && activeResultData.MeasurementController.Waterfall.LimitSeconds(resultDataStatus) >= this.PresetTime)
            {
                // (`AMBER241`(10), 20.10.2026) Отказ — словами. Прежде «Старт» здесь молча
                // возвращался: время спектра уже не меньше лимита, мерить дальше нечего, а
                // человек жал кнопку и не видел ни ответа, ни причины. Зовут сюда только
                // кнопка «Старт» и пункт меню — оба руками человека.
                MessageBox.Show(String.Format(CultureInfo.InvariantCulture, Resources.MSGPresetTimeReached, this.PresetTime),
                                Resources.NotificationDialogTitle, MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            if (this.mainForm.ActiveWaterfall != null)
            {
                StartWaterfall(this.mainForm.ActiveWaterfall, false);
                return;
            }
            activeDocument.Dirty = true;
            activeDocument.UpdateSpectrum = true;
            activeResultData.Dirty = true;
            this.mainForm.setAutosaveToDocument(activeDocument);
            DCPulseView dcpulseView = this.mainForm.DCPulseView;
            activeResultData.MeasurementController.StartRecording();
            if (activeDocument.PulseDetector != null)
            {
                activeDocument.PulseDetector.PulseView = dcpulseView.PulseView;
                activeDocument.PulseDetector.NGPulseView = dcpulseView.NGPulseView;
                activeDocument.PulseDetector.DoUpdatePulseView = this.mainForm.DoUpdatePulseView;
            }
            this.mainForm.UpdateSampleInfo();
            this.ShowDocumentStatus();
        }

        public bool AttachToDevice()
        {
            DocEnergySpectrum activeDocument = this.mainForm.MeasurementDocument;
            if (activeDocument == null)
            {
                return false;
            }
            ResultData activeResultData = activeDocument.ActiveResultData;
            ResultDataStatus resultDataStatus = activeResultData.ResultDataStatus;
            if (this.PresetTime < 0)
            {
                MessageBox.Show(Resources.ERRInvalidPresetTime, Resources.InvalidValueDialogTitle, MessageBoxButtons.OK, MessageBoxIcon.Exclamation); // П319 Н6: заголовок и значок
                return false;
            }
            resultDataStatus.PresetTime = this.PresetTime;
            if (WaterfallLimitReached(resultDataStatus)) return false;
            if (activeResultData.MeasurementController.Waterfall.LimitSeconds(resultDataStatus) >= this.PresetTime)
            {
                return false;
            }
            if (this.mainForm.ActiveWaterfall != null)
                return StartWaterfall(this.mainForm.ActiveWaterfall, true);
            activeDocument.Dirty = true;
            activeDocument.UpdateSpectrum = true;
            activeResultData.Dirty = true;
            this.mainForm.setAutosaveToDocument(activeDocument);
            DCPulseView dcpulseView = this.mainForm.DCPulseView;
            bool result = activeResultData.MeasurementController.AttachToDevice();
            if (activeDocument.PulseDetector != null)
            {
                activeDocument.PulseDetector.PulseView = dcpulseView.PulseView;
                activeDocument.PulseDetector.NGPulseView = dcpulseView.NGPulseView;
                activeDocument.PulseDetector.DoUpdatePulseView = this.mainForm.DoUpdatePulseView;
            }
            this.mainForm.UpdateSampleInfo();
            this.ShowDocumentStatus();
            return result;
        }

        // Token: 0x06000291 RID: 657 RVA: 0x0000B6BC File Offset: 0x000098BC
        void button2_Click(object sender, EventArgs e)
        {
            this.StopMeasurement();
        }

        // Token: 0x06000292 RID: 658 RVA: 0x0000B6C4 File Offset: 0x000098C4
        public void StopMeasurement(bool manual = true)
        {
            DocEnergySpectrum activeDocument = this.mainForm.MeasurementDocument;
            if (activeDocument == null)
            {
                return;
            }
            this.StopMeasurement(activeDocument, activeDocument.ActiveResultData, manual);
        }

        internal void StopMeasurement(DocEnergySpectrum document, ResultData resultData, bool manual)
        {
            this.StopMeasurement(document, resultData, manual, false);
        }

        private void StopMeasurement(DocEnergySpectrum document, ResultData resultData, bool manual, bool finishDeferredStop)
        {
            ResultDataStatus status = resultData.ResultDataStatus;
            if (!status.NeedsDeviceStop)
            {
                return;
            }
            bool cleanupOnly = status.AudioStartCleanupPending;
            DeviceController device = resultData.MeasurementController.DeviceController;
            if (!finishDeferredStop && device != null && device.StopInProgress)
            {
                return;   // the first Stop of the device still runs (AtomSpectra: its Stop question is open): it ends the run, saves and shows it
            }
            if (device?.BeginDeferredStop(resultData, () => this.StopMeasurement(document, resultData, manual, true)) == true)
            {
                return;
            }
            bool audio = device is AudioInputDeviceController;
            bool closing = MainForm.ApplicationClosing;
            if (!resultData.MeasurementController.TryStopRecording(manual))
            {
                return;
            }
            if (MainForm.ApplicationClosing && !closing)
            {
                return;   // the program began to close while that question was open (a modal loop): its forms are being torn down
            }
            bool anotherRecording = document.ResultDataFile.ResultDataList.Any(result => result.ResultDataStatus.Recording);
            document.UpdateSpectrum = anotherRecording;
            if ((manual || !audio || !anotherRecording) && ReferenceEquals(document.ActiveResultData, resultData))
            {
                if (document.PulseDetector != null)
                {
                    document.PulseDetector.DoUpdatePulseView = false;
                }
            }
            if (!this.IsDisposed && ReferenceEquals(this.mainForm.MeasurementDocument, document))
            {
                this.ShowDocumentStatus();
            }
            bool awaitingAudioCleanup = !manual && audio && document.ResultDataFile.ResultDataList.Any(result =>
                result.ResultDataStatus.AudioStopRequestedAt.HasValue || result.ResultDataStatus.WaveIn?.BufferWorkerFailed == true);
            this.documentManager.SaveAfterMeasurementStop(document, !cleanupOnly && !awaitingAudioCleanup && document.AutoSave);
        }

        public void DetachFromDevice()
        {
            DocEnergySpectrum activeDocument = this.mainForm.MeasurementDocument;
            if (activeDocument == null)
            {
                return;
            }
            ResultData activeResultData = activeDocument.ActiveResultData;
            if (!activeResultData.ResultDataStatus.Recording
                || activeResultData.MeasurementController.DeferredStopPending)
            {
                return;
            }
            activeDocument.UpdateSpectrum = false;
            activeResultData.MeasurementController.DetachFromDevice();
            if (activeDocument.PulseDetector != null)
            {
                activeDocument.PulseDetector.DoUpdatePulseView = false;
            }
            this.ShowDocumentStatus();
        }

        // Token: 0x06000293 RID: 659 RVA: 0x0000B730 File Offset: 0x00009930
        void button7_Click(object sender, EventArgs e)
        {
            this.ClearMeasurementResult();
        }

        // Token: 0x06000294 RID: 660 RVA: 0x0000B738 File Offset: 0x00009938
        public void ClearMeasurementResult()
        {
            DocEnergySpectrum activeDocument = this.mainForm.ActiveDocument;
            if (activeDocument == null)
            {
                return;
            }
            ResultData activeResultData = activeDocument.ActiveResultData;
            // #BM-22: ONE question; the device may ask it itself (AtomSpectra REST: with the board's numbers)
            // other devices ask exactly as the release did: MessageBox without owner, "No" = nothing is cleared
            if (!activeResultData.MeasurementController.ConfirmAndClearAsking(() => MessageBox.Show(Resources.MSGClearSpectrum, Resources.ConfirmationDialogTitle, MessageBoxButtons.YesNo, MessageBoxIcon.Exclamation) != DialogResult.No))
            {
                return;
            }
            ResultDataStatus resultDataStatus = activeResultData.ResultDataStatus;
            resultDataStatus.TotalTime = TimeSpan.FromSeconds(0.0);
            resultDataStatus.ElapsedTime = TimeSpan.FromSeconds(0.0);
            activeDocument.ClearSpectrum();
            activeDocument.Dirty = true;
            this.ShowDocumentStatus();
            // П300: прибор мог сдвинуть начало, а с ним — время пробы с меткой 1970
            // (`MeasurementController.SampleTimeFollowsStart`). Вкладка пробы обязана
            // показать новые: иначе `MainForm.SaveActiveDocument` → `SaveFormContents`
            // вернул бы в документ прежнюю дату из поля. Так же делает «Пуск» выше.
            this.mainForm.UpdateSampleInfo();
        }

        // Token: 0x06000295 RID: 661 RVA: 0x0000B7CC File Offset: 0x000099CC
        public void ShowDocumentStatus()
        {
            UpdateDeviceConfigList();
            DocEnergySpectrum activeDocument = this.mainForm.MeasurementDocument;
            if (activeDocument == null)
            {
                this.UpdateWaterfallRecordPanel();
                return;
            }
            ResultData activeResultData = activeDocument.ActiveResultData;
            ResultDataStatus resultDataStatus = activeResultData.ResultDataStatus;
            this.formUpdating = true;
            this.spectrumNameLbl.Text = Path.GetFileName(activeDocument.Filename);
            this.saveWhenFinishedCheckBox.Checked = activeDocument.ActiveResultData.MeasurementController.SaveOnMeasurementEnd;
            bool flag = false;
            for (int i = 0; i < this.deviceConfigManager.DeviceConfigList.Count; i++)
            {
                DeviceConfigInfo deviceConfigInfo = this.deviceConfigManager.DeviceConfigList[i];
                if (activeResultData.DeviceConfig.Guid == deviceConfigInfo.Guid)
                {
                    this.devConfigComboBox.SelectedIndex = i;
                    flag = true;
                    break;
                }
            }
            if (!flag)
            {
                this.devConfigComboBox.SelectedIndex = -1;
            }
            this.UpdateEfficiencyList(activeResultData);
            this.textBox1.Text = ResultData.BackgroundFileLabel(activeResultData.BackgroundSpectrumFile);
            this.realTimeLimitTextBox.Text = resultDataStatus.PresetTime.ToString(CultureInfo.InvariantCulture);
            if (resultDataStatus.Recording)
            {
                this.startBtn.Enabled = false;
                this.stopBtn.Enabled = true;
                this.devConfigComboBox.Enabled = false;
                this.reloadFromConfigBtn.Enabled = false;
                this.attachBtn.Text = Resources.Detach_BTN;
            }
            else
            {
                this.startBtn.Enabled = true;
                this.stopBtn.Enabled = resultDataStatus.AudioStartCleanupPending;
                this.devConfigComboBox.Enabled = !resultDataStatus.AudioStartCleanupPending;
                this.reloadFromConfigBtn.Enabled = !resultDataStatus.AudioStartCleanupPending;
                this.attachBtn.Text = Resources.Attach_BTN;
            }
            this.ShowRecordingStatus();
            if (this.mainForm.MeasurementDocument.ActiveResultData.DeviceConfig.DeviceType == "AtomSpectraVCP")
            {
                this.attachBtn.Visible = true;
            } else
            {
                this.attachBtn.Visible = false;
            }
            this.UpdateWaterfallRecordPanel();
            this.formUpdating = false;
        }

        // Token: 0x06000296 RID: 662 RVA: 0x0000B9E4 File Offset: 0x00009BE4
        public void ShowRecordingStatus()
        {
            DocEnergySpectrum activeDocument = this.mainForm.MeasurementDocument;
            if (activeDocument == null)
            {
                return;
            }
            ResultData activeResultData = activeDocument.ActiveResultData;
            ResultDataStatus resultDataStatus = activeResultData.ResultDataStatus;
            this.ShowMeasurementProgressBar();
            // The six values on a spectrogram belong to the selected rows.
            // The acquisition timer only updates the progress indicator.
            if (this.mainForm.ActiveWaterfall != null) return;
            double totalSeconds = resultDataStatus.ElapsedTime.TotalSeconds;
            this.totalCntTextBox.Text = activeResultData.EnergySpectrum.TotalPulseCount.ToString(CultureInfo.InvariantCulture);
            this.validCntTextBox.Text = activeResultData.EnergySpectrum.ValidPulseCount.ToString(CultureInfo.InvariantCulture);
            long invalidPulseCount = activeResultData.EnergySpectrum.TotalPulseCount - activeResultData.EnergySpectrum.ValidPulseCount;
            this.invalidCountsTextBox.Text = invalidPulseCount.ToString(CultureInfo.InvariantCulture); //invalid pulses
            string liveTimeWarning = EnergySpectrumView.LiveTimeWarning(activeResultData.EnergySpectrum);
            this.toolTip1.SetToolTip(this.liveTimetextBox, liveTimeWarning ?? "");
            this.toolTip1.SetToolTip(this.deadTimetextBox, liveTimeWarning ?? "");
            this.toolTip1.SetToolTip(this.countRateTextBox,
                activeResultData.EnergySpectrum.HasUnreliableLiveTime ? Resources.LiveTimeObservedCps : "");
            if (activeResultData.EnergySpectrum.HasUnreliableLiveTime)
            {
                this.liveTimetextBox.Text = Resources.LiveTimeUnavailable;
                this.countRateTextBox.Text = activeResultData.EnergySpectrum.ObservedCountRate.ToString("f2", CultureInfo.InvariantCulture);
                this.deadTimetextBox.Text = Resources.LiveTimeUnavailable;
                this.deadTimetextBox.ForeColor = Color.DarkRed;
                return;
            }
            this.liveTimetextBox.Text = activeResultData.EnergySpectrum.LiveTime.ToString("f2", CultureInfo.InvariantCulture);
            double cps = 0.0;
            double deadTime = 0.0;
            if (totalSeconds != 0.0)
            {
                cps = (double)activeResultData.EnergySpectrum.ValidPulseCount / totalSeconds;
                if (activeResultData.EnergySpectrum.LiveTime != 0)
                {
                    deadTime = (double)100.0 * (totalSeconds - activeResultData.EnergySpectrum.LiveTime) / totalSeconds;
                } else
                {
                    // (`AMBER254`, 20.10.2026) Живое время 0 — двух родов. Не задано (файл без живого
                    // времени: счёт идёт по полному) — мёртвого времени не показываем, как прежде.
                    // Прибор насыщен: n·τ ≥ 1, и LiveTime.Calculate зажимает живое время в 0 — тогда
                    // мёртвое время 100 %, а не «0.0000» чёрным. Признак — то же правило, что в Calculate.
                    var audio = activeResultData.MeasurementController?.DeviceController as AudioInputDeviceController;
                    double tau = audio?.GetMeasurementDeadTime(activeResultData.EnergySpectrum)
                        ?? activeResultData.DeviceConfig?.InputDeviceConfig?.DeadTime() ?? 0.0;
                    double measured = activeResultData.EnergySpectrum.MeasurementTime;
                    long total = activeResultData.EnergySpectrum.TotalPulseCount;
                    deadTime = (tau > 0.0 && measured > 0.0 && total > 0 && total / measured * tau >= 1.0) ? 100.0 : 0.0;
                }
            }
            this.countRateTextBox.Text = cps.ToString("f2", CultureInfo.InvariantCulture);
            if (deadTime <= 20.0)
            {
                this.deadTimetextBox.ForeColor = Color.Black;
            } else if (deadTime > 20.0 && deadTime <= 50.0)
            {
                this.deadTimetextBox.ForeColor = Color.DarkOrange;
            } else if (deadTime > 50.0)
            {
                this.deadTimetextBox.ForeColor = Color.DarkRed;
            }
            this.deadTimetextBox.BackColor = this.deadTimetextBox.BackColor;
            this.deadTimetextBox.Text = deadTime.ToString("f4", CultureInfo.InvariantCulture);
        }

        // Token: 0x06000297 RID: 663 RVA: 0x0000BAD8 File Offset: 0x00009CD8
        void ShowMeasurementProgressBar()
        {
            DocEnergySpectrum activeDocument = this.mainForm.MeasurementDocument;
            ResultData activeResultData = activeDocument.ActiveResultData;
            ResultDataStatus resultDataStatus = activeResultData.ResultDataStatus;
            double totalSeconds = activeResultData.MeasurementController?.Waterfall.LimitSeconds(resultDataStatus)
                ?? resultDataStatus.ElapsedTime.TotalSeconds;
            // AMBER177: предел 0 у пустого спектра давал 0/0 = NaN, и полоса
            // бросала на каждом обновлении. Предел ≤ 0 означает «уже достигнут»
            // (набор при нём не стартует и останавливается сразу,
            // MeasurementController.cs: ElapsedTime >= PresetTime), поэтому
            // набранный спектр — 100 %, пустой — 0 %, как и прежде при x/0 = +∞.
            double progress;
            if (resultDataStatus.PresetTime <= 0)
            {
                progress = totalSeconds > 0.0 ? 100.0 : 0.0;
            }
            else
            {
                progress = totalSeconds / (double)resultDataStatus.PresetTime * 100.0;
            }
            if (double.IsNaN(progress) || double.IsInfinity(progress))
            {
                progress = 0.0;
            }
            if (progress < 0.0)
            {
                progress = 0.0;
            }
            if (progress > 100.0)
            {
                progress = 100.0;
            }
            this.percentageProgressBar1.DoubleValue = progress;
            this.percentageProgressBar1.PriorText = activeResultData.MeasurementController?.DeferredStopPending == true
                ? Resources.AmplitudaSerialStopping : double.IsNaN(totalSeconds) ? "…" : ((long)totalSeconds).ToString(CultureInfo.InvariantCulture);
            this.percentageProgressBar1.Invalidate();
        }

        void percentageProgressBar1_Click(object sender, EventArgs e)
        {
            this.percentageProgressBar1.DisplayFormatCycle(e);
        }

        // Token: 0x06000298 RID: 664 RVA: 0x0000BB90 File Offset: 0x00009D90
        void DCControlPanel_Load(object sender, EventArgs e)
        {
        }

        // Token: 0x06000299 RID: 665 RVA: 0x0000BB94 File Offset: 0x00009D94
        void button10_Click(object sender, EventArgs e)
        {
            DocEnergySpectrum activeDocument = this.mainForm.MeasurementDocument;
            ResultData activeResultData = activeDocument.ActiveResultData;
            DeviceConfigInfo config = null;
            if (activeDocument != null)
            {
                config = activeResultData.DeviceConfig;
            }
            this.mainForm.ShowDeviceConfigForm(config);
        }

        // Token: 0x0600029A RID: 666 RVA: 0x0000BBD4 File Offset: 0x00009DD4
        void comboBox1_SelectedIndexChanged(object sender, EventArgs e)
        {
            if (this.formUpdating)
            {
                return;
            }
            DocEnergySpectrum activeDocument = this.mainForm.MeasurementDocument;
            if (activeDocument == null || this.devConfigComboBox.SelectedIndex == -1)
            {
                return;
            }
            ResultData activeResultData = activeDocument.ActiveResultData;
            DeviceConfigInfo deviceConfig = activeResultData.DeviceConfig;
            activeResultData.DeviceConfig = this.deviceConfigManager.DeviceConfigList[this.devConfigComboBox.SelectedIndex];
            activeResultData.DeviceConfigReference = activeResultData.DeviceConfig.CreateReference();
            if (deviceConfig.Guid != activeResultData.DeviceConfig.Guid)
            {
                // (`AMBER269`, дефект 2) Назначение прибора спектру: калибровки
                //   спектра с данными остаются его (см. ApplyDeviceConfigChange).
                if (!this.ApplyDeviceConfigChange(takeDeviceCalibration: false))
                {
                    activeResultData.DeviceConfig = deviceConfig;
                    activeResultData.DeviceConfigReference = activeResultData.DeviceConfig.CreateReference();
                    this.ShowDocumentStatus();
                }
                this.mainForm.ShowMeasurementResult(true);
            }
        }

        /// <summary>
        /// Наполнить список кривых эффективности и показать в нём ту, по
        /// которой считается активность этого спектра.
        ///
        /// Список берётся у АКТИВНОЙ конфигурации прибора: кривая привязана к
        /// прибору и геометрии, и предлагать чужие значило бы предлагать
        /// заведомо неверную активность.
        ///
        /// Кривая самого спектра добавляется в список, даже если у прибора её
        /// нет. Файл спектра несёт СВОЮ копию и приходит от человека, у
        /// которого этой конфигурации прибора нет вовсе; выбросить её молча
        /// значило бы потерять единственное, по чему активность в этом файле
        /// вообще считается.
        /// </summary>
        void UpdateEfficiencyList(ResultData activeResultData)
        {
            int selected;
            List<object> items = BuildEfficiencyItems(
                activeResultData.Efficiency, activeResultData.FileEfficiency,
                this.CurrentDeviceConfig(activeResultData), out selected);

            // (`AMBER319`) Метки «!» считаются здесь, при заполнении, а не в DrawItem:
            // решение о матрице читает её файл со склада. Считаются ДО заполнения —
            // первая же перерисовка списка рисует уже с ними.
            this.efficiencyStaleMarks = StaleMarks(items);
            this.efficiencyComboBox.Items.Clear();
            foreach (object item in items)
            {
                this.efficiencyComboBox.Items.Add(item);
            }

            this.efficiencyComboBox.SelectedIndex = selected;
            this.clearEfficiencyBtn.Enabled = activeResultData.Efficiency != null;
        }

        /// <summary>
        /// Что показать в списке и что в нём выбрать. Вынесено из
        /// <see cref="UpdateEfficiencyList"/> и сделано статическим, потому что
        /// здесь вся логика, а там осталось одно присвоение: панель без
        /// MainForm не собрать, и проверить составление списка иначе нечем.
        ///
        /// Порядок: «нет кривой», родная кривая спектра, кривые прибора,
        /// и последней — та, что не нашлась нигде.
        /// </summary>
        public static List<object> BuildEfficiencyItems(EfficiencyConfigData current,
                                                        EfficiencyConfigData own,
                                                        DeviceConfigInfo device,
                                                        out int selected)
        {
            List<object> items = new List<object> { Resources.EfficiencyTabNone };
            selected = 0;

            // Родная кривая спектра идёт своей строкой — даже когда её Guid
            // совпадает с кривой прибора. Совпадение Guid ничего не обещает: у
            // прибора кривую с тех пор могли переименовать и пересчитать, а в
            // файле лежит та, по которой активность этого спектра и посчитана.
            if (own != null)
            {
                items.Add(new SpectrumEfficiencyItem(own));
                if (object.ReferenceEquals(current, own))
                {
                    selected = items.Count - 1;
                }
            }

            bool foreign = current != null && !object.ReferenceEquals(current, own);
            bool found = false;
            if (device != null && device.EfficiencyConfigs != null)
            {
                foreach (EfficiencyConfigData item in device.EfficiencyConfigs)
                {
                    items.Add(item);
                    if (foreign && item.Guid == current.Guid)
                    {
                        selected = items.Count - 1;
                        found = true;
                    }
                }
            }

            // Кривая, которой нет ни в файле, ни у прибора: так бывает после
            // смены конфигурации прибора на форме. Показать её всё равно надо —
            // по ней сейчас считается активность.
            if (foreign && !found)
            {
                items.Add(current);
                selected = items.Count - 1;
            }

            return items;
        }

        /// <summary>
        /// Что положить в спектр по выбранной строке списка.
        ///
        /// Вынесено потому, что кривую выбирают в двух местах — здесь и в
        /// диалоге разложения (<c>DocEnergySpectrum.EnsureFsaEfficiency</c>), —
        /// а вся разница между «родной» и «кривой прибора» держится на СПОСОБЕ
        /// присвоения, и разойтись этим двум местам нельзя.
        ///
        /// Родная кривая спектра кладётся ТЕМ ЖЕ объектом: тождество ссылок и
        /// есть признак «выбрана родная» (см. <c>ResultData.FileEfficiency</c>).
        /// Кривая прибора — КОПИЕЙ (см. <c>ResultData.Efficiency</c>): спектр
        /// уносит её с собой, и правка её у прибора задним числом менять
        /// измеренную активность не должна. Строка «нет кривой» — null.
        /// </summary>
        public static EfficiencyConfigData EfficiencyFromItem(object item)
        {
            SpectrumEfficiencyItem own = item as SpectrumEfficiencyItem;
            if (own != null)
            {
                return own.Config;
            }

            EfficiencyConfigData chosen = item as EfficiencyConfigData;
            return chosen == null ? null : chosen.Copy();
        }

        /// <summary>
        /// Конфигурация прибора этого спектра, взятая из менеджера по Guid.
        ///
        /// Именно из менеджера, а не из самого спектра: сохранение конфигурации
        /// прибора заменяет её объект целиком (DeviceConfigManager.SaveConfig
        /// кладёт в список клон), и копия, на которую ссылается спектр,
        /// остаётся той, что была на момент открытия документа. Только что
        /// созданной кривой в ней нет, и в списке она не появлялась до
        /// перезапуска.
        ///
        /// Не нашлась — остаётся копия из самого спектра: файл пришёл от
        /// человека, у которого этот прибор есть, а у нас его нет.
        /// </summary>
        public static DeviceConfigInfo CurrentDeviceConfig(DeviceConfigInfo own,
                                                          List<DeviceConfigInfo> known)
        {
            if (own == null)
            {
                return null;
            }

            if (known != null)
            {
                foreach (DeviceConfigInfo config in known)
                {
                    if (config.Guid == own.Guid)
                    {
                        return config;
                    }
                }
            }

            return own;
        }

        DeviceConfigInfo CurrentDeviceConfig(ResultData activeResultData)
        {
            return CurrentDeviceConfig(activeResultData.DeviceConfig,
                                       this.deviceConfigManager.DeviceConfigList);
        }

        /// <summary>
        /// Строка списка для РОДНОЙ кривой спектра. Отдельный тип нужен только
        /// ради подписи: без пометки две строки с одинаковым именем ничем не
        /// отличались бы, а выбор между ними меняет посчитанную активность.
        /// </summary>
        public sealed class SpectrumEfficiencyItem
        {
            public readonly EfficiencyConfigData Config;

            public SpectrumEfficiencyItem(EfficiencyConfigData config)
            {
                this.Config = config;
            }

            public override string ToString()
            {
                return string.Format(Resources.EfficiencyFromFile, this.Config.Name);
            }
        }

        /// <summary>
        /// (`AMBER319`) Метки «!» строк списка — по индексу строки, а не по Guid.
        /// Guid не различает строки: родная кривая спектра («… — из файла спектра»)
        /// может нести тот же Guid, что кривая прибора, а судится СВОЯ копия — её
        /// клеймо и её геометрия (решение Amber 07.11.2026: «Тем же правилом
        /// (Рекомендую)»). Матрица пункта из файла — та, что возьмёт разбор
        /// (<see cref="EfficiencyStaleMark.MatrixStaleAsAnalysed"/>, решение Amber 08.11.2026
        /// «По тому, что возьмёт разбор (Рекомендую)»): годная склада, иначе годная встроенная
        /// в файл, иначе склад; нет ни той, ни другой — судится только кривая. Кривые прибора —
        /// правилом вкладки (<see cref="EfficiencyStaleMark.IsStale"/>).
        ///
        /// Статический по той же причине, что <see cref="BuildEfficiencyItems"/>:
        /// панель без MainForm не собрать, а проверить метки надо.
        /// </summary>
        public static bool[] StaleMarks(IList<object> items)
        {
            bool[] marks = new bool[items == null ? 0 : items.Count];
            for (int i = 0; i < marks.Length; i++)
            {
                SpectrumEfficiencyItem own = items[i] as SpectrumEfficiencyItem;
                if (own != null)
                {
                    // Пункт из файла: матрица — та, что возьмёт разбор (склад или встроенная
                    // в файл), решение Amber 08.11.2026 «По тому, что возьмёт разбор».
                    marks[i] = own.Config != null && EfficiencyStaleMark.IsStaleAsAnalysed(own.Config);
                    continue;
                }

                EfficiencyConfigData config = items[i] as EfficiencyConfigData;
                marks[i] = config != null && EfficiencyStaleMark.IsStale(config);
            }

            return marks;
        }

        /// <summary>Метки строк <see cref="efficiencyComboBox"/>, посчитанные при заполнении.</summary>
        bool[] efficiencyStaleMarks = new bool[0];

        void efficiencyComboBox_DrawItem(object sender, DrawItemEventArgs e)
        {
            bool stale = e.Index >= 0 && e.Index < this.efficiencyStaleMarks.Length
                         && this.efficiencyStaleMarks[e.Index];
            EfficiencyStaleMark.DrawComboItem((ComboBox)sender, e, stale);
        }

        void efficiencyComboBox_SelectedIndexChanged(object sender, EventArgs e)
        {
            if (this.formUpdating)
            {
                return;
            }
            DocEnergySpectrum activeDocument = this.mainForm.ActiveDocument;
            if (activeDocument == null || this.efficiencyComboBox.SelectedIndex == -1)
            {
                return;
            }
            ResultData activeResultData = activeDocument.ActiveResultData;
            activeResultData.Efficiency = EfficiencyFromItem(this.efficiencyComboBox.SelectedItem);

            this.clearEfficiencyBtn.Enabled = activeResultData.Efficiency != null;
            // Спектр помечается изменённым, только если выбрана НЕ родная
            // кривая: в файл она попадёт лишь при сохранении, и отказ от
            // сохранения оставляет спектр с той, что в нём лежит. Возврат к
            // родной изменением не является — файл от него не меняется.
            if (!object.ReferenceEquals(activeResultData.Efficiency, activeResultData.FileEfficiency))
            {
                activeDocument.Dirty = true;
            }

            this.mainForm.ShowMeasurementResult(true);
            // Мощность дозы считается ОТ ЭТОЙ ЖЕ кривой (`AMBER18`): смена
            // кривой — смена показания в строке состояния, сразу, а не при
            // следующем наборе.
            this.mainForm.ShowDoseRate();
            // От кривой зависит и сам график: нормировка по эффективности
            // делится на неё, разложение FSA берёт её в образ. Без перерисовки
            // на экране оставался спектр, посчитанный по прежней кривой.
            activeDocument.RefreshView();
        }

        void clearEfficiencyBtn_Click(object sender, EventArgs e)
        {
            DocEnergySpectrum activeDocument = this.mainForm.ActiveDocument;
            if (activeDocument == null)
            {
                return;
            }
            ResultData activeResultData = activeDocument.ActiveResultData;
            if (activeResultData.Efficiency == null)
            {
                return;
            }
            activeResultData.Efficiency = null;
            activeDocument.Dirty = true;
            this.ShowDocumentStatus();
            this.mainForm.ShowMeasurementResult(true);
            // Кривой нет — нет и мощности дозы (`AMBER18`): строка состояния
            // очищается тем же движением.
            this.mainForm.ShowDoseRate();
            // Снятая кривая обязана уйти и с графика: режим нормировки по
            // эффективности возвращается к обычному виду внутри RefreshView.
            activeDocument.RefreshView();
        }

        // Token: 0x0600029C RID: 668 RVA: 0x0000BD6C File Offset: 0x00009F6C
        void button3_Click(object sender, EventArgs e)
        {
            DocEnergySpectrum activeDocument = this.mainForm.ActiveDocument;
            if (activeDocument == null)
            {
                return;
            }
            OpenFileDialog openFileDialog = new OpenFileDialog();
            openFileDialog.Title = Resources.BackgroundSelectionDialogTitle;
            openFileDialog.Filter = Resources.SpectrumFileFilter;
            openFileDialog.FilterIndex = 1;
            openFileDialog.RestoreDirectory = true;
            if (openFileDialog.ShowDialog() != DialogResult.OK)
            {
                return;
            }
            ResultData activeResultData = activeDocument.ActiveResultData;

            // (`AMBER256`, решение Amber 20.10.2026 «Принимать везде») Отказа
            // «Несовместимые параметры каналов.» здесь больше нет: фон с другим
            // числом каналов `LoadBackgroundSpectrum` перекладывает по энергии
            // в шкалу спектра (`DocumentManager.AlignBackgroundChannels`).
            if (!this.documentManager.TrySelectBackground(activeResultData, openFileDialog.FileName)) return;
            this.textBox1.Text = activeResultData.BackgroundSpectrumFile;
            activeDocument.Dirty = true;
            this.ShowDocumentStatus();
            this.mainForm.ShowMeasurementResult(true);
            activeDocument.UpdateEnergySpectrum();
        }

        // Token: 0x0600029D RID: 669 RVA: 0x0000BE84 File Offset: 0x0000A084
        void button8_Click(object sender, EventArgs e)
        {
            DocEnergySpectrum activeDocument = this.mainForm.ActiveDocument;
            if (activeDocument == null)
            {
                return;
            }
            ResultData activeResultData = activeDocument.ActiveResultData;
            activeResultData.BackgroundEnergySpectrum = null;
            activeResultData.BackgroundSpectrumFile = "";
            activeResultData.BackgroundSpectrumPathname = "";
            activeDocument.Dirty = true;
            this.ShowDocumentStatus();
            this.mainForm.ShowMeasurementResult(true);
            activeDocument.UpdateEnergySpectrum();
        }

        // Token: 0x060002A0 RID: 672 RVA: 0x0000BF8C File Offset: 0x0000A18C
        void button5_Click(object sender, EventArgs e)
        {
            // «Применить изменения из конфигурации устройства к текущему спектру» —
            // нарочное движение: калибровки прибора идут в спектр (так же
            // спектру возвращают κ прибора, `AMBER271`).
            this.ApplyDeviceConfigChange(takeDeviceCalibration: true);
            this.mainForm.ShowMeasurementResult(true);
        }

        /// <summary>
        /// Конфигурация прибора — активному спектру.
        ///
        /// ⛔ (`AMBER269`, дефект 2, 01.11.2026) ВЫБОР ПРИБОРА В СПИСКЕ НЕ ЗАТИРАЕТ
        /// КАЛИБРОВКУ СПЕКТРА. Прежде оба движения панели — кнопка «Применить» и
        /// выбор в списке «Устройство» — ставили спектру калибровку по энергии и
        /// кривую FWHM прибора. Замер 01.11.2026 экраном: экспорт RadiaCode со
        /// спектром K-40 после выбора прибора получал шкалу прибора вместо своей,
        /// и пик K-40 уезжал с 1457.9 на 1375.8 кэВ (−5.8 %); кривая FWHM становилась сохранённой кривой
        /// прибора, а открытие того же файла строит умолчание по трём числам —
        /// два пути давали спектру разную модель разрешения.
        ///
        /// Правило Amber: калибровка СПЕКТРА первична, прибор — умолчание
        /// (`AMBER271`, вопросником 29.10.2026, дословно: «Спектра, прибор —
        /// умолчание (Рекомендую)», вариант «Как кривая FWHM: у спектра своя. У
        /// старых файлов без неё берётся значение прибора»). Отсюда:
        /// <list type="bullet">
        /// <item><paramref name="takeDeviceCalibration"/> = <c>false</c> (выбор в
        /// списке) у спектра с данными и своей шкалой (не y = x) оставляет шкалу
        /// энергии и свою κ; своя кривая FWHM остаётся, подставленная при открытии
        /// (<see cref="DocumentManager.HasStandInFwhm"/>) ставится заново от
        /// нового прибора — тем же правилом, что при открытии файла
        /// (<see cref="DocumentManager.StandInFwhm"/>; с 02.11.2026 — сохранённая
        /// кривая прибора, решение Amber «Кривую прибора»);</item>
        /// <item>пустой спектр (новый документ под измерение) и спектр, который
        /// пересобран или стёрт под сетку каналов прибора, берут калибровки
        /// прибора, как прежде: снят он будет этим прибором;</item>
        /// <item><paramref name="takeDeviceCalibration"/> = <c>true</c> (кнопка
        /// «Применить») — калибровки прибора всегда, как прежде: это и есть её
        /// назначение.</item>
        /// </list>
        /// Фон — тем же правилом (решение Amber 01.11.2026 вопросником, дословно:
        /// «Фон спектра (Рекомендую)»): выбор в списке оставляет спектру с данными
        /// его фон (<see cref="SpectrumHasOwnBackground"/>), фон прибора берётся,
        /// только если своего нет; «Применить» ставит фон прибора всегда.
        /// Остальное (настройки поиска пиков, ссылка на прибор) идёт от прибора в
        /// обоих случаях, как прежде.
        /// </summary>
        // Token: 0x060002A1 RID: 673 RVA: 0x0000BFA4 File Offset: 0x0000A1A4
        bool ApplyDeviceConfigChange(bool takeDeviceCalibration)
        {
            DocEnergySpectrum activeDocument = this.mainForm.MeasurementDocument;
            if (activeDocument == null)
            {
                return true;
            }
            ResultData activeResultData = activeDocument.ActiveResultData;
            ResultDataStatus resultDataStatus = activeResultData.ResultDataStatus;
            if (activeResultData.DeviceConfigReference == null)
            {
                return false;
            }
            string guid = activeResultData.DeviceConfigReference.Guid;
            if (guid == null || !this.deviceConfigManager.DeviceConfigMap.ContainsKey(guid))
            {
                return false;
            }
            activeResultData.DeviceConfig = this.deviceConfigManager.DeviceConfigMap[guid];
            activeResultData.DeviceConfigReference = activeResultData.DeviceConfig.CreateReference();
            // dumb fix for incorrect channel pitch for digital MCA
            if (activeResultData.EnergySpectrum.ChannelPitch != activeResultData.DeviceConfig.ChannelPitch &&
                (activeResultData.DeviceConfig.InputDeviceConfig is RadiaCodeDeviceConfig || activeResultData.DeviceConfig.InputDeviceConfig is AtomSpectraDeviceConfig))
            {
                activeResultData.EnergySpectrum.ChannelPitch = activeResultData.DeviceConfig.ChannelPitch;
            }

            // (`AMBER269`) Своя шкала спектра и свой фон — до возможной пересборки ниже.
            bool keepSpectrumCalibration = !takeDeviceCalibration && SpectrumHasOwnCalibration(activeResultData);
            bool keepSpectrumBackground = !takeDeviceCalibration && SpectrumHasOwnBackground(activeResultData);
            int numberOfChannels = activeResultData.EnergySpectrum.NumberOfChannels;
            double channelPitch = activeResultData.EnergySpectrum.ChannelPitch;
            if (numberOfChannels != activeResultData.DeviceConfig.NumberOfChannels || channelPitch != activeResultData.DeviceConfig.ChannelPitch)
            {
                // Спектр стирается или пересобирается под сетку каналов прибора:
                // его прежняя шкала к новой сетке не относится, и фон его — тоже
                // (стёртый спектр своего не имеет, пересобранный — снят этим
                // сеансом, и его фон был фоном прежнего прибора).
                keepSpectrumCalibration = false;
                keepSpectrumBackground = false;
                if (activeResultData.EnergySpectrum.MeasurementTime > 0)
                {
                    DialogResult dialogResult = MessageBox.Show(Resources.MSGInitializingSpectrum,
                    Resources.ConfirmationDialogTitle,
                    MessageBoxButtons.OKCancel,
                    MessageBoxIcon.Exclamation);
                    if (dialogResult == DialogResult.Cancel)
                    {
                        return false;
                    }
                }
                if (activeResultData.EnergySpectrum.ValidPulseCount > 0 && activeResultData.PulseCollection.Pulses.Count == 0)
                {
                    activeResultData.EnergySpectrum.Initialize();
                    resultDataStatus.TotalTime = TimeSpan.FromSeconds(0.0);
                    resultDataStatus.ElapsedTime = TimeSpan.FromSeconds(0.0);
                }
                else
                {
                    this.RebuildSpectrum(activeResultData);
                }
            }
            if (!keepSpectrumCalibration)
            {
                activeResultData.EnergySpectrum.EnergyCalibration = activeResultData.DeviceConfig.EnergyCalibration.Clone();
                // (`AMBER271`) калибровка — от прибора, и кривизна тракта с ней: своя κ
                // спектра (пришедшая в файле) снимается, разбор берёт κ этого прибора
                activeResultData.ForgetTractCurvature();
            }
            // иначе шкала и своя κ спектра остаются; спектр без своей κ берёт κ
            // нового прибора сам (`ResultData.TractCurvature` — «прибор — умолчание»)
            if (this.mainForm.ActiveDocument != null) this.mainForm.UpdateEnergyCalibrationView();
            FWHMPeakDetectionMethodConfig FWHMPeakDetectionMethodConfig = (FWHMPeakDetectionMethodConfig)activeResultData.DeviceConfig.PeakDetectionMethodConfig;
            activeResultData.PeakDetectionMethodConfig = (FWHMPeakDetectionMethodConfig)FWHMPeakDetectionMethodConfig.Clone();
            FwhmCalibration fwhmCalibration = FWHMPeakDetectionMethodConfig.FwhmCalibration;
            if (keepSpectrumCalibration)
            {
                // Своя кривая спектра остаётся; подставленная (или никакой) —
                // кривая НОВОГО прибора тем же правилом, что при открытии файла
                // (`DocumentManager.StandInFwhm`: сохранённая кривая прибора, а
                // если по ней нельзя — его три числа).
                if (activeResultData.FwhmCalibration == null || this.documentManager.HasStandInFwhm(activeResultData))
                {
                    activeResultData.FwhmCalibration =
                        this.DefaultFwhmOrSay(FWHMPeakDetectionMethodConfig, activeResultData);
                }
            }
            else if (fwhmCalibration == null)
            {
                activeResultData.FwhmCalibration =
                    this.DefaultFwhmOrSay(FWHMPeakDetectionMethodConfig, activeResultData);
            } else
            {
                activeResultData.FwhmCalibration = fwhmCalibration.Clone();
            }
            if (this.mainForm.ActiveDocument != null) this.mainForm.UpdateFwhmCalibrationView();
            // ⛔ (`AMBER269`, 01.11.2026) ФОН: СВОЙ ФОН СПЕКТРА ВЫБОРОМ ПРИБОРА НЕ
            // ЗАТИРАЕТСЯ. Прежде оба движения панели ставили фон прибора: спектр,
            // открытый со встроенным в файл фоном, после выбора прибора в списке
            // терял его — вычитался другой фон (или никакой, если у прибора его
            // нет), и числа спектра менялись без слова. Решение Amber 01.11.2026
            // вопросником, дословно: «Фон спектра (Рекомендую)» — свой фон спектра
            // остаётся, фон прибора берётся, только если своего нет; кнопка
            // «Применить» по-прежнему ставит фон прибора.
            if (!keepSpectrumBackground)
            {
                string fileName = Path.GetFileName(activeResultData.DeviceConfig.BackgroundSpectrumPathname);
                activeResultData.BackgroundSpectrumFile = fileName;
                activeResultData.BackgroundSpectrumPathname = activeResultData.DeviceConfig.BackgroundSpectrumPathname;
                activeResultData.BackgroundEnergySpectrum = null;
                // (`AMBER256`, решение Amber 20.10.2026 «Принимать везде») Фон с
                // другим числом каналов здесь прежде МОЛЧА снимался; теперь его
                // перекладывает по энергии сам `LoadBackgroundSpectrum`.
                this.documentManager.LoadBackgroundSpectrum(activeResultData);
            }
            this.ShowDocumentStatus();
            this.mainForm.UpdateDetectedPeakView();
            activeDocument.UpdateEnergySpectrum();
            activeDocument.Dirty = true;
            activeDocument.UpdateDoseRate = true;
            if (activeDocument.EnergySpectrumView.HorizontalMagnification == HorizontalMagnification.Fit)
            {
                activeDocument.EnergySpectrumView.FitHorizontalScale();
            }
            return true;
        }

        /// <summary>
        /// УМОЛЧАНИЕ МОДЕЛИ РАЗРЕШЕНИЯ ДЛЯ СПЕКТРА — А НЕ ВЫШЛО, ТАК СКАЗАТЬ
        /// ПОЧЕМУ (`A240`, полоса F62, 06.09.2026).
        ///
        /// ⛔ ЧЕЛОВЕК ЗДЕСЬ ЕСТЬ, И ОН ТОЛЬКО ЧТО НАЖАЛ. Зовущий один —
        /// <see cref="ApplyDeviceConfigChange"/>, а в него приходят ровно двумя
        /// движениями: кнопкой «Применить» (<c>button5_Click</c>) и сменой
        /// прибора в выпадающем списке панели
        /// (<c>comboBox1_SelectedIndexChanged</c>, и то лишь при ДРУГОМ Guid и
        /// вне <c>formUpdating</c>). То есть это не служебный проход, а ответ
        /// на действие — и до этой правки ответом было МОЛЧАНИЕ: кривая
        /// разрешения спектра становилась <c>null</c>, вкладка ПШПВ пустела,
        /// поиск пиков и полноспектральный разбор на этом спектре работать
        /// переставали, а причины не называл никто.
        ///
        /// ⚠ ДВОЙНОГО ГОЛОСА НЕТ, и это проверено путями, а не на глаз: голос
        /// <c>DocumentManager.ReportMissingFwhmCalibration</c> (~~`A234`~~)
        /// звучит при ОТКРЫТИИ и СОЗДАНИИ документа, а сюда попадают только
        /// сменой конфигурации у УЖЕ открытого. Событие разное — значит и голос
        /// не второй, а первый. Мерит <c>FwhmReaderProbeF62 --mode=apply</c>.
        ///
        /// ⛔ ПОЧЕМУ ЭТО ОТДЕЛЬНЫЙ МЕТОД, А НЕ ТРИ СТРОКИ НА МЕСТЕ. Чтобы голос
        /// БЫЛО ЧЕМ ИЗМЕРИТЬ. Внутри <see cref="ApplyDeviceConfigChange"/>
        /// стоит модальное окно (<c>MSGInitializingSpectrum</c>, OK/Отмена — у
        /// спектра не сходятся число каналов и шаг), и проба, дёрнувшая тот
        /// метод отражением, делает окно достижимым БЕЗ ОКОН: сторож
        /// <c>tools\check_headless.py</c> краснеет, а безоконный прогон рискует
        /// повиснуть (`S100`). Голос, вынесенный сюда, меряется обоими плечами
        /// и модального окна на своём пути не имеет вовсе. ⚠ Само окно НЕ
        /// тронуто нарочно: перевести его на <c>AppUi.AskYesNo</c> значит
        /// сменить кнопки OK/Отмена на Да/Нет у сообщения, написанного
        /// утверждением, — это решение Amber, а не полосы.
        ///
        /// ⚠ Текст СОБРАН ИЗ ГОТОВОГО РЕСУРСА, новой строки не заведено:
        /// причина уже переведена (<c>ERRFwhmDefaultNotMonotonic</c>) и уже
        /// назвала три числа настроек, а имя конфигурации — данные, не текст;
        /// оправа «имя: причина» переводу не подлежит. Когда ресурсы
        /// освободятся, готовая пара ключей для полной фразы —
        /// <c>ERRFwhmDeviceApplyNoCurve</c> в <c>Resources.resx</c> и в
        /// <c>Resources.ru.resx</c>, подстановки {0} имя прибора, {1} причина.
        /// </summary>
        FwhmCalibration DefaultFwhmOrSay(FWHMPeakDetectionMethodConfig cfg, ResultData data)
        {
            string refusal;
            // (`AMBER269`, дефект 2) Умолчание строит ОДНО правило с открытием файла
            //   (`DocumentManager.StandInFwhm`: с 02.11.2026 — сохранённая кривая
            //   прибора, а если по ней нельзя — DefaultCalibration по трём числам),
            //   и оно же помечает кривую подставленной.
            FwhmCalibration curve = this.documentManager.StandInFwhm(data, cfg, out refusal);
            if (curve == null && !string.IsNullOrEmpty(refusal))
            {
                // ⛔ КУЛЬТУРА ИНВАРИАНТНАЯ, А НЕ ПОТОКА (`A242`): три числа
                //    внутри `refusal` напечатаны точкой, и оправа обязана
                //    держать то же соглашение, иначе две половины одной строки
                //    разойдутся разделителем.
                AppUi.Report(string.Format(CultureInfo.InvariantCulture, "{0}: {1}",
                                           data.DeviceConfig == null ? "" : data.DeviceConfig.Name,
                                           refusal),
                             "", MessageBoxIcon.None);
            }
            return curve;
        }

        /// <summary>
        /// (`AMBER269`, дефект 2) У спектра своя шкала энергии: в нём есть отсчёты, и
        /// шкала не y = x (так выглядит «никакая» — <c>new PolynomialEnergyCalibration()</c>,
        /// которой спектр без калибровки получает при открытии). Пустой спектр —
        /// новый документ под измерение — своей шкалы не имеет: её даст прибор.
        /// </summary>
        static bool SpectrumHasOwnCalibration(ResultData data)
        {
            EnergySpectrum spectrum = data != null ? data.EnergySpectrum : null;
            if (spectrum == null || spectrum.EnergyCalibration == null
                || DocumentManager.IsIdentityCalibration(spectrum.EnergyCalibration))
            {
                return false;
            }
            return SpectrumHasCounts(spectrum);
        }

        /// <summary>
        /// (`AMBER269`, 01.11.2026) У спектра свой фон: в спектре есть отсчёты, и фон
        /// у него загружен (<c>BackgroundEnergySpectrum</c> — встроенный в файл или
        /// взятый из файла фона). Пустой спектр — новый документ под измерение —
        /// своего фона не имеет: тот, что у него есть, поставлен при создании
        /// документа от прибора (<c>DocumentManager.CreateDocument</c>), и при
        /// смене прибора берётся фон нового — так же, как его калибровки.
        /// </summary>
        static bool SpectrumHasOwnBackground(ResultData data)
        {
            return data != null && data.BackgroundEnergySpectrum != null
                   && data.EnergySpectrum != null && SpectrumHasCounts(data.EnergySpectrum);
        }

        /// <summary>В спектре есть отсчёты — он снят, а не заведён под измерение.</summary>
        static bool SpectrumHasCounts(EnergySpectrum spectrum)
        {
            if (spectrum.TotalPulseCount > 0 || spectrum.ValidPulseCount > 0)
            {
                return true;
            }
            if (spectrum.Spectrum != null)
            {
                for (int i = 0; i < spectrum.Spectrum.Length; i++)
                {
                    if (spectrum.Spectrum[i] != 0)
                    {
                        return true;
                    }
                }
            }
            return false;
        }

        // Token: 0x060002A2 RID: 674 RVA: 0x0000C1E8 File Offset: 0x0000A3E8
        /// <summary>
        /// Пересобрать спектр из сырых импульсов под сетку каналов прибора.
        /// </summary>
        /// <remarks>
        /// ⛔ `A111`. Прежде калибровку здесь НЕ СТАВИЛИ ВОВСЕ, и чинил это
        /// единственный вызывающий — двумя операторами позже. Дефектом это не
        /// было ровно до тех пор, пока вызывающий один: метод <c>public</c>, а
        /// после `A95` спектр без калибровки ОТКАЗЫВАЕТСЯ сниматься копией
        /// (<see cref="EnergySpectrum.Clone"/> бросает названный
        /// <c>InvalidOperationException</c>). Второй вызывающий получил бы
        /// спектр, негодный ни для разложения, ни для поиска пиков, и узнал бы
        /// об этом не здесь, а где-то вглубине.
        ///
        /// ⚠ Числа от этого не меняются: калибровка берётся у ТОГО ЖЕ прибора и
        /// тем же <c>Clone()</c>, каким её ставит вызывающий, — то есть
        /// конечное состояние прежнее, а промежуточное перестало быть битым.
        /// Строку у вызывающего не убрать: она стоит ВНЕ той ветки, из которой
        /// зовут пересборку, и нужна остальным.
        ///
        /// ⛔ Подставить калибровку «по умолчанию» здесь нельзя — это то же
        /// самое, о чём говорит `A95`: <c>new PolynomialEnergyCalibration()</c>
        /// объявляет номер канала энергией. Поэтому взять её неоткуда — значит
        /// названный отказ.
        /// </remarks>
        public void RebuildSpectrum(ResultData resultData)
        {
            if (resultData.DeviceConfig == null || resultData.DeviceConfig.EnergyCalibration == null)
            {
                throw new InvalidOperationException(
                    "DCControlPanel.RebuildSpectrum: у прибора «"
                    + (resultData.DeviceConfig == null ? "<прибора нет>" : resultData.DeviceConfig.Name)
                    + "» нет энергетической калибровки (DeviceConfig.EnergyCalibration == null)."
                    + " Пересобранный спектр остался бы без шкалы энергии: такой не"
                    + " снимается копией (EnergySpectrum.Clone), не разбирается и не"
                    + " годится для поиска пиков, а подставить калибровку значило бы"
                    + " объявить номер канала энергией.");
            }

            EnergySpectrum energySpectrum = resultData.EnergySpectrum;
            var rebuilt = new EnergySpectrum(resultData.DeviceConfig.ChannelPitch, resultData.DeviceConfig.NumberOfChannels);
            rebuilt.EnergyCalibration = resultData.DeviceConfig.EnergyCalibration.Clone();
            rebuilt.MeasurementTime = energySpectrum.MeasurementTime;
            rebuilt.TotalPulseCount = energySpectrum.TotalPulseCount;
            rebuilt.NumberOfSamples = energySpectrum.NumberOfSamples;
            foreach (Pulse pulse in resultData.PulseCollection.Pulses)
            {
                rebuilt.Increment(pulse.Height);
            }
            rebuilt.Exposure = energySpectrum.Exposure?.Clone();
            rebuilt.SetCalculatedLiveTime(rebuilt.MeasurementTime, resultData.DeviceConfig.InputDeviceConfig.DeadTime(),
                resultData.DeviceConfig.LiveTimeWarningFraction);
            resultData.EnergySpectrum = rebuilt;
        }

        // Token: 0x060002A3 RID: 675 RVA: 0x0000C2AC File Offset: 0x0000A4AC
        void textBox7_Validated(object sender, EventArgs e)
        {
            this.PresetTimeChanged();
        }

        // Token: 0x060002A4 RID: 676 RVA: 0x0000C2B4 File Offset: 0x0000A4B4
        void textBox7_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Return)
            {
                this.PresetTimeChanged();
                e.SuppressKeyPress = true;
                this.realTimeLimitTextBox.SelectAll();
            }
        }

        // Token: 0x060002A5 RID: 677 RVA: 0x0000C2DC File Offset: 0x0000A4DC
        void PresetTimeChanged()
        {
            DocEnergySpectrum activeDocument = this.mainForm.MeasurementDocument;
            if (activeDocument == null)
            {
                return;
            }
            ResultData activeResultData = activeDocument.ActiveResultData;
            ResultDataStatus resultDataStatus = activeResultData.ResultDataStatus;
            int presetTime = 0;
            if (!UserNumber.TryParseInt(this.realTimeLimitTextBox.Text, out presetTime))
            {
                this.realTimeLimitTextBox.Text = "0";
            }
            // (П319, 15.10.2026; находка П312 Н16) Документ помечается изменённым,
            // только если предел действительно сменился. Метод зовут и Enter, и
            // уход фокуса (`Validated`) — прежде любой из них ставил «*» и вопрос
            // «Сохранить?» при закрытии, даже когда в поле то же число.
            bool changed = resultDataStatus.PresetTime != presetTime || activeResultData.PresetTime != presetTime;
            resultDataStatus.PresetTime = presetTime;
            activeResultData.PresetTime = presetTime;
            this.ShowMeasurementProgressBar();
            if (changed)
            {
                activeDocument.Dirty = true;
            }
        }

        // Token: 0x060002A6 RID: 678 RVA: 0x0000C354 File Offset: 0x0000A554
        void button6_Click(object sender, EventArgs e)
        {
            if (this.mainForm.ActiveWaterfall != null)
            {
                SelectWaterfallPath(this.mainForm.ActiveWaterfall);
                return;
            }
            if (this.mainForm.ActiveDocument == null)
            {
                return;
            }
            this.mainForm.SaveDocumentWithName();
        }

        // Token: 0x060002A7 RID: 679 RVA: 0x0000C384 File Offset: 0x0000A584
        void checkBox1_CheckedChanged(object sender, EventArgs e)
        {
            if (this.formUpdating)
            {
                return;
            }
            DocEnergySpectrum activeDocument = this.mainForm.ActiveDocument;
            if (activeDocument == null)
            {
                return;
            }
            if (this.saveWhenFinishedCheckBox.Checked && !activeDocument.IsNamed)
            {
                this.mainForm.SaveDocumentWithName();
                this.formUpdating = true;
                if (!activeDocument.IsNamed)
                {
                    this.saveWhenFinishedCheckBox.Checked = false;
                }
                else
                {
                    this.saveWhenFinishedCheckBox.Checked = true;
                }
                this.formUpdating = false;
            }
            activeDocument.ActiveResultData.MeasurementController.SaveOnMeasurementEnd = this.saveWhenFinishedCheckBox.Checked;
        }

        // Token: 0x060002A8 RID: 680 RVA: 0x0000C42C File Offset: 0x0000A62C
        public void SetSaveOnMeasurementEnd(bool enable)
        {
            DocEnergySpectrum activeDocument = this.mainForm.ActiveDocument;
            if (activeDocument == null)
            {
                return;
            }
            this.saveWhenFinishedCheckBox.Checked = enable;
            activeDocument.ActiveResultData.MeasurementController.SaveOnMeasurementEnd = enable;
        }

        // Token: 0x040000CD RID: 205
        MainForm mainForm;

        // Token: 0x040000CE RID: 206
        DeviceConfigManager deviceConfigManager = DeviceConfigManager.GetInstance();

        // Token: 0x040000D0 RID: 208
        DocumentManager documentManager = DocumentManager.GetInstance();

        // Token: 0x040000D1 RID: 209
        bool formUpdating;

    }
}
