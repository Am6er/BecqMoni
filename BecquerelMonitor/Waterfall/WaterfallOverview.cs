using System;
using System.IO;
using System.Threading;
using Block = BecquerelMonitor.WaterfallCache.Block;

namespace BecquerelMonitor
{
    // A display bin stays anchored to channel zero when panning or zooming.
    // Fractional boundaries (e.g. 4096 -> 3072) split counts by overlap.
    internal sealed class WaterfallDisplayGrid
    {
        readonly double[] edges;
        internal readonly int[] First, End;
        internal readonly int Channels, Limit, GroupSize;
        internal int Count => edges.Length - 1;

        internal WaterfallDisplayGrid(int channels, int count, int limit, int left, int right, int width)
        {
            Channels = channels;
            Limit = limit;
            GroupSize = channels % count == 0 ? channels / count : 0;
            edges = new double[count + 1];
            for (int i = 0; i <= count; i++)
                edges[i] = Math.Min(limit, (double)i * channels / count);

            First = new int[width];
            End = new int[width];
            double start = (double)left * count / channels;
            double step = (double)(right - left) * count / channels / width;
            for (int x = 0; x < width; x++)
            {
                if (step < 1)
                {
                    First[x] = (int)(start + (x + 0.5) * step);
                    End[x] = First[x] + 1;
                }
                else
                {
                    First[x] = (int)(start + x * step);
                    End[x] = x + 1 == width ? (int)Math.Ceiling((double)right * count / channels)
                        : (int)(start + (x + 1) * step);
                }
            }
        }

        internal double Sum(int bin, long[] counts, int[] row = null, uint[] wide = null)
        {
            // Raw 32-bit counts summed over at most 65536 channels fit
            // exactly in a double. Keep the original addition order for
            // accumulated Int64 spectra, which can exceed that precision.
            if (GroupSize != 0 && counts == null)
            {
                int start = bin * GroupSize, stop = Math.Min(Limit, start + GroupSize);
                long total = 0;
                if (wide != null)
                    for (int c = start; c < stop; c++) total += wide[c];
                else
                    for (int c = start; c < stop; c++) total += row[c];
                return total;
            }
            double a = edges[bin], b = edges[bin + 1], sum = 0;
            for (int c = (int)a; c < b; c++)
            {
                long n = counts != null ? counts[c] : wide != null ? (long)wide[c] : row[c];
                sum += n * (Math.Min(b, c + 1) - Math.Max(a, c));
            }
            return sum;
        }
    }

    internal sealed class WaterfallOverview
    {
        internal readonly float[] Values;
        internal readonly double[] Rate, Band, Temperature, Dose;
        internal readonly WaterfallMeasurements[] Measurements;
        internal readonly long[] Times, Bounds;
        readonly long[] recordedUs;
        internal readonly double[] Exposure;

        // A preview or a zoom must never supply a partial preset baseline.
        internal long RecordingTime(long rows)
        {
            if (Sampled || Bounds[0] != 0 || Bounds[Bounds.Length - 1] != rows) return -1;
            long total = 0;
            foreach (long us in recordedUs)
            {
                if (us < 0 || us > long.MaxValue - total) return -1;
                total += us;
            }
            return total;
        }
        internal readonly string[] Events;
        internal readonly bool Sampled;
        internal bool Cached;
        internal long SummaryHits, SummaryReads;
        internal int Workers { get; private set; } = 1;

        // Only full renders under completeScan may extend the row cache. The
        // displayed pixels, aggregates and boundary state remain immutable.
        object session;
        LiveRows rows;
        AswfRow?[] tails;

        WaterfallOverview(int width, int height, bool sampled)
        {
            Values = new float[checked(width * height)];
            Rate = new double[height];
            Band = new double[height];
            Measurements = new WaterfallMeasurements[height];
            Temperature = new double[height];
            Dose = new double[height];
            Times = new long[height];
            recordedUs = new long[height];
            Exposure = new double[height];
            Bounds = new long[height + 1];
            Events = new string[height];
            Sampled = sampled;
        }

