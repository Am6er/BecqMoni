using BecquerelMonitor.Properties;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO.Ports;
using System.Text;
using System.Threading;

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
        private int[] hystogram_buffered = new int[8192];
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
            port = new SerialPort();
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
                    if (packet_length < 3 || rx_esc || rx_crc != 0) return false;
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

        private void ReadPort()
        {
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
                    inPacket = false;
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

                        int incoming = port.BytesToRead;
                        if (incoming == 0)
                        {
                            onDataReceivedEvent.Reset();
                            if (thread_alive) onDataReceivedEvent.WaitOne();
                        }
                        if (!thread_alive) break;
                        if (incoming > input_buffer.Length) incoming = input_buffer.Length;
                        port.Read(input_buffer, 0, incoming);
                        for (int i = 0; i < incoming && thread_alive; i++)
                        {
                            if (!search_packet(input_buffer[i])) continue;
                            if (packet_cmd == 0x01) //hystogram
                            {
                                if (packet_length < 2) continue;
                                int offset = packet[0] | (packet[1] << 8);
                                int count = (packet_length - 2) / 4;
                                for (int j = 0; j < count; j++)
                                {
                                    int index = offset + j;
                                    if (index < hystogram.Length)
                                    {
                                        int value = packet[j * 4 + 2] | (packet[j * 4 + 3] << 8) | (packet[j * 4 + 4] << 16) | (packet[j * 4 + 5] << 24);
                                        hystogram[index] = value & 0x7FFFFFF;
                                    }
                                }
                            }
                            else if (packet_cmd == 0x04) //elapsed time
                            {
                                if (packet_length < 10) continue;
                                int elapsed_time = (packet[0] | (packet[1] << 8) | (packet[2] << 16) | (packet[3] << 24));
                                elapsed_time &= 0x7FFFFFF;
                                cpu_load = packet[4] | (packet[5] << 8);
                                cps = packet[6] | (packet[7] << 8) | (packet[8] << 16) | (packet[9] << 24);
                                // packet_length excludes both CRC bytes.
                                if (packet_length >= 14)
                                {
                                    invalid_pulses = (packet[10] | (packet[11] << 8) | (packet[12] << 16) | (packet[13] << 24));
                                }
                                //elapsed_time_static = elapsed_time;
                                //cps_static = cps;
                                hystogram.CopyTo(hystogram_buffered, 0);
                                // TryGetValue: the UI thread can Remove/Add configs while
                                // this reader thread runs; a missing GUID used to throw
                                // KeyNotFoundException, swallowed as a bogus "PortFailure".
                                DeviceConfigInfo deviceConfigInfo;
                                if (!DeviceConfigManager.GetInstance().DeviceConfigMap.TryGetValue(GUID, out deviceConfigInfo))
                                {
                                    continue;
                                }
                                int channels = deviceConfigInfo.NumberOfChannels;
                                if (!AtomSpectraRestSpectrum.ChannelsSupported(channels))
                                {
                                    // The controller stops on an incompatible snapshot length.
                                    DataReady?.Invoke(this, new AtomSpectraVCPInDataReadyArgs(Array.Empty<int>(), cpu_load, elapsed_time, invalid_pulses));
                                    continue;
                                }
                                if (channels < hystogram_buffered.Length)
                                {
                                    int[] hystogram_compress = new int[channels];
                                    int mul = hystogram_buffered.Length / channels;
                                    try
                                    {
                                        for (int ch = 0; ch < channels; ch++)
                                        {
                                            for (int cch = 0; cch < mul; cch++)
                                            {
                                                hystogram_compress[ch] += hystogram_buffered[ch * mul + cch];
                                            }
                                        }
                                    } catch (Exception ex)
                                    {
                                        Trace.WriteLine(ex);
                                    }
                                    if (DataReady != null) DataReady(this, new AtomSpectraVCPInDataReadyArgs(hystogram_compress, cpu_load, elapsed_time, invalid_pulses));
                                } else
                                {
                                    // Hand the subscribers their own COPY: the handler runs
                                    // deferred via SynchronizationContext.Post, while
                                    // hystogram_buffered is overwritten every second - a busy
                                    // UI used to receive a torn histogram (the compressed
                                    // branch above already passes a fresh array).
                                    if (DataReady != null) DataReady(this, new AtomSpectraVCPInDataReadyArgs((int[])hystogram_buffered.Clone(), cpu_load, elapsed_time, invalid_pulses));
                                }
                            }
                            else if (packet_cmd == 0x03) //printf
                            {
                                byte[] arr = new byte[packet_length];
                                packet.CopyTo(0, arr, 0, packet_length);
                                string str = Encoding.ASCII.GetString(arr, 0, packet_length);
                                Trace.WriteLine("Line received: " + str);
                                // `AMBER166`: ответ на `-sho` поглощается здесь.
                                this.OnLineReceived(str);
                            }
                        }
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
