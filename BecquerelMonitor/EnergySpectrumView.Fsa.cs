using BecquerelMonitor.FullSpectrumAnalysis;
using BecquerelMonitor.Properties;
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace BecquerelMonitor
{
    /// <summary>
    /// Отрисовка полноспектрального разложения (BackgroundMode.ShowFSA).
    ///
    /// Спектр показывается послойным стеком: снизу вверх идут вклады
    /// компонентов с разнесённой по ним подложкой континуума, верх стека — сумма
    /// модели, поверх линией — измеренный спектр за вычетом фона. Так читается
    /// сразу и состав («пирог» в легенде), и качество описания: там, где линия
    /// спектра отрывается от верха стека, у модели нет образа.
    ///
    /// (`A145`, этап 2) Вид НЕ считает и НЕ владеет результатом: разбор живёт в
    /// сеансе документа (<see cref="FsaAnalysisSession"/>), а слои, цвета и
    /// строки собирает <see cref="FsaPresentationBuilder"/> — одним снимком на
    /// график и на таблицу. Своего анализа у вида нет (критерий 4).
    ///
    /// (`A145`, этап 3) Вид отвечает ТОЛЬКО за ленты, штриховку сумм-пиков,
    /// невязку, линии и короткую строку состояния (<see cref="DrawFsaStatus"/>:
    /// «невозможно / ошибка» — «идёт пересчёт» снято 07.09.2026, см. там же).
    /// Перечень компонентов, пределы,
    /// предупреждения, невязка числом и строка качества живут в окне отчёта
    /// <see cref="FSAReportView"/>; прежней ручной таблицы под панелью
    /// курсора, её бюджета высоты и усечения хвоста качества здесь больше нет.
    ///
    /// (`AMBER45`, 18.09.2026) Второй режим показа — ОДИН СЛОЙ МАТРИЦЫ ОТКЛИКА
    /// (<see cref="FsaMatrixLayer"/>): та же стопка по компонентам, но каждый
    /// слой — только выбранным каналом (<see cref="FsaStackLayer.ChannelCurves"/>),
    /// без частей модели, у которых каналов нет. Либо он, либо прежний
    /// («All»): выбирает комбо «Matrix layer» окна отчёта. Лента невязки и
    /// метки опор в обоих режимах — от полной модели. Канал комптона с
    /// 19.09.2026 (П112) несёт и отвязанный хвост слоя (решение Amber: «Класть
    /// хвост в слой Compton») — правило одно, в <see cref="FsaMatrixLayers.CurveOf"/>.
    /// </summary>
    public partial class EnergySpectrumView
    {
        /// <summary>
        /// Сеанс разбора. Документ отдаёт виду СВОЙ
        /// (<see cref="DocEnergySpectrum.FsaSession"/>); вид без документа
        /// (пробы `FsaStackShot`, `FsaQualityRowProbe`) получает собственный при
        /// первом обращении.
        /// </summary>
        FsaAnalysisSession fsaSession;

        /// <summary>Положение «родители/дочерние» — настройка представления, в отпечаток не входит.</summary>
        FsaGrouping fsaGrouping = FsaGrouping.Daughters;

        // Буфер ломаной переиспользуется, как и у контура пика (причина выбора
        // ломаной — в комментарии к DrawFsaCurve).
        readonly List<Point> fsaCurveBuffer = new List<Point>();

        /// <summary>Снимок представления, построенный для текущего результата и группировки.</summary>
        FsaPresentation fsaPresentation;

        /// <summary>
        /// (`A246`) Имя слоя состава, ВЫБРАННОГО в таблице отчёта; null —
        /// выбора нет. Ставит окно отчёта (<see cref="FSAReportView"/>), с
        /// 06.10.2026 и окно результата (<see cref="DCResultView"/>), читает
        /// только отрисовка лент.
        /// </summary>
        string fsaHighlight;

        /// <summary>
        /// (П287) Зажигает ли <see cref="fsaHighlight"/> вместе со слоем своего имени
        /// ВЕСЬ СВЯЗАННЫЙ РЯД (слои с <see cref="FsaStackLayer.ChainRoot"/> = имени).
        /// Ставит окно результата (строка «Th-232 — ряд» — активность ряда целиком),
        /// окно отчёта — нет: его строка — свой слой. Подробно — у
        /// <see cref="SetFsaHighlight"/>.
        /// </summary>
        bool fsaHighlightWholeChain;

        /// <summary>
        /// (`AMBER327`) Выделена ли ЧАСТЬ ленты слоя <see cref="fsaHighlight"/> — подслой сумм-пиков,
        /// вылета или обратного рассеяния (строка-родитель «— сумм-пик» или её потомок в окне отчёта);
        /// <see cref="FsaLayerPart.None"/> — выделен слой целиком, как прежде. Ставит
        /// <see cref="SetFsaHighlightPart"/>, снимает любой <see cref="SetFsaHighlight"/>.
        /// </summary>
        FsaLayerPart fsaHighlightPart;

        /// <summary>
        /// (`AMBER327`) Окно выделенной части на шкале каналов данных: первый и последний канал
        /// строки-потомка (<see cref="FsaReportRow.FirstChannel"/>); −1 — часть целиком (строка группы).
        /// </summary>
        int fsaHighlightFirst = -1;

        int fsaHighlightLast = -1;

        /// <summary>
        /// (`A248`) Показывать ли ЛЕНТУ НЕВЯЗКИ поверх состава; ставит галочка
        /// окна отчёта (<see cref="FSAReportView"/>), читает
        /// <see cref="DrawFsaResidual"/>. Умолчание — показывать: до `A248`
        /// лента рисовалась всегда, и умолчание обязано это сохранить.
        /// </summary>
        bool fsaShowResidual = true;

        /// <summary>
        /// (`AMBER222`) Показывать ли ЛИНИЮ ИЗМЕРЕННОГО СПЕКТРА поверх состава;
        /// ставит галочка «Spectral data» окна отчёта (<see cref="FSAReportView"/>),
        /// читает <see cref="ShowFsaOverlay"/>. Умолчание — показывать, как было.
        /// </summary>
        bool fsaShowSpectralData = true;

        // Всё, что зависит только от разложения, а не от вьюпорта, считается
        // один раз на результат: кумулятивные кривые стека (низ и верх каждой
        // ленты), спектр за вычетом фона и точки прямых подписей. Раньше эти
        // массивы аллоцировались и суммировались на КАЖДЫЙ кадр — при 8192
        // каналах и семи слоях это сотни килобайт и лишние проходы на кадр.
        double[][] fsaCumulative;

        /// <summary>
        /// Верх подслоя сумм-пиков внутри ленты каждого слоя; null у слоя —
        /// сумм-пиков у него нет. Каскадные суммы принадлежат своему нуклиду,
        /// поэтому не отдельная лента, а штриховка внутри его же ленты: в
        /// легенде и в «пироге» они остаются частью нуклида.
        /// </summary>
        double[][] fsaSumPeakLevel;

        /// <summary>
        /// (`AMBER311`) Верх подслоя пиков вылета каждого слоя и его низ: кладётся над подслоем
        /// сумм-пиков, в той же ленте, встречным штрихом. null — вылетов у слоя нет, либо режим
        /// канала (там лента канала и есть вылет, отдельно штриховать нечего).
        /// </summary>
        double[][] fsaEscapeLevel;

        double[][] fsaEscapeBase;

        /// <summary>(`AMBER311`) Подслой обратного рассеяния: над вылетами той же ленты, своим штрихом; только при «All».</summary>
        double[][] fsaBackscatterLevel;

        double[][] fsaBackscatterBase;

        double[] fsaZeroLevel;
        double[] fsaNetSpectrum;

        // ------------------------------------------------------------------
        // (`AMBER45`) РЕЖИМ ПОКАЗА СЛОЯ МАТРИЦЫ ОТКЛИКА
        // ------------------------------------------------------------------

        /// <summary>
        /// (`AMBER45`) Что просит показать комбо «Matrix layer» окна отчёта:
        /// все каналы (стопка как есть) или один канал. Настройка ПОКАЗА, в
        /// отпечаток не входит; ставит окно через документ
        /// (<see cref="DocEnergySpectrum.FsaMatrixLayer"/>).
        /// </summary>
        FsaMatrixLayer fsaMatrixLayer = FsaMatrixLayer.All;

        /// <summary>
        /// Режим, в котором СОБРАН кадр (<see cref="BuildFsaFrameData"/>):
        /// равен <see cref="fsaMatrixLayer"/>, кроме случая, когда каналов у
        /// стопки нет вовсе (матрицы нет) — тогда здесь
        /// <see cref="FsaMatrixLayer.All"/>, что бы ни просили. Читают пробы:
        /// «режим канала недостижим без матрицы» проверяется этим полем.
        /// </summary>
        FsaMatrixLayer fsaFrameLayer = FsaMatrixLayer.All;

        /// <summary>
        /// Слои, НАРИСОВАННЫЕ стопкой в этом кадре, по порядку снизу вверх:
        /// при «All» — все слои представления (та же ссылка), при канале —
        /// только слои с раскладкой по каналам (<see cref="FsaMatrixLayers.Drawn"/>).
        /// Индекс k здесь — тот же, что у <see cref="fsaCumulative"/>[k].
        /// </summary>
        List<FsaStackLayer> fsaStack;

        /// <summary>
        /// Кривая, которой нарисован k-й слой стопки: при «All» — его лента
        /// <see cref="FsaStackLayer.Curve"/>, при канале —
        /// <see cref="FsaStackLayer.ChannelCurves"/>[канал] (пустой канал —
        /// пустой массив), у канала комптона — канал + отвязанный хвост слоя
        /// (П112, <see cref="FsaMatrixLayers.CurveOf"/>). Держится ради проб
        /// (`FsaStackShot --dump=`, `FsaChannelViewProbe`): выгружается то,
        /// что нарисовано, а не пересказ.
        /// </summary>
        double[][] fsaStackCurves;

        /// <summary>
        /// (`AMBER274`, полоса `a274c`) Есть ли у k-го слоя стопки этого кадра отрицательный участок кривой:
        /// знакопеременный канал «Бета пробы» под пиком гаммы уходит в минус (вынос из пика). Только у таких
        /// слоёв рисуется минус (<see cref="DrawFsaMinus"/>); у прочих — ни одного пикселя сверх прежнего.
        /// </summary>
        bool[] fsaStackNegative;

        /// <summary>
        /// Верх ПОЛНОЙ модели — сумма лент ВСЕХ слоёв представления. При «All»
        /// это та же ссылка, что верх стопки <see cref="fsaCumulative"/>[последний]
        /// (побитово, тот же порядок сложения); при канале стопка ниже, а лента
        /// невязки и метки опор по-прежнему идут от полной модели (уточнение
        /// Amber 18.09.2026: невязка — «Как есть, по своей галке»).
        /// </summary>
        double[] fsaModelTop;

        /// <summary>Пустая кривая для слоя, у которого запрошенного канала нет.</summary>
        static readonly double[] FsaEmptyCurve = new double[0];

        /// <summary>
        /// Сеанс разбора, на который подписан вид. Присваивает документ при
        /// создании вида; подписка переезжает вместе с ним.
        /// </summary>
        internal FsaAnalysisSession FsaSession
        {
            get
            {
                if (this.fsaSession == null)
                {
                    this.FsaSession = new FsaAnalysisSession();
                }

                return this.fsaSession;
            }

            set
            {
                if (ReferenceEquals(this.fsaSession, value))
                {
                    return;
                }

                if (this.fsaSession != null)
                {
                    this.fsaSession.Completed -= this.FsaSessionCompleted;
                }

                this.fsaSession = value;
                if (this.fsaSession != null)
                {
                    this.fsaSession.Completed += this.FsaSessionCompleted;
                }

                this.ForgetFsaPresentation();
            }
        }

        /// <summary>
        /// Группировка строк и лент: родители/дочерние. Смена НЕ трогает сеанс
        /// и не запускает разбор — перестраивается только представление
        /// (критерий 7). Ставит окно отчёта (этап 3).
        /// </summary>
        internal FsaGrouping FsaGrouping
        {
            get
            {
                return this.fsaGrouping;
            }

            set
            {
                if (this.fsaGrouping == value)
                {
                    return;
                }

                this.fsaGrouping = value;
                this.ForgetFsaPresentation();
                this.Invalidate();
            }
        }

        /// <summary>
        /// (`AMBER45`) СЛОЙ МАТРИЦЫ ОТКЛИКА НА ГРАФИКЕ — «все» (стопка как
        /// есть) или один канал <see cref="EfficiencyMaker.EfficiencySimulator.ResponseChannel"/>.
        /// Ставит окно отчёта через документ (<see cref="DocEnergySpectrum.FsaMatrixLayer"/>),
        /// как группировку; читает <see cref="BuildFsaFrameData"/>.
        ///
        /// ⛔ Это ПРАВКА ВИДА, И ТОЛЬКО ВИДА, как <see cref="FsaShowResidual"/>:
        /// ни разбор, ни снимок представления (слои, цвета, строки таблицы) от
        /// неё не меняются — перестраиваются только кадровые массивы стопки, и
        /// пересчёт не заказывается. Поэтому здесь сбрасывается
        /// <see cref="fsaCumulative"/>, а не всё представление: список слоёв и
        /// раздача цветов те же, и строить их второй раз незачем.
        ///
        /// Просят канал, а каналов у стопки нет (матрицы нет) — кадр собирается
        /// как «All» (<see cref="fsaFrameLayer"/>); просьба помнится и вступает
        /// в силу на следующем спектре с матрицей, как просьба о родителях.
        /// </summary>
        internal FsaMatrixLayer FsaMatrixLayer
        {
            get
            {
                return this.fsaMatrixLayer;
            }

            set
            {
                if (this.fsaMatrixLayer == value)
                {
                    return;
                }

                this.fsaMatrixLayer = value;
                this.fsaCumulative = null;
                this.Invalidate();
            }
        }

        /// <summary>
        /// (`A246`, решение Amber 05.09.2026) ВЫДЕЛЕННЫЙ КОМПОНЕНТ СОСТАВА —
        /// имя слоя (<see cref="FsaStackLayer.Name"/>), выбранного строкой в
        /// таблице отчёта; null — выбора нет.
        ///
        /// Выделение делается ПРИГЛУШЕНИЕМ ОСТАЛЬНЫХ: выбранная лента остаётся
        /// в полном цвете, прочие бледнеют (<see cref="MuteFsaColor"/>).
        /// Штриховка на эту роль не годится — она занята сумм-пиками.
        ///
        /// ⛔ Ни расчёта, ни представления это не трогает: ни один слой, ни одна
        /// кривая и ни одно число от выделения не меняются — меняется ТОЛЬКО
        /// краска. Поэтому здесь не сбрасывается ни снимок представления, ни
        /// кадровые массивы, и пересчёт не заказывается: одна перерисовка.
        ///
        /// (П287) Сеттер — выбор строки ОКНА ОТЧЁТА: горит РОВНО слой этого имени,
        /// ряд за ним не тянется (<see cref="SetFsaHighlight"/> с <c>false</c>).
        /// </summary>
        internal string FsaHighlight
        {
            get
            {
                return this.fsaHighlight;
            }

            set
            {
                this.SetFsaHighlight(value, false);
            }
        }

        /// <summary>
        /// (П287) Горит ли с <see cref="FsaHighlight"/> весь связанный ряд — только
        /// для чтения; ставится вместе с именем через <see cref="SetFsaHighlight"/>.
        /// </summary>
        internal bool FsaHighlightWholeChain
        {
            get
            {
                return this.fsaHighlightWholeChain;
            }
        }

        /// <summary>
        /// (П287) Выделить слой состава: <paramref name="layer"/> — имя слоя
        /// (<see cref="FsaStackLayer.Name"/>), null — снять выделение;
        /// <paramref name="wholeChain"/> — зажечь вместе с ним весь связанный ряд,
        /// корнем которого он назван (слои с <see cref="FsaStackLayer.ChainRoot"/> =
        /// <paramref name="layer"/>).
        ///
        /// Решение Amber 14.10.2026 вопросником, дословно: «В отчёте — только лента
        /// корня: как до ночи — в отчёте строка ряда зажигает ленту Th-232, остальное
        /// гаснет; окно результата — весь ряд.» Строка ОТЧЁТА — один слой стека, и
        /// зажигает она ровно свою ленту (<c>false</c>, сеттер
        /// <see cref="FsaHighlight"/>); строка ОКНА РЕЗУЛЬТАТА «Th-232 — ряд» —
        /// активность ряда целиком, и горит весь ряд (<c>true</c>, П260). Различает их
        /// только вызывающий: имя у строки ряда и у слоя корня одно.
        /// </summary>
        internal void SetFsaHighlight(string layer, bool wholeChain)
        {
            string next = string.IsNullOrEmpty(layer) ? null : layer;
            bool chain = next != null && wholeChain;
            if (string.Equals(this.fsaHighlight, next, StringComparison.Ordinal)
                && this.fsaHighlightWholeChain == chain
                && this.fsaHighlightPart == FsaLayerPart.None)
            {
                return;
            }

            this.fsaHighlight = next;
            this.fsaHighlightWholeChain = chain;
            this.fsaHighlightPart = FsaLayerPart.None;
            this.fsaHighlightFirst = -1;
            this.fsaHighlightLast = -1;
            this.Invalidate();
        }

        /// <summary>(`AMBER327`) Выделенная часть ленты слоя <see cref="FsaHighlight"/>; только для чтения.</summary>
        internal FsaLayerPart FsaHighlightPart
        {
            get
            {
                return this.fsaHighlightPart;
            }
        }

        /// <summary>(`AMBER327`) Первый канал окна выделенной части; −1 — часть целиком.</summary>
        internal int FsaHighlightFirstChannel
        {
            get
            {
                return this.fsaHighlightFirst;
            }
        }

        /// <summary>(`AMBER327`) Последний канал окна выделенной части; −1 — часть целиком.</summary>
        internal int FsaHighlightLastChannel
        {
            get
            {
                return this.fsaHighlightLast;
            }
        }

        /// <summary>
        /// (`AMBER327`) Выделить ЧАСТЬ ленты слоя — строку отчёта «— сумм-пик», «— пики вылета»,
        /// «— обратное рассеяние» (<paramref name="first"/> = <paramref name="last"/> = −1: подслой
        /// целиком, то есть все потомки строки) или её потомка (окно потомка в каналах данных).
        ///
        /// Задача Amber 11.11.2026, дословно: «Если выбираются пики суммирования, обратного рассеяние
        /// и прочие пики, которые раскрываются треугольником, нужно их выделать на спектре при нажатии
        /// на них мышкой. При этом слой основного родителя должнен становится мало заметным, по
        /// аналогии как сейчас отрисовываются не выбранные слои. НО! Не так блёкло. Думаю, в половину
        /// того визуала.»; решение вопросником того же дня: «Прочие как невыбранные, сейчас
        /// (Рекомендую)». Отсюда три краски (<see cref="ShowFsaOverlay"/>): выбранная часть — в полном
        /// цвете; лента её слоя и прочие его подслои — приглушены ВДВОЕ слабее
        /// (<see cref="HalfMuteFsaColor"/>); прочие слои — как невыбранные (<see cref="MuteFsaColor"/>).
        ///
        /// Своей кривой у пика-потомка в разборе нет — подслой родителя один на все его пики
        /// (<see cref="FsaStackLayer.SumPeakCurve"/> и соседи); потомок выделяет подслой в своём окне
        /// ±FWHM (<see cref="FsaReportRow.FirstChannel"/>), том же, по которому взята его σ. ⛔ Как и
        /// <see cref="FsaHighlight"/>, меняется ТОЛЬКО краска: ни расчёта, ни представления, одна
        /// перерисовка. Ряд за слоем не тянется (окно отчёта, П287).
        /// </summary>
        internal void SetFsaHighlightPart(string layer, FsaLayerPart part, int first, int last)
        {
            string next = string.IsNullOrEmpty(layer) ? null : layer;
            if (next == null || part == FsaLayerPart.None)
            {
                this.SetFsaHighlight(next, false);
                return;
            }

            if (first < 0 || last < first)
            {
                first = -1;
                last = -1;
            }

            if (string.Equals(this.fsaHighlight, next, StringComparison.Ordinal)
                && !this.fsaHighlightWholeChain && this.fsaHighlightPart == part
                && this.fsaHighlightFirst == first && this.fsaHighlightLast == last)
            {
                return;
            }

            this.fsaHighlight = next;
            this.fsaHighlightWholeChain = false;
            this.fsaHighlightPart = part;
            this.fsaHighlightFirst = first;
            this.fsaHighlightLast = last;
            this.Invalidate();
        }

        /// <summary>
        /// (`A248`, задача Amber 05.09.2026) ПОКАЗЫВАТЬ ЛИ ЛЕНТУ НЕВЯЗКИ. Ставит
        /// шестая галочка блока «Дополнительные компоненты модели» окна отчёта
        /// (<see cref="FSAReportView"/>); умолчание — показывать.
        ///
        /// ⛔ ЭТО ПРАВКА ВИДА, И ТОЛЬКО ВИДА. Ни разбор, ни представление, ни
        /// одно число от неё не меняются: доли компонентов, χ²/ndf и сама
        /// величина невязки при любом положении признака те же, и строка
        /// невязки в таблице отчёта остаётся на месте (решение Amber 05.09.2026:
        /// «гасится ТОЛЬКО лента на графике»). Поэтому здесь, как и у
        /// <see cref="FsaHighlight"/>, одна перерисовка — ни сброса снимка
        /// представления, ни кадровых массивов, ни заказа пересчёта.
        ///
        /// ⚠ Пять соседних галочек того же блока, наоборот, МЕНЯЮТ модель и
        /// ведут к пересчёту (<see cref="FsaCalculationOptions"/>). Эта — нет, и
        /// в <see cref="FsaCalculationOptions"/> ей делать нечего: отпечаток
        /// разбора от неё меняться не должен, иначе снятая лента стоила бы
        /// человеку полного пересчёта.
        /// </summary>
        internal bool FsaShowResidual
        {
            get
            {
                return this.fsaShowResidual;
            }

            set
            {
                if (this.fsaShowResidual == value)
                {
                    return;
                }

                this.fsaShowResidual = value;
                this.Invalidate();
            }
        }

        /// <summary>
        /// (`AMBER222`, задача Amber 12.10.2026) ПОКАЗЫВАТЬ ЛИ ДАННЫЕ СПЕКТРА на
        /// графике FSA. Постановка дословно: «когда включена, отображать данные по
        /// спектру (зелёные линии гистограммы на экране EnergySpectrumView. Когда
        /// выключена - отображать только данные FSA с учётом галочки Model
        /// Residual.» Ставит галочка «Spectral data» группы показа окна отчёта;
        /// умолчание — показывать.
        ///
        /// Гасится ровно линия измерения (<see cref="fsaNetSpectrum"/>) — то, что
        /// принадлежит спектру, а не разбору. Стопка состава, белая линия суммы
        /// модели, метки опор и лента невязки — данные FSA и остаются; лента
        /// невязки подчиняется только своей галочке (<see cref="FsaShowResidual"/>),
        /// и её половина «не описано» по-прежнему штрихуется цветом линии
        /// спектра: она сама — невязка, а не спектр.
        ///
        /// ⛔ Правка вида, и только вида, как <see cref="FsaShowResidual"/>: ни
        /// разбор, ни представление, ни одно число от неё не меняются — одна
        /// перерисовка. Вне режима <see cref="BackgroundMode.ShowFSA"/> и пока
        /// результата разбора нет, спектр рисуется обычным путём при любом
        /// положении признака: там FSA показывать нечего, и график без спектра был
        /// бы пуст.
        /// </summary>
        internal bool FsaShowSpectralData
        {
            get
            {
                return this.fsaShowSpectralData;
            }

            set
            {
                if (this.fsaShowSpectralData == value)
                {
                    return;
                }

                this.fsaShowSpectralData = value;
                this.Invalidate();
            }
        }

        /// <summary>
        /// (`AMBER222`) Стопка FSA нарисована В ЭТОМ КАДРЕ: ставит
        /// <see cref="ShowFsaOverlay"/> перед успешным выходом, снимает начало
        /// <c>DrawChart</c>. Кадровые массивы (<see cref="fsaCumulative"/> и
        /// соседи) после этого — ровно то, что на экране.
        /// </summary>
        bool fsaFrameDrawn;

        /// <summary>
        /// (`AMBER222`, задача Amber 12.10.2026) КОНЕЦ ЛИНИИ ПИКА на графике FSA —
        /// верх того, что нарисовано в экранном столбце <paramref name="x"/>.
        /// Постановка дословно: «Обрати внимание на вертикальные линии пиков. При
        /// изменении галочек они недостают до пика или наоборот - углубляются в
        /// него. Можно ли поправить это, чтобы выглядело эстетично?»; решение
        /// вопросником того же дня, дословно: «В верх нарисованного (Рекомендую)»:
        /// <list type="bullet">
        /// <item>«Spectral data» вкл — линия измерения (<see cref="fsaNetSpectrum"/>), как было;</item>
        /// <item>выкл — верх стопки (<see cref="fsaCumulative"/>, при слое матрицы — верх
        /// стопки канала); при «Model residual» вкл — ещё и верх клетки невязки
        /// (<see cref="DrawFsaResidual"/>: от модели до измерения, обеими знаками), если
        /// она выше стопки.</item>
        /// </list>
        /// Значение берётся с канала, который РИСУЕТСЯ в этом столбце
        /// (<see cref="ChannelAtPixel"/>), а не с канала пика: при нескольких каналах
        /// на пиксель они расходятся, и линия не попадала бы в кромку на пиксель-два.
        /// <c>false</c> — стопки в этом кадре нет (не режим FSA, разбора ещё нет):
        /// конец считает прежний путь <see cref="PeakTopY"/>.
        /// </summary>
        bool TryFsaPeakTopY(int x, out int y)
        {
            y = 0;
            double[][] cumulative = this.fsaCumulative;
            if (!this.fsaFrameDrawn || cumulative == null || cumulative.Length == 0
                || this.energySpectrum == null || this.energyCalibration == null)
            {
                return false;
            }

            double[] stackTop = cumulative[cumulative.Length - 1];
            double[] net = this.fsaNetSpectrum;
            double[] model = this.fsaModelTop;
            int channel = this.ChannelAtPixel(this.energySpectrum, this.energyCalibration, x);
            if (stackTop == null || channel < 0 || channel >= stackTop.Length)
            {
                return false;
            }

            // (прототип 26.10.2026) значения — те, что нарисованы в столбце:
            // при сжатии сумма его каналов, иначе канал карты
            double top;
            if (this.fsaShowSpectralData)
            {
                if (net == null || channel >= net.Length || !this.TryColumnValue(net, x, out top))
                {
                    return false;
                }
            }
            else
            {
                this.TryColumnValue(stackTop, x, out top);
                if (this.fsaShowResidual && net != null && model != null
                    && channel < net.Length && channel < model.Length)
                {
                    double modelValue, netValue;
                    this.TryColumnValue(model, x, out modelValue);
                    this.TryColumnValue(net, x, out netValue);
                    top = Math.Max(top, Math.Max(modelValue, netValue));
                }
            }

            y = this.GetSpectrumValueY(this.ScaleFsaValue(top));
            return true;
        }

        /// <summary>Доля непрозрачности приглушённой ленты (у полноцветной — 230).</summary>
        const int MutedBandAlpha = 64;

        /// <summary>Насколько приглушённый цвет сдвинут к своему же серому, доля.</summary>
        const double MutedBandDesaturation = 0.6;

        /// <summary>
        /// (`A246`) ПРИГЛУШЁННЫЙ цвет ленты: та же краска, сдвинутая к своему
        /// серому и залитая много прозрачнее.
        ///
        /// ⚠ Приглушение сделано ПРОЗРАЧНОСТЬЮ, а не подмешиванием белого или
        /// чёрного, НАРОЧНО — и это единственный способ, работающий на обеих
        /// темах: цвет поля графика задаёт человек
        /// (<see cref="ColorConfig.BackgroundColor"/>), и лента с малой альфой
        /// уходит к ТОМУ фону, какой под ней есть, — к светлому на светлой теме
        /// и к тёмному на тёмной. Подмешивание постоянного цвета на одной из
        /// двух тем давало бы обратное: «приглушённая» лента становилась бы
        /// КОНТРАСТНЕЕ полноцветной.
        ///
        /// Ленты стека не перекрываются (слой k занимает полосу между
        /// накоплениями k−1 и k), поэтому под приглушённой лентой лежит поле, а
        /// не соседний слой, и прозрачность не путает цвета между собой.
        /// </summary>
        static Color MuteFsaColor(Color color)
        {
            double grey = 0.30 * color.R + 0.59 * color.G + 0.11 * color.B;
            return Color.FromArgb(MutedBandAlpha,
                                  MuteChannel(color.R, grey),
                                  MuteChannel(color.G, grey),
                                  MuteChannel(color.B, grey));
        }

        static int MuteChannel(int value, double grey)
        {
            return MuteChannel(value, grey, MutedBandDesaturation);
        }

        static int MuteChannel(int value, double grey, double desaturation)
        {
            int muted = (int)Math.Round(value + (grey - value) * desaturation);
            return muted < 0 ? 0 : muted > 255 ? 255 : muted;
        }

        /// <summary>Непрозрачность ленты в полном цвете.</summary>
        const int FullBandAlpha = 230;

        /// <summary>
        /// (`AMBER327`) Непрозрачность ленты, приглушённой ВДВОЕ СЛАБЕЕ невыбранной: середина между
        /// полным цветом (<see cref="FullBandAlpha"/>) и приглушённым (<see cref="MutedBandAlpha"/>).
        /// </summary>
        const int HalfMutedBandAlpha = (FullBandAlpha + MutedBandAlpha) / 2;

        /// <summary>(`AMBER327`) Сдвиг к своему серому у ленты, приглушённой вдвое слабее, — половина <see cref="MutedBandDesaturation"/>.</summary>
        const double HalfMutedBandDesaturation = MutedBandDesaturation / 2.0;

        /// <summary>
        /// (`AMBER327`) Цвет ленты, приглушённой ВДВОЕ СЛАБЕЕ невыбранной, — лента слоя, чья часть
        /// (подслой сумм-пиков, вылета или рассеяния) выбрана в отчёте. Слова Amber 11.11.2026: «слой
        /// основного родителя должнен становится мало заметным, по аналогии как сейчас отрисовываются
        /// не выбранные слои. НО! Не так блёкло. Думаю, в половину того визуала.» Тем же способом, что
        /// <see cref="MuteFsaColor"/> (прозрачностью — довод там же), обе меры — пополам: альфа
        /// посередине между полной и приглушённой, сдвиг к серому — вполовину.
        /// </summary>
        static Color HalfMuteFsaColor(Color color)
        {
            double grey = 0.30 * color.R + 0.59 * color.G + 0.11 * color.B;
            return Color.FromArgb(HalfMutedBandAlpha,
                                  MuteChannel(color.R, grey, HalfMutedBandDesaturation),
                                  MuteChannel(color.G, grey, HalfMutedBandDesaturation),
                                  MuteChannel(color.B, grey, HalfMutedBandDesaturation));
        }

        bool IsFsaMode()
        {
            return this.backgroundMode == BackgroundMode.ShowFSA;
        }

        /// <summary>Спектр за вычетом фона — то, что нарисовано в режиме FSA.</summary>
        internal double[] FsaNetSpectrum
        {
            get
            {
                return this.IsFsaVisible() ? this.fsaNetSpectrum : null;
            }
        }

        /// <summary>
        /// Поднять верхнюю границу вертикальной шкалы до модели разложения:
        /// шкала считается по спектрам, а модель бывает выше — тогда верх стека
        /// уходит за поле и до него не докрутить.
        /// </summary>
        void ExtendBoundariesWithFsaModel(int firstChannel, int lastChannel, ref double maximum)
        {
            if (!this.IsFsaMode())
            {
                return;
            }

            // Снимок, а не два обращения к свойству: разложение публикуется
            // фоновым потоком, и на каждом пути отказа (пустая библиотека,
            // Analyze вернул null, исключение) оно становится null. Проверить
            // одно чтение и разыменовать другое — значит однажды упасть здесь.
            FsaResult result = this.FsaSession.Result;
            double[] model = result != null ? result.Model : null;
            if (model == null)
            {
                return;
            }

            double scale = this.verticalUnit == VerticalUnit.CountsPerSecond && this.energySpectrum.EffectiveLiveTime != 0.0
                ? 1.0 / this.energySpectrum.EffectiveLiveTime
                : 1.0;
            int from = Math.Max(0, firstChannel);
            int to = Math.Min(model.Length - 1, lastChannel);
            for (int i = from; i <= to; i++)
            {
                double value = this.WindowValue(model, i) * scale;
                if (value > maximum)
                {
                    maximum = value;
                }
            }
        }

        /// <summary>
        /// (`AMBER201` Р3, мелочь 6.6) Кривая измерения, которую кадр FSA
        /// НАРИСУЕТ вместо активного спектра, — чистый спектр (за вычетом фона,
        /// отрицательное подрезано, <see cref="FsaResult.NetSpectrum"/>), — или
        /// null, когда кадр рисует обычный спектр. Условие то же, что у
        /// <see cref="ShowFsaOverlay"/>: режим FSA, есть результат и в кадре есть
        /// хоть один слой стопки; без этого автоподгонка снова мерила бы не то,
        /// что на экране.
        ///
        /// Читает её подгонка вертикали (<c>CalculateDrawingDataBoundaries</c>):
        /// прежде окно ставилось по СЫРОМУ спектру, и при сильном фоне чистый
        /// спектр и стопка сжимались к низу поля, а при подгонке «мин–макс» низ
        /// шкалы вставал на минимум сырого — всё чистое ниже него уходило за
        /// край. Представление строится тем же <see cref="GetFsaPresentation"/>,
        /// что и кадр, — он его кэширует, второго счёта нет.
        /// </summary>
        double[] FsaDrawnMeasurement()
        {
            if (!this.IsFsaMode())
            {
                return null;
            }

            FsaResult result = this.FsaSession.Result;
            if (result == null)
            {
                return null;
            }

            List<FsaStackLayer> layers = this.GetFsaPresentation(result).Layers;
            if (layers.Count == 0 || this.fsaCumulative == null)
            {
                return null;
            }

            List<FsaStackLayer> stack = this.fsaStack ?? layers;
            return stack.Count > 0 ? this.fsaNetSpectrum : null;
        }

        bool IsFsaVisible()
        {
            return this.IsFsaMode() && this.FsaSession.Result != null;
        }

        /// <summary>
        /// Поставить разложение в очередь, если оно устарело. Вызывается при
        /// подготовке данных вида, то есть на UI-потоке; сам счёт уходит в фон.
        /// ⚠ Имя оставлено прежним: его зовёт <c>PrepareViewData</c> в
        /// <c>EnergySpectrumView.cs</c>.
        /// </summary>
        void UpdateFsaOverlay()
        {
            this.FsaSession.EnsureUpToDate(this.activeResultData, this.backgroundEnergySpectrum != null);
        }

        /// <summary>
        /// Забыть разложение: оно принадлежит прежнему спектру. Вызывается при
        /// смене активного спектра — иначе стек предыдущего дорисовывался бы
        /// поверх нового до конца пересчёта. ⚠ Имя оставлено прежним: его зовёт
        /// <c>ActiveResultDataIndex</c> в <c>EnergySpectrumView.cs</c>.
        /// </summary>
        internal void ResetFsaOverlay()
        {
            this.FsaSession.Reset();
            this.ForgetFsaPresentation();
        }

        void ForgetFsaPresentation()
        {
            this.fsaPresentation = null;
            this.fsaCumulative = null;
            this.fsaSumPeakLevel = null;
            this.fsaEscapeLevel = null;
            this.fsaEscapeBase = null;
            this.fsaBackscatterLevel = null;
            this.fsaBackscatterBase = null;
            this.fsaZeroLevel = null;
            this.fsaNetSpectrum = null;
            this.fsaStack = null;
            this.fsaStackCurves = null;
            this.fsaStackNegative = null;
            this.fsaModelTop = null;
            this.fsaFrameLayer = FsaMatrixLayer.All;
        }

        void FsaSessionCompleted(object sender, EventArgs e)
        {
            // Событие приходит из фонового потока: перерисовку заказываем на UI.
            try
            {
                if (this.IsHandleCreated && !this.IsDisposed)
                {
                    this.BeginInvoke((MethodInvoker)delegate
                    {
                        this.fsaPresentation = null;

                        // «Отложить, а не выбросить»: сеанс сам дочитывает
                        // очередь из последнего снимка (критерий 10), но
                        // снимок берётся на UI-потоке — и если входные данные
                        // сменились, пока НИКТО не звал `EnsureUpToDate`,
                        // заказать счёт заново некому: `UpdateFsaOverlay`
                        // живёт в подготовке данных вида, а на статичном
                        // спектре её больше никто не позовёт. Здесь мы уже
                        // на UI-потоке и с текущими данными — отпечаток
                        // сойдётся, и вызов молча вернётся.
                        if (this.IsFsaMode())
                        {
                            this.UpdateFsaOverlay();
                        }

                        this.Invalidate();

                        // (`A50`, `A145` этап 3) Отвергнутую матрицу называет
                        // ДОКУМЕНТ (<see cref="DocEnergySpectrum"/>), а не вид:
                        // сообщение не должно зависеть ни от режима графика,
                        // ни от видимости окна отчёта, и идти из отрисовки
                        // ему тоже нельзя. Вид без документа (пробы) о
                        // матрице не говорит — читатель у неё один.
                    });
                }
            }
            catch (Exception)
            {
                // окно успело закрыться — рисовать уже некому
            }
        }

        /// <summary>
        /// Снимок представления для этого результата. Перестраивается, когда
        /// сменился результат, группировка или признак старой матрицы; и лента
        /// на графике, и строка таблицы читают ЕГО (критерий 4).
        /// </summary>
        FsaPresentation GetFsaPresentation(FsaResult result)
        {
            bool oldFormat = this.FsaSession.ResponseMatrixOldFormat;
            if (this.fsaPresentation == null
                || !ReferenceEquals(this.fsaPresentation.Source, result)
                || this.fsaPresentation.RequestedGrouping != this.fsaGrouping
                || this.fsaPresentation.MatrixOldFormat != oldFormat)
            {
                this.fsaPresentation = FsaPresentationBuilder.Build(result, this.fsaGrouping, oldFormat);
                this.BuildFsaFrameData(result);
            }
            else if (this.fsaCumulative == null)
            {
                // (`AMBER45`) Сменился только слой матрицы: снимок тот же,
                // пересобираются одни кадровые массивы стопки.
                this.BuildFsaFrameData(result);
            }

            return this.fsaPresentation;
        }

        /// <summary>
        /// Подготовка всего, что не зависит от вьюпорта: кумулятивные кривые
        /// стека, спектр за вычетом вычтенного фона и якоря подписей. Считается
        /// один раз на результат разложения, а не на кадр.
        /// </summary>
        void BuildFsaFrameData(FsaResult result)
        {
            List<FsaStackLayer> layers = this.fsaPresentation.Layers;
            int channels = this.energySpectrum != null ? this.energySpectrum.NumberOfChannels : 0;

            // (`AMBER45`) РЕЖИМ СЛОЯ МАТРИЦЫ. При «All» стопка — все слои
            // представления их лентами, кадр тот же, что до 18.09.2026,
            // побитово. При канале стопка — ТЕ ЖЕ слои тем же порядком, но
            // только те, у кого есть раскладка по каналам, и каждый — своей
            // кривой канала (уточнение Amber: «Стопка по компонентам, как
            // сейчас»); фон, сплайн подложки, рассеяние, наложения, серое
            // «прочее» раскладки не имеют и не рисуются, а разнесённая подложка
            // в кривую канала не входит по построению («Спрятать — только
            // канал и спектр»). Отвязанный хвост слоя (`S175`) с 19.09.2026
            // (П112) рисуется в канале комптона — решение Amber «Класть хвост
            // в слой Compton»; кривую складывает `FsaMatrixLayers.CurveOf`,
            // здесь правила нет. Без единого слоя с каналами (матрицы нет)
            // режим недостижим — кадр собирается как «All», и окно отчёта о
            // том же говорит погашенным комбо.
            FsaMatrixLayer mode = this.fsaMatrixLayer != FsaMatrixLayer.All && FsaMatrixLayers.HasChannels(layers)
                ? this.fsaMatrixLayer
                : FsaMatrixLayer.All;
            List<FsaStackLayer> stack = mode == FsaMatrixLayer.All ? layers : FsaMatrixLayers.Drawn(layers, mode);
            this.fsaFrameLayer = mode;
            this.fsaStack = stack;

            int count = stack.Count;
            this.fsaZeroLevel = new double[channels];
            this.fsaCumulative = new double[count][];

            this.fsaSumPeakLevel = new double[count][];
            this.fsaEscapeLevel = new double[count][];
            this.fsaEscapeBase = new double[count][];
            this.fsaBackscatterLevel = new double[count][];
            this.fsaBackscatterBase = new double[count][];
            this.fsaStackCurves = new double[count][];
            this.fsaStackNegative = new bool[count];

            double[] running = this.fsaZeroLevel;
            for (int k = 0; k < count; k++)
            {
                double[] curve = FsaMatrixLayers.CurveOf(stack[k], mode) ?? FsaEmptyCurve;
                this.fsaStackCurves[k] = curve;
                double[] level = new double[channels];
                for (int i = 0; i < channels; i++)
                {
                    level[i] = running[i] + (i < curve.Length ? curve[i] : 0.0);
                    if (i < curve.Length && curve[i] < 0.0)
                    {
                        this.fsaStackNegative[k] = true;
                    }
                }

                // Подслой сумм-пиков кладётся на НИЗ ленты: так его высота
                // читается от границы со слоем ниже, а не висит в середине.
                //
                // (`AMBER45`) В режиме канала подслой рисуется ТОЛЬКО у канала
                // полного поглощения: сумм-пик — это полное поглощение пары, и
                // разбор кладёт его в канал `Peak` (`FsaAnalyzer.AccumulateSumPeaks`);
                // в ленте комптона или вылета этого подслоя нет, и штриховать
                // там нечего.
                double[] sums = mode == FsaMatrixLayer.All || mode == FsaMatrixLayer.Peak
                    ? stack[k].SumPeakCurve
                    : null;
                if (sums != null)
                {
                    double[] sumLevel = new double[channels];
                    for (int i = 0; i < channels; i++)
                    {
                        double top = running[i] + (i < sums.Length ? sums[i] : 0.0);

                        // Выше собственной ленты подслой не поднимается.
                        //
                        // С 13.08.2026 это ЗАСЛОН, а не поправка: подслой
                        // строится той же гистограммой и тем же ядром, что и
                        // лента (`FsaAnalyzer.BuildSumPeakCurve`), и обогнать её
                        // не может по построению. До того он строился своей
                        // копией кода и обгонял — а подрезка здесь это молча
                        // прятала, отчего дефект и не увидели глазами: нашла
                        // его счётом проба (S37).
                        sumLevel[i] = top < level[i] ? top : level[i];
                    }

                    this.fsaSumPeakLevel[k] = sumLevel;
                }

                // (`AMBER311`) Подслой пиков вылета — над подслоем сумм той же ленты и тем же
                // заслоном: выше ленты не поднимается. Только при «All»: в режиме канала лента
                // канала вылета и есть вылет, а в прочих каналах его нет.
                double[] escapes = mode == FsaMatrixLayer.All ? stack[k].EscapePeakCurve : null;
                if (escapes != null)
                {
                    double[] from = this.fsaSumPeakLevel[k] ?? running;
                    double[] escapeLevel = new double[channels];
                    for (int i = 0; i < channels; i++)
                    {
                        double top = from[i] + (i < escapes.Length ? escapes[i] : 0.0);
                        escapeLevel[i] = top < level[i] ? top : level[i];
                    }

                    this.fsaEscapeBase[k] = from;
                    this.fsaEscapeLevel[k] = escapeLevel;
                }

                // (`AMBER311`) Обратное рассеяние — над вылетами: выше ленты не поднимается.
                double[] humps = mode == FsaMatrixLayer.All ? stack[k].BackscatterCurve : null;
                if (humps != null)
                {
                    double[] from = this.fsaEscapeLevel[k] ?? this.fsaSumPeakLevel[k] ?? running;
                    double[] humpLevel = new double[channels];
                    for (int i = 0; i < channels; i++)
                    {
                        double top = from[i] + (i < humps.Length ? humps[i] : 0.0);
                        humpLevel[i] = top < level[i] ? top : level[i];
                    }

                    this.fsaBackscatterBase[k] = from;
                    this.fsaBackscatterLevel[k] = humpLevel;
                }

                this.fsaCumulative[k] = level;
                running = level;
            }

            // (`AMBER45`) Верх ПОЛНОЙ модели — для ленты невязки и меток опор.
            // При «All» это верх стопки — ТА ЖЕ ссылка, ни одного сложения
            // сверх прежних; при канале — сумма лент всех слоёв тем же
            // порядком сложения, что у стопки «All» (то есть то же число
            // побитово), и лента невязки от смены слоя не двигается.
            this.fsaModelTop = mode == FsaMatrixLayer.All ? running : FsaFullModelTop(layers, channels);

            // Правило «чистого спектра» — у результата, одно на вид и на пробы
            // (`S88`): вторая его копия рядом разъехалась бы молча.
            this.fsaNetSpectrum = result.NetSpectrum(
                this.energySpectrum != null ? this.energySpectrum.Spectrum : null);
        }

        /// <summary>
        /// (`AMBER45`) Сумма лент всех слоёв представления — ровно тем же
        /// накоплением, каким стопка «All» строит свой верх (снизу вверх, слой
        /// за слоем), чтобы верх полной модели в режиме канала был побитово
        /// равен верху стопки в режиме «All».
        /// </summary>
        static double[] FsaFullModelTop(List<FsaStackLayer> layers, int channels)
        {
            double[] top = new double[channels];
            foreach (FsaStackLayer layer in layers)
            {
                double[] curve = layer.Curve;
                if (curve == null)
                {
                    continue;
                }

                for (int i = 0; i < channels; i++)
                {
                    top[i] = top[i] + (i < curve.Length ? curve[i] : 0.0);
                }
            }

            return top;
        }

        /// <summary>
        /// Стек компонентов и линия измеренного спектра поверх него. Рисуется
        /// вместо обычной заливки активного спектра.
        ///
        /// Возвращает false, если рисовать нечем: режим не тот, разложение ещё
        /// не готово или уже сброшено. Решение принимается ЗДЕСЬ, по одному
        /// снимку результата, а не проверкой у вызывающего: раздельные проверка
        /// и отрисовка расходились между собой (разложение успевало исчезнуть
        /// между ними), и кадр оставался вовсе без активного спектра.
        /// ⚠ Имя оставлено прежним: его зовёт <c>DrawChart</c> в
        /// <c>EnergySpectrumView.cs</c> и отражением — `FsaStackShot`.
        /// </summary>
        bool ShowFsaOverlay(Graphics g)
        {
            if (!this.IsFsaMode())
            {
                return false;
            }

            FsaResult result = this.FsaSession.Result;
            if (result == null)
            {
                return false;
            }

            List<FsaStackLayer> layers = this.GetFsaPresentation(result).Layers;
            if (layers.Count == 0 || this.fsaCumulative == null)
            {
                return false;
            }

            // (`AMBER45`) Рисуется СТОПКА КАДРА: при «All» — те же слои
            // представления, при канале — только слои с раскладкой по каналам
            // (<see cref="BuildFsaFrameData"/>). Индексы `fsaCumulative` идут по
            // ней, а не по списку представления.
            List<FsaStackLayer> stack = this.fsaStack ?? layers;
            int top = stack.Count - 1;
            if (top < 0)
            {
                return false;
            }

            // Заливка идёт БЕЗ антиалиасинга: ленты стека — вертикальные
            // однопиксельные полоски, сглаживать в них нечего, а GDI+ платит за
            // AA-путь полную цену (в отрисовке пиков это была разница 130 против
            // 56 мс на кадр). Сглаживание включается ниже и только под линии.
            SmoothingMode savedSmoothing = g.SmoothingMode;
            PixelOffsetMode savedPixelOffset = g.PixelOffsetMode;
            g.SmoothingMode = SmoothingMode.None;
            g.PixelOffsetMode = PixelOffsetMode.Default;
            // (`A246`) Приглушение включается ТОЛЬКО когда выбранный компонент
            // и вправду нарисован лентой. Выбор строки без ленты (необнаруженный
            // кандидат, невязка, качество) не приглушает ничего: поблекший
            // график, на котором не подсвечено НИЧЕГО, врал бы о том, что
            // выбранного на нём нет вовсе.
            // (П260, находка 9 П254) Слой «выбран» и по имени, и по СВЯЗКЕ РЯДА:
            // строка связанного ряда окна результата («Th-232», равновесие ВКЛ)
            // несёт имя корня, а в стеке дочерних ряд разложен на члены со
            // своими именами и `ChainRoot` = корень — по одному имени горел лишь
            // слой самого корня (Th232_29.07.2022: 1 слой из 8, 0.11 %), а
            // 99.89 % ряда гасло. `ChainRoot` стоит только у членов связанного
            // ряда (у одиночки и свободного члена — null), поэтому выбор
            // одиночки ряд не зацепит, а член по своему имени горит, как прежде.
            // (П287, решение Amber 14.10.2026 «В отчёте — только лента корня») Связка
            // ряда — ТОЛЬКО когда о ней просили (`fsaHighlightWholeChain`, окно
            // результата). Имя слоя корня совпадает с именем ряда, и строка
            // «Th-232 — ряд» ОКНА ОТЧЁТА (слой самого корня) после П260 зажигала весь
            // ряд; отчёт просит без связки — горит ровно своя лента, как до П260.
            string highlight = this.fsaHighlight;
            string chainRoot = this.fsaHighlightWholeChain ? highlight : null;
            bool muting = false;
            int partLayer = -1;
            if (highlight != null)
            {
                for (int k = 0; k < stack.Count; k++)
                {
                    if (string.Equals(stack[k].Name, highlight, StringComparison.Ordinal)
                        || (chainRoot != null && string.Equals(stack[k].ChainRoot, chainRoot, StringComparison.Ordinal)))
                    {
                        muting = true;
                        break;
                    }
                }

                // (`AMBER327`) Выбрана ЧАСТЬ ленты (строка «— сумм-пик» или её потомок): её слой —
                // тот, чьё имя выделено. Часть, которой в этом кадре нет (режим канала матрицы, где
                // подслоя вылета и рассеяния нет), выделяет слой целиком, как до `AMBER327`: правило
                // `A246` — приглушать только тогда, когда выбранное и вправду нарисовано.
                if (muting && this.fsaHighlightPart != FsaLayerPart.None && chainRoot == null)
                {
                    for (int k = 0; k < stack.Count; k++)
                    {
                        if (string.Equals(stack[k].Name, highlight, StringComparison.Ordinal)
                            && this.FsaPartLevel(k, this.fsaHighlightPart) != null)
                        {
                            partLayer = k;
                            break;
                        }
                    }
                }
            }

            try
            {
                for (int k = 0; k < stack.Count; k++)
                {
                    double[] lower = k > 0 ? this.fsaCumulative[k - 1] : this.fsaZeroLevel;
                    Color color = this.fsaPresentation.ColorOf(stack[k].Name);
                    bool muted = muting
                        && !string.Equals(stack[k].Name, highlight, StringComparison.Ordinal)
                        && !(chainRoot != null && string.Equals(stack[k].ChainRoot, chainRoot, StringComparison.Ordinal));

                    // (`AMBER327`) Слой выбранной части — «вдвое слабее» невыбранных: и лента, и все
                    // его подслои; саму часть ниже перекрывает полный цвет.
                    bool halfMuted = k == partLayer;
                    Color painted = muted ? MuteFsaColor(color)
                        : halfMuted ? HalfMuteFsaColor(color)
                        : Color.FromArgb(FullBandAlpha, color);
                    Color hatchColor = muted ? MuteFsaColor(FsaPalette.SumPeakHatchColor(color))
                        : halfMuted ? HalfMuteFsaColor(FsaPalette.SumPeakHatchColor(color))
                        : FsaPalette.SumPeakHatchColor(color);
                    using (Brush brush = new SolidBrush(painted))
                    {
                        this.DrawFsaBand(g, brush, lower, this.fsaCumulative[k]);
                    }

                    // Каскадные суммы — штриховкой поверх собственной ленты, в
                    // её же цвете: это не другой компонент, а часть этого же
                    // нуклида, и своей строки в легенде у них нет.
                    //
                    // Подслой сумм-пиков блекнет ВМЕСТЕ со своей лентой: он
                    // часть того же нуклида, и оставленный ярким — выдал бы
                    // приглушённый компонент за выбранный. То же у вылета и
                    // рассеяния ниже.
                    double[] sumLevel = this.fsaSumPeakLevel != null ? this.fsaSumPeakLevel[k] : null;
                    if (sumLevel != null)
                    {
                        using (Brush hatch = new HatchBrush(FsaPartHatch(FsaLayerPart.SumPeaks), hatchColor, painted))
                        {
                            this.DrawFsaBand(g, hatch, lower, sumLevel);
                        }
                    }

                    // (`AMBER311`) Пики вылета — встречным штрихом над подслоем сумм, в цвете
                    // своей ленты и с её приглушением: часть нуклида, как и сумм-пики.
                    double[] escapeLevel = this.fsaEscapeLevel != null ? this.fsaEscapeLevel[k] : null;
                    if (escapeLevel != null)
                    {
                        using (Brush hatch = new HatchBrush(FsaPartHatch(FsaLayerPart.EscapePeaks), hatchColor, painted))
                        {
                            this.DrawFsaBand(g, hatch, this.fsaEscapeBase[k], escapeLevel);
                        }
                    }

                    // (`AMBER311`) Обратное рассеяние — своим штрихом и с приглушением ленты.
                    double[] humpLevel = this.fsaBackscatterLevel != null ? this.fsaBackscatterLevel[k] : null;
                    if (humpLevel != null)
                    {
                        using (Brush hatch = new HatchBrush(FsaPartHatch(FsaLayerPart.Backscatter), hatchColor, painted))
                        {
                            this.DrawFsaBand(g, hatch, this.fsaBackscatterBase[k], humpLevel);
                        }
                    }

                    if (halfMuted)
                    {
                        this.DrawFsaSelectedPart(g, k, color);
                    }
                }

                // (`AMBER274`, `a274c`) Минус слоя — поверх всей стопки: ленты выше него стоят на его
                // пониженном уровне и закрыли бы штрих.
                for (int k = 0; k < stack.Count; k++)
                {
                    if (this.fsaStackNegative == null || k >= this.fsaStackNegative.Length || !this.fsaStackNegative[k])
                    {
                        continue;
                    }

                    Color color = this.fsaPresentation.ColorOf(stack[k].Name);
                    bool muted = muting
                        && !string.Equals(stack[k].Name, highlight, StringComparison.Ordinal)
                        && !(chainRoot != null && string.Equals(stack[k].ChainRoot, chainRoot, StringComparison.Ordinal));
                    // как у ленты: приглушён, вдвое слабее у слоя выбранной части (`AMBER327`) или полный цвет
                    this.DrawFsaMinus(g, k, muted ? MuteFsaColor(color)
                        : k == partLayer ? HalfMuteFsaColor(color)
                        : Color.FromArgb(FullBandAlpha, color));
                }
            }
            finally
            {
                g.SmoothingMode = savedSmoothing;
                g.PixelOffsetMode = savedPixelOffset;
            }

            // ⛔ НЕВЯЗКА — ОТДЕЛЬНАЯ СУЩНОСТЬ НА ЭКРАНЕ (решение Amber
            // 01.09.2026, `S111`). Всё, что не описано моделью по имеющимся
            // нуклидам, обязано быть ВИДНО, а не выводиться читателем из зазора
            // между двумя кривыми.
            //
            // Рисуется лентой между верхом стека (модель) и измерением, и
            // ОБЕИМИ ЗНАКАМИ — по прямому указанию Amber:
            //   • измерение ВЫШЕ модели — «не описано», модели не хватило;
            //   • модель ВЫШЕ измерения — «приписано лишнее», и это не мелочь:
            //     измерено вторым проходом (`S111`) — такие места есть у ВСЕХ
            //     117 спектров корпуса, и до сих пор на них не смотрел никто.
            //
            // ⚠ Штриховка, а не заливка, и НАРОЧНО: невязка не компонент, у неё
            // нет ни нуклида, ни амплитуды фита, и выглядеть как ещё одна лента
            // состава она не должна. Знаки разводит ЦВЕТ штриха (`A28`).
            //
            // ⚠ Признак показа (`A248`, <see cref="FsaShowResidual"/>) стоит НЕ
            // здесь, а ВНУТРИ `DrawFsaResidual`: тогда «ленты нет ни на одном
            // виде» верно ПО ПОСТРОЕНИЮ, а не по перечислению мест вызова, —
            // и следующее место вызова его не обойдёт.
            //
            // ⛔ (`S173` → `AMBER30` → `S175`, решение Amber 14.09.2026 «Чини
            // S174 так, чтобы выглядело физически корректным») ОТВЯЗАННЫЙ
            // ХВОСТ матричных образов ниже порога доверия в этой ленте НЕ
            // лежит и серым слоем НЕ рисуется: он в ленте и доле СВОЕГО образа
            // (`FsaComponentResult.TailCurve`, `FsaResult.SpreadContinuum`) —
            // на цезии в домике это плато комптона самого Cs-137 (14.0 М
            // отсч.): лентой невязки оно было ямой 56–100 кэВ (П70), серым
            // слоем — провалом в слое Cs-137 с серым бугром на его месте
            // (снимок Amber). Серым ниже порога остаётся один сплайн подложки
            // (`S174`). Лентой невязки хвост идёт только по ключу
            // `FsaAnalyzer.UntiedTailAsResidual` (пробы, плечо Б:
            // <see cref="FsaResult.UntiedTail"/>). Здесь ничего считать не
            // надо: лента строится из тех же слоёв, что и раньше.
            //
            // ⛔ (`S174` → `S175`) Сплайн подложки разносится по слоям нуклидов
            // (`S76`) ПО ВСЕЙ ШКАЛЕ — решение Amber 14.09.2026 «В слои образов
            // по S76 везде», п. 1 `S174` (серый слой ниже 100 кэВ) отменён:
            // ниже порога хвост образа и сплайн делят одно плато произвольно,
            // и серый холмик под пиком Pb K был ложью картинки. Серым остаётся
            // хвост подложки выше последней линии
            // (`FsaResult.DistributeContinuum`). И ЛЕНТА НЕВЯЗКИ РИСУЕТСЯ ПО ВСЕЙ ШКАЛЕ, а ЧИСЛО в
            // отчёте считается от `Min_Range` прибора и выше
            // (`FsaResult.ResidualFloorChannel`, `ComputeResidualShares`): порог
            // АЦП 0–30 кэВ виден лентой, в процент не входит — у строки отчёта
            // стоит пометка «от N кэВ» (`FSAReportView`).
            //
            // ⛔ ПЛОЩАДЬ ЭТОЙ ЛЕНТЫ НЕ РАВНА ЧИСЛУ НЕВЯЗКИ В ОТЧЁТЕ, и путать
            // их нельзя (`A300`, 10.09.2026). Лента идёт против ПОКАЗНОЙ кривой
            // `fsaNetSpectrum` (<see cref="FsaResult.NetSpectrum"/>, где
            // отрицательное подрезано нулём — так решено в ~~`A26`~~, «линия
            // измерения не рвётся»), а числа `ResidualMissingShare` и
            // `ResidualExcessShare` считаны на КРИВОЙ ФИТА
            // (<see cref="FsaResult.FitSpectrum"/>, без подрезки). Измерено на
            // `AS80_Onyx`: строка говорит «лишнего 62.79 %», площадь ленты
            // отвечает 18.55 % — ВПЯТЕРО меньше, потому что показная кривая
            // подрезана на 2673 каналах из 8192.
            //
            // ⛔ Это НЕ дефект и чинить его правкой ленты НЕ НАДО (решение Amber
            // 10.09.2026, дословно: «Число оставить, ленту подписать»). Число
            // честно — модель подгонялась под кривую фита; подрезка честна —
            // логарифмической шкале отрицательного не показать. Расхождение
            // ГОВОРИТСЯ ВСЛУХ: у строки невязки в окне отчёта стоит признак
            // «показ подрезан на N каналах»
            // (<see cref="FSAReportView"/>, ключ `FSAReport_ResidualClamped`).
            //
            // (`AMBER45`) Лента идёт от верха ПОЛНОЙ модели (<see cref="fsaModelTop"/>),
            // а не от верха стопки: в режиме канала стопка ниже модели на всё,
            // что спрятано, и лента «от стопки» показала бы спрятанное как
            // «не описано». Решение Amber 18.09.2026: невязка — «Как есть, по
            // своей галке». При «All» это та же ссылка, что верх стопки.
            this.DrawFsaResidual(g, this.fsaModelTop, this.fsaNetSpectrum,
                                 this.globalConfigManager.GlobalConfig.ColorConfig
                                     .ActiveSpectrumColor.Color);

            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.Half;
            try
            {
                // Верх стека — сумма модели: белая линия отделяет его от спектра.
                // (`AMBER45`) В режиме канала — верх СТОПКИ КАНАЛА: линия
                // очерчивает то, что нарисовано, а не то, что спрятано.
                using (Pen modelPen = new Pen(Color.FromArgb(200, Color.White)))
                {
                    this.DrawFsaCurve(g, modelPen, this.fsaCumulative[top]);
                }

                // (`AMBER222`) Линия измерения — данные СПЕКТРА, а не разбора:
                // галочка «Spectral data» снята — линии нет вовсе.
                if (this.fsaShowSpectralData)
                {
                    ColorConfig colorConfig = this.globalConfigManager.GlobalConfig.ColorConfig;
                    using (Pen spectrumPen = new Pen(colorConfig.ActiveSpectrumColor.Color))
                    {
                        // (`A26`) Линия измерения не рвётся: где фон перекрыл спектр,
                        // она идёт по низу поля.
                        this.DrawFsaCurve(g, spectrumPen, this.fsaNetSpectrum, clampToFloor: true);
                    }
                }

                // (`AMBER17`) Опоры привязки шкалы — метками над верхом стека.
                // (`AMBER45`) Над верхом ПОЛНОЙ модели: опора — пик полного
                // поглощения, к которому привязана шкала, и стоит она там же
                // при любом слое, как и лента невязки.
                this.DrawFsaBackgroundMask(g, result);
                this.DrawFsaCrystalShelfMask(g, result);
                this.DrawFsaAnchors(g, result, this.fsaModelTop);
            }
            finally
            {
                g.SmoothingMode = savedSmoothing;
                g.PixelOffsetMode = savedPixelOffset;
            }

            this.fsaFrameDrawn = true;
            return true;
        }

        /// <summary>(`AMBER327`) Штрих подслоя: сумм-пики, вылет, рассеяние — тот же, что был у каждого с `AMBER311`.</summary>
        static HatchStyle FsaPartHatch(FsaLayerPart part)
        {
            switch (part)
            {
                case FsaLayerPart.EscapePeaks:
                    return HatchStyle.DarkDownwardDiagonal;
                case FsaLayerPart.Backscatter:
                    return HatchStyle.DarkVertical;
                default:
                    return HatchStyle.DarkUpwardDiagonal;
            }
        }

        /// <summary>(`AMBER327`) Верх подслоя <paramref name="part"/> k-го слоя стопки В ЭТОМ КАДРЕ; null — подслоя нет.</summary>
        double[] FsaPartLevel(int k, FsaLayerPart part)
        {
            double[][] levels = part == FsaLayerPart.SumPeaks ? this.fsaSumPeakLevel
                : part == FsaLayerPart.EscapePeaks ? this.fsaEscapeLevel
                : part == FsaLayerPart.Backscatter ? this.fsaBackscatterLevel
                : null;
            return levels != null && k >= 0 && k < levels.Length ? levels[k] : null;
        }

        /// <summary>(`AMBER327`) Низ подслоя <paramref name="part"/> k-го слоя — тот же, от которого он нарисован в стопке.</summary>
        double[] FsaPartBase(int k, FsaLayerPart part)
        {
            if (part == FsaLayerPart.EscapePeaks)
            {
                return this.fsaEscapeBase[k];
            }

            if (part == FsaLayerPart.Backscatter)
            {
                return this.fsaBackscatterBase[k];
            }

            return k > 0 ? this.fsaCumulative[k - 1] : this.fsaZeroLevel;
        }

        /// <summary>
        /// (`AMBER327`) ВЫБРАННАЯ ЧАСТЬ ЛЕНТЫ — в полном цвете поверх приглушённого вдвое слоя: заливка
        /// ленты и штрих подслоя ровно той краской, какой они нарисованы без выбора, поэтому выбранное
        /// выглядит так же, как на графике без выбора, а всё прочее вокруг бледнеет. Строка группы —
        /// подслой целиком; строка-потомок — подслой в своём окне каналов (вне окна верх подслоя
        /// приравнивается к его низу, ленты там нет). Ни одна кривая не меняется: окно режет КРАСКУ,
        /// а не подслой.
        /// </summary>
        void DrawFsaSelectedPart(Graphics g, int k, Color color)
        {
            FsaLayerPart part = this.fsaHighlightPart;
            double[] level = this.FsaPartLevel(k, part);
            double[] from = this.FsaPartBase(k, part);
            if (level == null || from == null)
            {
                return;
            }

            double[] top = level;
            if (this.fsaHighlightFirst >= 0)
            {
                top = new double[level.Length];
                for (int i = 0; i < top.Length; i++)
                {
                    bool inside = i >= this.fsaHighlightFirst && i <= this.fsaHighlightLast;
                    top[i] = inside ? level[i] : (i < from.Length ? from[i] : 0.0);
                }
            }

            Color painted = Color.FromArgb(FullBandAlpha, color);
            using (Brush brush = new SolidBrush(painted))
            {
                this.DrawFsaBand(g, brush, from, top);
            }

            using (Brush hatch = new HatchBrush(FsaPartHatch(part), FsaPalette.SumPeakHatchColor(color), painted))
            {
                this.DrawFsaBand(g, hatch, from, top);
            }
        }

        /// <summary>
        /// (`AMBER17`) МЕТКИ ОПОР ПРИВЯЗКИ ШКАЛЫ — решение Amber 11.09.2026
        /// «ВКЛ умолчанием — привязка работает сама, слой показывает опоры».
        /// Слой — ИНДИКАТОР, не кнопка: человек видит, какие пики полного
        /// поглощения стали опорами шкалы; на сколько шкала сдвинута — числом
        /// в окне отчёта (строка «Scale anchoring»).
        ///
        /// Метка — ЯКОРЬ (`AMBER20`, задача Amber 12.09.2026 дословно: «Форма
        /// не треугольник, а якорь. Якорь взять из unicode таблицы»; решения
        /// вопросником того же дня: «Только на графике», «Синий прежний,
        /// высота ≈14 px») над верхом стека на энергии МОДЕЛЬНОГО центра
        /// опоры (после привязки он и есть измеренный): центр глифа по x — на
        /// энергии, низ — в 4 px над верхом стека, ровно там, где стояло
        /// остриё прежнего треугольника. Цвет — цвет канала полного
        /// поглощения, «синего», с белой кромкой. Глиф — U+2693 ANCHOR
        /// контуром из шрифта (<see cref="FsaAnchorGlyph"/>); ЗАПАСНОЙ ПУТЬ —
        /// тот самый треугольник остриём вниз 10×9 px, когда шрифта на машине
        /// нет или контур пуст: квадрат-заглушка шрифтового отказа на графике
        /// недопустим, а треугольник человек уже знает. Отвергнутые кандидаты
        /// не рисуются: на графике им нечего сказать, их место — в подсказке
        /// строки отчёта.
        /// </summary>
        /// <summary>
        /// (`AMBER295`) Участки, снятые автомаской фона, — штриховкой на всю высоту поля, как зоны слоёв; разбор их
        /// не судит, и глаз не должен судить модель там. Участков нет — не рисует ничего.
        /// </summary>
        void DrawFsaBackgroundMask(Graphics g, FsaResult result)
        {
            if (result == null || result.BackgroundMaskBands == null || result.BackgroundMaskBands.Count == 0
                || this.energyCalibration == null || this.energySpectrum == null)
            {
                return;
            }

            using (Brush hatch = new HatchBrush(HatchStyle.WideUpwardDiagonal, FsaPalette.BackgroundMaskColor, Color.Transparent))
            {
                foreach (FsaBandWarning band in result.BackgroundMaskBands)
                {
                    int x0 = this.FsaEnergyToPixel(band.LoKev);
                    int x1 = this.FsaEnergyToPixel(band.HiKev);
                    int lo = Math.Max(x0, Math.Max(this.VisibleLeftPixel, this.left));
                    int hi = Math.Min(x1, this.VisibleRightPixel);
                    if (hi > lo)
                    {
                        g.FillRectangle(hatch, lo, 0, hi - lo, this.height);
                    }
                }
            }
        }

        /// <summary>
        /// (`AMBER274`, полоса `a274u`; решение Amber 14.11.2026 «Да, строка и штрих (Рекомендую)») Окно K-пика слоя
        /// собственной активности кристалла, снятое из подгонки (`FsaAnalyzer.CrystalOwnShelfMask`), — тем же штрихом
        /// на всю высоту поля, что участки автомаски фона: смысл один — разбор эти каналы не судит. Окно не снято
        /// (<see cref="FsaResult.CrystalShelfMaskChannels"/> нуль) — не рисует ничего.
        /// </summary>
        void DrawFsaCrystalShelfMask(Graphics g, FsaResult result)
        {
            if (result == null || result.CrystalShelfMaskChannels <= 0
                || this.energyCalibration == null || this.energySpectrum == null)
            {
                return;
            }

            int x0 = this.FsaEnergyToPixel(result.CrystalShelfMaskLoKev);
            int x1 = this.FsaEnergyToPixel(result.CrystalShelfMaskHiKev);
            int lo = Math.Max(x0, Math.Max(this.VisibleLeftPixel, this.left));
            int hi = Math.Min(x1, this.VisibleRightPixel);
            if (hi > lo)
            {
                using (Brush hatch = new HatchBrush(HatchStyle.WideUpwardDiagonal, FsaPalette.BackgroundMaskColor, Color.Transparent))
                {
                    g.FillRectangle(hatch, lo, 0, hi - lo, this.height);
                }
            }
        }

        /// <summary>(`AMBER295`) Пиксель энергии, той же формулой, что у меток опор.</summary>
        int FsaEnergyToPixel(double kev)
        {
            double channel = this.energyCalibration.EnergyToChannel(kev, maxChannels: this.energySpectrum.NumberOfChannels);
            return this.horizontalUnit == HorizontalUnit.Energy
                ? (int)((kev - this.energyViewOffset) * this.pixelPerEnergy * this.horizontalScale) + this.scrollX + this.left
                : (int)(channel * this.horizontalScale) + this.scrollX + this.left;
        }

        void DrawFsaAnchors(Graphics g, FsaResult result, double[] modelTop)
        {
            if (result == null || result.ScaleAnchors == null || result.ScaleAnchorsUsed == 0
                || modelTop == null || this.energyCalibration == null || this.energySpectrum == null)
            {
                return;
            }

            int channels = this.energySpectrum.NumberOfChannels;
            GraphicsPath glyph = FsaAnchorGlyph();
            using (Brush fill = new SolidBrush(FsaPalette.AnchorMarkColor))
            using (Pen edge = new Pen(Color.FromArgb(220, Color.White)))
            using (Pen halo = new Pen(Color.FromArgb(220, Color.White), 2f))
            {
                // Кромка якоря — ОРЕОЛОМ ПОД заливкой, а не линией поверх неё:
                // штрихи глифа в 14 px тонкие (1.5…2 px), и однопиксельная белая
                // линия поверх съедала синее целиком — мерено пробой
                // `FsaAnchorGlyphProbe`: синих точек 2 из 119, метка читалась
                // белой. Перо в 2 px, положенное ПОД заливку, оставляет снаружи
                // ровно 1 px белого — ту же кромку, что у треугольника, — а
                // внутри всё синее. Стык — скруглённый: у острых углов глифа
                // срез «под ус» выбрасывал бы шипы до предела уса.
                halo.LineJoin = LineJoin.Round;
                foreach (FsaScaleAnchor anchor in result.ScaleAnchors)
                {
                    if (!anchor.Used || double.IsNaN(anchor.ModelKev))
                    {
                        continue;
                    }

                    double channel = this.energyCalibration.EnergyToChannel(anchor.ModelKev, maxChannels: channels);
                    int index = (int)Math.Round(channel);
                    if (index < 0 || index >= modelTop.Length || index >= channels)
                    {
                        continue;
                    }

                    int x = this.horizontalUnit == HorizontalUnit.Energy
                        ? (int)((anchor.ModelKev - this.energyViewOffset) * this.pixelPerEnergy * this.horizontalScale)
                          + this.scrollX + this.left
                        : (int)(channel * this.horizontalScale) + this.scrollX + this.left;
                    if (x < Math.Max(this.VisibleLeftPixel, this.left) || x > this.VisibleRightPixel)
                    {
                        continue;
                    }

                    // (прототип 26.10.2026) верх стека в столбце якоря — как нарисован
                    double columnTop;
                    if (!this.TryCompressedColumnValue(modelTop, x, out columnTop))
                    {
                        columnTop = modelTop[index];
                    }
                    double value = this.ScaleFsaValue(columnTop);
                    int y = value > 0.0 ? this.GetSpectrumValueY(value) : this.height;
                    if (y > this.height)
                    {
                        y = this.height;
                    }

                    if (glyph != null)
                    {
                        // Низ якоря в 4 пикселях над верхом стека, центр по x — на
                        // энергии опоры; контур нормирован так, что его низ-центр
                        // стоит в начале координат, — остаётся сдвиг. Зажим сверху
                        // держит глиф целиком в поле, как прежде треугольник.
                        int bottom = Math.Max((int)Math.Ceiling(FsaAnchorGlyphHeightPx) + 1, y - 4);
                        using (GraphicsPath mark = (GraphicsPath)glyph.Clone())
                        using (Matrix shift = new Matrix(1f, 0f, 0f, 1f, x, bottom))
                        {
                            mark.Transform(shift);
                            g.DrawPath(halo, mark);
                            g.FillPath(fill, mark);
                        }
                        continue;
                    }

                    // ЗАПАСНОЙ ПУТЬ (шрифта нет / контур пуст): прежний треугольник —
                    // остриё в 4 пикселях над верхом стека, основание выше на 9.
                    int tip = Math.Max(10, y - 4);
                    Point[] triangle =
                    {
                        new Point(x, tip),
                        new Point(x - 5, tip - 9),
                        new Point(x + 5, tip - 9)
                    };
                    g.FillPolygon(fill, triangle);
                    g.DrawPolygon(edge, triangle);
                }
            }
        }

        /// <summary>
        /// (`AMBER20`) Глиф метки опоры — U+2693 ANCHOR из блока Miscellaneous
        /// Symbols. В поставке Windows его контур несёт `Segoe UI Symbol`
        /// (Windows 7+); шрифт вида (`this.Font`) его не имеет, а `Segoe UI
        /// Emoji` — цветной шрифт, у которого <c>AddString</c> даёт пустой
        /// контур, — потому семейство названо явно, а не берётся у вида.
        /// ⚠ Поле, а не константа, НАРОЧНО: проба `FsaAnchorGlyphProbe`
        /// подкладывает сюда отражением несуществующее имя (`--sabotage=nofont`)
        /// и проверяет, что запасной путь — треугольник — действительно
        /// включается. Иначе отказ шрифта проверялся бы только на машине, где
        /// шрифта нет, то есть никогда.
        /// </summary>
        internal static string FsaAnchorGlyphFontFamily = "Segoe UI Symbol";

        /// <summary>Сам глиф (⚓); локализации не подлежит, потому не в resx.</summary>
        internal const string FsaAnchorGlyphText = "\u2693";

        /// <summary>
        /// Высота глифа на графике, px, — по ФАКТИЧЕСКОМУ контуру
        /// (<c>GraphicsPath.GetBounds</c>), а не по кеглю: кегль 14 дал бы
        /// чернила ≈11 px, и «≈14 px» решения Amber не сошлось бы с экраном.
        /// </summary>
        internal const float FsaAnchorGlyphHeightPx = 14f;

        static GraphicsPath fsaAnchorGlyphCache;
        static string fsaAnchorGlyphCacheFamily;

        /// <summary>
        /// Контур якоря для графика — один на процесс, строится при первом
        /// обращении и перестраивается, если сменили семейство (проба).
        /// <c>null</c> — запасной путь (треугольник), см. <see cref="DrawFsaAnchors"/>.
        /// </summary>
        static GraphicsPath FsaAnchorGlyph()
        {
            string family = FsaAnchorGlyphFontFamily;
            if (fsaAnchorGlyphCache == null || !string.Equals(fsaAnchorGlyphCacheFamily, family, StringComparison.Ordinal))
            {
                if (fsaAnchorGlyphCache != null)
                {
                    fsaAnchorGlyphCache.Dispose();
                }

                fsaAnchorGlyphCache = BuildFsaAnchorGlyph(family, FsaAnchorGlyphHeightPx);
                fsaAnchorGlyphCacheFamily = family;
            }

            return fsaAnchorGlyphCache;
        }

        /// <summary>
        /// Строит контур U+2693 из шрифта <paramref name="fontFamily"/> так, что
        /// высота ЧЕРНИЛ (<c>GetBounds</c>) равна <paramref name="heightPx"/>,
        /// низ контура стоит на y = 0, а центр по x — на x = 0: рисующему
        /// остаётся сдвинуть его в точку метки. <c>null</c> — шрифта на машине
        /// нет (<see cref="FontFamily"/> бросает <see cref="ArgumentException"/>)
        /// либо контур пуст (цветной шрифт без контуров, глифа нет):
        /// ПОЛОЖИТЕЛЬНЫЙ КОНТРОЛЬ здесь — <c>PointCount &gt; 0</c> и ненулевая
        /// высота, иначе рисовать было бы нечего, а квадрат-заглушку
        /// шрифтового отказа на графике показывать нельзя.
        /// </summary>
        internal static GraphicsPath BuildFsaAnchorGlyph(string fontFamily, float heightPx)
        {
            FontFamily family;
            try
            {
                family = new FontFamily(fontFamily);
            }
            catch (ArgumentException)
            {
                return null;
            }

            GraphicsPath path = new GraphicsPath();
            try
            {
                using (family)
                using (StringFormat format = new StringFormat(StringFormat.GenericTypographic))
                {
                    path.AddString(FsaAnchorGlyphText, family, (int)FontStyle.Regular, heightPx,
                                   new PointF(0f, 0f), format);
                }

                // Границы — по РАСПРЯМЛЁННОЙ копии: у контура с кривыми Безье
                // `GetBounds` может захватить опорные точки, а масштаб нужен по
                // чернилам. Сам контур остаётся с кривыми.
                RectangleF bounds;
                using (GraphicsPath flat = (GraphicsPath)path.Clone())
                {
                    flat.Flatten();
                    bounds = flat.GetBounds();
                }

                if (path.PointCount == 0 || bounds.Height <= 0f || bounds.Width <= 0f)
                {
                    path.Dispose();
                    return null;
                }

                // Масштаб — по фактической высоте чернил; сдвиг — низ-центр в начало
                // координат. Один Matrix: сперва сдвиг, потом масштаб (Append).
                float scale = heightPx / bounds.Height;
                using (Matrix normalize = new Matrix())
                {
                    normalize.Translate(-(bounds.Left + bounds.Width / 2f), -bounds.Bottom);
                    normalize.Scale(scale, scale, MatrixOrder.Append);
                    path.Transform(normalize);
                }

                return path;
            }
            catch (Exception)
            {
                path.Dispose();
                return null;
            }
        }

        double[] fsaResidualAbove, fsaResidualBelow;

        /// <summary>
        /// (`S111`) Лента НЕВЯЗКИ между моделью и измерением, обеими знаками.
        ///
        /// ⛔ ШТРИХ У ОБЕИХ ПОЛОВИН ОДИН — ПРЯМАЯ КЛЕТКА (`HatchStyle.Cross`),
        /// а знак разводит ЦВЕТ (решение Amber 01.09.2026, `A28`):
        ///   • недобор, «модели не хватило» — клетка ЦВЕТОМ ЛИНИИ СПЕКТРА;
        ///   • перебор, «приписано лишнее» — ЧЁРНАЯ клетка
        ///     (<see cref="FsaPresentationBuilder.ResidualColor"/>).
        ///
        /// Так задано после замера глазами: до `A28` половины различались
        /// наклоном пары (косая против прямой) и обе были тёмно-серыми, и
        /// недобор пропадал — он лежит НАД стеком, на белом поле, где серая
        /// косая клетка не читается, тогда как перебор лежит на ярких лентах
        /// состава и виден хорошо. Цвет линии спектра выбран не для красоты: у
        /// недобора смысл «до измеренной линии не достали», и штрих того же
        /// цвета, что линия, показывает, ДО ЧЕГО не достали.
        ///
        /// ⚠ Полосы строятся ЯВНО через min/max, а не подачей кривых «как
        /// есть»: <see cref="DrawFsaBand"/> заливает многоугольник между двумя
        /// линиями и на перевёрнутой паре нарисовал бы ленту там, где её нет.
        ///
        /// ⛔ `measured` СЮДА ПРИХОДИТ ПОКАЗНОЙ, подрезанной, и площадь ленты
        /// поэтому МЕНЬШЕ печатного числа невязки (`A300`). Подробности и
        /// решение Amber — у места вызова.
        /// </summary>
        /// <param name="spectrumColor">Цвет линии спектра из настроек человека —
        /// им штрихуется половина недобора.</param>
        void DrawFsaResidual(Graphics g, double[] model, double[] measured, Color spectrumColor)
        {
            // (`A248`) Галочка снята — ленты нет ВОВСЕ: не бледнее, не тоньше, а
            // ни одного пикселя. Отказ стоит первым и ЗДЕСЬ, у самой отрисовки,
            // а не у её вызова, — тогда он действует на всех видах FSA по
            // построению (все три места отрисовки идут через `ShowFsaOverlay`,
            // а тот — сюда).
            if (!this.fsaShowResidual)
            {
                return;
            }

            if (model == null || measured == null || model.Length == 0
                || measured.Length != model.Length)
            {
                return;
            }

            double[] above = this.fsaResidualAbove;
            double[] below = this.fsaResidualBelow;
            if (above == null || above.Length != model.Length)
            {
                above = new double[model.Length];
                below = new double[model.Length];
                this.fsaResidualAbove = above;
                this.fsaResidualBelow = below;
            }
            for (int i = 0; i < model.Length; i++)
            {
                above[i] = Math.Max(model[i], measured[i]);
                below[i] = Math.Min(model[i], measured[i]);
            }

            // «Не добавлено» (минус в строке): клетка цветом линии спектра.
            using (Brush missing = new HatchBrush(HatchStyle.Cross,
                                                  Color.FromArgb(200, spectrumColor),
                                                  Color.Transparent))
            {
                this.DrawFsaBand(g, missing, model, above);
            }

            // «Добавлено больше чем надо» (плюс в строке): та же клетка, чёрная.
            using (Brush excess = new HatchBrush(HatchStyle.Cross,
                                                 Color.FromArgb(200, FsaPresentationBuilder.ResidualColor),
                                                 Color.Transparent))
            {
                this.DrawFsaBand(g, excess, below, model);
            }
        }

        /// <summary>
        /// (`AMBER274`, полоса `a274c`) МИНУС СЛОЯ. Слой стопки с отрицательным участком (канал «Бета пробы»: под
        /// пиком гаммы бета выносит счёт из пика, и канал там меньше нуля) опускает уровень стопки ниже верха
        /// предыдущего слоя. <see cref="DrawFsaBand"/> перевёрнутую пару пропускает, и такой участок прежде не
        /// рисовался вовсе: слои выше молча ложились поверх нижних. Здесь он рисуется горизонтальным штрихом цвета
        /// своего слоя между пониженным уровнем и верхом предыдущего слоя — «этот слой здесь вычитает». Пара подаётся
        /// перевёрнутой нарочно: там, где слой положителен, <see cref="DrawFsaBand"/> не ставит ни пикселя. Участок
        /// ниже нуля шкалы не рисуется: места на шкале ему нет.
        /// </summary>
        void DrawFsaMinus(Graphics g, int k, Color color)
        {
            double[] upper = k > 0 ? this.fsaCumulative[k - 1] : this.fsaZeroLevel;
            using (Brush minus = new HatchBrush(HatchStyle.DarkHorizontal, color, Color.Transparent))
            {
                this.DrawFsaBand(g, minus, this.fsaCumulative[k], upper);
            }
        }

        /// <summary>Лента между двумя кривыми — тем же способом, что заливка пиков.</summary>
        void DrawFsaBand(Graphics g, Brush brush, double[] lower, double[] upper)
        {
            int rightEdge = this.CalcMaximumXValue() + this.scrollX + this.left;
            int firstPixel = Math.Max(this.VisibleLeftPixel, this.left);
            int maxPixel = Math.Min(this.VisibleRightPixel, rightEdge - 1);
            if (firstPixel > maxPixel)
            {
                return;
            }

            int[] pixelChannels = this.EnsurePixelChannelMap(this.energySpectrum, this.energyCalibration, firstPixel, maxPixel);
            this.spectrumFillPath.Reset();
            this.peakBandTop.Clear();
            this.peakBandBottom.Clear();
            int previousX = Int32.MinValue;
            for (int x = firstPixel; x <= maxPixel; x++)
            {
                int channel = pixelChannels[x - firstPixel];
                if (channel < 0 || channel >= lower.Length)
                {
                    continue;
                }

                // (прототип 26.10.2026) при сжатии — сумма каналов столбца
                double lowerValue = this.ScaleFsaValue(this.MappedColumnValue(lower, x - firstPixel, channel));
                double upperValue = this.ScaleFsaValue(this.MappedColumnValue(upper, x - firstPixel, channel));
                if (upperValue <= 0.0)
                {
                    continue;
                }

                int top = this.GetSpectrumValueY(upperValue);
                int bottom = lowerValue > 0.0 ? this.GetSpectrumValueY(lowerValue) : this.height;
                if (bottom > this.height)
                {
                    bottom = this.height;
                }

                if (x <= this.left || bottom <= top)
                {
                    continue;
                }

                if (this.peakBandTop.Count > 0 && x != previousX + 1)
                {
                    this.FlushPeakBand();
                }

                this.peakBandTop.Add(new Point(x, top));
                this.peakBandTop.Add(new Point(x + 1, top));
                this.peakBandBottom.Add(new Point(x, bottom));
                this.peakBandBottom.Add(new Point(x + 1, bottom));
                previousX = x;
            }

            this.FlushPeakBand();
            if (this.spectrumFillPath.PointCount > 0)
            {
                g.FillPath(brush, this.spectrumFillPath);
            }
        }

        /// <summary>
        /// Кривая по каналам линией — для суммы модели и спектра. Ломаная
        /// копится в переиспользуемый буфер и отдаётся одним DrawLines; разрыв
        /// (нулевое значение, вылет за поле) закрывает текущую ломаную.
        ///
        /// Причина здесь не в скорости: замер (1500 px, две кривые, AA) даёт
        /// 3.7 мс/кадр посегментно против 5.9 одной ломаной — для тонкого пера
        /// без капов batching чуть дороже, выигрыш в отрисовке пиков был у пера
        /// 2.1f с round-капами (10.2 против 6.7 в том же замере). Дело в краске:
        /// линия верха стека полупрозрачная, и посегментный DrawLine кладёт её в
        /// стыках дважды — 8133 пикселя расходятся с ломаной, максимум дельты
        /// 53/255, то есть по всей кривой видны тёмные точки на изломах.
        /// </summary>
        /// <param name="clampToFloor">
        /// (`A26`, решение Amber 01.09.2026) Значение, которому на шкале места
        /// нет — ноль или минус, — ПРИЖИМАТЬ К НИЗУ ПОЛЯ, а не рвать ломаную.
        ///
        /// Ставится линии ИЗМЕРЕНИЯ и только ей. В режиме FSA рисуется спектр за
        /// вычетом фона, и там, где фон перекрыл измерение, разность уходит в
        /// ноль или минус: у `Чароит в домике` с его домашним фоном это 1026
        /// каналов из 8192, все в полосе 1800…3400 кэВ, — и линия рассыпалась
        /// там на куски. Ноль и минус на графике выглядят одинаково («упёрлась в
        /// пол»), и это сознательно: на степенной и логарифмической шкале точки
        /// «ниже нуля» не существует вовсе.
        ///
        /// ⛔ Линии МОДЕЛИ прижатие НЕ ставится: её ноль означает «образа тут
        /// нет», и стек в этом месте тоже ничего не рисует, — линия по нижнему
        /// краю говорила бы о модели там, где её нет.
        /// </param>
        void DrawFsaCurve(Graphics g, Pen pen, double[] values, bool clampToFloor = false)
        {
            if (values == null)
            {
                return;
            }

            int rightEdge = this.CalcMaximumXValue() + this.scrollX + this.left;
            int firstPixel = Math.Max(this.VisibleLeftPixel, this.left);
            int maxPixel = Math.Min(this.VisibleRightPixel, rightEdge - 1);
            if (firstPixel > maxPixel)
            {
                return;
            }

            int[] pixelChannels = this.EnsurePixelChannelMap(this.energySpectrum, this.energyCalibration, firstPixel, maxPixel);
            this.fsaCurveBuffer.Clear();
            int previousX = Int32.MinValue;
            for (int x = firstPixel; x <= maxPixel; x++)
            {
                int channel = pixelChannels[x - firstPixel];

                // Разрыв остаётся один и настоящий: под этим пикселем НЕТ
                // канала. Всё прочее — вопрос места на шкале, а не отсутствия
                // данных, и рвать по нему ломаную нельзя (`A26`).
                bool broken = channel < 0 || channel >= values.Length;
                int y = 0;
                if (!broken)
                {
                    double value = this.ScaleFsaValue(this.MappedColumnValue(values, x - firstPixel, channel));
                    if (value <= 0.0)
                    {
                        if (clampToFloor)
                        {
                            y = this.height;
                        }
                        else
                        {
                            broken = true;
                        }
                    }
                    else
                    {
                        y = this.GetSpectrumValueY(value);
                        if (y > this.height)
                        {
                            if (clampToFloor)
                            {
                                y = this.height;
                            }
                            else
                            {
                                broken = true;
                            }
                        }
                        else if (y < 0)
                        {
                            y = 0;
                        }
                    }
                }

                if (broken)
                {
                    this.FlushFsaCurve(g, pen);
                    previousX = Int32.MinValue;
                    continue;
                }

                if (previousX != Int32.MinValue && x != previousX + 1)
                {
                    this.FlushFsaCurve(g, pen);
                }

                this.fsaCurveBuffer.Add(new Point(x, y));
                previousX = x;
            }

            this.FlushFsaCurve(g, pen);
        }

        void FlushFsaCurve(Graphics g, Pen pen)
        {
            if (this.fsaCurveBuffer.Count >= 2)
            {
                g.DrawLines(pen, this.fsaCurveBuffer.ToArray());
            }
            else if (this.fsaCurveBuffer.Count == 1)
            {
                // Одиночная точка: DrawLines её не принимает, а участок кривой
                // шириной в пиксель на графике всё равно должен остаться.
                Point only = this.fsaCurveBuffer[0];
                g.DrawLine(pen, only, only);
            }

            this.fsaCurveBuffer.Clear();
        }

        double ScaleFsaValue(double value)
        {
            if (this.verticalUnit == VerticalUnit.CountsPerSecond && this.energySpectrum.EffectiveLiveTime != 0.0)
            {
                return value / this.energySpectrum.EffectiveLiveTime;
            }

            return value;
        }

        // Где встали панели значений курсора в этом кадре: их может быть одна
        // (канал) или две (канал + выделенная область), и они переезжают слева
        // направо вслед за курсором. Строка состояния разложения ставится под
        // левой из них — одна, общая. ⚠ Оба метода ниже зовёт чужой
        // `EnergySpectrumView.cs` (панели курсора), имена оставлены.
        int cursorPanelLeft;
        int cursorPanelBottom;
        bool cursorPanelRegistered;

        void ResetCursorPanelBounds(int anchorX, int anchorY)
        {
            this.cursorPanelLeft = anchorX;
            this.cursorPanelBottom = anchorY;
            this.cursorPanelRegistered = false;
        }

        void RegisterCursorPanel(int x, int y, int height)
        {
            // Низ берётся у ЛЕВОЙ панели, а не самый нижний из всех: строка
            // встаёт под левой, и общий максимум отрывал её от неё на всю
            // разницу высот панелей. Какая из панелей левая — зависит от того,
            // с какой стороны курсор, поэтому условие по x, а не по виду панели.
            if (!this.cursorPanelRegistered || x < this.cursorPanelLeft)
            {
                this.cursorPanelLeft = x;
                this.cursorPanelBottom = y + height;
                this.cursorPanelRegistered = true;
                return;
            }

            if (x == this.cursorPanelLeft)
            {
                int bottom = y + height;
                if (bottom > this.cursorPanelBottom)
                {
                    this.cursorPanelBottom = bottom;
                }
            }
        }

        /// <summary>
        /// Короткая строка состояния разложения под левой панелью значений
        /// курсора. ⚠ Имя оставлено прежним: его зовёт <c>DrawChart</c> в
        /// чужом <c>EnergySpectrumView.cs</c>. Таблицы состава здесь больше
        /// нет (`A145`, этап 3) — она в окне отчёта <see cref="FSAReportView"/>.
        /// </summary>
        void ShowFsaTable(Graphics g, int width)
        {
            if (this.IsFsaMode())
            {
                this.DrawFsaStatus(g, this.cursorPanelLeft, this.cursorPanelBottom + 6, width);
            }
        }

        /// <summary>
        /// Что вид говорит на графике о разложении: ТОЛЬКО пока результата
        /// НЕТ — причину невозможности или ошибку
        /// (<see cref="FsaAnalysisSession.Status"/>). Есть результат — пусто.
        /// Полный отчёт и строка качества здесь НЕ дублируются (`A145`, «Связь
        /// окна с главным интерфейсом»).
        ///
        /// ⛔ ПАНЕЛЬ «ИДЁТ ПЕРЕСЧЁТ» С ГРАФИКА СНЯТА (решение Amber 07.09.2026),
        /// и это ОТМЕНА прежнего решения ~~`A32`~~ — не забывчивость. `A32`
        /// добавляла признак затем, чтобы устаревшая легенда не висела молча;
        /// на живой записи спектра пересчёт идёт непрерывно, и признак
        /// превращался в мигающую поверх графика панель. Цена отмены названа:
        /// на САМОМ графике устаревшую легенду теперь ничем не отличить.
        ///
        /// ⚠ Признак не потерян: окно отчёта несёт ПОСТОЯННУЮ цветную строку
        /// состояния над таблицей (`FSAReportView.RefreshStatusLine`, решение
        /// Amber 07.09.2026) — зелёный «завершён», жёлтый «идёт расчёт»,
        /// красный «ошибка» с причиной. Возвращать панель сюда НЕ НАДО
        /// (запись в таблице «Чего делать НЕ надо» `TODO.md`).
        /// </summary>
        public static string FsaStatusText(FsaAnalysisSession session)
        {
            if (session == null)
            {
                return null;
            }

            // Один снимок на кадр: фон публикует результат в любой момент.
            FsaResult result = session.Result;
            if (result != null)
            {
                return null;
            }

            string status = session.Status;
            return string.IsNullOrEmpty(status) ? null : status;
        }

        /// <summary>
        /// Строка состояния тем же видом, что панели значений курсора: тень,
        /// белая заливка, чёрная рамка; текст переносится по ширине панели.
        ///
        /// Рисуется, только когда результата НЕТ, — то есть это сообщение об
        /// отказе, а не индикатор занятости. Оранжевого «идёт пересчёт» здесь
        /// больше нет: см. <see cref="FsaStatusText"/>.
        /// </summary>
        void DrawFsaStatus(Graphics g, int x, int y, int width)
        {
            string text = FsaStatusText(this.FsaSession);
            if (string.IsNullOrEmpty(text))
            {
                return;
            }

            this.DrawStatusPanel(g, x, y, width, text);
        }

        /// <summary>
        /// Панель строки состояния — общая для отказа FSA и (`AMBER328`, находка Н2)
        /// отказа континуума: тень, белая заливка, чёрная рамка, перенос по ширине.
        /// </summary>
        void DrawStatusPanel(Graphics g, int x, int y, int width, string text)
        {
            int height = (int)Math.Ceiling(g.MeasureString(text, this.Font, width - 12).Height) + 8;
            g.FillRectangle(Brushes.DarkGray, x + 3, y + 3, width, height);
            g.FillRectangle(Brushes.White, x, y, width, height);
            g.DrawRectangle(Pens.Black, x, y, width, height);
            Rectangle r = new Rectangle(x + 8, y + 4, width - 12, height - 8);
            g.DrawString(text, this.Font, Brushes.Black, r);
        }
    }
}
