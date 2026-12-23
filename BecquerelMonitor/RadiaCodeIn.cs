using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Forms;
using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.GenericAttributeProfile;
using Windows.Storage.Streams;
using System.Threading.Tasks;
using Windows.Devices.Radios;
using Windows.Devices.Bluetooth.Advertisement;

namespace BecquerelMonitor
{
    public class RadiaCodeIn : IDisposable
    {
        private Thread readerThread, discoveryThread;
        private volatile bool thread_alive = true;
        private RadiaCodeIn retiringInstance;
        private int disconnectRequested;
        private int disconnectCompleted;
        private int shutdownRequested;
        private int runVersion;
        private int statusVersion;

        internal int RunVersion => Volatile.Read(ref this.runVersion);
        internal int StatusVersion => Volatile.Read(ref this.statusVersion);

        private bool HasPendingDisconnect =>
            Volatile.Read(ref disconnectRequested) != Volatile.Read(ref disconnectCompleted);
        private readonly CancellationToken troubleshootCancellation;
        private bool StopRequested => !thread_alive || troubleshootCancellation.IsCancellationRequested;
        private readonly int[] hystogram_buffered = new int[1024];
        private readonly object connectionLock = new object();
        private readonly object packetLock = new object();
        private readonly object stateLock = new object();
        private enum State { Starting, Connecting, Connected, Recording, Reconnecting, Disconnected, Resetting, Calibration, CalibrationDone, CalibrationFail, Faulted, Stopped };
        private State state = State.Disconnected;
        private double cps;
        private String deviceserial, addressble;
        private string guid;
        private volatile bool device_serial_changed;
        //protocol
        private const string RC_BLE_Service = "e63215e5-7003-49d8-96b0-b024798fb901";
        private const string RC_BLE_Characteristic = "e63215e6-7003-49d8-96b0-b024798fb901";
        private const string RC_BLE_Notify = "e63215e7-7003-49d8-96b0-b024798fb901";
        private const string RC_SET_EXCHANGE = "\x08\x00\x00\x00\x07\x00\x00\x80\x01\xff\x12\xff";
        private const string RC_GET_SPECTRUM = "\x08\x00\x00\x00&\x08\x00\x80\x00\x02\x00\x00";
        private const string RC_RESET_SPECTRUM = "\x0c\x00\x00\x00'\x08\x00\x82\x00\x02\x00\x00\x00\x00\x00\x00";
        private const string RC_VS_ENERGY_CALIB = "\x18\x00\x00\x00'\x08\x00\x83\x02\x02\x00\x00\x0c\x00\x00\x00";
        BluetoothLEDevice dev = null;
        GattDeviceService service = null;
        GattCharacteristic characteristic;
        private volatile GattCharacteristic characteristicNotify;
        RCSpectrum packet = new RCSpectrum();
        private BluetoothLEAdvertisementWatcher watcher;
        private readonly object watcherLock = new object();

        public event EventHandler<RadiaCodeInDataReadyArgs> DataReady;
        public event EventHandler<EventArgs> PortFailure;
        public event EventHandler<RadiaCodeStatusArgs> Status;
        public event EventHandler<RadiaCodeTroubleShootArgs> TroubleShoot;
        private static readonly object instancesLock = new object();
        private static List<RadiaCodeIn> instances = new List<RadiaCodeIn>();
        private bool trshoot = false;
        // Troubleshoot-only: track whether the target device is actually advertising during the
        // discovery window (helps tell "device out of range / silent" apart from "GATT failed").
        private volatile int discoveryAdvCount = 0;
        private volatile short discoveryLastRssi = 0;
        // One-shot guard: the reader thread waits for the initial discovery scan to finish before
        // its very first connect attempt (wake-before-connect), so attempt #1 no longer races.
        private volatile bool initialDiscoveryJoined = false;
        private CalibrationRequest calibrationRequest;
        private volatile bool calibration_sent;
        // The calibration worker may restore this state only while its operation is pending.
        // State and permission to resume are protected by stateLock.
        private State? calibrationResumeState;
        private sealed class CalibrationRequest
        {
            internal readonly ulong Address;
            internal readonly PolynomialEnergyCalibration Coefficients;

            internal CalibrationRequest(ulong address, PolynomialEnergyCalibration coefficients)
            {
                Address = address;
                Coefficients = coefficients;
            }
        }

        // The packet cache is tagged with the physical source, including after Stop.
        private ulong notifyAddress;
        private ulong cachedCalibrationAddress;
        float A0, A1, A2;

        public static void cleanUp(string guid)
        {
            RadiaCodeIn current;
            lock (instancesLock)
            {
                current = instances.Find(instance => instance != null && instance.GUID == guid);
            }
            current?.RequestShutdown();
        }

        private static RadiaCodeIn RemoveInstance(string guid)
        {
            lock (instancesLock)
            {
                foreach (RadiaCodeIn instance in instances.ToArray())
                {
                    if (instance != null && instance.GUID.Equals(guid))
                    {
                        instances.Remove(instance);
                        return instance;
                    }
                }
                return null;
            }
        }

        private void sendTroubleShoot(string text)
        {
            if (trshoot)
            {
                try
                {
                    TroubleShoot?.Invoke(this, new RadiaCodeTroubleShootArgs(text));
                }
                catch (Exception ex)
                {
                    AppLog.TryTraceError("RadiaCode diagnostics", ex);
                }
            }
        }
        // ⛔ `A15`, разряд 1. Последний отказ прибора — то, ЧЕМ он объясняет
        //    отсутствие данных. До этой правки причина уходила только в
        //    `Trace.WriteLine` и в `sendTroubleShoot`, а последний молчит без
        //    флага `trshoot` И без подписчика (подписчики — только окна
        //    настройки прибора, отписывающиеся сразу по окончании разбора,
        //    `RadiaCodeDeviceForm.cs:279`). При закрытой настройке отказ не
        //    доходил никуда.
        //
        //    Читателей у поля два, и оба живые: строка состояния
        //    (`MainForm.DeviceFailureTail`) в пути измерения — окно там
        //    поднимать нельзя (закрытая `S100`), — и окно записи коэффициентов
        //    (`DeviceConfigForm` через `CalibrationFailureText`), которое
        //    прежде показывало «Ошибка записи коэффициентов» с ПУСТОЙ причиной.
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
        /// когда его нет, и поднимает ему потоки BLE. Читатель у этого метода —
        /// таймер отрисовки, зовущий его каждые 200 мс.
        /// </summary>
        public static string GetFailure(string guid)
        {
            if (string.IsNullOrEmpty(guid))
            {
                return "";
            }
            lock (instancesLock)
            {
                foreach (RadiaCodeIn s in instances)
                {
                    if (s != null && guid.Equals(s.GUID))
                    {
                        return s.LastFailure;
                    }
                }
            }
            return "";
        }

