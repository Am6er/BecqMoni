using BecquerelMonitor.Properties;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using XPTable.Models;

namespace BecquerelMonitor
{
    // Token: 0x0200004F RID: 79
    public partial class DCPeakDetectionView : ToolWindow
    {
        // Token: 0x0600043D RID: 1085 RVA: 0x00014210 File Offset: 0x00012410
        public DCPeakDetectionView(MainForm mainForm)
        {
            this.mainForm = mainForm;
            this.InitializeComponent();

            // (`A255`) Выбор строки таблицы уходит на график активного
            // документа — по образцу `FSAReportView` (`A246`).
            this.table1.SelectionChanged += this.Table1_SelectionChanged;

            // (`AMBER26`) ПЕРЕМЕННАЯ ВЫСОТА СТРОК. У XPTable высота отдельной
            // строки (`Row.Height`) учитывается отрисовкой, попаданием мыши
            // (`TableModel.RowIndexAtExact`), прокруткой (`Table.RowYDifference`,
            // `TotalRowHeight`) и рамкой выбора ТОЛЬКО под этим ключом; без него
            // всё считается от общей `TableModel.RowHeight`, и строка ×N рисовалась
            // бы высокой, а мышь и прокрутка жили бы по старой сетке. Сами ячейки
            // переносить текст (`Cell.WordWrap`) не просят: имена кладутся с
            // новой строки явно, высота — базовая × N, см. `RefreshTable`.
            this.table1.EnableWordWrap = true;

            this.RefreshNuclideSets();
            this.Disposed += delegate { this.WatchFsaOf(null); };
        }

        /// <summary>
        /// (`AMBER26`) Разделитель имён кандидатов В СПИСКЕ — перевод строки:
        /// каждое имя на своей строке, строка таблицы высотой базовая × N.
        /// Флажок на графике по-прежнему одной строкой через ресурс
        /// `PeakLabelCandidateSeparator` (« / »).
        /// </summary>
        internal const string PeakListCandidateSeparator = "\n";

        // Token: 0x0600043E RID: 1086 RVA: 0x0001423C File Offset: 0x0001243C
        public void ShowPeakDetectionResult()
        {
            this.FormLoading = true;
            try
            {
                if (!this.LoadPeakDetectionControls()) return;
            }
            finally
            {
                this.FormLoading = false;
            }
            this.UpdatePeakDetectionResult();
        }

        private bool LoadPeakDetectionControls()
        {
            DocEnergySpectrum activeDocument = this.mainForm.ActiveDocument;
            // (`A255`) Сменился документ — выделение снимается у ПРЕЖНЕГО, пока
            // ссылка на него ещё здесь: панель на него больше не смотрит, и
            // снять полосу с метки было бы некому.
            if (!ReferenceEquals(activeDocument, this.highlightedDocument))
            {
                this.ClearHighlight();
            }
            // Набор нуклидов этого документа встаёт в список ПЕРВЫМ делом:
            // ниже метод не раз выходит досрочно — нет результата, нет
            // конфигурации прибора, нет калибровки ПШПВ, — а список наборов
            // виден всегда, и чужой выбор в нём читался бы как свой (R9).
            this.ShowNuclideSetOf(activeDocument);
            this.WatchFsaOf(activeDocument);
            // Пока идёт новый поиск, не оставлять строки от другого спектра.
            if (activeDocument?.EnergySpectrumView.PeakMode != PeakMode.Visible
                || this.tableSource != activeDocument.ActiveResultData)
            {
                this.ClearRows();
                this.ShowDetectionFailure(null);
            }
            this.UpdateSetHint();
            if (activeDocument?.ActiveResultData == null)
            {
                return false;
            }
            ResultData activeResultData = activeDocument.ActiveResultData;
            DeviceConfigInfo deviceConfigInfo = activeResultData.DeviceConfig;
            if (deviceConfigInfo == null)
            {
                this.ClearRows();
                return false;
            }
            if (deviceConfigInfo.Guid == null)
            {
                List<DeviceConfigInfo> deviceConfigInfos = DeviceConfigManager.GetInstance().DeviceConfigList;
                DateTime maxTime = new DateTime();
                DeviceConfigInfo lastConfigInfo = null;
                foreach (DeviceConfigInfo devinfo in deviceConfigInfos)
                {
                    if (lastConfigInfo == null)
                    {
                        lastConfigInfo = devinfo;
                        maxTime = devinfo.LastUpdated;
                    } else
                    {
                        if (devinfo.LastUpdated > maxTime)
                        {
                            lastConfigInfo=devinfo;
                            maxTime=devinfo.LastUpdated;
                        }
                    }
                }
                deviceConfigInfo = lastConfigInfo;
                if (deviceConfigInfo != null && deviceConfigInfo.PeakDetectionMethodConfig is FWHMPeakDetectionMethodConfig fallbackConfig)
                {
                    activeResultData.DeviceConfig.PeakDetectionMethodConfig = (FWHMPeakDetectionMethodConfig)fallbackConfig.Clone();
                }
            }
            // Give the ResultData its OWN config copy only when it has none. The old code
            // unconditionally assigned the device config's object (without Clone) on every
            // refresh, so SNR/tolerance became shared between documents and edits mutated
            // the global device config.
            if (!(activeResultData.PeakDetectionMethodConfig is FWHMPeakDetectionMethodConfig)
                && deviceConfigInfo != null
                && deviceConfigInfo.PeakDetectionMethodConfig is FWHMPeakDetectionMethodConfig deviceMethodConfig)
            {
                activeResultData.PeakDetectionMethodConfig = (FWHMPeakDetectionMethodConfig)deviceMethodConfig.Clone();
            }
            if (!(activeResultData.PeakDetectionMethodConfig is FWHMPeakDetectionMethodConfig fwhmPeakDetectionMethodConfig))
            {
                this.ClearRows();
                return false;
            }
            this.numericUpDown1.Minimum = 1;
            this.numericUpDown1.Maximum = 10000;
            this.numericUpDown1.Increment = 1;
            // Don't overwrite a value the user is editing: this method runs every 2 s
            // from the main timer during recording and used to reset the field.
            if (!this.numericUpDown1.Focused)
            {
                decimal minSnr = AppUi.ClampNumericValue(this.numericUpDown1, fwhmPeakDetectionMethodConfig.Min_SNR);
                if (this.numericUpDown1.Value != minSnr)
                {
                    this.numericUpDown1.Value = minSnr;
                }
            }

            this.numericUpDown3.Minimum = 0;
            this.numericUpDown3.Maximum = 100;
            this.numericUpDown3.Increment = 0.1m;
            if (!this.numericUpDown3.Focused)
            {
                decimal tolerance = AppUi.ClampNumericValue(this.numericUpDown3, fwhmPeakDetectionMethodConfig.Tolerance);
                if (this.numericUpDown3.Value != tolerance)
                {
                    this.numericUpDown3.Value = tolerance;
                }
            }

            return true;
        }

