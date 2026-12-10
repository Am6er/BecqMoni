using BecquerelMonitor.Properties;
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;

namespace BecquerelMonitor.FullSpectrumAnalysis
{
    /// <summary>
    /// (`A145`, этап 2) ЧИСТЫЙ ПОСТРОИТЕЛЬ ПРЕДСТАВЛЕНИЯ: из готового
    /// <see cref="FsaResult"/> и положения «родители/дочерние» собирает
    /// ОДИН снимок (<see cref="FsaPresentation"/>) — слои для графика, цвета
    /// и строки отчёта для таблицы. Без вида, без <c>Graphics</c>, без окна:
    /// его читают и график (<c>EnergySpectrumView.Fsa.cs</c>), и будущее окно
    /// отчёта (этап 3), и пробы — ровно то же, что видит человек.
    ///
    /// Всё, что раньше жило в отрисовке легенды (<c>DrawFsaRows</c>), —
    /// подписи строк, доли, пределы, свёртки, порядок, текст качества, —
    /// переехало сюда дословно; правила `S9`, `S44`, `S51`, `S68`, `S69`,
    /// `S72`, `S85`, `S87`, `S104`, `S111`, `A28`, `A96` не изменены.
    /// </summary>
    public static class FsaPresentationBuilder
    {
        /// <summary>
        /// Цвет невязки ПЕРЕБОРА — «модель приписала лишнее»: ЧЁРНЫЙ (решение
        /// Amber 01.09.2026, `A28`; до того был тёмно-серый 64,64,64).
        ///
        /// Чёрный нарочно: он не встречается в палитре нуклидов
        /// (<see cref="FsaPalette"/>), и лента невязки не может быть принята за
        /// ещё один компонент состава.
        ///
        /// ⛔ Вторая половина — недобор — цвета НЕ ИМЕЕТ здесь: она берёт цвет
        /// линии спектра из настроек человека (см. отрисовку ленты).
        /// </summary>
        public static readonly Color ResidualColor = Color.FromArgb(0, 0, 0);

        /// <summary>
        /// Наименьший суммарный выход излучений нуклида (γ и X на собственный
        /// распад, %), при котором кандидат ещё показывается СВОЕЙ строкой.
        ///
        /// ⛔ Величина НАЗНАЧЕНА Amber 18.08.2026 (`S69`), а не выведена
        /// разверткой по корпусу, — в отличие от порога `S57`. Кто станет
        /// «уточнять» её замером, пусть знает это заранее.
        ///
        /// Что она делает, посчитано по `nucdb` для обоих природных рядов:
        /// выбывают Rn-220 (0.114), Po-216 (0.0019), Po-212 (0), Rn-222 (0.079),
        /// Po-218 (0), Po-214 (0.010), Bi-210 (0), Po-210 (0.001) — ровно
        /// α-излучатели и эманации; остаются Th-232 (7.42), Ra-228 (3.83),
        /// Th-228 (10.11), Ra-224 (5.01), Ra-226 (5.28), Pb-210 (26.92),
        /// K-40 (11.75).
        ///
        /// ⚠ Th-232 держится в списке K-рентгеном: по одним гаммам у него
        /// 0.284 % и он выбыл бы. Потому и считается сумма по γ И ПО X — правило
        /// априорное, свойство нуклида, а не прибора. То, что этот рентген ниже
        /// порога большинства сцинтилляторов, — вопрос ДРУГОЙ и здесь не
        /// решается.
        ///
        /// ⛔ Порог — ТОЛЬКО НА ПОКАЗ. Колонка кандидата из фита не убирается:
        /// эманацией радона видно неравновесие, когда связка `S70` выключена, —
        /// и ровно ради этого случая свободные амплитуды и оставлены.
        /// </summary>
        public const double MinTotalYieldPercent = 1.0;

        /// <summary>Снимок представления для состояния БЕЗ результата: одна строка состояния.</summary>
        public static FsaPresentation OfStatus(string status)
        {
            var presentation = new FsaPresentation();
            if (!string.IsNullOrEmpty(status))
            {
                presentation.Rows.Add(new FsaReportRow
                {
                    Kind = FsaReportRowKind.Status,
                    Name = status,
                    Value = string.Empty
                });
            }

            return presentation;
        }

        /// <summary>
        /// Собрать представление. <paramref name="matrixOldFormat"/> —
        /// <see cref="FsaAnalysisSession.ResponseMatrixOldFormat"/> на момент
        /// сборки: признак живёт у сеанса, а не у результата, потому что
        /// матрица бракуется ДО разбора, и <c>result</c> о ней не знает.
        /// </summary>
        public static FsaPresentation Build(FsaResult result, FsaGrouping grouping, bool matrixOldFormat)
        {
            if (result == null)
            {
                return OfStatus(null);
            }

            var presentation = new FsaPresentation
            {
                Source = result,
                RequestedGrouping = grouping,
                MatrixOldFormat = matrixOldFormat,
                ParentGroupingAllowed = result.ParentGroupingAllowed,
                // ⛔ КОД причины, а не служебная строка результата (`A184`):
                // текст подсказки собирает вид из своих ресурсов, в обеих
                // культурах.
                ParentGroupingRefusalReason = result.ParentGroupingRefusalReason
            };

            // Родители — только при связанном ряде (`A145`, «Семантика
            // группировки»): у свободных дочерних предела родителя нет.
            // Недопустимый запрос молча показывает дочерних, а причина лежит
            // рядом — форме есть что сказать подсказкой.
            bool parents = grouping == FsaGrouping.Parents && result.ParentGroupingAllowed;
            presentation.Grouping = parents ? FsaGrouping.Parents : FsaGrouping.Daughters;

            List<FsaStackLayer> layers = parents
                ? BuildParentLayers(result, FsaResult.DefaultMaxNamedLayers)
                : result.BuildStackedLayers(FsaResult.DefaultMaxNamedLayers);
            presentation.Layers = layers;

            // Цвет зависит от состава кадра: место в палитре берётся по
            // имени, а занятое отдаётся следующему свободному. Значит
            // раздавать цвета надо один раз на весь список, иначе отрисовка
            // и таблица разрешили бы столкновения по-разному.
            presentation.Colors = FsaPalette.Assign(layers.ConvertAll(l => l.Name));

            presentation.QualityText = QualityText(result, matrixOldFormat);
            presentation.Rows = BuildRows(result, presentation);
            return presentation;
        }

        // ------------------------------------------------------------------
        // Родительская группировка
        // ------------------------------------------------------------------

