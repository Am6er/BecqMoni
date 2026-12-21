using System;
using System.Collections.Generic;
using System.Threading;
using Block = BecquerelMonitor.WaterfallCache.Block;
using Cursor = BecquerelMonitor.WaterfallOverview.Cursor;

namespace BecquerelMonitor
{
    // One generation per open snapshot. No spectrum extraction or exports use
    // these summaries. The budget and eviction order are shared across tabs.
    internal sealed class WaterfallSummaryTree : IDisposable
    {
        // Reserve 32 MiB of the 512 MiB allowance for worker scratch space,
        // in-flight insertions and index growth during eviction.
        const long Budget = 480L << 20;
        static readonly LinkedList<Node> roots = new LinkedList<Node>();
        static readonly LinkedList<Node> details = new LinkedList<Node>();
        static long used;
        Dictionary<(long, long), LinkedListNode<Node>> index =
            new Dictionary<(long, long), LinkedListNode<Node>>();
        int indexHighWater;
        readonly long stride, leaf, total;
        long prefixEnd, prefixLeaf;
        bool closed;
        internal long Bytes { get; private set; }

        internal WaterfallSummaryTree(long rows, int channels)
        {
            total = rows;
            stride = WaterfallCache.Stride(rows);
            // Keep the coarse coverage even when unusually large counts need
            // Int64 throughout. Refine eagerly only to the estimated byte budget.
            leaf = stride;
            long typical = 1024 + 6L * channels;
            while (leaf > 32 && rows / (leaf / 2) <= Budget * 2 / 3 / typical)
                leaf /= 2;
        }

        // A homogeneous run can replay the original scalar additions exactly.
        // A mixed run still contributes directly to this line, but isn't stored.
        internal sealed class Run
        {
            internal AswfRow Head, Tail;
            internal WaterfallMeasurements Measurements;
            internal string Interior;
            internal bool Valid = true;

            internal void Append(ref AswfRow row, string marker, bool first)
            {
                if (first) { Head = row; Head.Fields = null; }
                else
                {
                    if (Interior == null) Interior = marker;
                    if (Valid && (Head.ExposureUs != row.ExposureUs || !Head.Dose.Equals(row.Dose) ||
                        !Head.Temperature.Equals(row.Temperature))) Valid = false;
                }
            }

            internal void Join(Run child, string marker, bool first)
            {
                WaterfallMeasurements.Merge(ref Measurements, child.Measurements);
                Valid &= child.Valid;
                Append(ref child.Head, marker, first);
                if (Interior == null) Interior = child.Interior;
                Tail = child.Tail;
            }

            internal void Replay(Block line, long length, CancellationToken token)
            {
                WaterfallMeasurements.Merge(ref line.Measurements, Measurements);
                double live = Head.LiveSeconds;
                if (double.IsNaN(Head.Temperature) && double.IsNaN(Head.Dose) &&
                    live == Math.Truncate(live) && line.Live == Math.Truncate(line.Live) &&
                    line.Live + live * length < 9007199254740992d)
                {
                    line.Live += live * length;
                    line.AddExposure(Head.ExposureUs, length);
                }
                else
                    for (long i = 0; i < length; i++)
                    {
                        if ((i & 4095) == 0) token.ThrowIfCancellationRequested();
                        line.AddTime(Head);
                    }
                line.Time = Tail.HasDate ? Tail.Timestamp : 0;
            }
        }

        sealed class Node
        {
            internal WaterfallSummaryTree Owner;
            internal (long, long) Key;
            internal Run Run;
            // Fallback for partial groups, very large sums or dense data.
            ushort[] counts;
            long[] large;
            byte[] codes;
            float[] literals;

            // Each group of 32 channels occupies exactly one uint per bit
            // of channel width. Its header encodes two widths: 0..24 for
            // the sum and 0..8 for the peak code. Zero groups need no words.
            const int Group = 32, PeakWidths = 9;
            byte[] widths;
            uint[] packed;
            internal bool HasPeaks { get; private set; }
            internal long Size => 1024L + (Run.Measurements?.Bytes ?? 0L) + (literals?.Length ?? 0) * 4L +
                (packed != null ? widths.Length + packed.Length * 4L :
                    counts.Length * 2L + (large?.Length ?? 0) * 8L + (codes?.Length ?? 0));

            // Only encode a rate as a count if reading it back is exact.
            // Both storage formats use 255 to escape to the original float.
            static byte PeakCode(float rate, double live)
            {
                if (rate == 0) return 0;
                double raw = rate * live + 0.5;
                return raw < byte.MaxValue && (float)((int)raw / live) == rate
                    ? (byte)raw : byte.MaxValue;
            }

