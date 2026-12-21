using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading.Tasks;

namespace Aswf
{
    // The high byte-range lock is shared with the Python and Java SDKs.
    // The slots and the replaceable writer state are outside the immutable row stream.
    internal sealed class LiveLayout
    {
        internal const long LockByte = 1L << 62;
        internal const int BlockSize = 256;
        readonly int major;
        uint BlockMagic { get { return major == 8 ? 0x384b4c42U : 0x374b4c42U; } }
        readonly FileStream file;
        readonly long slots;
        readonly uint headerCrc;
        internal readonly long Start;
        internal long End, LastBlock;
        internal ulong Count;
        internal bool Closed;
        internal readonly bool HasState;
        internal byte[] State;
        byte[] interruptedState;
        internal LiveIdentities SavedIds;
        internal Dictionary<string, string> SavedUnits;
        internal long DroppedBytes;
        ulong generation;
        long confirmedEnd, confirmedBlock;
        ulong confirmedCount;

        LiveLayout(FileStream stream, long offset, uint crc, bool hasState, bool anchored, int major)
        {
            this.major = major;
            file = stream;
            HasState = hasState;
            Anchored = anchored;
            slots = offset;
            headerCrc = crc;
            Start = End = offset + 96;
        }

        static void Require(bool ok, string error)
        {
            if (!ok) throw new InvalidDataException(error);
        }

        byte[] Read(long pos, int size)
        {
            if (pos < 0 || size < 0) throw new InvalidDataException("Invalid address.");
            if (!VerifiedSnapshot || file.Position != pos) file.Position = pos;
            byte[] data = new byte[size];
            ReadExactly(data, 0, size);
            return data;
        }

        void ReadExactly(byte[] data, int offset, int end)
        {
            sequentialEnd = -1;
            while (offset < end)
            {
                int n = file.Read(data, offset, end - offset);
                if (n == 0) throw new EndOfStreamException();
                offset += n;
            }
        }

        internal static LiveLayout Create(FileStream file, long slots, uint crc, bool appendOnly, int major)
        {
            var layout = new LiveLayout(file, slots, crc, true, true, major) { AppendOnly = appendOnly };
            byte[] slot = layout.Slot(false, 0);
            file.Write(slot, 0, slot.Length);
            file.Write(new byte[48], 0, 48);
            file.Flush(true);
            return layout;
        }

        byte[] Slot(bool closed, ulong gen)
        {
            byte[] b = new byte[48];
            Encoding.ASCII.GetBytes((major == 8 ? "CKP8" : "CKP7")).CopyTo(b, 0);
            Format.U32(b, 4, closed ? 1U : 0U);
            Format.U64(b, 8, gen);
            Format.U64(b, 16, Count);
            Format.U64(b, 24, (ulong)End);
            Format.U64(b, 32, (ulong)LastBlock);
            Format.U32(b, 40, headerCrc);
            Format.U32(b, 44, Format.Crc(b, 0, 44));
            return b;
        }

        internal void Publish(bool closed)
        {
            Require(generation < long.MaxValue, "Checkpoint generation overflow.");
            ulong gen = generation + 1;
            byte[] b = Slot(closed, gen);
            file.Flush(true);
            if (!AppendOnly) file.Position = slots + (long)(gen & 1) * 48;
            else if (!closed) file.Position = End;
            file.Write(b, 0, b.Length);
            file.Flush(true);
            if (AppendOnly) End = file.Position;
            else file.Position = End;
            generation = gen;
            Closed = closed;
        }

        // Mask 31 keeps both initial slots immutable. End always points past the
        // verified prefix, including any publications following its last row.
        internal bool AppendOnly, PreviousClose, AmbiguousTail, AlternateGrid;
        internal bool VerifiedSnapshot { get; private set; }
        internal ulong ConfirmedRows { get { return confirmedCount; } }
        internal bool NeedsCheckpoint;
        Dictionary<long, long> closures;

        internal long AfterRow(long pos, ulong rows)
        {
            if (rows % BlockSize == 0 && pos < End) pos += 48;
            long next;
            return closures != null && closures.TryGetValue(pos, out next) ? next : pos;
        }

        bool Accept(long pos, long limit, byte[] expected, byte[] prefix = null, int have = 0)
        {
            int length = (int)Math.Min(limit - pos, expected.Length);
            // Preserve sequential read-ahead across checkpoints and block headers.
            byte[] actual = new byte[length];
            if (have != 0) Buffer.BlockCopy(prefix, 0, actual, 0, have);
            if (file.Position != pos + have) file.Position = pos + have;
            ReadExactly(actual, have, length);
            Match(actual, 0, expected);
            return length == expected.Length;
        }

        // A closed append-only chain never changes while its caller holds
        // continuous read protection. Share only the verified boundaries.
        // Each cursor gets its own stream, seek position and row scratch.
        internal sealed class ReadSnapshot
        {
            readonly long offset, end, last;
            readonly int major;
            readonly uint crc;
            readonly ulong rows, generation;
            readonly LiveIdentities ids;
            readonly Dictionary<string, string> units;
            readonly bool alternate;
            readonly Dictionary<long, long> closedRanges;

            internal ReadSnapshot(LiveLayout source)
            {
                Require(source.AppendOnly && source.Closed && source.DroppedBytes == 0,
                        "Expected a complete append-only recording.");
                major = source.major;
                offset = source.slots;
                crc = source.headerCrc;
                rows = source.Count;
                end = source.End;
                last = source.LastBlock;
                alternate = source.AlternateGrid;
                closedRanges = source.closures;
                generation = source.generation;
                ids = source.SavedIds;
                units = source.SavedUnits;
            }

            // Only after the caller has verified the entire old byte range
            // under a new read lease. Never mutate a published snapshot.
            internal LiveLayout Continue(FileStream input, long slots, uint header, int version)
            {
                Require(version == major && !input.CanWrite && input.Length > end && slots == offset && header == crc &&
                        ids != null && units != null, "Invalid append prefix.");
                var copy = new LiveIdentities { Session = ids.Session, Next = ids.Next };
                foreach (var run in ids.runs) copy.runs.Add(run.Key, run.Value);
                return new LiveLayout(input, offset, crc, true, true, major) {
                    AppendOnly = true, PreviousClose = true, generation = generation,
                    Count = rows, confirmedCount = rows, End = end, LastBlock = last,
                    AlternateGrid = alternate, SavedIds = copy, SavedUnits = new SensorUnits(units),
                    closures = closedRanges == null ? null : new Dictionary<long, long>(closedRanges)
                };
            }

            // Header and length checks alone do not prove identity. The caller
            // must also verify the file handle and continuous protection.
            internal LiveLayout Open(FileStream input, long slots, uint header, int version)
            {
                Require(version == major && !input.CanWrite && input.Length == end && slots == offset && header == crc,
                        "Recording changed since validation.");
                return new LiveLayout(input, offset, crc, true, true, major) {
                    AppendOnly = true, Closed = true, PreviousClose = true, VerifiedSnapshot = true,
                    Count = rows, confirmedCount = rows, End = end, LastBlock = last,
                    AlternateGrid = alternate, closures = closedRanges
                };
            }
        }

        // The producer alone reads the file and checks the ordered chain.
        // Payload checks can lag by at most eight batches (8 MiB of row data).
        // Each buffer belongs to one task until that task has joined.
        internal sealed class RowChecks
        {
            const int MaxLength = 4096;
            sealed class Batch
            {
                internal readonly byte[][] Data = new byte[BlockSize][];
                internal readonly ulong[] Indices = new ulong[BlockSize];
                internal readonly int[] Lengths = new int[BlockSize];
                internal readonly Spectrum Row = new Spectrum();
                internal int Count;
                internal Task Job;
            }

