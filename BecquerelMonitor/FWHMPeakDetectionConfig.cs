using System;
using System.Xml.Serialization;

namespace BecquerelMonitor
{
    public class FWHMPeakDetectionMethodConfig : PeakDetectionMethodConfig
    {
        
        public double Min_SNR
        {
            get
            {
                return this.min_snr;
            }
            set
            {
                this.min_snr = value;
            }
        }

        public double FWHM_AT_0
        {
            get
            {
                return this.fwhm_at_0;
            }
            set
            {
                this.fwhm_at_0 = value;
            }
        }

        public double Ch_Fwhm
        {
            get
            {
                return this.ch_fwhm;
            }
            set
            {
                this.ch_fwhm = value;
            }
        }

        public double Width_Fwhm
        {
            get
            {
                return this.width_fwhm;
            }
            set
            {
                this.width_fwhm = value;
            }
        }

        public int Max_Items
        {
            get
            {
                return this.max_items;
            }
            set
            {
                this.max_items = value;
            }
        }

        public double Tolerance
        {
            get
            {
                return this.tolerance;
            }
            set
            {
                this.tolerance = value;
            }
        }

        public double Min_Range
        {
            get
            {
                return this.min_range_en;
            }
            set
            {
                this.min_range_en = value;
            }
        }

        public double Max_Range
        {
            get
            {
                return this.max_range_en;
            }
            set
            {
                this.max_range_en = value;
            }
        }

        public decimal Min_FWHM_Tol
        {
            get
            {
                return this.min_fwhm_tol;
            }
            set
            {
                this.min_fwhm_tol = value;
            }
        }

        public decimal Max_FWHM_Tol
        {
            get
            {
                return this.max_fwhm_tol;
            }
            set
            {
                this.max_fwhm_tol = value;
            }
        }

        public bool Enabled
        {
            get
            {
                return this.enabled;
            }
            set
            {
                this.enabled = value;
            }
        }

        public int Ch_Concat
        {
            get
            {
                return this.ch_concat;
            }
            set
            {
                this.ch_concat = value;
            }
        }

        // Максимальный коэффициент расширения окна оценки континуума (SNIP)
        // относительно модельного FWHM в сторону измеренной ширины пика, если
        // реальный пик оказывается шире модели. См. SpectrumAriphmetics.BuildSnipRadius.
        public double PeakWidthWidenFactor
        {
            get
            {
                return this.peak_width_widen_factor;
            }
            set
            {
                this.peak_width_widen_factor = value;
            }
        }

        // Метод уточнения центроида пика: true — центр масс по ядру пика
        // (устойчив к шуму/плоским вершинам), false — сырой argmax (максимальный бин).
        // См. SpectrumAriphmetics.FindCentroid.
        public bool UseCenterOfMassCentroid
        {
            get
            {
                return this.use_center_of_mass_centroid;
            }
            set
            {
                this.use_center_of_mass_centroid = value;
            }
        }

        /// <summary>
        /// Состав библиотеки полноспектрального разбора выводится ИЗ ПОИСКА
        /// ПИКОВ по цепочке родителя, а не берётся подписями пиков как есть
        /// (`S57`, правило Amber 17.08.2026).
        ///
        /// Настройка живёт здесь, а не рядом с разбором, по двум причинам.
        /// Во-первых, она про то, ЧТО ДЕЛАТЬ С РЕЗУЛЬТАТОМ ПОИСКА ПИКОВ, и
        /// галка стоит в его же панели. Во-вторых, эти настройки уже устроены
        /// как надо: у прибора умолчание, у спектра своя копия
        /// (<see cref="AdoptFrom"/>), и человек, включивший вывод для одного
        /// спектра, не включает его всем разом.
        ///
        /// ⛔ Умолчание — ВЫКЛЮЧЕНО: состав задают метки поиска пиков, каждая подпись своей
        /// строкой (<see cref="FullSpectrumAnalysis.FsaLibrary.BuildFromLabels"/>). С `AMBER306` образы
        /// в обоих положениях собираются из баз; ключ решает только, выводить ли родителя и ряд.
        /// </summary>
        public bool DbLookupsForFsa
        {
            get
            {
                return this.db_lookups_for_fsa;
            }
            set
            {
                this.db_lookups_for_fsa = value;
            }
        }

