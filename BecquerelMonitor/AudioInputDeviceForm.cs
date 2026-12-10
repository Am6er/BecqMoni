using BecquerelMonitor.Properties;
using CoreAudioApi;
using System;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows.Forms;
using WinMM;

namespace BecquerelMonitor
{
    // Token: 0x02000142 RID: 322
    public partial class AudioInputDeviceForm : InputDeviceForm
    {
        private ReadOnlyCollection<WaveInDeviceCaps> waveDeviceList;
        private StandardPulseRecorder pulseRecorder = new StandardPulseRecorder();
        private AudioEndpointVolume pulseRecordingVolume;
        private float previousVolume;
        private Timer timer;
        private AudioInputDeviceConfig tempConfig;
        private bool pulseStopInProgress;

        public AudioInputDeviceForm()
        {
            this.InitializeComponent();
            base.DeviceTypeString = Resources.DeviceTypeAudioInput;
        }

        // Token: 0x17000451 RID: 1105
        // (get) Token: 0x0600103D RID: 4157 RVA: 0x00059B94 File Offset: 0x00057D94
        public override TextBox UpperThresholdTextBox
        {
            get
            {
                return this.doubleTextBox2;
            }
        }

        // Token: 0x17000452 RID: 1106
        // (get) Token: 0x0600103E RID: 4158 RVA: 0x00059B9C File Offset: 0x00057D9C
        public override TextBox LowerThresholdTextBox
        {
            get
            {
                return this.doubleTextBox1;
            }
        }

        // Token: 0x0600103F RID: 4159 RVA: 0x00059BA4 File Offset: 0x00057DA4
        public AudioInputDeviceForm(DeviceConfigForm deviceConfigForm)
        {
            this.InitializeComponent();
            this.deviceConfigForm = deviceConfigForm;
            this.waveDeviceList = WaveIn.Devices;
            this.comboBox1.Items.Clear();
            foreach (WaveInDeviceCaps waveInDeviceCaps in this.waveDeviceList)
            {
                this.comboBox1.Items.Add(waveInDeviceCaps.Name);
            }
            this.pulseRecorder.StandardPulseView = this.standardPulseView1;
            this.button1.Enabled = true;
            this.button2.Enabled = false;
            base.DeviceTypeString = Resources.DeviceTypeAudioInput;
        }

        // Token: 0x06001040 RID: 4160 RVA: 0x00059C78 File Offset: 0x00057E78
        public override void Initialize()
        {
            if (this.timer != null) return;
            if (this.components == null) this.components = new System.ComponentModel.Container();
            this.timer = new Timer(this.components);
            this.timer.Interval = 50;
            this.timer.Tick += this.OnTimer;
            this.timer.Start();
        }

        // Token: 0x06001041 RID: 4161 RVA: 0x00059CB4 File Offset: 0x00057EB4
        public override void FormClosing()
        {
            if (this.TryStopPulseRecording())
            {
                this.timer?.Dispose();
                this.timer = null;
            }
        }

        internal bool PulseStopInProgress => this.pulseStopInProgress;

        internal bool TryStopPulseRecordingBeforeLeaving()
        {
            return !this.pulseStopInProgress
                && ((!this.pulseRecorder.Recording && !this.pulseRecorder.CleanupPending)
                    || this.TryStopPulseRecording());
        }

        // Token: 0x06001042 RID: 4162 RVA: 0x00059CDC File Offset: 0x00057EDC
        void OnTimer(object sender, EventArgs e)
        {
            if (!this.pulseStopInProgress && this.pulseRecorder.TakeBufferWorkerFailure())
            {
                this.StopPulseRecording();
                if (!this.pulseRecorder.CleanupPending)
                {
                    AppUi.Report(Resources.ERRAudioDeviceDisconnected, Resources.ErrorDialogTitle, MessageBoxIcon.Hand);
                }
                return;
            }

            if (this.deviceConfigForm != null && this.deviceConfigForm.ActiveDeviceConfig != null && this.pulseRecorder.Recording)
            {
                this.textBox4.Text = this.pulseRecorder.NumberOfPulses.ToString(CultureInfo.InvariantCulture);
                this.standardPulseView1.Invalidate();
                if (this.pulseRecorder.NumberOfPulses >= 10000)
                {
                    this.StopPulseRecording();
                }
            }
        }

