using BecquerelMonitor.Properties;
using BecquerelMonitor.Utils;
using System;
using System.Collections.Generic;
using System.Globalization;

namespace BecquerelMonitor
{
    public class PeakDetector
    {
        public List<Peak> DetectPeak(ResultData resultData, BackgroundMode bgMode, SmoothingMethod smoothMethod, NuclideSet nuclideSet, List<NuclideDefinition> nuclideDefinitions = null)
        {
            // Снимок списка нуклидов. DetectPeak крутится в Task.Run, а
            // NuclideSetForm правит и СОРТИРУЕТ тот же список из UI-потока:
            // перечисление живого списка ловит "Collection was modified", а
            // catch-all в DCPeakDetectionView гасит этим всю детекцию в одну
            // строку Trace. Копию снимает вызывающий — на UI-потоке; null для
            // однопоточных вызовов (харнесс).
            //
            // ⛔ (`AMBER19`, 12.09.2026) Явный список ЗАМЕНЯЕТ менеджер, а не
            // дублирует его: поставочная библиотека поднимается ТОЛЬКО когда
            // списка не дали (см. `SuppliedDefinitions`). Корпусный путь
            // (`CorpusFsaProbe`) подаёт список всегда — пустой или собранный
            // из `nucdb` — и менеджера не касается вовсе.
            EnergySpectrum source = resultData.EnergySpectrum;
            if (source.Spectrum == null || source.Spectrum.Length != source.NumberOfChannels)
            {
                throw new InvalidOperationException(Resources.ResourceManager.GetString("PeakSpectrumChannelMismatch"));
            }

            this.nuclideDefinitions = nuclideDefinitions ?? this.SuppliedDefinitions();

            FWHMPeakDetectionMethodConfig fwhmPeakDetectionMethodConfig = (FWHMPeakDetectionMethodConfig)resultData.PeakDetectionMethodConfig;
            EnergySpectrum inferenceSpectrum;
            SpectrumAriphmetics sa = new SpectrumAriphmetics();
            // ⛔ (П265, 14.10.2026) Шум вычтенного спектра — дисперсия РАЗНОСТИ
            //    (спектр + k²·фон), а не её отсчёт: см.
            //    `SpectrumAriphmetics.SubstractVarianceExcess`. Без добавки SNR
            //    в режиме «фон вычтен» раздувался в 2–3 раза, и на спектре без
            //    источника вставали фантомы выше порога.
            double[] extraVariance = null;
            if (bgMode == BackgroundMode.Substract && resultData.BackgroundEnergySpectrum != null)
            {
                if (source.HasUnreliableLiveTime || resultData.BackgroundEnergySpectrum.HasUnreliableLiveTime)
                    throw new InvalidOperationException(Resources.LiveTimeUnreliable);
                sa = new SpectrumAriphmetics(source);
                inferenceSpectrum = sa.Substract(resultData.BackgroundEnergySpectrum);
                extraVariance = sa.SubstractVarianceExcess(resultData.BackgroundEnergySpectrum);
            }
            else
            {
                inferenceSpectrum = source.Clone();
            }

            EnergySpectrum searchSpectrum = inferenceSpectrum.Clone();
            int countlimit = GlobalConfigManager.GetInstance().GlobalConfig.ChartViewConfig.CountLimit;
            bool progressiveSmooth = GlobalConfigManager.GetInstance().GlobalConfig.ChartViewConfig.ProgresiveSmooth;
            switch (smoothMethod)
            {
                case SmoothingMethod.SimpleMovingAverage:
                    int points = GlobalConfigManager.GetInstance().GlobalConfig.ChartViewConfig.NumberOfSMADataPoints;
                    searchSpectrum.Spectrum = sa.SMA(searchSpectrum.Spectrum, points, countlimit: countlimit, progressive: progressiveSmooth);
                    break;
                case SmoothingMethod.WeightedMovingAverage:
                    points = GlobalConfigManager.GetInstance().GlobalConfig.ChartViewConfig.NumberOfWMADataPoints;
                    searchSpectrum.Spectrum = sa.WMA(searchSpectrum.Spectrum, points, countlimit: countlimit, progressive: progressiveSmooth);
                    break;
            }

            List<Peak> peaks = new List<Peak>();
            if (searchSpectrum.TotalPulseCount == 0)
            {
                return peaks;
            }

            FwhmCalibration fwhmCalibration = resultData.FwhmCalibration;
            if (fwhmCalibration == null)
            {
                throw new InvalidOperationException(Resources.ERRFwhmCalibrationUnset);
            }

            FWHMPeakDetector.PeakFinder finder = PeakFinder(searchSpectrum, fwhmPeakDetectionMethodConfig, fwhmCalibration, extraVariance);

            EnergySpectrum areaBackground = bgMode == BackgroundMode.Substract ? resultData.BackgroundEnergySpectrum : null;
            peaks = CollectPeaks(finder, searchSpectrum, source, areaBackground,
                fwhmPeakDetectionMethodConfig.Tolerance, sa, nuclideSet, fwhmPeakDetectionMethodConfig);
            return peaks;
        }

        /// <summary>
        /// ⛔ ИЗ ДВУХ НЕРАЗРЕШИМЫХ БЛИЗНЕЦОВ ДЕРЖИМ ПОДПИСАННОГО (05.09.2026).
        ///
        /// Неразрешимые пики — это ОДИН пик, увиденный финдером дважды, и в
        /// список едет один из них. До этой правки ехал ТОТ, ЧТО ПРИШЁЛ РАНЬШЕ
        /// (то есть левее по шкале), если ни один спор о нуклиде их не связал.
        ///
        /// Дефект вылез замером `S134`: у `LaBrBril_Eu152` пики 1089.1 и 1109.1
        /// неразрешимы (ПШПВ 9.6), и на линию `Eu-152` 1111.0 ложится ВТОРОЙ —
        /// промах 1.9 кэВ против 21.9, и он же вдвое заметнее (SNR 23.0 против
        /// 14.6). Пока подпись получали ОБА, спор о нуклиде оставлял верного;
        /// как только у левого подписи не стало, порядок прихода выкинул
        /// правого — и европий в спектре европия пропал с экрана. Причина не в
        /// окне подписи: окно лишь сняло то, что склеивало этот случай.
        /// </summary>
        bool isNewPeak(Peak newpeak, bool hidepeaks, List<Peak> peaks)
        {
            bool isUnresol = false;
            List<Peak> unresolvedTwins = new List<Peak>();
            foreach (Peak peak in peaks)
            {
                // Sparrow limit
                // Критерий неразрешимости двух пиков delta < 2 * sigma
                // fwhm = 2 * sqrt(2 * ln(2)) * sigma
                // delta < 0.85 * fwhm
                if (Math.Abs(newpeak.Centroid - peak.Centroid) <= 0.85 * peak.FWHM)
                {
                    isUnresol = true;
                    unresolvedTwins.Add(peak);
                }
                if (newpeak.Nuclide != null && peak.Nuclide != null)
                {
                    if (newpeak.Nuclide.Energy == peak.Nuclide.Energy)
                    {
                        double newpeak_delta = Math.Abs(newpeak.Energy - newpeak.Nuclide.Energy);
                        double oldpeak_delta = Math.Abs(peak.Energy - peak.Nuclide.Energy);
                        if (newpeak_delta < oldpeak_delta)
                        {
                            if (hidepeaks || isUnresol)
                            {
                                peaks.Remove(peak);
                            }
                            else
                            {
                                peak.Nuclide = null;
                            }
                            return true;
                        }
                        else
                        {
                            if (hidepeaks || isUnresol)
                            {
                                return false;
                            }
                            // Mirror of the branch above: when the peaks are resolvable,
                            // the farther peak only loses the nuclide label. It used to be
                            // dropped entirely, losing a real peak.
                            newpeak.Nuclide = null;
                        }
                    }
                }
            }

            // Близнец без подписи уступает близнецу с подписью. Условие узкое
            // нарочно: подписан ТОЛЬКО пришедший и НИ ОДИН из уже стоящих —
            // тогда выбор однозначен и спорить не с кем. Если подпись есть у
            // обоих, их развёл спор о нуклиде выше по тексту; если ни у кого —
            // порядок прихода остаётся прежним.
            if (isUnresol && newpeak.Nuclide != null && unresolvedTwins.Count > 0)
            {
                bool allBlank = true;
                foreach (Peak twin in unresolvedTwins)
                {
                    if (twin.Nuclide != null) { allBlank = false; break; }
                }
                if (allBlank)
                {
                    foreach (Peak twin in unresolvedTwins) peaks.Remove(twin);
                    return true;
                }
            }

            return !isUnresol;
        }

