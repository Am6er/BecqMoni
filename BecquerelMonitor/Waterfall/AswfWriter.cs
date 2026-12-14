using System;
using System.Globalization;
using System.IO;
using System.Text;

namespace BecquerelMonitor
{
    /// <summary>Writes one ASWF v6 export row per measured spectrum increment.</summary>
    internal sealed class AswfWriter
    {
        const int OutputChannels = 8192, HeaderLength = 4096, RowLength = 16426;
        const long MaximumUint = uint.MaxValue;
        const ushort ClockUnsynced = 1 << 6, Saturated = 1;

        readonly Stream stream;
        readonly int channels, intervalSeconds;
        readonly double[] calibration;
        readonly string serial;
        readonly byte[] row = new byte[RowLength];
        readonly uint session;
        bool headerWritten, finished, faulted;
        long rows, lostCounts;
        uint saturatedRows, saturatedCounts;
        uint headerCrc;

        internal AswfWriter(Stream stream, int channels, int intervalSeconds, double[] calibration, string serial = null)
        {
            if (stream == null) throw new ArgumentNullException("stream");
            if (!stream.CanWrite || !stream.CanSeek)
                throw new ArgumentException("ASWF export requires a writable, seekable stream.", "stream");
            if (stream.Length != 0 || stream.Position != 0)
                throw new ArgumentException("ASWF export requires a new empty stream.", "stream");
            if (channels < 2 || channels > OutputChannels)
                throw new ArgumentOutOfRangeException("channels", "Source channel count must be between 2 and 8192.");
            if (intervalSeconds < 1 || intervalSeconds > ushort.MaxValue)
                throw new ArgumentOutOfRangeException("intervalSeconds", "Interval must be 1 to 65535 seconds.");
            ValidateCalibration(calibration);

            this.stream = stream;
            this.serial = serial;
            this.channels = channels;
            this.intervalSeconds = intervalSeconds;
            this.calibration = calibration == null ? null : (double[])calibration.Clone();
            // A nonzero session avoids the RadiaCode/legacy-reader convention that zero
            // means the session ID is absent.
            session = CreateSession();
        }

        // Leave the previous trailer intact until a complete new interval exists.
        // Never reconstruct earlier rows or start a second sequence in an export.
        byte[] checkpoint;
        internal bool RestoredCheckpoint { get; private set; }
        internal AswfWriter(FileStream file, AswfReader source)
        {
            checkpoint = source.RecordingTrailer ?? throw new InvalidDataException(WaterfallText.Get("RecordIncomplete"));
            stream = file;
            channels = source.ChannelCount;
            intervalSeconds = source.IntervalSeconds;
            calibration = source.Calibration;
            serial = source.Serial;
            session = BitConverter.ToUInt32(checkpoint, 24);
            headerCrc = (uint)source.HdrCrc;
            rows = source.Count;
            saturatedRows = BitConverter.ToUInt32(checkpoint, 36);
            saturatedCounts = BitConverter.ToUInt32(checkpoint, 40);
            headerWritten = true;
        }

        internal uint HeaderCrc => headerCrc;
        internal long Rows { get { return rows; } }
        internal long LostCounts { get { return lostCounts; } }

        // v6 has no fractional duration. Two quiet NaNs still mean missing GPS to
        // standard readers. A per-row marker also works when appending to older files.
        internal const uint ExposureTag = 0x7FC25131u;
        internal const uint ExposureBase = 0x7FD00000u;

