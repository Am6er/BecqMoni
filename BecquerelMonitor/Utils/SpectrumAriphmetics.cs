using BecquerelMonitor.Properties;
using MathNet.Numerics;
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace BecquerelMonitor.Utils
{
    public class SpectrumAriphmetics
    {
        public SpectrumAriphmetics()
        {

        }

        public SpectrumAriphmetics(DocEnergySpectrum docenergySpectrum)
        {
            this.MainSpectrum = docenergySpectrum;
        }

        public SpectrumAriphmetics(EnergySpectrum energySpectrum)
        {
            this.EnergySpectrum = energySpectrum.Clone();
        }

        public SpectrumAriphmetics(FwhmCalibration fwhmCalibration, EnergySpectrum energySpectrum, SmoothingMethod smoothingMethod)
        {
            this.FwhmCalibration = fwhmCalibration;
            this.EnergySpectrum = energySpectrum.Clone();
            int countlimit = GlobalConfigManager.GetInstance().GlobalConfig.ChartViewConfig.CountLimit;
            bool progressiveSmooth = GlobalConfigManager.GetInstance().GlobalConfig.ChartViewConfig.ProgresiveSmooth;
            switch (smoothingMethod)
            {
                case SmoothingMethod.SimpleMovingAverage:
                    int points = GlobalConfigManager.GetInstance().GlobalConfig.ChartViewConfig.NumberOfSMADataPoints;
                    this.EnergySpectrum.Spectrum = SMA(this.EnergySpectrum.Spectrum, points, countlimit: countlimit, progressive: progressiveSmooth);
                    break;
                case SmoothingMethod.WeightedMovingAverage:
                    points = GlobalConfigManager.GetInstance().GlobalConfig.ChartViewConfig.NumberOfWMADataPoints;
                    this.EnergySpectrum.Spectrum = WMA(this.EnergySpectrum.Spectrum, points, countlimit: countlimit, progressive: progressiveSmooth);
                    break;
            }
        }

        // Уточнение центроида пика по ядру: центр масс (интенсивно-взвешенное
        // среднее) на фоново-вычтенных отсчётах, по смежным бинам выше полумаксимума
        // вокруг вершины. Даёт субканальную позицию и устойчив к шуму и приплюснутым
        // вершинам (в отличие от сырого argmax, который скачет на один бин). Ограничение
        // ядра полумаксимумом отсекает хвосты и удалённых соседей.
        // Проверено на синтетике (плоские/шумные/наклонный фон) и на реальных спектрах.
        // useCenterOfMass=false возвращает сырой argmax (максимальный бин) — для
        // сравнения методов (переключается флагом в конфиге детекции).
        public double FindCentroid(EnergySpectrum energySpectrum, int centroid, int low_boundary, int high_boundary, bool useCenterOfMass = true)
        {
            int[] source = energySpectrum.Spectrum;
            double[] counts = new double[source.Length];
            for (int i = 0; i < source.Length; i++)
            {
                counts[i] = source[i];
            }

            return FindCentroid(counts, energySpectrum.NumberOfChannels, centroid,
                                low_boundary, high_boundary, useCenterOfMass);
        }

        /// <summary>
        /// То же по ГОТОВЫМ отсчётам (`A45`) — для видов, где нарисованное не
        /// лежит в `EnergySpectrum`: в режиме FSA центроид выделенного пика обязан
        /// считаться по спектру ЗА ВЫЧЕТОМ ФОНА, иначе фон тянет центр масс на
        /// себя.
        /// </summary>
        public double FindCentroid(double[] spectrum, int numberOfChannels, int centroid, int low_boundary, int high_boundary, bool useCenterOfMass = true)
        {
            if (spectrum == null) return low_boundary;
            if (low_boundary < 0) low_boundary = 0;
            if (high_boundary >= numberOfChannels) high_boundary = numberOfChannels - 1;
            if (high_boundary >= spectrum.Length) high_boundary = spectrum.Length - 1;
            if (high_boundary <= low_boundary)
            {
                return low_boundary;
            }
            if (high_boundary - low_boundary < 3)
            {
                // Argmax over the whole window. The old code compared only the two
                // boundaries and never considered the interior channels.
                int best = low_boundary;
                for (int i = low_boundary + 1; i <= high_boundary; i++)
                {
                    if (spectrum[i] > spectrum[best])
                    {
                        best = i;
                    }
                }
                return best;
            }

            // Вершина и фон (минимум) в окне.
            int apex = low_boundary;
            double apexCounts = spectrum[low_boundary];
            double bg = spectrum[low_boundary];
            for (int i = low_boundary; i <= high_boundary; i++)
            {
                double v = spectrum[i];
                if (v > apexCounts) { apexCounts = v; apex = i; }
                if (v < bg) { bg = v; }
            }

            if (!useCenterOfMass)
            {
                // Прежний метод: максимальный бин.
                return apex;
            }

            double height = apexCounts - bg;
            if (height <= 0.0)
            {
                return apex;
            }

            // Смежные бины выше полумаксимума вокруг вершины (ядро пика).
            double threshold = bg + 0.5 * height;
            int left = apex;
            while (left > low_boundary && spectrum[left - 1] > threshold)
            {
                left--;
            }
            int right = apex;
            while (right < high_boundary && spectrum[right + 1] > threshold)
            {
                right++;
            }

            // Центр масс по ядру на фоново-вычтенных весах.
            double weightSum = 0.0;
            double weightedPos = 0.0;
            for (int i = left; i <= right; i++)
            {
                double w = spectrum[i] - bg;
                if (w <= 0.0) continue;
                weightSum += w;
                weightedPos += i * w;
            }

            if (weightSum <= 0.0)
            {
                return apex;
            }

            return weightedPos / weightSum;
        }

        double Ln(double x)
        {
            if (x < 1) return 0.0;
            return Math.Log(x);
        }

        /// <summary>
        /// Y = k*x + b
        /// using known points (x1,y1), (x2, y2)
        /// </summary>
        /// <param name="X"></param>
        /// <param name="x1"></param>
        /// <param name="x2"></param>
        /// <param name="y1"></param>
        /// <param name="y2"></param>
        /// <returns></returns>
        /// <summary>
        /// То же по ДРОБНЫМ точкам (`A45`). Спектр за вычетом фона живёт в
        /// `double`, и подложка под пиком там тоже дробная; целочисленный вход
        /// ниже остаётся для сырых отсчётов и считает ровно как раньше.
        /// </summary>
        public static double getY(double X, double x1, double x2, double y1, double y2)
        {
            if (x1 - x2 != 0.0)
            {
                double k = (y1 - y2) / (x1 - x2);
                double b = y1 - k * x1;
                return k * X + b;
            }

            return 0.0;
        }

        public static double getY(int X, int x1, int x2, int y1, int y2)
        {
            if (x1 - x2 != 0)
            {
                double k = (double)(y1 - y2) / (double)(x1 - x2);
                double b = (double)y1 - k * (double)x1;
                return k * (double)X + b;
            }
            else
            {
                return 0;
            }
        }

        /// <summary>
        /// ⛔ Оба сообщения этого метода ВЕШАЛИ БЕЗОКОННЫЙ ПРОГОН (`S100`).
        /// Измерено 27.08.2026 на собранном коде: плечи `combine-badcal` и
        /// `combine-channels` — процесс убит по сроку 20 с, класс окна
        /// <c>#32770</c>, заголовок пуст (это <c>MessageBox.Show(text)</c> об
        /// одном доводе). Оба идут теперь единственной дверью
        /// <see cref="AppUi"/>, но РАЗНЫМИ путями, и разница здесь смысловая.
        ///
        /// ⚠ Испорченная калибровка прибавляемого спектра — УВЕДОМЛЕНИЕ, не
        /// отказ: строкой ниже стоит <c>|| !checkCalibration</c>, то есть
        /// поканальное сложение — заранее объявленный запасной путь, и сам
        /// текст ресурса обещает именно его («channel by channel combine method
        /// will be used»). Результат определён и полон, считать дальше можно,
        /// поэтому без окон довольно строки в поток ошибок.
        ///
        /// ⛔ Разное число каналов — ОТКАЗ: сложения не было вовсе, метод
        /// возвращает главный спектр НЕТРОНУТЫМ, а единственный вызывающий
        /// (<c>MainForm.CombineSpectrums</c>) сразу ставит <c>Dirty</c> и
        /// перерисовывает виды. В окнах человек читает «выберите подходящий
        /// файл» и понимает, что ничего не произошло; без окон это молчаливое
        /// «сложил» с прежними числами — ровно тот случай, где продолжение
        /// хуже зависания, потому что даёт ЧИСЛА.
        ///
        /// ⛔ (П319, 15.10.2026; находка П312 Н18) ОТКАЗ В ОКНАХ ВОЗВРАЩАЕТ
        /// <c>null</c>, а не главный спектр. Прежде возвращался тот же
        /// нетронутый документ, и вызывающий не мог отличить отказ от сложения:
        /// после «ОК» на окне отказа вкладка получала «*» и при закрытии
        /// спрашивала «Сохранить?» о документе, который не менялся. Вызывающий
        /// (<c>MainForm.CombineSpectrasToolStripMenuItem_Click</c>) на
        /// <c>null</c> ничего не трогает. Подпись метода прежняя нарочно:
        /// <c>RestCultureProbeF47</c> берёт его по имени
        /// (<c>GetMethod("CombineWith")</c>), и перегрузка сделала бы поиск
        /// неоднозначным.
        /// </summary>
        /// <returns>Главный документ со сложенным спектром; <c>null</c> — отказ
        /// (разное число каналов), сложения не было.</returns>
        public DocEnergySpectrum CombineWith(DocEnergySpectrum docenergySpectrum)
        {
            EnergySpectrum mainSpectrum = this.MainSpectrum.ActiveResultData.EnergySpectrum;
            EnergySpectrum addedSpectrum = docenergySpectrum.ActiveResultData.EnergySpectrum;
            if (mainSpectrum.NumberOfChannels == addedSpectrum.NumberOfChannels)
            {
                PolynomialEnergyCalibration MainSpectrumEnergyCalibration = (PolynomialEnergyCalibration)mainSpectrum.EnergyCalibration;
                PolynomialEnergyCalibration CombinedSpectrumEnergyCalibration = (PolynomialEnergyCalibration)addedSpectrum.EnergyCalibration;
                bool checkCalibration = CombinedSpectrumEnergyCalibration.CheckCalibration(addedSpectrum.NumberOfChannels);
                if (!checkCalibration)
                {
                    AppUi.Report(String.Format(Resources.ERRCombineBadCalibratedSpectra, docenergySpectrum.Filename),
                        Resources.ErrorDialogTitle, MessageBoxIcon.Exclamation);
                }
                // Count what is ACTUALLY added to the array so that the totals stay
                // consistent with it. The old code zeroed the last channel of the SOURCE
                // document (mutating it), then still added the full TotalPulseCount.
                long addedCounts = 0;
                if (CombinedSpectrumEnergyCalibration.Equals(MainSpectrumEnergyCalibration) || !checkCalibration)
                {
                    for (int i = 0; i < mainSpectrum.NumberOfChannels; i++)
                    {
                        int add = addedSpectrum.Spectrum[i];
                        mainSpectrum.Spectrum[i] += add;
                        addedCounts += add;
                    }
                    // Same channel scale - raw pulses of the added spectrum can be merged
                    // (they used to be silently dropped, so a rebuild from pulses
                    // restored only the first spectrum).
                    if (docenergySpectrum.ActiveResultData.PulseCollection != null
                        && this.MainSpectrum.ActiveResultData.PulseCollection != null)
                    {
                        foreach (Pulse pulse in docenergySpectrum.ActiveResultData.PulseCollection.Pulses.ToArray())
                        {
                            this.MainSpectrum.ActiveResultData.PulseCollection.Add(new Pulse(pulse.Time, pulse.Height, pulse.Width));
                        }
                    }
                }
                else
                {
                    // Count-conserving remap by energy-bin overlap. The old
                    // nearest-neighbour gather duplicated/skipped source channels and did
                    // not preserve the integral.
                    int sourceChannels = addedSpectrum.NumberOfChannels;
                    double[] cumulative = new double[sourceChannels + 1];
                    for (int i = 0; i < sourceChannels; i++)
                    {
                        cumulative[i + 1] = cumulative[i] + addedSpectrum.Spectrum[i];
                    }
                    Func<double, double> cumulativeAt = position =>
                    {
                        if (position <= 0.0) return 0.0;
                        if (position >= sourceChannels) return cumulative[sourceChannels];
                        int k = (int)Math.Floor(position);
                        return cumulative[k] + (position - k) * addedSpectrum.Spectrum[k];
                    };
                    double startChannel = PolynomialEnergyCalibration.ChannelOf(CombinedSpectrumEnergyCalibration,
                        MainSpectrumEnergyCalibration.ChannelToEnergy(0.0), sourceChannels);
                    long previousRounded = (long)Math.Round(cumulativeAt(startChannel));
                    for (int i = 0; i < mainSpectrum.NumberOfChannels; i++)
                    {
                        double edgeChannel = PolynomialEnergyCalibration.ChannelOf(CombinedSpectrumEnergyCalibration,
                            MainSpectrumEnergyCalibration.ChannelToEnergy((double)(i + 1)), sourceChannels);
                        long rounded = (long)Math.Round(cumulativeAt(edgeChannel));
                        int add = (int)(rounded - previousRounded);
                        if (add > 0)
                        {
                            mainSpectrum.Spectrum[i] += add;
                            addedCounts += add;
                        }
                        previousRounded = rounded;
                    }
                    // Raw pulses of the added spectrum are in a different channel scale
                    // and are intentionally NOT merged.
                }

                // (`AMBER35`, 15.09.2026) Живое время суммы — сумма живых,
                // но ТОЛЬКО если оно известно у ОБОИХ слагаемых. Прежде
                // стояло голое `+=`: слагаемое без живого (LiveTime == 0)
                // прибавляло ноль, и у суммы «живое» оказывалось живым ОДНОГО
                // спектра при полном времени ДВУХ — правило знаменателя
                // (`EffectiveLiveTime`: живое, если > 0) брало это неполное
                // живое, и все скорости суммы уезжали вверх молча. Теперь у
                // такой суммы живого нет (0) — знаменатель откатывается на
                // полное время, как у любого спектра без живого. Слагаемое
                // без измерения вовсе (MeasurementTime == 0 — пустой документ,
                // к которому прибавляют) живого не «теряет»: ему нечего знать.
                bool mainKnowsLive = mainSpectrum.LiveTime > 0.0 || !(mainSpectrum.MeasurementTime > 0.0);
                bool addedKnowsLive = addedSpectrum.LiveTime > 0.0 || !(addedSpectrum.MeasurementTime > 0.0);
                mainSpectrum.MeasurementTime += addedSpectrum.MeasurementTime;
                mainSpectrum.LiveTime = mainKnowsLive && addedKnowsLive
                    ? mainSpectrum.LiveTime + addedSpectrum.LiveTime
                    : 0.0;
                mainSpectrum.TotalPulseCount += addedCounts;
                mainSpectrum.ValidPulseCount += addedCounts;

                this.MainSpectrum.ActiveResultData.PresetTime += docenergySpectrum.ActiveResultData.PresetTime;
                this.MainSpectrum.ActiveResultData.ResultDataStatus.PresetTime += docenergySpectrum.ActiveResultData.ResultDataStatus.PresetTime;
                this.MainSpectrum.ActiveResultData.ResultDataStatus.ElapsedTime += docenergySpectrum.ActiveResultData.ResultDataStatus.ElapsedTime;
                this.MainSpectrum.ActiveResultData.ResultDataStatus.TotalTime += docenergySpectrum.ActiveResultData.ResultDataStatus.TotalTime;
            } else
            {
                // Отказ, а не уведомление: см. примечание к методу. Без окон
                // читатель у отказа — код возврата пробы; с окнами всё как
                // было, и человеку есть что нажать.
                if (!AppUi.HasWindows)
                {
                    throw new InvalidOperationException(
                        "BecqMoni: spectra cannot be combined and there is no UI to report it to: the main spectrum has "
                        + mainSpectrum.NumberOfChannels.ToString(CultureInfo.InvariantCulture)
                        + " channels, the added one "
                        + addedSpectrum.NumberOfChannels.ToString(CultureInfo.InvariantCulture)
                        + ". Nothing was added; continuing would return the UNCHANGED main spectrum, and the caller "
                        + "cannot tell that from a successful combine. " + Resources.CombineIncorrectChannels);
                }
                AppUi.Report(Resources.CombineIncorrectChannels, Resources.ErrorDialogTitle, MessageBoxIcon.Hand);
                // (П319, Н18) отказ — null: вызывающему нечего помечать изменённым.
                return null;
            }

            return this.MainSpectrum;
        }

        /// <summary>
        /// ⛔ (`AMBER109`, П167 28.09.2026) ФОН В ЧУЖОЙ КАЛИБРОВКЕ — В ШКАЛУ
        /// СПЕКТРА РАСКЛАДКОЙ ПО ПЕРЕКРЫТИЮ ЭНЕРГИЙ, А НЕ БЛИЖАЙШИМ КАНАЛОМ.
        /// Отсчёт — не плотность: канал фона шириной h_фон кэВ, взятый целиком в
        /// канал спектра шириной h_спектр, переносит отсчёты с множителем
        /// h_спектр/h_фон = 1, а надо — ровно этим множителем. Прежде так
        /// делали все три пути (`Substract`, фон зоны ROI
        /// `MeasurementResultManager.CalculateROI`, вид `EnergySpectrumView`),
        /// и на паре корпуса `RC103_Th232WT20` (спектр poly2, фон poly4) фон
        /// в окне уезжал на −22…+7 % (проба `RoiBackgroundRebinProbeP167`).
        /// Разбор FSA (`FsaAnalyzer.Rebin`, ~~`S45`~~) и сложение спектров
        /// (<see cref="CombineWith"/>) раскладывали верно — этот метод берёт то
        /// же правило: границы каналов обеих шкал — посередине между
        /// ЦЕНТРАМИ (`ChannelToEnergy(i)` — центр канала), крайние —
        /// продолжением крайнего шага; внутри канала источника отсчёты
        /// равномерны по энергии. Интеграл на перекрытии шкал сохраняется;
        /// при равных шкалах перекладка — тождество до 1e-11 отсчёта, но
        /// вызывающие при равных калибровках её не зовут вовсе (ветка
        /// совпадающих шкал побитово прежняя).
        /// </summary>
        public static double[] RebinByEnergy(int[] source, EnergyCalibration from, EnergyCalibration to, int channels)
        {
            double[] result = new double[Math.Max(channels, 0)];
            if (source == null || from == null || to == null || channels < 2 || source.Length < 2)
            {
                return result;
            }

            double[] sourceEdges = EdgesFromCentres(from, source.Length);
            double[] edges = EdgesFromCentres(to, channels);
            bool ascending = edges[channels] > edges[0];
            int start = 0;
            for (int j = 0; j < source.Length; j++)
            {
                int value = source[j];
                if (value == 0)
                {
                    continue;
                }

                double lo = Math.Min(sourceEdges[j], sourceEdges[j + 1]);
                double hi = Math.Max(sourceEdges[j], sourceEdges[j + 1]);
                double width = hi - lo;
                if (!(width > 0.0))
                {
                    continue;
                }

                if (!ascending)
                {
                    start = 0;
                }

                bool touched = false;
                for (int i = start; i < channels; i++)
                {
                    double a = Math.Min(edges[i], edges[i + 1]);
                    double b = Math.Max(edges[i], edges[i + 1]);
                    if (ascending && a >= hi)
                    {
                        break;
                    }

                    double overlap = Math.Min(hi, b) - Math.Max(lo, a);
                    if (overlap > 0.0)
                    {
                        result[i] += value * overlap / width;
                        if (!touched && ascending)
                        {
                            start = i;
                            touched = true;
                        }
                    }
                }
            }

            return result;
        }

        internal static double[] EdgesFromCentres(EnergyCalibration calibration, int channels)
        {
            double[] centres = new double[channels];
            for (int i = 0; i < channels; i++)
            {
                centres[i] = calibration.ChannelToEnergy(i);
            }

            double[] edges = new double[channels + 1];
            for (int i = 1; i < channels; i++)
            {
                edges[i] = 0.5 * (centres[i - 1] + centres[i]);
            }

            edges[0] = centres[0] - 0.5 * (centres[1] - centres[0]);
            edges[channels] = centres[channels - 1] + 0.5 * (centres[channels - 1] - centres[channels - 2]);
            return edges;
        }

        /// <summary>
        /// (`AMBER109`) Фон, каким его видит вид спектра: при калибровке, РАВНОЙ
        /// калибровке спектра, и том же числе каналов — ТОТ ЖЕ объект (побитово
        /// прежнее поведение); иначе копия, переложенная в шкалу спектра
        /// (<see cref="RebinByEnergy"/>), с копией калибровки спектра. Целые
        /// отсчёты копии — с накопленным округлением: сумма любого окна
        /// отличается от точной раскладки меньше чем на отсчёт, интеграл
        /// сохранён. Времена фона — прежние. Вид (`PrepareViewData`) держит
        /// эту копию, и все его пути — панель выделения, отсчёт фона под
        /// курсором, отрисовка столбиками и линией в режимах каналов и
        /// энергии, подгонка вертикали — идут веткой совпадающих шкал.
        /// </summary>
        public static EnergySpectrum BackgroundInScaleOf(EnergySpectrum background, EnergySpectrum spectrum)
        {
            if (background == null || spectrum == null || background.Spectrum == null
                || background.EnergyCalibration == null || spectrum.EnergyCalibration == null)
            {
                return background;
            }

            if (background.NumberOfChannels == spectrum.NumberOfChannels
                && spectrum.EnergyCalibration.Equals(background.EnergyCalibration))
            {
                return background;
            }

            int channels = spectrum.NumberOfChannels;
            double[] rebinned = RebinByEnergy(background.Spectrum, background.EnergyCalibration, spectrum.EnergyCalibration, channels);
            int[] counts = new int[channels];
            double cumulative = 0.0;
            long previous = 0;
            long total = 0;
            for (int i = 0; i < channels; i++)
            {
                cumulative += rebinned[i];
                long rounded = (long)Math.Round(cumulative);
                int value = (int)(rounded - previous);
                counts[i] = value;
                total += value;
                previous = rounded;
            }

            EnergySpectrum result = background.Clone();
            result.NumberOfChannels = channels;
            result.Spectrum = counts;
            result.DrawingSpectrum = new double[channels];
            result.EnergyCalibration = spectrum.EnergyCalibration.Clone();
            result.TotalPulseCount = total;
            result.ValidPulseCount = total;
            return result;
        }

        public EnergySpectrum Substract(EnergySpectrum bgenergySpectrum)
        {
            EnergySpectrum substractedEnergySpectrum = this.EnergySpectrum.Clone();
            // (`AMBER35`, решение Amber 15.09.2026) Нормировка фона —
            // ОТНОШЕНИЕМ ЖИВЫХ времён (`EffectiveLiveTime`: живое, если > 0,
            // иначе полное), как у разбора FSA. Отсюда вычтенный спектр идёт
            // в поиск пиков (`PeakDetector.DetectPeak`, режим «фон вычтен»),
            // в экспорт CSV с энергиями (`DocumentManager.ExportDocumentToECSV`),
            // в «жёсткое вычитание» (`MainForm`) и на график
            // (`EnergySpectrumView.CalculateDataForSpecificModes`) — все они
            // получают ОДНУ нормировку, и она та же, что у панели выделения
            // и зон. Прежде здесь стояло отношение ПОЛНЫХ времён, и при
            // разном мёртвом времени спектра и фона фон вычитался не в той
            // доле. У спектров без живого времени числа побитово прежние.
            double fgTime = this.EnergySpectrum.EffectiveLiveTime;
            double bgTime = bgenergySpectrum.EffectiveLiveTime;
            if (fgTime == 0 || bgTime == 0)
            {
                return substractedEnergySpectrum;
            }
            double norm_coeff = fgTime / bgTime;
            substractedEnergySpectrum.TotalPulseCount = 0;
            // (`AMBER201`, мелочь 4.8, 05.10.2026) Поканально — только при ОДНОМ
            // числе каналов: при равных коэффициентах и фоне короче спектра индекс
            // фона выходил за массив (IndexOutOfRange из Parallel.For). Иначе —
            // раскладка по энергии ниже, она длину фона учитывает (каналы спектра
            // за шкалой фона остаются с нулём фона, как и прежде).
            if (this.EnergySpectrum.EnergyCalibration.Equals(bgenergySpectrum.EnergyCalibration)
                && bgenergySpectrum.Spectrum.Length >= substractedEnergySpectrum.NumberOfChannels)
            {
                Parallel.For(0, substractedEnergySpectrum.NumberOfChannels, i =>
                {
                    substractedEnergySpectrum.Spectrum[i] = Convert.ToInt32(this.EnergySpectrum.Spectrum[i] - norm_coeff * bgenergySpectrum.Spectrum[i]);
                    if (substractedEnergySpectrum.Spectrum[i] < 0)
                    {
                        substractedEnergySpectrum.Spectrum[i] = 0;
                    }
                });
                substractedEnergySpectrum.TotalPulseCount = substractedEnergySpectrum.Spectrum.Sum(x => (long)x);
                substractedEnergySpectrum.ValidPulseCount = substractedEnergySpectrum.TotalPulseCount;
            } else
            {
                // (`AMBER109`, П167) Фон в чужой калибровке — раскладкой по
                // перекрытию энергий (<see cref="RebinByEnergy"/>), а не
                // ближайшим каналом: тот переносил отсчёты без множителя
                // h_спектр/h_фон, и вычтенный фон в окне уезжал на −19…+7 %
                // (`RC103_Th232WT20`). Каналы спектра вне шкалы фона
                // раскладка оставляет с нулём фона — как прежде, нетронутыми.
                double[] bgInScale = RebinByEnergy(bgenergySpectrum.Spectrum, bgenergySpectrum.EnergyCalibration,
                    this.EnergySpectrum.EnergyCalibration, substractedEnergySpectrum.NumberOfChannels);
                Parallel.For(0, substractedEnergySpectrum.NumberOfChannels, i =>
                {
                    substractedEnergySpectrum.Spectrum[i] = Convert.ToInt32(this.EnergySpectrum.Spectrum[i] - norm_coeff * bgInScale[i]);
                    if (substractedEnergySpectrum.Spectrum[i] < 0)
                    {
                        substractedEnergySpectrum.Spectrum[i] = 0;
                    }
                });
                substractedEnergySpectrum.TotalPulseCount = substractedEnergySpectrum.Spectrum.Sum(x => (long)x);
                substractedEnergySpectrum.ValidPulseCount = substractedEnergySpectrum.TotalPulseCount;
            }
            return substractedEnergySpectrum;
        }

        /// <summary>
        /// ⛔ (П265, 14.10.2026) ДИСПЕРСИЯ ВЫЧТЕННОГО СПЕКТРА — НЕ ЕГО ОТСЧЁТЫ.
        /// Поиск пиков меряет шум суммой «отсчёт канала × вес²» (Пуассон:
        /// дисперсия канала равна его отсчёту), и в режиме «фон вычтен» ему
        /// подавался спектр <see cref="Substract"/> — разность, обрезанная
        /// снизу нулём. Дисперсия же разности n_s − k·n_b — n_s + k²·n_b, а не
        /// n_s − k·n_b: там, где спектр почти весь фон, шум занижался в разы,
        /// SNR раздувался, и на спектре без источника вставали фантомы. Замер
        /// П265 (`SpectrumPhysicsProbeP265 --arm=subtract`, 1024 канала, 20
        /// зёрен): пик с SNR 10.8 без вычитания получал «фон вычтен» 26.1 (при
        /// верной статистике ≈ 0.71·10.8; после правки 7.3); фантомов на
        /// спектр без источника при пороге 4 — 9…21, после правки 0. Корпус
        /// (`--arm=real`, 131 спектр с фоном): `G1S24_K40_Petri` 14 пиков → 2
        /// (K-40 и слабый 1206), `G1S16_Cd109_P25` 10 → 1 (88 кэВ); поиск без
        /// вычитания — побитово тот же (1488 пиков).
        ///
        /// Здесь — НЕДОСТАЮЩАЯ часть дисперсии в шкале спектра:
        /// n_s + k²·n_b = (n_s − k·n_b) + k·(1 + k)·n_b, то есть к отсчёту
        /// вычтенного спектра (его и читает финдер) прибавляется k·(1 + k)·n_b.
        /// Нормировка k и перекладка фона в шкалу спектра — те же, что у
        /// <see cref="Substract"/> (живые времена, <see cref="RebinByEnergy"/>
        /// при другой калибровке), иначе разошлись бы вычитание и его шум.
        /// <c>null</c> — вычитания не было (нет времени у спектра или фона):
        /// тогда и добавки нет, поиск идёт по спектру как есть.
        /// </summary>
        public double[] SubstractVarianceExcess(EnergySpectrum bgenergySpectrum)
        {
            if (bgenergySpectrum == null || this.EnergySpectrum == null)
            {
                return null;
            }
            double fgTime = this.EnergySpectrum.EffectiveLiveTime;
            double bgTime = bgenergySpectrum.EffectiveLiveTime;
            if (fgTime == 0 || bgTime == 0)
            {
                return null;
            }
            double k = fgTime / bgTime;
            int channels = this.EnergySpectrum.NumberOfChannels;
            double[] bgInScale;
            if (this.EnergySpectrum.EnergyCalibration.Equals(bgenergySpectrum.EnergyCalibration)
                && bgenergySpectrum.Spectrum.Length >= channels)
            {
                bgInScale = new double[channels];
                for (int i = 0; i < channels; i++)
                {
                    bgInScale[i] = bgenergySpectrum.Spectrum[i];
                }
            }
            else
            {
                bgInScale = RebinByEnergy(bgenergySpectrum.Spectrum, bgenergySpectrum.EnergyCalibration,
                    this.EnergySpectrum.EnergyCalibration, channels);
            }
            double factor = k * (1.0 + k);
            double[] excess = new double[channels];
            for (int i = 0; i < channels; i++)
            {
                excess[i] = bgInScale[i] > 0.0 ? factor * bgInScale[i] : 0.0;
            }
            return excess;
        }

        /// <summary>
        /// (`AMBER34`, П79 15.09.2026) ПОЧЕМУ спектр по этой кривой НЕ
        /// нормируется — словами; null — нормируется. ОДИН предикат на всех
        /// читателей режима «спектр, нормированный на эффективность»
        /// (<c>DocEnergySpectrum.IsNormalizeByEfficiencyAvailable</c>,
        /// <c>MainForm.NormalizeSpectrum</c>, спектр сравнения в
        /// <c>EnergySpectrumView</c>) и на саму <see cref="NormalizeSpectrum"/>:
        /// прежде каждый судил по `FsaEfficiency.FromConfig != null`, и
        /// человек на отвергнутой кривой читал «не выбрана».
        ///
        /// Четыре причины, и все четыре — разные беды с разным лечением:
        /// кривая не выбрана; у выбранной меньше двух годных точек; кривая
        /// долей отвергнута (точка выше единицы — какая, названо); кривая
        /// СЦЕНЫ ПОЛЯ. Последняя — не из-за единиц (отсчёты / см² — флюенс у
        /// детектора, величина честная), а из-за ХРАНЕНИЯ: спектр — <c>int[]</c>,
        /// и деление на A &gt; 1 см² округляет малые каналы в ноль (5 отсч. /
        /// 13.82 см² → 0, 200 / 13.82 → 14 при 14.47) — у человека на графике
        /// неверное число, а не «другая величина». У кривой долей ε ≤ 1 деление
        /// только увеличивает число, и потери нет. Правило то же, что у
        /// активности: отказ словами, ресурс в двух языках.
        /// </summary>
        public static string NormalizeRefusal(EfficiencyConfigData efficiency)
        {
            if (efficiency == null)
            {
                return Resources.NormalizeNoCurve;
            }

            string refusal;
            FullSpectrumAnalysis.FsaEfficiency curve =
                FullSpectrumAnalysis.FsaEfficiency.FromConfig(efficiency, out refusal);
            string name = efficiency.Name ?? "";
            if (curve == null)
            {
                return refusal != null
                    ? string.Format(CultureInfo.InvariantCulture, Resources.NormalizeCurveRefused, name, refusal)
                    : string.Format(CultureInfo.InvariantCulture, Resources.NormalizeCurveEmpty, name);
            }

            if (curve.IsPerUnitFluence)
            {
                return string.Format(CultureInfo.InvariantCulture, Resources.NormalizeFieldCurve, name);
            }

            return null;
        }

        /// <summary>
        /// Спектр, поделённый на эффективность поканально. Кривая приходит СВОЯ
        /// у спектра: раньше её брали из набора зон, но кривая оттуда уехала в
        /// конфигурацию прибора, и набор зон о ней больше ничего не знает.
        ///
        /// (`AMBER34`, П79) Кривая, по которой нормировать нельзя
        /// (<see cref="NormalizeRefusal"/> не null — в том числе кривая сцены
        /// поля), оставляет спектр КАК ЕСТЬ — ровно то, что метод делал при
        /// отсутствующей кривой всегда; слова отказа читатели берут у
        /// предиката ДО вызова, здесь их показать некому. ⚠ До 15.09.2026
        /// кривая поля сюда не доезжала вовсе (все точки выше единицы
        /// выбрасывал фильтр `FsaEfficiency.FromPoints`), человек видел
        /// «кривой нет» при выбранной кривой.
        /// </summary>
        public static EnergySpectrum NormalizeSpectrum(EnergySpectrum spectrum, EfficiencyConfigData efficiency)
        {
            EnergySpectrum normalizedSpectrum = spectrum.Clone();
            if (NormalizeRefusal(efficiency) != null)
            {
                return normalizedSpectrum;
            }

            FullSpectrumAnalysis.FsaEfficiency curve =
                FullSpectrumAnalysis.FsaEfficiency.FromConfig(efficiency);

            int minChannel = Convert.ToInt32(PolynomialEnergyCalibration.ChannelOf(spectrum.EnergyCalibration, curve.MinEnergy, normalizedSpectrum.NumberOfChannels));
            int maxChannel = Convert.ToInt32(PolynomialEnergyCalibration.ChannelOf(spectrum.EnergyCalibration, curve.MaxEnergy, normalizedSpectrum.NumberOfChannels));
            normalizedSpectrum.TotalPulseCount = 0;
            Parallel.For(0, normalizedSpectrum.NumberOfChannels, i =>
            {
                if (i > maxChannel || i < minChannel)
                {
                    normalizedSpectrum.Spectrum[i] = 0;
                } 
                else
                {
                    double enrg = normalizedSpectrum.EnergyCalibration.ChannelToEnergy(i);
                    double eps, errorPercent;
                    if (curve.TryEval(enrg, out eps, out errorPercent) && eps > 0)
                    {
                        double normChannelValue = normalizedSpectrum.Spectrum[i] / eps;
                        if (normChannelValue < 0 || normChannelValue >= int.MaxValue) 
                        { 
                            normalizedSpectrum.Spectrum[i] = 0; 
                        }
                        else 
                        {
                            normalizedSpectrum.Spectrum[i] = Convert.ToInt32(normChannelValue);
                        }
                    }
                    else
                    {
                        normalizedSpectrum.Spectrum[i] = 0;
                    }
                }
            });

            try 
            {
                normalizedSpectrum.TotalPulseCount = normalizedSpectrum.Spectrum.Sum(x => (long)x);
            }
            catch (OverflowException)
            {
                normalizedSpectrum.TotalPulseCount = long.MaxValue;
            }
            
            normalizedSpectrum.ValidPulseCount = normalizedSpectrum.TotalPulseCount;

            return normalizedSpectrum;
        }

        /// <summary>
        /// Континуум SNIP. ⚠ (`AMBER328`, находка Н2 полосы a328) Окно SNIP строится по
        /// ширине пика (<see cref="FWHM"/>), и без калибровки FWHM континуума НЕТ:
        /// возвращается null, а не исключение (прежде — `NullReferenceException` в
        /// <see cref="FWHM"/>, и график с режимом «континуум» ронял приложение).
        /// Подставлять ширину нельзя — подложка на выдуманной ширине неотличима от
        /// настоящей. Причину называет вызывающий: график —
        /// `EnergySpectrumView.ContinuumRefusal`, FSA — свой отказ входа
        /// (`FsaAnalyzer.Analyze` без FWHM отказывает раньше SNIP).
        /// </summary>
        public EnergySpectrum Continuum(List<Peak> peaks = null, double coeff = 1.0, double peakWidthWidenFactor = DefaultPeakWidthWidenFactor)
        {
            if (this.FwhmCalibration == null || this.EnergySpectrum == null)
            {
                return null;
            }
            this.peakWidthWidenFactor = IsFinite(peakWidthWidenFactor) && peakWidthWidenFactor >= 1.0
                ? peakWidthWidenFactor
                : DefaultPeakWidthWidenFactor;
            EnergySpectrum continuum = this.EnergySpectrum.Clone();
            continuum.Spectrum = SASNIP(this.EnergySpectrum.Spectrum, peaks, coeff: coeff, useLLS: true, decreasing: true);
            Parallel.For(0, continuum.NumberOfChannels, i =>
            {
                if (continuum.Spectrum[i] > this.EnergySpectrum.Spectrum[i])
                {
                    continuum.Spectrum[i] = this.EnergySpectrum.Spectrum[i];
                }
            });
            
            return continuum;
        }

        public EnergySpectrum SubtractPeak(Peak peak, EnergySpectrum energySpectrum)
        {
            EnergySpectrum result = energySpectrum.Clone();
            (int[] peakspectrum, int min_val, int max_val, Color peakColor) = GetPeak(peak, result);
            for (int i = min_val; i <= max_val; i++)
            {
                result.Spectrum[i] -= peakspectrum[i];
                if (result.Spectrum[i] < 0)
                {
                    result.Spectrum[i] = 0;
                }
            }
            return result;
        }

        public EnergySpectrum SubtractPeaks(List<Peak> peaks, EnergySpectrum energySpectrum)
        {
            EnergySpectrum result = energySpectrum.Clone();
            foreach(Peak peak in peaks)
            {
                result = SubtractPeak(peak, result);
            }
            return result;
        }

        public CalibrationPeak CalcPeakFitValues(CalibrationPeak Peak, int startCh, int endCh)
        {
            Peak.GaussianChi2 = -1.0;
            Peak.GaussianNdp = -1;
            Peak.ExpGaussExpChi2 = -1.0;
            Peak.ExpGaussExpNdp = -1;
            Peak.ExpGaussExpBestLeftTail = 1.0;
            Peak.ExpGaussExpBestRightTail = 1.0;
            Peak.ExpGaussExpCandidateChi2 = null;
            Peak.ExpGaussExpCandidateNdp = null;
            Peak.VoigtChi2 = -1.0;
            Peak.VoigtNdp = -1;
            Peak.VoigtBestSigma = 1.0;
            Peak.VoigtBestGamma = 1.0;
            Peak.VoigtCandidateChi2 = null;
            Peak.VoigtCandidateNdp = null;

            if (this.EnergySpectrum == null || this.EnergySpectrum.Spectrum == null || this.EnergySpectrum.NumberOfChannels <= 0)
            {
                Peak.Chi2pNdp = -1.0;
                Peak.PeakType = global::BecquerelMonitor.FwhmCalibration.GaussianPeakType;
                Peak.ExpGaussExpLeftTail = 1.0;
                Peak.ExpGaussExpRightTail = 1.0;
                Peak.VoigtSigma = 1.0;
                Peak.VoigtGamma = 1.0;
                return Peak;
            }

            if (startCh > endCh)
            {
                int temp = startCh;
                startCh = endCh;
                endCh = temp;
            }

            startCh = Math.Max(0, startCh);
            endCh = Math.Min(this.EnergySpectrum.NumberOfChannels - 1, endCh);
            if (startCh > endCh)
            {
                Peak.Chi2pNdp = -1.0;
                Peak.PeakType = global::BecquerelMonitor.FwhmCalibration.GaussianPeakType;
                Peak.ExpGaussExpLeftTail = 1.0;
                Peak.ExpGaussExpRightTail = 1.0;
                Peak.VoigtSigma = 1.0;
                Peak.VoigtGamma = 1.0;
                return Peak;
            }

            double chi2pndp = 0.0;
            int peak_type;
            double left_tail;
            double right_tail;
            double voigt_sigma;
            double voigt_gamma;
            const double tailStep = 0.1;
            const int tailSteps = 50;
            int candidateCount = tailSteps * tailSteps;
            double[] expGaussExpCandidateChi2 = new double[candidateCount];
            int[] expGaussExpCandidateNdp = new int[candidateCount];
            double[] voigtCandidateChi2 = new double[candidateCount];
            int[] voigtCandidateNdp = new int[candidateCount];
            for (int candidateIndex = 0; candidateIndex < candidateCount; candidateIndex++)
            {
                expGaussExpCandidateChi2[candidateIndex] = -1.0;
                voigtCandidateChi2[candidateIndex] = -1.0;
            }
            double fwhm = Peak.FWHM;
            int median = Math.Max(0, Math.Min(Peak.Channel, this.EnergySpectrum.NumberOfChannels - 1));
            double amplitude = this.EnergySpectrum.Spectrum[median] - 
                getY(median, startCh, endCh, this.EnergySpectrum.Spectrum[startCh], this.EnergySpectrum.Spectrum[endCh]);
            int validChannels = 0;
            int nParameters = 3; //(double)amplitude, (double)fwhm, (double)median
            double currentChi2pndp = 0.0;
            double observedValue;
            double expectedValue;
            bool hasGoodCandidate = false;
            double gaussianChi2 = -1.0;
            int gaussianNdp = -1;
            double expGaussExpChi2 = -1.0;
            int expGaussExpNdp = -1;
            double expGaussExpChi2pNdp = Double.PositiveInfinity;
            double expGaussExpLeftTail = 1.0;
            double expGaussExpRightTail = 1.0;
            double voigtChi2 = -1.0;
            int voigtNdp = -1;
            double voigtChi2pNdp = Double.PositiveInfinity;
            double bestVoigtSigma = 1.0;
            double bestVoigtGamma = 1.0;
            int channelsCount = endCh - startCh + 1;
            double sigma = fwhm / 2.35482;
            double[] observedValues = new double[channelsCount];
            double[] measurementVariances = new double[channelsCount];
            double[] leftBaselineWeights = new double[channelsCount];
            double[] rightBaselineWeights = new double[channelsCount];
            double[] tValues = new double[channelsCount];
            double[] gaussChiPrefix = new double[channelsCount + 1];
            double[] gaussLeftProjectionPrefix = new double[channelsCount + 1];
            double[] gaussRightProjectionPrefix = new double[channelsCount + 1];
            int[] gaussValidPrefix = new int[channelsCount + 1];
            int[] leftTailEnds = new int[tailSteps + 1];
            double[] leftTailChi = new double[tailSteps + 1];
            double[] leftTailLeftProjection = new double[tailSteps + 1];
            double[] leftTailRightProjection = new double[tailSteps + 1];
            int[] leftTailValid = new int[tailSteps + 1];
            int[] rightTailStarts = new int[tailSteps + 1];
            double[] rightTailChi = new double[tailSteps + 1];
            double[] rightTailLeftProjection = new double[tailSteps + 1];
            double[] rightTailRightProjection = new double[tailSteps + 1];
            int[] rightTailValid = new int[tailSteps + 1];
            bool[] validSamples = new bool[channelsCount];
            bool canFit = IsFinite(fwhm) && fwhm > 0.0 && IsFinite(amplitude) && amplitude > 0.0;
            int endPointLeftCounts = this.EnergySpectrum.Spectrum[startCh];
            int endPointRightCounts = this.EnergySpectrum.Spectrum[endCh];
            double covariance00 = 1.0 / Math.Max(1.0, endPointLeftCounts);
            double covariance01 = 0.0;
            double covariance11 = 1.0 / Math.Max(1.0, endPointRightCounts);

            for (int index = 0; index < channelsCount; index++)
            {
                int channel = startCh + index;
                observedValue = this.EnergySpectrum.Spectrum[channel] -
                    getY(channel, startCh, endCh, this.EnergySpectrum.Spectrum[startCh], this.EnergySpectrum.Spectrum[endCh]);
                observedValues[index] = observedValue;
                gaussChiPrefix[index + 1] = gaussChiPrefix[index];
                gaussLeftProjectionPrefix[index + 1] = gaussLeftProjectionPrefix[index];
                gaussRightProjectionPrefix[index + 1] = gaussRightProjectionPrefix[index];
                gaussValidPrefix[index + 1] = gaussValidPrefix[index];

                if (!canFit)
                {
                    continue;
                }

                // Tail boundary searches include the endpoints, even though those
                // measurements do not contribute independent chi-square terms.
                double t = (channel - median) / sigma;
                tValues[index] = t;

                // Baseline is defined by the two endpoint measurements, so those
                // points contain no independent residual and must not enter chi-square.
                if (channel == startCh || channel == endCh)
                {
                    continue;
                }

                double baselineFraction = (double)(channel - startCh) / (endCh - startCh);
                double measurementVariance = Math.Max(1.0, this.EnergySpectrum.Spectrum[channel]);
                if (!IsFinite(measurementVariance) || measurementVariance <= 0.0)
                {
                    continue;
                }

                validSamples[index] = true;
                measurementVariances[index] = measurementVariance;
                leftBaselineWeights[index] = 1.0 - baselineFraction;
                rightBaselineWeights[index] = baselineFraction;
                covariance00 += leftBaselineWeights[index] * leftBaselineWeights[index] / measurementVariance;
                covariance01 += leftBaselineWeights[index] * rightBaselineWeights[index] / measurementVariance;
                covariance11 += rightBaselineWeights[index] * rightBaselineWeights[index] / measurementVariance;
                expectedValue = amplitude * Math.Exp(-0.5 * t * t);
                if (IsFinite(expectedValue) && expectedValue >= 0.0)
                {
                    double difference = expectedValue - observedValue;
                    gaussChiPrefix[index + 1] += ChiSquareTerm(difference, measurementVariance);
                    gaussLeftProjectionPrefix[index + 1] += leftBaselineWeights[index] * difference / measurementVariance;
                    gaussRightProjectionPrefix[index + 1] += rightBaselineWeights[index] * difference / measurementVariance;
                    gaussValidPrefix[index + 1]++;
                }
            }

            for (int leftStepIndex = 1; leftStepIndex <= tailSteps; leftStepIndex++)
            {
                double left = leftStepIndex * tailStep;
                int leftTailEnd = -1;
                double chiSum = 0.0;
                double leftProjection = 0.0;
                double rightProjection = 0.0;
                int validCount = 0;

                for (int index = 0; index < channelsCount; index++)
                {
                    if (tValues[index] > -left)
                    {
                        break;
                    }

                    leftTailEnd = index;
                    expectedValue = amplitude * Math.Exp(0.5 * left * left + left * tValues[index]);
                    if (validSamples[index] && IsFinite(expectedValue) && expectedValue >= 0.0)
                    {
                        double difference = expectedValue - observedValues[index];
                        chiSum += ChiSquareTerm(difference, measurementVariances[index]);
                        leftProjection += leftBaselineWeights[index] * difference / measurementVariances[index];
                        rightProjection += rightBaselineWeights[index] * difference / measurementVariances[index];
                        validCount++;
                    }
                }

                leftTailEnds[leftStepIndex] = leftTailEnd;
                leftTailChi[leftStepIndex] = chiSum;
                leftTailLeftProjection[leftStepIndex] = leftProjection;
                leftTailRightProjection[leftStepIndex] = rightProjection;
                leftTailValid[leftStepIndex] = validCount;
            }

            for (int rightStepIndex = 1; rightStepIndex <= tailSteps; rightStepIndex++)
            {
                double right = rightStepIndex * tailStep;
                int rightTailStart = channelsCount;
                double chiSum = 0.0;
                double leftProjection = 0.0;
                double rightProjection = 0.0;
                int validCount = 0;

                for (int index = channelsCount - 1; index >= 0; index--)
                {
                    if (tValues[index] <= right)
                    {
                        break;
                    }

                    rightTailStart = index;
                    expectedValue = amplitude * Math.Exp(0.5 * right * right - right * tValues[index]);
                    if (validSamples[index] && IsFinite(expectedValue) && expectedValue >= 0.0)
                    {
                        double difference = expectedValue - observedValues[index];
                        chiSum += ChiSquareTerm(difference, measurementVariances[index]);
                        leftProjection += leftBaselineWeights[index] * difference / measurementVariances[index];
                        rightProjection += rightBaselineWeights[index] * difference / measurementVariances[index];
                        validCount++;
                    }
                }

                rightTailStarts[rightStepIndex] = rightTailStart;
                rightTailChi[rightStepIndex] = chiSum;
                rightTailLeftProjection[rightStepIndex] = leftProjection;
                rightTailRightProjection[rightStepIndex] = rightProjection;
                rightTailValid[rightStepIndex] = validCount;
            }

            // For Gaussian
            currentChi2pndp = gaussChiPrefix[channelsCount];
            validChannels = gaussValidPrefix[channelsCount];
            int degreesOfFreedom = validChannels - nParameters;
            if (degreesOfFreedom > 0)
            {
                currentChi2pndp = CorrelatedChiSquare(
                    currentChi2pndp,
                    gaussLeftProjectionPrefix[channelsCount],
                    gaussRightProjectionPrefix[channelsCount],
                    covariance00,
                    covariance01,
                    covariance11);
                gaussianChi2 = currentChi2pndp;
                gaussianNdp = degreesOfFreedom;
                currentChi2pndp /= degreesOfFreedom;
                chi2pndp = currentChi2pndp;
                hasGoodCandidate = true;
            }

            // default fitting into gauss
            peak_type = FwhmCalibration.GaussianPeakType;
            left_tail = 1;
            right_tail = 1;
            voigt_sigma = 1.0;
            voigt_gamma = 1.0;

            // For ExpGaussExp
            nParameters = 5; //(double)amplitude, (double)median, (double)fwhm, left, right
            for (int leftStepIndex = 1; leftStepIndex <= tailSteps; leftStepIndex++)
            {
                double left = leftStepIndex * tailStep;
                int gaussStart = leftTailEnds[leftStepIndex] + 1;
                for (int rightStepIndex = 1; rightStepIndex <= tailSteps; rightStepIndex++)
                {
                    double right = rightStepIndex * tailStep;
                    int gaussEndExclusive = rightTailStarts[rightStepIndex];
                    currentChi2pndp = leftTailChi[leftStepIndex]
                        + (gaussChiPrefix[gaussEndExclusive] - gaussChiPrefix[gaussStart])
                        + rightTailChi[rightStepIndex];
                    double leftProjection = leftTailLeftProjection[leftStepIndex]
                        + (gaussLeftProjectionPrefix[gaussEndExclusive] - gaussLeftProjectionPrefix[gaussStart])
                        + rightTailLeftProjection[rightStepIndex];
                    double rightProjection = leftTailRightProjection[leftStepIndex]
                        + (gaussRightProjectionPrefix[gaussEndExclusive] - gaussRightProjectionPrefix[gaussStart])
                        + rightTailRightProjection[rightStepIndex];
                    validChannels = leftTailValid[leftStepIndex]
                        + (gaussValidPrefix[gaussEndExclusive] - gaussValidPrefix[gaussStart])
                        + rightTailValid[rightStepIndex];
                    degreesOfFreedom = validChannels - nParameters;
                    if (degreesOfFreedom <= 0)
                    {
                        continue;
                    }
                    currentChi2pndp = CorrelatedChiSquare(
                        currentChi2pndp,
                        leftProjection,
                        rightProjection,
                        covariance00,
                        covariance01,
                        covariance11);
                    double candidateChi2 = currentChi2pndp;
                    int candidateIndex = (leftStepIndex - 1) * tailSteps + rightStepIndex - 1;
                    expGaussExpCandidateChi2[candidateIndex] = candidateChi2;
                    expGaussExpCandidateNdp[candidateIndex] = degreesOfFreedom;
                    currentChi2pndp /= degreesOfFreedom;
                    if (currentChi2pndp < expGaussExpChi2pNdp)
                    {
                        expGaussExpChi2 = candidateChi2;
                        expGaussExpNdp = degreesOfFreedom;
                        expGaussExpChi2pNdp = currentChi2pndp;
                        expGaussExpLeftTail = left;
                        expGaussExpRightTail = right;
                    }
                    if (!hasGoodCandidate || currentChi2pndp < chi2pndp)
                    {
                        chi2pndp = currentChi2pndp;
                        peak_type = FwhmCalibration.ExpGaussExpPeakType;
                        left_tail = left;
                        right_tail = right;
                        voigt_sigma = 1.0;
                        voigt_gamma = 1.0;
                        hasGoodCandidate = true;
                    }
                }
            }

            // For Voigt
            nParameters = 5; //(double)amplitude, (double)median, (double)fwhm, sigma, gamma
            for (int sigmaStepIndex = 1; sigmaStepIndex <= tailSteps; sigmaStepIndex++)
            {
                double currentVoigtSigma = sigmaStepIndex * tailStep;
                for (int gammaStepIndex = 1; gammaStepIndex <= tailSteps; gammaStepIndex++)
                {
                    double currentVoigtGamma = gammaStepIndex * tailStep;
                    PseudoVoigtParameters voigtParameters;
                    if (!PseudoVoigtProfile.TryCreate(fwhm, currentVoigtSigma, currentVoigtGamma, out voigtParameters))
                    {
                        continue;
                    }
                    currentChi2pndp = 0.0;
                    double leftProjection = 0.0;
                    double rightProjection = 0.0;
                    validChannels = 0;
                    for (int index = 0; index < channelsCount; index++)
                    {
                        if (!validSamples[index])
                        {
                            continue;
                        }

                        expectedValue = amplitude * PseudoVoigtProfile.RelativeValue(startCh + index - median, voigtParameters);
                        if (!IsFinite(expectedValue) || expectedValue < 0.0)
                        {
                            validChannels = 0;
                            currentChi2pndp = Double.PositiveInfinity;
                            break;
                        }

                        double difference = expectedValue - observedValues[index];
                        currentChi2pndp += ChiSquareTerm(difference, measurementVariances[index]);
                        leftProjection += leftBaselineWeights[index] * difference / measurementVariances[index];
                        rightProjection += rightBaselineWeights[index] * difference / measurementVariances[index];
                        validChannels++;
                    }

                    degreesOfFreedom = validChannels - nParameters;
                    if (degreesOfFreedom <= 0)
                    {
                        continue;
                    }

                    currentChi2pndp = CorrelatedChiSquare(
                        currentChi2pndp,
                        leftProjection,
                        rightProjection,
                        covariance00,
                        covariance01,
                        covariance11);
                    double candidateChi2 = currentChi2pndp;
                    int candidateIndex = (sigmaStepIndex - 1) * tailSteps + gammaStepIndex - 1;
                    voigtCandidateChi2[candidateIndex] = candidateChi2;
                    voigtCandidateNdp[candidateIndex] = degreesOfFreedom;
                    currentChi2pndp /= degreesOfFreedom;
                    if (currentChi2pndp < voigtChi2pNdp)
                    {
                        voigtChi2 = candidateChi2;
                        voigtNdp = degreesOfFreedom;
                        voigtChi2pNdp = currentChi2pndp;
                        bestVoigtSigma = currentVoigtSigma;
                        bestVoigtGamma = currentVoigtGamma;
                    }
                    if (!hasGoodCandidate || currentChi2pndp < chi2pndp)
                    {
                        chi2pndp = currentChi2pndp;
                        peak_type = FwhmCalibration.VoigtPeakType;
                        left_tail = 1.0;
                        right_tail = 1.0;
                        voigt_sigma = currentVoigtSigma;
                        voigt_gamma = currentVoigtGamma;
                        hasGoodCandidate = true;
                    }
                }
            }

            if (!hasGoodCandidate)
            {
                chi2pndp = -1.0;
                peak_type = FwhmCalibration.GaussianPeakType;
                left_tail = 1.0;
                right_tail = 1.0;
                voigt_sigma = 1.0;
                voigt_gamma = 1.0;
            }

            Peak.GaussianChi2 = gaussianChi2;
            Peak.GaussianNdp = gaussianNdp;
            Peak.ExpGaussExpChi2 = expGaussExpChi2;
            Peak.ExpGaussExpNdp = expGaussExpNdp;
            Peak.ExpGaussExpBestLeftTail = expGaussExpLeftTail;
            Peak.ExpGaussExpBestRightTail = expGaussExpRightTail;
            Peak.ExpGaussExpCandidateChi2 = expGaussExpCandidateChi2;
            Peak.ExpGaussExpCandidateNdp = expGaussExpCandidateNdp;
            Peak.VoigtChi2 = voigtChi2;
            Peak.VoigtNdp = voigtNdp;
            Peak.VoigtBestSigma = bestVoigtSigma;
            Peak.VoigtBestGamma = bestVoigtGamma;
            Peak.VoigtCandidateChi2 = voigtCandidateChi2;
            Peak.VoigtCandidateNdp = voigtCandidateNdp;
            Peak.Chi2pNdp = chi2pndp;
            Peak.PeakType = peak_type;
            if (Peak.PeakType == FwhmCalibration.ExpGaussExpPeakType)
            {
                Peak.ExpGaussExpLeftTail = left_tail;
                Peak.ExpGaussExpRightTail = right_tail;
                Peak.VoigtSigma = 1.0;
                Peak.VoigtGamma = 1.0;
            }
            else if (Peak.PeakType == FwhmCalibration.VoigtPeakType)
            {
                Peak.ExpGaussExpLeftTail = 1.0;
                Peak.ExpGaussExpRightTail = 1.0;
                Peak.VoigtSigma = voigt_sigma;
                Peak.VoigtGamma = voigt_gamma;
            }
            else
            {
                Peak.ExpGaussExpLeftTail = 1.0;
                Peak.ExpGaussExpRightTail = 1.0;
                Peak.VoigtSigma = 1.0;
                Peak.VoigtGamma = 1.0;
            }

            return Peak;
        }

        static double ChiSquareTerm(double difference, double variance)
        {
            return difference * difference / variance;
        }

        static double CorrelatedChiSquare(
            double diagonalChiSquare,
            double leftProjection,
            double rightProjection,
            double covariance00,
            double covariance01,
            double covariance11)
        {
            double determinant = covariance00 * covariance11 - covariance01 * covariance01;
            if (!IsFinite(determinant) || determinant <= 0.0)
            {
                return Double.PositiveInfinity;
            }

            double correction = (covariance11 * leftProjection * leftProjection -
                2.0 * covariance01 * leftProjection * rightProjection +
                covariance00 * rightProjection * rightProjection) / determinant;
            return Math.Max(0.0, diagonalChiSquare - correction);
        }

        static bool IsFinite(double value)
        {
            return !Double.IsNaN(value) && !Double.IsInfinity(value);
        }

        static double tail_support(double skew)
        {
            if (!IsFinite(skew) || skew <= 0.0)
            {
                return 8.0;
            }

            return Math.Max(8.0, (10.0 + 0.5 * skew * skew) / skew);
        }

        double gauss_value(double x, double amplitude, double fwhm, double median)
        {
            return PeakShapeModel.Evaluate(x, amplitude, median, fwhm, FwhmCalibration);
        }

        int gauss(double x, double amplitude, double fwhm, double median)
        {
            return Convert.ToInt32(gauss_value(x, amplitude, fwhm, median));
        }

        double exp_gauss_exp_value(double x, double amplitude, double median, double fwhm, double left, double right)
        {
            if (fwhm <= 0)
            {
                return 0.0;
            }
            double sigma = fwhm / 2.35482;
            double t = (x - median) / sigma;
            if (t > right) return amplitude * Math.Exp(0.5 * right * right - right * t);
            if (t > -left) return amplitude * Math.Exp(-0.5 * t * t);
            return amplitude * Math.Exp(0.5 * left * left + left * t);
        }

        int exp_gauss_exp(double x, double amplitude, double median, double fwhm, double left, double right)
        {
            return Convert.ToInt32(exp_gauss_exp_value(x, amplitude, median, fwhm, left, right));
        }

        public (int[], int, int, Color) GetPeak(Peak peak, EnergySpectrum continuum)
        {
            double amplitude = this.EnergySpectrum.Spectrum[peak.Channel] - continuum.Spectrum[peak.Channel];
            double fwhm = peak.FWHM;
            int median = peak.Channel;
            if (!IsFinite(fwhm) || fwhm <= 0.0)
            {
                fwhm = 0.0;
            }
            int peakType = FwhmCalibration.PeakType;
            if (!global::BecquerelMonitor.FwhmCalibration.IsSupportedPeakType(peakType))
            {
                peakType = global::BecquerelMonitor.FwhmCalibration.GaussianPeakType;
            }

            PseudoVoigtParameters voigtParameters = new PseudoVoigtParameters();
            if (peakType == global::BecquerelMonitor.FwhmCalibration.VoigtPeakType &&
                !PseudoVoigtProfile.TryCreate(fwhm, FwhmCalibration.VoigtSigma, FwhmCalibration.VoigtGamma, out voigtParameters))
            {
                peakType = global::BecquerelMonitor.FwhmCalibration.GaussianPeakType;
            }

            double leftHalfWidth = PeakShapeModel.GetLeftSupport(FwhmCalibration, fwhm);
            double rightHalfWidth = PeakShapeModel.GetRightSupport(FwhmCalibration, fwhm);

            int min_ch = median - (int)Math.Ceiling(leftHalfWidth);
            int max_ch = median + (int)Math.Ceiling(rightHalfWidth);
            if (min_ch < 0 )
            {
                min_ch = 0;
            }
            if (max_ch > this.EnergySpectrum.NumberOfChannels - 1)
            {
                max_ch = this.EnergySpectrum.NumberOfChannels - 1;
            }
            int[] retvalue = new int[this.EnergySpectrum.NumberOfChannels];
            int min_value = min_ch;
            int max_value = max_ch;
            bool left_side = true;
            for (int i = min_ch; i <= max_ch; i++)
            {
                if (peakType == global::BecquerelMonitor.FwhmCalibration.GaussianPeakType)
                {
                    retvalue[i] = gauss((double)i, (double)amplitude, fwhm, (double)median);
                }
                else if (peakType == global::BecquerelMonitor.FwhmCalibration.ExpGaussExpPeakType)
                {
                    retvalue[i] = exp_gauss_exp((double)i, (double)amplitude, (double)median, fwhm, FwhmCalibration.ExpGaussExpLeftTail, FwhmCalibration.ExpGaussExpRightTail);
                }
                else
                {
                    retvalue[i] = Convert.ToInt32(amplitude * PseudoVoigtProfile.RelativeValue(i - median, voigtParameters));
                }
                if (retvalue[i] == 0.0)
                {
                    if (left_side)
                    {
                        min_value = i;
                    } else
                    {
                        max_value = i;
                        break;
                    }
                } else
                {
                    left_side = false;
                }
            }
            if (peak.Nuclide != null)
            {
                return (retvalue, min_value, max_value, peak.Nuclide.NuclideColor.Color);
            }
            Color color = GlobalConfigManager.GetInstance().GlobalConfig.ColorConfig.UnknownPeakColor.Color;
            return (retvalue, min_value, max_value, color);
        } 

        public double FWHM(double x, FwhmCalibration calibration)
        {
            return calibration.ChannelToFwhm(x);
        }

        // https://doi.org/10.1016/j.nima.2017.12.064
        int[] SASNIP(int[] x, List<Peak> peaks = null, double coeff = 1.0, bool useLLS = false, bool decreasing = false)
        {
            double[] baseline = new double[x.Length];

            if (useLLS)
            {
                baseline = x.Select(i => LLS(i)).ToArray();
            }
            else
            {
                baseline = x.Select(i => Convert.ToDouble(i)).ToArray();
            }

            double[] r = BuildSnipRadius(baseline, peaks, coeff);

            int n = Convert.ToInt32(r.Max());

            if (n <= 0)
            {
                if (useLLS)
                {
                    baseline = baseline.Select(i => iLLS(i)).ToArray();
                }
            }
            else
            {
                int start = decreasing ? n : 1;
                int end = decreasing ? 1 : n;
                int step = decreasing ? -1 : 1;

                int len = x.Length;
                for (int p = start; decreasing ? p >= end : p <= end; p += step)
                {
                    double[] next = (double[])baseline.Clone();
                    // Итерируем все каналы и зеркально отражаем индексы соседей
                    // от границ, а не пропускаем первые/последние p каналов. Иначе
                    // крайний низкоэнергетический пик не клиппируется (симметричное
                    // окно уходит за канал 0) и остаётся в континууме. Отражение
                    // (в отличие от зажима к baseline[0]) не проваливает континуум
                    // у самого левого края, а ведёт его по подъёму спектра.
                    Parallel.For(0, len, i =>
                    {
                        if (p <= r[i])
                        {
                            int il = ReflectIndex(i - p, len);
                            int ir = ReflectIndex(i + p, len);
                            double b = (baseline[il] + baseline[ir]) / 2;
                            next[i] = Math.Min(baseline[i], b);
                        }
                    });
                    baseline = next;
                }

                if (useLLS)
                {
                    baseline = baseline.Select(i => iLLS(i)).ToArray();
                }
            }

            int[] baseline_arr = baseline.Select(i => Convert.ToInt32(i)).ToArray();
            return baseline_arr;
        }

        // Зеркальное отражение индекса от границ [0, len-1].
        // Для маленьких выходов за край даёт корректный симметричный сосед;
        // при экстремальных выходах схлопывается к ближайшей границе.
        static int ReflectIndex(int index, int len)
        {
            if (len <= 1)
            {
                return 0;
            }

            int last = len - 1;
            while (index < 0 || index > last)
            {
                if (index < 0)
                {
                    index = -index;
                }
                if (index > last)
                {
                    index = 2 * last - index;
                }
            }

            return index;
        }

        double[] BuildSnipRadius(double[] baseline, List<Peak> peaks, double coeff)
        {
            double[] radius = new double[baseline.Length];

            // FWHM-модель (sqrt от квадратичной по каналу) на низких каналах может
            // уходить под ноль и клампиться в 0. Тогда радиус SNIP становится нулевым,
            // условие (p <= r[i]) никогда не выполняется, и низкоэнергетические каналы
            // вообще не клиппируются — континуум "засасывается" в первый пик.
            // Ставим небольшой ненулевой пол. Он должен быть МАЛЕНЬКИМ: на низких
            // энергиях реальный FWHM в каналах невелик, а широкое окно на крутом
            // низкоэнергетическом склоне дотягивается до near-zero области и
            // "выгрызает" континуум почти в ноль вместо того, чтобы вести его
            // прямо под спектром.
            double fwhmFloor = LowEnergyFwhmFloor(baseline.Length);

            // В зоне, где модель FWHM невалидна, ширину окна берём из РЕАЛЬНО
            // обнаруженного пика, накрывающего этот канал (его измеренный FWHM),
            // а не из константного пола. Иначе широкий низкоэнергетический пик,
            // сидящий ниже валидной зоны модели (как главный пик у самого края
            // на грубо забиненных спектрах), недоклиппируется полом-5 и континуум
            // горбом лезет в него. Где модель валидна — поведение не меняется.
            double[] peakFwhmCover = BuildPeakFwhmCoverage(baseline.Length, peaks);
            bool[] fromPeakWidth = new bool[baseline.Length];

            for (int i = 0; i < baseline.Length; i++)
            {
                if (baseline[i] == 0)
                {
                    continue;
                }

                double fwhm = FWHM(i, this.FwhmCalibration);
                if (!IsFinite(fwhm) || fwhm < fwhmFloor)
                {
                    // Модель невалидна/вырождена. Берём ширину накрывающего пика,
                    // если он есть, иначе маленький пол.
                    fwhm = fwhmFloor;
                    if (peakFwhmCover != null && peakFwhmCover[i] > fwhm)
                    {
                        fwhm = peakFwhmCover[i];
                        fromPeakWidth[i] = true;
                    }
                }
                else if (peakFwhmCover != null && peakFwhmCover[i] > fwhm)
                {
                    // Модель валидна, но реально обнаруженный пик ШИРЕ модели.
                    // Немного расширяем окно в сторону измеренной ширины (с запасом),
                    // но не более чем в PeakWidthWidenFactor раз — чтобы, если пик
                    // окажется шире модели, континуум не "засасывался" в него, и при
                    // этом окно не раздувалось и не выгрызало континуум.
                    fwhm = Math.Min(peakFwhmCover[i], fwhm * this.peakWidthWidenFactor);
                }

                radius[i] = coeff * fwhm;
            }

            if (peaks == null || peaks.Count == 0)
            {
                return radius;
            }

            int[] multiplicity = BuildPeakMultiplicityMap(baseline.Length, peaks);
            for (int i = 0; i < radius.Length; i++)
            {
                // Множитель мультиплета НЕ применяем там, где радиус уже взят из
                // измеренной ширины пика: она сама учитывает реальную ширину, а
                // домножение на кратность раздувает окно и "выгрызает" континуум.
                if (multiplicity[i] > 1 && radius[i] > 0.0 && !fromPeakWidth[i])
                {
                    radius[i] *= multiplicity[i];
                }
            }

            return radius;
        }

        // Карта покрытия каналов обнаруженными пиками: для каждого канала —
        // максимальный FWHM пика, поддержка которого (±FWHM*SupportFactor)
        // накрывает канал. 0, если ни один пик не накрывает.
        double[] BuildPeakFwhmCoverage(int channelsCount, List<Peak> peaks)
        {
            double[] cover = new double[channelsCount];
            if (peaks == null || peaks.Count == 0)
            {
                return cover;
            }

            const double SupportFactor = 1.5;
            foreach (Peak peak in peaks)
            {
                if (peak == null || !IsFinite(peak.FWHM) || peak.FWHM <= 0.0)
                {
                    continue;
                }

                int halfWidth = Math.Max(1, Convert.ToInt32(Math.Ceiling(peak.FWHM * SupportFactor)));
                int left = Math.Max(0, peak.Channel - halfWidth);
                int right = Math.Min(channelsCount - 1, peak.Channel + halfWidth);
                for (int i = left; i <= right; i++)
                {
                    if (peak.FWHM > cover[i])
                    {
                        cover[i] = peak.FWHM;
                    }
                }
            }

            return cover;
        }

        // Минимальный радиус SNIP (в каналах) для низких энергий, где FWHM-модель
        // вырождается в 0. Держим маленьким: на низких энергиях реальное разрешение
        // в каналах мало, а слишком широкое окно "выгрызает" континуум на крутом
        // склоне. Значение подобрано так, чтобы континуум шёл прямо под спектром на
        // низкоэнергетическом подъёме; при этом резкие пики клиппируются реальной
        // (большей) моделью FWHM выше этой зоны.
        const double MinLowEnergyFwhmChannels = 5.0;

        // Насколько (максимум) можно расширить окно SNIP относительно модельного
        // FWHM в сторону измеренной ширины пика, когда пик реально шире модели.
        // Запас на недооценку ширины моделью; 1.2 = до +20%. Значение берётся из
        // FWHMPeakDetectionMethodConfig.PeakWidthWidenFactor (см. Continuum);
        // константа — только фолбэк по умолчанию.
        const double DefaultPeakWidthWidenFactor = 1.2;

        double peakWidthWidenFactor = DefaultPeakWidthWidenFactor;

        double LowEnergyFwhmFloor(int channelsCount)
        {
            if (channelsCount <= 0)
            {
                return 0.0;
            }

            double floor = MinLowEnergyFwhmChannels;

            // Не превышаем реальное разрешение прибора в нижней калибровочной точке:
            // если детектор действительно очень узкий, берём меньшее значение.
            if (this.FwhmCalibration != null)
            {
                List<CalibrationPeak> calPeaks = this.FwhmCalibration.CalibrationPeaks;
                if (calPeaks != null && calPeaks.Count > 0)
                {
                    int anchorChannel = int.MaxValue;
                    foreach (CalibrationPeak cp in calPeaks)
                    {
                        if (cp != null && cp.Channel >= 0 && cp.Channel < anchorChannel)
                        {
                            anchorChannel = cp.Channel;
                        }
                    }
                    if (anchorChannel != int.MaxValue)
                    {
                        double anchorFwhm = FWHM(anchorChannel, this.FwhmCalibration);
                        if (IsFinite(anchorFwhm) && anchorFwhm > 0.0 && anchorFwhm < floor)
                        {
                            floor = anchorFwhm;
                        }
                    }
                }
            }

            return floor;
        }

        int[] BuildPeakMultiplicityMap(int channelsCount, List<Peak> peaks)
        {
            const double SupportFactor = 1.5;

            int[] delta = new int[channelsCount + 1];
            foreach (Peak peak in peaks)
            {
                if (peak == null || !IsFinite(peak.FWHM) || peak.FWHM <= 0.0)
                {
                    continue;
                }

                int halfWidth = Math.Max(1, Convert.ToInt32(Math.Ceiling(peak.FWHM * SupportFactor)));
                int left = Math.Max(0, peak.Channel - halfWidth);
                int right = Math.Min(channelsCount - 1, peak.Channel + halfWidth);
                delta[left]++;
                if (right + 1 < delta.Length)
                {
                    delta[right + 1]--;
                }
            }

            int[] multiplicity = new int[channelsCount];
            int current = 0;
            for (int i = 0; i < channelsCount; i++)
            {
                current += delta[i];
                multiplicity[i] = current;
            }

            return multiplicity;
        }

        double LLS(double x)
        {
            return Math.Log(Math.Log(Math.Sqrt(x + 1) + 1) + 1);

        }

        double iLLS(double x)
        {
            return Math.Pow(Math.Exp(Math.Exp(x) - 1) - 1, 2) - 1;
        }

        static int[] ConcatArray(int[] spectrum, int newChanNumber)
        {
            return RebinArray(spectrum, newChanNumber);
        }

        // Count-conserving rebin for ARBITRARY old/new channel counts (up or down).
        // The old ConcatArray used an integer multiplier (10->7 kept only 7 of 10
        // samples) and RestoreArray used integer division plus overlapping polynomial
        // windows - neither preserved the integral. This distributes counts by bin-edge
        // overlap; rounding via the cumulative sum keeps the total EXACTLY equal.
        static int[] RebinArray(int[] spectrum, int newChanNumber)
        {
            int oldChanNumber = spectrum.Length;
            int[] result = new int[newChanNumber];
            if (oldChanNumber == 0 || newChanNumber <= 0)
            {
                return result;
            }
            ConcatInto(spectrum, result, new double[oldChanNumber + 1]);
            return result;
        }

        // Reuse the same buffers for every row of a spectrogram.
        internal static void ConcatInto(int[] spectrum, int[] result, double[] cumulative)
        {
            int oldChanNumber = spectrum.Length, newChanNumber = result.Length;
            cumulative[0] = 0;
            for (int i = 0; i < oldChanNumber; i++)
            {
                cumulative[i + 1] = cumulative[i] + spectrum[i];
            }
            long previousRounded = 0;
            for (int j = 1; j <= newChanNumber; j++)
            {
                double position = (double)j * oldChanNumber / newChanNumber;
                double cumulativeAtEdge;
                if (position >= oldChanNumber)
                {
                    cumulativeAtEdge = cumulative[oldChanNumber];
                }
                else
                {
                    int k = (int)Math.Floor(position);
                    cumulativeAtEdge = cumulative[k] + (position - k) * spectrum[k];
                }
                long rounded = (long)Math.Round(cumulativeAtEdge);
                result[j - 1] = (int)(rounded - previousRounded);
                previousRounded = rounded;
            }
        }

        /// <summary>
        /// НАЗВАТЬ ПРИЧИНУ, ПО КОТОРОЙ КАЛИБРОВКУ СПЕКТРА ВЗЯТЬ НЕЛЬЗЯ (`A114`).
        /// </summary>
        /// <remarks>
        /// ⛔ Двери этого класса берут калибровку жёстким приведением
        /// <c>(PolynomialEnergyCalibration)</c> и отдают её копирующему
        /// конструктору без единой проверки. Спектр без калибровки давал здесь
        /// БЕЗЫМЯННЫЙ <c>NullReferenceException</c> — тот же, что жил в
        /// <see cref="EnergySpectrum.Clone"/> до `A95`, только в другой двери;
        /// спектр с калибровкой другого вида — голый
        /// <c>InvalidCastException</c>, не называющий ни двери, ни спектра.
        ///
        /// ⚠ Причина называется здесь, а НЕ у каждого потребителя, по той же
        /// причине, по какой у приложения одна дверь
        /// <see cref="AppUi.Reason"/>: второго соглашения о том, как называется
        /// причина, быть не должно.
        ///
        /// ⚠ Подставить калибровку взамен отсутствующей нельзя — единственное,
        /// что можно подставить, это <c>new PolynomialEnergyCalibration()</c>,
        /// то есть объявить номер канала энергией (`A95`).
        ///
        /// <paramref name="door"/> — имя двери: без него сообщение не говорит,
        /// ГДЕ это случилось, а дверей с таким приведением в классе несколько.
        /// </remarks>
        static PolynomialEnergyCalibration PolynomialOf(EnergySpectrum spectrum, string door)
        {
            EnergyCalibration calibration = spectrum.EnergyCalibration;
            if (calibration == null)
            {
                throw new InvalidOperationException(
                    "SpectrumAriphmetics." + door + ": у спектра нет энергетической"
                    + " калибровки (EnergyCalibration == null, каналов "
                    + spectrum.NumberOfChannels.ToString(CultureInfo.InvariantCulture)
                    + "). Обрезать нечего: без шкалы"
                    + " энергии у краёв нет смысла, а подставить калибровку значило"
                    + " бы объявить номер канала энергией.");
            }

            PolynomialEnergyCalibration polynomial = calibration as PolynomialEnergyCalibration;
            if (polynomial == null)
            {
                throw new InvalidOperationException(
                    "SpectrumAriphmetics." + door + ": калибровка спектра — "
                    + calibration.GetType().Name + " (каналов "
                    + spectrum.NumberOfChannels.ToString(CultureInfo.InvariantCulture)
                    + "), а здесь умеют только PolynomialEnergyCalibration: обрезка"
                    + " пересчитывает коэффициенты многочлена, и у калибровки другого"
                    + " вида их попросту нет.");
            }

            return polynomial;
        }

        public static EnergySpectrum CutoffSpectrumChannels(EnergySpectrum energySpectrum, int newChan)
        {
            PolynomialEnergyCalibration source = PolynomialOf(energySpectrum, "CutoffSpectrumChannels");
            newChan = Math.Min(newChan, energySpectrum.Spectrum.Length);
            EnergySpectrum newSpectrum = new EnergySpectrum(energySpectrum.ChannelPitch, newChan);
            PolynomialEnergyCalibration calibration = new PolynomialEnergyCalibration(source);
            newSpectrum.EnergyCalibration = calibration;
            newSpectrum.NumberOfChannels = newChan;
            Array.Copy(energySpectrum.Spectrum, newSpectrum.Spectrum, newChan);
            newSpectrum.MeasurementTime = energySpectrum.MeasurementTime;
            newSpectrum.LiveTime = energySpectrum.LiveTime;
            newSpectrum.TotalPulseCount = newSpectrum.Spectrum.Sum(x => (long)x);
            newSpectrum.ValidPulseCount = newSpectrum.TotalPulseCount;
            newSpectrum.NumberOfSamples = energySpectrum.NumberOfSamples;
            return newSpectrum;
        }

        public static EnergySpectrum CutoffSpectrumEnergy(EnergySpectrum energySpectrum, double energyVal)
        {
            PolynomialEnergyCalibration calibration = (PolynomialEnergyCalibration)energySpectrum.EnergyCalibration;
            int newChan = Convert.ToInt32(PolynomialEnergyCalibration.ChannelOf(calibration, energyVal, energySpectrum.NumberOfChannels));
            return CutoffSpectrumChannels(energySpectrum, newChan);
        }

        public static EnergySpectrum Cutoff(EnergySpectrum energySpectrum, bool isEnergy, double energyVal = 0.0, int channel = 0)
        {
            if (isEnergy && energyVal > 0.0)
            {
                return CutoffSpectrumEnergy(energySpectrum, energyVal);
            }
            if (!isEnergy && channel > 0)
            {
                return CutoffSpectrumChannels(energySpectrum, channel);
            }
            return null;
        }

        /// <summary>
        /// Шкала энергий под другое число каналов (`AMBER171`, 05.10.2026).
        /// </summary>
        /// <remarks>
        /// Соглашение дерева — «номер канала есть ЦЕНТР канала» (`AMBER73`): старый
        /// канал n занимает [n − ½, n + ½). <see cref="RebinArray"/> кладёт в новый
        /// канал j старые [j·m, (j+1)·m) в координате краёв, m = старых/новых, и центр
        /// нового канала лежит на старом n = m·j + (m − 1)/2. Значит
        /// E_нов(j) = E_стар(m·j + s), s = (m − 1)/2, и коэффициенты — биномиальная
        /// подстановка: d_k = m^k · Σ_{i≥k} c_i · C(i, k) · s^(i−k).
        ///
        /// ⚠ Прежде было d_k = m^k · c_k, то есть E_нов(j) = E_стар(m·j) — сдвиг
        /// на (m − 1)/2 старого канала по ВСЕЙ шкале: 8192 → 1024 при 0.37 кэВ/кан
        /// давало −1.29 кэВ, обратный путь 1024 → 8192 — +0.4375 старого канала.
        /// Формула одна для обеих сторон (при росте числа каналов m &lt; 1, s &lt; 0).
        ///
        /// Степень берётся та, что реально считает <c>ChannelToEnergy</c>: 1–4 по
        /// <c>PolynomialOrder</c>, выше — Горнер по имеющимся коэффициентам. Хвост
        /// набора за этой степенью шкалой не читается и переносится как есть.
        ///
        /// Коэффициенты кладутся через СЕТТЕР (он гасит кеш «энергия → канал»;
        /// прежняя запись по индексу его обходила), а предел шкалы <c>maxChannels</c>
        /// ставится новый: копирующий конструктор уносит старый, и при росте числа
        /// каналов <c>ChannelToEnergy</c> зажимал всё выше прежнего числа каналов.
        ///
        /// ⛔ Приведение к <see cref="PolynomialEnergyCalibration"/> оставлено
        /// жёстким, как было: <c>NonlinearEnergyCalibration</c> здесь не трогается.
        /// </remarks>
        internal static PolynomialEnergyCalibration RescaleCalibration(EnergySpectrum energySpectrum, int newChan)
        {
            PolynomialEnergyCalibration source = (PolynomialEnergyCalibration)energySpectrum.EnergyCalibration;
            PolynomialEnergyCalibration calibration = new PolynomialEnergyCalibration(source);
            double mul = (double)energySpectrum.NumberOfChannels / (double)newChan;
            double shift = (mul - 1.0) / 2.0;
            double[] c = source.Coefficients;
            double[] d = (double[])c.Clone();
            int order = source.PolynomialOrder;
            int top = order > 4 ? Math.Min(order, c.Length - 1) : Math.Min(Math.Max(order, 1), c.Length - 1);
            for (int k = 0; k <= top; k++)
            {
                double sum = 0.0;
                double binomial = 1.0;   // C(i, k) при i = k
                double shiftPower = 1.0; // s^(i − k)
                for (int i = k; i <= top; i++)
                {
                    sum += c[i] * binomial * shiftPower;
                    binomial = binomial * (i + 1) / (i + 1 - k);
                    shiftPower *= shift;
                }
                d[k] = Math.Pow(mul, k) * sum;
            }
            calibration.Coefficients = d;
            // Побочное действие проверки — maxChannels и maxEnergy под новое число
            // каналов; ответ не нужен (шкала та же, что у источника, только в новых
            // каналах).
            calibration.CheckCalibration(newChan);
            return calibration;
        }

        public static EnergySpectrum ConcatSpectrum(EnergySpectrum energySpectrum, int newChan)
        {
            EnergySpectrum newSpectrum = new EnergySpectrum(energySpectrum.ChannelPitch, newChan);
            PolynomialEnergyCalibration calibration = RescaleCalibration(energySpectrum, newChan);
            newSpectrum.EnergyCalibration = calibration;
            newSpectrum.NumberOfChannels = newChan;
            newSpectrum.Spectrum = ConcatArray(energySpectrum.Spectrum, newChan);
            newSpectrum.MeasurementTime = energySpectrum.MeasurementTime;
            newSpectrum.LiveTime = energySpectrum.LiveTime;
            newSpectrum.TotalPulseCount = newSpectrum.Spectrum.Sum(x => (long)x);
            // Guard the empty spectrum: 0*0/0 produced NaN, and (long)NaN is long.MinValue.
            newSpectrum.ValidPulseCount = energySpectrum.TotalPulseCount > 0
                ? (long)((double)newSpectrum.TotalPulseCount * energySpectrum.ValidPulseCount / energySpectrum.TotalPulseCount)
                : 0L;
            newSpectrum.NumberOfSamples = energySpectrum.NumberOfSamples;
            return newSpectrum;
        }

        public static EnergySpectrum RestoreSpectrum(EnergySpectrum energySpectrum, int newChan)
        {
            EnergySpectrum newSpectrum = new EnergySpectrum(energySpectrum.ChannelPitch, newChan);
            // (`AMBER171`) та же подстановка, что у ConcatSpectrum: при росте числа
            // каналов прежняя формула сдвигала шкалу на (m − 1)/2 < 0 старого канала.
            PolynomialEnergyCalibration calibration = RescaleCalibration(energySpectrum, newChan);
            newSpectrum.EnergyCalibration = calibration;
            newSpectrum.NumberOfChannels = newChan;
            newSpectrum.Spectrum = RestoreArray(energySpectrum.Spectrum, newChan);
            newSpectrum.MeasurementTime = energySpectrum.MeasurementTime;
            newSpectrum.LiveTime = energySpectrum.LiveTime;
            newSpectrum.TotalPulseCount = newSpectrum.Spectrum.Sum(x => (long)x);
            // Guard the empty spectrum: 0*0/0 produced NaN, and (long)NaN is long.MinValue.
            newSpectrum.ValidPulseCount = energySpectrum.TotalPulseCount > 0
                ? (long)((double)newSpectrum.TotalPulseCount * energySpectrum.ValidPulseCount / energySpectrum.TotalPulseCount)
                : 0L;
            newSpectrum.NumberOfSamples = energySpectrum.NumberOfSamples;
            return newSpectrum;
        }

        static int[] RestoreArray(int[] spectrum, int newChanNumber)
        {
            // Count-conserving upsample. The old polynomial-fit implementation lost
            // counts to integer division, overwrote overlapping windows and left the
            // tail channels empty; the sum was not preserved.
            return RebinArray(spectrum, newChanNumber);
        }

        public double[] WMA2(double[] spectrum, int numberOfWMADataPoints, int countlimit = 100, bool progressive = false)
        {
            double[] result = new double[spectrum.Length];
            if (progressive)
            {
                Parallel.For(0, spectrum.Length, i =>
                {
                    double pointsnum = GetProgressivePointsNum(i, spectrum.Length, numberOfWMADataPoints);
                    if (pointsnum < 1)
                    {
                        result[i] = spectrum[i];
                        return;
                    }

                    int window_size = GetWindowSize(spectrum[i], countlimit, pointsnum);
                    if (window_size == 1)
                    {
                        result[i] = spectrum[i];
                        return;
                    }

                    result[i] = GetWMAPointValue(spectrum, i, window_size);
                });
            }
            else
            {
                Parallel.For(0, spectrum.Length, i =>
                {
                    int window_size = GetWindowSize(spectrum[i], countlimit, numberOfWMADataPoints);
                    if (window_size == 1)
                    {
                        result[i] = spectrum[i];
                    }
                    else
                    {
                        result[i] = GetWMAPointValue(spectrum, i, window_size);
                    }
                });
            }
            
            return result;
        }

        public int[] WMA(int[] spectrum, int numberOfWMADataPoints, int countlimit = 100, bool progressive = false)
        {
            int[] result = new int[spectrum.Length];
            if (progressive)
            {
                Parallel.For(0, spectrum.Length, i =>
                {
                    double pointsnum = GetProgressivePointsNum(i, spectrum.Length, numberOfWMADataPoints);
                    if (pointsnum < 1)
                    {
                        result[i] = spectrum[i];
                        return;
                    }

                    int window_size = GetWindowSize(spectrum[i], countlimit, pointsnum);
                    if (window_size == 1)
                    {
                        result[i] = spectrum[i];
                        return;
                    }

                    result[i] = Convert.ToInt32(GetWMAPointValue(spectrum, i, window_size));
                });
            }
            else
            {
                Parallel.For(0, spectrum.Length, i =>
                {
                    int window_size = GetWindowSize(spectrum[i], countlimit, numberOfWMADataPoints);
                    if (window_size == 1)
                    {
                        result[i] = spectrum[i];
                    }
                    else
                    {
                        result[i] = Convert.ToInt32(GetWMAPointValue(spectrum, i, window_size));
                    }
                });
            }

            return result;
        }

        public double[] SMA2(double[] spectrum, int numberOfSMADataPoints, int countlimit = 100, bool progressive = true)
        {
            double[] result = new double[spectrum.Length];
            if (progressive)
            {
                Parallel.For(0, spectrum.Length, i =>
                {
                    double pointsnum = GetProgressivePointsNum(i, spectrum.Length, numberOfSMADataPoints);
                    if (pointsnum < 1)
                    {
                        result[i] = spectrum[i];
                        return;
                    }

                    int window_size = GetWindowSize(spectrum[i], countlimit, pointsnum);
                    if (window_size == 1)
                    {
                        result[i] = spectrum[i];
                        return;
                    }

                    double new_count = GetSMAPointValue(spectrum, i, window_size);
                    result[i] = new_count / window_size;
                });
            }
            else
            {
                Parallel.For(0, spectrum.Length, i =>
                {
                    int window_size = GetWindowSize(spectrum[i], countlimit, numberOfSMADataPoints);
                    if (window_size == 1)
                    {
                        result[i] = spectrum[i];
                    }
                    else
                    {
                        double new_count = GetSMAPointValue(spectrum, i, window_size);
                        result[i] = new_count / window_size;
                    }
                });
            }

            return result;
        }

        public int[] SMA(int[] spectrum, int numberOfSMADataPoints, int countlimit = 100, bool progressive = false)
        {
            int[] result = new int[spectrum.Length];
            if (progressive)
            {
                Parallel.For(0, spectrum.Length, i =>
                {
                    double pointsnum = GetProgressivePointsNum(i, spectrum.Length, numberOfSMADataPoints);
                    if (pointsnum < 1)
                    {
                        result[i] = spectrum[i];
                        return;
                    }

                    int window_size = GetWindowSize(spectrum[i], countlimit, pointsnum);
                    if (window_size == 1)
                    {
                        result[i] = spectrum[i];
                        return;
                    }

                    double new_count = GetSMAPointValue(spectrum, i, window_size);
                    result[i] = Convert.ToInt32(new_count / window_size);
                });
            }
            else
            {
                Parallel.For(0, spectrum.Length, i =>
                {
                    int window_size = GetWindowSize(spectrum[i], countlimit, numberOfSMADataPoints);
                    if (window_size == 1)
                    {
                        result[i] = spectrum[i];
                    }
                    else
                    {
                        double new_count = GetSMAPointValue(spectrum, i, window_size);
                        result[i] = Convert.ToInt32(new_count / window_size);
                    }
                });
            }
            
            return result;
        }

        /// <summary>
        /// Сумма окна SMA вокруг канала i (делит на ширину вызывающий).
        ///
        /// ⛔ (`AMBER201` Р2, решение Amber 05.10.2026 «Округление и SMA, Channel
        /// целый») ЧЁТНОЕ окно — СИММЕТРИЧНО. Окно из w каналов, начатое с
        /// i − w/2, при чётном w кончается на i + w/2 − 1: его центр — i − 0.5, и
        /// сглаженный спектр уезжал на полканала вправо (пик сдвигался на +0.5
        /// канала при любом чётном w, замер полосы fix201pk). Чётное окно
        /// бывает и при нечётной настройке: ширина канала
        /// (<see cref="GetWindowSize"/>) убывает со счётом.
        ///
        /// Чётное окно берётся средним ДВУХ окон той же ширины — сдвинутых на
        /// полканала влево и вправо (центрированное скользящее среднее «2×w»):
        /// это w + 1 каналов, крайние с весом ½, сумма весов по-прежнему w, то
        /// есть сила сглаживания та же, а центр — ровно i. Делать окно нечётным
        /// (w ± 1) значило бы сменить силу сглаживания, заданную человеком.
        /// Нечётное окно считается прежней петлёй — побитово как раньше.
        /// </summary>
        private static double GetSMAPointValue<T>(T[] spectrum, int i, int window_size)
        {
            if (window_size >= 2 && window_size % 2 == 0)
            {
                return 0.5 * (GetSMAWindowSum(spectrum, i - window_size / 2, window_size)
                              + GetSMAWindowSum(spectrum, i - window_size / 2 + 1, window_size));
            }

            double new_count = 0.0;
            for (int j = i - window_size / 2; j < i - window_size / 2 + window_size; j++)
            {
                int ch = j;
                if (ch < 0)
                {
                    ch = 0;
                }
                else if (ch >= spectrum.Length)
                {
                    ch = spectrum.Length - 1;
                }
                new_count += Convert.ToDouble(spectrum[ch]);
            }

            return new_count;
        }

        /// <summary>Сумма w каналов, начиная с <paramref name="first"/>, с прижатием к краям спектра.</summary>
        private static double GetSMAWindowSum<T>(T[] spectrum, int first, int window_size)
        {
            double sum = 0.0;
            for (int j = first; j < first + window_size; j++)
            {
                int ch = j < 0 ? 0 : (j >= spectrum.Length ? spectrum.Length - 1 : j);
                sum += Convert.ToDouble(spectrum[ch]);
            }

            return sum;
        }

        /// <summary>
        /// Взвешенное (треугольное) среднее вокруг канала i.
        ///
        /// ⛔ (`AMBER201` Р2) ЧЁТНОЕ окно — СИММЕТРИЧНО, тем же приёмом, что у
        /// <see cref="GetSMAPointValue"/>: при чётном w окно [i − w/2,
        /// i + w/2 − 1] теряло правый крайний канал с весом 1, и центр тяжести
        /// весов уезжал влево, а сглаженный пик — вправо (+1/3 канала при w = 2,
        /// +1/4 при w = 4…). Среднее двух окон, сдвинутых на полканала в обе
        /// стороны, — тот же треугольник на w + 1 каналах с крайними весами ½.
        /// Нечётное окно — прежней петлёй, побитово.
        /// </summary>
        private static double GetWMAPointValue<T>(T[] spectrum, int i, int window_size)
        {
            if (window_size >= 2 && window_size % 2 == 0)
            {
                return 0.5 * (GetWMAWindowValue(spectrum, i, i - window_size / 2, window_size)
                              + GetWMAWindowValue(spectrum, i, i - window_size / 2 + 1, window_size));
            }

            double part = 0.0;
            double total = 0.0;
            for (int j = i - window_size / 2; j < i - window_size / 2 + window_size; j++)
            {
                int ch = j;
                if (ch < 0)
                {
                    ch = 0;
                }
                else if (ch >= spectrum.Length)
                {
                    ch = spectrum.Length - 1;
                }
                double weight = (double)(window_size / 2 + 1 - Math.Abs(i - ch));
                part += Convert.ToDouble(spectrum[ch]) * weight;
                total += weight;
            }
            double value = part / total;
            return value;
        }

        /// <summary>
        /// Треугольное среднее w каналов, начиная с <paramref name="first"/>, с
        /// весом канала ch, как у прежней петли: w/2 + 1 − |i − ch| (ch прижат к
        /// краям спектра).
        /// </summary>
        private static double GetWMAWindowValue<T>(T[] spectrum, int i, int first, int window_size)
        {
            double part = 0.0;
            double total = 0.0;
            for (int j = first; j < first + window_size; j++)
            {
                int ch = j < 0 ? 0 : (j >= spectrum.Length ? spectrum.Length - 1 : j);
                double weight = (double)(window_size / 2 + 1 - Math.Abs(i - ch));
                part += Convert.ToDouble(spectrum[ch]) * weight;
                total += weight;
            }

            return part / total;
        }

        private static double GetProgressivePointsNum(int channelIndex, int channelCount, int numberOfDataPoints)
        {
            return numberOfDataPoints * Math.Sqrt(channelIndex / (channelCount / 2.0));
        }

        private static int GetWindowSize(double channelValue, int countlimit, double pointsNum)
        {
            if (pointsNum < 1)
            {
                return 1;
            }

            // (П269, 14.10.2026) Предел счёта меньше 1 — только из файла настроек,
            // правленного руками (поле формы теперь не пускает ниже 1): при 0 пустой
            // канал давал 0/0 и Convert.ToInt32(NaN) ронял сглаживание
            // OverflowException. Тот же нижний предел, что у поля; при 1 и выше —
            // поведение прежнее.
            if (countlimit < 1)
            {
                countlimit = 1;
            }
            int window_size = 1;
            if (channelValue <= countlimit)
            {
                window_size = Convert.ToInt32(channelValue * (1 - pointsNum) / countlimit + pointsNum);
            }

            return window_size;
        }

        public void Dispose()
        {
            // No unmanaged resources here; the forced GC.Collect that used to live in this
            // method ran up to 5x/second from the dose-rate timer and froze the UI.
            this.MainSpectrum = null;
            this.EnergySpectrum = null;
        }

        DocEnergySpectrum MainSpectrum;

        EnergySpectrum EnergySpectrum;

        FwhmCalibration FwhmCalibration;
    }
}
