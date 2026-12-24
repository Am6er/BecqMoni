using System;
using System.ComponentModel;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Globalization;
using BecquerelMonitor;

static class InputTests
{
    static void Check(bool ok, string description)
    {
        if (!ok) throw new Exception(description);
    }

    static void Invalid(Action parse)
    {
        try { parse(); }
        catch (FormatException) { return; }
        throw new Exception("Invalid number accepted");
    }

    public static void TestUserNumbers()
    {
        var previous = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo("ru-RU", false);
            Check(UserNumber.ParseDouble("1.25") == 1.25 && UserNumber.ParseDouble("1,25") == 1.25, "Double separators");
            Check(UserNumber.ParseDecimal("1.25") == 1.25m && UserNumber.ParseDecimal("1,25") == 1.25m, "Decimal separators");
            Check(UserNumber.ParseInt("-42") == -42, "Signed integer");
            Invalid(() => UserNumber.ParseInt("2147483648"));
            Invalid(() => UserNumber.ParseDecimal("1,2,3"));
            Invalid(() => UserNumber.ParseDouble("x"));
            Invalid(() => UserNumber.ParseDouble("NaN"));
            Invalid(() => UserNumber.ParseDouble("Infinity"));
        }
        finally { CultureInfo.CurrentCulture = previous; }
    }

    sealed class IntegerBox : IntegerTextBox
    {
        public void ValidateInput()
        {
            var args = new CancelEventArgs();
            OnValidating(args);
            Check(!args.Cancel, "Integer validation trapped focus");
        }
    }

    sealed class DoubleBox : DoubleTextBox
    {
        public void ValidateInput()
        {
            var args = new CancelEventArgs();
            OnValidating(args);
            Check(!args.Cancel, "Double validation trapped focus");
        }
    }

    public static void TestIntegerRecovery()
    {
        using (var box = new IntegerBox())
        {
            box.Text = "x";
            box.ValidateInput();
            Check(box.Text == "0", "Initial fallback");
            box.Text = "007";
            box.Text = "1.5";
            box.ValidateInput();
            Check(box.Text == "007" && box.GetValue() == 7, "Integer fallback");
            box.SelectAll();
            box.SelectedText = "23";
            box.ValidateInput();
            box.Text = "x";
            box.ValidateInput();
            Check(box.Text == "23", "Validated edit");
            box.Text = "";
            box.ValidateInput();
            Check(box.Text == "0", "Empty integer");
        }
    }

    public static void TestDoubleRecovery()
    {
        using (var box = new DoubleBox())
        {
            box.Text = "x";
            box.ValidateInput();
            Check(box.Text == "0", "Initial fallback");
            box.Text = "1.50";
            box.Text = "NaN";
            box.ValidateInput();
            Check(box.Text == "1.50" && box.GetValue() == 1.5, "Double fallback");
            box.Text = "";
            box.ValidateInput();
            Check(box.Text == "0", "Empty double");
        }
    }

    public static void TestPointOrderingAndEquality()
    {
        var p = new CalibrationPoint(3, 5.25m, 4);
        var q = new CalibrationPoint(3, 5.25m, 7);
        Check(p.Count == 4 && p.Energy == 5.25m && p.Equals(q) && p.CompareTo(q) == 0, "Count independence");
        q.Count = 9;
        q.Energy = 1m;
        Check(q.Count == 9 && !p.Equals(q) && p.CompareTo(q) == 0, "Energy independence of ordering");
        q.Energy = p.Energy;
        q.Channel = 4;
        Check(!p.Equals(q) && p.CompareTo(q) < 0 && q.CompareTo(p) > 0, "Channel order");
        Check(!p.Equals(null) && p.CompareTo(null) > 0, "Null comparison");
        try { p.CompareTo(3); }
        catch (ArgumentException e) when (e.ParamName == "obj") { return; }
        throw new Exception("Wrong comparison type accepted");
    }

    public static void TestConfidenceLevels()
    {
        decimal[] scores = { 1m, 1.282m, 1.645m, 2.326m, 0m };
        string[] labels = { "84%", "90%", "95%", "99%", "??%" };
        for (int i = 0; i < scores.Length; i++)
        {
            Check(ConfidenceLevel.GetSingleSideLevel(scores[i]) == labels[i], "Level label");
            Check(ConfidenceLevel.GetSingleSideLevelIndex(scores[i]) == (i == 4 ? -1 : i), "Level index");
        }
    }
}