        internal void Write(int[] increments, int seconds, long unixEnd, long durationUs)
        {
            ThrowIfFinished();
            if (increments == null) throw new ArgumentNullException("increments");
            if (increments.Length != channels)
                throw new ArgumentException("Increment count must match the source channel count.", "increments");
            if (seconds < 1 || seconds > ushort.MaxValue)
                throw new ArgumentOutOfRangeException("seconds", "A recorded interval must be 1 to 65535 seconds.");
            if (unixEnd < 0 || unixEnd > MaximumUint)
                throw new ArgumentOutOfRangeException("unixEnd", "ASWF v6 timestamps must fit uint32.");
            long correction = durationUs - seconds * 1000000L;
            if (durationUs <= 0 || correction < -1000000 || correction > 1000000)
                throw new ArgumentOutOfRangeException(nameof(durationUs));
            if (rows >= MaximumUint) throw new InvalidOperationException("ASWF v6 row sequence is exhausted.");

            // Validate before writing any bytes so an invalid sample cannot partially
            // update the output row.
            long lost = 0;
            int saturatedChannels = 0;
            for (int i = 0; i < increments.Length; i++)
            {
                if (increments[i] < 0) throw new ArgumentOutOfRangeException("increments", "Channel increments cannot be negative.");
                if (increments[i] > ushort.MaxValue)
                {
                    lost = checked(lost + (long)increments[i] - ushort.MaxValue);
                    saturatedChannels++;
                }
            }
            long newLostCounts = checked(lostCounts + lost);

            if (!headerWritten)
            {
                long candidateStart = unixEnd < 1700000000L ? 0 : checked(unixEnd - seconds);
                if (candidateStart < 0) candidateStart = 0;
                WriteHeader(candidateStart);
            }

            Array.Clear(row, 0, row.Length);
            for (int i = 0; i < channels; i++)
                PutUInt16(row, i * 2, (ushort)Math.Min(increments[i], ushort.MaxValue));
            PutUInt16(row, 16384, (ushort)seconds);
            bool clockUnsynced = unixEnd < 1700000000L;
            PutUInt32(row, 16386, clockUnsynced ? 0u : (uint)unixEnd);
            PutUInt32(row, 16390, correction == 0 ? 0x7fc00000u : ExposureTag);
            PutUInt32(row, 16394, correction == 0 ? 0x7fc00000u : (uint)(ExposureBase + correction));
            PutNaN(row, 16398); // dose rate unavailable to the connected-device snapshot
            PutNaN(row, 16402); // detector temperature unavailable to the connected-device snapshot
            PutUInt32(row, 16406, session);
            uint sequence = (uint)rows;
            PutUInt32(row, 16410, sequence);
            ushort flags = clockUnsynced ? ClockUnsynced : (ushort)0;
            if (saturatedChannels != 0) flags |= Saturated;
            PutUInt16(row, 16414, flags);
            PutUInt16(row, 16416, checked((ushort)saturatedChannels));
            uint rowLost = lost > uint.MaxValue ? uint.MaxValue : (uint)lost;
            PutUInt32(row, 16418, rowLost);
            PutUInt32(row, 16422, AswfReader.Crc(row, 0, 16422));

            if (checkpoint == null) WriteBytes(row, 0, row.Length);
            rows++;
            lostCounts = newLostCounts;
            if (saturatedChannels != 0)
            {
                saturatedRows++;
                saturatedCounts = rowLost >= uint.MaxValue - saturatedCounts
                    ? uint.MaxValue : saturatedCounts + rowLost;
            }
            if (checkpoint != null) AppendInterval(unixEnd);
        }

        void AppendInterval(long unixEnd)
        {
            var file = (FileStream)stream;
            long offset = file.Length - checkpoint.Length;
            byte[] next = BuildTrailer(unixEnd);
            file.Position = offset;
            try
            {
                WriteBytes(row, 0, row.Length);
                WriteBytes(next, 0, next.Length);
                file.Flush(true);
                checkpoint = next;
            }
            catch
            {
                faulted = true;
                // Restore the last completed boundary on a short write when the disk still responds.
                file.Position = offset;
                file.Write(checkpoint, 0, checkpoint.Length);
                file.SetLength(offset + checkpoint.Length);
                file.Flush(true);
                RestoredCheckpoint = true;
                throw;
            }
        }

        internal void Finish(long unixEnd)
        {
            if (finished) return;
            ThrowIfFaulted();
            if (unixEnd < 0 || unixEnd > MaximumUint)
                throw new ArgumentOutOfRangeException("unixEnd", "ASWF v6 timestamps must fit uint32.");
            if (!headerWritten)
            {
                WriteHeader(unixEnd >= 1700000000L ? unixEnd : 0);
            }
            if (checkpoint == null)
            {
                byte[] saved = BuildTrailer(unixEnd);
                WriteBytes(saved, 0, saved.Length);
            }
            finished = true;
        }

