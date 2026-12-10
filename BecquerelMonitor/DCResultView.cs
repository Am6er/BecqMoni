using BecquerelMonitor.Properties;
using BecquerelMonitor.FullSpectrumAnalysis;
using System;
using System.Globalization;
using System.Threading;
using XPTable.Models;

namespace BecquerelMonitor
{
    // Token: 0x0200004E RID: 78
    public partial class DCResultView : ToolWindow
    {
        // Token: 0x17000177 RID: 375
        // (get) Token: 0x0600042F RID: 1071 RVA: 0x000135AC File Offset: 0x000117AC
        // (set) Token: 0x06000430 RID: 1072 RVA: 0x000135B4 File Offset: 0x000117B4
        public ResultTranslation ResultTranslation
        {
            get
            {
                return this.resultTranslation;
            }
            set
            {
                // (`AMBER208`) окно — только беккерели: «отсчёты» и «имп/с» из прежней
                // раскладки (`DCResultView,CountsPerSecond, Nothing`) были бы распадами
                if (value < ResultTranslation.Becquerels)
                {
                    value = ResultTranslation.Becquerels;
                }
                this.resultTranslation = value;
                this.comboBox1.SelectedIndex = (int)value - (int)ResultTranslation.Becquerels;
            }
        }

        // Token: 0x17000178 RID: 376
        // (get) Token: 0x06000431 RID: 1073 RVA: 0x000135CC File Offset: 0x000117CC
        // (set) Token: 0x06000432 RID: 1074 RVA: 0x000135D4 File Offset: 0x000117D4
        public ResultCorrection ResultCorrection
        {
            get
            {
                return this.resultCorrection;
            }
            set
            {
                this.resultCorrection = value;
                this.comboBox2.SelectedIndex = (int)value;
            }
        }

        // Token: 0x06000433 RID: 1075 RVA: 0x000135EC File Offset: 0x000117EC
        public DCResultView(MainForm mainForm)
        {
            this.mainForm = mainForm;
            this.InitializeComponent();
            this.comboBox1.SelectedIndex = 0;
            this.comboBox2.SelectedIndex = 0;
            // (`fixFsa2`) подпись «не обнаружен» — культуры интерфейса (en «ND», ru «н/о»)
            var resultRenderer = new ResultValueCellRenderer { NotDetectedText = OwnText(KeyNotDetectedMark) };
            this.columnModel1.Columns[1].Renderer = resultRenderer;
            this.Disposed += (s, e) => resultRenderer.Dispose();
            // (`AMBER148`) Режим поправки этого окна решает и за беккерели панели
            // выделения — окно числится среди живых, пока не уничтожено.
            LiveViews.Add(this);
            this.Disposed += (s, e) => LiveViews.Remove(this);
            this.DockStateChanged += (s, e) => this.RefreshSelectionPanel();
            // (`AMBER208`) окно стало видимым (вкладка выбрана, панель открыта) —
            // перечитать разбор: таймер MainForm обновляет только ВИДИМЫЕ окна и
            // только при изменении спектра, а скрытой вкладке ничего не приходило,
            // и после открытия она показывала состояние момента своего создания
            // («FSA: no spectrum» — документов ещё не было).
            this.VisibleChanged += (s, e) =>
            {
                if (this.Visible && this.mainForm != null && !this.IsDisposed)
                {
                    this.previousCollection = null;
                    this.ShowResult(true);
                }
            };
            this.InitFsa();
        }

        /// <summary>(`AMBER148`) Все окна результатов, ещё не уничтоженные.</summary>
        static readonly System.Collections.Generic.List<DCResultView> LiveViews =
            new System.Collections.Generic.List<DCResultView>();

        /// <summary>
        /// (`AMBER148`, П192 01.10.2026) Приводить ли беккерели ПАНЕЛИ ВЫДЕЛЕНИЯ
        /// к дате отбора: да, когда хоть одно открытое (не скрытое) окно
        /// результатов стоит в режиме «поправка на полураспад». Панель своего
        /// переключателя не имеет, а два разных правила для зон и для выделения
        /// дали бы два разных числа одной линии без объяснения. Окон
        /// результатов может быть до четырёх; режим «хоть одно» выбран потому,
        /// что человек, включивший поправку, ждёт её и на панели, а сама панель
        /// подписью говорит, к какому моменту отнесено её число.
        /// </summary>
        public static bool HalfLifeCorrectionShown()
        {
            foreach (DCResultView view in LiveViews)
            {
                if (!view.IsDisposed && !view.IsHidden && view.DockPanel != null
                    && view.resultCorrection == ResultCorrection.HalfLifeCorrection)
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// (`AMBER148`) Подпись момента у беккерелей панели выделения — строкой
        /// под подписью линии: «среднее за набор» без поправки, «на дату отбора
        /// … ×множитель» с ней, «среднее за набор: нет T½», когда поправка
        /// включена, а периода у линии нет. Строки — этого окна (свой resx).
        /// </summary>
        public static string SelectionMomentText(bool corrected, bool hasHalfLife, DateTime sampling, double factor)
        {
            if (!corrected)
            {
                return OwnText(KeyMomentMean);
            }

            if (!hasHalfLife)
            {
                return OwnText(KeyMomentNoHalfLife);
            }

            return string.Format(CultureInfo.InvariantCulture, OwnText(KeyMomentSampling),
                                 sampling.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture),
                                 factor.ToString("F3", CultureInfo.InvariantCulture));
        }

        /// <summary>(`AMBER148`) Перерисовать панель выделения открытого документа.</summary>
        void RefreshSelectionPanel()
        {
            DocEnergySpectrum document = this.mainForm != null ? this.mainForm.ActiveDocument : null;
            if (document != null && document.EnergySpectrumView != null)
            {
                document.EnergySpectrumView.RefreshSelectionOverlay();
            }
        }

        /// <summary>
        /// (`AMBER148`) Заголовок столбца значений называет, к какому моменту
        /// отнесено число: прежде «Result» без поправки молча значил «среднее за
        /// набор», а с поправкой — «на дату отбора». Полная фраза — подсказкой.
        /// </summary>
        void ShowMomentHeader(MeasurementResultCollection resultCollection)
        {
            Column column = this.columnModel1.Columns[1];
            if (this.resultCorrection == ResultCorrection.HalfLifeCorrection)
            {
                // Пустая таблица (нет документа или зон) — заголовок тот же, даты нет.
                string sampling = resultCollection != null && resultCollection.ResultData != null
                                  && resultCollection.ResultData.SampleInfo != null
                    ? resultCollection.ResultData.SampleInfo.Time.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)
                    : "—";
                column.Text = OwnText(KeyColumnSampling);
                column.ToolTipText = string.Format(CultureInfo.InvariantCulture, OwnText(KeyColumnSamplingTip), sampling);
            }
            else
            {
                column.Text = OwnText(KeyColumnMean);
                column.ToolTipText = OwnText(KeyColumnMeanTip);
            }
        }

        const string KeyColumnMean = "DCResult_ColumnMean";
        const string KeyColumnMeanTip = "DCResult_ColumnMeanTip";
        const string KeyColumnSampling = "DCResult_ColumnSampling";
        const string KeyColumnSamplingTip = "DCResult_ColumnSamplingTip";
        const string KeyMomentMean = "DCResult_MomentMean";
        const string KeyMomentNoHalfLife = "DCResult_MomentNoHalfLife";
        const string KeyMomentSampling = "DCResult_MomentSampling";

        // Token: 0x06000434 RID: 1076 RVA: 0x00013650 File Offset: 0x00011850
        protected override string GetPersistString()
        {
            return string.Concat(new string[]
            {
                base.GetType().ToString(),
                ",",
                this.resultTranslation.ToString(),
                ", ",
                this.resultCorrection.ToString()
            });
        }

