using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;

namespace BecquerelMonitor
{
    internal struct AswfRow
    {
        public long Timestamp;
        public long UtcTicks; // Preserve sub-second RCSPG timestamps when exporting again.
        public int Duration;
        public int Microseconds; // Signed correction to whole seconds for BecqMoni v6 or imported fractional intervals.
        public long LiveUs => Duration * 1000000L + Microseconds;
        public ulong ExposureUs; // v7 spans the full unsigned microsecond range.
        public double LiveSeconds => ExposureUs != 0 ? ExposureUs / 1000000.0 : LiveUs / 1000000.0;
        public uint Session, Sequence;
        public double Temperature, Dose;
        public string Warning;
        public ushort RowFlags;
        public bool HasDate;
    }

    internal sealed class AswfSlice
    {
        public long[] Counts;
        public double Seconds;
        public long Total, Rows;
        public string Warning;
        public DateTime Start, End;
        public bool EstimatedStart;
        internal string RowWarnings;
        internal long SourceSize;
        internal object WriterSession;
    }

    /// <summary>Random-access, read-only reader for supported uncompressed ASWF layouts.</summary>
    internal sealed partial class AswfReader : IDisposable
    {
        const int Channels = 8192, RowBytes = 16426, CoveredBytes = 16422;
        const int MaxHeaderBytes = 16 * 1024 * 1024;
        static readonly UTF8Encoding StrictUtf8 = new UTF8Encoding(false, true);
        static readonly uint[] CrcTable = CreateCrcTable();
        readonly FileStream stream;
        readonly object streamLock = new object();
        readonly byte[] rowBuffer = new byte[RowBytes];
        readonly byte[] baselineBuffer;
        readonly long fileLength;
        readonly long dataOffset;
        readonly uint session;
        readonly bool hasSession;
        readonly uint firstSequence;
        readonly bool hasFirstSequence;
        bool disposed;

        public string Path { get; private set; }
        public int Version { get; private set; }
        bool recorded;
        public bool HasDose { get { return !recorded && (Version >= 4 || Version == 3 && RowStride >= 16402); } }
        public bool HasTemperature { get { return !recorded && (Version == 6 || Version == 5 && RowStride >= 16410); } }
        public long Count { get; private set; }
        public string Warning { get; private set; }
        public string Kind { get; private set; }
        public double[] Calibration { get; private set; }
        public string Serial { get; private set; }
        public long Offset { get { return dataOffset; } }
        internal long Length => fileLength;
        internal int RowStride { get; private set; }

        // Verify a previously observed prefix without trusting the stored row CRCs.
        // Statistics and export always read the selected rows independently of the cache.
        internal long Checkpoints(long rows)
        {
            if (rows < 0 || rows > Count) throw new ArgumentOutOfRangeException(nameof(rows));
            if (rows == 0) return 0;
            long code = rows;
            lock (streamLock)
            {
                for (int i = 0; i < 5; i++)
                {
                    long pos = (rows - 1) * i / 4;
                    ReadAt(checked(dataOffset + pos * RowStride), rowBuffer, 0, RowStride);
                    int covered = Version == 6 ? CoveredBytes : Version >= 4 ? RowStride - 4 : RowStride;
                    code = unchecked(code * 1000003 + Crc(rowBuffer, 0, covered));
                    code = unchecked(code * 1000003 + (Version >= 4 ? U32(rowBuffer, covered) : 0));
                }
            }
            return code;
        }
        public long HdrCrc { get; private set; }
        public bool HasBaseline { get { return baselineBuffer != null; } }
        public uint BaselineCrc { get; private set; }
        bool invalidBaseline;
        public bool TrailerValid { get; private set; }
        // Only a finalized, sequential export produced by our own writer can be extended.
        internal byte[] RecordingTrailer { get; private set; }
        public int IntervalSeconds { get; private set; }

        public AswfReader(string path) : this(path, null, CancellationToken.None) { }