        byte[] BuildTrailer(long unixEnd) =>
            BuildTrailer(rows, session, headerCrc, saturatedRows, saturatedCounts, unixEnd);

        internal static byte[] BuildTrailer(long rows, uint session, uint headerCrc,
            uint saturatedRows, uint saturatedCounts, long unixEnd)
        {
            byte[] trailer = new byte[64];
            trailer[0] = (byte)'A'; trailer[1] = (byte)'S'; trailer[2] = (byte)'W'; trailer[3] = (byte)'T';
            PutUInt16(trailer, 4, 1);
            PutUInt16(trailer, 6, 64);
            PutUInt32(trailer, 8, checked((uint)rows));
            PutUInt32(trailer, 12, 0);
            PutUInt32(trailer, 16, rows == 0 ? 0u : checked((uint)(rows - 1)));
            PutUInt32(trailer, 20, 0); // export
            PutUInt32(trailer, 24, session);
            PutUInt32(trailer, 28, headerCrc);
            PutUInt32(trailer, 36, saturatedRows);
            PutUInt32(trailer, 40, saturatedCounts);
            PutUInt32(trailer, 44, 0); // no rows lost by the local writer
            PutUInt32(trailer, 48, 0);
            PutUInt32(trailer, 52, unixEnd >= 1700000000L ? (uint)unixEnd : 0u);
            PutUInt32(trailer, 60, AswfReader.Crc(trailer, 0, 60));
            return trailer;
        }

        void WriteHeader(long start)
        {
            string json = BuildHeader(start);
            byte[] body = Encoding.UTF8.GetBytes(json);
            if (body.Length > HeaderLength) throw new InvalidOperationException("ASWF v6 header exceeds its reserved 4096 bytes.");

            // hdr_crc32 covers the file through the JSON prefix immediately before
            // its final key, excluding both that key and the closing brace.
            int headerPrefixLength = body.Length - 1;
            byte[] prefix = new byte[8 + headerPrefixLength];
            prefix[0] = (byte)'A'; prefix[1] = (byte)'S'; prefix[2] = (byte)'W'; prefix[3] = (byte)'F';
            PutUInt32(prefix, 4, HeaderLength);
            Buffer.BlockCopy(body, 0, prefix, 8, headerPrefixLength);
            headerCrc = AswfReader.Crc(prefix, 0, prefix.Length);

            string complete = json.Substring(0, json.Length - 1) + ",\"hdr_crc32\":"
                + headerCrc.ToString(CultureInfo.InvariantCulture) + "}";
            byte[] bytes = Encoding.UTF8.GetBytes(complete);
            if (bytes.Length > HeaderLength) throw new InvalidOperationException("ASWF v6 header exceeds its reserved 4096 bytes.");
            byte[] magic = new byte[8];
            magic[0] = (byte)'A'; magic[1] = (byte)'S'; magic[2] = (byte)'W'; magic[3] = (byte)'F';
            PutUInt32(magic, 4, HeaderLength);
            WriteBytes(magic, 0, magic.Length);
            WriteBytes(bytes, 0, bytes.Length);
            byte[] padding = new byte[HeaderLength - bytes.Length];
            for (int i = 0; i < padding.Length; i++) padding[i] = (byte)' ';
            WriteBytes(padding, 0, padding.Length);
            headerWritten = true;
        }

        void WriteBytes(byte[] bytes, int offset, int count)
        {
            try { stream.Write(bytes, offset, count); }
            catch { faulted = true; throw; }
        }

