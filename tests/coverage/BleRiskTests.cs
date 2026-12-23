using System;
using System.IO;
using System.Linq;
using System.Reflection;
using BecquerelMonitor;

// Decoded-payload replay only. No Bluetooth discovery, pairing, serials or raw recordings in git.
static class BleRiskTests
{
    static void Check(bool ok, string why) { if (!ok) throw new InvalidDataException(why); }

    static byte[] RadiaPacket()
    {
        using (var stream = new MemoryStream())
        using (var w = new BinaryWriter(stream))
        {
            w.Write(new byte[16]);
            w.Write(90001); w.Write(-1.5f); w.Write(3.125f); w.Write(0.00001f);
            w.Write((ushort)0x11); w.Write((byte)255);
            w.Write((ushort)0x22); w.Write((sbyte)-128); w.Write((sbyte)127);
            w.Write((ushort)0x13); w.Write((short)30000);
            w.Write((ushort)0x14); w.Write(new byte[] { 0, 0x80, 0x01 }); // +98304
            w.Write((ushort)0x14); w.Write(new byte[] { 0, 0, 255 }); // -65536
            w.Write((ushort)0x25); w.Write(2000000000); w.Write(int.MaxValue);
            w.Write((ushort)(1016 << 4));
            w.Seek(0, SeekOrigin.Begin); w.Write((int)stream.Length - 4);
            return stream.ToArray();
        }
    }

    static void RefuseRadia(byte[] payload, string why)
    {
        try { new RCSpectrum { buffer = payload, SIZE = payload.Length }.DecodePacket(); }
        catch (InvalidDataException) { return; }
        throw new Exception(why);
    }

    sealed class UiQueue : System.Threading.SynchronizationContext
    {
        internal readonly System.Collections.Generic.Queue<Action> Work = new System.Collections.Generic.Queue<Action>();
        public override void Post(System.Threading.SendOrPostCallback d, object state) { Work.Enqueue(() => d(state)); }
    }

