using System;
using System.Collections.Generic;
using Windows.Devices.Bluetooth.Advertisement;
using Windows.Devices.Bluetooth;
using BecquerelMonitor.Properties;
using System.Globalization;
using System.Threading;
using System.Diagnostics;
using System.Windows.Forms;
using System.Threading.Tasks;
using Windows.Devices.Radios;

namespace BecquerelMonitor
{

    public partial class RadiaCodeDeviceForm : InputDeviceForm
    {
        private readonly HashSet<ulong> devices = new HashSet<ulong>();
        private BluetoothLEAdvertisementWatcher watcher;
        private int scanGeneration;
        private bool formLoading;
        private const int TroubleshootTimeoutMilliseconds = 15200;
        private readonly object troubleshootLogLock = new object();
        private volatile string tshootText = "";
        private CancellationTokenSource troubleshootCancellation;
        private bool troubleshootAvailable;

        public RadiaCodeDeviceForm()
        {
            InitializeComponent();
        }

        public RadiaCodeDeviceForm(DeviceConfigForm deviceConfigForm)
        {
            this.formLoading = true;
            this.InitializeComponent();
            this.deviceConfigForm = deviceConfigForm;
            base.DeviceTypeString = Resources.DeviceTypeRadiaCode;
            this.formLoading = false;
        }

        private void button1_Click(object sender, EventArgs e)
        {
            ScanBLEDevices();
        }

        private async Task<bool> TestBT()
        {
            try
            {
                RadioAccessStatus access = await Radio.RequestAccessAsync();
                if (access != RadioAccessStatus.Allowed)
                {
                    throw new InvalidOperationException(Resources.ERRBTNotAllowed);
                }

                BluetoothAdapter adapter = await BluetoothAdapter.GetDefaultAsync();
                if (adapter == null)
                {
                    throw new InvalidOperationException(Resources.ERRBTNoAdapter);
                }

                Radio radio = await adapter.GetRadioAsync();
                if (radio == null)
                {
                    throw new InvalidOperationException(Resources.ResourceManager.GetString("RadiaCodeNoRadio"));
                }

                if (radio.State != RadioState.On && await radio.SetStateAsync(RadioState.On) != RadioAccessStatus.Allowed)
                {
                    throw new InvalidOperationException(Resources.ERRBTNotAllowed);
                }
                return true;
            }
            catch (Exception ex)
            {
                AppLog.TryTraceError("RadiaCode Bluetooth availability", ex);
                if (!IsDisposed && !Disposing)
                {
                    ReportBtEnableFailure(ex);
                }
                return false;
            }
        }

        /// <summary>
        /// Сказать человеку, что Bluetooth включить не вышло.
        ///
        /// ⛔ `A15`, разряд 1. Человек нажал «поиск», отказ включения радио
        /// уходил только в <c>Trace.WriteLine</c>, поиск продолжался при
        /// выключенном радио и НИЧЕГО не находил: молчание было неотличимо от
        /// «приборов рядом нет».
        ///
        /// ⚠ Сообщение идёт через <see cref="AppUi.Report"/> — единственную
        /// дверь дерева: в безоконном запуске она печатает строку в поток
        /// ошибок, а не вешает прогон на модальном окне (закрытая `S100`).
        ///
        /// ⚠ Метод отдельный и статический НАРОЧНО: только так его зовёт проба
        /// приёмки, не поднимая формы.
        /// </summary>
        internal static void ReportBtEnableFailure(Exception ex)
        {
            AppUi.Report(string.Format(Resources.ERRBTEnableFailed, ex == null ? "" : ex.Message),
                Resources.ErrorDialogTitle, MessageBoxIcon.Exclamation);
        }

        private async void ScanBLEDevices()
        {
            troubleshootCancellation?.Cancel();
            StopScan();
            int generation = scanGeneration;
            formLoading = true;
            comboBox1.Items.Clear();
            formLoading = false;
            devices.Clear();
            SetTroubleshootAvailable(false);
            try
            {
                if (!await TestBT() || generation != scanGeneration || IsDisposed || Disposing)
                {
                    return;
                }

                TroubleshootText.Clear();
                var scan = new BluetoothLEAdvertisementWatcher { ScanningMode = BluetoothLEScanningMode.Active };
                watcher = scan;
                scan.Received += Watcher_Recived;
                scan.Start();
            }
            catch (Exception ex)
            {
                if (generation == scanGeneration && !IsDisposed && !Disposing)
                {
                    StopScan();
                    MessageBox.Show($"{Resources.ERRBLENotFound} Message: {ex.Message}");
                }
            }
        }

