// Opt-in. Use only a free port connected to an Atom Spectra VCP.
// Does not start, clear, configure or stop acquisition. Never log the serial or raw data.
using System;
using System.Collections.Concurrent;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Threading;
using BecquerelMonitor;

static class VcpLiveReadProbe
{
    static string Read(AtomSpectraVCPIn device, string command)
    {
        if (command != "-inf" && command != "-cal") throw new ArgumentException();
        device.sendCommand(command);
        var method = typeof(AtomSpectraVCPIn).GetMethod("ReadQueryReply", BindingFlags.NonPublic | BindingFlags.Instance);
        string reply = (string)method.Invoke(device, new object[] { command, 4000 });
        if (string.IsNullOrEmpty(reply)) throw new TimeoutException(command);
        return reply;
    }

    static double Parameter(string info, string key)
    {
        var match = Regex.Match(info, @"(?:^|\s)" + key + @"\s+(\S+)");
        if (!match.Success) throw new Exception("missing " + key);
        return double.Parse(match.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture);
    }

    static double CheckInfo(string info)
    {
        double clock = Parameter(info, "F");
        double ticks = Parameter(info, "RISE") + Parameter(info, "FALL") + 1;
        string why;
        double dead = AtomSpectraDeviceConfig.DeadTimeFromInfo(info, out why);
        if (!(clock > 0 && ticks > 0 && Math.Abs(dead * clock - ticks) <= 1e-12 * ticks))
            throw new Exception("invalid dead time");
        Console.WriteLine("info OK, dead time {0:R} s", dead);
        return dead;
    }

    // Within a single acquisition every bin and the reject counter are cumulative.
    static int Compare(AtomSpectraVCPInDataReadyArgs prior, AtomSpectraVCPInDataReadyArgs next)
    {
        if (next.ElapsedTime < prior.ElapsedTime || next.InvalidPulses < prior.InvalidPulses ||
            next.Hystogram.Length != prior.Hystogram.Length) return 1;
        bool changed = false;
        for (int i = 0; i < next.Hystogram.Length; i++)
        {
            if (next.Hystogram[i] < prior.Hystogram[i]) return 1;
            if (next.Hystogram[i] > prior.Hystogram[i]) changed = true;
        }
        return (changed || prior.InvalidPulses != next.InvalidPulses) && prior.ElapsedTime == next.ElapsedTime ? 4 : 0;
    }

    static int SelfTest()
    {
        var before = new AtomSpectraVCPInDataReadyArgs(new[] { 10, 0 }, 0, 1, 2);
        if (Compare(before, new AtomSpectraVCPInDataReadyArgs(new[] { 10, 1 }, 0, 2, 3)) != 0 ||
            Compare(before, new AtomSpectraVCPInDataReadyArgs(new[] { 0, 11 }, 0, 2, 2)) != 1 ||
            Compare(before, new AtomSpectraVCPInDataReadyArgs(new[] { 10, 1 }, 0, 2, 1)) != 1 ||
            Compare(before, new AtomSpectraVCPInDataReadyArgs(new[] { 10, 1 }, 0, 1, 2)) != 4) return 1;
        Console.WriteLine("VCP snapshot controls OK");
        return 0;
    }

    static int Main(string[] args)
    {
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        if (args.Length == 1 && args[0] == "--self-test") return SelfTest();
        int opens = 1;
        if (args.Length < 1 || args.Length > 2 || !Regex.IsMatch(args[0], @"^COM[1-9][0-9]*$") ||
            (args.Length == 2 && (!int.TryParse(args[1], out opens) || opens < 1 || opens > 10))) return 2;
        DeviceType.InitializeDeviceTypes();
        AtomSpectraVCPInDataReadyArgs previous = null;
        long lastSum = 0;
        for (int i = 1; i <= opens; i++)
        {
            Console.WriteLine("open {0}/{1}", i, opens);
            int rc = ReadSession(args[0], ref previous, ref lastSum);
            if (rc != 0) return rc;
        }
        return 0;
    }

    static int ReadSession(string port, ref AtomSpectraVCPInDataReadyArgs previous, ref long lastSum)
    {
        string key = Guid.NewGuid().ToString();
        // This executable runs in a separate portable directory with an empty config/device.
        var map = DeviceConfigManager.GetInstance().DeviceConfigMap;
        map.Add(key, new DeviceConfigInfo { Guid = key, NumberOfChannels = 8192 });
        try
        {
            using (var frames = new BlockingCollection<AtomSpectraVCPInDataReadyArgs>())
            using (var device = AtomSpectraVCPIn.getInstance(key))
            {
                int portFailures = 0;
                device.PortFailure += (sender, e) => Interlocked.Increment(ref portFailures);
                device.DataReady += (sender, frame) => frames.Add(frame);
                device.setPort(port, 600000);
                Thread.Sleep(500);
                double tau = CheckInfo(Read(device, "-inf"));
                string calibration = Read(device, "-cal");
                int words = Regex.Matches(calibration, @"(?m)^[0-9a-fA-F]{8}\r?$").Count;
                if (words < 10) throw new Exception("short calibration");
                if (CheckInfo(Read(device, "-inf")) != tau) throw new Exception("inconsistent dead time");
                if (calibration != Read(device, "-cal")) throw new Exception("calibration changed");
                Console.WriteLine("calibration stable, {0} words", words);
                int withinSecond = 0;
                for (int i = 0; i < 3; i++)
                {
                    AtomSpectraVCPInDataReadyArgs frame;
                    if (!frames.TryTake(out frame, 1500))
                    {
                        bool sent = device.RequestShow();
                        if (!sent || !frames.TryTake(out frame, 3000))
                        {
                            var flag = typeof(AtomSpectraVCPIn).GetProperty("SnapshotRejected",
                                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
                            Console.WriteLine("No histogram. sent={0} portLost={1} rejected={2}. Acquisition left unchanged.",
                                sent, device.PortLost, flag == null ? "unknown" : flag.GetValue(device, null).ToString());
                            return 3;
                        }
                    }
                    long sum = frame.Hystogram.Sum(x => (long)x);
                    if (frame.Hystogram.Length != 8192 || frame.Hystogram.Any(x => x < 0) || frame.InvalidPulses < 0)
                        throw new Exception("invalid frame");
                    if (previous != null)
                    {
                        if (previous.Hystogram.Sum(x => (long)x) != lastSum ||
                            ReferenceEquals(previous.Hystogram, frame.Hystogram))
                            throw new Exception("snapshot reused");
                        int code = Compare(previous, frame);
                        if (code == 1) throw new Exception("cumulative counter regressed");
                        if (code == 4) ++withinSecond;
                    }
                    Console.WriteLine("frame {0}: seconds={1} valid={2} invalid={3}", i + 1, frame.ElapsedTime, sum, frame.InvalidPulses);
                    previous = frame;
                    lastSum = sum;
                }
                var rejected = typeof(AtomSpectraVCPIn).GetProperty("RejectedSnapshots",
                    BindingFlags.Instance | BindingFlags.NonPublic);
                long dropped = (long)rejected.GetValue(device, null);
                Console.WriteLine("Rejected snapshots={0} port failures={1} changes within second={2}",
                    dropped, portFailures, withinSecond);
                if (device.PortLost || portFailures != 0 || dropped != 0) return 5;
            }
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("VCP failed: " + ex.GetType().Name);
            return 1;
        }
        finally { map.Remove(key); }
    }
}
