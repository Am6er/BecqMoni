using System;
using System.Threading.Tasks;

namespace BecquerelMonitor.FWHMPeakDetector
{
    public class Spectrum
    {
        public double[] counts;
        public double[] bin_edges_raw;
        public double[] bin_widths_raw;
        public double[] bin_centers_raw;

        /// <summary>
        /// (П265) Добавка к дисперсии канала сверх его отсчёта; <c>null</c> — нет
        /// (дисперсия канала = отсчёт, Пуассон). Нужна вычтенному спектру: его
        /// отсчёт — разность, а дисперсия разности — сумма
        /// (<c>SpectrumAriphmetics.SubstractVarianceExcess</c>). Пересыпка
        /// (<see cref="combine_bins"/>) складывает её так же, как отсчёты.
        /// </summary>
        public double[] extra_variance;

        public Spectrum(EnergySpectrum energySpectrum)
        {
            this.counts = new double[energySpectrum.NumberOfChannels];
            this.bin_edges_raw = new double[counts.Length + 1];
            this.bin_centers_raw = new double[counts.Length + 1];
            this.bin_widths_raw = new double[counts.Length + 1];

            Parallel.For(0, counts.Length, i => {
                this.counts[i] = Convert.ToDouble(energySpectrum.Spectrum[i]);
                this.bin_edges_raw[i] = Convert.ToDouble(i);
            });

            // Store spectrum length in last channel
            this.bin_edges_raw[counts.Length] = Convert.ToDouble(counts.Length);

            Parallel.For(0, this.bin_centers_raw.Length - 1, i =>
            {
                this.bin_centers_raw[i] = (this.bin_edges_raw[i + 1] + this.bin_edges_raw[i]) / 2.0;
                this.bin_widths_raw[i] = this.bin_edges_raw[i + 1] - this.bin_edges_raw[i];
            });
        }

        /*
            Find the Spectrum bin index or indices containing x-axis value(s) x.

            One might think that if the Spectrum has uniform binning, we could just
            solve the linear equation between bin indices and x-axis values.
            However, this can introduce enough precision loss to change the index.
            As such, we use searchsorted to bisect for the insertion point where x
            would fit in a list of bin edges, then subtract 1 to get the index of
            the low edge. The numpy searchsorted method is only ~1.4 us per loop.

            Args:
              x: value(s) whose bin to find

            Raises:
              SpectrumError: if x is outside the bin edges or equal to up edge

            Returns:
              The integer bin index or indices containing x
        */
        public int find_bin_index(double x)
        {
            if (x < bin_edges_raw[0])
            {
                throw new SpectrumError("requested x is < lowest bin edge");
            }
            if (x >= bin_edges_raw[bin_edges_raw.Length - 1])
            {
                throw new SpectrumError("requested x is >= highest bin edge");
            }
            int retval = 0;
            for (int i = 1; i < bin_edges_raw.Length; i++)
            {
                if (x >= bin_edges_raw[i - 1] && x < bin_edges_raw[i])
                {
                    retval = i - 1;
                    break;
                }
            }
            return retval;
        }

        public void combine_bins(int mul)
        {
            if (mul <= 0)
                throw new ArgumentOutOfRangeException(nameof(mul));
            if (mul == 1 || mul > this.counts.Length)
                return;

            int size = 1 + (this.counts.Length - 1) / mul;
            var groupedCounts = new double[size];
            var groupedEdges = new double[size + 1];
            var groupedCenters = new double[size + 1];
            var groupedWidths = new double[size + 1];
            double[] groupedVariance = this.extra_variance != null ? new double[size] : null;

            groupedEdges[0] = this.bin_edges_raw[0];
            for (int i = 0; i < size; i++)
            {
                int first = i * mul;
                int end = first + Math.Min(mul, this.counts.Length - first);
                for (int j = first; j < end; j++)
                {
                    groupedCounts[i] += this.counts[j];
                    if (groupedVariance != null && j < this.extra_variance.Length)
                        groupedVariance[i] += this.extra_variance[j];
                }
                groupedEdges[i + 1] = this.bin_edges_raw[end];
                groupedCenters[i] = (groupedEdges[i] + groupedEdges[i + 1]) / 2.0;
                groupedWidths[i] = groupedEdges[i + 1] - groupedEdges[i];
            }

            this.counts = groupedCounts;
            this.bin_edges_raw = groupedEdges;
            this.bin_centers_raw = groupedCenters;
            this.bin_widths_raw = groupedWidths;
            this.extra_variance = groupedVariance;
        }
    }
}
