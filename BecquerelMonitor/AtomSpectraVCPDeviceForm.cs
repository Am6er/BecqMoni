using BecquerelMonitor.Hash;
using BecquerelMonitor.Properties;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.IO.Ports;
using Config = BecquerelMonitor.AtomSpectraConfiguration;
using System.Text;
using System.Threading.Tasks;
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
        volatile bool closing;
        bool commandPending;
        volatile int connectionVersion;
        private readonly object commandLock = new object();
        private readonly object pageLock = new object();
        private double deadTime = 0;

        public AtomSpectraVCPDeviceForm()
        {
            this.InitializeComponent();
            base.DeviceTypeString = Resources.DeviceTypeAtomSpectraVCP;
        }

        private void Button1_Click(object sender, EventArgs e)
        {
            lock (pageLock) connectionVersion++;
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
        private async void deadTimeBtn_Click(object sender, EventArgs e)
        {
            if (commandPending) return;
            string comPort = comPortsBox.SelectedItem != null ? comPortsBox.SelectedItem.ToString() : "";
            int version = connectionVersion;
            string why = null;
            commandPending = true;
            try
            {
                int baudRate = this.GetEffectiveBaudRate();
                var guids = GetPortProfileGuids(comPort, out string profile);
                string result = await Task.Run(() => ReadCommand(comPort, baudRate, "-inf", guids, profile, version));
                if (!CanShowCommandResult(version)) return;
                double tau = AtomSpectraDeviceConfig.DeadTimeFromInfo(result, out why);
                if (!double.IsNaN(tau))
                {
                    this.deadTime = tau;
                    this.deadTimeLbl.Text = DeadTimeCaption(this.deadTime);
                    SetActiveDeviceConfigDirty();
                }
            }
            catch (Exception ex)
            {
                why = ex.Message;
            }
            finally
            {
                commandPending = false;
            }
            if (why != null && CanShowCommandResult(version))
            {
                AppUi.Report(String.Format(CultureInfo.InvariantCulture, Resources.ERRReadDataFromPort, comPort) + "\n" + why,
                             Resources.ErrorString, MessageBoxIcon.Error);
            }
        }

        private bool CanShowCommandResult(int version)
        {
            return !closing && !IsDisposed && version == connectionVersion;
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
            lock (pageLock) closing = true;
        }

        // Token: 0x06001043 RID: 4163 RVA: 0x00059D54 File Offset: 0x00057F54
        public override void LoadFormContents(InputDeviceConfig inputConfig)
        {
            lock (pageLock) connectionVersion++;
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

        private string TransferConfiguration(AtomSpectraVCPIn device, int version, string path,
            Config target, Action<string> onSaved, string previousSerial, Action<string> onRestart)
        {
            int failures = device.ConnectionFailures;
            string Exchange(string command)
            {
                if (closing || connectionVersion != version) throw new OperationCanceledException();
                return device.ExchangeConfiguration(command, failures);
            }
            if (target == null)
            {
                string info = Config.Capture(Exchange, allowIncomplete: true);
                SaveBackup(path, info);
                try { return Config.Text("Saved", path) + Config.Parse(info).Warning; }
                catch (InvalidDataException ex) { return Config.Text("Raw", path, ex.Message); }
            }
            string ReadSerial()
            {
                string[] lines = Exchange("-cal").TrimEnd().Split(new[] { "\r\n" }, StringSplitOptions.None);
                string serial = lines[lines.Length - 1];
                if (lines.Length < 11 || serial.Length != 8 || !uint.TryParse(serial, NumberStyles.HexNumber,
                    CultureInfo.InvariantCulture, out _)) throw new InvalidDataException(Config.Text("Invalid", "SN"));
                return serial;
            }
            if (previousSerial != null && ReadSerial() != previousSerial)
                throw new InvalidDataException(Config.Text("Invalid", "SN"));
            bool done = target.Restore(Exchange, info =>
            {
                string copy = Path.Combine(Path.GetDirectoryName(path), "AtomSpectra-" + device.COMPort
                    + "-before-" + DateTime.Now.ToString("yyyyMMdd-HHmmss-fff", CultureInfo.InvariantCulture) + ".txt");
                if (File.Exists(copy)) throw new IOException(copy);
                SaveBackup(copy, info);
                onSaved(copy);
            }, afterRestart: previousSerial != null);
            if (done) return Config.Text("Done") + target.Warning;
            onRestart(ReadSerial());
            return Config.Text("Restart");
        }

        private static void SaveBackup(string path, string info)
        {
            byte[] data = new UTF8Encoding(false).GetBytes(info);
            Utils.AtomicFileWriter.Write(path, stream => stream.Write(data, 0, data.Length), true);
        }

        private async void Configuration_Click(object sender, EventArgs e)
        {
            if (commandPending) return;
            bool restore = sender == restoreButton;
            string title = ((Button)sender).Text;
            string port = comPortsBox.SelectedItem as string;
            int version = connectionVersion;
            string originalPath = null;
            string message;
            var icon = MessageBoxIcon.Information;
            Control host = (Control)FindForm() ?? this;
            commandPending = true;
            try
            {
                if (string.IsNullOrWhiteSpace(port) || port == "-------")
                    throw new InvalidOperationException(Resources.ERREmptyPortName);
                int baud = GetEffectiveBaudRate();
                string path;
                using (FileDialog dialog = restore ? (FileDialog)new OpenFileDialog() : new SaveFileDialog())
                {
                    dialog.Title = title;
                    dialog.Filter = Config.Text("Filter");
                    dialog.DefaultExt = "txt";
                    dialog.RestoreDirectory = true;
                    if (!restore) dialog.FileName = "AtomSpectra-" + port + "-" + DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + ".txt";
                    if (dialog.ShowDialog(this) != DialogResult.OK || !CanShowCommandResult(version)) return;
                    path = dialog.FileName;
                }

                Config target = null;
                if (restore)
                {
                    if (new FileInfo(path).Length > 131072) throw new InvalidDataException(Config.Text("Invalid", "-inf"));
                    target = Config.Parse(File.ReadAllText(path));
                    if (!AppUi.AskYesNo(this, Config.Text("Confirm", path, port, target.Version, target.Voltage) + target.Warning,
                        title, MessageBoxIcon.Warning, true)) return;
                }
                if (!CanShowCommandResult(version)) return;
                string previousSerial = null;
                while (true)
                {
                    var guids = GetPortProfileGuids(port, out string profile);
                    string previousStatus = label3.Text;
                    string requestRestart = null;
                    host.Enabled = false;
                    UseWaitCursor = true;
                    label3.Text = Config.Text("Working");
                    try
                    {
                        message = await Task.Run(() =>
                        {
                            lock (commandLock)
                            {
                                if (closing || connectionVersion != version) return null;
                                return ReadCommand(port, baud, null, AtomSpectraVCPIn.findByPort(port), guids, profile, version,
                                    device => TransferConfiguration(device, version, path, target,
                                        copy => originalPath = copy, previousSerial, serial => requestRestart = serial));
                            }
                        });
                    }
                    finally
                    {
                        if (!host.IsDisposed) host.Enabled = true;
                        if (CanShowCommandResult(version))
                        {
                            UseWaitCursor = false;
                            label3.Text = previousStatus;
                        }
                    }
                    if (requestRestart == null || !CanShowCommandResult(version)) break;
                    // The port and all leases have been released before the user cycles power.
                    if (!AppUi.AskYesNo(this, message + Environment.NewLine + Config.Text("Continue", port, requestRestart),
                        title, MessageBoxIcon.Warning, true))
                    {
                        icon = MessageBoxIcon.Warning;
                        message += Environment.NewLine + Config.Text("Cycle");
                        break;
                    }
                    if (!CanShowCommandResult(version)) return;
                    previousSerial = requestRestart;
                }
            }
            catch (Exception ex)
            {
                message = (originalPath == null ? "" : Config.Text("Partial") + Environment.NewLine) + ex.Message;
                icon = MessageBoxIcon.Error;
            }
            finally
            {
                commandPending = false;
            }
            if (CanShowCommandResult(version) && !string.IsNullOrEmpty(message))
            {
                if (originalPath != null) message += Environment.NewLine + Config.Text("Original", originalPath);
                CommandLineOut.Text = message + Environment.NewLine + CommandLineOut.Text;
                AppUi.Report(message, title, icon);
            }
        }

        private async void CommandLineIn_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.KeyCode != Keys.Return) return;
            e.SuppressKeyPress = true;
            if (commandPending) return;
            int version = connectionVersion;
            string command = this.CommandLineIn.Text;
            string result;
            commandPending = true;
            try
            {
                this.CommandLineIn.AutoCompleteCustomSource.Add(command);
                string comPort = comPortsBox.SelectedItem as string;
                int baudRate = this.GetEffectiveBaudRate();
                var guids = GetPortProfileGuids(comPort, out string profile);
                result = await Task.Run(() => ReadCommand(comPort, baudRate, command, guids, profile, version));
            }
            catch (Exception ex)
            {
                result = ex.Message;
            }
            finally
            {
                commandPending = false;
            }
            if (CanShowCommandResult(version))
            {
                this.CommandLineOut.Text = ">> " + command + Environment.NewLine
                    + result + Environment.NewLine + this.CommandLineOut.Text;
            }
        }

        private HashSet<string> GetPortProfileGuids(string comPort, out string active)
        {
            var guids = new HashSet<string>(StringComparer.Ordinal);
            active = this.deviceConfigForm?.ActiveDeviceConfig?.Guid;
            if (!string.IsNullOrEmpty(active)) guids.Add(active);
            if (string.IsNullOrWhiteSpace(comPort)) return guids;

            guids.Add(MeasurementController.VcpProbePortKey(comPort));
            foreach (var pair in DeviceConfigManager.GetInstance().DeviceConfigMap)
            {
                if (pair.Value?.InputDeviceConfig is AtomSpectraDeviceConfig config
                    && string.Equals(config.ComPortName, comPort, StringComparison.OrdinalIgnoreCase))
                {
                    guids.Add(pair.Key);
                }
            }
            foreach (var device in AtomSpectraVCPIn.getAllInstances())
            {
                if (string.Equals(device.COMPort, comPort, StringComparison.OrdinalIgnoreCase))
                {
                    guids.Add(device.GUID);
                }
            }
            return guids;
        }

        private string ReadCommand(string comPort, int baudRate, string command, HashSet<string> guids, string profile, int version)
        {
            lock (commandLock)
            {
                if (closing || version != connectionVersion) return string.Empty;
                return ReadCommand(comPort, baudRate, command, AtomSpectraVCPIn.findByPort(comPort), guids, profile, version);
            }
        }

        private string ReadCommand(string comPort, int baudRate, string command,
            AtomSpectraVCPIn device, HashSet<string> guids, string profile, int version,
            Func<AtomSpectraVCPIn, string> configuration = null)
        {
            if (string.IsNullOrWhiteSpace(comPort)) throw new InvalidOperationException(Resources.ERREmptyPortName);
            if (device != null) guids.Add(device.GUID);
            if (!MeasurementController.TryAcquireTroubleshootLeases(guids))
            {
                if (configuration != null) throw new InvalidOperationException(Config.Text("Stopped"));
                if (device == null)
                    throw new InvalidOperationException(Resources.VCPCommandPortBusy);
                lock (device.CommandSync)
                {
                    if (!MeasurementController.TryAcquireRecordingVcpPort(device, profile, comPort, baudRate,
                        guids, out string portKey))
                        throw new InvalidOperationException(Resources.VCPCommandPortBusy);
                    try
                    {
                        if (command != "-inf" && command != "-cal")
                            throw new InvalidOperationException(Resources.VCPRecordingCommands);
                        lock (pageLock)
                        {
                            if (closing || version != connectionVersion) return string.Empty;
                            device.sendCommand(command);
                        }
                        return device.ReadQueryReply(command, 2000);
                    }
                    finally
                    {
                        MeasurementController.ReleaseTroubleshootLease(portKey);
                    }
                }
            }
            AtomSpectraVCPIn temporary = null;
            try
            {
                if (device == null)
                {
                    temporary = AtomSpectraVCPIn.getInstance(Guid.NewGuid().ToString());
                    device = temporary;
                }
                lock (pageLock)
                {
                    if (closing || version != connectionVersion) return string.Empty;
                    if (temporary != null) temporary.setPort(comPort, baudRate);
                    if (configuration == null) device.sendCommand(command);
                }
                if (configuration == null) return device.getCommandOutput(2000);
                lock (device.CommandSync)
                {
                    if (device.BaudRate != baudRate || !string.Equals(device.COMPort, comPort, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidOperationException(Resources.VCPCommandPortBusy);
                    return configuration(device);
                }
            }
            finally
            {
                try
                {
                    if (temporary != null) AtomSpectraVCPIn.CleanUpInstance(temporary);
                }
                finally
                {
                    foreach (string guid in guids) MeasurementController.ReleaseTroubleshootLease(guid);
                }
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
        (int, string, string) TestSerialNumber(string comPort, int baudRate, HashSet<string> guids, string profile, int version)
        {
            string returnvalue = null;
            string failure = null;
            int returnstatus = -1;
            try
            {
                string result;
                lock (commandLock)
                {
                    if (closing || version != connectionVersion) return (-2, null, null);
                    var device = AtomSpectraVCPIn.findByPort(comPort);
                    if (device != null && device.BaudRate != baudRate)
                    {
                        return (1, device.BaudRate.ToString(CultureInfo.InvariantCulture), null);
                    }
                    result = ReadCommand(comPort, baudRate, "-cal", device, guids, profile, version);
                }
                string[] separator = new string[] { "\r\n" };
                string[] result_arr = result.Split(separator, StringSplitOptions.None);
                Trace.WriteLine("result -cal array, size: " + result_arr.Length.ToString(CultureInfo.InvariantCulture));
                if (result_arr.Length > 2)
                {
                    returnvalue = result_arr[result_arr.Length - 2];
                    returnstatus = 0;
                    Trace.WriteLine("Serial number: " + returnvalue);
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
            int version;
            lock (pageLock) version = ++connectionVersion;
            var guids = GetPortProfileGuids(comPort, out string profile);
            this.backupButton.Enabled = this.restoreButton.Enabled = false;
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
                (status, serialNumber, failure) = TestSerialNumber(comPort, baudRate, guids, profile, version);
            });

            worker.RunWorkerCompleted += new RunWorkerCompletedEventHandler(delegate (object o, RunWorkerCompletedEventArgs args)
            {
                if (!CanShowCommandResult(version)) return;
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

                this.backupButton.Enabled = this.restoreButton.Enabled = true;
                this.button1.Enabled = true;
                this.comPortsBox.Enabled = true;
                this.baudratesBox.Enabled = true;
            });

            worker.RunWorkerAsync();
        }

    }
}
