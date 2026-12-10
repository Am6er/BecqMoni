using Microsoft.Data.Sqlite;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Threading;

namespace BecquerelMonitor.EfficiencyMaker
{
    /// <summary>
    /// Данные о ВЕЩЕСТВЕ из `matdb.sqlite`: атомные веса, сечения
    /// взаимодействия фотона по каналам, символы элементов.
    ///
    /// Раньше всё это лежало таблицами прямо в исходнике — 92 элемента полного
    /// ослабления и ДЕВЯТЬ элементов парциальных сечений, снятых руками через
    /// веб-форму NIST. Девяти не хватало: `EfficiencySimulator` проверяет, все
    /// ли элементы кристалла имеют парциальные сечения, и без них откатывается
    /// на грубое «фотоэффект = всё, что не комптон», которое завышает канал
    /// поглощения в полтора раза. На этом откате сидели CeBr3, CdTe, CZT и GSO.
    ///
    /// В базе лежит полная поставка NIST XCOM 3.1: сто элементов, пять каналов,
    /// 1 кэВ … 100 ГэВ. Сверено с прежними таблицами перед переносом: парциальные
    /// сечения 1026 значений, худшее расхождение 0.069 %, полное ослабление 840
    /// значений, худшее 0.098 % — то есть округление до четырёх знаков, с
    /// которым числа и вписывали в исходник.
    ///
    /// Запасного пути нет нарочно. `matdb.sqlite` идёт в поставке и лежит в
    /// репозитории; если её нет, считать не по чему, и молчаливый откат на
    /// вшитую копию означал бы расчёт по данным, о происхождении которых никто
    /// уже не скажет.
    /// </summary>
    public static class MaterialDatabase
    {
        /// <summary>Один элемент: сетка энергий и сечения по каналам.</summary>
        public sealed class Element
        {
            /// <summary>Энергии, кэВ, строго по возрастанию.</summary>
            public double[] EnergyKev;

            /// <summary>Атомный вес, г/моль.</summary>
            public double AtomicWeight;

            /// <summary>Каналы, см2/г: 0 когерентное, 1 некогерентное, 2 фотоэффект, 3 пары ядро, 4 пары электрон.</summary>
            public double[][] Channels;

            /// <summary>Сумма каналов, см2/г, — полное ослабление.</summary>
            public double[] Total;

            // --- логарифмы сетки и значений, посчитанные РАЗ при загрузке (`T43`) ---
            //
            // Зачем. Интерполяция здесь лог-логарифмическая, и в прежнем виде она
            // брала ПЯТЬ логарифмов на каждый вызов: от энергии, от двух узлов
            // сетки и от двух значений. Четыре из пяти — от чисел, лежащих в
            // таблице и не меняющихся никогда. Профиль 17.08.2026 (узел 30 кэВ,
            // один поток) показал 22.4 % времени в математике ucrt, и это её
            // главный поставщик: `MassCrossSection` 5.78 % плюс `Interpolate`
            // 3.27 % сверху зовут по пять логарифмов каждый.
            //
            // Теперь на вызов остаётся один логарифм (от энергии) и одна
            // экспонента. Числа те же до последнего разряда: та же функция от
            // того же аргумента, посчитанная раньше по времени.
            //
            // ⚠ Где значение неположительно (канал не открылся — пары ниже
            // 1.022 МэВ), логарифма нет, и в ячейке лежит NaN. Читать её нельзя,
            // и никто не читает: обе интерполяции проверяют САМО значение и на
            // таком участке переходят на линейную ветку.

            /// <summary>Логарифмы энергий сетки.</summary>
            public double[] LogEnergyKev;

            /// <summary>Логарифмы полного ослабления.</summary>
            public double[] LogTotal;

            /// <summary>
            /// Логарифмы каналов В ТОМ ЖЕ ПОРЯДКЕ, что у
            /// <see cref="PhotonProcess"/>: 0 когерентное, 1 некогерентное,
            /// 2 фотоэффект, 3 пары. ⚠ Пары здесь ОДНОЙ строкой — логарифм
            /// СУММЫ ядерного и электронного каналов, потому что спрашивают
            /// именно сумму, а логарифм суммы из логарифмов слагаемых не
            /// собрать.
            /// </summary>
            public double[][] LogChannels;

            /// <summary>
            /// Логарифмы ПОРОГОВОЙ ВЕЛИЧИНЫ ядерного канала рождения пар
            /// (`S121`): log[ σ_ядро(E) / (1 − E₀/E)³ ], E₀ = 1022 кэВ. У узлов
            /// на пороге и ниже — NaN: там делить не на что.
            ///
            /// Зачем отдельный массив. XCOM фитирует пары именно так — не само
            /// сечение, а частное от порогового множителя (документация XCOM,
            /// глава 3): у самого сечения на пороге ноль и бесконечная
            /// производная в лог-лог шкале, а у частного — гладкая функция.
            /// Логарифм берётся раз при загрузке, как и все прочие (`T43`).
            /// </summary>
            public double[] LogPairNuclearShape;

            /// <summary>
            /// То же для канала в поле ЭЛЕКТРОНА (triplet, `S121`): порог
            /// вдвое выше, E₀ = 2044 кэВ, и своя сетка нулей. Каналы держатся
            /// врозь именно из-за разных порогов: у суммы двух пороговых
            /// форм своей пороговой формы нет.
            /// </summary>
            public double[] LogPairElectronShape;
        }

        /// <summary>Порог рождения пары в поле ЯДРА, кэВ (2mₑc²).</summary>
        public const double PairNuclearThresholdKev = 1022.0;

        /// <summary>Порог рождения пары в поле ЭЛЕКТРОНА (triplet), кэВ.</summary>
        public const double PairElectronThresholdKev = 2044.0;

        /// <summary>
        /// Пороговый множитель (1 − E₀/E)³, на который XCOM делит сечение пар
        /// перед подгонкой (`S121`). Ниже порога и на нём — ноль.
        /// </summary>
        public static double PairThresholdShape(double energyKev, double thresholdKev)
        {
            if (!(energyKev > thresholdKev))
            {
                return 0.0;
            }

            double t = 1.0 - thresholdKev / energyKev;
            return t * t * t;
        }

        /// <summary>
        /// Логарифмы σ/(1 − E₀/E)³ по узлам сетки; где сечение или множитель
        /// неположительны — NaN, читать нельзя (см. <see cref="Element"/>).
        /// </summary>
        static double[] PairShapeLogs(double[] energyKev, double[] sigma, double thresholdKev)
        {
            var logs = new double[sigma.Length];
            for (int i = 0; i < sigma.Length; i++)
            {
                double shape = PairThresholdShape(energyKev[i], thresholdKev);
                logs[i] = sigma[i] > 0.0 && shape > 0.0
                    ? Math.Log(sigma[i] / shape) : double.NaN;
            }

            return logs;
        }

        /// <summary>Логарифмы значений; у неположительных — NaN, см. Element.</summary>
        static double[] LogsOf(double[] values)
        {
            var logs = new double[values.Length];
            for (int i = 0; i < values.Length; i++)
            {
                logs[i] = values[i] > 0.0 ? Math.Log(values[i]) : double.NaN;
            }

            return logs;
        }

        /// <summary>
        /// Чем атом отвечает на дырку в K-оболочке. Нужно для вылета
        /// характеристического рентгена: выше K-края квант выбивает электрон
        /// оттуда, атом излучает Kα или Kβ, и этот квант может уйти из
        /// кристалла — событие покидает пик полного поглощения.
        ///
        /// Есть не у всех: у лёгких элементов K-край лежит ниже сетки XCOM
        /// (1 кэВ), да и рентген в килоэлектронвольт поглощается на месте.
        /// </summary>
        public sealed class Fluorescence
        {
            /// <summary>Энергия K-края, кэВ. Ниже неё K-оболочка недоступна.</summary>
            public double KEdgeKev;

            /// <summary>Доля фотопоглощений, приходящаяся на K-оболочку.</summary>
            public double KFraction;

            /// <summary>
            /// Вероятность ответить квантом, а не оже-электроном — по EADL:
            /// сумма `eadl_radiative` по вакансии K, то есть РАСЧЁТ.
            /// </summary>
            public double OmegaK;

            /// <summary>
            /// Она же по ИЗМЕРЕНИЯМ (`fluorescence_yield`, поставка xraylib =
            /// Krause ORNL-5399 с заменами Campbell-2009 и опытами 2021 года).
            /// Ноль — измерения на этот элемент нет.
            ///
            /// Держится отдельным полем, а не подменяет <see cref="OmegaK"/>,
            /// потому что расчёт и измерение расходятся не случайно, а
            /// систематикой: на Z = 20…35 EADL занижен на 4–9 % (Fe 0.948,
            /// Cu 0.956, Zn 0.959 от измеренного), выше Z = 50 сходится на
            /// 0.3–0.5 % (I 1.004, Cs 1.005). Выбор делает расчёт, а не
            /// загрузчик — `database/omega-vs-measurement-2026-08-09.md`.
            /// </summary>
            public double OmegaKMeasured;

            /// <summary>
            /// Выход, которым считать: измеренный, если он есть, иначе EADL.
            /// Разделено так, чтобы ключ расчёта переключал ОДНО место.
            /// </summary>
            public double Omega(bool measured)
            {
                return measured && this.OmegaKMeasured > 0.0
                    ? this.OmegaKMeasured
                    : this.OmegaK;
            }

            /// <summary>Энергии линий, кэВ: Kα1, Kα2, Kβ.</summary>
            public double[] LineKev;

            /// <summary>Веса линий, в сумме единица.</summary>
            public double[] LineWeight;

            /// <summary>
            /// ⛔ (`A60`) L-СЕРИЯ: края, выходы и линии трёх подоболочек
            /// L1, L2, L3 — по порядку, как в EADL (вакансии 3, 5, 6).
            ///
            /// Зачем отдельно от K. Вылет L-рентгена — не поправка к K, а свой
            /// канал: он открывается на энергиях, где K-оболочка ещё закрыта, и
            /// у тяжёлых элементов уносит заметно. У иода L-линии 3.5…5.2 кэВ
            /// при выходах 0.043 / 0.085 / 0.086; у свинца 9.2…15.2 кэВ при
            /// 0.098 / 0.404 / 0.352 — а K-край свинца лежит на 88 кэВ, то есть
            /// ниже него ЕДИНСТВЕННЫЙ канал флуоресценции — этот.
            ///
            /// Подоболочки держатся врозь, а не сводятся к одной «L» с
            /// эффективным выходом: их доли в фотопоглощении зависят от энергии
            /// каждая по-своему (EPICS2017 даёт их отдельными таблицами), и
            /// усреднение пришлось бы делать по энергии, которой на момент
            /// загрузки ещё нет.
            /// </summary>
            public double[] LEdgeKev;

            /// <summary>Выход флуоресценции подоболочек L1, L2, L3 (EADL).</summary>
            public double[] OmegaL;

            /// <summary>
            /// (`M9`, П23 12.09.2026) ТЕ ЖЕ выходы L1, L2, L3 из ПОСТАВКИ —
            /// `fluorescence_yield`, `source = 'xraylib'` (Krause ORNL-5399 с
            /// заменами Campbell-2009 по L1). null — у элемента поставки нет
            /// (Z &lt; 12: у xraylib L-серия начинается с магния), и тогда
            /// <see cref="OmegaLAt"/> отдаёт EADL и на включённом ключе — у
            /// таких элементов ω_L ≲ 1e-3 и L-линии ниже 0.1 кэВ, различать
            /// нечего; проба `LYieldProbe` такой откат называет поимённо.
            ///
            /// Отдельным полем, а не подменой <see cref="OmegaL"/>, по тому
            /// же доводу, что <see cref="OmegaKMeasured"/>: расчёт и поставка
            /// расходятся систематикой (~~`N17`~~: ω_L1 у EADL занижен вдвое
            /// на тяжёлых — W 0.069 против 0.130, Pb 0.098 против 0.128),
            /// и выбор делает расчёт ключом
            /// (<see cref="EfficiencySimulator.LYieldSupply"/>), а не загрузчик.
            /// </summary>
            public double[] OmegaLSupply;

            /// <summary>
            /// (`M9`) ПЕРЕХОДЫ КОСТЕРА—КРОНИГА f12, f13, f23 по EADL —
            /// суммы `eadl_auger` по (вакансия L1, откуда L2), (L1, L3),
            /// (L2, L3); тем же счётом, что `tools/nucdb/compare_coster_kronig.py`.
            /// Нули — переходов нет (лёгкие элементы). ⚠ Сверка 24.08.2026:
            /// f12 (медиана наша/xraylib 0.99) и f23 (1.07) годны, **f13
            /// систематически завышен** (медиана 1.12, на вольфраме 1.88).
            /// </summary>
            public double[] CkEadl;

            /// <summary>
            /// (`M9`) ТЕ ЖЕ f12, f13, f23 из ПОСТАВКИ xraylib (`coster_kronig`,
            /// таблица, которую заводит `tools/nucdb/import_coster_kronig.py`
            /// — Krause-1979 с заменами, последнее вхождение). null — таблицы в
            /// базе нет или элемента в ней нет; на уровне 2 ключа отсутствие
            /// ТАБЛИЦЫ — отказ (<see cref="MaterialDatabase.HasCosterKronigSupply"/>),
            /// отсутствие элемента — ноль (у xraylib f23 не задан ниже Z = 29,
            /// там переход L2→L3 закрыт).
            /// </summary>
            public double[] CkSupply;

            /// <summary>
            /// (`M9`) Выход подоболочки `li` (0 = L1, 1 = L2, 2 = L3) по уровню
            /// ключа: 0 — EADL (как до 12.09.2026), 1 и 2 — поставка xraylib,
            /// если она есть у элемента. ОДНО место выбора, как у
            /// <see cref="Omega(bool)"/> для K.
            /// </summary>
            public double OmegaLAt(int li, int level)
            {
                if (level > 0 && this.OmegaLSupply != null && li < this.OmegaLSupply.Length
                    && this.OmegaLSupply[li] > 0.0)
                {
                    return this.OmegaLSupply[li];
                }

                return this.OmegaL != null && li < this.OmegaL.Length ? this.OmegaL[li] : 0.0;
            }

            /// <summary>
            /// (`M9`) Переход Костера—Кронига `j` (0 = f12, 1 = f13, 2 = f23)
            /// по уровню ключа: 0 — переходов нет (дырка остаётся на своей
            /// подоболочке, как до 12.09.2026), 1 — EADL, 2 — поставка xraylib.
            /// </summary>
            public double CkAt(int j, int level)
            {
                double[] ck = level == 2 ? this.CkSupply : level == 1 ? this.CkEadl : null;
                return ck != null && j < ck.Length ? ck[j] : 0.0;
            }

            /// <summary>
            /// (`M9`) ПОЛНЫЙ радиационный выход дырки на подоболочке `li` с
            /// учётом переходов Костера—Кронига: ν₃ = ω₃; ν₂ = ω₂ + f23·ω₃;
            /// ν₁ = ω₁ + f12·ν₂ + f13·ω₃. На уровне 0 переходов нет и ν = ω —
            /// ровно прежний счёт.
            /// </summary>
            public double LYield(int li, int level)
            {
                double w3 = this.OmegaLAt(2, level);
                if (li == 2)
                {
                    return w3;
                }

                double w2 = this.OmegaLAt(1, level) + this.CkAt(2, level) * w3;
                if (li == 1)
                {
                    return w2;
                }

                return this.OmegaLAt(0, level) + this.CkAt(0, level) * w2 + this.CkAt(1, level) * w3;
            }