            readonly Action<ulong, byte[], int, Spectrum> validate;
            readonly Queue<Batch> pending = new Queue<Batch>();
            readonly int capacity;
            readonly Spectrum identity = new Spectrum();
            Batch current;

            // Skip clears the lowest set bit. Its target is an ancestor
            // of the preceding block, so at most 64 addresses are needed.
            readonly Stack<KeyValuePair<ulong, long>> links = new Stack<KeyValuePair<ulong, long>>();

            internal long SkipAddress(ulong number, long address)
            {
                ulong target = Skip(number);
                while (links.Count > 0 && links.Peek().Key > target) links.Pop();
                if (number != 0)
                    Require(links.Count != 0 && links.Peek().Key == target, "Missing block ancestor.");
                long skip = number == 0 ? 0 : links.Peek().Value;
                links.Push(new KeyValuePair<ulong, long>(number, address));
                return skip;
            }

            internal RowChecks(int workers, Action<ulong, byte[], int, Spectrum> validate)
            {
                capacity = Math.Min(8, workers);
                this.validate = validate;
            }

            void Validate(Batch batch)
            {
                for (int i = 0; i < batch.Count; i++)
                    validate(batch.Indices[i], batch.Data[i], batch.Lengths[i], batch.Row);
            }

            Batch Join()
            {
                Batch batch = pending.Dequeue();
                batch.Job.GetAwaiter().GetResult();
                batch.Count = 0;
                return batch;
            }

            internal Spectrum Defer(ulong index, byte[] bytes, int length)
            {
                // Sensor units, segment flags and grids affect the chain immediately.
                if (length > MaxLength || bytes[41] != 0 || Format.R16(bytes, 42) != 0) return null;
                if (current == null) current = pending.Count == capacity ? Join() : new Batch();
                int slot = current.Count++;
                if (current.Data[slot] == null) current.Data[slot] = new byte[MaxLength];
                Buffer.BlockCopy(bytes, 0, current.Data[slot], 0, length);
                current.Lengths[slot] = length;
                current.Indices[slot] = index;
                if (current.Count == BlockSize)
                {
                    Batch batch = current;
                    current = null;
                    batch.Job = Task.Run(() => Validate(batch));
                    pending.Enqueue(batch);
                }
                identity.Session = Format.R32(bytes, 32);
                identity.Sequence = Format.R32(bytes, 36);
                return identity;
            }

            internal void Finish()
            {
                if (current != null) Validate(current);
                while (pending.Count != 0) Join();
            }

            internal void Stop()
            {
                // On error or cancellation preserve the original exception.
                while (pending.Count != 0)
                {
                    try { pending.Dequeue().Job.Wait(); }
                    catch (AggregateException) { }
                }
            }
        }

        internal static LiveLayout OpenAppendOnly(FileStream file, long slots, uint crc, bool observe,
            bool recovery, Func<ulong, byte[], int, Spectrum> decode, IDictionary<string, object> meta, int channels,
            Action checkCancellation, int major, RowChecks checks = null, ReadSnapshot prefix = null)
        {
            var layout = new LiveLayout(file, slots, crc, true, true, major) { AppendOnly = true };
            long size = file.Length;
            Require(size >= layout.Start && size < LockByte, "Invalid recording length.");
            layout.Accept(slots, size, layout.Slot(false, 0));
            layout.Accept(slots + 48, size, new byte[48]);
            if (prefix != null) layout = prefix.Continue(file, slots, crc, major);
            try
            {
                layout.ScanAppendOnly(size, decode, meta, channels, checkCancellation, checks);
                if (checks != null) checks.Finish();
            }
            catch (Exception ex)
            {
                if (checks != null) checks.Stop();
                if (!observe || recovery || !(ex is InvalidDataException || ex is FormatException ||
                    ex is DecoderFallbackException || ex is OverflowException)) throw;
                // A failed batch may precede the producer's current position.
                // Discard all speculative state and locate the first bad byte
                // with the same ordered scan used by recovery.
                if (checks != null)
                    return OpenAppendOnly(file, slots, crc, observe, recovery, decode, meta, channels, checkCancellation, major);
                layout.AmbiguousTail = true;
            }
            layout.DroppedBytes = size - layout.End;
            layout.Closed = layout.PreviousClose && layout.End == size;
            Require(observe || layout.Closed, "Recording not completed.");
            return layout;
        }

        void ScanAppendOnly(long size, Func<ulong, byte[], int, Spectrum> decode,
                            IDictionary<string, object> meta, int channels, Action checkCancellation, RowChecks checks)
        {
            bool segment = (string)meta["kind"] == "segment";
            if (SavedIds == null) SavedIds = new LiveIdentities();
            if (SavedUnits == null) SavedUnits = new SensorUnits();
            int sensorBytes = UnitBytes(SavedUnits);
            byte[] buffer = new byte[4096];
            while (End < size)
            {
                if (checkCancellation != null) checkCancellation();
                if (NeedsCheckpoint)
                {
                    if (!Accept(End, size, Slot(false, generation + 1))) return;
                    End += 48;
                    generation++;
                    confirmedCount = Count;
                    NeedsCheckpoint = false;
                    continue;
                }
                Require(!PreviousClose || Count != 0, "Bytes after empty recording.");
                // Reuse the prefix on the common path. Rewinding a FileStream
                // for each row would discard its sequential read buffer.
                int head = (int)Math.Min(16, size - End);
                if (file.Position != End) file.Position = End;
                ReadExactly(buffer, 0, head);
                if (!PreviousClose && buffer[0] == 'S')
                {
                    byte[] state = Serialize(generation + 1, SavedIds, SavedUnits);
                    if (!Accept(End, size, state, buffer, head) ||
                        !Accept(End + state.Length, size, Slot(true, generation + 1))) return;
                    long next = End + state.Length + 48;
                    if (closures == null) closures = new Dictionary<long, long>();
                    closures.Add(End, next);
                    End = next;
                    PreviousClose = true;
                    generation++;
                    confirmedCount = Count;
                    continue;
                }

                long block = LastBlock, pos = End;
                if (Count % BlockSize == 0)
                {
                    ulong number = Count / BlockSize;
                    var header = NewBlock(number, LastBlock, checks == null ? (long?)null : checks.SkipAddress(number, pos));
                    if (!Accept(pos, size, header, buffer, head)) return;
                    block = pos;
                    pos += 32;
                    if (number != 0)
                    {
                        int have = pos < size ? 1 : 0;
                        ReadExactly(buffer, 0, have);
                        byte[] image = ExpectedImage(number, block, LastBlock, SavedIds, SavedUnits,
                            have != 0 && buffer[0] == 'S');
                        if (!Accept(pos, size, image, buffer, have)) return;
                        pos += image.Length;
                    }
                }
                if (pos != End)
                {
                    head = (int)Math.Min(16, size - pos);
                    if (file.Position != pos) file.Position = pos;
                    ReadExactly(buffer, 0, head);
                }
                int length = head == 16 ? RowSize(buffer) : 0;
                if (head < 16 || length > size - pos)
                {
                    TailSize(pos, Count, size);
                    CheckPartialRow(pos, size, segment, channels, decode, meta);
                    return;
                }
                if (length > buffer.Length) Array.Resize(ref buffer, length);
                ReadExactly(buffer, 16, length);
                Spectrum row = checks == null ? null : checks.Defer(Count, buffer, length);
                if (row == null) row = decode(Count, buffer, length);
                if (row.Fields.ContainsKey(8))
                {
                    int oldCount = SavedUnits.Count;
                    Format.CheckField(8, row.Fields[8], row.Counts.Length, false, meta, true, SavedUnits);
                    if (oldCount != SavedUnits.Count) sensorBytes = UnitBytes(SavedUnits);
                }
                SavedIds.Add(row, segment, sensorBytes);
                AlternateGrid |= row.Grid != 0;
                PreviousClose = false;
                Count++;
                LastBlock = block;
                End = pos + length;
                NeedsCheckpoint = Count % BlockSize == 0;
            }
        }