        // Token: 0x06000436 RID: 1078 RVA: 0x00013700 File Offset: 0x00011900
        public void ShowResult(bool refresh)
        {
            // (`AMBER208`, решения Amber 06–07.10.2026) строки — из разбора FSA
            // активного документа; зон ROI у окна больше нет.
            DocEnergySpectrum shownBefore = this.fsaDocument;
            MeasurementResultCollection resultCollection = this.FsaCollection();
            // (П290) выбор строки переносится через перестройку только в том же документе
            bool sameDocument = shownBefore != null && ReferenceEquals(shownBefore, this.fsaDocument);
            if (resultCollection == null || resultCollection.ResultList == null)
            {
                string gone = sameDocument ? this.VisibleFsaRowName() : null;
                this.table1.BeginUpdate();
                this.SilentFsaSelection(() => this.tableModel1.Selections.Clear());
                this.tableModel1.Rows.Clear();
                this.table1.EndUpdate();
                this.FitFirstColumn();
                this.DropOwnFsaHighlight(gone);
                this.previousCollection = null;
                this.ShowMomentHeader(null);
                return;
            }
            GlobalConfigInfo globalConfig = this.globalConfigManager.GlobalConfig;
            decimal errorLevel = globalConfig.MeasurementConfig.ErrorLevel;
            bool showValuesForNDResult = globalConfig.MeasurementConfig.ShowValuesForNDResult;
            if (this.previousCollection == null || this.previousCollection.SourceKey != resultCollection.SourceKey)
            {
                refresh = true;
            }
            if (this.tableModel1.Rows.Count != resultCollection.ResultList.Count)
            {
                refresh = true;
            }
            this.previousCollection = resultCollection;
            MeasurementResultManager measurementResultManager = new MeasurementResultManager();
            resultCollection = measurementResultManager.Translate(resultCollection, this.resultTranslation);
            if (this.resultCorrection == ResultCorrection.HalfLifeCorrection)
            {
                resultCollection = measurementResultManager.Correct(resultCollection);
            }
            this.ShowMomentHeader(resultCollection);
            this.SetUncertaintyHeader(errorLevel);
            this.table1.EnableToolTips = true;
            this.table1.BeginUpdate();
            string format = "f2";
            int format_int = 2;
            if (refresh)
            {
                // (П290) Строки создаются заново на каждый счёт и такт вида (при наборе —
                // раз в секунду), и выбор человека прежде пропадал с экрана, а XPTable
                // держал в выборе снятые строки (`SelectedIndicies` — их прежние номера).
                // Выбор переносится на строку того же имени, МОЛЧА: перестройка — не
                // щелчок, и подсветку графика она не трогает (главнее последний щелчок).
                string keep = sameDocument ? this.VisibleFsaRowName() : null;
                this.SilentFsaSelection(() => this.tableModel1.Selections.Clear());
                this.tableModel1.Rows.Clear();
                for (int i = 0; i < resultCollection.ResultList.Count; i++)
                {
                    MeasurementResult measurementResult = resultCollection.ResultList[i];
                    Row row = new Row();
                    row.Cells.Add(NameCell(measurementResult));
                    if (measurementResult.IsValid)
                    {
                        Cell cell = new Cell(measurementResult.ResultValue.ToString(format, CultureInfo.InvariantCulture), Math.Round(measurementResult.ResultValue, format_int));
                        bool flag = this.CheckDetected(measurementResult);
                        cell.Tag = flag;
                        double num = measurementResult.ResultError * (double)errorLevel;
                        double epsilon;
                        if (measurementResult.ResultValue != 0)
                        {
                            epsilon = 100.0 * num / Math.Abs(measurementResult.ResultValue);
                        } else
                        {
                            epsilon = 0;
                        }
                        if (showValuesForNDResult || flag)
                        {
                            row.Cells.Add(cell);
                            row.Cells.Add(new Cell(ErrorText(num, epsilon, measurementResult.ResultValue, format)));
                        }
                        else
                        {
                            row.Cells.Add(new Cell("0", 0.0));
                            row.Cells.Add(new Cell("-"));
                        }
                        if (measurementResult.MDA > 0.0)
                        {
                            row.Cells.Add(new Cell(measurementResult.MDA.ToString(format, CultureInfo.InvariantCulture), Math.Round(measurementResult.MDA, format_int)));
                        } else
                        {
                            row.Cells.Add(new Cell("0", 0.0));
                        }
                    }
                    else
                    {
                        // «Нет K» и подобные причины отличаются от ошибки
                        // счёта: без причины строка читалась бы как поломка.
                        Cell cell2 = new Cell(string.IsNullOrEmpty(measurementResult.StatusText)
                            ? Resources.ErrorString : measurementResult.StatusText);
                        // строка состояния — текст, а не «не обнаружен»: значок ND
                        // рисовался бы поверх текста (замечание Amber 06.10.2026)
                        cell2.Tag = null;
                        // (П261) Причина отказа разбора длиннее колонки чисел (около 100
                        // точек): ячейка занимает все три колонки чисел и переносится по
                        // ширине, текст — от левого края; целиком — и в подсказке.
                        // `ColSpan` сам добавляет пустые ячейки под охваченные колонки.
                        cell2.ToolTipText = cell2.Text;
                        cell2.ColSpan = 3;
                        cell2.WordWrap = true;
                        cell2.CellStyle.Alignment = ColumnAlignment.Left;
                        row.Cells.Add(cell2);
                    }
                    row.Tag = i;
                    this.tableModel1.Rows.Add(row);
                }
                this.SilentFsaSelection(() => this.SelectFsaRow(keep));
                // (П310) строки с этим именем больше нет — выбор пропал, и своя подсветка
                // уходит вместе с ним (как у окна отчёта, `FSAReportView.RestoreSelection`)
                if (keep != null && this.VisibleFsaRowName() == null)
                {
                    this.DropOwnFsaHighlight(keep);
                }
            }
            else
            {
                foreach (object obj in this.tableModel1.Rows)
                {
                    Row row2 = (Row)obj;
                    int index = (int)row2.Tag;
                    if (index >= resultCollection.ResultList.Count) { continue; }
                    MeasurementResult measurementResult2 = resultCollection.ResultList[index];
                    row2.Cells[0].Text = NameText(measurementResult2);
                    if (measurementResult2.IsValid)
                    {
                        bool flag2 = this.CheckDetected(measurementResult2);
                        row2.Cells[1].Tag = flag2;
                        double num2 = measurementResult2.ResultError * (double)errorLevel;
                        double epsilon;
                        if (measurementResult2.ResultValue != 0)
                        {
                            epsilon = 100.0 * num2 / Math.Abs(measurementResult2.ResultValue);
                        }
                        else
                        {
                            epsilon = 0;
                        }
                        if (showValuesForNDResult || flag2)
                        {
                            row2.Cells[1].Text = measurementResult2.ResultValue.ToString(format, CultureInfo.InvariantCulture);
                            row2.Cells[1].Data = Math.Round(measurementResult2.ResultValue, format_int);
                            row2.Cells[2].Text = ErrorText(num2, epsilon, measurementResult2.ResultValue, format);
                        }
                        else
                        {
                            row2.Cells[1].Data = 0.0;
                            row2.Cells[1].Text = "0";
                            row2.Cells[2].Text = "-";
                        }
                        if (measurementResult2.MDA > 0.0)
                        {
                            row2.Cells[3].Text = measurementResult2.MDA.ToString(format, CultureInfo.InvariantCulture);
                            row2.Cells[3].Data = Math.Round(measurementResult2.MDA, format_int);
                        } else
                        {
                            row2.Cells[3].Text = "0";
                            row2.Cells[3].Data = 0.0;
                        }
                    }
                    else
                    {
                        row2.Cells[1].Text = string.IsNullOrEmpty(measurementResult2.StatusText)
                            ? Resources.ErrorString : measurementResult2.StatusText;
                        row2.Cells[1].ToolTipText = row2.Cells[1].Text;
                        row2.Cells[1].Tag = null;
                        row2.Cells[1].Data = null;
                        row2.Cells[2].Text = string.Empty;
                        row2.Cells[2].Data = 0.0;
                        row2.Cells[3].Text = string.Empty;
                        row2.Cells[3].Data = 0.0;
                    }
                }
            }
            this.table1.EndUpdate();
            // (`AMBER299`) Заголовок выше поставлен до строк: теперь полоса прокрутки известна.
            this.FitFirstColumn();
        }