            static int BitWidth(uint value)
            {
                int bits = 0;
                while (value != 0) { bits++; value >>= 1; }
                return bits;
            }

            bool TryPackAndAdd(Block block, Block target, uint[] scratch)
            {
                int length = block.Counts.Length;
                if (length % Group != 0) return false;

                // Size the node before touching target: a failed attempt must
                // leave every channel available for the fallback exactly once.
                double live = Run.Head.LiveSeconds;
                var sizes = new byte[length / Group];
                int words = 0, escapes = 0;
                for (int first = 0; first < length; first += Group)
                {
                    uint sums = 0, peaks = 0;
                    for (int i = first; i < first + Group; i++)
                    {
                        long count = block.Counts[i];
                        if ((ulong)count > 0xffffff) return false;
                        uint code = HasPeaks ? PeakCode(block.Peak[i], live) : 0U;
                        if (code == byte.MaxValue) escapes++;
                        scratch[i] = ((uint)count << 8) | code;
                        sums |= (uint)count;
                        peaks |= code;
                    }
                    int sumBits = BitWidth(sums), peakBits = BitWidth(peaks);
                    sizes[first / Group] = (byte)(sumBits * PeakWidths + peakBits);
                    words += sumBits + peakBits;
                }
                // Literal peaks cost the same in both formats.
                if (words * 4 + sizes.Length >= length * (HasPeaks ? 3 : 2)) return false;
                widths = sizes;
                packed = new uint[words];
                if (escapes != 0) literals = new float[escapes];
                int word = 0, literal = 0;
                for (int g = 0; g < widths.Length; g++)
                {
                    int peakBits = widths[g] % PeakWidths;
                    int width = widths[g] / PeakWidths + peakBits;
                    if (width == 0) continue;
                    ulong buffer = 0;
                    int bits = 0;
                    for (int i = g * Group; i < (g + 1) * Group; i++)
                    {
                        uint sum = scratch[i] >> 8, code = scratch[i] & byte.MaxValue;
                        target.Counts[i] = checked(target.Counts[i] + sum);
                        if (HasPeaks)
                        {
                            float rate = block.Peak[i];
                            if (rate > target.Peak[i]) target.Peak[i] = rate;
                            if (code == byte.MaxValue) literals[literal++] = rate;
                        }
                        buffer |= (ulong)((sum << peakBits) | code) << bits;
                        bits += width;
                        if (bits >= 32)
                        {
                            packed[word++] = unchecked((uint)buffer);
                            buffer >>= 32;
                            bits -= 32;
                        }
                    }
                }
                return true;
            }

            void AddPacked(Block target)
            {
                double live = Run.Head.LiveSeconds;
                int word = 0, literal = 0;
                for (int g = 0; g < widths.Length; g++)
                {
                    int peakBits = widths[g] % PeakWidths;
                    int width = widths[g] / PeakWidths + peakBits;
                    if (width == 0) continue;
                    uint peakMask = (1U << peakBits) - 1;
                    uint mask = uint.MaxValue >> (32 - width);
                    ulong buffer = 0;
                    int bits = 0;
                    for (int i = g * Group; i < (g + 1) * Group; i++)
                    {
                        if (bits < width)
                        {
                            buffer |= (ulong)packed[word++] << bits;
                            bits += 32;
                        }
                        uint value = unchecked((uint)buffer) & mask;
                        buffer >>= width;
                        bits -= width;
                        target.Counts[i] = checked(target.Counts[i] + (value >> peakBits));
                        uint code = value & peakMask;
                        if (code == 0) continue;
                        float rate = code == byte.MaxValue ? literals[literal++] : (float)((int)code / live);
                        if (rate > target.Peak[i]) target.Peak[i] = rate;
                    }
                }
            }