        /// <summary>
        /// Слои в РОДИТЕЛЬСКОМ режиме: члены одного
        /// <see cref="FsaStackLayer.DecayChainRoot"/> слиты в одну ленту корня
        /// ДО выбора верхних N (`A145`, «Семантика группировки»): кривые
        /// суммируются, сумм-пики суммируются отдельно, доли складываются, цвет
        /// и подпись — по корню; одиночные нуклиды и приборные образы остаются
        /// отдельными.
        ///
        /// Берутся ВСЕ дочерние слои без свёртки
        /// (<see cref="FsaResult.BuildStackedLayers"/> с бесконечным лимитом —
        /// те же кривые, тот же знаменатель, тот же отсев невидимых `S87`),
        /// поэтому сумма родительской ленты равна сумме показанных дочерних
        /// тождественно (критерий 8). Верхние N среди СЛИТЫХ строк отбираются
        /// по той же доле, что печатается (`S71`), остаток — «прочее»;
        /// порядок — тот же ранг и та же доля, что у дочерних.
        /// </summary>
        public static List<FsaStackLayer> BuildParentLayers(FsaResult result, int maxNamedLayers)
        {
            List<FsaStackLayer> full = result.BuildStackedLayers(int.MaxValue);
            int channels = result.Model != null ? result.Model.Length : 0;

            var merged = new List<FsaStackLayer>();
            var byRoot = new Dictionary<string, FsaStackLayer>(StringComparer.Ordinal);
            foreach (FsaStackLayer layer in full)
            {
                if (layer.Kind == FsaComponentKind.Nuisance || string.IsNullOrEmpty(layer.DecayChainRoot))
                {
                    merged.Add(layer);
                    continue;
                }

                FsaStackLayer parent;
                if (!byRoot.TryGetValue(layer.DecayChainRoot, out parent))
                {
                    parent = new FsaStackLayer
                    {
                        Name = layer.DecayChainRoot,
                        Kind = FsaComponentKind.Chain,
                        // Связка амплитуды у родительской строки — сам ряд:
                        // родители допустимы только при связанном ряде, и
                        // подпись «ряд X» (`S72`) читается по этому полю.
                        ChainRoot = layer.DecayChainRoot,
                        DecayChainRoot = layer.DecayChainRoot,
                        // (`AMBER274`, Ф14) родитель — по сплошному спектру, если все члены такие
                        BetaOnly = layer.BetaOnly,
                        Curve = new double[channels]
                    };
                    byRoot[layer.DecayChainRoot] = parent;
                    merged.Add(parent);
                }

                parent.BetaOnly &= layer.BetaOnly;

                double[] curve = parent.Curve;
                AddInto(ref curve, layer.Curve, channels);
                parent.Curve = curve;
                if (layer.SumPeakCurve != null)
                {
                    double[] sums = parent.SumPeakCurve;
                    AddInto(ref sums, layer.SumPeakCurve, channels);
                    parent.SumPeakCurve = sums;
                }

                // (`AMBER286`) пики членов — под строку родителя, тем же движением, что подслой
                AddLinesInto(parent, layer);
                AddEscapesInto(parent, layer, channels);     // (`AMBER311`)
                AddChannelsInto(parent, layer, channels);
                parent.SharePercent += layer.SharePercent;
            }

            // Верхние N нуклидных строк по доле; остальные — в «прочее».
            // Приборные образы (ранг 1) показываются всегда и в лимит не входят,
            // подложка (ранг 2) — тоже.
            var nuclides = new List<int>();
            for (int k = 0; k < merged.Count; k++)
            {
                if (LayerRank(merged[k]) == 0)
                {
                    nuclides.Add(k);
                }
            }

            nuclides.Sort((x, y) =>
            {
                int c = merged[y].SharePercent.CompareTo(merged[x].SharePercent);
                return c != 0 ? c : x.CompareTo(y);
            });

            var keep = new List<FsaStackLayer>();
            var rest = new List<FsaStackLayer>();
            var named = new HashSet<int>();
            for (int i = 0; i < nuclides.Count; i++)
            {
                if (i < maxNamedLayers)
                {
                    named.Add(nuclides[i]);
                }
            }

            for (int k = 0; k < merged.Count; k++)
            {
                if (LayerRank(merged[k]) != 0 || named.Contains(k))
                {
                    keep.Add(merged[k]);
                }
                else
                {
                    rest.Add(merged[k]);
                }
            }

            if (rest.Count > 0)
            {
                var other = new FsaStackLayer
                {
                    Name = FsaResult.OtherLayerName,
                    Kind = FsaComponentKind.Single,
                    BetaOnly = true,
                    Curve = new double[channels]
                };
                foreach (FsaStackLayer layer in rest)
                {
                    other.BetaOnly &= layer.BetaOnly;
                    double[] curve = other.Curve;
                    AddInto(ref curve, layer.Curve, channels);
                    other.Curve = curve;
                    if (layer.SumPeakCurve != null)
                    {
                        double[] sums = other.SumPeakCurve;
                        AddInto(ref sums, layer.SumPeakCurve, channels);
                        other.SumPeakCurve = sums;
                    }

                    AddLinesInto(other, layer);
                    AddEscapesInto(other, layer, channels);  // (`AMBER311`)
                    AddChannelsInto(other, layer, channels);
                    other.SharePercent += layer.SharePercent;
                }

                keep.Add(other);
            }

            // Порядок: нуклиды, потом приборные образы и «прочее», потом
            // подложка; внутри — по убыванию доли, устойчиво.
            int[] order = new int[keep.Count];
            for (int k = 0; k < order.Length; k++)
            {
                order[k] = k;
            }

            Array.Sort(order, (x, y) =>
            {
                int rx = LayerRank(keep[x]), ry = LayerRank(keep[y]);
                if (rx != ry)
                {
                    return rx.CompareTo(ry);
                }

                int c = keep[y].SharePercent.CompareTo(keep[x].SharePercent);
                return c != 0 ? c : x.CompareTo(y);
            });

            var ordered = new List<FsaStackLayer>(keep.Count);
            foreach (int k in order)
            {
                ordered.Add(keep[k]);
            }

            return ordered;
        }

        /// <summary>(`AMBER286`) Сумм-пики слагаемого — в список приёмника (записи общие, их никто не пишет).</summary>
        static void AddLinesInto(FsaStackLayer target, FsaStackLayer source)
        {
            if (source.SumPeakLines == null || source.SumPeakLines.Count == 0)
            {
                return;
            }

            if (target.SumPeakLines == null)
            {
                target.SumPeakLines = new List<FsaSumPeakLine>();
            }

            target.SumPeakLines.AddRange(source.SumPeakLines);
        }

        /// <summary>(`AMBER311`) Подслой и пики вылета слагаемого — в приёмник, как у сумм-пиков.</summary>
        static void AddEscapesInto(FsaStackLayer target, FsaStackLayer source, int channels)
        {
            if (source.EscapePeakCurve != null)
            {
                double[] escapes = target.EscapePeakCurve;
                AddInto(ref escapes, source.EscapePeakCurve, channels);
                target.EscapePeakCurve = escapes;
            }

            if (source.EscapeLines != null && source.EscapeLines.Count > 0)
            {
                if (target.EscapeLines == null)
                {
                    target.EscapeLines = new List<FsaEscapeLine>();
                }

                target.EscapeLines.AddRange(source.EscapeLines);
            }

            // (`AMBER311`) Обратное рассеяние — тем же движением.
            if (source.BackscatterCurve != null)
            {
                double[] humps = target.BackscatterCurve;
                AddInto(ref humps, source.BackscatterCurve, channels);
                target.BackscatterCurve = humps;
            }

            if (source.BackscatterLines != null && source.BackscatterLines.Count > 0)
            {
                if (target.BackscatterLines == null)
                {
                    target.BackscatterLines = new List<FsaBackscatterLine>();
                }

                target.BackscatterLines.AddRange(source.BackscatterLines);
            }
        }

        static void AddInto(ref double[] target, double[] source, int channels)
        {
            if (target == null)
            {
                target = new double[channels];
            }

            if (source == null)
            {
                return;
            }

            for (int i = 0; i < channels && i < source.Length; i++)
            {
                target[i] += source[i];
            }
        }

