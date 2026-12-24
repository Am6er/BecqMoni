using BecquerelMonitor.Properties;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO.Ports;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace BecquerelMonitor
{
    public class AtomSpectraVCPIn : IDisposable
    {
        //public static int cps_static;
        //public static int elapsed_time_static;
        private SerialPort port = null;
        private Thread readerThread;
        private volatile bool thread_alive = true;
        private int disposed;
        private readonly object portCleanupLock = new object();
        private readonly ManualResetEvent onDataReceivedEvent = new ManualResetEvent(false);
        private byte[] input_buffer = new byte[1024];
        private int[] hystogram = new int[8192];
        private int filled, series, readerSeries;
        private volatile bool snapshotRejected;
        private long rejectedSnapshots;
        internal long RejectedSnapshots => Interlocked.Read(ref rejectedSnapshots);
        private readonly int[] previousRaw = new int[8192];
        private int previousSeconds = -1;
        private int previousRejected;
        private int cpu_load;
        private enum State { Connecting, Connected };
        private int cps;
        private String name;
        private int baudrate = 600000;
        private int invalid_pulses;
        private string guid;
        private volatile bool port_name_changed;
        //protocol
        private const byte SHPROTO_START = (0xFE | 0x80);
        private const byte SHPROTO_ESC = (0xFD | 0x80);
        private const byte SHPROTO_FINISH = (0xA5 | 0x80);
        private const int MAX_DATA_COUNT = 65535;
        private bool inPacket;
        private bool rx_esc = false;
        private ushort rx_crc = 0;
        private int packet_cmd;
        private int packet_length;
        private List<byte> packet = new List<byte>();
        private ConcurrentQueue<byte> outcomming = new ConcurrentQueue<byte>();
        private ConcurrentQueue<string> received_lines = new ConcurrentQueue<string>();

        private Timer timer;
        private Object Lock = new Object();

        // ⛔ `AMBER166` (05.10.2026, решение Amber вопросником: «Статус «порт
        //    потерян» (Рекомендую)»). Выдернутый кабель набор НЕ останавливает:
        //    поток чтения сам переоткрывает порт (`run`, состояние Connecting),
        //    и после возврата прибора данные идут дальше. Но человек должен
        //    ВИДЕТЬ, что данных нет: подписка на `PortFailure` снята ещё в
        //    исходном проекте, а само событие поднимается на любое исключение
        //    цикла, включая сбой разбора пакета. Поэтому признак отдельный и
        //    ставится только отказом ВВОДА-ВЫВОДА порта (`IsPortIoFailure`);
        //    снимается удачным открытием порта. Читатель — строка состояния
        //    окна (`MainForm`, раз в 200 мс), спрашивающая `IsPortLost(guid)`.
        private volatile bool portLost;

        // ⛔ `AMBER166`: опрос `-sho` на медленных скоростях (38400/115200)
        //    без ожидания на потоке окна. Прежде такт окна (100 мс) слал `-sho`
        //    и ЖДАЛ ответа `-ok collecting` до 1 с — окно почти не отвечало,
        //    а при выдернутом кабеле ждало полную секунду на КАЖДОМ такте.
        //    Теперь такт только просит (`RequestShow`): новый `-sho` уходит,
        //    когда прежний отвечен либо истёк срок ответа (тот же 1 с), так что
        //    темп опроса прежний. Ответ ловит поток чтения и запоминает время
        //    последнего ответа (`LastShowAnswer`); строка ответа в очередь
        //    строк не кладётся — её не съест чужое ожидание (`-inf`, `-sto`).
        public const string ShowCommand = "-sho";
        public const string ShowAnswer = "-ok collecting";
        public const int ShowAnswerTimeoutMs = 1000;
        private long showSentAtMs;              // 0 — запроса в полёте нет
        private long lastShowAnswerMs;          // 0 — ответа ещё не было
        private readonly object showLock = new object();

        private static readonly List<AtomSpectraVCPIn> instances = new List<AtomSpectraVCPIn>();
        private static readonly object instancesLock = new object();

        public string COMPort
        {
            get
            {
                return this.name;
            }
        }

        public int BaudRate
        {
            get
            {
                return this.baudrate;
            }
        }

        public static void cleanUp(string guid)
        {
            AtomSpectraVCPIn instance = null;
            lock (instancesLock)
            {
                for (int i = 0; i < instances.Count; i++)
                {
                    AtomSpectraVCPIn candidate = instances[i];
                    if (candidate.GUID.Equals(guid))
                    {
                        instance = candidate;
                        instances.RemoveAt(i);
                        break;
                    }
                }
            }
            if (instance == null) return;

            instance.Dispose();
            Trace.WriteLine("Instance " + guid + " removed!");
        }

        internal static void CleanUpInstance(AtomSpectraVCPIn instance)
        {
            if (instance == null) return;
            lock (instancesLock)
            {
                if (!instances.Remove(instance)) return;
            }
            instance.Dispose();
        }

        public static List<AtomSpectraVCPIn> getAllInstances()
        {
            lock (instancesLock)
            {
                return new List<AtomSpectraVCPIn>(instances);
            }
        }

        public static AtomSpectraVCPIn tryGetInstance(string guid)
        {
            lock (instancesLock)
            {
                foreach (AtomSpectraVCPIn s in instances)
                {
                    if (s == null) continue;
                    if (guid.Equals(s.GUID))
                    {
                        return s;
                    }
                }
            }
            return null;
        }

        public static AtomSpectraVCPIn findByPort(string comPort)
        {
            lock (instancesLock)
            {
                foreach (AtomSpectraVCPIn s in instances)
                {
                    if (s == null) continue;
                    if (comPort != null && string.Equals(comPort, s.COMPort, StringComparison.OrdinalIgnoreCase))
                    {
                        return s;
                    }
                }
            }
            return null;
        }

        /// <summary>
        /// ⛔ `AMBER166`. Потерян ли порт у ЖИВОГО экземпляра с этим `guid`;
        /// <c>false</c>, если экземпляра нет.
        ///
        /// ⚠ Нарочно НЕ <see cref="getInstance"/>: фабрика создаёт экземпляр и
        /// поднимает ему поток чтения, а читатель этого метода — таймер окна,
        /// зовущий его каждые 200 мс (тот же довод, что у
        /// <c>RadiaCodeIn.GetFailure</c>).
        /// </summary>
        public static bool IsPortLost(string guid)
        {
            AtomSpectraVCPIn instance = string.IsNullOrEmpty(guid) ? null : tryGetInstance(guid);
            return instance != null && instance.PortLost;
        }

        public bool PortLost
        {
            get { return this.portLost; }
        }

        /// <summary>
        /// ⛔ `AMBER166`. Отказ ВВОДА-ВЫВОДА порта (кабель выдернут, порт
        /// закрыт, драйвер отказал) — в отличие от сбоя разбора пакета, который
        /// о порте ничего не говорит. Тип исключения <see cref="SerialPort"/>
        /// на выдернутом USB-порте — <c>IOException</c>,
        /// <c>UnauthorizedAccessException</c> или
        /// <c>InvalidOperationException</c> («порт закрыт»).
        /// </summary>
        internal static bool IsPortIoFailure(Exception ex)
        {
            return ex is System.IO.IOException
                || ex is UnauthorizedAccessException
                || ex is InvalidOperationException
                || ex is TimeoutException;
        }

        /// <summary>Отказ цикла чтения: порт уходит на переоткрытие, как и прежде.</summary>
        internal void OnReadFailure(Exception ex)
        {
            lock (Lock)
            {
                connectionFailures++;
                if (configurationPending) DiscardConfigurationBytes();
            }
            stoppedRead?.Complete.TrySetResult(false);
            if (IsPortIoFailure(ex))
            {
                if (!this.portLost)
                {
                    Trace.WriteLine("AtomSpectraVCPIn port lost " + this.name + ": " + ex.Message);
                }
                this.portLost = true;
            }
            else
            {
                Trace.WriteLine("AtomSpectraVCPIn read loop failure (not a port loss): " + ex);
            }
            lock (this.showLock)
            {
                this.showSentAtMs = 0;
            }
        }

        /// <summary>Порт открыт заново — надпись «порт потерян» снимается.</summary>
        internal void OnPortOpened()
        {
            inPacket = false;
            filled = 0;
            if (this.portLost)
            {
                Trace.WriteLine("AtomSpectraVCPIn port is back " + this.name);
            }
            this.portLost = false;
        }

        /// <summary>
        /// ⛔ `AMBER166`. Попросить прибор прислать гистограмму (`-sho`) БЕЗ
        /// ожидания. Возвращает <c>true</c>, если запрос ушёл; <c>false</c> —
        /// прежний ещё в полёте (ответа нет и срок не вышел) либо порт потерян.
        /// </summary>
        public bool RequestShow()
        {
            if (this.portLost)
            {
                return false;
            }
            long now = timeNowMs();
            lock (this.showLock)
            {
                if (this.showSentAtMs != 0 && now - this.showSentAtMs < ShowAnswerTimeoutMs)
                {
                    return false;
                }
                this.showSentAtMs = now;
            }
            byte[] ascii = Encoding.ASCII.GetBytes(ShowCommand);
            byte[] array = new byte[ascii.Length + 1];
            array[0] = 0x03;
            Array.Copy(ascii, 0, array, 1, ascii.Length);
            send_packet(array);
            return true;
        }

        // Called with CommandSync held after an acknowledged -sto. A streaming
        // frame already in flight is not proof of the stopped counter values.
        private sealed class StoppedRead
        {
            internal int Series, Channels;
            internal bool Started;
            internal bool Incomplete;
            internal readonly TaskCompletionSource<bool> Complete = new TaskCompletionSource<bool>();
        }

        private volatile StoppedRead stoppedRead;
        private volatile bool discardStoppedTail;

        internal bool ReadStoppedSnapshot(int timeoutMs, int channels)
        {
            int epoch = Series;
            // Only retry after a terminal status proves that a damaged reply ended.
            // Two outstanding -sho replies cannot be distinguished on this wire.
            for (int attempt = 0; attempt < 2; ++attempt)
            {
                if (portLost || !thread_alive || epoch != Series) return false;
                var request = new StoppedRead { Series = epoch, Channels = channels };
                stoppedRead = request;
                try
                {
                    sendCommand(ShowCommand);
                    if (!request.Complete.Task.Wait(timeoutMs))
                    {
                        discardStoppedTail = true;
                        return false;
                    }
                    if (!request.Incomplete) return request.Complete.Task.Result;
                }
                finally { stoppedRead = null; }
            }
            return false;
        }

        /// <summary>Время последнего ответа на `-sho`; <c>DateTime.MinValue</c> — не было.</summary>
        public DateTime LastShowAnswer
        {
            get
            {
                long ms = Interlocked.Read(ref this.lastShowAnswerMs);
                return ms == 0 ? DateTime.MinValue : new DateTime(ms * TimeSpan.TicksPerMillisecond);
            }
        }

        /// <summary>
        /// Строка от прибора: ответ на запрос `-sho` поглощается здесь (поток
        /// чтения), прочие — в очередь строк, как прежде.
        /// </summary>
        internal void OnLineReceived(string str)
        {
            string line = str;
            int cr = line.IndexOf('\r');
            if (cr != -1)
            {
                line = line.Substring(0, cr);
            }
            var request = stoppedRead;
            // A timed-out response must not satisfy the next command or supply
            // an old histogram after BeginSeries. Replies are ordered on the port.
            if (discardStoppedTail)
            {
                if (line == "-ok stopped") return;
                if (line == "-ok" || line == ShowAnswer)
                {
                    filled = 0;
                    discardStoppedTail = false;
                }
            }
            if (request != null && line == "-ok stopped")
            {
                // Both the marker and the blocks are processed on the reader.
                filled = 0;
                request.Started = true;
                return;
            }
            if (ShowAnswer.Equals(line))
            {
                lock (this.showLock)
                {
                    if (this.showSentAtMs != 0)
                    {
                        this.showSentAtMs = 0;
                        Interlocked.Exchange(ref this.lastShowAnswerMs, timeNowMs());
                        return;
                    }
                }
            }
            received_lines.Enqueue(str);
        }

        public static AtomSpectraVCPIn getInstance(string guid)
        {
            return getInstance(guid, out _);
        }

        internal static AtomSpectraVCPIn getInstance(string guid, out bool created)
        {
            lock (instancesLock)
            {
                foreach (AtomSpectraVCPIn s in instances)
                {
                    if (s == null) continue;
                    if (guid.Equals(s.GUID))
                    {
                        created = false;
                        return s;
                    }
                }

                AtomSpectraVCPIn instance = new AtomSpectraVCPIn(guid);
                instances.Add(instance);
                created = true;
                return instance;
            }
        }

        public static void finishAll()
        {
            List<AtomSpectraVCPIn> snapshot;
            lock (instancesLock)
            {
                snapshot = new List<AtomSpectraVCPIn>(instances);
                instances.Clear();
            }
            foreach (AtomSpectraVCPIn s in snapshot)
            {
                if (s != null) s.Dispose();
            }
        }

        private AtomSpectraVCPIn(string guid)
        {
            this.guid = guid;
            Trace.WriteLine("AtomSpectraVCPIn instance created " + guid);
            // Keep a full 8192-bin response even if the reader is descheduled.
            // 32 KiB of counts plus framing, CRC and worst-case byte stuffing.
            port = new SerialPort { ReadBufferSize = 128 * 1024 };
            port.BaudRate = baudrate;
            port.DataBits = 8;
            port.Parity = Parity.None;
            port.StopBits = StopBits.One;
            port.DtrEnable = false;
            port.RtsEnable = false;
            if (name != null) port.PortName = name;
            port.DataReceived += Port_DataReceived;
            readerThread = new Thread(this.run);
            readerThread.Name = "AtomSpectraVCPIn";
            readerThread.IsBackground = true;
            readerThread.Start();

            timer = new Timer(timer_Elapsed, null, Timeout.Infinite, Timeout.Infinite);
            timer.Change(0, Timeout.Infinite);
        }

        private void timer_Elapsed(object state)
        {
            lock (Lock)
            {
                if (!thread_alive) return;
                outcomming.Enqueue(0xff);
                WakeReader();
                timer.Change(1000, Timeout.Infinite);
            }
        }

        public string GUID
        {
            get { return this.guid; }
        }

        public void setPort(string com, int baud_rate)
        {
            this.name = com;
            this.baudrate = baud_rate;
            this.port_name_changed = true;
            try
            {
                //if (port.IsOpen)
                // {
                //    port.DiscardInBuffer();
                //    port.DiscardOutBuffer();
                //    port.Close();
                // }
            }
            catch (Exception)
            {

            }
            WakeReader();
        }

        public void updateConfig(InputDeviceConfig conf)
        {
            if (conf is AtomSpectraDeviceConfig)
            {
                AtomSpectraDeviceConfig config = (AtomSpectraDeviceConfig)conf;
                Trace.WriteLine("Config changed: COM = " + config.ComPortName);
            }
        }

        // One response queue per connection. Keep a live query and its reply
        // together even when the controller clears or stops the measurement.
        internal readonly object CommandSync = new object();

        // Called only under CommandSync and an exclusive port lease. Never replay a
        // pending configuration write on the next instrument after a USB disconnect.
        private int connectionFailures;
        private bool configurationPending;
        internal int ConnectionFailures => Volatile.Read(ref connectionFailures);

        private void DiscardConfigurationBytes()
        {
            while (outcomming.TryDequeue(out _)) { }
        }

        internal string ExchangeConfiguration(string command, int failures)
        {
            lock (Lock)
            {
                if (!thread_alive || portLost || failures != connectionFailures)
                    throw new InvalidOperationException(Resources.VCPCommandPortBusy);
                configurationPending = true;
                sendCommand(command);
            }
            try
            {
                string reply = command == "-inf" || command == "-cal"
                    ? ReadQueryReply(command, 3000) : getCommandOutput(3000);
                if (failures != ConnectionFailures) throw new InvalidOperationException(
                    string.Format(System.Globalization.CultureInfo.InvariantCulture, Resources.ERRAtomSpectraPortLost, name));
                return reply;
            }
            finally
            {
                lock (Lock)
                {
                    DiscardConfigurationBytes();
                    configurationPending = false;
                }
            }
        }

        public void sendCommand(string command)
        {
            Trace.WriteLine("Command sent: " + command);
            byte[] ascii = Encoding.ASCII.GetBytes(command);
            byte[] array = new byte[ascii.Length + 1];
            array[0] = 0x03;
            Array.Copy(ascii, 0, array, 1, ascii.Length);
            string ignore;
            while (received_lines.TryDequeue(out ignore)) ;
            send_packet(array);
        }

        public bool waitForAnswer(string answer, int timeout_ms)
        {
            string reply = ReadMatchingLine(timeout_ms, line => !IsInfoReply(line) && !IsCalibrationReply(line));
            return reply != null && answer.Equals(reply.Split('\r')[0]);
        }

        // A timed-out query can reply after the next command was sent.
        // Skip known data packets, but return a negative acknowledgement immediately.
        private static bool IsInfoReply(string line)
        {
            return line.Contains("RISE ") || line.Contains("T1 ") || line.Contains("VERSION ");
        }

        private static bool IsCalibrationReply(string line)
        {
            int cr = line.IndexOf("\r\n", StringComparison.Ordinal);
            return cr == 8 && uint.TryParse(line.Substring(0, cr),
                System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out _)
                && line.Split(new[] { "\r\n" }, StringSplitOptions.None).Length >= 11;
        }

        // Preserve malformed calibration data for the existing parser and its
        // diagnostics. Only discard a recognisable late information response.
        internal string ReadCalibrationForValidation(int timeoutMs)
        {
            return ReadMatchingLine(timeoutMs, line => !IsInfoReply(line)) ?? string.Empty;
        }

        internal string ReadQueryReply(string command, int timeoutMs)
        {
            if (command == "-inf") return ReadMatchingLine(timeoutMs, IsInfoReply) ?? string.Empty;
            if (command == "-cal") return ReadMatchingLine(timeoutMs, IsCalibrationReply) ?? string.Empty;
            throw new ArgumentException(nameof(command));
        }

        private string ReadMatchingLine(int timeoutMs, Func<string, bool> matches)
        {
            var elapsed = Stopwatch.StartNew();
            do
            {
                if (received_lines.TryDequeue(out string line))
                {
                    if (matches(line)) return line;
                }
                else Thread.Sleep(1);
            } while (elapsed.ElapsedMilliseconds < timeoutMs);
            return null;
        }

        public String getCommandOutput(int timeout_ms)
        {
            long ms = timeNowMs() + timeout_ms;
            string str = null;
            while (!received_lines.TryDequeue(out str) && (timeNowMs() < ms)) Thread.Sleep(1);
            if (str == null) return "";
            int index = str.IndexOf('\r');
            return str;
        }

        private long timeNowMs()
        {
            return DateTime.Now.Ticks / TimeSpan.TicksPerMillisecond;
        }

        private void Port_DataReceived(object sender, SerialDataReceivedEventArgs e)
        {
            WakeReader();
        }

        private void WakeReader()
        {
            try
            {
                onDataReceivedEvent.Set();
            }
            catch (ObjectDisposedException) when (!thread_alive)
            {
                // A notification can already be in flight when the reader exits.
            }
        }

        public ushort crc16(ushort crc, byte data)
        {
            crc = (ushort)(crc ^ data);
            for (byte i = 0; i < 8; ++i)
            {
                if (((ushort)(crc & 0x0001)) != 0)
                    crc = (ushort)((crc >> 1) ^ 0xA001); // polynomial used by MODBUS
                else
                    crc = (ushort)(crc >> 1); // right shift
            }
            return crc;
        }

        public bool search_packet(byte rx_byte)
        {
            if (rx_byte != SHPROTO_START && !inPacket) return false;
            switch (rx_byte)
            {
                case SHPROTO_START: // clear all buffers
                    if (inPacket) filled = 0; // interrupted packet may have been the status
                    inPacket = true;
                    packet.Clear();
                    rx_esc = false;
                    rx_crc = 0xFFFF;
                    packet_length = 0;
                    break;
                case SHPROTO_ESC:
                    rx_esc = true; // set esc status, skip esc byte
                    break;
                case SHPROTO_FINISH: // got packet, mark it to be parsed
                    inPacket = false;
                    if (packet_length < 3 || rx_esc || rx_crc != 0)
                    {
                        filled = 0; // a bad status must not bridge two transmissions
                        return false;
                    }
                    packet_length -= 3;
                    return true;
                default: // just add byte to packet
                    if (rx_esc)
                    {
                        rx_esc = false;
                        rx_byte = (byte)(~rx_byte);
                    }
                    if (packet.Count == MAX_DATA_COUNT)
                    {
                        filled = 0;
                        inPacket = false;
                        return false;
                    }
                    if (packet_length == 0) packet_cmd = rx_byte;
                    else packet.Add(rx_byte);
                    packet_length++;
                    rx_crc = crc16(rx_crc, rx_byte);
                    break;
            }
            return false;
        }

        public void run()
        {
            if (Thread.CurrentThread != readerThread) return;
            try
            {
                ReadPort();
            }
            finally
            {
                try
                {
                    lock (portCleanupLock)
                    {
                        port.DataReceived -= Port_DataReceived;
                        port.Dispose();
                    }
                }
                catch (Exception ex)
                {
                    Trace.WriteLine(ex);
                }
                finally
                {
                    onDataReceivedEvent.Dispose();
                    Trace.WriteLine("AtomSpectraVCPIn thread stopped " + guid);
                }
            }
        }

        // A reset or a new acquisition invalidates even a partially read frame.
        // The reader alone owns the assembly buffer. Only the epoch crosses threads.
        internal void BeginSeries()
        {
            Interlocked.Increment(ref series);
            snapshotRejected = false;
        }

        internal bool SnapshotRejected => snapshotRejected;
        internal int Series => Volatile.Read(ref series);

        private int Word(int i)
        {
            return packet[i] | packet[i + 1] << 8 | packet[i + 2] << 16 | packet[i + 3] << 24;
        }

        private void AddBlock()
        {
            int offset = packet[0] | packet[1] << 8;
            int n = (packet_length - 2) / 4;
            if (offset == 0) filled = 0;
            // After the last channel only status or a new zero offset is unambiguous.
            // A repeated tail may belong to another transmission with a lost prefix.
            if (filled == hystogram.Length)
            {
                filled = 0;
                return;
            }
            // While assembling, allow exact retransmissions but never bridge a gap.
            if (n == 0 || (packet_length - 2) % 4 != 0 || offset + n > hystogram.Length || offset > filled)
            {
                filled = 0;
                return;
            }
            for (int j = 0; j < n; j++)
            {
                int value = Word(2 + j * 4) & 0x7FFFFFF;
                if (offset + j < filled && hystogram[offset + j] != value)
                {
                    filled = 0;
                    return;
                }
                hystogram[offset + j] = value;
            }
            filled = Math.Max(filled, offset + n);
        }

        private void PublishStatus(Func<int> channelCount)
        {
            bool complete = filled == hystogram.Length;
            filled = 0;
            if (discardStoppedTail)
            {
                discardStoppedTail = false;
                return;
            }
            var request = stoppedRead;
            if (!complete || (packet_length != 10 && packet_length < 14))
            {
                Interlocked.Increment(ref rejectedSnapshots);
                snapshotRejected = true;
                if (request != null && request.Started && request.Series == readerSeries)
                {
                    request.Incomplete = true;
                    request.Complete.TrySetResult(false);
                }
                return;
            }
            if (request != null && (!request.Started || request.Series != readerSeries)) return;
            int channels = channelCount();
            if (channels < 0 || (request != null && request.Channels != channels)) return;
            int elapsed = Word(0) & 0x7FFFFFF;
            int rejected = packet_length >= 14 ? Word(10) : 0;
            int[] bins = AtomSpectraRestSpectrum.ChannelsSupported(channels)
                ? AtomSpectraTcpAcquisition.Compress(hystogram, channels) : Array.Empty<int>();
            if (bins == null || rejected < 0 || Regressed(elapsed, rejected))
            {
                Interlocked.Increment(ref rejectedSnapshots);
                snapshotRejected = true;
                return;
            }
            if (readerSeries != Volatile.Read(ref series)) return;
            snapshotRejected = false;
            cpu_load = packet[4] | packet[5] << 8;
            cps = Word(6);
            invalid_pulses = rejected;
            var frame = new AtomSpectraVCPInDataReadyArgs(bins, cpu_load, elapsed, rejected) { Series = readerSeries };
            hystogram.CopyTo(previousRaw, 0);
            previousSeconds = elapsed;
            previousRejected = rejected;
            DataReady?.Invoke(this, frame);
            // The controller must have latched the snapshot before Stop can detach.
            request?.Complete.TrySetResult(bins.Length > 0);
        }

        private bool Regressed(int elapsed, int rejected)
        {
            if (previousSeconds < 0) return false;
            if (elapsed < previousSeconds || rejected < previousRejected) return true;
            for (int i = 0; i < hystogram.Length; i++)
                if (hystogram[i] < previousRaw[i]) return true;
            return false;
        }

        internal void ReceiveBytes(byte[] data, int count, Func<int> channelCount)
        {
            for (int i = 0; i < count && thread_alive; i++)
            {
                int epoch = Volatile.Read(ref series);
                if (readerSeries != epoch)
                {
                    readerSeries = epoch;
                    filled = 0;
                    inPacket = false;
                    previousSeconds = -1;
                }
                if (!search_packet(data[i])) continue;
                if (packet_cmd == 0x01)
                {
                    if (packet_length < 6) filled = 0;
                    else AddBlock();
                }
                else if (packet_cmd == 0x04) PublishStatus(channelCount);
                else if (packet_cmd == 0x03)
                {
                    string line = Encoding.ASCII.GetString(packet.ToArray(), 0, packet_length);
                    Trace.WriteLine("Line received: " + line);
                    OnLineReceived(line);
                }
            }
        }

        private void ReadPort()
        {
            Func<int> channels = () => DeviceConfigManager.GetInstance().DeviceConfigMap.TryGetValue(GUID, out var config)
                ? config.NumberOfChannels : -1;
            byte[] tx_buffer = new byte[1024];
            State state = State.Connecting;
            while (thread_alive)
            {
                if (port_name_changed)
                {
                    port_name_changed = false;
                    state = State.Connecting;
                }

                if (state == State.Connecting)
                {
                    try
                    {
                        if (port.IsOpen) port.Close();
                        if (name != null)
                        {
                            port.PortName = this.name;
                            port.BaudRate = this.baudrate;
                            port.Open();
                            state = State.Connected;
                            this.OnPortOpened();
                        }
                        else
                        {
                            throw new Exception(Resources.ERREmptyPortName);
                        }
                    }
                    catch (Exception)
                    {
                        try
                        {
                            port.Close();
                        }
                        catch (Exception)
                        {

                        }
                        Thread.Sleep(100);
                        continue;
                    }
                }
                else if (state == State.Connected)
                {
                    try
                    {
                        byte b;
                        int size = 0;
                        while (outcomming.TryDequeue(out b))
                        {
                            tx_buffer[size++] = b;
                            if (size >= tx_buffer.Length)
                            {
                                port.Write(tx_buffer, 0, tx_buffer.Length);
                                //port.Flush();
                                size = 0;
                            }
                        }
                        port.Write(tx_buffer, 0, size);

                        onDataReceivedEvent.Reset();
                        int incoming = Math.Min(port.BytesToRead, input_buffer.Length);
                        if (incoming == 0)
                        {
                            if (thread_alive && outcomming.IsEmpty) onDataReceivedEvent.WaitOne();
                            continue;
                        }
                        int read = port.Read(input_buffer, 0, incoming);
                        ReceiveBytes(input_buffer, read, channels);
                    }
                    catch (Exception ex)
                    {
                        state = State.Connecting;
                        // `AMBER166`: признак «порт потерян» для строки состояния;
                        //   набор не останавливается, порт переоткрывается выше.
                        this.OnReadFailure(ex);
                        if (PortFailure != null) PortFailure(this, null);
                    }
                }
            }
        }

        private void send_packet(byte[] data)
        {
            lock (Lock)
            {
                if (!thread_alive) return;
                ushort packet_crc = 0xFFFF;
                outcomming.Enqueue(0xFF);
                outcomming.Enqueue(SHPROTO_START);
                foreach (byte d in data)
                {
                    packet_crc = crc16(packet_crc, d);
                    add2buff_escape(d);
                }
                add2buff_escape((byte)(packet_crc & 0xff));
                add2buff_escape((byte)(packet_crc >> 8));
                outcomming.Enqueue(SHPROTO_FINISH);
                WakeReader();
            }
        }

        public double CPS
        {
            get { return (double)this.cps; }
        }

        private void add2buff_escape(byte tx_byte)
        {
            if (tx_byte == SHPROTO_ESC || tx_byte == SHPROTO_START || tx_byte == SHPROTO_FINISH)
            {
                outcomming.Enqueue(SHPROTO_ESC);
                outcomming.Enqueue((byte)((~tx_byte) & 0xFF));
            }
            else
            {
                outcomming.Enqueue(tx_byte);
            }
        }

        public int InvalidPulses
        {
            get { return invalid_pulses; }
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref disposed, 1) != 0) return;
            lock (instancesLock)
            {
                instances.Remove(this);
            }
            lock (Lock)
            {
                thread_alive = false;
                timer.Dispose();
                WakeReader();
            }
            if (Thread.CurrentThread == readerThread) return;
            ThreadPool.QueueUserWorkItem(_ => InterruptPortIo());
            // If I/O takes longer to unwind, the reader still owns its wait handle.
            if (!readerThread.Join(5000))
            {
                Trace.WriteLine("AtomSpectraVCPIn reader thread did not stop within 5s");
            }
        }

        private void InterruptPortIo()
        {
            lock (portCleanupLock)
            {
                try
                {
                    if (port.IsOpen) port.Close();
                }
                catch (Exception ex)
                {
                    Trace.WriteLine(ex);
                }
            }
        }

        public event EventHandler<AtomSpectraVCPInDataReadyArgs> DataReady;
        public event EventHandler<EventArgs> PortFailure;
    }

    public class AtomSpectraVCPInDataReadyArgs : EventArgs
    {
        private int[] hystogram;
        private int cpu_load;
        private int elapsed_time;
        private int invalid_pulses;

        internal int Series { get; set; }

        public int InvalidPulses
        {
            get { return this.invalid_pulses; }
        }

        public int[] Hystogram
        {
            get { return hystogram; }
        }

        public int ElapsedTime
        {
            get { return elapsed_time; }
        }

        public int CPULoad
        {
            get { return cpu_load; }
        }

        public AtomSpectraVCPInDataReadyArgs(int[] hyst, int cpu_load, int elapsed_time, int invalid_pulses)
        {
            this.hystogram = hyst;
            this.invalid_pulses = invalid_pulses;
            this.elapsed_time = elapsed_time;
            this.cpu_load = cpu_load;
        }
    }
}
