using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace Aswf
{
    public sealed class Spectrum
    {
        // Preserve a future provider code only when copying the original decoded value.
        internal byte OriginalProvider;
        internal int SourceMajor;
        public ulong Index { get; internal set; }
        public long EndTicks { get; set; }
        public ulong DurationUs { get; set; }
        public uint Session { get; set; }
        public uint Sequence { get; set; }
        public byte Grid { get; set; }
        public uint[] Counts { get; set; }
        public IDictionary<ushort, byte[]> Fields { get; private set; }
        public double[] Calibration { get; set; }
        public byte Code { get; internal set; }

        static readonly uint[] EmptyCounts = new uint[0];

        public Spectrum()
        {
            EndTicks = long.MinValue;
            Fields = new SortedDictionary<ushort, byte[]>();
            Counts = EmptyCounts;
        }
    }

    public sealed partial class AswfWriter : IDisposable
    {
        readonly FileStream stream;
        readonly Format.RowEncoder encoder = new Format.RowEncoder();
        static readonly byte[] NoFields = new byte[0];
        public int Major { get; private set; }
        readonly List<ulong> offsets = new List<ulong>();
        readonly IDictionary<string, object> meta;
        readonly uint headerCrc;
        bool disposed;
        readonly uint mask;
        readonly int n0, minor;
        readonly HashSet<ulong> identities = new HashSet<ulong>();
        Dictionary<string, string> units = new SensorUnits();
        bool completed;
        bool faulted;
        long dataEnd;

        AswfWriter(string filePath, int channels, string metadataJson, uint[] baseline, bool extended,
                   double[] f64 = null, int? profile = null, bool recording = false,
                   FileStream reservedStream = null, bool appendOnly = false, int major = 7)
        {
            if (major != 7 && major != 8) throw new ArgumentOutOfRangeException("major");
            Major = major;
            if (channels < (extended ? 1 : 2) || channels > (extended ? 65536 : 8192))
                throw new ArgumentOutOfRangeException("channels");
            if (metadataJson == null)
                throw new ArgumentNullException("metadataJson");
            if (appendOnly)
            {
                var fields = Json.RawMembers(metadataJson);
                fields["record_id"] = "\"record_id\":\"" + Guid.NewGuid().ToString("N") + "\"";
                metadataJson = "{" + string.Join(",", fields.Values) + "}";
            }
            meta = Json.Object(Json.Parse(metadataJson), "metadata");
            minor = profile ?? (extended ? 1 : 0);
            Json.CheckHeader(meta, minor > 0, appendOnly, baseline != null || f64 != null);
            byte[] j = new UTF8Encoding(false, true).GetBytes(metadataJson);
            if (j.Length < 2 || j.Length > 1048576)
                throw new ArgumentOutOfRangeException("metadataJson");
            if (baseline != null && baseline.Length != channels)
                throw new ArgumentException("Baseline length must equal N0.");
            if (f64 != null && f64.Length != channels)
                throw new ArgumentException("Baseline length must equal N0.");
            n0 = channels;
            mask = appendOnly ? 31U : recording ? 15U : extended ? 1U : 0U;
            byte[] baseBytes = baseline == null ? new byte[0] : Format.EncodeRaw(baseline, 4);
            if (f64 != null)
            {
                baseBytes = new byte[channels * 8];
                for (int i = 0; i < channels; i++)
                {
                    if (double.IsInfinity(f64[i]) || double.IsNaN(f64[i]) || f64[i] < 0)
                        throw new ArgumentException("Nonfinite or negative baseline.");
                    Format.U64(baseBytes, 8 * i,
                               unchecked((ulong)BitConverter.DoubleToInt64Bits(f64[i])));
                }
            }
            byte[] h = new byte[32];
            Encoding.ASCII.GetBytes(major == 8 ? "ASW8" : "ASW7").CopyTo(h, 0);
            Format.U16(h, 4, major);
            Format.U16(h, 6, minor);
            Format.U32(h, 8, (uint)j.Length);
            Format.U16(h, 12, channels);
            h[14] = f64 != null ? (byte)2 : baseline == null ? (byte)0 : (byte)1;
            Format.U32(h, 16, mask);
            Format.U32(h, 24, Format.Crc(baseBytes));
            Format.Crc32 crc = new Format.Crc32();
            crc.Add(h, 0, 28);
            crc.Add(j, 0, j.Length);
            headerCrc = crc.Value;
            Format.U32(h, 28, headerCrc);
            // Validate and encode the complete header before claiming a new path.
            stream = reservedStream ?? new FileStream(filePath, FileMode.CreateNew,
                                    recording ? FileAccess.ReadWrite : FileAccess.Write, FileShare.Read);
            try
            {
                if (reservedStream != null && (!recording || !stream.CanRead || !stream.CanWrite || stream.Length != 0))
                    throw new ArgumentException("A reserved live stream must be empty and readable and writable.", "reservedStream");
                if (recording) stream.Lock(LiveLayout.LockByte, 1);
                stream.Write(h, 0, h.Length);
                stream.Write(j, 0, j.Length);
                stream.Write(baseBytes, 0, baseBytes.Length);
                stream.Flush();
                dataEnd = stream.Position;
                if (recording)
                {
                    live = LiveLayout.Create(stream, dataEnd, headerCrc, appendOnly, Major);
                    dataEnd = live.End;
                }
            }
            catch
            {
                stream.Dispose();
                throw;
            }
        }

        public static AswfWriter Create(string path, int channels, string metadataJson, uint[] baseline,
                                        bool extended)
        {
            return new AswfWriter(path, channels, metadataJson, baseline, extended);
        }
        public static AswfWriter Create(string path, int channels, string metadataJson)
        {
            return Create(path, channels, metadataJson, null, true);
        }

        public static AswfWriter CreateWithDoubleBaseline(string path, int channels, string metadataJson,
                                                          double[] baseline, bool extended = true)
        {
            return CreateWithDoubleBaseline(path, channels, metadataJson, baseline, extended, 7);
        }

        public static AswfWriter CreateWithDoubleBaseline(string path, int channels, string metadataJson,
                                                          double[] baseline, bool extended, int major)
        {
            if (baseline == null)
                throw new ArgumentNullException("baseline");
            return new AswfWriter(path, channels, metadataJson, null, extended, baseline, major: major);
        }

        public static AswfWriter CreateV8(string path, int channels, string metadataJson = "{\"kind\":\"export\",\"source\":\"native\"}",
                                          uint[] baseline = null, bool extended = true)
        {
            return new AswfWriter(path, channels, metadataJson, baseline, extended, major: 8);
        }

        public static AswfWriter CreateLike(string path, AswfReader source)
        {
            return new AswfWriter(path, source.Channels, source.MetadataJson, source.Baseline,
                                  source.Mask != 0, source.BaselineF64, source.Mask >= 3 ? Math.Max(4, source.Minor) : source.Minor, source.Mask >= 3,
                                  appendOnly: source.Mask == 31, major: source.Major);
        }

        public static AswfWriter Create(string path, int channels)
        {
            return Create(path, channels, "{\"kind\":\"export\",\"source\":\"native\"}");
        }

        // This overload never exposes its Spectrum or changes grids. Keep the
        // validated calibration private and release the caller's array on exit.
        Spectrum simpleRow;

        public void Write(uint[] counts, ulong durationUs, long endTicks = long.MinValue)
        {
            if (simpleRow == null) simpleRow = new Spectrum();
            simpleRow.Session = NextSession;
            simpleRow.Sequence = NextSequence;
            simpleRow.DurationUs = durationUs;
            simpleRow.EndTicks = endTicks;
            simpleRow.Counts = counts;
            try { Write(simpleRow); }
            finally { simpleRow.Counts = null; }
        }

        public void Write(Spectrum row)
        {
            if (disposed || completed)
                throw new ObjectDisposedException("AswfWriter");
            if (faulted)
                throw new InvalidOperationException("Writer failed on an I/O error.");
            // A rejected row throws before any byte is written; the file and the writer stay intact.
            Append(row, false);
        }

        // Import staging only. An indexed v6 export may contain repeated identities.
        // The caller must fully enumerate ReadAll before publishing the temporary file:
        // it compares even remote repeats, including TLV bytes and the original timestamp.
        internal void WriteConversionRow(Spectrum row)
        {
            if (live != null || disposed || completed || faulted) throw new InvalidOperationException();
            Append(row, (string)meta["source"] == "aswf6" && (string)meta["kind"] != "segment");
        }

        private void Append(Spectrum row, bool verifyDuplicatesOnRead)
        {
            if (row == null || row.Counts == null)
                throw new ArgumentNullException("row");
            IDictionary<string, object> grids = null;
            object g;
            ulong identity = ((ulong)row.Session << 32) | row.Sequence;
            if (live == null && offsets.Count >= 2000000)
                throw new InvalidDataException("Indexed writer memory budget exceeded.");
            if (!verifyDuplicatesOnRead && identities.Contains(identity))
                throw new ArgumentException("Duplicate session and sequence.");
            if (minor > 0 && meta.TryGetValue("grids", out g))
                grids = Json.Object(g, "grids");
            int n = row.Counts.Length;
            double[] calibration;
            if (row.Grid == 255)
            {
                if (mask == 0 || row.Calibration == null || row.Calibration.Length > 33)
                    throw new ArgumentException("Inline grid needs 0..33 calibration coefficients.");
                calibration = row.Calibration;
            }
            else if (row.Grid == 0)
            {
                if (n != n0)
                    throw new ArgumentException("Grid 0 row must have N0 channels.");
                calibration = row == simpleRow && row.Calibration != null
                    ? row.Calibration : Json.Calibration(meta);
            }
            else
            {
                if ((mask & 1) == 0 || grids == null ||
                    !grids.ContainsKey(row.Grid.ToString(CultureInfo.InvariantCulture)))
                    throw new ArgumentException("Undeclared grid.");
                IDictionary<string, object> desc =
                    Json.Object(grids[row.Grid.ToString(CultureInfo.InvariantCulture)], "grid");
                if (Json.Integer(desc, "channels") != n)
                    throw new ArgumentException("Row channel count does not match grid.");
                calibration = Json.Calibration(desc);
            }
            if (n < 1 || n > ((mask & 1) != 0 ? 65536 : 8192))
                throw new ArgumentOutOfRangeException("row.Counts");
            if (row.Calibration != null && row != simpleRow &&
                !System.Linq.Enumerable.SequenceEqual(row.Calibration, calibration))
                throw new ArgumentException("Calibration differs from declared grid.");
            var trialUnits = minor > 0 && row.Fields.ContainsKey(8)
                ? new SensorUnits(units) : units;
            byte[] extensions = EncodeFields(row, meta, trialUnits);
            byte code;
            int size;
            byte[] b = encoder.Encode(row.Counts, extensions.Length, out code, out size);
            Format.U32(b, 0, Format.RowMagic(Major));
            Format.U32(b, 4, (uint)size);
            Format.U64(b, 8, RowCount);
            Format.U64(b, 16, unchecked((ulong)row.EndTicks));
            Format.U64(b, 24, row.DurationUs);
            Format.U32(b, 32, row.Session);
            Format.U32(b, 36, row.Sequence);
            b[40] = code;
            b[41] = row.Grid;
            Format.U16(b, 42, (ushort)extensions.Length);
            if (extensions.Length != 0)
                Buffer.BlockCopy(extensions, 0, b, size - 4 - extensions.Length, extensions.Length);
            Format.U32(b, size - 4, Format.Crc(b, 0, size - 4));
            if (live != null)
            {
                AppendLive(row, b, size, trialUnits);
                row.Code = code;
                row.Calibration = calibration;
                return;
            }
            long rowStart = dataEnd;
            long nextEnd = checked(rowStart + size);
            // Reserve both entries before the write so a resize cannot fail after publication.
            offsets.Add((ulong)rowStart);
            try
            {
                if (!verifyDuplicatesOnRead) identities.Add(identity);
            }
            catch
            {
                offsets.RemoveAt(offsets.Count - 1);
                throw;
            }
            try
            {
                stream.Write(b, 0, size);
                stream.Flush();
            }
            catch
            {
                if (!verifyDuplicatesOnRead) identities.Remove(identity);
                offsets.RemoveAt(offsets.Count - 1);
                Truncate(rowStart);
                throw;
            }
            dataEnd = nextEnd;
            units = trialUnits;
            row.Code = code;
            row.Calibration = calibration;
        }

        // Cuts the file back to the last complete row after a failed write; if even that fails,
        // the writer refuses further rows but never deletes the file.
        void Truncate(long length)
        {
            try
            {
                stream.SetLength(length);
                stream.Position = length;
            }
            catch
            {
                faulted = true;
            }
        }

        byte[] EncodeFields(Spectrum row, IDictionary<string, object> metadata,
                            Dictionary<string, string> units)
        {
            if (row.Grid != 255 && row.Fields.Count == 0)
            {
                Format.CheckFieldSet(row.Fields.Keys, metadata);
                return NoFields;
            }
            // The required bit must not affect the order of field IDs.
            var fields = new SortedDictionary<int, KeyValuePair<ushort, byte[]>>();
            foreach (var pair in row.Fields)
                fields.Add(pair.Key & 0x7fff, pair);
            if (row.Grid == 255)
            {
                byte[] data = new byte[5 + row.Calibration.Length * 8];
                Format.U32(data, 0, (uint)row.Counts.Length);
                data[4] = (byte)row.Calibration.Length;
                for (int i = 0; i < row.Calibration.Length; ++i)
                {
                    double coefficient = row.Calibration[i];
                    if (double.IsInfinity(coefficient) || double.IsNaN(coefficient))
                        throw new ArgumentException("Nonfinite inline calibration.");
                    Format.U64(data, 5 + i * 8,
                               unchecked((ulong)BitConverter.DoubleToInt64Bits(coefficient)));
                }
                if (fields.ContainsKey(9) &&
                    (fields[9].Key != 0x8009 || !System.Linq.Enumerable.SequenceEqual(fields[9].Value, data)))
                    throw new ArgumentException("Conflicting inline grid.");
                fields[9] = new KeyValuePair<ushort, byte[]>(0x8009, data);
            }
            List<byte> bytes = new List<byte>();
            foreach (var pair in fields.Values)
            {
                int id = pair.Key & 0x7fff;
                if (id >= 11 && id <= 20 && row.SourceMajor != 0 && row.SourceMajor != Major)
                    throw new ArgumentException("Map fields 11-20 explicitly into a new Spectrum before changing versions.");
                byte[] value = pair.Value;
                if (id == 0 || value == null || value.Length > 65535 - bytes.Count - 4)
                    throw new ArgumentException("Invalid field ID or length.");
                bool special = minor > 0 && (id == 9 || id == 10);
                if ((special ? mask == 0 || pair.Key == id : pair.Key != id) ||
                    (mask != 0 && id == 9 && row.Grid != 255))
                    throw new ArgumentException("Invalid mandatory field.");
                if (id >= 16384 && (!metadata.ContainsKey("fields") ||
                                    !Json.Object(metadata["fields"], "fields")
                                         .ContainsKey(id.ToString(CultureInfo.InvariantCulture))))
                    throw new ArgumentException("Undeclared private field.");
                if (mask == 31 && id >= 16384) Format.CheckPrivate(id, value, metadata);
                Format.CheckField(pair.Key, value, row.Counts.Length, row.Fields.ContainsKey(4), metadata,
                                  minor > 0, units);
                bytes.Add((byte)pair.Key);
                bytes.Add((byte)(pair.Key >> 8));
                bytes.Add((byte)value.Length);
                bytes.Add((byte)(value.Length >> 8));
                bytes.AddRange(value);
            }
            Format.CheckFieldSet(row.Fields.Keys, metadata);
            if (Major == 8)
            {
                Format.CheckV8(row);
                byte[] provider;
                if (row.Fields.TryGetValue(20, out provider) && provider[0] > 2 && provider[0] != row.OriginalProvider)
                    throw new ArgumentException("Reserved coordinate source.");
            }
            return bytes.ToArray();
        }

        public void Complete()
        {
            if (completed)
                return;
            if (disposed)
                throw new ObjectDisposedException("AswfWriter");
            if (faulted)
                throw new InvalidOperationException("Writer failed on an I/O error.");
            if (live != null)
            {
                if (live.AppendOnly && live.PreviousClose && live.DroppedBytes != 0)
                {
                    RemoveIncompleteTail();
                    stream.Flush(true);
                }
                else if (!live.Closed) Publish(true);
                Dispose();
                completed = true;
                return;
            }
            try
            {
                Finish();
            }
            catch
            {
                // A failed index or footer must not destroy previously accepted rows.
                Truncate(dataEnd);
                throw;
            }
            Dispose();
            completed = true;
        }

        private void Finish()
        {
            stream.Position = dataEnd;
            ulong index = (ulong)dataEnd;
            Format.Crc32 crc = new Format.Crc32();
            byte[] b = new byte[8];
            foreach (ulong off in offsets)
            {
                Format.U64(b, 0, off);
                stream.Write(b, 0, 8);
                crc.Add(b, 0, 8);
            }
            byte[] footer = new byte[40];
            Encoding.ASCII.GetBytes((Major == 8 ? "END8" : "END7")).CopyTo(footer, 0);
            Format.U64(footer, 8, (ulong)offsets.Count);
            Format.U64(footer, 16, index);
            Format.U32(footer, 24, crc.Value);
            Format.U32(footer, 28, headerCrc);
            Format.U32(footer, 36, Format.Crc(footer, 0, 36));
            stream.Position = (long)index + offsets.Count * 8L;
            stream.Write(footer, 0, footer.Length);
            stream.Flush(true);
        }

        // Disposing without Complete leaves the prefix at the original path, without END7.
        public void Dispose()
        {
            if (!disposed)
            {
                disposed = true;
                stream.Dispose();
            }
        }
    }

    public sealed partial class AswfReader : IDisposable
    {
        readonly FileStream stream;
        readonly ulong dataStart, indexStart, rowCount, indexCrc;
        readonly int n0, minor, baselineType;
        readonly uint mask;
        readonly bool requiresV6Fields;
        readonly IDictionary<string, object> metadata;
        readonly Dictionary<int, int> grids = new Dictionary<int, int>();
        readonly Dictionary<int, double[]> calibrations = new Dictionary<int, double[]>();
        public IDictionary<string, object> Metadata
        {
            get {
                return Json.Object(Json.ParsePublic(MetadataJson), "metadata");
            }
        }
        public string MetadataJson { get; private set; }
        public ulong RowCount
        {
            get {
                return rowCount;
            }
        }
        public int Channels
        {
            get {
                return n0;
            }
        }
        public int Major { get; private set; }
        public int Minor
        {
            get {
                return minor;
            }
        }
        public uint Mask
        {
            get {
                return mask;
            }
        }
        public uint[] Baseline { get; private set; }
        public double[] BaselineF64 { get; private set; }

        AswfReader(string path, bool observe)
            : this(new FileStream(path, FileMode.Open, FileAccess.Read,
                                  FileShare.ReadWrite), observe) {}

        internal AswfReader(FileStream source, bool observe, bool recovery = false, Action checkCancellation = null,
                            LiveLayout.ReadSnapshot snapshot = null, int validationWorkers = 1,
                            LiveLayout.ReadSnapshot verifiedPrefix = null)
        {
            stream = source;
            try
            {
                if (stream.Length < 72)
                    throw new InvalidDataException("File is too short.");
                byte[] h = At(0, 32);
                Major = Format.R16(h, 4);
                if ((Major != 7 && Major != 8) || Encoding.ASCII.GetString(h, 0, 4) != (Major == 8 ? "ASW8" : "ASW7"))
                    throw new InvalidDataException("Invalid ASWF version.");
                minor = Format.R16(h, 6);
                uint jl = Format.R32(h, 8);
                int encodedN = Format.R16(h, 12);
                baselineType = h[14];
                mask = Format.R32(h, 16);
                if (h[15] != 0 || (mask > 1 && !(mask == 3 && minor >= 2) && !(mask == 7 && minor >= 3) && !((mask == 15 || mask == 31) && minor >= 4)) || (minor == 0 && mask != 0) || Format.R32(h, 20) != 0 ||
                    baselineType > 2 || jl < 2 || jl > 1048576)
                    throw new InvalidDataException("Invalid header.");
                n0 = encodedN == 0 && mask != 0 ? 65536 : encodedN;
                if (n0 < (mask != 0 ? 1 : 2) || n0 > (mask != 0 ? 65536 : 8192))
                    throw new InvalidDataException("Invalid channel count.");
                byte[] j = At(32, (int)jl);
                if (j[0] == 0xef)
                    throw new InvalidDataException("JSON BOM.");
                Format.Crc32 hc = new Format.Crc32();
                hc.Add(h, 0, 28);
                hc.Add(j, 0, j.Length);
                if (hc.Value != Format.R32(h, 28))
                    throw new InvalidDataException("Header CRC.");
                MetadataJson = new UTF8Encoding(false, true).GetString(j);
                metadata = Json.Object(Json.Parse(MetadataJson), "metadata");
                Json.CheckHeader(metadata, minor > 0, mask == 31, baselineType != 0);
                requiresV6Fields = (string)metadata["source"] == "aswf6";
                double[] baseCal = Json.Calibration(metadata);
                grids.Add(0, n0);
                calibrations.Add(0, baseCal);
                object gv;
                if (minor > 0 && metadata.TryGetValue("grids", out gv))
                {
                    if (mask == 0)
                        throw new InvalidDataException("Grid capability missing.");
                    IDictionary<string, object> table = Json.Object(gv, "grids");
                    foreach (KeyValuePair<string, object> kv in table)
                    {
                        int id;
                        if (!Int32.TryParse(kv.Key, NumberStyles.None, CultureInfo.InvariantCulture,
                                            out id) ||
                            id < 1 || id > 254 || id.ToString(CultureInfo.InvariantCulture) != kv.Key)
                            throw new InvalidDataException("Invalid grid ID.");
                        IDictionary<string, object> def = Json.Object(kv.Value, "grid");
                        int n = Json.Integer(def, "channels");
                        if (n < 1 || n > 65536)
                            throw new InvalidDataException("Invalid grid channels.");
                        grids.Add(id, n);
                        calibrations.Add(id, Json.Calibration(def));
                    }
                }
                dataStart = 32UL + jl + (ulong)n0 * (uint)(baselineType * 4);
                byte[] baseline = At(32 + (int)jl, checked(n0 * baselineType * 4));
                if (Format.Crc(baseline) != Format.R32(h, 24))
                    throw new InvalidDataException("Baseline CRC.");
                if (baselineType == 1)
                {
                    Baseline = new uint[n0];
                    for (int i = 0; i < n0; i++)
                        Baseline[i] = Format.R32(baseline, 4 * i);
                }
                if (baselineType == 2)
                {
                    BaselineF64 = new double[n0];
                    for (int i = 0; i < n0; i++)
                    {
                        long bits = unchecked((long)Format.R64(baseline, 8 * i));
                        BaselineF64[i] = BitConverter.Int64BitsToDouble(bits);
                        if (Double.IsNaN(BaselineF64[i]) || Double.IsInfinity(BaselineF64[i]) ||
                            BaselineF64[i] < 0)
                            throw new InvalidDataException("Invalid f64 baseline.");
                    }
                }
                if (mask == 31)
                {
                    object value;
                    string id = metadata.TryGetValue("record_id", out value) ? value as string : null;
                    if (id == null || id.Length != 32 ||
                        !System.Linq.Enumerable.All(id, c => c >= '0' && c <= '9' || c >= 'a' && c <= 'f'))
                        throw new InvalidDataException("Invalid record_id.");
                    if (snapshot != null && observe && !recovery && !stream.CanWrite)
                        live = snapshot.Open(stream, (long)dataStart, hc.Value, Major);
                    else
                    {
                        // Validation needs only the channel count and metadata. No
                        // consumer of this callback retains or reads the array contents.
                        var scratch = new uint[n0];
                        LiveLayout.RowChecks checks = null;
                        // A resumed scan uses the actual predecessor chain for skip links.
                        // RowChecks builds its ancestor stack starting at block zero.
                        var prefix = observe && !recovery && !stream.CanWrite ? verifiedPrefix : null;
                        if (prefix == null && validationWorkers > 1 && observe && !recovery && !stream.CanWrite)
                            checks = new LiveLayout.RowChecks(validationWorkers,
                                (i, data, size, row) => DecodeRow(i, data, size, scratch, validateOnly: true, plain: row));
                        live = LiveLayout.OpenAppendOnly(stream, (long)dataStart, hc.Value, observe, recovery,
                            (i, data, size) => DecodeRow(i, data, size, scratch, validateOnly: true),
                            metadata, n0, checkCancellation, Major, checks, prefix);
                    }
                    indexStart = (ulong)live.End;
                    rowCount = live.Count;
                    return;
                }
                if (mask == 3 || mask == 7 || mask == 15)
                {
                    live = LiveLayout.Open(stream, (long)dataStart, hc.Value, observe, mask >= 7, mask == 15, recovery, Major);
                    indexStart = (ulong)live.End;
                    rowCount = live.Count;
                    return;
                }
                if (observe)
                    throw new InvalidDataException("Expected a live recording.");
                byte[] f = At(stream.Length - 40, 40);
                ulong footerRows = Format.R64(f, 8);
                indexStart = Format.R64(f, 16);
                indexCrc = Format.R32(f, 24);
                rowCount = footerRows;
                if (Encoding.ASCII.GetString(f, 0, 4) != (Major == 8 ? "END8" : "END7") || Format.R32(f, 4) != 0 ||
                    Format.R32(f, 32) != 0 || Format.Crc(f, 0, 36) != Format.R32(f, 36) ||
                    Format.R32(f, 28) != Format.R32(h, 28) || indexStart < dataStart ||
                    indexStart > (ulong)stream.Length - 40 ||
                    ((ulong)stream.Length - 40 - indexStart) % 8 != 0 ||
                    ((ulong)stream.Length - 40 - indexStart) / 8 != rowCount ||
                    rowCount > (indexStart - dataStart) / 48)
                    throw new InvalidDataException("Invalid footer/index.");
                if (Offset(0) != dataStart)
                    throw new InvalidDataException("First offset.");
            }
            catch
            {
                stream.Dispose();
                throw;
            }
        }
        public static AswfReader Open(string path)
        {
            return new AswfReader(path, false);
        }
        public Spectrum ReadRow(ulong i)
        {
            if (i >= rowCount)
                throw new ArgumentOutOfRangeException("i");
            if (live != null)
                return System.Linq.Enumerable.First(ReadSlice(i, i + 1));
            return Decode(i, Offset(i), Offset(i + 1));
        }
        public IEnumerable<Spectrum> ReadSlice(ulong first, ulong stop)
        {
            return ReadSliceCore(first, stop, null);
        }

        // A non-null buffer is for synchronous consumers only. Counts may be
        // overwritten on the next MoveNext. Public readers always own their arrays.
        internal IEnumerable<Spectrum> ReadSliceCore(ulong first, ulong stop, uint[] buffer, G64Sum sum = null)
        {
            if (first > stop || stop > rowCount)
                throw new ArgumentOutOfRangeException("range");
            if (live != null)
            {
                foreach (Spectrum row in ReadLiveRange(first, stop, buffer: buffer, sum: sum))
                    yield return row;
                yield break;
            }
            while (first < stop)
            {
                int count = (int)Math.Min(8192UL, stop - first);
                int entries = first + (ulong)count == rowCount ? count : count + 1;
                byte[] page = At(checked((long)(indexStart + first * 8)), entries * 8);
                for (int j = 0; j < count; j++)
                {
                    ulong left = Format.R64(page, j * 8),
                          right = j + 1 < entries ? Format.R64(page, (j + 1) * 8) : indexStart;
                    yield return Decode(first + (ulong)j, left, right, buffer);
                }
                first += (ulong)count;
            }
        }
        public IEnumerable<Spectrum> ReadAll()
        {
            if (live != null)
            {
                foreach (Spectrum row in VerifyLive(new LiveIdentities(), new SensorUnits()))
                    yield return row;
                yield break;
            }
            Format.Crc32 c = new Format.Crc32();
            for (ulong p = indexStart; p < indexStart + rowCount * 8; p += 65536)
            {
                byte[] b = At((long)p, (int)Math.Min(65536UL, indexStart + rowCount * 8 - p));
                c.Add(b, 0, b.Length);
            }
            if (c.Value != indexCrc)
                throw new InvalidDataException("Index CRC.");
            var first = new Dictionary<ulong, ulong>();
            var units = new SensorUnits();
            foreach (Spectrum row in ReadSlice(0, rowCount))
            {
                ulong id = ((ulong)row.Session << 32) | row.Sequence, previous;
                if (!first.TryGetValue(id, out previous))
                {
                    if (first.Count >= 2000000) throw new InvalidDataException("Identity memory budget exceeded.");
                    first.Add(id, row.Index);
                }
                else if (!SameMeasurement(ReadRow(previous), row))
                    throw new InvalidDataException("Conflicting session and sequence.");
                if (minor > 0 && row.Fields.ContainsKey(8))
                    Format.CheckField(8, row.Fields[8], row.Counts.Length, false, metadata, true, units);
                yield return row;
            }
        }

        bool SameMeasurement(Spectrum a, Spectrum b)
        {
            if ((string)metadata["kind"] == "segment" || a.Grid != b.Grid || a.DurationUs != b.DurationUs ||
                ((string)metadata["source"] != "aswf6" && a.EndTicks != b.EndTicks) ||
                !System.Linq.Enumerable.SequenceEqual(a.Counts, b.Counts) || a.Fields.Count != b.Fields.Count)
                return false;
            foreach (var pair in a.Fields)
            {
                byte[] other;
                if (!b.Fields.TryGetValue(pair.Key, out other) || other.Length != pair.Value.Length)
                    return false;
                for (int j = pair.Key == 4 || pair.Key == 0x800a ? 2 : 0; j < other.Length; ++j)
                    if (pair.Value[j] != other[j])
                        return false;
            }
            return true;
        }
        ulong Offset(ulong i)
        {
            if (i == rowCount)
                return indexStart;
            return Format.R64(At(checked((long)(indexStart + i * 8)), 8), 0);
        }
        Spectrum Decode(ulong i, ulong start, ulong stop, uint[] buffer = null)
        {
            if (start < dataStart || start >= stop || stop > indexStart || stop - start < 48UL ||
                stop - start > (mask != 0 ? 327727UL : 98351UL))
                throw new InvalidDataException("Row offsets.");
            int size = (int)(stop - start);
            return DecodeRow(i, At((long)start, size), size, buffer);
        }

        // Only a private sequential live iterator may consume a row into sums and optional CPS peaks.
        // Added describes the current MoveNext. Public reads always return full counts.
        internal sealed class G64Sum
        {
            internal readonly long[] Counts;
            internal readonly float[] Peaks;
            internal bool Added;
            internal readonly PackedPeaks Batch;

            internal readonly int GroupSize, GroupLimit;

            internal G64Sum(long[] counts, float[] peaks = null, bool batch = false, int groupLimit = -1)
            {
                GroupLimit = groupLimit;
                if (groupLimit >= 0)
                {
                    if (batch || peaks == null || peaks.Length == 0 || counts.Length == 0 ||
                        counts.Length % peaks.Length != 0 || 64 % (counts.Length / peaks.Length) != 0 ||
                        groupLimit > counts.Length)
                        throw new ArgumentException("Invalid grouped peak grid.", "groupLimit");
                    GroupSize = counts.Length / peaks.Length;
                }
                else if (peaks != null && peaks.Length != counts.Length)
                    throw new ArgumentException("Peak and count lengths differ.", "peaks");
                Counts = counts;
                Peaks = peaks;
                if (batch && peaks != null) Batch = new PackedPeaks(this);
            }

            // Compare the rate of a complete bin from ONE spectrum. Adding
            // individual channel maxima would mix different exposures.
            internal void Peak(int bin, long total, double seconds)
            {
                float rate = (float)(total / seconds);
                if (rate > Peaks[bin]) Peaks[bin] = rate;
            }

            internal void AddPackedBins(byte[] b, int p, int start, int bits, double seconds)
            {
                int bin = start / GroupSize;
                for (int i = start; i < start + 64; bin++)
                {
                    long total = 0;
                    int stop = i + GroupSize;
                    for (; i < stop; i++)
                    {
                        int bit = (i - start) * bits;
                        int pos = p + (bit >> 3);
                        uint value = bits == 32 ? Format.R32(b, pos) :
                            bits == 16 ? (uint)Format.R16(b, pos) :
                            (uint)((b[pos] >> (bit & 7)) & ((1 << bits) - 1));
                        Counts[i] = checked(Counts[i] + value);
                        // The hidden last channel still contributes to total CPS.
                        if (i < GroupLimit) total += value;
                    }
                    if (total != 0) Peak(bin, total, seconds);
                }
            }
        }

        // A summary consumes its channels only at the end of a run.
        // Four independent 16-bit lanes fit in one word. An 8-bit value
        // per row for at most 256 rows cannot carry into its neighbour.
        internal sealed class PackedPeaks
        {
            readonly G64Sum target;
            readonly ulong[] totals, maxima;
            readonly bool[] used;
            internal readonly float[] SparseRates = new float[4];
            ulong duration;
            int rows;
            static readonly ulong[] one = Expand(1), two = Expand(2), four = Expand(4);

            static ulong[] Expand(int bits)
            {
                var values = new ulong[256];
                int lanes = Math.Min(4, 8 / bits);
                for (int i = 0; i < values.Length; i++)
                    for (int j = 0; j < lanes; j++)
                        values[i] |= (ulong)((i >> (j * bits)) & ((1 << bits) - 1)) << (16 * j);
                return values;
            }

            internal PackedPeaks(G64Sum target)
            {
                this.target = target;
                totals = new ulong[target.Counts.Length / 4];
                maxima = new ulong[totals.Length];
                used = new bool[target.Counts.Length / 64];
            }

            internal bool Begin(ulong us)
            {
                if (rows == 256) Flush();
                if (duration != us)
                {
                    if (rows != 0) return false;
                    duration = us;
                    double seconds = us / 1000000.0;
                    for (int i = 1; i <= 3; i++) SparseRates[i] = (float)(i / seconds);
                }
                rows++;
                return true;
            }

            [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
            void Add(int i, ulong value)
            {
                totals[i] += value;
                ulong old = maxima[i];
                // The high bit of each lane prevents borrowing. After subtraction
                // it is set precisely in the lanes where value >= old.
                const ulong high = 0x8000800080008000UL;
                ulong mask = ((((value | high) - old) & high) >> 15) * 65535UL;
                maxima[i] = old ^ ((old ^ value) & mask);
            }

            internal void Group(byte[] b, int p, int start, int bits)
            {
                used[start / 64] = true;
                int i = start / 4, stop = i + 16;
                if (bits == 2)
                    for (; i < stop; i++) Add(i, two[b[p++]]);
                else if (bits == 4)
                    for (; i < stop; i++, p += 2) Add(i, four[b[p]] | (four[b[p + 1]] << 32));
                else if (bits == 1)
                    for (; i < stop; i += 2)
                    {
                        int packed = b[p++];
                        Add(i, one[packed]);
                        Add(i + 1, one[packed >> 4]);
                    }
                else
                    for (; i < stop; i++, p += 4)
                        Add(i, (ulong)b[p] | ((ulong)b[p + 1] << 16) |
                            ((ulong)b[p + 2] << 32) | ((ulong)b[p + 3] << 48));
            }

            internal void Flush()
            {
                if (rows == 0) return;
                double seconds = duration / 1000000.0;
                for (int g = 0; g < used.Length; g++)
                {
                    if (!used[g]) continue;
                    used[g] = false;
                    for (int i = 16 * g; i < 16 * g + 16; i++)
                    {
                        ulong counts = totals[i], max = maxima[i];
                        totals[i] = maxima[i] = 0;
                        if (counts == 0) continue;
                        for (int j = i * 4; j < i * 4 + 4; j++, counts >>= 16, max >>= 16)
                        {
                            target.Counts[j] = checked(target.Counts[j] + (long)(counts & 65535));
                            float rate = (float)((long)(max & 65535) / seconds);
                            if (rate > target.Peaks[j]) target.Peaks[j] = rate;
                        }
                    }
                }
                rows = 0;
            }
        }

        Spectrum DecodeRow(ulong i, byte[] b, int size, uint[] buffer, G64Sum sum = null,
                           bool validateOnly = false, Spectrum plain = null)
        {
            int x = Format.R16(b, 42), p = size - 4 - x;
            if (Format.R32(b, 0) != Format.RowMagic(Major) || Format.R32(b, 4) != size ||
                Format.R64(b, 8) != i || p < 44 ||
                Format.Crc(b, 0, size - 4) != Format.R32(b, size - 4))
                throw new InvalidDataException("Row CRC/prefix.");
            int grid = b[41];
            int n = grid == 0 ? n0 : grid == 255 ? 0 : grids.ContainsKey(grid) ? grids[grid] : 0;
            if (n == 0 && grid != 255)
                throw new InvalidDataException("Unknown grid.");
            // Reuse only primary rows without fields, inside a private
            // validation batch or a direct overview accumulator. No channel
            // buffer or extension may leak from one spectrum into another.
            ulong durationUs = Format.R64(b, 24);
            bool direct = sum != null && grid == 0 && n == sum.Counts.Length &&
                (n & 63) == 0 && b[40] == 64 && durationUs != 0;
            if (plain != null && (grid != 0 || x != 0 || (!validateOnly && !direct)))
                plain = null;
            Spectrum r = plain ?? new Spectrum();
            r.SourceMajor = Major;
            r.Index = i;
            r.EndTicks = unchecked((long)Format.R64(b, 16));
            r.DurationUs = durationUs;
            r.Session = Format.R32(b, 32);
            r.Sequence = Format.R32(b, 36);
            r.Grid = (byte)grid;
            int t = p, last = 0, inline = 0;
            while (t < size - 4)
            {
                if (t + 4 > size - 4)
                    throw new InvalidDataException("Short TLV.");
                int tag = Format.R16(b, t);
                int id = tag & 0x7fff, len = Format.R16(b, t + 2), v = t + 4;
                if (id == 0 || id <= last || len > size - 4 - v)
                    throw new InvalidDataException("TLV bounds/order.");
                last = id;
                bool known = id == 9 || id == 10;
                if ((known && minor > 0) ? (mask == 0 || tag != 0x8000 + id) : tag != id)
                    throw new InvalidDataException("Unknown required TLV.");
                if (id <= 7 && len != new int[] { 0, 16, 4, 4, 8, 8, 20, 8 }[id])
                    throw new InvalidDataException("TLV size.");
                if (id >= 16384)
                {
                    object fields;
                    IDictionary<string, object> declared =
                        metadata.TryGetValue("fields", out fields) ? Json.Object(fields, "fields") : null;
                    if (declared == null || !declared.ContainsKey(id.ToString(CultureInfo.InvariantCulture)))
                        throw new InvalidDataException("Undeclared private TLV.");
                }
                byte[] value = new byte[len];
                Buffer.BlockCopy(b, v, value, 0, len);
                if (mask == 31 && id >= 16384) Format.CheckPrivate(id, value, metadata);
                r.Fields.Add((ushort)tag, value);
                if (tag == 0x8009)
                {
                    if (len < 5)
                        throw new InvalidDataException("Short inline grid.");
                    inline ++;
                    n = (int)Format.R32(b, v);
                    int k = b[v + 4];
                    if (n < 1 || n > 65536 || k > 33 || len != 5 + 8 * k)
                        throw new InvalidDataException("Inline grid.");
                    r.Calibration = new double[k];
                    for (int z = 0; z < k; z++)
                        r.Calibration[z] =
                            BitConverter.Int64BitsToDouble(unchecked((long)Format.R64(b, v + 5 + 8 * z)));
                }
                t = v + len;
            }
            if ((grid == 255 && inline != 1) || (grid != 255 && inline != 0))
                throw new InvalidDataException("Unexpected or missing inline grid.");
            if (grid == 255 && r.Calibration == null)
                throw new InvalidDataException("Missing inline grid.");
            // Private validation never exposes or modifies the calibration.
            if (grid != 255)
                r.Calibration = validateOnly || plain != null ? calibrations[grid] : (double[])calibrations[grid].Clone();
            if (n < 1 || n > 65536)
                throw new InvalidDataException("Bad grid channels.");
            foreach (double a in r.Calibration)
                if (double.IsNaN(a) || double.IsInfinity(a))
                    throw new InvalidDataException("Calibration.");
            if (r.Fields.Count != 0)
                foreach (var pair in r.Fields)
                    Format.CheckField(pair.Key, pair.Value, n, r.Fields.ContainsKey(4), metadata, minor > 0);
            // Only ASWF6 requires fields on an otherwise empty row.
            if (r.Fields.Count != 0 || requiresV6Fields)
                Format.CheckFieldSet(r.Fields.Keys, metadata);
            if (Major == 8 && x != 0)
            {
                Format.CheckV8(r);
                byte[] provider;
                if (r.Fields.TryGetValue(20, out provider)) r.OriginalProvider = provider[0];
            }
            if (p - 44 > 4 * n)
                throw new InvalidDataException("Spectrum payload too large.");
            if (sum != null)
            {
                sum.Added = direct;
                if (sum.Added)
                    DecodeGroups(b, 44, p, n, null, sum.Counts, sum.Peaks,
                        sum.Peaks == null ? 0 : r.DurationUs / 1000000.0,
                        sum.Batch != null && sum.Batch.Begin(r.DurationUs) ? sum.Batch : null,
                        sum.GroupSize == 0 ? null : sum);
            }
            if (sum == null || !sum.Added)
                r.Counts = DecodeCounts(b, 44, p - 44, n, b[40], buffer, validateOnly);
            r.Code = b[40];
            return r;
        }
        static void ReadRaw(byte[] b, int p, uint[] counts, int start, int n, int width)
        {
            if (width == 1)
                for (int i = 0; i < n; i++) counts[start+i] = b[p+i];
            else if (width == 2)
                for (int i = 0; i < n; i++) counts[start+i] = (uint)Format.R16(b, p+2*i);
            else if (BitConverter.IsLittleEndian)
                Buffer.BlockCopy(b, p, counts, start*4, n*4);
            else
                for (int i = 0; i < n; i++) counts[start+i] = Format.R32(b, p+4*i);
        }

        static uint[] DecodeCounts(byte[] b, int at, int len, int n, byte code, uint[] buffer, bool validateOnly)
        {
            uint[] a = buffer;
            if (a == null || a.Length != n) a = new uint[n];
            else if (!validateOnly && (code == 0 || code == 64)) Array.Clear(a, 0, n);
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
                if (!validateOnly) ReadRaw(b, at, a, 0, n, code);
                return a;
            }
            if (code != 64)
                throw new InvalidDataException("Unknown codec.");
            DecodeGroups(b, at, at + len, n, validateOnly ? null : a, null);
            return a;
        }

        // Validation, ordinary decoding and aggregation accept exactly the
        // same sparse symbols. Only escape values need a second payload read.
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
        static uint SparseValue(byte[] b, ref int p, int end, int m, ref int last)
        {
            if (p >= end)
                throw new InvalidDataException("Short sparse G64");
            int z = b[p++], ix = z & 63;
            if (ix <= last || ix >= m)
                throw new InvalidDataException("Sparse G64");
            last = ix;
            if (z < 192) return (uint)((z >> 6) + 1);
            if (end - p < 4)
                throw new InvalidDataException("Short G64 escape");
            uint value = Format.R32(b, p);
            p += 4;
            if (value < 4)
                throw new InvalidDataException("G64 escape value");
            return value;
        }

        // With no destination, still validate every group, including padding,
        // sparse ordering and escape values. Only expansion of counts is skipped.
        static void DecodeGroups(byte[] b, int p, int end, int n, uint[] a, long[] sums,
                                 float[] peaks = null, double seconds = 0, PackedPeaks batch = null,
                                 G64Sum grouped = null)
        {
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
                    if (grouped != null)
                        grouped.AddPackedBins(b, p, s, d, seconds);
                    else if (batch != null && d <= 8)
                        batch.Group(b, p, s, d);
                    else if (peaks != null)
                        AddPeakGroup(b, p, sums, peaks, s, d, seconds);
                    else if (sums != null)
                        AddGroup(b, p, sums, s, d);
                    else if (a != null && d >= 8)
                        ReadRaw(b, p, a, s, m, d / 8);
                    else if (a != null)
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
                    // Opening mask 31 validates every row. Keep the per-symbol
                    // loop independent of display grouping and peak buffers.
                    if (sums == null)
                    {
                        if (a == null)
                            for (int j = 0; j < k; j++) SparseValue(b, ref p, end, m, ref last);
                        else
                            for (int j = 0; j < k; j++)
                            {
                                uint value = SparseValue(b, ref p, end, m, ref last);
                                a[s + last] = value;
                            }
                        continue;
                    }
                    int bin = -1;
                    long total = 0;
                    for (int j = 0; j < k; j++)
                    {
                        uint value = SparseValue(b, ref p, end, m, ref last);
                        int ix = last;
                        if (grouped != null)
                        {
                            int channel = s + ix;
                            sums[channel] = checked(sums[channel] + value);
                            if (channel >= grouped.GroupLimit) continue;
                            // Sparse indices are strictly increasing. A display bin
                            // ends at or before the end of this 64-channel group.
                            int next = channel / grouped.GroupSize;
                            if (next != bin)
                            {
                                if (bin >= 0) grouped.Peak(bin, total, seconds);
                                bin = next;
                                total = 0;
                            }
                            total += value;
                        }
                        else if (batch != null && value <= 3)
                        {
                            int channel = s + ix;
                            sums[channel] = checked(sums[channel] + value);
                            float rate = batch.SparseRates[value];
                            if (rate > peaks[channel]) peaks[channel] = rate;
                        }
                        else if (peaks != null) AddPeak(sums, peaks, s + ix, value, seconds);
                        else sums[s + ix] = checked(sums[s + ix] + value);
                    }
                    if (bin >= 0) grouped.Peak(bin, total, seconds);
                }
                else
                    throw new InvalidDataException("G64 descriptor");
            }
            if (p != end)
                throw new InvalidDataException("G64 trailing bytes");
        }

        // Use the exposure of this row, including fractional seconds. Match
        // Block.Add's double division and rounding to float before comparison.
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
        static void AddPeak(long[] sums, float[] peaks, int i, uint value, double seconds)
        {
            sums[i] = checked(sums[i] + value);
            float rate = (float)((long)value / seconds);
            if (rate > peaks[i]) peaks[i] = rate;
        }

        // Like AddGroup, this is only called for complete 64-channel groups.
        static void AddPeakGroup(byte[] b, int p, long[] sums, float[] peaks, int start, int bits, double seconds)
        {
            int stop = start + 64;
            if (bits >= 8)
            {
                for (int i = start; i < stop; i++, p += bits / 8)
                {
                    uint value = bits == 8 ? b[p] : bits == 16 ? (uint)Format.R16(b, p) : Format.R32(b, p);
                    if (value != 0) AddPeak(sums, peaks, i, value, seconds);
                }
                return;
            }
            // DecodeGroups has validated the descriptor and byte count.
            // Fixed shifts avoid a variable-length loop and a branch per lane.
            // Zero lanes leave both the sum and the nonnegative peak unchanged.
            if (bits == 1)
            {
                for (int i = start; i < stop; i += 8)
                {
                    uint packed = b[p++];
                    AddPeak(sums, peaks, i, packed & 1, seconds);
                    AddPeak(sums, peaks, i + 1, (packed >> 1) & 1, seconds);
                    AddPeak(sums, peaks, i + 2, (packed >> 2) & 1, seconds);
                    AddPeak(sums, peaks, i + 3, (packed >> 3) & 1, seconds);
                    AddPeak(sums, peaks, i + 4, (packed >> 4) & 1, seconds);
                    AddPeak(sums, peaks, i + 5, (packed >> 5) & 1, seconds);
                    AddPeak(sums, peaks, i + 6, (packed >> 6) & 1, seconds);
                    AddPeak(sums, peaks, i + 7, packed >> 7, seconds);
                }
                return;
            }
            if (bits == 2)
            {
                for (int i = start; i < stop; i += 4)
                {
                    uint packed = b[p++];
                    AddPeak(sums, peaks, i, packed & 3, seconds);
                    AddPeak(sums, peaks, i + 1, (packed >> 2) & 3, seconds);
                    AddPeak(sums, peaks, i + 2, (packed >> 4) & 3, seconds);
                    AddPeak(sums, peaks, i + 3, packed >> 6, seconds);
                }
                return;
            }
            for (int i = start; i < stop; i += 2)
            {
                uint packed = b[p++];
                AddPeak(sums, peaks, i, packed & 15, seconds);
                AddPeak(sums, peaks, i + 1, packed >> 4, seconds);
            }
        }

        // The sum path is selected only for whole groups of 64 channels.
        static void AddGroup(byte[] b, int p, long[] sums, int start, int bits)
        {
            int stop = start + 64;
            checked
            {
                if (bits >= 8)
                {
                    for (int i = start; i < stop; i++, p += bits / 8)
                        sums[i] += bits == 8 ? b[p] : bits == 16 ? (uint)Format.R16(b, p) : Format.R32(b, p);
                    return;
                }
                for (int i = start; i < stop; )
                {
                    int v = b[p++];
                    if (bits == 2)
                    {
                        sums[i++] += v & 3;
                        sums[i++] += (v >> 2) & 3;
                        sums[i++] += (v >> 4) & 3;
                        sums[i++] += v >> 6;
                    }
                    else if (bits == 1)
                    {
                        for (int j = 0; j < 8; j++) sums[i++] += (v >> j) & 1;
                    }
                    else
                    {
                        sums[i++] += v & 15;
                        sums[i++] += v >> 4;
                    }
                }
            }
        }
        byte[] At(long pos, int len)
        {
            if (pos < 0 || len < 0 || pos > stream.Length - len)
                throw new EndOfStreamException();
            if (stream.Position != pos) stream.Position = pos;
            byte[] b = new byte[len];
            int n = 0;
            while (n < len)
            {
                int r = stream.Read(b, n, len - n);
                if (r == 0)
                    throw new EndOfStreamException();
                n += r;
            }
            return b;
        }
        public void Dispose()
        {
            stream.Dispose();
        }
    }

    // Bound the text retained between rows as well as the number of entries.
    // Charge UTF-16 code units before insertion, including when cloning a checkpoint.
    internal sealed class SensorUnits : Dictionary<string, string>
    {
        int remaining = 16 * 1024 * 1024;

        internal SensorUnits() : base(StringComparer.Ordinal) { }
        internal SensorUnits(Dictionary<string, string> source) : this()
        {
            foreach (var item in source) Register(item.Key, item.Value);
        }

        internal void Register(string key, string unit)
        {
            if (ContainsKey(key)) return;
            int size = checked(key.Length + unit.Length);
            if (Count >= 65536 || size > remaining)
                throw new InvalidDataException("Sensor memory budget exceeded.");
            remaining -= size;
            Add(key, unit);
        }
    }

    internal static class Format
    {
        internal static uint RowMagic(int major) { return major == 8 ? 0x38574f52U : 0x37574f52U; }

        // Only v8 assigns meaning to these IDs. Earlier files may contain opaque data.
        internal static void CheckV8(Spectrum row)
        {
            var fields = row.Fields;
            foreach (var pair in fields)
            {
                int id = pair.Key;
                if (id < 11 || id > 20) continue;
                byte[] b = pair.Value;
                if (b.Length != (id == 14 ? 8 : id == 20 ? 1 : 4))
                    throw new InvalidDataException("Invalid v8 TLV size.");
                if ((id == 14 || id == 15 || id == 20) && !fields.ContainsKey(1) ||
                    id == 19 && !fields.ContainsKey(17) || id == 12 && row.DurationUs == 0)
                    throw new InvalidDataException("Missing v8 measurement.");
                if (id == 14)
                {
                    if (R64(b, 0) == 0x8000000000000000UL) throw new InvalidDataException("GPS time.");
                    continue;
                }
                if (id == 20) continue; // Preserve reserved provider codes.
                float value = BitConverter.ToSingle(BitConverter.GetBytes(R32(b, 0)), 0);
                if (float.IsNaN(value) || float.IsInfinity(value) || (id != 16 && value < 0) ||
                    (id == 18 && value == 0))
                    throw new InvalidDataException("Invalid v8 measurement.");
                if (id == 11 || id == 13)
                {
                    byte[] rate;
                    if (!fields.TryGetValue((ushort)(id == 11 ? 2 : 12), out rate) ||
                        rate.Length != 4 || (R32(rate, 0) & 0x7fffffffU) == 0)
                        throw new InvalidDataException("Relative uncertainty requires positive dose rate.");
                }
            }
        }

        internal static void CheckPrivate(int id, byte[] value, IDictionary<string, object> meta)
        {
            var fields = Json.Object(meta["fields"], "fields");
            if (Equals(fields[id.ToString(CultureInfo.InvariantCulture)], "org.example.humidity.v1") &&
                (value.Length != 2 || R16(value, 0) > 10000))
                throw new InvalidDataException("Invalid humidity.");
        }

        internal static void CheckField(ushort tag, byte[] b, int n, bool hasSat,
                                        IDictionary<string, object> meta, bool extended,
                                        Dictionary<string, string> units = null)
        {
            if (tag <= 7 && b.Length != new int[] { 0, 16, 4, 4, 8, 8, 20, 8 }[tag])
                throw new InvalidDataException("Invalid TLV size.");
            if (tag == 4 && R16(b, 2) > n)
                throw new InvalidDataException("sat_ch");
            if (tag == 1 && !(Math.Abs(BitConverter.Int64BitsToDouble(unchecked((long)R64(b, 0)))) <= 90 &&
                              Math.Abs(BitConverter.Int64BitsToDouble(unchecked((long)R64(b, 8)))) <= 180))
                throw new InvalidDataException("GPS range.");
            if (tag == 2 || tag == 3)
            {
                float value = BitConverter.ToSingle(BitConverter.GetBytes(R32(b, 0)), 0);
                if (float.IsNaN(value) || float.IsInfinity(value) || (tag == 2 && value < 0))
                    throw new InvalidDataException("Invalid sensor value.");
            }
            if (tag == 5 && unchecked((long)R64(b, 0)) == long.MinValue)
                throw new InvalidDataException("Invalid start ticks.");
            if (tag == 0x800a && (hasSat || n != 65536 || b.Length != 10 || R32(b, 2) != 65536 ||
                                  (string)meta["source"] == "aswf6"))
                throw new InvalidDataException("Invalid extended saturation.");
            if (tag == 8 && extended)
            {
                var sensors =
                    Json.Object(Json.Parse(new UTF8Encoding(false, true).GetString(b)), "telemetry");
                if (sensors.Count == 0)
                    throw new InvalidDataException("Empty telemetry.");
                object declarations;
                if (meta.TryGetValue("fields", out declarations))
                    foreach (var name in Json.Object(declarations, "fields").Values)
                        if (name is string && sensors.ContainsKey((string)name))
                            throw new InvalidDataException("Sensor already declared in fields.");
                foreach (var entry in sensors)
                {
                    var sensor = Json.Object(entry.Value, "sensor");
                    if (entry.Key.Length == 0 || !sensor.ContainsKey("value") ||
                        !Json.IsNumber(sensor["value"]) || !sensor.ContainsKey("unit") ||
                        string.IsNullOrEmpty(sensor["unit"] as string))
                        throw new InvalidDataException("Invalid sensor.");
                    string unit = (string)sensor["unit"], prev;
                    if ((entry.Key == "org.example.pressure.v1" && unit != "Pa") ||
                        (units != null && units.TryGetValue(entry.Key, out prev) && prev != unit))
                        throw new InvalidDataException("Sensor unit mismatch.");
                    var bounded = units as SensorUnits;
                    if (bounded != null) bounded.Register(entry.Key, unit);
                    else if (units != null) units[entry.Key] = unit;
                }
            }
        }

        internal static void CheckFieldSet(ICollection<ushort> tags, IDictionary<string, object> meta)
        {
            if ((string)meta["source"] == "aswf6")
            {
                if (!tags.Contains((ushort)4) || !tags.Contains((ushort)6) || tags.Contains((ushort)1) ||
                    tags.Contains((ushort)2) || tags.Contains((ushort)3))
                    throw new InvalidDataException("ASWF6 fields.");
            }
            else if (tags.Contains((ushort)6))
                throw new InvalidDataException("Unexpected ASWF6 field.");
        }

        // One descriptor per group and a complete row buffer, private to this writer.
        // Plan both sizes first. Only the winning representation is materialized.
        internal sealed class RowEncoder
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
                                U32(buffer, p, x);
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
                for (int i = start; i < end; i++, p += 2) U16(result, p, (int)a[i]);
            }
            else if (BitConverter.IsLittleEndian)
                Buffer.BlockCopy(a, start * 4, result, p, (end - start) * 4);
            else
                for (int i = start; i < end; i++, p += 4) U32(result, p, a[i]);
        }

        internal static byte[] EncodeRaw(uint[] a, int width)
        {
            byte[] result = new byte[a.Length * width];
            WriteRaw(a, 0, a.Length, width, result, 0);
            return result;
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
                c ^= R32(bytes, i);
                c = table[1792 + (byte)c] ^ table[1536 + (byte)(c >> 8)] ^
                    table[1280 + (byte)(c >> 16)] ^ table[1024 + (c >> 24)] ^
                    table[768 + bytes[i + 4]] ^ table[512 + bytes[i + 5]] ^
                    table[256 + bytes[i + 6]] ^ table[bytes[i + 7]];
            }
            for (; i < end; i++)
                c = table[(c ^ bytes[i]) & 255] ^ (c >> 8);
            return c;
        }

        sealed internal class Crc32
        {
            uint c = 0xffffffff;
            public void Add(byte[] b, int o, int n) { c = UpdateCrc(c, b, o, n); }
            public uint Value { get { return c ^ 0xffffffff; } }
        }

        internal static uint Crc(byte[] b)
        {
            return Crc(b, 0, b.Length);
        }
        internal static uint Crc(byte[] b, int o, int n)
        {
            return UpdateCrc(0xffffffff, b, o, n) ^ 0xffffffff;
        }
        internal static void U16(byte[] b, int o, int v)
        {
            b[o] = (byte)v;
            b[o + 1] = (byte)(v >> 8);
        }
        internal static void U32(byte[] b, int o, uint v)
        {
            b[o] = (byte)v;
            b[o + 1] = (byte)(v >> 8);
            b[o + 2] = (byte)(v >> 16);
            b[o + 3] = (byte)(v >> 24);
        }
        internal static void U64(byte[] b, int o, ulong v)
        {
            U32(b, o, (uint)v);
            U32(b, o + 4, (uint)(v >> 32));
        }
        internal static int R16(byte[] b, int o)
        {
            return b[o] | b[o + 1] << 8;
        }
        internal static uint R32(byte[] b, int o)
        {
            return (uint)(b[o] | b[o + 1] << 8 | b[o + 2] << 16 | b[o + 3] << 24);
        }
        internal static ulong R64(byte[] b, int o)
        {
            return R32(b, o) | ((ulong)R32(b, o + 4) << 32);
        }
        internal static uint R32(byte[] b)
        {
            return R32(b, 0);
        }
    }

    internal sealed class Json
    {
        readonly string s;
        int p;
        readonly bool plain;
        static readonly object OutOfRange = new object();
        Json(string text, bool publicView)
        {
            s = text;
            p = 0;
            plain = publicView;
        }
        static public object Parse(string s)
        {
            return Parse(s, false);
        }
        // Public view: integers stay double and out-of-binary64 numbers become +-Infinity.
        static public object ParsePublic(string s)
        {
            return Parse(s, true);
        }
        static object Parse(string s, bool publicView)
        {
            Json j = new Json(s, publicView);
            object v = j.Value();
            j.Ws();
            if (j.p != s.Length)
                throw new FormatException("Trailing JSON content.");
            return v;
        }
        void Ws()
        {
            while (p < s.Length && " \t\r\n".IndexOf(s[p]) >= 0)
                p++;
        }
        char Take()
        {
            if (p >= s.Length)
                throw new FormatException("Truncated JSON.");
            return s[p++];
        }
        int depth;
        object Value()
        {
            Ws();
            if (p >= s.Length)
                throw new FormatException("Empty JSON.");
            char c = s[p];
            if (c == '{' || c == '[')
            {
                if (++depth > 16)
                    throw new FormatException("JSON too deep.");
                try
                {
                    return c == '{' ? (object)ObjectValue() : ArrayValue();
                }
                finally
                {
                    depth--;
                }
            }
            if (c == '\"')
                return StringValue();
            if (c == 't' && Word("true"))
                return true;
            if (c == 'f' && Word("false"))
                return false;
            if (c == 'n' && Word("null"))
                return null;
            return Number();
        }
        bool Word(string w)
        {
            if (s.Length - p >= w.Length && String.CompareOrdinal(s, p, w, 0, w.Length) == 0)
            {
                p += w.Length;
                return true;
            }
            return false;
        }
        // Return original member text so a recovery export can move metadata
        // without changing arbitrary-precision numbers or unknown nested values.
        internal static Dictionary<string, string> RawMembers(string json)
        {
            var parser = new Json(json, false);
            var members = new Dictionary<string, string>(StringComparer.Ordinal);
            parser.Ws();
            if (parser.p >= json.Length || json[parser.p] != '{') throw new FormatException("JSON object expected.");
            parser.ObjectValue(members);
            parser.Ws();
            if (parser.p != json.Length) throw new FormatException("Trailing JSON content.");
            return members;
        }

        IDictionary<string, object> ObjectValue(Dictionary<string, string> members = null)
        {
            Take();
            Dictionary<string, object> d = new Dictionary<string, object>(StringComparer.Ordinal);
            Ws();
            if (p < s.Length && s[p] == '}')
            {
                p++;
                return d;
            }
            while (true)
            {
                Ws();
                if (Take() != '\"')
                    throw new FormatException("JSON object key expected.");
                p--;
                int start = p;
                string k = StringValue();
                Ws();
                if (Take() != ':')
                    throw new FormatException("JSON colon expected.");
                if (d.ContainsKey(k))
                    throw new FormatException("Duplicate JSON key.");
                d.Add(k, Value());
                if (members != null) members.Add(k, s.Substring(start, p - start));
                Ws();
                char c = Take();
                if (c == '}')
                    return d;
                if (c != ',')
                    throw new FormatException("JSON comma expected.");
            }
        }
        object[] ArrayValue()
        {
            Take();
            List<object> a = new List<object>();
            Ws();
            if (p < s.Length && s[p] == ']')
            {
                p++;
                return a.ToArray();
            }
            while (true)
            {
                a.Add(Value());
                Ws();
                char c = Take();
                if (c == ']')
                    return a.ToArray();
                if (c != ',')
                    throw new FormatException("JSON comma expected.");
            }
        }
        string StringValue()
        {
            if (Take() != '\"')
                throw new FormatException();
            StringBuilder b = new StringBuilder();
            while (true)
            {
                char c = Take();
                if (c == '\"')
                {
                    string value = b.ToString();
                    for (int i = 0; i < value.Length; ++i)
                        if (Char.IsSurrogate(value[i]))
                        {
                            if (!Char.IsSurrogatePair(value, i))
                                throw new FormatException("Unpaired JSON surrogate.");
                            ++i;
                        }
                    return value;
                }
                if (c < 32)
                    throw new FormatException("JSON control character.");
                if (c == '\\')
                {
                    char e = Take();
                    if (e == '\"' || e == '\\' || e == '/')
                        b.Append(e);
                    else if (e == 'b')
                        b.Append('\b');
                    else if (e == 'f')
                        b.Append('\f');
                    else if (e == 'n')
                        b.Append('\n');
                    else if (e == 'r')
                        b.Append('\r');
                    else if (e == 't')
                        b.Append('\t');
                    else if (e == 'u')
                    {
                        int n = 0;
                        for (int i = 0; i < 4; i++)
                        {
                            int x = UriHex(Take());
                            n = (n << 4) | x;
                        }
                        b.Append((char)n);
                    }
                    else
                        throw new FormatException("JSON escape.");
                }
                else
                    b.Append(c);
            }
        }
        static int UriHex(char c)
        {
            if (c >= '0' && c <= '9')
                return c - '0';
            if (c >= 'a' && c <= 'f')
                return c - 'a' + 10;
            if (c >= 'A' && c <= 'F')
                return c - 'A' + 10;
            throw new FormatException("JSON unicode escape.");
        }
        object Number()
        {
            int start = p;
            if (p < s.Length && s[p] == '-')
                p++;
            if (p >= s.Length || !(s[p] >= '0' && s[p] <= '9'))
                throw new FormatException("JSON value.");
            if (s[p] == '0')
                p++;
            else
                while (p < s.Length && (s[p] >= '0' && s[p] <= '9'))
                    p++;
            if (p < s.Length && s[p] == '.')
            {
                p++;
                if (p >= s.Length || s[p] < '0' || s[p] > '9')
                    throw new FormatException("JSON fraction.");
                while (p < s.Length && (s[p] >= '0' && s[p] <= '9'))
                    p++;
            }
            if (p < s.Length && (s[p] == 'e' || s[p] == 'E'))
            {
                p++;
                if (p < s.Length && (s[p] == '+' || s[p] == '-'))
                    p++;
                if (p >= s.Length || s[p] < '0' || s[p] > '9')
                    throw new FormatException("JSON exponent.");
                while (p < s.Length && (s[p] >= '0' && s[p] <= '9'))
                    p++;
            }
            string token = s.Substring(start, p - start);
            double v;
            long whole;
            if (!Double.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out v) ||
                Double.IsInfinity(v))
                return plain ? (object)(token[0] == '-' ? Double.NegativeInfinity : Double.PositiveInfinity)
                             : OutOfRange;
            if (!plain && Int64.TryParse(token, NumberStyles.AllowLeadingSign,
                                           CultureInfo.InvariantCulture, out whole))
                return whole;
            return v;
        }
        static void CheckAppendHeader(IDictionary<string, object> d, bool hasBase)
        {
            var culture = CultureInfo.InvariantCulture;
            object value;
            ulong duration;
            long ticks;
            if (d.TryGetValue("base_us", out value) &&
                (!ulong.TryParse(value as string, NumberStyles.None, culture, out duration) ||
                 duration.ToString(culture) != value as string))
                throw new FormatException("Invalid base_us.");
            if (d.TryGetValue("start", out value) &&
                (!long.TryParse(value as string, NumberStyles.AllowLeadingSign, culture, out ticks) ||
                 ticks == long.MinValue || ticks.ToString(culture) != value as string))
                throw new FormatException("Invalid start.");
            if (d.TryGetValue("fields", out value))
            {
                var names = new HashSet<string>(StringComparer.Ordinal);
                foreach (var item in Object(value, "fields"))
                {
                    int id;
                    if (!int.TryParse(item.Key, NumberStyles.None, culture, out id) ||
                        id < 16384 || id > 32767 || id.ToString(culture) != item.Key ||
                        string.IsNullOrEmpty(item.Value as string) || !names.Add((string)item.Value))
                        throw new FormatException("Invalid private field declaration.");
                }
            }
            var original = d.TryGetValue("original", out value) ? Object(value, "original") : null;
            bool recovered = d.TryGetValue("recovered", out value);
            object reason;
            if (recovered != d.TryGetValue("recovery_reason", out reason) ||
                recovered && (!true.Equals(value) || !Equals(d["kind"], "export") ||
                              string.IsNullOrEmpty(reason as string)))
                throw new FormatException("Invalid recovery metadata.");
            bool v6 = Equals(d["source"], "aswf6");
            if (v6 && Equals(d["kind"], "segment") && !hasBase)
                throw new FormatException("ASWF6 segment needs a baseline.");
            bool required = v6 && !recovered && !Equals(d["kind"], "stitched");
            if (d.TryGetValue("aswt_hex", out value) != required)
                throw new FormatException("Invalid ASWT placement.");
            if (!required && !(v6 && recovered && original != null &&
                original.TryGetValue("recovered_aswt_hex", out value))) return;
            string hex = value as string;
            if (hex == null || hex.Length != 128) throw new FormatException("Invalid ASWT.");
            var raw = new byte[64];
            for (int i = 0; i < raw.Length; ++i)
            {
                int hi = "0123456789abcdef".IndexOf(hex[2*i]);
                int lo = "0123456789abcdef".IndexOf(hex[2*i+1]);
                if (hi < 0 || lo < 0) throw new FormatException("Invalid ASWT hex.");
                raw[i] = (byte)(hi*16+lo);
            }
            if (Format.R32(raw, 0) != 0x54575341 || Format.R32(raw, 4) != 0x00400001 ||
                Format.R32(raw, 60) != Format.Crc(raw, 0, 60))
                throw new FormatException("Invalid ASWT.");
        }

        internal static void CheckHeader(IDictionary<string, object> d, bool extended, bool appendOnly, bool hasBase)
        {
            if (!d.ContainsKey("kind") || !d.ContainsKey("source") ||
                Array.IndexOf(new[] { "export", "segment", "stitched" }, d["kind"] as string) < 0 ||
                Array.IndexOf(new[] { "native", "aswf6", "atom3", "rc-ios", "rc-android" },
                              d["source"] as string) < 0)
                throw new FormatException("Invalid kind/source.");
            if (appendOnly)
            {
                foreach (string key in new[] { "title", "model", "serial" })
                    if (d.ContainsKey(key) && !(d[key] is string))
                        throw new FormatException(key + " must be a string.");
                CheckAppendHeader(d, hasBase);
            }
            Calibration(d);
            if (extended && d.ContainsKey("grids"))
                foreach (var pair in Object(d["grids"], "grids"))
                {
                    int id;
                    if (!int.TryParse(pair.Key, NumberStyles.None, CultureInfo.InvariantCulture, out id) ||
                        id < 1 || id > 254 || pair.Key != id.ToString(CultureInfo.InvariantCulture))
                        throw new FormatException("Invalid grid ID.");
                    var grid = Object(pair.Value, "grid");
                    int channels = Integer(grid, "channels");
                    if (channels < 1 || channels > 65536) throw new FormatException("Invalid grid channels.");
                    Calibration(grid);
                }
        }

        static public IDictionary<string, object> Object(object o, string label)
        {
            IDictionary<string, object> d = o as IDictionary<string, object>;
            if (d == null)
                throw new FormatException(label + " must be an object.");
            return d;
        }
        static public int Integer(IDictionary<string, object> d, string key)
        {
            object v;
            if (!d.TryGetValue(key, out v) || !(v is long) || (long)v < 1 || (long)v > 65536)
                throw new FormatException("Invalid " + key + ".");
            return (int)(long)v;
        }
        static public bool IsNumber(object o)
        {
            return o is double || o is long;
        }
        static public double[] Calibration(IDictionary<string, object> d)
        {
            object o;
            if (!d.TryGetValue("calibration", out o))
                return new double[0];
            object[] a = o as object[];
            if (a == null || a.Length < 1 || a.Length > 33)
                throw new FormatException("Invalid calibration.");
            double[] r = new double[a.Length];
            for (int i = 0; i < a.Length; i++)
            {
                if (!IsNumber(a[i]))
                    throw new FormatException("Invalid calibration coefficient.");
                r[i] = Convert.ToDouble(a[i], CultureInfo.InvariantCulture);
            }
            return r;
        }
    }
}