        /// <summary>
        /// (`S3`, `S175`) Сложить каналы, подложку и хвост тем же движением,
        /// что и саму ленту. При полной раскладке слагаемых свёртка и
        /// родительская группа сохраняют тождество <see cref="FsaStackLayer.ChannelCurves"/>.
        /// </summary>
        static void AddChannelsInto(FsaStackLayer target, FsaStackLayer source, int channels)
        {
            // (`S175`) Хвост образа — тем же движением, что и лента, и ДО
            // выхода по «каналов нет»: хвост есть у матричного образа и без
            // раскладки по каналам, а тождество слоя «Σ каналов = лента −
            // подложка − хвост» обязано пережить группировку.
            if (source.TailCurve != null)
            {
                double[] tail = target.TailCurve;
                AddInto(ref tail, source.TailCurve, channels);
                target.TailCurve = tail;
            }

            if (source.ChannelCurves == null)
            {
                return;
            }

            if (target.ChannelCurves == null)
            {
                target.ChannelCurves = new double[source.ChannelCurves.Length][];
            }
            else if (target.ChannelCurves.Length < source.ChannelCurves.Length)
            {
                // ⛔ (`AMBER274`, `Д3`) Восьмой канал (бета пробы) у второго слагаемого при
                // семи у первого — длину берёт большее, иначе канал теряется и Σ каналов
                // расходится с лентой.
                double[][] grown = target.ChannelCurves;
                Array.Resize(ref grown, source.ChannelCurves.Length);
                target.ChannelCurves = grown;
            }

            for (int c = 0; c < source.ChannelCurves.Length && c < target.ChannelCurves.Length; c++)
            {
                double[] row = target.ChannelCurves[c];
                AddInto(ref row, source.ChannelCurves[c], channels);
                target.ChannelCurves[c] = row;
            }

            if (source.ContinuumCurve != null)
            {
                double[] spread = target.ContinuumCurve;
                AddInto(ref spread, source.ContinuumCurve, channels);
                target.ContinuumCurve = spread;
            }
        }

        /// <summary>0 — нуклид, 1 — приборный образ и «прочее», 2 — подложка (то же правило, что у <see cref="FsaResult"/>).</summary>
        static int LayerRank(FsaStackLayer layer)
        {
            if (string.Equals(layer.Name, FsaResult.ContinuumLayerName, StringComparison.Ordinal))
            {
                return 2;
            }

            return layer.Kind == FsaComponentKind.Nuisance
                   || string.Equals(layer.Name, FsaResult.OtherLayerName, StringComparison.Ordinal)
                ? 1 : 0;
        }

        // ------------------------------------------------------------------
        // Строки отчёта
        // ------------------------------------------------------------------

        /// <summary>
        /// Порядок строк после успешного расчёта фиксирован (`A145`, «Таблица
        /// отчёта»): слои состава; сумм-пики; необнаруженные поимённо;
        /// свёрнутые необнаруженные; «без фона»; невязка; качество.
        /// </summary>
        /// <summary>
        /// (`AMBER274`, Э2) Текст строки слоя по имени ключа ресурса. Строки зовутся, только когда слой лёг
        /// (умолчание ключа — ВКЛ с 15.11.2026, `a274v`): ключи в `Properties/Resources*` по имени, без `Designer`.
        /// </summary>
        static string CrystalOwnText(string key)
        {
            return Resources.ResourceManager.GetString(key, Resources.Culture) ?? key;
        }

