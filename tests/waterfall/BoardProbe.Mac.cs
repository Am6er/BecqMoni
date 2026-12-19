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

    static string MovedDevice(AtomSpectraRestClient client, string oldMac)
    {
        string mac = client.Host == "192.0.2.9" ? MacA : oldMac;
        Set(client, "DeviceMac", mac);
        return mac;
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

    static void CheckWaveshare()
    {
        var loc = T("AtomSpectraBoardLocator");
        var read = Get(loc, "ReadMac");
        var system = Get(loc, "ReadSystem");
        var status = Get(loc, "ReadStatus");
        var browse = Get(loc, "Browse");
        try
        {
            using (var board = new FakeBoard())
            {
                board.Http.Handler = path => path == "/api/system"
                    ? Json("{\"fw_version\":\"1.2.45-ws-s3-eth-sd6\",\"eth_ip\":\"\",\"wifi_ip\":\"192.168.10.2\",\"net_primary\":\"wifi\"}")
                    : board.Handle(path);
                var local = Cfg("127.0.0.1", "", "", AtomSpectraTransport.Rest);
                local.RestPort = board.Http.Port;
                local.RestNoProxy = true;
                Check(Call(loc, "Locate", local).ToString() == "Learned" && (bool)Get(local, "IsWaveshare")
                    && local.WaveshareWifi == "192.168.10.2" && local.BoardMac == MacA, "sd6 detected via HTTP");
            }
            Set(loc, "ReadStatus", new Func<AtomSpectraRestClient, string>(c => null));
            const string wifi = "192.168.10.2", lan = "192.168.10.3";
            Set(loc, "ReadMac", new Func<AtomSpectraRestClient, string>(c =>
            {
                Set(c, "DeviceAnswered", true);
                return MacB; // ARP for the wired interface, not the identity returned by device
            }));
            Set(loc, "ReadSystem", new Func<AtomSpectraRestClient, string>(c =>
                "{\"board_type\":\"waveshare-esp32-s3-eth\",\"capabilities\":[\"lan_wifi\"]}"));
            var unbound = Cfg(lan, "", "", AtomSpectraTransport.Rest);
            Check(Call(loc, "Locate", unbound).ToString() == "Unknown" && unbound.BoardMac == "", "reject ARP for explicit board");
            string wired = MacA, wireless = MacA;
            int wiredRequests = 0;
            Set(loc, "ReadMac", new Func<AtomSpectraRestClient, string>(c =>
            {
                if (c.Host == lan) wiredRequests++;
                var mac = c.Host == lan ? wired : wireless;
                Set(c, "DeviceMac", mac);
                return mac;
            }));
            Set(loc, "ReadSystem", new Func<AtomSpectraRestClient, string>(c =>
                "{\"fw_version\":\"1.2.45-ws-s3-eth-sd6\",\"eth_ip\":\"" + lan + "\",\"wifi_ip\":\"" + wifi + "\",\"net_primary\":\"lan\"}"));
            Set(loc, "Browse", new Func<List<AtomSpectraBoardEntry>>(() => new List<AtomSpectraBoardEntry>()));
            var cfg = Cfg(wifi, "", "", AtomSpectraTransport.Rest);
            cfg.RestNoProxy = true;
            Check(Call(loc, "Locate", cfg).ToString() == "Moved" && cfg.Host == lan && cfg.BoardMac == MacA, "sd6 prefers verified LAN");
            cfg = (AtomSpectraTcpDeviceConfig)cfg.Clone();
            var serializer = new System.Xml.Serialization.XmlSerializer(typeof(AtomSpectraTcpDeviceConfig));
            using (var stream = new System.IO.MemoryStream())
            {
                serializer.Serialize(stream, cfg);
                stream.Position = 0;
                cfg = (AtomSpectraTcpDeviceConfig)serializer.Deserialize(stream);
            }
            Check(cfg.WaveshareLan == lan && cfg.WaveshareWifi == wifi && (bool)Get(cfg, "IsWaveshare"), "sd6 stored profile");
            wired = null;
            Check(Call(loc, "Locate", cfg).ToString() == "Moved" && cfg.Host == wifi, "sd6 fallback Wi-Fi");
            wired = MacB;
            Check(Call(loc, "Locate", cfg).ToString() == "Known" && cfg.Host == wifi, "sd6 refuses alien LAN");
            // A pre-upgrade profile has only a MAC. mDNS is a hint, not proof.
            var legacy = Cfg(wifi, MacA, "", AtomSpectraTransport.Rest);
            legacy.RestNoProxy = true;
            wireless = null;
            Set(loc, "Browse", new Func<List<AtomSpectraBoardEntry>>(() => new List<AtomSpectraBoardEntry> { Entry(lan, MacA) }));
            Check(Call(loc, "Locate", legacy).ToString() == "Unknown" && legacy.Host == wifi, "reject stale mDNS MAC");
            wired = MacA;
            Check(Call(loc, "Locate", legacy).ToString() == "Moved" && legacy.Host == lan
                && (bool)Get(legacy, "IsWaveshare"), "recognize sd6 after old profile moves");
            wireless = MacA;
            wiredRequests = 0;
            cfg.RestAuthKind = AtomSpectraRestAuth.Bearer;
            Call(loc, "Locate", cfg);
            Check(wiredRequests == 0 && cfg.Host == wifi, "sd6 authenticated URL stays put");
            cfg.RestAuthKind = AtomSpectraRestAuth.None;
            cfg.RestUrl = "http://" + wifi + "/proxy/";
            Call(loc, "Locate", cfg);
            Check(wiredRequests == 0 && cfg.Host == wifi, "sd6 proxy stays put");

            // The old IP now has an ordinary ARP-only board. Its firmware tells us
            // nothing about the board found at the new IP.
            Set(loc, "ReadMac", new Func<AtomSpectraRestClient, string>(c =>
            {
                Set(c, "DeviceAnswered", true);
                if (c.Host == wifi) return MacB;
                Set(c, "DeviceMac", MacA);
                return MacA;
            }));
            Set(loc, "ReadSystem", new Func<AtomSpectraRestClient, string>(c =>
                c.Host == wifi ? "{\"fw_version\":\"1.2.39\"}" : null));
            Set(loc, "Browse", new Func<List<AtomSpectraBoardEntry>>(() => new List<AtomSpectraBoardEntry> { Entry(lan, MacA) }));
            var moved = Cfg(wifi, MacA, "", AtomSpectraTransport.Rest);
            Check(Call(loc, "LocateForCommand", moved).ToString() == "Moved" && moved.Host == lan
                && Get(moved, "StopModel") == null, "never inherit the old IP's automatic Stop");

            Set(loc, "Browse", new Func<List<AtomSpectraBoardEntry>>(() => new List<AtomSpectraBoardEntry>()));
            Set(loc, "ReadSystem", new Func<AtomSpectraRestClient, string>(c => "{\"fw_version\":\"1.2.45-ws-s3-eth-sd6\"}"));
            foreach (var retryMac in new[] { MacB, null, MacA })
            {
                int probes = 0;
                Set(loc, "ReadMac", new Func<AtomSpectraRestClient, string>(c =>
                {
                    if (++probes == 1) return null;
                    Set(c, "DeviceMac", retryMac);
                    return retryMac;
                }));
                var old = Cfg(wifi, MacA, "", AtomSpectraTransport.Rest);
                string place = Call(loc, "LocateForCommand", old).ToString();
                Check(place == (retryMac == MacA ? "Known" : "Unknown") && (bool)Get(old, "RequiresDeviceMac")
                    && old.BoardMac == MacA, "sd6 requires device MAC after retry: " + retryMac);
            }
        }
        finally
        {
            Set(loc, "ReadMac", read);
            Set(loc, "ReadSystem", system);
            Set(loc, "ReadStatus", status);
            Set(loc, "Browse", browse);
        }
    }

    static void CheckBoardFeatures()
    {
        const string sd6 = "\"fw_version\":\"1.2.45-ws-s3-eth-sd6\"";
        const string model = "\"board_type\":\"waveshare-esp32-s3-eth\"";
        const string both = "\"capabilities\":[\"lan_wifi\",\"sd_archive\"]";
        using (var board = new FakeBoard())
        {
            var cfg = board.Config();
            string system = "{" + sd6 + "}", status = null;
            board.Http.Handler = path => path == "/api/system" ? Json(system)
                : path == "/api/status" && status != null ? Json(status) : board.Handle(path);
            Action<bool, bool, bool, string> verify = (ws, net, sd, label) =>
            {
                Call(T("AtomSpectraBoardLocator"), "Locate", cfg);
                Check((bool)Get(cfg, "IsWaveshare") == ws && (bool)Get(cfg, "HasLanWifi") == net
                    && (bool)Get(cfg, "HasSdArchive") == sd, label);
            };
            var original = board.Http.Handler;
            board.Http.Handler = path => path == "/api/system" || path == "/api/status"
                ? new Reply { Status = 503 } : board.Handle(path);
            verify(false, false, false, "unknown model at first connection");
            Check((bool)Get(cfg, "RestModelUnknown"), "failed discovery cannot authorize automatic Stop");
            board.Http.Handler = original;
            verify(true, true, true, "legacy sd6");
            Check(!(bool)Get(cfg, "RestModelUnknown"), "model known after retry");
            system = "{" + model + "," + both + ",\"sd_state\":\"absent\"}";
            verify(true, true, true, "explicit capabilities without inserted card");
            cfg.WaveshareLan = "192.168.10.4";
            cfg.WaveshareWifi = "192.168.10.5";
            var saved = (AtomSpectraTcpDeviceConfig)cfg.Clone();
            var handler = board.Http.Handler;
            board.Http.Handler = path => path == "/api/system" || path == "/api/status"
                ? new Reply { Status = 503 } : board.Handle(path);
            verify(true, true, true, "metadata temporarily unavailable");
            Check((bool)Call(cfg, "SamePlace", saved) && (bool)Get(cfg, "RequiresDeviceMac"), "retain verified identity and addresses");
            board.Http.Handler = handler;
            system = "{" + sd6 + "," + model + ",\"capabilities\":[]}";
            verify(true, false, false, "model alone confers no capabilities");
            Check(cfg.WaveshareWifi == null && cfg.WaveshareLan == null, "revoked LAN clears addresses");
            var xml = new System.Xml.Serialization.XmlSerializer(typeof(AtomSpectraTcpDeviceConfig));
            using (var stream = new System.IO.MemoryStream())
            {
                cfg.WaveshareFirmware = "1.2.45-ws-s3-eth-sd6";
                xml.Serialize(stream, cfg);
                stream.Position = 0;
                cfg = (AtomSpectraTcpDeviceConfig)xml.Deserialize(stream);
                Check(!(bool)Get(cfg, "HasSdArchive") && !(bool)Get(cfg, "HasLanWifi"), "empty capabilities override old firmware XML");
            }
            system = "{" + sd6 + ",\"board_type\":\"other\",\"capabilities\":[\"future\",\"sd_archive\"]}";
            verify(false, false, true, "non-Waveshare archive");
            board.Http.Handler = path => path == "/api/system" || path == "/api/status"
                ? new Reply { Status = 503 } : board.Handle(path);
            verify(false, false, true, "retain ordinary model during outage");
            Check((bool?)Get(cfg, "StopModel") == false, "ordinary board retains automatic Stop");
            board.Http.Handler = handler;
            system = "{" + sd6 + ",\"capabilities\":[\"lan_wifi\"]}";
            verify(false, true, false, "capabilities only");
            system = "{" + sd6 + "," + model + "}";
            verify(true, false, false, "missing capability list");
            foreach (var invalid in new[] { "null", "42", "\"sd_archive\"", "[false,\"lan_wifi\"]", "[\"other\"]" })
            {
                system = "{" + sd6 + ",\"board_type\":null,\"capabilities\":" + invalid + "}";
                verify(false, false, false, "bad metadata " + invalid);
            }
            system = "{" + sd6 + "}";
            status = "{" + model + ",\"capabilities\":[\"sd_archive\"]}";
            verify(true, false, true, "status overrides legacy system");
            system = "{\"capabilities\":[]}";
            verify(false, false, false, "explicit system takes precedence");
            string legacy = "{" + sd6 + "}";
            string revoked = "{\"capabilities\":[]}";
            foreach (bool viaStatus in new[] { true, false })
            {
                system = viaStatus ? legacy : revoked;
                status = viaStatus ? revoked : legacy;
                verify(false, false, false, "explicit revocation via status=" + viaStatus);
                board.Http.Handler = path => path == (viaStatus ? "/api/status" : "/api/system")
                    ? new Reply { Status = 503 } : handler(path);
                verify(false, false, false, "revocation survives partial outage via status=" + viaStatus);
                board.Http.Handler = handler;
                foreach (string error in new[] { "{}", "{\"ok\":false,\"error\":\"busy\"}", "{\"ok\":false," + sd6 + "}" })
                {
                    system = viaStatus ? legacy : error;
                    status = viaStatus ? error : legacy;
                    verify(false, false, false, "revocation survives HTTP 200 error via status=" + viaStatus);
                }
                system = status = legacy;
                verify(true, true, true, "both endpoints confirm legacy downgrade");
            }
            system = status = "{\"fw_version\":\"1.2.45\",\"sd_state\":\"ready\"}";
            verify(false, false, false, "standard firmware after upgrade");
            system = "{" + sd6 + "}";
            verify(true, true, true, "restore legacy sd6");
        }
    }

    static void CheckLocator()
    {
        CheckReviewedPlace();
        CheckWaveshare();
        CheckBoardFeatures();
        var loc = T("AtomSpectraBoardLocator");
        var savedRead = Get(loc, "ReadMac");
        var savedBrowse = Get(loc, "Browse");
        var savedSystem = Get(loc, "ReadSystem");
        var savedStatus = Get(loc, "ReadStatus");
        Set(loc, "ReadSystem", new Func<AtomSpectraRestClient, string>(c => null));
        Set(loc, "ReadStatus", new Func<AtomSpectraRestClient, string>(c => null));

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
                Set(loc, "ReadMac", new Func<AtomSpectraRestClient, string>(c => MovedDevice(c, MacB)));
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
                Set(loc, "ReadMac", new Func<AtomSpectraRestClient, string>(c => MovedDevice(c, null)));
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
                Set(loc, "ReadMac", new Func<AtomSpectraRestClient, string>(c => MovedDevice(c, MacB)));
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
            Set(loc, "ReadSystem", savedSystem);
            Set(loc, "ReadStatus", savedStatus);
        }
    }
}