            /// <summary>Энергии линий каждой L-подоболочки, кэВ.</summary>
            public double[][] LineKevL;

            /// <summary>Веса линий каждой L-подоболочки, в сумме единица.</summary>
            public double[][] LineWeightL;

            /// <summary>Есть ли у элемента разобранная L-серия.</summary>
            public bool HasL
            {
                get
                {
                    return this.LEdgeKev != null && this.OmegaL != null
                        && this.LineKevL != null && this.LineWeightL != null;
                }
            }
        }

        /// <summary>
        /// Пооболочечный фотоэффект EPICS2017 (таблицы `epics_photo_*`,
        /// втянуты из Geant4 G4EMLOW — `database/scheme.md`, §5б). Нужен,
        /// чтобы доля K-оболочки зависела от энергии, а не бралась константой
        /// со скачка на крае: у иода она растёт с 0.834 на краю до 0.858 к
        /// 90 кэВ, и константа занижала вылет рентгена тем сильнее, чем выше
        /// энергия кванта.
        ///
        /// Устройство то же, что в G4LivermorePhotoElectricModel: от K-края до
        /// <see cref="lowFromKev"/> — табличные векторы по оболочкам, выше —
        /// шестипараметрические фиты σ(E) = Σ aᵢ/Eⁱ (E в МэВ, σ в барнах),
        /// строки которых КУМУЛЯТИВНЫ: строка 0 — K, последняя — полное
        /// сечение фотоэффекта.
        /// </summary>
        public sealed class PhotoShellModel
        {
            internal double kEdgeKev;
            internal double lowFromKev, highFromKev;
            internal double[] lowK, lowTotal, highK, highTotal;   // a1..a6
            internal double[][] tableE;    // [оболочка][узлы], кэВ
            internal double[][] tableCs;   // барн

            // ⚡ (`A43`, П45) Логарифмы узлов и сечений, посчитанные при
            // загрузке. `InterpTable` брал ПЯТЬ логарифмов на вызов — четыре от
            // чисел таблицы, которые не меняются, и один от энергии, одной на
            // все шестнадцать оболочек прохода; на низком узле это 4 % счёта
            // (профиль 13.09.2026, математика ucrt из `InterpTable` и
            // `LFractions`). Числа те же до бита: та же функция от того же
            // аргумента, посчитанная один раз. Тот же приём, что у
            // <see cref="Element.LogEnergyKev"/> (`T43`).
            internal double[][] logTableE;
            internal double[][] logTableCs;

            /// <summary>Заполнить логарифмы из таблиц — один раз после загрузки.</summary>
            internal void IndexLogs()
            {
                if (this.tableE == null || this.tableCs == null)
                {
                    return;
                }

                this.logTableE = LogsOf(this.tableE);
                this.logTableCs = LogsOf(this.tableCs);
            }

            static double[][] LogsOf(double[][] tables)
            {
                double[][] logs = new double[tables.Length][];
                for (int s = 0; s < tables.Length; s++)
                {
                    double[] t = tables[s];
                    if (t == null)
                    {
                        continue;
                    }

                    double[] l = new double[t.Length];
                    for (int i = 0; i < t.Length; i++)
                    {
                        l[i] = Math.Log(t[i]);
                    }

                    logs[s] = l;
                }

                return logs;
            }

            /// <summary>
            /// Доля фотопоглощений на K-оболочке при энергии кванта
            /// <paramref name="energyKev"/>. Ниже K-края — ноль.
            /// </summary>
            public double KFraction(double energyKev)
            {
                if (!(energyKev > this.kEdgeKev))
                {
                    return 0.0;
                }

                if (energyKev >= this.lowFromKev)
                {
                    bool high = energyKev >= this.highFromKev;
                    double k = EvalFit(high ? this.highK : this.lowK, energyKev);
                    double total = EvalFit(high ? this.highTotal : this.lowTotal, energyKev);
                    if (!(total > 0.0) || !(k > 0.0))
                    {
                        return 0.0;
                    }

                    return k >= total ? 1.0 : k / total;
                }

                // Зазор между K-краем и началом фитов (у иода его нет, у свинца
                // это 88..187 кэВ): табличные векторы по оболочкам, доля — как
                // отношение оболочки K к сумме всех доступных.
                double num = 0.0, den = 0.0;
                double logEnergyKev = Math.Log(energyKev);
                for (int s = 0; s < this.tableE.Length; s++)
                {
                    double v = this.InterpShell(s, energyKev, logEnergyKev);
                    den += v;
                    if (s == 0)
                    {
                        num = v;
                    }
                }

                return den > 0.0 ? Math.Min(1.0, num / den) : 0.0;
            }

            /// <summary>
            /// ⛔ (`A60`) ДОЛЯ ФОТОПОГЛОЩЕНИЙ НА L-ПОДОБОЛОЧКЕ <paramref name="li"/>
            /// (0 = L1, 1 = L2, 2 = L3) при энергии <paramref name="energyKev"/>.
            ///
            /// Считается как доля ОСТАТКА после K, а не отношением табличных
            /// сечений напрямую, и это не педантизм. У K-оболочки в
            /// `epics_photo_subshell` узлов может быть всего два (у иода —
            /// ровно два, от 33.2 кэВ): выше них интерполяция отдаёт крайнее
            /// значение, то есть константу, и знаменатель «сумма по всем
            /// оболочкам» поехал бы вместе с ней. Точный K берётся фитами
            /// (<see cref="KFraction"/>), а таблицы делят только то, что
            /// осталось, — там они полные (73…107 узлов на подоболочку).
            /// </summary>
            /// <summary>
            /// Сечение подоболочки <paramref name="seq"/> по таблице, барн
            /// (`A60`, для диагностики: без него доля 0 неотличима от
            /// «таблицы нет» и от «оболочка закрыта»).
            /// </summary>
            public double ShellCrossSection(int seq, double energyKev)
            {
                if (this.tableE == null || seq < 0 || seq >= this.tableE.Length
                    || this.tableE[seq] == null)
                {
                    return double.NaN;
                }

                return InterpTable(this.tableE[seq], this.tableCs[seq], energyKev);
            }

            /// <summary>Сколько подоболочек в таблице (`A60`).</summary>
            public int ShellCount
            {
                get { return this.tableE != null ? this.tableE.Length : 0; }
            }

            public double LFraction(double energyKev, int li)
            {
                double[] f = this.LFractions(energyKev);
                return f != null && li >= 0 && li < f.Length ? f[li] : 0.0;
            }

            /// <summary>
            /// ⛔ (`A60`) ВСЕ ТРИ ДОЛИ ЗА ОДИН ПРОХОД, С ПАМЯТЬЮ НА ПОСЛЕДНЮЮ
            /// ЭНЕРГИЮ. Это не украшение, а цена счёта.
            ///
            /// Первая редакция звала `LFraction` по разу на подоболочку, а та
            /// каждый раз считала заново и `KFraction`, и сумму `InterpTable`
            /// по всем шестнадцати оболочкам — сорок восемь бинарных поисков с
            /// логарифмами на КАЖДОЕ фотопоглощение. Замер по семи пересчитанным
            /// сценам склада: счёт замедлился в **1.5 раза** (медиана; от 1.20
            /// у сосудных сцен до 1.59 у `AS80_lu_front`). Столько же стоило бы
            /// и человеку, считающему матрицу из формы приложения.
            ///
            /// Числа от этого не меняются: та же арифметика, посчитанная один
            /// раз вместо трёх, и запомненная до смены энергии.
            /// </summary>
            public double[] LFractions(double energyKev)
            {
                if (this.tableE == null || this.tableE.Length < 4)
                {
                    return null;
                }

                // ⛔ (`A104`) ПАМЯТКА ЧИТАЕТСЯ ОДНОЙ ССЫЛКОЙ, А НЕ ДВУМЯ ПОЛЯМИ.
                // Модель лежит в общем на весь процесс кэше
                // (<see cref="photoShells"/>) и потому одна на ВСЕ потоки счёта:
                // прежняя пара полей «энергия» + «массив» писалась ими вразнобой,
                // и читатель ловил энергию своего прохода вместе с массивом
                // ЧУЖОГО. Разбор — <see cref="Memo"/>.
                // ⚡ (`A43`, П45) Памяток НЕСКОЛЬКО, ячейка — по битам энергии.
                // Одна памятка держала только первичную энергию узла, а
                // поглощения характеристических квантов (дискретные линии K/L
                // кристалла — те же несколько энергий снова и снова) и
                // рассеянных квантов выталкивали её по очереди; на низком узле
                // `LFractions` стоила 6–8 % счёта. Каждая ячейка — та же
                // неизменяемая памятка одной ссылкой (`A104`), что и прежде.
                Memo[] memos = this.lastFracs;
                int slot = MemoSlot(energyKev);
                Memo memo = memos[slot];
                if (memo != null && memo.EnergyKev == energyKev)
                {
                    return memo.Fractions;
                }

                double rest = 1.0 - this.KFraction(energyKev);
                double[] result = new double[3];
                if (rest > 0.0)
                {
                    double den = 0.0;
                    double logEnergyKev = Math.Log(energyKev);
                    for (int s = 1; s < this.tableE.Length; s++)
                    {
                        double v = this.InterpShell(s, energyKev, logEnergyKev);
                        if (v > 0.0)
                        {
                            den += v;
                            if (s <= 3)
                            {
                                result[s - 1] = v;
                            }
                        }
                    }

                    if (den > 0.0)
                    {
                        for (int i = 0; i < 3; i++)
                        {
                            result[i] = rest * result[i] / den;
                        }
                    }
                    else
                    {
                        for (int i = 0; i < 3; i++)
                        {
                            result[i] = 0.0;
                        }
                    }
                }

                // Публикация — ОДНИМ присваиванием ссылки: оно неделимо, и
                // читатель получает либо прежнюю памятку целиком, либо новую
                // целиком, но никогда половину одной и половину другой.
                memos[slot] = new Memo(energyKev, result);
                return result;
            }

            /// <summary>
            /// ⛔ (`A104`) ПАМЯТКА ПОСЛЕДНЕЙ ЭНЕРГИИ — ОДНИМ НЕИЗМЕНЯЕМЫМ
            /// ОБЪЕКТОМ, и это не вкусовщина.
            ///
            /// <see cref="PhotoShellModel"/> живёт в статическом кэше
            /// <see cref="photoShells"/> — один объект на элемент НА ВЕСЬ
            /// ПРОЦЕСС, — а <see cref="LFractions"/> зовётся из каждого потока
            /// счёта на каждое фотопоглощение. Пока памятка лежала двумя полями
            /// (<c>lastFracEnergy</c> и <c>lastFrac</c>), поток А писал свою
            /// энергию, поток Б следом писал свой массив, и поток А на быстром
            /// пути видел «энергия совпала» вместе с ЧУЖИМ массивом. Дальше
            /// доли L-подоболочек уводили розыгрыш в другую ветвь, число
            /// вызовов <c>Uniform()</c> на историю менялось — и весь поток
            /// случайных чисел узла уходил в сторону.
            ///
            /// Измерено 06.09.2026 (`AS80_point0`, 20 узлов по 20 тыс. историй,
            /// 15 потоков, один и тот же двоичный файл): до правки восемь
            /// прогонов дали СЕМЬ разных матриц, на одном потоке — одну.
            /// Ошибка молчаливая: числа остаются правдоподобными, портится
            /// только воспроизводимость, а на ней стоит вся приёмка правок
            /// (`A101`, `E34`).
            ///
            /// Ссылка присваивается неделимо, поля объекта после создания не
            /// меняются, и значение зависит ТОЛЬКО от энергии — поэтому чужая
            /// памятка с совпавшей энергией так же верна, как своя, и результат
            /// не зависит ни от числа потоков, ни от порядка.
            /// </summary>
            sealed class Memo
            {
                public readonly double EnergyKev;
                public readonly double[] Fractions;

                public Memo(double energyKev, double[] fractions)
                {
                    this.EnergyKev = energyKev;
                    this.Fractions = fractions;
                }
            }

            readonly Memo[] lastFracs = new Memo[64];

            static int MemoSlot(double energyKev)
            {
                ulong bits = (ulong)BitConverter.DoubleToInt64Bits(energyKev);
                bits *= 0x9E3779B97F4A7C15UL;
                return (int)(bits >> 58);       // 6 старших бит → 0..63
            }

            /// <summary>σ(E) = Σ aᵢ/Eⁱ; E в кэВ снаружи, в МэВ внутри.</summary>
            static double EvalFit(double[] a, double energyKev)
            {
                double x = 1000.0 / energyKev;      // 1/E, МэВ⁻¹
                double sum = 0.0, p = x;
                for (int i = 0; i < a.Length; i++)
                {
                    sum += a[i] * p;
                    p *= x;
                }

                return sum;
            }

            /// <summary>
            /// ⚡ (`A43`, П45) Сечение оболочки <paramref name="s"/> по таблице
            /// с ГОТОВЫМИ логарифмами (<see cref="IndexLogs"/>) и логарифмом
            /// энергии, посчитанным вызывающим один раз на проход. Значение
            /// побитово то же, что у <see cref="InterpTable"/>: те же узлы, та
            /// же формула, логарифмы те же — взяты из памяти, а не посчитаны.
            /// Без логарифмов (модель собрана мимо загрузки) — прежний путь.
            /// </summary>
            double InterpShell(int s, double x, double logX)
            {
                double[] grid = this.tableE[s], values = this.tableCs[s];
                double[][] logE = this.logTableE, logCs = this.logTableCs;
                if (logE == null || logCs == null || logE[s] == null || logCs[s] == null)
                {
                    return InterpTable(grid, values, x);
                }

                int n = grid.Length;
                if (n == 0 || x < grid[0])
                {
                    return 0.0;
                }

                if (x >= grid[n - 1])
                {
                    return values[n - 1];
                }

                int lo = 0, hi = n - 1;
                while (hi - lo > 1)
                {
                    int mid = (lo + hi) / 2;
                    if (grid[mid] <= x)
                    {
                        lo = mid;
                    }
                    else
                    {
                        hi = mid;
                    }
                }

                if (!(grid[hi] > grid[lo]))
                {
                    return values[hi];
                }

                double[] logGrid = logE[s], logValues = logCs[s];
                double f = (logX - logGrid[lo]) / (logGrid[hi] - logGrid[lo]);
                if (!(values[lo] > 0.0) || !(values[hi] > 0.0))
                {
                    return values[lo] + f * (values[hi] - values[lo]);
                }

                return Math.Exp(logValues[lo] + f * (logValues[hi] - logValues[lo]));
            }

