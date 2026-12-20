using System;
using System.Collections.Generic;
using System.Globalization;
using System.Net;

namespace BecquerelMonitor
{
    internal static class AtomSpectraBoardLocator
    {
        internal enum Place { Known, Learned, Moved, OtherBoard, Unknown }

        internal static Func<AtomSpectraRestClient, string> ReadMac = AtomSpectraBoardMac.Read;
        internal static Func<List<AtomSpectraBoardEntry>> Browse = AtomSpectraDnsSd.Browse;

        internal static Place LocateForCommand(AtomSpectraTcpDeviceConfig config)
        {
            var place = Locate(config);
            if (!config.RestModelUnknown || place == Place.OtherBoard) return place;

            // Retry discovery before accepting the address. A newly recognized board
            // must confirm its MAC even if the first probe saw only ARP or timed out.
            var client = ClientOf(config);
            if (client == null) return place;
            ReadNetwork(client, config);
            if (!config.RequiresDeviceMac) return place;
            ReadMac(client);
            if (client.DeviceMac == null) return Place.Unknown;
            if (AtomSpectraBoardMac.Normalize(config.BoardMac) == null)
            {
                config.BoardMac = client.DeviceMac;
                return Place.Learned;
            }
            if (AtomSpectraBoardMac.Compare(config.BoardMac, client.DeviceMac) != AtomSpectraBoardMac.Match.Same)
                return Place.Unknown;
            return place == Place.Unknown ? Place.Known : place;
        }

        internal static Place Locate(AtomSpectraTcpDeviceConfig config)
        {
            config.RestModelUnknown = config.Transport == AtomSpectraTransport.Rest && !config.RequiresDeviceMac;
            var client = ClientOf(config);
            string actual = client == null ? null : ReadMac(client);

            // A direct legacy device may supply only an ARP address. Check the
            // firmware contract before ever adopting that interface address.
            if (config.Transport == AtomSpectraTransport.Rest && !config.RequiresDeviceMac
                && client != null && client.DeviceMac == null
                && AtomSpectraBoardMac.Compare(config.BoardMac, actual) != AtomSpectraBoardMac.Match.Other
                && (client.DeviceAnswered || (actual != null && AtomSpectraBoardMac.Normalize(config.BoardMac) == null)))
                ReadNetwork(client, config);
            if (config.RequiresDeviceMac) actual = client?.DeviceMac;
            bool learning = AtomSpectraBoardMac.Normalize(config.BoardMac) == null;
            if (config.Transport == AtomSpectraTransport.Rest && client?.DeviceMac != null &&
                (learning || AtomSpectraBoardMac.Compare(config.BoardMac, actual) == AtomSpectraBoardMac.Match.Same))
            {
                config.BoardMac = actual;
                var primary = ReadNetwork(client, config);
                if (config.HasLanWifi && primary == "lan" && TryInterface(config, config.WaveshareLan))
                    return Place.Moved;
                return learning ? Place.Learned : Place.Known;
            }

            // MAC not yet recorded in the profile
            if (AtomSpectraBoardMac.Normalize(config.BoardMac) == null)
            {
                if (actual == null)
                    return Place.Unknown;
                config.BoardMac = actual;
                return Place.Learned;
            }

            var match = AtomSpectraBoardMac.Compare(config.BoardMac, actual);
            if (match == AtomSpectraBoardMac.Match.Same)
                return Place.Known;

            if (config.HasLanWifi && (TryInterface(config, config.WaveshareLan) ||
                TryInterface(config, config.WaveshareWifi))) return Place.Moved;

            // Try to locate the board elsewhere on the local network
            // a name stays a name when the board just did not answer
            if ((!config.RequiresDeviceMac || CanSwitch(config)) && CanMove(config) && (match == AtomSpectraBoardMac.Match.Other || AddressIsIp(config)))
            {
                AtomSpectraBoardEntry entry = null;
                try
                {
                    var boards = Browse();
                    if (config.RequiresDeviceMac)
                    {
                        foreach (var board in boards)
                            if (AtomSpectraBoardMac.Compare(config.BoardMac, board.Mac) == AtomSpectraBoardMac.Match.Same
                                && TryInterface(config, board.Address)) return Place.Moved;
                    }
                    else entry = AtomSpectraBoardMac.Find(boards, config.BoardMac);
                }
                catch
                {
                    // Browse failure counts as nothing found
                }

                if (entry != null && (config.Transport == AtomSpectraTransport.Rest
                    ? VerifyMove(config, entry, false) : Move(config, entry)))
                {
                    AtomSpectraTcpLog.Info("Session", "the board of the profile was found at " + entry.Address);
                    return Place.Moved;
                }
            }

            if (match == AtomSpectraBoardMac.Match.Other)
                return Place.OtherBoard;
            return Place.Unknown;
        }