            // Fold channels into exactly one destination while packing:
            // a complete parent first, otherwise the output line itself.
            internal void PackAndAdd(Block block, bool peaks, Block target, uint[] scratch)
            {
                HasPeaks = peaks;
                if (TryPackAndAdd(block, target, scratch)) return;

                counts = new ushort[block.Counts.Length];
                int n = 0;
                for (int i = 0; i < counts.Length; i++)
                {
                    long count = block.Counts[i];
                    target.Counts[i] = checked(target.Counts[i] + count);
                    if (count < ushort.MaxValue) counts[i] = (ushort)count;
                    else { counts[i] = ushort.MaxValue; n++; }
                }
                if (n != 0)
                {
                    large = new long[n];
                    n = 0;
                    for (int i = 0; i < counts.Length; i++)
                        if (counts[i] == ushort.MaxValue) large[n++] = block.Counts[i];
                }
                if (!peaks) return;
                codes = new byte[counts.Length];
                double live = Run.Head.LiveSeconds;
                n = 0;
                for (int i = 0; i < codes.Length; i++)
                {
                    float rate = block.Peak[i];
                    if (rate == 0) continue;
                    if (rate > target.Peak[i]) target.Peak[i] = rate;
                    codes[i] = PeakCode(rate, live);
                    if (codes[i] == byte.MaxValue) n++;
                }
                if (n == 0) return;
                literals = new float[n];
                n = 0;
                for (int i = 0; i < codes.Length; i++)
                    if (codes[i] == byte.MaxValue) literals[n++] = block.Peak[i];
            }

            internal void Add(Block target)
            {
                if (packed != null)
                {
                    AddPacked(target);
                    return;
                }
                int n = 0;
                for (int i = 0; i < counts.Length; i++)
                {
                    long count = counts[i] == ushort.MaxValue ? large[n++] : counts[i];
                    target.Counts[i] = checked(target.Counts[i] + count);
                }
                if (codes == null) return;
                double live = Run.Head.LiveSeconds;
                n = 0;
                for (int i = 0; i < codes.Length; i++)
                {
                    byte code = codes[i];
                    if (code == 0) continue;
                    float rate = code == byte.MaxValue ? literals[n++] : (float)(code / live);
                    if (rate > target.Peak[i]) target.Peak[i] = rate;
                }
            }
        }

        // A hint only. The reader still validates the source and each node.
        // On a short zoom the exact scan itself is bounded. For larger views
        // skip the preview only if the previous partition is still resident.
        internal bool CanSkipPreview(long first, long end, int height, bool peaks)
        {
            long rows = end - first;
            if (height <= 0 || rows <= 128) return false;
            if (rows / height >= stride)
            {
                if (rows != total) return false;
                lock (roots)
                {
                    // On a short append the previous partition plus the new
                    // rows is cheaper than sampling the entire file first.
                    return Covered(rows, peaks) || (prefixEnd > 0 && rows - prefixEnd <= 65536 &&
                        prefixLeaf == leaf && Covered(prefixEnd, peaks));
                }
            }
            if (rows / height >= leaf) return false;
            if (rows <= 65536) return true;
            lock (roots)
            {
                long pos = first;
                for (int y = 1; y <= height; y++)
                {
                    long stop = WaterfallOverview.Bound(first, end, y, height);
                    while (pos < stop)
                    {
                        long next = pos + Math.Min(stop - pos, leaf - pos % leaf);
                        if (!Contains(pos, next, peaks)) return false;
                        pos = next;
                    }
                }
                return true;
            }
        }

        bool Covered(long rows, bool peaks)
        {
            for (long pos = 0; pos < rows;)
            {
                long stop = pos + Math.Min(rows - pos, rows - pos >= stride ? stride : leaf);
                if (!Contains(pos, stop, peaks)) return false;
                pos = stop;
            }
            return true;
        }

        bool Contains(long pos, long stop, bool peaks) =>
            index.TryGetValue((pos, stop), out var entry) && (!peaks || entry.Value.HasPeaks);

        Node Find(long start, long stop, bool peaks)
        {
            lock (roots)
            {
                if (!index.TryGetValue((start, stop), out var entry) || peaks && !entry.Value.HasPeaks)
                    return null;
                var list = entry.List;
                list.Remove(entry);
                list.AddLast(entry);
                return entry.Value;
            }
        }

        static void Remove(LinkedListNode<Node> entry)
        {
            var node = entry.Value;
            entry.List.Remove(entry);
            var owner = node.Owner;
            owner.index.Remove(node.Key);
            owner.Bytes -= node.Size;
            used -= node.Size;

            // Evictions by other tabs can leave a mostly empty dictionary
            // holding its entire backing array. Rebuild only after a 4x drop.
            // Keep the linked list entries (and their exact LRU order) intact.
            if (owner.indexHighWater >= 4096 && owner.index.Count <= owner.indexHighWater / 4)
            {
                owner.index = new Dictionary<(long, long), LinkedListNode<Node>>(owner.index);
                owner.indexHighWater = owner.index.Count;
            }
        }

