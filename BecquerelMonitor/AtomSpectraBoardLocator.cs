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

        internal static Place Locate(AtomSpectraTcpDeviceConfig config)
        {
            var client = ClientOf(config);
            string actual = client == null ? null : ReadMac(client);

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

            // Try to locate the board elsewhere on the local network
            // a name stays a name when the board just did not answer
            if (CanMove(config) && (match == AtomSpectraBoardMac.Match.Other || AddressIsIp(config)))
            {
                AtomSpectraBoardEntry entry = null;
                try
                {
                    entry = AtomSpectraBoardMac.Find(Browse(), config.BoardMac);
                }
                catch
                {
                    // Browse failure counts as nothing found
                }

                if (entry != null && Move(config, entry))
                {
                    AtomSpectraTcpLog.Info("Session", "the board of the profile was found at " + entry.Address);
                    return Place.Moved;
                }
            }

            if (match == AtomSpectraBoardMac.Match.Other)
                return Place.OtherBoard;
            return Place.Unknown;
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