        private void StopScan()
        {
            scanGeneration++;
            BluetoothLEAdvertisementWatcher scan = watcher;
            watcher = null;
            if (scan == null)
            {
                return;
            }

            try
            {
                try
                {
                    scan.Received -= Watcher_Recived;
                }
                finally
                {
                    scan.Stop();
                }
            }
            catch (Exception)
            {
                // WinRT can close the watcher before the window finishes stopping it.
            }
        }

        private void Watcher_Recived(BluetoothLEAdvertisementWatcher sender, BluetoothLEAdvertisementReceivedEventArgs args)
        {
            try
            {
                string deviceName = args?.Advertisement?.LocalName;
                if (string.IsNullOrWhiteSpace(deviceName) || deviceName.IndexOf("RadiaCode-1", StringComparison.OrdinalIgnoreCase) == -1)
                {
                    return;
                }

                string[] nameParts = deviceName.Split('#');
                string model = nameParts[0];
                string serial = nameParts.Length > 1 ? nameParts[1] : model;
                ulong address = args.BluetoothAddress;
                PostDiscoveredDevice(sender, deviceName, serial, address, model);
            }
            catch (Exception ex)
            {
                AppLog.TryTraceError("RadiaCode BLE advertisement", ex);
            }
        }

        void PostDiscoveredDevice(BluetoothLEAdvertisementWatcher sender, string name, string serial, ulong address, string model)
        {
            if (IsDisposed || Disposing || !comboBox1.IsHandleCreated)
            {
                return;
            }

            try
            {
                comboBox1.BeginInvoke(new Action(() =>
                {
                    if (IsDisposed || Disposing || sender == null || !ReferenceEquals(sender, watcher))
                    {
                        return;
                    }

                    try
                    {
                        if (!AddDiscoveredDevice(serial, address, model))
                        {
                            return;
                        }
                        TroubleshootText.AppendText(FormattableString.Invariant($"Found device {serial} with BLE addr {address}{Environment.NewLine}"));
                        if (!comboBox1.DroppedDown)
                        {
                            comboBox1.DroppedDown = true;
                        }
                        Trace.WriteLine(FormattableString.Invariant($"Found {name} with addr {address}"));
                    }
                    catch (Exception ex)
                    {
                        AppLog.TryTraceError("RadiaCode BLE device list", ex);
                    }
                }));
            }
            catch (InvalidOperationException ex)
            {
                if (!IsDisposed && !Disposing)
                {
                    AppLog.TryTraceError("RadiaCode BLE dispatch", ex);
                }
            }
        }

        internal bool AddDiscoveredDevice(string serial, ulong address, string model)
        {
            if (string.IsNullOrWhiteSpace(serial) || !devices.Add(address))
            {
                return false;
            }

            comboBox1.Items.Add(new BleDeviceSelection(serial, address.ToString(CultureInfo.InvariantCulture), model));
            return true;
        }

        private void comboBox1_SelectedIndexChanged(object sender, EventArgs e)
        {
            if (this.formLoading) return;
            if (troubleshootCancellation != null)
            {
                troubleshootCancellation.Cancel();
                TroubleshootText.Clear();
            }
            StopScan();
            var selected = comboBox1.SelectedItem as BleDeviceSelection;
            if (selected == null || string.IsNullOrWhiteSpace(selected.Address))
            {
                SetTroubleshootAvailable(false);
                return;
            }

            DialogResult dialogResult = MessageBox.Show(string.Format(Resources.LoadDefaultPeakFinderSettingsQuestion, selected.Model), Resources.LoadDefaultPeakFinderSettingsQuestionTitle, MessageBoxButtons.YesNo, MessageBoxIcon.Question);
            if (dialogResult == DialogResult.Yes)
            {
                // (`AMBER269`) Кривая FWHM заготовки строится по её трём числам на
                //   шкале этого прибора (см. RadiacodePresets).
                EnergyCalibration scale = deviceConfigForm.ActiveDeviceConfig.EnergyCalibration;
                switch (selected.Model)
                {
                    case "RadiaCode-101": deviceConfigForm.ActiveDeviceConfig.PeakDetectionMethodConfig = RadiacodePresets.RC101_FWHM_Preset(scale); break;
                    case "RadiaCode-102": deviceConfigForm.ActiveDeviceConfig.PeakDetectionMethodConfig = RadiacodePresets.RC102_FWHM_Preset(scale); break;
                    case "RadiaCode-103": deviceConfigForm.ActiveDeviceConfig.PeakDetectionMethodConfig = RadiacodePresets.RC103_FWHM_Preset(scale); break;
                    case "RadiaCode-110": deviceConfigForm.ActiveDeviceConfig.PeakDetectionMethodConfig = RadiacodePresets.RC103_FWHM_Preset(scale); break;
                }
                
                deviceConfigForm.LoadPeakFinderPresetContents(deviceConfigForm.ActiveDeviceConfig);
            }
            this.SetTroubleshootAvailable(true);

            SetActiveDeviceConfigDirty();
        }