            /// <summary>
            /// Лог-лог внутри домена таблицы, за краями — ноль слева (оболочка
            /// ещё закрыта) и крайнее значение справа.
            ///
            /// ⚠ ЭТАЛОН: горячий путь идёт через <see cref="InterpShell"/> с
            /// готовыми логарифмами (`A43`, П45); правя одно, править и другое.
            /// </summary>
            static double InterpTable(double[] grid, double[] values, double x)
            {
                int n = grid.Length;
                if (n == 0 || x < grid[0])
                {
                    return 0.0;
                }

                if (x >= grid[n - 1])
                {
                    return values[n - 1];
                }

                int lo = 0, hi = n - 1;
                while (hi - lo > 1)
                {
                    int mid = (lo + hi) / 2;
                    if (grid[mid] <= x)
                    {
                        lo = mid;
                    }
                    else
                    {
                        hi = mid;
                    }
                }

                if (!(grid[hi] > grid[lo]))
                {
                    return values[hi];
                }

                double f = (Math.Log(x) - Math.Log(grid[lo]))
                           / (Math.Log(grid[hi]) - Math.Log(grid[lo]));
                if (!(values[lo] > 0.0) || !(values[hi] > 0.0))
                {
                    return values[lo] + f * (values[hi] - values[lo]);
                }

                return Math.Exp(Math.Log(values[lo]) + f * (Math.Log(values[hi]) - Math.Log(values[lo])));
            }
        }

        /// <summary>
        /// Непропорциональность светового выхода сцинтиллятора: относительный
        /// выход L(E)/E для электрона начальной энергии E, единица на 662 кэВ.
        /// Кривые посчитаны из механистической модели Пейна и лежат в таблице
        /// `scint_electron_light_yield` (tools/nucdb/import_light_yield.py —
        /// там же источники параметров). Это шкала СВЕТА, а не потеря событий:
        /// прибор меряет свет, и события с разным составом электронов дают
        /// разный свет при одной поглощённой энергии (TODO F11).
        /// </summary>
        public sealed class LightYieldCurve
        {
            /// <summary>Имя материала в базе, например «CsI:Tl».</summary>
            public string Material;

            /// <summary>
            /// (`F11` (а), П17) Чем кривая отличается от таблицы базы: пусто —
            /// таблица `scint_electron_light_yield` как есть; иначе — посчитана
            /// в коде из параметров Пейна (<see cref="LightYieldPayne"/>), и
            /// строка называет η, продолжение ниже 1 кэВ и обрыв короткого
            /// трека. Читается пробами и печатается в шапке прогона.
            /// </summary>
            public string Variant = "";

            internal double[] energyKev;   // строго по возрастанию
            internal double[] yieldRel;

            // ⚡ (`A43`, П45) Логарифмы узлов — один раз. Памятка — ОДИН
            // неизменяемый объект одной ссылкой (объект кривой общий на потоки,
            // `A104`); помнит, от какого массива посчитана. `Of` брал три
            // логарифма на каждый вклад света, два — от таблицы. Числа те же:
            // `Math.Log` от того же узла.
            sealed class LogMemo
            {
                public readonly double[] Source, Logs;

                public LogMemo(double[] source)
                {
                    this.Source = source;
                    this.Logs = new double[source.Length];
                    for (int i = 0; i < source.Length; i++)
                    {
                        this.Logs[i] = Math.Log(source[i]);
                    }
                }
            }

            LogMemo logNodes;

            internal double[] LogNodes(double[] e)
            {
                LogMemo m = this.logNodes;
                if (m == null || !ReferenceEquals(m.Source, e))
                {
                    m = new LogMemo(e);
                    this.logNodes = m;
                }

                return m.Logs;
            }

            /// <summary>
            /// Относительный выход для электрона начальной энергии
            /// <paramref name="electronKev"/>. Линейная интерполяция по log E;
            /// за краями сетки — крайние значения (ниже 1 кэВ перенос
            /// электроны всё равно не различает).
            /// </summary>
            public double Of(double electronKev)
            {
                double[] e = this.energyKev;
                int n = e.Length;
                if (!(electronKev > e[0]))
                {
                    return this.yieldRel[0];
                }

                if (electronKev >= e[n - 1])
                {
                    return this.yieldRel[n - 1];
                }

                int lo = 0, hi = n - 1;
                while (hi - lo > 1)
                {
                    int mid = (lo + hi) / 2;
                    if (e[mid] <= electronKev)
                    {
                        lo = mid;
                    }
                    else
                    {
                        hi = mid;
                    }
                }

                double[] le = this.LogNodes(e);
                double f = (Math.Log(electronKev) - le[lo])
                           / (le[hi] - le[lo]);
                return this.yieldRel[lo] + f * (this.yieldRel[hi] - this.yieldRel[lo]);
            }
        }

        /// <summary>
        /// (`F11` (а), П17) РАЗРЯДКА АТОМА ПО EADL: чем закрывается дырка на
        /// подоболочке — квантом (`eadl_radiative`) или оже/Костера—Кронига
        /// электроном (`eadl_auger`), с энергиями и вероятностями на одну
        /// вакансию. Нужна раздельному оже-каскаду света: энергия релаксации
        /// K-дырки (33.17 кэВ у иода) раскладывается по СВОИМ электронам —
        /// KLL 23.7 кэВ, LMM 3.3, MNN 0.5 и десятки долей кэВ, — а не садится
        /// одним куском на фотоэлектрон. Обозначения оболочек EADL: 1=K, 3=L1,
        /// 5=L2, 6=L3, 8=M1… Грузится лениво по одному элементу
        /// (<see cref="RelaxationOf"/>), одна на все потоки, только чтение.
        /// </summary>
        public sealed class Relaxation
        {
            /// <summary>Энергии связи подоболочек, кэВ, по обозначению EADL.</summary>
            internal Dictionary<int, double> bindingKev = new Dictionary<int, double>();

            /// <summary>Переходы на вакансию: [оболочка] → таблица.</summary>
            internal Dictionary<int, Transitions> transitions = new Dictionary<int, Transitions>();

            /// <summary>Подоболочки по убыванию энергии связи — для «на какой оболочке поглотится квант».</summary>
            internal int[] shellsByBinding;
            internal double[] bindingByOrder;

            /// <summary>
            /// ⚡ (`A43`, П45) ТЕ ЖЕ ТАБЛИЦЫ МАССИВАМИ ПО ОБОЗНАЧЕНИЮ EADL.
            /// Каскад (<see cref="EfficiencySimulator"/>, `RelaxationElectrons`)
            /// спрашивает энергию связи и переходы по нескольку раз на каждое
            /// фотопоглощение, и на низком узле поиск по двум словарям стоил
            /// 6 % счёта (профиль 13.09.2026: `Dictionary.TryGetValue` из
            /// `Relaxation.Step` 3.5 %, из `RelaxationElectrons` 2.5 %).
            /// Обозначения EADL — малые целые (K=1 … Q1=61), так что индекс
            /// прямой. Словари остаются источником при загрузке; отсутствующая
            /// подоболочка — ноль и `null`, как отвечали словари.
            /// Числа те же до бита: та же таблица, другой способ найти строку.
            /// </summary>
            internal double[] bindingByShell;
            internal Transitions[] transitionsByShell;

            /// <summary>Заполнить массивы из словарей — один раз после загрузки.</summary>
            internal void IndexByShell()
            {
                int max = 0;
                foreach (int shell in this.bindingKev.Keys)
                {
                    if (shell > max) max = shell;
                }

                foreach (int shell in this.transitions.Keys)
                {
                    if (shell > max) max = shell;
                }

                double[] binding = new double[max + 1];
                Transitions[] byShell = new Transitions[max + 1];
                foreach (KeyValuePair<int, double> pair in this.bindingKev)
                {
                    if (pair.Key >= 0) binding[pair.Key] = pair.Value;
                }

                foreach (KeyValuePair<int, Transitions> pair in this.transitions)
                {
                    if (pair.Key >= 0) byShell[pair.Key] = pair.Value;
                }

                this.bindingByShell = binding;
                this.transitionsByShell = byShell;
            }

            Transitions TransitionsOf(int shell)
            {
                Transitions[] byShell = this.transitionsByShell;
                if (byShell != null)
                {
                    return (uint)shell < (uint)byShell.Length ? byShell[shell] : null;
                }

                Transitions t;
                return this.transitions.TryGetValue(shell, out t) ? t : null;
            }

            internal sealed class Transitions
            {
                // радиационные: кумулятивная вероятность, энергия кванта, откуда пришёл электрон
                internal double[] radCum, radKev;
                internal int[] radFrom;
                internal double radSum;
                // безрадиационные: кумулятивная вероятность (продолжает radSum), энергия электрона, откуда, кто вылетел
                internal double[] augCum, augKev;
                internal int[] augFrom, augEjected;
                internal double augSum;
            }

            /// <summary>Энергия связи подоболочки, кэВ; ноль, если её нет.</summary>
            public double BindingKev(int shell)
            {
                double[] byShell = this.bindingByShell;
                if (byShell != null)
                {
                    return (uint)shell < (uint)byShell.Length ? byShell[shell] : 0.0;
                }

                double b;
                return this.bindingKev.TryGetValue(shell, out b) ? b : 0.0;
            }

            /// <summary>
            /// Подоболочка EADL по энергии связи (кэВ) с допуском 2 % —
            /// для вакансии комптона (`A61`), у которой известна только энергия.
            /// Ноль — не нашлась.
            /// </summary>
            public int ShellByBinding(double bindingKev)
            {
                for (int i = 0; i < this.shellsByBinding.Length; i++)
                {
                    double b = this.bindingByOrder[i];
                    if (Math.Abs(b - bindingKev) <= 0.02 * Math.Max(b, bindingKev))
                    {
                        return this.shellsByBinding[i];
                    }
                }

                return 0;
            }

            /// <summary>
            /// Самая глубокая подоболочка, которую квант энергии
            /// <paramref name="photonKev"/> ещё может ионизовать, — на ней и
            /// считается поглощённым квант каскада, не ведомый переносом (L- и
            /// M-линии в единицы кэВ гаснут в микронах от атома). Ноль — ни
            /// одной (квант мягче всех краёв — садится целиком).
            /// </summary>
            public int AbsorbingShell(double photonKev)
            {
                return this.AbsorbingShell(photonKev, 0);
            }

            /// <summary>
            /// То же, но только среди подоболочек с обозначением EADL БОЛЬШЕ
            /// <paramref name="minShellId"/> (обозначения растут наружу:
            /// K=1, L1=3, L2=5, L3=6, M1=8…) — «M и глубже» при 7.
            /// </summary>
            public int AbsorbingShell(double photonKev, int minShellId)
            {
                for (int i = 0; i < this.shellsByBinding.Length; i++)
                {
                    if (this.shellsByBinding[i] > minShellId && this.bindingByOrder[i] < photonKev)
                    {
                        return this.shellsByBinding[i];
                    }
                }

                return 0;
            }

            /// <summary>
            /// Подоболочка, куда переезжает вакансия после ИЗВЕСТНОГО
            /// радиационного перехода с оболочки <paramref name="shell"/> —
            /// разыгрывается среди радиационных переходов EADL по их
            /// вероятностям. Нужна, когда квант уже разыгран переносом
            /// (`SampleFluorescence`, `CascadeAfterK`) по своей таблице линий и
            /// известна лишь его энергия: берётся переход, ближайший по
            /// энергии, а при <paramref name="lineKev"/> ≤ 0 — случайный.
            /// Ноль — переходов нет.
            /// </summary>
            public int VacancyAfterPhoton(int shell, double lineKev, double u)
            {
                Transitions t = this.TransitionsOf(shell);
                if (t == null || t.radKev == null || t.radKev.Length == 0)
                {
                    return 0;
                }

                if (lineKev > 0.0)
                {
                    int best = 0;
                    double gap = double.MaxValue;
                    for (int i = 0; i < t.radKev.Length; i++)
                    {
                        double d = Math.Abs(t.radKev[i] - lineKev);
                        if (d < gap)
                        {
                            gap = d;
                            best = i;
                        }
                    }

                    return t.radFrom[best];
                }

                double pick = u * t.radSum;
                for (int i = 0; i < t.radCum.Length; i++)
                {
                    if (pick < t.radCum[i])
                    {
                        return t.radFrom[i];
                    }
                }

                return t.radFrom[t.radFrom.Length - 1];
            }

            /// <summary>
            /// (`AMBER274`, физика 30, <see cref="EfficiencySimulator.CascadeCkVacancy"/>) ПЕРЕХОД
            /// КОСТЕРА—КРОНИГА с вакансии <paramref name="shell"/> на подоболочку
            /// <paramref name="toShell"/>, когда переезд уже решён переносом (`LSubshellAfterCk`):
            /// разыгрывается по вероятностям EADL среди безрадиационных переходов вакансии, у которых
            /// электрон приходит с <paramref name="toShell"/> (так EADL пишет L2–L3·X: `from` = L3,
            /// `ejected` = X). <paramref name="kev"/> — энергия электрона, <paramref name="hole"/> —
            /// его дырка. Ложь — таких переходов нет (энергия перехода тогда остаётся невязкой).
            /// </summary>
            public bool CosterKronig(int shell, int toShell, double u, out double kev, out int hole)
            {
                kev = 0.0;
                hole = 0;
                Transitions t = this.TransitionsOf(shell);
                if (t == null || t.augCum == null || t.augCum.Length == 0)
                {
                    return false;
                }

                double sum = 0.0;
                double previous = 0.0;
                for (int i = 0; i < t.augCum.Length; i++)
                {
                    if (t.augFrom[i] == toShell)
                    {
                        sum += t.augCum[i] - previous;
                    }

                    previous = t.augCum[i];
                }

                if (!(sum > 0.0))
                {
                    return false;
                }

                double pick = u * sum;
                double acc = 0.0;
                int last = -1;
                previous = 0.0;
                for (int i = 0; i < t.augCum.Length; i++)
                {
                    double p = t.augCum[i] - previous;
                    previous = t.augCum[i];
                    if (t.augFrom[i] != toShell)
                    {
                        continue;
                    }

                    acc += p;
                    last = i;
                    if (pick < acc)
                    {
                        break;
                    }
                }

                kev = t.augKev[last];
                hole = t.augEjected[last];
                return true;
            }

            /// <summary>Есть ли у подоболочки хоть один переход.</summary>
            public bool HasTransitions(int shell)
            {
                Transitions t = this.TransitionsOf(shell);
                return t != null && (t.radSum + t.augSum) > 0.0;
            }