        // A v8 length includes X even if the cut precedes the codec byte.
        // Never discard an unverified, partially received TLV.
        static bool PossibleRawLength(int x, int major)
        {
            return x == 0 || (major == 8 && x >= 4 && x <= 65535);
        }

        void CheckPartialRow(long pos, long size, bool segment, int channels,
                             Func<ulong, byte[], int, Spectrum> decode, IDictionary<string, object> partialMetadata)
        {
            byte[] tail = Read(pos, (int)(size - pos));
            if (segment && Count != 0 && tail.Length > 32)
            {
                byte[] pair = new byte[8];
                Format.U32(pair, 0, SavedIds.Session);
                Format.U32(pair, 4, SavedIds.Next);
                Match(tail, 32, pair);
            }
            if (tail.Length >= 40)
                Require(!SavedIds.Contains((ulong)Format.R32(tail, 32) << 32 | Format.R32(tail, 36)),
                        "Duplicate partial row identity.");
            if (tail.Length >= 7 && tail.Length <= 40)
            {
                // No codec yet. Require a possible plain row on the default grid.
                int payload = tail[4] + (tail[5] << 8) + (tail[6] << 16) - 48;
                Require(PossibleRawLength(payload, major) || PossibleRawLength(payload - channels, major) ||
                        PossibleRawLength(payload - 2 * channels, major) ||
                        PossibleRawLength(payload - 4 * channels, major), "Unverified partial row length.");
            }
            if (tail.Length > 40)
            {
                int code = tail[40];
                Require(code == 0 || code == 1 || code == 2 || code == 4 || code == 64, "Invalid partial codec.");
                int length = RowSize(tail);
                if (tail.Length >= length - 4)
                {
                    // Only the CRC is short. Validate the entire body as an ordinary row.
                    byte[] full = new byte[length];
                    tail.CopyTo(full, 0);
                    Format.U32(full, length - 4, Format.Crc(full, 0, length - 4));
                    Match(tail, 0, full);
                    Spectrum row = decode(Count, full, length);
                    if (segment && Count != 0) LiveIdentities.CheckFlags(row);
                    if (row.Fields.ContainsKey(8))
                        Format.CheckField(8, row.Fields[8], row.Counts.Length, false, partialMetadata,
                                          true, new SensorUnits(SavedUnits));
                }
                else
                {
                    // Do not discard partly available extensions, inline grids or
                    // compressed payloads whose validity cannot be established.
                    Require(tail.Length < 42 || tail[41] == 0, "Unverified partial grid.");
                    int x = length - 48 - code * channels;
                    Require(code != 64 && PossibleRawLength(x, major) && tail.Length <= 44 + code * channels,
                            "Unverified partial fields or compressed payload.");
                    if (tail.Length > 42) Match(tail, 42, new byte[] { (byte)x, (byte)(x >> 8) });
                }
            }
            CheckAmbiguity(tail, 0);
        }

        internal static LiveLayout Open(FileStream file, long offset, uint crc, bool observe, bool hasState, bool anchored, bool recovery, int major)
        {
            var layout = new LiveLayout(file, offset, crc, hasState, anchored, major);
            // Capture slots first. An append between this read and Length can only
            // extend the immutable prefix. Never read an unbounded moving EOF.
            byte[] slots = layout.Read(offset, 96);
            long size = file.Length;
            bool found = false;
            int validSlots = 0;
            for (int pos = 0; pos <= 48; pos += 48)
            {
                if (Format.Crc(slots, pos, 44) != Format.R32(slots, pos + 44)) continue;
                ulong gen = Format.R64(slots, pos + 8);
                Require(Encoding.ASCII.GetString(slots, pos, 4) == (major == 8 ? "CKP8" : "CKP7") &&
                        Format.R32(slots, pos + 40) == crc && Format.R32(slots, pos + 4) <= 1 &&
                        gen <= long.MaxValue && gen % 2 == (ulong)(pos / 48), "Invalid checkpoint.");
                ++validSlots;
                if (found && gen <= layout.generation) continue;
                found = true;
                layout.generation = gen;
                layout.Closed = Format.R32(slots, pos + 4) == 1;
                layout.Count = Format.R64(slots, pos + 16);
                layout.End = unchecked((long)Format.R64(slots, pos + 24));
                layout.LastBlock = unchecked((long)Format.R64(slots, pos + 32));
            }
            Require(found && layout.End >= layout.Start && layout.End <= size && size < LockByte &&
                    layout.Count <= (ulong)(layout.End - layout.Start) / 48, "Missing or damaged checkpoint.");
            if (layout.Count == 0)
                Require(layout.LastBlock == 0 && layout.End == layout.Start, "Invalid empty checkpoint.");
            else
                layout.Block(layout.LastBlock, (layout.Count - 1) / BlockSize);
            layout.confirmedEnd = layout.End;
            layout.confirmedBlock = layout.LastBlock;
            layout.confirmedCount = layout.Count;
            // The newer OPEN slot can have a damaged CRC after an append.
            // Only explicit recovery may accept a complete successor row
            // instead of the previous CLOSED trailer. VerifyLive follows.
            if (hasState && layout.Closed && recovery && validSlots == 1 && size - layout.End >= 4 &&
                Encoding.ASCII.GetString(layout.Read(layout.End, 4)) ==
                    (layout.Count % BlockSize == 0 ? (major == 8 ? "BLK8" : "BLK7") : (major == 8 ? "ROW8" : "ROW7")))
            {
                layout.Closed = false;
                layout.ScanTail(size, recovery);
                Require(layout.Count > layout.confirmedCount && layout.interruptedState == null,
                        "Unconfirmed successor to closed checkpoint.");
                return layout;
            }
            if (hasState && layout.Closed)
            {
                Require(size - layout.End >= 64 && size - layout.End <= StateLimit, "Missing writer state.");
                layout.State = layout.Read(layout.End, (int)(size - layout.End));
                layout.ParseState();
                return layout;
            }
            layout.Closed &= layout.End == size;
            Require(observe || layout.Closed, "Recording not completed.");
            if (layout.End < size) layout.ScanTail(size, recovery);
            return layout;
        }

        static ulong Skip(ulong block) { return block & (block - 1); }

        byte[] Block(long at, ulong number)
        {
            Require(at >= Start && at <= End - 32, "Block address.");
            byte[] b = Read(at, 32);
            Require(Format.R32(b, 0) == BlockMagic && Format.R64(b, 4) == number &&
                    Format.Crc(b, 0, 28) == Format.R32(b, 28), "Invalid block header.");
            long prev = (long)Format.R64(b, 12), skip = (long)Format.R64(b, 20);
            Require(number == 0 ? at == Start && prev == 0 && skip == 0 :
                    Start <= skip && skip <= prev && prev < at, "Invalid block links.");
            return b;
        }

        // The protected snapshot already checked every skip target and state
        // against the complete history. Keep checking the block and state CRCs
        // here without walking back through that history for each 256 rows.
        internal long NextOverviewBlock(ulong number, long address, long previous)
        {
            byte[] header = Block(address, number);
            Require(Format.R64(header, 12) == (ulong)previous, "Incorrect block chain.");
            return address + 32 + (number == 0 ? 0 : ImageAt(address, End).Length);
        }

        long Find(ulong target, ulong block, long address)
        {
            long previous;
            return Find(target, block, address, out previous);
        }