        static List<FsaReportRow> BuildRows(FsaResult result, FsaPresentation presentation)
        {
            var rows = new List<FsaReportRow>();
            List<FsaStackLayer> layers = presentation.Layers;

            // 1. Строки состава: квадратик цвета слоя, имя, доля.
            foreach (FsaStackLayer layer in layers)
            {
                rows.Add(new FsaReportRow
                {
                    Kind = FsaReportRowKind.Layer,
                    Name = RowName(layer.Name, layer.ChainRoot, layer.TiedTo),
                    Value = ShareText(layer),
                    Swatch = FsaSwatchKind.Solid,
                    Color = presentation.ColorOf(layer.Name),
                    Layer = layer,
                    BetaOnly = layer.BetaOnly,      // (`AMBER274`, Ф14)
                    // (`S174`, решение Amber 14.09.2026) Серый слой «континуум» —
                    // не компонент: у него нет нуклида и амплитуды, и человек,
                    // прочитавший «континуум 41 %», обязан узнать, ЧТО это.
                    // Подсказка называет оба его рода: подложка ниже порога
                    // доверия матрицы (число — из результата) и хвост выше
                    // последней линии; без матрицы — только хвост.
                    Hint = string.Equals(layer.Name, FsaResult.ContinuumLayerName, StringComparison.Ordinal)
                        ? (result.ContinuumSpreadFloorKev > 0.0
                            ? string.Format(CultureInfo.InvariantCulture, Resources.FSAContinuumLayerHintFloor,
                                            result.ContinuumSpreadFloorKev.ToString("f0", CultureInfo.InvariantCulture))
                            : Resources.FSAContinuumLayerHint)
                        : null
                });
            }

            // 1a. (`AMBER274`, Э2, 05.11.2026, `crit8`) СТРОКИ СЛОЯ
            // «СОБСТВЕННАЯ АКТИВНОСТЬ КРИСТАЛЛА». `FsaResult.CrystalOwn`
            // заполнялся, но в отчёт не попадал: читатель видел, что проба
            // изменилась, и не видел, чем. Строки — приборные, в состав пробы
            // не входят и в доли не складываются; поэтому серые и с отступом.
            if (result.CrystalOwn != null && result.CrystalOwn.Count > 0)
            {
                rows.Add(new FsaReportRow
                {
                    Kind = FsaReportRowKind.Layer,
                    Name = CrystalOwnText("FSAReportCrystalOwnHeader"),
                    Value = string.Empty,
                    Muted = true,
                    Hint = CrystalOwnText("FSAReportCrystalOwnHint"),
                });

                foreach (FsaCrystalOwnResult own in result.CrystalOwn)
                {
                    if (own == null)
                    {
                        continue;
                    }

                    string name = string.Format(CultureInfo.InvariantCulture, CrystalOwnText("FSAReportCrystalOwnRow"),
                                                // (`a274w`, находка) имя — `nucid` базы («138LA»); человеку — «La-138»,
                                                // как в окне матрицы (`FsaSampleLibrary.PrettyName`); от языка не зависит
                                                FsaSampleLibrary.PrettyName(own.Nuclide), own.Layer ?? string.Empty);
                    string value = own.Free
                        ? string.Format(CultureInfo.InvariantCulture, CrystalOwnText("FSAReportCrystalOwnFree"),
                                        own.ActivityBq, own.ActivitySigmaBq, own.Counts)
                        : string.Format(CultureInfo.InvariantCulture, CrystalOwnText("FSAReportCrystalOwnFixed"),
                                        own.ActivityBq, own.Counts);
                    rows.Add(new FsaReportRow
                    {
                        Kind = FsaReportRowKind.Layer,
                        Name = name,
                        Value = value,
                        Muted = true,
                        Indent = 1,
                        // (`AMBER320`, решение Amber 08.11.2026 вопросником: «Сумма отсчётов (Рекомендую)»)
                        // свёрнутый заголовок складывает отсчёты строк, как прочие группы
                        Counts = own.Counts,
                        Hint = CrystalOwnText("FSAReportCrystalOwnHint"),
                    });
                }
            }

            // 2. По строке на каждый нуклид со своими сумм-пиками: образец
            // узора в ЕГО цвете и его имя. Узор обязателен — читатель ищет на
            // графике узор, а не текст; цвет обязателен — иначе при двух
            // нуклидах с каскадами непонятно, чья штриховка какая. Доля не
            // печатается нарочно: сумм-пики уже посчитаны внутри доли своего
            // нуклида, и второе число рядом складывали бы с первым. Пометка
            // связки (`S72`) сюда не ставится: строка состава этого же нуклида
            // стоит выше и уже сказала её.
            foreach (FsaStackLayer layer in layers)
            {
                if (layer.SumPeakCurve == null)
                {
                    AddEscapeRows(rows, result, layer, presentation);     // (`AMBER311`)
                    AddBackscatterRows(rows, result, layer, presentation);
                    continue;
                }

                rows.Add(new FsaReportRow
                {
                    Kind = FsaReportRowKind.SumPeaks,
                    Name = string.Format(CultureInfo.InvariantCulture,
                                         Resources.FSASumPeakRow,
                                         FsaPalette.DisplayName(layer.Name)),
                    Value = string.Empty,
                    Swatch = FsaSwatchKind.SumPeakHatch,
                    Color = presentation.ColorOf(layer.Name),
                    Layer = layer
                });

                // (`AMBER286`) Под строкой нуклида — его ЗАМЕТНЫЕ сумм-пики поимённо, с
                // отступом и по энергии. Решения Amber 02.11.2026 вопросником, дословно:
                // «Под строкой нуклида — строки пиков (Рекомендую)», «Только заметные: видны
                // на графике (Рекомендую)». Доля и здесь не печатается — только отсчёты
                // самого пика: они уже внутри доли нуклида.
                foreach (FsaSumPeakGroup group in SumPeakGroups(result, layer.SumPeakLines))
                {
                    if (group.Shown)
                    {
                        rows.Add(SumPeakLineRow(group, layer, presentation.ColorOf(layer.Name)));
                    }
                }

                AddEscapeRows(rows, result, layer, presentation);         // (`AMBER311`)
                AddBackscatterRows(rows, result, layer, presentation);
            }

            // 3. «Не обнаружен» с пределом обнаружения (S9): имя серым — у
            // кандидата нет ленты и нет цвета; справа «< доля» той же колонкой
            // и той же мерой, что доли состава (S68). Формат G3 — три значащие
            // цифры, точность пределов выше трёх цифр была бы враньём.
            foreach (FsaCharacteristicLimit limit in UndetectedNamed(result))
            {
                rows.Add(new FsaReportRow
                {
                    Kind = FsaReportRowKind.Undetected,
                    Name = RowName(limit.Name,
                                   limit.Kind == FsaComponentKind.Chain ? limit.Name : null,
                                   limit.TiedTo),
                    Value = LimitText(LimitSharePercent(result, limit.DetectionLimitPeakCounts)),
                    Muted = true,
                    BetaOnly = limit.BetaOnly       // (`AMBER274`, Ф14)
                });
            }

            // ⛔ (`AMBER5`) ОБРАЗ ПРИБОРА, ПРЕДЪЯВЛЕННЫЙ И НЕ ВЫДЕЛИВШИЙСЯ,
            // НАЗЫВАЕТСЯ. Вопрос Amber 08.09.2026: «Где обратное рассеивание?»
            // — на `Чароит в домике` строки не было вовсе, хотя переключатель
            // стоял.
            //
            // Физика: рассеянный назад квант возвращается широким горбом около
            // 200 кэВ, и подложка модели тоже гладкая. При живой матрице спора
            // нет — рассеяние уже в ней, отдельный образ не строится
            // (~~`A83`~~). Без матрицы форма континуума неизвестна и свободна,
            // и гладкий горб внутри свободной гладкой подложки неразличим:
            // измерено на чароите — в полосе 120…280 кэВ подложка держит
            // 796 338 отсчётов из 872 542 (91 %), образу достаётся ноль.
            //
            // ⚠ Значение — СЛОВО, а не число, ровно по тому же доводу, по
            // какому у выделившегося рассеяния печатается «есть», а не доля
            // (~~`S85`~~, решение Amber 24.08.2026): величина зависит от
            // густоты узлов сплайна сильнее, чем от самого рассеяния.
            // Молчание же неотличимо от «образ не строился вовсе».
            if (result.SuppressedImages != null)
            {
                bool shown = false;
                foreach (FsaStackLayer layer in presentation.Layers)
                {
                    if (string.Equals(layer.Name, FsaResult.BackscatterLayerName,
                                      StringComparison.Ordinal))
                    {
                        shown = true;
                    }
                }

                foreach (FsaSuppressedImage image in result.SuppressedImages)
                {
                    if (shown || !string.Equals(image.Name, FsaResult.BackscatterLayerName,
                                                StringComparison.Ordinal))
                    {
                        continue;
                    }

                    rows.Add(new FsaReportRow
                    {
                        Kind = FsaReportRowKind.Undetected,
                        Name = FsaPalette.DisplayName(image.Name),
                        Value = Resources.FSANotResolvedNoShare,
                        Hint = Resources.FSANotResolvedHint,
                        Muted = true
                    });
                }
            }

            // 4. (S69) Кандидаты, которые АПРИОРИ не могут показать себя гаммой, —
            // одной строкой с суммарным пределом. Их предел не ограничивает
            // содержание ничем, и печатать его отдельным числом на каждого
            // значило бы выдавать за измерение то, что измерением не является.
            //
            // ⛔ Это ВТОРАЯ «прочие» в таблице, и она НЕ ТА, что в составе
            // (S71): та сворачивает ОБНАРУЖЕННЫХ сверх лимита названных, эта —
            // НЕ обнаруженных ниже порога выхода. Поэтому у неё своя подпись со
            // своим числом свёрнутых имён.
            //
            // ⚠ Сумма пределов как верхняя граница законна (если каждое
            // a_i < L_i, то Σa_i < ΣL_i), но доверительный уровень у суммы уже
            // не 95 %, и подпись этого не обещает.
            List<FsaCharacteristicLimit> folded = UndetectedFolded(result);
            if (folded.Count > 0)
            {
                double sum = 0.0;
                foreach (FsaCharacteristicLimit limit in folded)
                {
                    if (!double.IsNaN(limit.DetectionLimitPeakCounts))
                    {
                        sum += limit.DetectionLimitPeakCounts;
                    }
                }

                // (`AMBER6`) Свёрнутые НАЗЫВАЮТСЯ в подсказке. Свёртка сама по
                // себе верна (у этих кандидатов гамма-выход ниже порога, и
                // отдельный предел был бы обещанием измерения, которого нет),
                // но человек, спросивший «где радон?», обязан получить ответ,
                // а не пустую строку: имена есть, места в строке нет —
                // значит место подсказки.
                var names = new List<string>();
                foreach (FsaCharacteristicLimit limit in folded)
                {
                    names.Add(limit.Name);
                }

                rows.Add(new FsaReportRow
                {
                    Kind = FsaReportRowKind.UndetectedFolded,
                    Name = string.Format(CultureInfo.InvariantCulture,
                                         Resources.FSAUndetectedFoldedRow, folded.Count),
                    Value = LimitText(LimitSharePercent(result, sum)),
                    Hint = string.Join(", ", names.ToArray()),
                    Muted = true
                });
            }

            // 5. «БЕЗ ФОНА» (S44, решение Amber 15.08.2026) — ОТДЕЛЬНОЙ строкой
            // и красным, а не хвостом служебной пометки. Условие — по факту
            // вычитания: фона не подали вовсе или подали и отбросили — для
            // читающего разницы нет, разбор в обоих случаях идёт по
            // неочищенному спектру.
            if (!result.BackgroundUsed)
            {
                rows.Add(new FsaReportRow
                {
                    Kind = FsaReportRowKind.NoBackground,
                    Name = Resources.FSANoBackgroundMark,
                    Value = string.Empty,
                    Warning = true
                });
            }

            // ⛔ Строки «подавлено: …» здесь БОЛЬШЕ НЕТ — снята по прямому
            // указанию Amber 19.08.2026 (`S86`) и в `A145` не возвращается.

            // 6. (S51) НЕВЯЗКА МОДЕЛИ — читать надо её, а не χ²/ndf. (`S111`,
            // `A28`) Образец — ТА ЖЕ прямая клетка, что на графике, названная по
            // чёрной половине. ⛔ ЧИСЛО — ПЛОЩАДЬ НАРИСОВАННОЙ ЛЕНТЫ, ОБЕ
            // ПОЛОВИНЫ, знаки по чтению человека: ПЛЮС — модель ПРИПИСАЛА
            // лишнее, МИНУС — модели НЕ ХВАТИЛО. ε не снята — ею меряется
            // корпус (`FsaResult.ModelResidual`).
            //
            // ⛔ ФОРМАТ `f`, А НЕ `n` (`A244`, решение Amber 05.09.2026):
            // `n` несёт разделитель РАЗРЯДОВ даже на инвариантной культуре
            // (`1234.5` → `1,234.50`), а группировки разрядов нет вовсе. То же
            // у χ²/ndf ниже и у доли слоя в <see cref="ShareText"/>.
            //
            // ⛔ (`AMBER91`, П148 24.09.2026) Доли нет — пишется «—» с подсказкой,
            // а не «+0.0 / −0.0 %»: при чистом счёте полосы на уровне шума
            // (проба на уровне фона) знаменатель не определён
            // (<see cref="FsaResult.ResidualSharesDefined"/>), и ноль читался
            // бы «модель идеальна» при нарисованной ленте.
            bool residualDefined = result.ResidualSharesDefined;
            rows.Add(new FsaReportRow
            {
                Kind = FsaReportRowKind.Residual,
                Name = Resources.FSAModelResidualRow,
                Value = residualDefined
                    ? string.Format(CultureInfo.InvariantCulture,
                                    Resources.FSAResidualCountsValue,
                                    (100.0 * result.ResidualExcessShare).ToString("f1", CultureInfo.InvariantCulture),
                                    (100.0 * result.ResidualMissingShare).ToString("f1", CultureInfo.InvariantCulture))
                    : "—",
                Hint = residualDefined ? null : Resources.FSAResidualUndefinedHint,
                Warning = !residualDefined,
                Color = ResidualColor
            });

            // 7. Строка качества: полный текст пометок, χ²/ndf справа.
            //
            // ⛔ (`AMBER209`, решение Amber 06.10.2026 вопросником, дословно:
            // «Заменить на Пуассона») ЧИСЛО — χ²/ndf ПО СТАТИСТИКЕ ПУАССОНА
            // (<see cref="FsaResult.Chi2NdfPoisson"/>), а не χ² решателя
            // (<see cref="FsaResult.Chi2Ndf"/>): у решателя веса Хубера, и
            // срезанные им каналы в χ² почти не входят — на Lu176 Amber он
            // показывал 5.41 при 68.3 по Пуассону, на Th232 6.51 при 21.3.
            // Разлад модели в отчёте не был виден. Пуассоновский χ² — та же
            // мерка, что у корпуса (`chi2ndf_pois`), сравнимая между ключами
            // решателя. ⚠ σ-надувка погрешностей (строка ниже) по-прежнему
            // √(χ² решателя): менять её — менять погрешности и MDA, то есть
            // A/B корпуса; её подсказка называет источник.
            rows.Add(new FsaReportRow
            {
                Kind = FsaReportRowKind.Quality,
                Name = presentation.QualityText,
                Value = result.Chi2NdfPoisson.ToString("f2", CultureInfo.InvariantCulture)
            });

            return rows;
        }

