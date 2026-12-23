using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.Advertisement;
using Windows.Devices.Bluetooth.GenericAttributeProfile;
using Windows.Devices.Radios;
using Windows.Storage.Streams;

namespace BecquerelMonitor
{
    public class ObsidianIn : IDisposable
    {
        private const string OBS_HISTORY_SERVICE = "6e400001-b5a3-f393-e0a9-e50e24dcca9e";
        private const string OBS_COMMAND_CHARACTERISTIC = "6e400002-b5a3-f393-e0a9-e50e24dcca9e";
        private const string OBS_NOTIFY_CHARACTERISTIC = "6e400003-b5a3-f393-e0a9-e50e24dcca9e";
        private const int SpectrumChannels = 1024;
        // The spectrum command's num field selects the channel width: num=2 -> uint16 (device
        // saturates each channel at 0xFFFF = 65535), num=4 -> uint32 (true counts, no
        // saturation). We request num=4 (see OBS_GET_SPECTRUM). Confirmed from the QUARTA app's
        // own HCI capture: 1024 uint32 channels, peak ~97500 > 65535, payload exactly 4100 bytes.
        private const int SpectrumBytesPerChannel = 4;
        // Accumulation time is a 32-bit value (t_spectrL low word + t_spectrH high word),
        // right after the channels.
        private const int SpectrumTimeSize = 4;
        // The BLE spectrum notification carries no CRC trailer; the full payload is
        // exactly channels (4096) + 32-bit time (4) = 4100 bytes.
        private const int SpectrumTrailerSize = 0;
        private const int SpectrumPayloadSize = SpectrumChannels * SpectrumBytesPerChannel + SpectrumTimeSize;
        private const int SpectrumPacketSize = SpectrumPayloadSize + SpectrumTrailerSize;
        private const int SpectrumCompletionGuardChunkSize = 10;
        // Diagnostic capacity: hold more than one payload so nothing is dropped while we learn
        // the real on-wire size. Reception is logged chunk-by-chunk via Trace.
        private const int SpectrumDiagnosticBufferSize = 16384;
        private static readonly byte[] OBS_GET_SPECTRUM = { 0x20, 0x00, 0x04, 0x00 };  // type=32 (read spectrum), num=4 => uint32 channels (4100-byte payload)
        private static readonly byte[] OBS_RESET_SPECTRUM = { 0x21, 0x00, 0x01, 0x00 };

        private Thread readerThread;
        private Thread discoveryThread;
        private volatile bool thread_alive = true;
        private readonly CancellationToken troubleshootCancellation;
        private bool StopRequested => !thread_alive || troubleshootCancellation.IsCancellationRequested;
        private readonly int[] hystogram_buffered = new int[SpectrumChannels];
        private readonly object packetLock = new object();
        private readonly object connectionLock = new object();
        private readonly object stateLock = new object();
        private State state = State.Disconnected;
        private double cps;
        private string deviceserial;
        private string addressble;
        private readonly string guid;
        private volatile bool device_serial_changed;
        private BluetoothLEDevice dev = null;
        private GattDeviceService service = null;
        private GattCharacteristic characteristic;
        private GattCharacteristic characteristicNotify = null;
        private ObsidianSpectrumPacket packet = new ObsidianSpectrumPacket();
        private BluetoothLEAdvertisementWatcher watcher;
        private readonly object watcherLock = new object();
        private bool trshoot = false;
        private int trshootCount = 0;
        // One-shot guard: the reader thread waits for the initial discovery scan to finish before
        // its very first connect attempt (wake-before-connect), so attempt #1 no longer races.
        private volatile bool initialDiscoveryJoined = false;
        // Troubleshoot-only: track whether the target device is actually advertising during the
        // discovery window (helps tell "device out of range / silent" apart from "GATT failed").
        private volatile int discoveryAdvCount = 0;
        private volatile short discoveryLastRssi = 0;
        private static readonly object instancesLock = new object();

        private enum State
        {
            Starting,
            Connecting,
            Connected,
            Recording,
            Reconnecting,
            Disconnected,
            Resetting,
            Faulted,
            Stopped
        }

        public event EventHandler<ObsidianInDataReadyArgs> DataReady;
        public event EventHandler<EventArgs> PortFailure;
        public event EventHandler<ObsidianStatusArgs> Status;
        public event EventHandler<ObsidianTroubleShootArgs> TroubleShoot;

        private static List<ObsidianIn> instances = new List<ObsidianIn>();

        public ObsidianIn(string guid, bool troubleshoot = false)
            : this(guid, troubleshoot, CancellationToken.None)
        {
        }

        internal ObsidianIn(string guid, bool troubleshoot, CancellationToken cancellationToken)
        {
            this.guid = guid;
            trshoot = troubleshoot;
            troubleshootCancellation = cancellationToken;
            Trace.WriteLine("ObsidianIn instance created " + guid);

            readerThread = new Thread(run);
            readerThread.Name = "ObsidianIn";
            readerThread.IsBackground = true;
            readerThread.Start();

            discoveryThread = new Thread(doDiscovery);
            discoveryThread.Name = "ObsidianDiscovery";
            discoveryThread.IsBackground = true;
            discoveryThread.Start();
        }

        public string GUID
        {
            get { return guid; }
        }

        public double CPS
        {
            get
            {
                lock (connectionLock)
                {
                    return cps;
                }
            }
        }

        public static List<ObsidianIn> getAllInstances()
        {
            lock (instancesLock)
            {
                return new List<ObsidianIn>(instances);
            }
        }

        public static ObsidianIn getInstance(string guid, bool troubleshoot = false)
        {
            ObsidianIn dead;
            ObsidianIn result;
            lock (instancesLock)
            {
                result = takeLiveInstance(guid, out dead);
                if (result == null)
                {
                    result = new ObsidianIn(guid, troubleshoot);
                    instances.Add(result);
                }
            }
            if (dead != null)
            {
                // Только связь, без `Dispose`: разбор — у близнеца, `RadiaCodeIn.getInstance`.
                dead.DisconnectBLE();
                Trace.WriteLine("Dead ObsidianIn instance " + guid + " replaced");
            }
            return result;
        }

        /// <summary>
        /// ⛔ `AMBER164` (в), 05.10.2026. Живой экземпляр с этим `guid` либо
        /// null; экземпляр с УМЕРШИМ потоком чтения (запуск без BLE-адреса →
        /// <c>Faulted</c>, «QUIT» разбора) вынимается из реестра и отдаётся в
        /// <paramref name="dead"/> — прежде следующий Start получал его и висел
        /// в <c>Starting</c> без данных и без сообщения. Звать под
        /// <c>instancesLock</c>.
        /// </summary>
        private static ObsidianIn takeLiveInstance(string guid, out ObsidianIn dead)
        {
            dead = null;
            for (int i = 0; i < instances.Count; i++)
            {
                ObsidianIn instance = instances[i];
                if (instance == null || !guid.Equals(instance.GUID))
                {
                    continue;
                }
                if (instance.thread_alive)
                {
                    return instance;
                }
                instances.RemoveAt(i);
                dead = instance;
                return null;
            }
            return null;
        }

        public static void cleanUp(string guid)
        {
            ObsidianIn instance = RemoveInstance(guid);
            if (instance != null)
            {
                instance.Dispose();
                Trace.WriteLine("Instance " + guid + " removed!");
            }
        }

        private static ObsidianIn RemoveInstance(string guid)
        {
            lock (instancesLock)
            {
                for (int i = 0; i < instances.Count; i++)
                {
                    ObsidianIn instance = instances[i];
                    if (instance != null && instance.GUID.Equals(guid))
                    {
                        instances.RemoveAt(i);
                        return instance;
                    }
                }
                return null;
            }
        }

