using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;

namespace BecquerelMonitor
{
    // Irregular sources only. Use bounded memory, then spill chained hash buckets
    // to a private, delete-on-close file. The index never outlives one calculation.
    internal sealed class AswfIndex : IDisposable
    {
        const int Capacity = 32768;
        readonly Dictionary<ulong, long> memory = new Dictionary<ulong, long>();
        readonly CancellationToken token;
        FileStream stream;
        BinaryReader reader;
        BinaryWriter writer;

        internal AswfIndex(CancellationToken token) { this.token = token; }

        long Locate(ulong key, out long head)
        {
            ulong mix = unchecked((key ^ (key >> 32)) * 11400714819323198485UL);
            head = (long)(mix >> 44) * sizeof(long);
            stream.Position = head;
            long p = reader.ReadInt64();
            while (p != 0)
            {
                token.ThrowIfCancellationRequested();
                stream.Position = p;
                if (reader.ReadUInt64() == key) return p + 8;
                reader.ReadInt64(); // skip the stored value before following the bucket chain
                p = reader.ReadInt64();
            }
            return 0;
        }

        internal bool TryGetValue(ulong key, out long value)
        {
            if (stream == null) return memory.TryGetValue(key, out value);
            long head;
            long position = Locate(key, out head);
            value = position == 0 ? 0 : reader.ReadInt64();
            return position != 0;
        }

        internal void Put(ulong key, long value)
        {
            if (stream == null)
            {
                if (memory.Count < Capacity) { memory[key] = value; return; }
                stream = new FileStream(Path.GetTempFileName(), FileMode.Open, FileAccess.ReadWrite,
                    FileShare.None, 4096, FileOptions.DeleteOnClose | FileOptions.RandomAccess);
                stream.SetLength(1048576 * sizeof(long));
                reader = new BinaryReader(stream, Encoding.UTF8, true);
                writer = new BinaryWriter(stream, Encoding.UTF8, true);
                foreach (var pair in memory) { token.ThrowIfCancellationRequested(); Put(pair.Key, pair.Value); }
                memory.Clear();
            }
            long head;
            long position = Locate(key, out head);
            if (position != 0)
            {
                stream.Position = position;
                writer.Write(value);
                return;
            }
            stream.Position = head;
            long next = reader.ReadInt64();
            long record = stream.Length;
            stream.Position = head;
            writer.Write(record);
            stream.Position = record;
            writer.Write(key);
            writer.Write(value);
            writer.Write(next);
        }

        public void Dispose()
        {
            writer?.Dispose();
            reader?.Dispose();
            stream?.Dispose();
        }
    }
}
