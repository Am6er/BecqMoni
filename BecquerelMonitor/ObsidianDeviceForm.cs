using BecquerelMonitor.Properties;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.Advertisement;
using Windows.Devices.Radios;

namespace BecquerelMonitor
{
    public partial class ObsidianDeviceForm : InputDeviceForm
    {
        private readonly HashSet<ulong> devices = new HashSet<ulong>();
        private BluetoothLEAdvertisementWatcher watcher;
        private int scanGeneration;
        private bool formLoading;
        private const int TroubleshootTimeoutMilliseconds = 15200;
        private CancellationTokenSource troubleshootCancellation;
        private bool troubleshootAvailable;

        public ObsidianDeviceForm()
        {
            InitializeComponent();
        }

        public ObsidianDeviceForm(DeviceConfigForm deviceConfigForm)
        {
            formLoading = true;
            InitializeComponent();
            this.deviceConfigForm = deviceConfigForm;
            base.DeviceTypeString = Resources.DeviceTypeObsidian;
            formLoading = false;
        }

        private void button1_Click(object sender, EventArgs e)
        {
            ScanBLEDevices();
        }

        private async Task TestBT()
        {
            try
            {
                Trace.WriteLine("Check BT status");
                RadioAccessStatus access = await Radio.RequestAccessAsync();
                if (access != RadioAccessStatus.Allowed)
                {
                    return;
                }
                BluetoothAdapter adapter = await BluetoothAdapter.GetDefaultAsync();
                if (adapter != null)
                {
                    Radio btRadio = await adapter.GetRadioAsync();
                    if (btRadio.State != RadioState.On)
                    {
                        Trace.WriteLine("BT was disabled, enabling it");
                        await btRadio.SetStateAsync(RadioState.On);
                    }
                    else
                    {
                        Trace.WriteLine($"BT status: {btRadio.State}");
                    }
                }
            }
            catch (Exception ex)
            {
                Trace.WriteLine($"Exception while enabling BT: {ex.Message} {ex.StackTrace}");
                ReportBtEnableFailure(ex);
            }
        }

        /// <summary>
        /// Сказать человеку, что Bluetooth включить не вышло. Близнец
        /// <c>RadiaCodeDeviceForm.ReportBtEnableFailure</c>, разбор там же
        /// (строка `A15`, разряд 1).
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
                await TestBT();
                if (generation != scanGeneration || IsDisposed || Disposing)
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
                    MessageBox.Show($"{Resources.ERRBLENotFoundObsidian} Message: {ex.Message}");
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
                if (string.IsNullOrWhiteSpace(deviceName) || deviceName.IndexOf("Obsidian", StringComparison.OrdinalIgnoreCase) == -1)
                {
                    return;
                }