        // ------------------------------------------------------------------
        // (`AMBER286`) Строки сумм-пиков поимённо
        // ------------------------------------------------------------------

        /// <summary>
        /// (`AMBER286`) Порог заметности строки сумм-пика, в σ счёта измеренного спектра в окне
        /// ±FWHM пика. Решение Amber 02.11.2026 вопросником, дословно: «Только заметные: видны на
        /// графике (Рекомендую)»; три сигмы — постановка распорядителя по этому решению. σ — та
        /// же, какой разбор судит значимость окна (`Σr/√ΣD` пиков вне состава и предупреждений
        /// по полосе): `√ΣD` по каналам окна, `D` — дисперсия фита (<see cref="FsaResult.FitVariance"/>).
        /// </summary>
        public const double SumPeakMinSigmas = 3.0;

        /// <summary>
        /// (`AMBER286`) Сумм-пики слоя, сведённые в строки: пики, чьи центры ближе FWHM на этой
        /// энергии, — одна строка (решение того же дня: «пики одной энергии в пределах FWHM —
        /// одной строкой, все пары — в подсказке»); порядок — по энергии. У каждой группы —
        /// площадь, средневзвешенные энергия и место, σ окна и признак «заметна»
        /// (<see cref="FsaSumPeakGroup.Shown"/>: площадь ≥ <see cref="SumPeakMinSigmas"/>·σ).
        ///
        /// Слияние — жадное по возрастанию канала: пик входит в группу, если от её
        /// средневзвешенного центра до него меньше средневзвешенной FWHM группы. Сравнение
        /// с центром, а не с соседом, нарочно: цепочка пиков через 0.9 FWHM иначе слилась бы в
        /// одну строку шириной во много FWHM.
        ///
        /// Пусто — пиков нет, ни один не лёг в полосу фита либо у результата нет дисперсии
        /// (<see cref="FsaResult.FitVariance"/> не заполнена — заметность судить нечем, и строки
        /// без неё не ставятся). Открыт пробе: приёмка судит ТЕ ЖЕ группы, что таблица.
        /// </summary>
        public static List<FsaSumPeakGroup> SumPeakGroups(FsaResult result, IList<FsaSumPeakLine> lines)
        {
            var groups = new List<FsaSumPeakGroup>();
            double[] variance = result != null ? result.FitVariance : null;
            if (lines == null || lines.Count == 0 || variance == null)
            {
                return groups;
            }

            int first = Math.Max(0, result.FirstChannel);
            int last = Math.Min(result.LastChannel, variance.Length - 1);
            var inBand = new List<FsaSumPeakLine>(lines.Count);
            foreach (FsaSumPeakLine line in lines)
            {
                if (line != null && line.Counts > 0.0 && line.FwhmChannels > 0.0
                    && !double.IsInfinity(line.Counts) && !double.IsInfinity(line.FwhmChannels)
                    && line.Channel >= first && line.Channel <= last)
                {
                    inBand.Add(line);
                }
            }

            // Устойчивый порядок: по каналу, затем по сумме квантов.
            var order = new int[inBand.Count];
            for (int k = 0; k < order.Length; k++)
            {
                order[k] = k;
            }

            Array.Sort(order, (x, y) =>
            {
                int c = inBand[x].Channel.CompareTo(inBand[y].Channel);
                if (c == 0)
                {
                    c = inBand[x].SumKev.CompareTo(inBand[y].SumKev);
                }

                return c != 0 ? c : x.CompareTo(y);
            });

            FsaSumPeakGroup open = null;
            foreach (int k in order)
            {
                FsaSumPeakLine line = inBand[k];
                if (open != null && line.Channel - open.Channel < open.FwhmChannels)
                {
                    open.Add(line);
                    continue;
                }

                open = new FsaSumPeakGroup();
                open.Add(line);
                groups.Add(open);
            }

            foreach (FsaSumPeakGroup group in groups)
            {
                int from = (int)Math.Floor(group.Channel - group.FwhmChannels);
                int to = (int)Math.Ceiling(group.Channel + group.FwhmChannels);
                double sum = 0.0;
                for (int i = Math.Max(from, first); i <= Math.Min(to, last); i++)
                {
                    if (variance[i] > 0.0 && variance[i] < FsaAnalyzer.MaskedVariance)
                    {
                        sum += variance[i];
                    }
                }

                group.FirstChannel = Math.Max(from, first);
                group.LastChannel = Math.Min(to, last);
                group.Sigma = Math.Sqrt(sum);
                group.Shown = group.Sigma > 0.0 && group.Counts >= SumPeakMinSigmas * group.Sigma;
                group.Lines.Sort((x, y) =>
                {
                    int c = y.Counts.CompareTo(x.Counts);
                    return c != 0 ? c : x.SumKev.CompareTo(y.SumKev);
                });
            }

            return groups;
        }