        string BuildHeader(long start)
        {
            var b = new StringBuilder(1600);
            b.Append("{\"saved_rows\":         0,\"saved_at\":         0,\"format\":\"atomspectra-waterfall\",\"version\":6,\"channels\":8192,\"dtype\":\"uint16\",\"byte_order\":\"little\",\"row_stride\":16426,\"row_fields\":[");
            Field(b, "spectrum", "uint16", 0, "\"channels\":8192");
            Field(b, "duration", "uint16", 16384, null);
            Field(b, "timestamp", "uint32", 16386, "\"meaning\":\"row_end\"");
            Field(b, "latitude", "float32", 16390, null);
            Field(b, "longitude", "float32", 16394, null);
            Field(b, "dose_rate", "float32", 16398, null);
            Field(b, "temperature", "float32", 16402, null);
            Field(b, "rec_session", "uint32", 16406, null);
            Field(b, "row_seq", "uint32", 16410, null);
            Field(b, "row_flags", "uint16", 16414, null);
            Field(b, "sat_ch", "uint16", 16416, null);
            Field(b, "sat_lost", "uint32", 16418, null);
            Field(b, "crc32", "uint32", 16422, "\"algo\":\"crc32\",\"covers\":16422");
            b.Append("],\"compressed\":false,\"interval_sec\":")
                .Append(intervalSeconds.ToString(CultureInfo.InvariantCulture))
                .Append(",\"started_at\":").Append(start.ToString(CultureInfo.InvariantCulture));
            if (!string.IsNullOrWhiteSpace(serial))
            {
                b.Append(",\"serial\":");
                using (var buffer = new MemoryStream())
                {
                    new System.Runtime.Serialization.Json.DataContractJsonSerializer(typeof(string)).WriteObject(buffer, serial);
                    b.Append(Encoding.UTF8.GetString(buffer.ToArray()));
                }
            }
            if (calibration != null)
            {
                b.Append(",\"calibration\":[");
                for (int i = 0; i < calibration.Length; i++)
                {
                    if (i != 0) b.Append(',');
                    b.Append(calibration[i].ToString("R", CultureInfo.InvariantCulture));
                }
                b.Append(']');
            }
            b.Append(",\"kind\":\"export\",\"rec_session\":").Append(session.ToString(CultureInfo.InvariantCulture))
                .Append(",\"sat_policy\":\"clip\",\"becqmoni_channels\":")
                .Append(channels.ToString(CultureInfo.InvariantCulture)).Append(",\"becqmoni_recording\":true}");
            return b.ToString();
        }

        static void Field(StringBuilder b, string name, string dtype, int offset, string extra)
        {
            if (b[b.Length - 1] != '[') b.Append(',');
            b.Append("{\"name\":\"").Append(name).Append("\",\"dtype\":\"").Append(dtype)
                .Append("\",\"offset\":").Append(offset.ToString(CultureInfo.InvariantCulture));
            if (extra != null) b.Append(',').Append(extra);
            b.Append('}');
        }

        static uint CreateSession()
        {
            byte[] bytes = Guid.NewGuid().ToByteArray();
            uint value = (uint)(bytes[0] | bytes[1] << 8 | bytes[2] << 16 | bytes[3] << 24);
            return value == 0 ? 1u : value;
        }

        static void ValidateCalibration(double[] values)
        {
            if (values == null) return;
            if (values.Length < 2 || values.Length > 8) throw new ArgumentException("Energy calibration must have 2 to 8 finite coefficients.", "calibration");
            for (int i = 0; i < values.Length; i++)
                if (double.IsNaN(values[i]) || double.IsInfinity(values[i]))
                    throw new ArgumentException("Energy calibration coefficients must be finite.", "calibration");
        }

        static void PutNaN(byte[] bytes, int offset) { PutUInt32(bytes, offset, 0x7fc00000u); }
        static void PutUInt16(byte[] bytes, int offset, ushort value)
        { bytes[offset] = (byte)value; bytes[offset + 1] = (byte)(value >> 8); }
        static void PutUInt32(byte[] bytes, int offset, uint value)
        {
            bytes[offset] = (byte)value; bytes[offset + 1] = (byte)(value >> 8);
            bytes[offset + 2] = (byte)(value >> 16); bytes[offset + 3] = (byte)(value >> 24);
        }

        void ThrowIfFinished()
        {
            if (finished) throw new ObjectDisposedException("AswfWriter", "The ASWF v6 export has been finalized.");
            ThrowIfFaulted();
            if (rows >= MaximumUint) throw new InvalidOperationException("ASWF v6 row sequence is exhausted.");
        }

        void ThrowIfFaulted()
        {
            if (faulted) throw new InvalidOperationException("ASWF v6 writer encountered a stream error and cannot continue.");
        }
    }
}