    public static void TestBleClearInterrupted()
    {
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
        var saved = AppUi.Probe;
        var ui = MainForm.originalContext;
        var pending = new UiQueue();
        MainForm.originalContext = pending;
        try
        {
            foreach (var type in new[] { typeof(RadiaCodeIn), typeof(ObsidianIn) })
            {
                // Inert instances only. The real constructors start BLE discovery and polling.
                var input = System.Runtime.Serialization.FormatterServices.GetUninitializedObject(type);
                GC.SuppressFinalize(input);
                type.GetField("stateLock", flags).SetValue(input, new object());
                type.GetField("thread_alive", flags).SetValue(input, true);
                var state = type.GetField("state", flags);
                Func<string, object> value = name => Enum.Parse(state.FieldType, name);
                Func<string, bool> auto = name => (bool)type.GetMethod("setStatusAuto", flags)
                    .Invoke(input, new[] { value(name) });
                var ctlType = type == typeof(RadiaCodeIn) ? typeof(RadiaCodeDeviceController) : typeof(ObsidianDeviceController);
                var controller = (DeviceController)System.Runtime.Serialization.FormatterServices.GetUninitializedObject(ctlType);
                GC.SuppressFinalize(controller);
                var data = new ResultData();
                data.DeviceConfig.Guid = Guid.NewGuid().ToString();
                data.MeasurementController = new MeasurementController(null, data) { DeviceController = controller };
                ctlType.GetField("deviceGuid", flags).SetValue(controller, data.DeviceConfig.Guid);
                ctlType.GetField("subscribedInstance", flags).SetValue(controller, input);
                ctlType.GetField("status", flags)?.SetValue(controller, "Recording"); // stale event
                string refusal = null;
                AppUi.Probe = (kind, message, title) => { refusal = message; return false; };
                state.SetValue(input, value("Reconnecting"));
                Check(!data.MeasurementController.ConfirmAndClearAsking(() => true) &&
                    refusal != null && refusal.Contains("Reconnecting"), "BLE disconnected clear accepted " + type.Name);
                state.SetValue(input, value("Recording"));
                data.ResultDataStatus.Recording = true;
                var spectrum = data.EnergySpectrum = new EnergySpectrum(1, 1024);
                ctlType.GetField("resultData", flags).SetValue(controller, data);
                ctlType.GetField("resultDataStatus", flags).SetValue(controller, data.ResultDataStatus);
                ctlType.GetField("pulseDetector", flags).SetValue(controller, new PulseDetector { EnergySpectrum = spectrum });
                Action<DateTime, int> post = (stamp, n) =>
                {
                    var bins = new int[1024];
                    bins[42] = n;
                    object frame = type == typeof(RadiaCodeIn)
                        ? (object)new RadiaCodeInDataReadyArgs(bins, n, n, stamp)
                        : new ObsidianInDataReadyArgs(bins, n, n, stamp);
                    ctlType.GetMethod("DataIn_DataReady", flags).Invoke(controller, new[] { input, frame });
                };
                post(DateTime.Now.AddSeconds(-1), 73);
                Check(controller.TryClearMeasurementResult(data) && state.GetValue(input).ToString() == "Resetting",
                    "BLE reset refused " + type.Name);
                pending.Work.Dequeue()();
                Check(spectrum.ValidPulseCount == 0 && spectrum.Spectrum[42] == 0 && spectrum.MeasurementTime == 0,
                    "BLE old packet after clear " + type.Name);
                Action<Func<bool>> finish = connected => type.GetMethod("FinishReset", flags)
                    .Invoke(input, new object[] { connected });
                Check(!auto("Recording"), "BLE stale poll completed reset " + type.Name);
                finish(() => true);
                Check(state.GetValue(input).ToString() == "Connected", "BLE normal reset completion " + type.Name);
                post(DateTime.Now.AddSeconds(1), 2);
                pending.Work.Dequeue()();
                Check(spectrum.ValidPulseCount == 2 && spectrum.Spectrum[42] == 2 && spectrum.MeasurementTime == 2,
                    "BLE new packet after clear " + type.Name);
                if (type == typeof(ObsidianIn))
                {
                    ctlType.GetMethod("ObsidianDeviceController_Status", flags).Invoke(controller,
                        new object[] { input, new ObsidianStatusArgs("Faulted") });
                    ctlType.GetMethod("ObsidianDeviceController_PortFailure", flags).Invoke(controller,
                        new object[] { input, EventArgs.Empty });
                    ctlType.GetField("measurementGeneration", flags).SetValue(controller, 1);
                    pending.Work.Dequeue()();
                    pending.Work.Dequeue()();
                    Check(data.ResultDataStatus.Recording, "Obsidian stale stop");
                }
                Check(controller.TryClearMeasurementResult(data), "BLE second clear " + type.Name);
                auto("Reconnecting");
                Check(state.GetValue(input).ToString() == "Faulted" && !auto("Connected") && !auto("Recording") &&
                    (string)type.GetProperty("LastFailure").GetValue(input) == BecquerelMonitor.Properties.Resources.ERRBleClearInterrupted,
                    "BLE silent reconnect after clear " + type.Name);
                type.GetMethod("setStatus", flags).Invoke(input, new[] { value("Starting") });
                Check(auto("Connected") && auto("Recording"), "BLE explicit restart blocked " + type.Name);
                foreach (Func<bool> link in new Func<bool>[] { () => false, () => throw new ObjectDisposedException("BLE") })
                {
                    Check(controller.TryClearMeasurementResult(data), "BLE delayed loss setup");
                    finish(link);
                    Check(state.GetValue(input).ToString() == "Faulted" && !auto("Reconnecting"),
                        "BLE ignored delayed disconnect " + type.Name);
                    type.GetMethod("setStatus", flags).Invoke(input, new[] { value("Starting") });
                    Check(auto("Connected"), "BLE recovery after delayed loss");
                }
            }
        }
        finally { AppUi.Probe = saved; MainForm.originalContext = ui; }
    }

