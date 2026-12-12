using System;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;

namespace BecquerelMonitor
{
    /// <summary>Streaming reader for the JSON and tabular-text RadiaCode RCSPG exports.</summary>
    internal sealed class RcspgParser
    {
        const int MaxChannels = 8192;
        const int MaxLineLength = 128 * 1024;
        const int MaxJsonDepth = 64;
        const int MaxJsonStringLength = 1024 * 1024;
        const long UnixEpochTicks = 621355968000000000L;
        const long FileTimeEpochTicks = 504911232000000000L;
        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
        static readonly UTF8Encoding StrictUtf8 = new UTF8Encoding(false, true);

        internal int Channels { get; private set; }
        internal double[] Calibration { get; private set; }
        internal string Serial { get; private set; }
        internal long StartUtcTicks { get; private set; }
        internal bool IsJson { get; private set; }

        RcspgParser() { }

        internal static RcspgParser Parse(Stream input, Action<long, int, int[], int> emit, CancellationToken token)
        {
            if (input == null) throw new ArgumentNullException(nameof(input));
            if (emit == null) throw new ArgumentNullException(nameof(emit));
            using (var reader = new StreamReader(input, StrictUtf8, true, 65536, true))
            {
                while (reader.Peek() == 0xFEFF || char.IsWhiteSpace((char)reader.Peek()))
                {
                    token.ThrowIfCancellationRequested();
                    reader.Read();
                }
                int first = reader.Peek();
                if (first < 0) throw Invalid();
                return first == '{' ? ParseJson(reader, emit, token) : ParseText(reader, emit, token);
            }
        }

        static RcspgParser ParseJson(StreamReader reader, Action<long, int, int[], int> emit, CancellationToken token)
        {
            var parser = new JsonParser(reader, token);
            var result = new RcspgParser { IsJson = true };
            bool seenSpectrums = false;
            int maximumLength = 0;
            long firstTimestampMs = 0;
            long rows = 0;
            parser.Expect('{');
            var root = new ObjectKeys();
            if (!parser.TryEndObject())
            {
                while (true)
                {
                    string key = parser.ReadString();
                    root.Add(key);
                    parser.Expect(':');
                    switch (key)
                    {
                        case "spectrums":
                            if (seenSpectrums) throw Invalid();
                            seenSpectrums = true;
                            ParseSpectrumArray(parser, emit, ref maximumLength, ref rows, ref firstTimestampMs, token);
                            break;
                        case "channelCount":
                            result.Channels = ParseOptionalPositiveInt(parser, result.Channels);
                            break;
                        case "coefficients":
                            result.Calibration = ParseCoefficients(parser);
                            break;
                        case "deviceId":
                            result.Serial = parser.ReadNullableString();
                            break;
                        case "startTimeTimestamp":
                            long start = parser.ReadNullableInteger();
                            if (start != 0) result.StartUtcTicks = UnixMillisecondsToTicks(start);
                            break;
                        default:
                            parser.SkipValue(1);
                            break;
                    }
                    if (parser.TryEndObject()) break;
                    parser.Expect(',');
                }
            }
            parser.EnsureEnd();
            if (!seenSpectrums || rows == 0) throw Invalid();
            if (result.Channels == 0) result.Channels = maximumLength;
            if (result.Channels < 1 || result.Channels > MaxChannels || maximumLength > result.Channels) throw Invalid();
            if (result.StartUtcTicks == 0 && firstTimestampMs != 0)
                result.StartUtcTicks = UnixMillisecondsToTicks(firstTimestampMs);
            return result;
        }