        internal AswfReader(string path, TimeIndex previous, CancellationToken token)
        {
            if (string.IsNullOrWhiteSpace(path)) throw new ArgumentNullException("path");
            Path = System.IO.Path.GetFullPath(path);
            stream = new FileStream(Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 65536, FileOptions.None);
            try
            {
                fileLength = stream.Length;
                if (fileLength < 8) throw Invalid(AswfMessages.Get("ShortHeader"));
                byte[] prefix = new byte[8]; ReadAt(0, prefix, 0, prefix.Length);
                if (prefix[0] != (byte)'A' || prefix[1] != (byte)'S' || prefix[2] != (byte)'W' || prefix[3] != (byte)'F') throw Invalid(AswfMessages.Get("BadSignature"));
                uint hlen = U32(prefix, 4);
                if (hlen == 0 || hlen > MaxHeaderBytes || 8L + hlen > fileLength) throw Invalid(AswfMessages.Get("BadLength"));
                byte[] header = new byte[(int)hlen]; ReadAt(8, header, 0, header.Length);
                int objectLength = FindJsonObjectLength(header);
                string json = StrictUtf8.GetString(header, 0, objectLength);
                // The reserved area after the first object is not part of the JSON or its CRC.
                object parsed = AtomSpectraJson.Parse(json);
                Dictionary<string, object> h = parsed as Dictionary<string, object>;
                if (h == null) throw Invalid(AswfMessages.Get("BadObject"));
                Version = CheckedInt(h, "version", -1);
                if (Version == 6) ValidateHeader(h, prefix, header, objectLength);
                else ValidateLegacyHeader(h);

                if (Version != 6)
                {
                    Serial = StringValue(h, "serial");
                    Calibration = ParseCalibration(h);
                    IntervalSeconds = CheckedInt(h, "interval_sec", 0);
                    if (IntervalSeconds <= 0) throw Invalid(AswfMessages.Get("LegacyInterval"));
                    Kind = "legacy";
                    HdrCrc = Crc(header, 0, objectLength);
                    long legacyPosition = checked(8L + hlen);
                    object oldBaseline;
                    if (h.TryGetValue("baseline", out oldBaseline))
                    {
                        Dictionary<string, object> b = oldBaseline as Dictionary<string, object>;
                        int baselineChannels = b == null ? 0 : CheckedInt(b, "channels", CheckedInt(b, "count", 0));
                        if (b == null || StringValue(b, "dtype") != "uint32" || baselineChannels != Channels ||
                            (b.ContainsKey("byte_order") && StringValue(b, "byte_order") != "little") ||
                            (b.ContainsKey("offset") && CheckedInt(b, "offset", -1) != legacyPosition))
                            throw Invalid(AswfMessages.Get("BaselineFormat"));
                        baselineBuffer = new byte[Channels * 4];
                        if (legacyPosition + baselineBuffer.Length > fileLength) throw Invalid(AswfMessages.Get("ShortBaseline"));
                        ReadAt(legacyPosition, baselineBuffer, 0, baselineBuffer.Length);
                        BaselineCrc = Crc(baselineBuffer, 0, baselineBuffer.Length);
                        legacyPosition += baselineBuffer.Length;
                    }
                    dataOffset = legacyPosition;
                    if (fileLength < dataOffset) throw Invalid(AswfMessages.Get("BadOffset"));
                    long legacyRemainder = (fileLength - dataOffset) % RowStride;
                    Count = (fileLength - dataOffset) / RowStride;
                    if (Count == 0) throw Invalid(AswfMessages.Get("LegacyNoRows"));
                    if (legacyRemainder != 0) AppendWarning(AswfMessages.Get("Tail") + legacyRemainder.ToString(CultureInfo.InvariantCulture) + AswfMessages.Get("Bytes"));
                    if (Version < 4) AppendWarning(AswfMessages.Get("LegacyNoCRC"));
                    InitializeLegacyTimeIndex(previous, token);
                    return;
                }

                object kind; if (!h.TryGetValue("kind", out kind) || !(kind is string)) throw Invalid(AswfMessages.Get("MissingKind"));
                Kind = (string)kind;
                recorded = Kind == "export" && BoolValue(h, "becqmoni_recording", false);
                if (recorded)
                {
                    ChannelCount = CheckedInt(h, "becqmoni_channels", Channels);
                    if (ChannelCount < 2 || ChannelCount > Channels) throw Invalid(AswfMessages.Get("Layout"));
                }
                if (Kind != "segment" && Kind != "export" && Kind != "stitched") throw Invalid(AswfMessages.Get("UnknownKind") + Kind);
                Serial = StringValue(h, "serial");
                Calibration = ParseCalibration(h);
                IntervalSeconds = CheckedInt(h, "interval_sec", 0);
                hasSession = TryUInt(h, "rec_session", out session);
                hasFirstSequence = TryUInt(h, "row_seq_first", out firstSequence);
                HdrCrc = UIntValue(h, "hdr_crc32", 0);
                long p = checked(8L + hlen);
                object baseline;
                if (h.TryGetValue("baseline", out baseline))
                {
                    Dictionary<string, object> b = baseline as Dictionary<string, object>;
                    if (b == null || StringValue(b, "dtype") != "uint32" || CheckedInt(b, "channels", 0) != Channels || StringValue(b, "byte_order") != "little") throw Invalid(AswfMessages.Get("BaselineFormat"));
                    baselineBuffer = new byte[Channels * 4];
                    if (p + baselineBuffer.Length > fileLength) throw Invalid(AswfMessages.Get("ShortBaseline"));
                    ReadAt(p, baselineBuffer, 0, baselineBuffer.Length);
                    BaselineCrc = Crc(baselineBuffer, 0, baselineBuffer.Length);
                    invalidBaseline = (Kind == "segment" || h.ContainsKey("baseline_crc32")) &&
                        (!TryUInt(h, "baseline_crc32", out uint expected) || expected != BaselineCrc);
                    if (invalidBaseline) AppendWarning(AswfMessages.Get("BaselineCRC"));
                    p += baselineBuffer.Length;
                }
                else if (Kind == "segment") throw Invalid(AswfMessages.Get("MissingBaseline"));
                dataOffset = p;
                RowStride = RowBytes;
                if (fileLength < dataOffset) throw Invalid(AswfMessages.Get("BadOffset"));
                long bytes = fileLength - dataOffset;
                Count = bytes / RowBytes;
                long remainder = bytes % RowBytes;
                if (remainder != 0 && remainder != 64) AppendWarning(AswfMessages.Get("Tail") + remainder.ToString(CultureInfo.InvariantCulture) + AswfMessages.Get("Bytes"));
                if (remainder == 64 && Kind == "stitched") AppendWarning(AswfMessages.Get("StitchedTail"));
                if (remainder == 64 && Kind != "stitched") TrailerValid = ValidateTrailer(dataOffset + Count * RowBytes, h, Count);
                if (Kind == "segment" && Count > 64) AppendWarning(AswfMessages.Get("TooLong"));
                if ((Kind == "segment" || Kind == "export") && !TrailerValid &&
                    !(recorded && remainder == 0 && WaterfallRecording.IsWriting(Path)))
                    AppendWarning(AswfMessages.Get("Trailer"));
                if (Kind == "stitched" && !File.Exists(System.IO.Path.ChangeExtension(Path, null) + ".segments.jsonl"))
                    AppendWarning(AswfMessages.Get("NoJournal"));
            }
            catch
            {
                stream.Dispose();
                throw;
            }
        }

