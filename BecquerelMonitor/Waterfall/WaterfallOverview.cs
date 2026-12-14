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
        internal readonly int Channels, Limit;
        internal int Count => edges.Length - 1;

        internal WaterfallDisplayGrid(int channels, int count, int limit, int left, int right, int width)
        {
            Channels = channels;
            Limit = limit;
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
        internal readonly long[] Times, Bounds;
        internal readonly string[] Events;
        internal readonly bool Sampled;
        internal bool Cached;

        WaterfallOverview(int width, int height, bool sampled)
        {
            Values = new float[checked(width * height)];
            Rate = new double[height];
            Band = new double[height];
            Temperature = new double[height];
            Dose = new double[height];
            Times = new long[height];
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
            bool mean, bool quick, CancellationToken token, bool navigating, WaterfallDisplayGrid grid)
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
            var cursor = new Cursor(reader, peakGrid);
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
                    cursor = new Cursor(reader);
                }
            }

            // Bound random reads per interactive frame even on a very long recording.
            int budget = navigating ? 128 : 256;
            bool sampled = quick && n > budget;
            if (sampled) height = Math.Min(budget, height);
            var result = new WaterfallOverview(width, height, sampled);
            result.Partition(first, end, sampled ? 1 : alignment);
            for (int y = 0; y < height; y++)
            {
                long start = result.Bounds[y], stop = result.Bounds[y + 1];
                if (sampled)
                {
                    long pos = y == 0 ? first : y == height - 1 ? last : (start + stop - 1) / 2;
                    cursor.Fill(block, pos, pos + 1, token, true);
                }
                else cursor.Fill(block, start, stop, token);
                result.Project(y, block, low, high, width, bandLow, bandHigh, mean, grid, cursor.Peaks);
            }
            return result;
        }

        void Partition(long first, long end, long alignment)
        {
            Bounds[0] = first;
            Bounds[Rate.Length] = end;
            for (int y = 1; y < Rate.Length; y++)
            {
                long row = first + ((end - first) * y + Rate.Length - 1) / Rate.Length;
                Bounds[y] = row - row % alignment;
            }
        }

        void Project(int y, Block b, int low, int high, int width, int bandLow, int bandHigh, bool mean,
            WaterfallDisplayGrid grid, float[] peaks)
        {
            Events[y] = b.Event;
            Times[y] = b.Time;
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

        internal sealed class Cursor
        {
            readonly IWaterfallReader reader;
            readonly int[] bins;
            AswfRow prior;
            long previous = -2;
            System.Collections.Generic.Dictionary<ulong, ulong> identities;

            readonly WaterfallDisplayGrid peakGrid;
            internal readonly float[] Peaks;

            internal Cursor(IWaterfallReader reader, WaterfallDisplayGrid peakGrid = null)
            {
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
                    if (reader is AswfV7Reader v7)
                    {
                        wide = v7.OverviewRow(i, out row, out bool duplicate, single, aggregate ? identities : null);
                        if (wide == null)
                        {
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
                        b.Mark("WaterfallEventCrcError");
                        previous = -2;
                        continue;
                    }
                    b.Mark(Event(row, i == previous + 1));
                    b.Add(row, bins, wide);
                    if (peakGrid != null && row.LiveSeconds > 0)
                    {
                        int endBin = peakGrid.End[peakGrid.End.Length - 1];
                        for (int j = peakGrid.First[0]; j < endBin; j++)
                        {
                            float rate = (float)(peakGrid.Sum(j, null, bins, wide) / row.LiveSeconds);
                            if (rate > Peaks[j]) Peaks[j] = rate;
                        }
                    }
                    previous = i;
                    prior = row;
                }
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