        public async void UpdatePeakDetectionResult()
        {
            // Общая проверка для таймера, смены документа, правки SNR и повтора из очереди.
            DocEnergySpectrum activeDocument = this.mainForm.ActiveDocument;
            if (activeDocument == null || activeDocument.EnergySpectrumView.PeakMode != PeakMode.Visible)
            {
                return;
            }
            activeDocument.UpdateDetectedPeaks = false;
            int generation = activeDocument.PeakSearchGeneration;
            if (isProcessing)
            {
                // Don't silently drop the request ("drop, not queue"): re-run once the
                // current detection finishes, so e.g. an SNR change made mid-run is not lost.
                refreshPending = true;
                // (П261) Пики спектра, вставшего в очередь, ТОЖЕ ищутся: первый проход
                // разбора без них подождёт (`FsaAnalysisSession.PeakSearchStarted`).
                ResultData queued = activeDocument.ActiveResultData;
                if (queued != null && !this.queuedSearches.Contains(queued))
                {
                    this.queuedSearches.Add(queued);
                    FullSpectrumAnalysis.FsaAnalysisSession.PeakSearchStarted(queued);
                }
                return;
            }
            isProcessing = true;

            // Документ и его данные объявлены ДО try, и это не косметика (`A4`):
            // при отказе чистить пики надо у ТОГО САМОГО спектра, на котором
            // поиск сорвался, а не у того, что окажется активным потом.
            ResultData activeResultData = null;
            NuclideSet selectedSet = null;
            NuclideSet setForRun = null;
            NuclideDefinition[] sourceDefinitions = null;
            List<NuclideDefinition> nuclideDefinitions = null;
            bool searched = true;
            try
            {
                selectedSet = activeDocument.SelectedNuclideSet;
                activeResultData = activeDocument.ActiveResultData;
                // ⛔ (П261) Поиск начат — разбор FSA, заказанный по этому спектру до прихода
                // пиков (окно результата зовут при смене вкладки ДО поиска), не опубликует
                // отказ пустого состава; конец — в finally, парой.
                FullSpectrumAnalysis.FsaAnalysisSession.PeakSearchStarted(activeResultData);
                FWHMPeakDetectionMethodConfig fWHMConfig = (FWHMPeakDetectionMethodConfig)activeResultData.PeakDetectionMethodConfig;
                if (activeResultData.FwhmCalibration == null)
                {
                    this.ShowDetectionFailure(null);
                    this.ClearRows();
                    // No calibration - nothing to detect. This used to throw
                    // NotImplementedException, silently swallowed by the catch below.
                    return;
                }
                // Snapshot the detection inputs on the UI thread before handing off to the
                // background Task.Run. DetectPeak used to run against the live ResultData: the
                // device loop mutates EnergySpectrum.Spectrum in place (via originalContext.Post
                // on the UI thread) and the config fields can change mid-run, so the background
                // thread could observe a half-written spectrum or a torn config. EnergySpectrum
                // /config Clone() deep-copy their arrays, so the snapshot is fully detached.
                ResultData snapshot = new ResultData
                {
                    EnergySpectrum = activeResultData.EnergySpectrum.Clone(),
                    BackgroundEnergySpectrum = activeResultData.BackgroundEnergySpectrum != null
                        ? activeResultData.BackgroundEnergySpectrum.Clone()
                        : null,
                    PeakDetectionMethodConfig = (FWHMPeakDetectionMethodConfig)fWHMConfig.Clone(),
                    // Clone the calibration too (guarded like ResultData.Clone): passing the live
                    // reference let the background detector see a mid-edit FWHM calibration if the
                    // user changed it via the UI during Task.Run.
                    FwhmCalibration = activeResultData.FwhmCalibration != null
                        ? activeResultData.FwhmCalibration.Clone()
                        : null
                };
                BackgroundMode bgMode = activeDocument.EnergySpectrumView.BackgroundMode;
                SmoothingMethod smoothMethod = activeDocument.EnergySpectrumView.SmoothingMethod;

                // Снять выбор документа и принадлежность каждой линии к наборам
                // до запуска поиска: редактор наборов меняет их на UI-потоке.
                setForRun = selectedSet == null ? null : new NuclideSet
                {
                    Id = selectedSet.Id,
                    HideUnknownPeaks = selectedSet.HideUnknownPeaks
                };
                sourceDefinitions = this.nuclideManager.NuclideDefinitions.ToArray();
                nuclideDefinitions = sourceDefinitions
                    .Select(definition => definition.SnapshotForPeakSearch()).ToList();

                PeakDetector peakDetector = new PeakDetector();
                List<Peak> peaks = await Task.Run(() => peakDetector.DetectPeak(snapshot,
                    bgMode,
                    smoothMethod,
                    setForRun,
                    nuclideDefinitions));
                if (activeDocument.IsDisposed || generation != activeDocument.PeakSearchGeneration
                    || this.RetryIfPeakSearchInputsChanged(activeDocument, selectedSet, setForRun, sourceDefinitions, nuclideDefinitions))
                {
                    searched = false;
                    return;
                }
                // График читает текущий цвет линии. Поиск работал с копиями,
                // а опубликованные подписи снова ссылаются на записи библиотеки.
                var originals = nuclideDefinitions.Select((definition, index) => new { definition, index })
                    .ToDictionary(item => item.definition, item => sourceDefinitions[item.index]);
                foreach (Peak peak in peaks)
                {
                    if (peak.Nuclide != null)
                    {
                        peak.SetNuclideCandidates(peak.NuclideCandidates
                            .Select(definition => originals.TryGetValue(definition, out var original) ? original : definition).ToList());
                    }
                }
                activeResultData.DetectedPeaks = new List<Peak>(peaks);
                activeResultData.PeakSearchCompleted = true;
                // Refresh only if the user is still on the same document: RefreshTable()
                // reads the CURRENT ActiveResultData and used to show peaks of a foreign
                // spectrum after switching documents mid-detection.
                if (this.mainForm.ActiveDocument == activeDocument && activeDocument.ActiveResultData == activeResultData)
                {
                    this.ShowDetectionFailure(null);
                    RefreshTable();
                    activeDocument.RefreshPeakOverlay();
                }
            }
            catch (Exception ex)
            {
                if (activeDocument.IsDisposed || generation != activeDocument.PeakSearchGeneration
                    || (nuclideDefinitions != null
                        && this.RetryIfPeakSearchInputsChanged(activeDocument, selectedSet, setForRun, sourceDefinitions, nuclideDefinitions)))
                {
                    searched = false;
                    return;
                }
                // ⛔ У ОТКАЗА ПОЯВИЛСЯ ЧИТАТЕЛЬ (`A4`). Прежде здесь стоял один
                // `Trace.WriteLine`, и читать его было НЕКОМУ: в `App.config`
                // нет раздела `system.diagnostics`, во всём дереве нет ни одного
                // `Trace.Listeners`, и строка уходит в `OutputDebugString` —
                // видимый только под отладчиком. Хуже молчания было другое:
                // таблица и `DetectedPeaks` обновляются ТОЛЬКО по успеху, то
                // есть на новом спектре оставались пики СТАРОГО, и отличить это
                // от «так и есть» человек не мог ничем.
                //
                // Сделано как в соседнем пути разбора (`FsaAnalysisSession.FailureText`):
                // отказ становится СТРОКОЙ НА ЭКРАНЕ. Trace оставлен вторым, для
                // отладчика, и несёт теперь исключение целиком, а не одну строку
                // сообщения — по `ex.Message` от `NullReferenceException` не
                // найти ничего.
                System.Diagnostics.Trace.WriteLine("Peak detection failed: " + ex);

                // ⛔ ЧУЖИЕ ПИКИ СО СТОЛА. Пустой список, а НЕ null: два
                // потребителя в `EnergySpectrumView` (строки 725 и 3722) читают
                // `DetectedPeaks` без проверки на null — `foreach` по нему и
                // `new List<Peak>(...)` от него, — и null уронил бы отрисовку
                // спектра там, куда отказ поиска вообще не должен доставать.
                if (activeResultData != null)
                {
                    activeResultData.DetectedPeaks = new List<Peak>();
                    activeResultData.PeakSearchFailure = ex.Message;
                }
                // Тот же сторож, что и на успешном пути: пока считали, человек
                // мог уйти на другой документ. Чужую таблицу чистить нечего, и
                // сообщение о чужой беде ему тоже не нужно — пики сорвавшегося
                // спектра сняты выше, и вернувшись, он увидит пустую таблицу.
                if (this.mainForm.ActiveDocument == activeDocument && activeDocument.ActiveResultData == activeResultData)
                {
                    // Строки снимаются напрямую, а не через RefreshTable():
                    // исключение, брошенное ИЗ catch в методе `async void`,
                    // некому поймать — оно валит процесс. Чистка списка строк
                    // ничего не читает и бросить не может.
                    this.ClearRows();
                    activeDocument.EnergySpectrumView.Invalidate();
                    this.ShowDetectionFailure(ex);
                    // (`AMBER313`) Пиков нет, совет молчит. Прямым вызовом: здесь нельзя ничего,
                    // что может бросить (см. выше про `async void`).
                    this.ShowSetHint(null);
                }
            }
            finally
            {
                isProcessing = false;
                // (П261) конец поиска этого спектра — парой к началу выше
                if (activeResultData != null)
                {
                    FullSpectrumAnalysis.FsaAnalysisSession.PeakSearchFinished(activeResultData, searched);
                }
                if (refreshPending)
                {
                    refreshPending = false;
                    // Повтор отмечает активный спектр ДО своего первого await, и только потом
                    // снимаются отметки очереди: спектр, ищущийся повтором, не теряет отметку
                    // ни на миг; ушедший с экрана снимается без поиска (`false`).
                    List<ResultData> queued = new List<ResultData>(this.queuedSearches);
                    this.queuedSearches.Clear();
                    // ⛔ (П271, 14.10.2026) Спектр, который повтор ищет, снимается с `true`.
                    // Повтор кончается и без await — нет калибровки ПШПВ, бросок до поиска, —
                    // и тогда ПОСЛЕДНЕЙ отметкой спектра оказывалась эта, из очереди. С `false`
                    // сеанс выбрасывал отложенный счёт молча (`PeakSearchEnded`), `Completed`
                    // не приходил, и окно результата стояло на «FSA: computing…» (П270).
                    // Повтор берёт активный спектр синхронно, до первого await, — тот же, что здесь.
                    DocEnergySpectrum current = this.mainForm.ActiveDocument;
                    ResultData repeated = current?.EnergySpectrumView.PeakMode == PeakMode.Visible ? current.ActiveResultData : null;
                    UpdatePeakDetectionResult();
                    foreach (ResultData spectrum in queued)
                    {
                        FullSpectrumAnalysis.FsaAnalysisSession.PeakSearchFinished(spectrum, ReferenceEquals(spectrum, repeated));
                    }
                }
            }
        }