        /// <summary>
        /// Текст отказа записи коэффициентов в прибор — С ПРИЧИНОЙ.
        ///
        /// ⛔ `A15`, разряд 1, место <c>RadiaCodeIn.cs</c> «Calibration write
        /// exception». ⚠ Посылка строки была НЕ ВПОЛНЕ верна и поправлена
        /// чтением: человек НЕ думает, что калибровка записана, — окно записи
        /// ждёт состояния «Calibration done» десять секунд, не дожидается (в
        /// отказе состояние уходит в <c>Reconnecting</c>) и показывает
        /// «Ошибка записи коэффициентов». Беда в другом: ПРИЧИНЫ в этом окне
        /// не было ВОВСЕ — в ветви RadiaCode переменная <c>status_msg</c>
        /// заводилась пустой и не заполнялась ничем, то есть к сообщению
        /// приклеивалась пустая строка.
        ///
        /// ⚠ Причина берётся у самого прибора (<see cref="LastFailure"/>), и
        /// она не может быть чужой: <see cref="sendCommand"/> на команде
        /// «Calibration» стирает прежнюю, а ставит новую только этот отказ.
        ///
        /// ⚠ Метод статический и живёт здесь, у владельца отказа, НАРОЧНО: так
        /// его берёт проба приёмки, не поднимая окна настройки прибора.
        /// </summary>
        internal static string CalibrationFailureText(RadiaCodeIn device)
        {
            string head = BecquerelMonitor.Properties.Resources.ERRUploadCoefficientsToDevice;
            string reason = device == null ? "" : device.LastFailure;
            if (string.IsNullOrEmpty(reason))
            {
                return head;
            }
            return head + Environment.NewLine + reason;
        }