        public static void finishAll()
        {
            List<ObsidianIn> instancesToDispose;
            lock (instancesLock)
            {
                instancesToDispose = new List<ObsidianIn>(instances);
                instances.Clear();
            }
            foreach (ObsidianIn instance in instancesToDispose)
            {
                if (instance != null)
                {
                    instance.Dispose();
                }
            }
        }

        private void sendTroubleShoot(string text)
        {
            if (trshoot)
            {
                TroubleShoot?.Invoke(this, new ObsidianTroubleShootArgs(text));
            }
        }

        // ⛔ `A15`, разряд 1. Близнец того же поля в `RadiaCodeIn`: причина, по
        //    которой прибор перестал отдавать спектр. `sendTroubleShoot` путём к
        //    человеку не является — он молчит без флага `trshoot` И без
        //    подписчика, а подписчик один: окно настройки прибора, которое
        //    отписывается сразу по окончании разбора
        //    (`ObsidianDeviceForm.cs:307`).
        private volatile string lastFailure = "";

        /// <summary>
        /// Последний отказ этого экземпляра, пустая строка — отказов не было
        /// либо данные снова идут.
        /// </summary>
        public string LastFailure
        {
            get { return this.lastFailure ?? ""; }
        }

        void setFailure(string text)
        {
            this.lastFailure = text ?? "";
        }

        void clearFailure()
        {
            this.lastFailure = "";
        }

        /// <summary>
        /// Отказ ЖИВОГО экземпляра с этим `guid`; пустая строка, если
        /// экземпляра нет или он молчит без отказа.
        ///
        /// ⚠ Нарочно НЕ <see cref="getInstance"/>: фабрика создаёт экземпляр,
        /// когда его нет, и поднимает ему потоки BLE. Читатель — таймер
        /// отрисовки, зовущий этот метод каждые 200 мс.
        /// </summary>
        public static string GetFailure(string guid)
        {
            if (string.IsNullOrEmpty(guid))
            {
                return "";
            }
            lock (instancesLock)
            {
                foreach (ObsidianIn instance in instances)
                {
                    if (instance != null && guid.Equals(instance.GUID))
                    {
                        return instance.LastFailure;
                    }
                }
            }
            return "";
        }

        /// <summary>
        /// Захватить прибор под разбор («Troubleshoot») и вынуть прежний экземпляр из реестра.
        /// Вызывающий закрывает прежнее соединение в фоне и освобождает аренду
        /// после очистки диагностического экземпляра (строка `A17`).
        /// </summary>
        internal static bool TryClaimForTroubleshoot(string guid, string deviceName, out string refusal, out ObsidianIn previous)
        {
            refusal = null;
            previous = null;
            if (!MeasurementController.TryAcquireTroubleshootLease(guid))
            {
                refusal = string.Format(BecquerelMonitor.Properties.Resources.ERRTroubleshootDeviceBusy,
                    string.IsNullOrEmpty(deviceName) ? guid : deviceName);
                return false;
            }
            try
            {
                previous = RemoveInstance(guid);
                if (previous != null)
                {
                    // Stop admitting BLE work before the form schedules the background join.
                    previous.thread_alive = false;
                }
                return true;
            }
            catch
            {
                MeasurementController.ReleaseTroubleshootLease(guid);
                throw;
            }
        }

        // --- Troubleshoot diagnostic helpers (used only on the troubleshoot path) ---
        private static long ElapsedMs(Stopwatch sw)
        {
            return sw != null ? sw.ElapsedMilliseconds : -1;
        }

        private static string FormatProtocolError(byte? protocolError)
        {
            return protocolError.HasValue ? FormattableString.Invariant($"0x{protocolError.Value:X2}") : "none";
        }

        private static string SafeConnStatus(BluetoothLEDevice device)
        {
            if (device == null)
            {
                return "n/a";
            }
            try
            {
                return device.ConnectionStatus.ToString();
            }
            catch (Exception)
            {
                return "unavailable";
            }
        }

        /// <summary>
        /// Переход по КОМАНДЕ (человек, контроллер, <see cref="Dispose"/>) —
        /// безусловный.
        /// </summary>
        private void setStatus(State nextState)
        {
            applyStatus(nextState, false);
        }

        /// <summary>
        /// ⛔ `AMBER164`, 05.10.2026. Переход, который делает САМ экземпляр —
        /// поток чтения или событие BLE, — а не команда. Из
        /// <see cref="State.Stopped"/> он НЕ выводит: остановленный прибор
        /// возвращается в набор только командой «Start». Разбор — у близнеца,
        /// <c>RadiaCodeIn.setStatusAuto</c>: Stop во время подключения или паузы
        /// сброса затирался следующим же переходом потока, опрос доходил до
        /// «Recording», и контроллер включал документу набор без Start.
        /// Возвращает false, если переход отвергнут.
        /// </summary>
        private bool setStatusAuto(State nextState)
        {
            return applyStatus(nextState, true);
        }

        internal bool TryReset()
        {
            return applyStatus(State.Resetting, false);
        }

        private int statusVersion;
        internal int StatusVersion => Volatile.Read(ref statusVersion);
        private bool resetInterrupted;
        private bool applyStatus(State nextState, bool keepStopped)
        {
            string nextStatus;
            int revision = 0;
            State prevState;
            lock (stateLock)
            {
                prevState = state;
                if (nextState == State.Resetting &&
                    (StopRequested || (prevState != State.Connected && prevState != State.Recording))) return false;
                // Fail closed on an interrupted Clear, including a late completion after disconnect.
                if (keepStopped && prevState == State.Faulted && resetInterrupted) return false;
                if (keepStopped && prevState == State.Resetting && nextState == State.Recording) return false;
                if (!keepStopped) resetInterrupted = false;
                if (keepStopped && prevState == State.Resetting && nextState == State.Reconnecting)
                {
                    resetInterrupted = true;
                    setFailure(Properties.Resources.ERRBleClearInterrupted);
                    nextState = State.Faulted;
                }
                if (keepStopped && prevState == State.Stopped)
                {
                    nextStatus = null;
                }
                else
                {
                    state = nextState;
                    revision = Interlocked.Increment(ref statusVersion);
                    nextStatus = GetStateString(nextState);
                }
            }
            if (nextStatus == null)
            {
                sendTroubleShoot($"State: Stopped -> {GetStateString(nextState)} refused: stopped by command, only Start leaves it");
                return false;
            }
            // Diagnostics only (troubleshoot form): make the state machine's path visible so the
            // disconnect -> connect -> reconnect cycle behind a failed first attempt is readable.
            if (prevState != nextState)
            {
                sendTroubleShoot($"State: {GetStateString(prevState)} -> {nextStatus}");
            }
            if (Status != null)
            {
                Status(this, new ObsidianStatusArgs(nextStatus) { StatusVersion = revision });
            }
            return true;
        }

        public string getStateString()
        {
            lock (stateLock)
            {
                return GetStateString(state);
            }
        }

        private static string GetStateString(State currentState)
        {
            switch (currentState)
            {
                case State.Starting: return "Starting";
                case State.Connecting: return "Connecting";
                case State.Connected: return "Connected";
                case State.Recording: return "Recording";
                case State.Reconnecting: return "Reconnecting";
                case State.Disconnected: return "Disconnected";
                case State.Resetting: return "Resetting";
                case State.Faulted: return "Faulted";
                case State.Stopped: return "Stopped";
                default: return "Unknown";
            }
        }