        public bool Read(long index, ushort[] bins, out AswfRow row)
        {
            ThrowIfDisposed();
            if (bins == null || bins.Length < Channels) throw new ArgumentException(AswfMessages.Get("Buffer"), "bins");
            if (index < 0 || index >= Count) throw new ArgumentOutOfRangeException("index");
            lock (streamLock)
            {
                if (Version != 6)
                {
                    long elapsed = LegacyElapsedSeconds(index);
                    ReadAt(checked(dataOffset + checked(index * RowStride)), rowBuffer, 0, RowStride);
                    return ReadLegacy(index, bins, elapsed, out row);
                }
                ReadAt(checked(dataOffset + checked(index * RowStride)), rowBuffer, 0, RowStride);
                if (Crc(rowBuffer, 0, CoveredBytes) != U32(rowBuffer, 16422)) { row = default(AswfRow); return false; }
                for (int i = 0, p = 0; i < Channels; i++, p += 2) bins[i] = U16(rowBuffer, p);
                // Never hide real counts behind a forged or corrupt padding declaration.
                for (int i = ChannelCount; i < Channels; i++)
                    if (bins[i] != 0) throw Invalid(AswfMessages.Get("Layout"));
                row.ExposureUs = 0;
                row.Microseconds = 0;
                row.UtcTicks = 0;
                row.Timestamp = U32(rowBuffer, 16386);
                row.Duration = U16(rowBuffer, 16384);
                if (recorded && U32(rowBuffer, 16390) == AswfWriter.ExposureTag)
                {
                    long correction = (long)U32(rowBuffer, 16394) - AswfWriter.ExposureBase;
                    if (correction < -1000000 || correction > 1000000 ||
                        row.Duration == 0 || row.Duration * 1000000L + correction <= 0)
                        throw Invalid(AswfMessages.Get("Duration"));
                    row.Microseconds = (int)correction;
                }
                row.Session = U32(rowBuffer, 16406);
                row.Sequence = U32(rowBuffer, 16410);
                row.RowFlags = U16(rowBuffer, 16414);
                row.Dose = F32(rowBuffer, 16398);
                row.Temperature = F32(rowBuffer, 16402);
                row.HasDate = (row.RowFlags & (1 << 6)) == 0 && row.Timestamp != 0;
                row.Warning = null;
                if (hasSession && row.Session != session) row.Warning = AswfMessages.Get("Session");
                if (row.HasDate && row.Timestamp < 1700000000L) row.Warning = Join(row.Warning, AswfMessages.Get("EarlyTime"));
                if (!row.HasDate && (row.RowFlags & (1 << 6)) == 0) row.Warning = Join(row.Warning, AswfMessages.Get("Clock"));
                if (row.Duration == 0 && (row.RowFlags & (1 << 3)) == 0) row.Warning = Join(row.Warning, AswfMessages.Get("Duration"));
                if (U16(rowBuffer, 16416) != 0 || (row.RowFlags & 1) != 0) row.Warning = Join(row.Warning, AswfMessages.Get("Saturation"));
                if ((row.RowFlags & 0x8000) != 0) row.Warning = Join(row.Warning, AswfMessages.Get("Reset"));
                if ((row.RowFlags & 0x1004) != 0) row.Warning = Join(row.Warning, AswfMessages.Get("Loss"));
                if (Kind == "segment" && hasFirstSequence && row.Sequence != unchecked(firstSequence + (uint)index)) row.Warning = Join(row.Warning, AswfMessages.Get("Sequence"));
                return true;
            }
        }