        /// <summary>
        /// (П254) «±σ (ε %)»; у нулевого значения — только «±σ»: относительная погрешность нуля
        /// не определена, а «(0.00%)» рядом с σ не обнаруженного нуклида (порог решения / k,
        /// ISO 11929) читалось бы как «точно ноль».
        /// </summary>
        static string ErrorText(double error, double epsilon, double value, string format)
        {
            string text = Resources.PlusMinus + error.ToString(format, CultureInfo.InvariantCulture);
            if (value != 0.0)
            {
                text += " (" + epsilon.ToString(format, CultureInfo.InvariantCulture) + Resources.PercentCharacter + ")";
            }
            return text;
        }

        static string NameText(MeasurementResult result)
        {
            if (result.Line == null)
            {
                return string.Empty;
            }

            // (`AMBER274`, Ф14) пометка «по сплошному спектру» — при имени, имя строки то же
            string name = result.Line.Name ?? string.Empty;
            return string.IsNullOrEmpty(result.Line.Note) ? name : name + " — " + result.Line.Note;
        }

        static Cell NameCell(MeasurementResult result)
        {
            return new Cell(NameText(result));
        }

        /// <summary>
        /// (`S199`) Строки этого окна — из его собственного resx (как у окна
        /// отчёта FSA): общий <c>Properties/Resources</c> делят другие полосы.
        /// </summary>
        static readonly System.ComponentModel.ComponentResourceManager OwnResources =
            new System.ComponentModel.ComponentResourceManager(typeof(DCResultView));

        static string OwnText(string key)
        {
            return OwnResources.GetString(key) ?? key;
        }

        // Token: 0x06000437 RID: 1079 RVA: 0x00013C68 File Offset: 0x00011E68
        bool CheckDetected(MeasurementResult result)
        {
            return CheckDetected(result, this.globalConfigManager.GlobalConfig.MeasurementConfig);
        }

        internal static bool CheckDetected(MeasurementResult result, MeasurementConfig config)
        {
            bool result2 = false;
            int detectionCondition = config.DetectionCondition;
            decimal detectionLevel = config.DetectionLevel;
            switch (detectionCondition)
            {
                case 0:
                    if (result.ResultError > 0.0 && result.ResultValue >= result.ResultError * (double)detectionLevel)
                    {
                        result2 = true;
                    }
                    break;
                case 1:
                    // ⛔ (`AMBER192`, решение Amber 05.10.2026 «Нет MDA → «не
                    //    обнаружена»») MDA не определён (−1 у зоны без простой
                    //    разности с фоном, 0 без времени) — зона НЕ обнаружена.
                    //    Прежде «≥ −1» было истинно всегда.
                    if (result.MDA > 0.0 && result.ResultValue >= result.MDA)
                    {
                        result2 = true;
                    }
                    break;
            }
            return result2;
        }

        // Token: 0x06000438 RID: 1080 RVA: 0x00013D04 File Offset: 0x00011F04
        public void RefreshResult()
        {
            this.previousCollection = null;
        }

        // Token: 0x06000439 RID: 1081 RVA: 0x00013D10 File Offset: 0x00011F10
        void comboBox1_SelectedIndexChanged(object sender, EventArgs e)
        {
            // список единиц начинается с беккерелей (`AMBER208`)
            this.resultTranslation = (ResultTranslation)(this.comboBox1.SelectedIndex + (int)ResultTranslation.Becquerels);
            this.ShowResult(false);
        }

        // Token: 0x0600043A RID: 1082 RVA: 0x00013D30 File Offset: 0x00011F30
        void comboBox2_SelectedIndexChanged(object sender, EventArgs e)
        {
            this.resultCorrection = (ResultCorrection)this.comboBox2.SelectedIndex;
            this.ShowResult(false);
            // (`AMBER148`) режим поправки решает и за беккерели панели выделения
            this.RefreshSelectionPanel();
        }

        void activityMethodComboBox_SelectionChangeCommitted(object sender, EventArgs e)
        {
            DocEnergySpectrum document = this.mainForm?.ActiveDocument;
            var session = document?.FsaSession;
            if (session == null || session.ActivityMethodsFor(document.ActiveResultData) != FsaActivityMethods.Both)
            {
                return;
            }

            session.UseEfficiencyCurve = this.activityMethodComboBox.SelectedIndex == 0;
            this.ShowResult(true);
        }

        void ShowActivityMethod(FsaActivityMethods methods, bool useEfficiencyCurve)
        {
            this.activityMethodComboBox.Enabled = methods == FsaActivityMethods.Both;
            switch (methods)
            {
                case FsaActivityMethods.Both:
                    this.activityMethodComboBox.SelectedIndex = useEfficiencyCurve ? 0 : 1;
                    break;
                case FsaActivityMethods.Matrix:
                    this.activityMethodComboBox.SelectedIndex = 1;
                    break;
                case FsaActivityMethods.Curve:
                    this.activityMethodComboBox.SelectedIndex = 0;
                    break;
                default:
                    this.activityMethodComboBox.SelectedIndex = -1;
                    break;
            }
        }

        protected override void OnLayout(System.Windows.Forms.LayoutEventArgs e)
        {
            base.OnLayout(e);
            if (this.activityMethodComboBox?.Parent != this || this.table1?.Parent != this)
            {
                return;
            }

            int gap = this.comboBox2.Left - this.comboBox1.Right;
            int nextLeft = this.comboBox2.Right + gap;
            bool fits = nextLeft + this.activityMethodComboBox.Width + this.comboBox1.Left <= this.ClientSize.Width;
            this.activityMethodComboBox.Location = new System.Drawing.Point(
                fits ? nextLeft : this.comboBox1.Left,
                fits ? this.comboBox2.Top : this.comboBox2.Bottom + gap / 2);

            int tableTop = this.activityMethodComboBox.Bottom + gap / 2;
            if (this.table1.Top != tableTop)
            {
                this.table1.SetBounds(this.table1.Left, tableTop, this.table1.Width,
                    Math.Max(0, this.table1.Bottom - tableTop));
            }
        }

        // Token: 0x040001A3 RID: 419
        GlobalConfigManager globalConfigManager = GlobalConfigManager.GetInstance();

        // Token: 0x040001A4 RID: 420
        MainForm mainForm;

        // Token: 0x040001A5 RID: 421
        MeasurementResultCollection previousCollection;

        // (`AMBER208`, задача Amber 06.10.2026; решения вопросником: Бк — «Матрица или
        // абсолютная кривая», причина отсутствия матрицы — только в отчёте: «Убрать
        // причину из окна». Строки ~~«Из сета нуклидов»~~ и ряд ~~«Считать строку
        // родителя связанным рядом»~~, сеансов ~~«Два, как сейчас»~~ — СНЯТЫ ответом
        // Amber 07.10.2026 (`AMBER211`): «Окно результата читает сеанс документа»;
        // «…что мы видим в окне отчёта в списке изотопов - ту активность мы и
        // считаем» — строки по составу разбора: связанный ряд строкой родителя,
        // свободные члены порознь, не обнаруженные — с пределом.)
        // Источник строк — разбор FSA активного документа ЕГО сеансом (тем же,
        // что у графика и окна отчёта: один расчёт на спектр);
        // заголовок первой колонки — шкала разбора, подсказка — счёт строк; все
        // тексты — из ресурсов окна (`DCResult_Fsa*`, en + ru). Форма ROI и
        // счёт зон сняты 07.10.2026 («Сначала снять ROI, потом один коммит»).
        DocEnergySpectrum fsaDocument;

