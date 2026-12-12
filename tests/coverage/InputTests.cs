using System;
using System.ComponentModel;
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