        void SetActiveDeviceConfigDirty()
        {
            this.deviceConfigForm.SetActiveDeviceConfigDirty();
        }

        protected override void OnParentChanged(EventArgs e)
        {
            if (Parent == null)
            {
                troubleshootCancellation?.Cancel();
                StopScan();
            }
            base.OnParentChanged(e);
        }

        public override void FormClosing()
        {
            troubleshootCancellation?.Cancel();
            StopScan();
        }

        public override void LoadFormContents(InputDeviceConfig inputConfig)
        {
            troubleshootCancellation?.Cancel();
            StopScan();
            formLoading = true;
            try
            {
                var config = (RadiaCodeDeviceConfig)inputConfig;
                devices.Clear();
                comboBox1.Items.Clear();
                if (!string.IsNullOrEmpty(config.DeviceSerial))
                {
                    comboBox1.Items.Add(new BleDeviceSelection(config.DeviceSerial, config.AddressBLE));
                    comboBox1.SelectedIndex = 0;
                }
                SetTroubleshootAvailable(!string.IsNullOrEmpty(config.DeviceSerial) && !string.IsNullOrWhiteSpace(config.AddressBLE));
                TroubleshootText.Clear();
            }
            finally
            {
                formLoading = false;
            }
        }

        public override bool SaveFormContents(InputDeviceConfig inputConfig)
        {
            if (!TryPrepareSave(inputConfig, out Action save))
            {
                return false;
            }
            save();
            return true;
        }

        internal bool TryPrepareSave(InputDeviceConfig inputConfig, out Action save)
        {
            save = null;
            if (!(inputConfig is RadiaCodeDeviceConfig candidate))
            {
                return false;
            }

            var selected = comboBox1.SelectedItem as BleDeviceSelection;
            if (selected == null && comboBox1.Items.Count != 0)
            {
                return false;
            }
            if (selected == null && !string.IsNullOrEmpty(candidate.DeviceSerial))
            {
                // Starting a search temporarily clears the selector.
                if (string.IsNullOrWhiteSpace(candidate.AddressBLE))
                {
                    return false;
                }
                save = () => SetTroubleshootAvailable(false);
                return true;
            }
            if (selected != null && string.IsNullOrWhiteSpace(selected.Address))
            {
                // A RadiaCode profile needs a selected address before it can be saved.
                return false;
            }

            save = () =>
            {
                candidate.DeviceSerial = selected?.Serial;
                candidate.AddressBLE = selected?.Address;
                if (selected == null)
                {
                    candidate.RC_EnergyCalibration = null;
                }
                SetTroubleshootAvailable(selected != null && !string.IsNullOrWhiteSpace(selected.Address));
            };
            return true;
        }

        private void SetTroubleshootAvailable(bool available)
        {
            troubleshootAvailable = available;
            troubleShootbtn.Enabled = available && troubleshootCancellation == null;
        }