        void StoreAndAdd(long start, long stop, Run run, Block block, bool peaks, bool root, Block target, uint[] scratch)
        {
            if (!run.Valid)
            {
                target.AddChannels(block);
                return;
            }
            var node = new Node { Owner = this, Key = (start, stop), Run = run };
            node.PackAndAdd(block, peaks, target, scratch);
            lock (roots)
            {
                if (closed) return;
                if (index.TryGetValue(node.Key, out var old)) Remove(old);
                // Replace a growing partial leaf instead of retaining one
                // obsolete end position for every append.
                if (start < prefixEnd && prefixEnd < stop && prefixEnd % prefixLeaf != 0 &&
                    start == prefixEnd - prefixEnd % prefixLeaf &&
                    index.TryGetValue((start, prefixEnd), out var tail)) Remove(tail);
                while (used + node.Size > Budget)
                {
                    var victim = details.First ?? (root ? roots.First : null);
                    if (victim == null) return;
                    Remove(victim);
                }
                index.Add(node.Key, (root ? roots : details).AddLast(node));
                indexHighWater = Math.Max(indexHighWater, index.Count);
                used += node.Size;
                Bytes += node.Size;
            }
        }

        // Move ownership under the shared LRU lock. An outstanding scan
        // may finish reading immutable nodes, but can no longer publish them.
        internal WaterfallSummaryTree Extend(long rows, int channels)
        {
            lock (roots)
            {
                if (closed || rows <= total) return null;
                var next = new WaterfallSummaryTree(rows, channels) {
                    prefixEnd = total, prefixLeaf = leaf, index = index,
                    indexHighWater = indexHighWater, Bytes = Bytes
                };
                foreach (var entry in index.Values) entry.Value.Owner = next;
                closed = true;
                index = new Dictionary<(long, long), LinkedListNode<Node>>();
                indexHighWater = 0;
                Bytes = 0;
                return next;
            }
        }

        public void Dispose()
        {
            lock (roots)
            {
                closed = true;
                foreach (var item in index.Values) item.List.Remove(item);
                index = new Dictionary<(long, long), LinkedListNode<Node>>();
                indexHighWater = 0;
                used -= Bytes;
                Bytes = 0;
            }
        }

        // Each worker keeps the same decoder buffers across leaf boundaries.
        // Split only at canonical boundaries and retain partial leaves on demand.
        internal sealed class Scan
        {
            readonly WaterfallSummaryTree tree;
            readonly Cursor cursor;
            readonly Block part, parent;
            readonly bool peaks;
            readonly long lookup, detail, focusStart, focusEnd;
            Block fragment;
            // Allocate only on a miss. Nodes never retain this worker's buffer.
            uint[] scratch;
            uint[] Scratch => scratch ?? (scratch = new uint[part.Counts.Length]);
            internal long Hits, Reads;

            internal Scan(WaterfallSummaryTree tree, Cursor cursor, int channels, bool peaks,
                long first, long end, int height)
            {
                this.tree = tree;
                this.cursor = cursor;
                this.peaks = peaks;
                part = new Block(channels);
                parent = new Block(channels);

                // Refine only gaps in the middle of a partially covered
                // view. A second 16x subdivision cost more than a sequential
                // read: each short skip can restart a 256-row ASWF block.
                long rows = end - first, width = rows / height;
                if (rows == tree.total || width >= tree.stride) return;
                long step = tree.leaf / 16;
                if (width < tree.leaf)
                {
                    if (width >= step) lookup = step;
                    return;
                }
                detail = step;
                long radius = Math.Min(rows / 16, detail * 1536);
                focusStart = first + rows / 2 - radius;
                focusEnd = first + rows / 2 + radius;
            }

            internal void Fill(Block line, long start, long stop, CancellationToken token)
            {
                line.Clear();
                for (long pos = start; pos < stop;)
                {
                    token.ThrowIfCancellationRequested();
                    long end = pos + Math.Min(stop - pos, tree.stride - pos % tree.stride);
                    bool whole = pos % tree.stride == 0 && end - pos == tree.stride;
                    var root = whole ? tree.Find(pos, end, peaks) : null;
                    if (root != null)
                    {
                        Use(root, line, line, pos, end, token);
                        pos = end;
                        continue;
                    }
                    long first = pos;
                    var combined = whole && tree.leaf < tree.stride ? new Run() : null;
                    // Time and events always flow straight into line, in row order.
                    // Counts and peaks can be reduced through a common parent.
                    var target = combined != null ? parent : line;
                    if (combined != null) parent.Clear();
                    while (pos < end)
                    {
                        token.ThrowIfCancellationRequested();
                        long next = pos + Math.Min(end - pos, tree.leaf - pos % tree.leaf);
                        var child = tree.Find(pos, next, peaks);
                        Run run;
                        string marker;
                        if (child != null)
                        {
                            run = child.Run;
                            marker = Use(child, line, target, pos, next, token);
                        }
                        else
                        {
                            run = new Run();
                            var data = ReadLeaf(line, run, pos, next, token, out marker);
                            tree.StoreAndAdd(pos, next, run, data, peaks, whole && combined == null, target, Scratch);
                        }
                        if (combined != null) combined.Join(run, marker, pos == first);
                        pos = next;
                    }
                    if (combined != null) tree.StoreAndAdd(first, end, combined, parent, peaks, true, line, Scratch);
                }
            }