        // All limits on rows are inclusive at the interface. Channel ranges are half-open.
        internal static WaterfallOverview Build(IWaterfallReader reader, long first, long last,
            int low, int high, int width, int height, int bandLow, int bandHigh,
            bool mean, bool quick, CancellationToken token, bool navigating) =>
            BuildDisplay(reader, first, last, low, high, width, height, bandLow, bandHigh, mean, quick, token, navigating, null);

        internal static WaterfallOverview BuildDisplay(IWaterfallReader reader, long first, long last,
            int low, int high, int width, int height, int bandLow, int bandHigh,
            bool mean, bool quick, CancellationToken token, bool navigating, WaterfallDisplayGrid grid) =>
            BuildFrame(reader, first, last, low, high, width, height, bandLow, bandHigh, mean, quick, token,
                navigating, grid, null);

        internal static WaterfallOverview BuildFrame(IWaterfallReader reader, long first, long last,
            int low, int high, int width, int height, int bandLow, int bandHigh,
            bool mean, bool quick, CancellationToken token, bool navigating, WaterfallDisplayGrid grid,
            WaterfallOverview prior) =>
            BuildWithTree(reader, first, last, low, high, width, height, bandLow, bandHigh, mean,
                quick, token, navigating, grid, prior, null);

        internal static WaterfallOverview BuildWithTree(IWaterfallReader reader, long first, long last,
            int low, int high, int width, int height, int bandLow, int bandHigh,
            bool mean, bool quick, CancellationToken token, bool navigating, WaterfallDisplayGrid grid,
            WaterfallOverview prior, WaterfallSummaryTree tree) =>
            BuildView(reader, first, last, low, high, width, height, bandLow, bandHigh, mean,
                quick, token, navigating, grid, prior, tree, true);