        /// <summary>
        /// (`AMBER286`) Строка группы: «Σ 1065 кэВ = 795.0 + 270.2 | N отсч.»; у слитой —
        /// сильнейшая пара и «и ещё k». Отступ под строкой нуклида — признаком
        /// <see cref="FsaReportRow.Indent"/> (рисует окно). Подсказка — все пары группы с
        /// нуклидом, суммой и отсчётами, и порог заметности числом. Числа — инвариантной
        /// культурой (`A242`), группировки разрядов нет (`A244`).
        /// </summary>
        static FsaReportRow SumPeakLineRow(FsaSumPeakGroup group, FsaStackLayer layer, Color color)
        {
            FsaSumPeakLine strongest = group.Lines[0];
            string pairs = PairText(strongest);
            if (group.Lines.Count > 1)
            {
                pairs = string.Format(CultureInfo.InvariantCulture, Resources.FSASumPeakLineMore,
                                      pairs, group.Lines.Count - 1);
            }

            var hint = new List<string>(group.Lines.Count + 1);
            foreach (FsaSumPeakLine line in group.Lines)
            {
                hint.Add(string.Format(CultureInfo.InvariantCulture, Resources.FSASumPeakLineHintPair,
                                       string.IsNullOrEmpty(line.Nuclide) ? FsaPalette.DisplayName(layer.Name) : line.Nuclide,
                                       PairText(line),
                                       line.SumKev.ToString("f1", CultureInfo.InvariantCulture),
                                       line.Counts.ToString("f0", CultureInfo.InvariantCulture)));
            }

            hint.Add(string.Format(CultureInfo.InvariantCulture, Resources.FSASumPeakLineHintSigma,
                                   (SumPeakMinSigmas * group.Sigma).ToString("f0", CultureInfo.InvariantCulture)));

            return new FsaReportRow
            {
                Kind = FsaReportRowKind.SumPeakLine,
                Name = string.Format(CultureInfo.InvariantCulture, Resources.FSASumPeakLineRow,
                                     group.EnergyKev.ToString("f0", CultureInfo.InvariantCulture), pairs),
                Value = string.Format(CultureInfo.InvariantCulture, Resources.FSASumPeakLineCounts,
                                      group.Counts.ToString("f0", CultureInfo.InvariantCulture)),
                Swatch = FsaSwatchKind.None,
                Color = color,
                Layer = layer,
                Indent = 1,
                Counts = group.Counts,          // (`AMBER320`) сумма у свёрнутого родителя
                FirstChannel = group.FirstChannel,  // (`AMBER327`) окно выделения на графике
                LastChannel = group.LastChannel,
                Hint = string.Join(Environment.NewLine, hint.ToArray())
            };
        }

        /// <summary>
        /// (`AMBER311`) Пики вылета слоя в группах — тем же правилом и порогом, что сумм-пики
        /// (<see cref="SumPeakGroups"/>: в пределах FWHM одна строка, заметна от 3σ), порознь для
        /// SE и DE, по возрастанию канала. Открыт пробе: приёмка судит ТЕ ЖЕ группы, что таблица.
        /// </summary>
        public static List<FsaSumPeakGroup> EscapeGroups(FsaResult result, IList<FsaEscapeLine> lines)
        {
            var single = new List<FsaSumPeakLine>();
            var twice = new List<FsaSumPeakLine>();
            if (lines != null)
            {
                foreach (FsaEscapeLine line in lines)
                {
                    (line.IsDouble ? twice : single).Add(line);
                }
            }

            List<FsaSumPeakGroup> groups = SumPeakGroups(result, single);
            groups.AddRange(SumPeakGroups(result, twice));
            groups.Sort((x, y) => x.Channel.CompareTo(y.Channel));
            return groups;
        }

        /// <summary>
        /// (`AMBER311`) Строки пиков вылета под нуклидом: «Tl-208 — пики вылета» и под ней заметные
        /// пики поимённо. Доля не печатается по тому же доводу, что у сумм-пиков: вылет уже внутри
        /// доли своего нуклида, и второе число рядом складывали бы с первым. Заголовок ставится
        /// только при заметной строке: у лёгких нуклидов вылет с линий выше 1146 кэВ не виден, и
        /// пустой заголовок был бы шумом.
        /// </summary>
        static void AddEscapeRows(List<FsaReportRow> rows, FsaResult result, FsaStackLayer layer, FsaPresentation presentation)
        {
            var shown = new List<FsaSumPeakGroup>();
            foreach (FsaSumPeakGroup group in EscapeGroups(result, layer.EscapeLines))
            {
                if (group.Shown)
                {
                    shown.Add(group);
                }
            }

            if (shown.Count == 0)
            {
                return;
            }

            Color color = presentation.ColorOf(layer.Name);
            rows.Add(new FsaReportRow
            {
                Kind = FsaReportRowKind.EscapePeaks,
                Name = string.Format(CultureInfo.InvariantCulture, CrystalOwnText("FSAEscapeRow"),
                                     FsaPalette.DisplayName(layer.Name)),
                Value = string.Empty,
                Swatch = FsaSwatchKind.EscapeHatch,
                Color = color,
                Layer = layer,
                Hint = CrystalOwnText("FSAEscapeRowHint")
            });
            foreach (FsaSumPeakGroup group in shown)
            {
                rows.Add(EscapeLineRow(group, layer, color));
            }
        }

        /// <summary>(`AMBER311`) Горбы обратного рассеяния слоя — тем же правилом заметности, что у вылетов. Открыт пробе.</summary>
        public static List<FsaSumPeakGroup> BackscatterGroups(FsaResult result, IList<FsaBackscatterLine> lines)
        {
            var list = new List<FsaSumPeakLine>();
            if (lines != null)
            {
                foreach (FsaBackscatterLine line in lines)
                {
                    list.Add(line);
                }
            }

            return SumPeakGroups(result, list);
        }