        const string KeyFsaComputing = "DCResult_FsaComputing";
        const string KeyFsaNoSpectrum = "DCResult_FsaNoSpectrum";
        const string KeyFsaScaleMatrix = "DCResult_FsaScaleMatrix";
        const string KeyFsaScaleCurve = "DCResult_FsaScaleCurve";
        const string KeyFsaHidden = "DCResult_FsaHidden";
        const string KeyFsaReasonField = "DCResult_FsaReasonField";
        const string KeyFsaReasonNoCurve = "DCResult_FsaReasonNoCurve";
        const string KeyFsaReasonCurveUnused = "DCResult_FsaReasonCurveUnused";
        const string KeyFsaReasonOrigin = "DCResult_FsaReasonOrigin";
        const string KeyFsaReasonNoResult = "DCResult_FsaReasonNoResult";
        const string KeyFsaDetails = "DCResult_FsaDetails";
        const string KeyFsaMdaHeader = "DCResult_FsaMdaHeader";
        const string KeyFsaMdaTip = "DCResult_FsaMdaTip";
        // (`AMBER274`, «MDA под порог z ≥ 3») правило MDA этого разбора — в заголовке и подсказке
        const string KeyFsaMdaHeaderRule = "DCResult_FsaMdaHeaderRule";
        const string KeyFsaMdaTipRule = "DCResult_FsaMdaTipRule";
        const string KeyFsaStale = "DCResult_FsaStale";
        const string KeyNotDetectedMark = "DCResult_NotDetectedMark";
        const string KeyFsaError = "DCResult_FsaError";
        // (`AMBER274`, Ф14) пометка строки чистого бета-излучателя
        const string KeyFsaContinuumOnly = "DCResult_FsaContinuumOnly";

        internal static FullSpectrumAnalysis.FsaMeasurementResult.Texts FsaTexts()
        {
            return new FullSpectrumAnalysis.FsaMeasurementResult.Texts
            {
                ScaleMatrix = OwnText(KeyFsaScaleMatrix),
                ScaleCurve = OwnText(KeyFsaScaleCurve),
                Hidden = OwnText(KeyFsaHidden),
                ReasonFieldCurve = OwnText(KeyFsaReasonField),
                ReasonNoCurve = OwnText(KeyFsaReasonNoCurve),
                ReasonCurveUnused = OwnText(KeyFsaReasonCurveUnused),
                ReasonOrigin = OwnText(KeyFsaReasonOrigin),
                ReasonNoResult = OwnText(KeyFsaReasonNoResult),
                Details = OwnText(KeyFsaDetails),
                ContinuumOnly = OwnText(KeyFsaContinuumOnly),
                // (П254) происхождение кривой словами окна: ключи DCResult_FsaOrigin<член>
                // (en + ru); нет ключа — имя члена перечисления, как прежде
                OriginName = origin => OwnResources.GetString(KeyFsaOriginPrefix + origin)
            };
        }

        const string KeyFsaOriginPrefix = "DCResult_FsaOrigin";

        void InitFsa()
        {
            // шкала разбора живёт в заголовке первой колонки — ей нужно место;
            // предел — a# ISO 11929 (решение Amber 06.10.2026 «MDA», как у зон:
            // заголовок «MDA», расшифровка в подсказке), а не MDA Карри по зоне
            this.fsaFirstColumnBase = Math.Max(this.columnModel1.Columns[0].Width, 120);
            this.FitFirstColumn();
            this.columnModel1.Columns[3].Text = OwnText(KeyFsaMdaHeader);
            this.columnModel1.Columns[3].ToolTipText = OwnText(KeyFsaMdaTip);
            // (П261) строка причины отказа переносится по ширине (`ShowResult`): высоту
            // строки по переносу XPTable считает только под этим ключом; строки чисел
            // переноса не просят и остаются прежней высоты
            this.table1.EnableWordWrap = true;
            // (AMBER245) Панель сузили — первая колонка возвращается в отведённое место,
            // иначе «МДА» снова уезжает за край. (`AMBER299`) Расширили — возвращается обратно.
            this.table1.Resize += (s, e) => this.FitFirstColumn();
            // ⛔ (`AMBER299`) Полоса прокрутки отнимает ширину у `CellDataRect`, а `Resize` таблицы
            // при этом не поднимается: заголовок ставится раньше строк (`ShowResult`), и последняя
            // колонка оставалась срезанной до следующего заголовка.
            foreach (System.Windows.Forms.Control control in this.table1.Controls)
            {
                if (control is System.Windows.Forms.VScrollBar)
                {
                    control.VisibleChanged += (s, e) => this.FitFirstColumn();
                }
            }
            foreach (Column column in this.columnModel1.Columns)
            {
                column.PropertyChanged += this.FsaColumnPropertyChanged;
            }
            // Решение Amber 06.10.2026 вопросником «Подсвечивать образ нуклида в стеке»:
            // выбор строки подсвечивает образ в стеке FSA тем же механизмом, что у
            // окна отчёта (`EnergySpectrumView.FsaHighlight`); окон зон у разбора нет.
            this.table1.SelectionChanged += (s, e) => this.PushFsaHighlight();
            // (П290) Щелчок по УЖЕ выбранной строке: XPTable выбор не меняет и события
            // выбора не поднимает, а щелчок человека обязан вернуть графику подсветку
            // этого окна, если её с тех пор сменило окно отчёта (главнее последний
            // щелчок). Невыбранную строку обслужит событие выбора.
            this.table1.CellMouseDown += (s, e) =>
            {
                if (e.Row >= 0 && e.Row < this.tableModel1.Rows.Count && this.tableModel1.Rows[e.Row].AnyCellsSelected)
                {
                    this.PushFsaHighlight();
                }
            };
        }

        /// <summary>
        /// (П290) Пока поднят, выбор строк меняет сама перестройка таблицы, а не
        /// человек, и графику он не уходит (<see cref="SilentFsaSelection"/>).
        /// </summary>
        bool suspendFsaHighlight;

        /// <summary>(П290) Поменять выбор строк, не трогая подсветку графика.</summary>
        void SilentFsaSelection(System.Action change)
        {
            this.suspendFsaHighlight = true;
            try
            {
                change();
            }
            finally
            {
                this.suspendFsaHighlight = false;
            }
        }

        /// <summary>(П290) Имя выбранной НА ЭКРАНЕ строки (первая колонка); null — выбора нет.</summary>
        string VisibleFsaRowName()
        {
            foreach (Row row in this.tableModel1.Rows)
            {
                if (row.AnyCellsSelected && row.Cells.Count > 0)
                {
                    return row.Cells[0].Text;
                }
            }
            return null;
        }

        /// <summary>(П290) Выбрать первую строку с этим именем; null или нет такой — ничего.</summary>
        void SelectFsaRow(string name)
        {
            if (name == null)
            {
                return;
            }
            for (int i = 0; i < this.tableModel1.Rows.Count; i++)
            {
                Row row = this.tableModel1.Rows[i];
                if (row.Cells.Count > 0 && string.Equals(row.Cells[0].Text, name, StringComparison.Ordinal))
                {
                    this.tableModel1.Selections.SelectCell(i, 0);
                    return;
                }
            }
        }