        static void ParseSpectrumArray(JsonParser parser, Action<long, int, int[], int> emit,
            ref int maximumLength, ref long rows, ref long firstTimestampMs, CancellationToken token)
        {
            parser.Expect('[');
            if (parser.TryEndArray()) return;
            var pulses = new int[MaxChannels];
            int priorLength = 0;
            while (true)
            {
                token.ThrowIfCancellationRequested();
                parser.Expect('{');
                var keys = new ObjectKeys();
                long timestamp = 0;
                int duration = 0;
                int length = 0;
                bool hasPulses = false, hasCollectTime = false;
                if (!parser.TryEndObject())
                {
                    while (true)
                    {
                        string key = parser.ReadString();
                        keys.Add(key);
                        parser.Expect(':');
                        switch (key)
                        {
                            case "pulses":
                                hasPulses = true;
                                Array.Clear(pulses, 0, priorLength);
                                ParsePulses(parser, pulses, out length);
                                break;
                            case "timestamp":
                                timestamp = parser.ReadNullableInteger();
                                break;
                            case "collectTime":
                                hasCollectTime = true;
                                duration = parser.ReadSeconds();
                                break;
                            default:
                                parser.SkipValue(2);
                                break;
                        }
                        if (parser.TryEndObject()) break;
                        parser.Expect(',');
                    }
                }
                if (!hasPulses || !hasCollectTime || timestamp < 0 || duration < 0) throw Invalid();
                if (rows == 0) firstTimestampMs = timestamp;
                emit(timestamp == 0 ? 0 : UnixMillisecondsToTicks(timestamp), duration, pulses, length);
                rows = checked(rows + 1);
                if (length > maximumLength) maximumLength = length;
                priorLength = length;
                if (parser.TryEndArray()) break;
                parser.Expect(',');
            }
        }

        static void ParsePulses(JsonParser parser, int[] values, out int length)
        {
            length = 0;
            parser.Expect('[');
            if (parser.TryEndArray()) return;
            while (true)
            {
                if (length == values.Length) throw Invalid();
                values[length++] = parser.ReadCount();
                if (parser.TryEndArray()) break;
                parser.Expect(',');
            }
        }

        static double[] ParseCoefficients(JsonParser parser)
        {
            if (parser.TryNull()) return null;
            parser.Expect('[');
            if (parser.TryEndArray()) return null;
            var result = new double[5];
            int count = 0;
            while (true)
            {
                if (count == result.Length) throw Invalid();
                result[count++] = parser.ReadFiniteDouble();
                if (parser.TryEndArray()) break;
                parser.Expect(',');
            }
            if (count < 2) throw Invalid();
            var exact = new double[count];
            Array.Copy(result, exact, count);
            return exact;
        }

        static int ParseOptionalPositiveInt(JsonParser parser, int prior)
        {
            if (parser.TryNull()) return prior;
            long value = parser.ReadInteger();
            if (value < 1 || value > MaxChannels || (prior != 0 && prior != value)) throw Invalid();
            return (int)value;
        }

        static RcspgParser ParseText(StreamReader reader, Action<long, int, int[], int> emit, CancellationToken token)
        {
            string headerLine = null;
            string line;
            while ((line = ReadLineBounded(reader)) != null)
            {
                token.ThrowIfCancellationRequested();
                if (!string.IsNullOrWhiteSpace(line)) { headerLine = line; break; }
            }
            if (headerLine == null || !headerLine.StartsWith("Spectrogram:", StringComparison.Ordinal)) throw Invalid();
            var header = ParseHeader(headerLine);
            int channels = 0;
            if (header.TryGetValue("Channels", out string channelText) &&
                (!int.TryParse(channelText, NumberStyles.None, Inv, out channels) || channels < 1 || channels > MaxChannels)) throw Invalid();
            long start = 0;
            if (header.TryGetValue("Timestamp", out string timestampText) && timestampText.Length != 0)
                start = ParseFileTime(timestampText);
            string serial = header.TryGetValue("Device serial", out string serialText) ? serialText : null;
            var result = new RcspgParser { Channels = channels, StartUtcTicks = start, Serial = serial, IsJson = false };
            var counts = new int[MaxChannels];
            int priorLength = 0;
            int maximumLength = 0;
            int spectrumChannels = 0;
            long rows = 0;
            bool firstRow = true;
            while ((line = ReadLineBounded(reader)) != null)
            {
                token.ThrowIfCancellationRequested();
                if (string.IsNullOrWhiteSpace(line)) continue;
                if (firstRow && line.StartsWith("Spectrum:", StringComparison.Ordinal))
                {
                    result.Calibration = ParseTextCalibration(line, channels, out spectrumChannels);
                    firstRow = false;
                    continue;
                }
                if (line.StartsWith("Spectrum:", StringComparison.Ordinal)) throw Invalid();
                Array.Clear(counts, 0, priorLength);
                int length;
                long fileTime;
                int duration;
                ParseTextRow(line, counts, channels, out fileTime, out duration, out length, token);
                if (rows == 0 && result.StartUtcTicks == 0) result.StartUtcTicks = fileTime;
                emit(fileTime, duration, counts, length);
                rows = checked(rows + 1);
                priorLength = length;
                if (length > maximumLength) maximumLength = length;
                firstRow = false;
            }
            if (rows == 0) throw Invalid();
            if (result.Channels == 0) result.Channels = spectrumChannels > 0 ? spectrumChannels : maximumLength;
            if (result.Channels < 1 || result.Channels > MaxChannels || maximumLength > result.Channels) throw Invalid();
            return result;
        }