        // Token: 0x06001043 RID: 4163 RVA: 0x00059D54 File Offset: 0x00057F54
        public override void LoadFormContents(InputDeviceConfig inputConfig)
        {
            AudioInputDeviceConfig audioInputDeviceConfig = (AudioInputDeviceConfig)inputConfig;
            bool flag = false;
            if (audioInputDeviceConfig.AudioInputDevice != null)
            {
                int deviceId = audioInputDeviceConfig.AudioInputDevice.DeviceId;
                if (deviceId >= 0 && deviceId < this.waveDeviceList.Count && audioInputDeviceConfig.AudioInputDevice.Name == this.waveDeviceList[deviceId].Name)
                {
                    this.comboBox1.SelectedIndex = deviceId;
                }
                flag = true;
            }
            if (!flag && this.waveDeviceList.Count > 0)
            {
                // ⛔ `A245`, полоса F20 05.09.2026. Здесь стоял голый
                //    `MessageBox.Show`, а метод лежит на БЕЗОКОННОМ пути:
                //    `DeviceConfigForm.LoadFormContents` зовут отражением
                //    пробы (`CultureProbeO14`, раздел `A244P1P3`), и у любой
                //    новой конфигурации `AudioInputDevice` пуст — то есть
                //    окно поднималось В КАЖДОМ прогоне. Нажать «ОК» там
                //    некому, и приёмка становилась лотереей: у одного
                //    прогона окно кто-то закрывал и был код 0, у другого
                //    плечо стояло 120 с и падало «окно настроек не
                //    ответило». Тот же ресурс уже ходит через дверь в
                //    `AudioInputDeviceController.cs:80` — вид сообщения не
                //    меняется, в окнах оно прежнее.
                AppUi.Report(Resources.ERRAudioDeviceNotFound, "", MessageBoxIcon.None);
                audioInputDeviceConfig.AudioInputDevice = this.waveDeviceList[0];
                this.SetActiveDeviceConfigDirty();
                this.comboBox1.SelectedIndex = 0;
            }
            this.comboBox2.Text = audioInputDeviceConfig.SamplesPerSecond.ToString(CultureInfo.InvariantCulture);
            this.comboBox3.Text = audioInputDeviceConfig.BitsPerSample.ToString(CultureInfo.InvariantCulture);
            this.trackBar1.Value = audioInputDeviceConfig.Volume;
            this.maskedTextBox1.Text = audioInputDeviceConfig.Volume.ToString(CultureInfo.InvariantCulture);
            this.checkBox2.Checked = audioInputDeviceConfig.AutoVolumeSetting;
            this.trackBar1.Enabled = audioInputDeviceConfig.AutoVolumeSetting;
            this.maskedTextBox1.Enabled = audioInputDeviceConfig.AutoVolumeSetting;
            this.checkBox1.Checked = audioInputDeviceConfig.NegativePolarity;
            PRAHomageMethodConfig prahomageMethodConfig = (PRAHomageMethodConfig)audioInputDeviceConfig.PulseDetectionMethodConfig;
            this.doubleTextBox1.Text = prahomageMethodConfig.LowerThreshold.ToString(CultureInfo.InvariantCulture);
            this.doubleTextBox2.Text = prahomageMethodConfig.UpperThreshold.ToString(CultureInfo.InvariantCulture);
            double pulseThreshold = prahomageMethodConfig.PulseThreshold;
            // П313 (15.10.2026): ОКРУГЛЕНИЕ, а не отсечение. Порог хранится как n/100
            // (SaveFormContents), и для n = 29, 57, 58 произведение n/100.0·100.0 выходит
            // чуть меньше n (0.57·100 = 56.99999999999999): окно показывало 56, а первое же
            // «Сохранить» записывало порог корреляции 0.56 вместо 0.57 — молча, на
            // единицу за открытие. Проба P313PulseThresholdFormProbe.
            int pulseThresholdPercent = (int)Math.Round(pulseThreshold * 100.0, MidpointRounding.AwayFromZero);
            this.trackBar2.Value = pulseThresholdPercent;
            this.maskedTextBox2.Text = pulseThresholdPercent.ToString(CultureInfo.InvariantCulture);
            this.numericUpDown1.Value = prahomageMethodConfig.PulseShapeSize;
            this.numericUpDown2.Value = prahomageMethodConfig.PeakIndex;
            this.doubleTextBox3.Text = prahomageMethodConfig.PulseLowerThreshold.ToString(CultureInfo.InvariantCulture);
            this.doubleTextBox4.Text = prahomageMethodConfig.PulseUpperThreshold.ToString(CultureInfo.InvariantCulture);
            this.textBox4.Text = prahomageMethodConfig.NumberOfPulses.ToString(CultureInfo.InvariantCulture);
            this.standardPulseView1.PulseShape = prahomageMethodConfig.PulseShape;
            this.standardPulseView1.PeakIndex = prahomageMethodConfig.PeakIndex;
            this.standardPulseView1.PulseShapeSize = prahomageMethodConfig.PulseShapeSize;
            this.standardPulseView1.Invalidate();
        }