        /// <summary>
        /// ⛔ (П310, 15.10.2026, ревизия П290) СТРОКА УШЛА ПРИ ПЕРЕСТРОЙКЕ — УХОДИТ И СВОЯ
        /// ПОДСВЕТКА. Перестройка переносит выбор на строку того же имени молча (П290), а
        /// если такой строки больше нет (смена равновесия ряда, состава, спектра документа,
        /// строка состояния вместо результата), выбор пропадал, а подсветка графика
        /// оставалась: ленты приглушены, а выбранной строки нет ни в одном окне — то самое
        /// состояние, которое П290 запретил окну отчёта (`FSAReportView.SetDocument`,
        /// «остался бы приглушённым без видимого выбора где-либо»). До П290 её стирала
        /// перестройка отчёта. Замер `P310HighlightRowGoneProbe`, шаг A (Th232_29.07.2022,
        /// строка «Tl-208» при равновесии ВЫКЛ → ВКЛ): до правки — 140045 пикселей
        /// приглушения при пустом выборе обоих окон. Снимается ТОЛЬКО своё — подсветка
        /// этого имени с признаком ряда (окно отчёта пишет без него): поставленное с тех
        /// пор щелчком в отчёте не трогается (правило П290 «главнее последний щелчок»).
        /// </summary>
        void DropOwnFsaHighlight(string layer)
        {
            DocEnergySpectrum document = this.fsaDocument;
            if (layer == null || document == null || document.IsDisposed || document.EnergySpectrumView == null)
            {
                return;
            }
            EnergySpectrumView view = document.EnergySpectrumView;
            if (view.FsaHighlightWholeChain && string.Equals(view.FsaHighlight, layer, StringComparison.Ordinal))
            {
                view.SetFsaHighlight(null, true);
            }
        }

        void PushFsaHighlight()
        {
            if (this.suspendFsaHighlight)
            {
                return;
            }
            DocEnergySpectrum document = this.mainForm != null ? this.mainForm.ActiveDocument : null;
            if (document == null || document.IsDisposed || document.EnergySpectrumView == null)
            {
                return;
            }
            string layer = null;
            if (this.previousCollection != null && this.previousCollection.ResultList != null)
            {
                int[] indices = this.tableModel1.Selections.SelectedIndicies;
                if (indices != null && indices.Length > 0 && indices[0] >= 0 && indices[0] < this.tableModel1.Rows.Count
                    && this.tableModel1.Rows[indices[0]].Tag is int index
                    && index >= 0 && index < this.previousCollection.ResultList.Count)
                {
                    MeasurementResult picked = this.previousCollection.ResultList[index];
                    if (picked.IsValid && picked.Line != null)
                    {
                        layer = picked.Line.Name;
                    }
                }
            }
            // ⛔ только краска: ни расчёта, ни представления это не меняет (как у отчёта).
            // (П287, решение Amber 14.10.2026 «…окно результата — весь ряд») строка
            // связанного ряда («Th-232», равновесие ВКЛ) — активность ряда целиком и
            // зажигает в стеке дочерних ВСЕ его члены; строка отчёта — только свой слой.
            document.EnergySpectrumView.SetFsaHighlight(layer, true);
        }

        /// <summary>
        /// ⛔ (`AMBER274`, решение Amber 02.11.2026 вопросником, дословно: «MDA под порог z ≥ 3
        /// (Рекомендую)») ЗАГОЛОВОК КОЛОНКИ MDA НАЗЫВАЕТ ПРАВИЛО: MDA разбора посчитан под порог,
        /// которым FSA признаёт строку найденной (k_α — порог отсева значимостью), и человек
        /// обязан видеть, ЧТО обещает число: «найдётся так в 1 − β измерений». Подсказка —
        /// квантили и уровни словами (<see cref="FsaMdaRuleTip"/>). Квантилей у результата нет
        /// (пределов не считали) — прежние «MDA» и подсказка. Колонка растёт под текст, как
        /// первая (<see cref="SetFsaHeader"/>), но не сжимается: ширину решает человек.
        /// </summary>
        /// <summary>Заголовок колонки неопределённости по уровню ошибки настроек («Неопред. σ» / «Неопред. 2σ»).</summary>
        void SetUncertaintyHeader(decimal errorLevel)
        {
            if (errorLevel == 1m)
            {
                this.columnModel1.Columns[2].Text = Resources.Uncertain + " " + Resources.Sigma;
            }
            else
            {
                this.columnModel1.Columns[2].Text = Resources.Uncertain + " " + errorLevel.ToString(CultureInfo.InvariantCulture) + Resources.Sigma;
            }
        }

        void SetFsaMdaHeader(FullSpectrumAnalysis.FsaResult result)
        {
            Column column = this.columnModel1.Columns[3];
            string tip = FsaMdaRuleTip(result);
            if (tip == null)
            {
                column.Text = OwnText(KeyFsaMdaHeader);
                column.ToolTipText = OwnText(KeyFsaMdaTip);
                return;
            }

            column.Text = string.Format(CultureInfo.InvariantCulture, OwnText(KeyFsaMdaHeaderRule),
                                        result.LimitDecisionQuantile.ToString("0.##", CultureInfo.InvariantCulture));
            column.ToolTipText = tip;
            System.Drawing.Font font = this.table1.HeaderFont ?? this.table1.Font;
            int needed = System.Windows.Forms.TextRenderer.MeasureText(column.Text, font).Width + 12;
            if (column.Width < needed)
            {
                column.Width = needed;
            }
        }

        /// <summary>
        /// (`AMBER274`) Подсказка колонки MDA словами окна: порог z (k_α) и его α, β и k_β — по
        /// квантилям результата; null — квантилей нет. Открыта пробе. Числа — инвариантной
        /// культурой (`A242`).
        /// </summary>
        public static string FsaMdaRuleTip(FullSpectrumAnalysis.FsaResult result)
        {
            if (result == null || !(result.LimitDecisionQuantile > 0.0) || !(result.LimitDetectionQuantile > 0.0))
            {
                return null;
            }

            double alpha = 50.0 * MathNet.Numerics.SpecialFunctions.Erfc(result.LimitDecisionQuantile / Math.Sqrt(2.0));
            double power = 100.0 - 50.0 * MathNet.Numerics.SpecialFunctions.Erfc(result.LimitDetectionQuantile / Math.Sqrt(2.0));
            return string.Format(CultureInfo.InvariantCulture, OwnText(KeyFsaMdaTipRule),
                                 result.LimitDecisionQuantile.ToString("0.##", CultureInfo.InvariantCulture),
                                 alpha.ToString("0.###", CultureInfo.InvariantCulture),
                                 power.ToString("0.#", CultureInfo.InvariantCulture),
                                 result.LimitDetectionQuantile.ToString("0.###", CultureInfo.InvariantCulture));
        }

        void SetFsaHeader(string text, string tip)
        {
            this.SetFsaHeader(text, tip, null);
        }

        /// <param name="reserve">(`fixFsa2`) Текст, под который высота шапки держится заранее, —
        /// тот же заголовок с пометкой «(пересчёт…)»: иначе на каждом пересчёте шапка росла бы на
        /// строку и строки таблицы прыгали бы под рукой.</param>
        void SetFsaHeader(string text, string tip, string reserve)
        {
            Column column = this.columnModel1.Columns[0];
            column.Text = text;
            column.ToolTipText = tip ?? "";
            this.fsaHeaderReserve = reserve;
            // (П254) Заголовок со шкалой и пометкой свежести («FSA: Bq by response matrix
            // (recomputing…)», «FSA: Бк по матрице отклика (пересчёт…)») в 170 пикселей не
            // влезал: XPTable переносил его на вторую строку и срезал обе — снимок
            // `FsaResultWindowProbeP254 --shots=`. Колонка растёт до текста, а когда текст ушёл,
            // возвращается к прежней ширине: ширину, которую человек выставил руками, она не
            // отнимает.
            System.Drawing.Font font = this.table1.HeaderFont ?? this.table1.Font;
            this.fsaHeaderNeeded = System.Windows.Forms.TextRenderer.MeasureText(text ?? "", font).Width + 12;
            this.FitFirstColumn();
        }