        static void ParseTextRow(string line, int[] counts, int declaredChannels, out long fileTime,
            out int duration, out int length, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            string[] parts = line.Split('\t');
            if (parts.Length < 2 || parts.Length > MaxChannels + 2) throw Invalid();
            fileTime = ParseFileTime(parts[0].Trim());
            duration = ParseNonNegativeInt(parts[1].Trim());
            length = parts.Length - 2;
            if (declaredChannels > 0 && length > declaredChannels) throw Invalid();
            for (int i = 0; i < length; i++) counts[i] = ParseNonNegativeInt(parts[i + 2].Trim());
        }

        static double[] ParseTextCalibration(string line, int channels, out int spectrumChannels)
        {
            spectrumChannels = 0;
            string body = line.Substring(line.IndexOf(':') + 1).Trim();
            if (body.Length == 0 || body.Length > MaxLineLength) throw Invalid();
            string[] tokens = body.Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
            if (tokens.Length < 20 || (tokens.Length - 16) % 4 != 0) throw Invalid();
            spectrumChannels = (tokens.Length - 16) / 4;
            if (spectrumChannels < 1 || spectrumChannels > MaxChannels || (channels > 0 && spectrumChannels != channels)) throw Invalid();
            var bytes = new byte[tokens.Length];
            for (int i = 0; i < tokens.Length; i++)
            {
                if (tokens[i].Length != 2 || !byte.TryParse(tokens[i], NumberStyles.AllowHexSpecifier, Inv, out bytes[i])) throw Invalid();
            }
            double[] coefficients = new double[3];
            for (int i = 0; i < 3; i++)
            {
                float value = BitConverter.ToSingle(bytes, 4 + i * 4);
                if (float.IsNaN(value) || float.IsInfinity(value)) throw Invalid();
                coefficients[i] = value;
            }
            return coefficients;
        }

        static System.Collections.Generic.Dictionary<string, string> ParseHeader(string line)
        {
            var result = new System.Collections.Generic.Dictionary<string, string>(StringComparer.Ordinal);
            string[] parts = line.Split('\t');
            for (int i = 1; i < parts.Length; i++)
            {
                int colon = parts[i].IndexOf(':');
                if (colon <= 0) continue;
                string key = parts[i].Substring(0, colon).Trim();
                string value = parts[i].Substring(colon + 1).Trim();
                if (result.ContainsKey(key)) throw Invalid();
                result.Add(key, value);
            }
            return result;
        }

        static string ReadLineBounded(StreamReader reader)
        {
            var line = new StringBuilder();
            int ch;
            while ((ch = reader.Read()) >= 0 && ch != '\n')
            {
                if (line.Length == MaxLineLength) throw Invalid();
                if (ch != '\r') line.Append((char)ch);
            }
            if (ch < 0 && line.Length == 0) return null;
            return line.ToString();
        }

        static long ParseFileTime(string value)
        {
            if (value.Length == 0) throw Invalid();
            long fileTime;
            if (!long.TryParse(value, NumberStyles.None, Inv, out fileTime) || fileTime < 0) throw Invalid();
            long ticks;
            try { ticks = checked(FileTimeEpochTicks + fileTime); }
            catch (OverflowException) { throw Invalid(); }
            if (ticks > DateTime.MaxValue.Ticks) throw Invalid();
            return ticks;
        }

        static long UnixMillisecondsToTicks(long milliseconds)
        {
            long ticks;
            try { ticks = checked(UnixEpochTicks + checked(milliseconds * TimeSpan.TicksPerMillisecond)); }
            catch (OverflowException) { throw Invalid(); }
            if (ticks < DateTime.MinValue.Ticks || ticks > DateTime.MaxValue.Ticks) throw Invalid();
            return ticks;
        }

