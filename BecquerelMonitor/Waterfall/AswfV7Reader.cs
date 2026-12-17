using System;
using System.Collections.Generic;
using System.IO;
using System.Globalization;
using System.Linq;
using System.Threading;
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
        public string FormatName => Format("AswfName", 7);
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
        internal bool HasSensors { get; }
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

        internal static bool IsV7(string path)
        {
            using (var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                return stream.ReadByte() == 'A' && stream.ReadByte() == 'S' &&
                    stream.ReadByte() == 'W' && stream.ReadByte() == '7';
        }

        internal AswfV7Reader(string path) : this(path, null) { }

        internal AswfV7Reader(string path, Grid selection) : this(path, selection, false) { }

        internal AswfV7Reader(string path, Grid selection, bool bulkRead)
        {
            this.path = path;
            this.bulkRead = bulkRead;
            session = WaterfallRecording.WriterSession(path);
            // The first complete overview reads adjacent spectra. Keep small
            // buffers for preview, random access, live recording and cache hits.
            var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite,
                bulkRead ? 32768 : 4096);
            try
            {
                stream.Position = 16;
                int flags = stream.ReadByte();
                live = flags >= 0 && (flags & 2) != 0;
                stream.Position = 0;
                file = new Aswf.AswfReader(stream, live);
                Header = file.HeaderChecksum;
                var meta = file.Metadata;
                Warning = ValidateMetadata(file, meta, out history);
                segment = (string)meta["kind"] == "segment";
                Serial = meta.TryGetValue("serial", out var serial) ? (string)serial : null;
                var details = meta.TryGetValue("original", out var original) ? original as IDictionary<string, object> : null;
                bool own = details != null && details.TryGetValue("becqmoni_recording", out var marker) && true.Equals(marker);
                HasSensors = !own;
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

        Row7 Read(long index, long[] totals, float[] peaks)
        {
            if (next != index || iterator == null || overviewSum?.Counts != totals || overviewSum?.Peaks != peaks)
            {
                iterator?.Dispose();
                // OverviewRow consumes each spectrum before advancing. Never lend
                // this array to sums, exports, duplicate checks or public SDK callers.
                if (overviewBuffer == null) overviewBuffer = new uint[ChannelCount];
                overviewSum = totals == null ? null : new Aswf.AswfReader.G64Sum(totals, peaks);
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
        internal bool CanPartition => file.Mask == 15 && IsComplete && grid.Id == 0 && WriterSession == null;

        internal AswfV7Reader TryOpenPartition()
        {
            // The original handle denies replacement. While a writer resumes, a new
            // reader may see the old CLOSED slot but no longer find its state trailer.
            // Only opening an extra handle is optional. Never swallow a scan failure.
            AswfV7Reader part;
            try { part = new AswfV7Reader(path, grid, bulkRead); }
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
            bool single = false, Dictionary<ulong, ulong> ids = null, long[] totals = null, float[] peaks = null)
        {
            // Inline grids, duplicate checking and public ReadRow require the original channels.
            if (!live || grid.Id != 0 || ids != null) totals = null;
            var value = single ? file.ReadRow((ulong)index) : Read(index, totals, totals == null ? null : peaks);
            added = !single && overviewSum != null && overviewSum.Added;
            row = Decode(value, history);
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
            var rows = full ? file.ReadAll() : file.ReadSlice((ulong)first, (ulong)last + 1);
            foreach (var value in rows)
            {
                token.ThrowIfCancellationRequested();
                liveIds?.Add(value, segment);
                var row = Decode(value, history);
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
                if (!grid.Matches(value)) { warnings.Add(Get("GridSkipped")); continue; }
                if (row.Warning != null) warnings.Add(row.Warning);
                if (row.HasDate && value.Fields.TryGetValue(5, out var from) &&
                    BitConverter.ToInt64(from, 0) > value.EndTicks) warnings.Add(AswfMessages.Get("Clock"));
                if (value.DurationUs == 0)
                {
                    if ((row.RowFlags & 8) == 0) warnings.Add(Get("ZeroExcluded"));
                    continue;
                }
                us = checked(us + value.DurationUs);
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