        private async void troubleShootbtn_Click(object sender, EventArgs e)
        {
            if (troubleshootCancellation != null || !troubleShootbtn.Enabled)
            {
                return;
            }

            DeviceConfigInfo device = deviceConfigForm?.ActiveDeviceConfig;
            string guid = device?.Guid;
            var selected = comboBox1.SelectedItem as BleDeviceSelection;
            if (string.IsNullOrEmpty(guid) || selected == null || string.IsNullOrWhiteSpace(selected.Address))
            {
                MessageBox.Show(Resources.ERREmptyRadiaCodeData);
                return;
            }

            string serial = selected.Serial;
            string address = selected.Address;

            using (var cancellation = new CancellationTokenSource())
            using (var timer = new System.Windows.Forms.Timer { Interval = 200 })
            {
                troubleshootCancellation = cancellation;
                CancellationToken token = cancellation.Token;
                string displayedText = tshootText;
                bool CanUpdate() => !IsDisposed && !Disposing && !token.IsCancellationRequested;
                void FlushLog()
                {
                    string text = tshootText;
                    if (CanUpdate() && !ReferenceEquals(text, displayedText))
                    {
                        TroubleshootText.Text = text;
                        displayedText = text;
                    }
                }

                EventHandler cancelOnDispose = (s, args) => cancellation.Cancel();
                Disposed += cancelOnDispose;
                try
                {
                    troubleShootbtn.Enabled = false;
                    timer.Tick += (s, args) => FlushLog();
                    timer.Start();
                    if (DeviceConfigForm.IsRadiaCodeCalibrationUploadActive(guid))
                    {
                        AppUi.Report(string.Format(Resources.ERRRadiaCodeOperationBusy, device.Name),
                            Resources.ErrorDialogTitle, MessageBoxIcon.Exclamation);
                        return;
                    }
                    if (!RadiaCodeIn.TryClaimForTroubleshoot(guid, device.Name, out string refusal, out RadiaCodeIn previous))
                    {
                        AppUi.Report(refusal, Resources.ErrorDialogTitle, MessageBoxIcon.Exclamation);
                        return;
                    }

                    tshootText = "";
                    await Task.Run(() => RunTroubleshootAsync(guid, previous, serial, address, token));
                }
                catch (Exception ex)
                {
                    Trace.WriteLine("RadiaCode troubleshooting failed: " + ex);
                    AppendTroubleshootLine(ex.Message);
                }
                finally
                {
                    timer.Stop();
                    Disposed -= cancelOnDispose;
                    troubleshootCancellation = null;
                    FlushLog();
                    if (!IsDisposed && !Disposing)
                    {
                        troubleShootbtn.Enabled = troubleshootAvailable;
                    }
                }
            }
        }

        private async Task RunTroubleshootAsync(string guid, RadiaCodeIn previous, string serial,
            string address, CancellationToken token)
        {
            RadiaCodeIn diagnostic = null;
            var quit = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            void OnTroubleshoot(object sender, RadiaCodeTroubleShootArgs args)
            {
                if (args.Text == "QUIT")
                {
                    quit.TrySetResult(true);
                }
                else
                {
                    RadiaCodeIn_TroubleShoot(sender, args);
                }
            }

            try
            {
                if (previous != null)
                {
                    try
                    {
                        AppendTroubleshootLine($"RadiaCode instance with {guid} already running. Shutdown it first.");
                    }
                    finally
                    {
                        previous.StopAndWaitForTroubleshoot();
                    }
                }
                if (token.IsCancellationRequested)
                {
                    return;
                }

                AppendTroubleshootLine($"Starting new RadiaCodeIn instance for GUID {guid}");
                // The form owns this instance separately from ordinary measurement cleanup.
                diagnostic = new RadiaCodeIn(guid, troubleshoot: true, cancellationToken: token);
                diagnostic.TroubleShoot += OnTroubleshoot;
                diagnostic.setDeviceSerial(serial, address);
                diagnostic.sendCommand("Start");
                await Task.WhenAny(quit.Task, Task.Delay(TroubleshootTimeoutMilliseconds, token)).ConfigureAwait(false);
            }
            finally
            {
                try
                {
                    diagnostic?.StopAndWaitForTroubleshoot();
                }
                finally
                {
                    if (diagnostic != null)
                    {
                        diagnostic.TroubleShoot -= OnTroubleshoot;
                    }
                    MeasurementController.ReleaseTroubleshootLease(guid);
                }
            }

            if (!token.IsCancellationRequested)
            {
                // A reader can deliver QUIT after the wait expired, while cleanup is joining it.
                AppendTroubleshootLine(quit.Task.IsCompleted ? "Finish" : "Error. Timeout troubleshooting.", timestamp: false);
            }
        }

        private void RadiaCodeIn_TroubleShoot(object sender, RadiaCodeTroubleShootArgs e)
        {
            Trace.WriteLine("-->> Got event: " + e.Text);
            AppendTroubleshootLine(e.Text);
        }