                string serial = ExtractSerial(deviceName);
                ulong address = args.BluetoothAddress;
                comboBox1.Invoke(new Action(() =>
                {
                    if (sender == null || !ReferenceEquals(sender, watcher) || !AddDiscoveredDevice(serial, address))
                    {
                        return;
                    }

                    Trace.WriteLine(FormattableString.Invariant($"Found {deviceName} with addr {address}"));
                    TroubleshootText.AppendText(FormattableString.Invariant($"Found device {serial} with BLE addr {address}{Environment.NewLine}"));
                    if (!comboBox1.DroppedDown)
                    {
                        comboBox1.DroppedDown = true;
                    }
                }));
            }
            catch (Exception)
            {
                // A callback may finish while its settings panel is being disposed.
            }
        }

        internal bool AddDiscoveredDevice(string serial, ulong address)
        {
            if (string.IsNullOrWhiteSpace(serial) || !devices.Add(address))
            {
                return false;
            }

            comboBox1.Items.Add(new BleDeviceSelection(serial, address.ToString(CultureInfo.InvariantCulture)));
            return true;
        }

        private static string ExtractSerial(string name)
        {
            if (string.IsNullOrWhiteSpace(name))
            {
                return string.Empty;
            }
            int separatorIndex = name.IndexOf(' ');
            if (separatorIndex >= 0 && separatorIndex < name.Length - 1)
            {
                return name.Substring(separatorIndex + 1).Trim();
            }
            return name.Trim();
        }

        private void comboBox1_SelectedIndexChanged(object sender, EventArgs e)
        {
            if (formLoading)
            {
                return;
            }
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

            DialogResult dialogResult = MessageBox.Show(
                string.Format(Resources.LoadDefaultPeakFinderSettingsQuestion, "Obsidian"),
                Resources.LoadDefaultPeakFinderSettingsQuestionTitle,
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Question);
            if (dialogResult == DialogResult.Yes)
            {
                deviceConfigForm.ActiveDeviceConfig.PeakDetectionMethodConfig = ObsidianPresets.DefaultFwhmPreset();
                deviceConfigForm.LoadPeakFinderPresetContents(deviceConfigForm.ActiveDeviceConfig);
            }

            SetTroubleshootAvailable(true);
            SetActiveDeviceConfigDirty();
        }

        void SetActiveDeviceConfigDirty()
        {
            deviceConfigForm.SetActiveDeviceConfigDirty();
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
                var config = (ObsidianDeviceConfig)inputConfig;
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
            if (!(inputConfig is ObsidianDeviceConfig candidate))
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
                save = () => SetTroubleshootAvailable(false);
                return true;
            }
            if (selected != null && string.IsNullOrWhiteSpace(selected.Address))
            {
                // Keep an existing Obsidian profile created before selection of a BLE address.
                if (!string.Equals(selected.Serial, candidate.DeviceSerial, StringComparison.Ordinal)
                    || !string.IsNullOrWhiteSpace(candidate.AddressBLE))
                {
                    return false;
                }
                save = () => SetTroubleshootAvailable(false);
                return true;
            }

            save = () =>
            {
                candidate.DeviceSerial = selected?.Serial;
                candidate.AddressBLE = selected?.Address;
                if (selected == null)
                {
                    candidate.OBS_EnergyCalibration = null;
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
                MessageBox.Show(Resources.ERREmptyObsidianData);
                return;
            }
            string serial = selected.Serial;
            string address = selected.Address;

            using (var cancellation = new CancellationTokenSource())
            {
                troubleshootCancellation = cancellation;
                CancellationToken token = cancellation.Token;
                bool CanUpdate() => !IsDisposed && !Disposing && !token.IsCancellationRequested;
                var messages = new ConcurrentQueue<string>();
                bool clearOnFirstMessage = true;
                void FlushMessages()
                {
                    if (!CanUpdate() || !ReferenceEquals(troubleshootCancellation, cancellation))
                    {
                        return;
                    }
                    while (messages.TryDequeue(out string line))
                    {
                        if (clearOnFirstMessage)
                        {
                            TroubleshootText.Clear();
                            clearOnFirstMessage = false;
                        }
                        TroubleshootText.AppendText(line);
                    }
                }

                var ui = SynchronizationContext.Current;
                void Report(string line)
                {
                    if (token.IsCancellationRequested)
                    {
                        return;
                    }
                    messages.Enqueue(line);
                    try
                    {
                        ui.Post(_ => FlushMessages(), null);
                    }
                    catch (InvalidOperationException) when (token.IsCancellationRequested)
                    {
                        // The UI thread can shut down while a diagnostic message is in flight.
                    }
                }

                EventHandler cancelOnDispose = (s, args) => cancellation.Cancel();
                Disposed += cancelOnDispose;
                try
                {
                    troubleShootbtn.Enabled = false;
                    if (!ObsidianIn.TryClaimForTroubleshoot(guid, device.Name, out string refusal, out ObsidianIn previous))
                    {
                        AppUi.Report(refusal, Resources.ErrorDialogTitle, MessageBoxIcon.Exclamation);
                        return;
                    }
                    await Task.Run(() => RunTroubleshootAsync(guid, previous, serial, address, Report, token));
                }
                catch (Exception ex)
                {
                    Trace.WriteLine("Obsidian troubleshooting failed: " + ex);
                    messages.Enqueue(ex.Message + Environment.NewLine);
                }
                finally
                {
                    // The worker can finish before the posted log callbacks reach the UI.
                    FlushMessages();
                    Disposed -= cancelOnDispose;
                    troubleshootCancellation = null;
                    if (!IsDisposed && !Disposing)
                    {
                        troubleShootbtn.Enabled = troubleshootAvailable;
                    }
                }
            }
        }

        private static async Task RunTroubleshootAsync(string guid, ObsidianIn previous,
            string serial, string address, Action<string> report, CancellationToken token)
        {
            ObsidianIn diagnostic = null;
            var quit = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            void OnTroubleshoot(object sender, ObsidianTroubleShootArgs args)
            {
                Trace.WriteLine("-->> Got event: " + args.Text);
                if (args.Text == "QUIT")
                {
                    quit.TrySetResult(true);
                }
                else
                {
                    report(FormattableString.Invariant($"{DateTime.Now:dd-MM-yyyy HH:mm:ss} {args.Text}{Environment.NewLine}"));
                }
            }

            try
            {
                if (previous != null)
                {
                    try
                    {
                        report(FormattableString.Invariant($"{DateTime.Now:dd-MM-yyyy HH:mm:ss} Obsidian instance with {guid} already running. Shutdown it first.{Environment.NewLine}"));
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
                report(FormattableString.Invariant($"{DateTime.Now:dd-MM-yyyy HH:mm:ss} Starting new ObsidianIn instance for GUID {guid}{Environment.NewLine}"));

                // The form owns this instance, separately from the measurement registry.
                diagnostic = new ObsidianIn(guid, troubleshoot: true, cancellationToken: token);
                diagnostic.TroubleShoot += OnTroubleshoot;
                diagnostic.setDeviceSerial(serial, address);
                diagnostic.sendCommand("Start");
                await Task.WhenAny(quit.Task, Task.Delay(TroubleshootTimeoutMilliseconds, token)).ConfigureAwait(false);
            }
            finally
            {
                try
                {
                    if (diagnostic != null)
                    {
                        // The lease covers worker exit, even when a pending BLE call is slow.
                        await Task.Run(diagnostic.StopAndWaitForTroubleshoot).ConfigureAwait(false);
                    }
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
                // The reader may deliver QUIT while cleanup is already waiting for it.
                report((quit.Task.IsCompleted ? "Finish" : "Error. Timeout troubleshooting.") + Environment.NewLine);
            }
        }
    }

    public class ObsidianPresets
    {
        public static FWHMPeakDetectionMethodConfig DefaultFwhmPreset()
        {
            FWHMPeakDetectionMethodConfig config = new FWHMPeakDetectionMethodConfig();
            config.Ch_Concat = 1024;
            config.FWHM_AT_0 = 5.59394239000857;
            config.Min_FWHM_Tol = 1;
            config.Max_FWHM_Tol = 199;
            config.Ch_Fwhm = 291;
            config.Width_Fwhm = 39;
            config.Min_Range = 30;
            // (`AMBER269`, 01.11.2026) У заготовки Obsidian кривая СВОЯ — подгонка по
            //   четырём линиям, согласная с её тремя числами (FWHM(0) = √c0 = 5.594,
            //   опора 291:39 — те же числа), а не встроенная заглушка 15/3756/103. Решение
            //   Amber «Строить по трём числам» её не касается: настоящая кривая
            //   остаётся как есть (`DeviceConfigInfo.ResolveBuiltInFwhm`).
            config.FwhmCalibration = CreateSqrtCalibration();
            return config;
        }

        private static FwhmCalibration CreateSqrtCalibration()
        {
            return new SqrtFwhmCalibration
            {
                CalibrationPeaks = new List<CalibrationPeak>
                {
                    new CalibrationPeak { Channel = 32, Energy = 59.54, FWHM = 13 },
                    new CalibrationPeak { Channel = 139, Energy = 300.02956878446986, FWHM = 24 },
                    new CalibrationPeak { Channel = 291, Energy = 654.51183387815468, FWHM = 39 },
                    new CalibrationPeak { Channel = 620, Energy = 1473.44192432156, FWHM = 65 }
                },
                Coefficients = new[]
                {
                    31.292193476365014,
                    3.4918724129749568,
                    0.0052870613233780717
                },
                PeakType = FwhmCalibration.GaussianPeakType,
                ExpGaussExpLeftTail = 1.0,
                ExpGaussExpRightTail = 1.0,
                VoigtSigma = 1.0,
                VoigtGamma = 1.0,
                GaussianChi2Total = 2861.9689761169598,
                ExpGaussExpChi2Total = 2861.8619262196221,
                VoigtChi2Total = 2868.8536653647052,
                Chi2pNdp = 9.50820257846166
            };
        }
    }
}
