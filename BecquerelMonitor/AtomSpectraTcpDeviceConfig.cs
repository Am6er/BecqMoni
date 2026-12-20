using System;
using System.Globalization;

namespace BecquerelMonitor
{
    public enum AtomSpectraTransport { TcpBridge, Rest }

    // Settings of an Atom Spectra analyzer reached over TCP through a Wi-Fi bridge board
    // (atomspectra-waterfall-esp32, port 8234) instead of a COM port.
    // The class name is the XML element name in device config files: never rename it.
    public partial class AtomSpectraTcpDeviceConfig : InputDeviceConfig
    {
        public const string DeviceTypeId = "AtomSpectraTCP";
        public const int DefaultTcpPort = 8234;

        private string host = "";
        private int tcpPort = DefaultTcpPort;
        private double deadTime = 0;
        public const int DefaultRestPort = 80, DefaultRestPollSeconds = 10, MinRestPollSeconds = 1, MaxRestPollSeconds = 60;
        private AtomSpectraTransport transport = AtomSpectraTransport.TcpBridge;
        private int restPort = DefaultRestPort;
        private int restPollSeconds = DefaultRestPollSeconds;
        private int restLimitSeconds;

        // REST: the whole board URL (scheme, host, port, path prefix); empty = http://Host[:RestPort]/.
        public string RestUrl { get; set; } = "";
        // The MAC of the board this profile belongs to, kept at the first connection; empty = not known yet. The address may change, the MAC does not.
        public string BoardMac { get; set; } = "";
        // Older XML profiles have only firmware and addresses. Null capability metadata means
        // legacy firmware. An explicit empty list is stored as an empty XML element.
        public string WaveshareFirmware { get; set; }
        public string WaveshareLan { get; set; }
        public string WaveshareWifi { get; set; }
        public string BoardType { get; set; }
        public string BoardCapabilities { get; set; }
        // Transient result of discovery, never written into the profile.
        internal bool RestModelUnknown { get; set; }
        internal const string WaveshareType = "waveshare-esp32-s3-eth";
        private bool LegacyWaveshare => BoardType == null && BoardCapabilities == null && IsWaveshareVersion(WaveshareFirmware);
        internal bool IsWaveshare => Transport == AtomSpectraTransport.Rest && (BoardType == WaveshareType || LegacyWaveshare);
        internal bool? StopModel => RestModelUnknown ? (bool?)null : IsWaveshare;
        internal bool HasLanWifi => HasCapability("lan_wifi");
        internal bool HasSdArchive => HasCapability("sd_archive");
        internal bool RequiresDeviceMac => Transport == AtomSpectraTransport.Rest &&
            (BoardType != null || BoardCapabilities != null || LegacyWaveshare);

        private bool HasCapability(string feature)
        {
            return Transport == AtomSpectraTransport.Rest && (LegacyWaveshare ||
                (BoardCapabilities != null && Array.IndexOf(BoardCapabilities.Split(' '), feature) >= 0));
        }

        internal static bool IsWaveshareVersion(string version)
        {
            int major, minor, patch;
            return AtomSpectraFirmware.TryParse(version, out major, out minor, out patch)
                && version.IndexOf("-ws-s3-eth-", StringComparison.OrdinalIgnoreCase) > 0;
        }

        internal void ForgetBoard()
        {
            BoardMac = "";
            BoardType = BoardCapabilities = null;
            WaveshareFirmware = WaveshareLan = WaveshareWifi = null;
        }

        // Never send a POST (several observers of one board).
        public bool RestObserveOnly { get; set; }
        // Board-side limit for OUR new acquisition (-sta N), s; 0 = none. Never sent when joining.
        public int RestLimitSeconds { get { return restLimitSeconds; } set { restLimitSeconds = Math.Max(0, value); } }
        // The system proxy is used unless this is set.
        public bool RestNoProxy { get; set; }
        // Authorization for a proxy in front of the board; the secret is stored DPAPI-protected (CurrentUser).
        public AtomSpectraRestAuth RestAuthKind { get; set; }
        public string RestAuthUser { get; set; } = "";
        public string RestAuthSecretProtected { get; set; } = "";

        public string Host
        {
            get { return host; }
            set
            {
                host = value == null ? "" : value.Trim();
            }
        }

        // A DNS name or an IPv4/IPv6 address without port or scheme ("192.168.0.50:8234" and "http://..." are refused).
        public static bool IsValidHost(string host)
        {
            return !string.IsNullOrWhiteSpace(host) && Uri.CheckHostName(host.Trim()) != UriHostNameType.Unknown;
        }

        public int TcpPort
        {
            get { return tcpPort; }
            set
            {
                tcpPort = Math.Max(1, Math.Min(65535, value));
            }
        }

        // Transport: TCP bridge (default, so old configs load as before) or the board's REST API.
        public AtomSpectraTransport Transport { get { return transport; } set { transport = value; } }
        public int RestPort { get { return restPort; } set { restPort = Math.Max(1, Math.Min(65535, value)); } }

        // Polling period, s: 1..60, default 10 (Albert's decision). An out-of-range value from an old file is clamped and logged.
        public int RestPollSeconds
        {
            get { return restPollSeconds; }
            set
            {
                int clamped = Math.Max(MinRestPollSeconds, Math.Min(MaxRestPollSeconds, value));
                if (clamped != value) AtomSpectraTcpLog.Warn("Session", "RestPollSeconds " + value.ToString(CultureInfo.InvariantCulture) + " is out of 1..60, set to " + clamped.ToString(CultureInfo.InvariantCulture));
                restPollSeconds = clamped;
            }
        }

        // Seconds; read from the device's -inf answer on connect (AtomSpectraDeviceConfig.DeadTimeFromInfo), as the COM type does.
        public double DeadTimeValue
        {
            get { return deadTime; }
            set { deadTime = value; }
        }

        public AtomSpectraTcpDeviceConfig()
        {
        }

        public AtomSpectraTcpDeviceConfig(AtomSpectraTcpDeviceConfig other)
        {
            host = other.host;
            tcpPort = other.tcpPort;
            deadTime = other.deadTime;
            transport = other.transport;
            restPort = other.restPort;
            restPollSeconds = other.restPollSeconds;
            restLimitSeconds = other.restLimitSeconds;
            RestUrl = other.RestUrl;
            BoardMac = other.BoardMac;
            RestModelUnknown = other.RestModelUnknown;
            BoardType = other.BoardType;
            BoardCapabilities = other.BoardCapabilities;
            WaveshareFirmware = other.WaveshareFirmware;
            WaveshareLan = other.WaveshareLan;
            WaveshareWifi = other.WaveshareWifi;
            RestObserveOnly = other.RestObserveOnly;
            RestNoProxy = other.RestNoProxy;
            RestAuthKind = other.RestAuthKind;
            RestAuthUser = other.RestAuthUser;
            RestAuthSecretProtected = other.RestAuthSecretProtected;
        }

        public override InputDeviceConfig Clone()
        {
            return new AtomSpectraTcpDeviceConfig(this);
        }

        public override double DeadTime()
        {
            return deadTime;
        }
    }
}