        internal static WaterfallOverview BuildView(IWaterfallReader reader, long first, long last,
            int low, int high, int width, int height, int bandLow, int bandHigh,
            bool mean, bool quick, CancellationToken token, bool navigating, WaterfallDisplayGrid grid,
            WaterfallOverview prior, WaterfallSummaryTree tree, bool keepRows)
        {
            if (first < 0 || last < first || last >= reader.Count || low < 0 || high <= low || high > reader.ChannelCount ||
                bandLow < 0 || bandHigh <= bandLow || bandHigh > reader.ChannelCount || width < 1 || height < 1 ||
                (long)width * height > 16L * 1024 * 1024) throw new ArgumentOutOfRangeException();
            long end = last + 1, n = end - first;
            height = (int)Math.Min(height, n);
            long stride = WaterfallCache.Stride(reader.Count);
            bool coarse = n / height >= stride;
            long alignment = coarse ? stride : 1;
            // The cache has per-channel peaks, which may come from different rows.
            // Compressed maxima must be taken after summing each individual row.
            var peakGrid = mean ? null : grid;
            Cursor CreateCursor(IWaterfallReader input) => new Cursor(input, peakGrid, !mean && grid == null);
            var cursor = CreateCursor(reader);
            var block = new Block(reader.ChannelCount);
            if (peakGrid == null && !navigating && reader is AswfReader aswf && reader.Count >= 4096 && coarse)
            {
                try
                {
                    using (var cache = new WaterfallCache(aswf))
                    {
                        if (cache.Open(aswf, !quick && n == reader.Count, token))
                        {
                            var hit = new WaterfallOverview(width, height, false) { Cached = true };
                            hit.Partition(first, end, alignment);
                            var part = new Block();
                            for (int y = 0; y < height; y++)
                            {
                                block.Clear();
                                long pos = hit.Bounds[y], stop = hit.Bounds[y + 1];
                                while (pos < stop)
                                {
                                    token.ThrowIfCancellationRequested();
                                    if (pos >= cache.Covered || pos % stride != 0 || stop - pos < stride)
                                    {
                                        long boundary = Math.Min(stop, pos + stride - pos % stride);
                                        cursor.Fill(part, pos, boundary, token);
                                        pos = boundary;
                                    }
                                    else
                                    {
                                        int level = 0;
                                        long step = stride;
                                        while (step * 2 <= Math.Min(stop, cache.Covered) - pos && pos % (step * 2) == 0)
                                        {
                                            level++;
                                            step *= 2;
                                        }
                                        cache.Read(pos / stride, level, part);
                                        pos += step;
                                    }
                                    block.Merge(part);
                                }
                                hit.Project(y, block, low, high, width, bandLow, bandHigh, mean, grid, null);
                            }
                            return hit;
                        }
                    }
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is System.Security.SecurityException)
                {
                    // Failure of the optional cache must not prevent a direct source read.
                    cursor = CreateCursor(reader);
                }
            }

            // Bound random reads per interactive frame even on a very long recording.
            int budget = navigating ? 128 : 256;
            bool sampled = quick && n > budget;
            if (sampled) height = Math.Min(budget, height);
            var result = new WaterfallOverview(width, height, sampled);
            result.Partition(first, end, sampled ? 1 : alignment);
            // The recording handle denies competing writers. Checkpoints alone
            // cannot prove that arbitrary external edits preserved every row.
            if (!quick && reader is AswfV7Reader live) result.session = live.WriterSession;
            if (result.session == null || prior?.session != result.session) prior = null;
            if (result.session != null)
            {
                result.tails = new AswfRow?[height];
                // Only automatic updates consume row history. A manual view can
                // accumulate directly while decoding, even below the stride.
                if (keepRows && !coarse)
                {
                    // A manual frame has no row history. Rebuild the contiguous
                    // prefix once when returning to automatic updates.
                    if (prior?.rows == null) prior = null;
                    result.rows = prior?.rows ?? new LiveRows(first, reader.ChannelCount);
                    result.rows.Trim(first);
                    cursor.History = result.rows;
                }
            }
            if (quick || navigating || peakGrid != null || prior != null || result.session != null ||
                !(reader is AswfV7Reader eligible) || !eligible.CanPartition || eligible.Indexed)
                tree = null;
            WaterfallSummaryTree.Scan CreateScan(Cursor input) => tree == null ? null :
                new WaterfallSummaryTree.Scan(tree, input, reader.ChannelCount, !mean, first, end, height);
            void Finish(WaterfallSummaryTree.Scan scan)
            {
                if (scan == null) return;
                Interlocked.Add(ref result.SummaryHits, scan.Hits);
                Interlocked.Add(ref result.SummaryReads, scan.Reads);
            }
            if (!quick && !navigating && prior == null && result.session == null &&
                n >= 8192 && reader is AswfV7Reader source && source.CanPartition)
            {
                int workers = WaterfallWorkers.Count(WaterfallWorkers.AvailableCores(), n, height);
                if (workers > 1 && WaterfallWorkers.TryRun(source, workers, token, (part, index, stopToken) =>
                {
                    int from = height * index / workers, until = height * (index + 1) / workers;
                    // Each worker owns its peak buffers. Only the display grid is shared.
                    var scan = CreateCursor(part);
                    var sums = new Block(part.ChannelCount);
                    var summary = CreateScan(scan);
                    // Include the predecessor only as event context. Fill clears
                    // the sums before each new line. Each output has one writer.
                    if (from != 0)
                        scan.Fill(sums, result.Bounds[from] - 1, result.Bounds[from], stopToken);
                    for (int y = from; y < until; y++)
                    {
                        if (summary != null) summary.Fill(sums, result.Bounds[y], result.Bounds[y + 1], stopToken);
                        else scan.Fill(sums, result.Bounds[y], result.Bounds[y + 1], stopToken);
                        result.Project(y, sums, low, high, width, bandLow, bandHigh, mean, grid, scan.Peaks);
                    }
                    Finish(summary);
                }))
                {
                    result.Cached = result.SummaryHits != 0;
                    result.Workers = workers;
                    return result;
                }
            }
            var serial = CreateScan(cursor);
            int old = 0;
            for (int y = 0; y < height; y++)
            {
                token.ThrowIfCancellationRequested();
                long start = result.Bounds[y], stop = result.Bounds[y + 1];
                if (prior != null && prior.Matches(ref old, y, start, stop))
                {
                    Array.Copy(prior.Values, old * width, result.Values, y * width, width);
                    result.Rate[y] = prior.Rate[old];
                    result.Band[y] = prior.Band[old];
                    result.Temperature[y] = prior.Temperature[old];
                    result.Dose[y] = prior.Dose[old];
                    result.Measurements[y] = prior.Measurements[old];
                    result.Times[y] = prior.Times[old];
                    result.recordedUs[y] = prior.recordedUs[old];
                    result.Exposure[y] = prior.Exposure[old];
                    result.Events[y] = prior.Events[old];
                    result.tails[y] = prior.tails[old];
                    cursor.Resume(stop, result.tails[y]);
                    result.Cached = true;
                    continue;
                }
                if (sampled)
                {
                    long pos = y == 0 ? first : y == height - 1 ? last : (start + stop - 1) / 2;
                    cursor.Fill(block, pos, pos + 1, token, true);
                }
                else if (serial != null) serial.Fill(block, start, stop, token);
                else cursor.Fill(block, start, stop, token);
                if (result.tails != null) result.tails[y] = cursor.Tail;
                result.Project(y, block, low, high, width, bandLow, bandHigh, mean, grid, cursor.Peaks);
            }
            Finish(serial);
            result.Cached |= cursor.Reused || result.SummaryHits != 0;
            return result;
        }