        List<Peak> CollectPeaks(FWHMPeakDetector.PeakFinder finder, EnergySpectrum energySpectrum,
            EnergySpectrum areaSpectrum, EnergySpectrum areaBackground, double tol, SpectrumAriphmetics sa,
            NuclideSet nuclideSet, FWHMPeakDetectionMethodConfig peakConfig)
        {
            List<Peak> peaks = new List<Peak>();
            if (finder.centroids == null)
            {
                return peaks;
            }

            // (`AMBER201` Р5) Полный спектр для уточнения центра ядром
            // постоянной ширины — один на все пики (`CreatePeak`).
            int nRefine = energySpectrum.Spectrum.Length;
            double[] refineCounts = new double[nRefine];
            double[] refineEdges = new double[nRefine + 1];
            for (int j = 0; j < nRefine; j++)
            {
                refineCounts[j] = energySpectrum.Spectrum[j];
                refineEdges[j] = j;
            }
            refineEdges[nRefine] = nRefine;

            var areaWindows = new PeakAreaWindow[finder.centroids.Length + finder.UnreportedCentroids.Length];
            for (int i = 0; i < finder.centroids.Length; i++)
            {
                double channel = RefinePeakChannel(energySpectrum, finder.centroids[i], finder.kernel,
                    sa, peakConfig, refineCounts, refineEdges);
                Peak peak = CreatePeak(energySpectrum, channel, finder.snrs[i], finder.fwhms[i], finder.fwhm_delta[i]);
                peak.PeakSearchOrigin = PeakSearchOrigin.FWHMPeakFinder;
                areaWindows[i] = new PeakAreaWindow(peak, channel, finder.kernel.fwhm(channel));
                // ⛔ `Peak.FWHM` — В КАНАЛАХ, а не в кэВ, и это не описка:
                //    финдер строит рёбра как `bin_edges[i] = i`
                //    (`FWHMPeakDetector.Spectrum`), калибровка ПШПВ тоже
                //    канальная (`FwhmCalibration.ChannelToFwhm`), и
                //    `DCPeakDetectionView` подставляет её прямо в
                //    `ChannelToEnergy(Channel ± FWHM/2)`. Отбору подписи нужна
                //    ширина В КЭВ — промах линии меряется там, — и считается
                //    она ТЕМ ЖЕ выражением. Умножать на «кэВ-на-канал» нельзя:
                //    калибровка нелинейна, половинки растягиваются по-разному.
                peak.SetNuclideCandidates(MatchNuclides(peak, tol, nuclideSet,
                                            peak.FwhmKev(energySpectrum.EnergyCalibration)));
                if (peak.Nuclide == null && nuclideSet?.HideUnknownPeaks == true)
                {
                    continue;
                }

                bool hidepeaks = nuclideSet != null && nuclideSet.HideUnknownPeaks;
                if (isNewPeak(peak, hidepeaks, peaks))
                {
                    peaks.Add(peak);
                }
            }

            // Оба правила, которым нужен ВЕСЬ спектр целиком, стоят ПОСЛЕ
            // сборки списка нарочно (`A196`, `A197`). Подпись участвует в
            // разводе неразрешимых близнецов (`isNewPeak`), и если снимать её
            // ПО ХОДУ, то менялся бы не только текст над пиком, но и то, какие
            // пики вообще доедут до списка. Здесь же список пиков остаётся тем
            // же, что и до правки, — меняются только надписи, и цену правки
            // видно замером без примеси.
            for (int i = 0; i < finder.UnreportedCentroids.Length; i++)
            {
                double channel = RefinePeakChannel(energySpectrum, finder.UnreportedCentroids[i], finder.kernel,
                    sa, peakConfig, refineCounts, refineEdges);
                areaWindows[finder.centroids.Length + i] = new PeakAreaWindow(null, channel, finder.kernel.fwhm(channel));
            }
            MeasurePeakAreas(peaks, areaWindows, areaSpectrum, areaBackground);
            ConfirmLabels(peaks, energySpectrum, peakConfig, nuclideSet);

            return peaks;
        }

        /// <summary>
        /// (`A196`) Энергия аннигиляционного кванта, кэВ — <c>m_e·c²</c>.
        /// Число физическое, а не библиотечное: по нему ИЩЕТСЯ запись образа
        /// аннигиляции в библиотеке, а энергия суммы берётся уже удвоением
        /// НАЙДЕННОЙ записи — чтобы округление осталось библиотечным (511 → 1022),
        /// а не спорило с ним на десятых долях.
        /// </summary>
        public const double AnnihilationKev = 510.99895;

        /// <summary>Полуширина окна, в котором запись библиотеки считается образом аннигиляции, кэВ.</summary>
        public const double AnnihilationWindowKev = 2.0;

        /// <summary>
        /// (`A197`) Выход, ниже которого линия ОДНА ЗА СЕБЯ НЕ ОТВЕЧАЕТ: чтобы
        /// подписать ею пик, в спектре обязана быть видна ЕЩЁ ОДНА линия того же
        /// имени — в процентах на распад родителя.
        ///
        /// ⛔ Зачем порог вообще, если правило звучит «у победителя должны быть
        /// прочие линии». Потому что без порога оно снимает ЗАКОННЫЕ подписи:
        /// развёртка по корпусу (129 спектров, поставочная библиотека, 1367
        /// подписей) при окне подтверждения 0.5 ПШПВ даёт ИСТИНУ 562 против 572
        /// — десять истинных подписей уходят, и среди них `Ac-228` 911.0 (выход
        /// 25.8 %) в `AS80_Onyx` и `Tl-208` 2614.0 в `ASN3_Tile`. Яркая линия —
        /// сама себе улика; подтверждения требует СЛАБАЯ.
        ///
        /// ⚠ ЧИСЛО ВЫБРАНО ПО ПОЛКЕ, А НЕ ПО ЛУЧШЕЙ ТОЧКЕ. Развёртка по порогу
        /// (окно 0.5 ПШПВ; ИСТИНА / ФОН / ЛОЖЬ / приборные из 1522 пиков, база
        /// 572 / 433 / 198 / 164):
        ///
        /// <code>
        ///   порог, %   ИСТИНА   ФОН   ЛОЖЬ   приборн
        ///      1        572     425   198      164
        ///      2        572     421   189      164
        ///      3        572     421   186      164
        ///      5        572     413   186      164
        ///      8        572     408   185      164
        ///     10        572     405   185      144
        ///     15        572     392   175      144
        ///     20        570     384   175      144
        /// </code>
        ///
        /// ЛОЖЬ стоит на 186 для любого порога от 3 до 5 и на 185 до 8 — ответ
        /// в этой полосе не зависит от числа. Взято 5 %: середина полки, ИСТИНА
        /// ещё цела с запасом (она держится до 15 %), приборные образы не
        /// тронуты вовсе (их выход не проставлен, а те 20, у кого он есть,
        /// начинают сниматься с 10 %).
        /// </summary>
        public const double LabelSelfConfirmYieldPercent = 5.0;

        /// <summary>
        /// (`A227`) НАСКОЛЬКО ДАЛЕКО линия может стоять от пика, оставаясь
        /// уликой САМА ЗА СЕБЯ, — в ПШПВ пика. Дальше подпись судится так же,
        /// как слабая: нужна ВТОРАЯ своя линия, видимая в спектре.
        ///
        /// ⛔ Зачем второй признак, если есть порог по выходу. Потому что
        /// `A197` берёт только СЛАБЫЕ линии, а наследники снятых плутониевых
        /// подписей — ЯРКИЕ: `I-131` 364.0 (выход 81.5 %, самая яркая своя
        /// линия) подписывает пик 377.0 в спектре Th-228 и 370.3 в спектре
        /// Lu-176. Ни порог по выходу, ни признак «не самая яркая» (`A226`), ни
        /// список кандидатов (`S64`) их не берут — измерено. Берёт положение:
        /// линия, попавшая в пик КРАЕМ окна подписи, — слабая улика сама по
        /// себе, и яркость её не подтверждает.
        ///
        /// ⚠ ЧИСЛО ВЗЯТО ПО ГРАНИЦЕ НУЛЕВОЙ ПОТЕРИ. Развёртка по корпусу
        /// (129 спектров, поставочная библиотека, 1338 подписей; база
        /// ИСТИНА 572 / ФОН 412 / ЛОЖЬ 186 / приборных 168):
        ///
        /// <code>
        ///   T      ИСТИНА  ФОН  ЛОЖЬ  приборн   потеряно истины
        ///   0.50    572    391   175    168            0
        ///   0.30    572    379   164    168            0
        ///   0.25    572    377   155    168            0
        ///   0.20    572    371   144    168            0
        ///   0.18    571    367   140    168            1
        ///   0.15    569    360   133    168            3
        ///   0.10    568    350   115    168            4
        /// </code>
        ///
        /// Полка нулевой потери — от 0.20 и выше; ниже неё истина уходит
        /// сразу. Взято 0.20: нижняя граница полки, ЛОЖЬ 186 -> 144.
        /// </summary>
        public const double LabelMissConfirmInFwhm = 0.20;

        /// <summary>
        /// (`A227`) Пол того же признака В КЭВ: промах меньше этого не судится,
        /// какой бы ни была ПШПВ.
        ///
        /// ⛔ Пол не запас прочности, а поправка на БИБЛИОТЕКУ. 74 % записей
        /// поставочной библиотеки несут ЦЕЛУЮ энергию (353.0 вместо 351.93,
        /// 911.0, 345.0) — энергии в ней огрублены до кэВ. У германия ПШПВ
        /// 0.76…1.5 кэВ, поэтому «промах в ПШПВ» там мерит ОКРУГЛЕНИЕ ЗАПИСИ, а
        /// не положение пика: без пола правило рубит `Pb-214` 351.909,
        /// `Ac-228` 911.598 и `Eu-152` 344.373 в германиевых спектрах — три
        /// законные подписи из 572.
        ///
        /// ⚠ Число по полке (при T = 0.20): пол 0.0 даёт ИСТИНУ 569 и
        /// приборных 166; 1.0 — 571/168; **1.2…2.5 — 572/168 при ЛОЖИ 144**;
        /// 3.0 — 572/168 при 145; 8.0 — ЛОЖЬ 159. Взято 1.5 — середина полки.
        /// </summary>
        public const double LabelMissConfirmFloorKev = 1.5;

        /// <summary>
        /// (`A226` п.4, `A227`) Окно, в котором своя линия считается попавшей
        /// В ЭТОТ ЖЕ ПИК, — в ПШПВ пика.
        ///
        /// ⛔ Зачем зачёт «улика внутри своего же пика» вообще. У сцинтиллятора
        /// Kalpha и Kbeta характеристического рентгена сливаются в ОДИН пик, и
        /// «другого пика» у более яркой линии не бывает по построению: цена
        /// названа в `A226` — 70 приборных подписей. Измерено здесь же (T=0.20,
        /// пол 1.5): без зачёта приборных 143 вместо 168, при зачёте 0.50 ПШПВ
        /// — 158, при 0.75…1.50 — 168 ровно. Взято 1.0 ПШПВ: середина полки и
        /// естественная мера «линия попала в пик».
        /// </summary>
        public const double SamePeakLineInFwhm = 1.0;