        private static string LocalAddress(string value)
        {
            IPAddress ip;
            if (!IPAddress.TryParse(value, out ip) || ip.ToString() != value) return null;
            var b = ip.GetAddressBytes();
            return b.Length == 4 && (b[0] == 10 || b[0] == 172 && b[1] >= 16 && b[1] <= 31
                || b[0] == 192 && b[1] == 168) ? value : null;
        }

        internal static Func<AtomSpectraRestClient, string> ReadSystem = client =>
        {
            var reply = client.Get("/api/system", 3000, "mac");
            return reply.Ok ? reply.Body : null;
        };

        internal static Func<AtomSpectraRestClient, string> ReadStatus = client =>
        {
            var reply = client.Get("/api/status", 3000, "mac");
            return reply.Ok ? reply.Body : null;
        };

        private static Dictionary<string, object> ParseObject(string body)
        {
            if (string.IsNullOrEmpty(body)) return null;
            try { return AtomSpectraJson.Parse(body) as Dictionary<string, object>; }
            catch (FormatException) { return null; }
        }

        private static bool Usable(Dictionary<string, object> data)
        {
            return data != null && (!data.ContainsKey("ok") || AtomSpectraJson.GetBool(data, "ok", false))
                && string.IsNullOrEmpty(AtomSpectraJson.GetString(data, "error"));
        }

        private static string Firmware(Dictionary<string, object> data)
        {
            string value = AtomSpectraJson.GetString(data, "fw_version");
            return AtomSpectraFirmware.TryParse(value, out _, out _, out _) ? value : null;
        }

        private static bool Explicit(Dictionary<string, object> data)
        {
            return data != null && (data.ContainsKey("board_type") || data.ContainsKey("capabilities"));
        }

        internal static string ReadNetwork(AtomSpectraRestClient client, AtomSpectraTcpDeviceConfig config,
            Dictionary<string, object> status = null)
        {
            var system = ParseObject(ReadSystem(client));
            if (!Usable(system)) system = null;
            // Prefer system as one snapshot. Status can advertise the same contract
            // when system is unavailable or only provides network addresses.
            if (!Explicit(system) && status == null) status = ParseObject(ReadStatus(client));
            if (!Usable(status)) status = null;
            var identity = Explicit(system) ? system : Explicit(status) ? status : null;
            string systemVersion = Firmware(system), statusVersion = Firmware(status);
            string fw = systemVersion ?? statusVersion;
            // Neither a timeout nor an unrelated JSON error object revokes a previously
            // verified capability. A valid legacy version or either explicit field does.
            if (identity == null && fw == null) return null;
            // A newer contract may have been present on just one endpoint. Do not
            // re-enable legacy features until both endpoints confirm its removal.
            if (identity == null && (config.BoardType != null || config.BoardCapabilities != null)
                && (systemVersion == null || statusVersion == null)) return null;
            config.RestModelUnknown = false;
            config.BoardType = config.BoardCapabilities = null;
            config.WaveshareFirmware = null;
            if (identity != null)
            {
                config.BoardType = AtomSpectraJson.GetString(identity, "board_type") == AtomSpectraTcpDeviceConfig.WaveshareType
                    ? AtomSpectraTcpDeviceConfig.WaveshareType : "";
                var features = AtomSpectraJson.GetArray(identity, "capabilities");
                var known = new List<string>();
                if (features != null && features.TrueForAll(item => item is string))
                {
                    if (features.Contains("lan_wifi")) known.Add("lan_wifi");
                    if (features.Contains("sd_archive")) known.Add("sd_archive");
                }
                config.BoardCapabilities = string.Join(" ", known);
            }
            else if (AtomSpectraTcpDeviceConfig.IsWaveshareVersion(fw))
                config.WaveshareFirmware = fw;
            if (!config.HasLanWifi)
            {
                config.WaveshareLan = config.WaveshareWifi = null;
                return null;
            }
            // An unplugged interface reports an empty address. Retain the last known
            // location for reconnection, but never switch without checking its MAC.
            config.WaveshareLan = LocalAddress(AtomSpectraJson.GetString(system, "eth_ip")) ?? config.WaveshareLan;
            config.WaveshareWifi = LocalAddress(AtomSpectraJson.GetString(system, "wifi_ip")) ?? config.WaveshareWifi;
            return AtomSpectraJson.GetString(system, "net_primary");
        }

