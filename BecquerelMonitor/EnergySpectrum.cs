using System;
using System.Globalization;
using System.Xml.Serialization;

namespace BecquerelMonitor
{
    public enum LiveTimeSource { Unknown, Calculated, DeviceMeasured, AssumedRealTime, Combined }
    public enum LiveTimeStatus { Unknown, Valid, Saturated, Invalid, HighDeadTime, Pending }

    // Optional XML element. Its absence is the old file format where zero meant unknown.
    public sealed class LiveTimeRecord
    {
        public LiveTimeSource Source { get; set; }
        public LiveTimeStatus Status { get; set; }
        public double PeakDeadFraction { get; set; }
        public int OverloadIntervals { get; set; }
        public double OverloadSeconds { get; set; }
        public double FirstOverloadSecond { get; set; }
        public double LastOverloadSecond { get; set; }

        // Only compare complete, non-overlapping acquisition windows. Repeated UI
        // ticks and duplicates of the same packet must not count as extra intervals.
        private double start;
        private long counts;
        private double tau;
        private bool sampling;
        // A missing REST clock can temporarily select the model. Keep the last
        // device reading across those packets, independent of the current source.
        private double lastDeviceLive;

        internal void CheckClock(double live)
        {
            if (live + 1 < lastDeviceLive) Status = LiveTimeStatus.Invalid;
            if (live > lastDeviceLive && Finite(live)) lastDeviceLive = live;
        }

        internal bool Unreliable => Status == LiveTimeStatus.Invalid || Status == LiveTimeStatus.Saturated
            || Status == LiveTimeStatus.Pending || OverloadIntervals > 0;

        public LiveTimeRecord Clone()
        {
            var copy = (LiveTimeRecord)MemberwiseClone();
            copy.sampling = false;
            return copy;
        }

        internal static LiveTimeRecord Combine(EnergySpectrum a, EnergySpectrum b)
        {
            if (a.Exposure == null && b.Exposure == null) return null;
            var x = a.Exposure ?? new LiveTimeRecord();
            var y = b.Exposure ?? new LiveTimeRecord();
            bool saturated = x.Status == LiveTimeStatus.Saturated || y.Status == LiveTimeStatus.Saturated;
            return new LiveTimeRecord
            {
                Source = LiveTimeSource.Combined,
                Status = saturated ? LiveTimeStatus.Saturated :
                    a.HasUnreliableLiveTime || b.HasUnreliableLiveTime ? LiveTimeStatus.Invalid :
                    x.Status == LiveTimeStatus.HighDeadTime || y.Status == LiveTimeStatus.HighDeadTime
                        ? LiveTimeStatus.HighDeadTime : LiveTimeStatus.Unknown,
                PeakDeadFraction = Math.Max(x.PeakDeadFraction, y.PeakDeadFraction),
                OverloadIntervals = checked(x.OverloadIntervals + y.OverloadIntervals),
                OverloadSeconds = x.OverloadSeconds + y.OverloadSeconds,
                FirstOverloadSecond = x.OverloadIntervals > 0 ? x.FirstOverloadSecond :
                    y.OverloadIntervals > 0 ? a.MeasurementTime + y.FirstOverloadSecond : 0,
                LastOverloadSecond = y.OverloadIntervals > 0 ? a.MeasurementTime + y.LastOverloadSecond : x.LastOverloadSecond
            };
        }

