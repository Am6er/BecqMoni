using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Web.Script.Serialization;

// Standalone ASWF 7 teaching example. Build with .NET Framework csc.exe.
internal static class Program
{
    const string Json =
        "{\"kind\":\"export\",\"source\":\"native\",\"title\":\"ASWF 7 " +
        "demo\",\"calibration\":[0,3],\"grids\":{\"1\":{\"channels\":65,\"calibration\":[0.25,45]},\"2\":{" +
        "\"channels\":1024,\"calibration\":[1,2.9]}},\"fields\":{\"16384\":\"org.example.humidity.v1\"}}";

    static readonly byte[] JsonBytes = new UTF8Encoding(false, true).GetBytes(Json);

    static int Main(string[] args)
    {
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;

            if (args.Length == 0 ||
                (args[0] != "write" && args[0] != "read" && args[0] != "slice" && args[0] != "row") ||
                (args[0] == "slice" ? args.Length != 4
                 : args[0] == "row" ? args.Length != 3
                                    : args.Length != 2))
                throw new ArgumentException(
                    "Usage: AswfDemo write PATH | read PATH | slice PATH START STOP | row PATH I");

            if (args[0] == "write")
            {
                WriteNew(args[1]);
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

    public static void WriteNew(string path)
    {
        byte[] baseBytes = new byte[4096];
        Put32(baseBytes, 0, 17);

        using (FileStream f = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            byte[] h = new byte[32];
            Encoding.ASCII.GetBytes("ASW7").CopyTo(h, 0);
            Put16(h, 4, 7);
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

                // Select the smallest payload. RAW wins ties against G64.
                uint maximum = 0;
                foreach (uint value in a)
                    maximum = Math.Max(maximum, value);
                byte code = (byte)(maximum == 0 ? 0 : maximum < 256 ? 1 : maximum < 65536 ? 2 : 4);
                byte[] packed = code == 0 ? new byte[0] : EncodeG64(a);
                if (packed.Length < n * code)
                    code = 64;
                else if (code != 0)
                    packed = Raw(a, code);

                List<byte> tlv = new List<byte>();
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
                byte[] hum = new byte[2];
                Put16(hum, 0, (ushort)(5000 + i));
                AddTlv(tlv, 16384, hum);

                uint size = (uint)(48 + packed.Length + tlv.Count);
                byte[] row = new byte[size];
                Encoding.ASCII.GetBytes("ROW7").CopyTo(row, 0);
                Put32(row, 4, size);
                Put64(row, 8, (ulong)i);
                Put64(row, 16, unchecked((ulong)(17000000000000000L + (long)(i + 1) * 12500000)));
                Put64(row, 24, 1250000);
                Put32(row, 32, 7);
                Put32(row, 36, (uint)i);
                row[40] = code;
                row[41] = grid;
                Put16(row, 42, (ushort)tlv.Count);
                packed.CopyTo(row, 44);
                tlv.CopyTo(row, 44 + packed.Length);
                Put32(row, row.Length - 4, Crc(row, 0, row.Length - 4));
                f.Write(row, 0, row.Length);
            }
            ulong index = (ulong)f.Position;
            Crc32 ic = new Crc32();
            foreach (ulong off in offsets)
            {
                byte[] b = new byte[8];
                Put64(b, 0, off);
                f.Write(b, 0, 8);
                ic.Add(b, 0, 8);
            }
            byte[] end = new byte[40];
            Encoding.ASCII.GetBytes("END7").CopyTo(end, 0);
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

    static byte[] Raw(uint[] a, int w)
    {
        byte[] b = new byte[a.Length * w];
        for (int i = 0; i < a.Length; i++)
        {
            uint v = a[i];
            for (int q = 0; q < w; q++)
                b[i * w + q] = (byte)(v >> (8 * q));
        }
        return b;
    }

    static byte[] EncodeG64(uint[] a)
    {
        List<byte> b = new List<byte>();
        for (int s = 0; s < a.Length; s += 64)
        {
            int m = Math.Min(64, a.Length - s), max = 0;
            bool nz = false;
            for (int j = 0; j < m; j++)
            {
                max = Math.Max(max, BitWidth(a[s + j]));
                if (a[s + j] != 0)
                    nz = true;
            }
            if (!nz)
            {
                b.Add(0);
                continue;
            }
            int w = max <= 1    ? 1
                    : max <= 2  ? 2
                    : max <= 4  ? 4
                    : max <= 8  ? 8
                    : max <= 16 ? 16
                    : max <= 32 ? 32
                                : 0;
            int bitLen = (m * w + 7) / 8;
            int sparse = 0;
            for (int j = 0; j < m; j++)
                if (a[s + j] != 0)
                    sparse += 1 + (a[s + j] >= 4 ? 4 : 0);
            if (w == 0 || bitLen > sparse)
            {
                int count = 0;
                for (int j = 0; j < m; j++)
                    if (a[s + j] != 0)
                        count++;
                b.Add((byte)(128 + count));
                for (int j = 0; j < m; j++)
                    if (a[s + j] != 0)
                    {
                        uint v = a[s + j];
                        b.Add((byte)((uint)j | (v < 4 ? (v - 1) << 6 : 3U << 6)));
                        if (v >= 4)
                            for (int q = 0; q < 4; q++)
                                b.Add((byte)(v >> (8 * q)));
                    }
            }
            else
            {
                b.Add((byte)w);
                int begin = b.Count;
                for (int j = 0; j < bitLen; j++)
                    b.Add(0);
                for (int j = 0; j < m; j++)
                    for (int q = 0; q < w; q++)
                        if (((a[s + j] >> q) & 1) != 0)
                        {
                            int bit = j * w + q;
                            b[begin + bit / 8] |= (byte)(1 << (bit % 8));
                        }
            }
        }
        return b.ToArray();
    }

    static int BitWidth(uint x)
    {
        int n = 0;
        while (x != 0)
        {
            n++;
            x >>= 1;
        }
        return n;
    }

    public sealed class Reader : IDisposable
    {
        readonly FileStream f;
        readonly Dictionary<int, int> grids = new Dictionary<int, int>();
        readonly uint indexCrc, mask;
        readonly int minor;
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
                if (Encoding.ASCII.GetString(h, 0, 4) != "ASW7" || U16(h, 4) != 7)
                    throw new InvalidDataException("bad ASWF 7 header");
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
                if (Encoding.ASCII.GetString(end, 0, 4) != "END7" || U32(end, 4) != 0 || U32(end, 32) != 0 ||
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
        byte[] ReadAt(ulong pos, int len)
        {
            if (pos > (ulong)f.Length || (ulong)len > (ulong)f.Length - pos)
                throw new EndOfStreamException();
            f.Position = checked((long)pos);
            byte[] b = new byte[len];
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

        Row Decode(ulong i, ulong start, ulong end)
        {
            if (start < dataStart || start >= end || end > index || end - start < 48 ||
                end - start > (mask == 1 ? 327727UL : 98351UL))
                throw new InvalidDataException("bad row offsets");
            byte[] row = ReadAt(start, (int)(end - start));
            uint size = U32(row, 4);
            int x = U16(row, 42);
            if (Encoding.ASCII.GetString(row, 0, 4) != "ROW7" || U64(row, 8) != i || size != row.Length ||
                size < 48 + x)
                throw new InvalidDataException("invalid row bounds or index");
            if (Crc(row, 0, row.Length - 4) != U32(row, row.Length - 4))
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
            int p = (int)size - 48 - x, tstart = row.Length - 4 - x, at = tstart;
            byte[] tlvs = new byte[x];
            Buffer.BlockCopy(row, tstart, tlvs, 0, x);
            int inlineCount = 0, previous = 0, sat = -1;
            bool wide = false;
            StringBuilder sensors = new StringBuilder();
            double[] calibration = grid == 0
                                       ? baseCalibration
                                       : (gridCalibrations.ContainsKey(grid) ? gridCalibrations[grid] : null);
            while (at < row.Length - 4)
            {
                if (at + 4 > row.Length - 4)
                    throw new InvalidDataException("short TLV");
                int tag = U16(row, at), len = U16(row, at + 2);
                if (at + 4 + len > row.Length - 4)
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
            uint[] a = new uint[n];
            int pos = 44, stop = 44 + p;
            byte code = row[40];
            if (code == 0)
            {
                if (p != 0)
                    throw new InvalidDataException("zero code length");
            }
            else if (code == 1 || code == 2 || code == 4)
            {
                if (p != n * code)
                    throw new InvalidDataException("raw length");
                for (int j = 0; j < n; j++)
                    for (int q = 0; q < code; q++)
                        a[j] |= (uint)row[pos++] << (8 * q);
            }
            else if (code == 64)
            {
                int ch = 0;
                while (ch < n)
                {
                    int m = Math.Min(64, n - ch);
                    if (pos >= stop)
                        throw new InvalidDataException("short G64");
                    int d = row[pos++];
                    if (d == 0)
                    {
                        ch += m;
                        continue;
                    }
                    if (d == 1 || d == 2 || d == 4 || d == 8 || d == 16 || d == 32)
                    {
                        for (int j = 0; j < m; j++)
                        {
                            uint v = 0;
                            for (int q = 0; q < d; q++)
                            {
                                int bit = j * d + q;
                                if (pos + bit / 8 >= stop)
                                    throw new InvalidDataException("short G64 bits");
                                v |= (uint)((row[pos + bit / 8] >> (bit % 8)) & 1) << q;
                            }
                            a[ch + j] = v;
                        }
                        pos += (m * d + 7) / 8;
                        int used = m * d % 8;
                        if (used != 0 && (row[pos - 1] >> used) != 0)
                            throw new InvalidDataException("G64 padding");
                        ch += m;
                    }
                    else if (d >= 129 && d <= 192)
                    {
                        int last = -1, k = d - 128;
                        for (int q = 0; q < k; q++)
                        {
                            if (pos >= stop)
                                throw new InvalidDataException("short sparse G64");
                            int z = row[pos++], j = z & 63, typ = z >> 6;
                            if (j <= last || j >= m)
                                throw new InvalidDataException("bad sparse G64");
                            last = j;
                            if (typ == 3 && (stop - pos < 4 || U32(row, pos) < 4))
                                throw new InvalidDataException("G64 escape");
                            a[ch + j] = typ < 3 ? (uint)(typ + 1) : U32(row, pos);
                            if (typ == 3)
                                pos += 4;
                        }
                        ch += m;
                    }
                    else
                        throw new InvalidDataException("bad G64 descriptor");
                }
                if (pos != stop)
                    throw new InvalidDataException("G64 trailing bytes");
            }
            else
                throw new InvalidDataException("unknown spectrum code");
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
                             Sensors = sensors.ToString() };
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

    sealed class Crc32
    {
        uint c = 0xffffffff;
        public void Add(byte[] b, int o, int n)
        {
            for (int i = o; i < o + n; i++)
            {
                c ^= b[i];
                for (int k = 0; k < 8; k++)
                    c = (c & 1) != 0 ? (c >> 1) ^ 0xedb88320 : c >> 1;
            }
        }
        public uint Value
        {
            get {
                return c ^ 0xffffffff;
            }
        }
    }

    static uint Crc(byte[] b, int o, int n)
    {
        Crc32 c = new Crc32();
        c.Add(b, o, n);
        return c.Value;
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
        for (int i = 0; i < 4; i++)
            b[o + i] = (byte)(v >> (i * 8));
    }

    static void Put64(byte[] b, int o, ulong v)
    {
        for (int i = 0; i < 8; i++)
            b[o + i] = (byte)(v >> (i * 8));
    }
}