// Exercises the configuration protocol without opening a serial port.
static class VcpConfigurationTests
{
    const string Basic = "VERSION 10 RISE 5 FALL 8 NOISE 30 F 1000000.00 MAX 21389 HYST 1 MODE 0 STEP 1 "
        + "t 63 POT 100 POT2 132 T1 35.0 T2 OFF T3 OFF Prise 0 Srise 0 Pfall 0 Sfall 0 ";
    static readonly string Tco = "Tco [" + string.Join(" ", Enumerable.Range(0, 20).Select(i => (i - 10) + " " + (21000 + i))) + "]";
    static readonly string Tcpot = "Tcpot [" + string.Join(" ", Enumerable.Range(0, 20).Select(i => (i - 10) + " " + (20 + i))) + "]";
    static readonly string Pile = string.Join(" ", Enumerable.Repeat("0.010", 100));
    static readonly string Enabled = Basic + "TC ON TCpot ON " + Tco + " TP 1000 PileUp [" + Pile + "] PileUpThr 1";
    static readonly string Disabled = Basic + "TC OFF TCpot OFF " + Tco + " TP 1000 PileUp [] PileUpThr 8192";

    static void Check(bool ok, string detail)
    {
        if (!ok) throw new Exception(detail);
    }

    static void Reject(Action action)
    {
        try { action(); }
        catch (InvalidDataException) { return; }
        catch (IOException) { return; }
        catch (InvalidOperationException) { return; }
        throw new Exception("Unsafe restore accepted");
    }

    sealed class Board
    {
        internal readonly List<string> Sent = new List<string>();
        internal string Failure;
        internal bool Saved;
        internal bool Restarted;
        internal string Step = "3", Threshold = "8192", Coefficients = "";
        internal bool Tc, Pot;
        internal int Points, Baselines;

        internal string Exchange(string command)
        {
            Sent.Add(command);
            if (command == "-inf")
            {
                string result = Disabled.Replace("STEP 1", "STEP " + Step)
                    .Replace("TC OFF", Tc ? "TC ON" : "TC OFF").Replace("TCpot OFF", Pot ? "TCpot ON" : "TCpot OFF")
                    .Replace("PileUp []", "PileUp [" + Coefficients + "]").Replace("PileUpThr 8192", "PileUpThr " + Threshold);
                if (Tc) result = result.Replace("MAX 21389", "MAX 21003");
                if (Pot) result = result.Replace("POT2 132", "POT2 23");
                return Failure == "version" ? result.Replace("VERSION 10", "VERSION 11") : result;
            }
            if (command == "-tc_pot?") return Failure == "missing" ? "" : Tcpot;
            if (command == "-stt") return Failure == "busy" ? "-ok collecting" : "-ok stopped\r\n";
            Check(Saved, "write before backup");
            if (Failure == "lost") throw new IOException("USB");
            if (Failure != null && command.StartsWith(Failure, StringComparison.Ordinal)) return "";
            if (command == "-frq 1000000") return "1000000.00\r\n";
            if (command.StartsWith("-step ") && Failure != "verify") Step = command.Split(' ')[1];
            if (command.StartsWith("-t ")) Points++;
            if (command.StartsWith("-t_pot ")) Baselines++;
            if (command == "-tc on") Tc = true;
            if (command == "-tc_pot on") Pot = true;
            if (command.StartsWith("-pileup "))
            {
                Check(Restarted && Threshold == "8192", "unsafe PileUp order");
                if (Failure != "falseAck") Coefficients = command.Substring(8);
            }
            if (command.StartsWith("-pthr ")) Threshold = command.Split(' ')[1];
            return "-ok\r\n";
        }

        internal void Save(string data)
        {
            Check(data.Contains(Tcpot) && data.Contains("STEP " + Step), "incomplete original");
            if (Failure == "disk") throw new IOException("disk");
            Saved = true;
        }
    }