        internal long Find(ulong target, ulong block, long address, out long previous)
        {
            Require(target <= block, "Block range.");
            for (;;)
            {
                byte[] b = Block(address, block);
                if (block == target)
                {
                    previous = (long)Format.R64(b, 12);
                    return address;
                }
                bool jump = Skip(block) >= target;
                address = (long)Format.R64(b, jump ? 20 : 12);
                block = jump ? Skip(block) : block - 1;
            }
        }

        internal byte[] NewBlock(ulong number, long previous, long? knownSkip = null)
        {
            byte[] b = new byte[32];
            Format.U32(b, 0, BlockMagic);
            Format.U64(b, 4, number);
            Format.U64(b, 12, (ulong)previous);
            if (number != 0)
                Format.U64(b, 20, (ulong)(knownSkip ?? Find(Skip(number), number - 1, previous)));
            Format.U32(b, 28, Format.Crc(b, 0, 28));
            return b;
        }

        static void Match(byte[] data, int at, byte[] expected)
        {
            for (int i = 0; i < expected.Length && i + at < data.Length; ++i)
                Require(data[at + i] == expected[i], "Unexpected bytes in recording.");
        }

        // The stream already buffers sequential reads. Seeking to the current
        // position discards that buffer on .NET Framework. On a private
        // snapshot even querying Position checks the exposed OS handle.
        // Any other read (including interleaved slices) invalidates the hint.
        byte[] rowBuffer;
        long sequentialEnd = -1;

        internal int ReadRow(long pos, ulong index, bool selected, out byte[] data)
        {
            Require(pos >= Start && pos <= End - 48, "Row position.");
            if (rowBuffer == null) rowBuffer = new byte[4096];
            if (sequentialEnd != pos && file.Position != pos) file.Position = pos;
            ReadExactly(rowBuffer, 0, 16);
            Require(Format.R32(rowBuffer, 0) == Format.RowMagic(major) && Format.R64(rowBuffer, 8) == index,
                    "Unexpected row prefix.");
            int size = RowSize(rowBuffer);
            Require(size <= End - pos, "Truncated row.");
            data = rowBuffer;
            if (size > data.Length)
            {
                // Seek past large unselected payloads. Never retain a large row.
                if (!selected) return size;
                data = new byte[size];
                Buffer.BlockCopy(rowBuffer, 0, data, 0, 16);
            }
            ReadExactly(data, 16, size);
            if (VerifiedSnapshot) sequentialEnd = pos + size;
            return size;
        }

        static int RowSize(byte[] header)
        {
            uint n = Format.R32(header, 4);
            Require(n >= 48 && n <= 327727, "Invalid row length.");
            return (int)n;
        }

        int TailSize(long pos, ulong index, long limit)
        {
            Require(pos >= Start && pos <= limit, "Row position.");
            long left = limit - pos;
            byte[] header = Read(pos, (int)Math.Min(16, left));
            Match(header, 0, Encoding.ASCII.GetBytes((major == 8 ? "ROW8" : "ROW7")));
            byte[] number = new byte[8];
            Format.U64(number, 0, index);
            Match(header, 8, number);
            if (header.Length < 8)
            {
                if (header.Length == 7)
                {
                    int low = Format.R16(header, 4) + (header[6] << 16);
                    Require(low >= 48 && low <= 327727, "Impossible partial row length.");
                }
                return 0;
            }
            int n = RowSize(header);
            if (left < n)
            {
                if (left >= 44)
                {
                    int extra = Format.R16(Read(pos + 42, 2), 0);
                    Require(n >= 48 + extra && n <= 48 + extra + 4*65536, "Invalid row fields length.");
                }
                return 0;
            }
            return n;
        }

        // Each nonzero block starts with the state immediately before its
        // first row. The block number replaces the mutable CKP7 generation.
        internal readonly bool Anchored;
        internal bool RefreshBeforeAppend;
        ulong pendingNumber;
        int pendingRowOffset;
        byte[] pendingImage;

        LiveLayout Boundary(ulong number, long address, long previous)
        {
            return new LiveLayout(file, slots, headerCrc, true, true, major) {
                generation = number, Count = number * BlockSize, End = address, LastBlock = previous
            };
        }

        int ImageLength(byte[] head)
        {
            string tag = Encoding.ASCII.GetString(head, 0, 4);
            uint n = Format.R32(head, 4);
            Require((tag == (major == 8 ? "STA8" : "STA7") || tag == (major == 8 ? "DIF8" : "DIF7")) &&
                    n >= (tag == (major == 8 ? "STA8" : "STA7") ? 64 : 84) && n <= StateLimit, "Invalid block state size.");
            return (int)n;
        }

        byte[] ImageAt(long block, long limit)
        {
            Require(block >= Start && block <= limit - 40, "Short block state.");
            byte[] head = new byte[8];
            if (file.Position != block + 32) file.Position = block + 32;
            ReadExactly(head, 0, 8);
            int length = ImageLength(head);
            Require(length <= limit - block - 32, "Truncated block state.");
            byte[] image = new byte[length];
            Buffer.BlockCopy(head, 0, image, 0, 8);
            ReadExactly(image, 8, length);
            Require(Format.Crc(image, 0, length-4) == Format.R32(image, length-4), "Block state CRC.");
            return image;
        }

        // A difference always points directly to a full image in an earlier
        // block of this chain. Following another difference is forbidden.
        byte[] BaseImage(long address, ulong number, long reference)
        {
            Require(reference >= Start && reference <= address - 96, "Invalid state reference.");
            ulong basis = Format.R64(Read(reference, 12), 4);
            Require(basis > 0 && basis < number && Find(basis, number, address) == reference,
                    "Unrelated state reference.");
            byte[] image = ImageAt(reference, address);
            Require(image[0] == 'S', "Chained state reference.");
            long previous = (long)Format.R64(Block(reference, basis), 12);
            var prior = Boundary(basis, reference, previous);
            prior.State = image;
            prior.ParseState();
            return image;
        }

        byte[] Compact(byte[] full, byte[] basis, long reference)
        {
            int overlap = Math.Min(full.Length, basis.Length) - 64;
            int p = 0, s = 0;
            while (p < overlap && full[60+p] == basis[60+p]) ++p;
            while (s < overlap-p && full[full.Length-5-s] == basis[basis.Length-5-s]) ++s;
            if (p+s <= 20) return full;
            byte[] diff = new byte[full.Length + 20 - p - s];
            Encoding.ASCII.GetBytes((major == 8 ? "DIF8" : "DIF7")).CopyTo(diff, 0);
            Format.U32(diff, 4, (uint)diff.Length);
            Buffer.BlockCopy(full, 8, diff, 8, 52);
            Format.U64(diff, 60, (ulong)reference);
            Format.U32(diff, 68, (uint)p);
            Format.U32(diff, 72, (uint)s);
            Buffer.BlockCopy(full, 60+p, diff, 76, diff.Length-84);
            Buffer.BlockCopy(full, full.Length-4, diff, diff.Length-8, 4);
            Format.U32(diff, diff.Length-4, Format.Crc(diff, 0, diff.Length-4));
            return diff;
        }

        byte[] Expand(byte[] image, ulong number, long address)
        {
            if (image[0] == 'S') return image;
            long reference = (long)Format.R64(image, 60);
            byte[] basis = BaseImage(address, number, reference);
            long left = Format.R32(image, 68), right = Format.R32(image, 72);
            long n = image.Length - 20 + left + right;
            Require(left+right > 20 && left+right <= basis.Length-64 && n <= StateLimit,
                    "Invalid state spans.");
            int p = (int)left, s = (int)right;
            byte[] full = new byte[(int)n];
            Encoding.ASCII.GetBytes((major == 8 ? "STA8" : "STA7")).CopyTo(full, 0);
            Format.U32(full, 4, (uint)n);
            Buffer.BlockCopy(image, 8, full, 8, 52);
            Buffer.BlockCopy(basis, 60, full, 60, p);
            Buffer.BlockCopy(image, 76, full, 60+p, image.Length-84);
            Buffer.BlockCopy(basis, basis.Length-4-s, full, full.Length-4-s, s);
            Buffer.BlockCopy(image, image.Length-8, full, full.Length-4, 4);
            Require(System.Linq.Enumerable.SequenceEqual(Compact(full, basis, reference), image),
                    "Noncanonical block state.");
            return full;
        }

