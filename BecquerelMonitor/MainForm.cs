using BecquerelMonitor.Properties;
using BecquerelMonitor.Utils;
using Microsoft.Win32.SafeHandles;
using System;
using System.Collections.Generic;
using System.Deployment.Application;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using System.Windows.Forms.VisualStyles;
using System.Xml;
using System.Xml.Serialization;
using WeifenLuo.WinFormsUI.Docking;
using WeifenLuo.WinFormsUI.ThemeVS2015;

namespace BecquerelMonitor
{
    // Token: 0x020000CF RID: 207
    public partial class MainForm : Form
    {

        public static SynchronizationContext originalContext;

        public MainForm()
        {
            this.InitializeComponent();
            this.InitializeAppLogMenuItem();
            this.InitializeWaterfallMenu();
            this.InitializeDockPanelTheme();
        }

        // Token: 0x170002D4 RID: 724
        // (get) Token: 0x06000A40 RID: 2624 RVA: 0x0003C540 File Offset: 0x0003A740
        // (set) Token: 0x06000A41 RID: 2625 RVA: 0x0003C548 File Offset: 0x0003A748
        public DocEnergySpectrum ActiveDocument
        {
            get
            {
                return this.activeDocument;
            }
            set
            {
                this.activeDocument = value;
            }
        }

        // Token: 0x170002D5 RID: 725
        // (get) Token: 0x06000A42 RID: 2626 RVA: 0x0003C554 File Offset: 0x0003A754
        public DCControlPanel ControlPanel
        {
            get
            {
                return this.dcControlPanel;
            }
        }

        // Token: 0x170002D6 RID: 726
        // (get) Token: 0x06000A43 RID: 2627 RVA: 0x0003C55C File Offset: 0x0003A75C
        // (set) Token: 0x06000A44 RID: 2628 RVA: 0x0003C564 File Offset: 0x0003A764
        public bool DoUpdatePulseView
        {
            get
            {
                return this.doUpdatePulseView;
            }
            set
            {
                this.doUpdatePulseView = value;
                this.dcPulseView.DoUpdatePulseView = value;
                if (this.activeDocument != null && this.activeDocument.PulseDetector != null)
                {
                    this.activeDocument.PulseDetector.DoUpdatePulseView = value;
                }
            }
        }

        // Token: 0x170002D7 RID: 727
        // (get) Token: 0x06000A45 RID: 2629 RVA: 0x0003C5B4 File Offset: 0x0003A7B4
        // (set) Token: 0x06000A46 RID: 2630 RVA: 0x0003C5BC File Offset: 0x0003A7BC
        public DCPulseView DCPulseView
        {
            get
            {
                return this.dcPulseView;
            }
            set
            {
                this.dcPulseView = value;
            }
        }

        // Token: 0x06000A47 RID: 2631 RVA: 0x0003C5C8 File Offset: 0x0003A7C8
        public MainForm(string[] args)
        {
            BecquerelMonitor.Package package = new BecquerelMonitor.Package();
            originalContext = SynchronizationContext.Current;
            // Parentheses matter: without them "&&" bound tighter than "||" and the config-copy
            // block also ran for standalone builds whenever exe\config was missing.
            if (!package.IsStandAlone && (!Directory.Exists(userDirectory) || !Directory.Exists(userDirectoryConfig)))
            {
                try
                {
                    string directoryName = Path.GetDirectoryName(Application.ExecutablePath);
                    Environment.CurrentDirectory = directoryName;
                    Directory.CreateDirectory(userDirectory);
                    Directory.CreateDirectory(userDirectory + "\\config");
                    foreach (string dirPath in Directory.GetDirectories(directoryName + "\\config", "*", SearchOption.AllDirectories))
                    {
                        Directory.CreateDirectory(dirPath.Replace(directoryName + "\\config", userDirectoryConfig));
                    }
                    foreach (string newPath in Directory.GetFiles(directoryName + "\\config", "*.*", SearchOption.AllDirectories))
                    {
                        File.Copy(newPath, newPath.Replace(directoryName + "\\config", userDirectoryConfig), true);
                    }

                }
                catch (Exception ex)
                {
                    // ⛔ НЕ бросок, и это разобрано, а не отложено (остаток `S100`).
                    //    Копирование поставочного `config` в пользовательский
                    //    каталог — разовый посев ПЕРВОГО запуска, и он не последний
                    //    рубеж: если конфигурации после него действительно нет,
                    //    отказывает уже `GlobalConfigManager.LoadConfigFile` (там
                    //    без окон стоит бросок), а `globalConfig == null` ниже
                    //    закрывает форму. Бросок же ИЗ КОНСТРУКТОРА оболочки
                    //    превратил бы неудачу с ОДНИМ занятым файлом в падение
                    //    приложения на старте — то есть сделал бы хуже человеку,
                    //    ради которого правка и делается.
                    //
                    // ⚠ Голое `ex.Message` («не найдена часть пути…») не называет
                    //    ни того, что копировалось, ни куда. Окно оставлено прежним
                    //    (текст, отсутствие заголовка и значка), а недостающее
                    //    сказано отдельной строкой, которую видно ТОЛЬКО без окон.
                    AppUi.Note("config copy to the user directory failed: "
                               + AppUi.Where(userDirectoryConfig) + ": " + ex.Message);
                    AppUi.Report(ex.Message, "", MessageBoxIcon.None);
                }
            }
            this.UpdateApplicationTitle();
            this.globalConfigManager = GlobalConfigManager.GetInstance();
            this.globalConfig = this.globalConfigManager.GlobalConfig;
            if (this.globalConfig == null)
            {
                base.Close();
                return;
            }
            //CustomCulture
            // (`A238`) Язык выставляется ВСЕМ потокам, а не одному этому: потоку,
            // вошедшему без контекста исполнения, культура этого потока не
            // достаётся, и строка ресурса выходила на языке ОС. Здесь же
            // разбирается метка «OS» — она НЕ имя культуры, хотя и принимается
            // за него молча. И то и другое с замером — в `Program.ApplyLanguage`.
            Program.ApplyLanguage(this.globalConfig.Language);
            // ⛔ КОСТЫЛЬ СНЯТ 06.09.2026, полоса F50 — ФИНАЛ `A244`.
            //
            // Здесь стоял клон системной культуры с подменённым разделителем дробной
            // части (`CurrentCulture.Clone()` + `NumberDecimalSeparator = «.»`). Это была
            // подделка культуры: `CurrentCulture` управляет не только печатью, но и
            // РАЗБОРОМ, а держалась подмена ровно на ТОМ потоке, который её
            // сделал: поток пула, вошедший без переноса контекста исполнения,
            // её не получал (измерено 05.09.2026, `CultureProbeO14`: `1,5` против `1.5`).
            //
            // Снимать его было нельзя, пока на нём держалась точка у непереведённых
            // мест (05.09.2026 их было 1097). Сейчас их нет: сплошной разбор собранного
            // `BecquerelMonitor.exe` (9342 тела методов, `RestCultureProbeF47 --sweep`)
            // даёт ДРОБНЫХ чисел без культуры 0 — ни в печати, ни в разборе.
            // Оставшиеся 23 места без культуры — все ЦЕЛЫЕ, а вид целого от
            // культуры не зависит и костыль их не касался (измерено: клон давал
            // «1234567» и «1.5»).
            //
            // ⚙ Почему здесь теперь НИЧЕГО: культура потока — это раскладка
            // человека (даты, сортировка, регистр), и её надо оставить ему. Точка
            // у чисел держится теперь явной `CultureInfo.InvariantCulture` в каждом
            // месте печати и разбора, а не подменой культуры целиком.

            DeviceType.InitializeDeviceTypes();
            ThermometerType.InitializeThermometerTypes();
            this.globalConfigManager.PrepareConfigFile();
            this.doseRateManager = new DoseRateManager(this.globalConfigManager);
            this.countsRateManager = new CountsRateManager();
            this.InitializeComponent();
            this.InitializeAppLogMenuItem();
            this.InitializeWaterfallMenu();
            this.InitializeDockPanelTheme();
            base.Icon = BecquerelMonitor.Properties.Resources.becqmoni;
            this.toolStripMenuItem7.Visible = false;
            this.toolStripSeparator9.Visible = false;
            this.forFwhmToolStripMenuItem.Visible = false;
            if (args != null && args.Length == 1)
            {
                this.OpenFileName = args[0];
            }
        }

        // Token: 0x06000A48 RID: 2632 RVA: 0x0003C778 File Offset: 0x0003A978
        void MainForm_Load(object sender, EventArgs e)
        {
            this.InitializeDockPanelTheme();
            this.InitializeToolViews();
            this.m_deserializeDockContent = new DeserializeDockContent(this.GetContentFromPersistString);
            this.dcPulseView.MainForm = this;
            this.deviceConfigManager = DeviceConfigManager.GetInstance();
            this.deviceConfigManager.DeviceConfigListChanged += this.manager_DeviceConfigChanged;
            if (this.globalConfig != null)
            {
                base.Width = ((this.globalConfig.MainFormWidth < 640) ? 640 : this.globalConfig.MainFormWidth);
                base.Height = ((this.globalConfig.MainFormHeight < 480) ? 480 : this.globalConfig.MainFormHeight);
                Rectangle totalBound = this.GetTotalBound();
                base.Left = this.globalConfig.MainFormLeft;
                base.Top = this.globalConfig.MainFormTop;
                if (base.Left + base.Width > totalBound.Right)
                {
                    base.Left = totalBound.Right - base.Width;
                }
                if (base.Left < totalBound.Left)
                {
                    base.Left = totalBound.Left;
                }
                if (base.Top + base.Height > totalBound.Bottom)
                {
                    base.Top = totalBound.Bottom - base.Height;
                }
                if (base.Top < totalBound.Top)
                {
                    base.Top = totalBound.Top;
                }
                if (this.globalConfig.MainFormMaximized)
                {
                    base.WindowState = FormWindowState.Maximized;
                }
                this.DoUpdatePulseView = this.globalConfig.ShowPulseShape;
                this.documentManager.DefaultEnergyScale = this.defaultEnergyScale;
                this.layoutMode = this.globalConfig.LayoutMode;
                this.UpdateLayoutCheckState();
                this.UpdateLanguageCheckState();
            }
            this.dockPanel1.SuspendLayout(true);
            // `AMBER43`: чтение под заслоном. Здесь стояло голое
            // `dockPanel1.LoadFromXml(text, …)`, и пустой файл раскладки валил
            // приложение из OnLoad на каждом запуске. Слово об отказе — ПОСЛЕ
            // показа окна (см. MainForm_ShownReportLayout), как записка `A13`.
            this.pendingLayoutLoadReport = this.LoadLayoutXml(this.LayoutConfigFile(), false);
            this.dockPanel1.ResumeLayout(true, true);
            this.initialized = true;
            if (dockPanel1.ActiveDocument is DocWaterfall) BindWaterfall();
            this.timer = new System.Windows.Forms.Timer();
            this.timer.Interval = 100;
            this.timer.Tick += this.OnTimer;
            this.lastTimerMilliseconds = TimerMilliseconds();
            this.timer.Start();
            foreach (DocEnergySpectrum docEnergySpectrum in this.documentManager.DocumentList)
            {
                docEnergySpectrum.SetDefaultHorizontalScale();
            }

            if (OpenFileName != null && !ActivateRestoredWaterfall(OpenFileName))
            {
                this.OpenExistingDocument(this.OpenFileName);
            }

            // ЧИТАТЕЛЬ записки о том, что прошлое закрытие не сумело записать
            // раскладку (`A13`), и слова об отказе ЧТЕНИЯ раскладки на этом
            // запуске (`AMBER43`). Ставится на Shown, а не зовётся здесь: во
            // время Load окно ещё не нарисовано, и сообщение висело бы над
            // пустым местом.
            base.Shown += this.MainForm_ShownReportLayout;
        }

        void MainForm_ShownReportLayout(object sender, EventArgs e)
        {
            base.Shown -= this.MainForm_ShownReportLayout;
            this.ReportPendingLayoutFailure();
            // `AMBER43`: отказ чтения раскладки, отложенный из MainForm_Load.
            // Тот же механизм и то же место, что у записки, — второго не заводим.
            string loadReport = this.pendingLayoutLoadReport;
            this.pendingLayoutLoadReport = null;
            if (!string.IsNullOrEmpty(loadReport))
            {
                AppUi.Report(loadReport, Resources.LayoutSaveFailedTitle, MessageBoxIcon.Warning);
            }
        }

        void InitializeDockPanelTheme()
        {
            if (this.dockPanel1 == null)
            {
                return;
            }

            // DockPanelSuite theme serialization is not stable in WinForms Designer.
            this.dockPanel1.ShowDocumentIcon = false;
            this.dockPanel1.ShowAutoHideContentOnHover = true;
            if (!(this.dockPanel1.Theme is VS2015BlueTheme))
            {
                this.dockPanel1.Theme = new VS2015BlueTheme();
            }

            // (П315) Метод зовут оба конструктора и Load — подписка ровно одна.
            this.dockPanel1.ContentRemoved -= this.DockPanel_ContentRemoved;
            this.dockPanel1.ContentRemoved += this.DockPanel_ContentRemoved;
        }

        /// <summary>
        /// (П315, 15.10.2026) Закрытое окно ушло из панели — забыть его меню у темы.
        /// </summary>
        void DockPanel_ContentRemoved(object sender, DockContentEventArgs e)
        {
            ForgetDisposedThemedStrips(this.dockPanel1 != null ? this.dockPanel1.Theme : null);
        }