            /// <summary>
            /// Один шаг разрядки вакансии на <paramref name="shell"/> по числу
            /// <paramref name="u"/> ∈ [0, 1). Радиационный переход — квант
            /// энергии <paramref name="kev"/>, <paramref name="from"/> — новая
            /// вакансия, <paramref name="ejected"/> = 0; оже — электрон
            /// энергии <paramref name="kev"/> и ДВЕ новые вакансии. Возврат
            /// false — переходов нет либо выпал «остаток» (Σ вероятностей EADL
            /// < 1 на 10⁻⁶): дырка садится на месте своей энергией связи.
            /// При <paramref name="nonRadiativeOnly"/> розыгрыш идёт только по
            /// безрадиационным (радиационный исход уже решён переносом как «нет»).
            /// </summary>
            public bool Step(int shell, double u, bool nonRadiativeOnly,
                             out bool radiative, out double kev, out int from, out int ejected)
            {
                radiative = false;
                kev = 0.0;
                from = 0;
                ejected = 0;
                Transitions t = this.TransitionsOf(shell);
                if (t == null)
                {
                    return false;
                }

                double total = nonRadiativeOnly ? t.augSum : t.radSum + t.augSum;
                if (!(total > 0.0))
                {
                    return false;
                }

                double pick = u * total;
                if (!nonRadiativeOnly && t.radCum != null && pick < t.radSum)
                {
                    for (int i = 0; i < t.radCum.Length; i++)
                    {
                        if (pick < t.radCum[i])
                        {
                            radiative = true;
                            kev = t.radKev[i];
                            from = t.radFrom[i];
                            return true;
                        }
                    }
                }

                if (t.augCum == null)
                {
                    return false;
                }

                double base0 = nonRadiativeOnly ? 0.0 : t.radSum;
                for (int i = 0; i < t.augCum.Length; i++)
                {
                    if (pick < base0 + t.augCum[i])
                    {
                        kev = t.augKev[i];
                        from = t.augFrom[i];
                        ejected = t.augEjected[i];
                        return true;
                    }
                }

                // хвост округления: последний оже-переход
                int last = t.augCum.Length - 1;
                kev = t.augKev[last];
                from = t.augFrom[last];
                ejected = t.augEjected[last];
                return true;
            }
        }

        static readonly object Gate = new object();
        static Dictionary<int, Element> elements;
        static Dictionary<int, double> atomicMass;
        static Dictionary<int, string> symbols;
        static Dictionary<int, Fluorescence> fluorescence;
        static bool hasCosterKronigSupply;

        /// <summary>
        /// (`M9`) Есть ли в базе таблица `coster_kronig` (переходы
        /// Костера—Кронига поставки xraylib). Уровень 2 ключа
        /// <see cref="EfficiencySimulator.LYieldSupply"/> без неё ОТКАЗЫВАЕТ
        /// (<see cref="EfficiencySimulator.EnsureBuilt"/>): молчаливый откат
        /// на EADL дал бы матрицу с клеймом `lys=2` и числами уровня 1 —
        /// ровно беда `A77`/`T114`.
        /// </summary>
        public static bool HasCosterKronigSupply
        {
            get
            {
                Load();
                return hasCosterKronigSupply;
            }
        }
        static readonly Dictionary<int, PhotoShellModel> photoShells =
            new Dictionary<int, PhotoShellModel>();
        static readonly Dictionary<string, LightYieldCurve> lightYields =
            new Dictionary<string, LightYieldCurve>();
        static readonly Dictionary<int, Relaxation> relaxations =
            new Dictionary<int, Relaxation>();

        /// <summary>Атомные массы, г/моль, по Z. Ключ есть у всех ста элементов.</summary>
        public static Dictionary<int, double> AtomicMass
        {
            get
            {
                Load();
                return atomicMass;
            }
        }

        public static bool TryGet(int z, out Element element)
        {
            Load();
            return elements.TryGetValue(z, out element);
        }

        /// <summary>Ответ атома на дырку в K-оболочке; null, если данных нет.</summary>
        public static Fluorescence FluorescenceOf(int z)
        {
            Load();
            Fluorescence value;
            return fluorescence.TryGetValue(z, out value) ? value : null;
        }

        public static bool Has(int z)
        {
            Load();
            return elements.ContainsKey(z);
        }

        /// <summary>Символ элемента по Z или его номер строкой, если такого нет.</summary>
        public static string SymbolOf(int z)
        {
            Load();
            string symbol;
            return symbols.TryGetValue(z, out symbol)
                ? symbol
                : z.ToString(CultureInfo.InvariantCulture);
        }

        public static int ZOf(string symbol)
        {
            Load();
            foreach (KeyValuePair<int, string> pair in symbols)
            {
                // Без учёта регистра: хранение каноническое, но формулы веществ
                // исторически писались и «TI», и «Ti» — регистр не должен
                // молча превращать элемент в «не найден».
                if (string.Equals(pair.Value, symbol, StringComparison.OrdinalIgnoreCase))
                {
                    return pair.Key;
                }
            }

            return 0;
        }

        /// <summary>Каноническое написание символа: «TI» и «ti» → «Ti».</summary>
        static string CanonicalSymbol(string symbol)
        {
            if (string.IsNullOrEmpty(symbol))
            {
                return symbol;
            }

            return char.ToUpperInvariant(symbol[0])
                + (symbol.Length > 1 ? symbol.Substring(1).ToLowerInvariant() : "");
        }

        /// <summary>
        /// Пооболочечный фотоэффект элемента; null, если в базе нет строки
        /// `epics_photo_meta` для этого Z. Грузится лениво и по одному
        /// элементу: таблица `epics_photo_subshell` — 370 тысяч строк на сто
        /// элементов, а нужны из них только элементы кристалла.
        /// </summary>
        public static PhotoShellModel PhotoShellOf(int z)
        {
            lock (Gate)
            {
                PhotoShellModel cached;
                if (photoShells.TryGetValue(z, out cached))
                {
                    return cached;
                }

                PhotoShellModel model = LoadPhotoShell(z);
                photoShells[z] = model;
                return model;
            }
        }

        /// <summary>
        /// Кривая светового выхода по имени материала базы («CsI:Tl»); null,
        /// если строк нет — тогда шкала считается пропорциональной. Грузится
        /// лениво и кэшируется, включая отрицательный ответ.
        /// </summary>
        public static LightYieldCurve LightYieldOf(string material)
        {
            lock (Gate)
            {
                LightYieldCurve cached;
                if (lightYields.TryGetValue(material, out cached))
                {
                    return cached;
                }

                LightYieldCurve curve = LoadLightYield(material);
                lightYields[material] = curve;
                return curve;
            }
        }

        /// <summary>Обёртка отказа (`A89`), см. <see cref="Refuse"/>.</summary>
        static LightYieldCurve LoadLightYield(string material)
        {
            try
            {
                return LoadLightYieldTable(material);
            }
            catch (FileNotFoundException)
            {
                throw;
            }
            catch (Exception ex)
            {
                throw Refuse("кривая световыхода «" + material + "»", DatabasePath(), ex);
            }
        }

        static LightYieldCurve LoadLightYieldTable(string material)
        {
            string path = DatabasePath();
            if (!File.Exists(path))
            {
                throw new FileNotFoundException(
                    "matdb.sqlite не найдена рядом с программой: " + path, path);
            }

            List<double> energies = new List<double>();
            List<double> yields = new List<double>();
            using (SqliteConnection connection = new SqliteConnection(
                MaterialDatabase.ReadOnlyConnection(path, true)))
            {
                connection.Open();
                using (SqliteCommand command = connection.CreateCommand())
                {
                    command.CommandText =
                        "select energy_kev, yield_rel from scint_electron_light_yield" +
                        " where material = $m order by energy_kev";
                    command.Parameters.AddWithValue("$m", material);
                    using (SqliteDataReader reader = command.ExecuteReader())
                    {
                        while (reader.Read())
                        {
                            energies.Add(reader.GetDouble(0));
                            yields.Add(reader.GetDouble(1));
                        }
                    }
                }
            }

            if (energies.Count < 2)
            {
                return null;
            }

            return new LightYieldCurve
            {
                Material = material,
                energyKev = energies.ToArray(),
                yieldRel = yields.ToArray(),
            };
        }

        /// <summary>
        /// (`F11` (а), П17) КРИВАЯ СВЕТА, ПОСЧИТАННАЯ В КОДЕ из параметров
        /// Пейна (`scint_npsm_params`, строка `is_default = 1`) и тормозной
        /// способности ESTAR (`estar_collision_stopping`) — тем же алгоритмом,
        /// что `tools/nucdb/import_light_yield.py` (модель Payne III, ур. 3;
        /// L(E) = ∫₀^E l(S(E')) dE', трапеции по лог-сетке 500 точек на декаду,
        /// нормировка на 661.657 кэВ). Без продолжения и обрыва воспроизводит
        /// таблицу базы (контроль — `LightScaleProbe --curve=`).
        ///
        /// Три отличия от таблицы, каждое под своим рычагом:
        ///
        /// * <paramref name="etaOverride"/> > 0 — η вместо табличного (решение
        ///   Amber 11.09.2026: η перекалибровать по 1.12 на 10 кэВ ключом, а не
        ///   записью в базу — `database-writes-through-amber`);
        /// * <paramref name="subKevExtension"/> — интеграл идёт от 10 эВ, а не
        ///   от 1 кэВ: ниже 1 кэВ тормозная способность продолжена формой
        ///   Joy — Luo (Scanning 11 (1989) 176: S ∝ (1/E)·ln(1.166·(E + 0.85·J)/J),
        ///   J — средний потенциал ионизации вещества из `star_materials`),
        ///   сшитой с ESTAR на 1 кэВ множителем; ниже максимума формы (~56 эВ у
        ///   NaI) S держится постоянной. В таблице базы отрезок 0…1 кэВ был
        ///   приближён постоянным l(S(1 кэВ)) — «ESTAR обрезан на 1 кэВ»;
        /// * <paramref name="trackEndKev"/> > 0 — обрыв КОРОТКОГО трека:
        ///   выход умножается на q(E) = 1/(1 + (E_q/E)^p) по НАЧАЛЬНОЙ энергии
        ///   трека (<paramref name="trackEndPower"/> = p; до физики 25 p ≡ 2).
        ///   Кривая Пейна калибрована по электронным данным SLYNCI от единиц кэВ
        ///   и ниже — экстраполяция, тогда как K-dip-спектроскопия (Khodyuk
        ///   2010) меряет ровно изолированный короткий трек (фотоэлектрон
        ///   E − E_K) и даёт ему МЕНЬШЕ света. E_q и p калибруются по ФОРМЕ
        ///   фотонного провала у K-края иода (`EfficiencySimulator.LightTrackEndKev`,
        ///   `S198`, П180: рис. 6 Ходюка, −0.89 % к 33.0 кэВ с минимумом на
        ///   34.5…35.0 кэВ).
        ///   ⚠ Множитель на НАЧАЛЬНУЮ энергию, а не на остаток вдоль трека,
        ///   нарочно: конец длинного трека уже сидит в подгонке Пейна по
        ///   SLYNCI, а вариант «по остатку» (прототип П17) гасил 10…20 кэВ
        ///   впятеро сильнее, чем углублял провал.
        ///
        /// null — у материала нет строки параметров или тормозной (германий,
        /// CZT; LaBr3:Ce и CeBr3 — только БЕЗ <paramref name="computedStopping"/>: с ним,
        /// а это умолчание склада, их кривая считается из той же базы, ниже).
        ///
        /// (`F11` (г), П44 13.09.2026) <paramref name="computedStopping"/> —
        /// ключ <see cref="EfficiencySimulator.ElectronAnyMaterial"/>: у
        /// сцинтиллятора БЕЗ таблицы NIST `estar_collision_stopping` (LaBr₃:Ce,
        /// CeBr₃ — ESTAR их не знает) тормозная способность считается из
        /// базы тем же алгоритмом ESTAR (<see cref="EstarCalculator.Stopping"/>
        /// по составу <see cref="ElectronData.CompoundByName"/>, I по Брэггу),
        /// J для Joy — Luo — то же I. У CsI и NaI таблица NIST есть, и ключ
        /// их не трогает: кривые склада побитово прежние.
        /// </summary>
        public static LightYieldCurve LightYieldPayne(string material, double etaOverride,
                                                      bool subKevExtension, double trackEndKev,
                                                      bool computedStopping = false,
                                                      double trackEndPower = 2.0)
        {
            string key = material + "|payne|"
                + etaOverride.ToString("R", CultureInfo.InvariantCulture) + "|"
                + (subKevExtension ? "1" : "0") + "|"
                + trackEndKev.ToString("R", CultureInfo.InvariantCulture)
                + "|p" + trackEndPower.ToString("R", CultureInfo.InvariantCulture)
                + (computedStopping ? "|ecomp" : "");
            lock (Gate)
            {
                LightYieldCurve cached;
                if (lightYields.TryGetValue(key, out cached))
                {
                    return cached;
                }

                LightYieldCurve curve;
                try
                {
                    curve = LoadLightYieldPayne(material, etaOverride, subKevExtension, trackEndKev,
                                                computedStopping, trackEndPower);
                }
                catch (FileNotFoundException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    throw Refuse("кривая световыхода Пейна «" + material + "»", DatabasePath(), ex);
                }

                lightYields[key] = curve;
                return curve;
            }
        }

        /// <summary>Имя готового вещества ESTAR по имени сцинтиллятора.</summary>
        static string StarNameOf(string material)
        {
            if (material.StartsWith("NaI", StringComparison.Ordinal)) return "SODIUM IODIDE";
            if (material.StartsWith("CsI", StringComparison.Ordinal)) return "CESIUM IODIDE";
            return null;
        }

