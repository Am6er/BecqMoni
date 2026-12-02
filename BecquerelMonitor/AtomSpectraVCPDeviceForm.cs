using BecquerelMonitor.Hash;
using BecquerelMonitor.Properties;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO.Ports;
using System.Text;
using System.Windows.Forms;

namespace BecquerelMonitor
{
    public partial class AtomSpectraVCPDeviceForm : InputDeviceForm
    {
        TextBox doubleTextBox2 = null;
        TextBox doubleTextBox1 = null;
        private string ComPort = "-------";
        private int BaudRate = 600000;
        bool formLoading = false;
        bool refreshingPorts;
        private double deadTime = 0;

        public AtomSpectraVCPDeviceForm()
        {
            this.InitializeComponent();
            base.DeviceTypeString = Resources.DeviceTypeAtomSpectraVCP;
        }

        private void Button1_Click(object sender, EventArgs e)
        {
            this.refreshingPorts = true;
            try
            {
                fillPorts();
            }
            finally
            {
                this.refreshingPorts = false;
            }
            TestConnection((string)comPortsBox.SelectedItem, this.GetEffectiveBaudRate());
        }

        int GetEffectiveBaudRate()
        {
            return baudratesBox.SelectedItem is string selectedBaudRate
                ? int.Parse(selectedBaudRate, CultureInfo.InvariantCulture)
                : this.BaudRate;
        }

        /// <summary>
        /// (`AMBER242`, 20.10.2026) Подпись мёртвого времени: микросекунды до тысячных, то есть до
        /// наносекунды. Прежде число шло в подпись полным double — «1.35714285714286 мкс»: прибор
        /// отдаёт RISE + FALL отсчётов и частоту, и частное печаталось всеми пятнадцатью знаками.
        /// </summary>
        static string DeadTimeCaption(double tau)
        {
            return String.Format(CultureInfo.InvariantCulture, Resources.DeadTimeLblText,
                                 (tau * 1.0E+06).ToString("0.###", CultureInfo.InvariantCulture));
        }

