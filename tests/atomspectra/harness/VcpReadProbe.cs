// Standalone .NET Framework regression probe. Compile against BecquerelMonitor.exe
// and run beside a portable build. No setPort call, serial hardware or writes.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using BecquerelMonitor;

internal static class VcpReadProbe
{
    const BindingFlags Hidden = BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;

    static void Check(bool ok, string description)
    {
        if (!ok) throw new InvalidOperationException(description);
        Console.WriteLine("OK " + description);
    }

    [STAThread]
    static void Main()
    {
        const string id = "offline-vcp-test";
        const string port = "COM_TEST_ONLY";
        DeviceType.InitializeDeviceTypes();
        var data = new ResultData {
            DeviceConfig = new DeviceConfigInfo {
                Guid = id, DeviceType = "AtomSpectraVCP",
                InputDeviceConfig = new AtomSpectraDeviceConfig { ComPortName = port, BaudRate = 600000 }
            }
        };
        var controller = new MeasurementController(null, data);
        var mc = typeof(MeasurementController);
        var input = typeof(AtomSpectraVCPIn);
        using (var device = AtomSpectraVCPIn.getInstance(id))
        {
            Action<string> receive = line => input.GetMethod("OnLineReceived", Hidden).Invoke(device, new object[] { line });
            Func<string, string> read = command => (string)input.GetMethod("ReadQueryReply", Hidden)
                .Invoke(device, new object[] { command, 100 });
            string cal = string.Concat(Enumerable.Repeat("00000000\r\n", 12));
            const string info = "VERSION 11 RISE 8 FALL 10 F 14000000\r\n";
            receive(cal);
            receive(info);
            Check(read("-inf") == info, "late calibration before info");
            receive(info);
            receive(cal);
            Check(read("-cal") == cal, "late info before calibration");
            receive(cal);
            receive(info);
            receive("-ok\r\n");
            Check(device.waitForAnswer("-ok", 100), "stop acknowledgement after late data");
            receive(info);
            receive("broken calibration");
            Check((string)input.GetMethod("ReadCalibrationForValidation", Hidden)
                .Invoke(device, new object[] { 100 }) == "broken calibration", "malformed data reaches parser");
            receive("-error\r\n");
            receive("-ok\r\n");
            Check(!device.waitForAnswer("-ok", 100), "explicit refusal is preserved");
            Check(device.waitForAnswer("-ok", 100), "next acknowledgement was not consumed");

            // Assign only the logical name, never ask the reader to open a port.
            input.GetField("name", Hidden).SetValue(device, port);
            input.GetMethod("OnPortOpened", Hidden).Invoke(device, null);
            var reserve = mc.GetMethod("TryAcquireRecordingVcpPort", Hidden);
            object[] args = { device, id, port, 600000, new HashSet<string> { id }, null };
            Func<bool> acquire = () => (bool)reserve.Invoke(null, args);
            Check((bool)mc.GetMethod("AcquireDeviceLease", Hidden).Invoke(controller, null), "measurement owns profile");
            try
            {
                Check(!acquire(), "not yet recording");
                data.ResultDataStatus.Recording = true;
                args[1] = "other";
                Check(!acquire(), "other profile refused");
                args[1] = id;
                args[3] = 115200;
                Check(!acquire(), "wrong baud refused");
                args[3] = 600000;
                Check(acquire(), "recording profile can read");
                object key = args[5];
                Check(!acquire(), "second reader refused");
                mc.GetMethod("ReleaseTroubleshootLease", Hidden).Invoke(null, new[] { key });
                Check(acquire(), "port released without losing measurement");
                mc.GetMethod("ReleaseTroubleshootLease", Hidden).Invoke(null, new[] { args[5] });
            }
            finally
            {
                mc.GetMethod("ReleaseDeviceLease", Hidden).Invoke(controller, null);
            }
            Check(!acquire(), "no sharing after detach");
        }
    }
}