        internal static long Bound(long first, long end, int y, int height) =>
            first + ((end - first) * y + height - 1) / height;

        static long Boundary(long first, long end, int y, int height, long alignment)
        {
            if (y == height) return end;
            long row = Bound(first, end, y, height);
            return row - row % alignment;
        }

        void Partition(long first, long end, long alignment)
        {
            Bounds[0] = first;
            for (int y = 1; y <= Rate.Length; y++)
                Bounds[y] = Boundary(first, end, y, Rate.Length, alignment);
        }

        bool Matches(ref int old, int y, long start, long stop)
        {
            while (old < Rate.Length && Bounds[old] < start) old++;
            // The first visible row has no predecessor. Do not copy its
            // session/gap marker to or from the interior of a window.
            return old < Rate.Length && (old == 0) == (y == 0) &&
                Bounds[old] == start && Bounds[old + 1] == stop;
        }

        // Reuse only the displayed frame, never retain it behind a preview.
        // Bound the work before skipping that preview. BuildView rechecks
        // writer identity and each exact interval against the opened reader.
        internal bool CanShift(object writer, long count, long first, long end, int height)
        {
            if (session == null || session != writer || first >= Bounds[Rate.Length] || end <= Bounds[0])
                return false;
            long stride = WaterfallCache.Stride(count);
            long alignment = (end - first) / height >= stride ? stride : 1;
            long budget = Math.Min(4096, (end - first) / 2);
            long start = first;
            int old = 0;
            for (int y = 0; y < height; y++)
            {
                long stop = Boundary(first, end, y + 1, height, alignment);
                if (!Matches(ref old, y, start, stop) && (budget -= stop - start) < 0) return false;
                start = stop;
            }
            return true;
        }

        void Project(int y, Block b, int low, int high, int width, int bandLow, int bandHigh, bool mean,
            WaterfallDisplayGrid grid, float[] peaks)
        {
            Events[y] = b.Event;
            Measurements[y] = b.Measurements;
            Times[y] = b.Time;
            recordedUs[y] = b.RecordedUs;
            Exposure[y] = b.Live;
            long total = 0, band = 0;
            for (int c = 0; c < b.Counts.Length; c++) total = checked(total + b.Counts[c]);
            for (int c = bandLow; c < bandHigh; c++) band = checked(band + b.Counts[c]);
            Rate[y] = b.Live > 0 ? (double)total / b.Live : double.NaN;
            Band[y] = b.Live > 0 ? (double)band / b.Live : double.NaN;
            Temperature[y] = b.TempTime > 0 ? b.Temp / b.TempTime : double.NaN;
            Dose[y] = b.DoseTime > 0 ? b.Dose / b.DoseTime : double.NaN;
            for (int x = 0; x < width; x++)
            {
                if (grid != null)
                {
                    int first = grid.First[x], stop = grid.End[x];
                    double value = 0;
                    for (int i = first; i < stop; i++)
                        value = mean ? value + grid.Sum(i, b.Counts) : Math.Max(value, peaks[i]);
                    Values[y * width + x] = b.Live == 0 ? float.NaN :
                        (float)(mean ? value / b.Live / (stop - first) : value);
                    continue;
                }
                int a = low + (int)((long)x * (high - low) / width);
                int end = Math.Max(a + 1, low + (int)((long)(x + 1) * (high - low) / width));
                float max = 0;
                long sum = 0;
                for (int c = a; c < end; c++)
                {
                    if (mean) sum = checked(sum + b.Counts[c]);
                    else if (b.Peak[c] > max) max = b.Peak[c];
                }
                Values[y * width + x] = b.Live == 0 ? float.NaN :
                    mean ? (float)((double)sum / b.Live / (end - a)) : max;
            }
        }

