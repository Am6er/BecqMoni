using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.Serialization.Json;
using System.Text;
using System.Threading;
using BecquerelMonitor.Utils;
using static BecquerelMonitor.WaterfallText;

namespace BecquerelMonitor
{
    // One source row at a time. Never use the sampled/rendered view or its energy band.
    internal sealed class RcspgWriter
    {
        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
        readonly bool android;
        readonly int channels;
        readonly double[] coefficients;
        internal double? ApproximationError { get; }

        internal RcspgWriter(IWaterfallReader source, bool android)
        {
            this.android = android;
            channels = Math.Min(1024, source.ChannelCount);
            var original = source.Calibration;
            if (original == null || original.Length < 2)
            {
                if (android) throw new InvalidDataException(Get("RcNeedScale"));
                return;
            }
            int length = original.Length;
            while (length > 2 && original[length - 1] == 0) length--;
            if (length > 5) throw new InvalidDataException(Get("RcDegree"));
            var scale = new PolynomialEnergyCalibration
            {
                PolynomialOrder = length - 1, Coefficients = original.Take(length).ToArray()
            };
            if (source.ChannelCount != channels)
            {
                var spectrum = new EnergySpectrum(1, source.ChannelCount) { EnergyCalibration = scale };
                scale = SpectrumAriphmetics.RescaleCalibration(spectrum, channels);
            }
            coefficients = scale.Coefficients;
            if (coefficients.Any(v => double.IsNaN(v) || double.IsInfinity(v)))
                throw new InvalidDataException(Get("RcDegree"));
            if (!android) return;

            // The Android Spectrum record only has room for three IEEE single values.
            var c = coefficients;
            if (length > 3)
            {
                var x = Enumerable.Range(0, channels).Select(i => (double)i).ToArray();
                var y = x.Select(i => scale.ChannelToEnergy((int)i)).ToArray();
                c = MathNet.Numerics.Fit.Polynomial(x, y, 2);
            }
            coefficients = new[] { (double)(float)c[0], (double)(float)c[1], c.Length > 2 ? (double)(float)c[2] : 0 };
            double error = 0, prior = double.NegativeInfinity;
            for (int i = 0; i < channels; i++)
            {
                double value = coefficients[0] + i * (coefficients[1] + i * coefficients[2]);
                if (!(value > prior) || double.IsInfinity(value)) throw new InvalidDataException(Get("RcNeedScale"));
                error = Math.Max(error, Math.Abs(value - scale.ChannelToEnergy(i)));
                prior = value;
            }
            if (length > 3) ApproximationError = error;
        }

        static string Quote(string value)
        {
            using (var buffer = new MemoryStream())
            {
                new DataContractJsonSerializer(typeof(string)).WriteObject(buffer, value ?? "");
                return Encoding.UTF8.GetString(buffer.ToArray());
            }
        }

        static string SingleLine(string value) => (value ?? "").Replace('\t', ' ').Replace('\r', ' ').Replace('\n', ' ');

        long Header(StreamWriter output, string title, string serial, long ticks)
        {
            if (!android)
            {
                output.Write("{\"title\":" + Quote(title) + ",\"deviceId\":" + Quote(serial) +
                    ",\"deviceModel\":\"BecqMoni\",\"id\":\"" + Guid.NewGuid().ToString("D") +
                    "\",\"channelCount\":" + channels.ToString(Inv) + ",\"startTimeTimestamp\":" + Time(ticks) +
                    ",\"coefficients\":" + (coefficients == null ? "null" :
                        "[" + string.Join(",", coefficients.Select(v => v.ToString("R", Inv))) + "]") +
                    ",\"spectrums\":[");
                return 0;
            }
            string timestamp = Time(ticks);
            output.Write("Spectrogram: " + SingleLine(title) + "\tTime: " +
                new DateTime(ticks, DateTimeKind.Utc).ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", Inv) +
                "\tTimestamp: " + timestamp + "\tAccumulation time: ");
            output.Flush();
            long position = output.BaseStream.Position;
            output.WriteLine("0000000000000000000\tChannels: " + channels.ToString(Inv) +
                "\tDevice serial: " + SingleLine(serial) + "\tFlags: 1\tComment: ");
            // Empty baseline: the first exported interval is already an increment.
            var baseline = new byte[16 + 4 * channels];
            for (int i = 0; i < 3; i++)
                BitConverter.GetBytes((float)coefficients[i]).CopyTo(baseline, 4 + 4 * i);
            output.WriteLine("Spectrum: " + BitConverter.ToString(baseline).Replace('-', ' '));
            return position;
        }

