using System;
using System.Collections.Generic;
using BecquerelMonitor;

static partial class BoardProbe
{
    private const string MacA = "AA:BB:CC:DD:EE:01";
    private const string MacB = "AA:BB:CC:DD:EE:02";

    private static AtomSpectraBoardEntry Entry(string address, string mac)
    {
        return new AtomSpectraBoardEntry { Address = address, Mac = mac, HttpPort = 80, BridgePort = 8234 };
    }

    private static AtomSpectraTcpDeviceConfig Cfg(string host, string boardMac, string restUrl, AtomSpectraTransport transport)
    {
        return new AtomSpectraTcpDeviceConfig { Host = host, BoardMac = boardMac, RestUrl = restUrl, Transport = transport };
    }

    static void CheckMac()
    {
        var t = T("AtomSpectraBoardMac");

        Check((string)Call(t, "Normalize", "aa:bb:cc:dd:ee:0f") == "AA:BB:CC:DD:EE:0F", "Normalize colon-lower");
        Check((string)Call(t, "Normalize", "AA-BB-CC-DD-EE-0F") == "AA:BB:CC:DD:EE:0F", "Normalize dash-upper");
        Check((string)Call(t, "Normalize", " aabbccddee0f ") == "AA:BB:CC:DD:EE:0F", "Normalize bare");
        Check(Call(t, "Normalize", new object[] { null }) == null, "Normalize null");
        Check((string)Call(t, "Normalize", "") == null, "Normalize empty");
        Check((string)Call(t, "Normalize", "aa:bb:cc:dd:ee") == null, "Normalize 5 octets");
        Check((string)Call(t, "Normalize", "aa:bb-cc:dd:ee:0f") == null, "Normalize mixed sep");
        Check((string)Call(t, "Normalize", "aa:bb:cc:dd:ee:0g") == null, "Normalize bad hex");
        Check((string)Call(t, "Normalize", "00:00:00:00:00:00") == null, "Normalize zero");
        Check((string)Call(t, "Normalize", "ff:ff:ff:ff:ff:ff") == null, "Normalize broadcast");
        Check((string)Call(t, "Normalize", "01:bb:cc:dd:ee:0f") == null, "Normalize local-mcast");

        Check((string)Call(t, "FromDevice", "{\"valid\":false,\"mac\":\"AA:BB:CC:DD:EE:0F\"}") == "AA:BB:CC:DD:EE:0F", "FromDevice invalid+mac");
        Check(Call(t, "FromDevice", "{\"valid\":true}") == null, "FromDevice valid-no-mac");
        Check(Call(t, "FromDevice", "[]") == null, "FromDevice array");
        Check(Call(t, "FromDevice", "not json") == null, "FromDevice garbage");
    }