        public void setDeviceSerial(string devSerial, string addrBle)
        {
            if (addrBle != null)
            {
                deviceserial = devSerial;
                addressble = addrBle;
                device_serial_changed = true;
            }
            else
            {
                sendTroubleShoot("Address BLE is empty, nothing to test");
            }
        }

        public void sendCommand(string command)
        {
            Trace.WriteLine("Command sent: " + command);
            // Новая попытка человека — прежняя причина отказа больше не про неё.
            if (command == "Start")
            {
                clearFailure();
            }
            switch (command)
            {
                case "Start":
                    setStatus(State.Starting);
                    break;
                case "Stop":
                    setStatus(State.Stopped);
                    DisconnectBLE();
                    break;
                case "Reset":
                    setStatus(State.Resetting);
                    break;
                default:
                    setStatus(State.Faulted);
                    break;
            }
        }

        private void TestBT()
        {
            try
            {
                Trace.WriteLine("Check BT status");
                sendTroubleShoot("Check BT status...");
                ThrowIfStopping();
                RadioAccessStatus access = Radio.RequestAccessAsync().AsTask().GetAwaiter().GetResult();
                ThrowIfStopping();
                if (access != RadioAccessStatus.Allowed)
                {
                    sendTroubleShoot("Error! current user isn't allowed to use radio module.");
                    // ⛔ `A21`. Прежде этот отказ уходил только в `Trace` и в
                    // `sendTroubleShoot`, а тот путём к человеку НЕ является:
                    // он молчит без флага `trshoot` И без подписчика, а
                    // подписчики — только окна настройки, отписывающиеся сразу
                    // по окончании разбора. На пути ИЗМЕРЕНИЯ настройка
                    // закрыта, и человек не узнавал ничего: набор шёл,
                    // счётчик тикал, данных не было.
                    //
                    // Окна отсюда поднимать нельзя (`S100`), поэтому отказ
                    // кладётся в тот же `lastFailure`, что и отказ опроса
                    // спектра, и доезжает до хвоста строки состояния через
                    // `MainForm.DeviceFailureTail`.
                    setFailure(string.Format(BecquerelMonitor.Properties.Resources.ERRBTUnavailable,
                                             BecquerelMonitor.Properties.Resources.ERRBTNotAllowed));
                    return;
                }
                ThrowIfStopping();
                BluetoothAdapter adapter = BluetoothAdapter.GetDefaultAsync().AsTask().GetAwaiter().GetResult();
                ThrowIfStopping();
                if (adapter != null)
                {
                    sendTroubleShoot(FormattableString.Invariant($"BT adapter: address={adapter.BluetoothAddress:X12}, lowEnergySupported={adapter.IsLowEnergySupported}, centralRoleSupported={adapter.IsCentralRoleSupported}"));
                    ThrowIfStopping();
                    Radio btRadio = adapter.GetRadioAsync().AsTask().GetAwaiter().GetResult();
                    ThrowIfStopping();
                    if (btRadio.State != RadioState.On)
                    {
                        Trace.WriteLine("BT was disabled, enabling it");
                        sendTroubleShoot($"BT radio '{btRadio.Name}' was {btRadio.State}, enabling it.");
                        ThrowIfStopping();
                        RadioAccessStatus setResult = btRadio.SetStateAsync(RadioState.On).AsTask().GetAwaiter().GetResult();
                        sendTroubleShoot($"BT radio enable result: {setResult}");
                    }
                    else
                    {
                        Trace.WriteLine($"BT status: {btRadio.State}");
                        sendTroubleShoot($"BT radio '{btRadio.Name}' status: {btRadio.State}");
                    }
                }
                else
                {
                    sendTroubleShoot("BT adapter not found (GetDefaultAsync returned null).");
                    // `A21`, довод — выше, у первого такого места.
                    setFailure(string.Format(BecquerelMonitor.Properties.Resources.ERRBTUnavailable,
                                             BecquerelMonitor.Properties.Resources.ERRBTNoAdapter));
                }
            }
            catch (OperationCanceledException) when (StopRequested)
            {
                // Cancellation ends discovery without reporting a radio failure.
            }
            catch (Exception ex)
            {
                Trace.WriteLine($"Exception while enabling BT: {ex.Message} {ex.StackTrace}");
                sendTroubleShoot($"Exception while enabling BT: {ex.Message} {ex.StackTrace}");
                // `A21`, довод — выше, у первого такого места.
                setFailure(string.Format(BecquerelMonitor.Properties.Resources.ERRBTUnavailable, ex.Message));
            }
        }

        private void doDiscovery()
        {
            if (StopRequested)
            {
                return;
            }
            TestBT();
            Trace.WriteLine("Run discovery, to awake device");
            // Serialize the whole discovery session under watcherLock: doDiscovery runs from
            // both the discovery thread and the reader thread (reconnect). Locking only the
            // watcher creation left Start/Stop/subscribe/unsubscribe racing on a shared
            // watcher, so two sessions could Start/Stop the same instance concurrently.
            lock (watcherLock)
            {
                if (StopRequested)
                {
                    return;
                }
                if (watcher == null)
                {
                    watcher = new BluetoothLEAdvertisementWatcher();
                }
                watcher.ScanningMode = BluetoothLEScanningMode.Active;
                watcher.Received -= Watcher_Recived;
                watcher.Received += Watcher_Recived;
                discoveryAdvCount = 0;
                discoveryLastRssi = 0;
                bool startRequested = false;
                try
                {
                    sendTroubleShoot($"Discovery: 5s active scan to wake device (target addr={addressble})...");
                    if (StopRequested)
                    {
                        return;
                    }
                    startRequested = true;
                    watcher.Start();
                    if (troubleshootCancellation.CanBeCanceled)
                    {
                        troubleshootCancellation.WaitHandle.WaitOne(5000);
                    }
                    else
                    {
                        Thread.Sleep(5000);
                    }
                }
                catch (Exception ex)
                {
                    // No MessageBox from the reader thread: it blocked BLE reception.
                    Trace.WriteLine($"Error doing discovery: {ex.Message}: {ex.StackTrace}");
                    sendTroubleShoot($"Error doing discovery: {ex.Message}");
                    RaisePortFailure();
                }
                finally
                {
                    try
                    {
                        if (startRequested)
                        {
                            watcher.Stop();
                        }
                    }
                    finally
                    {
                        watcher.Received -= Watcher_Recived;
                    }
                    sendTroubleShoot(FormattableString.Invariant($"Discovery finished (watcher status={watcher.Status}): {discoveryAdvCount} advertisement(s) from target seen") +
                        (discoveryAdvCount > 0 ? FormattableString.Invariant($", last RSSI={discoveryLastRssi} dBm.") : " — device did not advertise in this window."));
                }
            }
        }

        private void Watcher_Recived(BluetoothLEAdvertisementWatcher sender, BluetoothLEAdvertisementReceivedEventArgs args)
        {
            // Troubleshoot-only bookkeeping: count how many advertisements the target device
            // emits during the discovery window. No effect on the normal (non-troubleshoot) path.
            if (!trshoot || args == null)
            {
                return;
            }
            try
            {
                ulong target;
                if (addressble != null && ulong.TryParse(addressble, NumberStyles.Integer, CultureInfo.InvariantCulture, out target) && args.BluetoothAddress == target)
                {
                    discoveryAdvCount++;
                    discoveryLastRssi = args.RawSignalStrengthInDBm;
                }
            }
            catch (Exception)
            {
            }
        }

        private void ThrowIfStopping()
        {
            if (StopRequested)
            {
                throw new OperationCanceledException();
            }
        }