        public AswfSlice Sum(long first, long last, CancellationToken token)
        {
            ThrowIfDisposed();
            if (first < 0 || last < first || last >= Count) throw new ArgumentOutOfRangeException("first/last");
            using (var index = new AswfIndex(token))
                return SumRows(first, last, token, index, false);
        }

        AswfSlice SumRows(long first, long last, CancellationToken token, AswfIndex index, bool unordered)
        {
            long liveUs = 0;
            var result = new AswfSlice { Counts = new long[ChannelCount], Start = DateTime.MinValue, End = DateTime.MinValue };
            var bins = new ushort[Channels];
            var warnings = new StringBuilder();
            if (Kind == "stitched")
            {
                string journalWarning = ValidateSegmentsJournal(first, last, token);
                if (!string.IsNullOrEmpty(journalWarning)) warnings.Append(journalWarning);
            }
            var sessions = new HashSet<uint>();
            uint previousSequence = 0, previousSession = 0;
            bool havePrevious = false;
            for (long i = first; i <= last; i++)
            {
                token.ThrowIfCancellationRequested();
                AswfRow row;
                if (!Read(i, bins, out row)) { if (warnings.Length < 8192) warnings.Append(AswfMessages.Get("Row")).Append(i + 1).Append(AswfMessages.Get("CRC")); continue; }
                if (row.Warning != null && warnings.Length < 8192) warnings.Append(AswfMessages.Get("Row")).Append(i + 1).Append(": ").Append(row.Warning).Append("; ");
                if (hasSession && row.Session != session) throw Invalid(AswfMessages.Get("SessionMismatch"));
                if (Kind == "segment" && hasFirstSequence && row.Sequence != unchecked(firstSequence + (uint)i)) throw Invalid(AswfMessages.Get("BrokenSequence"));
                // Monotonic recordings need no per-row index. Restart once with exact
                // disk-backed duplicate detection for a session return, wrap or backwards step.
                if (!unordered && havePrevious &&
                    (row.Session == previousSession ? row.Sequence <= previousSequence :
                        sessions.Contains(row.Session) || sessions.Count >= 32768))
                    return SumRows(first, last, token, index, true);
                if (unordered)
                {
                    ulong key = ((ulong)row.Session << 32) | row.Sequence;
                    long duplicateOffset;
                    if (index.TryGetValue(key, out duplicateOffset))
                    {
                        byte[] previous = new byte[CoveredBytes]; ReadAt(duplicateOffset, previous, 0, previous.Length);
                        if (!SameExceptFlags(rowBuffer, previous)) throw Invalid(AswfMessages.Get("Conflict") + row.Session + ":" + row.Sequence);
                        if (warnings.Length < 8192) warnings.Append(AswfMessages.Get("Duplicate")).Append(row.Session).Append(':').Append(row.Sequence).Append(AswfMessages.Get("Once"));
                        continue;
                    }
                    index.Put(key, checked(dataOffset + i * RowBytes));
                }
                if (havePrevious && row.Session == previousSession && row.Sequence != unchecked(previousSequence + 1) && warnings.Length < 8192) warnings.Append(AswfMessages.Get("Gap")).Append(i + 1).Append("; ");
                if (Kind == "segment" && i > 0 && (row.RowFlags & ((1 << 4) | (1 << 5) | (1 << 7))) != 0) throw Invalid(AswfMessages.Get("Junction"));
                // Identity belongs to every CRC-valid row, even when its live time is unusable.
                previousSequence = row.Sequence;
                previousSession = row.Session;
                havePrevious = true;
                if (!unordered) sessions.Add(row.Session);
                if (row.Duration <= 0)
                {
                    if (warnings.Length < 8192) warnings.Append(AswfMessages.Get("Row")).Append(i + 1).Append(AswfMessages.Get("Excluded"));
                    continue;
                }
                for (int c = 0; c < ChannelCount; c++) result.Counts[c] = checked(result.Counts[c] + bins[c]);
                result.Rows++;
                liveUs = checked(liveUs + row.LiveUs);
                if (result.Rows == 1 && row.HasDate)
                    result.Start = UnixLocal(row.Timestamp).AddTicks(-row.LiveUs * 10);
                result.End = row.HasDate ? UnixLocal(row.Timestamp) : DateTime.MinValue;
                if ((row.RowFlags & 0x9004) != 0 && warnings.Length < 8192) warnings.Append(AswfMessages.Get("Resync"));
                if ((row.RowFlags & (1 << 12)) != 0 && warnings.Length < 8192) warnings.Append(AswfMessages.Get("LostTail"));
                if ((row.RowFlags & 0x8000) != 0 && warnings.Length < 8192) warnings.Append(AswfMessages.Get("ResetWarning"));

            }
            result.Seconds = liveUs / 1000000.0;
            result.Total = 0;
            for (int c = 0; c < ChannelCount; c++) result.Total = checked(result.Total + result.Counts[c]);
            if (result.Rows == 0) throw Invalid(AswfMessages.Get("NoRows"));
            if (result.Seconds <= 0) throw Invalid(AswfMessages.Get("NoTime"));
            if (result.Start != DateTime.MinValue && result.End < result.Start) result.Start = DateTime.MinValue;
            result.RowWarnings = warnings.ToString();
            result.Warning = Join(Warning, result.RowWarnings);
            return result;
        }