        // A bounded, contiguous prefix of the visible rows. Repartition using
        // source channels (not display pixels), so fractional bins, full-band
        // counts and the order of floating point additions stay identical.
        internal sealed class LiveRows
        {
            sealed class Entry
            {
                internal AswfRow Row;
                internal uint[] Pairs;
                internal int FieldBytes;
                internal int Cost => 256 + FieldBytes + (Pairs?.Length ?? 0) * sizeof(uint);
            }

            const int Budget = 64 * 1024 * 1024;
            readonly System.Collections.Generic.Dictionary<long, Entry> entries =
                new System.Collections.Generic.Dictionary<long, Entry>();
            readonly uint[] scratch;
            int bytes;
            long first;

            internal LiveRows(long start, int channels)
            {
                first = start;
                scratch = new uint[2 * channels];
            }

            internal void Trim(long start)
            {
                while (first < start && entries.Count > 0)
                {
                    bytes -= entries[first].Cost;
                    entries.Remove(first++);
                }
                if (entries.Count == 0) first = start;
            }

            internal bool TryRead(long index, out AswfRow row, out uint[] pairs)
            {
                if (entries.TryGetValue(index, out var entry))
                {
                    row = entry.Row;
                    pairs = entry.Pairs;
                    return true;
                }
                row = default;
                pairs = null;
                return false;
            }

            internal void Remember(long index, AswfRow row, uint[] counts)
            {
                if (index != first + entries.Count || bytes >= Budget) return;
                int used = 0;
                // Low 16 bits hold a zero-based channel. High zero escapes to
                // a full UInt32 count in the next word. Zero counts are absent.
                if (counts != null && row.LiveSeconds > 0)
                    for (int c = 0; c < counts.Length; c++)
                    {
                        uint n = counts[c];
                        if (n == 0) continue;
                        if (n <= ushort.MaxValue) scratch[used++] = (n << 16) | (uint)c;
                        else { scratch[used++] = (uint)c; scratch[used++] = n; }
                    }
                int fieldBytes = 0;
                if (row.Fields != null)
                {
                    fieldBytes = 128;
                    foreach (var field in row.Fields) fieldBytes += 128 + field.Value.Length;
                }
                if (bytes + 256 + fieldBytes + used * sizeof(uint) > Budget) return;
                if (row.Warning != null) row.Warning = string.Empty; // Only presence is needed for event markers.
                var entry = new Entry { Row = row, FieldBytes = fieldBytes };
                if (counts != null)
                {
                    entry.Pairs = new uint[used];
                    Array.Copy(scratch, entry.Pairs, used);
                }
                entries.Add(index, entry);
                bytes += entry.Cost;
            }