        // ⛔ `AMBER127` (П170, 28.09.2026): ОТКАЗ КНОПКИ — СЛОВАМИ. Здесь стоял
        //    пустой `catch`: нет порта, прибор молчит, ответ не того вида — и
        //    человек видел прежнее «Мёртвое время: 0 мкс» без единого слова, а
        //    временный порт при броске оставался открытым (cleanUp стоял внутри
        //    try). Разбор ответа — `AtomSpectraDeviceConfig.DeadTimeFromInfo`, тот
        //    же, что зовёт контроллер при подключении.
        private void deadTimeBtn_Click(object sender, EventArgs e)
        {
            string temporaryGuid = null;
            string comPort = comPortsBox.SelectedItem != null ? comPortsBox.SelectedItem.ToString() : "";
            string why = null;
            try
            {
                int baudRate = this.GetEffectiveBaudRate();
                AtomSpectraVCPIn device = AtomSpectraVCPIn.findByPort(comPort);
                if (device == null)
                {
                    temporaryGuid = Guid.NewGuid().ToString();
                    device = AtomSpectraVCPIn.getInstance(temporaryGuid);
                    device.setPort(comPort, baudRate);
                }
                device.sendCommand("-inf");
                double tau = AtomSpectraDeviceConfig.DeadTimeFromInfo(device.getCommandOutput(2000), out why);
                if (!double.IsNaN(tau))
                {
                    this.deadTime = tau;
                    this.deadTimeLbl.Text = DeadTimeCaption(this.deadTime);
                    SetActiveDeviceConfigDirty();
                }
            }
            catch (Exception ex)
            {
                why = ex.GetType().Name + ": " + ex.Message;
            }
            finally
            {
                if (temporaryGuid != null)
                {
                    try { AtomSpectraVCPIn.cleanUp(temporaryGuid); } catch (Exception) { }
                }
            }
            if (why != null)
            {
                MessageBox.Show(String.Format(CultureInfo.InvariantCulture, Resources.ERRReadDataFromPort, comPort) + "\n" + why,
                                Resources.ErrorString, MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private void fillPorts()
        {
            string savedComPort = comPortsBox.SelectedItem as string;
            string savedBaudRate = baudratesBox.SelectedItem as string;
            comPortsBox.Items.Clear();
            try
            {
                string[] Ports = SerialPort.GetPortNames();
                comPortsBox.Items.AddRange(Ports);
            } catch
            {

            }

            if (comPortsBox.Items.Count > 0)
            {
                if (savedComPort != null && !this.formLoading)
                {
                    comPortsBox.SelectedIndex = comPortsBox.Items.IndexOf(savedComPort);
                    baudratesBox.SelectedIndex = savedBaudRate == null ? -1 : baudratesBox.Items.IndexOf(savedBaudRate);
                }
                else
                {
                    if (this.ComPort != null)
                    {
                        comPortsBox.SelectedIndex = comPortsBox.Items.IndexOf(this.ComPort);
                        baudratesBox.SelectedIndex = baudratesBox.Items.IndexOf(this.BaudRate.ToString(CultureInfo.InvariantCulture));
                    } else
                    {
                        this.ComPort = "-------";
                    }
                }
            } else
            {
                MessageBox.Show(Resources.ERRVCPComPortsNumeration);
            }

            if(comPortsBox.SelectedIndex != -1)
            {
                return;
            }

            comPortsBox.Items.Add(this.ComPort);
            comPortsBox.SelectedIndex = comPortsBox.Items.IndexOf(this.ComPort);
            baudratesBox.SelectedIndex = baudratesBox.Items.IndexOf(this.BaudRate.ToString(CultureInfo.InvariantCulture));
        }

        private void ComPortsBox_SelectedIndexChanged(object sender, EventArgs e)
        {
            if (comPortsBox.SelectedItem is string comPort && !this.formLoading && !this.refreshingPorts)
            {
                TestConnection(comPort, this.GetEffectiveBaudRate());
                SetActiveDeviceConfigDirty();
            }
        }

        private void BaudratesBox_SelectedIndexChanged(object sender, EventArgs e)
        {
            if (comPortsBox.SelectedItem is string comPort && baudratesBox.SelectedItem != null
                && !this.formLoading && !this.refreshingPorts)
            {
                TestConnection(comPort, this.GetEffectiveBaudRate());
                SetActiveDeviceConfigDirty();
            }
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
        public AtomSpectraVCPDeviceForm(DeviceConfigForm deviceConfigForm)
        {
            this.formLoading = true;
            this.InitializeComponent();
            this.deviceConfigForm = deviceConfigForm;
            base.DeviceTypeString = Resources.DeviceTypeAtomSpectraVCP;
            this.formLoading = false;
        }

        // Token: 0x06001041 RID: 4161 RVA: 0x00059CB4 File Offset: 0x00057EB4
        public override void FormClosing()
        {

        }

        // Token: 0x06001043 RID: 4163 RVA: 0x00059D54 File Offset: 0x00057F54
        public override void LoadFormContents(InputDeviceConfig inputConfig)
        {
            this.formLoading = true;
            AtomSpectraDeviceConfig atomSpectraVCPInputDevice = (AtomSpectraDeviceConfig)inputConfig;
            this.ComPort = atomSpectraVCPInputDevice.ComPortName;
            this.BaudRate = atomSpectraVCPInputDevice.BaudRate;
            fillPorts();
            this.deadTime = atomSpectraVCPInputDevice.DeadTimeValue;
            this.deadTimeLbl.Text = DeadTimeCaption(this.deadTime);
            this.formLoading = false;
            TestConnection(this.ComPort, this.BaudRate);
        }

        // Token: 0x06001044 RID: 4164 RVA: 0x00059FDC File Offset: 0x000581DC
        public override bool SaveFormContents(InputDeviceConfig inputConfig)
        {
            try
            {
                AtomSpectraDeviceConfig atomSpectraVCPInputDevice = (AtomSpectraDeviceConfig)inputConfig;
                if (comPortsBox.Items.Count > 0 && comPortsBox.SelectedItem != null)
                {
                    string comPort = comPortsBox.SelectedItem.ToString();
                    int baudRate = this.GetEffectiveBaudRate();
                    atomSpectraVCPInputDevice.ComPortName = comPort;
                    atomSpectraVCPInputDevice.BaudRate = baudRate;
                    atomSpectraVCPInputDevice.DeadTimeValue = deadTime;
                }
                else
                {
                    atomSpectraVCPInputDevice.ComPortName = null;
                }
            }
            catch (Exception)
            {
                return false;
            }
            return true;
        }

        // Token: 0x06001058 RID: 4184 RVA: 0x0005A640 File Offset: 0x00058840
        void SetActiveDeviceConfigDirty()
        {
            this.deviceConfigForm.SetActiveDeviceConfigDirty();
        }

        private void CommandLineIn_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Return)
            {
                try
                {
                    this.CommandLineIn.AutoCompleteCustomSource.Add(this.CommandLineIn.Text);
                    AtomSpectraVCPIn device = null;
                    string temporaryGuid = null;
                    string comPort = comPortsBox.SelectedItem.ToString();
                    int baudRate = this.GetEffectiveBaudRate();

                    device = AtomSpectraVCPIn.findByPort(comPort);
                    if (device == null)
                    {
                        temporaryGuid = Guid.NewGuid().ToString();
                        device = AtomSpectraVCPIn.getInstance(temporaryGuid);
                        device.setPort(comPort, baudRate);
                    }
                    device.sendCommand(this.CommandLineIn.Text);
                    this.CommandLineOut.Text = ">> " + this.CommandLineIn.Text + Environment.NewLine
                        + device.getCommandOutput(2000) + Environment.NewLine + this.CommandLineOut.Text;
                    if (temporaryGuid != null)
                    {
                        AtomSpectraVCPIn.cleanUp(temporaryGuid);
                    }
                }
                catch
                {

                }
                e.SuppressKeyPress = true;
            }
        }

        /// <summary>
        /// Опросить прибор на этом порту. Третьим отдаётся ПРИЧИНА отказа —
        /// пустая строка, если отказа не было.
        ///
        /// ⛔ `A15`, разряд 1. Прежде отказ уходил только в
        /// <c>Trace.WriteLine</c>, у которого читателя не было, а наружу
        /// возвращалось состояние −1 — та же самая «Unknown», что и у прибора,
        /// ответившего невнятицей. Человек видел красную подпись без единого
        /// слова о том, ПОЧЕМУ не вышло: «порт занят другой программой» и
        /// «прибор не отвечает» выглядели одинаково.
        /// </summary>
        (int, string, string) TestSerialNumber(string comPort, int baudRate)
        {
            string returnvalue = null;
            string failure = null;
            int returnstatus = -1;
            AtomSpectraVCPIn device = null;
            string temporaryGuid = null;
            try
            {
                device = AtomSpectraVCPIn.findByPort(comPort);
                if (device != null && device.BaudRate != baudRate)
                {
                    returnstatus = 1;
                    returnvalue = device.BaudRate.ToString(CultureInfo.InvariantCulture);
                    return (returnstatus, returnvalue, failure);
                }
                if (device == null)
                {
                    temporaryGuid = Guid.NewGuid().ToString();
                    device = AtomSpectraVCPIn.getInstance(temporaryGuid);
                    device.setPort(comPort, baudRate);
                }
                device.sendCommand("-cal");
                String result = device.getCommandOutput(2000);
                string[] separator = new string[] { "\r\n" };
                string[] result_arr = result.Split(separator, StringSplitOptions.None);
                Trace.WriteLine("result -cal array, size: " + result_arr.Length.ToString(CultureInfo.InvariantCulture));
                if (result_arr.Length > 2)
                {
                    returnvalue = result_arr[result_arr.Length - 2];
                    returnstatus = 0;
                    Trace.WriteLine("Serial number: " + returnvalue);
                }
                if (temporaryGuid != null)
                {
                    AtomSpectraVCPIn.cleanUp(temporaryGuid);
                }
            }
            catch (Exception ex)
            {
                Trace.WriteLine(ex.Message + " " + ex.StackTrace);
                // ⛔ `A15`. Причина отказа больше не остаётся в следе, у
                //    которого нет читателя: её уносят наружу и приписывают к
                //    красной подписи (`StatusReasonTail`).
                failure = ex.Message;
            }
            Trace.WriteLine("Return value: " + returnvalue);
            return (returnstatus, returnvalue, failure);
        }

        /// <summary>
        /// Хвост подписи о состоянии прибора: причина, по которой опрос не
        /// удался. Пустая строка, когда причины нет, — подпись остаётся
        /// прежней.
        ///
        /// ⚠ Метод отдельный и статический НАРОЧНО: только так его берёт проба
        /// приёмки, не поднимая формы (тот же приём, что у
        /// <c>RadiaCodeDeviceForm.ReportBtEnableFailure</c>).
        ///
        /// ⚠ Здесь строка, а не окно, и это не смягчение: <c>TestConnection</c>
        /// зовётся ещё и из <see cref="LoadFormContents"/>, то есть при КАЖДОМ
        /// открытии настройки прибора, — модальное окно вставало бы поперёк
        /// человека, зашедшего поменять совсем другое поле.
        /// </summary>
        internal static string StatusReasonTail(string reason)
        {
            if (string.IsNullOrEmpty(reason))
            {
                return string.Empty;
            }
            return Environment.NewLine + string.Format(Resources.VCPDeviceStatusReason, reason);
        }

        void TestConnection(string comPort, int baudRate)
        {
            this.button1.Enabled = false;
            this.comPortsBox.Enabled = false;
            this.baudratesBox.Enabled = false;

            this.label3.ForeColor = Color.Gray;
            this.label3.Text = String.Format(Resources.LabelVCPSpectraInfo, Resources.VCPDeviceStatusTesting);

            string serialNumber = null;
            string failure = null;
            int status = -2;

            BackgroundWorker worker = new BackgroundWorker();
            worker.DoWork += new DoWorkEventHandler(delegate (object o, DoWorkEventArgs args)
            {
                (status, serialNumber, failure) = TestSerialNumber(comPort, baudRate);
            });

            worker.RunWorkerCompleted += new RunWorkerCompletedEventHandler(delegate (object o, RunWorkerCompletedEventArgs args)
            {
                Trace.WriteLine("Got status: " + status.ToString(CultureInfo.InvariantCulture));
                switch (status)
                {
                    case 0:
                        this.label3.ForeColor = Color.Green;
                        this.label3.Text = String.Format(Resources.LabelVCPSpectraInfo, Resources.VCPDeviceStatusConnected) + Environment.NewLine +
                        "SN: " + serialNumber;
                        this.deadTimeBtn.Enabled = true;
                        break;
                    case -1:
                        this.label3.ForeColor = Color.Red;
                        // ⛔ `A15`. К «Unknown» приписывается ПРИЧИНА, если она
                        //    известна: без неё отказ прибора и отказ порта
                        //    выглядели одинаково.
                        this.label3.Text = String.Format(Resources.LabelVCPSpectraInfo, Resources.VCPDeviceStatusUnknown)
                            + StatusReasonTail(failure);
                        this.deadTimeBtn.Enabled = false;
                        break;
                    case 1:
                        this.label3.ForeColor = Color.Purple;
                        this.label3.Text = String.Format(Resources.LabelVCPSpectraInfo, Resources.VCPDeviceStatusBusy) + Environment.NewLine +
                        "baudrate: " + serialNumber;
                        this.deadTimeBtn.Enabled = false;
                        break;
                }

                this.button1.Enabled = true;
                this.comPortsBox.Enabled = true;
                this.baudratesBox.Enabled = true;
            });

            worker.RunWorkerAsync();
        }

    }
}
