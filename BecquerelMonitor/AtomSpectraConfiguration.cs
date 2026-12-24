using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;

namespace BecquerelMonitor
{
    // A backup is the instrument's text, never an executable command file.
    internal sealed class AtomSpectraConfiguration
    {
        private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
        private static readonly ComponentResourceManager Strings =
            new ComponentResourceManager(typeof(AtomSpectraVCPDeviceForm));

        internal static string Text(string key, params object[] args)
        {
            return string.Format(Inv, Strings.GetString("Config" + key), args);
        }

        private readonly Dictionary<string, string> fields = new Dictionary<string, string>(StringComparer.Ordinal);
        private readonly List<string> skipped = new List<string>();
        internal string Warning => skipped.Count == 0 ? "" : Environment.NewLine + Text("Skipped", string.Join(", ", skipped));
        internal string Version => fields["VERSION"];
        internal string Voltage => Get("POT") ?? "—";
        private string Get(string key) => fields.TryGetValue(key, out string value) ? value : null;

        private static InvalidDataException Invalid(string name)
        {
            return new InvalidDataException(Text("Invalid", name));
        }

        private static readonly Regex Pair = new Regex(
            @"\G\s*([A-Za-z][A-Za-z0-9_]*)\s+(\[[^\[\]]*\]|[^\s\[\]]+)(?=\s|$)", RegexOptions.CultureInvariant);

        private AtomSpectraConfiguration(string info)
        {
            if (string.IsNullOrWhiteSpace(info)) throw new InvalidDataException(Text("Rejected", "-inf", Text("Timeout")));
            if (info.Length > 65535) throw Invalid("-inf");
            info = info.Trim();
            for (int i = 0; i < info.Length;)
            {
                Match pair = Pair.Match(info, i);
                if (!pair.Success || fields.ContainsKey(pair.Groups[1].Value)) throw Invalid("-inf");
                fields.Add(pair.Groups[1].Value, pair.Groups[2].Value);
                i += pair.Length;
            }
            foreach (string key in new[] { "VERSION", "RISE", "FALL", "NOISE", "F", "MAX", "HYST", "MODE", "STEP" })
                if (Get(key) == null) throw Invalid(key);
            Number("VERSION", 1, 65535);
        }

        // Some VCP firmwares return Tcpot only in a separate packet on request.
        internal static string Capture(Func<string, string> exchange, bool allowIncomplete = false)
        {
            string info = exchange("-inf");
            var snapshot = new AtomSpectraConfiguration(info);
            if (snapshot.Get("TCpot") != null && snapshot.Get("Tcpot") == null)
            {
                string extra = exchange("-tc_pot?").Trim();
                if (Regex.IsMatch(extra, @"^Tcpot\s+\[[^\[\]]*\]$"))
                    info = info.TrimEnd() + Environment.NewLine + extra + Environment.NewLine;
                else if (!allowIncomplete) throw Invalid("-tc_pot? / Tcpot");
            }
            return info;
        }

        private static int Integer(string key, string value, int min, int max)
        {
            if (!int.TryParse(value, NumberStyles.AllowLeadingSign, Inv, out int n) || n < min || n > max)
                throw Invalid(key);
            return n;
        }

        private int Number(string key, int min, int max)
        {
            int n = Integer(key, Get(key), min, max);
            fields[key] = n.ToString(Inv);
            return n;
        }

        private static string Real(string key, string value, decimal min, decimal max)
        {
            if (!decimal.TryParse(value, NumberStyles.AllowDecimalPoint, Inv, out decimal n)
                || n < min || n > max || (key == "F" && n != decimal.Truncate(n))) throw Invalid(key);
            return n.ToString("0.############################", Inv);
        }

        private string[] ArrayValues(string key)
        {
            string value = Get(key);
            if (value == null || !value.StartsWith("[", StringComparison.Ordinal)) throw Invalid(key);
            return value.Substring(1, value.Length - 2).Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
        }

        private void Table(string key, string flag)
        {
            if (Get(flag) != "ON" && Get(flag) != "OFF") throw Invalid(flag);
            bool pot = key == "Tcpot";
            if (pot && Get(flag) == "OFF" && Get(key) == null)
            {
                skipped.Add(key);
                return;
            }
            string[] values = ArrayValues(key);
            if (values.Length > 40 || values.Length % 2 != 0)
                throw Invalid(key);
            bool end = false, usable = false;
            int last = int.MinValue;
            for (int i = 0; i < values.Length; i += 2)
            {
                int t = Integer(key, values[i], -128, 127);
                int v = Integer(key, values[i + 1], 0, int.MaxValue);
                if (pot && v > 255)
                {
                    if (Get(flag) == "ON") throw Invalid(key);
                    // Unused baseline cells on v11 may contain out-of-range data.
                    skipped.Add(key);
                    fields.Remove(key);
                    return;
                }
                if (t == 0 && v == 0) end = true;
                else
                {
                    if (end || t <= last || (!pot && v == 0)) throw Invalid(key);
                    usable = true;
                    last = t;
                }
                values[i] = t.ToString(Inv);
                values[i + 1] = v.ToString(Inv);
            }
            if (!usable && Get(flag) == "ON") throw Invalid(key);
            fields[key] = string.Join(" ", values);
        }