        private static bool CanSwitch(AtomSpectraTcpDeviceConfig config)
        {
            Uri uri;
            if (config.RestAuthKind != AtomSpectraRestAuth.None ||
                !Uri.TryCreate(config.EffectiveRestUrl(), UriKind.Absolute, out uri) ||
                uri.Scheme != "http" || uri.Port != 80 || uri.PathAndQuery != "/" ||
                uri.UserInfo.Length != 0 || uri.Fragment.Length != 0 || LocalAddress(uri.Host) == null) return false;
            return config.RestNoProxy || WebRequest.DefaultWebProxy == null || WebRequest.DefaultWebProxy.IsBypassed(uri);
        }

        private static bool TryInterface(AtomSpectraTcpDeviceConfig config, string address)
        {
            if (LocalAddress(address) == null || address == AddressHost(config) || !CanSwitch(config)) return false;
            return VerifyMove(config, new AtomSpectraBoardEntry { Address = address, HttpPort = 80 }, true);
        }

        // Even a pre-upgrade REST profile can discover a Waveshare through mDNS.
        // Leave the original address intact until the candidate confirms its identity.
        private static bool VerifyMove(AtomSpectraTcpDeviceConfig config, AtomSpectraBoardEntry entry, bool directOnly)
        {
            var candidate = (AtomSpectraTcpDeviceConfig)config.Clone();
            if (!Move(candidate, entry) || (directOnly && !CanSwitch(candidate))) return false;
            var probe = ClientOf(candidate);
            if (probe == null) return false;
            string actual = ReadMac(probe);
            if (AtomSpectraBoardMac.Compare(config.BoardMac, actual) != AtomSpectraBoardMac.Match.Same) return false;
            // A legacy profile has no verified model to carry across addresses.
            candidate.RestModelUnknown = !candidate.RequiresDeviceMac;
            ReadNetwork(probe, candidate);
            if ((directOnly || candidate.RequiresDeviceMac || candidate.RestModelUnknown) &&
                AtomSpectraBoardMac.Compare(config.BoardMac, probe.DeviceMac) != AtomSpectraBoardMac.Match.Same) return false;
            if (config.HasLanWifi && !candidate.HasLanWifi) return false;
            config.TakeBoardPlace(candidate);
            return true;
        }

        internal static AtomSpectraRestClient ClientOf(AtomSpectraTcpDeviceConfig config)
        {
            if (config.Transport == AtomSpectraTransport.Rest ||
                (config.Transport == AtomSpectraTransport.TcpBridge && config.RestUrlIsTcpHost()))
            {
                if (string.IsNullOrEmpty(config.Host) && string.IsNullOrEmpty(config.RestUrl))
                    return null;
                string error;
                return config.CreateRestClient(out error);
            }

            // TcpBridge whose RestUrl belongs to a different board
            if (string.IsNullOrEmpty(config.Host))
                return null;
            var client = new AtomSpectraRestClient(config.Host, config.RestPort);
            client.UseSystemProxy = !config.RestNoProxy;
            return client;
        }