        /// <summary>
        /// (`A196`, `A197`) На сколько ПШПВ ПИКА линия может отстоять от него,
        /// чтобы считаться УВИДЕННОЙ в спектре.
        ///
        /// ⛔ Это НЕ <see cref="MaximumLabelMissInFwhm"/> и одним числом их
        /// делать нельзя, хотя оба меряют промах в ПШПВ. Там решается «этот ли
        /// пик», и окно нарочно широкое: подпись всё равно достаётся ближайшей
        /// линии, и лишняя ширина никого не пускает вперёд. Здесь решается
        /// «видна ли улика», и широкое окно превращает улику в что угодно: у
        /// сцинтиллятора с ПШПВ 49 кэВ на 700 кэВ окно 1.5 ПШПВ накрывает
        /// ±73 кэВ, и пик 697.3 в `G1S24_Na22_P5` подтвердил бы линию 766.0 —
        /// то есть уран в спектре натрия. При 0.5 ПШПВ (±24.5 кэВ) не
        /// подтверждает.
        /// </summary>
        public const double ConfirmingLineMissInFwhm = 0.5;

        /// <summary>
        /// Полоса поиска пиков В КЭВ. Настройки задают её в кэВ, но финдер
        /// переводит их в каналы и ОБРЕЗАЕТ по числу каналов спектра, поэтому у
        /// спектра на 1024 канала с калибровкой до 1500 кэВ верх полосы 1500, а
        /// не записанные в приборе 3000. Правилу подтверждения это знать
        /// обязательно: требовать линию 2614 кэВ от спектра, который выше 1500
        /// не смотрел, значило бы снять законную подпись за недостижимую улику.
        /// </summary>
        public static void SearchRangeKev(EnergySpectrum energySpectrum,
                                          FWHMPeakDetectionMethodConfig peakConfig,
                                          out double minKev, out double maxKev)
        {
            int lo, hi;
            SearchRangeChannels(energySpectrum, peakConfig, out lo, out hi);
            minKev = energySpectrum.EnergyCalibration.ChannelToEnergy(lo);
            maxKev = energySpectrum.EnergyCalibration.ChannelToEnergy(hi);
        }

        /// <summary>
        /// Та же полоса поиска, но В КАНАЛАХ — как её и строит финдер. Расчёт
        /// здесь ОДИН на обоих читателей нарочно: разойдись они, и правило
        /// подтверждения требовало бы улику из области, которую поиск не
        /// смотрел (или наоборот прощало бы её отсутствие).
        /// </summary>
        static void SearchRangeChannels(EnergySpectrum energySpectrum,
                                        FWHMPeakDetectionMethodConfig peakConfig,
                                        out int minChannel, out int maxChannel)
        {
            EnergyCalibration cal = energySpectrum.EnergyCalibration;
            int channels = energySpectrum.NumberOfChannels;
            if (double.IsNaN(peakConfig.Min_Range) || double.IsNaN(peakConfig.Max_Range))
            {
                throw new InvalidOperationException(Resources.CalibrationFunctionError);
            }

            int lo = SearchRangeChannel(cal.EnergyToChannel(peakConfig.Min_Range, maxChannels: channels), channels);
            int hi = SearchRangeChannel(cal.EnergyToChannel(peakConfig.Max_Range, maxChannels: channels), channels);
            if (hi < lo)
            {
                int swap = lo;
                lo = hi;
                hi = swap;
            }
            minChannel = lo;
            maxChannel = hi;
        }

        static int SearchRangeChannel(double channel, int channels)
        {
            if (double.IsNaN(channel))
            {
                throw new InvalidOperationException(Resources.CalibrationFunctionError);
            }

            return Convert.ToInt32(Math.Max(0.0, Math.Min(channels - 1, channel)));
        }

        /// <summary>
        /// ЧТО ПОДПИСЬ ЗНАЧИТ ДЛЯ ВСЕГО СПЕКТРА, а не для одного пика
        /// (`A196`, `A197`, решение Amber 05.09.2026 — «Оба»).
        ///
        /// <see cref="MatchNuclide"/> судит пик в одиночку: линия достаточно
        /// вероятна и лежит внутри пика — подпись её. Два дефекта этим не
        /// берутся по построению, и оба измерены:
        ///
        ///  1. пик-СУММА двух аннигиляционных квантов (1022 кэВ) в спектрах
        ///     Na-22 подписывался `Pa-234m` 1001.0 — промах 0.03…0.36 ПШПВ,
        ///     выход 0.842 %, то есть РОВНО такой же, как у законных подписей
        ///     той же линии в урановых пробах;
        ///  2. снятая ложная подпись не исчезала, а ПЕРЕИМЕНОВЫВАЛАСЬ: из 24
        ///     снятых плутониевых 19 пиков получили следующего по близости
        ///     (`U-235` 145.0 — 14, `I-131` 364.0 — 5), и «уран» оказывался
        ///     написан над спектром бария.
        ///
        /// Различает такие случаи только СОСТАВ ОСТАЛЬНОГО спектра, и здесь он
        /// есть. Два правила, оба поверх уже собранного списка пиков:
        /// приборная подпись суммы 511+511 (впереди нуклидных) и подтверждение
        /// слабой линии ДРУГОЙ линией того же имени.
        ///
        ///  3. (`A252`) третий случай — не о самой линии, а о СОПЕРНИКЕ: пик
        ///     73…75 кэВ, на котором стоит свинцовый рентген домика,
        ///     подписывался `Am-243` 74.66 в 13 спектрах корпуса, где америция
        ///     нет. Линия там и яркая, и точно в пике, поэтому ни повод 1
        ///     (`A197`), ни повод 2 (`A227`) её не берут — берёт третий, см.
        ///     <see cref="UnfalsifiableAgainstImage"/>.
        /// </summary>
        void ConfirmLabels(List<Peak> peaks, EnergySpectrum energySpectrum,
                           FWHMPeakDetectionMethodConfig peakConfig, NuclideSet nuclideSet)
        {
            if (peaks == null || peaks.Count == 0)
            {
                return;
            }

            EnergyCalibration cal = energySpectrum.EnergyCalibration;
            double[] fwhmKev = new double[peaks.Count];
            for (int i = 0; i < peaks.Count; i++)
            {
                fwhmKev[i] = peaks[i].FwhmKev(cal);
            }

            LabelAnnihilationSum(peaks, fwhmKev);

            double rangeMin, rangeMax;
            SearchRangeKev(energySpectrum, peakConfig, out rangeMin, out rangeMax);

            // ⛔ РЕШЕНИЯ СЧИТАЮТСЯ ПО ОДНОМУ СОСТОЯНИЮ, СНИМАЮТСЯ ПОТОМ.
            //    Улика теперь спрашивает у соседнего пика СПИСОК КАНДИДАТОВ
            //    (см. OwnLineSeen), а присвоение `Peak.Nuclide` этот список
            //    сбрасывает (`S64`). Снимай подписи по ходу — и ответ зависел бы
            //    от порядка обхода: пик, разобранный раньше, ещё держит улику, а
            //    тот же пик после снятия — уже нет.
            List<int> unconfirmed = new List<int>();
            for (int i = 0; i < peaks.Count; i++)
            {
                NuclideDefinition nd = peaks[i].Nuclide;
                if (nd == null)
                {
                    continue;
                }
                // Выход НЕ ПРОСТАВЛЕН (0) — приборный образ или запись без
                // паспорта; порогом он не судится ровно там же, где и в
                // MatchNuclide (см. MinimumLabelYieldPercent).
                if (!(nd.Intencity > 0.0))
                {
                    continue;
                }
                // Два повода потребовать вторую линию, и они о разном: линия
                // СЛАБАЯ (`A197`) либо линия стоит ДАЛЕКО от пика (`A227`).
                // Второй повод меряется и в ПШПВ, и в кэВ разом — см.
                // LabelMissConfirmFloorKev про огрубление библиотеки.
                bool weakLine = nd.Intencity < LabelSelfConfirmYieldPercent;
                double missKev = Math.Abs(peaks[i].Energy - nd.Energy);
                bool farLine = fwhmKev[i] > 0.0
                               && missKev > LabelMissConfirmInFwhm * fwhmKev[i]
                               && missKev > LabelMissConfirmFloorKev;
                // Третий повод (`A252`) — не о самой линии, а о СОПЕРНИКЕ: тот
                // же пик объясняет ПРИБОРНЫЙ ОБРАЗ, спор с которым положением
                // не решён, а подтвердить подпись нечем И НИКОГДА НЕ БУДЕТ ЧЕМ.
                bool unfalsifiable = UnfalsifiableAgainstImage(nd, peaks[i]);
                if (!weakLine && !farLine && !unfalsifiable)
                {
                    continue;
                }
                // ⛔ Оправдание «подтверждать нечем» (см. OwnLineSeen) на третий
                //    повод НЕ РАСПРОСТРАНЯЕТСЯ, и это его суть: он им и создан.
                if (!unfalsifiable && OwnLineSeen(nd, peaks, fwhmKev, i, rangeMin, rangeMax))
                {
                    continue;
                }
                unconfirmed.Add(i);
            }
            foreach (int i in unconfirmed)
            {
                peaks[i].Nuclide = null;
            }

            // Пик, оставшийся без подписи ЗДЕСЬ, обязан уйти из списка на тех же
            // основаниях, на каких он не попал бы в него в CollectPeaks.
            if (nuclideSet != null && nuclideSet.HideUnknownPeaks)
            {
                peaks.RemoveAll(p => p.Nuclide == null);
            }
        }