        private bool RetryIfPeakSearchInputsChanged(DocEnergySpectrum document, NuclideSet selectedSet,
            NuclideSet setForRun, NuclideDefinition[] sourceDefinitions, List<NuclideDefinition> snapshots)
        {
            bool changed = !ReferenceEquals(document.SelectedNuclideSet, selectedSet)
                || selectedSet?.Id != setForRun?.Id || selectedSet?.HideUnknownPeaks != setForRun?.HideUnknownPeaks
                || !this.nuclideManager.NuclideDefinitions.SequenceEqual(sourceDefinitions)
                || sourceDefinitions.Where((definition, index) => !definition.HasSamePeakSearchInput(snapshots[index], setForRun?.Id)).Any();
            if (changed && ReferenceEquals(this.mainForm.ActiveDocument, document))
            {
                this.UpdatePeakDetectionResult();
            }
            return changed;
        }

        /// <summary>(П261) Спектры, чей поиск встал в очередь за идущим (отмечены начатыми).</summary>
        readonly List<ResultData> queuedSearches = new List<ResultData>();

        /// <summary>
        /// Отказ поиска пиков — НА ЭКРАН (`A4`).
        ///
        /// Единственное место, где заводится и гасится эта надпись: у отказа
        /// обязан быть один читатель, а не два расходящихся. Зовётся с
        /// <c>null</c> всюду, где исход известен и он не отказ, — по успеху и на
        /// досрочных выходах (нет документа, нет калибровки ПШПВ), — иначе
        /// сообщение о прошлой беде пережило бы переход на другой спектр.
        ///
        /// ⚠ Окна здесь быть не может, и это не вкус: <see cref="UpdatePeakDetectionResult"/>
        /// зовут при каждой смене документа и спектра и КАЖДЫЕ ДВЕ СЕКУНДЫ по
        /// таймеру записи (<c>MainForm</c>). Модальное окно на этом пути
        /// означало бы поток окон, который нечем остановить. Соседний путь
        /// разбора (<c>FsaAnalysisSession</c>) при том же отказе тоже пишет строку, а не
        /// поднимает окно.
        ///
        /// Подсказка несёт разбор — тип исключения и его сообщение: надпись
        /// говорит ЧТО случилось, подсказка — почему, и человеку не нужен для
        /// этого отладчик.
        /// </summary>
        void ShowDetectionFailure(Exception ex)
        {
            if (ex == null)
            {
                // ⛔ БЕЗ ПРОВЕРКИ «а видна ли она сейчас», и это измерено, а не
                // из осторожности: `Control.Visible` НА ЧТЕНИЕ отвечает за всю
                // цепочку родителей, и у панели, которую человек свернул или
                // накрыл соседней вкладкой, он false при взведённом собственном
                // признаке. Проба `A2A4Probe` на плече A4-3 поймала ровно это:
                // сообщение о прошлом отказе пережило успешный пересчёт.
                this.labelDetectionFailed.Visible = false;
                return;
            }

            this.labelDetectionFailed.Text = Resources.PeakDetectionFailed;
            this.labelDetectionFailed.Visible = true;
            if (this.detectionToolTip == null)
            {
                this.detectionToolTip = new ToolTip();
            }
            this.detectionToolTip.SetToolTip(this.labelDetectionFailed,
                                             AppUi.WrapTip(ex.GetType().Name + ": " + ex.Message));
        }

