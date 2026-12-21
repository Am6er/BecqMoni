using System;
using System.Collections.Generic;
using System.IO;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Security.Cryptography;
using System.Threading.Tasks;
using static BecquerelMonitor.WaterfallText;
using Row7 = Aswf.Spectrum;

// The SDK sources are linked into this assembly. Keep application-specific
// access to the validated grid, header and duplicate rules out of the SDK.
namespace Aswf
{
    public sealed partial class AswfReader
    {
        internal double[] PrimaryCalibration => calibrations[0];
        internal uint HeaderChecksum => Format.R32(At(0, 32), 28);
        internal bool Equivalent(Spectrum first, Spectrum next) => SameMeasurement(first, next);
    }
}

namespace BecquerelMonitor
{
    internal sealed class AswfV7Reader : IWaterfallReader
    {
        internal sealed class Grid
        {
            internal readonly byte Id;
            internal readonly int Channels;
            internal readonly double[] Calibration;
            internal Grid(byte id, int channels, double[] calibration)
            {
                Id = id;
                Channels = channels;
                Calibration = calibration;
            }
            internal bool Matches(Row7 row) => Id == row.Grid && Channels == row.Counts.Length &&
                (Id != 255 || Calibration.SequenceEqual(row.Calibration));
        }

        // Every snapshot and background operation has its own SDK handle and iterator.
        readonly Aswf.AswfReader file;
        readonly string path;
        internal const int IdentityLimit = 2000000;
        readonly bool live;
        readonly bool segment;
        readonly bool bulkRead;
        readonly Grid grid;
        IEnumerator<Row7> iterator;
        uint[] overviewBuffer;
        readonly object session;
        internal object WriterSession => live && session != null && WaterfallRecording.WriterSession(path) == session
            ? session : null;
        long next = -1;
        public int ChannelCount => grid.Channels;
        public long Count => checked((long)file.RowCount);
        public string FormatName => Format("AswfName", file.Major);
        public string Serial { get; }
        public string Warning { get; }
        public double[] Calibration => grid.Calibration;
        internal uint Header { get; }
        internal int ResumeInterval { get; }
        internal bool IsComplete => file.IsComplete;
        internal long IncompleteTailBytes => file.IncompleteTailBytes;
        internal bool Recording { get; }
        internal bool RequiresNativeHistory { get; }
        internal bool CanChangeGrid { get; }
        internal Grid SelectedGrid => grid;

        static string Join(string first, string next) => string.IsNullOrEmpty(first) ? next : first + " " + next;

        internal struct History
        {
            internal ushort Tag;
            internal uint Rows, Session;
        }
        readonly History history;

        internal static string ValidateMetadata(Aswf.AswfReader reader, IDictionary<string, object> meta)
            => ValidateMetadata(reader, meta, out _);