        static LightYieldCurve LoadLightYieldPayne(string material, double etaOverride,
                                                   bool subKevExtension, double trackEndKev,
                                                   bool computedStopping, double trackEndPower)
        {
            string path = DatabasePath();
            if (!File.Exists(path))
            {
                throw new FileNotFoundException(
                    "matdb.sqlite не найдена рядом с программой: " + path, path);
            }

            string starName = StarNameOf(material);
            // (`F11` (г), П44) Соединение без таблицы NIST: тормозная из базы
            // по составу — только под ключом; без него, как было, null.
            EstarCalculator.Compound computed = null;
            if (starName == null)
            {
                if (!computedStopping)
                {
                    return null;
                }

                int colon = material.IndexOf(':');
                computed = ElectronData.CompoundByName(colon > 0 ? material.Substring(0, colon) : material);
                if (computed == null)
                {
                    return null;
                }
            }

            double eta = 0.0, ons = 0.0, trap = 0.0, birks = 0.0;
            double density = 0.0, potentialEv = 0.0;
            bool haveParams = false;
            List<double> estarKev = new List<double>();
            List<double> estarCm = new List<double>();
            using (SqliteConnection connection = new SqliteConnection(
                MaterialDatabase.ReadOnlyConnection(path, true)))
            {
                connection.Open();
                using (SqliteCommand command = connection.CreateCommand())
                {
                    command.CommandText =
                        "select eta_eh, dedx_ons_mev_cm, dedx_trap_mev_cm, dedx_birks_mev_cm" +
                        " from scint_npsm_params where material = $m and is_default = 1";
                    command.Parameters.AddWithValue("$m", material);
                    using (SqliteDataReader reader = command.ExecuteReader())
                    {
                        if (reader.Read())
                        {
                            haveParams = true;
                            eta = reader.GetDouble(0);
                            ons = reader.GetDouble(1);
                            trap = reader.GetDouble(2);
                            birks = reader.GetDouble(3);
                        }
                    }
                }

                if (!haveParams)
                {
                    return null;
                }

                int starId = -1;
                if (computed == null)
                {
                    using (SqliteCommand command = connection.CreateCommand())
                    {
                        command.CommandText =
                            "select id, density_g_cm3, potential_ev from star_materials where name = $n";
                        command.Parameters.AddWithValue("$n", starName);
                        using (SqliteDataReader reader = command.ExecuteReader())
                        {
                            if (reader.Read())
                            {
                                starId = reader.GetInt32(0);
                                density = reader.GetDouble(1);
                                potentialEv = reader.GetDouble(2);
                            }
                        }
                    }

                    if (starId < 0)
                    {
                        return null;
                    }

                    using (SqliteCommand command = connection.CreateCommand())
                    {
                        command.CommandText =
                            "select energy_mev, collision_mev_cm2_g from estar_collision_stopping" +
                            " where material_star_id = " + starId.ToString(CultureInfo.InvariantCulture) +
                            " order by energy_mev";
                        using (SqliteDataReader reader = command.ExecuteReader())
                        {
                            while (reader.Read())
                            {
                                estarKev.Add(reader.GetDouble(0) * 1000.0);
                                estarCm.Add(reader.GetDouble(1) * density);
                            }
                        }
                    }
                }
            }

            if (computed != null)
            {
                // (`F11` (г), П44) Тормозная способность соединения — счётом
                // ESTAR из базы на его собственной сетке (113 точек от 1 кэВ),
                // плотность — та, с которой считается пробег того же вещества.
                double[] energyMev, collision, radiative;
                EstarCalculator.Stopping(computed, out energyMev, out collision, out radiative,
                                         out potentialEv);
                density = computed.DensityGCm3;
                for (int i = 0; i < energyMev.Length; i++)
                {
                    estarKev.Add(energyMev[i] * 1000.0);
                    estarCm.Add(collision[i] * density);
                }
            }

            if (estarKev.Count < 2)
            {
                return null;
            }

            if (etaOverride > 0.0)
            {
                eta = etaOverride;
            }

            ValidatePayneParameters(eta, ons, trap, birks, potentialEv, subKevExtension);
            double[] eKev = estarKev.ToArray();
            double[] sCm = estarCm.ToArray();

            // Форма Joy — Luo ниже 1 кэВ, сшитая с ESTAR на 1 кэВ; ниже своего
            // максимума (~0.12·J) форма не убывает — S держится постоянной.
            double j = potentialEv;
            Func<double, double> joyLuo = ev => Math.Log(1.166 * (ev + 0.85 * j) / j) / ev;
            double jlPeakEv = 1000.0;
            double jlPeak = joyLuo(1000.0);
            for (double ev = 1000.0; ev > 5.0; ev /= 1.01)
            {
                double v = joyLuo(ev);
                if (v > jlPeak)
                {
                    jlPeak = v;
                    jlPeakEv = ev;
                }
            }

            double s1 = sCm[0];
            double jl1 = joyLuo(eKev[0] * 1000.0);
            Func<double, double> stopping = kev =>
            {
                if (kev >= eKev[0] || !subKevExtension)
                {
                    return LogLog(eKev, sCm, kev);
                }

                double ev = Math.Max(kev * 1000.0, jlPeakEv);
                return s1 * joyLuo(ev) / jl1;
            };
            Func<double, double> local = s =>
            {
                double inner = (s / ons) * Math.Exp(-trap / s);
                return (1.0 - eta * Math.Exp(-inner)) / (1.0 + s / birks);
            };

            double eLo = subKevExtension ? 0.01 : 1.0;
            const double EHi = 3000.0;
            int steps = (int)(500 * Math.Log10(EHi / eLo));
            double[] grid = new double[steps + 1];
            double[] light = new double[steps + 1];
            for (int i = 0; i <= steps; i++)
            {
                grid[i] = eLo * Math.Pow(EHi / eLo, i / (double)steps);
            }

            light[0] = local(stopping(eLo)) * eLo;
            for (int i = 1; i <= steps; i++)
            {
                double la = local(stopping(grid[i - 1]));
                double lb = local(stopping(grid[i]));
                light[i] = light[i - 1] + 0.5 * (la + lb) * (grid[i] - grid[i - 1]);
            }

            const double NormKev = 661.657;
            double norm = LogLog(grid, light, NormKev) / NormKev;
            if (!(norm > 0.0 && norm < double.PositiveInfinity))
                throw new InvalidDataException("Недопустимый световыход Пейна при нормировке на 661.657 кэВ.");
            const int PointsPerDecade = 20;
            int n = (int)(PointsPerDecade * Math.Log10(EHi / eLo)) + 1;
            double[] outE = new double[n];
            double[] outY = new double[n];
            for (int i = 0; i < n; i++)
            {
                double e = eLo * Math.Pow(EHi / eLo, i / (double)(n - 1));
                double y = LogLog(grid, light, e) / e / norm;
                if (trackEndKev > 0.0)
                {
                    // (`S198`, П180) Показатель обрыва — параметр: при 2 — прежняя
                    // арифметика побитово (произведение, а не `Math.Pow`).
                    y /= 1.0 + (trackEndPower == 2.0
                        ? (trackEndKev / e) * (trackEndKev / e)
                        : Math.Pow(trackEndKev / e, trackEndPower));
                }

                if (!(y > 0.0 && y < double.PositiveInfinity))
                    throw new InvalidDataException("Недопустимый световыход Пейна при энергии "
                        + e.ToString("R", CultureInfo.InvariantCulture) + " кэВ.");
                outE[i] = e;
                outY[i] = y;
            }

            string variant = "Payne η=" + eta.ToString("0.####", CultureInfo.InvariantCulture)
                + (etaOverride > 0.0 ? " (ключ)" : " (база)")
                + (computed != null
                    ? ", тормозная ESTAR по составу (ecomp), I=" + potentialEv.ToString("0.#", CultureInfo.InvariantCulture) + " эВ"
                    : "")
                + (subKevExtension ? ", ниже 1 кэВ Joy-Luo от 0.01" : "")
                + (trackEndKev > 0.0
                    ? ", обрыв E_q=" + trackEndKev.ToString("0.###", CultureInfo.InvariantCulture) + " кэВ"
                      + (trackEndPower != 2.0
                          ? ", показатель " + trackEndPower.ToString("0.###", CultureInfo.InvariantCulture)
                          : "")
                    : "");
            return new LightYieldCurve
            {
                Material = material,
                Variant = variant,
                energyKev = outE,
                yieldRel = outY,
            };
        }

        static void ValidatePayneParameters(double eta, double ons, double trap, double birks,
            double potentialEv, bool subKevExtension)
        {
            if (!(eta >= 0.0 && eta <= 1.0))
                throw new InvalidDataException("Доля eta_eh должна лежать в диапазоне от 0 до 1.");
            if (!(ons > 0.0 && ons < double.PositiveInfinity))
                throw new InvalidDataException("Параметр dedx_ons_mev_cm должен быть положительным и конечным.");
            if (!(trap >= 0.0 && trap < double.PositiveInfinity))
                throw new InvalidDataException("Параметр dedx_trap_mev_cm должен быть неотрицательным и конечным.");
            if (!(birks > 0.0 && birks < double.PositiveInfinity))
                throw new InvalidDataException("Параметр dedx_birks_mev_cm должен быть положительным и конечным.");
            if (subKevExtension && !(potentialEv > 0.0 && potentialEv < double.PositiveInfinity))
                throw new InvalidDataException("Потенциал potential_ev для продолжения Джоя — Луо должен быть положительным и конечным.");
        }

        /// <summary>Лог-лог интерполяция по узлам (xs возрастают, ys > 0); за краями — крайние.</summary>
        static double LogLog(double[] xs, double[] ys, double x)
        {
            int n = xs.Length;
            if (x <= xs[0])
            {
                return ys[0];
            }

            if (x >= xs[n - 1])
            {
                return ys[n - 1];
            }

            int lo = 0, hi = n - 1;
            while (hi - lo > 1)
            {
                int mid = (lo + hi) / 2;
                if (xs[mid] <= x)
                {
                    lo = mid;
                }
                else
                {
                    hi = mid;
                }
            }

            double t = (Math.Log(x) - Math.Log(xs[lo])) / (Math.Log(xs[hi]) - Math.Log(xs[lo]));
            return Math.Exp(Math.Log(ys[lo]) + t * (Math.Log(ys[hi]) - Math.Log(ys[lo])));
        }

        /// <summary>
        /// ⛔ (`AMBER274`, физика 30, Ф1; решение Amber 02.11.2026 вопросником, дословно: «Сейчас, до
        /// склада (Рекомендую)») УЗЛЫ ЭКРАНИРОВАНИЯ УПРУГОГО РАССЕЯНИЯ ПО DPWA — таблица
        /// `elastic_screening_dpwa` (`tools/nucdb/import_dpwa_screening.py`, данные и постановка —
        /// `tools/nucdb/build_dpwa_screening.py`, журнал `handover/handover-2026-11-02-amber274-screen29.md`).
        /// Ядерная часть: dσ/dμ = C(T)·Z²·P(√μ)/(μ + a)², P(x) = Σ c_j x^j; между узлами — линейно по
        /// ln T от ln a и c_j, вне сетки — крайний узел. Узлы одного элемента и частицы, по возрастанию
        /// энергии. Читает перенос — таблица стоит в <see cref="SimulatorTables"/>.
        /// </summary>
        public sealed class ElasticScreeningNodes
        {
            /// <summary>ln T узлов, T в кэВ.</summary>
            public double[] LnT;

            /// <summary>ln a узлов.</summary>
            public double[] LnA;

            /// <summary>c0…c4 узла k — на местах 5k…5k + 4.</summary>
            public double[] C;
        }

        static readonly Dictionary<int, ElasticScreeningNodes> elasticScreening =
            new Dictionary<int, ElasticScreeningNodes>();

        /// <summary>
        /// (`AMBER274`, физика 30, Ф1) Узлы экранирования DPWA элемента <paramref name="z"/> для электрона
        /// или позитрона (<paramref name="positron"/>); null — таблицы в базе нет или нет строк этого Z
        /// (ответ кэшируется). Ключ <see cref="EfficiencySimulator.ElectronScreeningDpwa"/> на таком ответе
        /// ОТКАЗЫВАЕТ, а не молча считает прежним экранированием (клеймо `dpwa=1` лгало бы).
        /// </summary>
        public static ElasticScreeningNodes ElasticScreeningOf(int z, bool positron)
        {
            int key = positron ? -z : z;
            lock (Gate)
            {
                ElasticScreeningNodes cached;
                if (elasticScreening.TryGetValue(key, out cached))
                {
                    return cached;
                }

                string path = DatabasePath();
                if (!File.Exists(path))
                {
                    throw new FileNotFoundException("matdb.sqlite не найдена рядом с программой: " + path, path);
                }

                ElasticScreeningNodes nodes = null;
                try
                {
                    using (SqliteConnection connection = new SqliteConnection(
                        MaterialDatabase.ReadOnlyConnection(path, true)))
                    {
                        connection.Open();
                        bool present;
                        using (SqliteCommand command = connection.CreateCommand())
                        {
                            command.CommandText =
                                "select count(*) from sqlite_master where type = 'table' and name = 'elastic_screening_dpwa'";
                            present = Convert.ToInt64(command.ExecuteScalar(), CultureInfo.InvariantCulture) > 0;
                        }

                        if (present)
                        {
                            var lnT = new List<double>();
                            var lnA = new List<double>();
                            var c = new List<double>();
                            using (SqliteCommand command = connection.CreateCommand())
                            {
                                command.CommandText =
                                    "select energy_kev, a, c0, c1, c2, c3, c4 from elastic_screening_dpwa"
                                    + " where particle = $p and z = $z order by energy_kev";
                                command.Parameters.AddWithValue("$p", positron ? "e+" : "e-");
                                command.Parameters.AddWithValue("$z", z);
                                using (SqliteDataReader reader = command.ExecuteReader())
                                {
                                    while (reader.Read())
                                    {
                                        lnT.Add(Math.Log(reader.GetDouble(0)));
                                        lnA.Add(Math.Log(reader.GetDouble(1)));
                                        for (int j = 0; j < 5; j++)
                                        {
                                            c.Add(reader.GetDouble(2 + j));
                                        }
                                    }
                                }
                            }

                            if (lnT.Count >= 2)
                            {
                                nodes = new ElasticScreeningNodes
                                {
                                    LnT = lnT.ToArray(),
                                    LnA = lnA.ToArray(),
                                    C = c.ToArray(),
                                };
                            }
                        }
                    }
                }
                catch (Exception ex)
                {
                    throw Refuse("экранирование DPWA Z=" + z.ToString(CultureInfo.InvariantCulture), path, ex);
                }

                elasticScreening[key] = nodes;
                return nodes;
            }
        }

        /// <summary>
        /// (`F11` (а), П17) Разрядка атома Z по EADL; null, если у элемента
        /// нет ни одного перехода в базе. Грузится лениво и по одному
        /// элементу, кэшируется, включая отрицательный ответ.
        /// </summary>
        public static Relaxation RelaxationOf(int z)
        {
            lock (Gate)
            {
                Relaxation cached;
                if (relaxations.TryGetValue(z, out cached))
                {
                    return cached;
                }

                Relaxation model;
                try
                {
                    model = LoadRelaxationTable(z);
                }
                catch (FileNotFoundException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    throw Refuse("разрядка атома Z=" + z.ToString(CultureInfo.InvariantCulture), DatabasePath(), ex);
                }

                relaxations[z] = model;
                return model;
            }
        }

        static Relaxation LoadRelaxationTable(int z)
        {
            string path = DatabasePath();
            if (!File.Exists(path))
            {
                throw new FileNotFoundException(
                    "matdb.sqlite не найдена рядом с программой: " + path, path);
            }

            Relaxation model = new Relaxation();
            string zText = z.ToString(CultureInfo.InvariantCulture);
            var rad = new Dictionary<int, List<double[]>>();
            var aug = new Dictionary<int, List<double[]>>();
            using (SqliteConnection connection = new SqliteConnection(
                MaterialDatabase.ReadOnlyConnection(path, true)))
            {
                connection.Open();
                using (SqliteCommand command = connection.CreateCommand())
                {
                    command.CommandText =
                        "select shell_id, binding_ev from eadl_binding where z=" + zText;
                    using (SqliteDataReader reader = command.ExecuteReader())
                    {
                        while (reader.Read())
                        {
                            model.bindingKev[reader.GetInt32(0)] = reader.GetDouble(1) / 1000.0;
                        }
                    }
                }

                using (SqliteCommand command = connection.CreateCommand())
                {
                    command.CommandText =
                        "select vacancy_shell, from_shell, probability, energy_ev from eadl_radiative" +
                        " where z=" + zText + " order by vacancy_shell, from_shell";
                    using (SqliteDataReader reader = command.ExecuteReader())
                    {
                        while (reader.Read())
                        {
                            int v = reader.GetInt32(0);
                            List<double[]> list;
                            if (!rad.TryGetValue(v, out list))
                            {
                                rad[v] = list = new List<double[]>();
                            }

                            list.Add(new[] { reader.GetInt32(1), reader.GetDouble(2), reader.GetDouble(3) / 1000.0 });
                        }
                    }
                }

                using (SqliteCommand command = connection.CreateCommand())
                {
                    command.CommandText =
                        "select vacancy_shell, from_shell, ejected_shell, probability, energy_ev from eadl_auger" +
                        " where z=" + zText + " order by vacancy_shell, from_shell, ejected_shell";
                    using (SqliteDataReader reader = command.ExecuteReader())
                    {
                        while (reader.Read())
                        {
                            int v = reader.GetInt32(0);
                            List<double[]> list;
                            if (!aug.TryGetValue(v, out list))
                            {
                                aug[v] = list = new List<double[]>();
                            }

                            list.Add(new[] { reader.GetInt32(1), reader.GetInt32(2), reader.GetDouble(3), reader.GetDouble(4) / 1000.0 });
                        }
                    }
                }
            }

            if (model.bindingKev.Count == 0 || (rad.Count == 0 && aug.Count == 0))
            {
                return null;
            }

            var shells = new List<KeyValuePair<int, double>>(model.bindingKev);
            shells.Sort((a, b) => b.Value.CompareTo(a.Value));
            model.shellsByBinding = new int[shells.Count];
            model.bindingByOrder = new double[shells.Count];
            for (int i = 0; i < shells.Count; i++)
            {
                model.shellsByBinding[i] = shells[i].Key;
                model.bindingByOrder[i] = shells[i].Value;
            }

            var vacancies = new HashSet<int>(rad.Keys);
            vacancies.UnionWith(aug.Keys);
            foreach (int v in vacancies)
            {
                var t = new Relaxation.Transitions();
                List<double[]> r;
                if (rad.TryGetValue(v, out r))
                {
                    t.radCum = new double[r.Count];
                    t.radKev = new double[r.Count];
                    t.radFrom = new int[r.Count];
                    double acc = 0.0;
                    for (int i = 0; i < r.Count; i++)
                    {
                        acc += r[i][1];
                        t.radCum[i] = acc;
                        t.radKev[i] = r[i][2];
                        t.radFrom[i] = (int)r[i][0];
                    }

                    t.radSum = acc;
                }

                List<double[]> a;
                if (aug.TryGetValue(v, out a))
                {
                    t.augCum = new double[a.Count];
                    t.augKev = new double[a.Count];
                    t.augFrom = new int[a.Count];
                    t.augEjected = new int[a.Count];
                    double acc = 0.0;
                    for (int i = 0; i < a.Count; i++)
                    {
                        acc += a[i][2];
                        t.augCum[i] = acc;
                        t.augKev[i] = a[i][3];
                        t.augFrom[i] = (int)a[i][0];
                        t.augEjected[i] = (int)a[i][1];
                    }

                    t.augSum = acc;
                }

                model.transitions[v] = t;
            }

            model.IndexByShell();
            return model;
        }