        /// <summary>
        /// Видна ли в спектре ЕЩЁ ОДНА линия того же имени.
        ///
        /// ⚠ Улика — ПИК, СПОР ЗА КОТОРЫЙ НАШ НУКЛИД НЕ ПРОИГРЫВАЕТ, то есть
        /// пик, в списке кандидатов которого стоит то же имя (`S64`). Три силы
        /// улики измерены по корпусу (`A227`, при T = 0.20 и поле 1.5 кэВ;
        /// ИСТИНА / ЛОЖЬ / приборные из базы 572 / 186 / 168):
        ///
        /// <code>
        ///   улика                                ИСТИНА  ЛОЖЬ  приборн  наследников снято
        ///   просто пик возле линии (`A197`)        572    155     168        2 из 6
        ///   пик, где имя среди кандидатов          572    144     168        4 из 6
        ///   пик, ПОДПИСАННЫЙ этим именем           571    144     168        4 из 6
        /// </code>
        ///
        /// ⛔ «Просто пик возле линии» на разрешении сцинтиллятора — улика
        /// СЛУЧАЙНАЯ: окно 0.5 ПШПВ это ±12…18 кэВ, и подтверждающим
        /// оказывается чужой пик. Мерено поимённо: `I-131` 722.0
        /// «подтверждается» пиком Bi-212 727.3 в спектрах тория, и ложная
        /// подпись `I-131` 364.0 остаётся стоять. Требовать же чужую ПОДПИСЬ
        /// (третья строка) — снова рубить спор двух имён задним числом: −1
        /// истинная и ни одного наследника сверх.
        ///
        /// ⛔ «Своя линия» — запись библиотеки с ТЕМ ЖЕ ИМЕНЕМ. Не «тот же
        /// элемент» и не «тот же ряд»: ряд подтверждал бы `Pa-234m` калием
        /// через полкорпуса.
        ///
        /// Нуклид, у которого ДРУГИХ пригодных линий в полосе прибора нет
        /// вовсе, подтверждать нечем — и он НЕ СУДИТСЯ (`Cs-137` 661.7,
        /// `K-40` 1460.8, `Am-241` 59.5 в поставочной библиотеке именно таковы).
        /// ⛔ У этого оправдания есть ровно одно изъятие, и оно измерено:
        /// подпись, которую нечем подтвердить, против ПРИБОРНОГО ОБРАЗА на том
        /// же пике не выстаивает — см. <see cref="UnfalsifiableAgainstImage"/>
        /// (`A252`). Сюда такая подпись не доходит вовсе: третий повод обходит
        /// эту проверку.
        /// </summary>
        bool OwnLineSeen(NuclideDefinition nuclide, List<Peak> peaks, double[] fwhmKev,
                         int self, double rangeMin, double rangeMax)
        {
            bool anyOther = false;
            foreach (NuclideDefinition other in this.nuclideDefinitions)
            {
                if (!IsOtherOwnLine(other, nuclide)) continue;
                if (other.Energy < rangeMin || other.Energy > rangeMax) continue;

                anyOther = true;
                for (int j = 0; j < peaks.Count; j++)
                {
                    if (!(fwhmKev[j] > 0.0)) continue;
                    double miss = Math.Abs(peaks[j].Energy - other.Energy);
                    if (j == self)
                    {
                        // Своя же линия ВНУТРИ ЭТОГО ЖЕ ПИКА — тоже улика
                        // (`A226` п.4): у сцинтиллятора Kalpha и Kbeta рентгена
                        // сливаются в один пик, и другого пика у более яркой
                        // линии не бывает по построению.
                        if (miss <= SamePeakLineInFwhm * fwhmKev[j]) return true;
                        continue;
                    }
                    if (miss > ConfirmingLineMissInFwhm * fwhmKev[j]) continue;
                    if (NameAmongCandidates(peaks[j], nuclide.Name)) return true;
                }
            }
            return !anyOther;
        }

        /// <summary>
        /// ГОДИТСЯ ЛИ ЗАПИСЬ В УЛИКИ ЗА ЭТО ЖЕ ИМЯ — «своя другая линия».
        ///
        /// ⛔ Отбор ОДИН на обоих читателей (<see cref="OwnLineSeen"/> и
        /// <see cref="UnfalsifiableAgainstImage"/>) нарочно: два одинаковых
        /// перечня условий в разных местах — это два места, где их можно
        /// развести, и тогда «улику найти нельзя» и «улики не существует»
        /// стали бы отвечать про разные множества линий (то же правило, что у
        /// <c>Peak.FwhmKev</c>, `A211`).
        ///
        /// ⛔ «Своя» — запись с ТЕМ ЖЕ ИМЕНЕМ, не «тот же элемент» и не «тот же
        /// ряд»: ряд подтверждал бы `Pa-234m` калием через полкорпуса.
        /// Невидимая запись, запись без энергии и линия с выходом ниже порога
        /// подписи (<see cref="MinimumLabelYieldPercent"/>) уликой не бывают —
        /// ими и пик-то подписать нельзя.
        /// </summary>
        static bool IsOtherOwnLine(NuclideDefinition other, NuclideDefinition nuclide)
        {
            if (other == null || !other.Visible || other.Energy == 0.0) return false;
            if (!string.Equals(other.Name, nuclide.Name, StringComparison.Ordinal)) return false;
            if (Math.Abs(other.Energy - nuclide.Energy) < 1e-9) return false;
            if (other.Intencity > 0.0 && other.Intencity < MinimumLabelYieldPercent) return false;
            return true;
        }

        /// <summary>
        /// (`A252`) ПОДПИСЬ, КОТОРУЮ НЕЧЕМ ПОДТВЕРДИТЬ И НЕЧЕМ ОПРОВЕРГНУТЬ,
        /// ПРОТИВ ПРИБОРНОГО ОБРАЗА НА ТОМ ЖЕ ПИКЕ.
        ///
        /// ⛔ Что это лечит. Свинцовый рентген домика (`Pb x-ray` 72.804 и
        /// 74.969) в поставочной библиотеке неотличим по положению от гаммы
        /// `Am-243` 74.66, и у сцинтиллятора с ПШПВ 9…26 кэВ спор между ними
        /// положением НЕ РЕШАЕТСЯ — оба стоят в списке кандидатов пика
        /// (`S64`). Побеждает при этом америций, потому что промах у него
        /// случайно меньше, и над спектрами калия, тория и цезия оказывается
        /// написан трансурановый нуклид. Мерено по корпусу: 13 подписей
        /// `Am-243` на 13 спектрах, америция нет НИ В ОДНОМ.
        ///
        /// ⛔ Прежние два повода потребовать вторую линию (`A197` — линия
        /// слабая, `A227` — линия далеко) сюда не достают ПО ПОСТРОЕНИЮ, и это
        /// измерено: у `Am-243` 74.66 выход 67.2 % (ярче порога в 13 раз), а
        /// промах 0.004…0.804 кэВ — меньше пола в 1.5 кэВ на всех тринадцати.
        /// Линия и яркая, и точно в пике; неверна не она, а УТВЕРЖДЕНИЕ.
        ///
        /// ⚠ РАЗНИЦА МЕЖДУ СОПЕРНИКАМИ НЕ В ПОЛОЖЕНИИ, А В ЦЕНЕ. Приборный
        /// рентген — образ ВЕЩЕСТВА ПРИБОРА (свинец домика, вольфрам
        /// коллиматора): он в спектре есть независимо от пробы и не требует от
        /// её состава ничего. Подпись нуклидом — утверждение О ПРОБЕ, и она
        /// обязана чем-то держаться. Однолинейный нуклид не держится ничем: у
        /// него в библиотеке нет второй линии ВООБЩЕ, то есть подтвердить его
        /// нельзя никаким спектром и никаким прибором. Такая подпись против
        /// образа, которому улики не нужны, не выстаивает — и снимается.
        ///
        /// ⛔ УСЛОВИЕ «второй линии нет ВООБЩЕ» — не «второй линии не видно» и
        /// не «вторая линия вне полосы прибора», и подменять его нельзя. Это
        /// ровно то, чем `Am-241` отличается от `Am-243`: у америция-241 в
        /// библиотеке ДВЕ линии (26.345 и 59.541), и его подпись `W x-ray`
        /// этим правилом не трогается — измерено на положительном контроле
        /// `G1S16_Am241_P25` @60.691 и `ASN16_Am241` @59.491, обе ИСТИНА, обе
        /// целы. Считай правило по полосе поиска — и обе бы упали: 26.345 кэВ
        /// лежит НИЖЕ нижнего края полосы (29.7 кэВ) у первого из них, то есть
        /// прибор эту улику не смотрел вовсе. «Улику не смотрели» — ограничение
        /// ИЗМЕРЕНИЯ, «улики не существует» — свойство САМОГО УТВЕРЖДЕНИЯ, и
        /// сносить подпись можно только за второе.
        ///
        /// ⚠ Собственного числа у правила НЕТ НИ ОДНОГО: обе половины — «спор не
        /// решён положением» и «выход достаточен» — считаны теми же окнами, что
        /// у списка кандидатов (<see cref="CandidateHandicapInFwhm"/>) и у
        /// подписи (<see cref="MinimumLabelYieldPercent"/>). Настраивать здесь
        /// нечего, и развёртки по порогу поэтому нет.
        ///
        /// ⚠ ЧЕГО ПРАВИЛО НЕ ДЕЛАЕТ: оно НЕ отдаёт пик рентгену. Снятая
        /// подпись оставляет пик без имени, а не подписывает его образом —
        /// «мы не знаем, что это» честнее, чем «это свинец домика»: рентген
        /// спор тоже не выиграл, он лишь не проиграл.
        /// </summary>
        bool UnfalsifiableAgainstImage(NuclideDefinition nuclide, Peak peak)
        {
            // Сам приборный образ этим правилом не судится: он и есть тот
            // соперник, ради которого правило написано.
            if (nuclide == null || nuclide.IsElementXray) return false;

            bool imageRival = false;
            foreach (NuclideDefinition candidate in peak.NuclideCandidates)
            {
                if (candidate == null || candidate == nuclide) continue;
                if (candidate.IsElementXray) { imageRival = true; break; }
            }
            if (!imageRival) return false;

            foreach (NuclideDefinition other in this.nuclideDefinitions)
            {
                if (IsOtherOwnLine(other, nuclide)) return false;
            }
            return true;
        }