        internal void Observe(double time, long total, double deadTime, double live, double warning)
        {
            bool measured = Source == LiveTimeSource.DeviceMeasured;
            if (Status == LiveTimeStatus.Pending) Status = LiveTimeStatus.Unknown;
            if (time < 0 || !Finite(time) || total < 0 || !(deadTime >= 0) || !Finite(deadTime)
                || !Finite(live) || live < 0 || live > time)
            {
                Status = LiveTimeStatus.Invalid;
                return;
            }
            if (time == 0)
            {
                if (!Unreliable && total > 0) Status = LiveTimeStatus.Pending;
                return;
            }
            if (measured && live == 0)
            {
                // A whole-second hardware clock can still read zero at startup.
                if (!Unreliable) Status = LiveTimeStatus.Pending;
                return;
            }
            double fraction = measured ? 1 - live / time : total * deadTime / time;
            if (measured) sampling = false;
            PeakDeadFraction = Math.Max(PeakDeadFraction, Math.Min(1, fraction));
            if (!measured && (!sampling || time < start || total < counts || deadTime != tau || time - start >= 1))
            {
                bool cumulative = !sampling || time < start || total < counts || deadTime != tau;
                if (cumulative)
                {
                    start = 0;
                    counts = 0;
                }
                double duration = time - start;
                double occupied = (total - counts) * deadTime;
                PeakDeadFraction = Math.Max(PeakDeadFraction, Math.Min(1, occupied / duration));
                if (occupied >= duration && (!cumulative || OverloadIntervals == 0))
                {
                    if (OverloadIntervals == 0) FirstOverloadSecond = start;
                    LastOverloadSecond = time;
                    OverloadSeconds += duration;
                    if (OverloadIntervals < int.MaxValue) OverloadIntervals++;
                }
                sampling = true;
                tau = deadTime;
                counts = total;
                start = time;
            }
            if (Status == LiveTimeStatus.Invalid) return;
            if (Status == LiveTimeStatus.Saturated || OverloadIntervals > 0 || live == 0 || (!measured && fraction >= 1))
                Status = LiveTimeStatus.Saturated;
            else Status = warning > 0 && warning < 1 && PeakDeadFraction >= warning
                ? LiveTimeStatus.HighDeadTime : LiveTimeStatus.Valid;
        }

        internal static bool Finite(double value) => !double.IsInfinity(value) && !double.IsNaN(value);
    }

    public class EnergySpectrum
    {
        public int NumberOfChannels
        {
            get
            {
                return this.numberOfChannels;
            }
            set
            {
                this.numberOfChannels = value;
            }
        }

        public double ChannelPitch
        {
            get
            {
                return this.channelPitch;
            }
            set
            {
                this.channelPitch = value;
            }
        }

        [XmlElement(typeof(PolynomialEnergyCalibration))]
        public EnergyCalibration EnergyCalibration
        {
            get
            {
                return this.energyCalibration;
            }
            set
            {
                this.energyCalibration = value;
            }
        }

        public long ValidPulseCount
        {
            get
            {
                return this.validPulseCount;
            }
            set
            {
                this.validPulseCount = value;
            }
        }

        public long TotalPulseCount
        {
            get
            {
                return this.totalPulseCount;
            }
            set
            {
                this.totalPulseCount = value;
            }
        }

        public double MeasurementTime
        {
            get
            {
                return this.measurementTime;
            }
            set
            {
                this.measurementTime = value;
            }
        }

        public LiveTimeRecord Exposure { get; set; }

        [XmlIgnore]
        public bool HasUnreliableLiveTime => Exposure != null && (Exposure.Unreliable
            || !LiveTimeRecord.Finite(liveTime) || !LiveTimeRecord.Finite(measurementTime)
            || liveTime < 0 || liveTime > measurementTime
            || (liveTime == 0 && measurementTime > 0 && Exposure.Status == LiveTimeStatus.Valid));

        [XmlIgnore]
        public double ObservedCountRate => measurementTime > 0 && LiveTimeRecord.Finite(measurementTime)
            ? validPulseCount / measurementTime : 0;

        public void SetCalculatedLiveTime(double seconds, double tau, double warning = 0)
        {
            measurementTime = seconds;
            long events = TotalPulseCount; // rejected pulses also occupy the electronics
            liveTime = events == 0 && seconds > 0 ? seconds :
                Utils.LiveTime.Calculate(seconds, events, tau);
            if (Exposure == null) Exposure = new LiveTimeRecord();
            Exposure.Source = tau == 0 ? LiveTimeSource.AssumedRealTime : LiveTimeSource.Calculated;
            Exposure.Observe(seconds, events, tau, liveTime, warning);
            if (HasUnreliableLiveTime) liveTime = 0;
        }

        public void SetDeviceLiveTime(double seconds, double live, double warning = 0)
        {
            // A whole-second device clock may repeat. A rollback beyond one tick
            // within the same acquisition invalidates its cumulative exposure.
            if (Exposure == null) Exposure = new LiveTimeRecord();
            if (Exposure.Source == LiveTimeSource.DeviceMeasured && seconds >= measurementTime)
                Exposure.CheckClock(liveTime);
            Exposure.CheckClock(live);
            SetAdjustedDeviceLiveTime(seconds, live, warning);
        }

