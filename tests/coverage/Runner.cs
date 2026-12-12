using System;
using System.Reflection;
using BecquerelMonitor;

static class Runner
{
    [STAThread]
    static int Main()
    {
        int count = 0, errors = 0, usb = 0, serial = 0;
        foreach (var type in Assembly.GetExecutingAssembly().GetTypes())
        {
            if (!type.Name.EndsWith("Tests", StringComparison.Ordinal)) continue;
            foreach (var method in type.GetMethods(BindingFlags.Static | BindingFlags.Public))
            {
                if (!method.Name.StartsWith("Test", StringComparison.Ordinal) || method.GetParameters().Length != 0) continue;
                Console.WriteLine(type.Name + "." + method.Name);
                count++;
                if (type.Namespace == "AmplitudaSerialTests") serial++;
                if (type.Namespace == "AmplitudaUsbTests") usb++;
                try { method.Invoke(null, null); }
                catch (TargetInvocationException e)
                {
                    Console.Error.WriteLine(type.FullName + "." + method.Name + ": " + e.InnerException);
                    errors++;
                }
            }
        }
        errors += AmplitudaSerialTests.T.Failed + AmplitudaUsbTests.T.Failed;
        Console.WriteLine("{0} tests, {1} failures, {2} skipped", count, errors, AmplitudaUsbTests.T.Skipped);
        return errors == 0 && serial >= 91 && usb >= 33 ? 0 : 1;
    }
}

static class MonitorTests
{
    public static void TestCountRate()
    {
        var rate = new CountRate(5000000000L, 3, 0.125);
        if (rate.Counts != 5000000000L || rate.InvalidCounts != 3 || rate.ElapsedTimeInMs != 0.125)
            throw new Exception("Initial counter values");
        rate.InvalidCounts = 4000000000L;
        rate.Counts = 0;
        rate.ElapsedTimeInMs = 250.5;
        if (rate.Counts != 0 || rate.InvalidCounts != 4000000000L || rate.ElapsedTimeInMs != 250.5)
            throw new Exception("Updated counter values");
    }

    public static void TestThermometerDefaults()
    {
        using (var form = new ThermometerForm(null))
        {
            form.Initialize();
            form.LoadFormContents(null);
            if (form.ThermometerTypeString != BecquerelMonitor.Properties.Resources.ThermometerTypeNone)
                throw new Exception("Default thermometer");
            form.ThermometerTypeString = "Demo";
            if (!form.SaveFormContents(null) || form.ThermometerTypeString != "Demo")
                throw new Exception("Thermometer text");
            form.FormClosing();
        }
    }
}
