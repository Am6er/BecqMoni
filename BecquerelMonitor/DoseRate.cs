using BecquerelMonitor.EfficiencyMaker;
using BecquerelMonitor.Properties;
using MathNet.Numerics;
using MathNet.Numerics.Interpolation;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace BecquerelMonitor
{
    // Token: 0x02000031 RID: 49
    public class DoseRate
    {
        // Token: 0x17000121 RID: 289
        // (get) Token: 0x060002AB RID: 683 RVA: 0x0000D1E4 File Offset: 0x0000B3E4
        // (set) Token: 0x060002AC RID: 684 RVA: 0x0000D1EC File Offset: 0x0000B3EC
        public double Rate
        {
            get
            {
                return this.rate;
            }
            set
            {
                this.rate = value;
            }
        }

        // Token: 0x17000122 RID: 290
        // (get) Token: 0x060002AD RID: 685 RVA: 0x0000D1F8 File Offset: 0x0000B3F8
        // (set) Token: 0x060002AE RID: 686 RVA: 0x0000D200 File Offset: 0x0000B400
        public double Error
        {
            get
            {
                return this.error;
            }
            set
            {
                this.error = value;
            }
        }

        public double Epsilon
        {
            get
            {
                if (this.rate == 0.0) return 0.0;
                return 100.0 * this.error / this.rate;
            }
        }

        /// <summary>
        /// Почему числа НЕТ. Пустая строка — число есть.
        ///
        /// ⚠ `C4(в)`. Прежде расчёт при негодном входе (спектр без калибровки,
        /// пустая шкала, нулевое время) возвращал ноль, и ноль уходил в строку
        /// состояния наравне с измеренным нулём: «0.000 ±0.000 (0.0%) мкЗв/ч».
        /// Отличить «фона нет» от «считать не по чему» было нельзя. Теперь
        /// причина едет вместе со значением и вытесняет его в `ToString`.
        /// </summary>
        public string Refusal
        {
            get { return this.refusal ?? ""; }
            set { this.refusal = value; }
        }

        /// <summary>
        /// Доля ОТСЧЁТОВ спектра, попавшая в откалиброванные диапазоны, 0..1;
        /// отрицательное — не считалась.
        ///
        /// ⚠ `C4(в)`. Точки калибровки покрывают не всю шкалу прибора: у
        /// поставочных конфигураций они кончаются на 40 и 3000 кэВ, и всё, что
        /// вне, в дозу не входило МОЛЧА. У америциевого спектра ASN16 это
        /// 12.9 % отсчётов снизу. Само по себе неполное покрытие — не ошибка
        /// (ниже 10 кэВ вклада в H*(10) и правда почти нет), но человек обязан
        /// видеть, что показание неполное.
        /// </summary>
        public double Coverage
        {
            get { return this.coverage; }
            set { this.coverage = value; }
        }

        /// <summary>
        /// Число посчитано по ПИКОВОЙ эффективности, а не по полной —
        /// решение (3) Amber 11.09.2026 (`AMBER18`), дословно: «По пиковой с
        /// пометкой». Пометка — знак «≈» перед числом в строке состояния.
        ///
        /// Почему это «≈», а не число: все отсчёты диапазона делятся на
        /// эффективность ПИКА ПОЛНОГО ПОГЛОЩЕНИЯ, а в диапазон попадает и
        /// комптоновский континуум чужих линий; отношение пик/полное
        /// энергозависимо, и одним множителем это не выправляется (дефект (1)
        /// `AMBER13`). Полная эффективность — сумма строки матрицы отклика — у
        /// кривой без матрицы взяться неоткуда, и человек с одной кривой ЛСРМ
        /// без дозы не остаётся.
        /// </summary>
        public bool Approximate
        {
            get { return this.approximate; }
            set { this.approximate = value; }
        }

        /// <summary>
        /// Разбивка по диапазонам сетки — то, из чего сложилось число.
        /// Пусто у отказа. Нужна пробе и журналу: «сколько дал каждый
        /// диапазон» иначе не посмотреть.
        /// </summary>
        public List<DoseRateRange> Ranges
        {
            get { return this.ranges; }
        }

        public override string ToString()
        {
            if (!string.IsNullOrEmpty(this.refusal))
            {
                return this.refusal;
            }

            // ⚠ `A12`. Единица идёт в СТРОКУ СОСТОЯНИЯ главного окна
            // рядом с переведённой подписью `Resources.DoseRate`
            // («Мощность дозы:»), поэтому её место — тоже в ресурсах.
            string uom = Resources.UnitMicroSievertPerHour;
            double rate = this.Rate;
            double error = this.Error;
            double epsilon = this.Epsilon;
            if (rate > 1000000.0)
            {
                uom = Resources.UnitSievertPerHour;
                rate /= 1000000.0;
                error /= 1000000.0;
            }
            else if (rate > 1000.0)
            {
                uom = Resources.UnitMilliSievertPerHour;
                rate /= 1000.0;
                error /= 1000.0;
            }
            string rate_str;
            if (rate < 10.0)
            {
                rate_str = rate.ToString("f3", CultureInfo.InvariantCulture);
            }
            else if (rate < 100.0)
            {
                rate_str = rate.ToString("f2", CultureInfo.InvariantCulture);
            }
            else
            {
                rate_str = rate.ToString("f1", CultureInfo.InvariantCulture);
            }
            // (`AMBER242`, 20.10.2026) Погрешность и её доля — не меньше ДВУХ ЗНАЧАЩИХ ЦИФР.
            // Прежде число знаков шло только от величины (до 10 — три знака, процент — один),
            // и у фона в строке состояния стояло «0.619 ±0.000 (0.0%)»: погрешность была, а
            // печаталась нулём. Теперь прежние знаки — нижняя граница, и знаков добавляется
            // ровно столько, чтобы стали видны две значащие цифры: «±0.00021 (0.034%)».
            // Погрешность от 0.01 и доля от 1 % печатаются побайтно как прежде.
            int errorDecimals = error < 10.0 ? 3 : error < 100.0 ? 2 : 1;
            string error_str = error.ToString("f" + SignificantDecimals(error, errorDecimals, 6), CultureInfo.InvariantCulture);
            string epsilon_str = epsilon.ToString("f" + SignificantDecimals(epsilon, 1, 3), CultureInfo.InvariantCulture);

            string text = String.Format(CultureInfo.InvariantCulture, "{0} ±{1} ({2}%) {3}", rate_str, error_str, epsilon_str, uom);

            // Пометка «по пиковой» — знаком ПЕРЕД числом, чтобы её нельзя было
            // не заметить: число со знаком «≈» и число без него — разные величины.
            if (this.approximate)
            {
                text = ApproximateMark + " " + text;
            }

            // (`AMBER216`, решение Amber 07.10.2026, дословно: «Только значение
            // мощности дозы с погрешностью, без всяких текстов.») Приписки о
            // покрытии (`C4(в)`) и о сцене с источником (`AMBER102`) со строки
            // сняты; оговорки живут в подсказке строки состояния (`MainForm`).
            return text;
        }

        /// <summary>
        /// (`AMBER242`) Число знаков после точки, при котором у положительного
        /// <paramref name="value"/> видны две значащие цифры, — но не меньше
        /// <paramref name="min"/> (прежнего числа знаков) и не больше <paramref name="max"/>.
        /// Ноль, NaN и бесконечность получают <paramref name="min"/>: значащих цифр у них нет.
        /// </summary>
        public static int SignificantDecimals(double value, int min, int max)
        {
            if (!(value > 0.0) || double.IsInfinity(value))
            {
                return min;
            }
            int need = 1 - (int)Math.Floor(Math.Log10(value));
            return Math.Max(min, Math.Min(max, need));
        }

        /// <summary>
        /// (`AMBER102`, П165 28.09.2026) Число посчитано по кривой СЦЕНЫ С
        /// ИСТОЧНИКОМ (точка, сосуд, маринелли, кювета), а не сцены поля `ISO`.
        /// Эффективная площадь такой кривой `ε/G` описывает кванты, идущие от
        /// источника сцены; изотропное поле — фон — кристалл видит всеми
        /// гранями, и его поток по ней выходит неверным. Замер П165
        /// (`DoseShieldProbe` §2): Gamma-1S 63×63, точка 5 см против ISO той же
        /// геометрии — `A_пт/A_iso` 1.10 на 662 кэВ … 2.45 на 20 кэВ, фон двух
        /// настоящих спектров −10.5 % и −9.5 %; у бруска ASN16 торцом (точка
        /// 10 см) знак обратный — на 75…250 кэВ поток сбоку завышается ×2.5.
        /// Решение — не пересчёт, а подсказка у строки состояния: человек видит,
        /// что фон так не меряется (приписка к самой строке снята `AMBER216`).
        /// </summary>
        public bool SourceScene
        {
            get { return this.sourceScene; }
            set { this.sourceScene = value; }
        }

        /// <summary>
        /// (`AMBER117`, П165) Ослабление нерассеянного потока в самой пробе,
        /// среднее по дозе диапазонов (<see cref="DoseRateSampleTransmission"/>);
        /// NaN — не считалось (точка, поле `ISO`, отказ раньше).
        /// </summary>
        public double SampleTransmission
        {
            get { return this.sampleTransmission; }
            set { this.sampleTransmission = value; }
        }

        /// <summary>Знак «по пиковой с пометкой» (решение (3) `AMBER18`).</summary>
        public const string ApproximateMark = "≈";

        // Token: 0x040000F4 RID: 244
        double rate = 0.0;

        // Token: 0x040000F5 RID: 245
        double error = 0.0;

        string refusal;

        double coverage = -1.0;

        bool approximate;

        bool sourceScene;

        double sampleTransmission = double.NaN;

        readonly List<DoseRateRange> ranges = new List<DoseRateRange>();
    }

    /// <summary>
    /// Один диапазон сетки мощности дозы: что в нём насчитано и во что это
    /// превратилось. Все величины названы своей единицей — здесь нет
    /// «множителя с точностью до общего», эталон снят (`AMBER18`).
    /// </summary>
    public sealed class DoseRateRange
    {
        /// <summary>Границы диапазона, кэВ; счёт полуоткрытый, [низ, верх).</summary>
        public double LowKev;

        public double HighKev;

        /// <summary>Середина диапазона, кэВ: по ней судится пол эффективности.</summary>
        public double CenterKev;

        /// <summary>
        /// Энергия, которой представлен диапазон, кэВ (`AMBER77`, П145): по
        /// центру тяжести приписанных ему отсчётов (см.
        /// <c>DoseRateManager.Calculate</c>); на ней берутся
        /// <see cref="Efficiency"/>, <see cref="OwnEfficiency"/> и
        /// <see cref="DoseRatePerFluenceRate"/>. У пустого и пропущенного
        /// диапазона — середина.
        /// </summary>
        public double RepresentativeKev;

        /// <summary>Отсчётов в диапазоне без каналов переполнения — как есть.</summary>
        public double Counts;

        /// <summary>
        /// Сколько из них объяснено откликом линий ПРОЧИХ диапазонов (только с
        /// матрицей; у пиковой кривой — 0): континуумом линий выше и — со
        /// строкой в разрешении прибора (`S185`, П153) — хвостами пиков
        /// соседей, в том числе нижних.
        /// </summary>
        public double Explained;

        /// <summary>
        /// Отсчёты, приписанные квантам ЭТОГО диапазона: `Counts − Explained`,
        /// не ниже нуля. С матрицей — число квантов линии диапазона, умноженное
        /// на её долю в нём (то же самое, пока уравнение диапазона решено
        /// точно); у диапазона, слитого с соседом, в которого протёк пик
        /// соседа (`S185`), — ноль: его отсчёты считаются соседу.
        /// </summary>
        public double Attributed;

        /// <summary>Скорость счёта приписанных отсчётов, отсчёт/с.</summary>
        public double Cps;

        /// <summary>
        /// Эффективность на <see cref="RepresentativeKev"/>: доля квантов, испущенных
        /// источником в 4π, что дали отсчёт ГДЕ УГОДНО, — ПОЛНАЯ (сумма строки
        /// матрицы) либо ПИКОВАЯ (кривая), см. <see cref="DoseRate.Approximate"/>.
        /// У сцены поля `ISO` (<see cref="DoseRateInput.Normalization"/> =
        /// <see cref="ResponseMatrixNormalization.PerUnitFluence"/>) — та же
        /// величина в **см²**: эффективная площадь на квант/см² поля.
        /// </summary>
        public double Efficiency;

        /// <summary>
        /// Знаменатель расчёта: доля квантов диапазона, давших отсчёт В ЭТОМ
        /// ЖЕ диапазоне (с матрицей); у пиковой кривой — та же <see cref="Efficiency"/>.
        /// У сцены поля — в см², как и <see cref="Efficiency"/>.
        /// </summary>
        public double OwnEfficiency;

        /// <summary>
        /// Диапазон не приписан никому: эффективность ниже пола
        /// <see cref="DoseRateManager.MinOwnEfficiencyFraction"/>; его отсчёты
        /// вне покрытия, <see cref="Weight"/> — 0.
        /// </summary>
        public bool Skipped;

        /// <summary>
        /// (`S192`, П157) Вес диапазона по плавному полу эффективности: 1 —
        /// доза целиком, 0 — снят (<see cref="Skipped"/>), между — диапазон в
        /// полосе над полом (<see cref="DoseRateManager.FloorBand"/>): его
        /// <see cref="FluenceRate"/> и <see cref="DoseRate"/> — с этим весом, и
        /// в покрытие его отсчёты входят в той же мере. <see cref="Cps"/> и
        /// <see cref="Attributed"/> — без веса.
        /// </summary>
        public double Weight = 1.0;

        /// <summary>
        /// Плотность потока, квант/(см²·с): у сцены с источником — в центре
        /// кристалла (<see cref="DoseRateInput.FluencePerPhoton"/>), у сцены
        /// поля `ISO` — само однородное поле (`Cps / A_эфф`, G ≡ 1). У диапазона
        /// в полосе плавного пола — умноженная на <see cref="Weight"/>.
        /// </summary>
        public double FluenceRate;

        /// <summary>Коэффициент перехода, мкЗв/ч на квант/(см²·с).</summary>
        public double DoseRatePerFluenceRate;

        /// <summary>Вклад диапазона в мощность дозы, мкЗв/ч.</summary>
        public double DoseRate;
    }

    /// <summary>
    /// Отказ расчёта дозы, названный словами. Бросается там, где раньше
    /// возвращался ноль или NaN (`C4(в)`).
    /// </summary>
    public class DoseRateRefusalException : Exception
    {
        public DoseRateRefusalException(string message) : base(message)
        {
        }
    }

    /// <summary>
    /// Коэффициенты перехода «отсчёт в диапазоне → мощность амбиентной дозы».
    ///
    /// ⛔ `C4(в)`. Раньше обе таблицы лежали безымянными массивами прямо в
    /// `DeviceConfigForm.CalculateDoseRateConfig`: шестнадцать значений μ_en/ρ и
    /// шестнадцать значений перевода, без источника, без единиц и без
    /// возможности посмотреть. Разобрано 05.09.2026:
    ///
    /// * первая таблица — массовый коэффициент ПОГЛОЩЕНИЯ энергии сухого
    ///   воздуха в **м²/кг** (NIST, Hubbell &amp; Seltzer; в привычных см²/г это
    ///   те же числа, умноженные на 10). Здесь она больше не лежит числами:
    ///   считается из сечений XCOM в `matdb.sqlite` — см.
    ///   <see cref="MassEnergyAbsorptionAir"/>;
    /// * вторая — отношение амбиентного эквивалента дозы к коллизионной керме
    ///   воздуха h*(10)/K_air,col (ICRP 74, таблица A.21), умноженное на 0.876, то есть
    ///   выраженное в бэр/Р. Отсюда и имя `RToSv` в старом коде. Эта величина
    ///   из XCOM не выводится: она получена расчётом переноса в шаре ICRU.
    ///
    /// ⛔ ЭТАЛОНА БОЛЬШЕ НЕТ, И МНОЖИТЕЛЬ НЕ СОКРАЩАЕТСЯ (`AMBER18`, 12.09.2026).
    /// До 12.09.2026 обе величины входили в расчёт только формой кривой:
    /// чувствительность диапазона нормировалась на объявленную мощность дозы
    /// эталона, и общий множитель сокращался. Ручные точки и эталон сняты
    /// решениями Amber 10–11.09.2026, и доза стала АБСОЛЮТНОЙ: из
    /// эффективности, геометрии сцены и этих двух величин. Поэтому здесь
    /// появился явный перевод единиц — <see cref="DoseRatePerFluenceRate"/>;
    /// h*(10)/K_air,col по-прежнему хранится в опубликованном виде (Зв/Гр), без
    /// множителя 0.876 — он в расчёт не входит.
    /// </summary>
    public static class DoseRateCoefficients
    {
        // ------------------------------------------------------------------
        // Границы применимости
        // ------------------------------------------------------------------

        /// <summary>
        /// Ниже этой энергии коэффициента перехода к H*(10) нет: ICRP 74
        /// начинает таблицу с 10 кэВ, и не по бедности — квант 5 кэВ до
        /// глубины 10 мм не доходит, вклад в амбиентный эквивалент физически
        /// нулевой.
        /// </summary>
        public const double MinEnergyKev = 10.0;

        /// <summary>Верх таблицы ICRP 74.</summary>
        public const double MaxEnergyKev = 10000.0;

        // ------------------------------------------------------------------
        // Воздух
        // ------------------------------------------------------------------

        /// <summary>Z элементов сухого воздуха.</summary>
        static readonly int[] AirZ = { 6, 7, 8, 18 };

        /// <summary>
        /// Весовые доли сухого воздуха у уровня моря (NIST, состав
        /// Hubbell &amp; Seltzer — тот же, по которому посчитаны опубликованные
        /// μ_en/ρ воздуха).
        /// </summary>
        static readonly double[] AirWeight = { 0.000124, 0.755267, 0.231781, 0.012827 };

        /// <summary>Энергия K-края и выход K-флуоресценции, кэВ.</summary>
        static readonly double[] AirKEdgeKev = { 0.284, 0.400, 0.532, 3.203 };

        /// <summary>Масса покоя электрона, кэВ.</summary>
        public const double ElectronMassKev = 510.99895;

        /// <summary>Число Авогадро, 1/моль (CODATA, точное).</summary>
        public const double AvogadroPerMole = 6.02214076e23;

        /// <summary>
        /// Квадрат классического радиуса электрона, см². r_e = 2.8179403262e-13 см
        /// (CODATA 2018).
        /// </summary>
        public const double ElectronRadiusSquaredCm2 = 2.8179403262e-13 * 2.8179403262e-13;

        // ==================================================================
        // ⛔ ТАБЛИЦА ПЕРЕХОДА — РЕДАКЦИЯ НАЗВАНА ЗДЕСЬ (`A198`, решение Amber
        //    05.09.2026: принять ICRP 74).
        //
        //  * издание   — ICRP Publication 74 (1996), «Conversion Coefficients
        //                for use in Radiological Protection against External
        //                Radiation», Ann. ICRP 26(3/4); приложение A. Те же
        //                числа изданы совместно как ICRU Report 57 (1998).
        //  * таблица   — A.21, монохроматические фотоны, 25 узлов
        //                10 кэВ … 10 МэВ.
        //  * величина  — h*(10)/K_air,col: амбиентный эквивалент дозы на глубине
        //                10 мм в шаре ICRU, отнесённый к коллизионной керме
        //                воздуха в той же точке при отсутствии шара. В таблице A.21
        //                знаменатель обозначен K_air. Разбор исходных расчётов:
        //                Šolc et al. (2025), doi:10.1088/1361-6498/adda56.
        //  * единицы   — Зв/Гр. Хранится в ОПУБЛИКОВАННОМ виде, без пересчёта.
        //  * множитель 0.876 — см. `RemPerRoentgenFactor` ниже: он НЕ входит в
        //                эту таблицу и в расчёт не входит вовсе.
        //
        // ⚠ ИЗВЕСТНОЕ РАСХОЖДЕНИЕ С ПРЕЖНИМИ ВЕРСИЯМИ. До 05.09.2026 здесь
        // лежала безымянная таблица `RToSv` из шестнадцати чисел (40…3000 кэВ),
        // выраженная в бэр/Р. Ниже 500 кэВ она сходится с ICRP 74 не хуже
        // 0.7 %, ВЫШЕ 600 кэВ систематически НИЖЕ опубликованных значений на
        // 1–2.2 % (худшее 800 кэВ, +2.20 %). Источник того сдвига в прежнем
        // коде назван не был и не разыскивался (решение Amber): взяты
        // опубликованные числа. Цена перехода для показаний измерена
        // 05.09.2026 развёрткой по одной величине и записана в
        // `handover/handover-2026-09-05-o2-doserate-coef.md`.
        //
        // ⛔ Порядок значений привязан к порядку энергий поштучно. Сверка всех
        // 25 узлов с опубликованными — `tools/effmaker/probes/DoseCoefProbeO2.cs`
        // (там же положительный контроль: испорченный узел обязан быть назван).
        // ==================================================================

        /// <summary>Энергии таблицы ICRP 74 (1996), таблица A.21, кэВ.</summary>
        static readonly double[] AmbientEnergyKev =
        {
            10, 15, 20, 30, 40, 50, 60, 80, 100, 150, 200, 300, 400, 500, 600,
            800, 1000, 1500, 2000, 3000, 4000, 5000, 6000, 8000, 10000,
        };

        /// <summary>
        /// h*(10)/K_air,col, Зв/Гр. ICRP Publication 74 (1996), таблица A.21;
        /// те же значения — ICRU Report 57 (1998).
        /// </summary>
        static readonly double[] AmbientConversion =
        {
            0.008, 0.26, 0.61, 1.10, 1.47, 1.67, 1.74, 1.72, 1.65, 1.49, 1.40,
            1.31, 1.26, 1.23, 1.21, 1.19, 1.17, 1.15, 1.14, 1.13, 1.12, 1.11,
            1.11, 1.11, 1.10,
        };

        /// <summary>
        /// Множитель перехода к бэр/Р: 1 Р = 0.00876 Гр в воздухе, бэр = 0.01 Зв.
        /// Нужен только для сверки со старой вшитой таблицей — в расчёте он
        /// сокращается.
        /// </summary>
        public const double RemPerRoentgenFactor = 0.876;

        // ------------------------------------------------------------------
        // Публичный вход
        // ------------------------------------------------------------------

        /// <summary>
        /// Массовый коэффициент поглощения энергии сухим воздухом, **м²/кг**.
        ///
        /// Считается из сечений XCOM: μ_tr/ρ = Σ w_i (τ f_фэ + σ_нк f_К + κ f_пар),
        /// где f — доля энергии кванта, доставшаяся заряженным частицам:
        /// * фотоэффект: 1 − ω_K·E_K/E, то есть вычитается энергия, унесённая
        ///   характеристическим рентгеном;
        /// * некогерентное: полное сечение переноса Клейна — Нишины на
        ///   СВОБОДНОМ электроне, σ_tr, умноженное на число электронов в грамме
        ///   воздуха (см. <see cref="ComptonTransferCrossSection"/>);
        /// * пары: (E − 2m_e c²)/E, оба канала.
        ///
        /// ⛔ `A224`. Комптоновский член НЕ берёт сечение из XCOM. Раньше брал:
        /// σ_нк(XCOM) — сечение СВЯЗАННОГО электрона, с поправкой на
        /// некогерентную функцию рассеяния S(q,Z), — умножалось на среднюю долю
        /// переноса СВОБОДНОГО электрона f_КН. Это смесь двух моделей, и она
        /// занижает: связь гасит рассеяние вперёд, то есть ровно те события,
        /// где переноса почти нет, поэтому у связанного электрона средняя доля
        /// переноса ВЫШЕ свободной, а произведение σ_связ·f_своб выходит меньше
        /// обоих согласованных вариантов. Замер 06.09.2026 (одна перемена,
        /// та же сетка, та же интерполяция): расхождение с K_a/Φ ICRP 119 в
        /// области 40…150 кэВ ушло с −0.66…−1.35 % на +0.02…+0.45 %.
        /// Опубликованные μ_tr/ρ (Hubbell &amp; Seltzer) считаны так же — на
        /// свободном электроне; ниже 20 кэВ комптоновский член даёт меньше
        /// 0.1 % величины, и связь там роли не играет.
        ///
        /// ⛔ (`AMBER131`, П171 28.09.2026) Радиационные потери ВЫЧИТАЮТСЯ:
        /// μ_en/ρ = μ_tr/ρ·(1 − g), g — <see cref="RadiativeFractionAir"/>. До
        /// того не вычитались, а описание уверяло, что «g для воздуха ниже 3 МэВ
        /// меньше 0.2 %»; замер против NIST (Hubbell &amp; Seltzer) дал 1250 кэВ
        /// +0.21 %, 2000 +0.42, 3000 +0.74, 5000 +1.50, 10000 +3.63 % (проба
        /// `DoseSumProbeP171` §2, прежняя сборка). Аннигиляция позитрона на лету
        /// в g не входит — остаток против NIST печатает та же проба.
        /// </summary>
        public static double MassEnergyAbsorptionAir(double energyKev)
        {
            double transfer, radiative;
            AirTransfer(energyKev, out transfer, out radiative);

            // см²/г → м²/кг: старая вшитая таблица была именно в м²/кг.
            return (transfer - radiative) / 10.0;
        }

        /// <summary>
        /// (`AMBER131`) Массовый коэффициент ПЕРЕДАЧИ энергии сухому воздуху
        /// μ_tr/ρ, **м²/кг** — то, что <see cref="MassEnergyAbsorptionAir"/>
        /// возвращал до 28.09.2026.
        /// </summary>
        public static double MassEnergyTransferAir(double energyKev)
        {
            double transfer, radiative;
            AirTransfer(energyKev, out transfer, out radiative);
            return transfer / 10.0;
        }

        /// <summary>
        /// (`AMBER131`, П171) Доля g энергии, переданной вторичным электронам
        /// кванта энергии <paramref name="energyKev"/> в воздухе, которая уходит
        /// в тормозное излучение: g = Σ μ_tr,к·ḡ_к / μ_tr по каналам —
        ///
        /// * фотоэффект — ḡ = Y(E);
        /// * некогерентное — ḡ = ∫ T·Y(T) dσ_КН / ∫ T dσ_КН (та же квадратура
        ///   Клейна — Нишины по углу, что у <see cref="ComptonTransferCrossSection"/>);
        /// * пары (оба канала) — кинетическая энергия E − 2m_e c² делится между
        ///   частицами равномерно: ḡ = 2∫₀ᴷ T·Y(T) dT / K².
        ///
        /// Y(T) — радиационный выход электрона в сухом воздухе, счёт ESTAR
        /// (<see cref="EstarCalculator.Compute"/>; I = 85.7 эВ из
        /// `star_materials` 104, плотность 1.20479e-3 г/см³). Аннигиляция
        /// позитрона на лету НЕ учтена.
        /// </summary>
        public static double RadiativeFractionAir(double energyKev)
        {
            double transfer, radiative;
            AirTransfer(energyKev, out transfer, out radiative);
            return transfer > 0.0 ? radiative / transfer : 0.0;
        }

        /// <summary>
        /// μ_tr/ρ воздуха и его радиационная часть μ_tr/ρ·g, см²/г.
        /// </summary>
        static void AirTransfer(double energyKev, out double transfer, out double radiative)
        {
            if (!(energyKev > 0.0))
            {
                throw new DoseRateRefusalException(string.Format(
                    CultureInfo.InvariantCulture,
                    Text("DoseRateEnergyNotPositive", "Dose rate: energy {0} keV is not positive."),
                    energyKev));
            }

            double comptonTransfer = ComptonTransferCrossSection(energyKev);
            double fPair = energyKev > 2.0 * ElectronMassKev
                ? (energyKev - 2.0 * ElectronMassKev) / energyKev
                : 0.0;

            double sum = 0.0;
            double lost = 0.0;
            double electronsPerGram = 0.0;
            double yieldPhoto = RadiativeYieldAir(energyKev);
            double gPair = fPair > 0.0 ? MeanYield(energyKev, true) : 0.0;
            double gCompton = MeanYield(energyKev, false);
            for (int i = 0; i < AirZ.Length; i++)
            {
                MaterialDatabase.Element element;
                if (!MaterialDatabase.TryGet(AirZ[i], out element))
                {
                    throw new DoseRateRefusalException(string.Format(
                        CultureInfo.InvariantCulture,
                        Text("DoseRateNoElement", "Dose rate: element Z={0} is missing from the material database."),
                        AirZ[i]));
                }

                // ⛔ Своя проверка границ, а не молчаливое удержание крайнего
                // значения интерполятором: за краем таблицы XCOM ответа НЕТ, и
                // подставленное туда крайнее значение выглядело бы измерением.
                double lowKev = element.EnergyKev[0];
                double highKev = element.EnergyKev[element.EnergyKev.Length - 1];
                if (energyKev < lowKev || energyKev > highKev)
                {
                    throw new DoseRateRefusalException(string.Format(
                        CultureInfo.InvariantCulture,
                        Text("DoseRateOutsideXcom",
                             "Dose rate: {0} keV is outside the XCOM table for Z={1} ({2}...{3} keV)."),
                        energyKev, AirZ[i], lowKev, highKev));
                }

                double photo = MaterialDatabase.Interpolate(element.EnergyKev, element.Channels[2], energyKev);
                double pairNuclear = MaterialDatabase.Interpolate(element.EnergyKev, element.Channels[3], energyKev);
                double pairElectron = MaterialDatabase.Interpolate(element.EnergyKev, element.Channels[4], energyKev);

                double fPhoto = 1.0;
                MaterialDatabase.Fluorescence fluorescence = MaterialDatabase.FluorescenceOf(AirZ[i]);
                double edgeKev = AirKEdgeKev[i];
                if (fluorescence != null && energyKev > edgeKev)
                {
                    fPhoto = 1.0 - fluorescence.OmegaK * edgeKev / energyKev;
                }

                sum += AirWeight[i] * (photo * fPhoto
                                       + (pairNuclear + pairElectron) * fPair);
                lost += AirWeight[i] * (photo * fPhoto * yieldPhoto
                                        + (pairNuclear + pairElectron) * fPair * gPair);

                // ⛔ Электроны считаются по ТОМУ ЖЕ атомному весу, каким
                // `MaterialDatabase` перевела барны в см²/г. Взять вес из
                // другого места значило бы сложить два разных воздуха.
                if (element.AtomicWeight > 0.0)
                {
                    electronsPerGram += AirWeight[i] * AvogadroPerMole * AirZ[i] / element.AtomicWeight;
                }
            }

            sum += electronsPerGram * comptonTransfer;
            lost += electronsPerGram * comptonTransfer * gCompton;

            transfer = sum;
            radiative = lost;
        }

        // ------------------------------------------------------------------
        // (`AMBER131`, П171) Радиационный выход электрона в воздухе и средние
        // по каналам. Считается один раз, лениво: ESTAR по составу воздуха и
        // две таблицы ḡ по ln E (241 узел, 1 кэВ…20 МэВ); g гладкая, и
        // линейная интерполяция по ln E между узлами шагом 3.9 % стоит меньше
        // 1e-5 абсолютных — против квадратуры на каждый вызов (строка
        // состояния зовёт расчёт каждые 200 мс, энергия диапазона плавает).
        // ------------------------------------------------------------------

        /// <summary>Плотность сухого воздуха, г/см³ (`star_materials` 104).</summary>
        const double AirDensityGCm3 = 0.00120479;

        const double YieldLowKev = 1.0;

        const double YieldHighKev = 20000.0;

        const int YieldNodes = 241;

        static readonly object yieldLock = new object();

        static double[] yieldLogKev;

        static double[] yieldLog;

        static double[] comptonTable;

        static double[] pairTable;

        /// <summary>Радиационный выход Y(T) электрона кинетической энергии T в воздухе.</summary>
        static double RadiativeYieldAir(double kev)
        {
            EnsureYield();
            return YieldAt(kev);
        }

        static double YieldAt(double kev)
        {
            if (!(kev > 0.0))
            {
                return 0.0;
            }

            double x = Math.Log(kev);
            int n = yieldLogKev.Length;
            if (x <= yieldLogKev[0])
            {
                // Ниже сетки выход линеен по T (тормозная доля ∝ T).
                return Math.Exp(yieldLog[0]) * kev / YieldLowKev;
            }

            if (x >= yieldLogKev[n - 1])
            {
                return Math.Exp(yieldLog[n - 1]);
            }

            int lo = (int)((x - yieldLogKev[0]) / (yieldLogKev[1] - yieldLogKev[0]));
            if (lo > n - 2)
            {
                lo = n - 2;
            }

            double t = (x - yieldLogKev[lo]) / (yieldLogKev[lo + 1] - yieldLogKev[lo]);
            return Math.Exp(yieldLog[lo] + t * (yieldLog[lo + 1] - yieldLog[lo]));
        }

        /// <summary>ḡ канала на энергии кванта — по таблице узлов сетки, линейно по ln E.</summary>
        static double MeanYield(double energyKev, bool pair)
        {
            EnsureYield();
            double[] table = pair ? pairTable : comptonTable;
            double x = Math.Log(energyKev);
            int n = yieldLogKev.Length;
            if (x <= yieldLogKev[0])
            {
                return table[0];
            }

            if (x >= yieldLogKev[n - 1])
            {
                return table[n - 1];
            }

            int lo = (int)((x - yieldLogKev[0]) / (yieldLogKev[1] - yieldLogKev[0]));
            if (lo > n - 2)
            {
                lo = n - 2;
            }

            double t = (x - yieldLogKev[lo]) / (yieldLogKev[lo + 1] - yieldLogKev[lo]);
            return table[lo] + t * (table[lo + 1] - table[lo]);
        }

        static void EnsureYield()
        {
            lock (yieldLock)
            {
                if (pairTable != null)
                {
                    return;
                }

                var logKev = new double[YieldNodes];
                var gridMev = new double[YieldNodes];
                for (int i = 0; i < YieldNodes; i++)
                {
                    logKev[i] = Math.Log(YieldLowKev) + i * (Math.Log(YieldHighKev) - Math.Log(YieldLowKev)) / (YieldNodes - 1);
                    gridMev[i] = Math.Exp(logKev[i]) / 1000.0;
                }

                var atoms = new double[AirZ.Length];
                for (int i = 0; i < AirZ.Length; i++)
                {
                    MaterialDatabase.Element element;
                    if (!MaterialDatabase.TryGet(AirZ[i], out element) || !(element.AtomicWeight > 0.0))
                    {
                        throw new DoseRateRefusalException(string.Format(
                            CultureInfo.InvariantCulture,
                            Text("DoseRateNoElement", "Dose rate: element Z={0} is missing from the material database."),
                            AirZ[i]));
                    }

                    atoms[i] = AirWeight[i] / element.AtomicWeight;
                }

                EstarCalculator.Result estar = EstarCalculator.Compute(new EstarCalculator.Compound
                {
                    Name = "AIR, DRY (NEAR SEA LEVEL)",
                    Z = (int[])AirZ.Clone(),
                    Atoms = atoms,
                    DensityGCm3 = AirDensityGCm3,
                }, gridMev);

                var logYield = new double[YieldNodes];
                for (int i = 0; i < YieldNodes; i++)
                {
                    logYield[i] = Math.Log(estar.Yield[i]);
                }

                yieldLogKev = logKev;
                yieldLog = logYield;

                var compton = new double[YieldNodes];
                var pair = new double[YieldNodes];
                for (int i = 0; i < YieldNodes; i++)
                {
                    double e = Math.Exp(logKev[i]);
                    compton[i] = ComptonMeanYield(e);
                    pair[i] = PairMeanYield(e);
                }

                comptonTable = compton;
                pairTable = pair;
            }
        }

        /// <summary>
        /// ḡ некогерентного канала: ∫ T·Y(T) dσ_КН / ∫ T dσ_КН — квадратура по
        /// углу та же, что у <see cref="KleinNishina"/>.
        /// </summary>
        static double ComptonMeanYield(double energyKev)
        {
            double alpha = energyKev / ElectronMassKev;
            const int Steps = 4096;
            double st = 0.0;
            double sty = 0.0;
            for (int i = 0; i < Steps; i++)
            {
                double theta = Math.PI * (i + 0.5) / Steps;
                double cos = Math.Cos(theta);
                double k = 1.0 / (1.0 + alpha * (1.0 - cos));
                double d = k * k * (k + 1.0 / k - (1.0 - cos * cos));
                double w = d * Math.Sin(theta) * (1.0 - k);
                st += w;
                sty += w * YieldAt(energyKev * (1.0 - k));
            }

            return st > 0.0 ? sty / st : 0.0;
        }

        /// <summary>
        /// ḡ канала пар: K = E − 2m_e c² делится равномерно,
        /// ḡ = 2∫₀ᴷ T·Y(T) dT / K² (Симпсон, 256 отрезков).
        /// </summary>
        static double PairMeanYield(double energyKev)
        {
            double kinetic = energyKev - 2.0 * ElectronMassKev;
            if (!(kinetic > 0.0))
            {
                return 0.0;
            }

            const int Steps = 256;
            double h = kinetic / Steps;
            double s = 0.0;
            for (int i = 0; i <= Steps; i++)
            {
                double t = i * h;
                double f = t * YieldAt(t);
                s += (i == 0 || i == Steps ? 1.0 : (i % 2 == 1 ? 4.0 : 2.0)) * f;
            }

            return 2.0 * (s * h / 3.0) / (kinetic * kinetic);
        }

        /// <summary>
        /// h*(10)/K_air,col, Зв/Гр (ICRP 74, таблица A.21).
        ///
        /// **Интерполяция между узлами названа: значение — ЛИНЕЙНО, энергия —
        /// ЛОГАРИФМИЧЕСКИ** (`h = h_lo + t·(h_hi − h_lo)`, `t = ln(E/E_lo) /
        /// ln(E_hi/E_lo)`). Именно эта схема, а не сплайн: прежний код гнул по
        /// своим шестнадцати узлам монотонный кубический сплайн, и узловая
        /// сверка такой разницы не видит вовсе — между узлами схемы расходятся
        /// там, где в узлах совпадают. Разница двух схем на ОДНИХ узлах
        /// измерена и меньше 1 % (`A198`, проба `DoseCoefProbeO2`).
        ///
        /// ⚠ Кроме первого участка, 10…15 кэВ (`AMBER115`, П171): там ln h
        /// линеен по μ воды — см. комментарий в теле.
        ///
        /// За краями таблицы — ОТКАЗ, а не крайнее значение: ниже 10 кэВ
        /// величина падает на два порядка на декаду, и удержание края завысило
        /// бы дозу в сотни раз.
        /// </summary>
        public static double AmbientDoseConversion(double energyKev)
        {
            if (energyKev < MinEnergyKev || energyKev > MaxEnergyKev)
            {
                throw new DoseRateRefusalException(string.Format(
                    CultureInfo.InvariantCulture,
                    Text("DoseRateOutsideIcrp",
                         "Dose rate: {0} keV is outside the ICRP 74 h*(10)/Ka table ({1}...{2} keV)."),
                    energyKev, MinEnergyKev, MaxEnergyKev));
            }

            int n = AmbientEnergyKev.Length;
            if (energyKev <= AmbientEnergyKev[0])
            {
                return AmbientConversion[0];
            }

            if (energyKev >= AmbientEnergyKev[n - 1])
            {
                return AmbientConversion[n - 1];
            }

            int lo = 0;
            int hi = n - 1;
            while (hi - lo > 1)
            {
                int mid = (lo + hi) / 2;
                if (AmbientEnergyKev[mid] <= energyKev)
                {
                    lo = mid;
                }
                else
                {
                    hi = mid;
                }
            }

            // (`AMBER115`, П171 28.09.2026) Первый участок, 10…15 кэВ: h меняется
            // в 32.5 раза, и значение, линейное по ln E, завышало его между узлами
            // ×2.49 на 11 кэВ, ×1.92 на 12, ×1.30 на 13.5 (проба `DoseSumProbeP171`
            // §1). Здесь h — это ослабление в 10 мм ткани шара ICRU:
            // ln h = a − b·μ_воды(E), и b по соседним узлам самосогласовано —
            // 0.952 г/см² на 10–15, 0.989 на 15–20 (≈ 1 г/см², те самые 10 мм).
            // Поэтому ln h интерполируется ЛИНЕЙНО ПО μ_воды, а μ_воды между
            // узлами — степенью E^−k по двум узлам NIST. На 15–20 и 20–30 кэВ
            // прежняя схема сходится с той же моделью в 1.35 / 1.70 %, а ln h по
            // ln E ошибся бы на 7.6 / 5.8 % — там схема не тронута, побитово.
            if (lo == 0)
            {
                double k = Math.Log(WaterMu10Kev / WaterMu15Kev) / Math.Log(AmbientEnergyKev[1] / AmbientEnergyKev[0]);
                double tMu = (1.0 - Math.Pow(energyKev / AmbientEnergyKev[0], -k))
                             / (1.0 - Math.Pow(AmbientEnergyKev[1] / AmbientEnergyKev[0], -k));
                return Math.Exp(Math.Log(AmbientConversion[0])
                                + tMu * Math.Log(AmbientConversion[1] / AmbientConversion[0]));
            }

            double t = (Math.Log(energyKev) - Math.Log(AmbientEnergyKev[lo]))
                       / (Math.Log(AmbientEnergyKev[hi]) - Math.Log(AmbientEnergyKev[lo]));
            return AmbientConversion[lo] + t * (AmbientConversion[hi] - AmbientConversion[lo]);
        }

        /// <summary>
        /// (`AMBER115`) μ/ρ воды на 10 и 15 кэВ, см²/г — NIST, Hubbell &amp; Seltzer
        /// (NISTIR 5632), таблица 4, «Water, Liquid». Нужны только отношением:
        /// показатель степени μ ∝ E^−k на первом участке таблицы ICRP 74.
        /// </summary>
        const double WaterMu10Kev = 5.329;

        const double WaterMu15Kev = 1.673;

        /// <summary>
        /// Множитель (μ_en/ρ)_air · h*(10)/K_air,col · E — в единицах
        /// **м²/кг · Зв/Гр · кэВ**, то есть БЕЗ перевода в мкЗв/ч. Ровно то,
        /// что здесь лежало и раньше; перевод — отдельным множителем в
        /// <see cref="DoseRatePerFluenceRate"/>, чтобы прежние сверки
        /// (`DoseCoefProbeO2`, `DoseAirProbeF63`) читали прежнее число.
        /// </summary>
        public static double Factor(double energyKev)
        {
            return MassEnergyAbsorptionAir(energyKev) * AmbientDoseConversion(energyKev) * energyKev;
        }

        // ------------------------------------------------------------------
        // ⛔ ЯВНЫЕ ЕДИНИЦЫ (`AMBER18`, решение (3) Amber 10.09.2026 в `AMBER13`:
        //    «`Factor` получает явный множитель единиц»). Размерность каждой
        //    величины расчёта, чтобы её нельзя было потерять молча:
        //
        //    φ̇   плотность потока квантов в точке, где стоит центр
        //         кристалла, квант/(см²·с);
        //    μ_en/ρ  массовый коэффициент поглощения энергии воздуха, м²/кг
        //         (<see cref="MassEnergyAbsorptionAir"/>; ×10 — см²/г);
        //    E    энергия кванта, кэВ; 1 кэВ = 1.602176634e-16 Дж (точно, СИ 2019);
        //    K̇_air,col = φ̇ · E · (μ_en/ρ) — мощность коллизионной кермы воздуха, Гр/с
        //         (Гр = Дж/кг; см²/г · 1000 г/кг · Дж · 1/(см²·с) = Дж/(кг·с));
        //    h*(10)/K_air,col — Зв/Гр (<see cref="AmbientDoseConversion"/>);
        //    Ḣ*(10) = K̇_air,col · h*(10)/K_air,col — Зв/с; ×1e6 мкЗв/Зв ×3600 с/ч → мкЗв/ч.
        //
        //    Сверка в узле 10 МэВ: ICRP 74, табл. A.21 — 23,2 пГр·см²
        //    коллизионной кермы на единицу флюенса, 1,10 Зв/Гр и 25,6 пЗв·см²
        //    амбиентного эквивалента дозы на единицу флюенса. Вычисление здесь
        //    даёт 23,346 пГр·см² и 25,681 пЗв·см².
        // ------------------------------------------------------------------

        /// <summary>1 кэВ в джоулях — точное значение (СИ 2019).</summary>
        public const double JoulePerKev = 1.602176634e-16;

        /// <summary>
        /// Перевод произведения <see cref="Factor"/> (м²/кг · Зв/Гр · кэВ) в
        /// мкЗв/ч на квант/(см²·с): 10 (м²/кг → см²/г) · 1000 (г/кг) ·
        /// <see cref="JoulePerKev"/> · 1e6 (мкЗв/Зв) · 3600 (с/ч).
        /// </summary>
        public const double MicroSievertPerHourPerFactor =
            10.0 * 1000.0 * JoulePerKev * 1.0e6 * 3600.0;

        /// <summary>
        /// Мощность амбиентного эквивалента дозы на единичную плотность потока
        /// квантов энергии <paramref name="energyKev"/>: **мкЗв/ч на
        /// квант/(см²·с)**. Единственное место, где доза получает единицы.
        /// </summary>
        public static double DoseRatePerFluenceRate(double energyKev)
        {
            return Factor(energyKev) * MicroSievertPerHourPerFactor;
        }

        /// <summary>
        /// Средняя доля энергии кванта, переданная электрону при комптоновском
        /// рассеянии, по Клейну — Нишине: σ_tr/σ.
        ///
        /// Считается численным интегрированием по углу, а не замкнутой
        /// формулой: формулу Аттикса переписывают с ошибками, а квадратура
        /// проверяется опорными числами (0.1380 на 100 кэВ, 0.4400 на 1 МэВ,
        /// 0.6836 на 10 МэВ) и стоит микросекунды. Ответы кэшируются: на один
        /// разбор сетки их полтора десятка.
        /// </summary>
        public static double ComptonTransferFraction(double energyKev)
        {
            double sigma, sigmaTransfer;
            KleinNishina(energyKev, out sigma, out sigmaTransfer);
            return sigma > 0.0 ? sigmaTransfer / sigma : 0.0;
        }

        /// <summary>
        /// Полное сечение ПЕРЕНОСА энергии при комптоновском рассеянии на
        /// свободном электроне, σ_tr = ∫ (T/hν) dσ_КН, **см²/электрон**.
        ///
        /// ⛔ `A224`. Именно эта величина, а не «сечение из XCOM, умноженное на
        /// долю», входит в μ_tr/ρ: XCOM отдаёт сечение СВЯЗАННОГО электрона, а
        /// доля переноса считается для СВОБОДНОГО, и перемножать их нельзя —
        /// см. <see cref="MassEnergyAbsorptionAir"/>.
        ///
        /// Та же квадратура, что у <see cref="ComptonTransferFraction"/>, но с
        /// общим множителем r_e²/2, который в отношении сокращался. Опора
        /// множителя — томсоновский предел: <see cref="ComptonCrossSection"/>
        /// на 0.01 кэВ обязано выйти на (8/3)π r_e² = 0.665246 барн/электрон
        /// (`DoseAirProbeF63`).
        /// </summary>
        public static double ComptonTransferCrossSection(double energyKev)
        {
            double sigma, sigmaTransfer;
            KleinNishina(energyKev, out sigma, out sigmaTransfer);
            return sigmaTransfer;
        }

        /// <summary>
        /// Полное сечение Клейна — Нишины на свободном электроне, см²/электрон.
        /// Нужно как опора самой квадратуры: у него есть замкнутая формула и
        /// табличные значения, у σ_tr — нет.
        /// </summary>
        public static double ComptonCrossSection(double energyKev)
        {
            double sigma, sigmaTransfer;
            KleinNishina(energyKev, out sigma, out sigmaTransfer);
            return sigma;
        }

        /// <summary>
        /// Квадратура Клейна — Нишины: σ и σ_tr разом, см²/электрон.
        /// Ответы кэшируются парой: на один разбор сетки их полтора десятка.
        /// </summary>
        static void KleinNishina(double energyKev, out double sigma, out double sigmaTransfer)
        {
            double[] cached;
            lock (comptonCache)
            {
                if (comptonCache.TryGetValue(energyKev, out cached))
                {
                    sigma = cached[0];
                    sigmaTransfer = cached[1];
                    return;
                }
            }

            double alpha = energyKev / ElectronMassKev;
            const int Steps = 4096;
            double s = 0.0;
            double st = 0.0;
            for (int i = 0; i < Steps; i++)
            {
                double theta = Math.PI * (i + 0.5) / Steps;
                double cos = Math.Cos(theta);
                double k = 1.0 / (1.0 + alpha * (1.0 - cos));   // E'/E
                // Дифференциальное сечение КН без общего множителя r_e²/2.
                double d = k * k * (k + 1.0 / k - (1.0 - cos * cos));
                double w = d * Math.Sin(theta);
                s += w;
                st += w * (1.0 - k);
            }

            // ∫…dθ ≈ (π/Steps)·Σ, dΩ = 2π sinθ dθ, множитель r_e²/2.
            double scale = Math.PI * Math.PI * ElectronRadiusSquaredCm2 / Steps;
            sigma = s * scale;
            sigmaTransfer = st * scale;

            lock (comptonCache)
            {
                // (П319, 15.10.2026; находка П315 п. 7) ПРЕДЕЛ КЭША. Ключ — энергия,
                // а мощность дозы в наборе (`MainForm.ShowDoseRate`, раз в 200 мс)
                // спрашивает представительные энергии диапазонов, которые плывут
                // вместе со спектром (`DoseRateManager`, `RepresentativeKev`), —
                // ключи почти не повторяются, и словарь рос без предела: 20 мин
                // набора — 123 496 записей, +8.25 МБ (≈ 0.6 ГБ в сутки набора).
                // Кэш — запоминание детерминированной квадратуры, поэтому очистка
                // чисел не меняет (побитово то же значение пересчитывается за
                // десятки микросекунд); переполнился — очистить целиком.
                if (comptonCache.Count >= ComptonCacheLimit)
                {
                    comptonCache.Clear();
                }
                comptonCache[energyKev] = new double[] { sigma, sigmaTransfer };
            }
        }

        /// <summary>
        /// Предел кэша квадратуры Клейна — Нишины (П319). Один разбор сетки
        /// спрашивает полтора десятка энергий, сетка доз — сотни; 4096 записей
        /// (~0.3 МБ) с запасом держат всё повторяющееся.
        /// </summary>
        const int ComptonCacheLimit = 4096;

        /// <summary>
        /// Таблица «энергия — μ_en/ρ — h*(10)/K_air,col — множитель» на заданных
        /// энергиях. Ровно то, чего у вкладки не было: посмотреть, ЧЕМ считают.
        /// </summary>
        public static string Describe(IEnumerable<double> energiesKev)
        {
            var lines = new List<string>();
            lines.Add("E, keV\tmu_en/rho, m2/kg\th*(10)/Ka, Sv/Gy\tfactor");
            foreach (double e in energiesKev)
            {
                string mu, h, f;
                try
                {
                    mu = MassEnergyAbsorptionAir(e).ToString("g6", CultureInfo.InvariantCulture);
                    h = AmbientDoseConversion(e).ToString("g4", CultureInfo.InvariantCulture);
                    f = Factor(e).ToString("g6", CultureInfo.InvariantCulture);
                }
                catch (DoseRateRefusalException ex)
                {
                    mu = h = f = ex.Message;
                }

                lines.Add(string.Format(CultureInfo.InvariantCulture, "{0:g6}\t{1}\t{2}\t{3}", e, mu, h, f));
            }

            return string.Join(Environment.NewLine, lines.ToArray());
        }

        /// <summary>
        /// Строка ресурсов по имени с запасным текстом.
        ///
        /// ⚠ Так, а не `Resources.Имя`, нарочно: полоса, которая пишет этот код,
        /// не правит `Properties/Resources.resx` — пары ключей заводит
        /// координатор дерева. Пока ключа нет, работает запасной английский
        /// текст; как только пара (EN + RU) появится, подхватывается она, и
        /// править код не нужно.
        /// </summary>
        public static string Text(string key, string fallback)
        {
            try
            {
                string value = Resources.ResourceManager.GetString(key, Resources.Culture);
                return string.IsNullOrEmpty(value) ? fallback : value;
            }
            catch (Exception)
            {
                return fallback;
            }
        }

        static readonly Dictionary<double, double[]> comptonCache = new Dictionary<double, double[]>();
    }

    /// <summary>
    /// Кривая эффективности, готовая к счёту: сама интерполяция плюс границы
    /// той области, где она что-то значит.
    ///
    /// ⚠ Обёртка не украшение. Во-первых, за крайними точками сплайн продолжает
    /// СВОЮ форму, а не эффективность, и границы обязаны ехать вместе со
    /// значениями — иначе делят на выдумку. Во-вторых, у проб нет ссылки на
    /// `MathNet.Numerics` (её не раздаёт `build_all.ps1`), и `IInterpolation` в
    /// открытом виде делал бы весь расчёт непроверяемым снаружи приложения.
    /// </summary>
    public sealed class DoseRateCurve
    {
        readonly IInterpolation interpolation;

        internal DoseRateCurve(IInterpolation interpolation, double minKev, double maxKev, int count)
        {
            this.interpolation = interpolation;
            this.MinKev = minKev;
            this.MaxKev = maxKev;
            this.Count = count;
        }

        /// <summary>Энергия первой точки, кэВ.</summary>
        public double MinKev { get; private set; }

        /// <summary>Энергия последней точки, кэВ.</summary>
        public double MaxKev { get; private set; }

        /// <summary>Сколько точек легло в кривую после отсева дублей.</summary>
        public int Count { get; private set; }

        /// <summary>Значение кривой. За её краями — отказ, а не продолжение формы.</summary>
        public double At(double energyKev)
        {
            if (energyKev < this.MinKev || energyKev > this.MaxKev)
            {
                throw new DoseRateRefusalException(string.Format(
                    CultureInfo.InvariantCulture,
                    DoseRateCoefficients.Text("DoseRateOutsideCurve",
                        "Dose rate: {0:f1} keV is outside the efficiency curve ({1:f1}...{2:f1} keV)."),
                    energyKev, this.MinKev, this.MaxKev));
            }

            return this.interpolation.Interpolate(energyKev);
        }
    }

    /// <summary>
    /// Сетка диапазонов, шкала и кривая — то, из чего собирается расчёт
    /// мощности дозы. Вынесено из `DeviceConfigForm` (`C4(в)`), чтобы это
    /// можно было посмотреть и проверить без окна.
    ///
    /// ⛔ ЭТАЛОНА И ТОЧЕК КАЛИБРОВКИ ЗДЕСЬ БОЛЬШЕ НЕТ (`AMBER18`, 12.09.2026).
    /// Прежний `Estimate` строил по эталонному спектру с объявленной дозой
    /// таблицу `DoseRateCalibrationPoint`, которую хранила конфигурация
    /// прибора и по которой считал `DoseRateManager`. Решениями Amber
    /// 10–11.09.2026 таблица, эталон и вкладка сняты целиком; расчёт идёт от
    /// кривой, ВЫБРАННОЙ НА ПАНЕЛИ (<see cref="DoseRateInput"/>), в один
    /// проход — <see cref="DoseRateManager.Calculate(ResultData, DoseRateInput)"/>.
    /// Списки «что предложить вкладке» (`OfferedEfficiencies`, `OfferedSpectra`,
    /// `DoseRateSpectrumChoice`) ушли вместе с ней.
    /// </summary>
    public static class DoseRateEstimator
    {
        /// <summary>
        /// Отношение соседних узлов сетки. Старая вшитая сетка (40, 50, 60, 80,
        /// 100, 150, ... 3000) идёт со средним отношением 1.325 — новая
        /// геометрическая сетка с тем же шагом даёт на 40–3000 кэВ шестнадцать
        /// диапазонов против прежних пятнадцати, то есть на глаз ту же
        /// подробность.
        /// </summary>
        public const double GridRatio = 1.325;

        /// <summary>
        /// Границы диапазонов от <paramref name="minKev"/> до
        /// <paramref name="maxKev"/>, обрезанные по применимости коэффициентов.
        ///
        /// ⛔ Обрезание ЗДЕСЬ — не то же самое, что прежнее молчаливое: за 10 кэВ
        /// снизу и 10 МэВ сверху коэффициента перехода к H*(10) не существует, а
        /// прежние 40 и 3000 кэВ не значили ничего, кроме длины двух массивов.
        /// </summary>
        public static double[] BuildGrid(double minKev, double maxKev)
        {
            double low = Math.Max(minKev, DoseRateCoefficients.MinEnergyKev);
            double high = Math.Min(maxKev, DoseRateCoefficients.MaxEnergyKev);
            if (!(low > 0.0) || !(high > low))
            {
                throw new DoseRateRefusalException(string.Format(
                    CultureInfo.InvariantCulture,
                    DoseRateCoefficients.Text("DoseRateEmptyRange",
                        "Dose rate: the device scale ({0:f0}...{1:f0} keV) does not overlap the range where the coefficients are defined ({2:f0}...{3:f0} keV)."),
                    minKev, maxKev, DoseRateCoefficients.MinEnergyKev, DoseRateCoefficients.MaxEnergyKev));
            }

            int bins = (int)Math.Ceiling(Math.Log(high / low) / Math.Log(GridRatio));
            if (bins < 1)
            {
                bins = 1;
            }

            var edges = new double[bins + 1];
            for (int i = 0; i <= bins; i++)
            {
                edges[i] = low * Math.Pow(high / low, (double)i / bins);
            }

            // Края ставятся точно, без накопленной ошибки степени.
            edges[0] = low;
            edges[bins] = high;
            return edges;
        }

        /// <summary>
        /// Шкала прибора в кэВ. Берётся у КОНФИГУРАЦИИ, а не у эталонного
        /// спектра: точки калибровки лягут в конфигурацию и будут применяться
        /// ко всем её измерениям. Если у конфигурации шкалы нет, остаётся
        /// шкала спектра.
        /// </summary>
        public static void DeviceRange(DeviceConfigInfo config, EnergySpectrum fallback,
                                       out double minKev, out double maxKev)
        {
            minKev = 0.0;
            maxKev = 0.0;

            EnergyCalibration calibration = null;
            int channels = 0;
            if (config != null && config.EnergyCalibration != null && config.NumberOfChannels > 1)
            {
                calibration = config.EnergyCalibration;
                channels = config.NumberOfChannels;
            }
            else if (fallback != null && fallback.EnergyCalibration != null && fallback.NumberOfChannels > 1)
            {
                calibration = fallback.EnergyCalibration;
                channels = fallback.NumberOfChannels;
            }

            if (calibration == null)
            {
                throw new DoseRateRefusalException(DoseRateCoefficients.Text(
                    "DoseRateNoScale",
                    "Dose rate: neither the device configuration nor the spectrum has an energy scale — there is nothing to build the ranges on."));
            }

            // ⛔ Верх шкалы — `E(N)`, а не `E(N − 1)` (12.09.2026, `AMBER18`,
            // поймано `DoseRateProbe`). Номер канала — его ЦЕНТР (`AMBER73`):
            // канал `N − 1` занимает [E(N − 1.5), E(N − 0.5)), и в диапазон он
            // идёт по центру `E(N − 1)` (`DoseRateManager.ChannelSpan`,
            // `AMBER101`, П145). Верх `E(N)` лежит на полканала выше верхнего
            // края шкалы — это запас, а не граница: при верхе `E(N − 1)`
            // полуоткрытый диапазон `[…, E(N − 1))` последний канал не брал,
            // и последний канал не считался НИКОГДА —
            // ровно та беда `A203`, которую зажим `Length − 1` у потребителя
            // уже лечил: у `G1S24_Th228_P5` терялись 127 отсчётов обычного
            // последнего канала. Прежде это скрывал генератор точек («его
            // собственный toChannel до N не доходит»), теперь генератора нет.
            double a = calibration.ChannelToEnergy(0.0);
            double b = calibration.ChannelToEnergy(channels);
            minKev = Math.Min(a, b);
            maxKev = Math.Max(a, b);
            if (!(maxKev > minKev) || double.IsNaN(minKev) || double.IsNaN(maxKev))
            {
                throw new DoseRateRefusalException(string.Format(
                    CultureInfo.InvariantCulture,
                    DoseRateCoefficients.Text("DoseRateBadScale",
                        "Dose rate: the energy scale is degenerate ({0}...{1} keV over {2} channels)."),
                    minKev, maxKev, channels));
            }
        }

        /// <summary>
        /// Кривая из точек — с проверкой входа, которой у вкладки не было
        /// (собственное `TODO: add input data validation`). Отказ называет, что
        /// именно не так.
        ///
        /// Вместе с кривой возвращаются её границы: сетку обязательно обрезать
        /// по ним. Поставочные кривые (`config/ROI/*`) идут ровно от 40 до
        /// 3000 кэВ — те самые два числа, что были вшиты; кривая, посчитанная
        /// из геометрии, шире.
        ///
        /// Эта запись — для кривой В ДОЛЯХ (нормировка «на квант источника»,
        /// потолок единица). Кривая сцены поля `ISO` — в см², и её ведут через
        /// <see cref="CurveOf(IList{ROIEfficiencyData}, ResponseMatrixNormalization, double)"/>.
        /// </summary>
        public static DoseRateCurve CurveOf(IList<ROIEfficiencyData> points)
        {
            return CurveOf(points, ResponseMatrixNormalization.PerEmittedQuantum, 1.0);
        }

        /// <summary>
        /// То же с явной нормировкой кривой (`AMBER13` (б), 12.09.2026).
        /// <paramref name="upperBound"/> — потолок значения: у кривой в долях
        /// единица (`A222`), у кривой сцены поля — площадь проекции сферы,
        /// описанной вокруг обвязанного детектора, см²
        /// (<see cref="DoseRateGeometry.ProjectedAreaBoundCm2"/>): больше
        /// неё эффективная площадь выпуклого тела быть не может (Коши), и
        /// такая точка — та же невозможная величина, что доля выше единицы.
        /// </summary>
        public static DoseRateCurve CurveOf(IList<ROIEfficiencyData> points,
                                            ResponseMatrixNormalization normalization,
                                            double upperBound)
        {
            if (points == null || points.Count < 2)
            {
                throw new DoseRateRefusalException(string.Format(
                    CultureInfo.InvariantCulture,
                    DoseRateCoefficients.Text("DoseRateCurveTooShort",
                        "Dose rate: the efficiency curve has {0} point(s), at least two are needed."),
                    points == null ? 0 : points.Count));
            }

            var sorted = points.Where(p => p != null).OrderBy(p => p.Energy).ToList();
            var energies = new List<double>();
            var values = new List<double>();
            foreach (ROIEfficiencyData point in sorted)
            {
                if (double.IsNaN(point.Energy) || double.IsInfinity(point.Energy) || !(point.Energy > 0.0))
                {
                    throw new DoseRateRefusalException(string.Format(
                        CultureInfo.InvariantCulture,
                        DoseRateCoefficients.Text("DoseRateCurveBadEnergy",
                            "Dose rate: the efficiency curve has a point at {0} keV."),
                        point.Energy));
                }

                if (double.IsNaN(point.Efficiency) || double.IsInfinity(point.Efficiency) || !(point.Efficiency > 0.0))
                {
                    throw new DoseRateRefusalException(string.Format(
                        CultureInfo.InvariantCulture,
                        DoseRateCoefficients.Text("DoseRateCurveBadValue",
                            "Dose rate: the efficiency curve gives {0} at {1:f1} keV."),
                        point.Efficiency, point.Energy));
                }

                // ⛔ ВЕРХНЯЯ ГРАНИЦА — ЕДИНИЦА (`A222`).
                //
                // Что лежит в колонке `Efficiency`: ДОЛЯ — сколько квантов из
                // испущенных пробой попало в пик полного поглощения. Величина
                // безразмерная, и больше единицы быть не может: детектор не
                // регистрирует больше событий, чем испущено. Это не догадка о
                // чужом формате, а объявленный смысл поля —
                // `EfficiencyConfigData.Curve` описан как «эффективность
                // долей», кривая из геометрии кладёт в него результат
                // `EfficiencySimulator.Efficiency` (зарегистрировано/испущено),
                // а снятый 13.09.2026 фит по спектрам (`AMBER25`) опирался на
                // ту же границу четырежды: просеивал опорную кривую (`A222`),
                // отвергал наблюдения с ε > 1, резал выходную кривую по единице
                // и отказывал на упоре в потолок.
                //
                // ⚠ ЧТО ЭКСПОРТ ЛСРМ НЕСЁТ ТУ ЖЕ ВЕЛИЧИНУ В ТОЙ ЖЕ ШКАЛЕ — не
                // рассуждение, а СЛИЧЕНИЕ (06.09.2026): поставочный
                // `config/ROI/Obsidian Marinelli 0.5.xml` и есть тот самый
                // экспорт, импортированный целиком, — все 150 точек совпадают до
                // последней значащей цифры (100 кэВ: 0.00378067 там и тут).
                // Значит колонка экспорта и поле `ROIEfficiencyData.Efficiency`
                // — одно и то же число, и граница у них общая.
                //
                // ⚠ Зачем отказ, если такую точку и так снимает правило
                // «погрешность выше 100 % не брать»: оно снимает её ПОБОЧНО и
                // ТОЛЬКО НА ИМПОРТЕ. `Obsidian - marinelli 0.5.txt` несёт на
                // 20 кэВ 1.47185E+03 — 147 тысяч процентов, единственное такое
                // значение среди 1113 точек всех восьми экспортов, — и уходит
                // лишь потому, что ЛСРМ сам заявил ей 554 % погрешности. А в
                // ПОСТАВОЧНОЙ кривой она уже лежит: импортирована, когда правила ещё
                // не было, и `CurveOf` получает её напрямую из
                // `EfficiencyConfigData.Curve`, мимо всякого импорта. Так что
                // проверка здесь не запасная — она единственная.
                //
                // ⚠ Отказ, а не пропуск точки: молча выброшенная точка меняет
                // форму кривой и остаётся невидимой, а кривая, у которой хоть
                // одна точка невозможна, целиком не заслуживает доверия. Здесь
                // это тем более так, что на кривую ДЕЛЯТ.
                //
                // ⚠ Цена, названная вслух: кривая, снятая «только по форме»
                // прежним эмпирическим восстановлением по спектрам (уровень
                // `ShapeOnly`; сам путь снят 13.09.2026, `AMBER25`, но такие
                // кривые могут лежать в старых конфигурациях), по построению
                // равна единице на опорной энергии и ВЫШЕ единицы ниже неё.
                // Такая кривая на вкладке мощности дозы отвергается, и это
                // верно: уровень у неё условный, а мощность дозы — величина
                // абсолютная. Прежде она давала число, ошибочное в неизвестное
                // число раз, и молча.
                //
                // У сцены поля `ISO` (`AMBER13` (б)) кривая — эффективная
                // площадь в см², и единица ей не потолок (у Ø63×63 NaI на
                // 662 кэВ A_пик = 13.8 см²); её потолок — площадь проекции
                // описанной сферы, тем же правом: больше неё выпуклое тело
                // в изотропном поле не собирает (Коши, S/4 ≤ πr²).
                if (normalization == ResponseMatrixNormalization.PerEmittedQuantum
                    && !(point.Efficiency <= 1.0))
                {
                    throw new DoseRateRefusalException(string.Format(
                        CultureInfo.InvariantCulture,
                        DoseRateCoefficients.Text("DoseRateCurveAboveOne",
                            "Dose rate: the efficiency curve gives {0} at {1:f1} keV."
                            + " Efficiency is the fraction of the emitted photons registered"
                            + " and cannot exceed 1."),
                        point.Efficiency, point.Energy));
                }

                if (normalization == ResponseMatrixNormalization.PerUnitFluence
                    && !(point.Efficiency <= upperBound))
                {
                    throw new DoseRateRefusalException(string.Format(
                        CultureInfo.InvariantCulture,
                        DoseRateCoefficients.Text("DoseRateAreaAboveBound",
                            "Dose rate: the field-scene curve gives {0} cm² at {1:f1} keV —"
                            + " more than the projected area of the sphere around the detector ({2:f1} cm²)."),
                        point.Efficiency, point.Energy, upperBound));
                }

                // Дубли по энергии сплайн валят: узлы обязаны строго расти.
                if (energies.Count > 0 && point.Energy <= energies[energies.Count - 1])
                {
                    continue;
                }

                energies.Add(point.Energy);
                values.Add(point.Efficiency);
            }

            if (energies.Count < 2)
            {
                throw new DoseRateRefusalException(string.Format(
                    CultureInfo.InvariantCulture,
                    DoseRateCoefficients.Text("DoseRateCurveTooShort",
                        "Dose rate: the efficiency curve has {0} point(s), at least two are needed."),
                    energies.Count));
            }

            // ⛔ ДВУХ УЗЛОВ МОНОТОННОМУ СПЛАЙНУ МАЛО — НУЖНО ТРИ (найдено
            // `BoundProbeF59` 06.09.2026, попутно к `A222`).
            //
            // Отказ выше обещает «хватит двух», и `DeviceConfigForm.LsrmMinPoints`
            // на это обещание прямо ссылается — а `Interpolate.CubicSplineMonotone`
            // на двух узлах бросает `ArgumentException` («The given array is too
            // small. It must be at least 3 long»). Это не отказ мощности дозы:
            // единственный вызывающий в приложении ловит `DoseRateRefusalException`,
            // и чужое исключение уходит НАВЕРХ из обработчика события — то есть
            // окном о падении вместо внятного «кривая не годится».
            //
            // ⚠ Лечится не подъёмом порога до трёх, а честной ЛОМАНОЙ на двух
            // узлах: обещание «двух хватает» дано потребителю и выполнимо —
            // через две точки прямая проходит, а монотонность у неё та же.
            // Поднять порог значило бы отвергать кривую, которая считается.
            //
            // ⚠ Кривых дерева это не касается ни одной: у поставочных 150 точек,
            // у экспортов ЛСРМ 59…150 после импорта. Ветка нужна руками собранной
            // кривой — и именно она сегодня валилась.
            IInterpolation interpolation = energies.Count >= 3
                ? Interpolate.CubicSplineMonotone(energies, values)
                : Interpolate.Linear(energies, values);

            return new DoseRateCurve(interpolation,
                                     energies[0], energies[energies.Count - 1], energies.Count);
        }
    }

    /// <summary>
    /// ВХОД расчёта мощности дозы, собранный из кривой эффективности, ВЫБРАННОЙ
    /// НА ПАНЕЛИ (`AMBER18`, задача Amber 11.09.2026: «Привязаться к текущей
    /// выбранной эффективности на ControlPanel»). Чем делить отсчёты и чем
    /// превращать «квантов в секунду» в плотность потока.
    ///
    /// Три состояния, по решениям Amber 11.09.2026:
    ///
    ///  * у кривой есть геометрия и годная матрица отклика — эффективность
    ///    ПОЛНАЯ: сумма строки матрицы на энергии линии (строка нормирована «на
    ///    квант, испущенный источником в 4π», <see cref="ResponseMatrix"/>),
    ///    для ЛЮБОЙ сцены — решение (2): «Показывать мощность дозы из текущей
    ///    геометрии, пусть даже проба»;
    ///  * геометрия есть, матрицы нет (не посчитана, старого формата,
    ///    выключена галкой) — эффективность ПИКОВАЯ, из кривой, число идёт с
    ///    пометкой «≈» — решение (3): «По пиковой с пометкой»;
    ///  * геометрии нет (импорт ЛСРМ одним экспортом, кривая руками) — ОТКАЗ с
    ///    причиной: у кривой без геометрии нет и масштаба, см.
    ///    <see cref="DoseRateGeometry"/>. ⚠ Это расхождение с буквой решения
    ///    (3), которое обещало «≈» и такой кривой; названо в журнале полосы
    ///    П1 12.09.2026 и вынесено Amber вопросом.
    ///
    /// Сцена поля `ISO` (`AMBER13` (б), полоса П6 12.09.2026) — те же три
    /// состояния, но нормировка другая: строка матрицы и кривая — ЭФФЕКТИВНАЯ
    /// ПЛОЩАДЬ в см² на квант/см² изотропного поля
    /// (<see cref="ResponseMatrixNormalization.PerUnitFluence"/>), и тогда
    /// `отсчёт/с ÷ A_эфф(E)` — уже плотность потока, G ≡ 1. Признак
    /// (<see cref="Normalization"/>) читается с трёх сторон — у геометрии
    /// (сцена), у кривой (клеймо `norm=fluence`) и у матрицы (хвост `NORM`) —
    /// и обязан сойтись: см² с долями не смешиваются, расхождение — отказ
    /// словами, а не число.
    /// </summary>
    public sealed class DoseRateInput
    {
        DoseRateInput()
        {
        }

        /// <summary>Имя кривой — в отказы и журнал.</summary>
        public string Name { get; private set; }

        /// <summary>Пиковая кривая; null, когда считают по матрице.</summary>
        public DoseRateCurve PeakCurve { get; private set; }

        /// <summary>Матрица отклика; null — считают по пиковой.</summary>
        public ResponseMatrix Matrix { get; private set; }

        /// <summary>
        /// На что нормированы эффективность и матрица этого входа: на квант
        /// источника (доля) либо на единичный флюенс (см², сцена поля `ISO`).
        /// Положена геометрией кривой (<see cref="ResponseMatrix.NormalizationOf"/>)
        /// и сверена с клеймом кривой и признаком матрицы в <see cref="Of"/>.
        /// </summary>
        public ResponseMatrixNormalization Normalization { get; private set; }

        /// <summary>
        /// Геометрический множитель сцены: плотность потока в точке, где стоит
        /// центр кристалла, на один квант, испущенный источником в 4π,
        /// **1/см²** (<see cref="DoseRateGeometry.FluencePerPhoton"/>).
        /// У сцены поля `ISO` — ровно 1: отклик там уже на единицу флюенса.
        /// </summary>
        public double FluencePerPhoton { get; private set; }

        /// <summary>Как получен множитель — для журнала и пробы.</summary>
        public string GeometryNote { get; private set; }

        /// <summary>Низ области, где вход что-то значит, кэВ.</summary>
        public double MinKev { get; private set; }

        /// <summary>Верх области, где вход что-то значит, кэВ.</summary>
        public double MaxKev { get; private set; }

        /// <summary>Считают по пиковой — число пойдёт с пометкой «≈».</summary>
        public bool Approximate
        {
            get { return this.Matrix == null; }
        }

        /// <summary>
        /// (`AMBER117`, П165) Ослабление нерассеянного потока в объёмной пробе
        /// по энергии; null у точки и у сцены поля — там пробы нет.
        /// </summary>
        public DoseRateSampleTransmission Transmission { get; private set; }

        /// <summary>
        /// Собрать вход из кривой. <paramref name="matrix"/> — матрица этой же
        /// кривой или null; матрица чужой геометрии — отказ, а не молчаливый
        /// откат на пиковую: подсунуть чужую матрицу можно только нарочно.
        /// </summary>
        public static DoseRateInput Of(EfficiencyConfigData curve, ResponseMatrix matrix)
        {
            if (curve == null)
            {
                throw new DoseRateRefusalException(DoseRateCoefficients.Text(
                    "DoseRateNoEfficiency", "Dose rate: no efficiency curve is selected."));
            }

            string name = string.IsNullOrEmpty(curve.Name) ? "?" : curve.Name;
            if (!curve.HasCurve)
            {
                throw new DoseRateRefusalException(string.Format(
                    CultureInfo.InvariantCulture,
                    DoseRateCoefficients.Text("DoseRateCurveTooShort",
                        "Dose rate: the efficiency curve has {0} point(s), at least two are needed."),
                    curve.Curve == null ? 0 : curve.Curve.Count));
            }

            if (!curve.HasGeometry)
            {
                throw new DoseRateRefusalException(string.Format(
                    CultureInfo.InvariantCulture,
                    DoseRateCoefficients.Text("DoseRateNoGeometry",
                        "Dose rate: the curve \"{0}\" has no geometry — without it the emission rate"
                        + " cannot be turned into a fluence at the detector, and the dose has no scale."),
                    name));
            }

            if (matrix != null && !matrix.IsValidFor(curve.Geometry))
            {
                throw new DoseRateRefusalException(string.Format(
                    CultureInfo.InvariantCulture,
                    DoseRateCoefficients.Text("DoseRateForeignMatrix",
                        "Dose rate: the response matrix does not match the geometry of the curve \"{0}\"."),
                    name));
            }

            // ⛔ НОРМИРОВКА — С ТРЁХ СТОРОН, И ВСЕ ТРИ ОБЯЗАНЫ СОЙТИСЬ
            // (`AMBER13` (б)). Правило кладёт геометрия (сцена поля → см²,
            // всё прочее → доли); кривая несёт его клеймом `norm=fluence`
            // (`EfficiencyCalculation.Run`), матрица — хвостом `NORM`
            // (`ResponseMatrix.Normalization`). Кривая в долях у геометрии,
            // переключённой в поле руками, или кривая в см² у сцены с
            // источником делила бы отсчёты не на ту величину на порядки — и
            // молча, потому что число выходит «какое-то». Поэтому отказ.
            ResponseMatrixNormalization normalization = ResponseMatrix.NormalizationOf(curve.Geometry);
            ResponseMatrixNormalization curveNormalization = StampNormalization(curve.ComputeStamp);
            if (curveNormalization != normalization)
            {
                throw new DoseRateRefusalException(string.Format(
                    CultureInfo.InvariantCulture,
                    DoseRateCoefficients.Text("DoseRateCurveNormalizationMismatch",
                        "Dose rate: the curve \"{0}\" is normalised {1}, but its geometry ({2}) requires {3}"
                        + " — recompute the curve from the geometry."),
                    name, Describe(curveNormalization), curve.Geometry.Scene, Describe(normalization)));
            }

            if (matrix != null && matrix.Normalization != normalization)
            {
                throw new DoseRateRefusalException(string.Format(
                    CultureInfo.InvariantCulture,
                    DoseRateCoefficients.Text("DoseRateMatrixNormalizationMismatch",
                        "Dose rate: the response matrix is normalised {1}, but the curve \"{0}\" is {2}"
                        + " — square centimetres and fractions do not mix; recompute the matrix."),
                    name, Describe(matrix.Normalization), Describe(normalization)));
            }

            string note;
            double fluence = DoseRateGeometry.FluencePerPhoton(curve.Geometry, out note);

            var input = new DoseRateInput
            {
                Name = name,
                Matrix = matrix,
                Normalization = normalization,
                FluencePerPhoton = fluence,
                GeometryNote = note,
            };

            if (matrix != null)
            {
                if (matrix.Energies == null || matrix.Energies.Length == 0 || matrix.Rows == null)
                {
                    throw new DoseRateRefusalException(string.Format(
                        CultureInfo.InvariantCulture,
                        DoseRateCoefficients.Text("DoseRateEmptyMatrix",
                            "Dose rate: the response matrix of the curve \"{0}\" has no rows."),
                        name));
                }

                input.MinKev = matrix.Energies[0];
                input.MaxKev = matrix.Energies[matrix.Energies.Length - 1];

                // ⚡ (`AMBER71`) ПЕРЕНОС СТРОКИ УЗЛА НА ЭНЕРГИЮ ЛИНИИ — ПО
                // КАНАЛАМ, тем же правилом, что у разбора
                // (`FsaAnalyzer.MatrixTransferByChannel`, `AMBER16` п. 4,
                // 11.09.2026). Правило 11.09 до дозы не
                // доехало: она читала свежий экземпляр из склада с умолчанием
                // «общий масштаб», и пик узла, умноженный на `E/E_узла`, падал
                // МЕЖДУ бинами приёмника — «своя доля» диапазона у границы
                // теряла проценты на ровном месте.
                //
                // Ставится ЗДЕСЬ, в единственном месте, где матрица становится
                // входом дозы: так приложение и пробы читают её одинаково.
                // Это ключ ЧТЕНИЯ — в клеймо не входит, файл не меняет, склад
                // пересчитывать не требует (см. `ResponseMatrix.TransferByChannel`).
                matrix.TransferByChannel = true;
            }
            else
            {
                input.PeakCurve = DoseRateEstimator.CurveOf(
                    curve.Curve, normalization,
                    normalization == ResponseMatrixNormalization.PerUnitFluence
                        ? DoseRateGeometry.ProjectedAreaBoundCm2(curve.Geometry)
                        : 1.0);
                input.MinKev = input.PeakCurve.MinKev;
                input.MaxKev = input.PeakCurve.MaxKev;
            }

            // (`AMBER117`) Таблица ослабления в пробе — один раз на вход: вход
            // кэшируется по кривой, а строка состояния пересчитывается часто.
            input.Transmission = DoseRateSampleTransmission.Of(curve.Geometry, input.MinKev, input.MaxKev);
            return input;
        }

        /// <summary>Строка `norm=fluence` в клейме кривой — единицы см².</summary>
        public const string FluenceStampMark = "norm=fluence";

        /// <summary>
        /// Нормировка, объявленная клеймом кривой: `norm=fluence` пишет ТОЛЬКО
        /// кривая сцены поля (`EfficiencyCalculation.Run`, тем же правилом
        /// `T42`, что клеймо матрицы); пустое клеймо (импорт ЛСРМ, кривая
        /// руками) и клеймо без строки — доли.
        /// </summary>
        public static ResponseMatrixNormalization StampNormalization(string computeStamp)
        {
            return computeStamp != null && computeStamp.IndexOf(FluenceStampMark, StringComparison.Ordinal) >= 0
                ? ResponseMatrixNormalization.PerUnitFluence
                : ResponseMatrixNormalization.PerEmittedQuantum;
        }

        /// <summary>Нормировка словами — в отказы (инвариантно, как клеймо).</summary>
        static string Describe(ResponseMatrixNormalization normalization)
        {
            return normalization == ResponseMatrixNormalization.PerUnitFluence
                ? "per unit fluence (cm²)"
                : "per emitted quantum (fraction)";
        }

        /// <summary>
        /// Эффективность на энергии: доля квантов, испущенных источником в 4π,
        /// что дали отсчёт ГДЕ УГОДНО по шкале (матрица) либо в пике (кривая);
        /// у сцены поля — то же в см² (<see cref="Normalization"/>).
        /// За краями области — отказ, как у <see cref="DoseRateCurve.At"/>:
        /// матрица за краями сетки удерживает крайний узел, и это была бы
        /// выдумка, выданная измерением.
        /// </summary>
        public double EfficiencyAt(double energyKev)
        {
            if (this.Matrix == null)
            {
                return this.PeakCurve.At(energyKev);
            }

            if (energyKev < this.MinKev || energyKev > this.MaxKev)
            {
                throw new DoseRateRefusalException(string.Format(
                    CultureInfo.InvariantCulture,
                    DoseRateCoefficients.Text("DoseRateOutsideMatrix",
                        "Dose rate: {0:f1} keV is outside the response matrix ({1:f1}...{2:f1} keV)."),
                    energyKev, this.MinKev, this.MaxKev));
            }

            return FullEfficiency(this.Matrix, energyKev);
        }

        /// <summary>
        /// ПОЛНАЯ эффективность регистрации на энергии линии — сумма строки
        /// матрицы, интерполированной между узлами ТЕМ ЖЕ кодом, что и разбор
        /// (<see cref="ResponseMatrix.Evaluate"/>). Один бин приёмника: перенос
        /// сохраняет площадь, вклады за краем зажимаются в крайний бин, и в
        /// единственный бин ложится вся строка целиком — ровно её сумма.
        /// </summary>
        public static double FullEfficiency(ResponseMatrix matrix, double energyKev)
        {
            double[] one = matrix.Evaluate(energyKev, 1);
            return one.Length > 0 ? one[0] : 0.0;
        }
    }

    /// <summary>
    /// ⛔ ЕДИНСТВЕННОЕ МЕСТО, ГДЕ НОРМИРОВКА СТРОКИ ПРЕВРАЩАЕТСЯ В ДОЗУ
    /// (`AMBER18`, 12.09.2026).
    ///
    /// Что дано. Эффективность — и пиковая, и строка матрицы — нормирована
    /// «на квант, испущенный источником в 4π» (<see cref="ResponseMatrix"/>,
    /// <see cref="EfficiencySimulator.Efficiency"/>). Значит
    /// `отсчёт/с ÷ ε(E)` — это N(E), квантов в секунду, испущенных
    /// источником сцены. Доза же — свойство ПОТОКА в точке: K̇_air =
    /// φ̇ · E · μ_en/ρ. Между N и φ̇ стоит геометрия: φ̇ = N · G, где G —
    /// плотность потока в точке от одного испущенного кванта, 1/см².
    ///
    /// Что считается здесь. G = ⟨1/(4π r²)⟩ по объёму источника, r — от
    /// ЦЕНТРА КРИСТАЛЛА до точки источника, БЕЗ ослабления: у точечного
    /// источника это 1/(4π R²), у сосуда и маринелли — интеграл по телу
    /// (по ρ аналитически, по z квадратурой), у кюветы — квадратура по трём
    /// осям. Сцена строится ТЕМИ ЖЕ правилами, что у симулятора
    /// (`EfficiencySimulator.Build`): расстояния от переднего торца корпуса,
    /// торцевые толщины обвязки, разворот бруска боком к пробе.
    ///
    /// ⚠ ЦЕНА, названная вслух. (1) Ослабление в самой пробе сюда не входит:
    /// N посчитан верно (ε его несёт), а поток в центре от НЕослабляющей
    /// пробы выше настоящего — у объёмной пробы доза ЗАВЫШЕНА на её
    /// самопоглощение (замер П165, `DoseShieldProbe` §3, объёмные пробы
    /// корпуса: нерассеянный поток маринелли на 662 кэВ — 0.85…0.94
    /// неослабленного, оксид лютеция в сосуде на 60 кэВ — 0.24, в среднем по
    /// дозе 0.72); у полевых сцен («на земле», «в лунке») это уже не
    /// проценты, а разы, и там — отказ (`AMBER93`, см. метод). ⛔ (`AMBER117`,
    /// П165) Отказ стоит и НА САМОЙ ПРОБЕ, не только на ярлыке сцены: тот же
    /// грунт, собранный сосудом, проходил с G без ослабления (×17 на 662 кэВ).
    /// Расчёт берёт ослабление нерассеянного потока в пробе
    /// (<see cref="DoseRateSampleTransmission"/>) и ниже
    /// <see cref="DoseRateManager.MinSampleTransmission"/> отказывает словами;
    /// выше порога G прежний, и число не меняется. (2) Точка отсчёта — центр кристалла; у
    /// источника на торце большого кристалла поток по кристаллу меняется в
    /// разы, и «доза в центре» — соглашение. (3) Обвязка и оправа поток не
    /// ослабляют (доли процента у сцинтиллятора). Всё это снимает сцена ПОЛЯ
    /// (`AMBER13` (б), `ISO`): её строка нормируется на ЕДИНИЧНЫЙ ФЛЮЕНС, и
    /// тогда G ≡ 1, а самопоглощения и центра нет по построению.
    ///
    /// ✅ Сцена поля `ISO` (решение Amber 12.09.2026 «Оставь только ISO»;
    /// производитель — полоса П2, потребитель — П6 того же дня): для неё
    /// этот метод возвращает ровно 1.0 — отклик уже на единицу флюенса
    /// (<see cref="ResponseMatrixNormalization.PerUnitFluence"/>), и в самом
    /// расчёте ничего больше не меняется: `отсчёт/с ÷ A_эфф(E) [см²]` есть
    /// плотность потока квант/(см²·с). Прочие виды ICRP (`AP`/`PA`/`ROT`)
    /// не заводятся тем же решением.
    /// </summary>
    public static class DoseRateGeometry
    {
        /// <summary>Шагов квадратуры вдоль оси (и по каждой оси кюветы).</summary>
        const int AxialSteps = 2000;

        const int BoxSteps = 48;

        /// <summary>
        /// Плотность потока в центре кристалла на один квант, испущенный
        /// источником в 4π, **1/см²**. Отказ — на сцене, которой нельзя
        /// поверить: без кристалла, без объёма пробы, с источником в центре
        /// кристалла. У сцены поля `ISO` — ровно 1 (см. выше).
        /// </summary>
        public static double FluencePerPhoton(GeometryModel model, out string note)
        {
            if (model == null)
            {
                throw new DoseRateRefusalException(DoseRateCoefficients.Text(
                    "DoseRateNoGeometryModel", "Dose rate: the curve has no geometry."));
            }

            // Сцена поля: источника нет, отклик — эффективная площадь на
            // единичный флюенс, и множителю здесь взяться неоткуда. ⛔ Ветка
            // стоит ДО разбора формы источника нарочно: в файле поле записано
            // точкой на расстоянии радиуса сферы (`GeometryScenes.Iso`,
            // `pdistance = R`), и общий ход дал бы 1/(4πR²) — множитель,
            // которого у поля нет, — молча и на четыре порядка.
            if (ResponseMatrix.NormalizationOf(model) == ResponseMatrixNormalization.PerUnitFluence)
            {
                note = string.Format(CultureInfo.InvariantCulture,
                    "iso field: response per unit fluence (cm²), G = 1; sphere R = {0:f1} cm (answer independent of it)",
                    model.FieldRadius / GeometryModel.MmPerCm);
                return 1.0;
            }

            // ⛔ (`AMBER93`, П145 24.09.2026) ПОЛЕВАЯ СЦЕНА — ОТКАЗ СЛОВАМИ.
            // «На земле» и «в лунке» (`GeometryScenes.Ground`/`Borehole`) — это
            // грунт на 3…15 пробегов, и среднее 1/(4πr²) по нему БЕЗ ослабления
            // растёт с размером сцены как ln R: у Gamma-1S 63×63 на грунте
            // ρ 1.5 оно в 17.1 / 11.7 / 8.7 раза выше нерассеянного потока на
            // 662 / 1460.8 / 2614.5 кэВ, в лунке — в 8.4 / 5.7 / 4.3 раза;
            // 1 Бк/кг K-40 давал 0.252 нГр/ч кермы против 0.0417 UNSCEAR 2000.
            // Решение Amber 24.09.2026: честная формула (поток с ослаблением
            // грунта, Beck 1972, ICRU 53: Φ = S_v/(2μ)) и мерка по UNSCEAR, а
            // не сойдётся в ~10 % — отказ. НЕ СОШЛАСЬ: честный НЕРАССЕЯННЫЙ
            // поток даёт 0.0216 нГр/ч (0.52 от UNSCEAR) — вторую половину поля
            // несут кванты, рассеянные в грунте, а метод «N·G·Ḣ/φ̇ на линию»
            // их не видит: с матрицей их отсчёты объяснены континуумом линии
            // (перенос сцены ведёт кванты через грунт), по пиковой кривой они
            // идут квантами своих энергий с тем же G. Два пути расходились бы
            // вдвое, и ни один не был бы дозой. Поле меряет сцена ISO — её
            // отклик уже на единицу флюенса (ветка выше). Замер —
            // `DoseFieldProbe`, журнал `handover/handover-2026-09-24-p145-dose.md`.
            if (model.Scene == GeometrySceneKind.Ground || model.Scene == GeometrySceneKind.Borehole)
            {
                throw new DoseRateRefusalException(DoseRateCoefficients.Text(
                    "DoseRateFieldScene",
                    "Dose rate: the curve belongs to a field scene (on the ground or in a borehole)."
                    + " The dose there needs the fluence at the detector together with the photons scattered"
                    + " in the ground, and the point-source factor gives neither: without attenuation it"
                    + " overstates the unscattered fluence 4 to 20 times, and the scattered part (about half"
                    + " the field) is not in it. Compute the dose with an ISO field scene."));
            }

            double zFace, zc;
            GeometryModel g = Frame(model, out zFace, out zc);

            switch (g.SourceType)
            {
                case GeometrySourceType.Point:
                {
                    double r = zc - (zFace - g.PointDistance);
                    if (!(r > 0.0))
                    {
                        throw new DoseRateRefusalException(DoseRateCoefficients.Text(
                            "DoseRateSourceInCrystal",
                            "Dose rate: the point source sits at the crystal centre — the fluence is undefined."));
                    }

                    note = string.Format(CultureInfo.InvariantCulture,
                        "point: R = {0:f3} cm to crystal centre, G = 1/(4πR²)", r);
                    return 1.0 / (4.0 * Math.PI * r * r);
                }

                case GeometrySourceType.Cylinder:
                {
                    double rOut = 0.5 * g.BeakerDiameter;
                    double rIn = Math.Max(0.0, rOut - g.BeakerSideWallThickness);
                    double zTop = zFace - g.BeakerToDetectorDistance - g.BeakerEndWallThickness;
                    double zBottom = zTop - g.SourceHeight;
                    double volume, integral;
                    Revolution(0.0, rIn, zBottom, zTop, zc, out volume, out integral);
                    return Finish(volume, integral, out note,
                        string.Format(CultureInfo.InvariantCulture,
                            "cylinder: r ≤ {0:f3} cm, z {1:f3}…{2:f3} cm from crystal centre",
                            rIn, zBottom - zc, zTop - zc));
                }

                case GeometrySourceType.Marinelli:
                {
                    double rh = 0.5 * g.MarinelliHoleDiameter;
                    double ths = g.MarinelliHoleSideThickness;
                    double the = g.MarinelliHoleEndWallThickness;
                    // (`AMBER282`) Колодец-трапеция — кругом той же площади наружного контура гильзы:
                    // тело вращения здесь держится на осевой симметрии. У круглого — прежнее `rh + ths`.
                    double holeOuter = MarinelliHoleOuterEqualArea(g, rh, ths);
                    double rOut = Math.Max(0.5 * g.MarinelliBeakerDiameter, holeOuter + 0.1);
                    double rSrcOut = Math.Max(holeOuter, rOut - g.MarinelliSideThickness);
                    double hs = g.MarinelliSourceHeight;
                    double hh = g.MarinelliHoleHeight;
                    double zCeiling = zFace - g.MarinelliToDetectorDistance;
                    double cap = Math.Max(0.0, hs - hh);
                    double zSrc0 = zCeiling - the - cap;

                    double v1, i1, v2, i2;
                    // Проба над потолком колодца (под детектором) …
                    Revolution(0.0, holeOuter, zSrc0, zCeiling - the, zc, out v1, out i1);
                    // … и кольцо вокруг колодца.
                    Revolution(holeOuter, rSrcOut, zSrc0, zSrc0 + hs, zc, out v2, out i2);
                    return Finish(v1 + v2, i1 + i2, out note,
                        string.Format(CultureInfo.InvariantCulture,
                            "marinelli: ring {0:f3}…{1:f3} cm, height {2:f3} cm, cap {3:f3} cm",
                            holeOuter, rSrcOut, hs, cap)
                        + (g.HasTrapezoidHole ? "; trapezoid well as an equal-area circle" : ""));
                }

                default:
                {
                    // Прямоугольная кювета (`GeometrySourceType.Box`).
                    double axOut = 0.5 * g.BoxSourceX, ayOut = 0.5 * g.BoxSourceY;
                    double axIn = Math.Max(0.0, axOut - g.BoxSideWallThickness);
                    double ayIn = Math.Max(0.0, ayOut - g.BoxSideWallThickness);
                    double zTop = zFace - g.BoxToDetectorDistance - g.BoxEndWallThickness;
                    double zBottom = zTop - g.BoxSourceHeight;
                    double volume, integral;
                    Box(axIn, ayIn, zBottom, zTop, zc, out volume, out integral);
                    return Finish(volume, integral, out note,
                        string.Format(CultureInfo.InvariantCulture,
                            "box: ±{0:f3} × ±{1:f3} cm, z {2:f3}…{3:f3} cm from crystal centre",
                            axIn, ayIn, zBottom - zc, zTop - zc));
                }
            }
        }

        /// <summary>
        /// Потолок эффективной площади сцены поля, см²: площадь проекции
        /// сферы, описанной вокруг обвязанного детектора (половина диагонали
        /// того же цилиндра, из которого `GeometryScenes.MinFieldRadiusMm`
        /// берёт нижнюю границу радиуса поля). По Коши средняя проекция
        /// выпуклого тела S/4 не больше проекции описанной сферы πr², а
        /// собрать квантов больше, чем на него падает, детектор не может;
        /// у Ø63×63 NaI в обвязке это 73.8 см² при S/4 = 46.8 голого кристалла.
        /// </summary>
        public static double ProjectedAreaBoundCm2(GeometryModel model)
        {
            if (model == null)
            {
                throw new DoseRateRefusalException(DoseRateCoefficients.Text(
                    "DoseRateNoGeometryModel", "Dose rate: the curve has no geometry."));
            }

            double halfDiagonalCm = GeometryScenes.MinFieldRadiusMm(model)
                                    / GeometryScenes.FieldRadiusMargin / GeometryModel.MmPerCm;
            return Math.PI * halfDiagonalCm * halfDiagonalCm;
        }

        /// <summary>
        /// (`AMBER282`) Наружный радиус колодца маринелли со стенкой для тела вращения дозы: у круглого
        /// колодца — `rh + ths` (прежнее выражение до бита), у трапеции — радиус круга той же площади,
        /// что наружный контур гильзы. Перенос (`EfficiencySimulator`) трапецию видит точно; здесь —
        /// приближение, которое сохраняет объём и массу пробы.
        /// </summary>
        static double MarinelliHoleOuterEqualArea(GeometryModel g, double rh, double ths)
        {
            if (!g.HasTrapezoidHole)
            {
                return rh + ths;
            }

            double area = g.TrapezoidHoleArea(ths);
            return area > 0.0 ? Math.Sqrt(area / Math.PI) : rh + ths;
        }

        /// <summary>
        /// Система отсчёта сцены — ТЕМИ ЖЕ правилами, что у симулятора
        /// (`EfficiencySimulator.Build`): сантиметры (`InCentimeters`), ось к
        /// детектору, торец корпуса на `z = zFace` (торцевые толщины обвязки,
        /// с разворотом при боковой постановке; оправа стоит ЗА кристаллом и на
        /// расстояния не влияет), центр кристалла на `z = zc`. Одна на
        /// множитель G и на ослабление в пробе (`AMBER117`), чтобы оба считали
        /// одно тело.
        /// </summary>
        static GeometryModel Frame(GeometryModel model, out double zFace, out double zc)
        {
            GeometryModel g = model.InCentimeters();

            double hc;
            double ax = 0.0, ay = 0.0;
            if (g.Shape == CrystalShape.Box)
            {
                g.CrystalBoxInScene(out ax, out ay, out hc);
            }
            else
            {
                hc = g.CrystalHeight;
            }

            if (!(hc > 0.0))
            {
                throw new DoseRateRefusalException(DoseRateCoefficients.Text(
                    "DoseRateNoCrystal", "Dose rate: the geometry has a crystal of zero depth."));
            }

            double tfr = g.FrontReflectorThickness, tsr = g.SideReflectorThickness;
            double tfc = g.FrontCladdingThickness, tsc = g.SideCladdingThickness;
            double tfg = Math.Max(0.0, g.FrontGapThickness);
            double tsg = Math.Max(0.0, g.SideGapThickness);
            if (g.Facing == GeometryDetectorFacing.Side)
            {
                double t = tfr; tfr = tsr; tsr = t;
                t = tfc; tfc = tsc; tsc = t;
                t = tfg; tfg = tsg; tsg = t;
            }

            zFace = -(tfr + tfg + tfc);
            zc = 0.5 * hc;                     // центр кристалла
            return g;
        }

        // ------------------------------------------------------------------
        // (`AMBER117`, П165 28.09.2026) Ослабление нерассеянного потока в пробе
        // ------------------------------------------------------------------

        /// <summary>Шагов по косинусу у тел вращения (сосуд, маринелли).</summary>
        const int TransmissionPolarSteps = 4000;

        /// <summary>У кюветы — шагов по косинусу и по азимуту в четверти (симметрия).</summary>
        const int TransmissionBoxPolarSteps = 1000;

        const int TransmissionBoxAzimuthSteps = 24;

        /// <summary>Тело объёмной пробы в системе <see cref="Frame"/> — те же границы, что у G.</summary>
        sealed class SampleBody
        {
            public int Kind;               // 0 — сосуд, 1 — маринелли, 2 — кювета
            public double Zc;
            public double R, Z0, Z1;       // внешнее тело: радиус (сосуд/маринелли), слой по z
            public double Ax, Ay;          // кювета: полуширины
            public double Rin, Zin;        // маринелли: колодец ρ < Rin при z > Zin — не проба
        }

        static SampleBody BodyOf(GeometryModel model)
        {
            if (model == null
                || ResponseMatrix.NormalizationOf(model) == ResponseMatrixNormalization.PerUnitFluence
                || model.SourceType == GeometrySourceType.Point)
            {
                return null;
            }

            double zFace, zc;
            GeometryModel g = Frame(model, out zFace, out zc);
            var b = new SampleBody { Zc = zc };
            switch (g.SourceType)
            {
                case GeometrySourceType.Cylinder:
                    b.Kind = 0;
                    b.R = Math.Max(0.0, 0.5 * g.BeakerDiameter - g.BeakerSideWallThickness);
                    b.Z1 = zFace - g.BeakerToDetectorDistance - g.BeakerEndWallThickness;
                    b.Z0 = b.Z1 - g.SourceHeight;
                    return b;

                case GeometrySourceType.Marinelli:
                {
                    double rh = 0.5 * g.MarinelliHoleDiameter;
                    double ths = g.MarinelliHoleSideThickness;
                    double the = g.MarinelliHoleEndWallThickness;
                    double holeOuter = MarinelliHoleOuterEqualArea(g, rh, ths);     // (`AMBER282`)
                    double rOut = Math.Max(0.5 * g.MarinelliBeakerDiameter, holeOuter + 0.1);
                    double rSrcOut = Math.Max(holeOuter, rOut - g.MarinelliSideThickness);
                    double hs = g.MarinelliSourceHeight;
                    double zCeiling = zFace - g.MarinelliToDetectorDistance;
                    double cap = Math.Max(0.0, hs - g.MarinelliHoleHeight);
                    b.Kind = 1;
                    b.R = rSrcOut;
                    b.Z0 = zCeiling - the - cap;
                    b.Z1 = b.Z0 + hs;
                    b.Rin = holeOuter;
                    b.Zin = zCeiling - the;
                    return b;
                }

                case GeometrySourceType.Box:
                    b.Kind = 2;
                    b.Ax = Math.Max(0.0, 0.5 * g.BoxSourceX - g.BoxSideWallThickness);
                    b.Ay = Math.Max(0.0, 0.5 * g.BoxSourceY - g.BoxSideWallThickness);
                    b.Z1 = zFace - g.BoxToDetectorDistance - g.BoxEndWallThickness;
                    b.Z0 = b.Z1 - g.BoxSourceHeight;
                    return b;

                default:
                    return null;
            }
        }

        /// <summary>
        /// Хорды пробы по лучам из центра кристалла, см, на сетке направлений
        /// равного телесного угла (середины шагов по косинусу, у кюветы — и по
        /// азимуту в четверти). null — пробы нет (точка, поле). Тогда
        /// `∫dV e^{−μl}/(4πr²) = (1/4π)∫dΩ (1 − e^{−μL})/μ` — среднее по
        /// направлениям, l — путь в пробе от точки до центра кристалла: у
        /// выпуклого тела без колодца и у маринелли (колодец выпуклый и
        /// содержит центр) луч пересекает пробу одним отрезком.
        /// </summary>
        internal static double[] SampleChordsOf(GeometryModel model)
        {
            SampleBody b = BodyOf(model);
            if (b == null)
            {
                return null;
            }

            int nc = b.Kind == 2 ? TransmissionBoxPolarSteps : TransmissionPolarSteps;
            int nf = b.Kind == 2 ? TransmissionBoxAzimuthSteps : 1;
            var chords = new double[nc * nf];
            double dc = 2.0 / nc;
            for (int i = 0; i < nc; i++)
            {
                double c = -1.0 + (i + 0.5) * dc;      // косинус к оси ВНИЗ, к пробе
                double s = Math.Sqrt(Math.Max(0.0, 1.0 - c * c));
                for (int j = 0; j < nf; j++)
                {
                    double f = (j + 0.5) * 0.5 * Math.PI / nf;
                    chords[i * nf + j] = Chord(b, c, s * Math.Cos(f), s * Math.Sin(f), s);
                }
            }

            return chords;
        }

        /// <summary>Хорда пробы по лучу `z = Zc − t·c`, `ρ = t·s`.</summary>
        static double Chord(SampleBody b, double c, double dx, double dy, double s)
        {
            double inf = double.PositiveInfinity;
            double t0, t1;
            if (c != 0.0)
            {
                double ta = (b.Zc - b.Z1) / c, tb = (b.Zc - b.Z0) / c;
                t0 = Math.Min(ta, tb);
                t1 = Math.Max(ta, tb);
            }
            else
            {
                if (b.Zc < b.Z0 || b.Zc > b.Z1) return 0.0;
                t0 = -inf;
                t1 = inf;
            }

            t0 = Math.Max(0.0, t0);
            if (b.Kind == 2)
            {
                double tx = Math.Abs(dx) > 0.0 ? b.Ax / Math.Abs(dx) : inf;
                double ty = Math.Abs(dy) > 0.0 ? b.Ay / Math.Abs(dy) : inf;
                t1 = Math.Min(t1, Math.Min(tx, ty));
            }
            else
            {
                t1 = Math.Min(t1, s > 0.0 ? b.R / s : inf);
            }

            if (b.Kind == 1)
            {
                // Выход из колодца (с его стенкой): бок либо потолок.
                double side = s > 0.0 ? b.Rin / s : inf;
                double ceiling = c > 0.0 ? (b.Zc - b.Zin) / c : inf;
                t0 = Math.Max(t0, Math.Min(side, ceiling));
            }

            return Math.Max(0.0, t1 - t0);
        }

        /// <summary>`(1/N)Σ (1 − e^{−μL})/μ` по хордам, см; μ = 0 — средняя хорда.</summary>
        internal static double FluenceIntegralOf(double[] chords, double mu)
        {
            double sum = 0.0;
            foreach (double length in chords)
            {
                if (!(length > 0.0)) continue;
                double x = mu * length;
                sum += x > 1e-8 ? (1.0 - Math.Exp(-x)) / mu : length * (1.0 - 0.5 * x);
            }

            return sum / chords.Length;
        }

        /// <summary>
        /// `∫dV e^{−μl}/(4πr²)` по пробе, см (при μ = 0 это G·V); NaN — пробы нет.
        /// Для пробы и её сверки с независимым счётом (`DoseShieldProbe` §3).
        /// </summary>
        public static double SampleFluenceIntegral(GeometryModel model, double muPerCm)
        {
            double[] chords = SampleChordsOf(model);
            return chords == null ? double.NaN : FluenceIntegralOf(chords, muPerCm);
        }

        static double Finish(double volume, double integral, out string note, string what)
        {
            if (!(volume > 0.0))
            {
                throw new DoseRateRefusalException(DoseRateCoefficients.Text(
                    "DoseRateNoSampleVolume",
                    "Dose rate: the sample in the geometry has no volume — there is nothing to average the fluence over."));
            }

            double g = integral / volume;
            note = string.Format(CultureInfo.InvariantCulture,
                "{0}, V = {1:f3} cm³, G = <1/(4πr²)> = {2:e4} 1/cm²", what, volume, g);
            return g;
        }

        /// <summary>
        /// Тело вращения ρ ∈ [ρ0, ρ1], z ∈ [z0, z1] вокруг оси сцены; точка
        /// отсчёта на оси в z = zc. Объём и ∫ dV / (4π r²): по ρ — аналитически
        /// (∫ ρ dρ / (2(ρ² + d²)) = ¼ ln((ρ1² + d²)/(ρ0² + d²))), по z —
        /// серединная квадратура.
        /// </summary>
        static void Revolution(double r0, double r1, double z0, double z1, double zc,
                               out double volume, out double integral)
        {
            volume = 0.0;
            integral = 0.0;
            if (!(r1 > r0) || !(z1 > z0))
            {
                return;
            }

            volume = Math.PI * (r1 * r1 - r0 * r0) * (z1 - z0);
            double dz = (z1 - z0) / AxialSteps;
            double sum = 0.0;
            for (int i = 0; i < AxialSteps; i++)
            {
                double d = z0 + (i + 0.5) * dz - zc;
                double d2 = d * d;
                sum += 0.25 * Math.Log((r1 * r1 + d2) / (r0 * r0 + d2));
            }

            integral = sum * dz;
        }

        /// <summary>Кювета |x| ≤ ax, |y| ≤ ay, z ∈ [z0, z1]; та же величина квадратурой по трём осям.</summary>
        static void Box(double ax, double ay, double z0, double z1, double zc,
                        out double volume, out double integral)
        {
            volume = 0.0;
            integral = 0.0;
            if (!(ax > 0.0) || !(ay > 0.0) || !(z1 > z0))
            {
                return;
            }

            volume = 4.0 * ax * ay * (z1 - z0);
            int nz = AxialSteps / 4;
            double dx = 2.0 * ax / BoxSteps, dy = 2.0 * ay / BoxSteps, dz = (z1 - z0) / nz;
            double sum = 0.0;
            for (int k = 0; k < nz; k++)
            {
                double d = z0 + (k + 0.5) * dz - zc;
                double d2 = d * d;
                for (int i = 0; i < BoxSteps; i++)
                {
                    double x = -ax + (i + 0.5) * dx;
                    for (int j = 0; j < BoxSteps; j++)
                    {
                        double y = -ay + (j + 0.5) * dy;
                        sum += 1.0 / (4.0 * Math.PI * (x * x + y * y + d2));
                    }
                }
            }

            integral = sum * dx * dy * dz;
        }
    }

    /// <summary>
    /// (`AMBER117`, П165 28.09.2026) ОСЛАБЛЕНИЕ НЕРАССЕЯННОГО ПОТОКА В САМОЙ
    /// ПРОБЕ по энергии: `a(E) = ∫dV e^{−μ(E)l}/(4πr²) ÷ ∫dV/(4πr²)`, l — путь
    /// в пробе от точки до центра кристалла, μ — вещества пробы
    /// (<see cref="GeometryMaterial.LinearAttenuation"/>).
    ///
    /// Зачем. Множитель дозы G (<see cref="DoseRateGeometry.FluencePerPhoton"/>)
    /// считается БЕЗ ослабления, и у толстой пробы это не проценты: грунт,
    /// собранный сосудом `Cylinder` (сцена «нет»), проходил с G = 4.6024e-6 —
    /// ×17 к нерассеянному потоку на 662 кэВ (`a` = 0.058), а отказ полевым
    /// сценам (`AMBER93`) стоял на ЯРЛЫКЕ сцены. Теперь расчёт судит ту же
    /// физику по самой пробе (<see cref="DoseRateManager.MinSampleTransmission"/>).
    ///
    /// Таблица по ln E на области входа — считается один раз при сборке входа;
    /// между узлами — линейно по ln E (у K-краёв вещества пробы край
    /// сглаживается на шаг сетки — для порога отказа это не важно).
    /// </summary>
    public sealed class DoseRateSampleTransmission
    {
        /// <summary>Узлов таблицы по ln E.</summary>
        const int Nodes = 192;

        readonly double[] logKev;

        readonly double[] values;

        DoseRateSampleTransmission(double[] logKev, double[] values)
        {
            this.logKev = logKev;
            this.values = values;
        }

        /// <summary>
        /// Таблица для кривой с геометрией <paramref name="model"/> на
        /// [<paramref name="minKev"/>, <paramref name="maxKev"/>]; null — пробы
        /// нет (точка, сцена поля) либо у неё нет объёма.
        /// </summary>
        public static DoseRateSampleTransmission Of(GeometryModel model, double minKev, double maxKev)
        {
            double[] chords = DoseRateGeometry.SampleChordsOf(model);
            if (chords == null)
            {
                return null;
            }

            double free = DoseRateGeometry.FluenceIntegralOf(chords, 0.0);
            if (!(free > 0.0))
            {
                return null;
            }

            double lo = Math.Log(Math.Max(1.0, Math.Min(minKev, maxKev)));
            double hi = Math.Log(Math.Max(1.0, Math.Max(minKev, maxKev)));
            int n = hi > lo ? Nodes : 1;
            var logKev = new double[n];
            var values = new double[n];
            for (int i = 0; i < n; i++)
            {
                logKev[i] = n > 1 ? lo + (hi - lo) * i / (n - 1) : lo;
                double mu = model.Source.LinearAttenuation(Math.Exp(logKev[i]));
                values[i] = DoseRateGeometry.FluenceIntegralOf(chords, mu) / free;
            }

            return new DoseRateSampleTransmission(logKev, values);
        }

        /// <summary>a(E), 0..1; за краями таблицы — крайний узел.</summary>
        public double At(double energyKev)
        {
            int n = this.values.Length;
            double x = Math.Log(Math.Max(1.0, energyKev));
            if (n == 1 || x <= this.logKev[0])
            {
                return this.values[0];
            }

            if (x >= this.logKev[n - 1])
            {
                return this.values[n - 1];
            }

            double step = (this.logKev[n - 1] - this.logKev[0]) / (n - 1);
            int k = Math.Min(n - 2, (int)((x - this.logKev[0]) / step));
            double t = (x - this.logKev[k]) / (this.logKev[k + 1] - this.logKev[k]);
            return this.values[k] + t * (this.values[k + 1] - this.values[k]);
        }
    }
}