        /// <summary>
        /// (`AMBER299`) ШИРИНА ПЕРВОЙ КОЛОНКИ — ОДНО ПРАВИЛО НА ВСЕ СЛУЧАИ: заголовок, заполнение
        /// строк, полоса прокрутки, размер панели. Прежде их было два, и они расходились:
        /// `SetFsaHeader` судил по ширине до роста, а обработчик `Resize` отнимал ширину у любой
        /// колонки, в том числе поставленную руками, и назад её не отдавал.
        ///
        ///   (П254) Колонка растёт до текста заголовка.
        ///   (AMBER245, 03.11.2026) Рост упирается в ширину таблицы: иначе колонка «МДА» уезжает
        ///   за край панели (замер: 90+100+116+75 = 381 при 370).
        ///   (П274, 14.10.2026) Пометка «(пересчёт…)» ушла — колонка возвращается к ширине до
        ///   роста, иначе выросшая под неё навсегда колонка выталкивала MDA за край.
        ///   ⛔ Ширину, которую поставил человек, правило не отнимает: она и есть нижняя граница,
        ///   а не хватает места — у таблицы есть горизонтальная прокрутка.
        /// </summary>
        void FitFirstColumn()
        {
            if (this.fsaFitting)
            {
                return;
            }

            this.fsaFitting = true;
            try
            {
                Column column = this.columnModel1.Columns[0];
                // Два прохода: своя ширина может сменить полосы прокрутки, а они — место.
                for (int pass = 0; pass < 2; pass++)
                {
                    int room = this.FirstColumnRoom();
                    int width = this.fsaFirstColumnByHand
                        ? Math.Max(this.fsaFirstColumnBase, Math.Min(this.fsaHeaderNeeded, room))
                        : Math.Min(Math.Max(this.fsaFirstColumnBase, this.fsaHeaderNeeded), room);
                    if (column.Width == width)
                    {
                        break;
                    }
                    column.Width = width;
                }
                this.FitHeaderHeight();
            }
            finally
            {
                this.fsaFitting = false;
            }
        }

        /// <summary>
        /// ⛔ (`AMBER299`, `fixFsa2` 07.11.2026) ВЫСОТА ШАПКИ — ПО ТЕКСТУ ЗАГОЛОВКОВ. Ширину первой
        /// колонки правило ограничивает местом таблицы, и на узкой панели заголовок «FSA: Бк по
        /// матрице отклика (пересчёт…)» переносится на вторую строку, а высота шапки у XPTable
        /// постоянная — 20 точек: обе строки срезались сверху и снизу (проверка экраном
        /// 07.11.2026, снимки 17z–19z полосы `screen`). Высота считается тем же рисованием, что у
        /// `XPHeaderRenderer`: `DrawString` в прямоугольник колонки минус 2 точки с каждой
        /// стороны, перенос по словам, стрелка сортировки отнимает 12 точек. Нижняя граница —
        /// прежние 20 точек (одна строка на 96 DPI), так что однострочная шапка не меняется.
        /// У первой колонки меряется и запасной текст (<see cref="fsaHeaderReserve"/>) по
        /// ширине, которую колонка получила бы под него.
        /// </summary>
        void FitHeaderHeight()
        {
            if (!this.table1.IsHandleCreated)
            {
                return;
            }

            System.Drawing.Font font = this.table1.HeaderFont ?? this.table1.Font;
            int need = XPTable.Models.ColumnModel.DefaultHeaderHeight;
            using (System.Drawing.Graphics g = this.table1.CreateGraphics())
            using (var format = new System.Drawing.StringFormat())
            {
                format.Alignment = System.Drawing.StringAlignment.Near;
                format.LineAlignment = System.Drawing.StringAlignment.Center;
                for (int i = 0; i < this.columnModel1.Columns.Count; i++)
                {
                    Column column = this.columnModel1.Columns[i];
                    if (!column.Visible)
                    {
                        continue;
                    }

                    need = Math.Max(need, HeaderTextHeight(g, font, format, column.Text, column.Width, column.SortOrder));
                    if (i == 0 && !string.IsNullOrEmpty(this.fsaHeaderReserve))
                    {
                        int reserveNeeded = System.Windows.Forms.TextRenderer.MeasureText(this.fsaHeaderReserve, font).Width + 12;
                        need = Math.Max(need, HeaderTextHeight(g, font, format, this.fsaHeaderReserve,
                                                               this.FirstColumnWidthFor(reserveNeeded), column.SortOrder));
                    }
                }
            }

            if (this.columnModel1.HeaderHeight != need)
            {
                this.columnModel1.HeaderHeight = need;
            }
        }

        /// <summary>Высота шапки под текст колонки этой ширины — правилом рисования `XPHeaderRenderer`.</summary>
        internal static int HeaderTextHeight(System.Drawing.Graphics g, System.Drawing.Font font, System.Drawing.StringFormat format,
                                             string text, int columnWidth, System.Windows.Forms.SortOrder sort)
        {
            if (string.IsNullOrEmpty(text))
            {
                return 0;
            }

            int textWidth = columnWidth - 4 - (sort != System.Windows.Forms.SortOrder.None ? 12 : 0);
            if (textWidth <= 0)
            {
                return 0;
            }

            System.Drawing.SizeF size = g.MeasureString(text, font, textWidth, format);
            return (int)Math.Ceiling(size.Height) + 4 + 2;
        }

        /// <summary>Ширина, которую правило <see cref="FitFirstColumn"/> дало бы первой колонке под такой заголовок.</summary>
        int FirstColumnWidthFor(int headerNeeded)
        {
            int room = this.FirstColumnRoom();
            return this.fsaFirstColumnByHand
                ? Math.Max(this.fsaFirstColumnBase, Math.Min(headerNeeded, room))
                : Math.Min(Math.Max(this.fsaFirstColumnBase, headerNeeded), room);
        }

        /// <summary>(`fixFsa2`) Заголовок, под который держится высота шапки; null — только текущий.</summary>
        string fsaHeaderReserve;

        /// <summary>
        /// (`AMBER299`) Ширина колонки сменилась не правилом. У первой — значит, её поставил
        /// человек, и пересчёта тут нет: колонка не прыгает у него под рукой, правило догонит
        /// при первом `Resize` или `ShowResult`. У остальных — у первой стало другое место.
        /// </summary>
        void FsaColumnPropertyChanged(object sender, XPTable.Events.ColumnEventArgs e)
        {
            if (this.fsaFitting)
            {
                return;
            }

            // (`fixFsa2`) сменился текст заголовка (поправка на распад, уровень σ, правило МДА) —
            // высота шапки под него
            if (e.EventType == XPTable.Events.ColumnEventType.TextChanged)
            {
                this.FitHeaderHeightGuarded();
                return;
            }

            if (e.EventType != XPTable.Events.ColumnEventType.WidthChanged)
            {
                return;
            }

            if (ReferenceEquals(e.Column, this.columnModel1.Columns[0]))
            {
                this.fsaFirstColumnBase = e.Column.Width;
                this.fsaFirstColumnByHand = true;
                // (`fixFsa2`, второй заход; замер критика `critFsa2`: ширина 90 и 70 — шапка 32 при
                // нужных 42) колонку сузил человек — заголовок переносится на лишние строки, высота
                // шапки под них, хотя ширину правило здесь не трогает
                this.FitHeaderHeightGuarded();
                return;
            }
            this.FitFirstColumn();
        }