        void ValidateHeader(Dictionary<string, object> h, byte[] prefix, byte[] header, int objectLength)
        {
            if (StringValue(h, "format") != "atomspectra-waterfall" || CheckedInt(h, "version", -1) != 6) throw Invalid(AswfMessages.Get("Version"));
            if (CheckedInt(h, "channels", -1) != Channels || StringValue(h, "dtype") != "uint16" || StringValue(h, "byte_order") != "little" || CheckedInt(h, "row_stride", -1) != RowBytes || BoolValue(h, "compressed", true)) throw Invalid(AswfMessages.Get("Layout"));
            List<object> fields = AtomSpectraJson.GetArray(h, "row_fields");
            if (fields == null || fields.Count != 13) throw Invalid(AswfMessages.Get("Fields"));
            string[] names = { "spectrum", "duration", "timestamp", "latitude", "longitude", "dose_rate", "temperature", "rec_session", "row_seq", "row_flags", "sat_ch", "sat_lost", "crc32" };
            int[] offsets = { 0, 16384, 16386, 16390, 16394, 16398, 16402, 16406, 16410, 16414, 16416, 16418, 16422 };
            string[] types = { "uint16", "uint16", "uint32", "float32", "float32", "float32", "float32", "uint32", "uint32", "uint16", "uint16", "uint32", "uint32" };
            for (int i = 0; i < fields.Count; i++)
            {
                Dictionary<string, object> f = fields[i] as Dictionary<string, object>;
                if (f == null || StringValue(f, "name") != names[i] || StringValue(f, "dtype") != types[i] || CheckedInt(f, "offset", -1) != offsets[i]) throw Invalid(AswfMessages.Get("Field"));
            }
            if (CheckedInt((Dictionary<string, object>)fields[0], "channels", 0) != Channels ||
                CheckedInt((Dictionary<string, object>)fields[12], "covers", 0) != CoveredBytes ||
                StringValue((Dictionary<string, object>)fields[12], "algo") != "crc32")
                throw Invalid(AswfMessages.Get("ChannelCRC"));
            string crcMarker = ",\"hdr_crc32\":";
            int pos = LastIndexOf(header, objectLength, Encoding.ASCII.GetBytes(crcMarker));
            object crcObj;
            if (pos >= 0)
            {
                if (!h.TryGetValue("hdr_crc32", out crcObj)) throw Invalid(AswfMessages.Get("MissingCRC"));
                uint expected;
                if (!TryUInt(h, "hdr_crc32", out expected) ||
                    Encoding.ASCII.GetString(header, pos + crcMarker.Length, objectLength - pos - crcMarker.Length - 1).Trim()
                        != expected.ToString(CultureInfo.InvariantCulture))
                    throw Invalid(AswfMessages.Get("FinalCRC"));
                byte[] all = new byte[8 + pos]; Buffer.BlockCopy(prefix, 0, all, 0, 8); Buffer.BlockCopy(header, 0, all, 8, pos);
                if (Crc(all, 0, all.Length) != expected) throw Invalid(AswfMessages.Get("HeaderCRC"));
            }
            else if (h.ContainsKey("hdr_crc32") || h.ContainsKey("row_fields")) throw Invalid(AswfMessages.Get("Marker"));
        }

        bool RecordingLayout => recorded && !HasBaseline && dataOffset == 4104 && hasSession && session != 0 &&
            IntervalSeconds >= 1 && IntervalSeconds <= ushort.MaxValue && Count > 0 && Count < uint.MaxValue;

        // Row durations only. A one-byte buffer keeps the spectra between them unread.
        internal long SumRowUs(long first, CancellationToken token)
        {
            long total = 0;
            var field = new byte[2];
            using (var file = new FileStream(Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1))
                for (long i = first; i < Count; i++)
                {
                    token.ThrowIfCancellationRequested();
                    file.Position = checked(dataOffset + i * RowStride + 16384);
                    if (file.Read(field, 0, 2) != 2) throw Invalid(WaterfallText.Get("RecordIncomplete"));
                    total += U16(field, 0);
                }
            return checked(total * 1000000);
        }

