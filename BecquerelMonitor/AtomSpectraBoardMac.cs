using System;
using System.Collections.Generic;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;

namespace BecquerelMonitor
{
    internal static class AtomSpectraBoardMac
    {
        internal enum Match { Same, Other, Unknown }

        const int RequestMs = 3000;

        internal static Func<IPAddress, byte[]> Arp = SendArp;

        internal static string Normalize(string text)
        {
            if (text == null)
                return null;

            text = text.Trim();
            char[] hex;

            if (text.Length == 12)
            {
                for (int i = 0; i < 12; i++)
                {
                    if (!IsHex(text[i]))
                        return null;
                }
                hex = text.ToCharArray();
            }
            else if (text.Length == 17)
            {
                char sep = text[2];
                if (sep != ':' && sep != '-')
                    return null;

                hex = new char[12];
                int h = 0;
                for (int i = 0; i < 6; i++)
                {
                    int idx = i * 3;
                    if (i < 5 && text[idx + 2] != sep)
                        return null;
                    char a = text[idx];
                    char b = text[idx + 1];
                    if (!IsHex(a) || !IsHex(b))
                        return null;
                    hex[h++] = a;
                    hex[h++] = b;
                }
            }
            else
            {
                return null;
            }

            // Reject all-zero address
            bool allZero = true;
            for (int i = 0; i < 12; i++)
            {
                if (hex[i] != '0')
                {
                    allZero = false;
                    break;
                }
            }
            if (allZero)
                return null;

            // Reject multicast/broadcast: lowest bit of first octet set
            int firstByte = (HexVal(hex[0]) << 4) | HexVal(hex[1]);
            if ((firstByte & 0x01) != 0)
                return null;

            // Build canonical upper-case form with colon separators
            StringBuilder sb = new StringBuilder(17);
            for (int i = 0; i < 12; i++)
            {
                if (i > 0 && (i & 1) == 0)
                    sb.Append(':');
                sb.Append(char.ToUpperInvariant(hex[i]));
            }
            return sb.ToString();
        }

        internal static string FromDevice(string json)
        {
            if (json == null)
                return null;

            object parsed;
            try
            {
                parsed = AtomSpectraJson.Parse(json);
            }
            catch (FormatException)
            {
                return null;
            }

            Dictionary<string, object> obj = parsed as Dictionary<string, object>;
            if (obj == null)
                return null;

            string mac = AtomSpectraJson.GetString(obj, "mac");
            if (mac == null)
                return null;

            return Normalize(mac);
        }

        internal static string FromAddress(string host)
        {
            if (string.IsNullOrEmpty(host))
                return null;

            IPAddress address;
            if (IPAddress.TryParse(host, out address))
            {
                // already a literal IP
            }
            else
            {
                IPAddress[] addrs;
                try
                {
                    addrs = Dns.GetHostAddresses(host);
                }
                catch (SocketException)
                {
                    return null;
                }
                catch (ArgumentException)
                {
                    return null;
                }

                address = null;
                foreach (var a in addrs)
                {
                    if (a.AddressFamily == AddressFamily.InterNetwork)
                    {
                        address = a;
                        break;
                    }
                }
                if (address == null)
                    return null;
            }

            if (address.AddressFamily != AddressFamily.InterNetwork)
                return null;

            if (IPAddress.IsLoopback(address))
                return null;

            byte[] macBytes = Arp(address);
            if (macBytes == null || macBytes.Length != 6)
                return null;

            char[] hex = new char[12];
            for (int i = 0; i < 6; i++)
            {
                hex[i * 2] = ToLowerHexChar(macBytes[i] >> 4);
                hex[i * 2 + 1] = ToLowerHexChar(macBytes[i] & 0x0F);
            }
            return Normalize(new string(hex));
        }

        internal static string Read(AtomSpectraRestClient client)
        {
            client.DeviceMac = null;
            AtomSpectraRestResponse response = client.Get("/api/device", RequestMs, "mac");

            client.DeviceAnswered = response.Ok;
            if (!response.Ok)
                return null;

            string mac = client.DeviceMac = FromDevice(response.Body);
            if (mac != null)
                return mac;

            // Old firmware: fall back to ARP only when the board is reached directly
            if (!IsDirectUrl(client.BaseUrl))
                return null;

            return FromAddress(client.Host);
        }

        internal static Match Compare(string expected, string actual)
        {
            string e = Normalize(expected);
            string a = Normalize(actual);

            if (e == null || a == null)
                return Match.Unknown;

            return e == a ? Match.Same : Match.Other;
        }

        internal static AtomSpectraBoardEntry Find(IList<AtomSpectraBoardEntry> boards, string mac)
        {
            if (boards == null)
                return null;

            string target = Normalize(mac);
            if (target == null)
                return null;

            AtomSpectraBoardEntry firstMatch = null;
            string firstMatchAddr = null;
            bool ambiguous = false;

            for (int i = 0; i < boards.Count; i++)
            {
                AtomSpectraBoardEntry entry = boards[i];
                if (string.IsNullOrEmpty(entry.Address))
                    continue;

                string entryMac = Normalize(entry.Mac);
                if (entryMac == null)
                    entryMac = FromAddress(entry.Address);

                if (entryMac == null || entryMac != target)
                    continue;

                if (firstMatch == null)
                {
                    firstMatch = entry;
                    firstMatchAddr = entry.Address;
                }
                else if (entry.Address != firstMatchAddr)
                {
                    ambiguous = true;
                    break;
                }
            }

            if (ambiguous)
                return null;

            return firstMatch;
        }

        [DllImport("iphlpapi.dll", ExactSpelling = true)]
        private static extern int SendARP(uint destIp, uint srcIp, byte[] macAddr, ref int macAddrLen);

        // Blocks for up to a few seconds when nobody answers; must not be called on the UI thread.
        private static byte[] SendArp(IPAddress address)
        {
            uint destIp = BitConverter.ToUInt32(address.GetAddressBytes(), 0);
            byte[] macAddr = new byte[8];
            int macAddrLen = 8;

            int result = SendARP(destIp, 0, macAddr, ref macAddrLen);
            if (result != 0)
                return null;

            byte[] mac = new byte[macAddrLen];
            Array.Copy(macAddr, mac, macAddrLen);
            return mac;
        }

        private static bool IsDirectUrl(string baseUrl)
        {
            Uri uri;
            if (!Uri.TryCreate(baseUrl, UriKind.Absolute, out uri))
                return false;

            return uri.Scheme == "http" && uri.AbsolutePath == "/";
        }

        private static bool IsHex(char c)
        {
            return (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F');
        }

        private static int HexVal(char c)
        {
            if (c >= '0' && c <= '9') return c - '0';
            if (c >= 'a' && c <= 'f') return c - 'a' + 10;
            if (c >= 'A' && c <= 'F') return c - 'A' + 10;
            return 0;
        }

        private static char ToLowerHexChar(int n)
        {
            if (n < 10) return (char)('0' + n);
            return (char)('a' + n - 10);
        }
    }
}