        /// <summary>
        /// РАВНОВЕСИЕ: ряд идёт в разбор одной колонкой с одной свободной
        /// амплитудой, относительные веса членов закреплены ветвлением
        /// (`S70`, решение Amber 18.08.2026). Живёт рядом с
        /// <see cref="DbLookupsForFsa"/> и по той же причине: обе — про то, что
        /// делать с результатом поиска пиков, и галки стоят в его панели.
        ///
        /// ⛔ Умолчание — ВКЛЮЧЕНО, в отличие от <see cref="DbLookupsForFsa"/>.
        /// Разница намеренная: та галка выключена ради совместимости с уже
        /// снятыми числами, а эта чинит названную и измеренную неправду — на
        /// `Th232_29.07.2022.xml` свободные амплитуды дали Ra-224 8.22 % против
        /// положенных равновесию ≈0.9 %, потому что его единственная гамма
        /// 240.986 кэВ стоит в 2.4 кэВ от 238.632 кэВ Pb-212, вдесятеро более
        /// сильной, и при ПШПВ прибора в 52 канала обе линии — один бугор.
        ///
        /// Выключенная возвращает прежнее поведение: у каждого члена ряда своя
        /// свободная амплитуда, «разрез цепочки получается сам», — им и видно
        /// НЕРАВНОВЕСИЕ (оборванный ряд уранового стекла, `S65`).
        /// </summary>
        public bool ChainEquilibrium
        {
            get
            {
                return this.chain_equilibrium;
            }
            set
            {
                this.chain_equilibrium = value;
            }
        }

        // ------------------------------------------------------------------
        // (`A145`, этап 1: `A168`/`A170`) ПЯТЬ ПОЛОЖИТЕЛЬНО НАЗВАННЫХ ФЛАЖКОВ
        // «дополнительных компонентов модели» полноспектрального разбора —
        // контракт настроек расчёта из `handover/a145-fsa-display-groups.md`
        // (принят Amber 05.09.2026). Живут здесь, рядом с
        // `DbLookupsForFsa`/`ChainEquilibrium`, и по той же причине: у прибора
        // умолчание, у спектра своя копия (`AdoptFrom`), и человек, выключивший
        // компонент для одного спектра, не выключает его всем разом.
        //
        // ⛔ Умолчание у всех пяти — ВКЛЮЧЕНО: так разбор считает ровно то же,
        // что считал до появления флажков (критерий приёмки 13 `A145`), и старые
        // файлы конфигурации, где элемента нет, получают то же значение поля.
        //
        // ⛔ Ни один из них НЕ равен внутреннему ключу анализатора один к
        // одному. Единственная точка, где пользовательское значение
        // превращается во внутренние ключи, — `FsaCalculationOptions.ApplyTo`
        // (`A170`): именно там «каскадное суммирование» пишет ОБЕ половины,
        // «обратное рассеяние» никогда не поднимает `BackscatterWithMatrix`,
        // а «вылеты и аннигиляция» не трогают защитный `EscapeGate` (`A168`).
        // Читать эти пять полей мимо `FsaCalculationOptions` нельзя.
        // ------------------------------------------------------------------

        /// <summary>
        /// Атомный рентген в библиотеке разбора: рентген пробы, кристалла и
        /// защиты и образ K-вылета кристалла (`FsaSampleSpec.AtomicXray`, а на
        /// пути по подписям пиков — рентген элементов, названных человеком).
        /// </summary>
        public bool AtomicXrayForFsa
        {
            get { return this.atomic_xray_for_fsa; }
            set { this.atomic_xray_for_fsa = value; }
        }

        /// <summary>
        /// Каскадное суммирование — ОБЕ физические половины разом: множитель
        /// на площадь пика и сумм-пики (`FsaAnalyzer.CascadeSumming` +
        /// `CascadeSumPeaks`). Вид штриховки подслоя
        /// (`SumLayerIncludesContinuum`) флажком не управляется — это
        /// внутреннее постоянное решение.
        /// </summary>
        public bool CascadeSummingForFsa
        {
            get { return this.cascade_summing_for_fsa; }
            set { this.cascade_summing_for_fsa = value; }
        }