        /// <summary>
        /// Подсказка с разбором отказа. Заводится кодом по первой нужде, а не
        /// конструктором формы (`W21` — про то, чем это кончается).
        /// </summary>
        ToolTip detectionToolTip;

        public void RefreshTable()
        {
            this.FillTable();
            // (`AMBER313`) Сразу по итогу поиска: таблица и подсказка смотрят на одни пики.
            this.UpdateSetHint();
        }

        void FillTable()
        {
            DocEnergySpectrum activeDocument = this.mainForm.ActiveDocument;
            if (activeDocument == null || activeDocument.ActiveResultData == null)
            {
                this.ClearRows();
                return;
            }
            ResultData activeResultData = activeDocument.ActiveResultData;
            if (activeResultData.DetectedPeaks == null)
            {
                this.ClearRows();
                return;
            }
            List<Peak> peaks = new List<Peak>(activeResultData.DetectedPeaks);
            if (peaks != null)
            {
                // if peaks exist, update table
                EnergyCalibration energyCalibration = activeDocument.ActiveResultData.EnergySpectrum.EnergyCalibration;
                if (energyCalibration == null)
                {
                    this.ClearRows();
                    return;
                }

                this.ClearRows();
                this.tableSource = activeResultData;
                foreach (Peak peak in peaks)
                {
                    Row row = new Row();
                    string text = Resources.UnknownNuclide;
                    string text2 = "";
                    int names = 1;
                    if (peak.Nuclide != null)
                    {
                        // (`S64`) Имена ВСЕХ кандидатов, победитель первым.
                        // Промах ниже считается по ПОБЕДИТЕЛЮ — он и есть та
                        // линия, которой пик подписан; у соперника свой промах,
                        // и складывать их в одну колонку нечего.
                        // (`AMBER26`) В списке имена — С НОВОЙ СТРОКИ, не через
                        // « / »: графа «Nuclide» узкая (100 px в поставке), и
                        // второе-третье имя за разделителем обрезалось
                        // многоточием молча.
                        names = peak.NuclideCandidates.Count;
                        text = PeakDetector.PeakLabel(peak, PeakListCandidateSeparator);
                        if (peak.Nuclide.Energy > 0.0)
                        {
                            double num = peak.Energy - peak.Nuclide.Energy;
                            double num2 = (peak.Energy - peak.Nuclide.Energy) / peak.Nuclide.Energy * 100.0;
                            text2 = num.ToString("f2", CultureInfo.InvariantCulture) + " (" + num2.ToString("f2", CultureInfo.InvariantCulture) + "%)";
                        }
                    }
                    int snr = (int)peak.SNR;
                    row.Cells.Add(new Cell(text));
                    row.Cells.Add(new Cell(peak.Energy.ToString("f2", CultureInfo.InvariantCulture), Math.Round(peak.Energy, 2)));
                    row.Cells.Add(new Cell(text2));
                    row.Cells.Add(new Cell(peak.Channel.ToString(CultureInfo.InvariantCulture), peak.Channel));
                    row.Cells.Add(new Cell(snr.ToString(CultureInfo.InvariantCulture), snr));

                    double resolution = 100.0 * peak.FwhmKev(energyCalibration)
                        / energyCalibration.ChannelToEnergy(peak.Centroid);

                    // (`AMBER241`(16), 20.10.2026) Третье число — НЕ погрешность ширины, а модуль
                    // разности найденной FWHM и FWHM калибровки в каналах (`PeakFinder`,
                    // `fwhm_delta = |fwhm − fwhm0|`). Прежде перед ним стоял «±», и человек читал
                    // «12, 7.1% ±2.3» как ширину с погрешностью; теперь знак разности — «Δ».
                    row.Cells.Add(new Cell(peak.FWHM.ToString("f0", CultureInfo.InvariantCulture) + ", " + resolution.ToString("f1", CultureInfo.InvariantCulture) + "% Δ" + peak.FWHM_DELTA.ToString("f1", CultureInfo.InvariantCulture)));
                    // (`A255`) Строка несёт свой пик: по нему график рисует
                    // выделение, а не по разбору текста ячеек.
                    row.Tag = peak;
                    if (names > 1)
                    {
                        // (`AMBER26`) Строка с N именами — высотой базовая × N
                        // (постановка Amber 14.09.2026: «высоту одной строки
                        // хN»), строки с одним именем — прежней. По верху, а
                        // не по центру: числа пика (энергия, промах, канал,
                        // SNR, ПШПВ) встают вровень с именем ПОБЕДИТЕЛЯ, по
                        // которому они и считаны, а не между соперниками.
                        row.Height = this.tableModel1.RowHeight * names;
                        row.Alignment = RowAlignment.Top;
                    }
                    this.tableModel1.Rows.Add(row);
                }
            }

        }

