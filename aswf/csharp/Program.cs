using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Web.Script.Serialization;

// Standalone ASWF 7/8 teaching example. Build with .NET Framework csc.exe.
internal static class Program
{
    const string Json =
        "{\"kind\":\"export\",\"source\":\"native\",\"title\":\"ASWF 7 " +
        "demo\",\"calibration\":[0,3],\"grids\":{\"1\":{\"channels\":65,\"calibration\":[0.25,45]},\"2\":{" +
        "\"channels\":1024,\"calibration\":[1,2.9]}},\"fields\":{\"16384\":\"org.example.humidity.v1\"}}";

    static readonly string[] Names = { "doseErrorPct", "compensated", "compensatedErrorPct",
        "fixTicks", "accuracyM", "heightM", "speedMps", "pressureMmHg", "speedAccuracyMps", "provider" };

    static int Main(string[] args)
    {
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;

            if (args.Length == 0 ||
                (args[0] != "write" && args[0] != "write8" && args[0] != "read" && args[0] != "slice" && args[0] != "row") ||
                (args[0] == "slice" ? args.Length != 4
                 : args[0] == "row" ? args.Length != 3
                                    : args.Length != 2))
                throw new ArgumentException(
                    "Usage: AswfDemo write PATH | write8 PATH | read PATH | slice PATH START STOP | row PATH I");

            if (args[0] == "write" || args[0] == "write8")
            {
                WriteNew(args[1], args[0] == "write8");
                return 0;
            }
            using (Reader reader = new Reader(args[1]))
            {
                if (args[0] == "read")
                    reader.Print(reader.ReadAll());
                else if (args[0] == "row")
                    reader.Print(new[] { reader.ReadRow(Parse(args[2])) });
                else
                    reader.Print(reader.Slice(Parse(args[2]), Parse(args[3])));
            }
            return 0;
        }
        catch (Exception e)
        {
            Console.Error.WriteLine("error: " + e.Message);
            return 1;
        }
    }

    static ulong Parse(string s)
    {
        ulong v;
        if (!UInt64.TryParse(s, NumberStyles.None, CultureInfo.InvariantCulture, out v))
            throw new ArgumentException("invalid unsigned integer: " + s);
        return v;
    }

    public static void WriteNew(string path, bool v8 = false)
    {
        byte[] JsonBytes = Encoding.UTF8.GetBytes(v8 ? Json.Replace("ASWF 7", "ASWF 8") : Json);
        byte[] baseBytes = new byte[4096];
        Put32(baseBytes, 0, 17);

        using (FileStream f = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            byte[] h = new byte[32];
            Encoding.ASCII.GetBytes(v8 ? "ASW8" : "ASW7").CopyTo(h, 0);
            Put16(h, 4, (ushort)(v8 ? 8 : 7));
            Put16(h, 6, 1);
            Put32(h, 8, (uint)JsonBytes.Length);
            Put16(h, 12, 1024);
            h[14] = 1;
            Put32(h, 16, 1);
            Put32(h, 24, Crc(baseBytes, 0, baseBytes.Length));

            Crc32 hc = new Crc32();
            hc.Add(h, 0, 28);
            hc.Add(JsonBytes, 0, JsonBytes.Length);
            Put32(h, 28, hc.Value);

            f.Write(h, 0, h.Length);
            f.Write(JsonBytes, 0, JsonBytes.Length);
            f.Write(baseBytes, 0, baseBytes.Length);

            List<ulong> offsets = new List<ulong>();
            var encoder = new RowEncoder();
            var tlv = new List<byte>();

            for (int i = 0; i < 16; i++)
            {
                offsets.Add((ulong)f.Position);
                int k = i % 8;
                int n = (k == 1 || k == 2 || k == 3) ? 65 : (k == 6 ? 1001 : 1024);
                byte grid = (byte)(k == 1 || k == 2 || k == 3 ? 1 : k == 5 ? 2 : k == 6 ? 255 : 0);
                uint[] a = new uint[n];

                if (k == 1 || k == 2 || k == 3)
                    for (int j = 0; j < n; j++)
                        a[j] = (uint)(k == 1 ? 128 + j : k == 2 ? 1000 + j : 3000000000L + j);

                if (k == 4)
                {
                    a[0] = 1;
                    a[63] = 2;
                    a[64] = 3;
                    a[300] = (uint)(70000 + i);
                    a[1023] = 1;
                }
                if (k == 5)
                    for (int j = 0; j < n; j++)
                        a[j] = (uint)((j + i) % 4);

                if (k == 6)
                {
                    a[10] = 42;
                    a[1000] = (uint)(i + 1);
                }
                if (k == 7)
                    for (int j = 0; j < n; j++)
                        a[j] = (uint)((j % 64) % 16);

                tlv.Clear();
                if (v8)
                {
                    byte[] gps = new byte[16];
                    Put64(gps, 0, (ulong)BitConverter.DoubleToInt64Bits(55.75));
                    Put64(gps, 8, (ulong)BitConverter.DoubleToInt64Bits(37.625));
                    AddTlv(tlv, 1, gps);
                    AddTlv(tlv, 2, FloatBytes(.125f));
                }
                AddTlv(tlv, 3, FloatBytes(20f + i * .25f));
                if (k == 5 || k == 6)
                    AddTlv(tlv, 8,
                           Encoding.UTF8.GetBytes(
                               "{\"org.example.pressure.v1\":{\"value\":101325,\"unit\":\"Pa\"}}"));
                if (k == 6)
                {
                    byte[] v = new byte[21];
                    Put32(v, 0, 1001);
                    v[4] = 2;
                    Put64(v, 5, unchecked((ulong)BitConverter.DoubleToInt64Bits(.5)));
                    Put64(v, 13, unchecked((ulong)BitConverter.DoubleToInt64Bits(3.125)));
                    AddTlv(tlv, 0x8009, v);
                }
                if (v8)
                {
                    AddTlv(tlv, 11, FloatBytes(5));
                    AddTlv(tlv, 12, FloatBytes(.25f));
                    AddTlv(tlv, 13, FloatBytes(4));
                    byte[] fix = new byte[8];
                    Put64(fix, 0, 17000000000000000UL + (ulong)i * 12500000);
                    AddTlv(tlv, 14, fix);
                    AddTlv(tlv, 15, FloatBytes(3));
                    AddTlv(tlv, 16, FloatBytes(150 + i));
                    AddTlv(tlv, 17, FloatBytes(2));
                    AddTlv(tlv, 18, FloatBytes(760));
                    AddTlv(tlv, 19, FloatBytes(.5f));
                    AddTlv(tlv, 20, new byte[] { 1 });
                }
                byte[] hum = new byte[2];
                Put16(hum, 0, (ushort)(5000 + i));
                AddTlv(tlv, 16384, hum);

                byte code;
                int size;
                byte[] row = encoder.Encode(a, tlv.Count, out code, out size);
                Put32(row, 0, v8 ? 0x38574f52U : 0x37574f52U);
                Put32(row, 4, (uint)size);
                Put64(row, 8, (ulong)i);
                Put64(row, 16, unchecked((ulong)(17000000000000000L + (long)(i + 1) * 12500000)));
                Put64(row, 24, 1250000);
                Put32(row, 32, 7);
                Put32(row, 36, (uint)i);
                row[40] = code;
                row[41] = grid;
                Put16(row, 42, (ushort)tlv.Count);
                tlv.CopyTo(row, size - 4 - tlv.Count);
                Put32(row, size - 4, Crc(row, 0, size - 4));
                f.Write(row, 0, size);
            }
            ulong index = (ulong)f.Position;
            Crc32 ic = new Crc32();
            byte[] b = new byte[8];
            foreach (ulong off in offsets)
            {
                Put64(b, 0, off);
                f.Write(b, 0, 8);
                ic.Add(b, 0, 8);
            }
            byte[] end = new byte[40];
            Encoding.ASCII.GetBytes(v8 ? "END8" : "END7").CopyTo(end, 0);
            Put64(end, 8, (ulong)offsets.Count);
            Put64(end, 16, index);
            Put32(end, 24, ic.Value);
            Put32(end, 28, U32(h, 28));
            Put32(end, 36, Crc(end, 0, 36));
            f.Write(end, 0, 40);
            f.Flush(true);
        }
    }

    static void AddTlv(List<byte> b, int tag, byte[] v)
    {
        b.Add((byte)tag);
        b.Add((byte)(tag >> 8));
        b.Add((byte)v.Length);
        b.Add((byte)(v.Length >> 8));
        b.AddRange(v);
    }

    static byte[] FloatBytes(float f)
    {
        byte[] b = BitConverter.GetBytes(f);
        if (!BitConverter.IsLittleEndian)
            Array.Reverse(b);
        return b;
    }

    // One descriptor per group and a complete row buffer, private to this writer.
    // Plan both sizes first. Only the winning representation is materialized.
    sealed class RowEncoder
    {
        byte[] descriptors = new byte[0];
        ulong[] positions = new ulong[0];
        byte[] buffer = new byte[0];

        internal byte[] Encode(uint[] counts, int fieldBytes, out byte code, out int size)
        {
            int groups = (counts.Length + 63) / 64;
            if (descriptors.Length < groups)
            {
                positions = new ulong[groups];
                descriptors = new byte[groups];
            }
            int g64Size = groups;
            uint all = 0;
            for (int group = 0; group < groups; group++)
            {
                int start = group * 64, end = Math.Min(start + 64, counts.Length);
                int nonzero = 0, large = 0;
                uint bits = 0;
                // Keep the last eight nonzero positions in byte lanes. For
                // sparse groups with at most eight hits this saves a second
                // scan. Denser groups use the original walk if needed.
                ulong indexes = 0;
                int i = start;
                for (; i <= end - 4; i += 4)
                {
                    uint a = counts[i], b = counts[i+1], c = counts[i+2], d = counts[i+3];
                    uint chunk = a | b | c | d;
                    if (chunk == 0) continue;
                    bits |= chunk;
                    if (a != 0) { indexes = (indexes << 8) | (uint)(i-start); nonzero++; if (a >= 4) large++; }
                    if (b != 0) { indexes = (indexes << 8) | (uint)(i+1-start); nonzero++; if (b >= 4) large++; }
                    if (c != 0) { indexes = (indexes << 8) | (uint)(i+2-start); nonzero++; if (c >= 4) large++; }
                    if (d != 0) { indexes = (indexes << 8) | (uint)(i+3-start); nonzero++; if (d >= 4) large++; }
                }
                for (; i < end; i++)
                {
                    uint value = counts[i];
                    if (value == 0) continue;
                    bits |= value;
                    indexes = (indexes << 8) | (uint)(i - start);
                    nonzero++;
                    if (value >= 4) large++;
                }
                if (bits == 0)
                {
                    descriptors[group] = 0;
                    continue;
                }
                // OR preserves the highest set bit of the largest count.
                positions[group] = indexes;
                all |= bits;
                int width = bits < 2 ? 1 : bits < 4 ? 2 : bits < 16 ? 4 :
                            bits < 256 ? 8 : bits < 65536 ? 16 : 32;
                int packed = ((end - start) * width + 7) / 8;
                int sparse = nonzero + 4 * large;
                descriptors[group] = (byte)(sparse < packed ? 128 + nonzero : width);
                g64Size += Math.Min(sparse, packed);
            }

            int raw = all == 0 ? 0 : all < 256 ? 1 : all < 65536 ? 2 : 4;
            int rawSize = counts.Length * raw;
            code = (byte)(g64Size < rawSize ? 64 : raw);
            size = 48 + Math.Min(rawSize, g64Size) + fieldBytes;
            if (buffer.Length < size)
                buffer = new byte[Math.Max(size, Math.Min(327727, buffer.Length * 2))];

            if (code == 64) WriteGroups(counts, groups);
            else if (code != 0) WriteRaw(counts, 0, counts.Length, code, buffer, 44);
            return buffer;
        }

        void WriteGroups(uint[] counts, int groups)
        {
            int p = 44;
            for (int group = 0; group < groups; group++)
            {
                int start = group * 64, end = Math.Min(start + 64, counts.Length);
                byte d = descriptors[group];
                buffer[p++] = d;
                if (d == 0) continue;
                if (d >= 128)
                {
                    int hits = d - 128;
                    bool indexed = hits <= 8;
                    int n = indexed ? hits : end - start;
                    ulong indexes = indexed ? positions[group] << ((8 - hits) * 8) : 0;
                    for (int j = 0; j < n; j++)
                    {
                        int i = start + (indexed ? (int)(indexes >> 56) : j);
                        indexes <<= 8;
                        uint x = counts[i];
                        if (x == 0) continue;
                        buffer[p++] = (byte)((uint)(i - start) | (x < 4 ? (x - 1) << 6 : 192U));
                        if (x >= 4)
                        {
                            Put32(buffer, p, x);
                            p += 4;
                        }
                    }
                }
                else if (d >= 8)
                {
                    int bytes = d / 8;
                    WriteRaw(counts, start, end, bytes, buffer, p);
                    p += (end - start) * bytes;
                }
                else
                {
                    // Widths 1, 2 and 4 divide a byte. Build from zero so the
                    // last byte of a partial group never inherits old padding.
                    int i = start;
                    if (d == 1)
                        for (; i <= end - 8; i += 8)
                            buffer[p++] = (byte)(counts[i] | counts[i+1] << 1 | counts[i+2] << 2 |
                                counts[i+3] << 3 | counts[i+4] << 4 | counts[i+5] << 5 |
                                counts[i+6] << 6 | counts[i+7] << 7);
                    else if (d == 2)
                        for (; i <= end - 4; i += 4)
                            buffer[p++] = (byte)(counts[i] | counts[i+1] << 2 | counts[i+2] << 4 | counts[i+3] << 6);
                    else
                        for (; i <= end - 2; i += 2)
                            buffer[p++] = (byte)(counts[i] | counts[i+1] << 4);
                    int shift = 0;
                    uint value = 0;
                    for (; i < end; i++)
                    {
                        value |= counts[i] << shift;
                        shift += d;
                    }
                    if (shift != 0) buffer[p++] = (byte)value;
                }
            }
        }
    }

    static void WriteRaw(uint[] a, int start, int end, int width, byte[] result, int p)
    {
        if (width == 1)
        {
            for (int i = start; i < end; i++) result[p++] = (byte)a[i];
        }
        else if (width == 2)
        {
            for (int i = start; i < end; i++, p += 2) Put16(result, p, (ushort)a[i]);
        }
        else if (BitConverter.IsLittleEndian)
            Buffer.BlockCopy(a, start * 4, result, p, (end - start) * 4);
        else
            for (int i = start; i < end; i++, p += 4) Put32(result, p, a[i]);
    }

    public sealed class Reader : IDisposable
    {
        readonly FileStream f;
        readonly Dictionary<int, int> grids = new Dictionary<int, int>();
        readonly uint indexCrc, mask;
        readonly int minor;
        readonly bool v8;
        readonly Dictionary<string, object> fields = new Dictionary<string, object>();
        readonly bool fromV6;
        public readonly double[] Baseline;
        static readonly int[] FieldSizes = { 0, 16, 4, 4, 8, 8, 20, 8 };
        readonly ulong index;
        readonly ulong count;
        readonly ulong dataStart;
        readonly uint hcrc;
        readonly int n0;
        readonly Dictionary<int, double[]> gridCalibrations = new Dictionary<int, double[]>();
        double[] baseCalibration;
        public ulong Count
        {
            get {
                return count;
            }
        }
        public Reader(string path)
        {
            f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            try
            {
                if (f.Length < 72)
                    throw new InvalidDataException("short file");
                byte[] h = ReadAt(0, 32);
                v8 = U16(h, 4) == 8;
                if (Encoding.ASCII.GetString(h, 0, 4) != (v8 ? "ASW8" : "ASW7") || (!v8 && U16(h, 4) != 7))
                    throw new InvalidDataException("bad ASWF header");
                minor = U16(h, 6);
                uint jl = U32(h, 8);
                n0 = U16(h, 12);
                int bpp = h[14];
                if (h[15] != 0 || jl < 2 || jl > 1048576 || bpp > 2)
                    throw new InvalidDataException("invalid header fields");
                mask = U32(h, 16);
                if ((mask & ~1U) != 0 || U32(h, 20) != 0 || (minor == 0 && (mask & 1) != 0))
                    throw new InvalidDataException("unknown required capability or reserved bits");
                if ((mask & 1) != 0 && n0 == 0)
                    n0 = 65536;
                if (n0 < ((mask & 1) != 0 ? 1 : 2) || n0 > ((mask & 1) != 0 ? 65536 : 8192))
                    throw new InvalidDataException("invalid base channels");
                byte[] json = ReadAt(32, (int)jl);
                JsonBytesCheck(json);
                Crc32 hc = new Crc32();
                hc.Add(h, 0, 28);
                hc.Add(json, 0, json.Length);
                hcrc = hc.Value;
                if (hcrc != U32(h, 28))
                    throw new InvalidDataException("header CRC mismatch");
                var root = (Dictionary<string, object>)new JavaScriptSerializer().DeserializeObject(
                    Encoding.UTF8.GetString(json));
                fromV6 = (string)root["source"] == "aswf6";
                if (root.ContainsKey("fields"))
                    fields = (Dictionary<string, object>)root["fields"];
                object cal;
                if (root.TryGetValue("calibration", out cal))
                    baseCalibration = ReadCalibration((object[])cal);
                object gs;
                if (minor != 0 && root.TryGetValue("grids", out gs))
                {
                    foreach (var kv in (Dictionary<string, object>)gs)
                    {
                        int id = int.Parse(kv.Key, CultureInfo.InvariantCulture);
                        var def = (Dictionary<string, object>)kv.Value;
                        int channels = (int)def["channels"];
                        if (mask == 0 || id < 1 || id > 254 ||
                            kv.Key != id.ToString(CultureInfo.InvariantCulture) || channels < 1 ||
                            channels > 65536)
                            throw new InvalidDataException("invalid grid");
                        grids.Add(id, channels);
                        object gc;
                        if (def.TryGetValue("calibration", out gc))
                            gridCalibrations.Add(id, ReadCalibration((object[])gc));
                    }
                }
                ulong a = checked(32UL + jl + (ulong)n0 * (uint)bpp * 4);
                dataStart = a;
                uint baseLength = checked((uint)((ulong)n0 * (uint)bpp * 4));
                byte[] baseline = ReadAt(32UL + jl, checked((int)baseLength));
                if (Crc(baseline, 0, baseline.Length) != U32(h, 24))
                    throw new InvalidDataException("baseline CRC mismatch");
                if (bpp != 0)
                {
                    Baseline = new double[n0];
                    for (int j = 0; j < n0; j++)
                    {
                        double value =
                            bpp == 1 ? U32(baseline, 4 * j)
                                     : BitConverter.Int64BitsToDouble(unchecked((long)U64(baseline, 8 * j)));
                        if (Double.IsNaN(value) || Double.IsInfinity(value) || value < 0)
                            throw new InvalidDataException("invalid baseline");
                        Baseline[j] = value;
                    }
                }
                byte[] end = ReadAt((ulong)f.Length - 40, 40);
                if (Encoding.ASCII.GetString(end, 0, 4) != (v8 ? "END8" : "END7") || U32(end, 4) != 0 || U32(end, 32) != 0 ||
                    Crc(end, 0, 36) != U32(end, 36) || U32(end, 28) != hcrc)
                    throw new InvalidDataException("invalid footer");
                ulong r = U64(end, 8);
                count = r;
                index = U64(end, 16);
                if (index < a || index > (ulong)f.Length - 40 || r > (index - a) / 48 ||
                    (ulong)f.Length - 40 - index != r * 8 || Offset(0) != a)
                    throw new InvalidDataException("invalid index bounds");
                indexCrc = U32(end, 24);
            }
            catch
            {
                f.Dispose();
                throw;
            }
        }
        void JsonBytesCheck(byte[] b)
        {
            if (b.Length == 0 || b[0] == 0xef)
                throw new InvalidDataException("JSON must be UTF-8 without BOM");
            new UTF8Encoding(false, true).GetString(b);
        }
        static double[] ReadCalibration(object[] a)
        {
            if (a.Length == 0 || a.Length > 33)
                throw new InvalidDataException("too many calibration coefficients");
            double[] d = new double[a.Length];
            for (int i = 0; i < a.Length; i++)
            {
                d[i] = Convert.ToDouble(a[i], CultureInfo.InvariantCulture);
                if (Double.IsNaN(d[i]) || Double.IsInfinity(d[i]))
                    throw new InvalidDataException("non-finite calibration");
            }
            return d;
        }
        static string FormatCalibration(double[] a)
        {
            if (a == null)
                return "unknown";
            return "[" + String.Join(",", Array.ConvertAll(a, delegate(double x) {
                return x.ToString("R", CultureInfo.InvariantCulture);
            })) + "]";
        }
        public void CheckRange(ulong s, ulong e)
        {
            if (s > e || e > Count)
                throw new ArgumentOutOfRangeException("range", "reversed or out-of-bounds range");
        }
        readonly byte[] scratch = new byte[4096];

        byte[] ReadAt(ulong pos, int len, byte[] buffer = null)
        {
            ulong limit = (ulong)f.Length;
            if (pos > limit || (ulong)len > limit - pos)
                throw new EndOfStreamException();
            if ((ulong)f.Position != pos) f.Position = (long)pos;
            byte[] b = buffer ?? new byte[len];
            int n = 0;
            while (n < len)
            {
                int x = f.Read(b, n, len - n);
                if (x == 0)
                    throw new EndOfStreamException();
                n += x;
            }
            return b;
        }
        public sealed class Row
        {
            public ulong Index, Sum, DurationUs;
            public long Timestamp100ns;
            public uint Session, Sequence, Code;
            public int Grid;
            public uint[] Counts;
            public double[] Calibration;
            public byte[] Tlvs;
            public string Sensors;
        }

        ulong Offset(ulong i)
        {
            return i == Count ? index : U64(ReadAt(index + 8 * i, 8), 0);
        }

        public Row ReadRow(ulong i)
        {
            if (i >= Count)
                throw new ArgumentOutOfRangeException("i");
            return Decode(i, Offset(i), Offset(i + 1));
        }

        public IEnumerable<Row> ReadAll()
        {
            Crc32 crc = new Crc32();
            ulong end = index + 8 * Count;
            for (ulong p = index; p < end; p += 65536)
            {
                byte[] page = ReadAt(p, (int)Math.Min(65536UL, end - p));
                crc.Add(page, 0, page.Length);
            }
            if (crc.Value != indexCrc)
                throw new InvalidDataException("index CRC mismatch");
            return Slice(0, Count);
        }

        // Load a page of offsets, then read the requested rows in physical order.
        public IEnumerable<Row> Slice(ulong first, ulong stop)
        {
            CheckRange(first, stop);
            while (first < stop)
            {
                int length = (int)Math.Min(8192UL, stop - first);
                int entries = first + (ulong)length == Count ? length : length + 1;
                byte[] page = ReadAt(index + 8 * first, 8 * entries);
                ulong left = U64(page, 0);
                for (int j = 0; j < length; j++)
                {
                    ulong right = j + 1 < entries ? U64(page, 8 * (j + 1)) : index;
                    yield return Decode(first + (ulong)j, left, right);
                    left = right;
                }
                first += (ulong)length;
            }
        }

        static void ReadRaw(byte[] b, int p, uint[] counts, int start, int n, int width)
        {
            if (width == 1)
                for (int i = 0; i < n; i++) counts[start+i] = b[p+i];
            else if (width == 2)
                for (int i = 0; i < n; i++) counts[start+i] = (uint)U16(b, p+2*i);
            else if (BitConverter.IsLittleEndian)
                Buffer.BlockCopy(b, p, counts, start*4, n*4);
            else
                for (int i = 0; i < n; i++) counts[start+i] = U32(b, p+4*i);
        }

        static uint[] DecodeCounts(byte[] b, int at, int len, int n, byte code)
        {
            uint[] a = new uint[n];
            if (code == 0)
            {
                if (len != 0)
                    throw new InvalidDataException("zero payload");
                return a;
            }
            if (code == 1 || code == 2 || code == 4)
            {
                if (len != n * code)
                    throw new InvalidDataException("raw size");
                ReadRaw(b, at, a, 0, n, code);
                return a;
            }
            if (code != 64)
                throw new InvalidDataException("Unknown codec.");
            int p = at, end = at + len;
            for (int s = 0; s < n; s += 64)
            {
                int m = Math.Min(64, n - s);
                if (p >= end)
                    throw new InvalidDataException("Short G64");
                int d = b[p++];
                if (d == 0)
                    continue;
                if (d == 1 || d == 2 || d == 4 || d == 8 || d == 16 || d == 32)
                {
                    int z = (m * d + 7) / 8;
                    if (z > end - p)
                        throw new InvalidDataException("Short G64");
                    if (d >= 8)
                        ReadRaw(b, p, a, s, m, d / 8);
                    else
                    {
                        uint mask = (1U << d) - 1;
                        for (int j = 0; j < m; j++)
                        {
                            int bit = j * d;
                            a[s + j] = ((uint)b[p + (bit >> 3)] >> (bit & 7)) & mask;
                        }
                    }
                    if ((m * d & 7) != 0 && ((b[p + z - 1] & 255) >> ((m * d) & 7)) != 0)
                        throw new InvalidDataException("G64 padding bits must be zero.");
                    p += z;
                }
                else if (d >= 129 && d <= 128 + m)
                {
                    int k = d - 128, last = -1;
                    for (int j = 0; j < k; j++)
                    {
                        if (p >= end)
                            throw new InvalidDataException("Short sparse G64");
                        int z = b[p++], ix = z & 63, type = z >> 6;
                        if (ix <= last || ix >= m)
                            throw new InvalidDataException("Sparse G64");
                        last = ix;
                        if (type == 3)
                        {
                            if (end - p < 4)
                                throw new InvalidDataException("Short G64 escape");
                            uint v = U32(b, p);
                            p += 4;
                            if (v < 4)
                                throw new InvalidDataException("G64 escape value");
                            a[s + ix] = v;
                        }
                        else
                            a[s + ix] = (uint)(type + 1);
                    }
                }
                else
                    throw new InvalidDataException("G64 descriptor");
            }
            if (p != end)
                throw new InvalidDataException("G64 trailing bytes");
            return a;
        }

        Row Decode(ulong i, ulong start, ulong end)
        {
            if (start < dataStart || start >= end || end > index || end - start < 48 ||
                end - start > (mask == 1 ? 327727UL : 98351UL))
                throw new InvalidDataException("bad row offsets");
            int length = (int)(end - start);
            byte[] row = ReadAt(start, length, length <= scratch.Length ? scratch : null);
            uint size = U32(row, 4);
            int x = U16(row, 42);
            if (U32(row, 0) != (v8 ? 0x38574f52U : 0x37574f52U) || U64(row, 8) != i || size != length ||
                size < 48 + x)
                throw new InvalidDataException("invalid row bounds or index");
            if (Crc(row, 0, length - 4) != U32(row, length - 4))
                throw new InvalidDataException("row CRC mismatch");
            int grid = row[41], n;
            if (grid == 0)
                n = n0;

            else if (grid == 255)
                n = 0;

            else if (grids.ContainsKey(grid))
                n = grids[grid];

            else
                throw new InvalidDataException("unknown grid");
            int p = (int)size - 48 - x, tstart = length - 4 - x, at = tstart;
            byte[] tlvs = new byte[x];
            Buffer.BlockCopy(row, tstart, tlvs, 0, x);
            int inlineCount = 0, previous = 0, sat = -1;
            bool wide = false, gps = false, speed = false;
            float dose = 0, compensated = 0;
            StringBuilder sensors = x == 0 ? null : new StringBuilder();
            double[] calibration = grid == 0
                                       ? baseCalibration
                                       : (gridCalibrations.ContainsKey(grid) ? gridCalibrations[grid] : null);
            while (at < length - 4)
            {
                if (at + 4 > length - 4)
                    throw new InvalidDataException("short TLV");
                int tag = U16(row, at), len = U16(row, at + 2);
                if (at + 4 + len > length - 4)
                    throw new InvalidDataException("TLV bounds");
                int id = tag & 0x7fff;
                if (id <= previous)
                    throw new InvalidDataException("TLV order");
                previous = id;
                bool special = minor != 0 && (id == 9 || id == 10);
                if (special ? mask == 0 || tag == id : tag != id)
                    throw new InvalidDataException("required TLV");
                if (id <= 7 && len != FieldSizes[id])
                    throw new InvalidDataException("TLV size");
                int data = at + 4;
                if (id == 1) gps = true;
                if (id == 2) dose = BitConverter.ToSingle(row, data);
                if (v8 && id >= 11 && id <= 20)
                {
                    if (len != (id == 14 ? 8 : id == 20 ? 1 : 4) ||
                        ((id == 14 || id == 15 || id == 20) && !gps) ||
                        (id == 11 && !(dose > 0)) || (id == 13 && !(compensated > 0)) ||
                        (id == 12 && U64(row, 24) == 0) || (id == 19 && !speed))
                        throw new InvalidDataException("Invalid v8 field.");
                    sensors.Append(" ").Append(Names[id - 11]).Append("=");
                    if (id == 14)
                    {
                        long ticks = unchecked((long)U64(row, data));
                        if (ticks == long.MinValue) throw new InvalidDataException("Missing fix time.");
                        sensors.Append(ticks);
                    }
                    else if (id == 20) sensors.Append(row[data]);
                    else
                    {
                        float value = BitConverter.ToSingle(row, data);
                        if (float.IsNaN(value) || float.IsInfinity(value) ||
                            (value < 0 && id != 16) || (value == 0 && id == 18))
                            throw new InvalidDataException("Invalid v8 measurement.");
                        if (id == 12) compensated = value;
                        if (id == 17) speed = true;
                        sensors.Append(value);
                    }
                }
                if (id == 4)
                    sat = U16(row, data + 2);
                if (id == 3)
                    sensors.Append(" C=").Append(BitConverter.ToSingle(row, data));
                if (minor > 0 && id == 8)
                {
                    string json = new UTF8Encoding(false, true).GetString(row, data, len);
                    var readings =
                        (Dictionary<string, object>)new JavaScriptSerializer().DeserializeObject(json);
                    if (readings.Count == 0)
                        throw new InvalidDataException("empty telemetry");
                    sensors.Append(" ").Append(json);
                }
                if (id >= 16384)
                {
                    string name = (string)fields[id.ToString(CultureInfo.InvariantCulture)];
                    if (name == "org.example.humidity.v1")
                    {
                        if (len != 2 || U16(row, data) > 10000)
                            throw new InvalidDataException("humidity");
                        sensors.Append(" RH=").Append(U16(row, data) / 100.0).Append("%");
                    }
                }
                if (tag == 0x8009)
                {
                    inlineCount++;
                    if (grid != 255 || len < 5)
                        throw new InvalidDataException("unexpected inline grid");
                    n = checked((int)U32(row, at + 4));
                    int k = row[at + 8];
                    if (k > 33 || len != 5 + 8 * k)
                        throw new InvalidDataException("invalid inline calibration");
                    calibration = new double[k];
                    for (int c = 0; c < k; c++)
                    {
                        long bits = unchecked((long)U64(row, at + 9 + c * 8));
                        calibration[c] = BitConverter.Int64BitsToDouble(bits);
                        if (Double.IsNaN(calibration[c]) || Double.IsInfinity(calibration[c]))
                            throw new InvalidDataException("non-finite inline calibration");
                    }
                }
                if (tag == 0x800A)
                {
                    if (len != 10 || U32(row, data + 2) != 65536)
                        throw new InvalidDataException("wide sat_ch");
                    wide = true;
                }
                at += 4 + len;
            }
            if ((grid == 255 && inlineCount != 1) || (grid != 255 && inlineCount != 0))
                throw new InvalidDataException("missing or unexpected inline grid");
            if (sat > n || (wide && (fromV6 || sat >= 0 || n != 65536)))
                throw new InvalidDataException("sat_ch");
            if (n < 1 || n > 65536 || p > 4L * n)
                throw new InvalidDataException("invalid channel count or payload length");
            byte code = row[40];
            uint[] a = DecodeCounts(row, 44, p, n, code);
            ulong sum = 0;
            foreach (uint v in a)
                sum = checked(sum + v);
            return new Row { Index = i,
                             Counts = a,
                             Tlvs = tlvs,
                             Grid = grid,
                             Sum = sum,
                             Code = code,
                             DurationUs = U64(row, 24),
                             Timestamp100ns = unchecked((long)U64(row, 16)),
                             Session = U32(row, 32),
                             Sequence = U32(row, 36),
                             Calibration = calibration == null ? null : (double[])calibration.Clone(),
                             Sensors = sensors == null ? "" : sensors.ToString() };
        }

        public void Print(IEnumerable<Row> rows)
        {
            ulong total = 0, seen = 0;
            foreach (Row r in rows)
            {
                total = checked(total + r.Sum);
                ++seen;
                Console.WriteLine("row={0} N={1} grid={2} counts={3} code={4} t={5} duration_us={6} " +
                                      "session={7} seq={8} calibration={9}{10}",
                                  r.Index, r.Counts.Length, r.Grid, r.Sum, r.Code, r.Timestamp100ns,
                                  r.DurationUs, r.Session, r.Sequence, FormatCalibration(r.Calibration),
                                  r.Sensors);
            }
            Console.WriteLine("rows={0} total={1}", seen, total);
        }
        public void Dispose()
        {
            f.Dispose();
        }
    }

    static readonly uint[] CrcTable = CreateCrcTable();

    static uint[] CreateCrcTable()
    {
        // Slice-by-8, reflected CRC-32. Each successive table advances
        // the previous remainder by one zero byte.
        var table = new uint[8 * 256];
        for (uint i = 0; i < 256; i++)
        {
            uint c = i;
            for (int bit = 0; bit < 8; bit++)
                c = (c & 1) != 0 ? (c >> 1) ^ 0xedb88320U : c >> 1;
            table[i] = c;
        }
        for (int i = 256; i < table.Length; i++)
        {
            uint c = table[i - 256];
            table[i] = table[c & 255] ^ (c >> 8);
        }
        return table;
    }

    static uint UpdateCrc(uint c, byte[] bytes, int offset, int count)
    {
        uint[] table = CrcTable;
        int end = offset + count;
        int i = offset;
        for (; i <= end - 8; i += 8)
        {
            c ^= U32(bytes, i);
            c = table[1792 + (byte)c] ^ table[1536 + (byte)(c >> 8)] ^
                table[1280 + (byte)(c >> 16)] ^ table[1024 + (c >> 24)] ^
                table[768 + bytes[i + 4]] ^ table[512 + bytes[i + 5]] ^
                table[256 + bytes[i + 6]] ^ table[bytes[i + 7]];
        }
        for (; i < end; i++)
            c = table[(c ^ bytes[i]) & 255] ^ (c >> 8);
        return c;
    }

    sealed class Crc32
    {
        uint c = 0xffffffff;
        public void Add(byte[] b, int o, int n) { c = UpdateCrc(c, b, o, n); }
        public uint Value { get { return c ^ 0xffffffff; } }
    }

    static uint Crc(byte[] b, int o, int n)
    {
        return UpdateCrc(0xffffffff, b, o, n) ^ 0xffffffff;
    }
    static ushort U16(byte[] b, int o)
    {
        return (ushort)(b[o] | b[o + 1] << 8);
    }

    static uint U32(byte[] b, int o)
    {
        return (uint)(b[o] | b[o + 1] << 8 | b[o + 2] << 16 | b[o + 3] << 24);
    }

    static ulong U64(byte[] b, int o)
    {
        return U32(b, o) | ((ulong)U32(b, o + 4) << 32);
    }

    static void Put16(byte[] b, int o, ushort v)
    {
        b[o] = (byte)v;
        b[o + 1] = (byte)(v >> 8);
    }

    static void Put32(byte[] b, int o, uint v)
    {
        b[o] = (byte)v;
        b[o + 1] = (byte)(v >> 8);
        b[o + 2] = (byte)(v >> 16);
        b[o + 3] = (byte)(v >> 24);
    }
    static void Put64(byte[] b, int o, ulong v)
    {
        Put32(b, o, (uint)v);
        Put32(b, o + 4, (uint)(v >> 32));
    }
}