        private void PileUp()
        {
            bool off = Number("PileUpThr", 0, 8192) == 8192;
            string[] values = ArrayValues("PileUp");
            if (values.Length > 100 || (!off && values.Length != 100)) throw Invalid("PileUp");
            bool undefined = false;
            for (int i = 0; i < values.Length; i++)
            {
                if (off && values[i].Equals("nan", StringComparison.OrdinalIgnoreCase)) undefined = true;
                else values[i] = Real("PileUp", values[i], 0, 1);
            }
            if (undefined || (values.Length > 0 && values.Length < 100)) skipped.Add("PileUp");
            if (undefined || values.Length != 100) fields.Remove("PileUp");
            else fields["PileUp"] = string.Join(" ", values);
        }

        internal static AtomSpectraConfiguration Parse(string info)
        {
            var c = new AtomSpectraConfiguration(info);
            c.Number("RISE", 1, 65535);
            c.Number("FALL", 1, 65535);
            c.Number("NOISE", 0, 65535);
            c.fields["F"] = Real("F", c.Get("F"), 1, 21000000);
            c.Number("MAX", 1, int.MaxValue);
            c.Number("HYST", 0, 65535);
            c.Number("MODE", 0, 2);
            c.Number("STEP", 1, 65535);
            bool modern = int.Parse(c.Version, Inv) >= 10;
            if (modern || c.Get("POT") != null) c.Number("POT", 0, 255);
            if (modern || c.Get("POT2") != null) c.Number("POT2", 0, 255);
            if (modern || c.Get("Prise") != null || c.Get("Srise") != null || c.Get("Pfall") != null || c.Get("Sfall") != null)
            {
                c.Number("Prise", 0, 100);
                c.Number("Srise", 0, 65535);
                c.Number("Pfall", 0, 100);
                c.Number("Sfall", 0, 65535);
            }
            if (modern || c.Get("TC") != null || c.Get("Tco") != null || c.Get("TP") != null)
            {
                c.Table("Tco", "TC");
                c.Number("TP", 1, int.MaxValue);
            }
            if (modern || c.Get("TCpot") != null || c.Get("Tcpot") != null) c.Table("Tcpot", "TCpot");
            if (modern || c.Get("PileUp") != null || c.Get("PileUpThr") != null) c.PileUp();
            return c;
        }

        private static readonly string[] BaseKeys = {
            "RISE", "FALL", "NOISE", "F", "MAX", "HYST", "STEP", "POT", "POT2",
            "Prise", "Srise", "Pfall", "Sfall", "Tco", "TP", "Tcpot", "TC", "TCpot", "MODE"
        };

        private string Difference(AtomSpectraConfiguration actual, bool compensated)
        {
            foreach (string key in BaseKeys)
            {
                if (Get(key) == null) continue;
                if (!compensated && (key == "TC" || key == "TCpot")) continue;
                if (compensated && ((key == "MAX" && Get("TC") == "ON")
                    || (key == "POT2" && Get("TCpot") == "ON"))) continue;
                if (Get(key) != actual.Get(key)) return key;
            }
            return null;
        }

        private void WriteTable(string key, string command, Action<string> write)
        {
            if (string.IsNullOrEmpty(Get(key))) return;
            string[] cells = Get(key).Split(' ');
            for (int i = 0; i < cells.Length; i += 2)
                write(command + (i / 2 + 1).ToString(Inv) + " " + cells[i] + " " + cells[i + 1]);
        }

        private void WriteBase(Action<string> write)
        {
            if (Get("TC") != null) write("-tc off");
            if (Get("TCpot") != null) write("-tc_pot off");
            write("-ris " + Get("RISE"));
            write("-fall " + Get("FALL"));
            write("-nos " + Get("NOISE"));
            write("-frq " + Get("F"));
            write("-max " + Get("MAX"));
            write("-hyst " + Get("HYST"));
            write("-step " + Get("STEP"));
            if (Get("POT") != null) write("-U" + Get("POT"));
            if (Get("POT2") != null) write("-V" + Get("POT2"));
            foreach (string key in new[] { "Prise", "Srise", "Pfall", "Sfall" })
                if (Get(key) != null) write("-" + key.ToLowerInvariant() + " " + Get(key));
            WriteTable("Tco", "-t ", write);
            if (Get("TP") != null) write("-tp " + Get("TP"));
            WriteTable("Tcpot", "-t_pot ", write);
            write("-mode " + Get("MODE"));
        }