        // Token: 0x06001044 RID: 4164 RVA: 0x00059FDC File Offset: 0x000581DC
        public override bool SaveFormContents(InputDeviceConfig inputConfig)
        {
            try
            {
                AudioInputDeviceConfig audioInputDeviceConfig = (AudioInputDeviceConfig)inputConfig;
                if (this.comboBox1.SelectedIndex < 0)
                {
                    audioInputDeviceConfig.AudioInputDevice = null;
                }
                else
                {
                    audioInputDeviceConfig.AudioInputDevice = this.waveDeviceList[this.comboBox1.SelectedIndex];
                }
                audioInputDeviceConfig.SamplesPerSecond = int.Parse(this.comboBox2.Text, CultureInfo.InvariantCulture);
                audioInputDeviceConfig.BitsPerSample = int.Parse(this.comboBox3.Text, CultureInfo.InvariantCulture);
                audioInputDeviceConfig.Volume = int.Parse(this.maskedTextBox1.Text, CultureInfo.InvariantCulture);
                audioInputDeviceConfig.AutoVolumeSetting = this.checkBox2.Checked;
                audioInputDeviceConfig.NegativePolarity = this.checkBox1.Checked;
                PRAHomageMethodConfig prahomageMethodConfig = (PRAHomageMethodConfig)audioInputDeviceConfig.PulseDetectionMethodConfig;
                // (П320, находка П318 В1) Пороги — общим разбором человеческого ввода
                // `UserNumber`, тем же, которым их судит само поле (`DoubleTextBox`).
                // Здесь стоял `double.Parse(text, InvariantCulture)`: умолчание стиля этой
                // перегрузки — `Float | AllowThousands`, а запятая инварианта — разделитель
                // РАЗРЯДОВ. «0,5», которое поле на русской системе честно принимало как 0.5,
                // записывалось как 5, «1,234» — как 1234, молча. Проба P320UserNumberProbe.
                prahomageMethodConfig.LowerThreshold = UserNumber.ParseDouble(this.doubleTextBox1.Text);
                prahomageMethodConfig.UpperThreshold = UserNumber.ParseDouble(this.doubleTextBox2.Text);
                if (prahomageMethodConfig.UpperThreshold < prahomageMethodConfig.LowerThreshold)
                {
                    prahomageMethodConfig.UpperThreshold = prahomageMethodConfig.LowerThreshold;
                    this.doubleTextBox2.Text = prahomageMethodConfig.UpperThreshold.ToString(CultureInfo.InvariantCulture);
                }
                // Поле процентов под маской «999» запятой не пропускает; разбор — тот же, для
                // единообразия всех пяти чисел формы.
                prahomageMethodConfig.PulseThreshold = UserNumber.ParseDouble(this.maskedTextBox2.Text) / 100.0;
                prahomageMethodConfig.PulseShapeSize = (int)this.numericUpDown1.Value;
                prahomageMethodConfig.PeakIndex = (int)this.numericUpDown2.Value;
                prahomageMethodConfig.PulseLowerThreshold = UserNumber.ParseDouble(this.doubleTextBox3.Text);
                prahomageMethodConfig.PulseUpperThreshold = UserNumber.ParseDouble(this.doubleTextBox4.Text);
                if (prahomageMethodConfig.PulseUpperThreshold < prahomageMethodConfig.PulseLowerThreshold)
                {
                    prahomageMethodConfig.PulseUpperThreshold = prahomageMethodConfig.PulseLowerThreshold;
                    this.doubleTextBox4.Text = prahomageMethodConfig.PulseUpperThreshold.ToString(CultureInfo.InvariantCulture);
                }
                prahomageMethodConfig.PulseShape = this.standardPulseView1.PulseShape;
                prahomageMethodConfig.NumberOfPulses = int.Parse(this.textBox4.Text, CultureInfo.InvariantCulture);
            }
            catch (Exception)
            {
                return false;
            }
            return true;
        }

