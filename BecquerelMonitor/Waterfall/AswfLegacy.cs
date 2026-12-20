using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Threading;

namespace BecquerelMonitor
{
    internal sealed partial class AswfReader
    {
        const int LegacyDurationOffset = 16384;
        const int LegacyTimestampOffset = 16386;
        // Each document snapshot owns one immutable index. Independent readers
        // share its checkpoints, but never their stream or sequential cursor.
        internal sealed class TimeIndex
        {
            internal readonly long Header, Rows, Step;
            internal readonly long[] Elapsed;
            internal TimeIndex(long header, long rows, long step, long[] elapsed)
            {
                Header = header;
                Rows = rows;
                Step = step;
                Elapsed = elapsed;
            }
        }

        internal TimeIndex Times { get; private set; }
        long legacyStartSeconds;
        bool timestampAtStart;
        long legacyNextRow;
        long legacyElapsedAtNext;

        void ValidateLegacyHeader(Dictionary<string, object> header)
        {
            if ((Version < 1 || Version > 5) ||
                (header.ContainsKey("format") && StringValue(header, "format") != "atomspectra-waterfall") ||
                (header.ContainsKey("channels") && CheckedInt(header, "channels", -1) != Channels) ||
                (header.ContainsKey("dtype") && StringValue(header, "dtype") != "uint16") ||
                (header.ContainsKey("byte_order") && StringValue(header, "byte_order") != "little") ||
                BoolValue(header, "compressed", false))
                throw Invalid(AswfMessages.Get("LegacyVersion"));

            RowStride = CheckedInt(header, "row_stride", Channels * 2);
            if (Version == 1 && (RowStride != 16384 || header.ContainsKey("row_time") || header.ContainsKey("row_fields") ||
                header.ContainsKey("baseline") || CheckedInt(header, "channels", -1) != Channels ||
                StringValue(header, "format") != "atomspectra-waterfall" || StringValue(header, "dtype") != "uint16" ||
                StringValue(header, "byte_order") != "little") ||
                Version == 2 && RowStride != 16386 ||
                Version == 3 && RowStride != 16386 && RowStride != 16402 ||
                Version == 4 && RowStride != 16406 ||
                Version == 5 && RowStride != 16410)
                throw Invalid(AswfMessages.Get("LegacyLayout"));

            double start;
            object startValue;
            try { start = header.TryGetValue("started_at", out startValue) ? Convert.ToDouble(startValue, CultureInfo.InvariantCulture) : -1; }
            catch { start = -1; }
            if (double.IsNaN(start) || double.IsInfinity(start) || start < 0 || start > 253402300799L)
                throw Invalid(AswfMessages.Get("LegacyStart"));
            legacyStartSeconds = checked((long)Math.Round(start, MidpointRounding.AwayFromZero));
            timestampAtStart = Version == 5 && StringValue(header, "kind") == "export";
            if (Version != 1) ValidateLegacyFields(header);
        }

        void ValidateLegacyFields(Dictionary<string, object> header)
        {
            List<object> fields = AtomSpectraJson.GetArray(header, "row_fields");
            if (fields == null)
            {
                if (Version != 2) throw Invalid(AswfMessages.Get("LegacyLayout"));
                Dictionary<string, object> rowTime = header.ContainsKey("row_time") ? header["row_time"] as Dictionary<string, object> : null;
                if (rowTime == null || StringValue(rowTime, "dtype") != "uint16" ||
                    StringValue(rowTime, "unit") != "sec" || CheckedInt(rowTime, "offset", -1) != LegacyDurationOffset)
                    throw Invalid(AswfMessages.Get("LegacyLayout"));
                return;
            }

            // The supported layouts are successively longer prefixes of this schema.
            string[] names = { "spectrum", "duration", "timestamp", "latitude", "longitude", "dose_rate", "temperature", "crc32" };
            int[] offsets = { 0, 16384, 16386, 16390, 16394, 16398, 16402, 16406 };
            string[] types = { "uint16", "uint16", "uint32", "float32", "float32", "float32", "float32", "uint32" };
            // v4 ends with the CRC directly after dose. v5 inserts temperature before it.
            if (Version == 4) { names[6] = "crc32"; types[6] = "uint32"; }
            int expected = Version == 4 ? 7 : RowStride == 16410 ? 8 : RowStride == 16402 ? 6 : 2;
            if (fields.Count != expected) throw Invalid(AswfMessages.Get("LegacyLayout"));
            for (int i = 0; i < fields.Count; i++)
            {
                Dictionary<string, object> field = fields[i] as Dictionary<string, object>;
                if (field == null) throw Invalid(AswfMessages.Get("LegacyLayout"));
                string name = StringValue(field, "name");
                if (name == "dose_rate_usv_h") name = "dose_rate";
                if (name == "timestamp" && Version == 5 && StringValue(field, "meaning") == "row_start")
                    timestampAtStart = true;
                if (name != names[i] ||
                    StringValue(field, "dtype") != types[i] || CheckedInt(field, "offset", -1) != offsets[i])
                    throw Invalid(AswfMessages.Get("LegacyLayout"));
                if (i == 0 && CheckedInt(field, "channels", CheckedInt(field, "count", -1)) != Channels ||
                    names[i] == "crc32" && (CheckedInt(field, "covers", -1) != RowStride - 4 || StringValue(field, "algo") != "crc32"))
                    throw Invalid(AswfMessages.Get("LegacyLayout"));
            }
        }