        internal static string ValidateMetadata(Aswf.AswfReader reader, IDictionary<string, object> meta,
            out History history)
        {
            history = default(History);
            var culture = CultureInfo.InvariantCulture;
            InvalidDataException Bad() => new InvalidDataException(Get("V7Metadata"));
            foreach (var name in new[] { "title", "model", "serial" })
                if (meta.TryGetValue(name, out var item) && !(item is string)) throw Bad();
            if (meta.TryGetValue("base_us", out var us) &&
                (!ulong.TryParse(us as string, NumberStyles.None, culture, out ulong duration) ||
                 duration.ToString(culture) != us as string)) throw Bad();
            if (meta.TryGetValue("start", out var start) &&
                (!long.TryParse(start as string, NumberStyles.AllowLeadingSign, culture, out long ticks) ||
                 ticks == long.MinValue || ticks.ToString(culture) != start as string)) throw Bad();
            if (meta.TryGetValue("original", out var original) && !(original is IDictionary<string, object>)) throw Bad();
            if (meta.TryGetValue("fields", out var fields))
            {
                if (!(fields is IDictionary<string, object> declarations)) throw Bad();
                var names = new HashSet<string>(StringComparer.Ordinal);
                foreach (var entry in declarations)
                    if (!int.TryParse(entry.Key, NumberStyles.None, culture, out int id) || id < 16384 ||
                        id > 32767 || id.ToString(culture) != entry.Key ||
                        !(entry.Value is string text) || text.Length == 0 || !names.Add(text)) throw Bad();
            }
            bool recovered = meta.TryGetValue("recovered", out var marker);
            bool export = Equals(meta["kind"], "export"), segment = Equals(meta["kind"], "segment");
            if (recovered != meta.TryGetValue("recovery_reason", out var reason) ||
                recovered && (!true.Equals(marker) || !export || string.IsNullOrWhiteSpace(reason as string))) throw Bad();
            bool v6 = Equals(meta["source"], "aswf6");
            if (v6 && segment && reader.Baseline == null && reader.BaselineF64 == null) throw Bad();
            bool required = v6 && !recovered && (export || segment);
            if (meta.TryGetValue("aswt_hex", out var trailer) != required) throw Bad();
            if (meta.TryGetValue("org.becqmoni.history", out var provenance))
            {
                if (!export || !Equals(meta["source"], "native") || (reader.Mask != 15 && reader.Mask != 31) || reader.Minor < 4 ||
                    reader.Baseline != null || reader.BaselineF64 != null || reader.Channels < 2 || reader.Channels > 8192 ||
                    !(provenance is IDictionary<string, object> origin) ||
                    !origin.TryGetValue("source", out var sourceKind) || !Equals(sourceKind, "aswf6") ||
                    !origin.TryGetValue("aswt_hex", out trailer) ||
                    !(fields is IDictionary<string, object> namesById)) throw Bad();
                foreach (var field in namesById)
                    if (Equals(field.Value, AswfConversion.HistoryField))
                        history.Tag = ushort.Parse(field.Key, culture);
                if (history.Tag == 0) throw Bad();
            }
            else if (!required && !(v6 && recovered && original is IDictionary<string, object> source &&
                source.TryGetValue("recovered_aswt_hex", out trailer))) return null;
            if (!(trailer is string hex) || hex.Length != 128 || hex != hex.ToLowerInvariant()) throw Bad();
            var bytes = new byte[64];
            for (int i = 0; i < bytes.Length; i++)
                if (!byte.TryParse(hex.Substring(2 * i, 2), NumberStyles.AllowHexSpecifier, culture, out bytes[i]))
                    throw Bad();
            if (Aswf.Format.R32(bytes, 0) != 0x54575341 || Aswf.Format.R32(bytes, 4) != 0x00400001 ||
                Aswf.Format.R32(bytes, 60) != Aswf.Format.Crc(bytes, 0, 60)) throw Bad();
            if (history.Tag != 0)
            {
                history.Rows = Aswf.Format.R32(bytes, 8);
                history.Session = Aswf.Format.R32(bytes, 24);
                if (history.Rows == 0 || history.Session == 0 || history.Rows > reader.RowCount ||
                    Aswf.Format.R32(bytes, 12) != 0 || Aswf.Format.R32(bytes, 16) != history.Rows - 1 ||
                    Aswf.Format.R32(bytes, 44) != 0 ||
                    !(original is IDictionary<string, object> details) ||
                    !details.TryGetValue("becqmoni_recording", out var own) || !true.Equals(own) ||
                    !details.TryGetValue("version", out var version) || !Equals(version, 6d) ||
                    !details.TryGetValue("kind", out var kind) || !Equals(kind, "export") ||
                    !details.TryGetValue("interval_sec", out var seconds) || !(seconds is double interval) ||
                    !(interval >= 1 && interval <= 65535 && interval == Math.Truncate(interval)) ||
                    (details.TryGetValue("becqmoni_channels", out var channels)
                        ? !Equals(channels, (double)reader.Channels) : reader.Channels != 8192) ||
                    !details.TryGetValue("rec_session", out var session) || !Equals(session, (double)history.Session) ||
                    !details.TryGetValue("hdr_crc32", out var crc) || !Equals(crc, (double)Aswf.Format.R32(bytes, 28)))
                    throw Bad();
            }
            uint lost = Aswf.Format.R32(bytes, 44), flags = Aswf.Format.R32(bytes, 48);
            return lost == 0 && flags == 0 ? null : Format("V7Loss", lost, flags);
        }

        internal static bool IsSdkFile(string path) => Probe(path, out _);