        string Time(long ticks)
        {
            if (ticks <= 0)
            {
                if (android) throw new InvalidDataException(Get("RcNeedTime"));
                return "null";
            }
            var date = new DateTime(ticks, DateTimeKind.Utc);
            if (android) return date.ToFileTimeUtc().ToString(Inv);
            long ms = new DateTimeOffset(date).ToUnixTimeMilliseconds();
            if (ms < 0) throw new InvalidDataException(Get("RcNeedTime"));
            return ms.ToString(Inv);
        }

        internal void Save(IWaterfallReader source, long rows, string destination, CancellationToken token,
            IProgress<long> progress)
        {
            if (rows <= 0 || rows > source.Count) throw new InvalidDataException(Get("Replaced"));
            var path = Path.GetFullPath(destination);
            var temp = Path.Combine(Path.GetDirectoryName(path), Path.GetRandomFileName());
            bool created = false;
            try
            {
                using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536))
                {
                    created = true;
                    using (var output = new StreamWriter(stream, new UTF8Encoding(false), 65536, true))
                        Write(source, rows, Path.GetFileNameWithoutExtension(path), output, token, progress);
                    stream.Flush(true);
                }
                token.ThrowIfCancellationRequested();
                (source as AswfV7Reader)?.CheckSnapshot();
                if (File.Exists(path)) File.Replace(temp, path, null);
                else File.Move(temp, path);
                created = false;
            }
            finally { if (created) File.Delete(temp); }
        }

        void Write(IWaterfallReader source, long rows, string title, StreamWriter output,
            CancellationToken token, IProgress<long> progress)
        {
            var input = new int[source.ChannelCount];
            var bins = channels == input.Length ? input : new int[channels];
            var cumulative = new double[input.Length + 1];
            long seconds = 0, position = 0;
            var line = new StringBuilder(4096);
            var timer = System.Diagnostics.Stopwatch.StartNew();
            for (long i = 0; i < rows; i++)
            {
                token.ThrowIfCancellationRequested();
                if (!source.ReadRow(i, input, out var row))
                    throw new InvalidDataException(Format("RcBadRow", i + 1));
                if (row.Microseconds != 0) throw new InvalidDataException(Format("RcFractionalTime", i + 1));
                long ticks = row.UtcTicks;
                if (ticks == 0 && row.HasDate)
                    ticks = DateTimeOffset.FromUnixTimeSeconds(row.Timestamp).UtcTicks;
                if (i == 0) position = Header(output, title, source.Serial, ticks - (long)row.Duration * TimeSpan.TicksPerSecond);
                seconds = checked(seconds + row.Duration);
                if (bins != input)
                {
                    SpectrumAriphmetics.ConcatInto(input, bins, cumulative);
                    // The RCSPG reader accepts non-negative Int32 counts only.
                    long total = 0;
                    foreach (int value in bins)
                    {
                        if (value < 0) throw new InvalidDataException(Format("RcOverflow", i + 1));
                        total += value;
                    }
                    if (total != cumulative[input.Length]) throw new InvalidDataException(Format("RcOverflow", i + 1));
                }
                line.Clear();
                if (android) line.Append(Time(ticks)).Append('\t').Append(row.Duration.ToString(Inv));
                else
                {
                    if (i != 0) line.Append(',');
                    line.Append("{\"timestamp\":").Append(Time(ticks)).Append(",\"collectTime\":")
                        .Append(row.Duration.ToString(Inv)).Append(",\"pulses\":[");
                }
                int last = bins.Length - 1;
                while (last > 0 && bins[last] == 0) last--;
                for (int j = 0; j <= last; j++)
                {
                    if (android) line.Append('\t');
                    else if (j != 0) line.Append(',');
                    if (bins[j] < 10) line.Append((char)('0' + bins[j]));
                    else line.Append(bins[j].ToString(Inv));
                }
                if (!android) line.Append("]}");
                output.WriteLine(line.ToString());
                if (timer.ElapsedMilliseconds >= 250) { progress?.Report(i + 1); timer.Restart(); }
            }
            if (android)
            {
                output.Flush();
                output.BaseStream.Position = position;
                output.Write(seconds.ToString("D19", Inv));
            }
            else output.WriteLine("]}");
        }
    }
}