        private bool ConnectBLE(string addrBLE)
        {
            BluetoothLEDevice localDevice = null;
            GattDeviceService localService = null;
            GattCharacteristic localWriteCharacteristic = null;
            GattCharacteristic localNotifyCharacteristic = null;
            bool published = false;
            try
            {
                lock (connectionLock)
                {
                    Stopwatch sw = trshoot ? Stopwatch.StartNew() : null;
                    Trace.WriteLine($"Try to connect BLE at addr: {addrBLE}");
                    sendTroubleShoot($"Try to connect BLE at addr: {addrBLE}");
                    ulong address = Convert.ToUInt64(addrBLE, CultureInfo.InvariantCulture);
                    ThrowIfStopping();
                    localDevice = BluetoothLEDevice.FromBluetoothAddressAsync(address).AsTask().GetAwaiter().GetResult();
                    ThrowIfStopping();
                    if (localDevice == null)
                    {
                        sendTroubleShoot(FormattableString.Invariant($"Failed to create BLE device from address (FromBluetoothAddressAsync returned null after {ElapsedMs(sw)} ms)."));
                        return false;
                    }
                    // Windows caches a BluetoothLEDevice even when it is not yet connected; the very
                    // first GATT query is what actually forces the connection, and it commonly fails
                    // with Unreachable if the device just started advertising. Report the pre-query
                    // connection status so a "not yet connected" first attempt is obvious.
                    if (trshoot)
                    {
                        string preConnStatus;
                        try { preConnStatus = localDevice.ConnectionStatus.ToString(); } catch (Exception) { preConnStatus = "unavailable"; }
                        sendTroubleShoot(FormattableString.Invariant($"BLE device resolved in {ElapsedMs(sw)} ms: name='{localDevice.Name}', connStatus={preConnStatus}"));
                    }

                    ThrowIfStopping();
                    GattDeviceServicesResult servicesResult = localDevice.GetGattServicesForUuidAsync(Guid.Parse(OBS_HISTORY_SERVICE)).AsTask().GetAwaiter().GetResult();
                    if (servicesResult == null || servicesResult.Status != GattCommunicationStatus.Success || servicesResult.Services.Count == 0)
                    {
                        sendTroubleShoot(FormattableString.Invariant($"Failed to get GATT service after {ElapsedMs(sw)} ms. Status={servicesResult?.Status}, protocolError={FormatProtocolError(servicesResult?.ProtocolError)}, serviceCount={(servicesResult != null ? servicesResult.Services.Count : 0)}, connStatus={SafeConnStatus(localDevice)}"));
                        return false;
                    }
                    sendTroubleShoot(FormattableString.Invariant($"GATT history service acquired after {ElapsedMs(sw)} ms."));

                    localService = servicesResult.Services[0];
                    ThrowIfStopping();
                    GattCharacteristicsResult writeResult = localService.GetCharacteristicsForUuidAsync(Guid.Parse(OBS_COMMAND_CHARACTERISTIC)).AsTask().GetAwaiter().GetResult();
                    if (writeResult == null || writeResult.Status != GattCommunicationStatus.Success || writeResult.Characteristics.Count == 0)
                    {
                        sendTroubleShoot(FormattableString.Invariant($"Failed to get write characteristic after {ElapsedMs(sw)} ms. Status={writeResult?.Status}, protocolError={FormatProtocolError(writeResult?.ProtocolError)}"));
                        return false;
                    }

                    localWriteCharacteristic = writeResult.Characteristics[0];
                    if (!CanWrite(localWriteCharacteristic))
                    {
                        sendTroubleShoot($"Write characteristic does not support write operations (properties={localWriteCharacteristic.CharacteristicProperties}).");
                        return false;
                    }

                    ThrowIfStopping();
                    GattCharacteristicsResult notifyResult = localService.GetCharacteristicsForUuidAsync(Guid.Parse(OBS_NOTIFY_CHARACTERISTIC)).AsTask().GetAwaiter().GetResult();
                    if (notifyResult == null || notifyResult.Status != GattCommunicationStatus.Success || notifyResult.Characteristics.Count == 0)
                    {
                        sendTroubleShoot(FormattableString.Invariant($"Failed to get notify characteristic after {ElapsedMs(sw)} ms. Status={notifyResult?.Status}, protocolError={FormatProtocolError(notifyResult?.ProtocolError)}"));
                        return false;
                    }

                    localNotifyCharacteristic = notifyResult.Characteristics[0];
                    if (!localNotifyCharacteristic.CharacteristicProperties.HasFlag(GattCharacteristicProperties.Notify))
                    {
                        sendTroubleShoot($"Notify characteristic does not support notifications (properties={localNotifyCharacteristic.CharacteristicProperties}).");
                        return false;
                    }

                    localNotifyCharacteristic.ValueChanged += Characteristic_ValueChanged;
                    ThrowIfStopping();
                    GattCommunicationStatus cccdStatus =
                        localNotifyCharacteristic.WriteClientCharacteristicConfigurationDescriptorAsync(
                            GattClientCharacteristicConfigurationDescriptorValue.Notify).AsTask().GetAwaiter().GetResult();
                    if (cccdStatus != GattCommunicationStatus.Success)
                    {
                        localNotifyCharacteristic.ValueChanged -= Characteristic_ValueChanged;
                        sendTroubleShoot(FormattableString.Invariant($"Failed to enable notifications after {ElapsedMs(sw)} ms. CCCD status={cccdStatus}, connStatus={SafeConnStatus(localDevice)}"));
                        return false;
                    }
                    sendTroubleShoot(FormattableString.Invariant($"BLE connected: notifications enabled after {ElapsedMs(sw)} ms total."));

                    ThrowIfStopping();
                    localDevice.ConnectionStatusChanged += Dev_ConnectionStatusChanged;
                    dev = localDevice;
                    service = localService;
                    characteristic = localWriteCharacteristic;
                    characteristicNotify = localNotifyCharacteristic;
                    published = true;
                    return true;
                }
            }
            catch (OperationCanceledException) when (StopRequested)
            {
                return false;
            }
            catch (Exception ex)
            {
                Trace.WriteLine($"Exception: {ex.Message} {ex.StackTrace}");
                sendTroubleShoot($"Exception while connecting BLE: {ex.Message}");
                return false;
            }
            finally
            {
                if (!published)
                {
                    DisposeConnectionResources(localDevice, localService, localNotifyCharacteristic, detachDeviceEvent: true);
                }
            }
        }

        private void Dev_ConnectionStatusChanged(BluetoothLEDevice sender, object args)
        {
            BluetoothConnectionStatus? connectionStatus = null;
            State currentState;
            lock (connectionLock)
            {
                if (dev != null)
                {
                    connectionStatus = dev.ConnectionStatus;
                }
            }
            if (connectionStatus.HasValue)
            {
                sendTroubleShoot($"Device connection status changed: {connectionStatus.Value}");
            }
            lock (stateLock)
            {
                currentState = state;
            }
            if (!connectionStatus.HasValue && (currentState == State.Connected || currentState == State.Recording || currentState == State.Resetting))
            {
                Trace.WriteLine("Disconnect device event");
                sendTroubleShoot("Device connection status changed: dev disconnected");
                setStatusAuto(State.Reconnecting);
            }
            if (connectionStatus == BluetoothConnectionStatus.Disconnected &&
                currentState != State.Disconnected &&
                currentState != State.Stopped &&
                currentState != State.Faulted)
            {
                Trace.WriteLine("Disconnect device event");
                setStatusAuto(State.Reconnecting);
            }
        }