        /// <summary>
        /// Стоит ли это имя среди тех, кем пик МОГ БЫ быть подписан (`S64`).
        ///
        /// Список кандидатов у пика есть не всегда: приборная подпись суммы
        /// 511+511 (`A196`) и любое иное объявление победителя его сбрасывают.
        /// Тогда спрашивается сам победитель — он и есть весь список.
        /// </summary>
        static bool NameAmongCandidates(Peak peak, string name)
        {
            IList<NuclideDefinition> candidates = peak.NuclideCandidates;
            if (candidates != null && candidates.Count > 0)
            {
                foreach (NuclideDefinition candidate in candidates)
                {
                    if (candidate != null
                        && string.Equals(candidate.Name, name, StringComparison.Ordinal))
                    {
                        return true;
                    }
                }
                return false;
            }
            return peak.Nuclide != null
                   && string.Equals(peak.Nuclide.Name, name, StringComparison.Ordinal);
        }

        /// <summary>
        /// (`A196`) Пик на 1022 кэВ — это СУММА ДВУХ аннигиляционных квантов, а
        /// не линия нуклида, и подписывается он образом аннигиляции.
        ///
        /// Три условия, и все три обязательны:
        ///
        ///  * в библиотеке есть запись образа аннигиляции (видимая, БЕЗ выхода,
        ///    у энергии кванта). Имя берётся у неё и достраивается ХВОСТОМ из
        ///    ресурсов приложения (`A229`, <see cref="AnnihilationSumName"/>):
        ///    без хвоста подписи 511 и 1022 читались бы с графика ОДИНАКОВО;
        ///  * в спектре есть сам пик 511 — без слагаемого суммы не бывает;
        ///  * пик 511 ЗАМЕТНЕЕ пика 1022 (сравниваются SNR). Сумма — эффект
        ///    второго порядка по загрузке, и обратное соотношение значило бы,
        ///    что 1022 — что-то другое.
        ///
        /// Окно у обоих пиков узкое (<see cref="ConfirmingLineMissInFwhm"/>):
        /// подпись перебивает нуклидную, и вставать она должна ровно на месте,
        /// а не «где-то рядом». Мерено по корпусу: правило срабатывает на
        /// четырёх спектрах Na-22 и НИ НА ОДНОМ другом — у трёх урановых проб с
        /// законным `Pa-234m` 1001.0 пика 511 нет вовсе.
        /// </summary>
        void LabelAnnihilationSum(List<Peak> peaks, double[] fwhmKev)
        {
            NuclideDefinition annihilation = AnnihilationLine();
            if (annihilation == null)
            {
                return;
            }
            double sumKev = 2.0 * annihilation.Energy;

            int single = -1;
            for (int i = 0; i < peaks.Count; i++)
            {
                if (!(fwhmKev[i] > 0.0)) continue;
                if (Math.Abs(peaks[i].Energy - annihilation.Energy) > ConfirmingLineMissInFwhm * fwhmKev[i]) continue;
                if (single < 0 || peaks[i].SNR > peaks[single].SNR) single = i;
            }
            if (single < 0)
            {
                return;
            }

            NuclideDefinition sum = null;
            for (int i = 0; i < peaks.Count; i++)
            {
                if (i == single || !(fwhmKev[i] > 0.0)) continue;
                if (Math.Abs(peaks[i].Energy - sumKev) > ConfirmingLineMissInFwhm * fwhmKev[i]) continue;
                if (!(peaks[single].SNR > peaks[i].SNR)) continue;
                if (sum == null)
                {
                    sum = new NuclideDefinition
                    {
                        Name = AnnihilationSumName(annihilation.Name),
                        Energy = sumKev,
                        HalfLife = annihilation.HalfLife,
                        NuclideColor = annihilation.NuclideColor,
                        Visible = true,
                        Intencity = 0.0,
                        Chain = annihilation.Chain,
                        Sets = annihilation.Sets == null ? null : new HashSet<Guid>(annihilation.Sets)
                    };
                }
                peaks[i].Nuclide = sum;
            }
        }

        /// <summary>
        /// (`A229`, решение Amber 05.09.2026) ИМЯ приборной подписи суммы
        /// 511+511 — имя библиотечной записи образа аннигиляции ПЛЮС хвост из
        /// ресурсов приложения.
        ///
        /// ⛔ Хвост живёт в `Properties/Resources.resx` (+ `.ru.resx`), а не
        /// здесь и не в поставочной библиотеке: своих имён линий у кода нет
        /// (правка `config/NuclideDefinition.xml` запрещена приказом Amber
        /// 01.09.2026), а надпись читает человек — значит, она переводится.
        ///
        /// ⚠ Строка ресурса — ОБРАЗЕЦ с `{0}`, а не «хвост, приклеенный кодом»:
        /// куда именно встаёт имя записи, какие вокруг него скобки и пробел —
        /// свойство ЯЗЫКА. Склей мы «имя + пробел + скобка + хвост» здесь, и
        /// половина видимой строки осталась бы вне ресурсов, то есть ровно тем
        /// дефектом, о котором `A229`.
        ///
        /// Образец без `{0}` (недоперевод) хвоста не даёт вовсе — тогда лучше
        /// прежняя одинаковая надпись, чем подпись, потерявшая имя.
        /// </summary>
        internal static string AnnihilationSumName(string imageName)
        {
            string format = Resources.ResourceManager.GetString("PeakLabelAnnihilationSum", LabelCulture());
            if (string.IsNullOrEmpty(format) || format.IndexOf("{0}", StringComparison.Ordinal) < 0)
            {
                return imageName;
            }
            return string.Format(CultureInfo.InvariantCulture, format, imageName);
        }

        /// <summary>
        /// (`A229`) Язык НАДПИСИ, и он берётся из настройки, а не у потока.
        ///
        /// ⛔ `DetectPeak` крутится в `Task.Run`. С 05.09.2026 язык выставляется
        /// всем потокам (`Program.ApplyLanguage`, `A238`), и подпись взяла бы
        /// верный язык и от потока, — но настройка остаётся источником
        /// НАДЁЖНЕЕ: культуру потока приносит контекст исполнения, а он
        /// переносится не всюду (замер `CultureProbeO14`: поток пула, вошедший
        /// без контекста, языка настройки не видит). Обход `A229` поэтому
        /// оставлен, а не снят.
        ///
        /// Значения настройки те же три, что кладёт меню языка: «OS» (метка, не
        /// имя культуры — отдаём культуру потока, которой распоряжается уже
        /// система), «» (инвариант, то есть первичные английские ресурсы) и
        /// «ru-RU».
        ///
        /// ⛔ Разбор значения — ОДИН на дерево, <see cref="Program.LanguageCulture"/>
        /// (`A238`). Своя копия здесь была, и она РАСХОДИЛАСЬ: на «OS»
        /// <c>GetCultureInfo</c> отдаёт не отказ, а ОСЕТИНСКУЮ культуру (`os` —
        /// код языка по ISO 639), ресурсов на ней нет, и подпись уезжала в
        /// нейтральный английский, пока остальное окно шло по языку системы.
        /// </summary>
        static CultureInfo LabelCulture()
        {
            try
            {
                GlobalConfigInfo config = GlobalConfigManager.GetInstance().GlobalConfig;
                if (config != null)
                {
                    return Program.LanguageCulture(config.Language);
                }
            }
            catch (Exception)
            {
                // Настройка недоступна (харнесс, ранний вызов) — подпись важнее
                // языка: отдаём культуру потока, а не роняем поиск пиков.
            }
            return null;
        }

        /// <summary>
        /// Запись образа аннигиляции в библиотеке: видимая, БЕЗ проставленного
        /// выхода (образ прибора, а не линия распада) и у энергии кванта.
        /// Нет такой записи — правило суммы не работает вовсе: назвать пик
        /// нечем, а назвать его нуклидом было бы тем самым дефектом.
        /// </summary>
        NuclideDefinition AnnihilationLine()
        {
            NuclideDefinition best = null;
            double bestMiss = AnnihilationWindowKev;
            foreach (NuclideDefinition nd in this.nuclideDefinitions)
            {
                if (nd == null || !nd.Visible || nd.Intencity > 0.0) continue;
                double miss = Math.Abs(nd.Energy - AnnihilationKev);
                if (miss <= bestMiss)
                {
                    bestMiss = miss;
                    best = nd;
                }
            }
            return best;
        }

        readonly struct PeakAreaWindow
        {
            public readonly Peak Peak;
            public readonly int First;
            public readonly int Last;
            public readonly int SideWidth;

            public PeakAreaWindow(Peak peak, double center, double fwhm)
            {
                Peak = peak;
                if (!(fwhm > 0.0) || fwhm > Int32.MaxValue / 4.0)
                {
                    First = 0;
                    Last = -1;
                    SideWidth = 0;
                    return;
                }

                // Каналы, центры которых попадают в ROI шириной 2,5 ПШПВ.
                First = (int)Math.Ceiling(center - 1.25 * fwhm);
                Last = (int)Math.Floor(center + 1.25 * fwhm);
                SideWidth = (int)Math.Ceiling(0.5 * fwhm);
            }
        }