        internal byte[] NewImage(ulong number, long address, long previous,
                                 LiveIdentities ids, Dictionary<string, string> units)
        {
            if (!Anchored || number == 0) return null;
            byte[] full = Boundary(number, address, previous).Serialize(number, ids, units);
            if (number == 1 || full.Length <= 84) return full;
            byte[] prior = ImageAt(previous, address);
            long reference = prior[0] == 'S' ? previous : (long)Format.R64(prior, 60);
            byte[] basis;
            if (reference == previous)
            {
                var old = Boundary(number-1, previous, (long)Format.R64(Block(previous, number-1), 12));
                old.State = prior;
                old.ParseState();
                basis = prior;
            }
            else basis = BaseImage(previous, number-1, reference);
            return Compact(full, basis, reference);
        }

        // The C writer in PR 44 always emits a full state, even when a DIF7
        // would be shorter after sequence wrap. Compare every byte in either case.
        byte[] ExpectedImage(ulong number, long address, long previous, LiveIdentities ids,
                             Dictionary<string, string> units, bool full)
        {
            return AppendOnly && full ? Boundary(number, address, previous).Serialize(number, ids, units)
                        : NewImage(number, address, previous, ids, units);
        }

        // The caller has just validated BLK7 via Find or compared it to NewBlock.
        internal long RowStart(ulong number, long address, long previous,
                               LiveIdentities ids, Dictionary<string, string> units)
        {
            if (!Anchored || number == 0) return address+32;
            byte[] image = ImageAt(address, End);
            if (ids != null)
                Require(System.Linq.Enumerable.SequenceEqual(image, ExpectedImage(number, address, previous, ids, units, image[0] == 'S')),
                        "Block state disagrees with row history.");
            else
            {
                var start = Boundary(number, address, previous);
                start.State = Expand(image, number, address);
                start.ParseState();
            }
            return address + 32 + image.Length;
        }

        internal ulong RestoreBlock(out LiveIdentities ids, out Dictionary<string, string> units)
        {
            ids = new LiveIdentities();
            units = new SensorUnits();
            if (confirmedCount <= BlockSize) return 0;
            ulong b = (confirmedCount-1) / BlockSize;
            byte[] header = Block(confirmedBlock, b);
            long previous = (long)Format.R64(header, 12);
            Block(previous, b-1);
            Require(System.Linq.Enumerable.SequenceEqual(header, NewBlock(b, previous)),
                    "Invalid checkpoint block links.");
            var start = Boundary(b, confirmedBlock, previous);
            start.State = Expand(ImageAt(confirmedBlock, confirmedEnd), b, confirmedBlock);
            start.ParseState();
            ids = start.SavedIds;
            units = start.SavedUnits;
            return b * BlockSize;
        }

        internal void CheckPendingImage(LiveIdentities ids, Dictionary<string, string> units)
        {
            if (pendingImage == null) return;
            byte[] expected = NewImage(pendingNumber, End, LastBlock, ids, units);
            Require(pendingImage.Length <= expected.Length, "Overlong partial state.");
            Match(pendingImage, 0, expected);
        }

        void ScanTail(long size, bool recovery)
        {
            while (End < size)
            {
                if (HasState && Read(End, 1)[0] == (byte)'S')
                {
                    Require(size - End <= StateLimit, "Oversized writer state.");
                    interruptedState = Read(End, (int)(size - End));
                    Match(interruptedState, 0, Encoding.ASCII.GetBytes((major == 8 ? "STA8" : "STA7")));
                    break;
                }
                long row = End, block = LastBlock;
                if (Count % BlockSize == 0)
                {
                    byte[] expected = NewBlock(Count / BlockSize, LastBlock);
                    byte[] actual = Read(End, (int)Math.Min(32, size - End));
                    Match(actual, 0, expected);
                    if (actual.Length != 32) break;
                    block = End;
                    row += 32;
                    pendingRowOffset = 32;
                    if (Anchored && Count != 0)
                    {
                        pendingNumber = Count / BlockSize;
                        int head = (int)Math.Min(8, size-row);
                        pendingImage = Read(row, head);
                        if (head < 8) break;
                        int length = ImageLength(pendingImage);
                        pendingImage = Read(row, (int)Math.Min(length, size-row));
                        if (pendingImage.Length < length) { pendingRowOffset += pendingImage.Length; break; }
                        Require(Format.Crc(pendingImage, 0, length-4) == Format.R32(pendingImage, length-4),
                                "Uncommitted block state CRC.");
                        pendingRowOffset += length;
                        row += length;
                    }
                }
                int n = TailSize(row, Count, size);
                if (n == 0) break;
                byte[] data = Read(row, n);
                Require(Format.Crc(data, 0, n - 4) == Format.R32(data, n - 4), "Uncommitted row CRC.");
                pendingImage = null;
                pendingRowOffset = 0;
                LastBlock = block;
                End = row + n;
                Count++;
            }
            DroppedBytes = size - End;
            RefreshBeforeAppend = Anchored && recovery && Count != confirmedCount;
        }

        // A corrupted length could make a short row in the middle look like
        // a torn final row. A nested valid record is a reason to refuse repair,
        // never a starting point from which to salvage arbitrary bytes.
        bool PossibleNextRecord(byte[] tail, int at)
        {
            if (at == tail.Length) return true;
            string magic = tail[at] == 'R' ? (major == 8 ? "ROW8" : "ROW7") : tail[at] == 'B' ? (major == 8 ? "BLK8" : "BLK7") : tail[at] == 'C' ? (major == 8 ? "CKP8" : "CKP7") : (major == 8 ? "STA8" : "STA7");
            for (int i = 0; i < 4 && at+i < tail.Length; ++i)
                if (tail[at+i] != magic[i]) return false;
            return true;
        }

        internal void CheckRepair()
        {
            if (AppendOnly)
            {
                Require(!AmbiguousTail, "Ambiguous recording tail.");
                return;
            }
            if (interruptedState != null || DroppedBytes < 48) return;
            byte[] tail = Read(End, checked((int)DroppedBytes));
            CheckAmbiguity(tail, pendingRowOffset);
        }

        void CheckAmbiguity(byte[] tail, int row)
        {
            // The damaged row may be followed by just a prefix of the next record.
            if (tail.Length - row < 48) return;
            uint originalLength = Format.R32(tail, row + 4);
            for (int end = row + 48; end <= tail.Length; ++end)
            {
                if (!PossibleNextRecord(tail, end)) continue;
                Format.U32(tail, row + 4, (uint)(end - row));
                Require(Format.Crc(tail, row, end - row - 4) != Format.R32(tail, end - 4),
                        "Ambiguous final row length. No data removed.");
            }
            Format.U32(tail, row + 4, originalLength);
            for (int i = row + 1; i <= tail.Length - 48; ++i)
            {
                if (Format.R32(tail, i) != Format.RowMagic(major)) continue;
                uint size = Format.R32(tail, i + 4);
                if (size >= 48 && size <= tail.Length - i &&
                    Format.Crc(tail, i, (int)size - 4) == Format.R32(tail, i + (int)size - 4))
                    throw new InvalidDataException("Ambiguous tail. No data removed.");
            }
        }