        private void ResetPacket()
        {
            lock (packetLock)
            {
                packet = new ObsidianSpectrumPacket();
            }
        }

        private void Characteristic_ValueChanged(GattCharacteristic sender, GattValueChangedEventArgs args)
        {
            try
            {
                byte[] buffer;
                using (DataReader reader = DataReader.FromBuffer(args.CharacteristicValue))
                {
                    buffer = new byte[reader.UnconsumedBufferLength];
                    reader.ReadBytes(buffer);
                }
                lock (packetLock)
                {
                    if (packet.BROKEN || packet.COMPLETE)
                    {
                        return;
                    }
                    if (packet.Counter + buffer.Length > packet.Buffer.Length)
                    {
                        // Only trip if we exceed the (generous) diagnostic buffer, not the
                        // expected payload — otherwise we could never observe the true size.
                        packet.BROKEN = true;
                        string overflowMessage = FormattableString.Invariant($"Obsidian: chunk overflow past diagnostic buffer {packet.Buffer.Length}, total would be {packet.Counter + buffer.Length}");
                        sendTroubleShoot(overflowMessage);
                        Trace.WriteLine(overflowMessage);
                        return;
                    }
                    packet.Append(buffer);

                    // Decode as soon as we have at least one full payload. Using >= (not ==)
                    // makes completion independent of exact chunk boundaries; extra trailing
                    // bytes past the payload are ignored by the decoder.
                    if (!packet.COMPLETE && packet.Counter >= SpectrumPayloadSize)
                    {
                        packet.Decode();
                    }
                }
            }
            catch (Exception ex)
            {
                lock (packetLock)
                {
                    packet.BROKEN = true;
                }
                sendTroubleShoot($"Drop packet because EXCEPTION: {ex.Message} at {ex.StackTrace}");
                Trace.WriteLine($"Drop packet because EXCEPTION: {ex.Message} at {ex.StackTrace}");
            }
        }

        private void WritePacket(byte[] packetBytes)
        {
            lock (connectionLock)
            {
                if (characteristic == null)
                {
                    throw new InvalidOperationException("Write characteristic is not available.");
                }

                IBuffer buffer;
                using (var writer = new DataWriter())
                {
                    writer.WriteBytes(packetBytes);
                    buffer = writer.DetachBuffer();
                }
                ThrowIfStopping();
                GattCommunicationStatus writeStatus = characteristic.WriteValueAsync(buffer).AsTask().GetAwaiter().GetResult();
                if (writeStatus != GattCommunicationStatus.Success)
                {
                    throw new InvalidOperationException($"BLE write failed with status {writeStatus}.");
                }
            }
        }

        private static bool CanWrite(GattCharacteristic gattCharacteristic)
        {
            return gattCharacteristic != null &&
                (gattCharacteristic.CharacteristicProperties.HasFlag(GattCharacteristicProperties.Write) ||
                 gattCharacteristic.CharacteristicProperties.HasFlag(GattCharacteristicProperties.WriteWithoutResponse));
        }

        private void RaisePortFailure()
        {
            if (PortFailure != null)
            {
                PortFailure(this, null);
            }
        }

        private void RaiseDataReady(ObsidianInDataReadyArgs args)
        {
            if (DataReady == null)
            {
                return;
            }

            foreach (EventHandler<ObsidianInDataReadyArgs> handler in DataReady.GetInvocationList())
            {
                try
                {
                    handler(this, args);
                }
                catch (Exception ex)
                {
                    Trace.WriteLine($"Obsidian DataReady handler exception: {ex.Message} {ex.StackTrace}");
                }
            }
        }

        // GATT objects can outlive the radio link. A late disconnect notification
        // must not turn a failed Clear into an ordinary automatic reconnect.
        private void FinishReset(Func<bool> connected)
        {
            bool online;
            try { online = connected(); }
            catch (Exception ex)
            {
                Trace.WriteLine("BLE connection status after Clear: " + ex.Message);
                online = false;
            }
            setStatusAuto(online ? State.Connected : State.Reconnecting);
        }

        private bool HasActiveConnection()
        {
            lock (connectionLock)
            {
                return dev != null && service != null && characteristic != null && characteristicNotify != null;
            }
        }

        private void DisposeConnectionResources(
            BluetoothLEDevice bluetoothLeDevice,
            GattDeviceService gattService,
            GattCharacteristic notifyCharacteristic,
            bool detachDeviceEvent)
        {
            if (notifyCharacteristic != null)
            {
                try
                {
                    notifyCharacteristic.ValueChanged -= Characteristic_ValueChanged;
                }
                catch (Exception)
                {
                }
            }
            if (gattService != null)
            {
                try
                {
                    gattService.Dispose();
                }
                catch (Exception)
                {
                }
            }
            if (bluetoothLeDevice != null)
            {
                if (detachDeviceEvent)
                {
                    try
                    {
                        bluetoothLeDevice.ConnectionStatusChanged -= Dev_ConnectionStatusChanged;
                    }
                    catch (Exception)
                    {
                    }
                }
                try
                {
                    bluetoothLeDevice.Dispose();
                }
                catch (Exception)
                {
                }
            }
        }