        internal static bool Probe(string path, out bool appendOnly)
        {
            appendOnly = false;
            using (var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            {
                if (stream.ReadByte() != 'A' || stream.ReadByte() != 'S' ||
                    stream.ReadByte() != 'W') return false;
                int digit = stream.ReadByte();
                if (digit != '7' && digit != '8') return false;
                if (stream.ReadByte() != digit - '0' || stream.ReadByte() != 0)
                    throw new InvalidDataException(Get("V7Metadata"));
                stream.Position = 16;
                appendOnly = stream.ReadByte() == 31;
                return true;
            }
        }

        internal sealed class IndexChangedException : IOException { }

        // An oplock breaks on any write. Before carrying state across that
        // gap, verify every old byte, including metadata and the closing state.
        // Capture during the original chain scan, without a second file pass.
        internal sealed class Prefix
        {
            internal const int Chunk = 2 << 20;
            // Bound the digest table even for exceptionally large files.
            internal const long MaxLength = 1L << 40;
            internal readonly long Length;
            internal readonly byte[][] Hashes;

            internal Prefix(long length)
            {
                Length = length;
                Hashes = new byte[(length - 1) / Chunk + 1][];
            }

            internal Prefix Verify(string path, long size, WaterfallReadLease lease, CancellationToken token)
            {
                if (size <= Length || size > MaxLength || !lease.Current(path)) return null;
                var next = new Prefix(size);
                int workers = Math.Min(next.Hashes.Length, Math.Min(6, WaterfallWorkers.AvailableCores()));
                int mismatch = 0;
                try
                {
                    Parallel.For(0, workers, new ParallelOptions { CancellationToken = token }, worker =>
                    {
                        using (var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                        using (var sha = new SHA256Cng())
                        {
                            if (!lease.Protects(input.SafeFileHandle) || input.Length != size)
                            {
                                Interlocked.Exchange(ref mismatch, 1);
                                return;
                            }
                            int first = next.Hashes.Length * worker / workers;
                            int stop = next.Hashes.Length * (worker + 1) / workers;
                            long pos = (long)first * Chunk;
                            input.Position = pos;
                            var bytes = new byte[Math.Min(Chunk, size - pos)];
                            for (int i = first; i < stop; i++, pos += Chunk)
                            {
                                token.ThrowIfCancellationRequested();
                                if (Volatile.Read(ref mismatch) != 0 || lease.Broken) return;
                                int length = (int)Math.Min(Chunk, size - pos);
                                for (int have = 0; have < length;)
                                {
                                    int n = input.Read(bytes, have, length - have);
                                    if (n == 0) throw new EndOfStreamException();
                                    have += n;
                                }
                                // One chunk may span the old end. Authenticate
                                // its old bytes before including the new suffix.
                                if (pos < Length)
                                {
                                    int old = (int)Math.Min(length, Length - pos);
                                    if (!sha.ComputeHash(bytes, 0, old).SequenceEqual(Hashes[i]))
                                    {
                                        Interlocked.Exchange(ref mismatch, 1);
                                        return;
                                    }
                                    if (old == length) next.Hashes[i] = Hashes[i];
                                }
                                if (next.Hashes[i] == null) next.Hashes[i] = sha.ComputeHash(bytes, 0, length);
                            }
                        }
                    });
                }
                catch (AggregateException ex) when (ex.Flatten().InnerExceptions.All(e =>
                    e is IOException || e is UnauthorizedAccessException || e is CryptographicException))
                {
                    return null;
                }
                return mismatch == 0 && lease.Current(path) ? next : null;
            }
        }

        sealed class CaptureStream : FileStream
        {
            Prefix prefix;
            long captured;
            int chunks, used;
            byte[] buffer, spare;
            Task<byte[]> pending;

            internal CaptureStream(string path) : base(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 32768) { }

            internal void BeginCapture()
            {
                long length = Length;
                if (length <= 0 || length > Prefix.MaxLength) return;
                prefix = new Prefix(length);
                buffer = new byte[Math.Min(Prefix.Chunk, length)];
            }

            public override int Read(byte[] data, int offset, int count)
            {
                int n = base.Read(data, offset, count);
                if (prefix == null || n == 0) return n;
                long start = Position - n;
                if (start > captured || start + n > prefix.Length) { prefix = null; return n; }
                if (start + n <= captured) return n;
                int at = offset + (int)(captured - start);
                while (at < offset + n)
                {
                    int take = Math.Min(buffer.Length - used, offset + n - at);
                    Buffer.BlockCopy(data, at, buffer, used, take);
                    used += take;
                    captured += take;
                    at += take;
                    if (used == buffer.Length) Submit();
                }
                return n;
            }

            void Submit()
            {
                Join();
                var bytes = buffer;
                int count = used;
                pending = Task.Run(() =>
                {
                    using (var sha = new SHA256Cng()) return sha.ComputeHash(bytes, 0, count);
                });
                buffer = spare ?? (captured < prefix.Length ? new byte[Prefix.Chunk] : null);
                spare = bytes;
                used = 0;
            }

            void Join()
            {
                if (pending == null) return;
                var task = pending;
                pending = null;
                var digest = task.GetAwaiter().GetResult();
                if (prefix != null) prefix.Hashes[chunks++] = digest;
            }

            internal Prefix FinishCapture()
            {
                if (prefix != null && used != 0) Submit();
                Join();
                var result = captured == prefix?.Length ? prefix : null;
                prefix = null;
                buffer = spare = null;
                return result;
            }

            protected override void Dispose(bool disposing)
            {
                try { if (disposing) Join(); }
                finally { base.Dispose(disposing); }
            }
        }

        internal Prefix Fingerprint { get; }
        internal bool Extended { get; }
        internal Aswf.LiveLayout.ReadSnapshot Verified { get; }
        readonly WaterfallReadLease protection;
        internal void CheckSnapshot()
        {
            if (protection != null && !protection.Current(path)) throw new IOException(Get("Replaced"));
        }

        internal AswfV7Reader(string path) : this(path, null) { }

        internal AswfV7Reader(string path, Grid selection) : this(path, selection, false) { }

        internal AswfV7Reader(string path, Grid selection, bool bulkRead)
            : this(path, selection, bulkRead, CancellationToken.None, null, null) { }

        internal AswfV7Reader(string path, Grid selection, bool bulkRead, CancellationToken token,
            WaterfallReadLease lease, Aswf.LiveLayout.ReadSnapshot verified,
            Prefix previous = null, Aswf.LiveLayout.ReadSnapshot prior = null)
        {
            this.path = path;
            this.bulkRead = bulkRead;
            session = WaterfallRecording.WriterSession(path);
            // Validation and the first complete overview read adjacent spectra.
            // Keep small buffers for preview, random access and cache hits.
            bool validateChain = lease != null && verified == null && session == null;
            var capture = validateChain ? new CaptureStream(path) : null;
            var stream = capture ?? new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite,
                bulkRead ? 32768 : 4096);
            try
            {
                stream.Position = 16;
                int flags = stream.ReadByte();
                live = flags >= 0 && (flags & 2) != 0;
                stream.Position = 0;
                if (verified != null && (flags != 31 || lease == null || !lease.Protects(stream.SafeFileHandle)))
                    throw new IOException(Get("Replaced"));
                if (capture != null && flags == 31)
                {
                    if (prior != null && previous != null)
                        Fingerprint = previous.Verify(path, stream.Length, lease, token);
                    if (Fingerprint == null) capture.BeginCapture();
                    else if (!lease.Protects(stream.SafeFileHandle)) throw new IndexChangedException();
                }
                Extended = Fingerprint != null;
                file = new Aswf.AswfReader(stream, live, checkCancellation: token.ThrowIfCancellationRequested,
                    verifiedPrefix: Extended ? prior : null,
                    snapshot: verified, validationWorkers: validateChain && flags == 31 &&
                        stream.Length >= (16L << 20) ? WaterfallWorkers.AvailableCores() : 1);
                if (!Extended && capture != null) Fingerprint = capture.FinishCapture();
                Verified = verified;
                if (verified == null && file.Mask == 31 && (file.IsComplete || Extended) &&
                    session == null && lease != null)
                {
                    // A concurrent write also invalidates a resumed scan that
                    // stopped at an incomplete or damaged suffix.
                    if (!lease.Protects(stream.SafeFileHandle)) throw new IndexChangedException();
                    if (file.IsComplete) Verified = new Aswf.LiveLayout.ReadSnapshot(file.live);
                }
                if (Verified != null) protection = lease;
                Header = file.HeaderChecksum;
                var meta = file.Metadata;
                Warning = ValidateMetadata(file, meta, out history);
                segment = (string)meta["kind"] == "segment";
                Serial = meta.TryGetValue("serial", out var serial) ? (string)serial : null;
                bool device = WaterfallRecording.IsDeviceSegment(file, meta);
                Recording = live && WaterfallRecording.IsRecording(file, meta);
                RequiresNativeHistory = Recording && Equals(meta["source"], "aswf6");
                CanChangeGrid = file.Mask != 0 && (!Recording || device && file.live.AlternateGrid);
                if (Recording && IsComplete && Count > 0 && file.Channels >= 2 && file.Channels <= 8192)
                    ResumeInterval = WaterfallRecording.RecordingInterval(meta,
                        device ? SpectrogramSettings.Current.IntervalSeconds : 0);
                grid = selection ?? new Grid(0, file.Channels, file.PrimaryCalibration);
                if (selection == null && CanChangeGrid && Count > 0)
                {
                    var first = file.ReadRow(0);
                    if (first.Grid != 0) grid = new Grid(first.Grid, first.Counts.Length, first.Calibration);
                }
                if (!IsComplete && file.Mask == 31)
                {
                    Warning = Join(Warning, Format("V7Confirmed", file.ConfirmedRowCount, file.RowCount));
                    if (file.IncompleteTailBytes > 0)
                        Warning = Join(Warning, Format(file.HasAmbiguousTail ? "V7Ambiguous" : "V7Partial",
                            file.TailOffset, file.IncompleteTailBytes));
                }
                if (meta.TryGetValue("recovery_reason", out var reason)) Warning = Join(Warning, (string)reason);
                if (meta.TryGetValue("org.becqmoni.unverified_segments", out var unverified) && true.Equals(unverified))
                    Warning = Join(Warning, Get("V7Unverified"));
            }
            catch { stream.Dispose(); throw; }
        }

        internal bool CanOfferRecovery()
        {
            if (IsComplete || !Recording || file.HasAmbiguousTail || WaterfallRecording.IsWriting(path)) return false;
            try
            {
                using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read)) return true;
            }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
        }