        /// <summary>
        /// Отдельный приближённый образ обратного рассеяния — там, где матрицы
        /// отклика НЕТ. При матрице вклад рассеяния уже в ней, и флажок не
        /// обещает его снять: `BackscatterWithMatrix` остаётся `false` при
        /// любом положении (`A83`, `A170`).
        /// </summary>
        public bool BackscatterForFsa
        {
            get { return this.backscatter_for_fsa; }
            set { this.backscatter_for_fsa = value; }
        }

        /// <summary>
        /// Отдельные образы пиков вылета SE/DE и аннигиляции 511 кэВ
        /// (`A168`). Без матрицы флажок решает, есть ли они в библиотеке; с
        /// матрицей вылеты живут в её образе, и флажок управляет только
        /// отдельным `Ann-511` — защиту от двойного счёта (`EscapeGate`) он
        /// не трогает.
        /// </summary>
        public bool EscapeAndAnnihilationForFsa
        {
            get { return this.escape_and_annihilation_for_fsa; }
            set { this.escape_and_annihilation_for_fsa = value; }
        }

        /// <summary>Образ случайных наложений (pile-up), `FsaAnalyzer.PileUp`.</summary>
        public bool PileUpForFsa
        {
            get { return this.pile_up_for_fsa; }
            set { this.pile_up_for_fsa = value; }
        }

        [XmlElement(typeof(SimpleSqrtFwhmCalibration))]
        [XmlElement(typeof(SqrtFwhmCalibration))]
        [XmlElement(typeof(PowerFwhmCalibration))]
        [XmlElement(typeof(LsrmSqrtPolyFwhmCalibration))]
        public FwhmCalibration FwhmCalibration { get => fwhmCalibration; set => fwhmCalibration = value; }

        /// <summary>
        /// ⛔ ПРИЧИНА ОТКАЗА ЗДЕСЬ НЕДОСТИЖИМА, И ЭТО НЕ ДОГАДКА (`A240`,
        /// полоса F62, 06.09.2026). Умолчание строится по ТРЁМ ЧИСЛАМ этого же
        /// объекта, а в конструкторе они ещё ничьи — это начальные значения
        /// полей класса, постоянные: <c>fwhm_at_0 = 15</c>,
        /// <c>ch_fwhm = 3756</c>, <c>width_fwhm = 103</c>. Прямая через
        /// (0, 15) и (3756, 103) РАСТЁТ, значит
        /// <c>SimpleSqrtFwhmCalibration.CheckCalibration</c> её принимает
        /// всегда, и <c>refusal</c> здесь взяться неоткуда: чтобы он появился,
        /// пришлось бы править сам этот файл. Спрашивать причину, которой не
        /// бывает, значило бы завести признак без события — а не только без
        /// читателя. Мерит <c>FwhmReaderProbeF62</c>, плечо
        /// <c>--mode=unreachable</c>: свежая настройка обязана дать кривую, и
        /// та же настройка с испорченной шириной — отказ (положительный
        /// контроль, иначе первая половина ничего не значит).
        /// </summary>
        public FWHMPeakDetectionMethodConfig()
        {
            this.fwhmCalibration = FwhmCalibration.DefaultCalibration(this, new PolynomialEnergyCalibration());
        }

