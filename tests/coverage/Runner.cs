using System;
using System.Reflection;
using BecquerelMonitor;

static class Runner
{
    [STAThread]
    static int Main(string[] args)
    {
        try { return Run(args); }
        catch (Exception ex) { Console.Error.WriteLine(ex); return 2; }
    }

    static int Run(string[] args)
    {
        if (args.Length == 1 && args[0] == "--window") return WindowChecks.Run();
        if (args.Length > 0 && args[0] == "--storage-worker")
            return StorageRiskTests.Worker(args);
        if (args.Length > 0 && args[0] == "--recording-worker")
            return RecordingRiskTests.Worker(args);
        if (args.Length == 2 && args[0] == "--vcp-replay")
            return VcpRiskTests.Replay(args[1]);
        if (args.Length == 2 && args[0] == "--vcp-wire")
            return VcpRiskTests.ReplayWire(args[1]);
        if (args.Length == 2 && args[0] == "--vcp-capture")
            return VcpRiskTests.CaptureWire(args[1]);
        if (args.Length == 1 && args[0] == "--channel-limit")
            return RiskTests.CheckChannelLimit();
        string one = args.Length == 2 && args[0] == "--one" ? args[1] : null;
        if (one == null)
            foreach (var arg in args)
                if (arg != "--risk" && arg != "--stress") return 2;
        bool quick = Array.IndexOf(args, "--risk") >= 0;
        RiskTests.Stress = Array.IndexOf(args, "--stress") >= 0 || one == "RecordingRiskTests.TestAcceleratedDay";
        var risk = new System.Collections.Generic.HashSet<MethodInfo>();
        int count = 0, errors = 0, usb = 0, serial = 0;
        foreach (var type in Assembly.GetExecutingAssembly().GetTypes())
        {
            bool critical = type.Name.EndsWith("RiskTests", StringComparison.Ordinal);
            if (quick && !critical) continue;
            if (!type.Name.EndsWith("Tests", StringComparison.Ordinal)) continue;
            foreach (var method in type.GetMethods(BindingFlags.Static | BindingFlags.Public))
            {
                if (!method.Name.StartsWith("Test", StringComparison.Ordinal) || method.GetParameters().Length != 0) continue;
                if (!RiskTests.Stress && method.Name == "TestAcceleratedDay") continue;
                if (one != null && type.Name + "." + method.Name != one) continue;
                Console.WriteLine(type.Name + "." + method.Name);
                count++;
                if (critical) risk.Add(method);
                if (type.Namespace == "AmplitudaSerialTests") serial++;
                if (type.Namespace == "AmplitudaUsbTests") usb++;
                // Creating a WinForms control can install a synchronization context.
                // This headless STA has no message pump for subsequent async tests.
                var context = System.Threading.SynchronizationContext.Current;
                try { method.Invoke(null, null); }
                catch (TargetInvocationException e)
                {
                    Console.Error.WriteLine(type.FullName + "." + method.Name + ": " + e.InnerException);
                    errors++;
                }
                finally { System.Threading.SynchronizationContext.SetSynchronizationContext(context); }
            }
        }
        errors += AmplitudaSerialTests.T.Failed + AmplitudaUsbTests.T.Failed;
        Console.WriteLine("{0} tests, {1} failures, {2} skipped", count, errors, AmplitudaUsbTests.T.Skipped);
        if (one != null) return count == 1 ? (errors == 0 ? 0 : 1) : 2;
        RequiredRiskTests.Verify(risk, RiskTests.Stress);
        return errors == 0 && (quick || (serial >= 91 && usb >= 33)) ? 0 : 1;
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