        internal List<Grid> Grids(CancellationToken token)
        {
            if (!live && Count > IdentityLimit) throw new InvalidDataException(Get("IdentityLimit"));
            var result = new List<Grid>();
            foreach (var row in file.ReadAll())
            {
                token.ThrowIfCancellationRequested();
                if (result.Any(g => g.Matches(row))) continue;
                if (result.Count >= 1024) throw new InvalidDataException(Get("GridLimit"));
                result.Add(new Grid(row.Grid, row.Counts.Length, row.Calibration));
            }
            CheckSnapshot();
            return result;
        }

        internal long Checkpoints(long rows)
        {
            if (rows < 0 || rows > Count) throw new IOException(Get("Replaced"));
            if (rows == 0) return 0;
            long code = rows;
            for (int i = 0; i < Math.Min(rows, 5); i++)
            {
                var row = file.ReadRow((ulong)((rows - 1) * i / Math.Min(4, Math.Max(1, rows - 1))));
                unchecked
                {
                    code = code * 1000003 + row.EndTicks;
                    code = code * 1000003 + (long)row.DurationUs;
                    code = code * 1000003 + row.Session;
                    code = code * 1000003 + row.Sequence;
                    code = code * 1000003 + row.Grid;
                    foreach (uint value in row.Counts) code = code * 1000003 + value;
                }
            }
            return code;
        }