        // AmplitudaSerialSession.Apply checks the raw clock before accepting a frame.
        // Its estimate for a running block includes a page-read correction which
        // disappears at Stop or Pour, so this estimate need not be monotonic.
        internal void SetAdjustedDeviceLiveTime(double seconds, double live, double warning)
        {
            if (Exposure == null) Exposure = new LiveTimeRecord();
            measurementTime = seconds;
            liveTime = live;
            Exposure.Source = LiveTimeSource.DeviceMeasured;
            Exposure.Observe(seconds, TotalPulseCount, 0, live, warning);
            if (HasUnreliableLiveTime) liveTime = 0;
        }

        public double LiveTime
        {
            get
            {
                return this.liveTime;
            }
            set
            {
                this.liveTime = value;
            }
        }

        /// <summary>
        /// (`AMBER35`, 15.09.2026) ЗНАМЕНАТЕЛЬ СКОРОСТИ СЧЁТА этого спектра —
        /// при явном отказе 0 (вычисление запрещено), для остальных — живое
        /// время, если задано (&gt; 0), иначе полное. Правило одно на
        /// всё приложение и живёт в <see cref="Utils.LiveTime.Effective"/>;
        /// здесь только вход к нему. На него делят активность выделения, зоны,
        /// мощность дозы, нормировку фона при вычитании, график в имп/с и
        /// разбор FSA. ⛔ Делить на <see cref="MeasurementTime"/> напрямую —
        /// дефект: при мёртвом времени одна линия несла бы две скорости.
        /// Подписи «время измерения» (таблица, заголовок CSV, статус) —
        /// по-прежнему <see cref="MeasurementTime"/>: это подпись, а не
        /// знаменатель. Не сериализуется: производная величина.
        /// </summary>
        [XmlIgnore]
        public double EffectiveLiveTime
        {
            get
            {
                return HasUnreliableLiveTime ? 0 : Utils.LiveTime.Effective(this.liveTime, this.measurementTime);
            }
        }

        public long NumberOfSamples
        {
            get
            {
                return this.numberOfSamples;
            }
            set
            {
                this.numberOfSamples = value;
            }
        }

        public CDATA SerialNumber
        {
            get
            {
                return this.serialnumber;
            }
            set
            {
                this.serialnumber = value;
            }
        }

        [XmlArrayItem("DataPoint")]
        public int[] Spectrum
        {
            get
            {
                return this.spectrum;
            }
            set
            {
                this.spectrum = value;
            }
        }

        [XmlIgnore]
        public double[] DrawingSpectrum
        {
            get
            {
                return this.drawingSpectrum;
            }
            set
            {
                this.drawingSpectrum = value;
            }
        }

        public EnergySpectrum()
        {
        }

        public EnergySpectrum(double channelPitch, int numberOfChannels)
        {
            this.channelPitch = channelPitch;
            this.numberOfChannels = numberOfChannels;
            this.spectrum = new int[numberOfChannels];
        }

        public EnergySpectrum(EnergySpectrum_097b old)
        {
            this.numberOfChannels = old.NumberOfChannels;
            this.channelPitch = old.ChannelPitch;
            // (`AMBER201`, мелочь 2.11, 05.10.2026) Линейная шкала — ДВА коэффициента
            // при степени 1: `CheckCalibration` отвергает степень 1 с набором из
            // трёх, и файл 0.97b после преобразования всё равно уходил в вопрос
            // «сбросить калибровку?» (замер `Fix201Probe`, случай 2.11).
            PolynomialEnergyCalibration polynomialEnergyCalibration = new PolynomialEnergyCalibration();
            polynomialEnergyCalibration.PolynomialOrder = 1;
            polynomialEnergyCalibration.Coefficients = new double[] { old.EnergyOffset, old.EnergyCoefficient };
            this.energyCalibration = polynomialEnergyCalibration;
            this.totalPulseCount = old.TotalPulseCount;
            this.validPulseCount = old.ValidPulseCount;
            this.measurementTime = old.MeasurementTime;
            this.numberOfSamples = old.NumberOfSamples;
            this.spectrum = old.Spectrum;
        }

        public void Increment(double value)
        {
            if (this.spectrum == null || !(value >= 0.0)
                || !(this.channelPitch > 0.0) || double.IsInfinity(this.channelPitch))
                return;

            double channel = value / this.channelPitch;
            if (channel < this.numberOfChannels && channel < this.spectrum.Length)
            {
                // Neither counter may change if the other no longer fits.
                int bin = checked(this.spectrum[(int)channel] + 1);
                long valid = checked(this.validPulseCount + 1);
                this.spectrum[(int)channel] = bin;
                this.validPulseCount = valid;
            }
        }