        static int ParseNonNegativeInt(string value)
        {
            int number;
            if (!int.TryParse(value, NumberStyles.None, Inv, out number) || number < 0) throw Invalid();
            return number;
        }

        static InvalidDataException Invalid() => new InvalidDataException(WaterfallText.Get("BadRcspg"));

        sealed class JsonParser
        {
            readonly StreamReader reader;
            readonly CancellationToken token;
            internal JsonParser(StreamReader reader, CancellationToken token) { this.reader = reader; this.token = token; }

            internal void Expect(char expected)
            {
                SkipWhitespace();
                if (reader.Read() != expected) throw Invalid();
            }

            internal bool TryEndObject()
            {
                SkipWhitespace();
                if (reader.Peek() != '}') return false;
                reader.Read();
                return true;
            }

            internal bool TryEndArray()
            {
                SkipWhitespace();
                if (reader.Peek() != ']') return false;
                reader.Read();
                return true;
            }

            internal string ReadString()
            {
                SkipWhitespace();
                if (reader.Read() != '"') throw Invalid();
                var value = new StringBuilder();
                while (true)
                {
                    token.ThrowIfCancellationRequested();
                    int n = reader.Read();
                    if (n < 0 || n < 0x20 || value.Length >= MaxJsonStringLength) throw Invalid();
                    char c = (char)n;
                    if (c == '"') return value.ToString();
                    if (c != '\\') { value.Append(c); continue; }
                    int escape = reader.Read();
                    switch (escape)
                    {
                        case '"': value.Append('"'); break;
                        case '\\': value.Append('\\'); break;
                        case '/': value.Append('/'); break;
                        case 'b': value.Append('\b'); break;
                        case 'f': value.Append('\f'); break;
                        case 'n': value.Append('\n'); break;
                        case 'r': value.Append('\r'); break;
                        case 't': value.Append('\t'); break;
                        case 'u': value.Append(ReadHexChar()); break;
                        default: throw Invalid();
                    }
                }
            }

            char ReadHexChar()
            {
                int result = 0;
                for (int i = 0; i < 4; i++)
                {
                    int c = reader.Read();
                    int digit = c >= '0' && c <= '9' ? c - '0' :
                        c >= 'a' && c <= 'f' ? c - 'a' + 10 :
                        c >= 'A' && c <= 'F' ? c - 'A' + 10 : -1;
                    if (digit < 0) throw Invalid();
                    result = result * 16 + digit;
                }
                return (char)result;
            }

            internal string ReadNullableString()
            {
                SkipWhitespace();
                if (reader.Peek() == 'n') { ReadLiteral("null"); return null; }
                return ReadString();
            }

            internal bool TryNull()
            {
                SkipWhitespace();
                if (reader.Peek() != 'n') return false;
                ReadLiteral("null");
                return true;
            }

            internal long ReadNullableInteger()
            {
                if (TryNull()) return 0;
                return ReadInteger();
            }

            internal long ReadInteger()
            {
                string number = ReadNumber();
                long value;
                if (number.IndexOfAny(new[] { '.', 'e', 'E' }) >= 0 || !long.TryParse(number, NumberStyles.AllowLeadingSign, Inv, out value)) throw Invalid();
                return value;
            }

            internal int ReadCount()
            {
                SkipWhitespace();
                int c = reader.Peek();
                if (c < '0' || c > '9') throw Invalid();
                int value = 0;
                if (c == '0')
                {
                    reader.Read();
                    c = reader.Peek();
                    if (c >= '0' && c <= '9') throw Invalid();
                }
                else
                {
                    do
                    {
                        int digit = reader.Read() - '0';
                        if (value > (int.MaxValue - digit) / 10) throw Invalid();
                        value = value * 10 + digit;
                        c = reader.Peek();
                    }
                    while (c >= '0' && c <= '9');
                }
                c = reader.Peek();
                if (c >= 0 && !char.IsWhiteSpace((char)c) && c != ',' && c != ']') throw Invalid();
                return value;
            }