    public static void TestRadiaCodeBlocks()
    {
        byte[] raw = RadiaPacket();
        var packet = new RCSpectrum { buffer = raw, SIZE = raw.Length };
        packet.DecodePacket();
        int[] expected = { 255, 127, 254, 30254, 128558, 63022, 2000000000, int.MaxValue };
        Check(packet.SPECTRUM.SequenceEqual(expected.Concat(new int[1016])) && packet.TIME_S == 90001 &&
            packet.A0 == -1.5f && packet.A1 == 3.125f && packet.A2 == 0.00001f, "BLE RadiaCode block values");
        var snapshot = new RadiaCodeInDataReadyArgs(packet.SPECTRUM, (int)packet.TIME_S,
            packet.SPECTRUM.Sum(c => (long)c));
        packet.SPECTRUM[0] = 0;
        Check(snapshot.Hystogram[0] == 255 && snapshot.SUM == expected.Sum(c => (long)c), "RadiaCode snapshot ownership");
        BitConverter.GetBytes(int.MaxValue).CopyTo(raw, 16);
        packet.DecodePacket();
        Check(packet.TIME_S == int.MaxValue, "RadiaCode maximum time");
        BitConverter.GetBytes(0x80000000u).CopyTo(raw, 16);
        RefuseRadia(raw, "RadiaCode time overflow accepted");
        BitConverter.GetBytes(90001).CopyTo(raw, 16);
        var negative = (byte[])raw.Clone();
        negative[34] = 1; // 1 plus the following -128 delta
        RefuseRadia(negative, "RadiaCode negative delta accepted");
        for (int i = 0; i < raw.Length; i++)
            RefuseRadia(raw.Take(i).ToArray(), "RadiaCode truncated payload " + i);
        raw[raw.Length - 3] = 128; // absolute unsigned 0x80ffffff cannot fit an Int32 bin
        RefuseRadia(raw, "RadiaCode unsigned overflow accepted");
    }

    static int[] Obsidian(byte[] raw, int chunk, int seconds)
    {
        var type = typeof(ObsidianIn).GetNestedType("ObsidianSpectrumPacket", BindingFlags.NonPublic);
        object packet = Activator.CreateInstance(type, true);
        for (int offset = 0; offset < raw.Length; offset += chunk)
            type.GetMethod("Append").Invoke(packet, new object[] { raw.Skip(offset).Take(chunk).ToArray() });
        try { type.GetMethod("Decode").Invoke(packet, null); }
        catch (TargetInvocationException e) when (e.InnerException is InvalidDataException)
        {
            Check(!(bool)type.GetField("COMPLETE").GetValue(packet) && type.GetField("SPECTRUM").GetValue(packet) == null,
                "partial Obsidian published");
            return null;
        }
        Check((bool)type.GetField("COMPLETE").GetValue(packet) && (int)type.GetField("TIME_S").GetValue(packet) == seconds,
            "Obsidian time");
        return (int[])type.GetField("SPECTRUM").GetValue(packet);
    }

    public static void TestObsidianPayload()
    {
        byte[] raw = new byte[4102];
        int[] bins = Enumerable.Range(0, 1024).Select(i => i * 2000).ToArray();
        bins[1023] = int.MaxValue;
        Buffer.BlockCopy(bins, 0, raw, 0, 4096);
        BitConverter.GetBytes(90001).CopyTo(raw, 4096);
        raw[4100] = 0xff; raw[4101] = 0xfe;
        foreach (int chunk in new[] { 19, 244, 512 })
        foreach (int length in new[] { 4100, 4102 })
        {
            var decoded = Obsidian(raw.Take(length).ToArray(), chunk, 90001);
            Check(decoded != null && decoded.SequenceEqual(bins), "Obsidian channel values");
            var snapshot = new ObsidianInDataReadyArgs(decoded, 90001, decoded.Sum(c => (long)c));
            decoded[1023] = 0;
            Check(snapshot.Hystogram[1023] == int.MaxValue && snapshot.SUM == bins.Sum(c => (long)c),
                "Obsidian snapshot ownership");
        }
        var bad = (byte[])raw.Clone(); bad[4095] = 128;
        Check(Obsidian(bad, 244, 90001) == null, "Obsidian unsigned overflow accepted");
        Check(Obsidian(raw.Take(4099).ToArray(), 244, 90001) == null, "Obsidian incomplete time accepted");
        BitConverter.GetBytes(int.MaxValue).CopyTo(raw, 4096);
        Check(Obsidian(raw, 244, int.MaxValue) != null, "Obsidian maximum time");
        BitConverter.GetBytes(0x80000000u).CopyTo(raw, 4096);
        Check(Obsidian(raw, 244, 0) == null, "Obsidian time overflow accepted");
    }
}