        public void run()
        {
            while (!StopRequested)
            {
                if (device_serial_changed)
                {
                    device_serial_changed = false;
                    setStatusAuto(State.Starting);
                }

                State currentState;
                lock (stateLock)
                {
                    currentState = state;
                }

                switch (currentState)
                {
                    case State.Stopped:
                    case State.Disconnected:
                        Thread.Sleep(500);
                        break;

                    case State.Starting:
                    case State.Connecting:
                    case State.Reconnecting:
                        try
                        {
                            if (addressble != null)
                            {
                                // Wake-before-connect: the discoveryThread runs a one-shot active
                                // scan that makes the peripheral known to the Windows BT stack.
                                // Without waiting for it, the first ConnectBLE races ahead and
                                // FromBluetoothAddressAsync returns null (device not yet seen
                                // advertising), burning attempt #1. Join that initial scan once
                                // before the first attempt so attempt #1 lands on an awake device.
                                if (!initialDiscoveryJoined)
                                {
                                    initialDiscoveryJoined = true;
                                    Thread discovery = discoveryThread;
                                    if (discovery != null && discovery.IsAlive && !ReferenceEquals(discovery, Thread.CurrentThread))
                                    {
                                        sendTroubleShoot("Waiting for initial discovery scan to finish before first connect...");
                                        discovery.Join(7000);
                                        if (StopRequested)
                                        {
                                            break;
                                        }
                                        sendTroubleShoot("Initial discovery scan done; proceeding to first connect.");
                                    }
                                }
                                sendTroubleShoot(FormattableString.Invariant($"Connect cycle: entryState={GetStateString(currentState)}, attempt={(trshoot ? trshootCount + 1 : 0)}"));
                                if (StopRequested || (currentState != State.Reconnecting && !setStatusAuto(State.Connecting)))
                                {
                                    break;
                                }
                                DisconnectBLE();
                                if (StopRequested)
                                {
                                    break;
                                }
                                bool connected = ConnectBLE(addressble);
                                if (StopRequested)
                                {
                                    if (connected)
                                    {
                                        DisconnectBLE();
                                    }
                                    break;
                                }
                                if (connected)
                                {
                                    if (trshoot)
                                    {
                                        trshootCount = 0;
                                    }
                                    if (!setStatusAuto(State.Connected))
                                    {
                                        // `AMBER164` (а): Stop пришёл, пока шло подключение, и его
                                        // `DisconnectBLE` отработал ДО того, как связь поднялась.
                                        // Остановленный прибор связь не держит — снять её здесь.
                                        DisconnectBLE();
                                        break;
                                    }
                                    ResetPacket();
                                    break;
                                }
                                if (trshoot)
                                {
                                    trshootCount++;
                                    if (trshootCount == 3)
                                    {
                                        sendTroubleShoot("Error! 3 attempts was made to connect device, no success connection.");
                                        sendTroubleShoot("QUIT");
                                        setStatusAuto(State.Faulted);
                                        Thread.Sleep(500);
                                        thread_alive = false;
                                        break;
                                    }
                                }
                                if (setStatusAuto(State.Reconnecting))
                                {
                                    doDiscovery();
                                }
                            }
                            else
                            {
                                if (trshoot)
                                {
                                    sendTroubleShoot("QUIT");
                                }
                                setStatusAuto(State.Faulted);
                                Thread.Sleep(500);
                                thread_alive = false;
                            }
                        }
                        catch (Exception ex)
                        {
                            Trace.WriteLine($"Exception: {ex.Message} {ex.StackTrace}");
                            DisconnectBLE();
                            Thread.Sleep(500);
                        }
                        break;

                    case State.Resetting:
                        try
                        {
                            if (StopRequested)
                            {
                                break;
                            }
                            if (!HasActiveConnection())
                            {
                                setStatusAuto(State.Reconnecting);
                                break;
                            }
                            ResetPacket();
                            sendTroubleShoot("Send reset spectrum command");
                            WritePacket(OBS_RESET_SPECTRUM);
                            Thread.Sleep(500);
                            FinishReset(() =>
                            {
                                lock (connectionLock)
                                    return HasActiveConnection() && dev.ConnectionStatus == BluetoothConnectionStatus.Connected;
                            });
                        }
                        catch (OperationCanceledException) when (StopRequested)
                        {
                        }
                        catch (Exception ex)
                        {
                            Trace.WriteLine($"Exception: {ex.Message} {ex.StackTrace}");
                            sendTroubleShoot($"Reset command failed: {ex.Message}");
                            setStatusAuto(State.Reconnecting);
                        }
                        break;

                    case State.Connected:
                    case State.Recording:
                        try
                        {
                            if (StopRequested)
                            {
                                break;
                            }
                            if (!HasActiveConnection())
                            {
                                setStatusAuto(State.Reconnecting);
                                break;
                            }
                            ResetPacket();
                            sendTroubleShoot("Send get Spectrum command");
                            WritePacket(OBS_GET_SPECTRUM);
                            int counter = 0;
                            while (true)
                            {
                                bool complete;
                                bool broken;
                                lock (packetLock)
                                {
                                    complete = packet.COMPLETE;
                                    broken = packet.BROKEN;
                                }
                                State pollingState;
                                lock (stateLock)
                                {
                                    pollingState = state;
                                }
                                if (complete || broken || StopRequested || (pollingState != State.Connected && pollingState != State.Recording))
                                {
                                    break;
                                }
                                Thread.Sleep(200);
                                counter++;
                                if (counter >= 38)
                                {
                                    lock (packetLock)
                                    {
                                        packet.BROKEN = true;
                                        sendTroubleShoot(FormattableString.Invariant($"Spectrum receive timeout. total={packet.Counter}"));
                                    }
                                    setStatusAuto(State.Reconnecting);
                                }
                            }
                            if (StopRequested)
                            {
                                break;
                            }
                            int[] spectrum = null;
                            int elapsedTime = 0;
                            DateTime received = DateTime.MinValue;
                            lock (packetLock)
                            {
                                // ⛔ П305 (14.10.2026): момент прихода — ДО чтения состояния;
                                //    разбор у близнеца, `RadiaCodeIn.run`.
                                received = DateTime.Now;
                                State readyState;
                                lock (stateLock)
                                {
                                    readyState = state;
                                }
                                if (packet.BROKEN && (readyState == State.Connected || readyState == State.Recording))
                                {
                                    setFailure(BecquerelMonitor.Properties.Resources.ERRBleSnapshot);
                                }
                                if (packet.BROKEN || (readyState != State.Connected && readyState != State.Recording) || packet.SPECTRUM == null)
                                {
                                    break;
                                }
                                spectrum = packet.SPECTRUM.ToArray();
                                elapsedTime = packet.TIME_S;
                                sendTroubleShoot(FormattableString.Invariant($"Packet received. total={packet.Counter}, extra={packet.ExtraBytesCount}, trailer={packet.TrailerValue}"));
                            }
                            // Данные снова идут — прежняя причина отказа снята.
                            clearFailure();
                            sendTroubleShoot(FormattableString.Invariant($"Spectrum real time: {elapsedTime}"));
                            spectrum.CopyTo(hystogram_buffered, 0);
                            long sum = hystogram_buffered.Sum(i => (long)i);
                            if (elapsedTime != 0)
                            {
                                lock (connectionLock)
                                {
                                    cps = sum / (double)elapsedTime;
                                }
                            }
                            sendTroubleShoot(FormattableString.Invariant($"Spectrum cps: {cps}"));
                            sendTroubleShoot(FormattableString.Invariant($"Spectrum total counts: {sum}"));
                            if (currentState != State.Recording)
                            {
                                setStatusAuto(State.Recording);
                            }
                            if (trshoot)
                            {
                                sendTroubleShoot("QUIT");
                                Thread.Sleep(500);
                                thread_alive = false;
                                break;
                            }
                            RaiseDataReady(new ObsidianInDataReadyArgs(hystogram_buffered, elapsedTime, sum, received));
                        }
                        catch (OperationCanceledException) when (StopRequested)
                        {
                        }
                        catch (Exception ex)
                        {
                            Trace.WriteLine($"Spectrum polling exception: {ex.Message} {ex.StackTrace}");
                            sendTroubleShoot($"Spectrum polling exception: {ex.Message}");
                            // ⛔ `A15`. Прибор перестал отдавать спектр ПОСРЕДИ
                            //    измерения. Читатель — строка состояния
                            //    (`MainForm.DeviceFailureTail`); окно поднимать
                            //    здесь нельзя, это путь измерения (`S100`).
                            setFailure(ex.Message);
                            setStatusAuto(State.Reconnecting);
                        }
                        break;

                    case State.Faulted:
                        Thread.Sleep(500);
                        break;
                }
            }
            Trace.WriteLine("ObsidianIn thread stopped " + guid);
            sendTroubleShoot($"ObsidianIn thread stopped {guid}");
        }

        public void Dispose()
        {
            if (readerThread != null)
            {
                Trace.WriteLine("ObsidianIn thread termination request");
                thread_alive = false;
                setStatus(State.Stopped);
                Trace.WriteLine("Try to disconnect..");
                DisconnectBLE();
                if (readerThread.IsAlive)
                {
                    readerThread.Join(5000);
                }
                if (discoveryThread != null && discoveryThread.IsAlive)
                {
                    discoveryThread.Join(5000);
                }
            }
        }

        // The form calls this on a worker and owns the GUID lease until it returns.
        internal void StopAndWaitForTroubleshoot()
        {
            thread_alive = false;
            try
            {
                setStatus(State.Stopped);
            }
            finally
            {
                // A WinRT call already in progress can outlast a timed Join.
                readerThread?.Join();
                discoveryThread?.Join();
                DisconnectBLE();
            }
        }