        Aswf.AswfReader.G64Sum overviewSum;

        internal void FinishPart() => overviewSum?.Batch?.Flush();

        Row7 Read(long index, long[] totals, float[] peaks, bool batch, int groupLimit)
        {
            batch &= Verified != null && peaks != null;
            if (next != index || iterator == null || overviewSum?.Counts != totals || overviewSum?.Peaks != peaks ||
                batch != (overviewSum?.Batch != null) || (overviewSum?.GroupLimit ?? -1) != groupLimit)
            {
                iterator?.Dispose();
                // OverviewRow consumes each spectrum before advancing. Never lend
                // this array to sums, exports, duplicate checks or public SDK callers.
                if (overviewBuffer == null) overviewBuffer = new uint[ChannelCount];
                overviewSum = totals == null ? null : new Aswf.AswfReader.G64Sum(totals, peaks, batch, groupLimit);
                iterator = file.ReadSliceCore(checked((ulong)index), file.RowCount, overviewBuffer, overviewSum).GetEnumerator();
            }
            if (!iterator.MoveNext()) throw new EndOfStreamException();
            next = index + 1;
            return iterator.Current;
        }

        const long Epoch = 621355968000000000L;
        static long Utc(long ticks) => ticks < -Epoch || ticks > DateTime.MaxValue.Ticks - Epoch ? 0 : ticks + Epoch;
        static double Sensor(byte[] data, int offset)
        {
            float value = BitConverter.ToSingle(data, offset);
            return float.IsInfinity(value) ? double.NaN : value;
        }