        private void AppendTroubleshootLine(string text, bool timestamp = true)
        {
            string line = timestamp ? FormattableString.Invariant($"{DateTime.Now:dd-MM-yyyy HH:mm:ss} {text}") : text;
            lock (troubleshootLogLock)
            {
                tshootText += line + Environment.NewLine;
            }
        }
    }

    internal sealed class BleDeviceSelection
    {
        internal BleDeviceSelection(string serial, string address, string model = null)
        {
            Serial = serial;
            Address = address;
            Model = model;
        }

        internal string Serial { get; }
        internal string Address { get; }
        internal string Model { get; }

        public override string ToString()
        {
            return string.IsNullOrWhiteSpace(Address) ? Serial : Serial + " (" + Address + ")";
        }
    }

    /// <summary>
    /// Заготовки настроек поиска пиков RadiaCode.
    ///
    /// ⛔ (`AMBER269`, 01.11.2026) КРИВАЯ FWHM ЗАГОТОВКИ — ПО ЕЁ ТРЁМ ЧИСЛАМ. Три
    /// числа ставятся свойствами ПОСЛЕ конструктора, а кривую конструктор уже
    /// построил по своим начальным 15/3756/103 — и прибор, заведённый заготовкой,
    /// носил эту заглушку при числах 4/266/26: «Применить» и новый спектр давали
    /// её, открытие файла — кривую по трём числам. Решение Amber 01.11.2026
    /// вопросником, дословно: «Строить по трём числам (Рекомендую)». Правило
    /// кривой — то же, что у спектра без своей кривой
    /// (<c>FwhmCalibration.DefaultCalibration</c>, его зовёт и
    /// <c>DocumentManager.StandInFwhm</c>), на шкале прибора, если её дали.
    /// </summary>
    public class RadiacodePresets
    {
        public static FWHMPeakDetectionMethodConfig RC101_FWHM_Preset(EnergyCalibration scale = null)
        {
            FWHMPeakDetectionMethodConfig config = new FWHMPeakDetectionMethodConfig();
            config.Ch_Concat = 1024;
            config.FWHM_AT_0 = 6;
            config.Min_FWHM_Tol = 1;
            config.Max_FWHM_Tol = 199;
            config.Ch_Fwhm = 234;
            config.Width_Fwhm = 31;
            config.Min_Range = 15;

            return WithCurveOfItsNumbers(config, scale);
        }

        public static FWHMPeakDetectionMethodConfig RC102_FWHM_Preset(EnergyCalibration scale = null)
        {
            FWHMPeakDetectionMethodConfig config = new FWHMPeakDetectionMethodConfig();
            config.Ch_Concat = 1024;
            config.FWHM_AT_0 = 6;
            config.Min_FWHM_Tol = 1;
            config.Max_FWHM_Tol = 199;
            config.Ch_Fwhm = 241;
            config.Width_Fwhm = 20;
            config.Min_Range = 15;

            return WithCurveOfItsNumbers(config, scale);
        }

        public static FWHMPeakDetectionMethodConfig RC103_FWHM_Preset(EnergyCalibration scale = null)
        {
            FWHMPeakDetectionMethodConfig config = new FWHMPeakDetectionMethodConfig();
            config.Ch_Concat = 1024;
            config.FWHM_AT_0 = 4;
            config.Min_FWHM_Tol = 1;
            config.Max_FWHM_Tol = 199;
            config.Ch_Fwhm = 266;
            config.Width_Fwhm = 26;
            config.Min_Range = 10;

            return WithCurveOfItsNumbers(config, scale);
        }

        /// <summary>
        /// Кривая по трём числам заготовки. Числа заготовок дают растущую кривую при
        /// любой шкале, так что отказа здесь не бывает; случись он — остаётся
        /// кривая конструктора, а не пустота (окну прибора пустая кривая не годна).
        /// </summary>
        static FWHMPeakDetectionMethodConfig WithCurveOfItsNumbers(FWHMPeakDetectionMethodConfig config, EnergyCalibration scale)
        {
            FwhmCalibration curve = FwhmCalibration.DefaultCalibration(config, scale ?? new PolynomialEnergyCalibration());
            if (curve != null)
            {
                config.FwhmCalibration = curve;
            }
            return config;
        }
    }
}