        /// <summary>(`fixFsa2`) <see cref="FitHeaderHeight"/> под защитой от входа в себя.</summary>
        void FitHeaderHeightGuarded()
        {
            this.fsaFitting = true;
            try
            {
                this.FitHeaderHeight();
            }
            finally
            {
                this.fsaFitting = false;
            }
        }

        /// <summary>(`AMBER299`) Ширина первой колонки без роста под заголовок: умолчание или ширина человека.</summary>
        int fsaFirstColumnBase;

        /// <summary>(`AMBER299`) Ширину первой колонки поставил человек — правило её не отнимает.</summary>
        bool fsaFirstColumnByHand;

        /// <summary>(`AMBER299`) Сколько просит текст заголовка; 0 — заголовка ещё нет.</summary>
        int fsaHeaderNeeded;

        /// <summary>(`AMBER299`) Ширину ставит правило, а не человек; и защита от входа в себя.</summary>
        bool fsaFitting;

        /// <summary>
        /// (AMBER245, 03.11.2026) Сколько места таблица оставляет первой колонке: ширина
        /// клиентской области минус три числовые колонки, но не уже 90 пикселей.
        /// </summary>
        int FirstColumnRoom()
        {
            int total = this.table1.CellDataRect.Width;
            if (total <= 0)
            {
                total = this.table1.ClientSize.Width;
            }
            int others = this.columnModel1.Columns[1].Width
                + this.columnModel1.Columns[2].Width
                + this.columnModel1.Columns[3].Width;
            int room = total - others;
            return room < 90 ? 90 : room;
        }

        MeasurementResultCollection FsaCollection()
        {
            DocEnergySpectrum document = this.mainForm != null ? this.mainForm.ActiveDocument : null;
            ResultData rd = document != null ? document.ActiveResultData : null;
            // (`AMBER211`, решение Amber 07.10.2026 вопросником, дословно: «Окно
            // результата читает сеанс документа») СЕАНС — ДОКУМЕНТА, тот же, что у
            // графика и окна отчёта: один расчёт на спектр, и настройки разбора у
            // всех трёх одни — семь расчётных переключателей окна отчёта FSA, общая
            // настройка приложения (`GlobalConfigInfo.FsaCalculation`, `AMBER212`:
            // источник состава `DbLookupsForFsa` — умолчание «From NucBase», равновесие
            // `ChainEquilibrium` и прочие; состава «из сета» среди них нет). Прежний СВОЙ сеанс
            // (П236, «Два, как сейчас») снят: на каждое обновление спектра шло два
            // расчёта по секундам, а при записи спектра — непрерывно (пауза при
            // записи — у сеанса, `FsaAnalysisSession.EnsureUpToDate`). Сеанс
            // документа окно не сбрасывает — он не его.
            if (!ReferenceEquals(this.fsaDocument, document))
            {
                // смена сета или пиков обновляет вид документа — тем же событием
                // живёт окно отчёта FSA; без него строка «выберите сет» висела бы
                // до следующего обновления спектра
                if (this.fsaDocument != null)
                {
                    this.fsaDocument.ViewRefreshed -= this.FsaDocumentViewRefreshed;
                    this.fsaDocument.FsaSwitchChanged -= this.FsaDocumentViewRefreshed;
                    if (this.fsaDocument.FsaSession != null)
                    {
                        this.fsaDocument.FsaSession.Completed -= this.FsaSessionCompleted;
                        this.fsaDocument.FsaSession.Started -= this.FsaSessionStarted;
                    }
                }
                if (document != null)
                {
                    document.ViewRefreshed += this.FsaDocumentViewRefreshed;
                    // (`AMBER329`) кнопка FSA или пики сменили ворота — перечитать тем же путём,
                    // что обновление вида: включился FSA — окно заказывает разбор само
                    document.FsaSwitchChanged += this.FsaDocumentViewRefreshed;
                    if (document.FsaSession != null)
                    {
                        document.FsaSession.Completed += this.FsaSessionCompleted;
                        document.FsaSession.Started += this.FsaSessionStarted;
                    }
                }
                this.fsaDocument = document;
            }
            FullSpectrumAnalysis.FsaAnalysisSession session = document != null ? document.FsaSession : null;
            if (rd == null || session == null || rd.EnergySpectrum == null)
            {
                this.ShowActivityMethod(FsaActivityMethods.None, false);
                this.SetFsaHeader(OwnText(KeyFsaNoSpectrum), null);
                return null;
            }
            // ⛔ (`AMBER329`, решение Amber 15.11.2026 «Строка «FSA выключен» (Рекомендую)») FSA
            // выключен кнопкой FSA или пиками — разбор не заказывается (ворота стоят и в сеансе),
            // строк активностей нет, заголовок называет причину.
            FullSpectrumAnalysis.FsaOffReason off = session.OffReason;
            if (off != FullSpectrumAnalysis.FsaOffReason.None)
            {
                this.ShowActivityMethod(FsaActivityMethods.None, false);
                string offText = FullSpectrumAnalysis.FsaAnalysisSession.OffText(off);
                this.SetFsaHeader(offText, offText);
                this.SetFsaMdaHeader(null);
                // (`AMBER329`, критик `crit329`) Заголовок неопределённости тот же, что при
                // разборе: без этого при ВЫКЛ он оставался «Неопред.» из конструктора.
                this.SetUncertaintyHeader(this.globalConfigManager.GlobalConfig.MeasurementConfig.ErrorLevel);
                return null;
            }
            // (`AMBER211`) Отказа «выберите сет» больше нет: строки — по списку изотопов
            // отчёта, сет окну не нужен (ответ Amber 07.10.2026: «что мы видим в окне
            // отчёта в списке изотопов - ту активность мы и считаем»).
            // Те же настройки и тот же отпечаток, что у графика и отчёта, — иначе
            // три потребителя заказывали бы три разных счёта по очереди.
            FullSpectrumAnalysis.FsaCalculationOptions options = FullSpectrumAnalysis.FsaCalculationOptions.Of(rd);
            session.EnsureUpToDate(rd, rd.BackgroundEnergySpectrum != null, options);
            this.ShowActivityMethod(session.ActivityMethodsFor(rd), session.UseEfficiencyCurve);
            FullSpectrumAnalysis.FsaResult result = session.ResultFor(rd);
            bool running = session.IsRunning;
            // ⛔ (П254, 14.10.2026) ПРИЗНАК СВЕЖЕСТИ И ПРИ ПАУЗЕ ЗАПИСИ. Требование `AMBER208` (3):
            // строки по прежнему разбору обязаны это говорить. Пауза `AMBER211` («Не чаще раза в
            // 30 с») держит при наборе прежний разбор до интервала БЕЗ счёта — и строки спектра
            // 30-секундной давности стояли без пометки, как готовые: пометка зажигалась только на
            // время самого счёта. Отпечаток считается тем же путём, что у сеанса.
            if (!running && result != null && rd.ResultDataStatus != null && rd.ResultDataStatus.Recording
                && !string.Equals(session.Stamp, session.StampOf(
                    rd, rd.BackgroundEnergySpectrum != null, options), StringComparison.Ordinal))
            {
                running = true;
            }
            if (result == null)
            {
                // ⛔ (П261, 14.10.2026) ОТКАЗ РАЗБОРА — СЛОВАМИ, А НЕ ВЕЧНЫМ «ИДЁТ РАСЧЁТ». Здесь
                // стояло одно «FSA: computing…» на любой пустой результат, и отказ (нет кривой и
                // прибора у документа после «Normalize spectrum…», ноль пиков, исключение в
                // счёте или в подготовке снимка, отказ при смене документа посреди счёта) висел
                // в окне без конца: сеанс давно молчал, а окно ждало (П259, находка 7; проба
                // `FsaSessionStatesProbeP261`). Причина — та же строка сеанса, что у отчёта FSA
                // (его строка состояния «FSA error: …» и строка таблицы): заголовок — «FSA error»,
                // ячейка — причина, подсказки ячейки и заголовка — она же целиком. «Идёт
                // расчёт» — только пока сеанс занят (в том числе ждёт конца поиска пиков).
                this.SetFsaMdaHeader(null);
                if (!session.IsRunning && rd.ResultDataStatus?.Recording == true && session.Result != null)
                {
                    string waiting = OwnText("DCResult_FsaWaiting");
                    this.SetFsaHeader(waiting, null);
                    return StatusCollection(rd, waiting);
                }
                string refusal = session.Status;
                if (!session.IsRunning && !string.IsNullOrEmpty(refusal))
                {
                    // свой ключ окна (`DCResult_FsaError`, в лад «FSA: …» прочих заголовков) —
                    // когда заведён в оба resx; до того — строка состояния отчёта «FSA error»
                    this.SetFsaHeader(OwnResources.GetString(KeyFsaError) ?? Resources.FSAStatusError, refusal);
                    return StatusCollection(rd, refusal);
                }
                this.SetFsaHeader(OwnText(KeyFsaComputing), null);
                return StatusCollection(rd, OwnText(KeyFsaComputing));
            }
            NuclideDefinitionManager nuclides = NuclideDefinitionManager.GetInstance();
            FullSpectrumAnalysis.FsaMeasurementResult.Texts texts = FsaTexts();
            FullSpectrumAnalysis.FsaMeasurementResult.Summary summary;
            MeasurementResultCollection built = FullSpectrumAnalysis.FsaMeasurementResult.Build(
                rd, result, nuclides.NuclideDefinitions, texts, out summary);
            // Признак свежести: пока сеанс считает новый спектр, строки — по
            // прежнему разбору, и заголовок говорит об этом.
            string described = summary.Describe(texts);
            string staleHead = described + " " + OwnText(KeyFsaStale);
            string head = running ? staleHead : described;
            this.SetFsaHeader(head, summary.Details(texts), staleHead);
            this.SetFsaMdaHeader(result);
            return built ?? StatusCollection(rd, OwnText(KeyFsaReasonNoResult));
        }