        internal static AswfRow Decode(Row7 value, History history = default(History))
        {
            long ticks = Utc(value.EndTicks);
            var row = new AswfRow
            {
                Session = value.Session, Sequence = value.Sequence,
                UtcTicks = ticks, HasDate = ticks > 0,
                // Utc has already validated the absolute, nonnegative ticks.
                // Divide before subtracting the epoch to floor pre-1970 values too.
                Timestamp = ticks == 0 ? 0 : ticks / TimeSpan.TicksPerSecond - Epoch / TimeSpan.TicksPerSecond,
                ExposureUs = value.DurationUs,
                Duration = (int)Math.Min(int.MaxValue, value.DurationUs / 1000000),
                Microseconds = (int)(value.DurationUs % 1000000),
                Temperature = double.NaN, Dose = double.NaN
            };
            var fields = value.Fields;
            // Keep the validated raw values with the version that defines their meaning.
            // In ASW7, ids 11-20 are opaque even if their lengths match ASW8.
            row.SourceMajor = value.SourceMajor;
            if (fields.Count != 0) row.Fields = fields;
            if (fields.TryGetValue(5, out var startField))
                row.StartUtcTicks = Utc(BitConverter.ToInt64(startField, 0));
            else if (fields.TryGetValue(7, out var realField))
            {
                ulong wallUs = BitConverter.ToUInt64(realField, 0);
                if (wallUs <= (ulong)ticks / 10) row.StartUtcTicks = ticks - (long)wallUs * 10;
            }
            if (history.Tag == 0 && fields.Count == 0) return row;
            if (history.Tag != 0)
            {
                bool imported = value.Index < history.Rows;
                if (fields.ContainsKey(history.Tag) != imported || imported &&
                    (value.Grid != 0 || value.DurationUs == 0 || value.Session != history.Session || value.Sequence != value.Index ||
                     fields[history.Tag].Length != 20 || !fields.ContainsKey(4)))
                    throw new InvalidDataException(Get("V7Metadata"));
            }
            if (fields.TryGetValue(6, out var raw) || history.Tag != 0 && fields.TryGetValue(history.Tag, out raw))
            {
                row.Dose = Sensor(raw, 12);
                row.Temperature = Sensor(raw, 16);
                float lat = BitConverter.ToSingle(raw, 4), lon = BitConverter.ToSingle(raw, 8);
                if (float.IsNaN(lat) != float.IsNaN(lon) || Math.Abs(lat) > 90 || Math.Abs(lon) > 180 ||
                    row.Dose < 0 || float.IsInfinity(BitConverter.ToSingle(raw, 12)) ||
                    float.IsInfinity(BitConverter.ToSingle(raw, 16))) row.Warning = Get("V7Sensors");
                if (row.Dose < 0) row.Dose = double.NaN;
            }
            if (fields.TryGetValue(2, out var dose)) row.Dose = Sensor(dose, 0);
            if (fields.TryGetValue(3, out var temp)) row.Temperature = Sensor(temp, 0);
            if (fields.TryGetValue(4, out var flags) || fields.TryGetValue(0x800a, out flags))
            {
                row.RowFlags = BitConverter.ToUInt16(flags, 0);
                if ((row.RowFlags & 0x40) != 0 && value.EndTicks != long.MinValue)
                    throw new InvalidDataException(AswfMessages.Get("Clock"));
                if (raw != null)
                {
                    uint seconds = BitConverter.ToUInt32(raw, 0);
                    long expected = seconds == 0 || (row.RowFlags & 0x40) != 0
                        ? long.MinValue : seconds * TimeSpan.TicksPerSecond;
                    if (value.EndTicks != expected) throw new InvalidDataException(AswfMessages.Get("Clock"));
                }
                if ((row.RowFlags & 1) != 0 || flags.Length == 10 || BitConverter.ToUInt16(flags, 2) != 0 ||
                    BitConverter.ToUInt32(flags, flags.Length - 4) != 0)
                    row.Warning = Join(row.Warning, AswfMessages.Get("Saturation"));
                if ((row.RowFlags & 0x9004) != 0) row.Warning += " " + AswfMessages.Get("Loss");
                if ((row.RowFlags & 0x8000) != 0) row.Warning += " " + AswfMessages.Get("ResetWarning");
            }
            return row;
        }