        /// <summary>Обёртка отказа (`A89`), см. <see cref="Refuse"/>.</summary>
        static PhotoShellModel LoadPhotoShell(int z)
        {
            try
            {
                return LoadPhotoShellTable(z);
            }
            catch (FileNotFoundException)
            {
                throw;
            }
            catch (Exception ex)
            {
                throw Refuse("оболочечная модель фотоэффекта Z=" + z.ToString(CultureInfo.InvariantCulture), DatabasePath(), ex);
            }
        }

        static PhotoShellModel LoadPhotoShellTable(int z)
        {
            string path = DatabasePath();
            if (!File.Exists(path))
            {
                throw new FileNotFoundException(
                    "matdb.sqlite не найдена рядом с программой: " + path, path);
            }

            using (SqliteConnection connection = new SqliteConnection(
                MaterialDatabase.ReadOnlyConnection(path, true)))
            {
                connection.Open();
                using (SqliteCommand command = connection.CreateCommand())
                {
                    command.CommandText =
                        "select n_shells, high_from_ev, low_from_ev from epics_photo_meta where z="
                        + z.ToString(CultureInfo.InvariantCulture);
                    int shells;
                    PhotoShellModel model = new PhotoShellModel();
                    using (SqliteDataReader reader = command.ExecuteReader())
                    {
                        if (!reader.Read())
                        {
                            return null;
                        }

                        shells = reader.GetInt32(0);
                        model.highFromKev = reader.GetDouble(1) / 1000.0;
                        model.lowFromKev = reader.GetDouble(2) / 1000.0;
                    }

                    // Строки фитов кумулятивны: K — строка 0, полное сечение —
                    // последняя. Для доли K другие строки не нужны.
                    command.CommandText =
                        "select kind, shell_seq, edge_ev, a1_b, a2_b, a3_b, a4_b, a5_b, a6_b" +
                        " from epics_photo_fit where z=" + z.ToString(CultureInfo.InvariantCulture) +
                        " and shell_seq in (0, " + (shells - 1).ToString(CultureInfo.InvariantCulture) + ")";
                    using (SqliteDataReader reader = command.ExecuteReader())
                    {
                        while (reader.Read())
                        {
                            bool high = reader.GetString(0) == "high";
                            bool total = reader.GetInt32(1) == shells - 1;
                            double[] a = new double[6];
                            for (int i = 0; i < 6; i++)
                            {
                                a[i] = reader.GetDouble(3 + i);
                            }

                            if (!total || shells == 1)
                            {
                                model.kEdgeKev = reader.GetDouble(2) / 1000.0;
                            }

                            if (high)
                            {
                                if (total) model.highTotal = a; else model.highK = a;
                            }
                            else
                            {
                                if (total) model.lowTotal = a; else model.lowK = a;
                            }

                            // у одноболочечных (водород, гелий) K и есть полное
                            if (shells == 1)
                            {
                                if (high) model.highK = a; else model.lowK = a;
                            }
                        }
                    }

                    if (model.lowK == null || model.lowTotal == null
                        || model.highK == null || model.highTotal == null)
                    {
                        return null;
                    }

                    // ⛔ (`A60`) ТАБЛИЧНЫЕ ВЕКТОРЫ ГРУЗЯТСЯ ВСЕГДА, а не только
                    // в зазоре между K-краем и началом фитов.
                    //
                    // Прежде их брали лишь при `lowFromKev > kEdgeKev` — для
                    // доли K больше ничего и не требовалось, фиты покрывают всё
                    // остальное. С появлением L-канала это стало дырой, и
                    // молчаливой: у иода зазора НЕТ (фиты начинаются прямо с
                    // K-края 33.18 кэВ), таблицы оставались пустыми, доля любой
                    // L-подоболочки выходила нулём — и вылет L-рентгена не
                    // разыгрывался НИ РАЗУ. Поймано счётчиком `CountLXray`: у
                    // свинца (зазор 88…187 кэВ, таблицы были) канал работал и
                    // давал 20 % на фотопоглощение, у иода — ровно ноль.
                    //
                    // ⚠ Выше последнего узла таблицы (у иода это 33.9 кэВ)
                    // `InterpTable` держит крайнее значение. Для ДОЛИ это
                    // приемлемо: делится остаток после K, посчитанный точными
                    // фитами, а отношение L1:L2:L3 между собой меняется с
                    // энергией медленно. Для самих сечений так делать нельзя.
                    model.tableE = new double[shells][];
                    model.tableCs = new double[shells][];
                    for (int s = 0; s < shells; s++)
                    {
                        model.tableE[s] = new double[0];
                        model.tableCs[s] = new double[0];
                    }

                    {
                        command.CommandText =
                            "select shell_seq, energy_ev, cs_b from epics_photo_subshell" +
                            " where z=" + z.ToString(CultureInfo.InvariantCulture) + " order by shell_seq, energy_ev";
                        List<double>[] es = new List<double>[shells];
                        List<double>[] cs = new List<double>[shells];
                        for (int s = 0; s < shells; s++)
                        {
                            es[s] = new List<double>();
                            cs[s] = new List<double>();
                        }

                        using (SqliteDataReader reader = command.ExecuteReader())
                        {
                            while (reader.Read())
                            {
                                int s = reader.GetInt32(0);
                                if (s < 0 || s >= shells)
                                {
                                    continue;
                                }

                                es[s].Add(reader.GetDouble(1) / 1000.0);
                                cs[s].Add(reader.GetDouble(2));
                            }
                        }

                        for (int s = 0; s < shells; s++)
                        {
                            model.tableE[s] = es[s].ToArray();
                            model.tableCs[s] = cs[s].ToArray();
                        }
                    }

                    model.IndexLogs();
                    return model;
                }
            }
        }

        /// <summary>
        /// ⛔ (`S202`, П180 29.09.2026, физика 25) ТАБЛИЦЫ `matdb`, КОТОРЫЕ
        /// ЧИТАЕТ ПЕРЕНОС: симулятор, его электронная часть (ESTAR, тормозное
        /// Зельцера — Бергера), рассеяние (EPDL, комптоновские профили),
        /// фотоэффект по подоболочкам (EPICS), релаксация (EADL,
        /// Костер — Крониг), флуоресценция и кривые света. Список — по
        /// читателям `EfficiencyMaker/*.cs` (`MaterialDatabase`, `ElectronData`,
        /// `EstarCalculator`, `BremsstrahlungData`, `ScatteringData`); новая
        /// таблица, которую начнёт читать перенос, обязана встать сюда, иначе
        /// её правка снова пройдёт мимо клейма (сторож —
        /// `tools/check_matdb_fingerprint.py`).
        ///
        /// ⚠ (`AMBER272`) Фотонные кривые света `scint_photon_light_curves` и
        /// `scint_photon_light_yield` читает FSA (`FsaLightScale`), а НЕ перенос: тело
        /// матрицы от них не зависит, и в список они НЕ входят нарочно — иначе их правка
        /// объявила бы негодным весь склад без единого изменения физики.
        /// </summary>
        public static readonly string[] SimulatorTables =
        {
            "compton_profile", "compton_profile_momentum", "compton_profile_shell",
            "coster_kronig", "eadl_auger", "eadl_binding", "eadl_radiative",
            // (`AMBER274`, физика 30, Ф1) экранирование упругого рассеяния по DPWA — читает перенос.
            "elastic_screening_dpwa",
            "epdl_form_factor", "epdl_scattering_function",
            "epics_photo_fit", "epics_photo_meta", "epics_photo_subshell",
            "estar_collision_stopping", "estar_element_potential", "estar_radiative_stopping",
            "estar_shells", "fluorescence_k", "fluorescence_yield",
            "scint_electron_light_yield", "scint_npsm_params",
            "seltzer_berger", "seltzer_berger_grid",
            "star_material_composition", "star_materials",
            "xcom_cross_sections", "xcom_elements", "xray_fluorescence",
        };

        static string simulatorFingerprint;
        static string simulatorFingerprintKey;

        /// <summary>
        /// ⛔ (`S202`, П180) ОТПЕЧАТОК СОДЕРЖИМОГО таблиц <see cref="SimulatorTables"/>
        /// — в клеймо матрицы (`ResponseMatrix.ComputeStamp`, `mdb=`) и кривой
        /// (`EfficiencyCalculation`, `; mdb=`). До физики 25 клеймо видело
        /// только версию физики, ключи и геометрию: правка справочных данных,
        /// которые читает перенос (П179: `xray_fluorescence.kb_ev` — тело
        /// матрицы `G1S_point5` другое на 0.36 % L1 при ТОМ ЖЕ клейме), молча
        /// оставляла склад «годным».
        ///
        /// Отпечаток — по СОДЕРЖИМОМУ, а не по файлу: схема таблицы
        /// (`sqlite_master.sql`), число строк и мультимножество хешей строк
        /// (FNV-1a по типизированным значениям: целое и дробное — 8 байт
        /// побитово, текст и блоб — с длиной, NULL — меткой), всё под SHA-256;
        /// VACUUM, порядок строк и таблицы, которых перенос не читает,
        /// отпечаток не меняют. Таблица, которой нет, входит меткой
        /// отсутствия. Печатаются первые 16 знаков (64 бита).
        ///
        /// Считается один раз на процесс и файл (ключ — путь, длина и время
        /// записи файла): клеймо снимается с UI-потока на каждый тик живого
        /// набора геометрии, а счёт — порядка секунды; программа прогревает
        /// его в фоне при старте (<see cref="PrefetchSimulatorDataFingerprint"/>).
        /// </summary>
        public static string SimulatorDataFingerprint()
        {
            return SimulatorDataFingerprint(DatabasePath());
        }

        /// <summary>То же для явного файла (сторож и проба положительного контроля).</summary>
        public static string SimulatorDataFingerprint(string path)
        {
            var info = new FileInfo(path);
            if (!info.Exists)
            {
                return "none";
            }

            string key = info.FullName + "|" + info.Length.ToString(CultureInfo.InvariantCulture)
                + "|" + info.LastWriteTimeUtc.Ticks.ToString(CultureInfo.InvariantCulture);
            // Свой замок, а не `Gate`: счёт держит его всё время, и второй
            // вызывающий (UI-поток при фоновом прогреве) ждёт готового, а не
            // считает то же самое параллельно.
            lock (FingerprintGate)
            {
                if (key != simulatorFingerprintKey)
                {
                    simulatorFingerprint = ComputeSimulatorDataFingerprint(info.FullName);
                    simulatorFingerprintKey = key;
                }

                return simulatorFingerprint;
            }
        }

        static readonly object FingerprintGate = new object();

        /// <summary>
        /// (`S202`, П180) Прогреть отпечаток в фоне при старте программы: счёт
        /// читает ~0.8 млн строк, и первое клеймо иначе ждало бы его на UI-потоке.
        /// </summary>
        public static void PrefetchSimulatorDataFingerprint()
        {
            ThreadPool.QueueUserWorkItem(_ =>
            {
                try
                {
                    SimulatorDataFingerprint();
                }
                catch (Exception)
                {
                    // Отказ базы назовёт себя сам при первом настоящем чтении.
                }
            });
        }

        static string ComputeSimulatorDataFingerprint(string path)
        {
            // Строки хешируются ПОРОЗНЬ (FNV-1a, 64 бита, по типизированным
            // значениям) и складываются в мультимножество — сумма и XOR по
            // модулю 2⁶⁴: порядок строк не важен, и сортировка (половина цены
            // счёта, замер П180) не нужна. Таблица входит в SHA-256 именем,
            // схемой, числом строк, суммой и XOR.
            using (var sha = System.Security.Cryptography.SHA256.Create())
            using (var connection = new SqliteConnection(MaterialDatabase.ReadOnlyConnection(path, false)))
            {
                connection.Open();
                var head = new MemoryStream();
                var writer = new BinaryWriter(head, System.Text.Encoding.UTF8);
                string[] tables = (string[])SimulatorTables.Clone();
                Array.Sort(tables, StringComparer.Ordinal);
                foreach (string table in tables)
                {
                    writer.Write("table:" + table);
                    string schema;
                    using (SqliteCommand command = connection.CreateCommand())
                    {
                        command.CommandText = "select sql from sqlite_master where type = 'table' and name = $n";
                        command.Parameters.AddWithValue("$n", table);
                        schema = command.ExecuteScalar() as string;
                    }

                    if (schema == null)
                    {
                        writer.Write("absent");
                        continue;
                    }

                    writer.Write(schema);
                    long rows = 0;
                    ulong sum = 0, xor = 0;
                    using (SqliteCommand command = connection.CreateCommand())
                    {
                        // Имя — из списка выше, не из ввода: подстановка безопасна.
                        command.CommandText = "select * from [" + table + "]";
                        using (SqliteDataReader reader = command.ExecuteReader())
                        {
                            int fields = reader.FieldCount;
                            while (reader.Read())
                            {
                                ulong h = 14695981039346656037UL;
                                for (int c = 0; c < fields; c++)
                                {
                                    object v = reader.GetValue(c);
                                    if (v is long)
                                    {
                                        h = FnvMix(h, 1UL);
                                        h = FnvMix64(h, (ulong)(long)v);
                                    }
                                    else if (v is double)
                                    {
                                        h = FnvMix(h, 2UL);
                                        h = FnvMix64(h, (ulong)BitConverter.DoubleToInt64Bits((double)v));
                                    }
                                    else if (v is string)
                                    {
                                        string text = (string)v;
                                        h = FnvMix(h, 3UL);
                                        h = FnvMix64(h, (ulong)text.Length);
                                        for (int i = 0; i < text.Length; i++)
                                        {
                                            h = FnvMix(h, text[i]);
                                        }
                                    }
                                    else if (v is byte[])
                                    {
                                        byte[] blob = (byte[])v;
                                        h = FnvMix(h, 4UL);
                                        h = FnvMix64(h, (ulong)blob.Length);
                                        for (int i = 0; i < blob.Length; i++)
                                        {
                                            h = FnvMix(h, blob[i]);
                                        }
                                    }
                                    else
                                    {
                                        h = FnvMix(h, 0UL);     // NULL
                                    }
                                }

                                rows++;
                                sum += h;
                                xor ^= h;
                            }
                        }
                    }

                    writer.Write(rows);
                    writer.Write(sum);
                    writer.Write(xor);
                }

                writer.Flush();
                byte[] hash = sha.ComputeHash(head.ToArray());
                var hex = new System.Text.StringBuilder(16);
                for (int i = 0; i < 8; i++)
                {
                    hex.Append(hash[i].ToString("x2", CultureInfo.InvariantCulture));
                }

                return hex.ToString();
            }
        }

