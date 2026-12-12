using System;
using System.IO;
using System.Threading;
using static BecquerelMonitor.WaterfallText;

namespace BecquerelMonitor
{
    internal interface IWaterfallReader : IDisposable
    {
        int ChannelCount { get; }
        long Count { get; }
        string FormatName { get; }
        string Serial { get; }
        string Warning { get; }
        double[] Calibration { get; }
        bool ReadRow(long index, int[] bins, out AswfRow row);
        AswfSlice Sum(long first, long last, CancellationToken token);
    }

    internal sealed partial class AswfReader : IWaterfallReader
    {
        public int ChannelCount { get; private set; } = Channels;
        public string FormatName => Format("AswfName", Version);

        ushort[] overviewRow;
        bool IWaterfallReader.ReadRow(long index, int[] bins, out AswfRow row)
        {
            if (overviewRow == null) overviewRow = new ushort[Channels];
            if (!Read(index, overviewRow, out row)) return false;
            Array.Copy(overviewRow, bins, ChannelCount);
            return true;
        }
    }

    // Imported rows have variable lengths. Index once, even if the JSON channel count
    // follows the array. Only the populated prefix is stored. Each request gets its own
    // read cursor so rendering and selection can run concurrently without holding a lock.
    internal sealed class WaterfallImportStore : IDisposable
    {
        readonly FileStream offsets, counts;
        readonly int channels;
        readonly string formatName, serial;
        readonly double[] calibration;
        readonly bool android;
        readonly long startUtcTicks;
        const int IndexBytes = 28;
        long rows;

        static FileStream Temporary() => new FileStream(
            Path.Combine(Path.GetTempPath(), "BecqMoni-" + Guid.NewGuid().ToString("N") + ".tmp"),
            FileMode.CreateNew, FileAccess.ReadWrite, FileShare.Read | FileShare.Delete, 65536,
            FileOptions.DeleteOnClose | FileOptions.SequentialScan);

        internal static bool IsAtomSpectra(string path) =>
            string.Equals(Path.GetExtension(path), ".txt", StringComparison.OrdinalIgnoreCase);

        internal WaterfallImportStore(string path, CancellationToken token)
        {
            bool atom = IsAtomSpectra(path);
            try
            {
                using (var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, 65536))
                {
                    offsets = Temporary();
                    counts = Temporary();
                    var bytes = new byte[8192 * sizeof(int)];
                    int longest = 0;
                    using (var index = new BinaryWriter(offsets, System.Text.Encoding.UTF8, true))
                    {
                        void Emit(long ticks, long microseconds, int[] bins, int n)
                        {
                            token.ThrowIfCancellationRequested();
                            if (n < 0 || n > 8192 || microseconds < 0 || ticks < 0 || ticks > DateTime.MaxValue.Ticks)
                                throw new InvalidDataException(Get("BadRcspg"));
                            index.Write(counts.Position);
                            index.Write(ticks);
                            index.Write(microseconds);
                            index.Write(n);
                            Buffer.BlockCopy(bins, 0, bytes, 0, n * sizeof(int));
                            counts.Write(bytes, 0, n * sizeof(int));
                            longest = Math.Max(longest, n);
                            rows++;
                        }

                        if (atom)
                        {
                            var meta = AtomSpectraParser.Parse(input, Emit, token);
                            channels = meta.Channels;
                            serial = meta.Serial;
                            calibration = meta.Calibration;
                            formatName = "AtomSpectra TXT v3";
                        }
                        else
                        {
                            var meta = RcspgParser.Parse(input, (ticks, seconds, bins, n) =>
                                Emit(ticks, seconds * 1000000L, bins, n), token);
                            channels = meta.Channels;
                            serial = meta.Serial;
                            calibration = meta.Calibration;
                            android = !meta.IsJson;
                            startUtcTicks = meta.StartUtcTicks;
                            formatName = meta.IsJson ? "RCSPG (JSON)" : "RCSPG (TSV)";
                        }
                    }
                    if (rows == 0 || channels < Math.Max(2, longest) || channels > 8192)
                        throw new InvalidDataException(Get("BadRcspg"));
                    counts.Flush();
                }
            }
            catch (Exception ex)
            {
                Dispose();
                if (atom) throw;
                if (ex is InvalidDataException || ex is FormatException || ex is OverflowException ||
                    ex is System.Xml.XmlException || ex is System.Runtime.Serialization.SerializationException ||
                    ex is System.Text.DecoderFallbackException)
                    throw new InvalidDataException(Format("RcReadError", rows));
                throw;
            }
        }