        private static bool CanMove(AtomSpectraTcpDeviceConfig config)
        {
            if (config.Transport == AtomSpectraTransport.TcpBridge)
                return true;

            if (config.RestAuthKind != AtomSpectraRestAuth.None) return false;
            // Rest: a proxy, a path or a name of the user's own network in front of the board is never replaced
            if (string.IsNullOrWhiteSpace(config.RestUrl))
                return true;

            try
            {
                var uri = new Uri(config.RestUrl);
                return uri.Scheme == Uri.UriSchemeHttp && uri.AbsolutePath == "/" && (AddressIsIp(config) || uri.Host.EndsWith(".local", StringComparison.OrdinalIgnoreCase));
            }
            catch (UriFormatException)
            {
                return false;
            }
        }

        private static string AddressHost(AtomSpectraTcpDeviceConfig config)
        {
            if (config.Transport == AtomSpectraTransport.Rest && !string.IsNullOrWhiteSpace(config.RestUrl))
            {
                Uri uri;
                return Uri.TryCreate(config.RestUrl, UriKind.Absolute, out uri) ? uri.Host : "";
            }
            return (config.Host ?? "").Trim();
        }

        private static bool AddressIsIp(AtomSpectraTcpDeviceConfig config)
        {
            IPAddress ip;
            return IPAddress.TryParse(AddressHost(config), out ip);
        }

        private static bool Move(AtomSpectraTcpDeviceConfig config, AtomSpectraBoardEntry entry)
        {
            if (config.Transport == AtomSpectraTransport.TcpBridge)
            {
                bool wasRestUrlTcpHost = config.RestUrlIsTcpHost();
                bool hostChanges = entry.Address != config.Host;
                bool portChanges = entry.BridgePort > 0 && entry.BridgePort != config.TcpPort;
                if (!hostChanges && !portChanges)
                    return false;

                config.Host = entry.Address;
                if (entry.BridgePort > 0)
                    config.TcpPort = entry.BridgePort;

                if (wasRestUrlTcpHost && !string.IsNullOrEmpty(config.RestUrl))
                {
                    try
                    {
                        var builder = new UriBuilder(config.RestUrl);
                        builder.Host = entry.Address;
                        config.RestUrl = builder.Uri.AbsoluteUri;
                    }
                    catch (UriFormatException)
                    {
                        // RestUrl was malformed; leave it unchanged
                    }
                }

                return true;
            }

            // Rest with no explicit URL
            if (string.IsNullOrWhiteSpace(config.RestUrl))
            {
                bool hostChanges = entry.Address != config.Host;
                bool portChanges = entry.HttpPort > 0 && entry.HttpPort != config.RestPort;
                if (!hostChanges && !portChanges)
                    return false;

                config.Host = entry.Address;
                if (entry.HttpPort > 0)
                    config.RestPort = entry.HttpPort;
                return true;
            }

            // Rest with a URL: rebuild host and port
            try
            {
                var oldUri = new Uri(config.RestUrl);
                int newPort = entry.HttpPort > 0 ? entry.HttpPort : oldUri.Port;

                if (oldUri.Port != newPort && oldUri.Port != 80) return false;   // not the port of a board: a proxy

                if (entry.Address == oldUri.Host && newPort == oldUri.Port)
                    return false;

                var builder = new UriBuilder(config.RestUrl);
                builder.Host = entry.Address;
                builder.Port = newPort;

                // Host tracked the URL host; keep them in sync
                if (string.Equals(config.Host, oldUri.Host, StringComparison.OrdinalIgnoreCase))
                    config.Host = entry.Address;

                config.RestUrl = builder.Uri.AbsoluteUri;
                return true;
            }
            catch (UriFormatException)
            {
                return false;
            }
        }
    }
}