        internal const int StateLimit = 4194304;
        static readonly Encoding Utf8 = new UTF8Encoding(false, true);

        internal static int UnitBytes(Dictionary<string, string> units)
        {
            long length = 0;
            foreach (var pair in units)
                length += 8L + Utf8.GetByteCount(pair.Key) + Utf8.GetByteCount(pair.Value);
            Require(length <= StateLimit - 64, "Writer state too large.");
            return (int)length;
        }

        static int CompareNames(byte[] left, byte[] right)
        {
            for (int i = 0; i < Math.Min(left.Length, right.Length); ++i)
                if (left[i] != right[i]) return left[i] - right[i];
            return left.Length - right.Length;
        }

        byte[] Serialize(ulong gen, LiveIdentities ids, Dictionary<string, string> units)
        {
            int length = 64 + ids.runs.Count * 12 + UnitBytes(units);
            Require(length <= StateLimit && gen <= long.MaxValue && End < LockByte - length,
                    "Writer state out of bounds.");
            var b = new byte[length];
            Encoding.ASCII.GetBytes((major == 8 ? "STA8" : "STA7")).CopyTo(b, 0);
            Format.U32(b, 4, (uint)length);
            Format.U32(b, 8, headerCrc);
            Format.U64(b, 12, gen);
            Format.U64(b, 20, Count);
            Format.U64(b, 28, (ulong)End);
            Format.U64(b, 36, (ulong)LastBlock);
            if (Count != 0)
            {
                Format.U32(b, 44, ids.Session);
                Format.U32(b, 48, unchecked(ids.Next - 1));
            }
            Format.U32(b, 52, (uint)ids.runs.Count);
            Format.U32(b, 56, (uint)units.Count);
            int p = 60;
            foreach (var run in ids.runs)
            {
                Format.U32(b, p, (uint)(run.Key >> 32));
                Format.U32(b, p + 4, unchecked((uint)run.Key));
                Format.U32(b, p + 8, unchecked((uint)run.Value));
                p += 12;
            }
            var fields = new List<KeyValuePair<byte[], byte[]>>();
            foreach (var pair in units)
                fields.Add(new KeyValuePair<byte[], byte[]>(Utf8.GetBytes(pair.Key), Utf8.GetBytes(pair.Value)));
            fields.Sort((x, y) => CompareNames(x.Key, y.Key));
            foreach (var pair in fields)
            {
                Format.U32(b, p, (uint)pair.Key.Length);
                Format.U32(b, p + 4, (uint)pair.Value.Length);
                pair.Key.CopyTo(b, p + 8);
                pair.Value.CopyTo(b, p + 8 + pair.Key.Length);
                p += 8 + pair.Key.Length + pair.Value.Length;
            }
            Format.U32(b, p, Format.Crc(b, 0, p));
            return b;
        }

        void ParseState()
        {
            var b = State;
            int stop = b.Length - 4;
            Require(Encoding.ASCII.GetString(b, 0, 4) == (major == 8 ? "STA8" : "STA7") && Format.R32(b, 4) == b.Length &&
                    Format.R32(b, 8) == headerCrc && Format.R64(b, 12) == generation &&
                    Format.R64(b, 20) == Count && Format.R64(b, 28) == (ulong)End &&
                    Format.R64(b, 36) == (ulong)LastBlock && Format.R32(b, stop) == Format.Crc(b, 0, stop),
                    "Writer state checksum or checkpoint mismatch.");
            uint n = Format.R32(b, 52), m = Format.R32(b, 56);
            Require(n <= 65536 && m <= 65536 && 60 + n * 12 + m * 10 <= stop, "Writer state counts.");
            var ids = new LiveIdentities();
            ulong total = 0, previous = 0;
            int p = 60;
            for (int i = 0; i < n; ++i, p += 12)
            {
                ulong session = (ulong)Format.R32(b, p) << 32;
                ulong first = session | Format.R32(b, p + 4), last = session | Format.R32(b, p + 8);
                Require(first <= last && (i == 0 || (first > previous &&
                    (first >> 32 != previous >> 32 || first - previous > 1))), "Invalid identity intervals.");
                ids.runs.Add(first, last);
                previous = last;
                total += last - first + 1;
            }
            uint sessionId = Format.R32(b, 44), seq = Format.R32(b, 48);
            Require(total == Count, "Identity count mismatch.");
            if (Count == 0)
                Require(sessionId == 0 && seq == 0 && m == 0, "Invalid empty writer state.");
            else
            {
                Require(ids.Contains(((ulong)sessionId << 32) | seq), "Missing last identity.");
                ids.Session = sessionId;
                ids.Next = unchecked(seq + 1);
            }
            var units = new SensorUnits();
            byte[] prior = null;
            for (int i = 0; i < m; ++i)
            {
                Require(p <= stop - 8, "Short sensor entry.");
                uint k = Format.R32(b, p), v = Format.R32(b, p + 4);
                p += 8;
                Require(k != 0 && v != 0 && k <= 65536 && v <= 65536 && (long)k + v <= stop - p, "Invalid sensor entry.");
                var key = new byte[k];
                Buffer.BlockCopy(b, p, key, 0, (int)k);
                Require(prior == null || CompareNames(prior, key) < 0, "Sensor name order.");
                prior = key;
                try { units.Register(Utf8.GetString(key), Utf8.GetString(b, p + (int)k, (int)v)); }
                catch (DecoderFallbackException e) { throw new InvalidDataException("Invalid sensor UTF-8.", e); }
                p += (int)(k + v);
            }
            Require(p == stop, "Extra writer state.");
            SavedIds = ids;
            SavedUnits = units;
        }

        internal void CheckLastLinks()
        {
            if (Count <= BlockSize) return;
            ulong number = (Count - 1) / BlockSize;
            byte[] b = Block(LastBlock, number);
            long previous = (long)Format.R64(b, 12);
            Block(previous, number - 1);
            Require(System.Linq.Enumerable.SequenceEqual(b, NewBlock(number, previous)), "Bad last block links.");
        }

        internal void CheckState(LiveIdentities ids, Dictionary<string, string> units)
        {
            if (State != null)
                Require(System.Linq.Enumerable.SequenceEqual(State, Serialize(generation, ids, units)),
                        "Writer state disagrees with row history.");
        }

        internal void CheckInterruptedState(LiveIdentities ids, Dictionary<string, string> units)
        {
            if (interruptedState == null) return;
            // During close the trailer belongs to the next slot. During reopen
            // the old trailer can survive publication of OPEN at the same end.
            if (generation < long.MaxValue && IsPrefix(Serialize(generation + 1, ids, units))) return;
            Require(generation != 0 && Count == confirmedCount &&
                    IsPrefix(Serialize(generation - 1, ids, units)), "Invalid interrupted writer state.");
        }

        bool IsPrefix(byte[] expected)
        {
            if (interruptedState.Length > expected.Length) return false;
            for (int i = 0; i < interruptedState.Length; ++i)
                if (expected[i] != interruptedState[i]) return false;
            return true;
        }

        internal void WriteState(LiveIdentities ids, Dictionary<string, string> units)
        {
            byte[] b = Serialize(generation + 1, ids, units);
            file.Position = End;
            file.Write(b, 0, b.Length);
        }

        internal void VerifyBoundary(ulong count, long end, long block)
        {
            if (!AppendOnly && count == confirmedCount)
                Require(end == confirmedEnd && block == confirmedBlock, "Checkpoint chain mismatch.");
            if (count == Count)
                Require(end == End && block == LastBlock, "Unexpected recording end.");
        }
    }