        /// <summary>
        /// Захватить прибор под разбор («Troubleshoot») — и ОТКАЗАТЬ, если он
        /// ЗАНЯТ измерением.
        ///
        /// ⛔ `A17`. Кнопка разбора обходила живые экземпляры и на совпадении
        /// `guid` звала <see cref="cleanUp"/>, не спрашивая никого: тот вынимает
        /// экземпляр из списка и делает `Dispose`. Путь измерения держит прибор
        /// НЕ ссылкой, а достаёт заново по `guid`
        /// (<c>RadiaCodeDeviceController</c>), поэтому после разбора он молча
        /// получал СВЕЖИЙ, ещё не подключённый экземпляр, а поток чтения
        /// прежнего был уже убит. Того же рода, что закрытая `S100`: набор идёт,
        /// счётчик тикает, данных нет.
        ///
        /// ⚠ Занятость берётся не выдуманная: `MeasurementController` ведёт
        /// ИСКЛЮЧИТЕЛЬНУЮ аренду прибора по `guid` конфигурации
        /// (<c>deviceLeases</c>), заводимую на старте измерения и снимаемую на
        /// остановке. Это ровно тот признак, которого не хватало.
        ///
        /// Аренда остаётся у формы до окончания диагностики и выхода потоков.
        /// </summary>
        internal static bool TryClaimForTroubleshoot(string guid, string deviceName, out string refusal, out RadiaCodeIn previous)
        {
            refusal = null;
            previous = null;
            if (!MeasurementController.TryAcquireTroubleshootLease(guid, out bool diagnosticsAlreadyRunning))
            {
                string message = diagnosticsAlreadyRunning
                    ? BecquerelMonitor.Properties.Resources.ERRRadiaCodeOperationBusy
                    : BecquerelMonitor.Properties.Resources.ERRTroubleshootDeviceBusy;
                refusal = string.Format(message, string.IsNullOrEmpty(deviceName) ? guid : deviceName);
                return false;
            }
            try
            {
                previous = RemoveInstance(guid);
                if (previous != null)
                {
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
        /// <summary>
        /// Переход по КОМАНДЕ (человек, контроллер, <see cref="Dispose"/>) —
        /// безусловный.
        /// </summary>
        private void setStatus(State state)
        {
            applyStatus(state, false);
        }

        /// <summary>
        /// ⛔ `AMBER164`, 05.10.2026. Переход, который делает САМ экземпляр —
        /// поток чтения или событие BLE, — а не команда. Из
        /// <see cref="State.Stopped"/> он НЕ выводит: остановленный прибор
        /// возвращается в набор только командой «Start» (или «Calibration»).
        ///
        /// Прежде поток чтения ставил новое состояние, не глядя на текущее: Stop,
        /// нажатый во время <see cref="ConnectBLE"/> или паузы сброса, затирался
        /// следующим же <c>Connected</c>/<c>Reconnecting</c>, опрос доходил до
        /// <c>Recording</c>, а контроллер по этому статусу включал
        /// <c>Recording = true</c> документу без нажатия Start — остановленный
        /// (возможно, уже сохранённый) спектр переписывался накопителем прибора.
        /// Проверка и запись — под одним <c>stateLock</c>, иначе Stop успевал
        /// бы встать между ними.
        ///
        /// Возвращает false, если переход отвергнут (состояние осталось Stopped).
        /// </summary>
        private bool setStatusAuto(State state)
        {
            return applyStatus(state, true);
        }

        private bool resetInterrupted;
        private bool applyStatus(State state, bool keepStopped)
        {
            RadiaCodeStatusArgs change = null;
            State prevState;
            lock (stateLock)
            {
                prevState = this.state;
                // Never replay a destructive command after losing its connection.
                // A late completion of the reset must not restart polling either.
                if (keepStopped && prevState == State.Faulted && resetInterrupted) return false;
                if (keepStopped && prevState == State.Resetting && state == State.Recording) return false;
                if (!keepStopped) resetInterrupted = false;
                if (keepStopped && prevState == State.Resetting && state == State.Reconnecting)
                {
                    resetInterrupted = true;
                    setFailure(Properties.Resources.ERRBleClearInterrupted);
                    state = State.Faulted;
                }
                if (!keepStopped || (prevState != State.Stopped && !HasPendingDisconnect))
                {
                    if (!keepStopped && (state == State.Starting || state == State.Stopped))
                    {
                        Interlocked.Increment(ref runVersion);
                    }
                    if (!keepStopped && state == State.Stopped)
                    {
                        // Stop invalidates the worker's later Continue, even after a new Start.
                        Interlocked.Increment(ref disconnectRequested);
                        calibrationResumeState = null;
                        Volatile.Write(ref calibrationRequest, null);
                        calibration_sent = false;
                    }
                    change = SetStateLocked(state);
                }
            }
            if (change == null)
            {
                sendTroubleShoot($"State: {GetStateString(prevState)} -> {GetStateString(state)} refused during stop or disconnect");
                return false;
            }
            NotifyStateChange(prevState, state, change);
            return true;
        }

        private RadiaCodeStatusArgs SetStateLocked(State state)
        {
            this.state = state;
            int revision = Interlocked.Increment(ref statusVersion);
            return new RadiaCodeStatusArgs(GetStateString(state), runVersion, revision);
        }

        private void NotifyStateChange(State previous, State current, RadiaCodeStatusArgs change)
        {
            // Diagnostics only (troubleshoot form): make the state machine's path visible so the
            // disconnect -> connect -> reconnect cycle behind a failed first attempt is readable.
            if (previous != current)
            {
                sendTroubleShoot($"State: {GetStateString(previous)} -> {change.Status}");
            }
            Status?.Invoke(this, change);
        }

        internal bool TryReset(out string deviceStatus)
        {
            State previous;
            RadiaCodeStatusArgs change;
            lock (stateLock)
            {
                previous = this.state;
                if (previous != State.Connected && previous != State.Recording)
                {
                    deviceStatus = GetStateString(previous);
                    return false;
                }
                if (StopRequested || HasPendingDisconnect)
                {
                    deviceStatus = GetStateString(StopRequested ? State.Stopped : State.Disconnected);
                    return false;
                }

                deviceStatus = GetStateString(previous);
                change = SetStateLocked(State.Resetting);
            }

            Trace.WriteLine("Command sent: Reset");
            NotifyStateChange(previous, State.Resetting, change);
            return true;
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

        public string getStateString()
        {
            lock (stateLock)
            {
                return GetStateString(state);
            }
        }

        private static string GetStateString(State state)
        {
            switch (state)
            {
                case State.Starting: return "Starting";
                case State.Connecting: return "Connecting";
                case State.Connected: return "Connected";
                case State.Recording: return "Recording";
                case State.Reconnecting: return "Reconnecting";
                case State.Disconnected: return "Disconnected";
                case State.Resetting: return "Resetting";
                case State.Calibration: return "Calibration";
                case State.CalibrationDone: return "Calibration done";
                case State.CalibrationFail: return "Calibration fail";
                case State.Faulted: return "Faulted";
                case State.Stopped: return "Stopped";
                default: return "Unknown";
            }
        }

        public static List<RadiaCodeIn> getAllInstances()
        {
            lock (instancesLock)
            {
                return new List<RadiaCodeIn>(instances);
            }
        }

        public static RadiaCodeIn getInstance(string guid, bool troubleshoot = false)
        {
            RadiaCodeIn dead;
            RadiaCodeIn instance;
            lock (instancesLock)
            {
                instance = takeLiveInstance(guid, out dead);
                if (instance == null)
                {
                    instance = new RadiaCodeIn(guid, troubleshoot, CancellationToken.None, dead);
                    instances.Add(instance);
                }
            }
            return instance;
        }

        internal static RadiaCodeIn CreateCalibrationReader(string guid)
        {
            RadiaCodeIn previous;
            lock (instancesLock)
            {
                previous = instances.Find(instance => instance != null && instance.GUID == guid && instance.StopRequested);
            }
            return new RadiaCodeIn(guid, false, CancellationToken.None, previous);
        }

        /// <summary>
        /// ⛔ `AMBER164` (в), 05.10.2026. Живой экземпляр с этим `guid` либо
        /// null; экземпляр с УМЕРШИМ потоком чтения вынимается из реестра и
        /// отдаётся в <paramref name="dead"/>. Звать под <c>instancesLock</c>.
        ///
        /// Прежде реестр отдавал первый же экземпляр с этим `guid`, живой или
        /// нет. Поток чтения кончается сам (`thread_alive = false`) на запуске
        /// без BLE-адреса (<c>Faulted</c>) и после разбора («QUIT»), и следующий
        /// Start получал экземпляр без потока: команда «Start» ставила
        /// <c>Starting</c>, которое некому было исполнить, — набор «шёл» без
        /// данных и без единого сообщения.
        /// </summary>
        private static RadiaCodeIn takeLiveInstance(string guid, out RadiaCodeIn dead)
        {
            dead = null;
            for (int i = 0; i < instances.Count; i++)
            {
                RadiaCodeIn s = instances[i];
                if (s == null || !guid.Equals(s.GUID))
                {
                    continue;
                }
                if (s.thread_alive)
                {
                    return s;
                }
                instances.RemoveAt(i);
                dead = s;
                return null;
            }
            return null;
        }

        public static void finishAll()
        {
            List<RadiaCodeIn> instancesToDispose;
            lock (instancesLock)
            {
                instancesToDispose = new List<RadiaCodeIn>(instances);
                instances.Clear();
            }
            foreach (RadiaCodeIn s in instancesToDispose)
            {
                s?.RequestShutdown();
            }
        }

        private void TestBT()
        {
            try
            {
                Trace.WriteLine("Check BT status");
                sendTroubleShoot("Check BT status...");
                RadioAccessStatus access = Radio.RequestAccessAsync().AsTask().GetAwaiter().GetResult();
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
                BluetoothAdapter adapter = BluetoothAdapter.GetDefaultAsync().AsTask().GetAwaiter().GetResult();
                if (null != adapter)
                {
                    sendTroubleShoot(FormattableString.Invariant($"BT adapter: address={adapter.BluetoothAddress:X12}, lowEnergySupported={adapter.IsLowEnergySupported}, centralRoleSupported={adapter.IsCentralRoleSupported}"));
                    Radio btRadio = adapter.GetRadioAsync().AsTask().GetAwaiter().GetResult();
                    if (btRadio.State != RadioState.On)
                    {
                        Trace.WriteLine("BT was disabled, enabling it");
                        sendTroubleShoot($"BT radio '{btRadio.Name}' was {btRadio.State}, enabling it.");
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
            int discoveryVersion = RunVersion;
            if (StopRequested)
            {
                return;
            }
            TestBT();
            Trace.WriteLine("Run discovery, to awaiken device");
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
                if (watcher == null) watcher = new BluetoothLEAdvertisementWatcher();
                watcher.ScanningMode = BluetoothLEScanningMode.Active;
                watcher.Received -= Watcher_Recived;
                watcher.Received += Watcher_Recived;
                discoveryAdvCount = 0;
                discoveryLastRssi = 0;
                sendTroubleShoot($"Discovery: 5s active scan to wake device (target addr={addressble})...");
                try
                {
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
                catch (Exception ex) {
                    // No MessageBox from the reader thread: it blocked BLE reception until
                    // the user clicked it away.
                    Trace.WriteLine($"Error doing discovery: {ex.Message}: {ex.StackTrace}");
                    sendTroubleShoot($"Error doing discovery: {ex.Message}");
                    RaisePortFailure(discoveryVersion);
                } finally
                {
                    watcher.Stop();
                    watcher.Received -= Watcher_Recived;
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
            catch (Exception error)
            {
                AppLog.TryTraceError("RadiaCode BLE diagnostic advertisement", error);
            }
        }

        private bool ConnectBLE(string addrBLE)
        {
            BluetoothLEDevice localDevice = null;
            GattDeviceService localService = null;
            GattCharacteristic localWriteCharacteristic = null;
            GattCharacteristic localNotifyCharacteristic = null;
            try
            {
                lock (connectionLock)
                {
                    if (StopRequested || HasPendingDisconnect)
                    {
                        return false;
                    }

                    Stopwatch sw = trshoot ? Stopwatch.StartNew() : null;
                    Trace.WriteLine($"Try to connect BLE at addr: {addrBLE}");
                    sendTroubleShoot($"Try to connect BLE at addr: {addrBLE}");
                    localDevice = BluetoothLEDevice.FromBluetoothAddressAsync(Convert.ToUInt64(addrBLE, CultureInfo.InvariantCulture)).AsTask().GetAwaiter().GetResult();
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

                    if (StopRequested || HasPendingDisconnect)
                    {
                        return false;
                    }
                    GattDeviceServicesResult servicesResult = localDevice.GetGattServicesForUuidAsync(Guid.Parse(RC_BLE_Service)).AsTask().GetAwaiter().GetResult();
                    if (servicesResult == null || servicesResult.Status != GattCommunicationStatus.Success || servicesResult.Services.Count == 0)
                    {
                        sendTroubleShoot(FormattableString.Invariant($"Failed to get GATT service after {ElapsedMs(sw)} ms. Status={servicesResult?.Status}, protocolError={FormatProtocolError(servicesResult?.ProtocolError)}, serviceCount={(servicesResult != null ? servicesResult.Services.Count : 0)}, connStatus={SafeConnStatus(localDevice)}"));
                        return false;
                    }
                    sendTroubleShoot(FormattableString.Invariant($"GATT service acquired after {ElapsedMs(sw)} ms."));

                    localService = servicesResult.Services[0];
                    if (StopRequested || HasPendingDisconnect)
                    {
                        return false;
                    }
                    GattCharacteristicsResult writeResult = localService.GetCharacteristicsForUuidAsync(Guid.Parse(RC_BLE_Characteristic)).AsTask().GetAwaiter().GetResult();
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

                    if (StopRequested || HasPendingDisconnect)
                    {
                        return false;
                    }
                    GattCharacteristicsResult notifyResult = localService.GetCharacteristicsForUuidAsync(Guid.Parse(RC_BLE_Notify)).AsTask().GetAwaiter().GetResult();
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

                    if (StopRequested || HasPendingDisconnect)
                    {
                        return false;
                    }
                    localNotifyCharacteristic.ValueChanged += Characteristic_ValueChanged;
                    GattCommunicationStatus cccdStatus = localNotifyCharacteristic.WriteClientCharacteristicConfigurationDescriptorAsync(
                        GattClientCharacteristicConfigurationDescriptorValue.Notify).AsTask().GetAwaiter().GetResult();
                    if (cccdStatus != GattCommunicationStatus.Success)
                    {
                        localNotifyCharacteristic.ValueChanged -= Characteristic_ValueChanged;
                        sendTroubleShoot(FormattableString.Invariant($"Failed to enable notifications after {ElapsedMs(sw)} ms. CCCD status={cccdStatus}, connStatus={SafeConnStatus(localDevice)}"));
                        return false;
                    }
                    sendTroubleShoot(FormattableString.Invariant($"BLE connected: notifications enabled after {ElapsedMs(sw)} ms total."));

                    if (StopRequested || HasPendingDisconnect)
                    {
                        return false;
                    }
                    localDevice.ConnectionStatusChanged += Dev_ConnectionStatusChanged;
                    dev = localDevice;
                    service = localService;
                    characteristic = localWriteCharacteristic;
                    lock (packetLock)
                    {
                        notifyAddress = localDevice.BluetoothAddress;
                        characteristicNotify = localNotifyCharacteristic;
                    }

                    ResetPacket();
                    sendTroubleShoot("Send RC_SET_EXCHANGE handshake");
                    if (StopRequested || HasPendingDisconnect)
                    {
                        return false;
                    }
                    WritePacket(RC_SET_EXCHANGE);
                    return true;
                }
            }
            catch (Exception ex)
            {
                Trace.WriteLine($"Exception: {ex.Message} {ex.StackTrace}");
                sendTroubleShoot($"Exception while connecting BLE: {ex.Message}");
                return false;
            }
            finally
            {
                bool success;
                lock (connectionLock)
                {
                    success = ReferenceEquals(dev, localDevice) &&
                        ReferenceEquals(service, localService) &&
                        ReferenceEquals(characteristic, localWriteCharacteristic) &&
                        ReferenceEquals(characteristicNotify, localNotifyCharacteristic);
                }
                if (!success)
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
                sendTroubleShoot($"Device connection status changed: dev disconnected");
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

        private void Characteristic_ValueChanged(GattCharacteristic sender, GattValueChangedEventArgs args)
        {
            if (!ReferenceEquals(sender, characteristicNotify))
            {
                return;
            }
            try
            {
                DataReader reader = DataReader.FromBuffer(args.CharacteristicValue);
                byte[] buffer = new byte[reader.UnconsumedBufferLength];
                reader.ReadBytes(buffer);
                // `A244`: `string.Join(",", byte[])` печатает каждый байт
                // `ToString()` БЕЗ культуры, а подпись тут же сверяется с
                // литералом «16,0,0,0,7,0,0,128». Культура названа явно —
                // сканер `scan_culture.py` этого вида печати не считает вовсе,
                // и место нашлось только отдельным поиском по `string.Join`.
                string bufferSignature = string.Join(",",
                    Array.ConvertAll(buffer, b => b.ToString(CultureInfo.InvariantCulture)));
                if (bufferSignature.StartsWith("16,0,0,0,7,0,0,128"))
                {
                    if (buffer.Length > 17 && buffer[16] == 1)
                    {
                        sendTroubleShoot("Exchange response: BLE_IF ready");
                        Trace.WriteLine("Exchange response: BLE_IF ready");
                    } else
                    {
                        sendTroubleShoot("Error! Exchange response: BLE_IF busy");
                        Trace.WriteLine("Exchange response: BLE_IF busy");
                    }
                    return;
                }
                CalibrationRequest request = Volatile.Read(ref calibrationRequest);
                if (request != null && calibration_sent)
                {
                    if (bufferSignature.StartsWith("8,0,0,0,39,8,0,131")
                        && ReferenceEquals(sender, characteristicNotify))
                    {
                        bool succeeded = buffer.Length > 9 && buffer[8] == 1;
                        if (TrySetCalibrationResult(request, succeeded ? State.CalibrationDone : State.CalibrationFail))
                        {
                            Trace.WriteLine(succeeded ? "Calibration response - calibration done." : "Calibration response - calibration fail.");
                        }
                    }
                    return;
                }

                lock (packetLock)
                {
                    if (!ReferenceEquals(sender, characteristicNotify))
                    {
                        return;
                    }
                    // Resync: 0x80000A26 at offset 4 marks the start of a new spectrum response.
                    // (Was "x == 2147485734 && x == 1" - the same expression compared to two
                    // constants, i.e. always false, so resync never fired.)
                    if (buffer.Length > 14 && BitConverter.ToUInt32(buffer, 4) == 2147485734)
                    {
                        packet = new RCSpectrum();
                    }
                    if (packet.NEWPACKET)
                    {
                        if (buffer.Length < sizeof(int))
                        {
                            packet.BROKEN = true;
                            Trace.WriteLine("Drop spectrum notification with an incomplete size header.");
                            return;
                        }

                        long size = (long)BitConverter.ToInt32(buffer, 0) + sizeof(int);
                        if (size < RCSpectrum.HeaderSize || size > RCSpectrum.MaxPacketSize)
                        {
                            packet.BROKEN = true;
                            Trace.WriteLine("Drop spectrum notification with an invalid packet size.");
                            return;
                        }
                        packet.SIZE = (int)size;
                        packet.buffer = new byte[packet.SIZE];
                        packet.NEWPACKET = false;
                    }
                    if (buffer.Length > packet.buffer.Length - packet.counter)
                    {
                        packet.BROKEN = true;
                        Trace.WriteLine("Drop packet because size > expected size.");
                        return;
                    }
                    Array.Copy(buffer, 0, packet.buffer, packet.counter, buffer.Length);
                    packet.counter += buffer.Length;
                    if (packet.counter == packet.SIZE)
                    {
                        try
                        {
                            packet.DecodePacket();
                            List<float> calibrationValues = packet.GetCalibration();
                            this.A0 = calibrationValues[0];
                            this.A1 = calibrationValues[1];
                            this.A2 = calibrationValues[2];
                            this.cachedCalibrationAddress = notifyAddress;
                        } catch (Exception ex)
                        {
                            Trace.WriteLine($"Exception: {ex.Message} {ex.StackTrace}");
                            packet.BROKEN = true;
                            Trace.WriteLine("Drop packet because it is not spectrum packet");
                            return;
                        }

                        if (packet.SPECTRUM.Length == RCSpectrum.ChannelCount)
                        {
                            packet.COMPLETE = true;
                        }
                        else
                        {
                            packet.BROKEN = true;
                            sendTroubleShoot(FormattableString.Invariant($"Drop packet because spectrum channels: {packet.SPECTRUM.Length}. Expected: 1024 channels."));
                            Trace.WriteLine(FormattableString.Invariant($"Drop packet because spectrum channels: {packet.SPECTRUM.Length}. Expected: 1024 channels."));
                            return;
                        }
                    }
                    else if (packet.counter > packet.SIZE)
                    {
                        packet.BROKEN = true;
                        Trace.WriteLine(FormattableString.Invariant($"Drop packet because size: {packet.counter} > expected size: {packet.SIZE}"));
                        return;
                    }
                }
            } catch (Exception ex)
            {
                lock (packetLock)
                {
                    packet.BROKEN = true;
                }
                sendTroubleShoot($"Drop packet because EXCEPTION: {ex.Message} at {ex.StackTrace}");
                Trace.WriteLine($"Drop packet because EXCEPTION: {ex.Message} at {ex.StackTrace}");
                return;
            }
        }

        private void ResetPacket()
        {
            lock (packetLock)
            {
                packet = new RCSpectrum();
            }
        }

        public RadiaCodeIn(string guid, bool troubleshoot = false)
            : this(guid, troubleshoot, CancellationToken.None)
        {
        }

        internal RadiaCodeIn(string guid, bool troubleshoot, CancellationToken cancellationToken)
            : this(guid, troubleshoot, cancellationToken, null)
        {
        }

        private RadiaCodeIn(string guid, bool troubleshoot, CancellationToken cancellationToken, RadiaCodeIn previous)
        {
            this.guid = guid;
            this.retiringInstance = previous;
            this.trshoot = troubleshoot;
            troubleshootCancellation = cancellationToken;
            Trace.WriteLine("RadiaCodeIn instance created " + guid);

            readerThread = new Thread(this.run);
            readerThread.Name = "RadiaCodeIn";
            readerThread.IsBackground = true;
            discoveryThread = new Thread(RunInitialDiscovery);
            discoveryThread.Name = "Discovery";
            discoveryThread.IsBackground = true;
            discoveryThread.Start();
            readerThread.Start();
        }

        void RunInitialDiscovery()
        {
            this.retiringInstance?.WaitForShutdown();
            doDiscovery();
        }

        public string GUID
        {
            get { return this.guid; }
        }

        public void setDeviceSerial(string devSerial, string addrBle)
        {
            if (addrBle != null)
            {
                this.deviceserial = devSerial;
                this.addressble = addrBle;
                this.device_serial_changed = true;
            } else
            {
                sendTroubleShoot("Address BLE is empty, nothing to test");
            }
        }

        internal bool MatchesCalibrationAddress(ulong address)
        {
            return !StopRequested && address != 0
                && ulong.TryParse(Volatile.Read(ref addressble), NumberStyles.Integer, CultureInfo.InvariantCulture, out ulong configured)
                && configured == address;
        }

        internal void BeginCalibration(ulong address, PolynomialEnergyCalibration coefficients)
        {
            clearFailure();
            calibration_sent = false;
            lock (stateLock)
            {
                if (StopRequested)
                {
                    throw new InvalidOperationException(string.Format(
                        BecquerelMonitor.Properties.Resources.ERRRadiaCodeOperationBusy, guid));
                }
                Volatile.Write(ref calibrationRequest, new CalibrationRequest(address, coefficients));
                bool wasIdle = state == State.Disconnected || state == State.Stopped;
                calibrationResumeState = wasIdle ? state : State.Connected;
                if (wasIdle)
                {
                    setStatus(State.Starting);
                }
            }
        }

        public void sendCommand(string command)
        {
            if (command == "Reset")
            {
                TryReset(out _);
                return;
            }

            Trace.WriteLine("Command sent: " + command);
            // Новая попытка человека — прежняя причина отказа больше не про неё.
            if (command == "Start")
            {
                clearFailure();
            }
            switch (command)
            {
                case "Start":
                    // An explicit Start during calibration supersedes its original idle state.
                    lock (stateLock)
                    {
                        if (calibrationResumeState.HasValue)
                        {
                            calibrationResumeState = State.Connected;
                        }
                    }
                    setStatus(State.Starting);
                    break;
                case "Stop": setStatus(State.Stopped); break;
                case "Continue":
                    FinishCalibration();
                    break;
                default: setStatus(State.Faulted); break;
            }
        }

        private bool TryEnterCalibration(CalibrationRequest request)
        {
            lock (stateLock)
            {
                if (request == null || StopRequested || !ReferenceEquals(calibrationRequest, request)
                    || (state != State.Connected && state != State.Recording))
                {
                    return false;
                }

                return setStatusAuto(State.Calibration);
            }
        }

        private bool TrySetCalibrationResult(CalibrationRequest request, State result, string failure = null)
        {
            lock (stateLock)
            {
                if (request == null || StopRequested || !ReferenceEquals(calibrationRequest, request))
                {
                    return false;
                }

                Volatile.Write(ref calibrationRequest, null);
                calibration_sent = false;
                if (failure != null)
                {
                    setFailure(failure);
                }
                return setStatusAuto(result);
            }
        }

        private void RetryCalibration(CalibrationRequest request, string failure = null)
        {
            lock (stateLock)
            {
                if (request == null || StopRequested || !ReferenceEquals(calibrationRequest, request))
                {
                    return;
                }

                if (failure != null)
                {
                    setFailure(failure);
                    calibration_sent = false;
                }
                setStatusAuto(State.Reconnecting);
            }
        }

        private void FinishCalibration()
        {
            State resumeState;
            lock (stateLock)
            {
                if (!calibrationResumeState.HasValue)
                {
                    return;
                }

                resumeState = calibrationResumeState.Value;
                calibrationResumeState = null;
                Volatile.Write(ref calibrationRequest, null);
                calibration_sent = false;
                setStatusAuto(resumeState);
            }

            if (resumeState != State.Connected)
            {
                DisconnectBLE();
            }
        }

        internal PolynomialEnergyCalibration GetCalibration(ulong address)
        {
            double[] coefficients;
            lock (packetLock)
            {
                if (address == 0 || cachedCalibrationAddress != address)
                    return null;

                coefficients = new double[] { A0, A1, A2 };
            }

            var calibration = new PolynomialEnergyCalibration
            {
                PolynomialOrder = 2,
                Coefficients = coefficients
            };
            return calibration.CheckCalibration(RCSpectrum.ChannelCount) ? calibration : null;
        }

        private void WritePacket(string packet)
        {
            byte[] input = packet.ToCharArray().Select(b => (byte)b).ToArray<byte>();
            lock (connectionLock)
            {
                if (characteristic == null)
                {
                    throw new InvalidOperationException("Write characteristic is not available.");
                }

                DataWriter writer = new DataWriter();
                writer.WriteBytes(input);
                GattCommunicationStatus result = characteristic.WriteValueAsync(writer.DetachBuffer()).AsTask().GetAwaiter().GetResult();
                if (result != GattCommunicationStatus.Success)
                {
                    throw new InvalidOperationException($"BLE write failed with status {result}.");
                }
            }
        }

        private bool WriteCalibration(CalibrationRequest request)
        {
            PolynomialEnergyCalibration calibration = request.Coefficients;
            byte[] a0 = BitConverter.GetBytes(Convert.ToSingle(calibration.Coefficients[0]));
            byte[] a1 = BitConverter.GetBytes(Convert.ToSingle(calibration.Coefficients[1]));
            byte[] a2 = BitConverter.GetBytes(Convert.ToSingle(calibration.Coefficients[2]));
            byte[] rc_vs_array = RC_VS_ENERGY_CALIB.ToCharArray().Select(b => (byte)b).ToArray<byte>();

            byte[] payload = rc_vs_array.Concat(a0).Concat(a1).Concat(a2).ToArray();
            byte[] payload1 = payload.Take(18).ToArray();
            byte[] payload2 = payload.Skip(18).ToArray();

            lock (connectionLock)
            {
                if (!ReferenceEquals(Volatile.Read(ref calibrationRequest), request) || StopRequested)
                {
                    return false;
                }
                if (dev == null || characteristic == null || dev.BluetoothAddress != request.Address)
                {
                    return false;
                }

                DataWriter writer1 = new DataWriter();
                writer1.WriteBytes(payload1);
                GattCommunicationStatus result = characteristic.WriteValueAsync(writer1.DetachBuffer()).AsTask().GetAwaiter().GetResult();
                if (result != GattCommunicationStatus.Success)
                {
                    throw new InvalidOperationException($"Calibration write step 1 failed with status {result}.");
                }

                DataWriter writer2 = new DataWriter();
                writer2.WriteBytes(payload2);
                result = characteristic.WriteValueAsync(writer2.DetachBuffer()).AsTask().GetAwaiter().GetResult();
                if (result != GattCommunicationStatus.Success)
                {
                    throw new InvalidOperationException($"Calibration write step 2 failed with status {result}.");
                }
                return true;
            }
        }

        private static bool CanWrite(GattCharacteristic gattCharacteristic)
        {
            return gattCharacteristic != null &&
                (gattCharacteristic.CharacteristicProperties.HasFlag(GattCharacteristicProperties.Write) ||
                 gattCharacteristic.CharacteristicProperties.HasFlag(GattCharacteristicProperties.WriteWithoutResponse));
        }

        private void RaisePortFailure(int discoveryVersion)
        {
            PortFailure?.Invoke(this, new RadiaCodeOperationEventArgs(discoveryVersion));
        }

        private void RaiseDataReady(RadiaCodeInDataReadyArgs args)
        {
            if (DataReady == null)
            {
                return;
            }

            foreach (EventHandler<RadiaCodeInDataReadyArgs> handler in DataReady.GetInvocationList())
            {
                try
                {
                    handler(this, args);
                }
                catch (Exception ex)
                {
                    Trace.WriteLine($"RadiaCode DataReady handler exception: {ex.Message} {ex.StackTrace}");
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

        private void DisposeConnectionResources(BluetoothLEDevice bluetoothLeDevice, GattDeviceService gattService, GattCharacteristic notifyCharacteristic, bool detachDeviceEvent)
        {
            if (notifyCharacteristic != null)
            {
                try
                {
                    notifyCharacteristic.ValueChanged -= Characteristic_ValueChanged;
                }
                catch (Exception error)
                {
                    AppLog.TryTraceError("RadiaCode BLE notification unsubscribe", error);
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
                try
                {
                    if (detachDeviceEvent)
                    {
                        bluetoothLeDevice.ConnectionStatusChanged -= Dev_ConnectionStatusChanged;
                    }
                    bluetoothLeDevice.Dispose();
                }
                catch (Exception)
                {
                }
            }
        }

        int trshootCount = 0;

        public void run()
        {
            try
            {
                // A new document can start while its predecessor is still releasing the
                // BLE connection. Wait on the reader thread, before using that link again.
                this.retiringInstance?.WaitForShutdown();
                this.retiringInstance = null;
                RunUntilShutdown();
            }
            finally
            {
                thread_alive = false;
                try
                {
                    DisconnectBLE();
                }
                finally
                {
                    JoinWorker(discoveryThread, Timeout.Infinite);
                    lock (instancesLock)
                    {
                        instances.Remove(this);
                    }
                }
            }
        }

        private void RunUntilShutdown()
        {
            while (!StopRequested)
            {
                int disconnect = Volatile.Read(ref disconnectRequested);
                if (disconnect != Volatile.Read(ref disconnectCompleted))
                {
                    DisconnectBLE();
                    Volatile.Write(ref disconnectCompleted, disconnect);
                    continue;
                }

                if (device_serial_changed)
                {
                    device_serial_changed = false;
                    setStatusAuto(State.Starting);
                }

                State currentState;
                CalibrationRequest request;
                int operationVersion;
                lock (stateLock)
                {
                    currentState = state;
                    request = calibrationRequest;
                    operationVersion = runVersion;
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
                                        if (StopRequested || HasPendingDisconnect)
                                        {
                                            break;
                                        }
                                        sendTroubleShoot("Initial discovery scan done; proceeding to first connect.");
                                    }
                                }
                                if (StopRequested || HasPendingDisconnect)
                                {
                                    break;
                                }
                                sendTroubleShoot(FormattableString.Invariant($"Connect cycle: entryState={GetStateString(currentState)}, attempt={(trshoot ? trshootCount + 1 : 0)}"));
                                if (currentState != State.Reconnecting && !setStatusAuto(State.Connecting))
                                {
                                    break;
                                }
                                DisconnectBLE();
                                if (StopRequested || HasPendingDisconnect)
                                {
                                    break;
                                }
                                bool connected = ConnectBLE(addressble);
                                if (StopRequested || HasPendingDisconnect)
                                {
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
                                if (this.trshoot)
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
                            WritePacket(RC_RESET_SPECTRUM);
                            Thread.Sleep(1000);
                            FinishReset(() =>
                            {
                                lock (connectionLock)
                                    return HasActiveConnection() && dev.ConnectionStatus == BluetoothConnectionStatus.Connected;
                            });
                        }
                        catch (Exception ex)
                        {
                            Trace.WriteLine($"Exception: {ex.Message} {ex.StackTrace}");
                            sendTroubleShoot($"Reset command failed: {ex.Message}");
                            setStatusAuto(State.Reconnecting);
                        }
                        break;

                    case State.Calibration:
                        try
                        {
                            if (request == null || StopRequested)
                            {
                                break;
                            }
                            if (!HasActiveConnection())
                            {
                                RetryCalibration(request);
                                break;
                            }
                            if (!calibration_sent)
                            {
                                ResetPacket();
                                if (!WriteCalibration(request))
                                {
                                    TrySetCalibrationResult(request, State.CalibrationFail,
                                        BecquerelMonitor.Properties.Resources.ERRRadiaCodeCalibrationAddressChanged);
                                    break;
                                }
                                lock (stateLock)
                                {
                                    if (!StopRequested && ReferenceEquals(calibrationRequest, request))
                                    {
                                        calibration_sent = true;
                                    }
                                }
                                Trace.WriteLine("Calibration sent");
                            }
                            if (calibration_sent)
                            {
                                Thread.Sleep(200);
                            }
                        }
                        catch (Exception ex)
                        {
                            Trace.WriteLine($"Calibration write exception: {ex.Message} {ex.StackTrace}");
                            sendTroubleShoot($"Calibration write failed: {ex.Message}");
                            // ⛔ `A15`. Калибровка НЕ записана в прибор. Причину
                            //    читает окно записи коэффициентов через
                            //    `CalibrationFailureText` — до этой правки оно
                            //    показывало отказ с ПУСТОЙ причиной (разбор у
                            //    того метода).
                            RetryCalibration(request, ex.Message);
                        }
                        break;

                    case State.CalibrationDone:
                        Thread.Sleep(200);
                        Trace.WriteLine($"State: CalibrationDone");
                        break;

                    case State.CalibrationFail:
                        Thread.Sleep(200);
                        Trace.WriteLine($"State: CalibrationFail");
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
                            CalibrationRequest pending = Volatile.Read(ref calibrationRequest);
                            if (pending != null)
                            {
                                TryEnterCalibration(pending);
                                break;
                            }
                            ResetPacket();
                            sendTroubleShoot("Send get Spectrum command");
                            WritePacket(RC_GET_SPECTRUM);
                            int counter = 0;
                            while (true)
                            {
                                bool complete;
                                bool broken;
                                State pollingState;
                                lock (packetLock)
                                {
                                    complete = packet.COMPLETE;
                                    broken = packet.BROKEN;
                                }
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
                                        sendTroubleShoot(FormattableString.Invariant($"Spectrum receive timeout. total={packet.counter}"));
                                    }
                                    setStatusAuto(State.Reconnecting);
                                }
                            }
                            if (StopRequested || HasPendingDisconnect)
                            {
                                break;
                            }
                            int[] spectrum = null;
                            int elapsedTime = 0;
                            DateTime received = DateTime.MinValue;
                            lock (packetLock)
                            {
                                // ⛔ П305 (14.10.2026): момент прихода пакета — ДО чтения
                                //    состояния. «Очистить» ставит `Resetting` командой и
                                //    после неё запоминает, с какого мига ждёт первый пакет
                                //    (`RadiaCodeDeviceController.AwaitFirstPacket`): пакет,
                                //    прочитанный ещё в `Recording`, получает метку раньше и
                                //    начало набора не ставит — он снят до сброса прибора.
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
                                elapsedTime = (int)packet.TIME_S;
                            }
                            sendTroubleShoot("Packet recieved");
                            // Данные снова идут — прежняя причина отказа снята,
                            // и строка состояния перестаёт кричать о ней.
                            clearFailure();
                            sendTroubleShoot(FormattableString.Invariant($"Spectrum real time: {elapsedTime}"));
                            sendTroubleShoot(FormattableString.Invariant($"Spectrum calibration: A0={packet.A0} A1={packet.A1} A2={packet.A2}"));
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
                            if (this.trshoot)
                            {
                                sendTroubleShoot("QUIT");
                                Thread.Sleep(500);
                                thread_alive = false;
                                break;
                            }
                            if (!HasPendingDisconnect && !StopRequested)
                            {
                                RaiseDataReady(new RadiaCodeInDataReadyArgs(hystogram_buffered, elapsedTime, sum, received, operationVersion));
                            }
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
            Trace.WriteLine("RadiaCodeIn thread stopped " + guid);
            sendTroubleShoot($"RadiaCodeIn thread stopped {guid}");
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

        internal double GetLiveCountRate()
        {
            if (StopRequested)
            {
                return 0;
            }

            lock (connectionLock)
            {
                return StopRequested ? 0 : cps;
            }
        }

        void RequestShutdown()
        {
            if (Interlocked.Exchange(ref shutdownRequested, 1) == 0)
            {
                thread_alive = false;
                setStatus(State.Stopped);
            }
        }

        public void Dispose()
        {
            RequestShutdown();
            JoinWorker(readerThread, 5000);
            JoinWorker(discoveryThread, 5000);
        }

        // Called off the UI thread with the diagnostic lease held until both threads exit.
        internal void StopAndWaitForTroubleshoot()
        {
            try
            {
                RequestShutdown();
            }
            finally
            {
                WaitForShutdown();
            }
        }

        void WaitForShutdown()
        {
            JoinWorker(readerThread, Timeout.Infinite);
            JoinWorker(discoveryThread, Timeout.Infinite);
        }

        static void JoinWorker(Thread worker, int milliseconds)
        {
            if (worker != null && !ReferenceEquals(worker, Thread.CurrentThread))
            {
                worker.Join(milliseconds);
            }
        }

        private void DisconnectBLE()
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
            try
            {
                Trace.WriteLine("Disconnect BLE service");
            }
            catch (Exception ex)
            {
                AppLog.TryTraceError("RadiaCode disconnect diagnostics", ex);
            }
            BluetoothLEDevice deviceToDispose = null;
            GattDeviceService serviceToDispose = null;
            GattCharacteristic notifyToDetach = null;
            try
            {
                lock (connectionLock)
                {
                    lock (packetLock)
                    {
                        notifyToDetach = characteristicNotify;
                        characteristicNotify = null;
                        notifyAddress = 0;
                    }
                    characteristic = null;
                    serviceToDispose = service;
                    service = null;
                    deviceToDispose = dev;
                    dev = null;
                    cps = 0.0;
                }
                calibration_sent = false;
                ResetPacket();
                DisposeConnectionResources(deviceToDispose, serviceToDispose, notifyToDetach, detachDeviceEvent: true);
            }
            catch (Exception ex)
            {
                AppLog.TryTraceError("RadiaCode disconnect", ex);
            }
        }
    }

    internal sealed class RadiaCodeOperationEventArgs : EventArgs
    {
        internal int RunVersion { get; }

        internal RadiaCodeOperationEventArgs(int runVersion)
        {
            this.RunVersion = runVersion;
        }
    }

    public class RadiaCodeInDataReadyArgs : EventArgs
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
        /// П305 (14.10.2026): когда пакет пришёл — по часам ПК, у потока чтения
        /// (разбор там, где он ставится). Начало набора ставит первый пакет:
        /// <c>RadiaCodeDeviceController.update_hystogram</c>.
        /// </summary>
        public DateTime Received
        {
            get { return received; }
        }

        private readonly DateTime received;

        public RadiaCodeInDataReadyArgs(int[] hyst, int elapsed_time, long sum)
            : this(hyst, elapsed_time, sum, DateTime.Now)
        {
        }

        public RadiaCodeInDataReadyArgs(int[] hyst, int elapsed_time, long sum, DateTime received)
            : this(hyst, elapsed_time, sum, received, null)
        {
        }

        internal int? RunVersion { get; }

        internal RadiaCodeInDataReadyArgs(int[] hyst, int elapsed_time, long sum, DateTime received, int? runVersion)
        {
            this.RunVersion = runVersion;
            this.hystogram = new int[hyst.Length];
            hyst.CopyTo(this.hystogram, 0);
            this.elapsed_time = elapsed_time;
            this.sum = sum;
            this.received = received;
        }
    }

    public class RadiaCodeTroubleShootArgs : EventArgs
    {
        private string text = "";

        public string Text
        {
            get { return text; }
        }

        public RadiaCodeTroubleShootArgs(string text)
        {
            this.text = text;
        }
    }

    public class RadiaCodeStatusArgs : EventArgs
    {
        private string status = "Unknown";

        public string Status
        {
            get { return status; }
        }

        public RadiaCodeStatusArgs(string status)
            : this(status, null, null)
        {
        }

        internal int? RunVersion { get; }
        internal int? StatusVersion { get; }

        internal RadiaCodeStatusArgs(string status, int? runVersion, int? statusVersion)
        {
            this.status = status;
            this.RunVersion = runVersion;
            this.StatusVersion = statusVersion;
        }
    }

    public class RCSpectrum
    {
        internal const int HeaderSize = 32;
        internal const int ChannelCount = 1024;
        internal const int MaxPacketSize = HeaderSize + ChannelCount * (sizeof(ushort) + sizeof(uint));

        uint Time_s;
        float a0, a1, a2;
        int[] Spectrum;
        int size;
        public byte[] buffer;
        public int counter = 0;
        bool newPacket = true;
        bool complete = false;
        bool broken = false;

        public bool BROKEN
        {
            get { return this.broken; }
            set { this.broken = value; }
        }

        public bool COMPLETE
        {
            get { return this.complete; }
            set { this.complete = value; }
        }

        public uint TIME_S
        {
            get { return this.Time_s; }
            set { this.Time_s = value; }
        }

        public float A0
        {
            get { return this.a0; }
            set { this.a0 = value; }
        }

        public float A1
        {
            get { return this.a1; }
            set { this.a1 = value; }
        }

        public float A2
        {
            get { return this.a2; }
            set { this.a2 = value; }
        }

        public int[] SPECTRUM
        {
            get { return this.Spectrum; }
            set { this.Spectrum = value; }
        }

        public bool NEWPACKET
        {
            get { return this.newPacket; }
            set { this.newPacket = value; }
        }

        public int SIZE
        {
            get { return this.size; }
            set { this.size = value; }
        }

        public RCSpectrum() { }

        public List<float> GetCalibration()
        {
            return new List<float> { this.A0, this.A1,  this.A2 };
        }

        public void DecodePacket()
        {
            if (buffer == null || SIZE < HeaderSize || SIZE > MaxPacketSize || SIZE > buffer.Length)
                throw new InvalidDataException("RadiaCode spectrum packet length is invalid.");

            uint seconds = BitConverter.ToUInt32(buffer, 16);
            if (seconds > int.MaxValue)
                throw new InvalidDataException("RadiaCode elapsed time exceeds the document range.");
            // ZipData spectrum starts from index = 32
            int last_value = 0;
            int result;
            List<int> sp = new List<int>();
            int i = HeaderSize;
            while (i < SIZE)
            {
                if (SIZE - i < sizeof(ushort))
                    throw new InvalidDataException("RadiaCode spectrum packet has an incomplete block header.");

                ushort position = (ushort)(((buffer[i + 1] & 0xFF) << 8) | (buffer[i] & 0xFF));
                i += 2;
                int count_occurences = (position >> 4) & 0x0FFF;
                int var_length = position & 0x0F;
                if (var_length > 5 || count_occurences > ChannelCount - sp.Count)
                    throw new InvalidDataException("RadiaCode spectrum packet has an invalid block format or channel count.");

                int bytesPerValue = var_length <= 1 ? var_length : var_length - 1;
                if (count_occurences * bytesPerValue > SIZE - i)
                    throw new InvalidDataException("RadiaCode spectrum packet has an incomplete data block.");

                // Trace.WriteLine($"position {position}, count_occurences {count_occurences}, var_length {var_length},  last_value {last_value}, size {SIZE - i}");
                for (int j = 0; j < count_occurences; j++)
                {
                    switch (var_length)
                    {
                        case 0:
                            result = 0; break;
                        case 1:
                            result = (buffer[i] & 0xFF); i += 1; break;
                        case 2:
                            result = last_value + (sbyte)(buffer[i] & 0xFF); i += 1; break;
                        case 3:
                            result = last_value + (short)(((buffer[i + 1] & 0xFF) << 8) | (buffer[i] & 0xFF)); i += 2; break;
                        case 4:
                            {
                                // MDID_S24: signed 24-bit delta. Per the device firmware
                                // coder (RCSpectrumCoder::Decode_S24) exactly three bytes
                                // are consumed per value, with no padding after the block.
                                // Note: the spec's example decoder has a spurious
                                // "ZipPrm.SrcPtr = ++src" (extra byte skip) — that is a
                                // documentation bug, do not replicate it.
                                int diff24 = buffer[i]
                                    | (buffer[i + 1] << 8)
                                    | ((sbyte)buffer[i + 2] << 16);
                                result = unchecked(last_value + diff24);
                                i += 3;
                                break;
                            }
                        case 5:
                            // MDID_U32 is an absolute value, not a delta. This follows the
                            // device reference decoder's Decode_U32 implementation.
                            result = ((buffer[i + 3] & 0xFF) << 24) | ((buffer[i + 2] & 0xFF) << 16) | ((buffer[i + 1] & 0xFF) << 8) | (buffer[i] & 0xFF); i += 4; break;
                        default:
                            throw new InvalidDataException("RadiaCode spectrum packet has an unsupported block format.");
                    }
                    if (result < 0)
                        throw new InvalidDataException("RadiaCode channel count is outside the document range.");
                    last_value = result;
                    sp.Add(result);
                }
            }
            // The caller also caches the packet calibration. Commit it only for a complete spectrum.
            if (sp.Count != ChannelCount)
                throw new InvalidDataException("RadiaCode spectrum packet is missing channels.");
            Time_s = seconds;
            a0 = BitConverter.ToSingle(buffer, 20);
            a1 = BitConverter.ToSingle(buffer, 24);
            a2 = BitConverter.ToSingle(buffer, 28);
            Spectrum = sp.ToArray();
        }
    }
}