        internal bool Indexed => !live;
        // Each mask 31 worker must use the same validated chain. A standalone
        // reader without continuous protection stays on the sequential path.
        internal bool CanPartition => IsComplete && grid.Id == 0 && WriterSession == null &&
            (file.Mask == 15 || (file.Mask == 31 && Verified != null && !protection.Broken));

        internal AswfV7Reader TryOpenPartition()
        {
            // The original handle denies replacement. While a writer resumes, a new
            // reader may see the old CLOSED slot but no longer find its state trailer.
            // Only opening an extra handle is optional. Never swallow a scan failure.
            AswfV7Reader part;
            try { part = new AswfV7Reader(path, grid, bulkRead, CancellationToken.None, protection, Verified); }
            catch (Exception ex) when (ex is IOException || ex is InvalidDataException || ex is UnauthorizedAccessException)
            {
                return null;
            }
            if (part.Header == Header && part.Count >= Count) return part;
            part.Dispose();
            throw new IOException(Get("Replaced"));
        }

        internal bool Duplicate(Dictionary<ulong, ulong> ids, Row7 value)
        {
            ulong key = ((ulong)value.Session << 32) | value.Sequence;
            if (ids.TryGetValue(key, out ulong previous))
            {
                if (!file.Equivalent(file.ReadRow(previous), value))
                    throw new InvalidDataException(AswfMessages.Get("Conflict") + value.Session + ":" + value.Sequence);
                return true;
            }
            if (ids.Count >= IdentityLimit) throw new InvalidDataException(Get("IdentityLimit"));
            ids.Add(key, value.Index);
            return false;
        }

        internal uint[] OverviewRow(long index, out AswfRow row, out bool duplicate, out bool added,
            bool single = false, Dictionary<ulong, ulong> ids = null, long[] totals = null, float[] peaks = null,
            bool batch = false, int groupLimit = -1)
        {
            // Inline grids, duplicate checking and public ReadRow require the original channels.
            if (!live || grid.Id != 0 || ids != null) totals = null;
            var value = single ? file.ReadRow((ulong)index) : Read(index, totals, totals == null ? null : peaks,
                batch, totals == null ? -1 : groupLimit);
            added = !single && overviewSum != null && overviewSum.Added;
            row = Decode(value, history);
            row.HasTelemetry = file.Minor > 0 && value.Fields.ContainsKey(8);
            duplicate = ids != null && Duplicate(ids, value);
            if (duplicate || added) return null;
            if (grid.Matches(value)) return value.Counts;
            row.Warning = Get("GridSkipped");
            return null;
        }

        // RCSPG has one grid and signed 32-bit channels. Never narrow silently.
        public bool ReadRow(long index, int[] bins, out AswfRow row)
        {
            var values = OverviewRow(index, out row, out _, out _);
            if (values == null) throw new InvalidDataException(Get("GridSkipped"));
            if (row.ExposureUs / 1000000 > int.MaxValue) throw new InvalidDataException(Format("RcOverflow", index + 1));
            for (int c = 0; c < values.Length; c++) bins[c] = checked((int)values[c]);
            return true;
        }