        /// <summary>
        /// ⛔ (`AMBER269`, 01.11.2026) ВСТРОЕННАЯ ЗАГЛУШКА КРИВОЙ FWHM — та, что
        /// ставит конструктор выше: умолчание по НАЧАЛЬНЫМ значениям полей
        /// (15 каналов у нуля, 103 на канале 3756) и шкале y = x, а не по числам
        /// прибора. Она переживает всё, что приходит после конструктора:
        /// заготовку, которая ставит три числа свойствами (прежде
        /// <c>RadiacodePresets</c>), и файл конфигурации прибора без элемента
        /// кривой (у <c>XmlSerializer</c> конструктор идёт первым, а элемента нет).
        /// Так прибор с числами 4/266/26 носил кривую 15/3756/103: «Применить» и
        /// новый спектр давали её, а открытие файла — кривую по трём числам.
        ///
        /// Сравнивается сама кривая — вид, опоры (канал и FWHM) и коэффициенты; энергии
        /// опор и форма пика — нет: энергии зависят от шкалы, которой кривую строили,
        /// а форму пика правят отдельно (окно прибора). Чтецы — <see cref="DeviceConfigInfo.ResolveBuiltInFwhm"/>
        /// (заглушка в конфигурации прибора) и, с 02.11.2026 (полоса a269fix6),
        /// <see cref="DocumentManager.ForgetFileStandInFwhm"/> — заглушка в ФАЙЛЕ СПЕКТРА: она тоже не
        /// своя кривая, а её отсутствие (съёмка RC-110 тория в Маринелли несла её — 79 кэВ на 662 кэВ
        /// против настоящих 53).
        /// </summary>
        internal static bool IsBuiltInStandIn(FwhmCalibration curve)
        {
            SimpleSqrtFwhmCalibration own = curve as SimpleSqrtFwhmCalibration;
            if (own == null || curve.GetType() != typeof(SimpleSqrtFwhmCalibration)
                || own.CalibrationPeaks == null || own.Coefficients == null)
            {
                return false;
            }
            FwhmCalibration builtIn = new FWHMPeakDetectionMethodConfig().FwhmCalibration;
            if (builtIn == null || own.CalibrationPeaks.Count != builtIn.CalibrationPeaks.Count
                || own.Coefficients.Length != builtIn.Coefficients.Length)
            {
                return false;
            }
            for (int i = 0; i < own.CalibrationPeaks.Count; i++)
            {
                CalibrationPeak a = own.CalibrationPeaks[i];
                CalibrationPeak b = builtIn.CalibrationPeaks[i];
                if (a == null || a.Channel != b.Channel || a.FWHM != b.FWHM)
                {
                    return false;
                }
            }
            for (int i = 0; i < own.Coefficients.Length; i++)
            {
                double x = own.Coefficients[i];
                double y = builtIn.Coefficients[i];
                if (!(Math.Abs(x - y) <= 1e-9 * Math.Max(Math.Abs(x), Math.Abs(y))))
                {
                    return false;
                }
            }
            return true;
        }

        public FWHMPeakDetectionMethodConfig(FWHMPeakDetectionMethodConfig config)
        {
            this.tolerance = config.tolerance;
            this.fwhm_at_0 = config.fwhm_at_0;
            this.ch_fwhm = config.ch_fwhm;
            this.width_fwhm = config.width_fwhm;
            this.min_snr = config.min_snr;
            this.max_items = config.max_items;
            this.min_range_en = config.min_range_en;
            this.max_range_en = config.max_range_en;
            this.min_fwhm_tol = config.min_fwhm_tol;
            this.max_fwhm_tol = config.max_fwhm_tol;
            this.ch_concat = config.ch_concat;
            this.peak_width_widen_factor = config.peak_width_widen_factor;
            this.use_center_of_mass_centroid = config.use_center_of_mass_centroid;
            this.db_lookups_for_fsa = config.db_lookups_for_fsa;
            this.chain_equilibrium = config.chain_equilibrium;
            this.atomic_xray_for_fsa = config.atomic_xray_for_fsa;
            this.cascade_summing_for_fsa = config.cascade_summing_for_fsa;
            this.backscatter_for_fsa = config.backscatter_for_fsa;
            this.escape_and_annihilation_for_fsa = config.escape_and_annihilation_for_fsa;
            this.pile_up_for_fsa = config.pile_up_for_fsa;
            if (config.fwhmCalibration != null)
            {
                this.fwhmCalibration = config.fwhmCalibration.Clone();
            }
            else
            {
                // ⛔ А ВОТ ЗДЕСЬ ОТКАЗ ДОСТИЖИМ — три числа уже переписаны из
                //    `config` строками выше, и они бывают любыми (конфигурация
                //    прибора правится файлом). Причина всё равно НЕ
                //    спрашивается, и это решение (`A240`, полоса F62,
                //    06.09.2026): это конструктор КОПИИ, человека в нём нет, а
                //    зовут его на каждом `Clone()` — из панели управления, из
                //    `CreateResultData`, из копии конфигурации прибора, из
                //    `AdoptFrom`. Голос отсюда был бы очередью одинаковых окон.
                //    ⚠ Причина не теряется: `DefaultCalibration` ничего не
                //    меняет и зависит только от этих трёх чисел и
                //    энергетической кривой, поэтому её спрашивает заново тот,
                //    у кого есть человек, — двери открытия и импорта
                //    (`DocumentManager.WhyNoFwhmCalibration`, ~~`A234`~~),
                //    панель управления при смене прибора и вкладка ПШПВ
                //    (`DCFwhmCalibrationView.ApplyFwhmRefusalHint`).
                //    ⛔ Кривая при отказе НЕ ВЫДУМЫВАЕТСЯ: null здесь —
                //    законное состояние (~~`A212`~~), а подставленная ширина
                //    дала бы числа, неотличимые от измеренных.
                this.fwhmCalibration = FwhmCalibration.DefaultCalibration(this, new PolynomialEnergyCalibration());
            }
        }