        // A live writer intentionally leaves the trailer off until Stop. Also check
        // sharing across processes, then acquire the same guard again after the dialog.
        internal bool CanOfferRecovery()
        {
            if (!RecordingLayout || TrailerValid || WaterfallRecording.IsWriting(Path)) return false;
            try
            {
                using (var guard = File.Open(Path, FileMode.Open, FileAccess.Read, FileShare.Read))
                    return guard.Length == fileLength;
            }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
        }

        // Copy the original bytes, including calibration, padding and saturation
        // metadata. Never skip a bad full row or renumber the rows after a gap.
        internal void CopyForRecovery(Stream output, CancellationToken token)
        {
            if (!RecordingLayout || TrailerValid) throw Invalid(WaterfallText.Get("RecordIncomplete"));
            CheckRecordingRows(output, token, true);
        }

        // A valid trailer authenticates only the boundary rows. Check the entire
        // sequence under the caller's file lock before saving or resuming it.
        internal void CheckCompletedRecording(Stream copy, CancellationToken token)
        {
            if (RecordingTrailer == null) throw Invalid(WaterfallText.Get("RecordIncomplete"));
            CheckRecordingRows(copy, token, false);
        }

        void CheckRecordingRows(Stream output, CancellationToken token, bool recover)
        {
            var bins = new ushort[Channels];
            uint saturatedRows = 0, saturatedCounts = 0;
            long end = 0;
            lock (streamLock)
            {
                if (output != null)
                {
                    ReadAt(0, rowBuffer, 0, (int)dataOffset);
                    output.Write(rowBuffer, 0, (int)dataOffset);
                }
                for (long i = 0; i < Count; i++)
                {
                    token.ThrowIfCancellationRequested();
                    if (!Read(i, bins, out var row) || row.Session != session || row.Sequence != i ||
                        row.Duration == 0 || (row.RowFlags & ~0x41) != 0)
                        throw Invalid(WaterfallText.Format("RecoverBadRow", i + 1));
                    ushort clipped = U16(rowBuffer, 16416);
                    uint lost = U32(rowBuffer, 16418);
                    if (clipped > ChannelCount || (clipped > 0) != ((row.RowFlags & 1) != 0) ||
                        (clipped == 0) != (lost == 0) || lost < clipped)
                        throw Invalid(WaterfallText.Format("RecoverBadRow", i + 1));
                    if (clipped != 0)
                    {
                        saturatedRows++;
                        saturatedCounts = (uint)Math.Min(uint.MaxValue, (long)saturatedCounts + lost);
                    }
                    end = row.HasDate ? row.Timestamp : 0;
                    output?.Write(rowBuffer, 0, RowBytes);
                }
            }
            byte[] trailer = recover
                ? AswfWriter.BuildTrailer(Count, session, (uint)HdrCrc, saturatedRows, saturatedCounts, end)
                : RecordingTrailer;
            if (U32(trailer, 36) != saturatedRows || U32(trailer, 40) != saturatedCounts)
                throw Invalid(WaterfallText.Get("RecordIncomplete"));
            output?.Write(trailer, 0, trailer.Length);
        }

        bool ValidateTrailer(long offset, Dictionary<string, object> h, long rows)
        {
            byte[] t = new byte[64]; ReadAt(offset, t, 0, 64);
            if (t[0] != 'A' || t[1] != 'S' || t[2] != 'W' || t[3] != 'T' || U16(t, 4) != 1 || U16(t, 6) != 64 || Crc(t, 0, 60) != U32(t, 60)) return false;
            if (U32(t, 8) != rows || U32(t, 24) != (hasSession ? session : 0) || U32(t, 28) != HdrCrc) return false;
            uint seg = UIntValue(h, "seg_seq", 0);
            if (U32(t, 20) != seg || (Kind == "export" && seg != 0)) return false;
            if (rows > 0)
            {
                byte[] last = new byte[RowBytes]; ReadAt(checked(dataOffset + (rows - 1) * RowBytes), last, 0, RowBytes);
                if (Crc(last, 0, CoveredBytes) != U32(last, 16422) || U32(t, 16) != U32(last, 16410)) return false;
                byte[] first = new byte[RowBytes]; ReadAt(dataOffset, first, 0, RowBytes);
                if (Crc(first, 0, CoveredBytes) != U32(first, 16422) || U32(t, 12) != U32(first, 16410)) return false;
                if (RecordingLayout && U32(first, 16406) == session && U32(last, 16406) == session &&
                    U32(t, 12) == 0 && U32(t, 16) == rows - 1 && U32(t, 44) == 0)
                    RecordingTrailer = t;
            }
            return true;
        }