    public static void TestVcpBackupAndRestore()
    {
        var old = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("ru-RU");
            string backup = AtomSpectraConfiguration.Capture(command => command == "-inf" ? Enabled : " " + Tcpot);
            Check(backup.Contains("\r\n" + Tcpot), "separate Tcpot packet");
            var target = AtomSpectraConfiguration.Parse(backup);
            var sameBase = new Board { Step = "1", Tc = true, Pot = true };
            Check(!target.Restore(sameBase.Exchange, sameBase.Save), "missing power cycle for PileUp alone");
            sameBase.Step = "3";
            Reject(() => target.Restore(sameBase.Exchange, sameBase.Save, afterRestart: true));
            Check(sameBase.Points == 0 && !sameBase.Sent.Contains("-defaults_save"), "changed board after restart");
            var board = new Board();
            Check(!target.Restore(board.Exchange, board.Save), "missing power cycle");
            var sent = board.Sent;
            Check(!sent.Contains("-defaults_save") && board.Threshold == "8192", "premature defaults");
            board.Restarted = true;
            Check(target.Restore(board.Exchange, board.Save, afterRestart: true), "restore after power cycle");
            foreach (string command in new[] { "-U100", "-V132", "-step 1", "-frq 1000000", "-t 1 -10 21000",
                "-t 20 9 21019", "-t_pot 1 -10 20", "-t_pot 20 9 39", "-tp 1000", "-tc on", "-tc_pot on",
                "-pileup " + Pile.Replace("0.010", "0.01"), "-pthr 1" })
                Check(sent.Contains(command), "missing " + command);
            Check(sent.Last() == "-defaults_save" && board.Points == 20 && board.Baselines == 20
                && sent.IndexOf("-tc on") > sent.IndexOf("-t 20 9 21019"), "verify before save");
        }
        finally { CultureInfo.CurrentCulture = old; }
    }

    public static void TestVcpInvalidAndDisabledTables()
    {
        string valid = Enabled + "\n " + Tcpot;
        foreach (string bad in new[] { Enabled, valid.Replace(Pile, "0.01"), valid + " POT 44", valid.Replace("POT 100", "POT 256"),
            valid.Replace("POT2 132", "POT2 -1"), valid.Replace("0.010", "nan"), valid.Replace("0.010", "0,01"),
            valid.Replace("0.010", "1.01"), valid.Replace("STEP 1", "STEP 0"), valid.Replace("-10 20 ", "-10 1314 "),
            valid.Replace("RISE 5", "RISE 5\n-rst"), valid.Replace("9 21019]", "9]"), valid.TrimEnd(']') })
            Reject(() => AtomSpectraConfiguration.Parse(bad));
        string live = Disabled.Replace("VERSION 10", "VERSION 11").Replace("PileUp []", "PileUp [0.000 nan nan]")
            + "\n" + Tcpot.Replace("-10 20 ", "-10 1314 ");
        var target = AtomSpectraConfiguration.Parse(live);
        Check(target.Warning.Contains("Tcpot") && target.Warning.Contains("PileUp"), "disabled tables warning");
        var commands = new List<string>();
        target.Restore(command =>
        {
            commands.Add(command);
            if (command == "-inf") return commands.Count == 1 ? live.Replace("POT 100", "POT 3") : live;
            return command == "-stt" ? "-ok stopped" : "ok";
        }, text => { });
        Check(!commands.Any(c => c.StartsWith("-t_pot ") || c.StartsWith("-pileup ") || c.Contains("nan"))
            && commands.Last() == "-defaults_save", "unused cells sent to device");
    }

    public static void TestVcpRestoreStopsOnFailure()
    {
        var target = AtomSpectraConfiguration.Parse(Enabled + "\n" + Tcpot);
        foreach (string failure in new[] { "version", "busy", "disk", "-fall 8", "-pileup", "verify", "lost", "missing", "falseAck" })
        {
            var board = new Board { Failure = failure };
            if (failure == "-pileup" || failure == "falseAck")
            {
                Check(!target.Restore(board.Exchange, board.Save), "power cycle required");
                board.Restarted = true;
            }
            Reject(() => target.Restore(board.Exchange, board.Save, board.Restarted));
            var commands = board.Sent;
            Check(!commands.Contains("-defaults_save") && !commands.Contains("-pthr 1"), "unsafe save after " + failure);
            if (failure == "version" || failure == "busy" || failure == "disk" || failure == "missing")
                Check(commands.All(c => c == "-inf" || c == "-stt" || c == "-tc_pot?"), "partial write on " + failure);
            if (failure.StartsWith("-")) Check(commands.Last().StartsWith(failure), "continued after " + failure);
        }
    }
}