        private void Send(Func<string, string> exchange, string command)
        {
            string reply = exchange(command).Trim();
            if (reply == "-ok" || reply == "ok") return;
            // -frq can return the actual sampling frequency instead of a bare acknowledgement.
            if (command.StartsWith("-frq ", StringComparison.Ordinal))
            {
                Match frequency = Regex.Match(reply, @"^(?:-?ok\s+)?(?:F\s+)?([0-9]+(?:\.[0-9]+)?)(?:\s+Hz)?$");
                if (frequency.Success && Real("F", frequency.Groups[1].Value, 1, 21000000) == Get("F")) return;
            }
            string name = command.Split(' ')[0];
            throw new IOException(Text("Rejected", name, reply.Length == 0 ? Text("Timeout") : reply)
                + (name == "-pileup" ? Environment.NewLine + Text("Cycle") : ""));
        }

        private AtomSpectraConfiguration ReadBack(Func<string, string> exchange, bool compensated)
        {
            var check = Parse(Capture(exchange));
            if (check.Version != Version || check.Get("DEV") != Get("DEV")) throw Invalid("VERSION / DEV");
            string mismatch = Difference(check, compensated);
            if (mismatch != null) throw Invalid(mismatch);
            if (!compensated && (check.Get("TC") == "ON" || check.Get("TCpot") == "ON"))
                throw Invalid("TC / TCpot");
            return check;
        }

        // False means the verified base settings are in place, but the firmware
        // needs a power cycle before the long PileUp command. No defaults saved yet.
        internal bool Restore(Func<string, string> exchange, Action<string> saveOriginal, bool afterRestart = false)
        {
            string original = Capture(exchange);
            var device = new AtomSpectraConfiguration(original);
            if (device.Version != Version || device.Get("DEV") != Get("DEV"))
                throw Invalid(Text("Firmware", Version, device.Version));
            foreach (string key in new[] { "Tco", "Tcpot" })
            {
                if (Get(key) == null) continue;
                int capacity = device.ArrayValues(key).Length;
                if (capacity > 0 && Get(key).Split(' ').Length != capacity) throw Invalid(key);
            }
            if (exchange("-stt").Trim() != "-ok stopped") throw new InvalidOperationException(Text("Stopped"));

            Action<string> write = command => Send(exchange, command);
            AtomSpectraConfiguration current = null;
            // Damaged settings on the target must not prevent recovery from a valid file.
            try { current = Parse(original); }
            catch (InvalidDataException) { }
            bool setBase = current == null || Difference(current, true) != null;
            bool setPile = Get("PileUp") != null && Get("PileUp") != current?.Get("PileUp");
            if (afterRestart && setBase) throw Invalid(current == null ? "-inf" : Difference(current, true));
            if (!afterRestart) saveOriginal(original);
            if (Get("PileUpThr") != null && (setBase || setPile) && current?.Get("PileUpThr") != "8192")
            {
                write("-pthr 8192");
                if (new AtomSpectraConfiguration(exchange("-inf")).Get("PileUpThr") != "8192")
                    throw Invalid("PileUpThr");
            }
            if (setBase)
            {
                WriteBase(write);
                // MAX and POT2 become temperature-dependent once compensation is enabled.
                ReadBack(exchange, false);
                if (Get("TC") == "ON") write("-tc on");
                if (Get("TCpot") == "ON") write("-tc_pot on");
                current = ReadBack(exchange, true);
                if (Get("PileUpThr") != null && current.Get("PileUpThr") != "8192") throw Invalid("PileUpThr");
                if (Get("PileUp") != null && current.Get("PileUp") != Get("PileUp")) return false;
            }
            else if (setPile)
            {
                if (!afterRestart) return false;
                write("-pileup " + Get("PileUp"));
                // A positive ACK alone is insufficient on firmware with the buffer bug.
                try
                {
                    var loaded = ReadBack(exchange, true);
                    if (loaded.Get("PileUpThr") != "8192" || loaded.Get("PileUp") != Get("PileUp"))
                        throw Invalid("PileUp");
                }
                catch (InvalidDataException ex)
                {
                    throw new InvalidDataException(ex.Message + Environment.NewLine + Text("Cycle"), ex);
                }
            }
            if (Get("PileUpThr") != null) write("-pthr " + Get("PileUpThr"));
            var check = ReadBack(exchange, true);
            if (Get("PileUp") != null && Get("PileUp") != check.Get("PileUp")) throw Invalid("PileUp");
            if (Get("PileUpThr") != check.Get("PileUpThr")) throw Invalid("PileUpThr");
            write("-defaults_save");
            return true;
        }
    }
}