            internal void Accumulate(uint[] pairs, Block block, double live, bool channelPeaks,
                WaterfallDisplayGrid grid, float[] peaks)
            {
                if (grid != null) Array.Clear(scratch, 0, block.Counts.Length);
                for (int j = 0; j < pairs.Length; j++)
                {
                    uint pair = pairs[j];
                    int c = (int)(pair & 65535);
                    uint n = pair >> 16;
                    if (n == 0) n = pairs[++j];
                    block.Counts[c] = checked(block.Counts[c] + n);
                    if (channelPeaks)
                    {
                        float rate = (float)(n / live);
                        if (rate > block.Peak[c]) block.Peak[c] = rate;
                    }
                    if (grid != null) scratch[c] = n;
                }
                if (grid == null) return;
                // A compressed peak is a sum within ONE row, not a sum of
                // channel maxima. Only bins touched by nonzero counts can win.
                int next = grid.First[0], end = grid.End[grid.End.Length - 1];
                for (int j = 0; j < pairs.Length; j++)
                {
                    uint pair = pairs[j];
                    if ((pair >> 16) == 0) j++;
                    int c = (int)(pair & 65535);
                    if (c >= grid.Limit) break;
                    int firstBin = (int)((long)c * grid.Count / grid.Channels);
                    int lastBin = (int)(((long)(c + 1) * grid.Count - 1) / grid.Channels);
                    for (int bin = Math.Max(firstBin, next); bin <= lastBin && bin < end; bin++)
                    {
                        float rate = (float)(grid.Sum(bin, null, null, scratch) / live);
                        if (rate > peaks[bin]) peaks[bin] = rate;
                    }
                    next = Math.Max(next, lastBin + 1);
                }
            }
        }

        internal sealed class Cursor
        {
            readonly IWaterfallReader reader;
            readonly int[] bins;
            AswfRow prior;
            long previous = -2;
            System.Collections.Generic.Dictionary<ulong, ulong> identities;

            readonly bool channelPeaks;
            internal LiveRows History;
            internal bool Reused;
            internal AswfRow? Tail => previous < 0 ? (AswfRow?)null : prior;
            internal void Resume(long end, AswfRow? tail)
            {
                previous = tail.HasValue ? end - 1 : -2;
                prior = tail.GetValueOrDefault();
            }

            readonly WaterfallDisplayGrid peakGrid;
            internal readonly float[] Peaks;

            internal Cursor(IWaterfallReader reader, WaterfallDisplayGrid peakGrid = null, bool channelPeaks = true)
            {
                this.channelPeaks = channelPeaks;
                this.peakGrid = peakGrid;
                if (peakGrid != null) Peaks = new float[peakGrid.Count];
                this.reader = reader;
                // ASWF cache blocks retain their fixed 8192-channel layout, including zero padding.
                bins = new int[reader is AswfReader ? 8192 : reader.ChannelCount];
            }

            internal void Fill(Block b, long start, long end, CancellationToken token, bool single = false)
            {
                b.Clear();
                if (Peaks != null) Array.Clear(Peaks, 0, Peaks.Length);
                // A bin contained in a single G64 group needs no scratch row.
                // Other grids still use the fractional projection below.
                bool grouped = peakGrid != null && peakGrid.GroupSize > 0 && 64 % peakGrid.GroupSize == 0;
                var totals = !single && History == null && (peakGrid == null || grouped) ? b.Counts : null;
                var peaks = grouped ? Peaks : channelPeaks ? b.Peak : null;
                bool aggregate = end - start > 1 && reader is AswfV7Reader source && source.Indexed;
                if (aggregate)
                {
                    if (identities == null) identities = new System.Collections.Generic.Dictionary<ulong, ulong>();
                    else identities.Clear();
                }
                for (long i = start; i < end; i++)
                {
                    token.ThrowIfCancellationRequested();
                    AswfRow row;
                    uint[] wide = null;
                    if (History != null && History.TryRead(i, out row, out var packed))
                    {
                        Reused = true;
                        if (packed == null)
                        {
                            b.AddExposure(row.ExposureUs);
                            b.Mark("WaterfallEventOtherGrid");
                            previous = -2;
                            continue;
                        }
                        b.Mark(Event(row, i == previous + 1));
                        double live = b.AddTime(row);
                        if (live > 0) History.Accumulate(packed, b, live, channelPeaks, peakGrid, Peaks);
                        previous = i;
                        prior = row;
                        continue;
                    }
                    if (reader is AswfV7Reader v7)
                    {
                        wide = v7.OverviewRow(i, out row, out bool duplicate, out bool added, single,
                            aggregate ? identities : null, totals, peaks, groupLimit: grouped ? peakGrid.Limit : -1);
                        if (added)
                        {
                            b.Mark(Event(row, i == previous + 1));
                            b.AddTime(row);
                            previous = i;
                            prior = row;
                            continue;
                        }
                        History?.Remember(i, row, wide);
                        if (wide == null)
                        {
                            // The recording includes rows outside the selected display grid.
                            b.AddExposure(row.ExposureUs);
                            if (duplicate)
                            {
                                b.Mark("WaterfallEventWarning");
                                if (previous == i - 1) previous = i;
                                continue;
                            }
                            b.Mark("WaterfallEventOtherGrid");
                            previous = -2;
                            continue;
                        }
                    }
                    else if (!reader.ReadRow(i, bins, out row))
                    {
                        b.RecordedUs = -1;
                        b.Mark("WaterfallEventCrcError");
                        previous = -2;
                        continue;
                    }
                    b.Mark(Event(row, i == previous + 1));
                    b.Add(row, bins, wide, channelPeaks);
                    double seconds = row.LiveSeconds;
                    if (peakGrid != null && seconds > 0)
                    {
                        int endBin = peakGrid.End[peakGrid.End.Length - 1];
                        for (int j = peakGrid.First[0]; j < endBin; j++)
                        {
                            float rate = (float)(peakGrid.Sum(j, null, bins, wide) / seconds);
                            if (rate > Peaks[j]) Peaks[j] = rate;
                        }
                    }
                    previous = i;
                    prior = row;
                }
            }