        public void RefreshNuclideSets()
        {
            // Выбор запоминается ДО очистки списка: Items.Clear() сбрасывает
            // SelectedIndex в -1 и поднимает SelectedIndexChanged. Список
            // обновляют по закрытии редактора наборов, и набор для поиска молча
            // слетал на «все нуклиды» после каждого захода туда.
            NuclideSet wanted = this.selectedNuclideSet;

            // Перестройка списка — не выбор человека, и обработчик её больше не
            // видит вовсе. Одного восстановления в конце теперь мало: тот же
            // обработчик пишет выбор в активный ДОКУМЕНТ, и стёртую там память
            // никакая строка ниже не вернула бы (R9).
            this.updatingNuclideSets = true;
            try
            {
                this.FillNuclideSets(wanted);
            }
            finally
            {
                this.updatingNuclideSets = false;
            }

            // Удалённый набор обязан забыть и ДОКУМЕНТ. Иначе он держит ссылку
            // на то, чего больше нет, до ближайшего обновления панели — а
            // список к этому времени уже показывает «все нуклиды».
            DocEnergySpectrum activeDocument = this.mainForm.ActiveDocument;
            if (activeDocument != null)
            {
                activeDocument.SelectedNuclideSet = this.selectedNuclideSet;
            }
        }

        /// <summary>
        /// Поставить в список набор ЭТОГО документа и сделать его текущим.
        /// Зовётся из <see cref="ShowPeakDetectionResult"/>, то есть на каждой
        /// смене активного документа и на каждом обновлении панели по таймеру,
        /// — поэтому молчит: подстановка выбора кодом не считается выбором
        /// человека и не запускает ни поиска пиков, ни перерисовки.
        ///
        /// Набор могли удалить, пока документ лежал в фоне. Тогда выбор честно
        /// возвращается к «всем нуклидам» — и в самом документе тоже, а не
        /// только в списке.
        /// </summary>
        void ShowNuclideSetOf(DocEnergySpectrum document)
        {
            if (document == null)
            {
                return;
            }

            // Выбор документа снимается ПЕРВЫМ: перестройка списка ниже
            // приводит документ в согласие со списком, то есть кладёт в это
            // поле выбор ПРЕДЫДУЩЕГО документа. Восстанавливать надо снятое, а
            // не то, что осталось после неё.
            NuclideSet wanted = document.SelectedNuclideSet;

            // Список мог отстать от самих наборов: правят их в соседнем окне, а
            // перечитывается он по его закрытии. Строка «все нуклиды» делает
            // список на единицу длиннее — расхождение видно по счёту.
            if (this.NuclideSetListIsStale())
            {
                this.RefreshNuclideSets();
            }

            int index = wanted == null ? -1 : this.nuclideManager.NuclideSets.IndexOf(wanted);
            document.SelectedNuclideSet = index >= 0 ? wanted : null;

            this.updatingNuclideSets = true;
            try
            {
                this.comboBoxNuclSet.SelectedIndex = index >= 0 ? index + 1 : 0;
            }
            finally
            {
                this.updatingNuclideSets = false;
            }

            // Текущий набор — набор активного документа: по нему ищет пики
            // панель и рисует линии интенсивностей график.
            this.selectedNuclideSet = document.SelectedNuclideSet;
        }