        public override PeakDetectionMethodConfig Clone()
        {
            return new FWHMPeakDetectionMethodConfig(this);
        }

        /// <summary>
        /// Настройки поиска пиков из конфигурации ПРИБОРА — в спектр, с
        /// сохранением того, что принадлежит спектру.
        ///
        /// У спектра эти настройки свои: в панели поиска пиков SNR и допуск
        /// правятся для одного спектра, а не для всех разом. Копия снималась
        /// один раз, при открытии документа (см. DocumentManager), и правка на
        /// вкладке Analysis до уже открытого спектра не доходила вовсе.
        ///
        /// Две вещи правка прибора не отменяет:
        ///
        /// * <see cref="FwhmCalibration"/> вместе с формой пика — она
        ///   подбирается ПО ЭТОМУ спектру своим редактором и лежит в его файле;
        ///   ровно так же её сохраняет <c>DocEnergySpectrum.CreateResultData</c>,
        ///   перекрывая ею калибровку из конфигурации прибора;
        /// * <see cref="Enabled"/> — это состояние кнопки показа пиков на панели
        ///   спектра, а не настройка прибора.
        /// </summary>
        public static FWHMPeakDetectionMethodConfig AdoptFrom(FWHMPeakDetectionMethodConfig device,
                                                              FWHMPeakDetectionMethodConfig spectrum)
        {
            if (device == null)
            {
                return spectrum;
            }

            FWHMPeakDetectionMethodConfig adopted = (FWHMPeakDetectionMethodConfig)device.Clone();
            if (spectrum == null)
            {
                return adopted;
            }

            if (spectrum.FwhmCalibration != null)
            {
                adopted.FwhmCalibration = spectrum.FwhmCalibration.Clone();
            }

            adopted.Enabled = spectrum.Enabled;
            return adopted;
        }

        double tolerance = 10.0;

        double fwhm_at_0 = 15.0;

        double ch_fwhm = 3756.0;

        double width_fwhm = 103;

        double min_snr = 10;

        int max_items = 40;

        double min_range_en = 30; //keV

        double max_range_en = 2800; //keV

        decimal min_fwhm_tol = 1;

        decimal max_fwhm_tol = 199;

        int ch_concat = 1024;

        double peak_width_widen_factor = 1.2;

        bool use_center_of_mass_centroid = true;

        bool db_lookups_for_fsa = false;

        // Умолчание ВКЛЮЧЕНО — см. ChainEquilibrium. Старые файлы конфигурации
        // элемента не несут, и им достаётся это же значение поля.
        bool chain_equilibrium = true;

        // (`A145`) Умолчания ВКЛЮЧЕНЫ — см. блок свойств выше: так сохраняется
        // сегодняшний расчёт, и старые файлы конфигурации без этих элементов
        // получают то же значение.
        bool atomic_xray_for_fsa = true;

        bool cascade_summing_for_fsa = true;

        bool backscatter_for_fsa = true;

        bool escape_and_annihilation_for_fsa = true;

        bool pile_up_for_fsa = true;

        bool enabled = true;

        FwhmCalibration fwhmCalibration = null;
    }
}