        int LegacyDuration(byte[] data, int offset)
        {
            if (Version == 1) return IntervalSeconds;
            int seconds = U16(data, offset);
            return seconds == 0 ? IntervalSeconds : seconds;
        }

        void InitializeLegacyTimeIndex(TimeIndex previous, CancellationToken token)
        {
            if (RowStride != 16386) return;
            if (previous != null && previous.Header == HdrCrc && previous.Rows == Count)
            {
                Times = previous;
                return;
            }
            // Sparse checkpoints bound auxiliary memory to at most 1 MiB, even for an unusually long file.
            long target = 131072;
            long interval = Math.Max(256L, ((Count + target - 1) / target + 255) / 256 * 256);
            long checkpointCount = (Count + interval - 1) / interval;
            var checkpoints = new long[checked((int)checkpointCount)];
            const int rowsPerChunk = 64;
            byte[] chunk = new byte[rowsPerChunk * 16386];
            long elapsed = 0;
            int slot = 0;
            for (long chunkStart = 0; chunkStart < Count;)
            {
                token.ThrowIfCancellationRequested();
                int rows = (int)Math.Min(rowsPerChunk, Count - chunkStart);
                int bytes = checked(rows * RowStride);
                ReadAt(checked(dataOffset + chunkStart * RowStride), chunk, 0, bytes);
                for (int j = 0; j < rows; j++)
                {
                    long rowIndex = chunkStart + j;
                    if (rowIndex % interval == 0) checkpoints[slot++] = elapsed;
                    elapsed = checked(elapsed + LegacyDuration(chunk, j * RowStride + LegacyDurationOffset));
                }
                chunkStart += rows;
            }
            Times = new TimeIndex(HdrCrc, Count, interval, checkpoints);
        }

        long LegacyElapsedSeconds(long index)
        {
            if (Version == 1) return checked(index * IntervalSeconds);
            if (Times == null) return 0;
            if (legacyNextRow == index) return legacyElapsedAtNext;
            long checkpointRow = index / Times.Step * Times.Step;
            long elapsed = Times.Elapsed[(int)(index / Times.Step)];
            byte[] duration = new byte[2];
            for (long rowIndex = checkpointRow; rowIndex < index; rowIndex++)
            {
                ReadAt(checked(dataOffset + rowIndex * RowStride + LegacyDurationOffset), duration, 0, 2);
                elapsed = checked(elapsed + LegacyDuration(duration, 0));
            }
            return elapsed;
        }

        bool ReadLegacy(long index, ushort[] bins, long elapsed, out AswfRow row)
        {
            row = default(AswfRow);
            row.Temperature = double.NaN;
            row.Dose = double.NaN;
            if (Version >= 4 && Crc(rowBuffer, 0, RowStride - 4) != U32(rowBuffer, RowStride - 4)) return false;
            for (int i = 0, p = 0; i < Channels; i++, p += 2) bins[i] = U16(rowBuffer, p);

            row.Duration = LegacyDuration(rowBuffer, LegacyDurationOffset);
            row.NominalDuration = Version != 1 && U16(rowBuffer, LegacyDurationOffset) == 0;
            if (row.NominalDuration) row.Warning = AswfMessages.Get("LegacyNominal");
            if (RowStride >= 16402)
            {
                row.Timestamp = U32(rowBuffer, LegacyTimestampOffset);
                // After a clock reset the recorder may store uptime (e.g. 3 s).
                // A reset in the header itself must not hide valid dates later on.
                row.HasDate = row.Timestamp > 0 && row.Timestamp >= legacyStartSeconds - 60;
                if (row.HasDate && row.Timestamp < 1700000000L)
                    row.Warning = Join(row.Warning, AswfMessages.Get("EarlyTime"));
                if (row.HasDate && timestampAtStart) row.Timestamp += row.Duration;
                if (HasDose) row.Dose = F32(rowBuffer, 16398);
                if (HasTemperature) row.Temperature = F32(rowBuffer, 16402);
            }
            else
            {
                row.Timestamp = checked(legacyStartSeconds + elapsed + row.Duration);
                row.HasDate = legacyStartSeconds > 0 && row.Timestamp <= 253402300799L;
            }
            if (!row.HasDate) row.Warning = Join(row.Warning, AswfMessages.Get("LegacyUnknownTime"));
            if (Times != null)
            {
                legacyNextRow = index + 1;
                legacyElapsedAtNext = checked(elapsed + row.Duration);
            }
            row.Session = unchecked((uint)(index >> 32));
            row.Sequence = unchecked((uint)index);
            return true;
        }
    }
}