    static void CheckLocator()
    {
        CheckReviewedPlace();
        var loc = T("AtomSpectraBoardLocator");
        var savedRead = Get(loc, "ReadMac");
        var savedBrowse = Get(loc, "Browse");

        try
        {
            // 1. Learned: no MAC in profile, board says A
            {
                int bc = 0;
                Set(loc, "ReadMac", new Func<AtomSpectraRestClient, string>((c) => MacA));
                Set(loc, "Browse", new Func<List<AtomSpectraBoardEntry>>(() => { bc++; return new List<AtomSpectraBoardEntry>(); }));
                var cfg = Cfg("192.0.2.5", null, "", AtomSpectraTransport.Rest);
                var r = Call(loc, "Locate", cfg);
                Check(r.ToString().Contains("Learned"), "Learned status");
                Check(cfg.BoardMac == MacA, "Learned BoardMac is A");
                Check(bc == 0, "Learned Browse not called");
            }

            // 2. Known: MAC A, board says A
            {
                int bc = 0;
                Set(loc, "ReadMac", new Func<AtomSpectraRestClient, string>((c) => MacA));
                Set(loc, "Browse", new Func<List<AtomSpectraBoardEntry>>(() => { bc++; return new List<AtomSpectraBoardEntry>(); }));
                var cfg = Cfg("192.0.2.5", MacA, "", AtomSpectraTransport.Rest);
                var r = Call(loc, "Locate", cfg);
                Check(r.ToString().Contains("Known"), "Known status");
                Check(bc == 0, "Known Browse not called");
            }

            // 3. Moved: MAC A, board says B, browse finds A at 192.0.2.9
            //    tested with each transport
            foreach (var tr in new[] { AtomSpectraTransport.TcpBridge, AtomSpectraTransport.Rest })
            {
                int bc = 0;
                Set(loc, "ReadMac", new Func<AtomSpectraRestClient, string>((c) => MacB));
                Set(loc, "Browse", new Func<List<AtomSpectraBoardEntry>>(() =>
                {
                    bc++;
                    return new List<AtomSpectraBoardEntry> { Entry("192.0.2.5", MacB), Entry("192.0.2.9", MacA) };
                }));
                var cfg = Cfg("192.0.2.5", MacA, "", tr);
                var r = Call(loc, "Locate", cfg);
                Check(r.ToString().Contains("Moved"), "Moved status [" + tr + "]");
                Check(cfg.Host == "192.0.2.9", "Moved host [" + tr + "]");
                Check(bc == 1, "Moved browse count [" + tr + "]");
            }

            // 4. Moved (null ReadMac): MAC A, nobody answers, browse finds A at 192.0.2.9
            {
                int bc = 0;
                Set(loc, "ReadMac", new Func<AtomSpectraRestClient, string>((c) => null));
                Set(loc, "Browse", new Func<List<AtomSpectraBoardEntry>>(() =>
                {
                    bc++;
                    return new List<AtomSpectraBoardEntry> { Entry("192.0.2.5", MacB), Entry("192.0.2.9", MacA) };
                }));
                var cfg = Cfg("192.0.2.5", MacA, "", AtomSpectraTransport.Rest);
                var r = Call(loc, "Locate", cfg);
                Check(r.ToString().Contains("Moved"), "Moved-null status");
                Check(cfg.Host == "192.0.2.9", "Moved-null host");
                Check(bc == 1, "Moved-null browse");
            }

            // 5. OtherBoard: MAC A, board says B, browse only has B at 192.0.2.5
            {
                int bc = 0;
                Set(loc, "ReadMac", new Func<AtomSpectraRestClient, string>((c) => MacB));
                Set(loc, "Browse", new Func<List<AtomSpectraBoardEntry>>(() =>
                {
                    bc++;
                    return new List<AtomSpectraBoardEntry> { Entry("192.0.2.5", MacB) };
                }));
                var cfg = Cfg("192.0.2.5", MacA, "", AtomSpectraTransport.Rest);
                var r = Call(loc, "Locate", cfg);
                Check(r.ToString().Contains("OtherBoard"), "OtherBoard status");
                Check(cfg.Host == "192.0.2.5", "OtherBoard host unchanged");
                Check(bc == 1, "OtherBoard browse");
            }

            // 6a. Unknown: MAC A, ReadMac null, empty browse
            {
                int bc = 0;
                Set(loc, "ReadMac", new Func<AtomSpectraRestClient, string>((c) => null));
                Set(loc, "Browse", new Func<List<AtomSpectraBoardEntry>>(() =>
                {
                    bc++;
                    return new List<AtomSpectraBoardEntry>();
                }));
                var cfg = Cfg("192.0.2.5", MacA, "", AtomSpectraTransport.Rest);
                var r = Call(loc, "Locate", cfg);
                Check(r.ToString().Contains("Unknown"), "Unknown status");
                Check(cfg.Host == "192.0.2.5", "Unknown host unchanged");
                Check(bc == 1, "Unknown browse");
            }

            // 6b. Unknown: MAC A, ReadMac null, Browse throws
            {
                int bc = 0;
                Set(loc, "ReadMac", new Func<AtomSpectraRestClient, string>((c) => null));
                Set(loc, "Browse", new Func<List<AtomSpectraBoardEntry>>(() =>
                {
                    bc++;
                    throw new Exception("simulated browse failure");
                }));
                var cfg = Cfg("192.0.2.5", MacA, "", AtomSpectraTransport.Rest);
                var r = Call(loc, "Locate", cfg);
                Check(r.ToString().Contains("Unknown"), "Unknown-throw status");
                Check(cfg.Host == "192.0.2.5", "Unknown-throw host unchanged");
                Check(bc == 1, "Unknown-throw browse");
            }

            // 7. OtherBoard: MAC A, board says B, two entries with A
            {
                int bc = 0;
                Set(loc, "ReadMac", new Func<AtomSpectraRestClient, string>((c) => MacB));
                Set(loc, "Browse", new Func<List<AtomSpectraBoardEntry>>(() =>
                {
                    bc++;
                    return new List<AtomSpectraBoardEntry> { Entry("192.0.2.9", MacA), Entry("192.0.2.10", MacA) };
                }));
                var cfg = Cfg("192.0.2.5", MacA, "", AtomSpectraTransport.Rest);
                var r = Call(loc, "Locate", cfg);
                Check(r.ToString().Contains("OtherBoard"), "OtherBoard-2 status");
                Check(cfg.Host == "192.0.2.5", "OtherBoard-2 host unchanged");
                Check(bc == 1, "OtherBoard-2 browse");
            }

            // 8. RestUrl Moved
            {
                int bc = 0;
                Set(loc, "ReadMac", new Func<AtomSpectraRestClient, string>((c) => MacB));
                Set(loc, "Browse", new Func<List<AtomSpectraBoardEntry>>(() =>
                {
                    bc++;
                    return new List<AtomSpectraBoardEntry> { Entry("192.0.2.9", MacA) };
                }));
                var cfg = Cfg("192.0.2.5", MacA, "http://192.0.2.5/", AtomSpectraTransport.Rest);
                var r = Call(loc, "Locate", cfg);
                Check(r.ToString().Contains("Moved"), "RestUrl-Moved status");
                var uri = new Uri(cfg.RestUrl);
                Check(uri.Host == "192.0.2.9", "RestUrl-Moved uri host");
                Check(uri.Port == 80, "RestUrl-Moved uri port");
                Check(bc == 1, "RestUrl-Moved browse");
            }

            // 9. RestUrl proxy OtherBoard: Browse not called
            foreach (string url in new[] { "https://proxy.example/", "http://192.0.2.5/board1/", "http://nas/" })
            {
                int bc = 0;
                Set(loc, "ReadMac", new Func<AtomSpectraRestClient, string>((c) => MacB));
                Set(loc, "Browse", new Func<List<AtomSpectraBoardEntry>>(() =>
                {
                    bc++;
                    return new List<AtomSpectraBoardEntry> { Entry("192.0.2.9", MacA) };
                }));
                var cfg = Cfg("192.0.2.5", MacA, url, AtomSpectraTransport.Rest);
                var r = Call(loc, "Locate", cfg);
                Check(r.ToString().Contains("OtherBoard"), "RestUrl-proxy status");
                Check(cfg.RestUrl == url, "RestUrl-proxy unchanged");
                Check(bc == 0, "RestUrl-proxy Browse not called");
            }
        }
        finally
        {
            Set(loc, "ReadMac", savedRead);
            Set(loc, "Browse", savedBrowse);
        }
    }
}