        public void Dispose()
        {
            offsets?.Dispose();
            counts?.Dispose();
        }

        internal IWaterfallReader Open() => new Reader(this);

        sealed class Reader : IWaterfallReader
        {
            readonly BinaryReader index;
            readonly FileStream data;
            readonly WaterfallImportStore header;
            readonly byte[] buffer;
            public int ChannelCount => header.channels;
            public string FormatName => header.formatName;
            public string Serial => header.serial;
            public double[] Calibration => header.calibration;
            public long Count { get; }
            public string Warning => null;

            static FileStream Cursor(FileStream stream) => new FileStream(stream.Name, FileMode.Open,
                FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 65536);

            internal Reader(WaterfallImportStore store)
            {
                header = store;
                Count = store.rows;
                buffer = new byte[ChannelCount * sizeof(int)];
                index = new BinaryReader(Cursor(store.offsets));
                try { data = Cursor(store.counts); }
                catch { index.Dispose(); throw; }
            }

            long Read(long i, int[] bins, out long micros)
            {
                if (i < 0 || i >= Count) throw new ArgumentOutOfRangeException(nameof(i));
                long pos = i * IndexBytes;
                if (index.BaseStream.Position != pos) index.BaseStream.Position = pos;
                long offset = index.ReadInt64(), ticks = index.ReadInt64();
                micros = index.ReadInt64();
                int n = index.ReadInt32();
                if (data.Position != offset) data.Position = offset;
                int length = n * sizeof(int);
                for (int p = 0; p < length;)
                {
                    int got = data.Read(buffer, p, length - p);
                    if (got == 0) throw new EndOfStreamException();
                    p += got;
                }
                Buffer.BlockCopy(buffer, 0, bins, 0, length);
                Array.Clear(bins, n, ChannelCount - n);
                return ticks;
            }

            public bool ReadRow(long i, int[] bins, out AswfRow row)
            {
                long micros;
                long ticks = Read(i, bins, out micros);
                row = new AswfRow
                {
                    Duration = (int)(micros / 1000000), Microseconds = (int)(micros % 1000000),
                    UtcTicks = ticks, HasDate = ticks > 0, Sequence = unchecked((uint)i),
                    Timestamp = ticks == 0 ? 0 : new DateTimeOffset(ticks, TimeSpan.Zero).ToUnixTimeSeconds(),
                    Temperature = double.NaN, Dose = double.NaN
                };
                return true;
            }

            public AswfSlice Sum(long first, long last, CancellationToken token)
            {
                if (first < 0 || last < first || last >= Count) throw new ArgumentOutOfRangeException();
                var result = new AswfSlice { Counts = new long[ChannelCount] };
                var bins = new int[ChannelCount];
                long prior = header.startUtcTicks, liveMicros = 0;
                if (header.android && first > 0)
                {
                    index.BaseStream.Position = (first - 1) * IndexBytes + sizeof(long);
                    prior = index.ReadInt64();
                }
                for (long i = first; i <= last; i++)
                {
                    token.ThrowIfCancellationRequested();
                    long micros;
                    long ticks = Read(i, bins, out micros);
                    if (micros == 0) { prior = ticks; continue; }
                    if (result.Rows == 0 && ticks > 0)
                    {
                        // Android records the previous boundary. iOS files may start with
                        // a cropped interval days after the file-level start timestamp.
                        long start = header.android && prior > 0 && prior < ticks ?
                            prior : ticks - micros * 10;
                        if (start > 0) result.Start = new DateTime(start, DateTimeKind.Utc).ToLocalTime();
                    }
                    result.End = ticks == 0 ? DateTime.MinValue : new DateTime(ticks, DateTimeKind.Utc).ToLocalTime();
                    prior = ticks;
                    result.Rows++;
                    liveMicros = checked(liveMicros + micros);
                    for (int c = 0; c < ChannelCount; c++)
                        result.Counts[c] = checked(result.Counts[c] + bins[c]);
                }
                result.Seconds = liveMicros / 1000000.0;
                if (result.Rows == 0) throw new InvalidDataException(AswfMessages.Get("NoTime"));
                if (result.Rows != last - first + 1) result.Warning = Get("ZeroRcTime");
                if (result.End < result.Start) result.Start = DateTime.MinValue;
                foreach (long n in result.Counts) result.Total = checked(result.Total + n);
                return result;
            }

            public void Dispose()
            {
                index.Dispose();
                data.Dispose();
            }
        }
    }
}