        string ValidateSegmentsJournal(long first, long last, CancellationToken token)
        {
            string journal = System.IO.Path.ChangeExtension(Path, null) + ".segments.jsonl";
            if (!File.Exists(journal)) return null;
            try
            {
                using (var confirmationUpdates = new AswfIndex(token))
                {
                    using (var updatesReader = new StreamReader(new FileStream(journal, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete), Encoding.UTF8, true, 65536))
                    {
                        string updateLine;
                        while ((updateLine = updatesReader.ReadLine()) != null)
                        {
                            token.ThrowIfCancellationRequested();
                            if (updateLine.Length == 0 || updateLine.Length > 1024 * 1024) continue;
                            Dictionary<string, object> update = AtomSpectraJson.Parse(updateLine) as Dictionary<string, object>;
                            if (update == null || StringValue(update, "kind") != "confirm_update") continue;
                            uint seq;
                            if (TryUInt(update, "seg_seq", out seq)) confirmationUpdates.Put(seq, BoolValue(update, "confirmed", false) ? 1 : 0);
                        }
                    }
                    long expected = 0; int lines = 0;
                    var issues = new StringBuilder();
                    using (var reader = new StreamReader(new FileStream(journal, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete), Encoding.UTF8, true, 65536))
                    {
                        string line;
                        while ((line = reader.ReadLine()) != null)
                        {
                            token.ThrowIfCancellationRequested();
                            if (line.Length == 0) continue;
                            if (line.Length > 1024 * 1024) throw Invalid(AswfMessages.Get("JournalLine"));
                            Dictionary<string, object> item = AtomSpectraJson.Parse(line) as Dictionary<string, object>;
                            if (item == null) throw Invalid(AswfMessages.Get("JournalRecord"));
                            if (StringValue(item, "kind") == "confirm_update") continue;
                            long segmentStart = LongValue(item, "file_row_index", -1), rows = LongValue(item, "rows", -1);
                            long end = checked(segmentStart + rows);
                            if (segmentStart != expected || rows < 0 || end > Count) throw Invalid(AswfMessages.Get("Bounds"));
                            if (segmentStart <= last && end > first)
                            {
                                Dictionary<string, object> sourceHeader = item.ContainsKey("hdr") ? item["hdr"] as Dictionary<string, object> : null;
                                if (sourceHeader == null) AppendJournalIssue(issues, AswfMessages.Get("SourceHeader"));
                                else
                                {
                                    if (StringValue(sourceHeader, "serial") != Serial || !SameCalibration(ParseCalibration(sourceHeader), Calibration))
                                        throw Invalid(AswfMessages.Get("Mixed"));
                                }
                                uint segSeq;
                                bool confirmed = BoolValue(item, "confirmed", false);
                                long update;
                                if (TryUInt(item, "seg_seq", out segSeq) && confirmationUpdates.TryGetValue(segSeq, out update)) confirmed = update != 0;
                                if (!confirmed) AppendJournalIssue(issues, AswfMessages.Get("Unconfirmed"));
                                if (!BoolValue(item, "hdr_crc_ok", false)) AppendJournalIssue(issues, AswfMessages.Get("Unchecked"));
                            }
                            expected = checked(expected + rows); lines++;
                        }
                    }
                    if (expected != Count) AppendJournalIssue(issues, AswfMessages.Get("Incomplete"));
                    if (lines == 0) AppendJournalIssue(issues, AswfMessages.Get("Empty"));
                    return issues.ToString();
                }
            }
            catch (OperationCanceledException) { throw; }
            catch (InvalidDataException) { throw; }
            catch (Exception ex) { return AswfMessages.Get("Damaged") + ex.Message; }
        }

        static void AppendJournalIssue(StringBuilder issues, string text)
        {
            if (issues.Length < 8192 && issues.ToString().IndexOf(text, StringComparison.Ordinal) < 0) issues.Append(text);
        }

        static bool SameCalibration(double[] a, double[] b)
        {
            if (a == null || b == null) return a == b;
            if (a.Length != b.Length) return false;
            for (int i = 0; i < a.Length; i++) if (a[i] != b[i]) return false;
            return true;
        }

        void ReadAt(long offset, byte[] buffer, int index, int count)
        {
            lock (streamLock)
            {
                if (stream.Position != offset) stream.Position = offset;
                int read = 0;
                while (read < count)
                {
                    int n = stream.Read(buffer, index + read, count - read);
                    if (n == 0) throw Invalid(AswfMessages.Get("Changed"));
                    read += n;
                }
            }
        }

        static int FindJsonObjectLength(byte[] bytes)
        {
            int start = 0;
            while (start < bytes.Length && (bytes[start] == 32 || bytes[start] == 9 || bytes[start] == 10 || bytes[start] == 13)) start++;
            if (start >= bytes.Length || bytes[start] != '{') throw Invalid(AswfMessages.Get("Json"));
            int depth = 0; bool quoted = false, escaped = false;
            for (int i = start; i < bytes.Length; i++)
            {
                byte b = bytes[i];
                if (quoted) { if (escaped) escaped = false; else if (b == '\\') escaped = true; else if (b == '"') quoted = false; continue; }
                if (b == '"') quoted = true;
                else if (b == '{' || b == '[')
                {
                    if (++depth > 64) throw Invalid(AswfMessages.Get("Depth"));
                }
                else if (b == ']') depth--;
                else if (b == '}' && --depth == 0) return i + 1;
            }
            throw Invalid(AswfMessages.Get("Truncated"));
        }