        /// <summary>
        /// (`AMBER311`) Строки обратного рассеяния под нуклидом: «Cs-137 — обратное рассеяние» и заметные горбы
        /// поимённо. Доля не печатается, как у вылетов: это часть доли своего нуклида.
        /// </summary>
        static void AddBackscatterRows(List<FsaReportRow> rows, FsaResult result, FsaStackLayer layer, FsaPresentation presentation)
        {
            var shown = new List<FsaSumPeakGroup>();
            foreach (FsaSumPeakGroup group in BackscatterGroups(result, layer.BackscatterLines))
            {
                if (group.Shown)
                {
                    shown.Add(group);
                }
            }

            if (shown.Count == 0)
            {
                return;
            }

            Color color = presentation.ColorOf(layer.Name);
            rows.Add(new FsaReportRow
            {
                Kind = FsaReportRowKind.Backscatter,
                Name = string.Format(CultureInfo.InvariantCulture, CrystalOwnText("FSABackscatterRow"),
                                     FsaPalette.DisplayName(layer.Name)),
                Value = string.Empty,
                Swatch = FsaSwatchKind.BackscatterHatch,
                Color = color,
                Layer = layer,
                Hint = CrystalOwnText("FSABackscatterRowHint")
            });
            foreach (FsaSumPeakGroup group in shown)
            {
                var strongest = (FsaBackscatterLine)group.Lines[0];
                string parent = strongest.ParentKev.ToString("f1", CultureInfo.InvariantCulture);
                if (group.Lines.Count > 1)
                {
                    parent = string.Format(CultureInfo.InvariantCulture, Resources.FSASumPeakLineMore,
                                           parent, group.Lines.Count - 1);
                }

                var hint = new List<string>(group.Lines.Count + 1);
                foreach (FsaSumPeakLine item in group.Lines)
                {
                    var line = (FsaBackscatterLine)item;
                    hint.Add(string.Format(CultureInfo.InvariantCulture, CrystalOwnText("FSABackscatterLineHintPair"),
                                           string.IsNullOrEmpty(line.Nuclide) ? FsaPalette.DisplayName(layer.Name) : line.Nuclide,
                                           line.ParentKev.ToString("f1", CultureInfo.InvariantCulture),
                                           line.EnergyKev.ToString("f0", CultureInfo.InvariantCulture),
                                           line.Counts.ToString("f0", CultureInfo.InvariantCulture)));
                }

                hint.Add(string.Format(CultureInfo.InvariantCulture, Resources.FSASumPeakLineHintSigma,
                                       (SumPeakMinSigmas * group.Sigma).ToString("f0", CultureInfo.InvariantCulture)));
                rows.Add(new FsaReportRow
                {
                    Kind = FsaReportRowKind.BackscatterLine,
                    Name = string.Format(CultureInfo.InvariantCulture, CrystalOwnText("FSABackscatterLine"),
                                         strongest.EnergyKev.ToString("f0", CultureInfo.InvariantCulture), parent),
                    Value = string.Format(CultureInfo.InvariantCulture, Resources.FSASumPeakLineCounts,
                                          group.Counts.ToString("f0", CultureInfo.InvariantCulture)),
                    Swatch = FsaSwatchKind.None,
                    Color = color,
                    Layer = layer,
                    Indent = 1,
                    Counts = group.Counts,      // (`AMBER320`)
                    FirstChannel = group.FirstChannel,  // (`AMBER327`)
                    LastChannel = group.LastChannel,
                    Hint = string.Join(Environment.NewLine, hint.ToArray())
                });
            }
        }

        /// <summary>(`AMBER311`) «SE 2127 кэВ от 2614.5 | N отсч.»; у слитой — сильнейшая линия и «и ещё k».</summary>
        static FsaReportRow EscapeLineRow(FsaSumPeakGroup group, FsaStackLayer layer, Color color)
        {
            var strongest = (FsaEscapeLine)group.Lines[0];
            string parent = strongest.ParentKev.ToString("f1", CultureInfo.InvariantCulture);
            if (group.Lines.Count > 1)
            {
                parent = string.Format(CultureInfo.InvariantCulture, Resources.FSASumPeakLineMore,
                                       parent, group.Lines.Count - 1);
            }

            var hint = new List<string>(group.Lines.Count + 1);
            foreach (FsaSumPeakLine item in group.Lines)
            {
                var line = (FsaEscapeLine)item;
                hint.Add(string.Format(CultureInfo.InvariantCulture, CrystalOwnText("FSAEscapeLineHintPair"),
                                       string.IsNullOrEmpty(line.Nuclide) ? FsaPalette.DisplayName(layer.Name) : line.Nuclide,
                                       line.ParentKev.ToString("f1", CultureInfo.InvariantCulture),
                                       line.EnergyKev.ToString("f0", CultureInfo.InvariantCulture),
                                       line.Counts.ToString("f0", CultureInfo.InvariantCulture)));
            }

            hint.Add(string.Format(CultureInfo.InvariantCulture, Resources.FSASumPeakLineHintSigma,
                                   (SumPeakMinSigmas * group.Sigma).ToString("f0", CultureInfo.InvariantCulture)));

            return new FsaReportRow
            {
                Kind = FsaReportRowKind.EscapePeakLine,
                Name = string.Format(CultureInfo.InvariantCulture,
                                     CrystalOwnText(strongest.IsDouble ? "FSAEscapeLineDe" : "FSAEscapeLineSe"),
                                     group.EnergyKev.ToString("f0", CultureInfo.InvariantCulture), parent),
                Value = string.Format(CultureInfo.InvariantCulture, Resources.FSASumPeakLineCounts,
                                      group.Counts.ToString("f0", CultureInfo.InvariantCulture)),
                Swatch = FsaSwatchKind.None,
                Color = color,
                Layer = layer,
                Indent = 1,
                Counts = group.Counts,          // (`AMBER320`)
                FirstChannel = group.FirstChannel,  // (`AMBER327`)
                LastChannel = group.LastChannel,
                Hint = string.Join(Environment.NewLine, hint.ToArray())
            };
        }

        /// <summary>(`AMBER286`) «795.0 + 270.2» (тройная — тремя слагаемыми), кэВ с десятыми.</summary>
        public static string PairText(FsaSumPeakLine line)
        {
            if (!(line.FromKev > 0.0) || !(line.WithKev > 0.0))
            {
                // пара не названа (суммирователь без разбора пар) — только сумма
                return line.SumKev.ToString("f1", CultureInfo.InvariantCulture);
            }

            string text = line.FromKev.ToString("f1", CultureInfo.InvariantCulture)
                          + " + " + line.WithKev.ToString("f1", CultureInfo.InvariantCulture);
            if (line.ThirdKev > 0.0)
            {
                text += " + " + line.ThirdKev.ToString("f1", CultureInfo.InvariantCulture);
            }

            return text;
        }

        /// <summary>
        /// ТЕКСТ строки качества целиком: «χ²/ndf» и хвост пометок за ним.
        ///
        /// ⛔ Чистая сборка текста, вынесенная из отрисовки (`A96`): сторожу не
        /// нужны ни вид, ни `Graphics`, ни окно, и он зовёт РОВНО ТО, что зовёт
        /// таблица. ⚠ Порядок пометок — их СТАРШИНСТВО (временная таблица на
        /// графике урезает хвост с конца, `S104`); менять порядок — решение
        /// Amber, а не построителя.
        /// </summary>
        public static string QualityText(FsaResult result, bool matrixOldFormat)
        {
            string quality = "χ²/ndf";

            // (`S104`) ВЕРДИКТ: состав пересилен одним приборным образом.
            // Правило и его двойник в корпусной мерке описаны у
            // <see cref="FsaResult.SuppressorName"/>; здесь только читатель.
            // Первым в хвосте, потому что хвост урезается с конца, а вердикт
            // важнее всего.
            if (result.CompositionSuppressed)
            {
                quality += Resources.FSASuppressedMark;
            }

            // Пометка S2: с матрицей отклика образы или без — всегда, одна из
            // двух. (`A50`) Третий случай отделён от второго: матрица У КРИВОЙ
            // ЕСТЬ, но посчитана прежним форматом файла. «Без матрицы» и
            // «матрица стара» лечатся по-разному.
            quality += result.ResponseMatrixUsed
                ? Resources.FSAMatrixMark
                : matrixOldFormat
                    ? Resources.FSAOldMatrixMark
                    : Resources.FSANoMatrixMark;

            // Каскадное суммирование отмечается только когда оно СРАБОТАЛО:
            // у состава без каскадов (Cs-137, K-40) поправка возвращает
            // единицы, и пометка сказала бы о работе, которой не было.
            if (result.CascadeSummingUsed)
            {
                quality += Resources.FSACascadeMark;
            }

            if (!result.EfficiencyUsed)
            {
                quality += Resources.FSANoEfficiencyMark;
            }

            // (`S44`, решение Amber 01.09.2026 «ПОКАЗЫВАТЬ В ОКНЕ») ФОН ПОДАН
            // И НЕ ВЗЯТ. Пометка стоит между «без кривой» и краем сетки, как
            // указано строкой реестра: это происшествие разбора, и хвост
            // урезается с конца, а сказать о невычтенном фоне важнее, чем о
            // крае сетки дрейфа.
            //
            // ⛔ ПРИЧИНА СЛОВАМИ ЖИВЁТ НЕ ЗДЕСЬ, а строкой блока «Качество
            // разбора» в окне отчёта (`A247`): этот хвост — цепочка коротких
            // пометок, целое предложение внутри него нечитаемо, и, главное,
            // экранного читателя у самого хвоста БОЛЬШЕ НЕТ — таблица
            // подменяет подпись строки качества на «χ²/ndf», а график берёт у
            // снимка только слои и цвета. Здесь пометка нужна модели и пробам.
            if (result.BackgroundRejected != null)
            {
                quality += Resources.FSABackgroundRejectedMark;
            }

            if (result.DriftOnGridEdge)
            {
                quality += Resources.FSADriftEdgeMark;
            }

            return quality;
        }