    // Track runs, not individual rows. Fragmented input fails at a defined budget.
    internal sealed class LiveIdentities
    {
        internal readonly SortedList<ulong, ulong> runs = new SortedList<ulong, ulong>();
        internal uint Session = 1, Next;
        internal static void CheckFlags(Spectrum row)
        {
            byte[] flags;
            if ((row.Fields.TryGetValue(4, out flags) || row.Fields.TryGetValue(0x800a, out flags))
                && (Format.R16(flags, 0) & 0x00b0) != 0)
                throw new InvalidDataException("Unexpected segment flags.");
        }

        internal bool Contains(ulong id)
        {
            int i = UpperBound(id);
            return i > 0 && runs.Values[i - 1] >= id;
        }

        int UpperBound(ulong id)
        {
            int lo = 0, hi = runs.Count;
            while (lo < hi)
            {
                int mid = (lo + hi) / 2;
                if (runs.Keys[mid] <= id) lo = mid + 1;
                else hi = mid;
            }
            return lo;
        }

        internal void Add(Spectrum row, bool segment, int unitBytes = 0)
        {
            if (segment && runs.Count != 0)
            {
                if (Session != row.Session || Next != row.Sequence)
                    throw new InvalidDataException("Non-contiguous segment.");
                CheckFlags(row);
            }
            ulong id = ((ulong)row.Session << 32) | row.Sequence;
            int lo = UpperBound(id);
            if (lo > 0 && runs.Values[lo - 1] >= id)
                throw new InvalidDataException("Duplicate live session and sequence.");
            bool left = lo > 0 && row.Sequence != 0 && runs.Values[lo - 1] == id - 1;
            bool right = lo < runs.Count && row.Sequence != uint.MaxValue && runs.Keys[lo] == id + 1;
            int intervals = runs.Count + 1 - (left ? 1 : 0) - (right ? 1 : 0);
            if (intervals > 65536 || 64L + intervals * 12L + unitBytes > LiveLayout.StateLimit)
                throw new InvalidDataException("Recording identity budget exceeded.");
            ulong last = right ? runs.Values[lo] : id;
            if (right) runs.RemoveAt(lo);
            if (left) runs[runs.Keys[lo - 1]] = last;
            else runs.Add(id, last);
            Session = row.Session;
            Next = unchecked(row.Sequence + 1);
        }
    }

    public sealed partial class AswfReader
    {
        internal readonly LiveLayout live;
        public bool IsComplete { get { return live == null || live.Closed; } }
        public long IncompleteTailBytes { get { return live == null ? 0 : live.DroppedBytes; } }

        public ulong ConfirmedRowCount { get { return live == null ? rowCount : live.ConfirmedRows; } }
        public long TailOffset { get { return live == null ? stream.Length : live.End; } }
        public bool HasAmbiguousTail { get { return live != null && live.AmbiguousTail; } }

        public static AswfReader OpenLive(string path) { return new AswfReader(path, true); }

        IEnumerable<Spectrum> ReadLiveRange(ulong first, ulong stop, LiveIdentities ids = null,
                                            Dictionary<string, string> units = null, uint[] buffer = null, G64Sum sum = null)
        {
            if (first == stop) yield break;
            // This scratch row is consumed synchronously, like the channel
            // buffer. Never share it with public, export or recovery readers.
            Spectrum plain = live.VerifiedSnapshot && sum != null && buffer != null ? new Spectrum() : null;
            ulong group = first / LiveLayout.BlockSize;
            long block = 0, pos = live.Start;
            if (first != 0)
            {
                long previous;
                block = live.Find(group, (rowCount - 1) / LiveLayout.BlockSize, live.LastBlock, out previous);
                pos = live.RowStart(group, block, previous, null, null);
            }
            ulong i = group * LiveLayout.BlockSize;
            if (first == 0) live.VerifyBoundary(0, pos, 0);
            for (; i < stop; ++i)
            {
                if (i % LiveLayout.BlockSize == 0 && (first == 0 || i > first))
                {
                    ulong number = i / LiveLayout.BlockSize;
                    long previous = block;
                    block = pos;
                    if (plain != null) pos = live.NextOverviewBlock(number, block, previous);
                    else
                    {
                        if (pos > live.End - 32 || !System.Linq.Enumerable.SequenceEqual(
                                At(pos, 32), live.NewBlock(number, previous)))
                            throw new InvalidDataException("Incorrect block chain.");
                        pos = live.RowStart(number, block, previous, ids, units);
                    }
                }
                byte[] data;
                int n = live.ReadRow(pos, i, i >= first, out data);
                long next = pos + n;
                if (live.AppendOnly) next = live.AfterRow(next, i + 1);
                live.VerifyBoundary(i + 1, next, block);
                if (i >= first) yield return DecodeRow(i, data, n, buffer, sum, plain: plain);
                pos = next;
            }
        }

        internal IEnumerable<Spectrum> VerifyLive(LiveIdentities ids, Dictionary<string, string> units,
                                                   ulong first = 0, uint[] buffer = null, G64Sum sum = null)
        {
            // A private synchronous consumer can aggregate while validating the
            // entire stream. Direct rows have no materialized Counts array.
            foreach (Spectrum row in ReadLiveRange(first, rowCount, ids, units, buffer, sum))
            {
                ids.Add(row, (string)metadata["kind"] == "segment");
                if (row.Fields.ContainsKey(8))
                    Format.CheckField(8, row.Fields[8], sum != null && sum.Added ? sum.Counts.Length : row.Counts.Length,
                                      false, metadata, true, units);
                if (units.Count > 65536) throw new InvalidDataException("Sensor budget exceeded.");
                yield return row;
            }
            live.CheckState(ids, units);
            live.CheckPendingImage(ids, units);
        }

        internal static void CheckSegment(LiveIdentities ids, ulong rowCount)
        {
            if (rowCount != 0)
            {
                if (rowCount > 1UL << 32) throw new InvalidDataException("Segment too long.");
                uint start = unchecked(ids.Next - (uint)rowCount);
                var expected = new SortedList<ulong, ulong>();
                ulong session = (ulong)ids.Session << 32;
                uint last = unchecked(ids.Next - 1);
                if (rowCount == 1UL << 32) expected.Add(session, session | uint.MaxValue);
                else if (start <= last) expected.Add(session | start, session | last);
                else
                {
                    expected.Add(session, session | last);
                    expected.Add(session | start, session | uint.MaxValue);
                }
                if (!System.Linq.Enumerable.SequenceEqual(expected, ids.runs))
                    throw new InvalidDataException("Segment identity range.");
            }
        }

        internal void CheckLastBlock()
        {
            if (rowCount == 0) return;
            live.CheckLastLinks();
            var ids = live.SavedIds;
            bool segment = (string)metadata["kind"] == "segment";
            if (segment) CheckSegment(ids, rowCount);
            var tail = new LiveIdentities();
            int sensors = live.SavedUnits.Count;
            ulong first = ((rowCount - 1) / LiveLayout.BlockSize) * LiveLayout.BlockSize;
            foreach (var row in ReadLiveRange(first, rowCount))
            {
                if (!ids.Contains(((ulong)row.Session << 32) | row.Sequence))
                    throw new InvalidDataException("Unregistered row identity.");
                if (segment && row.Index != 0) LiveIdentities.CheckFlags(row);
                tail.Add(row, segment);
                if (row.Fields.ContainsKey(8))
                    Format.CheckField(8, row.Fields[8], row.Counts.Length, false, metadata, true, live.SavedUnits);
            }
            if (tail.Session != ids.Session || tail.Next != ids.Next || live.SavedUnits.Count != sensors)
                throw new InvalidDataException("Last block disagrees with writer state.");
        }
    }