        static void MeasurePeakAreas(List<Peak> peaks, PeakAreaWindow[] windows,
            EnergySpectrum spectrum, EnergySpectrum background)
        {
            if (peaks.Count == 0)
                return;

            var counts = Array.ConvertAll(spectrum.Spectrum, value => (double)value);
            int firstUsableChannel = OverflowChannel.IsOverflow(spectrum.Spectrum, 0) ? 1 : 0;
            int lastUsableChannel = counts.Length - 1;
            if (OverflowChannel.IsOverflow(spectrum.Spectrum, lastUsableChannel))
                lastUsableChannel--;

            if (background != null && spectrum.EffectiveLiveTime > 0 && background.EffectiveLiveTime > 0)
            {
                double scale = spectrum.EffectiveLiveTime / background.EffectiveLiveTime;
                int firstBackground = OverflowChannel.IsOverflow(background.Spectrum, 0) ? 1 : 0;
                int lastBackground = background.Spectrum.Length - 1;
                if (OverflowChannel.IsOverflow(background.Spectrum, lastBackground))
                    lastBackground--;
                if (background.Spectrum.Length >= counts.Length && spectrum.EnergyCalibration.Equals(background.EnergyCalibration))
                {
                    firstUsableChannel = Math.Max(firstUsableChannel, firstBackground);
                    lastUsableChannel = Math.Min(lastUsableChannel, lastBackground);
                    for (int i = firstUsableChannel; i <= lastUsableChannel; i++)
                        counts[i] -= scale * background.Spectrum[i];
                }
                else
                {
                    if (background.Spectrum.Length < 2 || counts.Length < 2)
                        return;
                    double[] backgroundEdges = SpectrumAriphmetics.EdgesFromCentres(background.EnergyCalibration, background.Spectrum.Length);
                    double[] edges = SpectrumAriphmetics.EdgesFromCentres(spectrum.EnergyCalibration, counts.Length);
                    while (firstUsableChannel <= lastUsableChannel && edges[firstUsableChannel] < backgroundEdges[firstBackground])
                        firstUsableChannel++;
                    while (lastUsableChannel >= firstUsableChannel && edges[lastUsableChannel + 1] > backgroundEdges[lastBackground + 1])
                        lastUsableChannel--;
                    double[] rebinned = SpectrumAriphmetics.RebinByEnergy(background.Spectrum, background.EnergyCalibration,
                        spectrum.EnergyCalibration, counts.Length);
                    for (int i = firstUsableChannel; i <= lastUsableChannel; i++)
                        counts[i] -= scale * rebinned[i];
                }
            }

            foreach (PeakAreaWindow window in windows)
            {
                int first = window.First, last = window.Last, sideWidth = window.SideWidth;
                if (window.Peak == null || sideWidth == 0 || last < first
                    || first - sideWidth < firstUsableChannel || last + sideWidth > lastUsableChannel
                    || !peaks.Contains(window.Peak))
                    continue;

                // Боковая полоса и ROI должны быть свободны от других
                // найденных пиков, в том числе скрытых настройками разметки.
                bool overlaps = false;
                foreach (PeakAreaWindow other in windows)
                {
                    if (other.Peak != window.Peak && other.First <= other.Last
                        && other.Last >= first - sideWidth && other.First <= last + sideWidth)
                    {
                        overlaps = true;
                        break;
                    }
                }
                if (overlaps)
                    continue;

                double left = 0.0, right = 0.0;
                for (int k = 1; k <= sideWidth; k++)
                {
                    left += counts[first - k];
                    right += counts[last + k];
                }
                double leftCenter = first - (sideWidth + 1) / 2.0;
                double rightCenter = last + (sideWidth + 1) / 2.0;
                left /= sideWidth;
                right /= sideWidth;

                double area = 0.0;
                for (int i = first; i <= last; i++)
                    area += counts[i] - SpectrumAriphmetics.getY(i, leftCenter, rightCenter, left, right);

                if (Double.IsNaN(area) || Double.IsInfinity(area))
                    continue;
                window.Peak.NetArea = area;
                window.Peak.LeftChannel = first;
                window.Peak.RightChannel = last;
                window.Peak.AreaSidebandWidth = sideWidth;
                window.Peak.Count = (int)Math.Round(Math.Min(Int32.MaxValue, Math.Max(0.0, area)));
            }
        }

        static double RefinePeakChannel(EnergySpectrum energySpectrum, double centroid,
            FWHMPeakDetector.PeakFilter kernel, SpectrumAriphmetics sa, FWHMPeakDetectionMethodConfig config,
            double[] refineCounts, double[] refineEdges)
        {
            bool refined = false;
            if (config.UseCenterOfMassCentroid)
            {
                // ⛔ (`AMBER201` Р5, решение Amber 05.10.2026, вопросником,
                //    дословно: «Чинить сейчас (Рекомендую)») ЦЕНТР — МАКСИМУМ
                //    ОТКЛИКА ЯДРА ПОСТОЯННОЙ ШИРИНЫ по полному спектру
                //    (`PeakFilter.try_refine_center`, там же — почему). Бин
                //    финдера у широкого пика стоит правее истины (ядро своей
                //    ширины у каждой строки свёртки поднимает правую сторону
                //    SNR: +0.15/+0.25/+0.55 канала на 2048/4096/8192), а после
                //    пересыпки он ещё и шириной mul каналов; окно ±(mul + 1)
                //    ниже видит лишь верхушку пика и этого не исправляло.
                //    Условие максимума — центр масс с весами ядра
                //    (3 − z²)·e^(−z²/2) в окне от ПШПВ, поэтому галка «центроида
                //    по центру масс» значит то же, что и раньше; выключенная —
                //    прежний argmax ниже, побитово. Не вышло (нет калибровки
                //    ПШПВ, отклик не положителен, максимум дальше
                //    mul + ПШПВ/2) — прежний путь.
                int concatR = Math.Max(1, config.Ch_Concat);
                int mulR = energySpectrum.NumberOfChannels / concatR;
                double binWidth = mulR > 1 ? mulR : 1.0;
                if (kernel.try_refine_center(refineEdges, refineCounts, centroid, binWidth, out double refinedEdge))
                {
                    // Координаты рёбер → номер канала: центр канала i — ребро i + 0.5.
                    centroid = refinedEdge - 0.5;
                    refined = true;
                }
            }

            if (!refined)
            {
                int concat = Math.Max(1, config.Ch_Concat);
                // Keep the window at least [c-2, c+2]: for spectra shorter than Ch_Concat
                // the integer division gave mul = 0, the window collapsed to [c-1, c+1]
                // and FindCentroid returned only a BOUNDARY - every peak systematically
                // shifted by +-1 channel on 256/512/1000-channel spectra.
                int mul = Math.Max(1, energySpectrum.NumberOfChannels / concat);
                // ⛔ (`AMBER201` Р2, решение Amber 05.10.2026 «Округление и SMA,
                //    Channel целый») ОКНО — СИММЕТРИЧНО ВОКРУГ БИНА ФИНДЕРА, без
                //    округления. Финдер отдаёт ЦЕНТР своего бина в координатах
                //    РЁБЕР (`FWHMPeakDetector.Spectrum`: ребро канала i — i,
                //    центр — i + 0.5; после `combine_bins(mul)` бин k покрывает
                //    каналы [mul·k, mul·k + mul) и его центр — mul·k + mul/2), а
                //    уточнение считает в номерах каналов, где центр того же бина —
                //    centroid − 0.5. Здесь стояло `Convert.ToInt32` трёх
                //    полуцелых чисел — банковское округление к ЧЁТНОМУ: у бина с
                //    нечётным номером окно [i − 1, i + 3] вместо [i − 2, i + 2],
                //    у пересыпанных (mul чётный) — на полканала правее центра бина;
                //    центр масс ядра, обрезанного краем окна, тянулся вправо
                //    (+0.16 канала в среднем у сцинтиллятора на 1024 каналах,
                //    +0.37 на 8192, замер полосы fix201pk).
                //    `MidpointRounding.AwayFromZero` не годится: он сдвигает
                //    ВСЕ окна на канал вправо, то есть меняет случайную
                //    несимметрию на систематическую. Окно — каналы, целиком
                //    лежащие в [центр − (mul + 1), центр + (mul + 1)]: у целого
                //    центра это прежние ±(mul + 1), у полуцелого — 2(mul + 1)
                //    каналов поровну с обеих сторон.
                double binCenter = centroid - 0.5;
                int half = mul + 1;
                centroid = sa.FindCentroid(
                    energySpectrum,
                    (int)Math.Floor(centroid),
                    (int)Math.Ceiling(binCenter - half),
                    (int)Math.Floor(binCenter + half),
                    config.UseCenterOfMassCentroid);
            }

            return Math.Max(0.0, Math.Min(energySpectrum.NumberOfChannels - 1, centroid));
        }

        static Peak CreatePeak(EnergySpectrum energySpectrum, double channel, double snr, double fwhm, double fwhmDelta)
        {
            Peak peak = new Peak();
            peak.Channel = Convert.ToInt32(Math.Round(channel));
            peak.Centroid = channel;
            // AMBER111: энергия берётся от дробного центроида, а номер
            // канала остаётся целым индексом массива для вызывающих.
            peak.Energy = energySpectrum.EnergyCalibration.ChannelToEnergy(channel);
            peak.SNR = snr;
            peak.FWHM = fwhm;
            peak.FWHM_DELTA = fwhmDelta;
            return peak;
        }

        /// <summary>
        /// (`S134`) Ниже этого выхода на распад родителя линия ПОДПИСЫВАТЬ ПИК
        /// НЕ МОЖЕТ — в процентах.
        ///
        /// ⛔ Это НЕ то же число, что порог активности
        /// (<c>EnergySpectrumView.MinimumActivityYieldPercent</c> = 1 %), и
        /// одним их делать нельзя. Порог активности отвечает на вопрос «можно
        /// ли по этой подписи считать беккерели», а здесь — «может ли эта линия
        /// вообще быть этим пиком». Цена измерена по корпусу (129 спектров,
        /// поставочная <c>BecquerelMonitor\config\NuclideDefinition.xml</c>,
        /// 1432 подписи): порог 1 % снимает 63 подписи, из них 19 у нуклидов,
        /// которые в пробе ЕСТЬ (`Ac-228` 726.863 в ториевых, `Pa-234m` 1001.0
        /// и 766.0 в урановых, `Th-234` 112.81), — то есть режет вместе с ложью
        /// законные метки.
        ///
        /// ⚠ ЧИСЛО НЕ ПОДОГНАНО, и это проверено разверткой: ответ по корпусу
        /// ОДИН И ТОТ ЖЕ для любого порога от 0.002 % до 0.21 % — снимаются
        /// ровно 24 подписи, все до одной ложные (`Pu-238` 152.0 при выходе
        /// 0.0009 % — 19 штук, `Pu-239` 375.0 при 0.0016 % — 5), и ни одной
        /// истинной или фоновой. В библиотеке между 0.0016 % и 0.21 % пусто на
        /// два порядка, поэтому 0.1 % стоит в середине пустой полосы, а не на
        /// её краю.
        ///
        /// ⛔ Выход, РАВНЫЙ нулю, значит «не проставлен», а не «нулевой», и
        /// порогом не судится: так стоят приборные образы (`Annihilation`,
        /// `Tl-208 SE`, характеристический рентген) и часть линий поставочной
        /// библиотеки. Судить их этим порогом значило бы снять 67 подписей
        /// корпуса за отсутствие поля, которого у них не бывает.
        /// </summary>
        public const double MinimumLabelYieldPercent = 0.1;

