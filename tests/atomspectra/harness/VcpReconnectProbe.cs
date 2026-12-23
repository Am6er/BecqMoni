// Explicit hardware test. A known, free VCP port is required. Only request snapshots.
// Closing our own handle simulates a transport failure without cycling USB power.
using System;
using System.Collections.Concurrent;
using System.IO.Ports;
using System.Linq;
using System.Reflection;
using System.Threading;
using BecquerelMonitor;

static class VcpReconnectProbe
{
    sealed class QueueContext : SynchronizationContext
    {
        public readonly BlockingCollection<Action> Updates = new BlockingCollection<Action>();
        public override void Post(SendOrPostCallback d, object state) { Updates.Add(() => d(state)); }
    }

    static void Check(bool success, string reason)
    {
        if (!success) throw new Exception(reason);
    }

    static int Main(string[] args)
    {
        if (args.Length != 1 || !System.Text.RegularExpressions.Regex.IsMatch(args[0], @"^COM[1-9][0-9]*$")) return 2;
        DeviceType.InitializeDeviceTypes();
        string key = Guid.NewGuid().ToString();
        DeviceConfigManager.GetInstance().DeviceConfigMap.Add(key, new DeviceConfigInfo { Guid = key, NumberOfChannels = 8192 });
        var context = new QueueContext();
        MainForm.originalContext = context;
        var data = new ResultData();
        var spectrum = data.EnergySpectrum = new EnergySpectrum { Spectrum = new int[8192] };
        data.ResultDataStatus.Recording = true;
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var type = typeof(ResultData).Assembly.GetType("BecquerelMonitor.AtomSpectraDeviceController", true);
        using (var lost = new ManualResetEventSlim())
        using (var frames = new BlockingCollection<AtomSpectraVCPInDataReadyArgs>())
        using (var input = AtomSpectraVCPIn.getInstance(key))
        using (var controller = (IDisposable)Activator.CreateInstance(type))
        {
            type.GetField("resultData", flags).SetValue(controller, data);
            type.GetField("resultDataStatus", flags).SetValue(controller, data.ResultDataStatus);
            ((PulseDetector)type.GetProperty("PulseDetector").GetValue(controller)).EnergySpectrum = spectrum;
            type.GetMethod("SubscribeToData", flags).Invoke(controller, new object[] { input });
            int failures = 0;
            input.PortFailure += (sender, e) => { if (input.PortLost) { Interlocked.Increment(ref failures); lost.Set(); } };
            input.DataReady += (sender, frame) => frames.Add(frame);
            input.setPort(args[0], 600000);
            var port = (SerialPort)input.GetType().GetField("port", flags).GetValue(input);
            Check(SpinWait.SpinUntil(() => port.IsOpen, 4000), "open failed");
            AtomSpectraVCPInDataReadyArgs last = null;
            for (int i = 0; i < 4; ++i)
            {
                if (i != 0)
                {
                    lost.Reset();
                    port.Close();
                    Check(lost.Wait(4000), "loss was not detected");
                    Check(SpinWait.SpinUntil(() => port.IsOpen && !input.PortLost, 4000), "no reconnect");
                    Check(spectrum.Spectrum.SequenceEqual(last.Hystogram) && spectrum.MeasurementTime == last.ElapsedTime,
                        "document lost during failure");
                }
                Check(frames.Count == 0, "expected an idle port");
                AtomSpectraVCPInDataReadyArgs frame = null;
                for (int attempt = 1; attempt <= 3 && frame == null; attempt++)
                {
                    Check(input.RequestShow(), "request refused");
                    if (!frames.TryTake(out frame, 2000))
                        Console.WriteLine("Missing response #{0}, rejected={1} lost={2} open={3} failures={4}",
                            attempt, input.GetType().GetProperty("RejectedSnapshots", flags).GetValue(input),
                            input.PortLost, port.IsOpen, failures);
                }
                Check(frame != null, "no snapshot");
                Check(context.Updates.TryTake(out var update, 1000), "no posted update");
                update();
                long valid = frame.Hystogram.Sum(x => (long)x);
                Check(frame.Hystogram.Length == 8192 && spectrum.Spectrum.SequenceEqual(frame.Hystogram)
                    && spectrum.ValidPulseCount == valid && spectrum.TotalPulseCount == valid + frame.InvalidPulses
                    && data.ResultDataStatus.ElapsedTime.TotalSeconds == frame.ElapsedTime
                    && spectrum.MeasurementTime == frame.ElapsedTime && data.ResultDataStatus.Recording, "document mismatch");
                Check(last == null || (frame.ElapsedTime >= last.ElapsedTime && frame.InvalidPulses >= last.InvalidPulses
                    && !frame.Hystogram.Where((n, j) => n < last.Hystogram[j]).Any()), "counter regressed");
                Console.WriteLine("PASS failures={0} seconds={1} valid={2} rejected={3}", failures, frame.ElapsedTime, valid, frame.InvalidPulses);
                last = frame;
            }
            Check(failures == 3, "unexpected port failure count");
        }
        return 0;
    }
}