        // Token: 0x06001045 RID: 4165 RVA: 0x0005A200 File Offset: 0x00058400
        void StartPulseRecording()
        {
            if (this.pulseStopInProgress || (this.pulseRecorder.CleanupPending && !this.TryStopPulseRecording()))
            {
                return;
            }

            this.button2.Enabled = false;
            this.tempConfig = new AudioInputDeviceConfig();
            if (!this.SaveFormContents(this.tempConfig))
            {
                MessageBox.Show(Resources.ERRInvalidInputForm);
                return;
            }
            if (this.tempConfig.AudioInputDevice == null)
            {
                MessageBox.Show(Resources.ERRInputDeviceNotSet);
                return;
            }
            this.button1.Enabled = false;
            this.button2.Enabled = true;
            this.standardPulseView1.Invalidate();
            this.pulseRecorder.Initialize(this.tempConfig);
            if (this.tempConfig.AutoVolumeSetting)
            {
                int deviceId = this.tempConfig.AudioInputDevice.DeviceId;
                try
                {
                    AudioEndpointVolume endpointVolume = new AudioVolumeController().FindDevice(deviceId)?.AudioEndpointVolume;
                    if (endpointVolume != null)
                    {
                        this.previousVolume = endpointVolume.MasterVolumeLevelScalar;
                        endpointVolume.MasterVolumeLevelScalar = (float)this.tempConfig.Volume / 100f;
                        this.pulseRecordingVolume = endpointVolume;
                    }
                }
                catch (Exception)
                {
                }
            }
            WaveFormat waveFormat = new WaveFormat();
            waveFormat.FormatTag = WaveFormatTag.Pcm;
            waveFormat.SamplesPerSecond = this.tempConfig.SamplesPerSecond;
            waveFormat.BitsPerSample = (short)this.tempConfig.BitsPerSample;
            waveFormat.Channels = 1;
            bool started = false;
            try
            {
                started = this.pulseRecorder.StartRecording(this.tempConfig.AudioInputDevice, waveFormat, this.tempConfig.NegativePolarity);
            }
            finally
            {
                if (!started && !this.pulseRecorder.Recording)
                {
                    this.RestorePulseRecordingVolume();
                    this.button1.Enabled = true;
                    this.button2.Enabled = this.pulseRecorder.CleanupPending;
                }
            }
        }