        /// <summary>
        /// (`S134`, `S64`) На сколько ПШПВ НАЙДЕННОГО ПИКА линия может отстоять
        /// от него и всё ещё считаться им.
        ///
        /// ⛔ Допуск поиска <c>tol</c> задан В ПРОЦЕНТАХ ОТ ЭНЕРГИИ, и у
        /// корпусных приборов он 10 % — то есть ±146 кэВ на калии и ±15 кэВ на
        /// 152 кэВ. Разрешение прибора с этим не связано никак: линия, отстоящая
        /// от пика на 10.7 кэВ при ПШПВ 6.1 кэВ, лежит ЗА пиком целиком, и
        /// назвать её этим пиком нельзя ни при каком допуске. Отсюда второе
        /// окно — по РАЗРЕШЕНИЮ; действуют оба, проходит линия только сквозь
        /// оба.
        ///
        /// ⚠ Число выбрано по цене истинных подписей, а не по красоте. Развёртка
        /// по корпусу — сколько подписей вышло бы за окно (всего 575 истинных,
        /// 448 фоновых, 237 ложных, 172 приборных):
        ///
        /// <code>
        ///   окно      истинных   фоновых    ложных   приборных
        ///   0.50 ПШПВ    17        101        44        11
        ///   0.75 ПШПВ    10         70        30        10
        ///   1.00 ПШПВ     6         52        28         8
        ///   1.25 ПШПВ     3         35        22         8
        ///   1.50 ПШПВ     3         30        20         8
        ///   2.00 ПШПВ     3         22        17         8
        ///   3.00 ПШПВ     3         18        14         6
        /// </code>
        ///
        /// Колено ровно на 1.25: ниже цена истинных подписей растёт вдвое,
        /// выше — не падает вовсе, а ложных снимается меньше. Взято 1.5 —
        /// то же колено круглым числом.
        ///
        /// ⚠ ТРИ ИСТИННЫЕ ПОДПИСИ ЭТО ВСЁ-ТАКИ СНИМАЕТ, и все три германиевые
        /// (германий вне работы по решению Amber). Две из них стоят НЕ НА СВОЕЙ
        /// ЛИНИИ и снимаются по делу: `HPGE_Uranium` пик 1737.9 при ПШПВ
        /// 2.2 кэВ подписан `Bi-214` 1764.0 (11.9 ПШПВ), пик 49.46 при ПШПВ
        /// 0.65 — `Pb-210` 46.539 (4.5 ПШПВ). Третья — цена ОКРУГЛЁННОЙ энергии
        /// в поставочной библиотеке: `HPGeGMX_Eu152` пик 121.78 это линия
        /// европия 121.78, записанная в библиотеке как «125» (3.5 ПШПВ).
        /// </summary>
        public const double MaximumLabelMissInFwhm = 1.5;

        /// <summary>
        /// Кто подписывает пик.
        ///
        /// ⛔ БЛИЖАЙШАЯ ЛИНИЯ — НЕ ОТВЕТ (`S134`, 05.09.2026). Подпись это
        /// утверждение о составе пробы: её читают с графика и из списка пиков,
        /// и по ней же покупается число беккерелей (`S96`). До этой правки
        /// отбор был один — относительный промах меньше допуска, — и линия
        /// `Pu-238` 152.0 кэВ с выходом 0.0009 % на распад собирала 19 пиков в
        /// спектрах бария, церия, европия, радия, лютеция и смеси, где
        /// плутония нет вовсе; отказ активности по выходу (`S99`) убирал у них
        /// ЧИСЛО, а метку «плутоний» оставлял.
        ///
        /// Добавлены два независимых окна, и оба проверяются ДО сравнения
        /// промахов: <see cref="MinimumLabelYieldPercent"/> (линия обязана быть
        /// достаточно вероятной, чтобы дать пик) и
        /// <see cref="MaximumLabelMissInFwhm"/> (линия обязана лежать ВНУТРИ
        /// пика по разрешению прибора, а не внутри процентного допуска).
        ///
        /// ⚠ ЧЕГО ЭТО НЕ ЛЕЧИТ И НЕ ПРИТВОРЯЕТСЯ, ЧТО ЛЕЧИТ: подпись линией
        /// ЧУЖОГО родителя, неотличимой по положению (`S64`) — `Xray-W` 59.318
        /// вместо `Am-241` 59.541, `Ac-228` 1459.14 вместо `K-40` 1460.82, —
        /// и подпись законной линии в чужой сцене (`Pa-234m` 1001.0 на
        /// сумме двух аннигиляционных 1022 кэВ в спектрах Na-22: промах
        /// 0.03–0.36 ПШПВ, выход 0.842 %). Ни окно по промаху, ни окно по
        /// выходу их не берут по построению — различает такие пары только
        /// СОСТАВ ОСТАЛЬНОГО спектра, а он сюда не приходит.
        /// </summary>
        // ⛔ `A211`, 05.09.2026: здесь стояла ЧАСТНАЯ КОПИЯ пересчёта ПШПВ в кэВ.
        //    Она снята, и расчёт живёт ОДИН — <c>Peak.FwhmKev(EnergyCalibration)</c>,
        //    рядом с самим полем: единица названа в имени, а два одинаковых
        //    выражения в разных файлах — это два места, где их можно развести.

        NuclideDefinition MatchNuclide(Peak peak, double tol, NuclideSet nuclideSet, double fwhmKev)
        {
            List<NuclideDefinition> candidates = MatchNuclides(peak, tol, nuclideSet, fwhmKev);
            return candidates.Count == 0 ? null : candidates[0];
        }

        /// <summary>
        /// (`S64`, решение Amber 05.09.2026) НАСКОЛЬКО промах соперника может
        /// быть хуже промаха победителя, чтобы спор считался НЕРЕШЁННЫМ, — в
        /// ПШПВ пика.
        ///
        /// ⛔ Мерка здесь — РАЗНИЦА ПРОМАХОВ, а не промах от пика, и это не
        /// украшение. Вопрос списка не «кто рядом с пиком» (рядом при ПШПВ в
        /// десятки кэВ пол-библиотеки), а «решает ли положение спор» — то
        /// самое, о чём `S64`: «решают десятые доли кэВ там, где ПШПВ прибора
        /// десятки». Обе мерки развёрнуты по корпусу на одном и том же плече
        /// (129 спектров, 1338 подписей; «спасено» — ложная подпись получила
        /// рядом ВЕРНОЕ имя, «засорено» — истинная получила рядом ложное):
        ///
        /// <code>
        ///   разница промахов        промах от пика
        ///   окно спасено засорено   окно спасено засорено
        ///   0.02     5       3
        ///   0.05    11      15
        ///   0.10    19      35      0.30    29      132
        ///   0.15    25      81      0.50    38      194
        ///   0.30    38     167      0.75    44      249
        ///   0.50    43     209      1.00    45      279
        ///   1.50    49     314      1.50    49      314
        /// </code>
        ///
        /// Разница промахов дешевле при любой одинаковой пользе: 38 спасённых
        /// стоят 167 засорённых против 194, 44–45 — 209 против 249–279.
        ///
        /// ⚠ ЧИСЛО ВЗЯТО ПО КОЛЕНУ ПРИРОСТНОЙ ОТДАЧИ, а не по лучшей точке: на
        /// каждый шаг окна 0.02→0.05→0.10 прирост спасённых к приросту
        /// засорённых 0.50, 0.40 — и на шаге 0.10→0.15 он падает втрое, до
        /// 0.13, дальше не поднимаясь (0.18, 0.14, 0.12). Взято 0.10.
        /// </summary>
        public const double CandidateHandicapInFwhm = 0.10;

        /// <summary>
        /// Сколько имён держит подпись, победителя считая. Предел нужен ЭКРАНУ:
        /// флажок над пиком и колонка списка читаются человеком, а библиотека
        /// у него может быть какой угодно.
        ///
        /// ⚠ На корпусе с поставочной библиотекой предел НЕ СРАБАТЫВАЕТ НИ
        /// РАЗУ: при выбранном окне (<see cref="CandidateHandicapInFwhm"/>)
        /// самый длинный список корпуса и так ровно 3 имени. То есть число
        /// ничего не режет из измеренного и стоит здесь как ограда, а не как
        /// настройка.
        /// </summary>
        public const int MaximumLabelCandidates = 3;

