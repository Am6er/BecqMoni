using System;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using static BecquerelMonitor.WaterfallText;

namespace BecquerelMonitor
{
    // AtomSpectra FORMAT: 3. See Maksim-Bartoshyk/atomspectra-waterfall,
    // shared/spectrum.js (deserializeSpectrum, deserializeDeltas).
    internal sealed class AtomSpectraParser
    {
        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
        readonly StreamReader input;
        readonly char[] line = new char[128 * 1024];
        long lineNumber;

        internal int Channels { get; private set; }
        internal double[] Calibration { get; private set; }
        internal string Serial { get; private set; }

        AtomSpectraParser(StreamReader input) { this.input = input; }

        internal static AtomSpectraParser Parse(Stream stream, Action<long, long, int[], int> emit, CancellationToken token)
        {
            using (var input = new StreamReader(stream, new UTF8Encoding(false, true), true, 65536, true))
            {
                var parser = new AtomSpectraParser(input);
                try { parser.Read(emit, token); }
                catch (Exception ex) when (ex is FormatException || ex is OverflowException ||
                    ex is ArgumentOutOfRangeException || ex is DecoderFallbackException)
                {
                    throw parser.Invalid();
                }
                return parser;
            }
        }

        InvalidDataException Invalid() => new InvalidDataException(Format("AtomInvalid", lineNumber));

        // Bound both malformed metadata and the channel line. Reuse the buffer
        // instead of allocating millions of strings with Split on large files.
        int ReadLine()
        {
            lineNumber++;
            int length = 0, c;
            while ((c = input.Read()) >= 0 && c != '\n')
            {
                if (length == line.Length) throw Invalid();
                line[length++] = (char)c;
            }
            if (c < 0 && length == 0) return -1;
            return length > 0 && line[length - 1] == '\r' ? length - 1 : length;
        }

        string Required()
        {
            int length = ReadLine();
            if (length < 0) throw Invalid();
            return new string(line, 0, length).Trim();
        }

        double Number()
        {
            double value = double.Parse(Required(), NumberStyles.Float, Inv);
            if (double.IsInfinity(value) || double.IsNaN(value)) throw Invalid();
            return value;
        }

        void Read(Action<long, long, int[], int> emit, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (Required() != "FORMAT: 3") throw Invalid();
            Required(); // description
            Required(); Required(); // base timestamps
            Required(); Required(); // GPS
            Required(); // name
            Serial = Required();
            if (Number() < 0) throw Invalid();
            Channels = int.Parse(Required(), NumberStyles.None, Inv);
            if (Channels < 2 || Channels > 8192) throw Invalid();
            int order = int.Parse(Required(), NumberStyles.None, Inv);
            if (order > 32) throw Invalid();
            Calibration = new double[order + 1];
            for (int i = 0; i <= order; i++) Calibration[i] = Number();

            // The spectrum accumulated BEFORE recording is not a time bin.
            for (int i = 0; i < Channels; i++)
            {
                token.ThrowIfCancellationRequested();
                Number();
            }

            var bins = new int[Channels];
            bool any = false;
            while (true)
            {
                token.ThrowIfCancellationRequested();
                int length = ReadLine();
                if (length < 0) break;
                if (length == 0) continue;
                long milliseconds = long.Parse(new string(line, 0, length).Trim(), NumberStyles.None, Inv);
                long ticks = milliseconds == 0 ? 0 : DateTimeOffset.FromUnixTimeMilliseconds(milliseconds).UtcTicks;
                Required(); Required(); // GPS may be unavailable
                decimal seconds = decimal.Parse(Required(), NumberStyles.Float, Inv);
                if (seconds < 0 || seconds > int.MaxValue) throw Invalid();
                decimal micros = seconds * 1000000m;
                if (micros != decimal.Truncate(micros)) throw Invalid();
                ReadCounts(bins);
                int n = Channels;
                while (n > 0 && bins[n - 1] == 0) n--;
                emit(ticks, (long)micros, bins, n);
                any = true;
            }
            if (!any) throw new InvalidDataException(Get("AtomNoRows"));
        }

        void ReadCounts(int[] bins)
        {
            int length = ReadLine(), pos = 0;
            for (int channel = 0; channel < Channels; channel++)
            {
                int start = pos, value = 0;
                while (pos < length && line[pos] >= '0' && line[pos] <= '9')
                    value = checked(value * 10 + (line[pos++] - '0'));
                if (pos == start) throw Invalid();
                if (pos < length && line[pos] == '.')
                {
                    pos++;
                    if (pos >= length || line[pos] != '0') throw Invalid();
                    while (pos < length && line[pos] == '0') pos++;
                }
                bins[channel] = value;
                if (pos < length && line[pos++] != '\t') throw Invalid();
            }
            // One trailing tab is normal. Extra counts would change the channel mapping.
            if (pos != length) throw Invalid();
        }
    }
}