        /// <summary>
        /// (`AMBER313`, `AMBER310`) Список отстал от наборов: другое число строк либо другие
        /// имена. Одного счёта мало: сброс библиотеки или правка могут оставить число наборов
        /// прежним, и подсказка выбрала бы по номеру строку с чужим именем.
        /// </summary>
        bool NuclideSetListIsStale()
        {
            List<NuclideSet> sets = this.nuclideManager.NuclideSets;
            if (this.comboBoxNuclSet.Items.Count != sets.Count + 1)
            {
                return true;
            }

            for (int i = 0; i < sets.Count; i++)
            {
                if (!string.Equals(this.comboBoxNuclSet.Items[i + 1] as string, sets[i].Name, StringComparison.Ordinal))
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// Собственно перестройка списка. Вынесена отдельным методом, чтобы
        /// флаг «список меняет код» снимался ровно на выходе, каким бы он ни
        /// был, — и чтобы у <c>try</c> было одно тело, а не половина метода.
        /// </summary>
        void FillNuclideSets(NuclideSet wanted)
        {
            this.comboBoxNuclSet.Items.Clear();
            // Строка берётся из ресурсов: русский перевод для неё лежал в
            // `DCPeakDetectionView.ru.resx` с 2024 года, но читателя у него не
            // было — поле ниже объявлялось и НИКОГДА не присваивалось, и в
            // русском окне всегда стояло английское «--- All Nuclides ---»
            // (W18, 12.08.2026). Ключ переехал в `Properties/Resources`, где
            // лежат все строки, нужные коду.
            string allNuclidesText = Properties.Resources.NuclideSetAllNuclides;
            if (string.IsNullOrEmpty(allNuclidesText))
            {
                allNuclidesText = "--- All Nuclides ---";
            }

            this.comboBoxNuclSet.Items.Add(allNuclidesText);
            foreach (NuclideSet set in this.nuclideManager.NuclideSets)
            {
                this.comboBoxNuclSet.Items.Add(set.Name);
            }

            // Набор мог быть удалён в редакторе — тогда IndexOf даёт -1, и
            // выбор честно возвращается к «всем нуклидам», а не остаётся
            // указывать на то, чего больше нет.
            int index = wanted == null ? -1 : this.nuclideManager.NuclideSets.IndexOf(wanted);
            this.comboBoxNuclSet.SelectedIndex = index >= 0 ? index + 1 : 0;
            // Обработчик выбора сюда не доходит (список меняет код), поэтому
            // поле выставляется руками — и заодно чистится, если набор удалили.
            this.selectedNuclideSet = index >= 0 ? wanted : null;
        }

        // Token: 0x06000440 RID: 1088 RVA: 0x00014468 File Offset: 0x00012668
        void numericUpDown1_ValueChanged(object sender, EventArgs e)
        {
            if (this.FormLoading == false)
            {
                DocEnergySpectrum activeDocument = this.mainForm.ActiveDocument;
                ResultData activeResultData = activeDocument.ActiveResultData;
                FWHMPeakDetectionMethodConfig fwhmPeakDetectionMethodConfig = (FWHMPeakDetectionMethodConfig)activeResultData.PeakDetectionMethodConfig;
                fwhmPeakDetectionMethodConfig.Min_SNR = (double)((int)this.numericUpDown1.Value);
                this.UpdatePeakDetectionResult();
            }
        }

        // Token: 0x06000442 RID: 1090 RVA: 0x000145BC File Offset: 0x000127BC
        void numericUpDown3_ValueChanged(object sender, EventArgs e)
        {
            if (this.FormLoading == false)
            {
                DocEnergySpectrum activeDocument = this.mainForm.ActiveDocument;
                ResultData activeResultData = activeDocument.ActiveResultData;
                FWHMPeakDetectionMethodConfig fwhmPeakDetectionMethodConfig = (FWHMPeakDetectionMethodConfig)activeResultData.PeakDetectionMethodConfig;
                fwhmPeakDetectionMethodConfig.Tolerance = (double)this.numericUpDown3.Value;
                this.UpdatePeakDetectionResult();
            }
        }

        // (`A145`, этап 3) Две галки полноспектрального разложения — «состав
        // из баз» и «равновесие» — с этой панели сняты: вместе с пятью новыми
        // флажками модели они живут в окне отчёта `FSAReportView`, а запись в
        // общую настройку приложения — там же (`AMBER212`).

        /// <summary>
        /// «Добавить в калибровку». (`AMBER276`, 29.10.2026) Amber, консоль, дословно:
        /// «обрати внимание на форму поиска пиков. В нем есть табличка с найденными
        /// пиками. При клике правой кнопкой мышки появляется контекстное меню «Добавить
        /// выбранный пик в калибровку».» Пункт — второй вход единой калибровки: выбранный
        /// пик (строка несёт его в <c>Tag</c>, `A255`) идёт в ту же таблицу и с той же
        /// подгонкой центра и FWHM, что щелчок по спектру
        /// (<c>MainForm.AddDetectedPeakToCalibration</c>). Энергия — прежней арифметикой:
        /// точная энергия подписавшей пик линии, для пика без подписи — энергия пика.
        /// </summary>
        void ToolStripMenuItem1_Click(object sender, EventArgs e)
        {
            foreach (Row row in this.table1.SelectedItems)
            {
                Peak peak = row.Tag as Peak;
                int channel = peak?.Channel ?? 0;
                try
                {
                    if (peak != null && channel >= 0 && this.mainForm.ActiveDocument.ActiveResultData.EnergySpectrum.Spectrum.Length > channel)
                    {
                        double energy = peak.Nuclide?.Energy > 0.0 ? peak.Nuclide.Energy : peak.Energy;
                        if (double.IsNaN(energy) || double.IsInfinity(energy) || Math.Abs(energy) > (double)decimal.MaxValue)
                        {
                            throw new FormatException(Resources.ERRInvalidChannelOrEnergyValues);
                        }
                        this.mainForm.AddDetectedPeakToCalibration(peak, energy);
                    } else
                    {
                        throw new Exception(Resources.ERRCalibrationChannelExceed);
                    }
                    
                } catch (Exception ex)
                {
                    AppUi.Report(String.Format(Resources.ERRAddCalibrationPoints, channel.ToString(CultureInfo.InvariantCulture), ex.Message),
                        Resources.ErrorExclamation, MessageBoxIcon.Error);
                }
            }
        }

        void ToolStripMenuItem2_Click(object sender, EventArgs e)
        {
            Row[] selected = this.table1.SelectedItems;
            if (selected.Length > 0 && selected[0].Cells.Count > 1
                && decimal.TryParse(selected[0].Cells[1].Text, NumberStyles.Number, CultureInfo.InvariantCulture, out decimal energy))
            {
                this.mainForm.CallNucBaseSearch(energy);
            }
        }

        void ToolStripMenuItem1_Opening(object sender, System.ComponentModel.CancelEventArgs e)
        {
            if (this.table1.SelectedItems.Length == 0)
            {
                this.toolStripMenuItem1.Enabled = false;
                this.toolStripMenuItem2.Enabled = false;
            } else
            {
                this.toolStripMenuItem1.Enabled = true;
                this.toolStripMenuItem2.Enabled = true;
            }
        }


        // Token: 0x06000443 RID: 1091 RVA: 0x00014614 File Offset: 0x00012814
        void button1_Click(object sender, EventArgs e)
        {
            this.mainForm.ShowNuclideDefinitionForm();
        }

        private void comboBoxNuclSet_SelectedIndexChanged(object sender, EventArgs e)
        {
            // Список перестраивает или подставляет КОД — при перечитывании
            // наборов и при переходе на другой документ. Выбором человека это
            // не является: ни пересчёта, ни записи в документ за собой не
            // тянет, а поля выставит тот, кто эту подстановку затеял.
            if (this.updatingNuclideSets)
            {
                return;
            }

            if (this.comboBoxNuclSet.SelectedIndex > 0)
            {
                this.selectedNuclideSet = this.nuclideManager.NuclideSets[this.comboBoxNuclSet.SelectedIndex - 1];
            }
            else
            {
                this.selectedNuclideSet = null;
            }

            // Выбор принадлежит ДОКУМЕНТУ и запоминается за ним: вернувшись к
            // этому спектру, человек застанет свой набор, а не тот, что выбран
            // для соседнего (R9).
            DocEnergySpectrum activeDocument = this.mainForm.ActiveDocument;
            if (activeDocument != null)
            {
                activeDocument.SelectedNuclideSet = this.selectedNuclideSet;
            }

            // (`AMBER313`) Сет выбран — совет больше не нужен. Выбор «всех нуклидов» подсказку
            // здесь не зовёт: на руках пики прежнего сета, и судить надо по новому поиску.
            if (this.selectedNuclideSet != null)
            {
                this.ShowSetHint(null);
            }

            this.UpdatePeakDetectionResult();

            // От выбора зависит не только таблица пиков, но и картинка: линии
            // интенсивностей рисуются по выбранному набору. Поиск пиков идёт в
            // фоне и перерисует график когда-нибудь потом (а при пустом
            // документе не перерисует вовсе), линиям же ждать нечего.
            if (activeDocument != null)
            {
                activeDocument.EnergySpectrumView.Invalidate();
            }
        }

        // ------------------------------------------------------------------
        // ⛔ (`AMBER313`, 05.11.2026) Подсказка сета. Amber вопросником, дословно: «Подсказка в
        // поиске пиков, где ComboBox -- All Nuclides -- Появляется сразу по итогу решения - нужен
        // этот сет. Текст: "Мне кажется, тебе подойдет ....... сет"», затем: «Нажатием выбирает
        // сет (Рекомендую) и должна быть сбоку кнопка - закрыть.»
        // ------------------------------------------------------------------

        /// <summary>
        /// Показать совет или погасить его. Молчит: выбран сет, нет документа, нет пиков,
        /// подсказку закрыли для этого документа, различие неуверенное
        /// (<see cref="NuclideSetAdvisor"/>). Разбора и конфига не меняет.
        /// </summary>
        void UpdateSetHint()
        {
            NuclideSetSuggestion suggestion = null;
            DocEnergySpectrum document = this.mainForm.ActiveDocument;
            ResultData data = document != null ? document.ActiveResultData : null;
            object closed;
            if (document?.EnergySpectrumView.PeakMode == PeakMode.Visible
                && data != null && data.DetectedPeaks != null && data.EnergySpectrum != null)
            {
                NuclideSetHintTracker tracker = this.setHintTrackers.GetOrCreateValue(document);
                if (this.selectedNuclideSet == null && !this.setHintClosedFor.TryGetValue(document, out closed))
                {
                    bool recording = data.ResultDataStatus != null && data.ResultDataStatus.Recording;
                    suggestion = tracker.Step(data.DetectedPeaks, data.EnergySpectrum.EnergyCalibration,
                                              this.nuclideManager.NuclideSets, this.nuclideManager.NuclideDefinitions,
                                              recording);
                }
                else
                {
                    tracker.Reset();
                }
            }

            this.ShowSetHint(suggestion);
        }

        /// <summary>
        /// (`AMBER313`, критик `critWave2`) MainForm при закрытии последнего документа только гасит панель и
        /// `ShowPeakDetectionResult` не зовёт: серая подсказка и подписка на сеанс закрытого документа
        /// снимаются здесь. Панель включили — подсказка считается заново.
        /// </summary>
        protected override void OnEnabledChanged(EventArgs e)
        {
            base.OnEnabledChanged(e);
            if (this.Enabled)
            {
                this.UpdateSetHint();
            }
            else
            {
                this.WatchFsaOf(null);
                this.ClearRows();
                this.ShowDetectionFailure(null);
                this.ShowSetHint(null);
            }
        }

        void ShowSetHint(NuclideSetSuggestion suggestion)
        {
            this.setHintSet = suggestion != null ? suggestion.Set : null;
            if (suggestion != null)
            {
                string text = string.Format(CultureInfo.InvariantCulture, Resources.PeakSetHintText, suggestion.Set.Name);
                if (this.setHintLink.Text != text)
                {
                    this.setHintLink.Text = text;
                    this.setHintLink.LinkArea = new System.Windows.Forms.LinkArea(0, text.Length);
                    if (this.setHintToolTip == null)
                    {
                        this.setHintToolTip = new ToolTip();
                        this.setHintToolTip.SetToolTip(this.setHintClose, AppUi.WrapTip(Resources.PeakSetHintCloseTip));
                    }
                    this.setHintToolTip.SetToolTip(this.setHintLink, AppUi.WrapTip(text + ". " + Resources.PeakSetHintTip));
                }
            }

            // Без проверки «а видна ли»: `Visible` на чтение отвечает за всю цепочку родителей
            // (см. `ShowDetectionFailure`).
            this.setHintPanel.Visible = suggestion != null;
        }

        /// <summary>
        /// Нажатие выбирает сет ТЕМ ЖЕ ПУТЁМ, что рука: смена строки списка поднимает
        /// <see cref="comboBoxNuclSet_SelectedIndexChanged"/>, а он запоминает выбор за документом
        /// и запускает поиск и разбор заново.
        /// </summary>
        void setHintLink_LinkClicked(object sender, LinkLabelLinkClickedEventArgs e)
        {
            NuclideSet set = this.setHintSet;
            if (set == null)
            {
                return;
            }

            if (this.NuclideSetListIsStale())
            {
                this.RefreshNuclideSets();
            }

            int index = this.nuclideManager.NuclideSets.IndexOf(set);
            if (index < 0)
            {
                this.ShowSetHint(null);
                return;
            }

            this.comboBoxNuclSet.SelectedIndex = index + 1;
        }

        void setHintClose_Click(object sender, EventArgs e)
        {
            DocEnergySpectrum document = this.mainForm.ActiveDocument;
            object closed;
            if (document != null && !this.setHintClosedFor.TryGetValue(document, out closed))
            {
                this.setHintClosedFor.Add(document, this);
            }

            this.ShowSetHint(null);
        }

        /// <summary>
        /// (`AMBER313`) Подсказка и по итогу FSA. Amber 05.11.2026 вопросником, дословно: «Ещё и по
        /// итогу FSA (Рекомендую)». Функция и пики те же: на панели подписка только на сеанс активного
        /// документа; сам разбор ничего не ждёт и ничего не получает.
        /// </summary>
        void WatchFsaOf(DocEnergySpectrum document)
        {
            FullSpectrumAnalysis.FsaAnalysisSession session = document != null ? document.FsaSession : null;
            if (ReferenceEquals(session, this.setHintSession))
            {
                return;
            }

            if (this.setHintSession != null)
            {
                this.setHintSession.Completed -= this.SetHintFsaCompleted;
            }

            this.setHintSession = session;
            if (session != null)
            {
                session.Completed += this.SetHintFsaCompleted;
            }
        }

        /// <summary>Приходит с фонового потока: на поток окон, ничего здесь не читая.</summary>
        void SetHintFsaCompleted(object sender, EventArgs e)
        {
            if (this.IsDisposed || !this.IsHandleCreated)
            {
                return;
            }

            try
            {
                this.BeginInvoke((MethodInvoker)delegate
                {
                    if (!this.IsDisposed && ReferenceEquals(sender, this.setHintSession))
                    {
                        this.UpdateSetHint();
                    }
                });
            }
            catch (InvalidOperationException)
            {
                // Окно закрылось между проверкой и вызовом: подсказка никому не нужна.
            }
        }

        /// <summary>Сеанс FSA, на итог которого подписана подсказка.</summary>
        FullSpectrumAnalysis.FsaAnalysisSession setHintSession;

        /// <summary>Сет, предложенный сейчас; null — подсказка погашена.</summary>
        NuclideSet setHintSet;

        /// <summary>Память подсказки на документ: удержание и подтверждение при записи, слабые ссылки.</summary>
        readonly System.Runtime.CompilerServices.ConditionalWeakTable<DocEnergySpectrum, NuclideSetHintTracker> setHintTrackers =
            new System.Runtime.CompilerServices.ConditionalWeakTable<DocEnergySpectrum, NuclideSetHintTracker>();

        /// <summary>Заводится по первой нужде, как <see cref="detectionToolTip"/>.</summary>
        ToolTip setHintToolTip;

        /// <summary>
        /// Документы, для которых подсказку закрыли. Слабые ссылки: закрытый документ не
        /// удерживается в памяти, а в файл и в конфиг этот выбор не идёт.
        /// </summary>
        readonly System.Runtime.CompilerServices.ConditionalWeakTable<DocEnergySpectrum, object> setHintClosedFor =
            new System.Runtime.CompilerServices.ConditionalWeakTable<DocEnergySpectrum, object>();

        // ------------------------------------------------------------------
        // (`A255`) Выделение выбранного пика на графике
        // ------------------------------------------------------------------

        /// <summary>
        /// Документ, графику которого отдано выделение; null — выделения нет.
        /// Хранится отдельно от <c>mainForm.ActiveDocument</c>: снимать
        /// выделение надо у ТОГО документа, которому оно было отдано, а
        /// активным к этому времени может быть уже другой.
        /// </summary>
        DocEnergySpectrum highlightedDocument;

        /// <summary>
        /// Таблицу сейчас перестраивает код — событие выбора в этот момент не
        /// значит выбора человека (по образцу `FSAReportView.suspendSelection`).
        /// </summary>
        bool suspendSelection;

        void Table1_SelectionChanged(object sender, XPTable.Events.SelectionEventArgs e)
        {
            if (this.suspendSelection)
            {
                return;
            }
            this.PushHighlight();
        }

        /// <summary>
        /// Сказать графику активного документа, какие пики выбраны. ⛔ Ничего,
        /// кроме краски, это не меняет: ни поиска, ни таблицы, ни чисел.
        /// Строки выбрано несколько — уходят все; строк без пика (нет `Tag`)
        /// или выбора вовсе — выделение снимается.
        /// </summary>
        void PushHighlight()
        {
            DocEnergySpectrum activeDocument = this.mainForm.ActiveDocument;
            if (!ReferenceEquals(activeDocument, this.highlightedDocument))
            {
                this.ClearHighlight();
            }
            if (activeDocument == null || activeDocument.IsDisposed || activeDocument.EnergySpectrumView == null)
            {
                return;
            }

            List<Peak> picked = null;
            foreach (Row row in this.table1.SelectedItems)
            {
                Peak peak = row.Tag as Peak;
                if (peak != null)
                {
                    if (picked == null)
                    {
                        picked = new List<Peak>();
                    }
                    picked.Add(peak);
                }
            }

            activeDocument.EnergySpectrumView.HighlightedPeaks = picked;
            this.highlightedDocument = picked != null ? activeDocument : null;
        }

        /// <summary>Снять выделение у документа, которому оно было отдано.</summary>
        void ClearHighlight()
        {
            DocEnergySpectrum document = this.highlightedDocument;
            this.highlightedDocument = null;
            if (document != null && !document.IsDisposed && document.EnergySpectrumView != null)
            {
                document.EnergySpectrumView.HighlightedPeaks = null;
            }
        }

        /// <summary>
        /// Очистить таблицу — вместе с выбором и выделением на графике. Пики
        /// перечитываются заново (смена документа, повторный поиск, отказ), и
        /// прежний выбор указывал бы на строки, которых больше нет.
        /// `Rows.Clear()` сам выбор не снимает — снимается явно.
        /// </summary>
        void ClearRows()
        {
            this.tableSource = null;
            this.suspendSelection = true;
            try
            {
                this.tableModel1.Selections.Clear();
                this.tableModel1.Rows.Clear();
            }
            finally
            {
                this.suspendSelection = false;
            }
            this.ClearHighlight();
        }

        /// <summary>Документ, на графике которого сейчас выделены пики; null — нет (пробы).</summary>
        public DocEnergySpectrum HighlightedDocument
        {
            get { return this.highlightedDocument; }
        }

        /// <summary>
        /// Выбрать строки таблицы по номерам — ТЕМ ЖЕ путём, каким их выбирает
        /// мышь, через <c>Selections</c> (пробы). Пусто — снять выбор.
        /// false — хотя бы одного номера в таблице нет; выбор тогда не трогается.
        /// </summary>
        public bool SelectPeakRows(params int[] rows)
        {
            if (rows == null || rows.Length == 0)
            {
                this.tableModel1.Selections.Clear();
                return true;
            }
            foreach (int row in rows)
            {
                if (row < 0 || row >= this.tableModel1.Rows.Count)
                {
                    return false;
                }
            }
            this.tableModel1.Selections.SelectCell(rows[0], 0);
            for (int i = 1; i < rows.Length; i++)
            {
                this.tableModel1.Selections.AddCell(rows[i], 0);
            }
            return true;
        }

        // Token: 0x040001B3 RID: 435
        MainForm mainForm;

        // Token: 0x040001B4 RID: 436
        DocumentManager documentManager = DocumentManager.GetInstance();

        NuclideDefinitionManager nuclideManager = NuclideDefinitionManager.GetInstance();

        bool FormLoading = false;

        /// <summary>
        /// Набор для поиска пиков — АКТИВНОГО документа. Своего поля у панели
        /// больше нет: тот же выбор решает, чьи линии интенсивностей рисовать
        /// на графике, а график до панели не дотягивается. Второе поле рядом
        /// рано или поздно разошлось бы с этим, поэтому оно одно —
        /// <see cref="NuclideDefinitionManager.ActiveSet"/>.
        ///
        /// Хранится выбор при этом у документа
        /// (<see cref="DocEnergySpectrum.SelectedNuclideSet"/>), а здесь стоит
        /// выбор того из них, который сейчас на экране: панель одна, документов
        /// много (R9). Держит их в согласии <see cref="ShowNuclideSetOf"/>.
        /// </summary>
        private NuclideSet selectedNuclideSet
        {
            get { return this.nuclideManager.ActiveSet; }
            set { this.nuclideManager.ActiveSet = value; }
        }

        /// <summary>
        /// Список наборов сейчас перестраивает или подставляет код — событие
        /// <c>SelectedIndexChanged</c> в этот момент не значит выбора человека.
        /// </summary>
        private bool updatingNuclideSets;

        private ResultData tableSource;
        private bool isProcessing = false;

        private bool refreshPending = false;
    }
}