        // Token: 0x06001046 RID: 4166 RVA: 0x0005A37C File Offset: 0x0005857C
        void StopPulseRecording()
        {
            if (!this.TryStopPulseRecording())
            {
                return;
            }

            this.textBox4.Text = this.pulseRecorder.NumberOfPulses.ToString(CultureInfo.InvariantCulture);
            this.standardPulseView1.Invalidate();
            this.SetActiveDeviceConfigDirty();
        }

        bool TryStopPulseRecording()
        {
            // WinMM's Join may process window messages while a stop is in progress.
            if (this.pulseStopInProgress)
            {
                return false;
            }

            this.pulseStopInProgress = true;
            try
            {
                this.button1.Enabled = false;
                this.button2.Enabled = false;
                Exception stopError = null;
                try
                {
                    this.pulseRecorder.StopRecording();
                }
                catch (Exception ex) when (ex is TimeoutException || ex is MMSystemException || ex is InvalidHandleException)
                {
                    stopError = ex;
                }
                finally
                {
                    this.RestorePulseRecordingVolume();
                    this.button1.Enabled = true;
                    this.button2.Enabled = this.pulseRecorder.CleanupPending;
                }

                if (stopError == null)
                {
                    return true;
                }
                AppUi.Report(stopError.Message, Resources.ErrorDialogTitle, MessageBoxIcon.Error);
                return false;
            }
            finally
            {
                this.pulseStopInProgress = false;
            }
        }

        void RestorePulseRecordingVolume()
        {
            AudioEndpointVolume endpointVolume = this.pulseRecordingVolume;
            this.pulseRecordingVolume = null;
            if (endpointVolume == null)
            {
                return;
            }
            try
            {
                endpointVolume.MasterVolumeLevelScalar = this.previousVolume;
            }
            catch (Exception ex)
            {
                try
                {
                    System.Diagnostics.Trace.WriteLine("Audio input volume restore after pulse recording failed: " + ex.Message);
                }
                catch (Exception)
                {
                    // Keep any recording error and let the form finish resetting its controls.
                }
            }
        }

        // Token: 0x06001047 RID: 4167 RVA: 0x0005A418 File Offset: 0x00058618
        void comboBox1_SelectedIndexChanged(object sender, EventArgs e)
        {
            this.SetActiveDeviceConfigDirty();
        }

        // Token: 0x06001048 RID: 4168 RVA: 0x0005A420 File Offset: 0x00058620
        void comboBox2_SelectedIndexChanged(object sender, EventArgs e)
        {
            this.SetActiveDeviceConfigDirty();
        }

        // Token: 0x06001049 RID: 4169 RVA: 0x0005A428 File Offset: 0x00058628
        void comboBox3_SelectedIndexChanged(object sender, EventArgs e)
        {
            this.SetActiveDeviceConfigDirty();
        }

        // Token: 0x0600104A RID: 4170 RVA: 0x0005A430 File Offset: 0x00058630
        void trackBar1_Scroll(object sender, EventArgs e)
        {
            this.maskedTextBox1.Text = this.trackBar1.Value.ToString(CultureInfo.InvariantCulture);
            this.SetActiveDeviceConfigDirty();
        }

        // Token: 0x0600104B RID: 4171 RVA: 0x0005A468 File Offset: 0x00058668
        void maskedTextBox1_TextChanged(object sender, EventArgs e)
        {
            int value = 0;
            int.TryParse(this.maskedTextBox1.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out value);
            this.trackBar1.Value = value;
            this.SetActiveDeviceConfigDirty();
        }

        // Token: 0x0600104C RID: 4172 RVA: 0x0005A4A0 File Offset: 0x000586A0
        void checkBox2_CheckedChanged(object sender, EventArgs e)
        {
            this.trackBar1.Enabled = this.checkBox2.Checked;
            this.maskedTextBox1.Enabled = this.checkBox2.Checked;
            this.SetActiveDeviceConfigDirty();
        }

        // Token: 0x0600104D RID: 4173 RVA: 0x0005A4A8 File Offset: 0x000586A8
        void checkBox1_CheckedChanged(object sender, EventArgs e)
        {
            this.SetActiveDeviceConfigDirty();
        }