            internal string FirstEvent(AswfRow row, long index) => Event(row, previous == index - 1);

            // Closed masks 15 and 31, native channels only. Keep floating
            // point additions in row order even when a leaf cannot be cached.
            internal string ReadPart(Block part, Block line, WaterfallSummaryTree.Run run,
                long start, long stop, CancellationToken token)
            {
                part.Clear();
                var source = (AswfV7Reader)reader;
                string first = null;
                for (long i = start; i < stop; i++)
                {
                    token.ThrowIfCancellationRequested();
                    var wide = source.OverviewRow(i, out var row, out _, out bool added, false, null,
                        part.Counts, channelPeaks ? part.Peak : null, batch: stop - start >= 64);
                    if (!added && wide == null)
                    {
                        run.Valid = false;
                        line.AddExposure(row.ExposureUs);
                        line.Mark("WaterfallEventOtherGrid");
                        previous = -2;
                        continue;
                    }
                    string marker = FirstEvent(row, i);
                    if (i == start) first = marker;
                    run.Append(ref row, marker, i == start);
                    line.Mark(marker);
                    WaterfallMeasurements.AddRow(ref run.Measurements, row);
                    row.Fields = null;
                    line.AddTime(row, false);
                    if (!added) part.Add(row, bins, wide, channelPeaks);
                    previous = i;
                    prior = row;
                }
                source.FinishPart();
                run.Tail = prior;
                WaterfallMeasurements.Merge(ref line.Measurements, run.Measurements);
                return first;
            }

            string Event(AswfRow row, bool adjacent)
            {
                if ((row.RowFlags & 0x14) != 0) return "WaterfallEventGap";
                if ((row.RowFlags & 0x8080) != 0) return "WaterfallEventReset";
                if (row.LiveSeconds == 0 && (row.RowFlags & 8) == 0) return "WaterfallEventZeroDuration";
                if (!row.HasDate) return "WaterfallEventClock";
                // v7 exposure is live time. It can differ from wall time without a gap.
                if (!(reader is AswfV7Reader) && adjacent && prior.HasDate && Math.Abs((row.UtcTicks > 0 && prior.UtcTicks > 0
                    ? (row.UtcTicks - prior.UtcTicks) / (double)TimeSpan.TicksPerSecond
                    : row.Timestamp - prior.Timestamp) - row.LiveSeconds) > 2)
                    return "WaterfallEventGap";
                if (adjacent && (row.Session != prior.Session || (row.RowFlags & 0x20) != 0)) return "WaterfallEventSession";
                if (adjacent && row.Sequence != unchecked(prior.Sequence + 1)) return "WaterfallEventGap";
                return row.Warning == null ? null : "WaterfallEventWarning";
            }
        }
    }
}