        static double[] ParseCalibration(Dictionary<string, object> h)
        {
            List<object> values = AtomSpectraJson.GetArray(h, "calibration");
            if (values == null) return null;
            if (values.Count < 2 || values.Count > 8) throw Invalid(AswfMessages.Get("Polynomial"));
            var result = new double[values.Count];
            for (int i = 0; i < values.Count; i++)
            {
                if (!(values[i] is double) || double.IsNaN((double)values[i]) || double.IsInfinity((double)values[i])) throw Invalid(AswfMessages.Get("Coefficient"));
                result[i] = (double)values[i];
            }
            return result;
        }

        static uint[] CreateCrcTable()
        {
            var table = new uint[256];
            for (uint i = 0; i < table.Length; i++) { uint c = i; for (int j = 0; j < 8; j++) c = (c & 1) != 0 ? 0xedb88320u ^ (c >> 1) : c >> 1; table[i] = c; }
            return table;
        }
        internal static uint Crc(byte[] bytes, int offset, int count) { uint c = 0xffffffffu; for (int i = offset; i < offset + count; i++) c = CrcTable[(c ^ bytes[i]) & 255] ^ (c >> 8); return c ^ 0xffffffffu; }
        static bool SameExceptFlags(byte[] a, byte[] b) { for (int i = 0; i < 16414; i++) if (a[i] != b[i]) return false; for (int i = 16416; i < CoveredBytes; i++) if (a[i] != b[i]) return false; return true; }
        static ushort U16(byte[] b, int i) { return (ushort)(b[i] | b[i + 1] << 8); }
        static uint U32(byte[] b, int i) { return (uint)(b[i] | b[i + 1] << 8 | b[i + 2] << 16 | b[i + 3] << 24); }
        static double F32(byte[] b, int i) { return BitConverter.ToSingle(b, i); }
        static string StringValue(Dictionary<string, object> d, string k) { object v; return d.TryGetValue(k, out v) ? v as string : null; }
        static bool BoolValue(Dictionary<string, object> d, string k, bool fallback) { object v; return d.TryGetValue(k, out v) && v is bool ? (bool)v : fallback; }
        static uint UIntValue(Dictionary<string, object> d, string k, uint fallback) { object v; if (!d.TryGetValue(k, out v) || !(v is double)) return fallback; double x = (double)v; return x >= 0 && x <= uint.MaxValue && x == Math.Truncate(x) ? (uint)x : fallback; }
        static bool TryUInt(Dictionary<string, object> d, string k, out uint value) { value = UIntValue(d, k, uint.MaxValue); return value != uint.MaxValue || (d.ContainsKey(k) && Convert.ToDouble(d[k], CultureInfo.InvariantCulture) == uint.MaxValue); }
        static int CheckedInt(Dictionary<string, object> d, string k, int fallback) { object v; if (!d.TryGetValue(k, out v)) return fallback; double x = Convert.ToDouble(v, CultureInfo.InvariantCulture); if (x != Math.Truncate(x) || x < int.MinValue || x > int.MaxValue) throw Invalid(AswfMessages.Get("Number") + k); return (int)x; }
        static long LongValue(Dictionary<string, object> d, string k, long fallback) { object v; if (!d.TryGetValue(k, out v)) return fallback; double x = Convert.ToDouble(v, CultureInfo.InvariantCulture); if (x != Math.Truncate(x) || x < 0 || x > long.MaxValue) return fallback; return (long)x; }
        static int LastIndexOf(byte[] data, int length, byte[] token) { for (int i = length - token.Length; i >= 0; i--) { int j = 0; while (j < token.Length && data[i + j] == token[j]) j++; if (j == token.Length) return i; } return -1; }
        static DateTime UnixLocal(long seconds) { try { return DateTimeOffset.FromUnixTimeSeconds(seconds).LocalDateTime; } catch (ArgumentOutOfRangeException) { return DateTime.MinValue; } }
        static string Join(string a, string b) { return string.IsNullOrEmpty(a) ? b : string.IsNullOrEmpty(b) ? a : a + "; " + b; }
        void AppendWarning(string value) { Warning = Join(Warning, value); }
        static InvalidDataException Invalid(string message) { return new InvalidDataException(message);}
        void ThrowIfDisposed() { if (disposed) throw new ObjectDisposedException("AswfReader"); }
        public void Dispose() { if (disposed) return; disposed = true; stream.Dispose(); }
    }
}