        // Token: 0x0600104E RID: 4174 RVA: 0x0005A4B0 File Offset: 0x000586B0
        void doubleTextBox1_TextChanged(object sender, EventArgs e)
        {
            this.SetActiveDeviceConfigDirty();
        }

        // Token: 0x0600104F RID: 4175 RVA: 0x0005A4B8 File Offset: 0x000586B8
        void doubleTextBox2_TextChanged(object sender, EventArgs e)
        {
            this.SetActiveDeviceConfigDirty();
        }

        // Token: 0x06001050 RID: 4176 RVA: 0x0005A4C0 File Offset: 0x000586C0
        void numericUpDown1_ValueChanged(object sender, EventArgs e)
        {
            this.standardPulseView1.PulseShapeSize = (int)this.numericUpDown1.Value;
            this.standardPulseView1.PulseShape = new double[this.standardPulseView1.PulseShapeSize];
            this.SetActiveDeviceConfigDirty();
            this.numericUpDown2.Minimum = 0m;
            this.numericUpDown2.Maximum = this.standardPulseView1.PulseShapeSize - 1;
            this.standardPulseView1.PeakIndex = (int)this.numericUpDown2.Value;
        }

        // Token: 0x06001051 RID: 4177 RVA: 0x0005A558 File Offset: 0x00058758
        void numericUpDown2_ValueChanged(object sender, EventArgs e)
        {
            this.SetActiveDeviceConfigDirty();
        }

        // Token: 0x06001052 RID: 4178 RVA: 0x0005A560 File Offset: 0x00058760
        void doubleTextBox3_TextChanged(object sender, EventArgs e)
        {
            this.SetActiveDeviceConfigDirty();
        }

        // Token: 0x06001053 RID: 4179 RVA: 0x0005A568 File Offset: 0x00058768
        void doubleTextBox4_TextChanged(object sender, EventArgs e)
        {
            this.SetActiveDeviceConfigDirty();
        }

        // Token: 0x06001054 RID: 4180 RVA: 0x0005A570 File Offset: 0x00058770
        void trackBar2_Scroll(object sender, EventArgs e)
        {
            this.maskedTextBox2.Text = this.trackBar2.Value.ToString(CultureInfo.InvariantCulture);
            this.SetActiveDeviceConfigDirty();
        }

        // Token: 0x06001055 RID: 4181 RVA: 0x0005A5A8 File Offset: 0x000587A8
        void maskedTextBox2_TextChanged(object sender, EventArgs e)
        {
            int num = 0;
            int.TryParse(this.maskedTextBox2.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out num);
            if (num < 0)
            {
                num = 0;
            }
            if (num > 100)
            {
                num = 100;
            }
            this.maskedTextBox2.Text = num.ToString(CultureInfo.InvariantCulture);
            this.trackBar2.Value = num;
            this.SetActiveDeviceConfigDirty();
        }

        // Token: 0x06001056 RID: 4182 RVA: 0x0005A608 File Offset: 0x00058808
        void button1_Click(object sender, EventArgs e)
        {
            if (this.deviceConfigForm == null || this.deviceConfigForm.ActiveDeviceConfig == null)
            {
                return;
            }
            this.StartPulseRecording();
        }

        // Token: 0x06001057 RID: 4183 RVA: 0x0005A624 File Offset: 0x00058824
        void button2_Click(object sender, EventArgs e)
        {
            if (!this.pulseRecorder.CleanupPending && (this.deviceConfigForm == null || this.deviceConfigForm.ActiveDeviceConfig == null))
            {
                return;
            }
            this.StopPulseRecording();
        }

        // Token: 0x06001058 RID: 4184 RVA: 0x0005A640 File Offset: 0x00058840
        void SetActiveDeviceConfigDirty()
        {
            if (this.deviceConfigForm != null)
            {
                this.deviceConfigForm.SetActiveDeviceConfigDirty();
            }
        }

    }
}