        static ulong FnvMix(ulong h, ulong unit)
        {
            return (h ^ unit) * 1099511628211UL;
        }

        static ulong FnvMix64(ulong h, ulong word)
        {
            for (int i = 0; i < 8; i++)
            {
                h = (h ^ (word & 0xFF)) * 1099511628211UL;
                word >>= 8;
            }

            return h;
        }

        /// <summary>
        /// База лежит рядом с программой, а не в текущем каталоге: пробы и
        /// харнессы запускаются откуда попало, а файл всегда рядом с их exe.
        ///
        /// Данные о веществе живут в `matdb.sqlite` — своём файле с 08.08.2026
        /// (`tools/nucdb/split_db.py`). Единая база резалась на три куска
        /// потому, что SQLite бинарный и git кладёт в историю полную копию на
        /// каждый коммит; куски разведены по скорости изменения, а граница
        /// проведена по потребителю — этому классу не нужен ни один из
        /// двух других файлов.
        ///
        /// (`AMBER272`) `internal`: фотонные кривые света FSA (`FsaLightScale`) читают тот же
        /// файл тем же путём.
        /// </summary>
        internal static string DatabasePath()
        {
            return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "matdb.sqlite");
        }

        /// <summary>
        /// (`AMBER201`, Р4, мелочь G.6) Строка подключения «только чтение» —
        /// построителем, а не склейкой. Прежде путь вклеивался как есть:
        /// `"Data Source=" + path + ";Mode=ReadOnly;…"`, и каталог программы с
        /// `;` в имени разрезал строку — разбор брал хвост пути за ключ и
        /// отказывал, перенос и матрица не открывали базу вовсе. Построитель
        /// берёт такое значение в кавычки. Зовут все читатели `matdb.sqlite`
        /// ядра переноса.
        /// </summary>
        internal static string ReadOnlyConnection(string path, bool sharedCache)
        {
            SqliteConnectionStringBuilder builder = new SqliteConnectionStringBuilder
            {
                DataSource = path,
                Mode = SqliteOpenMode.ReadOnly,
            };
            if (sharedCache)
            {
                builder.Cache = SqliteCacheMode.Shared;
            }

            return builder.ToString();
        }

        /// <summary>
        /// ⛔ ОТКАЗ БАЗЫ ВЕЩЕСТВ НАЗЫВАЕТ СЕБЯ САМ (`A89`).
        ///
        /// Прежде файл назывался ТОЛЬКО в ветке «файла нет»
        /// (<see cref="FileNotFoundException"/>). Всякий другой отказ —
        /// битая база, отказ поставщика SQLite при отсутствующем
        /// <c>&lt;приложение&gt;.exe.config</c> — уходил наверх как есть, и в
        /// его словах не было ни <c>matdb.sqlite</c>, ни пути: «SQLite Error 26:
        /// 'file is not a database'» или «Инициализатор типа
        /// "Microsoft.Data.Sqlite.SqliteConnection" выдал исключение». По таким
        /// словам нельзя сделать ничего, а десять потребителей этого класса
        /// (<c>EfficiencyCalculation</c>, <c>EfficiencySimulator</c>,
        /// <c>CascadeAtomicData</c>, <c>FsaSampleLibrary</c>, <c>FsaLibrary</c>,
        /// <c>FsaCompositionInference</c>, <c>GeometryMaterialLibrary</c>) не
        /// перехватывают его вовсе.
        ///
        /// ⛔ Отказ ОСТАЁТСЯ БРОСКОМ и здесь, и у них — проглотить его нельзя:
        /// без таблицы веществ расчёт пойдёт по пустому набору элементов и
        /// покажет числа как настоящие. Здесь добавляются только СЛОВА: полный
        /// путь (<see cref="AppUi.Where"/>) и причина с вложенным исключением
        /// (<see cref="AppUi.Reason"/>) — единственное в дереве соглашение о
        /// том, как называется причина (`A22`, `A25`). Само исключение уходит
        /// внутренним, чтобы стек не терялся.
        ///
        /// ⚠ ОБА ДЕЙСТВИЯ НУЖНЫ, И ВМЕСТЕ ОНИ ЗАКОННЫ (`A129`). Причина стоит
        /// в СВОЁМ сообщении ради того, кто печатает один лишь <c>Message</c>
        /// (так судит `RefusalWordsProbe`), и она же уезжает внутренним ради
        /// стека. До 04.09.2026 <see cref="AppUi.Reason"/> поверх такой обёртки
        /// приписывал самое внутреннее ВТОРОЙ раз — 289 знаков дословного
        /// повтора; чинить это здесь было бы вторым соглашением о том, как
        /// называется причина, поэтому починена ДВЕРЬ, а не потребитель.
        ///
        /// Текст платформы не переводится и переводу не подлежит: он приходит
        /// на языке системы, см. <see cref="AppUi.Reason"/>.
        /// </summary>
        static Exception Refuse(string what, string path, Exception ex)
        {
            return new InvalidOperationException(
                "matdb.sqlite: " + what + " — отказ. Файл: " + AppUi.Where(path)
                + ". " + AppUi.Reason(ex), ex);
        }

        /// <summary>
        /// Обёртка отказа над <see cref="LoadTables"/> (`A89`). Тело подъёма
        /// осталось отдельным методом нарочно: так у броска появляются слова, а
        /// у самого чтения не меняется ни строки.
        /// </summary>
        static void Load()
        {
            // ⛔ (`A104`) БЫСТРЫЙ ПУТЬ ЧИТАЕТСЯ ЯВНО «С ЗАХВАТОМ». `elements`
            // ставится ПОСЛЕДНИМ из четырёх словарей и служит признаком
            // готовности всех; обычное чтение поля разрешено переупорядочить с
            // чтениями `fluorescence`, `atomicMass` и `symbols`, и тогда
            // «таблицы готовы» пришло бы вместе с ещё пустым словарём. Цена
            // одна на вызов и не в горячем цикле; на публикующей стороне —
            // парный `Volatile.Write` в `LoadTables`.
            if (Volatile.Read(ref elements) != null)
            {
                return;
            }

            try
            {
                LoadTables();
            }
            catch (FileNotFoundException)
            {
                // Эта ветка файл уже называет — второй раз оборачивать нечего,
                // а подмена типа исключения сломала бы тех, кто его различает.
                throw;
            }
            catch (Exception ex)
            {
                throw Refuse("подъём таблиц вещества", DatabasePath(), ex);
            }
        }