        public AswfSlice Sum(long first, long last, CancellationToken token)
        {
            if (first < 0 || last < first || last >= Count) throw new ArgumentOutOfRangeException();
            var result = new AswfSlice { Counts = new long[ChannelCount] };
            var warnings = new HashSet<string>();
            var ids = live ? null : new Dictionary<ulong, ulong>();
            bool full = first == 0 && last == Count - 1;
            var liveIds = live && !full ? new Aswf.LiveIdentities() : null;
            ulong us = 0;
            uint session = 0, sequence = 0;
            bool prior = false;
            // Only primary live rows can be folded before selection. Indexed
            // files must resolve duplicates against the original counts first.
            // Full reads still validate block state, identities and sensor units.
            var direct = live && grid.Id == 0 ? new Aswf.AswfReader.G64Sum(result.Counts) : null;
            var buffer = live && first != last ? new uint[ChannelCount] : null;
            var rows = !live ? (full ? file.ReadAll() : file.ReadSlice((ulong)first, (ulong)last + 1)) :
                full ? file.VerifyLive(new Aswf.LiveIdentities(), new Aswf.SensorUnits(), 0, buffer, direct) :
                file.ReadSliceCore((ulong)first, (ulong)last + 1, buffer, direct);
            foreach (var value in rows)
            {
                token.ThrowIfCancellationRequested();
                liveIds?.Add(value, segment);
                var row = Decode(value, history);
            row.HasTelemetry = file.Minor > 0 && value.Fields.ContainsKey(8);
                if (ids != null && Duplicate(ids, value))
                {
                    warnings.Add(Get("V7Duplicate"));
                    continue;
                }
                if (warnings.Count < 16 && prior && session == row.Session && row.Sequence != unchecked(sequence + 1))
                    warnings.Add(AswfMessages.Get("Gap") + (value.Index + 1));
                if (segment && ((prior && (session != row.Session || row.Sequence != unchecked(sequence + 1))) ||
                    (value.Index > 0 && (row.RowFlags & 0xB0) != 0)))
                    throw new InvalidDataException(AswfMessages.Get("Junction"));
                prior = true;
                session = row.Session;
                sequence = row.Sequence;
                bool added = direct != null && direct.Added;
                if (!added && !grid.Matches(value)) { warnings.Add(Get("GridSkipped")); continue; }
                if (row.Warning != null) warnings.Add(row.Warning);
                if (row.HasDate && value.Fields.TryGetValue(5, out var from) &&
                    BitConverter.ToInt64(from, 0) > value.EndTicks) warnings.Add(AswfMessages.Get("Clock"));
                if (value.DurationUs == 0)
                {
                    if ((row.RowFlags & 8) == 0) warnings.Add(Get("ZeroExcluded"));
                    continue;
                }
                us = checked(us + value.DurationUs);
                if (!added)
                    for (int c = 0; c < ChannelCount; c++)
                        result.Counts[c] = checked(result.Counts[c] + value.Counts[c]);
                result.Rows++;
                if (result.Rows == 1)
                {
                    long start = 0;
                    if (value.Fields.TryGetValue(5, out var begin)) start = Utc(BitConverter.ToInt64(begin, 0));
                    else if (row.HasDate)
                    {
                        ulong duration = value.Fields.TryGetValue(7, out var real) ? BitConverter.ToUInt64(real, 0) : value.DurationUs;
                        if (duration <= (ulong)row.UtcTicks / 10)
                        {
                            start = row.UtcTicks - (long)duration * 10;
                            result.EstimatedStart = true;
                        }
                    }
                    if (row.HasDate && start > row.UtcTicks) warnings.Add(AswfMessages.Get("Clock"));
                    else if (start > 0) result.Start = new DateTime(start, DateTimeKind.Utc).ToLocalTime();
                }
                result.End = row.HasDate ? new DateTime(row.UtcTicks, DateTimeKind.Utc).ToLocalTime() : DateTime.MinValue;
            }
            if (result.Rows == 0) throw new InvalidDataException(warnings.Contains(Get("GridSkipped")) ?
                Get("GridSkipped") : AswfMessages.Get("NoTime"));
            if (result.End != DateTime.MinValue && result.End < result.Start)
            {
                result.Start = DateTime.MinValue;
                warnings.Add(AswfMessages.Get("Clock"));
            }
            result.Seconds = us / 1000000.0;
            result.Total = result.Counts.Sum();
            result.Warning = result.RowWarnings = string.Join(" ", warnings.Take(16));
            return result;
        }

        public void Dispose()
        {
            iterator?.Dispose();
            file.Dispose();
        }
    }
}