        private void DisconnectBLE()
        {
            try
            {
                // Diagnostics (troubleshoot form): the reader thread always calls DisconnectBLE before
                // each ConnectBLE, so on the very first Start this "reset" tears down nothing. Report
                // whether an actual connection existed and its last status, so a real drop is told
                // apart from the routine pre-connect cleanup.
                if (trshoot)
                {
                    bool hadDevice, hadService, hadWrite, hadNotify;
                    string connStatus = "n/a";
                    State reasonState;
                    lock (connectionLock)
                    {
                        hadDevice = dev != null;
                        hadService = service != null;
                        hadWrite = characteristic != null;
                        hadNotify = characteristicNotify != null;
                        if (dev != null)
                        {
                            try { connStatus = dev.ConnectionStatus.ToString(); } catch (Exception) { connStatus = "unavailable"; }
                        }
                    }
                    lock (stateLock)
                    {
                        reasonState = state;
                    }
                    if (hadDevice)
                    {
                        sendTroubleShoot($"Disconnect BLE service: tearing down existing connection (state={GetStateString(reasonState)}, connStatus={connStatus}, service={hadService}, write={hadWrite}, notify={hadNotify})");
                    }
                    else
                    {
                        sendTroubleShoot($"Disconnect BLE service: no active connection (routine cleanup before connect, state={GetStateString(reasonState)})");
                    }
                }
                else
                {
                    sendTroubleShoot("Disconnect BLE service");
                }
                Trace.WriteLine("Disconnect BLE service");
            }
            catch (Exception)
            {
                // A failed log or notification must not prevent disconnecting.
            }

            BluetoothLEDevice deviceToDispose = null;
            GattDeviceService serviceToDispose = null;
            GattCharacteristic notifyToDetach = null;
            try
            {
                lock (connectionLock)
                {
                    notifyToDetach = characteristicNotify;
                    characteristicNotify = null;
                    characteristic = null;
                    serviceToDispose = service;
                    service = null;
                    deviceToDispose = dev;
                    dev = null;
                    cps = 0.0;
                }
                DisposeConnectionResources(deviceToDispose, serviceToDispose, notifyToDetach, detachDeviceEvent: true);
            }
            catch (Exception ex)
            {
                Trace.WriteLine($"Exception during disconnect: {ex.Message} {ex.StackTrace}");
            }
        }

        private class ObsidianSpectrumPacket
        {
            public byte[] Buffer = new byte[SpectrumDiagnosticBufferSize];
            public int Counter;
            public bool COMPLETE;
            public bool BROKEN;
            public int[] SPECTRUM;
            public int TIME_S;

            public int ExtraBytesCount
            {
                get { return Math.Max(0, Counter - SpectrumPayloadSize); }
            }

            public int TrailerValue
            {
                get
                {
                    if (Counter < SpectrumPacketSize || SpectrumPayloadSize + 2 > Buffer.Length)
                    {
                        return -1;
                    }

                    return BitConverter.ToUInt16(Buffer, SpectrumPayloadSize);
                }
            }

            public void Append(byte[] chunk)
            {
                Array.Copy(chunk, 0, Buffer, Counter, chunk.Length);
                Counter += chunk.Length;
            }

            public void Decode()
            {
                if (Counter < SpectrumPayloadSize)
                    throw new System.IO.InvalidDataException("Obsidian spectrum is incomplete.");
                int[] decoded = new int[SpectrumChannels];
                for (int i = 0; i < SpectrumChannels; i++)
                {
                    uint value = BitConverter.ToUInt32(Buffer, i * SpectrumBytesPerChannel);
                    if (value > int.MaxValue)
                        throw new System.IO.InvalidDataException("Obsidian channel count exceeds the document range.");
                    decoded[i] = (int)value;
                }
                // 32-bit accumulation time, immediately after the 4096 bytes of channel data.
                uint seconds = BitConverter.ToUInt32(Buffer, SpectrumChannels * SpectrumBytesPerChannel);
                if (seconds > int.MaxValue)
                    throw new System.IO.InvalidDataException("Obsidian elapsed time exceeds the document range.");
                TIME_S = (int)seconds;
                SPECTRUM = decoded;
                // TEMP diagnostics: dump the packet tail (last channels + time region) and the
                // real received size, to pin the exact time-field layout for long measurements.
                int dumpFrom = SpectrumChannels * SpectrumBytesPerChannel - 8;
                int dumpLen = Math.Min(Counter, Buffer.Length) - dumpFrom;
                if (dumpFrom >= 0 && dumpLen > 0)
                {
                    Trace.WriteLine(FormattableString.Invariant($"Obsidian spectrum tail: counter={Counter}, TIME_S={TIME_S}, bytes[{dumpFrom}..]={BitConverter.ToString(Buffer, dumpFrom, dumpLen)}"));
                }
                COMPLETE = true;
            }
        }
    }

    public class ObsidianInDataReadyArgs : EventArgs
    {
        private readonly int[] hystogram;
        private readonly int elapsed_time;
        private readonly long sum;

        public int[] Hystogram
        {
            get { return hystogram; }
        }

        public long SUM
        {
            get { return sum; }
        }

        public int ElapsedTime
        {
            get { return elapsed_time; }
        }

        /// <summary>
        /// П305 (14.10.2026): когда пакет пришёл — по часам ПК; разбор у близнеца,
        /// <c>RadiaCodeInDataReadyArgs.Received</c>.
        /// </summary>
        public DateTime Received
        {
            get { return received; }
        }

        private readonly DateTime received;

        public ObsidianInDataReadyArgs(int[] hyst, int elapsedTime, long sum)
            : this(hyst, elapsedTime, sum, DateTime.Now)
        {
        }

        public ObsidianInDataReadyArgs(int[] hyst, int elapsedTime, long sum, DateTime received)
        {
            hystogram = new int[hyst.Length];
            hyst.CopyTo(hystogram, 0);
            elapsed_time = elapsedTime;
            this.sum = sum;
            this.received = received;
        }
    }

    public class ObsidianTroubleShootArgs : EventArgs
    {
        private readonly string text;

        public string Text
        {
            get { return text; }
        }

        public ObsidianTroubleShootArgs(string text)
        {
            this.text = text;
        }
    }

    public class ObsidianStatusArgs : EventArgs
    {
        private readonly string status;

        public string Status
        {
            get { return status; }
        }

        internal int? StatusVersion { get; set; }

        public ObsidianStatusArgs(string status)
        {
            this.status = status;
        }
    }

    public class ObsidianCalibrationIO : IDisposable
    {
        private const string OBS_SETTINGS_SERVICE = "fe641600-00b0-4240-ba50-05ca45bf8aaa";
        private const string OBS_CALIBRATION_A0 = "fe641621-00b0-4240-ba50-05ca45bf8aaa";
        private const string OBS_CALIBRATION_A1 = "fe641622-00b0-4240-ba50-05ca45bf8aaa";
        private const string OBS_CALIBRATION_A2 = "fe641623-00b0-4240-ba50-05ca45bf8aaa";

        /// <summary>
        /// Почему сорвалась последняя попытка; пустая строка — не срывалась.
        /// </summary>
        /// <remarks>
        /// ⛔ `A20`. Прежде <see cref="Connect"/> и
        /// <see cref="WriteCalibration"/> отдавали голое <c>false</c> в пяти
        /// местах — без причины и БЕЗ `Trace` вовсе, то есть даже в журнал
        /// (`A15`) не попадало ничего. Окно записи коэффициентов показывало
        /// `ERRUploadCoefficientsToDevice` без единого слова о том, что
        /// случилось, и человеку оставалось гадать: не тот адрес, прибор не
        /// на связи, прибор без нужной службы или он отверг запись.
        ///
        /// Починить это приёмом `A15` было НЕЛЬЗЯ: там доставляли уже
        /// имеющуюся причину, а здесь её не было в природе.
        /// </remarks>
        public string LastFailure { get; private set; }