            // Look ahead to the next wholly contained summary so that
            // consecutive misses can use one uninterrupted decoder run.
            Node NextHit(long pos, long stop, out long boundary)
            {
                if (lookup > 0)
                {
                    long offset = (lookup - pos % lookup) % lookup;
                    for (long i = pos + offset; i <= stop - lookup; i += lookup)
                    {
                        var hit = tree.Find(i, i + lookup, peaks);
                        if (hit == null) continue;
                        boundary = i;
                        return hit;
                    }
                }
                boundary = stop;
                return null;
            }

            Block ReadLeaf(Block line, Run run, long start, long stop, CancellationToken token, out string first)
            {
                // An append can finish a short last leaf or increase the
                // adaptive leaf size. Fold the resident old pieces in order.
                if (start < tree.prefixEnd && (stop > tree.prefixEnd || tree.prefixLeaf < tree.leaf))
                    return ExtendLeaf(line, run, start, stop, token, out first);
                bool split = detail > 0 && start < focusEnd && stop > focusStart && stop - start > detail;
                var hit = NextHit(start, stop, out long boundary);
                if (!split && hit == null)
                {
                    Reads += stop - start;
                    first = cursor.ReadPart(part, line, run, start, stop, token);
                    return part;
                }

                // Keep part as the decoder buffer even across detail boundaries.
                // Only channels need an intermediate block. Time and events
                // go to the line once, in source order, including mixed runs.
                if (fragment == null) fragment = new Block(part.Counts.Length);
                fragment.Clear();
                first = null;
                long pos = start;
                while (pos < stop)
                {
                    token.ThrowIfCancellationRequested();
                    long next;
                    Run child;
                    string marker;
                    if (pos == boundary)
                    {
                        next = pos + lookup;
                        child = hit.Run;
                        marker = Use(hit, line, fragment, pos, next, token);
                        hit = NextHit(next, stop, out boundary);
                    }
                    else
                    {
                        next = split ? pos + Math.Min(boundary - pos, detail - pos % detail) : boundary;
                        child = new Run();
                        marker = cursor.ReadPart(part, line, child, pos, next, token);
                        Reads += next - pos;
                        if (split && next - pos == detail)
                            tree.StoreAndAdd(pos, next, child, part, peaks, false, fragment, Scratch);
                        else fragment.AddChannels(part);
                    }
                    if (pos == start) first = marker;
                    run.Join(child, marker, pos == start);
                    pos = next;
                }
                return fragment;
            }

            Block ExtendLeaf(Block line, Run run, long start, long stop, CancellationToken token, out string first)
            {
                if (fragment == null) fragment = new Block(part.Counts.Length);
                fragment.Clear();
                first = null;
                for (long pos = start; pos < stop;)
                {
                    token.ThrowIfCancellationRequested();
                    long next = pos < tree.prefixEnd ? Math.Min(Math.Min(stop, tree.prefixEnd),
                        pos + tree.prefixLeaf - pos % tree.prefixLeaf) : stop;
                    var node = tree.Find(pos, next, peaks);
                    var child = node?.Run ?? new Run();
                    string marker;
                    if (node != null) marker = Use(node, line, fragment, pos, next, token);
                    else
                    {
                        marker = cursor.ReadPart(part, line, child, pos, next, token);
                        Reads += next - pos;
                        fragment.AddChannels(part);
                    }
                    if (pos == start) first = marker;
                    run.Join(child, marker, pos == start);
                    pos = next;
                }
                return fragment;
            }

            string Use(Node node, Block line, Block target, long start, long stop, CancellationToken token)
            {
                var run = node.Run;
                string marker = cursor.FirstEvent(run.Head, start);
                line.Mark(marker);
                line.Mark(run.Interior);
                run.Replay(line, stop - start, token);
                node.Add(target);
                cursor.Resume(stop, run.Tail);
                Hits += stop - start;
                return marker;
            }
        }
    }
}