        static MeasurementResultCollection StatusCollection(ResultData rd, string text)
        {
            var line = new MeasurementLine { Name = "FSA" };
            var collection = new MeasurementResultCollection
            {
                ResultData = rd,
                SourceKey = FullSpectrumAnalysis.FsaMeasurementResult.ConfigGuid + "-status",
                MeasurementTime = 1.0,
                LiveTime = 1.0
            };
            collection.ResultList.Add(new MeasurementResult(line, 0.0, 0.0) { IsValid = false, StatusText = text });
            return collection;
        }

        /// <summary>
        /// (`AMBER211`) Окно закрывается — отписаться от сеанса и вида документа;
        /// сеанс документа не сбрасывать: он живёт у документа.
        /// </summary>
        protected override void OnFormClosed(System.Windows.Forms.FormClosedEventArgs e)
        {
            if (this.fsaDocument != null)
            {
                this.fsaDocument.ViewRefreshed -= this.FsaDocumentViewRefreshed;
                this.fsaDocument.FsaSwitchChanged -= this.FsaDocumentViewRefreshed;   // (`AMBER329`)
                if (this.fsaDocument.FsaSession != null)
                {
                    this.fsaDocument.FsaSession.Completed -= this.FsaSessionCompleted;
                    this.fsaDocument.FsaSession.Started -= this.FsaSessionStarted;
                }
                this.fsaDocument = null;
            }
            base.OnFormClosed(e);
        }

        /// <summary>
        /// ⛔ (П254, 14.10.2026) ЗАКАЗЧИК СЧЁТА — ТОЛЬКО ВИДИМОЕ ОКНО (решение Amber 07.10.2026
        /// вопросником, дословно: «Не чаще раза в 30 с и только для видимых», `AMBER211`).
        /// Подписка на сеанс и вид документа живёт, пока окно не сменит документ, — и у
        /// окна, ставшего невыбранной вкладкой, тоже: прежде оно на каждое обновление вида
        /// (при наборе — каждый такт графика) и на каждый конец счёта звало
        /// <see cref="ShowResult"/>, а тот — <c>EnsureUpToDate</c>, то есть заказывало
        /// разбор, которого никто не видит (проба `FsaResultWindowProbeP254`: скрытое окно,
        /// смена настройки, обновление вида — один запуск счёта). Таймер MainForm скрытые
        /// окна и так пропускает; ставшее видимым окно перечитывается по <c>VisibleChanged</c>.
        /// </summary>
        bool IsFsaConsumer
        {
            get
            {
                return !this.IsDisposed && this.IsHandleCreated && this.Visible;
            }
        }

        void FsaDocumentViewRefreshed(object sender, EventArgs e)
        {
            if (!this.IsFsaConsumer)
            {
                return;
            }
            this.BeginInvoke((System.Windows.Forms.MethodInvoker)delegate
            {
                if (this.IsFsaConsumer)
                {
                    this.previousCollection = null;
                    this.ShowResult(true);
                }
            });
        }

        void FsaSessionCompleted(object sender, EventArgs e)
        {
            // с фонового потока: Visible здесь не читается, только ручка — решает делегат
            if (this.IsDisposed || !this.IsHandleCreated)
            {
                return;
            }
            try
            {
                this.BeginInvoke((System.Windows.Forms.MethodInvoker)delegate
                {
                    if (this.IsFsaConsumer)
                    {
                        this.previousCollection = null;
                        this.ShowResult(true);
                    }
                });
            }
            catch (InvalidOperationException)
            {
                // окно закрылось между проверкой и вызовом — результат никому не нужен
            }
        }

        /// <summary>
        /// ⛔ (П274, 14.10.2026) ПЕРЕСЧЁТ НАЧАЛСЯ — СТРОКИ ПРЕЖНЕГО РАЗБОРА ПОМЕЧАЮТСЯ СРАЗУ. Окно
        /// перечитывалось только по концу счёта и по обновлению вида документа, а смена настройки
        /// расчёта в окне отчёта (галка «Равновесие ряда» и пр.) вид не обновляет: все 5–10 с
        /// пересчёта Th232_29.07.2022 окно стояло с прежними числами (Th-232 1057.20) без пометки
        /// «(пересчёт…)», хотя отчёт уже писал «идёт расчёт» (проверка экраном П273, находка 1;
        /// требование `AMBER208` (3) — строки по прежнему разбору обязаны это говорить). Событие
        /// приходит с потока, позвавшего счёт, и в том числе изнутри <see cref="ShowResult"/> —
        /// поэтому только отложенно; скрытое окно счёта не заказывает и здесь (`AMBER211`).
        /// </summary>
        void FsaSessionStarted(object sender, EventArgs e)
        {
            if (this.IsDisposed || !this.IsHandleCreated)
            {
                return;
            }
            try
            {
                this.BeginInvoke((System.Windows.Forms.MethodInvoker)delegate
                {
                    if (this.IsFsaConsumer)
                    {
                        this.previousCollection = null;
                        this.ShowResult(true);
                    }
                });
            }
            catch (InvalidOperationException)
            {
                // окно закрылось между проверкой и вызовом — помечать некому
            }
        }

        // Token: 0x040001A6 RID: 422
        ResultTranslation resultTranslation;

        // Token: 0x040001A7 RID: 423
        ResultCorrection resultCorrection;
    }
}