        /// <summary>
        /// Кто МОГ БЫ подписать этот пик — победитель первым, за ним соперники,
        /// спор с которыми не решается положением.
        ///
        /// ⛔ ПОБЕДИТЕЛЬ ОТБИРАЕТСЯ ТЕМ ЖЕ ПРАВИЛОМ, ЧТО И ДО СПИСКА, вплоть до
        /// порядка обхода библиотеки: строгое сравнение относительного промаха
        /// оставляет при равенстве ПЕРВОГО встреченного. Иначе список стоил бы
        /// не только новых имён на экране, но и молчаливой смены подписи —
        /// а вместе с ней активности (`S96`) и состава разбора.
        ///
        /// Соперники судятся АБСОЛЮТНЫМ промахом (в кэВ), потому что мерка
        /// спора — разрешение прибора; победитель — ОТНОСИТЕЛЬНЫМ, потому что
        /// таков допуск поиска. Мерки разные нарочно, и обе на своём месте.
        ///
        /// ⚠ Список — по ИМЕНАМ, а не по линиям: две линии одного нуклида
        /// внутри пика (`U-235` 145.0 и 185.715 у широкого сцинтиллятора) —
        /// это одно имя, а не два, и повторять его человеку незачем.
        /// </summary>
        List<NuclideDefinition> MatchNuclides(Peak peak, double tol, NuclideSet nuclideSet, double fwhmKev)
        {
            var accepted = new List<NuclideDefinition>();
            NuclideDefinition bestNuclide = null;
            double minDelta = Double.MaxValue;

            // Окно по разрешению. Ширина приходит уже В КЭВ (см. вызов); ноль
            // значит «ПШПВ не измерена» — тогда второго окна просто нет, и
            // отбор остаётся прежним.
            double window = fwhmKev > 0.0 && !Double.IsNaN(fwhmKev)
                ? MaximumLabelMissInFwhm * fwhmKev
                : Double.PositiveInfinity;

            foreach (NuclideDefinition nuclideDefinition in this.nuclideDefinitions)
            {
                if (!nuclideDefinition.Visible || nuclideDefinition.Energy == 0.0) continue;
                if (nuclideSet != null && nuclideDefinition.Sets?.Contains(nuclideSet.Id) != true) continue;

                // Выход = 0 значит «не проставлен» (см. MinimumLabelYieldPercent).
                if (nuclideDefinition.Intencity > 0.0
                    && nuclideDefinition.Intencity < MinimumLabelYieldPercent) continue;

                double miss = Math.Abs(peak.Energy - nuclideDefinition.Energy);
                if (miss > window) continue;

                double delta = miss / nuclideDefinition.Energy;
                if (delta >= tol / 100.0) continue;

                accepted.Add(nuclideDefinition);
                if (delta < minDelta)
                {
                    bestNuclide = nuclideDefinition;
                    minDelta = delta;
                }
            }

            var result = new List<NuclideDefinition>();
            if (bestNuclide == null)
            {
                return result;
            }
            result.Add(bestNuclide);

            // Соперник ищется только там, где есть чем мерить спор: без ПШПВ
            // «неразличимость» превращается в «что угодно рядом».
            if (!(fwhmKev > 0.0) || Double.IsNaN(fwhmKev))
            {
                return result;
            }

            double bestMiss = Math.Abs(peak.Energy - bestNuclide.Energy);
            double handicap = CandidateHandicapInFwhm * fwhmKev;

            // Сортировка вставками по абсолютному промаху: список короткий
            // (единицы записей), а порядок обхода библиотеки при равных
            // промахах обязан сохраниться — как и у победителя.
            var rivals = new List<NuclideDefinition>();
            foreach (NuclideDefinition candidate in accepted)
            {
                if (candidate == bestNuclide) continue;
                double miss = Math.Abs(peak.Energy - candidate.Energy);
                if (Math.Abs(miss - bestMiss) > handicap) continue;
                int at = rivals.Count;
                while (at > 0 && Math.Abs(peak.Energy - rivals[at - 1].Energy) > miss) at--;
                rivals.Insert(at, candidate);
            }

            foreach (NuclideDefinition rival in rivals)
            {
                if (result.Count >= MaximumLabelCandidates) break;
                bool seen = false;
                foreach (NuclideDefinition already in result)
                {
                    if (string.Equals(already.Name, rival.Name, StringComparison.Ordinal))
                    {
                        seen = true;
                        break;
                    }
                }
                if (!seen) result.Add(rival);
            }

            return result;
        }

        /// <summary>
        /// (`S64`) НАДПИСЬ ПИКА — то, что человек читает с графика и из списка
        /// пиков: имена кандидатов через разделитель.
        ///
        /// ⛔ Разделитель живёт в `Properties/Resources.resx` (+ `.ru.resx`), а
        /// не здесь: своих имён и своей пунктуации у кода нет, а надпись читает
        /// человек — значит, она переводится (то же правило, что у
        /// <see cref="AnnihilationSumName"/>, `A229`).
        ///
        /// ⚠ Пустой ресурс (недоперевод) даёт ОДНО имя победителя, а не склейку
        /// без разделителя: одно верное имя лучше двух слипшихся.
        ///
        /// ⛔ Лексема нуклида читается как всё до первого пробела
        /// (<c>NuclideDefinition.NuclideNameOf</c>), и разделитель её не
        /// ломает по построению: первым в строке стоит имя ПОБЕДИТЕЛЯ целиком.
        /// Но и это здесь ни при чём — строка собирается ТОЛЬКО для показа, а
        /// разбор состава читает <c>Peak.Nuclide</c>, то есть саму запись.
        ///
        /// Это надпись ФЛАЖКА на графике — одной строкой, разделитель из
        /// ресурса. Список пиков берёт перегрузку с разделителем-переводом
        /// строки (`AMBER26`).
        /// </summary>
        public static string PeakLabel(Peak peak)
        {
            if (peak == null || peak.Nuclide == null)
            {
                return null;
            }
            if (peak.NuclideCandidates.Count <= 1)
            {
                return peak.Nuclide.Name;
            }
            return PeakLabel(peak, Resources.ResourceManager.GetString(
                "PeakLabelCandidateSeparator", LabelCulture()));
        }

        /// <summary>
        /// (`AMBER26`, задача Amber 14.09.2026) Та же надпись, но разделитель
        /// задаёт ВЫЗЫВАЮЩИЙ: список пиков (<c>DCPeakDetectionView</c>) кладёт
        /// имена кандидатов с новой строки, потому что в узкой графе «Nuclide»
        /// второе и третье имя за « / » не видны вовсе. Перевод строки — не
        /// пунктуация и не переводится, поэтому ресурса у него нет; флажок на
        /// графике по-прежнему идёт через <see cref="PeakLabel(Peak)"/>.
        ///
        /// Пустой разделитель — одно имя победителя (то же правило, что и у
        /// пустого ресурса выше).
        /// </summary>
        public static string PeakLabel(Peak peak, string separator)
        {
            if (peak == null || peak.Nuclide == null)
            {
                return null;
            }
            IList<NuclideDefinition> candidates = peak.NuclideCandidates;
            if (candidates.Count <= 1 || string.IsNullOrEmpty(separator))
            {
                return peak.Nuclide.Name;
            }
            var text = new System.Text.StringBuilder(candidates[0].Name);
            for (int i = 1; i < candidates.Count; i++)
            {
                text.Append(separator).Append(candidates[i].Name);
            }
            return text.ToString();
        }

        FWHMPeakDetector.PeakFinder PeakFinder(EnergySpectrum energySpectrum, FWHMPeakDetectionMethodConfig peakConfig, FwhmCalibration fwhmCalibration, double[] extraVariance = null)
        {
            int min_range_ch, max_range_ch;
            SearchRangeChannels(energySpectrum, peakConfig, out min_range_ch, out max_range_ch);

            double fwhm_tol_min = ((double)peakConfig.Min_FWHM_Tol) / 100;
            double fwhm_tol_max = ((double)peakConfig.Max_FWHM_Tol) / 100;

            FWHMPeakDetector.Spectrum spec = new FWHMPeakDetector.Spectrum(energySpectrum);
            if (extraVariance != null && extraVariance.Length == spec.counts.Length)
            {
                spec.extra_variance = extraVariance;
            }
            int concat = Math.Max(1, peakConfig.Ch_Concat);
            int mul = energySpectrum.NumberOfChannels / concat;
            if (mul > 1)
            {
                spec.combine_bins(mul);
            }
            FWHMPeakDetector.PeakFilter kernel = new FWHMPeakDetector.PeakFilter(fwhmCalibration);
            FWHMPeakDetector.PeakFinder finder = new FWHMPeakDetector.PeakFinder(
                spec,
                kernel,
                fwhm_tol_min: fwhm_tol_min,
                fwhm_tol_max: fwhm_tol_max);
            finder.find_peaks(
                min_range_ch,
                max_range_ch,
                peakConfig.Min_SNR,
                peakConfig.Max_Items);
            return finder;
        }

        /// <summary>
        /// Поставочная библиотека — ЛЕНИВО и только когда явного списка не дали.
        ///
        /// ⛔ (`AMBER19`, задача Amber 12.09.2026) До 12.09.2026 менеджер стоял
        /// ИНИЦИАЛИЗАТОРОМ ПОЛЯ: каждый <c>new PeakDetector()</c> поднимал
        /// <c>NuclideDefinitionManager</c> и читал поставочный
        /// <c>config\NuclideDefinition.xml</c> — в том числе на корпусном пути,
        /// где список подаётся явно и содержимое файла не используется. Файл
        /// при этом был ОБЯЗАТЕЛЕН (без него безоконный запуск бросает,
        /// <c>S100</c>), и оснастка корпуса клала его в каталог прогона «как
        /// поставочный конфиг», а сторож без него отказывал, — то есть правило
        /// «корпус только по нуклидам из базы» держалось на комментарии
        /// «менеджер не поднимается», который был неверен.
        ///
        /// Поведение ПРИЛОЖЕНИЯ не меняется: единственный оконный вызов
        /// (<c>DCPeakDetectionView</c>) подаёт снимок списка явно, а менеджер к
        /// тому моменту давно поднят панелью. Ветвь ниже — для вызовов без
        /// списка (пробы, харнесс): там менеджер поднимается ровно тогда, когда
        /// он и правда нужен.
        ///
        /// ⚠ Сторож <c>tools/check_corpus_library.py</c> судит этот файл по
        /// ГЛУБИНЕ СКОБОК: <c>GetInstance</c> в теле класса (инициализатор
        /// поля) или в конструкторе — отказ; внутри метода — допустимо.
        /// </summary>
        List<NuclideDefinition> SuppliedDefinitions()
        {
            if (this.nuclideManager == null)
            {
                this.nuclideManager = NuclideDefinitionManager.GetInstance();
            }
            return this.nuclideManager.NuclideDefinitions;
        }

        NuclideDefinitionManager nuclideManager;

        // Снимок NuclideDefinitions на время одного прогона DetectPeak.
        List<NuclideDefinition> nuclideDefinitions;
    }
}