        private BluetoothLEDevice device;
        private GattDeviceService settingsService;
        private GattCharacteristic a0Characteristic;
        private GattCharacteristic a1Characteristic;
        private GattCharacteristic a2Characteristic;

        public bool Connect(string addressBle)
        {
            this.LastFailure = "";
            if (string.IsNullOrWhiteSpace(addressBle))
            {
                this.LastFailure = BecquerelMonitor.Properties.Resources.ERRObsCalNoAddress;
                return false;
            }

            EnsureBluetoothEnabled();

            device = BluetoothLEDevice.FromBluetoothAddressAsync(Convert.ToUInt64(addressBle, CultureInfo.InvariantCulture)).AsTask().GetAwaiter().GetResult();
            if (device == null)
            {
                this.LastFailure = BecquerelMonitor.Properties.Resources.ERRObsCalNoDevice;
                return false;
            }

            GattDeviceServicesResult serviceResult =
                device.GetGattServicesForUuidAsync(Guid.Parse(OBS_SETTINGS_SERVICE)).AsTask().GetAwaiter().GetResult();
            if (serviceResult == null || serviceResult.Status != GattCommunicationStatus.Success || serviceResult.Services.Count == 0)
            {
                this.LastFailure = BecquerelMonitor.Properties.Resources.ERRObsCalNoService;
                return false;
            }

            settingsService = serviceResult.Services[0];
            a0Characteristic = GetCharacteristic(OBS_CALIBRATION_A0);
            a1Characteristic = GetCharacteristic(OBS_CALIBRATION_A1);
            a2Characteristic = GetCharacteristic(OBS_CALIBRATION_A2);

            if (a0Characteristic == null || a1Characteristic == null || a2Characteristic == null)
            {
                this.LastFailure = BecquerelMonitor.Properties.Resources.ERRObsCalNoCharacteristics;
                return false;
            }
            return true;
        }

        public PolynomialEnergyCalibration ReadCalibration()
        {
            this.LastFailure = "";
            if (a0Characteristic == null || a1Characteristic == null || a2Characteristic == null)
            {
                this.LastFailure = BecquerelMonitor.Properties.Resources.ERRObsCalNoCharacteristics;
                return null;
            }

            if (!TryReadFloat(a0Characteristic, out float a0)
                || !TryReadFloat(a1Characteristic, out float a1)
                || !TryReadFloat(a2Characteristic, out float a2))
            {
                return null;
            }

            return new PolynomialEnergyCalibration
            {
                PolynomialOrder = 2,
                Coefficients = new double[] { a0, a1, a2 }
            };
        }

        public bool WriteCalibration(PolynomialEnergyCalibration calibration)
        {
            this.LastFailure = "";
            if (calibration == null || calibration.Coefficients == null || calibration.PolynomialOrder < 2 || calibration.Coefficients.Length < 3)
            {
                this.LastFailure = BecquerelMonitor.Properties.Resources.ERRObsCalBadCalibration;
                return false;
            }

            if (a0Characteristic == null || a1Characteristic == null || a2Characteristic == null)
            {
                this.LastFailure = BecquerelMonitor.Properties.Resources.ERRObsCalNoCharacteristics;
                return false;
            }

            // Порядок сохранён: при отказе на первом коэффициенте остальные
            // не пишутся, как и было. Изменилось одно — причина называется.
            return WriteFloat(a0Characteristic, (float)calibration.Coefficients[0])
                && WriteFloat(a1Characteristic, (float)calibration.Coefficients[1])
                && WriteFloat(a2Characteristic, (float)calibration.Coefficients[2]);
        }

        private static void EnsureBluetoothEnabled()
        {
            RadioAccessStatus access = Radio.RequestAccessAsync().AsTask().GetAwaiter().GetResult();
            if (access != RadioAccessStatus.Allowed)
            {
                throw new InvalidOperationException(BecquerelMonitor.Properties.Resources.ERRBTNotAllowed);
            }

            BluetoothAdapter adapter = BluetoothAdapter.GetDefaultAsync().AsTask().GetAwaiter().GetResult();
            if (adapter == null)
            {
                throw new InvalidOperationException(BecquerelMonitor.Properties.Resources.ERRBTNoAdapter);
            }

            Radio radio = adapter.GetRadioAsync().AsTask().GetAwaiter().GetResult();
            if (radio != null && radio.State != RadioState.On)
            {
                radio.SetStateAsync(RadioState.On).AsTask().GetAwaiter().GetResult();
            }
        }

        private GattCharacteristic GetCharacteristic(string uuid)
        {
            GattCharacteristicsResult result =
                settingsService.GetCharacteristicsForUuidAsync(Guid.Parse(uuid)).AsTask().GetAwaiter().GetResult();
            if (result == null || result.Status != GattCommunicationStatus.Success || result.Characteristics.Count == 0)
            {
                return null;
            }

            return result.Characteristics[0];
        }

        private bool TryReadFloat(GattCharacteristic characteristic, out float value)
        {
            value = 0;
            GattReadResult result;
            try
            {
                result = characteristic.ReadValueAsync(BluetoothCacheMode.Uncached).AsTask().GetAwaiter().GetResult();
            }
            catch (Exception ex) when (ex is COMException || ex is UnauthorizedAccessException
                || ex is OperationCanceledException || ex is ObjectDisposedException)
            {
                this.LastFailure = string.Format(CultureInfo.InvariantCulture,
                    BecquerelMonitor.Properties.Resources.ResourceManager.GetString("ObsCalReadTransportError"), ex.HResult);
                return false;
            }
            if (result == null || result.Status != GattCommunicationStatus.Success)
            {
                this.LastFailure = string.Format(BecquerelMonitor.Properties.Resources.ResourceManager.GetString("ObsCalReadRejected"),
                    result?.Status.ToString() ?? BecquerelMonitor.Properties.Resources.ErrorDialogTitle);
                return false;
            }

            if (result.Value == null || result.Value.Length < sizeof(float))
            {
                this.LastFailure = BecquerelMonitor.Properties.Resources.ResourceManager.GetString("ObsCalReadTooShort");
                return false;
            }

            using (DataReader reader = DataReader.FromBuffer(result.Value))
            {
                byte[] data = new byte[sizeof(float)];
                reader.ReadBytes(data);
                value = BitConverter.ToSingle(data, 0);
                return true;
            }
        }

        /// <summary>
        /// Записать один коэффициент. ⚠ Метод перестал быть статическим
        /// нарочно: причина отказа кладётся в <see cref="LastFailure"/>
        /// экземпляра (`A20`), а статическому положить её некуда.
        /// </summary>
        private bool WriteFloat(GattCharacteristic characteristic, float value)
        {
            IBuffer buffer;
            using (var writer = new DataWriter())
            {
                writer.WriteBytes(BitConverter.GetBytes(value));
                buffer = writer.DetachBuffer();
            }
            GattCommunicationStatus status = characteristic.WriteValueAsync(buffer).AsTask().GetAwaiter().GetResult();
            if (status != GattCommunicationStatus.Success)
            {
                this.LastFailure = string.Format(BecquerelMonitor.Properties.Resources.ERRObsCalWriteRejected, status);
                return false;
            }
            return true;
        }

        public void Dispose()
        {
            if (settingsService != null)
            {
                settingsService.Dispose();
                settingsService = null;
            }

            if (device != null)
            {
                device.Dispose();
                device = null;
            }
        }
    }
}