        /// <summary>
        /// (П315, 15.10.2026) ⛔ ЗАКРЫТЫЙ ДОКУМЕНТ ЖИЛ ДО КОНЦА ПРОГРАММЫ. Тема DockPanelSuite
        /// (<c>ThemeBase.ApplyTo(ToolStrip)</c>) запоминает каждое меню, которое красит, —
        /// контекстное меню документа (<c>DocEnergySpectrum.contextMenuStrip1</c>) и окна
        /// «Peak detection» — в своём словаре <c>_stripBefore</c> (прежний отрисовщик, чтобы
        /// вернуть его в <c>CleanUp</c>) и не отпускает. Меню держит обработчики
        /// <c>Opening</c>/<c>Closed</c> и пункты, а они — документ: вид, спектр, фон, разбор FSA.
        /// Мерено пробой <c>P315GdiLeakProbe --mode=docs</c> (8192 канала с фоном): после 10
        /// открытий-закрытий живы все 10 документов, +1.3 МБ управляемой памяти, +4 GDI и
        /// +2 USER на документ; путь удержания —
        /// <c>dockPanel1 → VS2015BlueTheme._stripBefore → ContextMenuStrip.events → документ</c>.
        /// Смена раскладки так же держала каждое прежнее окно «Peak detection».
        ///
        /// Открытого API «забыть одно меню» у темы нет (<c>CleanUp</c> снимает тему со ВСЕХ), поэтому
        /// словарь чистится от УЖЕ ЗАКРЫТЫХ меню отражением: меню закрытого окна разобрано вместе с ним,
        /// красить его больше некому. Нет поля (другая версия библиотеки) — ничего не делается.
        /// </summary>
        internal static int ForgetDisposedThemedStrips(ThemeBase theme)
        {
            if (theme == null)
            {
                return 0;
            }

            System.Reflection.FieldInfo field = typeof(ThemeBase).GetField(
                "_stripBefore", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            System.Collections.IDictionary strips = field != null ? field.GetValue(theme) as System.Collections.IDictionary : null;
            if (strips == null)
            {
                return 0;
            }

            List<object> closed = new List<object>();
            foreach (object key in strips.Keys)
            {
                ToolStrip strip = key as ToolStrip;
                if (strip != null && strip.IsDisposed)
                {
                    closed.Add(key);
                }
            }

            foreach (object key in closed)
            {
                strips.Remove(key);
            }

            return closed.Count;
        }

        // Token: 0x06000A49 RID: 2633 RVA: 0x0003CA98 File Offset: 0x0003AC98
        void InitializeToolViews()
        {
            this.dcControlPanel = new DCControlPanel(this);
            this.dcPulseView = new DCPulseView(this);
            this.dcSampleInfoView = new DCSampleInfoView(this);
            this.dcSpectrumListView = new DCSpectrumListView(this);
            this.dcPeakDetectionView = new DCPeakDetectionView(this);
            // (`AMBER276`) Калибровка по энергии и FWHM — одна вкладка, одно окно.
            this.dcEnergyCalibrationView = new DCEnergyCalibrationView(this);
            this.dcCountRateView = new DCCountRateView(this);
            if (this.dcFsaReportView != null && !this.dcFsaReportView.IsDisposed)
            {
                // Смена раскладки пересоздаёт tool-view: прежнее окно отчёта
                // отписывается от сеанса, чтобы не читать закрытый документ.
                this.dcFsaReportView.SetDocument(null);
            }
            this.dcFsaReportView = new FSAReportView(this);
            this.dcControlPanel.Enabled = false;
            this.dcSampleInfoView.Enabled = false;
            this.dcSpectrumListView.Enabled = false;
            this.dcPeakDetectionView.Enabled = false;
            this.dcEnergyCalibrationView.Enabled = false;
            this.dcCountRateView.Enabled = false;
        }

        // Token: 0x06000A4A RID: 2634 RVA: 0x0003CB48 File Offset: 0x0003AD48
        void MainForm_FormClosing(object sender, FormClosingEventArgs e)
        {
            if (!e.Cancel && dockPanel1.Documents.OfType<DocWaterfall>().Any(d => d.Saving))
            {
                e.Cancel = true;
                AppUi.Report(WaterfallText.Get("RecordSaving"), WaterfallText.Get("Title"), MessageBoxIcon.Information);
            }
            if (this.initialized && !e.Cancel)
            {
                foreach (ResultData result in this.MeasurementDocuments.ToList().SelectMany(d => d.ResultDataFile.ResultDataList))
                {
                    ResultDataStatus status = result.ResultDataStatus;
                    if ((status.AudioStartCleanupPending || (status.Recording
                        && result.MeasurementController?.DeviceController is AudioInputDeviceController))
                        && !result.MeasurementController.TryStopRecording(true))
                    {
                        e.Cancel = true;
                        break;
                    }
                }
            }

            // (`AMBER178`) Документы, ответившие «Нет» на вопрос о сохранении
            // (см. DocEnergySpectrum_FormClosing), потеряли пометку Dirty. Если
            // закрытие отменено «Отменой» на соседнем документе, пометка
            // возвращается — иначе документ закрылся бы потом без вопроса.
            if (e.Cancel)
            {
                foreach (DocEnergySpectrum discarded in this.closeDiscardedDocuments)
                {
                    if (!discarded.IsDisposed)
                    {
                        discarded.Dirty = true;
                    }
                }
            }
            this.closeDiscardedDocuments.Clear();
            if (!this.initialized || e.Cancel)
            {
                return;
            }
            this.mainFormClosing = true;
            MainForm.ApplicationClosing = true;
            foreach (DocEnergySpectrum docEnergySpectrum in this.MeasurementDocuments.ToList())
            {
                // Stop and shut down controllers of ALL ResultData, not just the active
                // one - otherwise non-active recordings kept their worker threads alive
                // past application close.
                this.StopRecordingOrTesting(docEnergySpectrum, false);   // the program closes: no question
                foreach (ResultData resultData in docEnergySpectrum.ResultDataFile.ResultDataList)
                {
                    DeviceController dc = resultData.MeasurementController != null
                        ? resultData.MeasurementController.DeviceController
                        : null;
                    if (dc is AtomSpectraDeviceController)
                    {
                        ((AtomSpectraDeviceController)dc).applicationCLose();
                    }
                    if (dc is RadiaCodeDeviceController)
                    {
                        ((RadiaCodeDeviceController)dc).applicationCLose();
                    }
                    if (dc is ObsidianDeviceController)
                    {
                        ((ObsidianDeviceController)dc).applicationCLose();
                    }
                }

                if (!docEnergySpectrum.IsNamed && !docEnergySpectrum.Dirty && documentManager.DocumentList.Contains(docEnergySpectrum))
                {
                    this.UnsubscribeDocumentEvent(docEnergySpectrum);
                    docEnergySpectrum.Close();
                }
            }
            // ⛔ Окно здесь НЕ поднимается — довод в SaveLayoutXml. Отказ
            // уходит запиской, читатель записки — следующий запуск.
            RestoreSpectrumTools();
            this.SaveLayoutXml(this.LayoutConfigFile(), false);
            if (this.deviceConfigForm != null && !this.deviceConfigForm.IsDisposed)
            {
                this.deviceConfigForm.Close();
            }
            GlobalConfigInfo globalConfigInfo = this.globalConfigManager.GlobalConfig;
            if (base.WindowState == FormWindowState.Maximized)
            {
                globalConfigInfo.MainFormMaximized = true;
                Rectangle restoreBounds = base.RestoreBounds;
                globalConfigInfo.MainFormTop = restoreBounds.Top;
                globalConfigInfo.MainFormLeft = restoreBounds.Left;
                globalConfigInfo.MainFormWidth = restoreBounds.Width;
                globalConfigInfo.MainFormHeight = restoreBounds.Height;
            }
            else
            {
                globalConfigInfo.MainFormMaximized = false;
                globalConfigInfo.MainFormTop = base.Top;
                globalConfigInfo.MainFormLeft = base.Left;
                globalConfigInfo.MainFormWidth = base.Width;
                globalConfigInfo.MainFormHeight = base.Height;
            }
            globalConfigInfo.ShowPulseShape = this.DoUpdatePulseView;
            globalConfigInfo.LayoutMode = this.layoutMode;
            this.globalConfigManager.SaveConfigFile();
        }

        // Token: 0x06000A4B RID: 2635 RVA: 0x0003CD0C File Offset: 0x0003AF0C
        IDockContent GetContentFromPersistString(string persistString)
        {
            string[] array = persistString.Split(new char[]
            {
                ','
            });
            string a = array[0];
            if (a == typeof(DCControlPanel).ToString())
            {
                return this.dcControlPanel;
            }
            if (a == typeof(DCPulseView).ToString())
            {
                return this.dcPulseView;
            }
            if (a == typeof(DCCountRateView).ToString())
            {
                return this.dcCountRateView;
            }
            if (a == RetiredFwhmCalibrationPersistString)
            {
                // (`AMBER276`) Прежняя вкладка FWHM слита с вкладкой энергии. Её место в
                // раскладке держит заглушка; после чтения раскладки единая вкладка
                // встаёт на него, если своё место (вкладки энергии) у неё скрыто
                // (`AdoptRetiredFwhmCalibrationTab`). Вернуть одно окно на ДВЕ строки
                // раскладки нельзя: библиотека нумерует окна панелей по строкам.
                this.retiredFwhmCalibrationPlaceholder = new DockContent();
                return this.retiredFwhmCalibrationPlaceholder;
            }
            if (a == typeof(FSAReportView).ToString())
            {
                if (this.dcFsaReportView == null || this.dcFsaReportView.IsDisposed)
                {
                    this.dcFsaReportView = new FSAReportView(this);
                }
                return this.dcFsaReportView;
            }
            if (a == typeof(DCResultView).ToString())
            {
                DCResultView dcresultView = new DCResultView(this);
                dcresultView.Enabled = false;
                dcresultView.FormClosed += this.dcResultView_FormClosed;
                this.dcResultViewList.Add(dcresultView);
                if (array.Length >= 2)
                {
                    ResultTranslation resultTranslation;
                    try
                    {
                        resultTranslation = (ResultTranslation)Enum.Parse(typeof(ResultTranslation), array[1]);
                    }
                    catch (Exception)
                    {
                        resultTranslation = ResultTranslation.Nothing;
                    }
                    dcresultView.ResultTranslation = resultTranslation;
                }
                if (array.Length >= 3)
                {
                    ResultCorrection resultCorrection;
                    try
                    {
                        resultCorrection = (ResultCorrection)Enum.Parse(typeof(ResultCorrection), array[2]);
                    }
                    catch (Exception)
                    {
                        resultCorrection = ResultCorrection.Nothing;
                    }
                    dcresultView.ResultCorrection = resultCorrection;
                }
                return dcresultView;
            }
            if (a == typeof(DCSampleInfoView).ToString())
            {
                return this.dcSampleInfoView;
            }
            if (a == typeof(DCSpectrumListView).ToString())
            {
                return this.dcSpectrumListView;
            }
            if (a == typeof(DCPeakDetectionView).ToString())
            {
                return this.dcPeakDetectionView;
            }
            if (a == typeof(DCEnergyCalibrationView).ToString())
            {
                return this.dcEnergyCalibrationView;
            }
            if (a == typeof(WaterfallPanel).ToString())
                return WaterfallTools;
            if (a == typeof(DocWaterfall).ToString())
            {
                string path = DocumentPathOfPersistString(persistString);
                return File.Exists(path) ? NewWaterfall(path) : null;
            }
            if (!(a == typeof(DocEnergySpectrum).ToString()))
            {
                return null;
            }
            string documentPath = DocumentPathOfPersistString(persistString);
            if (documentPath == null)
            {
                return null;
            }
            // (`AMBER269`, полоса a269fix6) Восстановление прошлого сеанса, не открытие руками:
            // голос о подменённой ширине пиков — только в журнал (решение Amber 02.11.2026).
            DocEnergySpectrum docEnergySpectrum = this.documentManager.OpenDocument(documentPath, true);
            this.SubscribeDocumentEvent(docEnergySpectrum);
            if (docEnergySpectrum == null)
            {
                return null;
            }
            docEnergySpectrum.DockAreas = DockAreas.Document;
            return docEnergySpectrum;
        }

        /// <summary>
        /// (`AMBER201`, подозрение полосы 3, 05.10.2026) Путь документа из строки
        /// раскладки «тип,путь,заголовок» (`DocEnergySpectrum.GetPersistString`).
        /// </summary>
        /// <remarks>
        /// Строка делилась по каждой запятой и принималась только из трёх частей,
        /// так что документ, в пути или имени которого есть запятая
        /// («Cs-137, 5 cm.xml»), при следующем запуске молча не открывался. Формат
        /// записи не меняется (раскладки на диске у людей уже есть): путь — всё
        /// между первой запятой и одной из следующих; берётся самая длинная
        /// существующая на диске часть, без файла — прежнее правило трёх частей.
        /// </remarks>
        static string DocumentPathOfPersistString(string persistString)
        {
            int first = persistString.IndexOf(',');
            if (first < 0)
            {
                return null;
            }

            string rest = persistString.Substring(first + 1);
            for (int cut = rest.LastIndexOf(','); cut >= 0; cut = cut > 0 ? rest.LastIndexOf(',', cut - 1) : -1)
            {
                string candidate = rest.Substring(0, cut);
                if (candidate.Length > 0 && File.Exists(candidate))
                {
                    return candidate;
                }
            }

            string[] parts = persistString.Split(',');
            return parts.Length == 3 ? parts[1] : null;
        }

        // Token: 0x06000A4C RID: 2636 RVA: 0x0003CFA4 File Offset: 0x0003B1A4
        static long TimerMilliseconds()
        {
            return (long)(Stopwatch.GetTimestamp() * (1000.0 / Stopwatch.Frequency));
        }

        void OnTimer(object sender, EventArgs e)
        {
            if (this.timerBusy)
            {
                return;
            }
            this.timerBusy = true;
            long now = TimerMilliseconds();
            long elapsed = this.lastTimerMilliseconds == 0 ? 0 : Math.Max(0, now - this.lastTimerMilliseconds);
            this.lastTimerMilliseconds = now;
            List<Func<bool>> audioFailures = null;
            bool reportAudioFailure = false;
            try
            {
                List<DocEnergySpectrum> documents = this.MeasurementDocuments.ToList();
                DocEnergySpectrum activeDocument = this.activeDocument;
                foreach (DocEnergySpectrum docEnergySpectrum in documents)
                {
                    foreach (ResultData resultData in docEnergySpectrum.ResultDataFile.ResultDataList)
                    {
                        if (!resultData.ResultDataStatus.Recording)
                        {
                            continue;
                        }
                        global::WinMM.WaveIn input = resultData.ResultDataStatus.WaveIn;
                        if (input?.BufferWorkerFailed == true
                            && !resultData.ResultDataStatus.AudioStopRequestedAt.HasValue)
                        {
                            if (audioFailures == null)
                            {
                                audioFailures = new List<Func<bool>>();
                            }
                            audioFailures.Add(() => this.StopFailedAudioInput(docEnergySpectrum, resultData, input));
                            continue;
                        }
                        resultData.MeasurementController.OnTimer(sender, e);
                        // (`AMBER168`, 05.10.2026) «Конец набора» идёт за часами только у
                        // спектра, который ПИШЕТСЯ. Прежде его писал блок перерисовки ниже —
                        // АКТИВНОМУ спектру под документным флагом UpdateSpectrum: при наборе A
                        // и выборе соседнего B затирался B, а после «отделить фон» (флаг
                        // оставался навсегда) — любой открытый файл. Остановку (уставка)
                        // OnTimer уже отработал, и EndTime поставил контроллер прибора.
                        // ⛔ П307 (14.10.2026): и не у спектра, чьё начало ЖДЁТ ПЕРВОГО ПАКЕТА
                        // (П305, RadiaCode и Obsidian: «Пуск» нового документа, «Очистить»).
                        // Начало и отсчёты в документе до пакета — прежние (у загруженного
                        // файла — файла), и конец «сейчас» к ним давал окну результата
                        // распад по [начало файла; сейчас] — Cs-137 ×1.03 вместо ×1.00001 у
                        // файла 2.7-летней давности, — а автосохранение писало это в файл.
                        // Первый пакет ставит начало и конец разом
                        // (`MeasurementController.StartSetByFirstPacket`), дальше — как было.
                        if (resultData.ResultDataStatus.Recording
                            && !resultData.ResultDataStatus.AudioStopRequestedAt.HasValue
                            && !resultData.MeasurementController.StartAwaitsFirstPacket)
                        {
                            resultData.EndTime = DateTime.Now;
                        }
                    }
                }
                this.count2000 += elapsed;
                if (this.count2000 >= 2000)
                {
                    this.count2000 = 0;
                    if (activeDocument != null && (activeDocument.UpdateSpectrum || activeDocument.UpdateMeasurementResult))
                    {
                        this.dcPeakDetectionView.ShowPeakDetectionResult();
                    }
                    if (activeDocument != null && activeDocument.UpdateDetectedPeaks)
                    {
                        this.dcPeakDetectionView.ShowPeakDetectionResult();
                        activeDocument.UpdateDetectedPeaks = false;
                    }
                }
                this.count1000 += elapsed;
                if (this.count1000 >= 1000)
                {
                    this.count1000 = 0;
                    foreach (DocEnergySpectrum docEnergySpectrum in documents)
                    {
                        ResultData docActiveResultData = docEnergySpectrum.ActiveResultData;
                        if (docActiveResultData.ResultDataStatus.Recording)
                        {
                            this.countsRateManager.AppendResultData(docActiveResultData);
                        }
                    }
                    if (activeDocument != null && (activeDocument.UpdateSpectrum || activeDocument.UpdateMeasurementResult))
                    {
                        // (`AMBER280`) Здесь звался `UpdateCalibrationPeak`: при галке
                        // «Автокалибровка» — стабилизатор пиков (снят вместе с галкой,
                        // Amber: «Автокалибратор - полностью удалить из бекмони.»), и
                        // всегда — перерисовка спектра раз в секунду набора. Она и осталась.
                        activeDocument.UpdateEnergySpectrum();
                        this.ShowCountsRate();
                        this.ShowDetectorFeature();
                    }
                }
                this.count500 += elapsed;
                if (this.count500 >= 500)
                {
                    this.count500 = 0;
                    if (activeDocument != null && (activeDocument.UpdateSpectrum || activeDocument.UpdateMeasurementResult))
                    {
                        this.ShowMeasurementResult(false);
                        activeDocument.UpdateMeasurementResult = false;
                    }
                    if (activeDocument != null && activeDocument.UpdateSpectrumList)
                    {
                        this.UpdateSpectrumListView();
                        this.UpdateSampleInfo();
                        activeDocument.UpdateSpectrumList = false;
                    }
                }
                this.count200 += elapsed;
                if (this.count200 >= 200)
                {
                    this.count200 = 0;
                    if (activeDocument != null && (activeDocument.UpdateSpectrum || activeDocument.UpdateMeasurementResult))
                    {
                        this.ShowDoseRate();
                    }
                    if (activeDocument != null && activeDocument.UpdateDoseRate)
                    {
                        this.ShowDoseRate();
                        activeDocument.UpdateDoseRate = false;
                    }
                    if (activeDocument != null && activeDocument.ActiveResultData.MeasurementController.DeviceController is RadiaCodeDeviceController)
                    {
                        SetStatusTextCenter($"Radiacode BLE status: {activeDocument.ActiveResultData.DetectorFeature}{DeviceFailureTail(activeDocument.ActiveResultData)}", false);
                    }
                    if (activeDocument != null && activeDocument.ActiveResultData.MeasurementController.DeviceController is ObsidianDeviceController)
                    {
                        SetStatusTextCenter($"Obsidian BLE status: {activeDocument.ActiveResultData.DetectorFeature}{DeviceFailureTail(activeDocument.ActiveResultData)}", false);
                    }
                    // `AMBER166`: «порт потерян» у AtomSpectra — тем же местом и темпом,
                    //   что состояние RadiaCode/Obsidian выше.
                    if (activeDocument != null && activeDocument.ActiveResultData.MeasurementController.DeviceController is AtomSpectraDeviceController)
                    {
                        this.ShowAtomSpectraPortState(activeDocument.ActiveResultData);
                    }
                }
                this.countChart += elapsed;
                if (this.countChart >= this.globalConfigManager.GlobalConfig.ChartViewConfig.ChartRefreshCycle)
                {
                    if (activeDocument != null && activeDocument.UpdateSpectrum)
                    {
                        this.RefreshDocumentChart(activeDocument);
                    }
                    this.countChart = 0;
                }
                this.countAutoSave += elapsed;
                // (П268) Порог — в long (см. AutosavePeriodMilliseconds): прежнее
                //   `AutosavePeriod * 60 * 1000` в int при 35792…71582 мин уходило в минус,
                //   и автосохранение шло на КАЖДОМ такте (100 мс) всё время набора.
                if (this.countAutoSave >= AutosavePeriodMilliseconds(this.globalConfigManager.GlobalConfig.AutosavePeriod))
                {
                    this.countAutoSave = 0;
                    foreach (DocEnergySpectrum docEnergySpectrum in documents)
                    {
                        if ((docEnergySpectrum.Dirty || docEnergySpectrum.UpdateSpectrum) && docEnergySpectrum.AutoSave
                            && !docEnergySpectrum.ResultDataFile.ResultDataList.Any(r =>
                                r.ResultDataStatus.AudioStopRequestedAt.HasValue || r.ResultDataStatus.WaveIn?.BufferWorkerFailed == true
                                || r.MeasurementController?.DeferredStopPending == true))
                        {
                            foreach (ResultData resultData in docEnergySpectrum.ResultDataFile.ResultDataList)
                            {
                                if (resultData.ResultDataStatus.Recording)
                                {
                                    SaveDocument(docEnergySpectrum);
                                    DateTime dt = DateTime.Now;
                                    SetStatusTextLeft(String.Format(Resources.AutosaveText, dt.ToString()));
                                    break;
                                }
                            }
                        }
                    }
                }
                this.countTemp += elapsed;
                if (this.countTemp >= 60 * 1000)
                {
                    this.countTemp = 0;
                    foreach (DocEnergySpectrum docEnergySpectrum in documents)
                    {
                        // `AMBER166`: у потерянного порта температуру не спрашивать —
                        //   `getTemp` ждал бы ответа 4 с на потоке окна впустую.
                        if (docEnergySpectrum.ActiveResultData.MeasurementController.DeviceController is AtomSpectraDeviceController && docEnergySpectrum.ActiveResultData.ResultDataStatus.Recording
                            && AtomSpectraPortLostText(docEnergySpectrum.ActiveResultData).Length == 0)
                        {
                            AtomSpectraDeviceController dc = (AtomSpectraDeviceController)docEnergySpectrum.ActiveResultData.MeasurementController.DeviceController;
                            docEnergySpectrum.ActiveResultData.DetectorFeature = dc.getTemp();
                            if (activeDocument == docEnergySpectrum)
                            {
                                SetStatusTextCenter(String.Format(Resources.TemperatureStr, docEnergySpectrum.ActiveResultData.DetectorFeature), true);
                            }
                        }
                    }
                }
                if (activeDocument != null)
                {
                    ResultData activeResultData = activeDocument.ActiveResultData;
                    if (activeResultData.ResultDataStatus.Recording)
                    {
                        this.dcControlPanel.ShowRecordingStatus();
                    }
                }
                if (ActiveWaterfall?.Acquisition?.ActiveResultData.ResultDataStatus.Recording == true)
                    this.dcControlPanel.ShowRecordingStatus();
                if (this.doUpdatePulseView && activeDocument != null)
                {
                    ResultData activeResultData = activeDocument.ActiveResultData;
                    if (activeResultData.ResultDataStatus.Recording)
                    {
                        this.dcPulseView.PulseView.Invalidate();
                        this.dcPulseView.NGPulseView.Invalidate();
                    }
                }
                // A standalone ASWF tab has no second output. If its writer
                // failed, release the device even when the tab is inactive.
                foreach (var doc in documents)
                {
                    if (doc.IsDisposed) continue;
                    var data = doc.ActiveResultData;
                    var recorder = data?.MeasurementController?.Waterfall;
                    if (recorder?.Standalone == true && recorder.LastError != null && !recorder.Running &&
                        data.ResultDataStatus.Recording && !data.ResultDataStatus.AudioStopRequestedAt.HasValue &&
                        !data.MeasurementController.DeferredStopPending)
                        dcControlPanel.StopMeasurement(doc, data, manual: false);
                }
                // Stopping can show a dialog or save the document. Finish enumerating results first.
                if (audioFailures != null)
                {
                    foreach (Func<bool> stop in audioFailures)
                    {
                        reportAudioFailure |= stop();
                    }
                }
            }
            finally
            {
                this.timerBusy = false;
            }
            if (reportAudioFailure && !ApplicationClosing)
            {
                AppUi.Report(Resources.ERRAudioDeviceDisconnected, Resources.ErrorDialogTitle, MessageBoxIcon.Hand);
            }
        }

        private bool StopFailedAudioInput(DocEnergySpectrum document, ResultData resultData, global::WinMM.WaveIn input)
        {
            ResultDataStatus status = resultData.ResultDataStatus;
            if (ApplicationClosing || !this.MeasurementDocuments.Contains(document)
                || !document.ResultDataFile.ResultDataList.Contains(resultData)
                || !status.Recording || status.AudioStopRequestedAt.HasValue
                || !ReferenceEquals(status.WaveIn, input) || !input.TakeBufferWorkerFailure())
            {
                return false;
            }
            this.dcControlPanel.StopMeasurement(document, resultData, manual: false);
            return true;
        }

        // Token: 0x06000A4D RID: 2637 RVA: 0x0003D32C File Offset: 0x0003B52C
        public void ShowMeasurementResult(bool refresh)
        {
            if (this.activeDocument == null)
            {
                return;
            }
            // (`AMBER208`, решения Amber 06–07.10.2026) активность считает разбор FSA
            // в самом окне результата — сеансом документа (`AMBER211`, «Окно
            // результата читает сеанс документа»); счёт площадей зон ROI по
            // таймеру снят вместе с формой ROI («Сначала снять ROI…»).
            foreach (DCResultView dcresultView in this.dcResultViewList)
            {
                // Hidden views (HideOnClose) stay in the list forever; refilling
                // their tables every 500 ms was pure waste.
                if (!dcresultView.Visible)
                {
                    continue;
                }
                dcresultView.ShowResult(refresh);
            }
        }

        // Token: 0x06000A4E RID: 2638 RVA: 0x0003D3C0 File Offset: 0x0003B5C0
        /// <summary>
        /// Мощность дозы в строке состояния — от кривой эффективности,
        /// ВЫБРАННОЙ НА ПАНЕЛИ (`AMBER18`, задача Amber 11.09.2026:
        /// «Привязаться к текущей выбранной эффективности на ControlPanel»).
        ///
        /// ⛔ До 12.09.2026 гейт стоял на ручных точках
        /// `DeviceConfig.DoseRateConfig.DoseRateCalibrationPoints.Count > 0`, и
        /// с 10.09.2026 (точки под `[XmlIgnore]`) строка была ПУСТА у всех
        /// приборов. Теперь: кривая не выбрана или без точек — пусто
        /// (`Calculate` отдаёт null); есть матрица — число по полной
        /// эффективности; нет матрицы — число со знаком «≈»; нет геометрии —
        /// отказ словами. Всё это решает `DoseRateManager`, здесь только показ.
        /// </summary>
        public void ShowDoseRate()
        {
            if (this.activeDocument?.ActiveResultData?.EnergySpectrum?.HasUnreliableLiveTime == true)
            {
                this.SetStatusTextRight(Resources.DoseRate + " " + Resources.LiveTimeUnavailable);
                this.statusStrip1.ShowItemToolTips = true;
                this.toolStripStatusLabel3.ToolTipText = Resources.LiveTimeUnreliable;
                return;
            }
            DoseRate doseRate = this.activeDocument == null
                ? null
                : this.doseRateManager.Calculate(this.activeDocument.ActiveResultData);
            if (doseRate != null)
            {
                // Отказ уже начинается подписью («Dose rate: …» / «Мощность
                // дозы: …») — второй раз её не ставить: прежде строка читалась
                // «Dose rate: Dose rate: …» (проверка экраном П165).
                // (`AMBER216`, решение Amber 07.10.2026, дословно: «Только
                // значение мощности дозы с погрешностью, без всяких текстов.»)
                // Подпись — «Мощность дозы:» и у числа, и у отказа; прежняя
                // подпись `AMBER103` «H*(10), фотоны 10 кэВ…3 МэВ» снята, та же
                // оговорка — в подсказке ниже.
                string text = doseRate.ToString();
                string label = Resources.DoseRate ?? "";
                if (string.IsNullOrEmpty(doseRate.Refusal)
                    || !text.StartsWith(label.Trim(), StringComparison.OrdinalIgnoreCase))
                {
                    text = label + " " + text;
                }

                SetStatusTextRight(text);
            }
            else
            {
                ClearStatusTextRight();
            }

            // (`AMBER102`, решение Amber 28.09.2026 «Строка AMBER: приписка на
            // экране + подсказка «ISO»») Подсказка у строки дозы: число по
            // кривой сцены с источником фон не меряет, для фона — кривая сцены
            // поля ISO. Метка правого края занята только дозой.
            // Перенос по словам: строка подсказки иначе тянется во всю ширину
            // экрана и ложится поверх самой строки состояния (проверка экраном П165).
            // У отказа подсказка — сам отказ целиком: длинный текст в строке
            // состояния обрезается слева.
            //
            // (`AMBER103`/`AMBER116`, П171) У числа подсказка кончается тем, чего
            // оно НЕ содержит: космики (по спектру она дозой не становится) и
            // поправки на истинное суммирование каскадов (замер
            // `DoseSumProbeP171` §3 на матрицах корпуса вплотную: Co-60 до
            // +0.6 %, Na-22 до +3.2 %).
            this.statusStrip1.ShowItemToolTips = true;
            string scope = doseRate != null && string.IsNullOrEmpty(doseRate.Refusal)
                ? AppUi.WrapWords(DoseRateCoefficients.Text("DoseRateScopeHint",
                    "H*(10) is counted from the photons of the spectrum only: cosmic radiation (about 30 nSv/h at sea"
                    + " level) and other particles are not included. True coincidence summing of cascades is not"
                    + " corrected: close to the detector it raises the reading of Co-60 by up to 0.6 % and of Na-22"
                    + " by up to 3.2 %."), 80)
                : "";
            // (`AMBER216`) Неполное покрытие (`C4(в)`) снято со строки — оно здесь.
            if (scope.Length > 0 && doseRate.Coverage >= 0.0 && doseRate.Coverage < 0.95)
            {
                scope = string.Format(CultureInfo.InvariantCulture,
                            DoseRateCoefficients.Text("DoseRatePartialCoverage", "(covers {0:f0} % of counts)"),
                            100.0 * doseRate.Coverage)
                        + Environment.NewLine + scope;
            }
            this.toolStripStatusLabel3.ToolTipText =
                doseRate != null && !string.IsNullOrEmpty(doseRate.Refusal)
                    ? AppUi.WrapWords(doseRate.Refusal, 80)
                : doseRate != null && doseRate.SourceScene
                    ? AppUi.WrapWords(DoseRateCoefficients.Text("DoseRateSourceSceneHint",
                        "The dose rate uses the geometry of the efficiency curve selected on the panel: the photons"
                        + " are taken to come from the source of that scene. A background field comes from all sides,"
                        + " and such a curve misstates it by tens of percent, most at low energies. To measure the"
                        + " background dose, make a curve of the isotropic field scene (ISO) in the geometry editor"
                        + " and select it."), 80)
                      + Environment.NewLine + Environment.NewLine + scope
                    : scope;
        }

        public void ShowCountsRate()
        {
            if (this.activeDocument != null && this.dcCountRateView != null)
            {
                double window = this.dcCountRateView.getWindow();
                double cps = this.countsRateManager.GetCPS(this.activeDocument.ActiveResultData, window);
                int speceffratio = this.countsRateManager.GetSpecEffRatio(this.activeDocument.ActiveResultData, window);
                double deadTime = this.countsRateManager.GetDeadTime(this.activeDocument.ActiveResultData, window);
                this.dcCountRateView.UpdateInfo(cps, speceffratio,
                    this.activeDocument.ActiveResultData.EnergySpectrum.HasUnreliableLiveTime ? double.NaN : deadTime);
            }
        }

        /// <summary>«Вид → Отчёт FSA»: показать и активировать окно независимо от режима графика.</summary>
        void fsaReportStripMenuItem_Click(object sender, EventArgs e)
        {
            this.ShowFsaReportView(true);
        }

        /// <summary>
        /// (`A145`, этап 3) Показать окно отчёта разложения. <paramref name="activate"/>:
        /// true — окно получает фокус (команда меню, явная команда документа);
        /// false — окно показывается, а клавиатура остаётся у графика
        /// (циклическая кнопка режима фона). Закрытие окна — скрытие
        /// (`HideOnClose`), поэтому пересоздаётся оно только после `Dispose`.
        /// </summary>
        public void ShowFsaReportView(bool activate)
        {
            if (this.dcFsaReportView == null || this.dcFsaReportView.IsDisposed)
            {
                this.dcFsaReportView = new FSAReportView(this);
                this.dcFsaReportView.SetDocument(this.activeDocument);
            }

            IDockContent focused = this.dockPanel1.ActiveContent;
            this.dcFsaReportView.Show(this.dockPanel1);
            if (!activate && this.activeDocument != null && !this.activeDocument.IsDisposed)
            {
                // Вернуть фокус документу: `Show` активирует показанное окно,
                // а человек листал режимы кнопкой на графике.
                this.activeDocument.Activate();
                if (focused != null && ReferenceEquals(focused, this.activeDocument)
                    && this.activeDocument.EnergySpectrumView != null)
                {
                    this.activeDocument.EnergySpectrumView.Focus();
                }
            }
        }

        /// <summary>Окно отчёта разложения (пробы).</summary>
        public FSAReportView FsaReportView
        {
            get { return this.dcFsaReportView; }
        }

        /// <summary>
        /// Документ вошёл в режим разложения: явная команда показывает и
        /// активирует отчёт, циклическая кнопка — только показывает.
        /// </summary>
        void DocEnergySpectrum_FsaModeEntered(object sender, FsaModeEnteredEventArgs e)
        {
            if (!ReferenceEquals(sender, this.activeDocument))
            {
                return;
            }

            this.ShowFsaReportView(e.Explicit);
        }

        public void ShowDetectorFeature()
        {
            if (this.activeDocument != null 
                && this.activeDocument.ActiveResultData.DetectorFeature != null)
            {
                if (this.activeDocument.ActiveResultData.DeviceConfig.InputDeviceConfig is AtomSpectraDeviceConfig)
                {
                    // `AMBER166`: пока порт потерян, надпись о нём не затирается температурой.
                    if (AtomSpectraPortLostText(this.activeDocument.ActiveResultData).Length > 0)
                    {
                        this.ShowAtomSpectraPortState(this.activeDocument.ActiveResultData);
                        return;
                    }
                    SetStatusTextCenter(String.Format(Resources.TemperatureStr, this.activeDocument.ActiveResultData.DetectorFeature), true);
                    return;
                }
                if (this.activeDocument.ActiveResultData.DeviceConfig.InputDeviceConfig is RadiaCodeDeviceConfig)
                {
                    SetStatusTextCenter($"Radiacode BLE status: {this.activeDocument.ActiveResultData.DetectorFeature}{DeviceFailureTail(this.activeDocument.ActiveResultData)}", false);
                    return;
                }
                if (this.activeDocument.ActiveResultData.DeviceConfig.InputDeviceConfig is ObsidianDeviceConfig)
                {
                    SetStatusTextCenter($"Obsidian BLE status: {this.activeDocument.ActiveResultData.DetectorFeature}{DeviceFailureTail(this.activeDocument.ActiveResultData)}", false);
                    return;
                }
            }
            if (this.activeDocument != null && this.activeDocument.ActiveResultData.DetectorFeature == null)
            {
                // `AMBER166`: см. ветвь с температурой выше.
                if (AtomSpectraPortLostText(this.activeDocument.ActiveResultData).Length > 0)
                {
                    this.ShowAtomSpectraPortState(this.activeDocument.ActiveResultData);
                    return;
                }
                if (this.activeDocument.ActiveResultData.DeviceConfig.InputDeviceConfig is AtomSpectraDeviceConfig
                    && (this.activeDocument.UpdateSpectrum || this.activeDocument.UpdateMeasurementResult))
                {
                    ClearStatusTextCenter(true);
                } else
                {
                    ClearStatusTextCenter(false);
                }
                
            }
        }

        // Token: 0x06000A4F RID: 2639 RVA: 0x0003D3C4 File Offset: 0x0003B5C4
        public void UpdateSpectrumListView()
        {
            if (this.activeDocument == null)
            {
                return;
            }
            if (this.dcSpectrumListView != null && !this.dcSpectrumListView.IsDisposed)
            {
                this.dcSpectrumListView.ShowSpectrumList(this.activeDocument);
            }
        }

        // Token: 0x06000A51 RID: 2641 RVA: 0x0003D434 File Offset: 0x0003B634
        public void UpdateDetectedPeakView()
        {
            if (this.activeDocument == null)
            {
                return;
            }
            this.dcPeakDetectionView.ShowPeakDetectionResult();
        }

        // Token: 0x06000A53 RID: 2643 RVA: 0x0003D4D4 File Offset: 0x0003B6D4
        void exitXToolStripMenuItem_Click(object sender, EventArgs e)
        {
            base.Close();
        }

        // Token: 0x06000A54 RID: 2644 RVA: 0x0003D4DC File Offset: 0x0003B6DC
        void controlPanelCToolStripMenuItem_Click(object sender, EventArgs e)
        {
            if (this.dcControlPanel.IsDisposed)
            {
                this.dcControlPanel = new DCControlPanel(this);
            }
            this.dcControlPanel.Show(this.dockPanel1);
            this.dcControlPanel.Enabled = this.activeDocument != null || ActiveWaterfall != null;
            this.dcControlPanel.ShowDocumentStatus();
        }

        // Token: 0x06000A55 RID: 2645 RVA: 0x0003D530 File Offset: 0x0003B730
        void pulseViewPToolStripMenuItem_Click(object sender, EventArgs e)
        {
            if (this.dcPulseView.IsDisposed)
            {
                this.dcPulseView = new DCPulseView(this);
            }
            this.dcPulseView.Show(this.dockPanel1);
            if (this.activeDocument != null && this.activeDocument.PulseDetector != null)
            {
                this.activeDocument.PulseDetector.PulseView = this.dcPulseView.PulseView;
                this.activeDocument.PulseDetector.NGPulseView = this.dcPulseView.NGPulseView;
                this.activeDocument.PulseDetector.DoUpdatePulseView = this.doUpdatePulseView;
            }
        }

        // Token: 0x06000A56 RID: 2646 RVA: 0x0003D5D8 File Offset: 0x0003B7D8
        public void ShowSampleInfoView()
        {
            if (this.dcSampleInfoView.IsDisposed)
            {
                this.dcSampleInfoView = new DCSampleInfoView(this);
            }
            this.dcSampleInfoView.Show(this.dockPanel1);
            if (this.activeDocument != null)
            {
                this.dcSampleInfoView.LoadFormContents();
            }
        }

        // Token: 0x06000A57 RID: 2647 RVA: 0x0003D62C File Offset: 0x0003B82C
        void sampleInfoSToolStripMenuItem_Click(object sender, EventArgs e)
        {
            this.ShowSampleInfoView();
        }

        // Token: 0x06000A58 RID: 2648 RVA: 0x0003D634 File Offset: 0x0003B834
        void spectrumListLToolStripMenuItem_Click(object sender, EventArgs e)
        {
            if (this.dcSpectrumListView.IsDisposed)
            {
                this.dcSpectrumListView = new DCSpectrumListView(this);
            }
            this.dcSpectrumListView.Show(this.dockPanel1);
            if (this.activeDocument != null)
            {
                this.dcSpectrumListView.ShowSpectrumList(this.activeDocument);
            }
        }

        // Token: 0x06000A5C RID: 2652 RVA: 0x0003D6F4 File Offset: 0x0003B8F4
        void peakDetectionDToolStripMenuItem_Click(object sender, EventArgs e)
        {
            if (this.dcPeakDetectionView.IsDisposed)
            {
                this.dcPeakDetectionView = new DCPeakDetectionView(this);
            }
            this.dcPeakDetectionView.Show(this.dockPanel1);
        }

        // Token: 0x06000A5E RID: 2654 RVA: 0x0003D754 File Offset: 0x0003B954
        void toolStripMenuItem4_Click(object sender, EventArgs e)
        {
            foreach (DocEnergySpectrum docEnergySpectrum in this.documentManager.DocumentList)
            {
                if (docEnergySpectrum != this.activeDocument)
                {
                    docEnergySpectrum.ActiveEnergyCalibration = false;
                }
            }
            this.ShowEnergyCalibrationView(true);
        }

        // Token: 0x06000A5F RID: 2655 RVA: 0x0003D7C8 File Offset: 0x0003B9C8
        public void ShowEnergyCalibrationView(bool visible)
        {
            if (visible)
            {
                if (this.dcEnergyCalibrationView.IsDisposed)
                {
                    this.dcEnergyCalibrationView = new DCEnergyCalibrationView(this);
                }
                this.dcEnergyCalibrationView.Show(this.dockPanel1);
            }
            else if (!this.dcEnergyCalibrationView.IsDisposed)
            {
                this.dcEnergyCalibrationView.Hide();
            }
        }

        // Token: 0x06000A60 RID: 2656 RVA: 0x0003D850 File Offset: 0x0003BA50
        public void UpdateEnergyCalibrationView()
        {
            if (this.activeDocument.ActiveResultData.DeviceConfig.Guid != null &&
                DeviceConfigManager.GetInstance().DeviceConfigMap.ContainsKey(this.activeDocument.ActiveResultData.DeviceConfig.Guid))
            {
                this.dcEnergyCalibrationView.SetEnergyCalibration(this.activeDocument.ActiveResultData.EnergySpectrum.EnergyCalibration, this.activeDocument.ActiveResultData.DeviceConfig.EnergyCalibration);
            }
            else
            {
                this.dcEnergyCalibrationView.SetEnergyCalibration(this.activeDocument.ActiveResultData.EnergySpectrum.EnergyCalibration, this.activeDocument.ActiveResultData.EnergySpectrum.EnergyCalibration);
            }
        }

        public void UpdateFwhmCalibrationView(bool reset_state = false)
        {
            // (`AMBER276`) кривая FWHM — на той же вкладке, что и шкала энергии
            this.dcEnergyCalibrationView.UpdateFwhmCalibration(reset_state);
        }


        void toolStripMenuItem5_Click(object sender, EventArgs e)
        {
            if (this.dcCountRateView == null || this.dcCountRateView.IsDisposed)
            {
                this.dcCountRateView = new DCCountRateView(this);
            }
            this.dcCountRateView.Show(this.dockPanel1);
            ShowCountsRate();
            ShowDetectorFeature();
        }

        // Token: 0x06000A62 RID: 2658 RVA: 0x0003D8C8 File Offset: 0x0003BAC8
        void measurementResultsRToolStripMenuItem_Click(object sender, EventArgs e)
        {
            // Крестик скрывает панель, сохраняя её настройки и место в раскладке.
            DCResultView dcresultView = this.dcResultViewList.Find(view => view.IsHidden)
                ?? this.dcResultViewList.Find(view => view.Pane?.IsAutoHide == true);
            if (dcresultView == null)
            {
                if (this.dcResultViewList.Count >= 4)
                {
                    dcresultView = this.dcResultViewList[0];
                }
                else
                {
                    dcresultView = new DCResultView(this) { Enabled = this.activeDocument != null };
                    this.dcResultViewList.Add(dcresultView);
                }
            }
            dcresultView.Show(this.dockPanel1);
            // Панель с автосворачиванием раскрывается через выбор активной вкладки DockPanel.
            if (dcresultView.Pane?.IsAutoHide == true)
            {
                this.dockPanel1.ActiveAutoHideContent = dcresultView;
                if (dcresultView.Enabled)
                {
                    dcresultView.Activate();
                }
                else
                {
                    // Без спектра содержимое отключено, но область вкладки может принять фокус.
                    dcresultView.Pane.Focus();
                }
            }
            this.ShowMeasurementResult(false);
        }

        // Token: 0x06000A63 RID: 2659 RVA: 0x0003D924 File Offset: 0x0003BB24
        void editDeviceConfigurationDToolStripMenuItem_Click(object sender, EventArgs e)
        {
            this.ShowDeviceConfigForm(null);
        }

        // Token: 0x06000A64 RID: 2660 RVA: 0x0003D930 File Offset: 0x0003BB30
        void newSpectrumNToolStripMenuItem_Click(object sender, EventArgs e)
        {
            DocEnergySpectrum docEnergySpectrum = this.documentManager.CreateDocument();
            if (docEnergySpectrum != null)
            {
                docEnergySpectrum.DockAreas = DockAreas.Document;
                this.SubscribeDocumentEvent(docEnergySpectrum);
                docEnergySpectrum.Show(this.dockPanel1);
                docEnergySpectrum.SetDefaultHorizontalScale();
                this.ShowMeasurementResult(true);
            }
        }

        // Token: 0x06000A65 RID: 2661 RVA: 0x0003D97C File Offset: 0x0003BB7C
        public DocEnergySpectrum CreateSpectrumFile(string filename)
        {
            DocEnergySpectrum docEnergySpectrum = this.documentManager.CreateDocument(filename);
            if (docEnergySpectrum != null)
            {
                docEnergySpectrum.DockAreas = DockAreas.Document;
                this.SubscribeDocumentEvent(docEnergySpectrum);
                docEnergySpectrum.Show(this.dockPanel1);
                docEnergySpectrum.SetDefaultHorizontalScale();
                this.ShowMeasurementResult(true);
            }
            return docEnergySpectrum;
        }

        // Token: 0x06000A66 RID: 2662 RVA: 0x0003D9CC File Offset: 0x0003BBCC
        void openDataToolStripMenuItem_Click(object sender, EventArgs e)
        {
            OpenFileDialog openFileDialog = new OpenFileDialog();
            openFileDialog.Title = Resources.OpenFileDialogTitle;
            openFileDialog.Filter = WaterfallText.Get("OpenFilter");
            openFileDialog.Multiselect = true;
            openFileDialog.FilterIndex = 1;
            openFileDialog.RestoreDirectory = true;
            if (openFileDialog.ShowDialog() != DialogResult.OK)
            {
                return;
            }
            foreach (string fileName in openFileDialog.FileNames)
            {
                if (OpenWaterfall(fileName)) continue;
                DocEnergySpectrum docEnergySpectrum = this.documentManager.OpenDocument(fileName);
                if (docEnergySpectrum != null)
                {
                    docEnergySpectrum.DockAreas = DockAreas.Document;
                    this.SubscribeDocumentEvent(docEnergySpectrum);
                    this.InitializeDockPanelTheme();
                    docEnergySpectrum.Show(this.dockPanel1);
                    docEnergySpectrum.SetDefaultHorizontalScale();
                    this.ShowMeasurementResult(true);
                }
            }
        }

        // Token: 0x06000A67 RID: 2663 RVA: 0x0003DA18 File Offset: 0x0003BC18
        void OpenExistingDocument(string filename)
        {
            if (OpenWaterfall(filename)) return;
            DocEnergySpectrum docEnergySpectrum = this.documentManager.OpenDocument(filename);
            if (docEnergySpectrum != null)
            {
                docEnergySpectrum.DockAreas = DockAreas.Document;
                this.SubscribeDocumentEvent(docEnergySpectrum);
                docEnergySpectrum.Show(this.dockPanel1);
                docEnergySpectrum.SetDefaultHorizontalScale();
                this.ShowMeasurementResult(true);
            }
        }

        // Token: 0x06000A68 RID: 2664 RVA: 0x0003DA64 File Offset: 0x0003BC64
        void dockPanel1_ActiveDocumentChanged(object sender, EventArgs e)
        {
            DocEnergySpectrum previousDocument = this.activeDocument;
            if (previousDocument != null && previousDocument.PulseDetector != null)
            {
                previousDocument.PulseDetector.PulseView = null;
                previousDocument.PulseDetector.NGPulseView = null;
                previousDocument.PulseDetector.DoUpdatePulseView = false;
            }
            if (previousDocument != null)
            {
                previousDocument.ActiveEnergyCalibration = false;
                previousDocument.Invalidate(true);
            }
            this.activeDocument = this.dockPanel1.ActiveDocument as DocEnergySpectrum;
            this.dcPulseView.PulseView.PulseShape = null;
            this.dcPulseView.NGPulseView.PulseShape = null;
            this.dcPulseView.PulseView.Invalidate();
            this.dcPulseView.NGPulseView.Invalidate();
            if (this.activeDocument != null)
            {
                this.activeDocument.IsActivating = true;
                this.dcControlPanel.ShowDocumentStatus();
                this.dcSampleInfoView.LoadFormContents();
                this.ShowDoseRate();
                this.ShowCountsRate();
                this.ShowDetectorFeature();
                // ⛔ (`fixFsa2`, 07.11.2026) НАБОР НУКЛИДОВ ДОКУМЕНТА — РАНЬШЕ ЛЮБОГО ЗАКАЗЧИКА FSA.
                // Панель пиков ставит общий `NuclideDefinitionManager.ActiveSet` по набору нового
                // документа (`ShowNuclideSetOf`), а набор входит в отпечаток разбора
                // (`FsaAnalysisSession.NuclideSetStamp`) и в снимок счёта (`job.Set`). Окно
                // результата звалось ВЫШЕ этой строки: при открытой вкладке «Результат измерений»
                // и разных наборах у документов оно заказывало разбор нового документа с набором
                // ПРЕЖНЕГО — отпечаток не совпадал с готовым результатом, шёл лишний счёт с чужим
                // набором, а за ним второй, уже со своим (1–2 мин на 2–3 ядрах; проверка экраном
                // 07.11.2026, снимки 20–22; проба `DocSwitchFsaProbe`). Без окна результата первым
                // спрашивал график, уже после набора, — поэтому с панелью пиков счёта не было.
                this.dcPeakDetectionView.ShowPeakDetectionResult();
                this.ShowMeasurementResult(true);
                this.dcControlPanel.Enabled = true;
                this.dcSampleInfoView.Enabled = true;
                this.dcCountRateView.Enabled = true;
                UpdateFwhmCalibrationView(true);
                foreach (DCResultView dcresultView in this.dcResultViewList)
                {
                    dcresultView.Enabled = true;
                }
                this.dcSpectrumListView.Enabled = true;
                this.dcSpectrumListView.ShowSpectrumList(this.activeDocument);
                this.dcPeakDetectionView.Enabled = true;
                UpdateEnergyCalibrationView();
                this.dcEnergyCalibrationView.Enabled = true;
                this.activeDocument.ActiveEnergyCalibration = this.dcEnergyCalibrationView.Visible;
                this.dcFsaReportView.SetDocument(this.activeDocument);
                if (this.activeDocument.PulseDetector != null)
                {
                    this.activeDocument.PulseDetector.PulseView = this.dcPulseView.PulseView;
                    this.activeDocument.PulseDetector.NGPulseView = this.dcPulseView.NGPulseView;
                    this.activeDocument.PulseDetector.DoUpdatePulseView = this.doUpdatePulseView;
                }
                this.AutoSaveStripMenuItem.Checked = this.activeDocument.AutoSave;
                this.RefreshDocumentChart(this.activeDocument);
                this.activeDocument.EnergySpectrumView.RefreshSelectionOverlay();
                this.activeDocument.Invalidate(true);
                this.dockPanel1.Invalidate(true);
            }
            else
            {
                this.dcControlPanel.Enabled = false;
                if (ActiveWaterfall == null) this.dcControlPanel.ShowDocumentStatus();
                this.dcSampleInfoView.Enabled = false;
                this.dcCountRateView.Enabled = false;
                foreach (DCResultView dcresultView2 in this.dcResultViewList)
                {
                    dcresultView2.Enabled = false;
                }
                this.dcSpectrumListView.Enabled = false;
                this.dcPeakDetectionView.Enabled = false;
                this.dcEnergyCalibrationView.Enabled = false;
                this.dcFsaReportView.SetDocument(null);
            }
            BindWaterfall();
            UpdateSaveCommands();
            this.UpdateApplicationTitle();
        }

        // Token: 0x06000A69 RID: 2665 RVA: 0x0003DDA4 File Offset: 0x0003BFA4
        public void ActiveResultDataChanged(int activeResultDataIndex)
        {
            this.dcPulseView.PulseView.PulseShape = null;
            this.dcPulseView.NGPulseView.PulseShape = null;
            this.dcPulseView.PulseView.Invalidate();
            this.dcPulseView.NGPulseView.Invalidate();
            this.activeDocument.ActiveResultDataIndex = activeResultDataIndex;
            this.activeDocument.UpdateEnergySpectrum();
            this.dcControlPanel.ShowDocumentStatus();
            this.dcSampleInfoView.LoadFormContents();
            this.ShowDoseRate();
            this.ShowCountsRate();
            this.ShowDetectorFeature();
            // (`fixFsa2`) тот же порядок, что при смене документа: набор — раньше заказчика FSA
            this.dcPeakDetectionView.ShowPeakDetectionResult();
            this.ShowMeasurementResult(true);
            UpdateEnergyCalibrationView();
            this.activeDocument.ActiveEnergyCalibration = this.dcEnergyCalibrationView.Visible;
            this.dcControlPanel.Enabled = true;
            this.dcSampleInfoView.Enabled = true;
            this.dcCountRateView.Enabled = true;
            UpdateFwhmCalibrationView();
            foreach (DCResultView dcresultView in this.dcResultViewList)
            {
                dcresultView.Enabled = true;
            }
            this.dcSpectrumListView.Enabled = true;
            this.dcFsaReportView.ActiveResultDataChanged();
            this.UpdateApplicationTitle();
            this.RefreshDocumentChart(this.activeDocument);
        }

        // Token: 0x06000A6A RID: 2666 RVA: 0x0003DF18 File Offset: 0x0003C118
        void UpdateApplicationTitle()
        {
            string version = GlobalConfigManager.GetInstance().VersionString;
            if (this.activeDocument != null)
            {
                this.Text = Resources.ApplicationTitle + " " + version + " - " + Path.GetFileName(this.activeDocument.Filename);
                return;
            }
            var waterfall = this.dockPanel1?.ActiveDocument as DocWaterfall;
            this.Text = Resources.ApplicationTitle + " " + version + (waterfall == null ? "" : " - " + waterfall.Text);
        }

        // Token: 0x06000A6B RID: 2667 RVA: 0x0003DF58 File Offset: 0x0003C158
        public void UpdateSampleInfo()
        {
            this.dcSampleInfoView.LoadFormContents();
        }

        // Token: 0x06000A6C RID: 2668 RVA: 0x0003DF68 File Offset: 0x0003C168
        void activeDocument_MeasurementTerminated(object sender, EventArgs e)
        {
            MeasurementController measurementController = sender as MeasurementController;
            DocEnergySpectrum docEnergySpectrum = measurementController?.Document;
            if (docEnergySpectrum != null)
            {
                docEnergySpectrum.UpdateEnergySpectrum();
                if (docEnergySpectrum == this.activeDocument)
                {
                    this.UpdateAllView();
                }
                else
                {
                    this.RefreshDocumentChart(docEnergySpectrum);
                }
            }
            this.dcControlPanel.ShowDocumentStatus();
        }

        // Token: 0x06000A6D RID: 2669 RVA: 0x0003DF78 File Offset: 0x0003C178
        public DeviceConfigForm ShowDeviceConfigForm(DeviceConfigInfo config)
        {
            if (this.deviceConfigForm == null || this.deviceConfigForm.IsDisposed)
            {
                this.deviceConfigForm = new DeviceConfigForm();
                this.deviceConfigForm.StartPosition = FormStartPosition.Manual;
                this.deviceConfigForm.Width = this.globalConfigManager.GlobalConfig.DeviceConfigFormWidth;
                this.deviceConfigForm.Height = this.globalConfigManager.GlobalConfig.DeviceConfigFormHeight;
                if (this.deviceConfigForm.Width < 640)
                {
                    this.deviceConfigForm.Width = 640;
                }
                if (this.deviceConfigForm.Height < 640)
                {
                    this.deviceConfigForm.Height = 640;
                }
                this.deviceConfigForm.Left = base.Left + (base.Width - this.deviceConfigForm.Width) / 2;
                this.deviceConfigForm.Top = base.Top + (base.Height - this.deviceConfigForm.Height) / 2;
                this.deviceConfigForm.Owner = this;
            }
            this.deviceConfigForm.ActiveDeviceConfig = config;
            this.deviceConfigForm.Show();
            this.deviceConfigForm.Activate();
            return this.deviceConfigForm;
        }

        /// <summary>
        /// (`AMBER276`) «Добавить в калибровку» таблицы найденных пиков — второй вход
        /// единой калибровки: пик идёт в ту же таблицу и с той же подгонкой, что щелчок
        /// по спектру (<see cref="DCFwhmCalibrationView.AddDetectedPeak"/>). Прежде здесь
        /// клалась точка калибровки по энергии с целым каналом пика и без FWHM.
        /// </summary>
        public bool AddDetectedPeakToCalibration(Peak peak, double energy)
        {
            return this.dcEnergyCalibrationView.AddDetectedPeak(peak, energy);
        }

        // Token: 0x06000A71 RID: 2673 RVA: 0x0003E230 File Offset: 0x0003C430
        void NuclideDefinitionToolStripMenuItem_Click(object sender, EventArgs e)
        {
            this.ShowNuclideDefinitionForm();
        }

        void NuclideSetToolStripMenuItem_Click(object sender, EventArgs e)
        {
            this.ShowNuclideSetForm();
        }

        void OpenConfigNToolStripMenuItem_Click(object sender, EventArgs e)
        {
            Process.Start("explorer.exe", userDirectoryConfig);
        }

        void NucDB_Click(object sender, EventArgs e)
        {
            ShowNucBaseView();
        }


        void ShowNucBaseView()
        {
            if (this.nucBaseView == null || this.nucBaseView.IsDisposed)
            {
                this.nucBaseView = new NucBase.NucBase(this);
                this.nucBaseView.Show();
            }
            else
            {
                this.nucBaseView.BringToFront();
            }
        }

        public void CallNucBaseSearch(decimal Energy)
        {
            ShowNucBaseView();
            this.nucBaseView.CallSearch(Energy);
        }

        // Token: 0x06000A72 RID: 2674 RVA: 0x0003E23C File Offset: 0x0003C43C
        public NuclideDefinitionForm ShowNuclideDefinitionForm()
        {
            if (this.nuclideDefinitionForm == null || this.nuclideDefinitionForm.IsDisposed)
            {
                this.nuclideDefinitionForm = new NuclideDefinitionForm();
                this.nuclideDefinitionForm.StartPosition = FormStartPosition.Manual;
                this.nuclideDefinitionForm.Left = base.Left + (base.Width - this.nuclideDefinitionForm.Width) / 2;
                this.nuclideDefinitionForm.Top = base.Top + (base.Height - this.nuclideDefinitionForm.Height) / 2;
                this.nuclideDefinitionForm.Owner = this;
            }
            this.nuclideDefinitionForm.Show();
            this.nuclideDefinitionForm.Activate();
            return this.nuclideDefinitionForm;
        }

        public void ShowNuclideSetForm()
        {
            NuclideSetForm form = new NuclideSetForm(this);
            form.ShowDialog();
        }

        // Token: 0x06000A73 RID: 2675 RVA: 0x0003E2F4 File Offset: 0x0003C4F4
        Rectangle GetTotalBound()
        {
            int num = 0;
            int num2 = 0;
            int num3 = 0;
            int num4 = 0;
            foreach (Screen screen in Screen.AllScreens)
            {
                int x = screen.Bounds.X;
                int y = screen.Bounds.Y;
                int num5 = screen.Bounds.X + screen.Bounds.Width;
                int num6 = screen.Bounds.Y + screen.Bounds.Height;
                if (x < num)
                {
                    num = x;
                }
                if (y < num3)
                {
                    num3 = y;
                }
                if (num2 < num5)
                {
                    num2 = num5;
                }
                if (num4 < num6)
                {
                    num4 = num6;
                }
            }
            Rectangle result = new Rectangle(num, num3, num2 - num, num4 - num3);
            return result;
        }

        // Token: 0x06000A74 RID: 2676 RVA: 0x0003E3E0 File Offset: 0x0003C5E0
        void closeDataCToolStripMenuItem_Click(object sender, EventArgs e)
        {
            this.CloseActiveDocument();
        }

        void CloseAllToolStripMenuItem_Click(object sender, EventArgs e)
        {
            int docCount = this.dockPanel1.DocumentsCount;
            for (int i = 1; i <= docCount; i++)
            {
                // (`AMBER201`, мелочь 2.17, 05.10.2026) «Отмена» на вопросе о
                // сохранении (или отказ сохранения) прерывает «Закрыть все»:
                // прежде цикл шёл дальше и закрывал остальные документы.
                if (!this.CloseActiveDocument())
                {
                    break;
                }
            }
        }

        void CombineSpectrasToolStripMenuItem_Click(object sender, EventArgs e)
        {
            if (this.activeDocument == null)
            {
                // (П319, Н6) заголовок и значок — у окна без них пустая строка заголовка.
                MessageBox.Show(Resources.CombineEmptySpectrum, Resources.NotificationDialogTitle, MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            OpenFileDialog openFileDialog = new OpenFileDialog();
            openFileDialog.Title = Resources.OpenFileDialogTitle;
            openFileDialog.Filter = Resources.SpectrumFileFilter;
            openFileDialog.FilterIndex = 1;
            openFileDialog.RestoreDirectory = true;
            if (openFileDialog.ShowDialog() != DialogResult.OK)
            {
                return;
            }
            DocumentManager combinedDocManager = new DocumentManager();
            DocEnergySpectrum combinedSpectrum = combinedDocManager.OpenDocument(openFileDialog.FileName);
            if (combinedSpectrum == null)
            {
                // OpenDocument returns null on a broken file or when the user declines
                // the calibration-fix prompt; CombineWith would NRE on it.
                return;
            }
            SpectrumAriphmetics sa = new SpectrumAriphmetics(this.activeDocument);
            DocEnergySpectrum combined = sa.CombineWith(combinedSpectrum);
            sa.Dispose();
            if (combined == null)
            {
                // (П319, Н18) отказ (разное число каналов): сложения не было, окно
                // отказа уже показано — документ не помечается изменённым.
                return;
            }
            this.activeDocument = combined;
            this.activeDocument.Dirty = true;
            this.UpdateAllView();
            this.UpdateDetectedPeakView();
        }

        /// <summary>
        /// «Спектр → Изменить число каналов»: новый документ со спектром (и фоном)
        /// в <paramref name="newChan"/> каналах.
        ///
        /// ⛔ (П319, 15.10.2026; находка П312 Н5) СПЕКТРЫ СЧИТАЮТСЯ ДО
        /// <c>CreateDocument</c>. Прежде документ создавался первым, а число
        /// каналов 2 000 000 000 роняло <c>new EnergySpectrum</c> в
        /// <c>OutOfMemoryException</c> («Измерения массива превысили
        /// поддерживаемый диапазон») — окно необработанного исключения, а после
        /// «Продолжить» пустая вкладка «Новый файл (1)». Теперь нехватка памяти
        /// на новый массив — отказ тем же текстом, что у неверного числа
        /// каналов, и документа нет. Верхней границы числа каналов здесь нет
        /// нарочно: какой она должна быть — вопрос Amber (П312, «Ждут решения»,
        /// п. 2); ловится только то, что выделить нельзя.
        /// </summary>
        /// <returns>false — отказ (документ не создан).</returns>
        bool ConcatSpectrums(DocEnergySpectrum docEnergySpectrum, int newChan)
        {
            EnergySpectrum newSpectrum;
            EnergySpectrum newBackground = null;
            FwhmCalibration fwhmCalibration;
            try
            {
                newSpectrum = ResampleSpectrum(docEnergySpectrum.ActiveResultData.EnergySpectrum, newChan);
                if (docEnergySpectrum.ActiveResultData.BackgroundEnergySpectrum != null)
                {
                    newBackground = ResampleSpectrum(docEnergySpectrum.ActiveResultData.BackgroundEnergySpectrum, newChan);
                }
                // FwhmCalibration can be null (DefaultCalibration may fail) - guard the NRE.
                fwhmCalibration = docEnergySpectrum.ActiveResultData.FwhmCalibration != null
                    ? docEnergySpectrum.ActiveResultData.FwhmCalibration.RecalcWithNewChannelNum(docEnergySpectrum.ActiveResultData.EnergySpectrum.NumberOfChannels, newChan)
                    : null;
            }
            catch (OverflowException)
            {
                AppUi.Report(Resources.ERRChannelLimit, Resources.ErrorDialogTitle, MessageBoxIcon.Error);
                return false;
            }
            catch (OutOfMemoryException)
            {
                // Выделение одного массива не прошло — куча цела, прежний документ не тронут.
                MessageBox.Show(Resources.ERRChanNumber, Resources.ErrorDialogTitle, MessageBoxButtons.OK, MessageBoxIcon.Exclamation);
                return false;
            }

            if (!CreateDocument()) return false; // `AMBER201`: документ не создан — не писать в прежний
            this.activeDocument.ActiveResultData.EnergySpectrum = newSpectrum;

            this.activeDocument.ActiveResultData.DeviceConfigReference = null;
            this.activeDocument.ActiveResultData.DeviceConfig = new DeviceConfigInfo();
            if (newBackground != null)
            {
                this.activeDocument.ActiveResultData.BackgroundEnergySpectrum = newBackground;
                this.activeDocument.ActiveResultData.BackgroundSpectrumFile = docEnergySpectrum.ActiveResultData.BackgroundSpectrumFile;
            }
            this.activeDocument.ActiveResultData.ResultDataStatus = docEnergySpectrum.ActiveResultData.ResultDataStatus.Clone();
            this.activeDocument.ActiveResultData.PresetTime = docEnergySpectrum.ActiveResultData.PresetTime;
            this.activeDocument.ActiveResultData.EndTime = docEnergySpectrum.ActiveResultData.EndTime;
            this.activeDocument.ActiveResultData.PulseCollection = docEnergySpectrum.ActiveResultData.PulseCollection.Clone();
            this.activeDocument.ActiveResultData.SampleInfo = docEnergySpectrum.ActiveResultData.SampleInfo.Clone(); // `AMBER201` 2.14: своя карточка пробы — масса и объём новой правкой не меняют исходный документ
            this.activeDocument.ActiveResultData.StartTime = docEnergySpectrum.ActiveResultData.StartTime;
            this.activeDocument.ActiveResultData.FwhmCalibration = fwhmCalibration;
            this.activeDocument.Dirty = true;
            this.UpdateAllView();
            return true;
        }

        /// <summary>
        /// Спектр в <paramref name="newChan"/> каналах: меньше — сложение соседних
        /// (<see cref="SpectrumAriphmetics.ConcatSpectrum"/>), больше — раскладка
        /// (<see cref="SpectrumAriphmetics.RestoreSpectrum"/>); правило выбора то же,
        /// что стояло в <see cref="ConcatSpectrums"/> отдельно у спектра и фона.
        /// </summary>
        static EnergySpectrum ResampleSpectrum(EnergySpectrum source, int newChan)
        {
            return newChan < source.NumberOfChannels
                ? SpectrumAriphmetics.ConcatSpectrum(source, newChan)
                : SpectrumAriphmetics.RestoreSpectrum(source, newChan);
        }

        void NormalizeSpectrum(DocEnergySpectrum docEnergySpectrum)
        {
            // Кривую больше не выбирают отдельным диалогом из наборов зон: она
            // своя у спектра, её выбирают в панели измерения. Спрашивать здесь
            // второй раз значило бы позволить поделить спектр на одну кривую, а
            // активность в нём считать по другой.
            EfficiencyConfigData efficiency = docEnergySpectrum.ActiveResultData.Efficiency;
            // (`AMBER34`, П79 15.09.2026) Причина отказа — словами и та же, что у
            // режима показа (`SpectrumAriphmetics.NormalizeRefusal`): кривая не
            // выбрана, меньше двух точек, отвергнута точкой выше единицы,
            // сцена поля (см²; деление int-спектра обнуляет малые каналы).
            // Прежде здесь на ЛЮБУЮ из них стояло «кривая не выбрана … взято
            // сохранённое значение» — текст про K зоны, не про нормировку.
            string refusal = SpectrumAriphmetics.NormalizeRefusal(efficiency);
            if (refusal != null)
            {
                AppUi.Report(refusal, Resources.ErrorDialogTitle, MessageBoxIcon.Information);
                return;
            }

            EnergySpectrum foreground, background = null;
            try
            {
                foreground = SpectrumAriphmetics.NormalizeSpectrum(docEnergySpectrum.ActiveResultData.EnergySpectrum, efficiency);
                var original = docEnergySpectrum.ActiveResultData.BackgroundEnergySpectrum;
                if (original != null && original.MeasurementTime != 0)
                    background = SpectrumAriphmetics.NormalizeSpectrum(original, efficiency);
            }
            catch (OverflowException)
            {
                AppUi.Report(Resources.ERRChannelLimit, Resources.ErrorDialogTitle, MessageBoxIcon.Error);
                return;
            }
            if (!CreateDocument()) return; // `AMBER201`: документ не создан — не писать в прежний
            this.activeDocument.ActiveResultData.EnergySpectrum = foreground;
            this.activeDocument.ActiveResultData.DeviceConfigReference = null;
            this.activeDocument.ActiveResultData.DeviceConfig = new DeviceConfigInfo();
            if (background != null)
            {
                this.activeDocument.ActiveResultData.BackgroundEnergySpectrum = background;
                this.activeDocument.ActiveResultData.BackgroundSpectrumFile = docEnergySpectrum.ActiveResultData.BackgroundSpectrumFile;
            }
            this.activeDocument.ActiveResultData.ResultDataStatus = docEnergySpectrum.ActiveResultData.ResultDataStatus.Clone();
            this.activeDocument.ActiveResultData.PresetTime = docEnergySpectrum.ActiveResultData.PresetTime;
            this.activeDocument.ActiveResultData.EndTime = docEnergySpectrum.ActiveResultData.EndTime;
            this.activeDocument.ActiveResultData.PulseCollection = docEnergySpectrum.ActiveResultData.PulseCollection.Clone();
            this.activeDocument.ActiveResultData.SampleInfo = docEnergySpectrum.ActiveResultData.SampleInfo.Clone(); // `AMBER201` 2.14: своя карточка пробы — масса и объём новой правкой не меняют исходный документ
            this.activeDocument.ActiveResultData.StartTime = docEnergySpectrum.ActiveResultData.StartTime;


            this.activeDocument.Dirty = true;
            this.UpdateAllView();
        }

        // Token: 0x06000A75 RID: 2677 RVA: 0x0003E3E8 File Offset: 0x0003C5E8
        /// <returns>false — документа нет или закрытие отменено (`AMBER201`, 2.17).</returns>
        bool CloseActiveDocument()
        {
            var waterfall = this.dockPanel1.ActiveDocument as DocWaterfall;
            if (waterfall != null)
            {
                waterfall.Close();
                return waterfall.IsDisposed || waterfall.DockPanel == null;
            }
            if (this.activeDocument != null)
            {
                if (this.ConfirmSaveDocument(this.activeDocument))
                {
                    if (!this.StopRecordingOrTesting(this.activeDocument, true))   // the user closes the document
                    {
                        return false;   // the program began to close during that Stop: it tears everything down itself
                    }
                    this.DestroyVCPThreads(this.activeDocument);
                    this.DestroyRCThreads(this.activeDocument);
                    this.DestroyObsidianThreads(this.activeDocument);
                    this.UnsubscribeDocumentEvent(this.activeDocument);
                    this.documentManager.CloseDocument(this.activeDocument);
                    return true;
                }
            }
            return false;
        }

        // Token: 0x06000A76 RID: 2678 RVA: 0x0003E440 File Offset: 0x0003C640
        public void CloseDocument(string filename, bool force)
        {
            foreach (DocEnergySpectrum docEnergySpectrum in this.documentManager.DocumentList)
            {
                if (docEnergySpectrum.Filename == filename)
                {
                    if (!this.StopRecordingOrTesting(docEnergySpectrum, true))   // the user closes the document
                    {
                        return;   // the program began to close during that Stop: it tears everything down itself
                    }
                    this.DestroyVCPThreads(docEnergySpectrum);
                    this.DestroyRCThreads(docEnergySpectrum);
                    this.DestroyObsidianThreads(docEnergySpectrum);
                    if (force || this.ConfirmSaveDocument(docEnergySpectrum))
                    {
                        this.UnsubscribeDocumentEvent(docEnergySpectrum);
                        this.documentManager.CloseDocument(docEnergySpectrum);
                        break;
                    }
                    break;
                }
            }
        }

        // Token: 0x06000A77 RID: 2679 RVA: 0x0003E4DC File Offset: 0x0003C6DC
        bool ConfirmSaveDocument(DocEnergySpectrum doc)
        {
            bool discarded;
            return this.ConfirmSaveDocument(doc, out discarded);
        }

        /// <summary>
        /// То же, и сверх того — ответил ли человек «Нет» (правки отброшены,
        /// пометка Dirty снята без сохранения). Нужно закрытию программы
        /// (`AMBER178`): при отменённом закрытии пометку надо вернуть.
        /// </summary>
        bool ConfirmSaveDocument(DocEnergySpectrum doc, out bool discarded)
        {
            discarded = false;
            foreach (ResultData result in doc.ResultDataFile.ResultDataList)
            {
                ResultDataStatus status = result.ResultDataStatus;
                if ((status.AudioStartCleanupPending || status.AudioStopRequestedAt.HasValue
                    || result.MeasurementController?.DeferredStopPending == true)
                    && !result.MeasurementController.TryStopRecording(true))
                {
                    return false;
                }
            }
            if (doc.Dirty)
            {
                DialogResult dialogResult = MessageBox.Show(string.Format(BecquerelMonitor.Properties.Resources.MSGFileOverwriteConfirmation, Path.GetFileName(doc.Filename)), BecquerelMonitor.Properties.Resources.ConfirmationDialogTitle, MessageBoxButtons.YesNoCancel, MessageBoxIcon.Exclamation);
                if (dialogResult == DialogResult.Cancel)
                {
                    return false;
                }
                if (dialogResult == DialogResult.Yes)
                {
                    if (!doc.IsNamed)
                    {
                        if (!this.documentManager.SaveDocumentWithName(doc))
                        {
                            return false;
                        }
                    }
                    else if (!this.documentManager.SaveDocument(doc))
                    {
                        return false;
                    }
                }
                else
                {
                    discarded = true;
                }
                doc.Dirty = false;
            }
            return true;
        }

        bool ConfirmSaveUnnamedDocument(DocEnergySpectrum doc)
        {
            if (!doc.IsNamed)
            {
                DialogResult dialogResult = MessageBox.Show(string.Format(BecquerelMonitor.Properties.Resources.MSGFileOverwriteConfirmation, Path.GetFileName(doc.Filename)), BecquerelMonitor.Properties.Resources.ConfirmationDialogTitle, MessageBoxButtons.YesNoCancel, MessageBoxIcon.Exclamation);
                if (dialogResult == DialogResult.Cancel || dialogResult == DialogResult.No)
                {
                    return false;
                }
                if (dialogResult == DialogResult.Yes)
                {
                    if (!this.documentManager.SaveDocumentWithName(doc))
                    {
                        return false;
                    }
                }
            }
            return true;
        }

        public bool setAutosaveToDocument(DocEnergySpectrum doc)
        {
            if (globalConfig.AutosaveDefaultPolicy)
            {
                doc.AutoSave = this.ConfirmSaveUnnamedDocument(doc);
                if (!doc.AutoSave) MessageBox.Show(Resources.AutoSaveExclamationText, Resources.AutoSaveExclamationTitle, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            else
            {
                doc.AutoSave = globalConfig.AutosaveDefaultPolicy;
            }
            AutoSaveStripMenuItem.Checked = doc.AutoSave;
            return doc.AutoSave;
        }

        // Token: 0x06000A78 RID: 2680 RVA: 0x0003E564 File Offset: 0x0003C764
        // manual: a person closes the document (a joined AtomSpectra acquisition may ask); false: the program closes (no question).
        // false: the program began to close during one of these Stops (its question was open, a modal loop) - the caller goes no further,
        // MainForm_FormClosing has torn the documents and the devices down
        bool StopRecordingOrTesting(DocEnergySpectrum doc, bool manual)
        {
            bool closing = MainForm.ApplicationClosing;
            // Stop ALL recording spectra of the document, not only the active one:
            // multi-recording is a normal state (OnTimer services every recording
            // ResultData), but stop/close/delete only handled ActiveResultData.
            foreach (ResultData resultData in doc.ResultDataFile.ResultDataList)
            {
                if (resultData.ResultDataStatus.NeedsDeviceStop && resultData.MeasurementController != null)
                {
                    if (!resultData.MeasurementController.TryStopRecording(manual))
                    {
                        return false;
                    }
                    if (MainForm.ApplicationClosing && !closing)
                    {
                        return false;
                    }
                }
            }
            return true;
        }

        // Token: 0x06000A79 RID: 2681 RVA: 0x0003E5A8 File Offset: 0x0003C7A8
        async void saveDataSToolStripMenuItem_Click(object sender, EventArgs e)
        {
            if (ActiveWaterfall != null) await SaveWaterfallAsync(ActiveWaterfall, null);
            else this.SaveActiveDocument();
        }

        void AutoSaveStripMenuItem_Click(object sender, EventArgs e)
        {
            if (this.activeDocument != null)
            {
                if (this.activeDocument.AutoSave)
                {
                    this.activeDocument.AutoSave = false;
                } else
                {
                    this.activeDocument.AutoSave = this.SaveActiveDocument();
                }
            }
        }

        public bool SaveActiveDocument()
        {
            if (SaveDocument(this.activeDocument))
            {
                this.dcSampleInfoView.SaveFormContents();
                this.dcControlPanel.ShowDocumentStatus();
                this.UpdateApplicationTitle();
                return true;
            }
            this.UpdateApplicationTitle();
            return false;
        }

        // Token: 0x06000A7B RID: 2683 RVA: 0x0003E624 File Offset: 0x0003C824
        public bool SaveDocument(DocEnergySpectrum doc)
        {
            if (doc != null)
            {
                //this.StopRecordingOrTesting(doc);
                //this.DestroyVCPThreads(doc);
                if (!doc.IsNamed)
                {
                    return this.documentManager.SaveDocumentWithName(doc);
                }
                return this.documentManager.SaveDocument(doc);
            }
            return false;
        }

        // Token: 0x06000A7C RID: 2684 RVA: 0x0003E660 File Offset: 0x0003C860
        async void saveDataAsRToolStripMenuItem_Click(object sender, EventArgs e)
        {
            var doc = ActiveWaterfall;
            if (doc == null) this.SaveDocumentWithName();
            else if (doc.CanSave)
            {
                string path = dcControlPanel.ChooseWaterfallRecordFile(doc.SourcePath, true);
                if (path != null && doc == ActiveWaterfall) await SaveWaterfallAsync(doc, path);
            }
        }

        // Token: 0x06000A7D RID: 2685 RVA: 0x0003E668 File Offset: 0x0003C868
        public void SaveDocumentWithName()
        {
            if (this.activeDocument != null)
            {
                this.documentManager.SaveDocumentWithName(this.activeDocument);
                this.dcControlPanel.ShowDocumentStatus();
            }
            this.UpdateApplicationTitle();
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        static extern short VkKeyScan(char ch);

        static bool IsRussianMeasurementKey(ref Message msg, Keys keyData)
        {
            // On the Russian layout М shares the V key. Keep Ctrl+V for paste in editors.
            if (keyData != (Keys.Control | Keys.V) || VkKeyScan('м') != (short)Keys.V) return false;
            var target = Control.FromChildHandle(msg.HWnd);
            if (target is ComboBox combo) return combo.DropDownStyle == ComboBoxStyle.DropDownList;
            return target != null && !(target is TextBoxBase || target is UpDownBase || target is DataGridView);
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            // A spectrum may become dirty after the last menu or tab change.
            if (keyData == (Keys.Control | Keys.S)) UpdateSaveCommands();

            bool start = keyData == startMeasurementSToolStripMenuItem.ShortcutKeys ||
                IsRussianMeasurementKey(ref msg, keyData);
            if (start || keyData == stopMeasurementTToolStripMenuItem.ShortcutKeys)
            {
                UpdateMeasurementCommands();
                var command = start ? startMeasurementSToolStripMenuItem : stopMeasurementTToolStripMenuItem;
                if (command.Enabled) command.PerformClick();
                // Do not pass a disabled Ctrl+M through to the graph's M (zoom).
                return true;
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        void UpdateMeasurementCommands()
        {
            var status = MeasurementDocument?.ActiveResultData?.ResultDataStatus;
            startMeasurementSToolStripMenuItem.Enabled = activeDocument != null
                ? status?.Recording == false
                : ActiveWaterfall?.CanStartRecording == true;
            stopMeasurementTToolStripMenuItem.Enabled = status?.NeedsDeviceStop == true;
        }

        internal void UpdateSaveCommands()
        {
            bool recorded = ActiveWaterfall?.CanSave == true;
            saveDataSToolStripMenuItem.Enabled = recorded || activeDocument?.Dirty == true;
            saveDataAsRToolStripMenuItem.Enabled = recorded || activeDocument != null;
        }

        // Token: 0x06000A7E RID: 2686 RVA: 0x0003E698 File Offset: 0x0003C898
        void fileFToolStripMenuItem_DropDownOpening(object sender, EventArgs e)
        {
            UpdateSaveCommands();
            this.closeDataCToolStripMenuItem.Enabled = this.dockPanel1.ActiveDocument != null;
            this.CloseAllToolStripMenuItem.Enabled = this.dockPanel1.DocumentsCount > 0;
            this.CombineSpectrasToolStripMenuItem.Enabled = activeDocument?.ActiveResultData?.ResultDataStatus.NeedsDeviceStop == false;
            this.exportReportMenuItem.Enabled = this.activeDocument?.ActiveResultData?.EnergySpectrum != null;
        }

        // Token: 0x06000A7F RID: 2687 RVA: 0x0003E700 File Offset: 0x0003C900
        void spectrumSToolStripMenuItem_DropDownOpening(object sender, EventArgs e)
        {
            UpdateMeasurementCommands();
            if (this.activeDocument == null)
            {
                this.newSpectrumNToolStripMenuItem1.Enabled = false;
                this.deleteDToolStripMenuItem.Enabled = false;
                this.addFromExistingFileFToolStripMenuItem.Enabled = false;
                this.clearDataCToolStripMenuItem.Enabled = false;
                this.ConcatSpectrumsStripMenuItem.Enabled = false;
                this.CutoffStripMenuItem.Enabled = false;
                this.NormalizeSpectrumStripMenuItem.Enabled = false;
                this.ApplyDeadTimeCorrectionStripMenuItem.Enabled = false;
                this.AutoSaveStripMenuItem.Enabled = false;
                this.exportToFileStripMenuItem.Enabled = false;
                this.exportBgToolStripMenuItem.Enabled = false;
                this.hardSubtractToolStripMenuItem.Enabled = false;
                return;
            }
            bool enabled = this.activeDocument.ResultDataFile.ResultDataList.Count < this.globalConfigManager.MaximumSpectrumPerFile;
            this.newSpectrumNToolStripMenuItem1.Enabled = enabled;
            this.addFromExistingFileFToolStripMenuItem.Enabled = enabled;
            this.CombineSpectrasToolStripMenuItem.Enabled = enabled && activeDocument?.ActiveResultData?.ResultDataStatus.NeedsDeviceStop == false;
            this.ConcatSpectrumsStripMenuItem.Enabled = enabled;
            this.CutoffStripMenuItem.Enabled = enabled;
            this.NormalizeSpectrumStripMenuItem.Enabled = enabled && this.activeDocument.ActiveResultData.DeviceConfigReference?.Guid != null;
            this.ApplyDeadTimeCorrectionStripMenuItem.Enabled = enabled &&
                this.activeDocument.ActiveResultData.EnergySpectrum.MeasurementTime > 0 &&
                this.activeDocument.ActiveResultData.EnergySpectrum.TotalPulseCount > 0;
            this.AutoSaveStripMenuItem.Enabled = enabled;
            this.AutoSaveStripMenuItem.Checked = this.activeDocument.AutoSave;
            this.exportToFileStripMenuItem.Enabled = enabled;
            this.exportBgToolStripMenuItem.Enabled = this.activeDocument.ActiveResultData.BackgroundEnergySpectrum != null;
            this.hardSubtractToolStripMenuItem.Enabled = this.activeDocument.ActiveResultData.BackgroundEnergySpectrum != null;
        }

        // Token: 0x06000A80 RID: 2688 RVA: 0x0003E7E4 File Offset: 0x0003C9E4
        void versionInfoAToolStripMenuItem_Click(object sender, EventArgs e)
        {
            new AboutForm
            {
                Owner = this
            }.ShowDialog();
        }

        /// <summary>
        /// Подпись и доступность пункта «Показать журнал».
        ///
        /// ⛔ `A15`, вторая половина. Журнал заведён (<see cref="AppLog"/>), но до
        /// этой правки человек не знал, ГДЕ он лежит, и найти его не мог — то
        /// есть болезнь «у отказа нет читателя» осталась ровно там, ради чего
        /// строка и заводилась.
        ///
        /// Подпись ставится кодом, а не <c>resources.ApplyResources</c>: строка
        /// живёт в паре <c>Properties/Resources.resx</c> / <c>.ru.resx</c>, а
        /// культура выбрана выше по конструктору, ДО <c>InitializeComponent</c>.
        /// Смена языка в приложении требует перезапуска
        /// (<c>RestartRequiredMessage</c>), поэтому разового вызова достаточно.
        ///
        /// Пустой <see cref="AppLog.Path"/> — признак того, что журнал завести
        /// не удалось; пункт на нём гаснет, а не лжёт пустым окном проводника.
        /// </summary>
        void InitializeAppLogMenuItem()
        {
            if (this.showLogToolStripMenuItem == null)
            {
                return;
            }
            this.showLogToolStripMenuItem.Text = Resources.MenuShowLog;
            this.showLogToolStripMenuItem.Enabled = !string.IsNullOrEmpty(AppLog.Path);
        }

        /// <summary>
        /// Показать журнал в проводнике.
        ///
        /// ⚠ Открывается КАТАЛОГ с выделенным файлом, а не сам файл: у
        /// <c>.log</c> может не быть обработчика вовсе, а рядом лежит
        /// подрезанный <c>becqmoni.log.1</c>, который человеку тоже нужен.
        ///
        /// ⚠ Отказ НАЗЫВАЕТСЯ, как это делает <c>AboutForm.OpenLink</c>
        /// (закрытая `A14`), а не глотается пустым <c>catch</c>: щелчок, после
        /// которого не произошло ничего, — это ровно та беда, что чинится.
        /// </summary>
        void showLogToolStripMenuItem_Click(object sender, EventArgs e)
        {
            string path = AppLog.Path;
            if (string.IsNullOrEmpty(path))
            {
                return;
            }
            try
            {
                Process.Start("explorer.exe", "/select,\"" + path + "\"");
            }
            catch (Exception ex)
            {
                AppUi.Report(string.Format(Resources.ERROpenLogFailure, path, ex.Message),
                    Resources.ErrorDialogTitle, MessageBoxIcon.Exclamation);
            }
        }

        /// <summary>
        /// Хвост строки состояния: то, чем прибор ОБЪЯСНЯЕТ отсутствие данных.
        ///
        /// ⛔ `A15`, разряд 1, два места в ПУТИ ИЗМЕРЕНИЯ —
        /// <c>RadiaCodeIn</c> «Spectrum polling exception» и близнец у
        /// <c>ObsidianIn</c>. Окно там поднимать нельзя (закрытая `S100`), а
        /// молчания достаточно, чтобы человек час собирал пустой спектр:
        /// состояние в строке уже меняется на «Reconnecting», но ПРИЧИНЫ в нём
        /// нет, и постоянный отказ выглядит как мгновенная заминка.
        ///
        /// Место выбрано то, где слово уже стоит и обновляется каждые 200 мс, —
        /// середина строки состояния (<see cref="SetStatusTextCenter"/>).
        /// Пустая строка возвращается, когда прибора нет или он молчит без
        /// отказа, — тогда строка состояния остаётся прежней.
        /// </summary>
        internal static string DeviceFailureTail(string failure)
        {
            if (string.IsNullOrEmpty(failure))
            {
                return string.Empty;
            }
            return " — " + string.Format(Resources.ERRDeviceNoData, failure);
        }

        /// <summary>
        /// Тот же хвост, но по спектру: находит ЖИВОЙ экземпляр прибора этого
        /// спектра и спрашивает его о последнем отказе.
        ///
        /// ⚠ Спрашивается <c>GetFailure</c>, а не <c>getInstance</c>: фабрика
        /// СОЗДАЁТ экземпляр, если его нет, а звать её из таймера отрисовки
        /// каждые 200 мс — значит поднимать прибору потоки BLE на пустом месте.
        /// </summary>
        internal static string DeviceFailureTail(ResultData resultData)
        {
            if (resultData == null || resultData.DeviceConfig == null)
            {
                return string.Empty;
            }
            string guid = resultData.DeviceConfig.Guid;
            if (string.IsNullOrEmpty(guid))
            {
                return string.Empty;
            }
            if (resultData.DeviceConfig.InputDeviceConfig is RadiaCodeDeviceConfig)
            {
                return DeviceFailureTail(RadiaCodeIn.GetFailure(guid));
            }
            if (resultData.DeviceConfig.InputDeviceConfig is ObsidianDeviceConfig)
            {
                return DeviceFailureTail(ObsidianIn.GetFailure(guid));
            }
            return string.Empty;
        }

        /// <summary>
        /// ⛔ `AMBER166` (05.10.2026, решение Amber вопросником: «Статус «порт
        /// потерян» (Рекомендую)»). Надпись «порт потерян» для спектра
        /// AtomSpectra; пустая строка — порт на месте, экземпляра нет или
        /// прибор не AtomSpectra. Набор при этом НЕ останавливается: поток
        /// чтения сам переоткрывает порт, и надпись снимается по его возврату.
        ///
        /// ⚠ Спрашивается <c>IsPortLost</c>, а не <c>getInstance</c> — по той
        /// же причине, что у <see cref="DeviceFailureTail(ResultData)"/>.
        /// </summary>
        internal static string AtomSpectraPortLostText(ResultData resultData)
        {
            if (resultData == null || resultData.DeviceConfig == null)
            {
                return string.Empty;
            }
            AtomSpectraDeviceConfig config = resultData.DeviceConfig.InputDeviceConfig as AtomSpectraDeviceConfig;
            if (config == null || string.IsNullOrEmpty(resultData.DeviceConfig.Guid)) return string.Empty;
            var input = AtomSpectraVCPIn.tryGetInstance(resultData.DeviceConfig.Guid);
            if (input == null) return string.Empty;
            if (input.PortLost) return string.Format(Resources.ERRAtomSpectraPortLost, config.ComPortName);
            if (resultData.ResultDataStatus.Recording &&
                resultData.MeasurementController?.DeviceController is AtomSpectraDeviceController vcp && vcp.UpdatesPaused)
                return string.Format(Resources.ERRVcpUpdatesPaused, config.ComPortName);
            return input.SnapshotRejected && resultData.ResultDataStatus.Recording
                ? string.Format(Resources.ERRAtomSpectraSnapshot, config.ComPortName) : string.Empty;
        }

        // `AMBER166`: стоит ли сейчас в середине строки состояния надпись
        //   «порт потерян» — чтобы снять её ровно один раз, по возврату порта,
        //   и не трогать середину строки, когда порта никто не терял.
        bool atomSpectraPortLostShown;

        void ShowAtomSpectraPortState(ResultData resultData)
        {
            string lost = AtomSpectraPortLostText(resultData);
            if (lost.Length > 0)
            {
                SetStatusTextCenter(lost, false);
                this.atomSpectraPortLostShown = true;
                return;
            }
            if (!this.atomSpectraPortLostShown)
            {
                return;
            }
            this.atomSpectraPortLostShown = false;
            if (resultData != null && resultData.DetectorFeature != null)
            {
                SetStatusTextCenter(String.Format(Resources.TemperatureStr, resultData.DetectorFeature), true);
            }
            else
            {
                ClearStatusTextCenter(true);
            }
        }

        void UpdatesAToolStripMenuItem_Click(object sender, EventArgs e)
        {
            ApplicationDeployment deployment;
            UpdateCheckInfo info;
            try
            {
                deployment = ApplicationDeployment.CurrentDeployment;
                info = deployment.CheckForDetailedUpdate();
            }
            catch
            {
                MessageBox.Show(Resources.ERRUpdateApp, Resources.NotificationDialogTitle, MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            if (!info.UpdateAvailable)
            {
                ShowNoNewVersion();
                return;
            }
            if (MessageBox.Show(String.Format(Resources.MSGUpdateLong, info.AvailableVersion.ToString()),
                Resources.MSGUpdateShort, MessageBoxButtons.OKCancel) != DialogResult.OK)
                return;

            InstallUpdate(deployment.Update);
        }

        static void ShowNoNewVersion()
        {
            MessageBox.Show(String.Format(Resources.MSGNoNewVersion, Package.GetInstance().PackageVersion),
                Resources.NotificationDialogTitle, MessageBoxButtons.OK, MessageBoxIcon.Information);
        }

        internal bool RestartAfterUpdate { get; private set; }

        void InstallUpdate(Func<bool> update)
        {
            bool installed;
            try
            {
                installed = update();
            }
            catch (Exception ex)
            {
                MessageBox.Show(String.Format(Resources.ERRUpdateExc, ex.Message),
                    Resources.ErrorDialogTitle, MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }
            if (!installed)
            {
                ShowNoNewVersion();
                return;
            }

            try
            {
                if (MessageBox.Show(Resources.MSGRestartNeeded, Resources.MSGUpdateShort,
                    MessageBoxButtons.OKCancel) != DialogResult.OK)
                    return;

                // Restart enumerates OpenForms while FormClosing restores dock panels.
                // Use the normal MDI close first. A cancelled Close leaves the form alive.
                Close();
                RestartAfterUpdate = IsDisposed;
            }
            catch (Exception ex)
            {
                Program.ReportRestartError(ex);
            }
        }

        // Token: 0x06000A81 RID: 2689 RVA: 0x0003E80C File Offset: 0x0003CA0C
        void cSVCToolStripMenuItem_Click(object sender, EventArgs e)
        {
            if (this.activeDocument != null)
            {
                this.documentManager.ExportDocumentToCsv(this.activeDocument);
            }
        }

        void ECSVToolStripMenuItem_Click(object sender, EventArgs e)
        {
            if (this.activeDocument != null)
            {
                this.documentManager.ExportDocumentToECSV(this.activeDocument,
                    this.activeDocument.EnergySpectrumView.BackgroundMode,
                    this.activeDocument.EnergySpectrumView.SmoothingMethod);
            }
        }

        // Token: 0x06000A82 RID: 2690 RVA: 0x0003E82C File Offset: 0x0003CA2C
        void SubscribeDocumentEvent(DocEnergySpectrum doc)
        {
            if (doc == null)
            {
                return;
            }
            doc.FormClosing += this.DocEnergySpectrum_FormClosing;
            doc.FormClosed += this.DocEnergySpectrum_FormClosed;
            doc.SaveDocument += this.DocEnergySpectrum_SaveDocument;
            doc.CloseDocument += this.DocEnergySpectrum_CloseDocument;
            doc.SetLowerThreshold += this.DocEnergySpectrum_SetLowerThreshold;
            doc.SetUpperThreshold += this.DocEnergySpectrum_SetUpperThreshold;
            doc.ShowEnergyCalibrationView += this.DocEnergySpectrum_ShowEnergyCalibrationView;
            doc.AddSpectrumToDocument += this.DocEnergySpectrum_AddSpectrumToDocument;
            doc.EfficiencyChanged += this.DocEnergySpectrum_EfficiencyChanged;
            doc.FwhmCalibrationChanged += this.DocEnergySpectrum_FwhmCalibrationChanged;
            doc.FsaModeEntered += this.DocEnergySpectrum_FsaModeEntered;
            foreach (ResultData resultData in doc.ResultDataFile.ResultDataList)
            {
                MeasurementController measurementController = resultData.MeasurementController;
                measurementController.MeasurementTerminated += this.activeDocument_MeasurementTerminated;
            }
        }

        // Token: 0x06000A83 RID: 2691 RVA: 0x0003E948 File Offset: 0x0003CB48
        void UnsubscribeDocumentEvent(DocEnergySpectrum doc)
        {
            if (doc == null)
            {
                return;
            }
            doc.FormClosing -= this.DocEnergySpectrum_FormClosing;
            doc.FormClosed -= this.DocEnergySpectrum_FormClosed;
            doc.SaveDocument -= this.DocEnergySpectrum_SaveDocument;
            doc.CloseDocument -= this.DocEnergySpectrum_CloseDocument;
            doc.SetLowerThreshold -= this.DocEnergySpectrum_SetLowerThreshold;
            doc.SetUpperThreshold -= this.DocEnergySpectrum_SetUpperThreshold;
            doc.ShowEnergyCalibrationView -= this.DocEnergySpectrum_ShowEnergyCalibrationView;
            doc.AddSpectrumToDocument -= this.DocEnergySpectrum_AddSpectrumToDocument;
            doc.EfficiencyChanged -= this.DocEnergySpectrum_EfficiencyChanged;
            doc.FwhmCalibrationChanged -= this.DocEnergySpectrum_FwhmCalibrationChanged;
            doc.FsaModeEntered -= this.DocEnergySpectrum_FsaModeEntered;
            foreach (ResultData resultData in doc.ResultDataFile.ResultDataList)
            {
                this.CleanupMeasurementController(resultData.MeasurementController);
            }
        }

        /// <summary>
        /// (`AMBER269`, полоса a269fix5) Кривую FWHM спектра поставил документ — выбором
        /// прибора перед разложением. Вкладка «Калибровка» показывает её только после
        /// обновления; прежде до смены документа на ней оставалось «кривой нет».
        /// </summary>
        void DocEnergySpectrum_FwhmCalibrationChanged(object sender, EventArgs e)
        {
            if (sender != this.activeDocument)
            {
                return;
            }
            UpdateFwhmCalibrationView();
        }

        /// <summary>
        /// Кривую эффективности сменили из документа — диалогом перед
        /// разложением. Панель управления измерением показывает ту кривую, по
        /// которой считается активность, и обновляется только отсюда; вместе с
        /// ней пересчитывается и сама активность — она от кривой и зависит.
        /// Ровно то же делает ряд «Efficiency» самой панели.
        /// </summary>
        void DocEnergySpectrum_EfficiencyChanged(object sender, EventArgs e)
        {
            if (sender != this.activeDocument)
            {
                return;
            }
            this.dcControlPanel.ShowDocumentStatus();
            this.ShowMeasurementResult(true);
        }

        // Tear down a MeasurementController: unsubscribe our event, release any device lease,
        // and dispose the device controller. The controller stays subscribed to the singleton
        // input (RadiaCodeIn/ObsidianIn/AtomSpectraVCPIn) and would otherwise keep receiving
        // events for a closed/deleted spectrum. Shared by the document-close path and the
        // single-spectrum delete path.
        void CleanupMeasurementController(MeasurementController measurementController)
        {
            if (measurementController == null)
            {
                return;
            }
            measurementController.MeasurementTerminated -= this.activeDocument_MeasurementTerminated;
            measurementController.ReleaseLeaseIfHeld();
            if (measurementController.DeviceController is IDisposable disposableController)
            {
                try
                {
                    disposableController.Dispose();
                }
                catch (Exception)
                {
                }
                measurementController.DeviceController = null;
            }
        }

        // Drop the shared singleton input (RadiaCodeIn/ObsidianIn/AtomSpectraVCPIn) for a device
        // GUID if no other open ResultData still uses it. On document close DestroyVCPThreads does
        // this ref-counted across OTHER documents; the single-spectrum delete path had no
        // equivalent, so the *In worker/BLE connection lived until the document was closed.
        // Counts across ALL open documents including the current one (the deleted ResultData is
        // already removed and its controller nulled, so it will not match).
        void CleanupSingletonInputIfUnused(DeviceController deletedDeviceController, string guid)
        {
            if (deletedDeviceController == null || string.IsNullOrEmpty(guid))
            {
                return;
            }
            foreach (DocEnergySpectrum doc in this.MeasurementDocuments)
            {
                foreach (ResultData other in doc.ResultDataFile.ResultDataList)
                {
                    if (other.MeasurementController != null
                        && other.MeasurementController.DeviceController != null
                        && other.DeviceConfig != null
                        && guid.Equals(other.DeviceConfig.Guid))
                    {
                        // Still in use by another spectrum - keep the singleton alive.
                        return;
                    }
                }
            }
            if (deletedDeviceController is AtomSpectraDeviceController)
            {
                AtomSpectraVCPIn.cleanUp(guid);
            }
            else if (deletedDeviceController is RadiaCodeDeviceController)
            {
                RadiaCodeIn.cleanUp(guid);
            }
            else if (deletedDeviceController is ObsidianDeviceController)
            {
                ObsidianIn.cleanUp(guid);
            }
        }

        // Token: 0x06000A85 RID: 2693 RVA: 0x0003EB08 File Offset: 0x0003CD08
        void DocEnergySpectrum_SetLowerThreshold(object sender, EventArgs e)
        {
            DocEnergySpectrum docEnergySpectrum = (DocEnergySpectrum)sender;
            ResultData activeResultData = docEnergySpectrum.ActiveResultData;
            DeviceConfigInfo deviceConfig = activeResultData.DeviceConfig;
            DeviceConfigForm deviceConfigForm = this.ShowDeviceConfigForm(deviceConfig);
            int cursorChannel = docEnergySpectrum.EnergySpectrumView.CursorChannel;
            double threshold = (double)cursorChannel * activeResultData.DeviceConfig.ChannelPitch;
            deviceConfigForm.SetLowerThreshold(deviceConfig, threshold);
        }

        // Token: 0x06000A86 RID: 2694 RVA: 0x0003EB60 File Offset: 0x0003CD60
        void DocEnergySpectrum_SetUpperThreshold(object sender, EventArgs e)
        {
            DocEnergySpectrum docEnergySpectrum = (DocEnergySpectrum)sender;
            ResultData activeResultData = docEnergySpectrum.ActiveResultData;
            DeviceConfigInfo deviceConfig = activeResultData.DeviceConfig;
            DeviceConfigForm deviceConfigForm = this.ShowDeviceConfigForm(deviceConfig);
            int cursorChannel = docEnergySpectrum.EnergySpectrumView.CursorChannel;
            double threshold = (double)cursorChannel * activeResultData.DeviceConfig.ChannelPitch;
            deviceConfigForm.SetUpperThreshold(deviceConfig, threshold);
        }

        // Considers ALL ResultData of the closing document and counts users of a device
        // GUID across ALL ResultData of the remaining documents. The old per-type
        // implementations only looked at ActiveResultData on both sides, so worker
        // threads of non-active spectra survived the document close.
        void DestroyVCPThreads (DocEnergySpectrum docEnergySpectrum)
        {
            foreach (ResultData closingResultData in docEnergySpectrum.ResultDataFile.ResultDataList)
            {
                DeviceController deviceController = closingResultData.MeasurementController != null
                    ? closingResultData.MeasurementController.DeviceController
                    : null;
                if (deviceController == null || closingResultData.DeviceConfig == null || closingResultData.DeviceConfig.Guid == null)
                {
                    continue;
                }
                string guid = closingResultData.DeviceConfig.Guid;
                int usersInOtherDocuments = 0;
                foreach (DocEnergySpectrum doc in this.MeasurementDocuments)
                {
                    if (doc == docEnergySpectrum)
                    {
                        continue;
                    }
                    foreach (ResultData other in doc.ResultDataFile.ResultDataList)
                    {
                        if (other.MeasurementController != null && other.MeasurementController.DeviceController != null
                            && other.DeviceConfig != null && guid.Equals(other.DeviceConfig.Guid))
                        {
                            usersInOtherDocuments++;
                        }
                    }
                }
                if (usersInOtherDocuments == 0)
                {
                    if (deviceController is AtomSpectraDeviceController)
                    {
                        AtomSpectraVCPIn.cleanUp(guid);
                    }
                    else if (deviceController is RadiaCodeDeviceController)
                    {
                        RadiaCodeIn.cleanUp(guid);
                    }
                    else if (deviceController is ObsidianDeviceController)
                    {
                        ObsidianIn.cleanUp(guid);
                    }
                }
            }
        }

        void DestroyRCThreads (DocEnergySpectrum docEnergySpectrum)
        {
            // Handled by DestroyVCPThreads, which now covers all device types.
        }

        void DestroyObsidianThreads(DocEnergySpectrum docEnergySpectrum)
        {
            // Handled by DestroyVCPThreads, which now covers all device types.
        }

        // Token: 0x06000A87 RID: 2695 RVA: 0x0003EBB8 File Offset: 0x0003CDB8
        void DocEnergySpectrum_FormClosing(object sender, FormClosingEventArgs e)
        {
            if (!(sender is DocEnergySpectrum))
            {
                return;
            }
            DocEnergySpectrum docEnergySpectrum = (DocEnergySpectrum)sender;
            if (e.CloseReason == CloseReason.MdiFormClosing)
            {
                // ⛔ (`AMBER178`, 05.10.2026) Закрывается ПРОГРАММА: документы
                // опрашиваются по одному, и «Отмена» на любом следующем отменяет
                // закрытие целиком (главное окно получает FormClosing с
                // Cancel = true). Поэтому здесь — ТОЛЬКО вопрос. Прежде документ
                // после своего «не Отмена» сразу останавливал набор, рушил потоки
                // прибора и снимал подписку FormClosing — и при отмене на соседнем
                // оставался открытым без набора и закрывался потом без вопроса.
                // Необратимое делает MainForm_FormClosing, когда закрытие уже
                // состоялось (стоп набора и finishAll потоков всех приборов).
                bool discarded;
                if (!this.ConfirmSaveDocument(docEnergySpectrum, out discarded))
                {
                    e.Cancel = true;
                    return;
                }
                if (discarded)
                {
                    // «Нет» снимает пометку Dirty; при отменённом закрытии её
                    // вернёт MainForm_FormClosing.
                    this.closeDiscardedDocuments.Add(docEnergySpectrum);
                }
                return;
            }
            if (!this.ConfirmSaveDocument(docEnergySpectrum))
            {
                e.Cancel = true;
                return;
            }
            if (!this.StopRecordingOrTesting(docEnergySpectrum, true))   // the user closes the document window (the MdiFormClosing branch above returned earlier)
            {
                if (docEnergySpectrum.ResultDataFile.ResultDataList.Any(r =>
                    r.ResultDataStatus.AudioStartCleanupPending || r.ResultDataStatus.AudioStopRequestedAt.HasValue))
                {
                    e.Cancel = true;
                }
                return;
            }
            this.DestroyVCPThreads(docEnergySpectrum);
            this.DestroyRCThreads(docEnergySpectrum);
            this.DestroyObsidianThreads(docEnergySpectrum);
            docEnergySpectrum.FormClosing -= this.DocEnergySpectrum_FormClosing;
        }

        // Token: 0x06000A88 RID: 2696 RVA: 0x0003EC0C File Offset: 0x0003CE0C
        void DocEnergySpectrum_FormClosed(object sender, FormClosedEventArgs e)
        {
            if (!(sender is DocEnergySpectrum))
            {
                return;
            }
            DocEnergySpectrum docEnergySpectrum = (DocEnergySpectrum)sender;
            if (!this.mainFormClosing)
            {
                //this.dockPanel1.DocumentStyle =
                this.documentManager.DocumentList.Remove(docEnergySpectrum);
            }
            // Closing a tab with the "x" button used to leave ALL MainForm subscriptions
            // (including MeasurementTerminated on every controller) attached to the dead
            // document, keeping it alive and processing events.
            this.UnsubscribeDocumentEvent(docEnergySpectrum);
            docEnergySpectrum.FormClosed -= this.DocEnergySpectrum_FormClosed;
        }

        // Token: 0x06000A89 RID: 2697 RVA: 0x0003EC64 File Offset: 0x0003CE64
        void DocEnergySpectrum_SaveDocument(object sender, EventArgs e)
        {
            this.SaveActiveDocument();
        }

        // Token: 0x06000A8A RID: 2698 RVA: 0x0003EC6C File Offset: 0x0003CE6C
        void DocEnergySpectrum_CloseDocument(object sender, EventArgs e)
        {
            this.CloseActiveDocument();
        }

        // Token: 0x06000A8B RID: 2699 RVA: 0x0003EC74 File Offset: 0x0003CE74
        void DocEnergySpectrum_ShowEnergyCalibrationView(object sender, ShowEnergyCalibrationViewEventArgs e)
        {
            this.ShowEnergyCalibrationView(e.Visible);
        }

        // Token: 0x06000A8C RID: 2700 RVA: 0x0003EC84 File Offset: 0x0003CE84
        void DocEnergySpectrum_AddSpectrumToDocument(object sender, AddSpectrumToDocumentEventArgs e)
        {
            if (!(sender is DocEnergySpectrum))
            {
                return;
            }
            // Импорт — общей дверью с пунктом меню (`A5`): считает принятое и
            // отброшенное, говорит о них вслух и не читает с диска то, чему в
            // документ уже не попасть.
            this.ImportSpectraIntoDocument((DocEnergySpectrum)sender, e.Pathnames);
        }

        // Token: 0x06000A8D RID: 2701 RVA: 0x0003ED80 File Offset: 0x0003CF80
        public void AddNewSpectrum(DocEnergySpectrum doc)
        {
            ResultData resultData = doc.CreateResultData();
            resultData.MeasurementController.MeasurementTerminated += this.activeDocument_MeasurementTerminated;
            doc.Dirty = true;
            resultData.BackgroundSpectrumFile = Path.GetFileName(resultData.DeviceConfig.BackgroundSpectrumPathname);
            resultData.BackgroundSpectrumPathname = resultData.DeviceConfig.BackgroundSpectrumPathname;
            this.documentManager.LoadBackgroundSpectrum(resultData);
            if (doc == this.activeDocument)
            {
                this.dcSampleInfoView.LoadFormContents();
                this.dcControlPanel.ShowDocumentStatus();
                UpdateEnergyCalibrationView();
                this.dcEnergyCalibrationView.Enabled = true;
                UpdateFwhmCalibrationView();
                doc.UpdateEnergySpectrum();
                this.ShowMeasurementResult(true);
                this.dcSpectrumListView.ShowSpectrumList(doc);
            }
        }

        // A new empty document with the device configuration, efficiency, background and settings of `source` (AtomSpectra:
        // "Open the board's acquisition in a new document"); null when it was not created. The new document is the active one.
        public ResultData CreateDocumentLike(ResultData source)
        {
            if (source == null || source.EnergySpectrum == null || !CreateDocument()) return null;
            ResultData data = this.activeDocument.ActiveResultData;
            data.DeviceConfig = source.DeviceConfig;
            data.DeviceConfigReference = source.DeviceConfigReference;
            data.DeviceConfigWiped = source.DeviceConfigWiped;
            data.EnergySpectrum = new EnergySpectrum(source.EnergySpectrum.ChannelPitch, source.EnergySpectrum.NumberOfChannels);
            if (source.EnergySpectrum.EnergyCalibration != null) data.EnergySpectrum.EnergyCalibration = source.EnergySpectrum.EnergyCalibration.Clone();
            if (source.PeakDetectionMethodConfig != null) data.PeakDetectionMethodConfig = source.PeakDetectionMethodConfig.Clone();
            data.FwhmCalibration = source.FwhmCalibration != null ? source.FwhmCalibration.Clone() : null;
            data.Efficiency = source.Efficiency != null ? source.Efficiency.Copy() : null;
            // as ResultData.Clone: the mark "the file's own curve" (reference identity), the sample, the detector feature
            data.FileEfficiency = ReferenceEquals(source.Efficiency, source.FileEfficiency) ? data.Efficiency : (source.FileEfficiency != null ? source.FileEfficiency.Copy() : null);
            if (source.SampleInfo != null) data.SampleInfo = source.SampleInfo.Clone();
            data.DetectorFeature = source.DetectorFeature;
            data.BackgroundEnergySpectrum = source.BackgroundEnergySpectrum != null ? source.BackgroundEnergySpectrum.Clone() : null;
            data.BackgroundSpectrumFile = source.BackgroundSpectrumFile;
            data.BackgroundSpectrumPathname = source.BackgroundSpectrumPathname;
            data.PresetTime = data.ResultDataStatus.PresetTime = source.PresetTime;
            this.activeDocument.Dirty = true;
            this.UpdateAllView();
            return data;
        }

        // "Start" of the control panel on `data`, its document brought to the front first. false: the document is closed or
        // another of its spectra is selected - nothing is started then - or the Start itself was refused. replacing: the board's spectrum
        // replaces the document's, so the document's own time is not held against the preset of the panel.
        public bool StartRecordingOf(ResultData data, bool replacing = false)
        {
            DocEnergySpectrum doc = data != null && data.MeasurementController != null ? data.MeasurementController.Document : null;
            if (doc == null || !this.documentManager.DocumentList.Contains(doc) || doc.ActiveResultData != data) return false;
            if (doc != this.activeDocument) doc.Activate();
            if (doc != this.activeDocument) return false;
            this.dcControlPanel.StartMeasurement(replacing);
            return data.ResultDataStatus.Recording;
        }

        public void SetStatusTextLeft(string Text)
        {
            this.toolStripStatusLabel1.Text = Text;
        }

        public void SetStatusTextCenter(string Text, bool canrefresh)
        {
            if (canrefresh)
            {
                this.toolStripStatusLabel2.Text = "🔃 " + Text;
            } else
            {
                this.toolStripStatusLabel2.Text = Text;
            }
            this.SetStatusCenterHint(canrefresh);
        }

        /// <summary>
        /// (`AMBER201`, мелочь 3.7, 05.10.2026) Значок «🔃» — кнопка: щелчок заново
        /// читает температуру детектора. Подписи у него не было, и догадаться об
        /// этом было не из чего. Подсказка — только пока значок стоит.
        /// </summary>
        void SetStatusCenterHint(bool canrefresh)
        {
            this.statusStrip1.ShowItemToolTips = true;
            this.toolStripStatusLabel2.ToolTipText = canrefresh ? AppUi.WrapTip(Resources.TemperatureRefreshHint) : "";
        }

        private void ToolStripStatusLabel2_Click(object sender, System.EventArgs e)
        {
            // (`AMBER201`, 3.7) Середина строки состояния растянута на всю ширину
            // (`Spring`), и щелчок по ней без открытого документа (или у
            // документа без контроллера набора) ронял программу
            // NullReferenceException'ом.
            if (this.activeDocument == null || this.activeDocument.ActiveResultData == null
                || this.activeDocument.ActiveResultData.MeasurementController == null
                || this.activeDocument.ActiveResultData.ResultDataStatus == null)
            {
                return;
            }
            if (this.activeDocument.ActiveResultData.MeasurementController.DeviceController is AtomSpectraDeviceController
                && this.activeDocument.ActiveResultData.ResultDataStatus.Recording)
            {
                AtomSpectraDeviceController dc = (AtomSpectraDeviceController)this.activeDocument.ActiveResultData.MeasurementController.DeviceController;
                this.activeDocument.ActiveResultData.DetectorFeature = dc.getTemp();
                SetStatusTextCenter(String.Format(Resources.TemperatureStr, this.activeDocument.ActiveResultData.DetectorFeature), true);
            }
        }

        public void SetStatusTextRight(string Text)
        {
            this.toolStripStatusLabel3.Text = Text;
        }

        public void ClearStatusTextLeft()
        {
            this.toolStripStatusLabel1.Text = "";
        }

        public void ClearStatusTextCenter(bool canrefresh)
        {
            if (canrefresh)
            {
                this.toolStripStatusLabel2.Text = "🔃";
            } else
            {
                this.toolStripStatusLabel2.Text = "";
            }
            this.SetStatusCenterHint(canrefresh);
        }

        public void ClearStatusTextRight()
        {
            this.toolStripStatusLabel3.Text = "";
        }

        // Token: 0x06000A8E RID: 2702 RVA: 0x0003EE7C File Offset: 0x0003D07C
        public void DeleteActiveSpectrum(DocEnergySpectrum doc)
        {
            if (doc.ResultDataFile.ResultDataList.Count < 2)
            {
                MessageBox.Show(BecquerelMonitor.Properties.Resources.ERRCannotDeleteSpectrum, BecquerelMonitor.Properties.Resources.ErrorDialogTitle, MessageBoxButtons.OK, MessageBoxIcon.Hand);
                return;
            }
            ResultData activeResultData = doc.ActiveResultData;
            string name = activeResultData.SampleInfo.Name;
            string text;
            if (name == null || name == "")
            {
                text = BecquerelMonitor.Properties.Resources.DeleteUnnamedSpectrumMessage;
            }
            else
            {
                text = string.Format(BecquerelMonitor.Properties.Resources.DeleteSpectrumMessage, name);
            }
            DialogResult dialogResult = MessageBox.Show(text, BecquerelMonitor.Properties.Resources.ConfirmationDialogTitle, MessageBoxButtons.OKCancel, MessageBoxIcon.Exclamation);
            if (dialogResult != DialogResult.OK)
            {
                return;
            }
            // Stop the recording before removing the spectrum: deleting it used to leave
            // the device controller running with no owner.
            if (activeResultData.ResultDataStatus.NeedsDeviceStop && activeResultData.MeasurementController != null)
            {
                bool closing = MainForm.ApplicationClosing;
                if (!activeResultData.MeasurementController.TryStopRecording(true))   // the user deletes the spectrum: a joined acquisition may ask
                {
                    return;
                }
                if (MainForm.ApplicationClosing && !closing)
                {
                    return;   // the program began to close while that question was open: its forms are being torn down
                }
            }
            // Fully tear down the controller (lease + dispose + unsubscribe from the singleton
            // input), matching the document-close path. Deleting a spectrum used to only remove
            // it from the list, leaving its controller subscribed to RadiaCodeIn/ObsidianIn and
            // receiving events for the removed spectrum.
            // Capture the device controller + GUID BEFORE CleanupMeasurementController nulls the
            // DeviceController, so we can also drop the shared singleton input if this was its
            // last user (the close path does this via DestroyVCPThreads; delete had no equivalent).
            DeviceController deletedDeviceController = activeResultData.MeasurementController != null
                ? activeResultData.MeasurementController.DeviceController
                : null;
            string deletedDeviceGuid = activeResultData.DeviceConfig != null ? activeResultData.DeviceConfig.Guid : null;
            this.CleanupMeasurementController(activeResultData.MeasurementController);
            doc.DeleteActiveResultData();
            this.CleanupSingletonInputIfUnused(deletedDeviceController, deletedDeviceGuid);
            doc.Dirty = true;
            if (doc == this.activeDocument)
            {
                this.dcSampleInfoView.LoadFormContents();
                this.dcControlPanel.ShowDocumentStatus();
                doc.UpdateEnergySpectrum();
                this.ShowMeasurementResult(true);
                this.dcSpectrumListView.ShowSpectrumList(doc);
            }
        }

        // Token: 0x06000A8F RID: 2703 RVA: 0x0003EF58 File Offset: 0x0003D158
        public void UpdateAllView()
        {
            DocEnergySpectrum docEnergySpectrum = this.activeDocument;
            this.dcSampleInfoView.LoadFormContents();
            this.ShowCountsRate();
            this.ShowDetectorFeature();
            this.dcControlPanel.ShowDocumentStatus();
            docEnergySpectrum.UpdateEnergySpectrum();
            this.ShowMeasurementResult(true);
            this.dcSpectrumListView.ShowSpectrumList(docEnergySpectrum);
            this.UpdateApplicationTitle();
            this.UpdateEnergyCalibrationView();
            if (docEnergySpectrum.EnergySpectrumView.PeakMode == PeakMode.Visible)
            {
                UpdateDetectedPeakView();
            }
            this.UpdateFwhmCalibrationView(true);
            this.RefreshDocumentChart(docEnergySpectrum);
        }

        void RefreshDocumentChart(DocEnergySpectrum docEnergySpectrum)
        {
            if (docEnergySpectrum == null)
            {
                return;
            }
            docEnergySpectrum.EnergySpectrumView.RecalcChartParameters();
            docEnergySpectrum.EnergySpectrumView.PrepareViewData();
            docEnergySpectrum.EnergySpectrumView.RecalcScrollBar();
            docEnergySpectrum.EnergySpectrumView.Invalidate();
        }

        // Token: 0x06000A90 RID: 2704 RVA: 0x0003EFA0 File Offset: 0x0003D1A0
        public void LoadSpectrumFromFile(DocEnergySpectrum doc)
        {
            OpenFileDialog openFileDialog = new OpenFileDialog();
            openFileDialog.Title = BecquerelMonitor.Properties.Resources.ImportSpectraFromFileDialogTitle;
            openFileDialog.Filter = BecquerelMonitor.Properties.Resources.SpectrumFileFilter;
            openFileDialog.FilterIndex = 1;
            openFileDialog.RestoreDirectory = true;
            openFileDialog.Multiselect = true;
            if (openFileDialog.ShowDialog() != DialogResult.OK)
            {
                return;
            }
            this.ImportSpectraIntoDocument(doc, openFileDialog.FileNames);
        }

        /// <summary>
        /// Импорт спектров в открытый документ — ОДНОЙ дверью для обеих веток:
        /// пункт меню «Импортировать спектры из файла» (<see cref="LoadSpectrumFromFile"/>)
        /// и перетаскивание файлов на документ
        /// (<c>DocEnergySpectrum_AddSpectrumToDocument</c>). Строка `A5`.
        ///
        /// ⛔ ЧТО БЫЛО. Предел <c>GlobalConfigInfo.MaximumSpectrumPerFile</c>
        /// (16) — ЗАМЫСЕЛ, и он честно отражён кнопками:
        /// <c>DCSpectrumListView</c> гасит «добавить» и «загрузить», когда
        /// документ полон. Но обе ветки импорта резали УЖЕ НАЧАТУЮ работу
        /// МОЛЧА: выбрал десять файлов, в документ попала часть, ни слова.
        /// Множественный выбор (<c>Multiselect = true</c>) делает это обычным
        /// случаем, а не краем: кнопка активна при пятнадцати спектрах, а
        /// файлов в диалоге отмечают пять.
        ///
        /// У перетаскивания было хуже: <c>break</c> выходил ТОЛЬКО из
        /// внутреннего цикла, поэтому остальные файлы всё равно читались с
        /// диска целиком — с разбором XML, с разбором ссылок на прибор и с
        /// вопросом «сбросить калибровку?» по дороге, — и всё прочитанное
        /// выбрасывалось.
        ///
        /// ⚠ ПРЕДЕЛ НЕ ТРОГАЕТСЯ. Чинится молчание: сказано, сколько принято
        /// и сколько отброшено, и файлы, которым в документ уже не попасть,
        /// с диска НЕ ЧИТАЮТСЯ.
        ///
        /// Отброшенное считается ДВУМЯ числами, и в одно они не сливаются
        /// нарочно: «спектров» — то, что прочитано и не поместилось,
        /// «файлов» — то, что не открывалось вовсе. Второе число и есть
        /// видимый признак того, что чтение остановлено; в сумме читатель
        /// этого признака лишится.
        ///
        /// Сообщение идёт дверью <see cref="AppUi.Report"/>: в приложении это
        /// окно, как и прежде, в безоконном прогоне — строка в поток ошибок
        /// (`S100`), а не намертво поднятое окно.
        ///
        /// ⚠ Две мелочи, в которых ветки расходились, сведены к варианту
        /// перетаскивания, и это НЕ косметика:
        ///   * <c>MeasurementController</c> заводится только когда его нет.
        ///     <c>DocumentManager.LoadDocument</c> уже завёл его каждому
        ///     прочитанному спектру; ветка меню заводила ВТОРОЙ поверх;
        ///   * <c>doc.Dirty</c> ставится и при перетаскивании тоже. Прежде
        ///     ветка перетаскивания его не ставила, то есть добавленные
        ///     мышью спектры не делали документ изменённым и при закрытии о
        ///     сохранении не спрашивали.
        /// </summary>
        /// <returns>сколько спектров принято в документ</returns>
        int ImportSpectraIntoDocument(DocEnergySpectrum doc, IList<string> pathnames)
        {
            if (doc == null || pathnames == null)
            {
                return 0;
            }
            int limit = this.globalConfigManager.MaximumSpectrumPerFile;
            int accepted = 0;
            int droppedSpectra = 0;
            int unreadFiles = 0;
            for (int i = 0; i < pathnames.Count; i++)
            {
                if (doc.ResultDataFile.ResultDataList.Count >= limit)
                {
                    // Документ полон — остальные файлы НЕ ОТКРЫВАЮТСЯ ВОВСЕ.
                    unreadFiles = pathnames.Count - i;
                    break;
                }
                ResultDataFile resultDataFile = this.documentManager.LoadDocument(doc, pathnames[i]);
                if (resultDataFile == null)
                {
                    // LoadDocument returns null on a broken file or user refusal;
                    // dereferencing it crashed drag&drop onto an open document.
                    // О самом отказе он сказал сам.
                    continue;
                }
                foreach (ResultData resultData in resultDataFile.ResultDataList)
                {
                    if (doc.ResultDataFile.ResultDataList.Count >= limit)
                    {
                        // Файл уже прочитан; сосчитать остаток поимённо, а не
                        // бросить цикл, — иначе человеку нечего назвать.
                        droppedSpectra++;
                        continue;
                    }
                    doc.ResultDataFile.ResultDataList.Add(resultData);
                    doc.Dirty = true;
                    // LoadDocument already created a MeasurementController for this ResultData.
                    if (resultData.MeasurementController == null)
                    {
                        resultData.MeasurementController = new MeasurementController(doc, resultData);
                    }
                    resultData.MeasurementController.MeasurementTerminated += this.activeDocument_MeasurementTerminated;
                    accepted++;
                }
            }
            if (doc == this.activeDocument)
            {
                this.dcSpectrumListView.ShowSpectrumList(doc);
                doc.UpdateEnergySpectrum();
            }
            if (droppedSpectra > 0 || unreadFiles > 0)
            {
                // Список обновлён ДО сообщения: за окном должно быть видно
                // то, о чём оно говорит.
                AppUi.Report(
                    string.Format(Resources.ImportSpectrumLimitReached, accepted, limit, droppedSpectra, unreadFiles),
                    Resources.ImportSpectrumLimitTitle,
                    MessageBoxIcon.Information);
            }
            return accepted;
        }

        public void SaveHardSubtractSpectrumToFile()
        {
            EnergySpectrum backgroundSpectrum = this.activeDocument.ActiveResultData.BackgroundEnergySpectrum;
            if (backgroundSpectrum?.HasUnreliableLiveTime == true ||
                this.activeDocument.ActiveResultData.EnergySpectrum.HasUnreliableLiveTime)
            {
                AppUi.Report(Resources.LiveTimeUnreliable, Resources.ErrorDialogTitle, MessageBoxIcon.Warning);
                return;
            }
            if (backgroundSpectrum == null)
            {
                // ⚠ `A12`: заголовок брался из ресурсов, а текст был литералом.
                MessageBox.Show(Resources.ERRNoBackgroundSpectrum, Resources.ErrorDialogTitle, MessageBoxButtons.OK, MessageBoxIcon.Exclamation);
                return;
            }
            SaveFileDialog saveFileDialog = new SaveFileDialog();
            saveFileDialog.Title = Resources.ExportSpectraToFileDialogTitle;
            saveFileDialog.Filter = Resources.SpectrumFileFilter;
            saveFileDialog.FilterIndex = 1;
            saveFileDialog.RestoreDirectory = true;
            if (!string.IsNullOrEmpty(this.activeDocument.ActiveResultData.BackgroundSpectrumFile))
            {
                // (П319, П312 Н22) заголовок вкладки изменённого документа начинается
                // с «* », а «*» в имени окна сохранения — маска фильтра: «Сохранить»
                // молчал. Тот же Trim, что у снимка экрана и прочих экспортов.
                saveFileDialog.FileName = this.activeDocument.Text.Trim(new char[] { '*', ' ' }) + " - subtract" + ".xml";
            }
            if (saveFileDialog.ShowDialog() != DialogResult.OK)
            {
                return;
            }
            string fileName = saveFileDialog.FileName;
            if (!this.CanWriteSpectrumExport(fileName, null))
                return;
            SpectrumAriphmetics sa = new SpectrumAriphmetics(this.activeDocument.ActiveResultData.EnergySpectrum);
            ResultDataFile resultDataFile = new ResultDataFile();
            ResultData resultData = this.activeDocument.ActiveResultData.Clone();
            resultData.EnergySpectrum = sa.Substract(backgroundSpectrum);
            resultData.SampleInfo.Name = Path.GetFileNameWithoutExtension(fileName);
            resultData.BackgroundEnergySpectrum = null;
            resultData.BackgroundSpectrumFile = null;
            resultData.BackgroundSpectrumPathname = null;
            resultDataFile.ResultDataList.Add(resultData);

            try
            {
                WriteSpectrumExport(fileName, resultDataFile);
                OpenExistingDocument(fileName);
            }
            catch (Exception ex)
            {
                MessageBox.Show(string.Format(Resources.ERRFileSaveFailure, fileName, ex.Message), Resources.ErrorDialogTitle, MessageBoxButtons.OK, MessageBoxIcon.Error); // П319 Н6
            }
        }

        public void SaveBGSpectrumToFile()
        {
            EnergySpectrum backgroundSpectrum = this.activeDocument.ActiveResultData.BackgroundEnergySpectrum;
            if (backgroundSpectrum == null)
            {
                // ⚠ `A12`: заголовок брался из ресурсов, а текст был литералом.
                MessageBox.Show(Resources.ERRNoBackgroundSpectrum, Resources.ErrorDialogTitle, MessageBoxButtons.OK, MessageBoxIcon.Exclamation);
                return;
            }
            SaveFileDialog saveFileDialog = new SaveFileDialog();
            saveFileDialog.Title = Resources.ExportSpectraToFileDialogTitle;
            saveFileDialog.Filter = Resources.SpectrumFileFilter;
            saveFileDialog.FilterIndex = 1;
            saveFileDialog.RestoreDirectory = true;
            string suggestedName = ResultData.BackgroundDialogFileName(this.activeDocument.ActiveResultData.BackgroundSpectrumFile);
            if (suggestedName != null)
            {
                saveFileDialog.FileName = suggestedName;
            }
            if (saveFileDialog.ShowDialog() != DialogResult.OK)
            {
                return;
            }
            string fileName = saveFileDialog.FileName;
            if (!this.CanWriteSpectrumExport(fileName, null))
                return;
            ResultDataFile resultDataFile = new ResultDataFile();
            ResultData resultData = this.activeDocument.ActiveResultData.Clone();
            resultData.EnergySpectrum = backgroundSpectrum.Clone();
            resultData.SampleInfo.Name = Path.GetFileNameWithoutExtension(fileName);
            resultData.BackgroundEnergySpectrum = null;
            resultData.BackgroundSpectrumFile = null;
            resultData.BackgroundSpectrumPathname = null;
            resultDataFile.ResultDataList.Add(resultData);
            
            try
            {
                WriteSpectrumExport(fileName, resultDataFile);
            }
            catch (Exception ex)
            {
                MessageBox.Show(string.Format(Resources.ERRFileSaveFailure, fileName, ex.Message), Resources.ErrorDialogTitle, MessageBoxButtons.OK, MessageBoxIcon.Error); // П319 Н6
            }
        }

        // Token: 0x06000A91 RID: 2705 RVA: 0x0003F0F4 File Offset: 0x0003D2F4
        public void SaveSpectrumToFile(DocEnergySpectrum doc)
        {
            // ⛔ (П319, 15.10.2026; находка П311) ПУСТОЙ ВЫБОР — ОТКАЗ ДО ОКНА
            //    СОХРАНЕНИЯ. В файл уходят спектры с `ResultData.Selected`; кнопка
            //    «Экспорт...» списка спектров при пустом выборе погашена (П311), но
            //    пункт меню «Экспорт спектра в файл» доступен всегда, и без выбора
            //    писался файл без единого спектра — его потом не открыть («в файле
            //    нет ни одного спектра»). Текст отказа — готовая пара en/ru
            //    «No spectrum selected» / «Спектр не выбран».
            if (doc == null)
            {
                return;
            }
            bool anySelected = false;
            foreach (ResultData resultData in doc.ResultDataFile.ResultDataList)
            {
                if (resultData.Selected)
                {
                    anySelected = true;
                    break;
                }
            }
            if (!anySelected)
            {
                MessageBox.Show(Resources.FSAReportNoSpectrum, Resources.ExportSpectraToFileDialogTitle, MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            SaveFileDialog saveFileDialog = new SaveFileDialog();
            saveFileDialog.Title = Resources.ExportSpectraToFileDialogTitle;
            saveFileDialog.Filter = Resources.SpectrumFileFilter;
            saveFileDialog.FilterIndex = 1;
            saveFileDialog.RestoreDirectory = true;
            if (saveFileDialog.ShowDialog() != DialogResult.OK)
            {
                return;
            }
            string fileName = saveFileDialog.FileName;
            if (!this.CanWriteSpectrumExport(fileName, doc))
                return;
            ResultDataFile resultDataFile = new ResultDataFile();
            foreach (ResultData resultData in doc.ResultDataFile.ResultDataList)
            {
                if (resultData.Selected)
                {
                    resultDataFile.ResultDataList.Add(resultData);
                }
            }
            try
            {
                WriteSpectrumExport(fileName, resultDataFile);
            }
            catch (Exception ex)
            {
                MessageBox.Show(string.Format(Resources.ERRFileSaveFailure, fileName, ex.Message), Resources.ErrorDialogTitle, MessageBoxButtons.OK, MessageBoxIcon.Error); // П319 Н6
            }
        }

        static bool IsSpectrumExportDestinationOpen(IEnumerable<DocEnergySpectrum> documents, string fileName,
                                                    DocEnergySpectrum sourceAllowed)
        {
            string target = Path.GetFullPath(fileName);
            string finalTarget = GetFinalExportPath(target);
            return documents.Any(other =>
            {
                if (ReferenceEquals(other, sourceAllowed) || !other.IsNamed || string.IsNullOrEmpty(other.Filename))
                    return false;

                string open = Path.GetFullPath(other.Filename);
                if (string.Equals(open, target, StringComparison.OrdinalIgnoreCase))
                    return true;

                return finalTarget != null
                    && string.Equals(GetFinalExportPath(open), finalTarget, StringComparison.OrdinalIgnoreCase);
            });
        }

        static string GetFinalExportPath(string path)
        {
            // Access 0 resolves an existing file without requesting access to its contents.
            // Allow readers, writers and replacement while the file name is queried.
            using (SafeFileHandle handle = OpenExportPath(path, 0, FileShare.ReadWrite | FileShare.Delete,
                IntPtr.Zero, FileMode.Open, 0, IntPtr.Zero))
            {
                if (handle.IsInvalid)
                    return null;

                var finalPath = new StringBuilder(260);
                uint length = GetFinalPathNameByHandle(handle, finalPath, (uint)finalPath.Capacity, 0);
                if (length >= finalPath.Capacity)
                {
                    finalPath.EnsureCapacity(checked((int)length + 1));
                    length = GetFinalPathNameByHandle(handle, finalPath, (uint)finalPath.Capacity, 0);
                }

                return length > 0 && length < finalPath.Capacity ? finalPath.ToString() : null;
            }
        }

        [DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode, ExactSpelling = true)]
        static extern SafeFileHandle OpenExportPath(string path, uint access, FileShare share,
            IntPtr security, FileMode mode, uint flags, IntPtr template);

        [DllImport("kernel32.dll", EntryPoint = "GetFinalPathNameByHandleW", CharSet = CharSet.Unicode, ExactSpelling = true)]
        static extern uint GetFinalPathNameByHandle(SafeFileHandle file, StringBuilder path, uint capacity, uint flags);

        bool CanWriteSpectrumExport(string fileName, DocEnergySpectrum sourceAllowed)
        {
            if (!IsSpectrumExportDestinationOpen(this.documentManager.DocumentList, fileName, sourceAllowed))
                return true;

            AppUi.Report(Resources.ERRCannotOverwrite, Resources.ErrorDialogTitle, MessageBoxIcon.Exclamation);
            return false;
        }

        static void WriteSpectrumExport(string fileName, ResultDataFile results)
        {
            Cursor previousCursor = Cursor.Current;
            Cursor.Current = Cursors.WaitCursor;
            try
            {
                var serializer = new XmlSerializer(typeof(ResultDataFile));
                Utils.AtomicFileWriter.Write(fileName, stream => serializer.Serialize(stream, results));
            }
            finally
            {
                Cursor.Current = previousCursor;
            }
        }

        public void RefresNuclideSetList()
        {
            if (this.dcPeakDetectionView != null)
            {
                this.dcPeakDetectionView.RefreshNuclideSets();
            }
        }


        void GBSFileToolStripMenuItem_Click(object sender, EventArgs e)
        {
            OpenFileDialog openFileDialog = new OpenFileDialog();
            openFileDialog.Title = Resources.ImportGBSFileDialogTitle;
            openFileDialog.Filter = Resources.GBSFileFilter;
            openFileDialog.FilterIndex = 1;
            openFileDialog.RestoreDirectory = true;
            openFileDialog.Multiselect = true;
            if (openFileDialog.ShowDialog() != DialogResult.OK)
            {
                return;
            }

            foreach (string filePath in openFileDialog.FileNames)
            {
                if (!CreateDocument()) return; // `AMBER201`: документ не создан — не писать в прежний
                this.documentManager.ImportDocumentGBS(this.activeDocument, filePath);
                this.activeDocument.Dirty = true;
                this.UpdateAllView();
                if (this.activeDocument.EnergySpectrumView.HorizontalMagnification == HorizontalMagnification.Fit)
                {
                    this.activeDocument.EnergySpectrumView.FitHorizontalScale();
                }
            }
        }

        void LsrmSpeFileToolStripMenuItem_Click(object sender, EventArgs e)
        {
            OpenFileDialog openFileDialog = new OpenFileDialog();
            openFileDialog.Title = Resources.ImportLsrmSpeFileDialogTitle;
            openFileDialog.Filter = Resources.LsrmSpeFileFilter;
            openFileDialog.FilterIndex = 1;
            openFileDialog.RestoreDirectory = true;
            openFileDialog.Multiselect = true;
            if (openFileDialog.ShowDialog() != DialogResult.OK)
            {
                return;
            }

            foreach (string filePath in openFileDialog.FileNames)
            {
                if (!CreateDocument()) return; // документ не создан — не писать в прежний
                DocEnergySpectrum imported = this.activeDocument;
                if (!this.documentManager.ImportDocumentLsrmSpe(imported, filePath))
                {
                    this.documentManager.CloseDocument(imported);
                    continue;
                }
                this.activeDocument.Dirty = true;
                this.UpdateAllView();
                if (this.activeDocument.EnergySpectrumView.HorizontalMagnification == HorizontalMagnification.Fit)
                {
                    this.activeDocument.EnergySpectrumView.FitHorizontalScale();
                }
            }
        }

        void LsrmSpeExpStripMenuItem_Click(object sender, EventArgs e)
        {
            if (this.activeDocument != null)
            {
                this.documentManager.ExportDocumentLsrmSpe(this.activeDocument);
                this.UpdateAllView();
            }
        }

        void SpecUtilsToolStripMenuItem_Click(object sender, EventArgs e)
        {
            OpenFileDialog openFileDialog = new OpenFileDialog();
            openFileDialog.Title = Resources.ImportSpecUtilsFileDialogTitle;
            openFileDialog.Filter = Resources.SpecUtilsFileFilter;
            openFileDialog.FilterIndex = 1;
            openFileDialog.RestoreDirectory = true;
            openFileDialog.Multiselect = true;
            if (openFileDialog.ShowDialog() != DialogResult.OK)
            {
                return;
            }

            foreach (string filePath in openFileDialog.FileNames)
            {
                if (!CreateDocument()) return; // `AMBER201`: документ не создан — не писать в прежний
                int presetTime = this.dcControlPanel.PresetTime;
                this.documentManager.ImportDocumentSpecUtils(this.activeDocument, filePath, presetTime);
                this.activeDocument.Dirty = true;
                this.UpdateAllView();
                if (this.activeDocument.EnergySpectrumView.HorizontalMagnification == HorizontalMagnification.Fit)
                {
                    this.activeDocument.EnergySpectrumView.FitHorizontalScale();
                }
            }
        }

        // Token: 0x06000A92 RID: 2706 RVA: 0x0003F2C0 File Offset: 0x0003D4C0
        void csvFileImportToolStripMenuItem_Click(object sender, EventArgs e)
        {
            OpenFileDialog openFileDialog = new OpenFileDialog();
            openFileDialog.Title = Resources.CsvImportDialogTitle;
            openFileDialog.Filter = Resources.CsvFileFilter;
            openFileDialog.FilterIndex = 1;
            openFileDialog.RestoreDirectory = true;
            if (openFileDialog.ShowDialog() != DialogResult.OK)
            {
                return;
            }

            if (!CreateDocument()) return; // `AMBER201`: документ не создан — не писать в прежний
            int presetTime = this.dcControlPanel.PresetTime;
            this.documentManager.ImportCsvToDocument(this.activeDocument, presetTime, openFileDialog.FileName);
            // (`AMBER174`, 05.10.2026) как у прочих дверей импорта (GBS, SpecUtils, Atom Spectra, N42).
            this.activeDocument.Dirty = true;
            this.UpdateAllView();
        }

        void csvEnergyFileImportToolStripMenuItem_Click(object sender, EventArgs e)
        {
            OpenFileDialog openFileDialog = new OpenFileDialog();
            openFileDialog.Title = Resources.CsvImportDialogTitle;
            openFileDialog.Filter = Resources.CsvFileFilter;
            openFileDialog.FilterIndex = 1;
            openFileDialog.RestoreDirectory = true;
            if (openFileDialog.ShowDialog() != DialogResult.OK)
            {
                return;
            }

            if (!CreateDocument()) return; // `AMBER201`: документ не создан — не писать в прежний
            int presetTime = this.dcControlPanel.PresetTime;
            this.documentManager.ImportCsvEnergyToDocument(this.activeDocument, presetTime, openFileDialog.FileName);
            // (`AMBER174`, 05.10.2026) как у прочих дверей импорта (GBS, SpecUtils, Atom Spectra, N42).
            this.activeDocument.Dirty = true;
            this.UpdateAllView();
            this.activeDocument.SetDefaultHorizontalScale();
        }

        // Token: 0x06000A93 RID: 2707 RVA: 0x0003F300 File Offset: 0x0003D500
        void basicSettingsBToolStripMenuItem_Click(object sender, EventArgs e)
        {
            if (this.globalConfigForm == null || this.globalConfigForm.IsDisposed)
            {
                this.globalConfigForm = new GlobalConfigForm(this);
                this.globalConfigForm.StartPosition = FormStartPosition.Manual;
                this.globalConfigForm.Left = base.Left + (base.Width - this.globalConfigForm.Width) / 2;
                this.globalConfigForm.Top = base.Top + (base.Height - this.globalConfigForm.Height) / 2;
                this.globalConfigForm.Owner = this;
            }
            GlobalConfigInfo globalConfigInfo = this.globalConfigManager.GlobalConfig;
            this.globalConfigForm.LoadFormContents(globalConfigInfo);
            this.globalConfigForm.Show();
            this.globalConfigForm.Activate();
        }

        // Token: 0x06000A94 RID: 2708 RVA: 0x0003F3CC File Offset: 0x0003D5CC
        void manager_DeviceConfigChanged(object sender, DeviceConfigChangedEventArgs e)
        {
            this.ApplyDeviceConfigToDocuments(e.Guid);
        }

        /// <summary>
        /// Сохранение конфигурации прибора — открытым спектрам, которые на ней
        /// стоят.
        ///
        /// Открытый спектр держит СВОЮ копию: и объекта конфигурации (сохранение
        /// кладёт в менеджер клон, а документ остаётся при прежнем), и настроек
        /// поиска пиков (они правятся для одного спектра в панели поиска). Копии
        /// снимались один раз, при открытии документа, и правка на вкладке
        /// Analysis до открытого спектра не доходила: на экране оставались пики,
        /// найденные по старому SNR, а сказать об этом было нечему.
        ///
        /// Что спектр не отдаёт — перечислено в
        /// <see cref="FWHMPeakDetectionMethodConfig.AdoptFrom"/>. Калибровки,
        /// энергетическая и ПШПВ, здесь тоже не трогаются: они принадлежат
        /// спектру и подбираются по нему, а перенести их из прибора можно
        /// нарочно — кнопкой «Применить» (↻) панели управления измерением.
        /// Выбор прибора в списке «Устройство» той же панели калибровки и фон
        /// спектра с данными не переносит (`AMBER269`, 01.11.2026): там прибор
        /// лишь умолчание для того, чего у спектра своего нет.
        /// </summary>
        void ApplyDeviceConfigToDocuments(string guid)
        {
            DeviceConfigInfo saved;
            if (string.IsNullOrEmpty(guid)
                || !this.deviceConfigManager.DeviceConfigMap.TryGetValue(guid, out saved))
            {
                // Конфигурацию удалили: подставлять спектру нечего, и пусть он
                // остаётся при своей копии — по ней он и посчитан.
                return;
            }

            bool activeTouched = false;
            bool activeEfficiencyChanged = false;
            foreach (DocEnergySpectrum document in this.documentManager.DocumentList)
            {
                bool touched = false;
                bool efficiencyChanged = false;
                foreach (ResultData resultData in document.ResultDataFile.ResultDataList)
                {
                    if (resultData.DeviceConfigReference == null
                        || resultData.DeviceConfigReference.Guid != guid)
                    {
                        continue;
                    }

                    resultData.DeviceConfig = saved;
                    resultData.DeviceConfigReference = saved.CreateReference();
                    resultData.PeakDetectionMethodConfig = FWHMPeakDetectionMethodConfig.AdoptFrom(
                        saved.PeakDetectionMethodConfig as FWHMPeakDetectionMethodConfig,
                        resultData.PeakDetectionMethodConfig as FWHMPeakDetectionMethodConfig);
                    efficiencyChanged |= RefreshDeviceEfficiencyCopy(resultData, saved);
                    touched = true;
                }

                if (!touched)
                {
                    continue;
                }

                if (efficiencyChanged)
                {
                    document.Dirty = true;
                }

                document.UpdateDetectedPeaks = true;
                document.UpdateEnergySpectrum();
                activeTouched |= document == this.activeDocument;
                activeEfficiencyChanged |= efficiencyChanged && document == this.activeDocument;
            }

            if (activeEfficiencyChanged)
            {
                // (`AMBER267`) Новая кривая — новые активность, доза и подпись
                // в списке кривых панели, сразу, как при выборе её в панели.
                this.dcControlPanel.ShowDocumentStatus();
                this.ShowMeasurementResult(true);
                this.ShowDoseRate();
            }

            if (activeTouched)
            {
                // Пересчёт сразу, а не по таймеру: пользователь только что нажал
                // «Сохранить» и смотрит на этот спектр.
                this.UpdateDetectedPeakView();

                // (`AMBER183`, 05.10.2026) Окно отчёта FSA читает свои семь
                // флажков из копии настроек спектра только при смене документа
                // или спектра; копия выше заменена приборной, и без перечитывания
                // окно показывало прежние флажки при спектре, посчитанном уже с
                // новыми.
                if (this.dcFsaReportView != null && !this.dcFsaReportView.IsDisposed)
                {
                    this.dcFsaReportView.ActiveResultDataChanged();
                }
            }
        }

        /// <summary>
        /// ⛔ (`AMBER267`, решение Amber 28.10.2026 вопросником, дословно:
        /// «Обновлять копию прибора (Рекомендую)») Спектр, у которого выбрана
        /// кривая ПРИБОРА, держит её копию со времени выбора
        /// (<see cref="DCControlPanel.EfficiencyFromItem"/>). Сохранение
        /// конфигурации прибора копию не освежало, а повторный выбор той же
        /// строки списка событие не поднимает (индекс тот же) — и кривая,
        /// посчитанная после выбора, до открытого спектра не доходила: разбор
        /// FSA продолжал отказывать по пустой копии.
        ///
        /// Заменяется только копия кривой прибора того же Guid. Родная кривая
        /// спектра (<see cref="ResultData.FileEfficiency"/>, тождество ссылок)
        /// не трогается: по ней посчитан сохранённый замер, и правка прибора
        /// задним числом его не меняет. Кривую у прибора удалили — копия
        /// остаётся (панель показывает её отдельной строкой).
        ///
        /// Матрица, приехавшая с копией из файла спектра
        /// (<see cref="EfficiencyConfigData.EmbeddedMatrix"/>), переносится в
        /// свежую копию, если у той своей нет: годность по геометрии она
        /// проверяет сама при чтении.
        ///
        /// true — копия заменена и по содержимому отличается.
        /// </summary>
        public static bool RefreshDeviceEfficiencyCopy(ResultData resultData, DeviceConfigInfo saved)
        {
            EfficiencyConfigData current = resultData.Efficiency;
            if (current == null || saved == null || saved.EfficiencyConfigs == null
                || object.ReferenceEquals(current, resultData.FileEfficiency))
            {
                return false;
            }

            EfficiencyConfigData source = null;
            foreach (EfficiencyConfigData item in saved.EfficiencyConfigs)
            {
                if (item != null && item.Guid == current.Guid)
                {
                    source = item;
                    break;
                }
            }

            if (source == null || SameEfficiencyContent(current, source))
            {
                return false;
            }

            EfficiencyConfigData fresh = source.Copy();
            if (fresh.EmbeddedMatrix == null)
            {
                fresh.EmbeddedMatrix = current.EmbeddedMatrix;
            }

            resultData.Efficiency = fresh;
            return true;
        }

        /// <summary>
        /// Одинаковы ли две записи кривой по тому, что уходит в файл: сравнение
        /// сериализованным видом, чтобы новое поле записи не выпало из сверки
        /// молча. Матрица в памяти (`[XmlIgnore]`) не сравнивается.
        /// </summary>
        static bool SameEfficiencyContent(EfficiencyConfigData a, EfficiencyConfigData b)
        {
            return string.Equals(SerializeEfficiency(a), SerializeEfficiency(b), StringComparison.Ordinal);
        }

        static readonly XmlSerializer efficiencySerializer = new XmlSerializer(typeof(EfficiencyConfigData));

        static string SerializeEfficiency(EfficiencyConfigData config)
        {
            using (StringWriter writer = new StringWriter(CultureInfo.InvariantCulture))
            {
                efficiencySerializer.Serialize(writer, config);
                return writer.ToString();
            }
        }

        /// <returns>
        /// (`AMBER201`, подозрение полосы 2, 05.10.2026) false — документ НЕ создан
        /// (человек ответил «Нет» на вопрос о негодной калибровке прибора). Все
        /// девять вызывающих после этого писали в <c>activeDocument</c>, то есть
        /// в ПРЕЖНИЙ документ: импорт затирал чужой спектр, а без открытых
        /// документов падал на null.
        /// </returns>
        bool CreateDocument()
        {
            DocEnergySpectrum docEnergySpectrum = this.documentManager.CreateDocument();
            if (docEnergySpectrum != null)
            {
                docEnergySpectrum.DockAreas = DockAreas.Document;
                this.SubscribeDocumentEvent(docEnergySpectrum);
                docEnergySpectrum.Show(this.dockPanel1);
                docEnergySpectrum.SetDefaultHorizontalScale();
                this.ShowMeasurementResult(true);
                return true;
            }
            return false;
        }

        void AtomSpectraStripMenuItem_Click(object sender, EventArgs e)
        {
            OpenFileDialog openFileDialog = new OpenFileDialog();
            openFileDialog.Title = Resources.ImportAtomSpectraFileDialogTitle;
            openFileDialog.Filter = Resources.AtomSpectraFileFilter;
            openFileDialog.FilterIndex = 1;
            openFileDialog.RestoreDirectory = true;
            openFileDialog.Multiselect = true;
            if (openFileDialog.ShowDialog() != DialogResult.OK)
            {
                return;
            }

            foreach (string filePath in openFileDialog.FileNames)
            {
                if (!CreateDocument()) return; // `AMBER201`: документ не создан — не писать в прежний
                this.documentManager.ImportDocumentAtomSpectra(this.activeDocument, filePath);
                this.activeDocument.Dirty = true;
                this.UpdateAllView();
            }
        }

        void N42StripMenuItem_Click(object sender, EventArgs e)
        {
            OpenFileDialog openFileDialog = new OpenFileDialog();
            openFileDialog.Title = Resources.ImportN42FileDialogTitle;
            openFileDialog.Filter = Resources.N42FileFilter;
            openFileDialog.FilterIndex = 1;
            openFileDialog.RestoreDirectory = true;
            if (openFileDialog.ShowDialog() != DialogResult.OK)
            {
                return;
            }

            if (!CreateDocument()) return; // `AMBER201`: документ не создан — не писать в прежний
            this.documentManager.ImportDocumentN42(this.activeDocument, openFileDialog.FileName);
            this.activeDocument.Dirty = true;
            this.UpdateAllView();
        }

        void N42ExpStripMenuItem_Click(object sender, EventArgs e)
        {
            if (this.activeDocument != null)
            {
                this.documentManager.ExportDocumentN42(this.activeDocument);
                this.UpdateAllView();
            }
        }

        void AtomSpectraExpStripMenuItem_Click(object sender, EventArgs e)
        {
            if (this.activeDocument != null)
            {
                this.documentManager.ExportDocumentAtomSpectra(this.activeDocument);
                this.UpdateAllView();
            }
        }

        // Token: 0x06000A98 RID: 2712 RVA: 0x0003F5B4 File Offset: 0x0003D7B4
        void dcResultView_FormClosed(object sender, FormClosedEventArgs e)
        {
        }

        // Token: 0x06000A99 RID: 2713 RVA: 0x0003F5B8 File Offset: 0x0003D7B8
        public void RefreshAllView()
        {
            foreach (var doc in dockPanel1.Documents.OfType<DocWaterfall>())
                doc.RefreshScrollColors();
            this.dcSampleInfoView.LoadFormContents();
            this.ShowCountsRate();
            this.ShowDetectorFeature();
            this.ShowMeasurementResult(true);
            if (this.dcEnergyCalibrationView != null)
            {
                this.dcEnergyCalibrationView.UpdateEnergyCalibrationConfig();
                // (`AMBER276`) строки единой таблицы и кривая FWHM — одним обновлением
                this.dcEnergyCalibrationView.LoadCalibrationPoints();
            }
            foreach (DocEnergySpectrum docEnergySpectrum in this.documentManager.DocumentList)
            {
                docEnergySpectrum.EnergySpectrumView.RecalcChartParameters();
                docEnergySpectrum.EnergySpectrumView.PrepareViewData();
                docEnergySpectrum.EnergySpectrumView.RecalcScrollBar();
                docEnergySpectrum.EnergySpectrumView.Invalidate();
            }
        }

        // Token: 0x06000A9A RID: 2714 RVA: 0x0003F650 File Offset: 0x0003D850
        void MainForm_DragEnter(object sender, DragEventArgs e)
        {
            if (e.Data.GetDataPresent(DataFormats.FileDrop))
            {
                string[] array = (string[])e.Data.GetData(DataFormats.FileDrop);
                foreach (string path in array)
                {
                    if (!string.Equals(Path.GetExtension(path), ".xml", StringComparison.OrdinalIgnoreCase) &&
                        !DocWaterfall.Supports(path))
                    {
                        return;
                    }
                    if (!File.Exists(path))
                    {
                        return;
                    }
                }
                e.Effect = DragDropEffects.Copy;
            }
        }

        // Token: 0x06000A9B RID: 2715 RVA: 0x0003F6D8 File Offset: 0x0003D8D8
        void MainForm_DragDrop(object sender, DragEventArgs e)
        {
            if (e.Data.GetDataPresent(DataFormats.FileDrop))
            {
                string[] array = (string[])e.Data.GetData(DataFormats.FileDrop);
                if (array.Length == 1)
                {
                    string filename = array[0];
                    this.OpenExistingDocument(filename);
                    return;
                }
                if (array.Length > 1)
                {
                    foreach (string filename in array)
                    {
                        this.OpenExistingDocument(filename);
                    }
                }
            }
        }

        // Token: 0x06000A9C RID: 2716 RVA: 0x0003F754 File Offset: 0x0003D954
        void manualMToolStripMenuItem_Click(object sender, EventArgs e)
        {
            Process.Start("https://t.me/software_kbradar");
        }

        void atomSpectraToolStripMenuItem_Click(object sender, EventArgs e)
        {
            GuideLinks.OpenLink("https://atomspectra.com/");
        }

        // (`AMBER249`, `AMBER250`, Amber 20.10.2026) «Помощь» → «Гид по BecqMoni»: гид из дистрибутива
        // (docs\ рядом с exe) в браузере по умолчанию, на языке интерфейса — ?lang=ru или ?lang=en;
        // без копии — сайт. Отказ называется словами, а не глотается (как OpenLink в AboutForm, `A14`).
        void guideGToolStripMenuItem_Click(object sender, EventArgs e)
        {
            try
            {
                GuideLinks.OpenLocal();
            }
            catch (Exception ex)
            {
                AppUi.Report(string.Format(Resources.ERROpenLinkFailure, GuideLinks.LocalIndex, ex.Message),
                    Resources.ErrorDialogTitle, MessageBoxIcon.Exclamation);
            }
        }

        // Token: 0x06000A9D RID: 2717 RVA: 0x0003F764 File Offset: 0x0003D964
        void newSpectrumNToolStripMenuItem1_Click(object sender, EventArgs e)
        {
            this.AddNewSpectrum(this.activeDocument);
        }

        // Token: 0x06000A9E RID: 2718 RVA: 0x0003F774 File Offset: 0x0003D974
        void deleteDToolStripMenuItem_Click(object sender, EventArgs e)
        {
            this.DeleteActiveSpectrum(this.activeDocument);
        }

        // Token: 0x06000A9F RID: 2719 RVA: 0x0003F784 File Offset: 0x0003D984
        void addSpectrumFromFileFToolStripMenuItem_Click(object sender, EventArgs e)
        {
            this.LoadSpectrumFromFile(this.activeDocument);
        }

        // Token: 0x06000AA0 RID: 2720 RVA: 0x0003F794 File Offset: 0x0003D994
        void toolStripMenuItem1_Click(object sender, EventArgs e)
        {
            this.SaveSpectrumToFile(this.activeDocument);
        }

        void exportBgToolStripMenuItem_Click(object sender, EventArgs e)
        {
            this.SaveBGSpectrumToFile();
        }

        void hardSubtractToolStripMenuItem_Click(object sender, EventArgs e)
        {
            this.SaveHardSubtractSpectrumToFile();
        }

        void NormalizeSpectrumStripMenuItem_Click(object sender, EventArgs e)
        {
            if (this.activeDocument == null || this.activeDocument.ActiveResultData.DeviceConfigReference.Guid == null)
            {
                return;
            }
            NormalizeSpectrum(this.activeDocument);
        }

        void ApplyDeadTimeCorrectionStripMenuItem_Click(object sender, EventArgs e)
        {
            if (this.activeDocument == null)
            {
                return;
            }

            DeviceConfigInfo deviceConfigInfo = null;

            using (SelectDeviceDialog dialog = new SelectDeviceDialog(this))
            {
                dialog.ShowDialog();
                string deviceGUID = dialog.SendData();
                if (deviceGUID == null) return;
                deviceConfigInfo = deviceConfigManager.DeviceConfigMap[deviceGUID];
            }

            if (deviceConfigInfo == null) return;

            // ⛔ `A319` (решение Amber 13.10.2026): у конфигурации с мёртвым временем 0
            // живое время НЕ пересчитывается — пересчёт с нулём приравнял бы его
            // реальному и стёр бы время, которое прибор намерил сам. Человеку
            // говорится, что поправка не нужна; решение — в CountsRateManager,
            // его мерит DeadTimeZeroProbeP250.
            EnergySpectrum spectrum = this.activeDocument.ActiveResultData.EnergySpectrum;
            if (!CountsRateManager.ApplyDeadTimeCorrection(spectrum, deviceConfigInfo.InputDeviceConfig))
            {
                MessageBox.Show(
                    string.Format(CultureInfo.InvariantCulture, Resources.MSGDeadTimeCorrectionNotNeeded,
                        deviceConfigInfo.Name,
                        spectrum.LiveTime.ToString("f1", CultureInfo.InvariantCulture),
                        spectrum.MeasurementTime.ToString("f1", CultureInfo.InvariantCulture)),
                    Resources.NotificationDialogTitle,
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Information);
                return;
            }

            this.activeDocument.Dirty = true;
            this.UpdateAllView();
        }


        void ConcatSpectrumsStripMenuItem_Click(object sender, EventArgs e)
        {
            if (this.activeDocument == null)
            {
                return;
            }

            using (ChanNumberChangeDialog dialog = new ChanNumberChangeDialog(this))
            {
                dialog.ShowDialog();
                int newChan = dialog.SendData();
                if (newChan == 0) return;
                // (П325) Границы — те же, что у самого окна (`ChannelCountLimits`, решение Amber
                // 15.10.2026 «64…65536 (Рекомендую)»): прежнее `newChan > 64` отказывало на 64,
                // которую окно уже пропустило, — человек видел «годно» в окне и отказ сразу за ним.
                if (ChannelCountLimits.Accepts(newChan) && newChan != this.activeDocument.ActiveResultData.EnergySpectrum.NumberOfChannels)
                {
                    // (П319, Н5) отказ (нехватка памяти на новый массив) — документа нет,
                    // и подгонять масштаб нечему.
                    if (ConcatSpectrums(this.activeDocument, newChan)
                        && this.activeDocument.EnergySpectrumView.HorizontalMagnification == HorizontalMagnification.Fit)
                    {
                        this.activeDocument.EnergySpectrumView.FitHorizontalScale();
                    }
                }
                else
                {
                    // (П319, Н6) заголовок и значок: без них окно отказа — с пустой строкой заголовка.
                    MessageBox.Show(Resources.ERRChanNumber, Resources.ErrorDialogTitle, MessageBoxButtons.OK, MessageBoxIcon.Exclamation);
                }
            }            
        }

        void CutoffStripMenuItem_Click(object sender, EventArgs e)
        {
            if (this.activeDocument == null)
            {
                return;
            }

            using (SpectrumCutOffDialog dialog = new SpectrumCutOffDialog(this))
            {
                dialog.ShowDialog();
                (bool resultstatus, bool isEnergy, double energyVal, int channel) = dialog.SendData();
                if (!resultstatus)
                {
                    return;
                }
                if (energyVal == 0.0 && channel == 0)
                {
                    MessageBox.Show(Resources.ERRChanNumber, Resources.ErrorDialogTitle, MessageBoxButtons.OK, MessageBoxIcon.Exclamation); // П319 Н6: заголовок и значок
                    return;
                }
                if (!isEnergy && channel >= this.activeDocument.ActiveResultData.EnergySpectrum.NumberOfChannels)
                {
                    MessageBox.Show(Resources.ERRChanNumber, Resources.ErrorDialogTitle, MessageBoxButtons.OK, MessageBoxIcon.Exclamation); // П319 Н6: заголовок и значок
                    return;
                }
                // (`AMBER201`, подозрение полосы 2, 05.10.2026) Обрезка до нуля
                // каналов: энергия ниже E(0) давала канал 0, проверка пропускала
                // его (сравнивалась только верхняя граница), и создавался документ
                // со спектром из НУЛЯ каналов. Канал считается тем же вызовом, что
                // у самой обрезки (`SpectrumAriphmetics.CutoffSpectrumEnergy`).
                if (!isEnergy && channel < 1)
                {
                    MessageBox.Show(Resources.ERRChanNumber, Resources.ErrorDialogTitle, MessageBoxButtons.OK, MessageBoxIcon.Exclamation); // П319 Н6: заголовок и значок
                    return;
                }
                if (isEnergy)
                {
                    PolynomialEnergyCalibration calibration = (PolynomialEnergyCalibration)this.activeDocument.ActiveResultData.EnergySpectrum.EnergyCalibration;
                    int chan = Convert.ToInt32(PolynomialEnergyCalibration.ChannelOf(calibration, energyVal, this.activeDocument.ActiveResultData.EnergySpectrum.NumberOfChannels));
                    if (chan < 1 || chan >= this.activeDocument.ActiveResultData.EnergySpectrum.NumberOfChannels)
                    {
                        MessageBox.Show(Resources.ERRChanNumber, Resources.ErrorDialogTitle, MessageBoxButtons.OK, MessageBoxIcon.Exclamation); // П319 Н6: заголовок и значок
                        return;
                    }
                }
                Cutoff(this.activeDocument, isEnergy, energyVal: energyVal, channel: channel);
            }
        }

        void Cutoff(DocEnergySpectrum docEnergySpectrum, bool isEnergy, double energyVal = 0.0, int channel = 0)
        {
            if (!CreateDocument()) return; // `AMBER201`: документ не создан — не писать в прежний
            this.activeDocument.ActiveResultData.EnergySpectrum = SpectrumAriphmetics.Cutoff(docEnergySpectrum.ActiveResultData.EnergySpectrum, isEnergy: isEnergy, energyVal: energyVal, channel: channel);
            this.activeDocument.ActiveResultData.DeviceConfigReference = null;
            this.activeDocument.ActiveResultData.DeviceConfig = new DeviceConfigInfo();
            if (docEnergySpectrum.ActiveResultData.BackgroundEnergySpectrum != null)
            {
                if (isEnergy)
                {
                    this.activeDocument.ActiveResultData.BackgroundEnergySpectrum = SpectrumAriphmetics.CutoffSpectrumChannels(docEnergySpectrum.ActiveResultData.BackgroundEnergySpectrum, this.activeDocument.ActiveResultData.EnergySpectrum.NumberOfChannels);
                } else
                {
                    this.activeDocument.ActiveResultData.BackgroundEnergySpectrum = SpectrumAriphmetics.Cutoff(docEnergySpectrum.ActiveResultData.BackgroundEnergySpectrum, isEnergy: isEnergy, energyVal: energyVal, channel: channel);
                }
            }
            this.activeDocument.ActiveResultData.ResultDataStatus = docEnergySpectrum.ActiveResultData.ResultDataStatus.Clone();
            this.activeDocument.ActiveResultData.PresetTime = docEnergySpectrum.ActiveResultData.PresetTime;
            this.activeDocument.ActiveResultData.EndTime = docEnergySpectrum.ActiveResultData.EndTime;
            this.activeDocument.ActiveResultData.PulseCollection = docEnergySpectrum.ActiveResultData.PulseCollection.Clone();
            this.activeDocument.ActiveResultData.SampleInfo = docEnergySpectrum.ActiveResultData.SampleInfo.Clone(); // `AMBER201` 2.14: своя карточка пробы — масса и объём новой правкой не меняют исходный документ
            this.activeDocument.ActiveResultData.StartTime = docEnergySpectrum.ActiveResultData.StartTime;
            // (`AMBER170`, 05.10.2026) Кривой разрешения может не быть — это законное
            // состояние после ResetSpectrumConfig (импорт CSV/GBS с другим числом каналов).
            // Без сторожа здесь падал NullReferenceException, а новый документ к этому
            // мигу уже создан и оставался недостроенным (без Dirty и перерисовки).
            // Обрезка шкалу каналов не меняет, поэтому кривая копируется как есть.
            this.activeDocument.ActiveResultData.FwhmCalibration = docEnergySpectrum.ActiveResultData.FwhmCalibration != null
                ? docEnergySpectrum.ActiveResultData.FwhmCalibration.Clone()
                : null;
            this.activeDocument.Dirty = true;
            this.UpdateAllView();
            if (this.activeDocument.EnergySpectrumView.HorizontalMagnification == HorizontalMagnification.Fit)
            {
                this.activeDocument.EnergySpectrumView.FitHorizontalScale();
            }
        }

        // Token: 0x06000AA1 RID: 2721 RVA: 0x0003F7A4 File Offset: 0x0003D9A4
        void startMeasurementSToolStripMenuItem_Click(object sender, EventArgs e)
        {
            this.dcControlPanel.StartMeasurement();
        }

        // Token: 0x06000AA2 RID: 2722 RVA: 0x0003F7B4 File Offset: 0x0003D9B4
        void stopMeasurementTToolStripMenuItem_Click(object sender, EventArgs e)
        {
            this.dcControlPanel.StopMeasurement();
        }

        // Token: 0x06000AA3 RID: 2723 RVA: 0x0003F7C4 File Offset: 0x0003D9C4
        void clearDataCToolStripMenuItem_Click(object sender, EventArgs e)
        {
            this.dcControlPanel.ClearMeasurementResult();
        }

        // Token: 0x06000AA4 RID: 2724 RVA: 0x0003F7D4 File Offset: 0x0003D9D4
        void forFwhmToolStripMenuItem_Click(object sender, EventArgs e)
        {
            const string path = "fwhm.txt";
            try
            {
                WriteFwhmDiagnostic(path, this.activeDocument?.ActiveResultData?.EnergySpectrum);
            }
            catch (Exception ex)
            {
                MessageBox.Show(string.Format(Resources.ERRFileSaveFailure, path, ex.Message),
                                Resources.ErrorDialogTitle, MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        static void WriteFwhmDiagnostic(string path, EnergySpectrum spectrum)
        {
            if (spectrum?.Spectrum == null || spectrum.EnergyCalibration == null)
                throw new InvalidOperationException(Resources.ResourceManager.GetString("FwhmDiagnosticNoAnchors"));

            double countingTime = spectrum.EffectiveLiveTime;
            if (!(countingTime > 0.0) || double.IsInfinity(countingTime))
                throw new InvalidOperationException(Resources.ResultNoCountingTime);

            int channels = Math.Min(spectrum.NumberOfChannels, spectrum.Spectrum.Length);
            var calibration = spectrum.EnergyCalibration;
            if (channels < 2 || !(calibration.ChannelToEnergy(0.0) <= 530.0
                                  && calibration.ChannelToEnergy(channels - 1) >= 780.0))
                throw new InvalidOperationException(Resources.ResourceManager.GetString("FwhmDiagnosticNoAnchors"));

            double first = calibration.EnergyToChannel(530.0, channels);
            double last = calibration.EnergyToChannel(780.0, channels);
            if (!(first >= 0.0 && last >= 0.0 && first < channels && last < channels) || (int)last <= (int)first)
                throw new InvalidOperationException(Resources.ResourceManager.GetString("FwhmDiagnosticNoAnchors"));

            int low = (int)first, high = (int)last;
            double lowerRate = spectrum.Spectrum[low] / countingTime;
            double upperRate = spectrum.Spectrum[high] / countingTime;
            Utils.AtomicFileWriter.Write(path, stream =>
            {
                using (var writer = new StreamWriter(stream, Encoding.GetEncoding(932), 1024, true))
                {
                    bool hasRows = false;
                    for (int i = 0; i < channels; i++)
                    {
                        double energy = calibration.ChannelToEnergy(i);
                        if (!(energy >= 627.0 && energy <= 780.0))
                            continue;

                        double value = spectrum.Spectrum[i] / countingTime
                            - (double)(high - i) / (high - low) * (lowerRate - upperRate);
                        if (double.IsNaN(value) || double.IsInfinity(value))
                            throw new InvalidOperationException(Resources.ResourceManager.GetString("FwhmDiagnosticNonFinite"));

                        writer.WriteLine(energy.ToString(System.Globalization.CultureInfo.InvariantCulture)
                            + " " + value.ToString(System.Globalization.CultureInfo.InvariantCulture));
                        hasRows = true;
                    }

                    if (!hasRows)
                        throw new InvalidOperationException(Resources.ResourceManager.GetString("FwhmDiagnosticNoRows"));
                }
            });
        }

        // Token: 0x06000AA7 RID: 2727 RVA: 0x0003F96C File Offset: 0x0003DB6C
        void dockPanel1_ContentRemoved(object sender, DockContentEventArgs e)
        {
            if (e.Content is DCResultView)
            {
                DCResultView item = (DCResultView)e.Content;
                this.dcResultViewList.Remove(item);
            }
        }

        // Token: 0x06000AA8 RID: 2728 RVA: 0x0003F9A8 File Offset: 0x0003DBA8
        void oSDefaultToolStripMenuItem_Click(object sender, EventArgs e)
        {
            this.globalConfigManager.GlobalConfig.Language = "OS";
            this.UpdateLanguageCheckState();
            MessageBox.Show(BecquerelMonitor.Properties.Resources.RestartRequiredMessage, Resources.NotificationDialogTitle, MessageBoxButtons.OK, MessageBoxIcon.Information); // П319 Н6
        }

        // Token: 0x06000AA9 RID: 2729 RVA: 0x0003F9D0 File Offset: 0x0003DBD0
        void neutralToolStripMenuItem_Click(object sender, EventArgs e)
        {
            this.globalConfigManager.GlobalConfig.Language = "";
            this.UpdateLanguageCheckState();
            MessageBox.Show(BecquerelMonitor.Properties.Resources.RestartRequiredMessage, Resources.NotificationDialogTitle, MessageBoxButtons.OK, MessageBoxIcon.Information); // П319 Н6
        }

        // Token: 0x06000AAA RID: 2730 RVA: 0x0003F9F8 File Offset: 0x0003DBF8
        void jaJPToolStripMenuItem_Click(object sender, EventArgs e)
        {
            this.globalConfigManager.GlobalConfig.Language = "ru-RU";
            this.UpdateLanguageCheckState();
            MessageBox.Show(BecquerelMonitor.Properties.Resources.RestartRequiredMessage, Resources.NotificationDialogTitle, MessageBoxButtons.OK, MessageBoxIcon.Information); // П319 Н6
        }

        // Token: 0x06000AAB RID: 2731 RVA: 0x0003FA20 File Offset: 0x0003DC20
        void UpdateLanguageCheckState()
        {
            foreach (object obj in this.languageToolStripMenuItem.DropDownItems)
            {
                ToolStripMenuItem toolStripMenuItem = (ToolStripMenuItem)obj;
                toolStripMenuItem.Checked = false;
            }
            string language = this.globalConfigManager.GlobalConfig.Language;
            if (language == "ru-RU")
            {
                this.jaJPToolStripMenuItem.Checked = true;
                return;
            }
            if (language == "")
            {
                this.neutralToolStripMenuItem.Checked = true;
                return;
            }
            this.oSDefaultToolStripMenuItem.Checked = true;
        }

        // Token: 0x06000AAC RID: 2732 RVA: 0x0003FAE0 File Offset: 0x0003DCE0
        void UpdateLayoutCheckState()
        {
            foreach (object obj in this.toolStripMenuItem7.DropDownItems)
            {
                ToolStripMenuItem toolStripMenuItem = (ToolStripMenuItem)obj;
                toolStripMenuItem.Checked = false;
            }
            if (this.layoutMode == LayoutMode.UserMode)
            {
                this.userLayoutToolStripMenuItem.Checked = true;
                return;
            }
            if (this.layoutMode == LayoutMode.ExpertMode)
            {
                this.expertLayoutToolStripMenuItem.Checked = true;
            }
        }

        // Token: 0x06000AAD RID: 2733 RVA: 0x0003FB78 File Offset: 0x0003DD78
        public void UpdateDeviceConfigForm()
        {
            if (this.deviceConfigForm != null && !this.deviceConfigForm.IsDisposed)
            {
                this.deviceConfigForm.UpdateModifiedConfigFile();
            }
        }

        // Token: 0x06000AAE RID: 2734 RVA: 0x0003FBA0 File Offset: 0x0003DDA0
        void userLayoutToolStripMenuItem_Click(object sender, EventArgs e)
        {
            if (this.layoutMode == LayoutMode.UserMode)
            {
                return;
            }
            string text = this.LayoutConfigFile();
            // Человек здесь на месте и смена раскладки СОТРЁТ нынешнюю с
            // экрана — об отказе записи говорится сразу (`A13`).
            this.SaveLayoutXml(text, true);
            this.layoutMode = LayoutMode.UserMode;
            this.UpdateLayoutCheckState();
            text = this.LayoutConfigFile();
            this.dockPanel1.SuspendLayout(true);
            this.CloseAllDocuments();
            this.InitializeToolViews();
            // `AMBER43`: чтение под заслоном; человек на месте — слово сразу.
            this.LoadLayoutXml(text, true);
            this.dockPanel1.ResumeLayout(true, true);
        }

        // Token: 0x06000AAF RID: 2735 RVA: 0x0003FC4C File Offset: 0x0003DE4C
        void expertLayoutToolStripMenuItem_Click(object sender, EventArgs e)
        {
            if (this.layoutMode == LayoutMode.ExpertMode)
            {
                return;
            }
            string text = this.LayoutConfigFile();
            // То же, что и в пользовательской раскладке (`A13`).
            this.SaveLayoutXml(text, true);
            this.layoutMode = LayoutMode.ExpertMode;
            this.UpdateLayoutCheckState();
            text = this.LayoutConfigFile();
            this.dockPanel1.SuspendLayout(true);
            this.CloseAllDocuments();
            this.InitializeToolViews();
            // `AMBER43`: то же, что и в пользовательской раскладке.
            this.LoadLayoutXml(text, true);
            this.dockPanel1.ResumeLayout(true, true);
        }

        // Token: 0x06000AB0 RID: 2736 RVA: 0x0003FCF8 File Offset: 0x0003DEF8
        string LayoutConfigFile()
        {
            return userDirectoryLayout + "ExpertMode.xml";
        }

        /// <summary>
        /// Прочитать раскладку панелей ПОД ЗАСЛОНОМ (`AMBER43`; решение Amber
        /// 15.09.2026 дословно: «Не падать: отложить сломанный, поднять `.bak`,
        /// иначе умолчание; сказать окном после показа»; решение Amber
        /// 17.09.2026 дословно: «Поставочная раскладка как умолчание»). Само
        /// чтение — лестница целевой файл → <c>.bak</c> → поставочный
        /// <c>config\layout\ExpertMode.xml</c> из каталога приложения →
        /// встроенная копия → пусто — и откладывание сломанного файла —
        /// <see cref="LayoutFile.Load(DockPanel, string, DeserializeDockContent)"/>;
        /// здесь только слово за экраном.
        ///
        /// Три места чтения — запуск и два пункта меню раскладки — идут одним
        /// путём; до 17.09.2026 в каждом стояло голое <c>LoadFromXml</c>.
        ///
        /// ГДЕ ГОВОРИТСЯ:
        ///   * <paramref name="canReportNow"/> = true (пункты меню) — человек
        ///     на месте, окно сразу;
        ///   * false (запуск, <c>MainForm_Load</c>) — окна ещё нет на экране,
        ///     текст ВОЗВРАЩАЕТСЯ вызывающему и показывается из
        ///     <c>MainForm_ShownReportLayout</c>, тем же путём, что записка
        ///     `A13`;
        ///   * без окон (<see cref="AppUi.HasWindows"/> = false) слово идёт
        ///     сразу строкой в поток ошибок: ждать <c>Shown</c> там некому, а
        ///     отказ чтения молчать не должен (память «Признак отказа без
        ///     читателя»).
        /// Файла НЕ БЫЛО — не отказ и не окно: показана поставочная раскладка
        /// молча; отказала и она — строка в поток ошибок без окон
        /// (<see cref="LayoutFile.DescribeAbsent"/>), чтобы битая поставочная
        /// копия не молчала хотя бы пробе.
        /// </summary>
        /// <param name="fileName">файл раскладки</param>
        /// <param name="canReportNow">true — окно сразу; false — отложить до показа</param>
        /// <returns>текст отложенного сообщения (только при canReportNow = false в окнах), иначе null</returns>
        string LoadLayoutXml(string fileName, bool canReportNow)
        {
            LayoutFile.LoadOutcome outcome = LayoutFile.Load(this.dockPanel1, fileName, this.m_deserializeDockContent);
            this.AdoptRetiredFwhmCalibrationTab();
            if (!outcome.Failed)
            {
                string absent = LayoutFile.DescribeAbsent(outcome);
                if (absent.Length > 0)
                {
                    AppUi.Note(absent);
                }
                return null;
            }
            string text = LayoutFile.Describe(outcome);
            if (canReportNow || !AppUi.HasWindows)
            {
                AppUi.Report(text, Resources.LayoutSaveFailedTitle, MessageBoxIcon.Warning);
                return null;
            }
            return text;
        }

        /// <summary>
        /// (`AMBER276`) Раскладка прежней версии несёт ДВЕ вкладки калибровки — энергии и
        /// FWHM, — а окно теперь одно и стоит на месте вкладки энергии. Если там оно
        /// скрыто (или его строки в раскладке нет), а вкладка FWHM была видна, единая
        /// вкладка встаёт на место FWHM: прежняя раскладка не теряет видимую вкладку
        /// калибровки. Заглушка снимается в любом случае.
        /// </summary>
        void AdoptRetiredFwhmCalibrationTab()
        {
            DockContent placeholder = this.retiredFwhmCalibrationPlaceholder;
            this.retiredFwhmCalibrationPlaceholder = null;
            if (placeholder == null || placeholder.IsDisposed)
            {
                return;
            }
            try
            {
                DCEnergyCalibrationView unified = this.dcEnergyCalibrationView;
                bool placeholderShown = placeholder.DockPanel != null
                                        && placeholder.DockState != DockState.Hidden
                                        && placeholder.DockState != DockState.Unknown;
                bool unifiedShown = unified != null && !unified.IsDisposed && unified.DockPanel != null
                                    && unified.DockState != DockState.Hidden
                                    && unified.DockState != DockState.Unknown;
                if (placeholderShown && !unifiedShown && unified != null && !unified.IsDisposed)
                {
                    if (placeholder.Pane != null)
                    {
                        unified.Show(placeholder.Pane, placeholder);
                    }
                    else
                    {
                        unified.Show(this.dockPanel1);
                    }
                }
            }
            catch (Exception ex)
            {
                // Раскладка прочитана; не встала только единая вкладка на чужое место —
                // её откроет «Вид». Слово — строкой, без окна (запуск).
                AppUi.Note("BecqMoni: вкладка калибровки на месте прежней вкладки FWHM не встала: " + ex.Message);
            }
            finally
            {
                placeholder.Close();
            }
        }

        /// <summary>
        /// Слово об отказе чтения раскладки на запуске, ждущее показа окна
        /// (`AMBER43`); читает <c>MainForm_ShownReportLayout</c>.
        /// </summary>
        string pendingLayoutLoadReport;

        /// <summary>
        /// Записать раскладку панелей — и дать отказу ЧИТАТЕЛЯ. Строка `A13`.
        ///
        /// ⛔ ЧТО БЫЛО. Все три места записи — закрытие программы,
        /// «Пользовательская раскладка», «Экспертная раскладка» — стояли под
        /// <c>try { this.dockPanel1.SaveAsXml(fileName); } catch (Exception) { }</c>
        /// с ПУСТЫМ телом. Разложил панели, закрыл программу, запустил снова —
        /// расстановка прежняя, и узнать почему неоткуда: отказ съеден на
        /// месте. Причины житейские: файл держит второй экземпляр приложения,
        /// каталог профиля перенесён политикой, у файла снят доступ на запись.
        ///
        /// ⛔ ПОЧЕМУ ПРИ ЗАКРЫТИИ ОКНА НЕТ (<paramref name="canReportNow"/> =
        /// false), и это не осторожность:
        ///   * <c>MainForm_FormClosing</c> исполняется и при завершении
        ///     сеанса Windows (<c>CloseReason.WindowsShutDown</c>). Модальное
        ///     окно там держит выключение, а система через свой срок убивает
        ///     приложение — то есть сообщение не прочитает НИКТО, зато
        ///     выключение встанет;
        ///   * человек уже нажал «выход»; окно после этого читается как
        ///     зависание, а не как ответ;
        ///   * ответить на него в тот миг всё равно нечем: повторять запись
        ///     некуда, а причина отказа снаружи приложения.
        ///
        /// Вместо окна делается ДВА дела, и оба — не для тишины:
        ///   1. раскладка спасается копией во временный каталог, то есть
        ///      работа человека не теряется, а получает адрес;
        ///   2. пишется записка, и её читает СЛЕДУЮЩИЙ ЗАПУСК
        ///      (<see cref="ReportPendingLayoutFailure"/>) — там окно уместно,
        ///      и там сказанное уже можно исполнить: снять запрет и вернуть
        ///      файл на место.
        ///
        /// ⚠ Записка и копия ложатся в <c>Path.GetTempPath()</c>, а НЕ рядом с
        /// файлом раскладки. Причина мерена делом: в опыте отказ вызван именно
        /// недоступностью того самого файла, и записка рядом с ним легла бы
        /// ровно с тем же отказом — читатель признака сгинул бы вместе с
        /// признаком.
        ///
        /// ⛔ САМА ЗАПИСЬ — АТОМАРНАЯ (`AMBER43`, 17.09.2026). `A13` дала отказу
        /// читателя, но не убрала поломку: <c>dockPanel1.SaveAsXml(имя)</c>
        /// библиотеки сперва ОБРЕЗАЕТ файл до нуля и лишь потом пишет, и
        /// процесс, остановленный между шагами (завершение сеанса Windows,
        /// отказ сериализации, полный диск), оставлял пустой файл — а тот
        /// валил следующий запуск. Теперь пишет <see cref="LayoutFile.Save"/>:
        /// в память → <c>.tmp</c> рядом → <c>File.Replace</c> с копией
        /// <c>.bak</c>. Отказ сериализации файла не касается вовсе; старый файл
        /// остаётся целым и читаемым. Довод и замер — в <see cref="LayoutFile"/>.
        /// </summary>
        /// <param name="fileName">куда записать раскладку</param>
        /// <param name="canReportNow">
        /// true — человек за экраном и об отказе говорится немедленно;
        /// false — приложение закрывается, окна нет, отказ уходит запиской.
        /// </param>
        /// <returns>true, если запись состоялась</returns>
        bool SaveLayoutXml(string fileName, bool canReportNow)
        {
            try
            {
                LayoutFile.Save(this.dockPanel1, fileName);
                return true;
            }
            catch (Exception ex)
            {
                if (canReportNow)
                {
                    AppUi.Report(
                        string.Format(Resources.LayoutSaveFailed, AppUi.Where(fileName), ex.Message),
                        Resources.LayoutSaveFailedTitle,
                        MessageBoxIcon.Warning);
                }
                else
                {
                    this.RecordLayoutSaveFailure(fileName, ex);
                }
                return false;
            }
        }

        /// <summary>
        /// Отказ записи раскладки при ЗАКРЫТИИ: спасти раскладку копией и
        /// оставить записку следующему запуску. Довод — в
        /// <see cref="SaveLayoutXml"/>.
        /// </summary>
        void RecordLayoutSaveFailure(string fileName, Exception cause)
        {
            string rescued = null;
            try
            {
                string rescue = Path.Combine(Path.GetTempPath(), "BecqMoni.layout-rescued.xml");
                // Та же атомарная запись, что и у основного файла (`AMBER43`):
                // спасательная копия, обрезанная на полпути, спасением не была бы.
                LayoutFile.Save(this.dockPanel1, rescue);
                rescued = rescue;
            }
            catch (Exception)
            {
                // Спасти не вышло — тогда записка скажет и об этом тоже.
                rescued = null;
            }
            string text = string.Format(
                Resources.LayoutSaveFailedOnExit,
                DateTime.Now.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture),
                AppUi.Where(fileName),
                cause != null ? cause.Message : "",
                (rescued != null)
                    ? string.Format(Resources.LayoutSaveRescued, rescued)
                    : Resources.LayoutSaveNotRescued);
            try
            {
                File.WriteAllText(this.LayoutFailureNoteFile(), text, Encoding.UTF8);
            }
            catch (Exception)
            {
                // Не легла и записка: сказать больше нечем и НЕКОМУ — окно при
                // закрытии не поднимается. Дальше идёт обычное завершение.
            }
        }

        /// <summary>
        /// Записка «раскладка не записалась» — одна на пользователя, во
        /// временном каталоге (см. <see cref="SaveLayoutXml"/>).
        /// </summary>
        string LayoutFailureNoteFile()
        {
            return Path.Combine(Path.GetTempPath(), "BecqMoni.layout-not-saved.txt");
        }

        /// <summary>
        /// ЧИТАТЕЛЬ записки: сказать при запуске, что прошлое закрытие не
        /// сумело записать раскладку, и убрать записку. Без него запись при
        /// закрытии осталась бы признаком без читателя, то есть остатком.
        ///
        /// Записка снимается ДО показа: иначе окно, закрытое крестиком или
        /// отказ удаления, повторяли бы одно и то же сообщение каждый запуск.
        /// </summary>
        void ReportPendingLayoutFailure()
        {
            string note = this.LayoutFailureNoteFile();
            string text;
            try
            {
                if (!File.Exists(note))
                {
                    return;
                }
                text = File.ReadAllText(note, Encoding.UTF8);
            }
            catch (Exception)
            {
                return;
            }
            try
            {
                File.Delete(note);
            }
            catch (Exception)
            {
            }
            if (string.IsNullOrEmpty(text))
            {
                return;
            }
            AppUi.Report(text, Resources.LayoutSaveFailedTitle, MessageBoxIcon.Warning);
        }

        // Token: 0x06000AB1 RID: 2737 RVA: 0x0003FD20 File Offset: 0x0003DF20
        void CloseAllDocuments()
        {
            if (this.dockPanel1.DocumentStyle == DocumentStyle.SystemMdi)
            {
                foreach (Form form in base.MdiChildren)
                {
                    form.Close();
                }
                return;
            }
            for (int j = this.dockPanel1.Contents.Count - 1; j >= 0; j--)
            {
                if (this.dockPanel1.Contents[j] != null)
                {
                    IDockContent dockContent = this.dockPanel1.Contents[j];
                    dockContent.DockHandler.Close();
                }
            }
        }

        public List<DocEnergySpectrum> DocumentList
        {
            get
            {
                return this.documentManager.DocumentList;
            }
        }

        // Token: 0x040005C7 RID: 1479
        LayoutMode layoutMode;

        // Token: 0x040005C8 RID: 1480
        DeserializeDockContent m_deserializeDockContent;

        // Token: 0x040005C9 RID: 1481
        DocumentManager documentManager = DocumentManager.GetInstance();

        // Token: 0x040005CA RID: 1482
        DeviceConfigManager deviceConfigManager;

        // Token: 0x040005CD RID: 1485
        DoseRateManager doseRateManager;

        CountsRateManager countsRateManager;

        // Token: 0x040005CE RID: 1486
        GlobalConfigManager globalConfigManager;

        // Token: 0x040005D0 RID: 1488
        DeviceConfigForm deviceConfigForm;

        // Token: 0x040005D2 RID: 1490
        NuclideDefinitionForm nuclideDefinitionForm;

        // Token: 0x040005D3 RID: 1491
        GlobalConfigForm globalConfigForm;

        // Token: 0x040005D4 RID: 1492
        DCControlPanel dcControlPanel;

        // Token: 0x040005D6 RID: 1494
        DCPulseView dcPulseView;

        // Token: 0x040005D7 RID: 1495
        DCSampleInfoView dcSampleInfoView;

        // Token: 0x040005D8 RID: 1496
        DCSpectrumListView dcSpectrumListView;

        // Token: 0x040005DA RID: 1498
        DCPeakDetectionView dcPeakDetectionView;

        // Token: 0x040005DC RID: 1500
        DCEnergyCalibrationView dcEnergyCalibrationView;

        // Token: 0x040005DD RID: 1501
        DCCountRateView dcCountRateView;

        /// <summary>
        /// (`AMBER276`) Строка раскладки окон прежней вкладки калибровки FWHM. Класс с этим
        /// именем остался (это реализация единой вкладки), но окно приложения заводится
        /// наследником <see cref="DCEnergyCalibrationView"/>, и новая раскладка этой строки
        /// не несёт; несут её раскладки прежних версий.
        /// </summary>
        const string RetiredFwhmCalibrationPersistString = "BecquerelMonitor.DCFwhmCalibrationView";

        /// <summary>(`AMBER276`) Заглушка на месте прежней вкладки FWHM на время чтения раскладки.</summary>
        DockContent retiredFwhmCalibrationPlaceholder;

        FSAReportView dcFsaReportView;

        NucBase.NucBase nucBaseView;

        // Token: 0x040005DE RID: 1502
        List<DCResultView> dcResultViewList = new List<DCResultView>();

        // Token: 0x040005DF RID: 1503
        DocEnergySpectrum activeDocument;

        // Token: 0x040005E0 RID: 1504
        System.Windows.Forms.Timer timer;

        // Token: 0x040005E1 RID: 1505
        bool timerBusy;

        // Token: 0x040005E1 RID: 1505
        bool doUpdatePulseView = true;

        // Token: 0x040005E2 RID: 1506
        double defaultEnergyScale = 1.0;

        // Token: 0x040005E3 RID: 1507
        bool mainFormClosing;

        /// <summary>
        /// Приложение закрывается: <c>MainForm_FormClosing</c> прошёл отмену и
        /// останавливает наборы (`A316`). Читают контроллеры приборов, которых
        /// остановка застаёт в этот миг: сообщение «к сведению» окном здесь не
        /// поднимается — по тем же доводам, что у <see cref="SaveLayoutXml"/>
        /// (окно держит закрытие и завершение сеанса Windows, а ответить на него
        /// нечем). Поле экземпляра <c>mainFormClosing</c> контроллеру не видно,
        /// поэтому признак ещё и статический.
        /// </summary>
        public static bool ApplicationClosing { get; private set; }

        // (`AMBER178`) Документы, ответившие «Нет» при закрытии программы, — до
        // исхода закрытия (MainForm_FormClosing).
        readonly List<DocEnergySpectrum> closeDiscardedDocuments = new List<DocEnergySpectrum>();

        // Token: 0x040005E4 RID: 1508
        bool initialized;

        // Token: 0x040005E5 RID: 1509
        GlobalConfigInfo globalConfig;

        // Token: 0x040005E6 RID: 1510
        long lastTimerMilliseconds;
        long count2000;

        // Token: 0x040005E7 RID: 1511
        long count1000;

        // Token: 0x040005E8 RID: 1512
        long count500;

        // Token: 0x040005E9 RID: 1513
        long count200;

        // Token: 0x040005EA RID: 1514
        long countChart;

        // (П268) long, как и порог: в int счётчик переполнился бы через 24.8 сут набора
        //   и при периоде длиннее этого не дошёл бы до порога никогда.
        long countAutoSave;

        /// <summary>
        /// ⛔ (П268, 14.10.2026) Период автосохранения в миллисекундах — В <c>long</c>.
        /// Прежний порог <c>AutosavePeriod * 60 * 1000</c> считался в <c>int</c>: при
        /// периоде 35792…71582 мин произведение уходило в минус (35792 →
        /// −2147447296), счётчик такта (+100 мс) превышал его сразу, и документ с
        /// включённым автосохранением сохранялся на КАЖДОМ такте таймера всё время
        /// набора (замер П263 `autosave_overflow.cs`, проба `AutosaveEmptyTimeProbeP268`).
        /// Выше 71582 мин произведение заворачивалось снова в плюс, но не туда: 71583 мин
        /// давали сохранение каждые 12.8 с, 100000 мин — раз в 19.7 сут вместо 69.4.
        /// Период меньше минуты (0 или минус из правленого руками файла настроек —
        /// поле окна «Настройки» ниже 1 не пускает) считается одной минутой: порог 0
        /// давал то же сохранение на каждом такте. При 1…35791 мин значение прежнее
        /// до бита.
        /// </summary>
        internal static long AutosavePeriodMilliseconds(int minutes)
        {
            return Math.Max(1, minutes) * 60L * 1000L;
        }

        long countTemp;

        string userDirectory = Package.GetInstance().UserDirectory;

        string userDirectoryConfig = Package.GetInstance().Config;

        string userDirectoryLayout = Package.GetInstance().Layout;

        string OpenFileName;
    }
}