    public sealed partial class AswfWriter
    {
        readonly LiveLayout live;
        readonly LiveIdentities liveIds = new LiveIdentities();
        int unitBytes;
        public ulong RowCount { get { return live == null ? (ulong)offsets.Count : live.Count; } }
        public uint NextSession { get { return live == null ? 1U : liveIds.Session; } }
        public uint NextSequence { get { return live == null ? (uint)offsets.Count : liveIds.Next; } }
        public long IncompleteTailBytes { get { return live == null ? 0 : live.DroppedBytes; } }

        public static AswfWriter CreateAppendOnly(string path, int channels,
            string metadataJson = "{\"kind\":\"segment\",\"source\":\"native\"}", uint[] baseline = null)
        {
            return new AswfWriter(path, channels, metadataJson, baseline, true, null, 4, true, appendOnly: true);
        }

        public static AswfWriter CreateLive(string path, int channels,
                                            string metadataJson = "{\"kind\":\"export\",\"source\":\"native\"}",
                                            uint[] baseline = null)
        {
            return new AswfWriter(path, channels, metadataJson, baseline, true, null, 4, true);
        }
        internal static AswfWriter CreateLive(FileStream reservedStream, int channels,
                                              string metadataJson, uint[] baseline = null, int major = 7)
        {
            if (reservedStream == null) throw new ArgumentNullException("reservedStream");
            return new AswfWriter(null, channels, metadataJson, baseline, true, null, 4, true, reservedStream, major: major);
        }
        public static AswfWriter CreateLiveWithDoubleBaseline(string path, int channels,
                                                             string metadataJson, double[] baseline)
        {
            if (baseline == null) throw new ArgumentNullException("baseline");
            return CreateLiveWithDoubleBaseline(path, channels, metadataJson, baseline, 7);
        }

        public static AswfWriter CreateLiveWithDoubleBaseline(string path, int channels,
                                                             string metadataJson, double[] baseline, int major)
        {
            if (baseline == null) throw new ArgumentNullException("baseline");
            return new AswfWriter(path, channels, metadataJson, null, true, baseline, 4, true, major: major);
        }
        public static AswfWriter CreateLiveV8(string path, int channels,
            string metadataJson = "{\"kind\":\"export\",\"source\":\"native\"}", uint[] baseline = null)
        {
            return new AswfWriter(path, channels, metadataJson, baseline, true, null, 4, true, major: 8);
        }

        public static AswfWriter CreateAppendOnlyV8(string path, int channels,
            string metadataJson = "{\"kind\":\"segment\",\"source\":\"native\"}", uint[] baseline = null)
        {
            return new AswfWriter(path, channels, metadataJson, baseline, true, null, 4, true, appendOnly: true, major: 8);
        }

        public static AswfWriter Resume(string path) { return new AswfWriter(path, false); }
        public static AswfWriter Recover(string path) { return new AswfWriter(path, true); }

        AswfWriter(string path, bool recovery)
            : this(new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.Read), recovery) {}

        internal AswfWriter(FileStream source, bool recovery, Action<AswfReader> validate = null,
                            Action checkCancellation = null)
        {
            stream = source;
            try
            {
                stream.Lock(LiveLayout.LockByte, 1);
                // Borrow the writer's locked handle for the entire validation pass.
                var reader = new AswfReader(stream, recovery, recovery, checkCancellation);
                if (validate != null) validate(reader);
                live = reader.live;
                if (live == null) throw new InvalidDataException("Expected a live recording.");
                if (recovery) live.CheckRepair();
                meta = Json.Object(Json.Parse(reader.MetadataJson), "metadata");
                n0 = reader.Channels;
                Major = reader.Major;
                minor = reader.Minor;
                mask = reader.Mask;
                if (live.AppendOnly)
                {
                    if (live.PreviousClose && live.Count == 0)
                        throw new InvalidDataException("Cannot continue an empty closed recording.");
                    liveIds = live.SavedIds;
                    units = live.SavedUnits;
                }
                else if (live.Anchored)
                {
                    ulong first = live.RestoreBlock(out liveIds, out units);
                    if ((string)meta["kind"] == "segment") AswfReader.CheckSegment(liveIds, first);
                    foreach (Spectrum row in reader.VerifyLive(liveIds, units, first)) { }
                    live.CheckInterruptedState(liveIds, units);
                }
                else if (live.HasState && !recovery)
                {
                    reader.CheckLastBlock();
                    liveIds = live.SavedIds;
                    units = live.SavedUnits;
                }
                else
                {
                    foreach (Spectrum row in reader.VerifyLive(liveIds, units)) { }
                    live.CheckInterruptedState(liveIds, units);
                }
                if (live.HasState)
                {
                    unitBytes = LiveLayout.UnitBytes(units);
                    if (64 + liveIds.runs.Count*12 + unitBytes > LiveLayout.StateLimit)
                        throw new InvalidDataException("Recovered writer state exceeds the size limit.");
                }
                dataEnd = live.End;
                stream.Position = dataEnd;
            }
            catch
            {
                stream.Dispose();
                throw;
            }
        }

        void RemoveIncompleteTail()
        {
            if (live.DroppedBytes == 0) return;
            stream.SetLength(live.End);
            live.DroppedBytes = 0;
        }

        void AppendLive(Spectrum row, byte[] encoded, int size, Dictionary<string, string> trialUnits)
        {
            if (trialUnits.Count > 65536) throw new InvalidDataException("Sensor budget exceeded.");
            long blockStart = dataEnd + (live.NeedsCheckpoint ? 48 : 0);
            byte[] block = live.Count % LiveLayout.BlockSize == 0 ?
                live.NewBlock(live.Count / LiveLayout.BlockSize, live.LastBlock) : null;
            byte[] image = block == null ? null : live.NewImage(live.Count / LiveLayout.BlockSize,
                blockStart, live.LastBlock, liveIds, units);
            long next = checked(blockStart + size + (block == null ? 0 : block.Length) +
                                (image == null ? 0 : image.Length));
            if (next >= LiveLayout.LockByte) throw new IOException("Recording too large.");
            int bytes = live.HasState && trialUnits.Count != units.Count
                ? LiveLayout.UnitBytes(trialUnits) : unitBytes;
            liveIds.Add(row, (string)meta["kind"] == "segment", bytes);
            if (!live.AppendOnly && live.HasState && live.Closed)
            {
                // Commit OPEN first. If publication fails the old trailer must survive.
                Publish(false);
                live.DroppedBytes = live.State.Length;
                live.State = null;
            }
            try
            {
                RemoveIncompleteTail();
                if (live.NeedsCheckpoint || live.RefreshBeforeAppend)
                {
                    Publish(false);
                    live.RefreshBeforeAppend = false;
                }
                if (stream.Position != dataEnd) stream.Position = dataEnd;
                if (block != null) stream.Write(block, 0, block.Length);
                if (image != null) stream.Write(image, 0, image.Length);
                stream.Write(encoded, 0, size);
                if (live.AppendOnly) stream.Flush(true);
                else stream.Flush();
            }
            catch
            {
                faulted = true;
                if (!live.AppendOnly) Truncate(dataEnd);
                throw;
            }
            if (block != null) live.LastBlock = dataEnd;
            live.Count++;
            live.End = dataEnd = next;
            live.PreviousClose = live.Closed = false;
            units = trialUnits;
            unitBytes = bytes;
            if (live.Count % LiveLayout.BlockSize == 0) Publish(false);
        }

        void Publish(bool closed)
        {
            try
            {
                RemoveIncompleteTail();
                if (closed && live.NeedsCheckpoint) live.Publish(false);
                if (closed && live.HasState) live.WriteState(liveIds, units);
                live.Publish(closed);
                live.NeedsCheckpoint = false;
                dataEnd = live.End;
            }
            catch
            {
                // A failed sync can still leave a readable slot. Never truncate its data.
                faulted = true;
                throw;
            }
        }
    }
}