        /// <summary>
        /// (`S72`) ПОДПИСЬ СТРОКИ СОСТАВА, с пометкой связки равновесия.
        ///
        /// Связанная амплитуда и свободная — РАЗНЫЕ утверждения о пробе
        /// (решение Amber 18.08.2026): «Pb-212 23 %» при включённой галке
        /// значит «столько вышло из ОДНОЙ амплитуды ряда по закреплённой доле
        /// ветвления», при выключенной — «столько данные дали ЕМУ». Пометка
        /// идёт ТЕКСТОМ, а не цветом или значком. У колонки ряда, чьё имя и
        /// есть корень, второе имя не печатается.
        /// </summary>
        public static string RowName(string name, string chainRoot)
        {
            return RowName(name, chainRoot, null);
        }

        /// <summary>
        /// (`S171`) То же — с пометкой ПРИВЯЗКИ вырожденного члена: «Ra-224 —
        /// по Pb-212» / «Ra-224 — by Pb-212» (решение Amber 14.09.2026
        /// «Привязать к члену, с которым вырожден, пометить»). Третье
        /// утверждение о строке рядом с «своя амплитуда» и «ряд»: у
        /// привязанного связки ряда нет, и пометки не складываются.
        /// </summary>
        public static string RowName(string name, string chainRoot, string tiedTo)
        {
            string shown = FsaPalette.DisplayName(name);
            if (!string.IsNullOrEmpty(tiedTo))
            {
                return string.Format(CultureInfo.InvariantCulture, Resources.FSATiedMemberRow,
                                     shown, FsaPalette.DisplayName(tiedTo));
            }

            if (string.IsNullOrEmpty(chainRoot))
            {
                return shown;
            }

            string root = FsaPalette.DisplayName(chainRoot);
            return string.Equals(root, shown, StringComparison.Ordinal)
                ? string.Format(CultureInfo.InvariantCulture, Resources.FSAChainRow, shown)
                : string.Format(CultureInfo.InvariantCulture, Resources.FSAChainMemberRow, shown, root);
        }

        /// <summary>
        /// Правая колонка строки состава: доля слоя.
        ///
        /// ⛔ У обратного рассеяния доли НЕТ — печатается пометка о наличии
        /// (`S85`, решение Amber 24.08.2026): величина зависит от густоты узлов
        /// сплайна подложки сильнее, чем от самого рассеяния.
        ///
        /// ⛔ Формат `f2`, а не `n2`: группировки разрядов нет вовсе
        /// (`A244`, решение Amber 05.09.2026) — доля слоя бывает ≥ 1000 %
        /// у вырожденного разбора, и `n2` напечатал бы там `1,234.50`.
        /// </summary>
        public static string ShareText(FsaStackLayer layer)
        {
            if (string.Equals(layer.Name, FsaResult.BackscatterLayerName, StringComparison.Ordinal))
            {
                return Resources.FSAPresentNoShare;
            }

            return layer.SharePercent.ToString("f2", CultureInfo.InvariantCulture) + Resources.PercentCharacter;
        }

        /// <summary>Формат предела: три значащие цифры, как и прежде.</summary>
        public static string LimitText(double sharePercent)
        {
            string value = double.IsNaN(sharePercent) ? "?" : sharePercent.ToString("G3", CultureInfo.InvariantCulture);
            int exponentAt = value.IndexOf("E+", StringComparison.Ordinal);
            if (exponentAt >= 0)
            {
                int exponent = int.Parse(value.Substring(exponentAt + 2), CultureInfo.InvariantCulture);
                string digits = value.Substring(0, exponentAt).Replace(".", "");
                int digitCount = digits[0] == '-' ? digits.Length - 1 : digits.Length;
                value = digits + new string('0', exponent + 1 - digitCount);
            }

            return string.Format(CultureInfo.InvariantCulture,
                                 Resources.FSAMdaValue, value);
        }

        /// <summary>
        /// Доля, которую кандидат занял бы в составе, стой его амплитуда на
        /// пределе обнаружения, % (`S68`). ⛔ Знаменатель —
        /// <see cref="FsaResult.StackTotal"/>, ТОТ ЖЕ, которым считаются доли
        /// строк состава (решение Amber 18.08.2026). NaN — считать нечем.
        /// </summary>
        public static double LimitSharePercent(FsaResult result, double peakCounts)
        {
            return result.StackTotal > 0.0 && !double.IsNaN(peakCounts)
                ? 100.0 * peakCounts / result.StackTotal
                : double.NaN;
        }

        /// <summary>
        /// НЕ вошедшие в состав кандидаты библиотеки с определённым пределом
        /// обнаружения (S9). Вырожденные и без предела не показываются: врать
        /// порогом, которого нет, хуже, чем молчать.
        /// </summary>
        public static List<FsaCharacteristicLimit> Undetected(FsaResult result)
        {
            var found = new List<FsaCharacteristicLimit>();
            if (result.CharacteristicLimits == null)
            {
                return found;
            }

            foreach (FsaCharacteristicLimit limit in result.CharacteristicLimits)
            {
                if (!limit.Detected && !limit.Degenerate
                    && !double.IsNaN(limit.DetectionLimitRate)
                    && limit.DetectionLimitRate > 0.0)
                {
                    found.Add(limit);
                }
            }

            return found;
        }

        /// <summary>
        /// Кандидат показывается СВОЕЙ строкой: выход у него либо приличный,
        /// либо НЕИЗВЕСТЕН. ⚠ Неизвестный выход — это не «мал»: априорную сумму
        /// заполняет только сборка из баз; на прежнем пути состава её нет, и
        /// там список остаётся ровно таким, каким был (`S74`, решение Amber
        /// 23.08.2026).
        /// </summary>
        public static bool NamedUndetected(FsaCharacteristicLimit limit)
        {
            return double.IsNaN(limit.TotalYieldPercent)
                   || limit.TotalYieldPercent >= MinTotalYieldPercent;
        }

        public static List<FsaCharacteristicLimit> UndetectedNamed(FsaResult result)
        {
            var found = new List<FsaCharacteristicLimit>();
            foreach (FsaCharacteristicLimit limit in Undetected(result))
            {
                if (NamedUndetected(limit))
                {
                    found.Add(limit);
                }
            }

            return found;
        }

        /// <summary>Кандидаты, свёрнутые порогом выхода в одну строку (`S69`).</summary>
        public static List<FsaCharacteristicLimit> UndetectedFolded(FsaResult result)
        {
            var found = new List<FsaCharacteristicLimit>();
            foreach (FsaCharacteristicLimit limit in Undetected(result))
            {
                if (!NamedUndetected(limit))
                {
                    found.Add(limit);
                }
            }

            return found;
        }
    }
}
