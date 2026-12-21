using System;
using System.IO;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace BecquerelMonitor
{
    // One fixed-size record per time block. The maximum reveals short events.
    // The independent integer totals let the user change the band without rescanning the file.
    // Never used for spectrum extraction.
    internal sealed class WaterfallCache : IDisposable
    {
        const int Payload = 8192 * 12 + 128;
        const int Record = Payload + 32;
        const long Quota = 512L * 1024 * 1024;
        readonly SHA256 hash = SHA256.Create();
        readonly byte[] bytes = new byte[Record];
        readonly string file, path;
        readonly long write, size, created, header;
        internal long Covered { get; private set; }
        FileStream stream;

        internal sealed class Block
        {
            internal readonly long[] Counts;
            internal readonly float[] Peak;

            internal Block(int channels = 8192)
            {
                Counts = new long[channels];
                Peak = new float[channels];
            }
            internal double Live;
            // Keep the recording clock independent of floating-point rate sums.
            // -1 means unavailable (corrupt row or outside the Int64 clock range).
            internal long RecordedUs;
            internal void AddExposure(ulong us, long length = 1)
            {
                if (RecordedUs < 0 || us > (ulong)(long.MaxValue - RecordedUs) ||
                    length > 1 && us > (ulong)(long.MaxValue - RecordedUs) / (ulong)length)
                    RecordedUs = -1;
                else RecordedUs += (long)us * length;
            }
            internal long Time;
            internal WaterfallMeasurements Measurements;
            internal double DoseTime, TempTime;
            internal double Temp, Dose;
            internal string Event;

            internal void Clear()
            {
                Array.Clear(Counts, 0, Counts.Length);
                Array.Clear(Peak, 0, Peak.Length);
                Time = RecordedUs = 0;
                Live = DoseTime = TempTime = 0;
                Temp = Dose = 0;
                Measurements = null;
                Event = null;
            }

            internal void Mark(string code)
            {
                if (Event == null || code == "WaterfallEventCrcError") Event = code;
            }

            internal double AddTime(AswfRow row, bool collect = true)
            {
                if (collect) WaterfallMeasurements.AddRow(ref Measurements, row);
                Time = row.HasDate ? row.Timestamp : 0;
                double duration = row.LiveSeconds;
                if (duration <= 0) return 0;
                AddExposure(row.ExposureUs != 0 ? row.ExposureUs : (ulong)row.LiveUs);
                Live += duration;
                if (!double.IsNaN(row.Temperature) && !double.IsInfinity(row.Temperature))
                {
                    Temp += row.Temperature * duration;
                    TempTime += duration;
                }
                if (!double.IsNaN(row.Dose) && !double.IsInfinity(row.Dose))
                {
                    Dose += row.Dose * duration;
                    DoseTime += duration;
                }
                return duration;
            }

            internal void Add(AswfRow row, int[] bins, uint[] wide, bool peaks)
            {
                double duration = AddTime(row);
                if (duration <= 0) return;
                if (!peaks)
                {
                    if (wide != null)
                        for (int c = 0; c < Counts.Length; c++) Counts[c] = checked(Counts[c] + wide[c]);
                    else
                        for (int c = 0; c < Counts.Length; c++) Counts[c] = checked(Counts[c] + bins[c]);
                    return;
                }
                for (int c = 0; c < Counts.Length; c++)
                {
                    long n = wide == null ? (long)bins[c] : wide[c];
                    Counts[c] = checked(Counts[c] + n);
                    float rate = (float)(n / duration);
                    if (rate > Peak[c]) Peak[c] = rate;
                }
            }

            internal void Merge(Block next)
            {
                Mark(next.Event);
                AddExposure(unchecked((ulong)next.RecordedUs));
                Live += next.Live;
                Time = next.Time;
                TempTime += next.TempTime;
                DoseTime += next.DoseTime;
                Temp += next.Temp;
                Dose += next.Dose;
                WaterfallMeasurements.Merge(ref Measurements, next.Measurements);
                AddChannels(next);
            }

            internal void AddChannels(Block next)
            {
                for (int i = 0; i < Counts.Length; i++)
                {
                    Counts[i] = checked(Counts[i] + next.Counts[i]);
                    if (next.Peak[i] > Peak[i]) Peak[i] = next.Peak[i];
                }
            }
        }

        internal static long Stride(long rows)
        {
            long step = 128;
            while (rows / step > Quota / (2 * Record)) step *= 2;
            return step;
        }

        internal WaterfallCache(AswfReader reader)
        {
            path = reader.Path;
            var input = new FileInfo(path);
            write = input.LastWriteTimeUtc.Ticks;
            created = input.CreationTimeUtc.Ticks;
            size = reader.Length;
            header = reader.HdrCrc;
            var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "BecqMoni", "Waterfall");
            string id = BitConverter.ToString(hash.ComputeHash(Encoding.UTF8.GetBytes(path))).Replace("-", "");
            file = Path.Combine(dir, id + ".wf4");
        }

        // Blocks are emitted in postorder. A complete prefix of n leaves contains
        // n + floor(n/2) + floor(n/4) + ... records. Only one partial parent per level is retained.
        static long Nodes(long n)
        {
            long sum = 0;
            while (n > 0) { sum += n; n /= 2; }
            return sum;
        }

        internal bool Open(AswfReader reader, bool create, CancellationToken token)
        {
            long stride = Stride(reader.Count), leaves = reader.Count / stride;
            // Append-only growth keeps completed blocks valid. Read the remaining tail from
            // the source and rebuild when the uncovered tail exceeds the current zoom budget.
            if (File.Exists(file))
            {
                stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
                using (var r = new BinaryReader(stream, Encoding.UTF8, true))
                {
                    if (stream.Length >= 40)
                    {
                        long oldSize = r.ReadInt64(), oldWrite = r.ReadInt64();
                        long oldCount = (oldSize - reader.Offset) / reader.RowStride;
                        long blocks = oldCount / stride;
                        if (oldCount >= 0 && oldCount <= reader.Count && oldSize <= size && Stride(oldCount) == stride &&
                            stream.Length == 40 + Nodes(blocks) * Record &&
                            r.ReadInt64() == created && r.ReadInt64() == header &&
                            (oldSize == size ? oldWrite == write :
                                oldWrite <= write && reader.Count - oldCount <= 4096) &&
                            r.ReadInt64() == reader.Checkpoints(oldCount))
                        {
                            // Rebuild caches predating the integer exposure field.
                            stream.Position = 40 + 112;
                            if (blocks > 0 && r.ReadInt64() == ClockTag)
                            {
                                Covered = blocks * stride;
                                return true;
                            }
                        }
                    }
                }
                stream.Dispose();
            }
            if (!create) return false;
            Directory.CreateDirectory(Path.GetDirectoryName(file));
            string temp = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 131072))
                using (var w = new BinaryWriter(output))
                {
                    w.Write(size); w.Write(write); w.Write(created); w.Write(header);
                    w.Write(reader.Checkpoints(reader.Count));
                    var pending = new Block[32];
                    var spare = new Stack<Block>();
                    var block = new Block();
                    var source = new WaterfallOverview.Cursor(reader);
                    for (long i = 0; i < leaves; i++)
                    {
                        source.Fill(block, i * stride, (i + 1) * stride, token);
                        Write(w, block);
                        int level = 0;
                        while (pending[level] != null)
                        {
                            var prior = pending[level];
                            pending[level++] = null;
                            prior.Merge(block);
                            spare.Push(block);
                            block = prior;
                            Write(w, block);
                        }
                        pending[level] = block;
                        block = spare.Count > 0 ? spare.Pop() : new Block();
                    }
                }
                var current = new FileInfo(path);
                if (current.Length < size || current.CreationTimeUtc.Ticks != created ||
                    (current.Length == size && current.LastWriteTimeUtc.Ticks != write)) return false;
                if (File.Exists(file)) File.Replace(temp, file, null);
                else File.Move(temp, file);
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
            return Open(reader, false, token);
        }

        const long ClockTag = 0x315355454D495457;
        void Write(BinaryWriter output, Block b)
        {
            using (var w = new BinaryWriter(new MemoryStream(bytes, 0, 128, true)))
            {
                w.Write(b.Live); w.Write(b.Time); w.Write(b.TempTime); w.Write(b.DoseTime);
                w.Write(b.Temp); w.Write(b.Dose); w.Write(b.Event ?? "");
                // Use reserved bytes. Older wf4 caches have no exact clock.
                w.BaseStream.Position = 112;
                w.Write(ClockTag);
                w.Write(b.RecordedUs);
            }
            Buffer.BlockCopy(b.Counts, 0, bytes, 128, 65536);
            Buffer.BlockCopy(b.Peak, 0, bytes, 128 + 65536, 32768);
            Buffer.BlockCopy(hash.ComputeHash(bytes, 0, Payload), 0, bytes, Payload, 32);
            output.Write(bytes);
        }

        internal void Read(long leaf, int level, Block b)
        {
            long last = leaf + (1L << level) - 1;
            stream.Position = 40 + (Nodes(last) + level) * Record;
            int pos = 0;
            while (pos < Record)
            {
                int n = stream.Read(bytes, pos, Record - pos);
                if (n == 0) throw new EndOfStreamException();
                pos += n;
            }
            var check = hash.ComputeHash(bytes, 0, Payload);
            for (int i = 0; i < check.Length; i++)
            {
                if (check[i] == bytes[Payload + i]) continue;
                File.Delete(file);
                throw new IOException("Waterfall cache checksum");
            }
            using (var r = new BinaryReader(new MemoryStream(bytes, 0, 128, false)))
            {
                b.Live = r.ReadDouble(); b.Time = r.ReadInt64(); b.TempTime = r.ReadDouble(); b.DoseTime = r.ReadDouble();
                b.Temp = r.ReadDouble(); b.Dose = r.ReadDouble(); b.Event = r.ReadString();
                if (b.Event.Length == 0) b.Event = null;
                r.BaseStream.Position = 112;
                b.RecordedUs = r.ReadInt64() == ClockTag ? r.ReadInt64() : -1;
            }
            Buffer.BlockCopy(bytes, 128, b.Counts, 0, 65536);
            Buffer.BlockCopy(bytes, 128 + 65536, b.Peak, 0, 32768);
        }

        public void Dispose()
        {
            stream?.Dispose();
            hash.Dispose();
        }
    }
}