        public void Initialize()
        {
            this.spectrum = new int[this.numberOfChannels];
            this.totalPulseCount = 0;
            this.validPulseCount = 0;
            this.measurementTime = 0.0;
            this.numberOfSamples = 0L;
            this.liveTime = 0.0;
            this.Exposure = null;
        }

        /// <summary>
        /// ⛔ СНИМОК СПЕКТРА БЕЗ ЭНЕРГЕТИЧЕСКОЙ КАЛИБРОВКИ ОТКАЗЫВАЕТ СЛОВАМИ,
        /// А НЕ <see cref="NullReferenceException"/> (`A95`).
        ///
        /// Прежде здесь стояло голое <c>this.energyCalibration.Clone()</c>, и
        /// спектр без калибровки убивал снимок пустым NRE — «Ссылка на объект
        /// не указывает на экземпляр объекта», без единого слова о том, ЧЕГО
        /// не хватает. Дороже всего это обошлось разложению: <c>FsaOverlay</c>
        /// снимает спектр ПЕРВОЙ строкой <c>Launch</c>, ловит там всё подряд и
        /// показывал «Полноспектральное разложение не удалось» — причина до
        /// человека не доезжала вовсе. Найдено 03.09.2026 тем, что из-за этого
        /// ВПУСТУЮ проходил положительный контроль опыта: обе половины молчали
        /// одинаково.
        ///
        /// ⛔ Подставлять калибровку здесь НЕЛЬЗЯ, и это не осторожность.
        /// Единственное, что можно подставить, — <c>new
        /// PolynomialEnergyCalibration()</c>, то есть y = x: номер канала
        /// объявляется энергией. Ровно этим «исправляет» такой спектр
        /// <c>DocumentManager.CheckDocument(doCorrections: true)</c>, и там это
        /// осознанное решение над ОТКРЫВАЕМЫМ ФАЙЛОМ, о котором человека
        /// спрашивают; молча делать то же самое в операции КОПИРОВАНИЯ значило
        /// бы выдать чужую шкалу за настоящую.
        ///
        /// ⛔ Пропустить <c>null</c> насквозь — тоже нельзя: отказ переехал бы
        /// вглубь потребителя, где у него уже нет ни имени спектра, ни повода.
        ///
        /// Законен ли спектр без калибровки на этом пути — НЕТ, и это говорит
        /// само приложение: <c>CheckDocument</c> без поправок возвращает на нём
        /// <c>false</c> (документ не годен), а <c>FsaAnalyzer.Analyze</c>
        /// отдельной проверкой отказывается разбирать спектр с
        /// <c>EnergyCalibration == null</c>. Поэтому здесь — названный отказ.
        /// </summary>
        public EnergySpectrum Clone()
        {
            if (this.energyCalibration == null)
            {
                throw new InvalidOperationException(
                    "EnergySpectrum.Clone: у спектра нет энергетической калибровки"
                    + " (EnergyCalibration == null, каналов " + this.numberOfChannels.ToString(CultureInfo.InvariantCulture)
                    + "). Снять копию нечего: без шкалы энергии спектр не годен"
                    + " ни для разложения, ни для поиска пиков, а подставить"
                    + " калибровку значило бы объявить номер канала энергией.");
            }

            EnergySpectrum returnValue = new EnergySpectrum(this.channelPitch, this.numberOfChannels);
            returnValue.spectrum = (int[]) this.spectrum.Clone();
            if (this.drawingSpectrum != null)
            {
                returnValue.drawingSpectrum = (double[])this.drawingSpectrum.Clone();
            } else
            {
                returnValue.drawingSpectrum = new double[this.numberOfChannels];
            }
            
            returnValue.channelPitch = this.channelPitch;
            returnValue.numberOfChannels = this.numberOfChannels;
            returnValue.measurementTime = this.measurementTime;
            returnValue.liveTime = this.liveTime;
            returnValue.Exposure = Exposure?.Clone();
            returnValue.energyCalibration = this.energyCalibration.Clone();
            returnValue.numberOfSamples = this.numberOfSamples;
            returnValue.totalPulseCount = this.totalPulseCount;
            returnValue.validPulseCount = this.validPulseCount;
            returnValue.serialnumber = this.serialnumber;

            return returnValue;
        }

        int numberOfChannels;

        double channelPitch = 0.04;

        EnergyCalibration energyCalibration;

        long totalPulseCount;

        long validPulseCount;

        double measurementTime;

        double liveTime;

        long numberOfSamples;

        int[] spectrum;

        double[] drawingSpectrum;

        CDATA serialnumber;
    }
}