            internal int ReadSeconds()
            {
                string raw = ReadNumber();
                decimal number;
                if (!decimal.TryParse(raw, NumberStyles.Float, Inv, out number) || number < 0 || number > int.MaxValue || number != decimal.Truncate(number)) throw Invalid();
                return (int)number;
            }

            internal double ReadFiniteDouble()
            {
                double value;
                if (!double.TryParse(ReadNumber(), NumberStyles.Float, Inv, out value) || double.IsNaN(value) || double.IsInfinity(value)) throw Invalid();
                return value;
            }

            static void AppendNumber(StringBuilder value, char c)
            {
                if (value.Length >= 128) throw Invalid();
                value.Append(c);
            }

            string ReadNumber()
            {
                SkipWhitespace();
                var value = new StringBuilder();
                if (reader.Peek() == '-') AppendNumber(value, (char)reader.Read());
                int c = reader.Peek();
                if (c == '0') AppendNumber(value, (char)reader.Read());
                else
                {
                    if (c < '1' || c > '9') throw Invalid();
                    while ((c = reader.Peek()) >= '0' && c <= '9') AppendNumber(value, (char)reader.Read());
                }
                if (reader.Peek() == '.')
                {
                    AppendNumber(value, (char)reader.Read());
                    c = reader.Peek();
                    if (c < '0' || c > '9') throw Invalid();
                    while ((c = reader.Peek()) >= '0' && c <= '9') AppendNumber(value, (char)reader.Read());
                }
                c = reader.Peek();
                if (c == 'e' || c == 'E')
                {
                    AppendNumber(value, (char)reader.Read());
                    c = reader.Peek();
                    if (c == '+' || c == '-') AppendNumber(value, (char)reader.Read());
                    c = reader.Peek();
                    if (c < '0' || c > '9') throw Invalid();
                    while ((c = reader.Peek()) >= '0' && c <= '9') AppendNumber(value, (char)reader.Read());
                }
                if (value.Length == 0) throw Invalid();
                c = reader.Peek();
                if (c >= 0 && !char.IsWhiteSpace((char)c) && c != ',' && c != '}' && c != ']') throw Invalid();
                return value.ToString();
            }

            internal void SkipValue(int level)
            {
                token.ThrowIfCancellationRequested();
                if (level > MaxJsonDepth) throw Invalid();
                SkipWhitespace();
                int c = reader.Peek();
                if (c == '"') { ReadString(); return; }
                if (c == '{')
                {
                    reader.Read();
                    if (TryEndObject()) return;
                    while (true)
                    {
                        ReadString(); Expect(':'); SkipValue(level + 1);
                        if (TryEndObject()) return;
                        Expect(',');
                    }
                }
                if (c == '[')
                {
                    reader.Read();
                    if (TryEndArray()) return;
                    while (true)
                    {
                        SkipValue(level + 1);
                        if (TryEndArray()) return;
                        Expect(',');
                    }
                }
                if (c == 't') { ReadLiteral("true"); return; }
                if (c == 'f') { ReadLiteral("false"); return; }
                if (c == 'n') { ReadLiteral("null"); return; }
                ReadNumber();
            }

            internal void EnsureEnd()
            {
                SkipWhitespace();
                if (reader.Peek() != -1) throw Invalid();
            }

            void ReadLiteral(string text)
            {
                foreach (char c in text) if (reader.Read() != c) throw Invalid();
                int next = reader.Peek();
                if (next >= 0 && !char.IsWhiteSpace((char)next) && next != ',' && next != '}' && next != ']') throw Invalid();
            }

            void SkipWhitespace()
            {
                int c;
                while ((c = reader.Peek()) == ' ' || c == '\t' || c == '\r' || c == '\n')
                {
                    token.ThrowIfCancellationRequested();
                    reader.Read();
                }
            }
        }

        // Bound memory for duplicate detection even on malformed objects.
        sealed class ObjectKeys
        {
            readonly System.Collections.Generic.HashSet<string> values = new System.Collections.Generic.HashSet<string>(StringComparer.Ordinal);
            int characters;
            internal void Add(string value)
            {
                characters += value.Length;
                if (values.Count >= 4096 || characters > MaxJsonStringLength || !values.Add(value)) throw Invalid();
            }
        }
    }
}