        static void LoadTables()
        {
            if (Volatile.Read(ref elements) != null)
            {
                return;
            }

            lock (Gate)
            {
                if (elements != null)
                {
                    return;
                }

                string path = DatabasePath();
                if (!File.Exists(path))
                {
                    throw new FileNotFoundException(
                        "matdb.sqlite не найдена рядом с программой: " + path, path);
                }

                Dictionary<int, Element> loaded = new Dictionary<int, Element>();
                Dictionary<int, double> masses = new Dictionary<int, double>();
                Dictionary<int, string> names = new Dictionary<int, string>();
                Dictionary<int, Fluorescence> fluo = new Dictionary<int, Fluorescence>();

                using (SqliteConnection connection = new SqliteConnection(
                    MaterialDatabase.ReadOnlyConnection(path, true)))
                {
                    connection.Open();
                    using (SqliteCommand command = connection.CreateCommand())
                    {
                        command.CommandText = "select z, atomic_weight from xcom_elements order by z";
                        using (SqliteDataReader reader = command.ExecuteReader())
                        {
                            while (reader.Read())
                            {
                                int z = reader.GetInt32(0);
                                masses[z] = reader.GetDouble(1);
                                loaded[z] = new Element { AtomicWeight = reader.GetDouble(1) };
                            }
                        }

                        // Символы раньше брались прямо из таблицы нуклидов —
                        // она про те же элементы, и второй список значил бы
                        // второй источник правды. С разрезом базы на три файла
                        // (08.08.2026) нуклиды уехали в `nucdb.sqlite`, и ради
                        // ста символов пришлось бы открывать второй файл —
                        // тогда «вещество» перестало бы быть самодостаточным.
                        // Поэтому символ теперь лежит в `xcom_elements`, а
                        // ВЫВОДИТСЯ он всё из тех же нуклидов при разрезе, тем
                        // же правилом отбора (`tools/nucdb/split_db.py`,
                        // `add_symbols`): источник правды остался один, просто
                        // перенос делается на сборке, а не на каждой загрузке.
                        //
                        // Правило то же, что было здесь: у одного z в базе
                        // лежат разные написания (Li/LI, Ti/TI, Ni/NI), берётся
                        // первое по возрастанию; z = 0 (нейтрон, «n»/«NN»)
                        // исключён — его «N» столкнулся бы с азотом.
                        // Написание приводится к каноническому здесь же.
                        command.CommandText = "select z, symbol from xcom_elements"
                            + " where symbol is not null and z > 0 order by z";
                        using (SqliteDataReader reader = command.ExecuteReader())
                        {
                            while (reader.Read())
                            {
                                int z = reader.GetInt32(0);
                                if (!names.ContainsKey(z))
                                {
                                    names[z] = CanonicalSymbol(reader.GetString(1).Trim());
                                }
                            }
                        }

                        command.CommandText =
                            "select z, k_edge_ev, k_fraction, omega_k, ka1_ev, ka1_weight," +
                            " ka2_ev, ka2_weight, kb_ev, kb_weight from xray_fluorescence";
                        using (SqliteDataReader reader = command.ExecuteReader())
                        {
                            while (reader.Read())
                            {
                                fluo[reader.GetInt32(0)] = new Fluorescence
                                {
                                    KEdgeKev = reader.GetDouble(1) / 1000.0,
                                    KFraction = reader.GetDouble(2),
                                    OmegaK = reader.GetDouble(3),
                                    LineKev = new double[]
                                    {
                                        reader.GetDouble(4) / 1000.0,
                                        reader.GetDouble(6) / 1000.0,
                                        reader.GetDouble(8) / 1000.0,
                                    },
                                    LineWeight = new double[]
                                    {
                                        reader.GetDouble(5), reader.GetDouble(7), reader.GetDouble(9),
                                    },
                                };
                            }
                        }

                        // Измеренная K-запись (`fluorescence_k`, 87 элементов от
                        // Z = 12). Делает две разные вещи, и обе нужны:
                        //
                        //  * у элемента, который в `xray_fluorescence` есть,
                        //    берётся ТОЛЬКО выход — край и линии остаются
                        //    прежними, из XCOM, чтобы выключенный ключ возвращал
                        //    ровно прежний счёт;
                        //  * элемента, которого там НЕТ, запись заводит целиком.
                        //    Старая таблица обрывалась на Z = 30, потому что
                        //    энергии линий считались по разности краёв L2/L3, а
                        //    ниже тридцати этой пары в XCOM нет — и железа, меди,
                        //    кальция у расчёта не было ВОВСЕ. Ровно тех, ради
                        //    которых измеренный выход и понадобился (F16).
                        //    Выход у таких элементов есть и по EADL, поэтому
                        //    ключ работает и на них.
                        command.CommandText =
                            "select z, k_edge_ev, k_fraction, omega_k, ka1_ev, ka1_weight," +
                            " ka2_ev, ka2_weight, kb_ev, kb_weight from fluorescence_k";
                        using (SqliteDataReader reader = command.ExecuteReader())
                        {
                            while (reader.Read())
                            {
                                int z = reader.GetInt32(0);
                                Fluorescence f;
                                if (fluo.TryGetValue(z, out f))
                                {
                                    f.OmegaKMeasured = reader.GetDouble(3);
                                    continue;
                                }

                                fluo[z] = new Fluorescence
                                {
                                    KEdgeKev = reader.GetDouble(1) / 1000.0,
                                    KFraction = reader.GetDouble(2),
                                    OmegaKMeasured = reader.GetDouble(3),
                                    LineKev = new double[]
                                    {
                                        reader.GetDouble(4) / 1000.0,
                                        reader.GetDouble(6) / 1000.0,
                                        reader.GetDouble(8) / 1000.0,
                                    },
                                    LineWeight = new double[]
                                    {
                                        reader.GetDouble(5), reader.GetDouble(7), reader.GetDouble(9),
                                    },
                                };
                            }
                        }

                        // Расчётный выход EADL — второй источник у ключа. У
                        // элементов из `xray_fluorescence` он уже стоит в
                        // `omega_k`; у заведённых только что его надо взять там
                        // же, откуда его брала та таблица, — суммой по вакансии.
                        // ⛔ (`A60`) L-СЕРИЯ: края, выходы и линии трёх
                        // подоболочек. Всё из EADL, одним проходом по
                        // `eadl_radiative`: сумма вероятностей по вакансии —
                        // это и есть выход ω_Li, а сами переходы дают линии.
                        //
                        // ⚠ Края берутся из `eadl_binding`, а НЕ из XCOM, и
                        // это осознанно: у K-края в дереве уже есть спор двух
                        // источников (`D18`, XCOM против EADL, до 0.8 %), и
                        // разводить его ещё и на L значило бы получить край от
                        // одного источника, а линии от другого. Здесь оба из
                        // EADL, то есть внутренне согласованы.
                        int[] lShells = { 3, 5, 6 };
                        for (int li = 0; li < lShells.Length; li++)
                        {
                            command.CommandText =
                                "select z, binding_ev from eadl_binding where shell_id = "
                                + lShells[li].ToString(CultureInfo.InvariantCulture);
                            using (SqliteDataReader reader = command.ExecuteReader())
                            {
                                while (reader.Read())
                                {
                                    Fluorescence f;
                                    if (!fluo.TryGetValue(reader.GetInt32(0), out f))
                                    {
                                        continue;
                                    }

                                    if (f.LEdgeKev == null)
                                    {
                                        f.LEdgeKev = new double[lShells.Length];
                                        f.OmegaL = new double[lShells.Length];
                                        f.LineKevL = new double[lShells.Length][];
                                        f.LineWeightL = new double[lShells.Length][];
                                    }

                                    f.LEdgeKev[li] = reader.GetDouble(1) / 1000.0;
                                }
                            }

                            command.CommandText =
                                "select z, energy_ev, probability from eadl_radiative" +
                                " where vacancy_shell = " + lShells[li].ToString(CultureInfo.InvariantCulture) +
                                " order by z, energy_ev";
                            Dictionary<int, List<double[]>> lLines = new Dictionary<int, List<double[]>>();
                            using (SqliteDataReader reader = command.ExecuteReader())
                            {
                                while (reader.Read())
                                {
                                    int z = reader.GetInt32(0);
                                    List<double[]> list;
                                    if (!lLines.TryGetValue(z, out list))
                                    {
                                        list = new List<double[]>();
                                        lLines[z] = list;
                                    }

                                    list.Add(new double[] { reader.GetDouble(1) / 1000.0, reader.GetDouble(2) });
                                }
                            }

                            foreach (KeyValuePair<int, List<double[]>> pair in lLines)
                            {
                                Fluorescence f;
                                if (!fluo.TryGetValue(pair.Key, out f) || f.LEdgeKev == null)
                                {
                                    continue;
                                }

                                double omega = 0.0;
                                foreach (double[] row in pair.Value)
                                {
                                    omega += row[1];
                                }

                                if (!(omega > 0.0))
                                {
                                    continue;
                                }

                                double[] kev = new double[pair.Value.Count];
                                double[] w = new double[pair.Value.Count];
                                for (int i = 0; i < pair.Value.Count; i++)
                                {
                                    kev[i] = pair.Value[i][0];
                                    w[i] = pair.Value[i][1] / omega;   // веса в сумме единица
                                }

                                f.OmegaL[li] = omega;
                                f.LineKevL[li] = kev;
                                f.LineWeightL[li] = w;
                            }
                        }

                        // (`M9`, П23 12.09.2026) ВЫХОДЫ L ИЗ ПОСТАВКИ — рядом с
                        // EADL, отдельным полем: выбор делает ключ расчёта
                        // (`EfficiencySimulator.LYieldSupply`), а не загрузчик,
                        // и выключенный ключ читает ровно прежние числа.
                        // Источник назван в запросе ЯВНО (`source = 'xraylib'`):
                        // в таблице лежат ДВЕ поставки порознь, и без условия
                        // `xraydb` (Krause-1979 без правки Campbell по L1)
                        // перекрыл бы нужную молча (правило «каждому своё»,
                        // `database/scheme.md` §0а).
                        command.CommandText =
                            "select z, shell, omega from fluorescence_yield" +
                            " where source = 'xraylib' and shell in ('L1', 'L2', 'L3')";
                        using (SqliteDataReader reader = command.ExecuteReader())
                        {
                            while (reader.Read())
                            {
                                Fluorescence f;
                                if (!fluo.TryGetValue(reader.GetInt32(0), out f) || f.LEdgeKev == null)
                                {
                                    continue;
                                }

                                if (f.OmegaLSupply == null)
                                {
                                    f.OmegaLSupply = new double[lShells.Length];
                                }

                                string shell = reader.GetString(1);
                                int li = shell == "L1" ? 0 : shell == "L2" ? 1 : 2;
                                f.OmegaLSupply[li] = reader.GetDouble(2);
                            }
                        }

                        // (`M9`) ПЕРЕХОДЫ КОСТЕРА—КРОНИГА ПО EADL — суммы
                        // `eadl_auger` по (вакансия, откуда пришёл электрон):
                        // f12 = (L1, L2), f13 = (L1, L3), f23 = (L2, L3). Тот же
                        // счёт, что у меры `tools/nucdb/compare_coster_kronig.py`
                        // — второе правило для одной величины разъехалось бы
                        // молча (`S37`).
                        command.CommandText =
                            "select z, vacancy_shell, from_shell, sum(probability) from eadl_auger" +
                            " where (vacancy_shell = 3 and from_shell in (5, 6))" +
                            " or (vacancy_shell = 5 and from_shell = 6)" +
                            " group by z, vacancy_shell, from_shell";
                        using (SqliteDataReader reader = command.ExecuteReader())
                        {
                            while (reader.Read())
                            {
                                Fluorescence f;
                                if (!fluo.TryGetValue(reader.GetInt32(0), out f) || f.LEdgeKev == null)
                                {
                                    continue;
                                }

                                if (f.CkEadl == null)
                                {
                                    f.CkEadl = new double[3];
                                }

                                int vacancy = reader.GetInt32(1), from = reader.GetInt32(2);
                                int j = vacancy == 3 ? (from == 5 ? 0 : 1) : 2;
                                f.CkEadl[j] = reader.GetDouble(3);
                            }
                        }

                        // (`M9`) ТЕ ЖЕ ПЕРЕХОДЫ ИЗ ПОСТАВКИ xraylib — таблица
                        // `coster_kronig`, которой в базе может НЕ БЫТЬ: её
                        // заводит `tools/nucdb/import_coster_kronig.py`, а
                        // базу пишет только Amber (приказ 09.08.2026). Наличие
                        // спрашивается у `sqlite_master`, а не ловится
                        // исключением; отсутствие запоминается признаком
                        // (`HasCosterKronigSupply`), и уровень 2 ключа на нём
                        // ОТКАЗЫВАЕТ, а не откатывается на EADL молча.
                        command.CommandText =
                            "select count(*) from sqlite_master" +
                            " where type = 'table' and name = 'coster_kronig'";
                        bool ckSupply = Convert.ToInt64(command.ExecuteScalar(),
                                                        CultureInfo.InvariantCulture) > 0;
                        if (ckSupply)
                        {
                            command.CommandText =
                                "select z, transition, probability from coster_kronig" +
                                " where source = 'xraylib'";
                            using (SqliteDataReader reader = command.ExecuteReader())
                            {
                                while (reader.Read())
                                {
                                    Fluorescence f;
                                    if (!fluo.TryGetValue(reader.GetInt32(0), out f) || f.LEdgeKev == null)
                                    {
                                        continue;
                                    }

                                    if (f.CkSupply == null)
                                    {
                                        f.CkSupply = new double[3];
                                    }

                                    string transition = reader.GetString(1);
                                    int j = transition == "f12" ? 0 : transition == "f13" ? 1 : 2;
                                    f.CkSupply[j] = reader.GetDouble(2);
                                }
                            }
                        }

                        hasCosterKronigSupply = ckSupply;

                        command.CommandText =
                            "select z, sum(probability) from eadl_radiative" +
                            " where vacancy_shell = 1 group by z";
                        using (SqliteDataReader reader = command.ExecuteReader())
                        {
                            while (reader.Read())
                            {
                                Fluorescence f;
                                if (fluo.TryGetValue(reader.GetInt32(0), out f)
                                    && !(f.OmegaK > 0.0))
                                {
                                    f.OmegaK = reader.GetDouble(1);
                                }
                            }
                        }

                        command.CommandText =
                            "select z, energy_ev, coherent_b, incoherent_b, photoelectric_b," +
                            " pair_nuclear_b, pair_electron_b from xcom_cross_sections order by z, energy_ev";
                        Dictionary<int, List<double[]>> rows = new Dictionary<int, List<double[]>>();
                        using (SqliteDataReader reader = command.ExecuteReader())
                        {
                            while (reader.Read())
                            {
                                int z = reader.GetInt32(0);
                                List<double[]> list;
                                if (!rows.TryGetValue(z, out list))
                                {
                                    list = new List<double[]>();
                                    rows[z] = list;
                                }

                                list.Add(new double[]
                                {
                                    reader.GetDouble(1), reader.GetDouble(2), reader.GetDouble(3),
                                    reader.GetDouble(4), reader.GetDouble(5), reader.GetDouble(6),
                                });
                            }
                        }

                        foreach (KeyValuePair<int, List<double[]>> pair in rows)
                        {
                            Element element;
                            if (!loaded.TryGetValue(pair.Key, out element) || !(element.AtomicWeight > 0.0))
                            {
                                continue;
                            }

                            // Барн на атом -> см2/г. Перевод делается ЗДЕСЬ, а не
                            // при импорте: он зависит от атомного веса, а вес
                            // берётся из той же базы, и вморозить в таблицу
                            // результат деления значило бы связать её с сегодняшним
                            // значением веса навсегда.
                            double factor = 1e-24 * 6.02214076e23 / element.AtomicWeight;
                            int n = pair.Value.Count;
                            element.EnergyKev = new double[n];
                            element.Channels = new double[5][];
                            for (int c = 0; c < 5; c++)
                            {
                                element.Channels[c] = new double[n];
                            }

                            element.Total = new double[n];
                            for (int i = 0; i < n; i++)
                            {
                                double[] row = pair.Value[i];
                                element.EnergyKev[i] = row[0] / 1000.0;
                                double sum = 0.0;
                                for (int c = 0; c < 5; c++)
                                {
                                    double value = row[1 + c] * factor;
                                    element.Channels[c][i] = value;
                                    sum += value;
                                }

                                element.Total[i] = sum;
                            }

                            // Логарифмы — здесь, один раз на элемент (`T43`).
                            element.LogEnergyKev = LogsOf(element.EnergyKev);
                            element.LogTotal = LogsOf(element.Total);
                            element.LogChannels = new double[4][];
                            for (int c = 0; c < 3; c++)
                            {
                                element.LogChannels[c] = LogsOf(element.Channels[c]);
                            }

                            var pairSum = new double[n];
                            for (int i = 0; i < n; i++)
                            {
                                pairSum[i] = element.Channels[3][i] + element.Channels[4][i];
                            }

                            element.LogChannels[3] = LogsOf(pairSum);

                            // Пороговая форма обоих каналов пар (`S121`) —
                            // раздельно: пороги у них разные, и общей формы у
                            // суммы нет.
                            element.LogPairNuclearShape = PairShapeLogs(
                                element.EnergyKev, element.Channels[3],
                                PairNuclearThresholdKev);
                            element.LogPairElectronShape = PairShapeLogs(
                                element.EnergyKev, element.Channels[4],
                                PairElectronThresholdKev);
                        }
                    }
                }

                // Элементы без сечений в наборе не нужны: у них нечего спросить.
                List<int> empty = new List<int>();
                foreach (KeyValuePair<int, Element> pair in loaded)
                {
                    if (pair.Value.EnergyKev == null)
                    {
                        empty.Add(pair.Key);
                    }
                }

                foreach (int z in empty)
                {
                    loaded.Remove(z);
                }

                atomicMass = masses;
                symbols = names;
                fluorescence = fluo;
                // ⛔ (`A104`) ПРИЗНАК ГОТОВНОСТИ ПУБЛИКУЕТСЯ ПОСЛЕДНИМ И «С
                // ОСВОБОЖДЕНИЕМ»: `Volatile.Write` не даёт трём присваиваниям
                // выше уехать после него, а читателю (`Load`) — увидеть
                // непустой `elements` рядом с пустым `fluorescence`.
                Volatile.Write(ref elements, loaded);
            }
        }

        /// <summary>
        /// Лог-лог интерполяция по сетке. За краями таблицы держится крайнее
        /// значение: экстраполировать степенной закон фотопоглощения вниз
        /// нельзя, а вверх сечения уже почти постоянны.
        /// </summary>
        public static double Interpolate(double[] grid, double[] values, double x)
        {
            return Interpolate(grid, null, values, null, x);
        }

        /// <summary>
        /// То же, но с ГОТОВЫМИ логарифмами сетки и значений (`T43`,
        /// 17.08.2026). Их четыре на вызов, они от чисел, которые после
        /// загрузки не меняются, и в профиле это был главный поставщик
        /// математики ucrt (22.4 % времени). Остаётся один логарифм — от
        /// энергии — и одна экспонента.
        ///
        /// Числа побитово прежние: та же функция от того же аргумента, только
        /// посчитанная при загрузке. `null` вместо логарифмов — считать на
        /// месте, как раньше.
        /// </summary>
        /// <summary>
        /// ⚡ (`A43`) НАЙТИ ПАРУ УЗЛОВ, между которыми лежит `x`. Отделено от
        /// интерполяции, потому что сетка у элемента ОДНА на все каналы: полное
        /// ослабление, фотоэффект, комптон, пары и когерентное живут на общих
        /// энергиях. Спрашивать их порознь значило делать один и тот же двоичный
        /// поиск по три-пять раз на элемент.
        ///
        /// Края отдаются вырожденной парой `lo == hi`: за таблицей держится
        /// крайнее значение, как и раньше. `false` — сетки нет вовсе.
        /// </summary>
        public static bool Bracket(double[] grid, double x, out int lo, out int hi)
        {
            int n = grid.Length;
            if (n == 0)
            {
                lo = hi = -1;
                return false;
            }

            if (x <= grid[0])
            {
                lo = hi = 0;
                return true;
            }

            if (x >= grid[n - 1])
            {
                lo = hi = n - 1;
                return true;
            }

            lo = 0;
            hi = n - 1;
            while (hi - lo > 1)
            {
                int mid = (lo + hi) / 2;
                if (grid[mid] <= x)
                {
                    lo = mid;
                }
                else
                {
                    hi = mid;
                }
            }

            return true;
        }

        public static double Interpolate(double[] grid, double[] logGrid,
                                         double[] values, double[] logValues, double x)
        {
            int lo, hi;
            if (!Bracket(grid, x, out lo, out hi))
            {
                return 0.0;
            }

            if (lo == hi)
            {
                return values[lo];
            }

            // ⚠ Логарифм аргумента берётся ЗДЕСЬ только потому, что этот вход
            // никто не подготовил. Горячий путь идёт через перегрузку ниже и
            // приносит его готовым — одним на все каналы элемента (`A43`).
            return Interpolate(grid, logGrid, values, logValues, lo, hi, x, Math.Log(x));
        }

        /// <summary>
        /// То же, но пара узлов найдена заранее (<see cref="Bracket"/>), и
        /// логарифм аргумента передан готовым. Значение побитово то же: та же
        /// формула от тех же чисел (`A43`).
        /// </summary>
        public static double Interpolate(double[] grid, double[] logGrid,
                                         double[] values, double[] logValues,
                                         int lo, int hi, double x, double logX)
        {
            if (lo == hi)
            {
                return values[lo];
            }

            double x0 = grid[lo], x1 = grid[hi];
            double y0 = values[lo], y1 = values[hi];
            if (!(x1 > x0))
            {
                // край поглощения: две точки на одной энергии, берётся верхняя
                return y1;
            }

            if (!(y0 > 0.0) || !(y1 > 0.0))
            {
                // канал открывается не с нуля шкалы: рождение пар ниже 1.022 МэВ
                // тождественно нулевое, и логарифм там брать не от чего
                double f = (x - x0) / (x1 - x0);
                return y0 + f * (y1 - y0);
            }

            double lx0 = logGrid != null ? logGrid[lo] : Math.Log(x0);
            double lx1 = logGrid != null ? logGrid[hi] : Math.Log(x1);
            double ly0 = logValues != null ? logValues[lo] : Math.Log(y0);
            double ly1 = logValues != null ? logValues[hi] : Math.Log(y1);
            double t = (logX - lx0) / (lx1 - lx0);
            return Math.Exp(ly0 + t * (ly1 - ly0));
        }
    }
}
