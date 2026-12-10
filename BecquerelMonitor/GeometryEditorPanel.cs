using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Text;
using System.Windows.Forms;
using BecquerelMonitor.EfficiencyMaker;
using BecquerelMonitor.Properties;

namespace BecquerelMonitor
{
    /// <summary>
    /// Редактор геометрии — вкладка конструктора кривой эффективности.
    ///
    /// Был отдельной формой, писавшей файл `.in`. Стал контролом, потому что
    /// геометрия переехала в конфигурацию прибора: файла у неё нет, сохранять
    /// нечего и некуда, а правится она там же, где и кривая.
    ///
    /// Зачем свой, когда есть GMaster: формат LSRM умеет только цилиндрические
    /// кристаллы, а у половины наших детекторов кристалл прямоугольный, и
    /// приведение к цилиндру теряет объём (28 % у Обсидиана, 21.5 % у RC103).
    /// Здесь форма задаётся честно, а в файл вдобавок кладётся равнообъёмный
    /// цилиндр по правилу самого LSRM — чтобы файл открывался и их программой.
    ///
    /// Разметка собирается кодом, а не дизайнером: полей полсотни, и руками
    /// расставленный контрол однажды уже потерялся вовсе — не появился ни на
    /// экране, ни в дереве UI Automation.
    /// </summary>
    public sealed class GeometryEditorPanel : UserControl
    {
        readonly Dictionary<string, TextBox> fields =
            new Dictionary<string, TextBox>(StringComparer.Ordinal);

        readonly Dictionary<string, ComboBox> materials =
            new Dictionary<string, ComboBox>(StringComparer.Ordinal);

        readonly Dictionary<string, Label> compositions =
            new Dictionary<string, Label>(StringComparer.Ordinal);

        /// <summary>
        /// Какой вид веществ показывает список этой строки. Нужен, чтобы после
        /// правки библиотеки (E20) собрать списки заново — тем же набором, что
        /// и при разметке.
        /// </summary>
        readonly Dictionary<string, GeometryMaterialLibrary.MaterialKind> materialKinds =
            new Dictionary<string, GeometryMaterialLibrary.MaterialKind>(StringComparer.Ordinal);

        // Вещества из файла, которых нет в библиотеке. Пока пользователь не
        // выбрал замену из списка, в модель идёт ровно то, что пришло из файла:
        // подстановка первой строки библиотеки означала бы, что майлар молча
        // становится фторопластом — размеры целы, кривая чужая.
        readonly Dictionary<string, GeometryMaterial> foreignMaterials =
            new Dictionary<string, GeometryMaterial>(StringComparer.Ordinal);

        RadioButton cylinderRadio;
        RadioButton boxRadio;
        ComboBox facingCombo;
        Button fwhmSuggestButton;
        double fwhmSuggestionPercent;
        Label equivalentLabel;
        ComboBox sourceTypeCombo;
        Panel pointPanel, cylinderPanel, marinelliPanel, boxPanel;
        Panel sourceMaterialsPanel;

        /// <summary>
        /// Галка «измерение в защите» (`AMBER12`) и её пояснение. Стоят на
        /// вкладке пробы, под веществами: защита — свойство ОБСТАНОВКИ
        /// измерения, как и съёмка на грунте, а не слой детектора и не
        /// стенка сосуда.
        /// </summary>
        CheckBox shieldCheck;

        Panel shieldPanel;

        /// <summary>
        /// (`AMBER282`) Защита В РАСЧЁТЕ — поля сцены под галкой «в защите». Решение
        /// Amber 02.11.2026 вопросником, дословно: «При включении галки "в защите"
        /// добавлять новые поля сцены с материалом»; следом — «Т.е. защита из слоёв
        /// состоит». Полость (диаметр, высота, зазор до дна) и слои изнутри наружу:
        /// вещество, плотность, толщины стенки, дна и крышки. Без слоёв галка значит
        /// прежнее (`AMBER12`): домик в сцену не входит.
        /// </summary>
        Panel shieldScenePanel;

        Label shieldLayersTitle, shieldLayersHint, shieldHintLabel;
        Label[] shieldLayerHeaders;
        Button shieldAddButton;
        readonly List<ShieldLayerRow> shieldLayerRows = new List<ShieldLayerRow>();
        readonly ToolTip fieldTips = new ToolTip();

        protected override void Dispose(bool disposing)
        {
            if (disposing && !this.IsDisposed)
                this.fieldTips.Dispose();

            base.Dispose(disposing);
        }

        /// <summary>
        /// (`AMBER282`) Показана ли панель защиты в расчёте ПО НАШЕМУ РЕШЕНИЮ — тем же
        /// доводом, что <see cref="RowControls.Shown"/>: `Visible` у невыбранной вкладки
        /// ложь у всех.
        /// </summary>
        bool shieldSceneShown;

        /// <summary>(`AMBER282`) Подписи полей, у которых нет строки `Row` (слои защиты), — для текста отказа.</summary>
        readonly Dictionary<string, string> fieldCaptions = new Dictionary<string, string>(StringComparer.Ordinal);

        /// <summary>
        /// (`AMBER282`) Форма колодца маринелли в плане: круглый (как было) или
        /// трапеция (задача Amber 02.11.2026, дословно: «колодец не круглый, а
        /// трапецевидной формы»). Строка-список в столбике полей маринелли.
        /// </summary>
        ComboBox holeShapeCombo;

        /// <summary>(`AMBER282`) «Под колодцем пробы нет (колодец насквозь)».</summary>
        CheckBox holeThroughCheck;

        sealed class CheckRowControls
        {
            public CheckBox Check;
            public bool Shown = true;
        }

        readonly Dictionary<string, CheckRowControls> checkRows =
            new Dictionary<string, CheckRowControls>(StringComparer.Ordinal);

        CheckBox CheckRow(Control parent, ref int y, string key, string caption, string hint)
        {
            CheckBox check = new CheckBox { AutoSize = true, Location = new Point(14, y + 2), Text = caption };
            parent.Controls.Add(check);
            if (!string.IsNullOrEmpty(hint))
            {
                this.fieldTips.SetToolTip(check, AppUi.WrapTip(hint));
            }

            this.checkRows[key] = new CheckRowControls { Check = check };
            this.rowOrder.Add(new KeyValuePair<Control, string>(parent, key));
            y += 28;
            return check;
        }

        /// <summary>Сквозной колодец включён и применим (маринелли без полевой сцены).</summary>
        bool HoleThroughOn
        {
            get
            {
                CheckRowControls row;
                return this.holeThroughCheck != null && this.holeThroughCheck.Checked
                       && this.checkRows.TryGetValue("MarinelliHoleThrough", out row) && row.Shown
                       && this.SelectedSourceType == GeometrySourceType.Marinelli
                       && this.SelectedScene == GeometrySceneKind.None;
            }
        }

        /// <summary>
        /// Поля глубины и торца колодца при сквозном колодце: глубина следует за высотой
        /// пробы, торец — ноль, оба недоступны. Числа ставятся под `loading` — это не правка.
        /// </summary>
        void ApplyHoleThrough()
        {
            TextBox depth, end, height;
            if (!this.fields.TryGetValue("MarinelliHoleHeight", out depth)
                || !this.fields.TryGetValue("MarinelliHoleEndWallThickness", out end)
                || !this.fields.TryGetValue("MarinelliSourceHeight", out height))
            {
                return;
            }

            bool on = this.HoleThroughOn;
            depth.Enabled = !on;
            end.Enabled = !on;
            if (!on)
            {
                return;
            }

            bool wasLoading = this.loading;
            this.loading = true;
            try
            {
                if (depth.Text != height.Text)
                {
                    depth.Text = height.Text;
                }

                if (end.Text != "0")
                {
                    end.Text = "0";
                }
            }
            finally
            {
                this.loading = wasLoading;
            }
        }

        void HoleThroughChanged(object sender, EventArgs e)
        {
            if (this.loading)
            {
                return;
            }

            this.ApplyHoleThrough();
            this.ValueChanged(sender, e);
        }
        Panel cylinderSizePanel, boxSizePanel;

        // (`AMBER1`) Столбик размеров обвязки и стоящая под ним стопка веществ.
        // Держатся полями, потому что строка «зазор сбоку» СНИМАЕТСЯ у
        // цилиндра, столбик после этого пересобирается, и вещества обязаны
        // поехать за ним: они стоят по абсолютной координате, а не стыковкой.
        Panel wrappingPanel, materialsPanel;
        ComboBox presetCombo;

        /// <summary>
        /// Кнопки своих шаблонов детектора (`AMBER24`, задача Amber 13.09.2026):
        /// «Сохранить» переписывает выбранный СВОЙ шаблон текущими полями,
        /// «Клонировать» заводит новый свой из текущих полей (и от вшитого
        /// тоже — так свой и рождается), «Удалить» снимает свой выбранный.
        /// На вшитом и на подсказке первая и третья неактивны: вшитый список
        /// не меняется (слово Amber).
        /// </summary>
        Button templateSaveButton, templateCloneButton, templateDeleteButton;

        /// <summary>
        /// Свои шаблоны образца (`AMBER230`, задача Amber 16.10.2026) — тот же
        /// список с тремя кнопками, что у детектора, но на вкладке источника и
        /// без вшитых строк (решение Amber «Только свои»): подсказка и свои.
        /// </summary>
        ComboBox sampleCombo;

        Button sampleSaveButton, sampleCloneButton, sampleDeleteButton;

        /// <summary>
        /// Точки подмены диалогов шаблонов — для ПРОБ. Общие у шаблонов
        /// детектора и образца: отвечает за человека одна и та же проба. Имя
        /// нового шаблона: на входе предложенное, на выходе набранное; пустое — отказ.
        /// Подтверждение удаления: на входе имя, true — удалять. Пусто —
        /// штатные окна; без окон и без подмены — исключение, как у
        /// <see cref="AppUi.AskYesNo"/>: отвечать за человека некому.
        /// </summary>
        public Func<string, string> TemplateNamePrompt;
        public Func<string, bool> TemplateDeleteConfirm;

        Label sceneLabel;

        /// <summary>
        /// Строки списка «Тип источника» по порядку: форма плюс вид съёмки
        /// (E27). Строки после четырёх форм — съёмки в поле; форма у них
        /// штатная, и весь расчёт идёт прежним кодом, а вид говорит, каким
        /// правилом считаются размеры. Таблица одна на список, чтение и
        /// запись — чтобы порядок строк нельзя было развести по трём местам.
        ///
        /// Седьмая строка — ИЗОТРОПНОЕ ПОЛЕ (`AMBER13` (б), решение Amber
        /// 12.09.2026 «Оставь только ISO»; решение 11.09.2026 `AMBER18` (1):
        /// вид облучения живёт «В геометрии кривой», то есть здесь). Форма у
        /// него точечная — единственная без сосуда и пробы; из полей точки
        /// остаётся один радиус сферы поля, а расстояние до детектора
        /// снимается. Виды `AP`/`PA`/`ROT` НЕ заводятся тем же решением.
        /// </summary>
        static readonly KeyValuePair<GeometrySourceType, GeometrySceneKind>[] SourceKinds =
        {
            new KeyValuePair<GeometrySourceType, GeometrySceneKind>(
                GeometrySourceType.Point, GeometrySceneKind.None),
            new KeyValuePair<GeometrySourceType, GeometrySceneKind>(
                GeometrySourceType.Cylinder, GeometrySceneKind.None),
            new KeyValuePair<GeometrySourceType, GeometrySceneKind>(
                GeometrySourceType.Marinelli, GeometrySceneKind.None),
            new KeyValuePair<GeometrySourceType, GeometrySceneKind>(
                GeometrySourceType.Box, GeometrySceneKind.None),
            new KeyValuePair<GeometrySourceType, GeometrySceneKind>(
                GeometrySourceType.Cylinder, GeometrySceneKind.Ground),
            new KeyValuePair<GeometrySourceType, GeometrySceneKind>(
                GeometrySourceType.Marinelli, GeometrySceneKind.Borehole),
            new KeyValuePair<GeometrySourceType, GeometrySceneKind>(
                GeometrySourceType.Point, GeometrySceneKind.Iso),
            new KeyValuePair<GeometrySourceType, GeometrySceneKind>(
                GeometrySourceType.Mesh, GeometrySceneKind.None),
        };

        static int IndexOfSource(GeometryModel g)
        {
            for (int i = 0; i < SourceKinds.Length; i++)
            {
                if (SourceKinds[i].Key == g.SourceType && SourceKinds[i].Value == g.Scene)
                {
                    return i;
                }
            }

            // Вид съёмки, не сошедшийся с формой (файл правили руками): форма
            // главнее — она и есть то, чем будет считаться сцена.
            for (int i = 0; i < SourceKinds.Length; i++)
            {
                if (SourceKinds[i].Key == g.SourceType && SourceKinds[i].Value == GeometrySceneKind.None)
                {
                    return i;
                }
            }

            return 0;
        }

        /// <summary>
        /// Верхняя энергия расчёта, кэВ — по ней размечаются готовые сцены
        /// (E27). Умолчание совпадает с заводским полем «до» конструктора
        /// кривой; настоящее значение подаёт форма, как и подсказку разрешения.
        /// </summary>
        double sceneEnergyKev = 3000.0;

        GeometrySketch detectorSketch, sourceSketch, shieldSketch;

        /// <summary>
        /// (`AMBER278`) Импорт GDML: область 1 — только сводка, область 2 —
        /// разрез и вид с торца. Поля детектора прячутся, пока показан импорт.
        /// </summary>
        Panel detectorColumn;
        Panel gdmlSummaryPanel;
        RichTextBox gdmlSummary;
        Splitter gdmlSplitter;

        /// <summary>Какую долю вкладки занимает сводка; человек двигает раздел, и доля живёт при смене размера окна.</summary>
        double gdmlSummaryShare = 0.36;
        GdmlSketch gdmlSketch;
        GdmlGeometry gdml;
        TabPage detectorTab;

        // (`AMBER322`) Импорт GDML раскладывается в поля; вкладки, взятые из файла, с экрана уходят (решения Amber
        // 11.11.2026: «Исчезает», «Геометрия их GDML читается в режиме Read-only. Можно править только то, чего там нет»),
        // а файл показан на своей подвкладке «Файл GDML»: сопоставление, сверка «в файле → в полях» и чертёж.
        TabPage sourceTab, gdmlTab;
        GdmlMappingPanel gdmlMapping;
        Label gdmlStrip;
        GdmlFieldMap gdmlMap, gdmlGuessed;
        GdmlChoice gdmlChoice;
        GdmlParts gdmlParts;
        bool gdmlUnusedExpanded;
        readonly List<string> gdmlNotes = new List<string>();

        TabControl tabs;

        /// <summary>(`AMBER282`) Вкладка, на которую переключить после отказа: там поле, о котором отказ.</summary>
        TabPage shieldPage;

        TabPage problemPage;

        GeometryModel model;

        /// <summary>
        /// Геометрия как её оставили. Панель правит СВОЮ копию: пока не нажали
        /// «Сохранить», чужая конфигурация остаётся нетронутой.
        /// </summary>
        public GeometryModel Model
        {
            get { return this.model; }
        }

        /// <summary>Правили ли что-нибудь с последней загрузки.</summary>
        public bool Dirty { get; private set; }

        /// <summary>Сообщить наружу, что править начали, — для кнопки «Сохранить».</summary>
        public event EventHandler Changed;

        /// <summary>
        /// (`AMBER278`, замечание критика `crit3`) Вход в режим GDML и выход из
        /// него. Форма по этому событию гасит «Расчёт» на время импорта и
        /// возвращает кнопку в то состояние, каким оно было ДО импорта: сама
        /// панель о кнопке формы не знает.
        /// </summary>
        public event EventHandler GdmlModeChanged;

        /// <summary>(`AMBER292`) Чертёж GDML не построен, причина — аргумент. Журнал у формы.</summary>
        public event Action<string> GdmlDrawingFailed;

        /// <summary>Показан ли сейчас файл GDML (подвкладка «Файл GDML»).</summary>
        public bool GdmlMode
        {
            get { return this.gdml != null; }
        }

        public GeometryEditorPanel()
        {
            this.model = Blank();
            this.BuildLayout();
            // Через SetModel, а не напрямую: заготовка заезжает в поля тем же
            // путём, что и чужая геометрия, и так же не считается правкой.
            // Прямой вызов LoadFromModel объявлял панель изменённой сразу при
            // создании — до того, как пользователь её увидел.
            this.SetModel(null);
        }

        /// <summary>
        /// Показать другую геометрию. Пустая означает «геометрии нет» —
        /// подставляется заготовка, а не нули: от нулевой толщины отражателя
        /// расчёт молча меняет смысл.
        /// </summary>
        public void SetModel(GeometryModel source)
        {
            // (`AMBER278`) Новая геометрия — поля детектора снова главные:
            // показанный импорт GDML снимается.
            this.ClearGdml();

            // Загрузка проходит через те же обработчики, что и правка руками, и
            // хвост LoadFromModel перерисовывает чертёж уже со снятым флагом
            // loading. Без своей заглушки открытие конфигурации объявляло бы её
            // изменённой, ничего не изменив.
            this.suppressChanged = true;
            try
            {
                // (`f8diag`) Запомненные размеры сосуда — про ПРЕЖНЮЮ геометрию.
                this.vesselBeforeScene.Clear();
                this.sceneWritten.Clear();
                this.shownScene = GeometrySceneKind.None;
                this.model = source == null ? Blank() : source.Clone();
                this.LoadFromModel();

                // (`AMBER321`) Происхождение числа FWHM. Новая геометрия (заготовка) — пресет
                // вещества её кристалла: «на нулевом этапе (нет ничего) нужно знать разрешение».
                // Открытая — по записанному признаку, а без него (старый конфиг, `.in`) — по
                // числу: ненулевое задано и не перетирается; ноль — не задано.
                this.fwhmCrystalName = this.CurrentCrystalName();
                if (source == null)
                {
                    this.ApplyCrystalPreset();
                    this.model.FwhmAt662Percent = this.Get("FwhmAt662Percent");
                    this.model.FwhmOrigin = this.fwhmSource;
                }
                else
                {
                    this.fwhmSource = OriginOnOpen(this.model);
                }
                // Список шаблонов помнит выбранный (`AMBER24`), но помнит его
                // про ТУ геометрию, из которой его выбрали: чужая геометрия
                // приезжает без имени шаблона, и оставленное имя лгало бы.
                this.SelectPresetRow(0);
                this.SelectSampleRow(0);
            }
            finally
            {
                this.suppressChanged = false;
            }

            this.Dirty = false;
        }

        /// <summary>Файл GDML, показанный на подвкладке; null — импорта нет.</summary>
        public GdmlGeometry Gdml
        {
            get { return this.gdml; }
        }

        /// <summary>Раскладка показанного файла в поля и выбор деталей, по которому она построена.</summary>
        public GdmlFieldMap GdmlMap
        {
            get { return this.gdmlMap; }
        }

        public GdmlChoice GdmlChoice
        {
            get { return this.gdmlChoice; }
        }

        /// <summary>Узнанное программой — с ним сравнивается выбор человека.</summary>
        public GdmlChoice GdmlGuess
        {
            get { return this.gdmlGuessed == null ? null : GdmlChoice.Guess(this.gdmlGuessed); }
        }

        /// <summary>Части, взятые из файла в поля: их вкладок на экране нет. None — файл только смотрится.</summary>
        public GdmlParts GdmlTaken
        {
            get { return this.gdmlParts; }
        }

        /// <summary>Выбор в списках «Сопоставления», ещё не применённый к полям.</summary>
        public GdmlChoice GdmlPendingChoice
        {
            get { return this.gdmlMapping == null ? null : this.gdmlMapping.Choice; }
        }

        /// <summary>Нажата «Пересчитать» блока «Сопоставление»: пересчёт ведёт форма (у неё кривая и журнал).</summary>
        public event EventHandler GdmlRemapRequested;

        /// <summary>Строка-итог над вкладками: что взято из файла.</summary>
        public string GdmlStripText
        {
            get { return this.gdmlStrip == null ? "" : this.gdmlStrip.Text; }
        }

        /// <summary>Прежний вход (`AMBER278`): показать файл как он узнан программой, поля не трогая.</summary>
        public void ShowGdml(GdmlGeometry value)
        {
            if (value == null)
            {
                this.ClearGdml();
                return;
            }

            GdmlOverview overview = GdmlOverview.Of(value);
            GdmlFieldMap guessed = GdmlFieldMap.Build(value, overview);
            this.ShowGdmlFile(value, overview, guessed, guessed, GdmlChoice.Guess(guessed), false, false, null);
        }

        /// <summary>
        /// (`AMBER322`) Показать файл GDML и его раскладку. <paramref name="taken"/> — части из файла действуют в
        /// полях (их вкладки уходят); <paramref name="apply"/> — положить их в поля сейчас (импорт и «Пересчитать»;
        /// при открытии сохранённой кривой поля уже те, что сохранены). Отказ раскладки (кристалл не узнан) —
        /// <paramref name="taken"/> ложь: поля прежние, файл только смотрится (решение Amber «Поля прежние, файл — просмотр»).
        /// </summary>
        public void ShowGdmlFile(GdmlGeometry value, GdmlOverview overview, GdmlFieldMap guessed, GdmlFieldMap map, GdmlChoice choice,
                                 bool taken, bool apply, IList<string> notes)
        {
            this.RestoreTabs();
            this.gdml = value;
            this.gdmlGuessed = guessed;
            this.gdmlMap = map;
            this.gdmlChoice = choice.Clone();
            this.gdmlParts = taken && (map.Found & GdmlParts.Detector) != 0 ? choice.Parts & map.Found : GdmlParts.None;
            this.gdmlNotes.Clear();
            if (notes != null)
            {
                this.gdmlNotes.AddRange(notes);
            }

            GdmlParts parts = this.gdmlParts;
            if ((parts & GdmlParts.Shield) != 0 && (parts & GdmlParts.Sample) == 0)
            {
                this.gdmlNotes.Add(GdmlText.T("GdmlShieldNoSample", "The source is set by hand: the scene stands on the shield floor."));
            }

            if (!apply && parts != GdmlParts.None && this.model.TransportScene == null)
                this.model.TransportScene = map.Transport(parts);
            if (parts != GdmlParts.None)
            {
                var transport = map.Transport(parts);
                string issue = transport.Problem();
                this.gdmlNotes.Add(GdmlText.T("GdmlTransportActive", "Simulation uses the original GDML volumes and materials."));
                if (issue != null) this.gdmlNotes.Add(issue);
                else this.gdmlNotes.AddRange(transport.Geometry.Warnings);
            }
            if (apply && parts != GdmlParts.None)
            {
                this.ApplyTemplatePart(g => map.Apply(g, parts));

                // (`AMBER321`) Импорт меняет вещество кристалла: число из пресета, шаблона или не заданное заменяется
                // пресетом нового вещества (нет пресета — ноль); число человека и калибровки остаётся. Раскладка идёт
                // через `LoadFromModel`, а не через правку поля, поэтому смену вещества надо назвать здесь.
                this.CrystalMaybeChanged();
            }

            this.ShowDetectorExtras((parts & GdmlParts.Detector) != 0);
            this.gdmlFitNote = null;
            if ((parts & GdmlParts.Shield) != 0 && (parts & GdmlParts.Sample) == 0 && this.Validate(this.BuildModel()) != null)
            {
                this.gdmlFitNote = GdmlText.T("GdmlShieldFit",
                    "The source set by hand does not fit into the shield taken from the file. Change it on the Source tab.");
                this.gdmlNotes.Add(this.gdmlFitNote);
            }

            if (this.tabs != null)
            {
                foreach (KeyValuePair<GdmlParts, TabPage> page in new[]
                {
                    new KeyValuePair<GdmlParts, TabPage>(GdmlParts.Detector, this.detectorTab),
                    new KeyValuePair<GdmlParts, TabPage>(GdmlParts.Sample, this.sourceTab),
                    new KeyValuePair<GdmlParts, TabPage>(GdmlParts.Shield, this.shieldPage),
                })
                {
                    if ((parts & page.Key) != 0 && this.tabs.TabPages.Contains(page.Value))
                    {
                        this.tabs.TabPages.Remove(page.Value);
                    }
                }

                if (!this.tabs.TabPages.Contains(this.gdmlTab))
                {
                    this.tabs.TabPages.Add(this.gdmlTab);
                }
            }

            this.gdmlMapping.SetFile(value, overview, guessed);
            this.gdmlMapping.Show(this.gdmlChoice, true);
            if (this.gdmlMapping.ByHand(this.gdmlChoice))
            {
                this.gdmlNotes.Insert(0, GdmlText.T("GdmlStripByHand", "Mapping changed by hand."));
            }

            this.FillGdmlSummary();
            this.gdmlSketch.SetGeometry(value, overview);
            this.PaleGdmlUnused();
            this.gdmlStrip.Text = string.Format(CultureInfo.InvariantCulture, GdmlText.T("GdmlStripFrom", "{0}: {1}"),
                System.IO.Path.GetFileName(value.FileName ?? ""), GdmlOverview.TakenText(map, parts))
                + (this.gdmlMapping.ByHand(this.gdmlChoice) && parts != GdmlParts.None ? " " + GdmlText.T("GdmlStripByHand", "Mapping changed by hand.") : "");
            this.gdmlStrip.Visible = true;
            if (this.tabs != null)
            {
                this.tabs.SelectedTab = this.gdmlTab;
            }

            this.RaiseGdmlModeChanged();
        }

        /// <summary>Детали, не вошедшие в поля, на чертеже бледнее (решение Amber «Файл GDML» + бледнить»).</summary>
        void PaleGdmlUnused()
        {
            if (this.gdmlParts == GdmlParts.None || this.gdmlMap == null)
            {
                this.gdmlSketch.SetPale(null);
                this.MarkGdmlSketch();
                return;
            }

            HashSet<GdmlVolumeInstance> unused = new HashSet<GdmlVolumeInstance>(this.gdmlMap.Unused(this.gdmlParts));
            this.gdmlSketch.SetPale(unused.Contains);
            this.MarkGdmlSketch();
        }

        /// <summary>
        /// (`AMBER301`) Чертежу — что взято в расчёт: выноски по ролям «Сопоставления», стрелка «к пробе» по списку
        /// «Сторона к пробе», плашка отказа. Зовётся после бледности и при смене стороны.
        /// </summary>
        void MarkGdmlSketch()
        {
            if (this.gdmlSketch == null)
            {
                return;
            }

            bool side = this.facingCombo != null && this.facingCombo.Enabled && this.facingCombo.SelectedIndex == 1;
            this.gdmlSketch.SetMarks(this.gdmlSketch.Geometry == null ? null
                : GdmlSketchMarks.From(this.gdmlSketch.Geometry, this.gdmlMap, this.gdmlParts, side));
        }

        /// <summary>Отказ пересчёта: списки возвращаются к применённому выбору, под ними — причина.</summary>
        public void RefuseGdmlRemap(string reason)
        {
            if (this.gdmlMapping != null && this.gdmlChoice != null)
            {
                this.gdmlMapping.Show(this.gdmlChoice, true);
                this.gdmlMapping.SetNotice(reason);
                this.PaleGdmlUnused();
            }
        }

        string gdmlFitNote;

        /// <summary>Проба, заданная вручную, не входит в защиту из файла: что сделать. null — входит.</summary>
        public string GdmlFitNote
        {
            get { return this.gdmlFitNote; }
        }

        // (решение Amber 11.11.2026, дословно: «На «Файл GDML», в блоке «Сопоставление» (Рекомендую)») Поля детектора,
        // которых в файле нет и которые жили на ушедшей вкладке «Детектор»: «FWHM на 662 кэВ» с кнопкой «Из калибровки
        // прибора» и, у бруска, «сторона к пробе». Здесь — их двойники: число и выбор пишутся в те же поля редактора тем
        // же путём, что правка руками (признак «число человека», `AMBER321`), и читаются из них обратно.
        TextBox gdmlFwhmBox;
        Button gdmlFwhmButton;
        ComboBox gdmlFacingCombo;
        Label gdmlFacingLabel;
        bool gdmlExtrasSync;

        void BuildDetectorExtras()
        {
            Panel host = this.gdmlMapping.DetectorExtras;
            host.Controls.Add(new Label { AutoSize = true, Location = new Point(0, 2), Text = Resources.GeometryEditorFwhm662 });
            this.gdmlFwhmBox = new TextBox { Location = new Point(0, 20), Size = new Size(70, 20), TextAlign = HorizontalAlignment.Right };
            host.Controls.Add(this.gdmlFwhmBox);
            host.Controls.Add(new Label { AutoSize = true, ForeColor = Color.DimGray, Location = new Point(74, 23), Text = Resources.GeometryEditorUnitPercent });
            this.gdmlFwhmButton = new Button
            {
                Location = new Point(96, 19), Size = new Size(150, 23), Text = Resources.GeometryEditorFwhmFromDevice,
                UseVisualStyleBackColor = true, Visible = false,
            };
            host.Controls.Add(this.gdmlFwhmButton);
            this.gdmlFacingLabel = new Label { AutoSize = true, Location = new Point(0, 48), Text = GdmlText.T("GdmlMapFacing", "Side facing the sample") };
            host.Controls.Add(this.gdmlFacingLabel);
            this.gdmlFacingCombo = new ComboBox
            {
                DropDownStyle = ComboBoxStyle.DropDownList, Location = new Point(0, 66), Width = 100,
                Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
            };
            this.gdmlFacingCombo.Items.Add(Resources.GeometryEditorFacingFront);
            this.gdmlFacingCombo.Items.Add(Resources.GeometryEditorFacingSide);
            host.Controls.Add(this.gdmlFacingCombo);

            TextBox field = this.fields["FwhmAt662Percent"];
            this.gdmlFwhmBox.TextChanged += (s, e) =>
            {
                if (!this.gdmlExtrasSync && field.Text != this.gdmlFwhmBox.Text)
                {
                    field.Text = this.gdmlFwhmBox.Text;      // как правка руками: число человека
                }
            };
            field.TextChanged += (s, e) => this.SyncDetectorExtras();
            this.gdmlFwhmButton.Click += (s, e) =>
            {
                if (this.fwhmSuggestionPercent > 0.0)
                {
                    this.ApplyFwhmFromCalibration(this.fwhmSuggestionPercent);
                }
            };
            this.gdmlFacingCombo.SelectedIndexChanged += (s, e) =>
            {
                if (!this.gdmlExtrasSync && this.facingCombo.SelectedIndex != this.gdmlFacingCombo.SelectedIndex)
                {
                    this.facingCombo.SelectedIndex = this.gdmlFacingCombo.SelectedIndex;
                }
            };
            this.facingCombo.SelectedIndexChanged += (s, e) =>
            {
                this.SyncDetectorExtras();
                this.MarkGdmlSketch();
            };
        }

        /// <summary>Подсказка калибровки пришла от формы: кнопка двойника показывается вместе с кнопкой поля.</summary>
        void SyncDetectorExtrasLater()
        {
            if (this.gdmlFwhmButton != null)
            {
                this.gdmlFwhmButton.Visible = this.fwhmSuggestionPercent > 0.0;
            }
        }

        void SyncDetectorExtras()
        {
            if (this.gdmlFwhmBox == null)
            {
                return;
            }

            this.gdmlExtrasSync = true;
            try
            {
                this.gdmlFwhmBox.Text = this.fields["FwhmAt662Percent"].Text;
                this.gdmlFwhmButton.Visible = this.fwhmSuggestionPercent > 0.0;
                if (this.gdmlFacingCombo.SelectedIndex != this.facingCombo.SelectedIndex)
                {
                    this.gdmlFacingCombo.SelectedIndex = this.facingCombo.SelectedIndex;
                }
            }
            finally
            {
                this.gdmlExtrasSync = false;
            }
        }

        void ShowDetectorExtras(bool on)
        {
            if (this.gdmlMapping == null)
            {
                return;
            }

            bool box = on && this.facingCombo.Enabled;
            this.gdmlFacingCombo.Visible = box;
            this.gdmlFacingLabel.Visible = box;
            this.SyncDetectorExtras();
            this.gdmlMapping.SetExtrasHeight(on ? (box ? 94 : 48) : 0);
        }

        void RestoreTabs()
        {
            if (this.tabs == null)
            {
                return;
            }

            TabPage selected = this.tabs.SelectedTab;
            TabPage[] order = { this.detectorTab, this.sourceTab, this.shieldPage };
            bool missing = false;
            foreach (TabPage page in order)
            {
                missing |= !this.tabs.TabPages.Contains(page);
            }

            if (!missing)
            {
                return;
            }

            bool file = this.tabs.TabPages.Contains(this.gdmlTab);
            this.tabs.TabPages.Clear();
            this.tabs.TabPages.AddRange(order);
            if (file)
            {
                this.tabs.TabPages.Add(this.gdmlTab);
            }

            if (selected != null && this.tabs.TabPages.Contains(selected))
            {
                this.tabs.SelectedTab = selected;
            }
        }

        /// <summary>Снять показ файла GDML: все вкладки редактора снова на месте, поля остаются как есть.</summary>
        public void ClearGdml()
        {
            if (this.gdml == null)
            {
                return;
            }

            this.gdml = null;
            this.gdmlMap = null;
            this.gdmlGuessed = null;
            this.gdmlChoice = null;
            this.gdmlParts = GdmlParts.None;
            this.gdmlNotes.Clear();
            this.RestoreTabs();
            if (this.tabs != null && this.tabs.TabPages.Contains(this.gdmlTab))
            {
                this.tabs.TabPages.Remove(this.gdmlTab);
            }

            this.gdmlSketch.SetGeometry(null);
            this.gdmlSketch.SetPale(null);
            this.gdmlSummary.Text = "";
            this.gdmlStrip.Visible = false;
            this.gdmlStrip.Text = "";
            this.RaiseGdmlModeChanged();
        }

        void RaiseGdmlModeChanged()
        {
            EventHandler handler = this.GdmlModeChanged;
            if (handler != null)
            {
                handler(this, EventArgs.Empty);
            }
        }

        /// <summary>
        /// Сводка RTF: сверка, упрощения, «не используется в геометрии» (свёрнуто), ниже подробности файла.
        /// Запасной путь — простой текст читателя: импорт не должен падать из-за оформления.
        /// </summary>
        void FillGdmlSummary()
        {
            try
            {
                GdmlOverview o = GdmlOverview.Of(this.gdml);
                o.Layout = this.gdmlMap;
                o.LayoutParts = this.gdmlParts;
                o.UnusedExpanded = this.gdmlUnusedExpanded;
                o.LayoutNotes.AddRange(this.gdmlNotes);
                this.gdmlSummary.Rtf = o.SummaryRtf(this.gdmlSummary.Font.Name, this.gdmlSummary.Font.SizeInPoints);
            }
            catch (Exception)
            {
                this.gdmlSummary.Clear();
                this.gdmlSummary.Text = this.gdml.Describe();
            }

            this.gdmlSummary.SelectionStart = 0;
            this.gdmlSummary.SelectionLength = 0;
        }

        /// <summary>Текст сводки, как он показан (читает проба).</summary>
        public string GdmlSummaryText
        {
            get { return this.gdmlSummary == null ? "" : this.gdmlSummary.Text; }
        }

        /// <summary>Развернуть или свернуть список «не используется в геометрии».</summary>
        public void ToggleGdmlUnused()
        {
            if (this.gdml == null)
            {
                return;
            }

            this.gdmlUnusedExpanded = !this.gdmlUnusedExpanded;
            this.FillGdmlSummary();
            int at = this.gdmlSummary.Text.IndexOf(this.gdmlUnusedExpanded ? '▾' : '▸');
            if (at >= 0)
            {
                this.gdmlSummary.SelectionStart = at;
                this.gdmlSummary.ScrollToCaret();
            }
        }

        /// <summary>Доля сводки по ширине вкладки; человек двигает раздел.</summary>
        void FitGdmlSummary(TabPage tab)
        {
            if (this.gdmlSummaryPanel != null && tab.ClientSize.Width > 0)
            {
                int width = (int)(tab.ClientSize.Width * this.gdmlSummaryShare);
                this.gdmlSummaryPanel.Width = Math.Max(240, Math.Min(tab.ClientSize.Width - 320, width));
            }
        }

        bool suppressChanged;

        /// <summary>
        /// Подсказка разрешения из ПШПВ-калибровки привязанного прибора, % на
        /// 662 кэВ (E14). Ноль — подсказки нет, кнопка прячется. Считает её
        /// ФОРМА: панель редактирует геометрию и про прибор не знает, а тянуть
        /// сюда конфигурацию ради одного числа значило бы связать редактор со
        /// всем деревом конфигов.
        /// </summary>
        public void SetFwhmSuggestion(double percent)
        {
            this.fwhmSuggestionPercent = percent > 0.0 ? percent : 0.0;
            this.SyncDetectorExtrasLater();
            if (this.fwhmSuggestButton != null)
            {
                this.fwhmSuggestButton.Visible = this.fwhmSuggestionPercent > 0.0;
            }
        }

        /// <summary>
        /// ⛔ (`AMBER321`, 11.11.2026) Откуда в поле «FWHM на 662 кэВ» взялось число
        /// (<see cref="GeometryFwhmOrigin"/>). Нужно пресету по веществу кристалла
        /// (<see cref="CrystalResolutionPresets"/>): он подставляет число новой геометрии и при смене
        /// вещества — ТОЛЬКО пока число не задано человеком или калибровкой прибора (постановка Amber
        /// 07.11.2026, решение вопросником «Таблица в коде + корпус»).
        ///
        /// Признак едет с геометрией в конфигурацию (<see cref="GeometryModel.FwhmOrigin"/>, решение
        /// Amber 11.11.2026 «Писать признак в конфиг»). Геометрия без признака (старый конфиг, файл
        /// `.in`) судится по числу: ненулевое — <see cref="GeometryFwhmOrigin.Loaded"/>, задано и
        /// пресетом не перетирается; ноль — <see cref="GeometryFwhmOrigin.Unset"/>.
        /// </summary>
        GeometryFwhmOrigin fwhmSource = GeometryFwhmOrigin.Unset;

        /// <summary>Вещество кристалла, к которому относится нынешнее решение о пресете.</summary>
        string fwhmCrystalName = "";

        /// <summary>Поле FWHM пишет программа, а не человек: правка не объявляется ручной.</summary>
        bool settingFwhm;

        /// <summary>(`AMBER321`) Откуда число в поле FWHM на 662 кэВ.</summary>
        public GeometryFwhmOrigin FwhmOrigin
        {
            get { return this.fwhmSource; }
        }

        /// <summary>
        /// (`AMBER321`) Число поля «FWHM на 662 кэВ», %, как оно читается сейчас; NaN — поле
        /// не читается числом.
        /// </summary>
        public double FwhmFieldPercent
        {
            get
            {
                double value;
                return this.TryGet("FwhmAt662Percent", out value) ? value : double.NaN;
            }
        }

        /// <summary>
        /// (`AMBER321`) Поставить в поле число FWHM-калибровки прибора — общий ход кнопки «Из
        /// калибровки прибора» и ответа «Да» на вопрос при открытии конструктора. Поле меняется
        /// текстом, как правка руками: поднимается <see cref="Changed"/>, «Сохранить» оживает, а
        /// отпечаток геометрии у кривой после сохранения расходится — кривая помечается к
        /// пересчёту тем же признаком, что любая правка геометрии (`AMBER185`).
        /// </summary>
        public void ApplyFwhmFromCalibration(double percent)
        {
            if (!(percent > 0.0))
            {
                return;
            }

            this.SetFwhmText(CrystalResolutionPresets.FieldText(percent), GeometryFwhmOrigin.Calibration);
        }

        /// <summary>Записать поле FWHM программой и запомнить, откуда число.</summary>
        void SetFwhmText(string text, GeometryFwhmOrigin source)
        {
            TextBox box;
            if (this.fields.TryGetValue("FwhmAt662Percent", out box))
            {
                this.settingFwhm = true;
                try
                {
                    box.Text = text;
                }
                finally
                {
                    this.settingFwhm = false;
                }
            }

            this.fwhmSource = source;
        }

        /// <summary>
        /// (`AMBER321`) Человек правит поле FWHM: с этого момента число его, и пресет его не
        /// трогает. Загрузка модели и запись программой (<see cref="SetFwhmText"/>) правкой не
        /// считаются.
        /// </summary>
        void FwhmTextChanged(object sender, EventArgs e)
        {
            if (this.loading || this.settingFwhm)
            {
                return;
            }

            this.fwhmSource = GeometryFwhmOrigin.User;
        }

        /// <summary>
        /// (`AMBER321`) Вещество кристалла сменилось — пресет его числа, если поле не задано
        /// человеком, калибровкой или открытой геометрией. Пресета для нового вещества нет —
        /// поле обнуляется: число пресета или шаблона относится к ПРЕЖНЕМУ кристаллу, и оставить
        /// его значило бы молча приписать BGO разрешение NaI. Выбор того же вещества (список
        /// перезаполнен редактором веществ) — не смена.
        /// </summary>
        void CrystalMaybeChanged()
        {
            string name = this.CurrentCrystalName();
            if (string.Equals(name, this.fwhmCrystalName, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            this.fwhmCrystalName = name;
            if (this.FwhmReplaceable)
            {
                this.ApplyCrystalPreset();
            }
        }

        /// <summary>
        /// (`AMBER321`) Происхождение числа открытой геометрии: записанный признак, а без него —
        /// по числу (ненулевое — «из файла», задано; ноль — «нет»). Признак, противоречащий числу
        /// (ноль при «пресете», «шаблоне», «человеке» или «калибровке»), — тоже «нет»: судит число.
        /// </summary>
        internal static GeometryFwhmOrigin OriginOnOpen(GeometryModel g)
        {
            if (g == null || !(g.FwhmAt662Percent > 0.0))
            {
                return GeometryFwhmOrigin.Unset;
            }

            return g.FwhmOrigin == GeometryFwhmOrigin.Unknown || g.FwhmOrigin == GeometryFwhmOrigin.Unset
                ? GeometryFwhmOrigin.Loaded
                : g.FwhmOrigin;
        }

        /// <summary>Пресет может заменить число поля: его не задавали человек, калибровка или файл.</summary>
        bool FwhmReplaceable
        {
            get
            {
                return this.fwhmSource == GeometryFwhmOrigin.Unset || this.fwhmSource == GeometryFwhmOrigin.Preset
                       || this.fwhmSource == GeometryFwhmOrigin.Template;
            }
        }

        /// <summary>Поставить в поле пресет нынешнего вещества кристалла (нет пресета — ноль).</summary>
        void ApplyCrystalPreset()
        {
            CrystalResolutionPresets.Entry entry = CrystalResolutionPresets.Find(this.CurrentCrystalName());
            double percent = entry == null ? 0.0 : entry.FwhmAt662Percent;
            this.SetFwhmText(CrystalResolutionPresets.FieldText(percent),
                             percent > 0.0 ? GeometryFwhmOrigin.Preset : GeometryFwhmOrigin.Unset);
        }

        /// <summary>Имя вещества кристалла, как оно стоит сейчас в полях.</summary>
        string CurrentCrystalName()
        {
            GeometryMaterial crystal = this.MaterialOf("Crystal", this.Get("Crystal.Density"));
            return crystal == null ? "" : (crystal.Name ?? "").Trim();
        }

        /// <summary>
        /// Верхняя энергия расчёта, кэВ (E27). По ней — и только по ней —
        /// размечаются готовые сцены съёмки в поле: свободный пробег в грунте
        /// растёт вдвое от 662 к 3000 кэВ, и сцена, посчитанная по середине
        /// шкалы, занижала бы её верх. Решение Amber 16.08.2026.
        ///
        /// Знает это ФОРМА, а не панель: поле «до» стоит в её же настройках
        /// расчёта, а тянуть их сюда значило бы связать редактор геометрии со
        /// всем конструктором — тем же доводом, что и у подсказки разрешения.
        /// </summary>
        public void SetSceneEnergy(double kev)
        {
            this.SetSceneEnergy(kev, false);
        }

        /// <param name="recompute">
        /// (`AMBER94`) Пересчитать полевую сцену под новый верх — true, когда
        /// верх сменил ЧЕЛОВЕК. Восстановление полей расчёта при открытии
        /// конфигурации подаёт false: сохранённые размеры принадлежат человеку.
        /// </param>
        public void SetSceneEnergy(double kev, bool recompute)
        {
            if (kev > 0.0)
            {
                bool changed = kev != this.sceneEnergyKev;
                this.sceneEnergyKev = kev;
                this.UpdateSceneHint("");
                if (recompute && changed)
                {
                    this.RecomputeScene();
                }
            }
        }

        /// <summary>
        /// Забрать отредактированное. false — в полях ошибка, о ней уже
        /// сказано пользователю.
        /// </summary>
        public bool TryCommit()
        {
            if (!this.MarkBadValues())
            {
                MessageBox.Show(this, Resources.GeometryEditorErrorNumber,
                                Resources.GeometryEditorTitle,
                                MessageBoxButtons.OK, MessageBoxIcon.Warning);
                this.ShowProblemPage(PageOf(this.firstBadBox));
                return false;
            }

            GeometryModel g = this.BuildModel();
            string error = this.CommitProblem(g);
            if (error != null)
            {
                MessageBox.Show(this, error, Resources.GeometryEditorTitle,
                                MessageBoxButtons.OK, MessageBoxIcon.Warning);
                this.ShowProblemPage(this.tabs != null && this.tabs.TabPages.Contains(this.problemPage) ? this.problemPage : this.sourceTab);
                return false;
            }

            this.model = g;
            this.Dirty = false;
            return true;
        }

        /// <summary>
        /// Текст отказа редактора по геометрии; null — принята. (`AMBER322`) Защита взята из файла GDML, а проба задана
        /// вручную: вкладки «Защита» на экране нет, и поправить можно только пробу — отказ говорит, что сделать.
        /// </summary>
        string CommitProblem(GeometryModel g)
        {
            string error = this.Validate(g);
            if (error != null && (this.gdmlParts & GdmlParts.Shield) != 0 && (this.gdmlParts & GdmlParts.Sample) == 0)
            {
                error += Environment.NewLine + Environment.NewLine + GdmlText.T("GdmlShieldFit",
                    "The source set by hand does not fit into the shield taken from the file. Change it on the Source tab.");
            }

            return error;
        }

        /// <summary>
        /// (`AMBER282`) Отказ — на вкладку, где стоит поле, о котором он: отказ по защите
        /// уводит на «Защиту», а не оставляет человека искать поле на «Источнике».
        /// </summary>
        void ShowProblemPage(TabPage page)
        {
            if (page != null && this.tabs != null && this.tabs.TabPages.Contains(page))
            {
                this.tabs.SelectedTab = page;
            }
        }

        static TabPage PageOf(Control control)
        {
            for (Control c = control; c != null; c = c.Parent)
            {
                TabPage page = c as TabPage;
                if (page != null)
                {
                    return page;
                }
            }

            return null;
        }

        /// <summary>(`AMBER282`) Первое нечитаемое поле последней проверки — на его вкладку и переключаем.</summary>
        TextBox firstBadBox;

        /// <summary>(`AMBER282`) Первая проблема <see cref="MaterialProblem"/> — у слоя защиты.</summary>
        bool materialProblemInShield;

        void RaiseChanged()
        {
            if (this.suppressChanged)
            {
                return;
            }

            this.Dirty = true;
            EventHandler handler = this.Changed;
            if (handler != null)
            {
                handler(this, EventArgs.Empty);
            }
        }

        /// <summary>
        /// Заготовка для новой геометрии: сцинтиллятор в типичной обвязке.
        /// Числа — не «ноль», а правдоподобные: пустая форма заставляет
        /// заполнять двадцать полей вслепую, а от нулевой толщины отражателя
        /// расчёт молча меняет смысл. Единица — МИЛЛИМЕТР, как и везде в модели.
        ///
        /// Открыта наружу (T16, 08.08.2026): это и есть «встроенный шаблон»,
        /// которым пробы обязаны строить геометрию, когда её надо восстановить.
        /// Второй набор тех же чисел, набранный в пробе руками, разошёлся бы с
        /// формой при первой же правке заготовки.
        /// </summary>
        public static GeometryModel Blank()
        {
            GeometryModel g = new GeometryModel
            {
                Name = "geometry",
                IsScintillator = true,
                SourceType = GeometrySourceType.Point,
                CrystalDiameter = 25.4,
                CrystalHeight = 25.4,
                FrontReflectorThickness = 1.0,
                SideReflectorThickness = 1.0,
                FrontCladdingThickness = 0.5,
                SideCladdingThickness = 0.5,
                // Зазор между отражателем и корпусом (`AMBER1`): расстояние по
                // умолчанию НОЛЬ — слово Amber. Ноль означает «слоя нет», и
                // сцена собирается ровно как до задачи.
                FrontGapThickness = 0.0,
                SideGapThickness = 0.0,
                MountingThickness = 1.0,
                PointDistance = 100.0,
                BeakerToDetectorDistance = 5.0,
                BeakerDiameter = 40.0,
                BeakerHeight = 20.0,
                BeakerSideWallThickness = 1.0,
                BeakerEndWallThickness = 1.0,
                SourceHeight = 20.0,
                MarinelliToDetectorDistance = 1.0,
                MarinelliBeakerDiameter = 114.0,
                MarinelliBeakerHeight = 89.0,
                MarinelliHoleDiameter = 61.0,
                MarinelliHoleHeight = 53.0,
                MarinelliSideThickness = 2.0,
                MarinelliEndWallThickness = 2.0,
                MarinelliHoleSideThickness = 2.0,
                MarinelliHoleEndWallThickness = 2.0,
                MarinelliSourceHeight = 85.0,
            };

            g.Crystal = Make("Cesium iodide");
            g.Reflector = Make("Polytetrafluoroethylene");
            // Наполнитель зазора — ВОЗДУХ по слову Amber (`AMBER1`). При
            // нулевой толщине он ничего не меняет; вещество ставится сразу,
            // чтобы человек, набрав толщину, не получил молчаливый вакуум.
            g.Gap = Make("Air, dry");
            g.Cladding = Make("Aluminum");
            g.BeakerWall = Make("Polyethylene");
            // Воздух, а не вода: заготовка открывается с точечным источником, и
            // вещество пробы в ней — то, чего у пользователя ЕЩЁ нет. Вода
            // самопоглощением молча съедает низ шкалы, и заметить это в готовой
            // кривой нечем; воздух не поглощает ничего, и всё, что стоит в
            // сумме, поставил человек.
            g.Source = Make("Air, dry");
            return g;
        }

        static GeometryMaterial Make(string name)
        {
            GeometryMaterialLibrary.Entry entry = GeometryMaterialLibrary.ByName(name);
            return entry != null
                ? GeometryMaterialLibrary.Make(entry, entry.Density)
                : new GeometryMaterial();
        }

        // ------------------------------------------------------------------
        // Разметка
        // ------------------------------------------------------------------

        void BuildLayout()
        {
            // Панель, а не окно: ни заголовка, ни размера, ни кнопок «ОК» и
            // «Отмена» — их место занимает общая кнопка сохранения конструктора.
            TabControl tabs = new TabControl { Dock = DockStyle.Fill };

            TabPage detector = new TabPage(Resources.GeometryEditorTabDetector) { UseVisualStyleBackColor = true };
            TabPage source = new TabPage(Resources.GeometryEditorTabSource) { UseVisualStyleBackColor = true };
            this.detectorTab = detector;
            this.sourceTab = source;
            tabs.TabPages.Add(detector);
            tabs.TabPages.Add(source);
            this.Controls.Add(tabs);

            this.BuildDetectorTab(detector);
            this.BuildSourceTab(source);

            // (`AMBER282`) Третья вкладка — «Защита».
            TabPage shield = new TabPage(Resources.GeometryEditorTabShield) { UseVisualStyleBackColor = true };
            tabs.TabPages.Add(shield);
            this.BuildShieldTab(shield);
            this.tabs = tabs;
            this.sourceSketch.ShowShield = false;

            // (`AMBER322`) Подвкладка файла GDML — только пока файл показан; строка-итог над вкладками.
            this.gdmlTab = new TabPage(GdmlText.T("GdmlTabFile", "GDML file")) { UseVisualStyleBackColor = true };
            this.BuildGdmlTab(this.gdmlTab);
            this.BuildDetectorExtras();
            this.gdmlStrip = new Label
            {
                Dock = DockStyle.Top, Height = 20, Visible = false, AutoEllipsis = true,
                Padding = new Padding(4, 3, 4, 0), ForeColor = Color.FromArgb(0x20, 0x20, 0x20),
            };
            this.Controls.Add(this.gdmlStrip);

        }

        /// <summary>(`AMBER322`) Подвкладка «Файл GDML»: слева сопоставление и сводка, справа разрез и вид с торца.</summary>
        void BuildGdmlTab(TabPage tab)
        {
            // (`AMBER278`) На месте полей детектора после импорта GDML — только
            // сводка; чертёж справа — разрез и вид с торца.
            this.gdmlSketch = new GdmlSketch { Dock = DockStyle.Fill };
            this.gdmlSketch.DrawingFailed += reason =>
            {
                Action<string> handler = this.GdmlDrawingFailed;
                if (handler != null)
                {
                    handler(reason);
                }
            };
            tab.Controls.Add(this.gdmlSketch.WithModelButton());

            this.gdmlSummaryPanel = new Panel
            {
                Dock = DockStyle.Left,
                Width = 340,
                Padding = new Padding(4),
            };
            // (`AMBER304`) С переносом: строка тома длиннее панели, а в её конце стоят состав и причины.
            // (`AMBER301`) Обычным шрифтом окна: сплошной моноширинный текст человек не читал.
            this.gdmlSummary = new RichTextBox
            {
                Dock = DockStyle.Fill,
                ReadOnly = true,
                WordWrap = true,
                ScrollBars = RichTextBoxScrollBars.Vertical,
                DetectUrls = false,
                BackColor = Color.White,
                ForeColor = Color.FromArgb(0x20, 0x20, 0x20),
                BorderStyle = BorderStyle.FixedSingle,
            };
            this.gdmlSummary.MouseClick += (sender, e) =>
            {
                // Строка «▸ Не используется в геометрии…» разворачивается щелчком по ней.
                int at = this.gdmlSummary.GetCharIndexFromPosition(e.Location);
                int line = this.gdmlSummary.GetLineFromCharIndex(at);
                string text = line >= 0 && line < this.gdmlSummary.Lines.Length ? this.gdmlSummary.Lines[line] : "";
                if (text.StartsWith("▸", StringComparison.Ordinal) || text.StartsWith("▾", StringComparison.Ordinal))
                {
                    this.ToggleGdmlUnused();
                }
            };
            this.gdmlSummaryPanel.Controls.Add(this.gdmlSummary);

            // Блок «Сопоставление» — над сводкой, всегда раскрыт (решение Amber 11.11.2026 «Всегда раскрыт»).
            this.gdmlMapping = new GdmlMappingPanel(true) { Dock = DockStyle.Top };
            this.gdmlMapping.ApplyRequested += (sender, e) =>
            {
                EventHandler handler = this.GdmlRemapRequested;
                if (handler != null)
                {
                    handler(this, EventArgs.Empty);
                }
            };
            this.gdmlMapping.ChoiceChanged += (sender, e) =>
            {
                // До «Пересчитать» выбор только выделяется на чертеже: выбранные детали в полном цвете. Это подсветка, а не
                // бледность «не вошло в расчёт» (`AMBER301`, критик 12.11.2026, п. 1.10): слова легенды и выноски остаются
                // от применённой раскладки, иначе легенда писала «Не вошло в расчёт» про детали, которые в расчёте есть.
                GdmlChoice now = this.gdmlMapping.Choice;
                this.gdmlSketch.SetHighlight(volume => !(ReferenceEquals(volume, now.Crystal) || (now.TakeSample && ReferenceEquals(volume, now.Sample))
                                                    || (now.TakeShield && ReferenceEquals(volume, now.ShieldFrom))));
            };
            this.gdmlSummaryPanel.Controls.Add(this.gdmlMapping);

            // Раздел между сводкой и чертежом двигает человек; стыковка идёт с конца списка:
            // сводка самой последней, раздел перед ней, чертёж берёт остаток.
            this.gdmlSplitter = new Splitter
            {
                Dock = DockStyle.Left,
                Width = 5,
                MinSize = 240,
                MinExtra = 320,
            };
            this.gdmlSplitter.SplitterMoved += (sender, e) =>
            {
                if (tab.ClientSize.Width > 0)
                {
                    this.gdmlSummaryShare = (double)this.gdmlSummaryPanel.Width / tab.ClientSize.Width;
                }
            };
            tab.Controls.Add(this.gdmlSplitter);
            tab.Controls.Add(this.gdmlSummaryPanel);
            this.gdmlSplitter.SendToBack();
            this.gdmlSummaryPanel.SendToBack();
            tab.SizeChanged += (sender, e) => this.FitGdmlSummary(tab);
            this.FitGdmlSummary(tab);
        }

        void BuildDetectorTab(TabPage tab)
        {
            this.detectorSketch = this.AddSketch(tab, GeometrySketch.SketchMode.Detector);
            Panel page = FieldColumn(tab);
            this.detectorColumn = page;

            // Готовые детекторы — самым верхом: обвязку сцинтиллятора по памяти
            // не восстановить, а ошибка в ней стоит десятков процентов.
            page.Controls.Add(new Label
            {
                AutoSize = true,
                Location = new Point(14, 14),
                Text = Resources.GeometryEditorPreset,
            });

            this.presetCombo = new ComboBox
            {
                Location = new Point(160, 11),
                Size = new Size(300, 21),
                DropDownStyle = ComboBoxStyle.DropDownList,
            };
            this.presetCombo.SelectedIndexChanged += this.PresetChanged;
            page.Controls.Add(this.presetCombo);

            // (`AMBER24`) Кнопки своих шаблонов — РЯДОМ со списком, строкой под
            // ним: в одну строку с ним три подписи по-русски («Клонировать...»)
            // не помещаются в 620 точек колонки. Ширина — по подписи
            // (AutoSize), а не числом: панель детей обрезает МОЛЧА, и подпись
            // длиннее кнопки просто исчезла бы (`GeometryTemplateProbe` мерит).
            int buttonsLeft = 160;
            this.templateSaveButton = this.TemplateButton(page, ref buttonsLeft,
                Resources.GeometryEditorTemplateSave, Resources.GeometryEditorTemplateSaveTip);
            this.templateCloneButton = this.TemplateButton(page, ref buttonsLeft,
                Resources.GeometryEditorTemplateClone, Resources.GeometryEditorTemplateCloneTip);
            this.templateDeleteButton = this.TemplateButton(page, ref buttonsLeft,
                Resources.GeometryEditorTemplateDelete, Resources.GeometryEditorTemplateDeleteTip);
            this.templateSaveButton.Click += (s, e) => this.SaveTemplate();
            this.templateCloneButton.Click += (s, e) => this.CloneTemplate();
            this.templateDeleteButton.Click += (s, e) => this.DeleteTemplate();

            // Список заполняется ПОСЛЕ кнопок: выбор строки правит их
            // доступность, и правит он уже существующие кнопки.
            this.RefreshPresetList(null);

            this.cylinderRadio = new RadioButton
            {
                AutoSize = true,
                Location = new Point(14, ShapeRowTop),
                Text = Resources.GeometryEditorShapeCylinder,
                Checked = true,
            };

            this.boxRadio = new RadioButton
            {
                AutoSize = true,
                Location = new Point(190, ShapeRowTop),
                Text = Resources.GeometryEditorShapeBox,
            };

            this.cylinderRadio.CheckedChanged += this.ShapeChanged;
            page.Controls.Add(this.cylinderRadio);
            page.Controls.Add(this.boxRadio);

            // E21: какой стороной детектор обращён к пробе. Стоит рядом с
            // формой кристалла нарочно — это свойство той же пары «кристалл и
            // проба», и включается оно только у бруска: у цилиндра боковая
            // постановка не осесимметрична и сценой не выражается.
            //
            // Цена ошибки здесь измерена: у спектра Lu₂O₃ на Nano 16 Pro
            // разница между «с торца» и «сбоку» — втрое по каскадной сумме, и
            // разбор списывал её на несуществующую линию 511 (S46, §13и).
            // Левый край — за переключателем бруска, а не числом: по-русски
            // «Кристалл – параллелепипед» шире 146 точек, и список налезал на
            // подпись (снимок `GeometryTemplateProbe` 13.09.2026, П53; по-
            // английски сходилось). Правый край прежний, 604.
            int facingLeft = Math.Max(336, this.boxRadio.Left
                                           + this.boxRadio.GetPreferredSize(Size.Empty).Width + 8);
            this.facingCombo = new ComboBox
            {
                DropDownStyle = ComboBoxStyle.DropDownList,
                Location = new Point(facingLeft, ShapeRowTop - 2),
                Size = new Size(604 - facingLeft, 21),
            };
            this.facingCombo.Items.Add(Resources.GeometryEditorFacingFront);
            this.facingCombo.Items.Add(Resources.GeometryEditorFacingSide);
            this.facingCombo.SelectedIndex = 0;
            this.facingCombo.SelectedIndexChanged += this.FacingChanged;
            page.Controls.Add(this.facingCombo);

            this.cylinderSizePanel = new Panel { Location = new Point(0, ShapeTop), Width = 620 };
            int y = 0;
            this.Row(this.cylinderSizePanel, ref y, "CrystalDiameter", Resources.GeometryEditorCrystalDiameter);
            this.Row(this.cylinderSizePanel, ref y, "CrystalHeight", Resources.GeometryEditorCrystalHeight);
            page.Controls.Add(this.cylinderSizePanel);

            // Подпись о равноценном цилиндре в русском в одну строку не
            // помещается, а панель детей обрезает — и строка с объёмом
            // кристалла пропадала под соседним полем. Высота считается по ней
            // же (`FitPanel`), поэтому число здесь больше не стоит: вторая
            // строка подписи расширяет панель сама.
            this.boxSizePanel = new Panel { Location = new Point(0, ShapeTop), Width = 620, Visible = false };
            y = 0;
            this.Row(this.boxSizePanel, ref y, "CrystalBoxX", Resources.GeometryEditorBoxX);
            this.Row(this.boxSizePanel, ref y, "CrystalBoxY", Resources.GeometryEditorBoxY);
            this.Row(this.boxSizePanel, ref y, "CrystalBoxZ", Resources.GeometryEditorBoxZ);
            this.equivalentLabel = new Label
            {
                AutoSize = true,
                ForeColor = Color.DimGray,
                Location = new Point(14, y + 4),
                MaximumSize = new Size(600, 0),
            };
            this.boxSizePanel.Controls.Add(this.equivalentLabel);
            page.Controls.Add(this.boxSizePanel);

            Panel rest = new Panel { Location = new Point(0, ShapeTop), Width = 620 };
            this.wrappingPanel = rest;
            y = 0;
            this.Row(rest, ref y, "FrontReflectorThickness", Resources.GeometryEditorFrontReflector);
            this.Row(rest, ref y, "SideReflectorThickness", Resources.GeometryEditorSideReflector);
            // (`AMBER1`, задача Amber 07.09.2026) Зазор стоит МЕЖДУ отражателем
            // и корпусом и в столбике тоже: порядок строк здесь читается как
            // порядок слоёв от кристалла наружу, и переставить их значит
            // рассказать про прибор неправду.
            this.Row(rest, ref y, "FrontGapThickness", Resources.GeometryEditorFrontGap);
            this.Row(rest, ref y, "SideGapThickness", Resources.GeometryEditorSideGap);
            // (`AMBER323`) Магнитный экран — между зазором и корпусом, тем же порядком слоёв.
            this.Row(rest, ref y, "MagneticShieldThickness", Resources.GeometryEditorMagneticShield);
            this.Row(rest, ref y, "MagneticShieldLength", Resources.GeometryEditorMagneticShieldLength);
            this.Row(rest, ref y, "FrontCladdingThickness", Resources.GeometryEditorFrontCladding);
            this.Row(rest, ref y, "SideCladdingThickness", Resources.GeometryEditorSideCladding);
            this.Row(rest, ref y, "MountingThickness", Resources.GeometryEditorMounting);

            // Разрешение прибора (E14): без него допуск пика нулевой и поправка
            // на однократное рассеяние не даёт ничего — а ввести его раньше
            // было негде, ключ DS_Fwhm662 читался только из файла. Кнопка
            // подставляет число из ПШПВ-калибровки привязанного прибора; сама
            // подстановка живёт у формы — панель прибора не знает.
            int fwhmRowY = y;
            this.Row(rest, ref y, "FwhmAt662Percent", Resources.GeometryEditorFwhm662,
                     Resources.GeometryEditorUnitPercent);
            this.fwhmSuggestButton = new Button
            {
                Location = new Point(430, fwhmRowY - 1),
                Size = new Size(150, 23),
                Text = Resources.GeometryEditorFwhmFromDevice,
                UseVisualStyleBackColor = true,
                Visible = false,
            };
            this.fwhmSuggestButton.Click += (s, e) =>
            {
                if (this.fwhmSuggestionPercent > 0.0)
                {
                    // Присваивание текстом, как правка руками: TextChanged
                    // поднимет Changed, и «Сохранить» оживёт. (`AMBER321`) Число
                    // помечается «из калибровки»: пресет вещества его не трогает.
                    this.ApplyFwhmFromCalibration(this.fwhmSuggestionPercent);
                }
            };
            // (`AMBER321`) Правка поля руками — число человека.
            this.fields["FwhmAt662Percent"].TextChanged += this.FwhmTextChanged;
            rest.Controls.Add(this.fwhmSuggestButton);
            page.Controls.Add(rest);

            Panel mats = new Panel { Location = new Point(0, ShapeTop), Width = 620 };
            this.materialsPanel = mats;
            y = 0;
            this.MaterialRow(mats, ref y, "Crystal", Resources.GeometryEditorCrystalMaterial,
                             GeometryMaterialLibrary.MaterialKind.Crystal);
            this.MaterialRow(mats, ref y, "Reflector", Resources.GeometryEditorReflectorMaterial,
                             GeometryMaterialLibrary.MaterialKind.Reflector);
            // (`AMBER1`) Наполнитель зазора берётся из списка ПРОБ, а не
            // отражателей: зазор — это вещество, НАЛИТОЕ В ПУСТОТУ, и
            // единственный газ библиотеки (`Air, dry`) значится именно там.
            // Своего вида веществ ему не заведено нарочно: он был бы пуст —
            // воздух пришлось бы либо задваивать, либо отнять у проб, где он
            // стоит умолчанием заготовки. Всё остальное достаётся из «прочих»,
            // которые дописываются в конец любого списка.
            this.MaterialRow(mats, ref y, "Gap", Resources.GeometryEditorGapMaterial,
                             GeometryMaterialLibrary.MaterialKind.Source);
            // (`AMBER323`) Вещество магнитного экрана — из списка корпуса: там металлы.
            this.MaterialRow(mats, ref y, "MagneticShield", Resources.GeometryEditorMagneticShieldMaterial,
                             GeometryMaterialLibrary.MaterialKind.Cladding);
            this.MaterialRow(mats, ref y, "Cladding", Resources.GeometryEditorCladdingMaterial,
                             GeometryMaterialLibrary.MaterialKind.Cladding);
            page.Controls.Add(mats);

            // Окно открывается цилиндром; (`AMBER323`) с 13.11.2026 бок у зазора есть и у цилиндра
            // (`AMBER1`). Событие смены формы здесь не сработает — переключатель
            // УЖЕ отмечен, — поэтому раскладка строк зазора ставится прямо тут.
            this.UpdateGapRows(this.boxRadio.Checked);
        }

        /// <summary>
        /// Верх строки кнопок шаблонов (`AMBER24`) — под списком готовых
        /// детекторов (11 + 21 + просвет).
        /// </summary>
        const int TemplateButtonsTop = 37;

        /// <summary>Высота кнопки шаблона; ширина — по подписи.</summary>
        const int TemplateButtonHeight = 23;

        /// <summary>
        /// Верх строки формы кристалла и стороны к пробе. Стояла на 46, под
        /// одним списком; строка кнопок шаблонов (`AMBER24`) сдвинула её на
        /// свою высоту с просветом.
        /// </summary>
        const int ShapeRowTop = TemplateButtonsTop + TemplateButtonHeight + 14;

        /// <summary>
        /// Верх первой панели вкладки детектора: под готовым детектором, его
        /// кнопками, формой кристалла и стороной, обращённой к пробе. Всё, что
        /// ниже, стоит друг за другом и своей координаты не имеет.
        /// </summary>
        const int ShapeTop = ShapeRowTop + 24;

        /// <summary>Просвет между соседними панелями столбика.</summary>
        const int PanelGap = 6;

        /// <summary>
        /// Запас под нижним контролом панели. Восемь точек — ровно столько
        /// оставляла прежняя ручная арифметика (шаг строки 28 при поле высотой
        /// 20), так что вид панелей от перехода на счёт не поехал.
        /// </summary>
        const int PanelPad = 8;

        /// <summary>
        /// Высота панели ПО ЕЁ СОДЕРЖИМОМУ: низ самого нижнего показанного
        /// контрола плюс запас.
        ///
        /// ⛔ Числом высоту не писать. Панель детей ОБРЕЗАЕТ молча — ни
        /// прокрутки, ни следа: колонка вокруг (`FieldColumn`) прокручивает
        /// себя, а не чужое переполнение, и контрол просто исчезает. Так уже
        /// вышло дважды: `E27` увёл за край вещества пробы, а `AMBER1` добавил
        /// в стопку веществ детектора четвёртую строку («наполнитель зазора»)
        /// — 4 × 48 = 192 против записанных 150, и «Cladding material»
        /// обрезался на снимке Amber 08.09.2026.
        ///
        /// ⛔ Спрашивать <see cref="Control.Visible"/> здесь НЕЛЬЗЯ — см.
        /// <see cref="RowControls.Shown"/>: у WinForms она ФАКТИЧЕСКАЯ и false
        /// у всех детей невыбранной вкладки разом, и панель ужалась бы в точку.
        /// Судим по НАШЕМУ решению — <see cref="HiddenControls"/>.
        /// </summary>
        void FitPanel(Control panel)
        {
            if (panel == null)
            {
                return;
            }

            HashSet<Control> hidden = this.HiddenControls();
            int bottom = 0;
            foreach (Control child in panel.Controls)
            {
                if (hidden.Contains(child) || child.Bottom <= bottom)
                {
                    continue;
                }

                bottom = child.Bottom;
            }

            panel.Height = Math.Max(1, bottom + PanelPad);
        }

        /// <summary>
        /// Контролы, снятые НАШИМ решением: в высоту панели они не считаются.
        /// Строки полей помнят это в <see cref="RowControls.Shown"/>, строки
        /// веществ — в <see cref="materialRowShown"/>; всё остальное показано.
        /// </summary>
        HashSet<Control> HiddenControls()
        {
            HashSet<Control> hidden = new HashSet<Control>();
            foreach (CheckRowControls check in this.checkRows.Values)
            {
                if (!check.Shown)
                {
                    hidden.Add(check.Check);
                }
            }

            foreach (ComboRowControls combo in this.comboRows.Values)
            {
                if (!combo.Shown)
                {
                    hidden.Add(combo.Label);
                    hidden.Add(combo.Combo);
                }
            }

            if (!this.shieldSceneShown && this.shieldScenePanel != null)
            {
                hidden.Add(this.shieldScenePanel);
            }

            foreach (RowControls row in this.rows.Values)
            {
                if (row.Shown)
                {
                    continue;
                }

                hidden.Add(row.Label);
                hidden.Add(row.Box);
                hidden.Add(row.Units);
            }

            foreach (KeyValuePair<string, List<Control>> pair in this.materialRows)
            {
                bool shown;
                if (!this.materialRowShown.TryGetValue(pair.Key, out shown) || shown)
                {
                    continue;
                }

                foreach (Control control in pair.Value)
                {
                    hidden.Add(control);
                }
            }

            return hidden;
        }

        /// <summary>
        /// Пересобрать вкладку детектора: размеры кристалла, обвязка и вещества
        /// встают друг за другом, каждая панель — по своему содержимому.
        ///
        /// Зовётся всякий раз, когда содержимое могло поехать: сменилась форма
        /// кристалла (панель размеров у бруска выше на строку и подпись),
        /// снялась или вернулась строка зазора сбоку (`AMBER1`), переписался
        /// состав вещества или подпись о равноценном цилиндре — обе AutoSize и
        /// в русском переносятся на вторую строку.
        ///
        /// ⚠ Двух соседей <see cref="Reflow"/> не знает и знать не может:
        /// кнопка «взять у прибора» стоит в том же столбике по абсолютной
        /// координате строки полуширины, а стопка веществ — сосед столбика,
        /// а не его строка. Оба переставляются здесь, иначе кнопка уезжает от
        /// своего поля, а вещества оставляют под собой пустую полосу.
        /// </summary>
        void ReflowDetector()
        {
            if (this.wrappingPanel == null)
            {
                return;
            }

            // Панели двух форм кристалла стоят одна поверх другой: место под
            // обвязкой считается по ТОЙ, что выбрана, а не по самой высокой.
            Panel shape = this.boxRadio != null && this.boxRadio.Checked
                        ? this.boxSizePanel : this.cylinderSizePanel;
            if (shape != null)
            {
                this.FitPanel(shape);
                this.wrappingPanel.Top = shape.Bottom + PanelGap;
            }

            this.Reflow(this.wrappingPanel);

            RowControls fwhm;
            if (this.fwhmSuggestButton != null
                && this.rows.TryGetValue("FwhmAt662Percent", out fwhm))
            {
                // ⚠ Сперва кнопку на место, и только потом мерить панель:
                // после снятой строки кнопка ещё стоит внизу и завысила бы
                // высоту, а второй мерки уже не будет.
                this.fwhmSuggestButton.Top = fwhm.Box.Top - 1;
                this.FitPanel(this.wrappingPanel);
            }

            if (this.materialsPanel != null)
            {
                this.FitPanel(this.materialsPanel);
                this.materialsPanel.Top = this.wrappingPanel.Bottom + PanelGap;
            }
        }

        /// <summary>
        /// То же для вкладки источника: вещества встают под ТЕМ набором полей,
        /// что сейчас показан, и панель веществ меряется по своим строкам.
        /// </summary>
        void ReflowSource()
        {
            if (this.sourceMaterialsPanel == null)
            {
                return;
            }

            Panel shown = this.ShownSourcePanel();
            if (shown != null)
            {
                this.FitPanel(shown);
                this.sourceMaterialsPanel.Top = shown.Bottom + SourceMaterialsGap;
            }

            this.FitPanel(this.sourceMaterialsPanel);
            this.ReflowShield();
        }

        /// <summary>
        /// Поставить панель защиты (`AMBER12`) под стопкой веществ пробы.
        ///
        /// ⛔ Зовётся из ОБОИХ мест, где стопка веществ меняет высоту:
        /// <see cref="ReflowSource"/> и <see cref="ReflowMaterials"/>.
        /// Иначе снятая строка вещества оставляла бы галку висеть на
        /// прежнем месте — с наложением на соседа или с провалом.
        /// </summary>
        void ReflowShield()
        {
            if (this.shieldPanel == null)
            {
                return;
            }

            this.ReflowShieldScene();
            this.FitPanel(this.shieldPanel);
        }

        /// <summary>Шаг строки слоя защиты (`AMBER282`) — как у строки поля.</summary>
        const int ShieldLayerStep = 28;

        /// <summary>
        /// (`AMBER282`) Разложить поля защиты в расчёте: полость тремя строками, под
        /// ней заголовок слоёв, строки слоёв, кнопка «добавить» и пояснение. Всё
        /// по счёту, а не числом (`FitPanel`): слоёв столько, сколько набрал человек.
        /// </summary>
        void ReflowShieldScene()
        {
            if (this.shieldScenePanel == null)
            {
                return;
            }

            this.Reflow(this.shieldScenePanel);
            int y = 3 * 28 + 4;
            this.shieldLayersTitle.Top = y;
            y += 22;
            foreach (Label header in this.shieldLayerHeaders)
            {
                header.Top = y;
            }

            y += 18;
            foreach (ShieldLayerRow row in this.shieldLayerRows)
            {
                row.Number.Top = y + 4;
                row.Material.Top = y;
                row.Density.Top = y;
                row.Side.Top = y;
                row.Floor.Top = y;
                row.Lid.Top = y;
                row.Remove.Top = y - 1;
                y += ShieldLayerStep;
            }

            this.shieldAddButton.Top = y + 2;
            y = this.shieldAddButton.Bottom + 6;
            this.shieldLayersHint.Top = y;
            this.FitPanel(this.shieldScenePanel);

            // Под пояснением галки: оно AutoSize и в русском переносится.
            this.shieldScenePanel.Top = this.shieldHintLabel.Bottom + 8;
        }

        /// <summary>Просвет над стопкой веществ пробы — шире, чем между полями.</summary>
        const int SourceMaterialsGap = 16;

        /// <summary>
        /// Панель полей той формы источника, что выбрана в списке. Спрашиваем
        /// СПИСОК, а не `Visible` панелей — по той же причине, что и в
        /// <see cref="FitPanel"/>.
        /// </summary>
        Panel ShownSourcePanel()
        {
            int index = this.sourceTypeCombo != null ? this.sourceTypeCombo.SelectedIndex : -1;
            if (index < 0 || index >= SourceKinds.Length)
            {
                return this.pointPanel;
            }

            switch (SourceKinds[index].Key)
            {
                case GeometrySourceType.Cylinder:
                    return this.cylinderPanel;
                case GeometrySourceType.Marinelli:
                    return this.marinelliPanel;
                case GeometrySourceType.Box:
                    return this.boxPanel;
                default:
                    return this.pointPanel;
            }
        }

        /// <summary>
        /// Показать «зазор сбоку» только там, где бок у зазора есть.
        ///
        /// ⛔ Решение Amber 07.09.2026, вопросником, дословно: «ASN 80x80 —
        /// цилиндр, у неё только торец, а бока нет. Для неё и таких же, где
        /// бока нет, — одно поле. Где есть и торец и бок — каждое
        /// индивидуальное поле.» То есть у ЦИЛИНДРА строка снимается, а у
        /// бруска стоит.
        ///
        /// ⚠ Правило сказано ПРО ЗАЗОР и только про него: боковые толщины
        /// отражателя и корпуса у цилиндра остаются на месте.
        ///
        /// ⛔ (`AMBER323`) ПРАВИЛО ОТМЕНЕНО для цилиндра: Amber 13.11.2026 вопросником, дословно:
        /// «Разрешить, умолчание 0 (Рекомендую)». Повод — прибор на LaBr3: кристалл Ø25 в корпусе
        /// Ø55, между оболочкой кристалла и экраном у корпуса — воздух. Строка «зазор сбоку» стоит
        /// у обеих форм; умолчание 0 — сцена прежняя. Метод оставлен ради одного места раскладки.
        /// </summary>
        void UpdateGapRows(bool box)
        {
            this.ShowRow("SideGapThickness", true, null);
            this.ReflowDetector();
        }

        /// <summary>
        /// Чертёж справа от полей — как в конструкторе LSRM. Без него из двух
        /// десятков чисел не видно, что за что отвечает.
        ///
        /// Раскладка на Dock, а не на Anchor. С якорем чертёж вылез втрое за
        /// свои границы: Anchor выставлялся в инициализаторе, ДО добавления в
        /// родителя, и привязки считались от ещё не размеченной вкладки
        /// (200x100) — при её росте до настоящего размера контрол вырос на ту
        /// же разницу. Dock считается на разметке и такого не знает.
        /// </summary>
        GeometrySketch AddSketch(TabPage page, GeometrySketch.SketchMode mode)
        {
            GeometrySketch sketch = new GeometrySketch { Mode = mode, Dock = DockStyle.Fill };
            page.Controls.Add(sketch);
            // Заполняющий контрол должен стоять ПЕРВЫМ в списке: стыковка идёт с
            // конца списка к началу, и последним размещается тот, кто занимает
            // остаток. С обратным порядком чертёж получал всю ширину вкладки и
            // просто закрывался колонкой полей — видна была его правая треть.
            sketch.BringToFront();
            return sketch;
        }

        /// <summary>
        /// Левая колонка с полями: чертёж занимает всё, что осталось.
        ///
        /// Прокрутка (E27) — потому что колонка стала выше: у маринелли поля
        /// источника и без того доходили до 440 точек, а строка готовой сцены
        /// добавила ещё 64, и на форме, ужатой до её же MinimumSize, вещества
        /// пробы уезжали за нижний край НЕЗАМЕТНО — контрол не пропадает, он
        /// просто обрезается родителем. Ширина колонки взята с запасом на
        /// полосу прокрутки: панели полей внутри — 620 точек.
        /// </summary>
        static Panel FieldColumn(TabPage page)
        {
            Panel column = new Panel { Dock = DockStyle.Left, Width = 640, AutoScroll = true };
            page.Controls.Add(column);
            column.SendToBack();
            return column;
        }

        void BuildSourceTab(TabPage tab)
        {
            this.sourceSketch = this.AddSketch(tab, GeometrySketch.SketchMode.Source);
            Panel page = FieldColumn(tab);

            // (`AMBER230`) Свои шаблоны образца — самым верхом, как готовые
            // детекторы на своей вкладке, и тем же порядком: список, под ним
            // строка кнопок. Левый край — у списка типа источника ниже, чтобы
            // два списка вкладки стояли в одну колонку.
            page.Controls.Add(new Label
            {
                AutoSize = true,
                Location = new Point(14, 14),
                Text = Resources.GeometryEditorSampleTemplate,
            });

            this.sampleCombo = new ComboBox
            {
                Location = new Point(210, 11),
                Size = new Size(300, 21),
                DropDownStyle = ComboBoxStyle.DropDownList,
            };
            this.sampleCombo.SelectedIndexChanged += this.SampleChanged;
            page.Controls.Add(this.sampleCombo);

            int buttonsLeft = 210;
            this.sampleSaveButton = this.TemplateButton(page, ref buttonsLeft,
                Resources.GeometryEditorTemplateSave, Resources.GeometryEditorSampleTemplateSaveTip);
            this.sampleCloneButton = this.TemplateButton(page, ref buttonsLeft,
                Resources.GeometryEditorTemplateClone, Resources.GeometryEditorSampleTemplateCloneTip);
            this.sampleDeleteButton = this.TemplateButton(page, ref buttonsLeft,
                Resources.GeometryEditorTemplateDelete, Resources.GeometryEditorTemplateDeleteTip);
            this.sampleSaveButton.Click += (s, e) => this.SaveSampleTemplate();
            this.sampleCloneButton.Click += (s, e) => this.CloneSampleTemplate();
            this.sampleDeleteButton.Click += (s, e) => this.DeleteSampleTemplate();
            this.RefreshSampleList(null);

            Label typeLabel = new Label
            {
                AutoSize = true,
                Location = new Point(14, SourceTypeTop + 3),
                Text = Resources.GeometryEditorSourceType,
            };

            this.sourceTypeCombo = new ComboBox
            {
                Location = new Point(210, SourceTypeTop),
                Size = new Size(180, 21),
                DropDownStyle = ComboBoxStyle.DropDownList,
            };
            // Порядок строк = SourceKinds. Съёмки в поле (E27) стоят ЗДЕСЬ, в
            // одном списке с формами, а не отдельным списком рядом: для
            // человека это такая же геометрия пробы, как маринелли, и выбор у
            // неё один — либо она, либо цилиндр.
            this.sourceTypeCombo.Items.Add(Resources.GeometryEditorSourcePoint);
            this.sourceTypeCombo.Items.Add(Resources.GeometryEditorSourceCylinder);
            this.sourceTypeCombo.Items.Add(Resources.GeometryEditorSourceMarinelli);
            this.sourceTypeCombo.Items.Add(Resources.GeometryEditorSourceBox);
            this.sourceTypeCombo.Items.Add(Resources.GeometryEditorSourceGround);
            this.sourceTypeCombo.Items.Add(Resources.GeometryEditorSourceBorehole);
            this.sourceTypeCombo.Items.Add(Resources.GeometryEditorSourceIso);
            this.sourceTypeCombo.Items.Add(GdmlText.T("GdmlMeshSample", "GDML mesh sample"));
            this.sourceTypeCombo.Width = 260;
            this.sourceTypeCombo.SelectedIndexChanged += this.SourceTypeChanged;
            // (остаток `AMBER102`) Подсказка ISO — и при наведении на список:
            // строка под ним у полевых сцен занята своим текстом.
            this.fieldTips.SetToolTip(this.sourceTypeCombo, AppUi.WrapTip(Resources.GeometryEditorSceneIsoHint));
            page.Controls.Add(typeLabel);
            page.Controls.Add(this.sourceTypeCombo);

            // Чем сцена вышла такой. Без этой строки размеры выглядят взятыми с
            // потолка: полтора метра грунта под прибором объясняются только
            // свободным пробегом, а его в полях нет. Молчит у обычных сцен.
            this.sceneLabel = new Label
            {
                AutoSize = true,
                ForeColor = Color.DimGray,
                Location = new Point(14, SourceTypeTop + 28),
                MaximumSize = new Size(590, 0),
            };
            page.Controls.Add(this.sceneLabel);

            this.pointPanel = new Panel { Location = new Point(0, SourceFieldsTop), Width = 620 };
            int y = 0;
            this.Row(this.pointPanel, ref y, "PointDistance", Resources.GeometryEditorPointDistance);
            // (`AMBER274`, решение Amber 29.10.2026 «Паспорт ОСГИ») Плёнка капсулы точечного
            // источника к детектору, мм: умолчание — ОСГИ (полиимид 0.05 мм, кольцо Al Ø25 × 3),
            // ноль — голая точка. Подпись — строкой ресурса `GeometryEditorSourceCapsule`;
            // пока строки нет, — английской по умолчанию (ключ внесёт распорядитель).
            this.Row(this.pointPanel, ref y, "SourceCapsuleThickness", CapsuleCaption());
            // (`AMBER13` (б)) Радиус сферы изотропного поля — строка той же
            // панели: у поля форма точечная. Показывается ТОЛЬКО у сцены поля,
            // а расстояние до детектора у неё снимается (ApplySceneFields).
            this.Row(this.pointPanel, ref y, "FieldRadius", Resources.GeometryEditorFieldRadius);
            // Снята сразу: список форм ещё не выбран, а строка поля у точки
            // не показывается; ApplySceneFields вернёт её сцене поля.
            this.ShowRow("FieldRadius", false, null);
            this.Reflow(this.pointPanel);
            page.Controls.Add(this.pointPanel);

            this.cylinderPanel = new Panel { Location = new Point(0, SourceFieldsTop), Width = 620, Visible = false };
            y = 0;
            this.Row(this.cylinderPanel, ref y, "BeakerDiameter", Resources.GeometryEditorBeakerDiameter);
            this.Row(this.cylinderPanel, ref y, "BeakerHeight", Resources.GeometryEditorBeakerHeight);
            this.Row(this.cylinderPanel, ref y, "BeakerSideWallThickness", Resources.GeometryEditorBeakerSideWall);
            this.Row(this.cylinderPanel, ref y, "BeakerEndWallThickness", Resources.GeometryEditorBeakerEndWall);
            this.Row(this.cylinderPanel, ref y, "BeakerFarEndWallThickness", FarEndCaption());   // (`f8cyl`)
            this.Row(this.cylinderPanel, ref y, "SourceHeight", Resources.GeometryEditorSourceHeight);
            this.Row(this.cylinderPanel, ref y, "BeakerToDetectorDistance", Resources.GeometryEditorBeakerToDetector);
            page.Controls.Add(this.cylinderPanel);

            this.marinelliPanel = new Panel { Location = new Point(0, SourceFieldsTop), Width = 620, Visible = false };
            y = 0;
            this.Row(this.marinelliPanel, ref y, "MarinelliBeakerDiameter", Resources.GeometryEditorBeakerDiameter);
            this.Row(this.marinelliPanel, ref y, "MarinelliBeakerHeight", Resources.GeometryEditorBeakerHeight);
            // (`AMBER282`) Форма колодца в плане и размеры трапеции — ПРОСВЕТ, как и
            // диаметр круглого: стенка колодца ложится наружу. У круглого строки
            // трапеции сняты, у трапеции — строка диаметра.
            this.holeShapeCombo = this.ComboRow(this.marinelliPanel, ref y, "MarinelliHoleShape",
                Resources.GeometryEditorHoleShape, Resources.GeometryEditorHoleShapeHint,
                Resources.GeometryEditorHoleShapeRound, Resources.GeometryEditorHoleShapeTrapezoid);
            this.holeShapeCombo.SelectedIndexChanged += this.HoleShapeChanged;
            this.Row(this.marinelliPanel, ref y, "MarinelliHoleDiameter", Resources.GeometryEditorHoleDiameter);
            this.Row(this.marinelliPanel, ref y, "MarinelliHoleBase1", Resources.GeometryEditorHoleBase1);
            this.Row(this.marinelliPanel, ref y, "MarinelliHoleBase2", Resources.GeometryEditorHoleBase2);
            this.Row(this.marinelliPanel, ref y, "MarinelliHoleWidth", Resources.GeometryEditorHoleWidth);
            this.Row(this.marinelliPanel, ref y, "MarinelliHoleHeight", Resources.GeometryEditorHoleHeight);
            // (`AMBER282`, Amber 03.11.2026: «Добавь отсутствие пробы внизу стакана как
            // опцию») Сквозной колодец: глубина = высоте пробы, торца нет. Новых полей
            // модели нет — состояние выводится из глубины и торца.
            this.holeThroughCheck = this.CheckRow(this.marinelliPanel, ref y, "MarinelliHoleThrough",
                Resources.GeometryEditorHoleThrough, Resources.GeometryEditorHoleThroughHint);
            this.holeThroughCheck.CheckedChanged += this.HoleThroughChanged;
            this.Row(this.marinelliPanel, ref y, "MarinelliSideThickness", Resources.GeometryEditorBeakerSideWall);
            this.Row(this.marinelliPanel, ref y, "MarinelliEndWallThickness", Resources.GeometryEditorBeakerEndWall);
            this.Row(this.marinelliPanel, ref y, "MarinelliHoleSideThickness", Resources.GeometryEditorHoleSideWall);
            this.Row(this.marinelliPanel, ref y, "MarinelliHoleEndWallThickness", Resources.GeometryEditorHoleEndWall);
            this.Row(this.marinelliPanel, ref y, "MarinelliSourceHeight", Resources.GeometryEditorSourceHeight);
            this.Row(this.marinelliPanel, ref y, "MarinelliToDetectorDistance", Resources.GeometryEditorBeakerToDetector);
            page.Controls.Add(this.marinelliPanel);

            // Прямоугольная кювета. Поля те же, что у цилиндрической, только
            // вместо диаметра две стороны — их и меряют на приборе, полными.
            this.boxPanel = new Panel { Location = new Point(0, SourceFieldsTop), Width = 620, Visible = false };
            y = 0;
            this.Row(this.boxPanel, ref y, "BoxSourceX", Resources.GeometryEditorBoxSourceX);
            this.Row(this.boxPanel, ref y, "BoxSourceY", Resources.GeometryEditorBoxSourceY);
            this.Row(this.boxPanel, ref y, "BoxSideWallThickness", Resources.GeometryEditorBeakerSideWall);
            this.Row(this.boxPanel, ref y, "BoxEndWallThickness", Resources.GeometryEditorBeakerEndWall);
            this.Row(this.boxPanel, ref y, "BoxSourceHeight", Resources.GeometryEditorSourceHeight);
            this.Row(this.boxPanel, ref y, "BoxToDetectorDistance", Resources.GeometryEditorBeakerToDetector);
            page.Controls.Add(this.boxPanel);

            // Вещества стоят под ТЕМ, что сейчас показано, а не под самым
            // высоким из трёх: у точечного источника одно поле, у маринелли
            // одиннадцать, и место под маринелли оставляло у точки пустую
            // полосу в три сотни точек.
            this.sourceMaterialsPanel = new Panel { Location = new Point(0, SourceFieldsTop), Width = 620 };
            y = 0;
            this.MaterialRow(this.sourceMaterialsPanel, ref y, "BeakerWall",
                             Resources.GeometryEditorWallMaterial,
                             GeometryMaterialLibrary.MaterialKind.BeakerWall);
            this.MaterialRow(this.sourceMaterialsPanel, ref y, "Source",
                             Resources.GeometryEditorSourceMaterial,
                             GeometryMaterialLibrary.MaterialKind.Source);
            page.Controls.Add(this.sourceMaterialsPanel);


            // Столбик собирается сразу: список форм источника ещё не трогали, а
            // окно уже может открыться на этой вкладке.
            this.ReflowSource();
        }

        /// <summary>
        /// (`AMBER282`) Вкладка «Защита» — решение Amber 03.11.2026, дословно: «Сделай новую
        /// вкладку рядом с текущими: Детектор, Источник. Обзови ее Защита. И перенеси все это
        /// туда». Галка, пояснение, полость и слои; эскиз справа — сцена целиком с защитой
        /// (виды сбоку и сверху), а на вкладке «Источник» эскиз защиты не рисует.
        /// </summary>
        void BuildShieldTab(TabPage tab)
        {
            this.shieldSketch = this.AddSketch(tab, GeometrySketch.SketchMode.Source);
            this.shieldPage = tab;
            Panel page = FieldColumn(tab);

            // (`AMBER12`, задача Amber 09.09.2026) Измерение в защите. Домик
            // в сцену расчёта НЕ кладётся и клейма матрицы не меняет —
            // признак читает только разбор: он говорит, что вокруг детектора
            // есть обстановка, в которой квант рассеивается назад. Такое
            // рассеяние матрица не считает (её сцена — кристалл, обвязка и
            // проба), и при защите образ обратного рассеяния остаётся.
            this.shieldPanel = new Panel { Location = new Point(0, 14), Width = 620 };
            this.shieldCheck = new CheckBox
            {
                AutoSize = true,
                Location = new Point(14, 0),
                Text = Resources.GeometryEditorInShield,
            };
            this.shieldCheck.CheckedChanged += this.ShieldCheckChanged;
            this.shieldPanel.Controls.Add(this.shieldCheck);
            this.shieldHintLabel = new Label
            {
                AutoSize = true,
                ForeColor = Color.DimGray,
                Location = new Point(32, 22),
                MaximumSize = new Size(570, 0),
                Text = Resources.GeometryEditorInShieldHint,
            };
            this.shieldPanel.Controls.Add(this.shieldHintLabel);
            this.BuildShieldScene();
            page.Controls.Add(this.shieldPanel);
            this.ReflowShield();
        }

        /// <summary>
        /// Верх строки «Тип источника». Стояла на 12, под самым краем вкладки;
        /// список своих шаблонов образца с кнопками (`AMBER230`) сдвинул её
        /// ровно так, как `AMBER24` сдвинул форму кристалла на вкладке детектора.
        /// </summary>
        const int SourceTypeTop = TemplateButtonsTop + TemplateButtonHeight + 14;

        /// <summary>
        /// Верх полей источника: под списком форм и подсказкой сцены. Прежний
        /// просвет от списка форм (76 − 12) сохранён.
        /// </summary>
        const int SourceFieldsTop = SourceTypeTop + 64;

        /// <summary>(`AMBER274`) Подпись строки капсулы: ресурс, а без него — английская.</summary>
        /// <summary>
        /// (`AMBER274`, полоса `f8cyl` 02.11.2026) Подпись строки «дальнее дно» цилиндра
        /// (<see cref="GeometryModel.BeakerFarEndWallThickness"/>). ⛔ `Properties/Resources*` в этой
        /// волне занят другой полосой — строка своя у формы прибора (`DeviceConfigForm.resx` /
        /// `.ru.resx`, ключ `GeometryEditorBeakerFarEndWall`), как у `phys29b`
        /// (`EfficiencyCurveBeforeSourceOffset`); нет ключа — английская по умолчанию.
        /// </summary>
        static string FarEndCaption()
        {
            string text = null;
            try
            {
                text = new System.ComponentModel.ComponentResourceManager(typeof(DeviceConfigForm))
                    .GetString("GeometryEditorBeakerFarEndWall");
            }
            catch (System.Resources.MissingManifestResourceException)
            {
            }

            return string.IsNullOrEmpty(text) ? "Beaker far end wall thickness" : text;
        }

        static string CapsuleCaption()
        {
            string text = Resources.ResourceManager.GetString("GeometryEditorSourceCapsule", Resources.Culture);
            return string.IsNullOrEmpty(text) ? "Source capsule film (0 = bare point)" : text;
        }

        // ------------------------------------------------------------------
        // (`AMBER282`) Защита в расчёте
        // ------------------------------------------------------------------

        /// <summary>Строка слоя защиты: номер, вещество, плотность, три толщины, кнопка «убрать».</summary>
        sealed class ShieldLayerRow
        {
            public Label Number;
            public ComboBox Material;
            public TextBox Density, Side, Floor, Lid;
            public Button Remove;

            /// <summary>
            /// Вещество, пришедшее с геометрией, — пока человек не выбрал другое из
            /// списка, в модель идёт ОНО, со своим составом (`A139`), а не строка
            /// библиотеки того же имени.
            /// </summary>
            public GeometryMaterial Loaded;

            public IEnumerable<Control> Controls
            {
                get { return new Control[] { this.Number, this.Material, this.Density, this.Side, this.Floor, this.Lid, this.Remove }; }
            }
        }

        // Столбцы строки слоя, точек от левого края панели.
        const int LayerMaterialX = 34, LayerMaterialW = 170;
        const int LayerDensityX = 210, LayerNumberW = 56;
        const int LayerSideX = 272, LayerFloorX = 334, LayerLidX = 396, LayerRemoveX = 458;

        void BuildShieldScene()
        {
            this.shieldScenePanel = new Panel { Location = new Point(0, 60), Width = 620 };
            int y = 0;
            this.Row(this.shieldScenePanel, ref y, "ShieldInnerDiameter", Resources.GeometryEditorShieldInnerDiameter);
            this.Row(this.shieldScenePanel, ref y, "ShieldInnerHeight", Resources.GeometryEditorShieldInnerHeight);
            this.Row(this.shieldScenePanel, ref y, "ShieldFloorGap", Resources.GeometryEditorShieldFloorGap);

            this.shieldLayersTitle = new Label
            {
                AutoSize = true,
                Location = new Point(14, y + 4),
                Text = Resources.GeometryEditorShieldLayers,
            };
            this.shieldScenePanel.Controls.Add(this.shieldLayersTitle);

            string[] captions =
            {
                Resources.GeometryEditorShieldLayerMaterial, Resources.GeometryEditorUnitDensity,
                Resources.GeometryEditorShieldLayerSide, Resources.GeometryEditorShieldLayerFloor,
                Resources.GeometryEditorShieldLayerLid, Resources.GeometryEditorUnitMm,
            };
            int[] xs = { LayerMaterialX, LayerDensityX, LayerSideX, LayerFloorX, LayerLidX, LayerRemoveX };
            this.shieldLayerHeaders = new Label[captions.Length];
            for (int i = 0; i < captions.Length; i++)
            {
                this.shieldLayerHeaders[i] = new Label
                {
                    AutoSize = true,
                    ForeColor = Color.DimGray,
                    Location = new Point(xs[i], y + 26),
                    Text = captions[i],
                };
                this.shieldScenePanel.Controls.Add(this.shieldLayerHeaders[i]);
            }

            this.shieldAddButton = new Button
            {
                AutoSize = true,
                Location = new Point(LayerMaterialX, y + 50),
                Text = Resources.GeometryEditorShieldAddLayer,
                UseVisualStyleBackColor = true,
            };
            this.shieldAddButton.Click += (s, e) => this.AddShieldLayer();
            this.shieldScenePanel.Controls.Add(this.shieldAddButton);

            this.shieldLayersHint = new Label
            {
                AutoSize = true,
                ForeColor = Color.DimGray,
                Location = new Point(14, y + 80),
                MaximumSize = new Size(590, 0),
                Text = Resources.GeometryEditorShieldLayersHint,
            };
            this.shieldScenePanel.Controls.Add(this.shieldLayersHint);
            this.shieldPanel.Controls.Add(this.shieldScenePanel);
            this.shieldScenePanel.Visible = false;
        }

        static string LayerKey(int index, string part)
        {
            return GeometryScenes.ShieldLayerField(index, part);
        }

        /// <summary>
        /// Поставить строки слоёв заново по списку — при открытии геометрии, при
        /// добавлении и при снятии слоя. Ключи полей у слоя — по НОМЕРУ
        /// (`ShieldLayer0.Side`), и после снятия среднего слоя переименовывать
        /// их по одному значило бы развести ключ и строку; проще и вернее —
        /// собрать заново из того, что сейчас набрано.
        /// </summary>
        void SetShieldLayers(List<GeometryShieldLayer> layers)
        {
            bool wasLoading = this.loading;
            this.loading = true;
            try
            {
                for (int i = 0; i < this.shieldLayerRows.Count; i++)
                {
                    foreach (string part in new[] { "Density", "Side", "Floor", "Lid" })
                    {
                        this.fields.Remove(LayerKey(i, part));
                        this.fieldCaptions.Remove(LayerKey(i, part));
                    }

                    ShieldLayerRow row = this.shieldLayerRows[i];
                    this.fieldTips.SetToolTip(row.Material, null);
                    this.fieldTips.SetToolTip(row.Remove, null);
                    foreach (Control c in row.Controls)
                    {
                        this.shieldScenePanel.Controls.Remove(c);
                        c.Dispose();
                    }
                }

                this.shieldLayerRows.Clear();
                if (layers != null)
                {
                    foreach (GeometryShieldLayer layer in layers)
                    {
                        this.AppendLayerRow(layer ?? new GeometryShieldLayer());
                    }
                }
            }
            finally
            {
                this.loading = wasLoading;
            }

            this.ReflowShield();
        }

        void AppendLayerRow(GeometryShieldLayer layer)
        {
            int index = this.shieldLayerRows.Count;
            ShieldLayerRow row = new ShieldLayerRow();
            row.Number = new Label
            {
                AutoSize = true,
                Location = new Point(14, 0),
                Text = (index + 1).ToString(CultureInfo.InvariantCulture),
            };
            row.Material = new ComboBox
            {
                Location = new Point(LayerMaterialX, 0),
                Size = new Size(LayerMaterialW, 21),
                DropDownStyle = ComboBoxStyle.DropDownList,
            };
            FillMaterialCombo(row.Material, GeometryMaterialLibrary.MaterialKind.Cladding);
            row.Density = this.LayerBox(row, LayerDensityX, index, "Density", Resources.GeometryEditorUnitDensity);
            row.Side = this.LayerBox(row, LayerSideX, index, "Side", Resources.GeometryEditorShieldLayerSide);
            row.Floor = this.LayerBox(row, LayerFloorX, index, "Floor", Resources.GeometryEditorShieldLayerFloor);
            row.Lid = this.LayerBox(row, LayerLidX, index, "Lid", Resources.GeometryEditorShieldLayerLid);
            row.Remove = new Button
            {
                Location = new Point(LayerRemoveX, 0),
                Size = new Size(24, 22),
                Text = "×",
                UseVisualStyleBackColor = true,
            };
            this.fieldTips.SetToolTip(row.Remove, AppUi.WrapTip(Resources.GeometryEditorShieldRemoveLayerTip));
            row.Remove.Click += (s, e) => this.RemoveShieldLayer(row);

            this.SelectLayerMaterial(row, layer.Material);
            this.SetBox(row.Side, layer.SideThickness);
            this.SetBox(row.Floor, layer.FloorThickness);
            this.SetBox(row.Lid, layer.LidThickness);
            row.Material.SelectedIndexChanged += (s, e) => this.LayerMaterialChanged(row);

            foreach (Control c in row.Controls)
            {
                this.shieldScenePanel.Controls.Add(c);
            }

            this.shieldLayerRows.Add(row);
        }

        TextBox LayerBox(ShieldLayerRow row, int x, int index, string part, string caption)
        {
            TextBox box = new TextBox
            {
                Location = new Point(x, 0),
                Size = new Size(LayerNumberW, 20),
                TextAlign = HorizontalAlignment.Right,
            };
            string key = LayerKey(index, part);
            box.TextChanged += this.ValueChanged;
            box.Enter += (s, e) => this.SetHighlight(key);
            box.Leave += (s, e) => this.SetHighlight(null);
            this.fields[key] = box;
            this.fieldCaptions[key] = string.Format(CultureInfo.InvariantCulture, "{0}: {1}",
                GeometryModel.ShieldLayerCaption(index), caption.TrimEnd(':', ' ').ToLower(CultureInfo.CurrentUICulture));
            return box;
        }

        void SetBox(TextBox box, double value)
        {
            box.Text = value.ToString("G8", CultureInfo.InvariantCulture);
        }

        /// <summary>
        /// Показать вещество слоя: строка списка по имени (вещество другого вида
        /// библиотеки добавляется в список, как у прочих строк — П223), состав —
        /// пришедший (`A139`). Не найденное вещество оставляет список пустым (`A303`).
        /// </summary>
        void SelectLayerMaterial(ShieldLayerRow row, GeometryMaterial material)
        {
            bool wasLoading = this.loading;
            this.loading = true;
            try
            {
                int index = -1;
                if (material != null && !string.IsNullOrEmpty(material.Name))
                {
                    for (int i = 0; i < row.Material.Items.Count; i++)
                    {
                        if (string.Equals(((GeometryMaterialLibrary.Entry)row.Material.Items[i]).Name, material.Name,
                                          StringComparison.OrdinalIgnoreCase))
                        {
                            index = i;
                            break;
                        }
                    }

                    if (index < 0)
                    {
                        GeometryMaterialLibrary.Entry known = GeometryMaterialLibrary.ByName(material.Name);
                        if (known != null)
                        {
                            index = row.Material.Items.Add(known);
                        }
                    }
                }

                row.Loaded = material != null && material.Fractions.Count > 0 ? material.Clone() : null;
                row.Material.SelectedIndex = index;
                double density = material != null && material.Density > 0.0
                    ? material.Density
                    : (index >= 0 ? ((GeometryMaterialLibrary.Entry)row.Material.Items[index]).Density : 0.0);
                this.SetBox(row.Density, density);
                this.UpdateLayerTip(row);
            }
            finally
            {
                this.loading = wasLoading;
            }
        }

        void LayerMaterialChanged(ShieldLayerRow row)
        {
            if (this.loading)
            {
                return;
            }

            if (row.Material.SelectedIndex >= 0)
            {
                // Выбор из списка — осознанная замена, как у прочих строк веществ.
                row.Loaded = null;
                this.SetBox(row.Density, ((GeometryMaterialLibrary.Entry)row.Material.SelectedItem).Density);
            }

            this.UpdateLayerTip(row);
            this.ValueChanged(row.Material, EventArgs.Empty);
        }

        void UpdateLayerTip(ShieldLayerRow row)
        {
            double density;
            double.TryParse((row.Density.Text ?? "").Trim().Replace(',', '.'), NumberStyles.Float,
                            CultureInfo.InvariantCulture, out density);
            this.fieldTips.SetToolTip(row.Material, AppUi.WrapTip(GeometryMaterialLibrary.Describe(this.LayerMaterial(row, density))));
        }

        /// <summary>Вещество слоя по полям строки — как <see cref="MaterialOf"/> у прочих строк.</summary>
        GeometryMaterial LayerMaterial(ShieldLayerRow row, double density)
        {
            if (row.Loaded != null)
            {
                GeometryMaterial copy = row.Loaded.Clone();
                copy.Density = density > 0.0 ? density : row.Loaded.Density;
                return copy;
            }

            if (row.Material.SelectedIndex < 0)
            {
                return new GeometryMaterial();
            }

            return GeometryMaterialLibrary.Make((GeometryMaterialLibrary.Entry)row.Material.SelectedItem, density);
        }

        /// <summary>Слои защиты так, как они сейчас стоят в полях.</summary>
        List<GeometryShieldLayer> LayersFromRows()
        {
            List<GeometryShieldLayer> layers = new List<GeometryShieldLayer>();
            for (int i = 0; i < this.shieldLayerRows.Count; i++)
            {
                ShieldLayerRow row = this.shieldLayerRows[i];
                layers.Add(new GeometryShieldLayer
                {
                    Material = this.LayerMaterial(row, this.Get(LayerKey(i, "Density"))),
                    SideThickness = this.Get(LayerKey(i, "Side")),
                    FloorThickness = this.Get(LayerKey(i, "Floor")),
                    LidThickness = this.Get(LayerKey(i, "Lid")),
                });
            }

            return layers;
        }

        /// <summary>
        /// Добавить слой снаружи последнего. Новый слой — железо (сталь в
        /// библиотеке не заведена; углеродистая сталь — это железо на 98–99 %),
        /// толщина 1 мм со всех сторон: число видно и правится, нулём слой
        /// молчал бы. У ПЕРВОГО слоя полость, если она ещё нулевая, ставится по
        /// габариту сцены с округлением вверх до миллиметра — то есть защита
        /// облегает сцену вплотную, и это видно в полях.
        /// </summary>
        void AddShieldLayer()
        {
            List<GeometryShieldLayer> layers = this.LayersFromRows();
            layers.Add(new GeometryShieldLayer
            {
                Material = Make("Iron"),
                SideThickness = 1.0,
                FloorThickness = 1.0,
                LidThickness = 1.0,
            });

            if (layers.Count == 1 && !(this.Get("ShieldInnerDiameter") > 0.0) && !(this.Get("ShieldInnerHeight") > 0.0))
            {
                GeometryModel g = this.BuildModel();
                double radius, top, bottom;
                if (GeometryScenes.SceneEnvelopeMm(g, out radius, out top, out bottom))
                {
                    this.loading = true;
                    try
                    {
                        this.Set("ShieldInnerDiameter", Math.Ceiling(2.0 * radius));
                        this.Set("ShieldInnerHeight", Math.Ceiling(bottom - top + Math.Max(0.0, this.Get("ShieldFloorGap"))));
                    }
                    finally
                    {
                        this.loading = false;
                    }
                }
            }

            this.SetShieldLayers(layers);
            this.ValueChanged(this.shieldAddButton, EventArgs.Empty);
        }

        void RemoveShieldLayer(ShieldLayerRow row)
        {
            int index = this.shieldLayerRows.IndexOf(row);
            if (index < 0)
            {
                return;
            }

            List<GeometryShieldLayer> layers = this.LayersFromRows();
            layers.RemoveAt(index);
            this.SetShieldLayers(layers);
            this.ValueChanged(this.shieldAddButton, EventArgs.Empty);
        }

        /// <summary>
        /// Галка «в защите»: под ней встают поля защиты в расчёте (решение Amber
        /// 02.11.2026). У съёмок в поле (грунт, лунка, ISO) защиты в сцене нет —
        /// там у галки прежний смысл (`AMBER12`), и полей нет тоже.
        /// </summary>
        void ShieldCheckChanged(object sender, EventArgs e)
        {
            this.UpdateShieldSceneVisibility();
            this.ReflowShield();
            this.ValueChanged(sender, e);
        }

        /// <summary>Сцена, выбранная в списке типов источника.</summary>
        GeometrySceneKind SelectedScene
        {
            get
            {
                int index = this.sourceTypeCombo != null ? this.sourceTypeCombo.SelectedIndex : -1;
                return index >= 0 && index < SourceKinds.Length ? SourceKinds[index].Value : GeometrySceneKind.None;
            }
        }

        GeometrySourceType SelectedSourceType
        {
            get
            {
                int index = this.sourceTypeCombo != null ? this.sourceTypeCombo.SelectedIndex : -1;
                return index >= 0 && index < SourceKinds.Length ? SourceKinds[index].Key : GeometrySourceType.Point;
            }
        }

        void UpdateShieldSceneVisibility()
        {
            if (this.shieldScenePanel == null)
            {
                return;
            }

            this.shieldSceneShown = this.shieldCheck != null && this.shieldCheck.Checked
                                    && this.SelectedScene == GeometrySceneKind.None;
            this.shieldScenePanel.Visible = this.shieldSceneShown;
        }

        /// <summary>Колодец-трапеция выбран и применим (маринелли без полевой сцены).</summary>
        bool TrapezoidSelected
        {
            get
            {
                return this.holeShapeCombo != null && this.holeShapeCombo.SelectedIndex == 1
                       && this.SelectedSourceType == GeometrySourceType.Marinelli
                       && this.SelectedScene == GeometrySceneKind.None;
            }
        }

        void HoleShapeChanged(object sender, EventArgs e)
        {
            if (this.loading)
            {
                return;
            }

            this.ApplySceneFields(this.SelectedScene);
            this.ReflowSource();
            this.ValueChanged(sender, e);
        }

        /// <summary>Строка «подпись — поле — см».</summary>
        void Row(Control parent, ref int y, string key, string caption)
        {
            this.Row(parent, ref y, key, caption, null);
        }

        void Row(Control parent, ref int y, string key, string caption, string unit)
        {
            if (Find(key) == null)
            {
                // Поле без места в модели: оно бы заполнялось пользователем и
                // никуда не попадало. Ошибка разработчика, и ловить её надо
                // сразу, а не по кривой, которая тихо посчиталась не по тем
                // размерам.
                throw new InvalidOperationException("нет места в модели для поля " + key);
            }

            Label label = new Label
            {
                AutoSize = true,
                Location = new Point(14, y + 4),
                Text = caption,
            };

            parent.Controls.Add(label);

            TextBox box = new TextBox
            {
                Location = new Point(300, y),
                Size = new Size(90, 20),
                TextAlign = HorizontalAlignment.Right,
            };
            box.TextChanged += this.ValueChanged;
            // Фокус в поле подсвечивает его размер на чертеже. Из двадцати
            // чисел иначе не понять, какое из них сейчас правишь, — а у тонких
            // слоёв подписи стоят вплотную друг к другу.
            box.Enter += (s, e) => this.SetHighlight(key);
            box.Leave += (s, e) => this.FieldLeft(key);
            parent.Controls.Add(box);
            this.fields[key] = box;

            Label units = new Label
            {
                AutoSize = true,
                ForeColor = Color.DimGray,
                Location = new Point(396, y + 4),
                Text = unit ?? Resources.GeometryEditorUnitMm,
            };

            parent.Controls.Add(units);

            // Строка запоминается ЦЕЛИКОМ и по порядку: у съёмок в поле сосуда
            // нет вовсе, и его поля с них снимаются (E27) — а снять надо все
            // три контрола сразу и потом сдвинуть оставшиеся, иначе на месте
            // убранной строки остаётся дыра.
            this.rows[key] = new RowControls { Label = label, Box = box, Units = units };
            this.rowOrder.Add(new KeyValuePair<Control, string>(parent, key));
            y += 28;
        }

        sealed class RowControls
        {
            public Label Label;
            public TextBox Box;
            public Label Units;
            public string Caption;          // подпись «как обычно», для возврата

            /// <summary>
            /// Показана ли строка ПО НАШЕМУ РЕШЕНИЮ. Спрашивать об этом сам
            /// контрол нельзя: `Control.Visible` у WinForms — видимость
            /// ФАКТИЧЕСКАЯ, и пока не выбрана вкладка, она false у всех детей
            /// разом. На этом уже обожглись: пересборка столбика, случившаяся
            /// при невыбранной вкладке, сочла невидимыми ВСЕ строки, ужала
            /// панель до одной точки, и поля источника пропали с экрана совсем.
            /// </summary>
            public bool Shown = true;
        }

        readonly Dictionary<string, RowControls> rows =
            new Dictionary<string, RowControls>(StringComparer.Ordinal);

        /// <summary>
        /// (`AMBER282`) Строка «подпись — список» в столбике полей: стоит в том же
        /// порядке строк (<see cref="rowOrder"/>) и так же снимается, но числа не
        /// несёт и в карту полей (<see cref="Map"/>) не входит.
        /// </summary>
        sealed class ComboRowControls
        {
            public Label Label;
            public ComboBox Combo;
            public bool Shown = true;
        }

        readonly Dictionary<string, ComboRowControls> comboRows =
            new Dictionary<string, ComboRowControls>(StringComparer.Ordinal);

        /// <summary>(`AMBER282`) Строка «подпись — список»; ширина списка — по самой длинной строке.</summary>
        ComboBox ComboRow(Control parent, ref int y, string key, string caption, string hint, params string[] items)
        {
            Label label = new Label
            {
                AutoSize = true,
                Location = new Point(14, y + 4),
                Text = caption,
            };
            parent.Controls.Add(label);

            ComboBox combo = new ComboBox
            {
                Location = new Point(300, y),
                DropDownStyle = ComboBoxStyle.DropDownList,
            };
            int width = 90;
            foreach (string item in items)
            {
                combo.Items.Add(item);
                width = Math.Max(width, TextRenderer.MeasureText(item, combo.Font).Width + 30);
            }

            combo.Width = Math.Min(width, 290);
            combo.SelectedIndex = 0;
            parent.Controls.Add(combo);
            if (!string.IsNullOrEmpty(hint))
            {
                this.fieldTips.SetToolTip(label, AppUi.WrapTip(hint));
                this.fieldTips.SetToolTip(combo, AppUi.WrapTip(hint));
            }

            this.comboRows[key] = new ComboRowControls { Label = label, Combo = combo };
            this.rowOrder.Add(new KeyValuePair<Control, string>(parent, key));
            y += 28;
            return combo;
        }

        readonly List<KeyValuePair<Control, string>> rowOrder =
            new List<KeyValuePair<Control, string>>();

        /// <summary>
        /// Показать строку или снять её, заодно поменяв подпись. Пустая подпись
        /// — оставить прежнюю.
        /// </summary>
        void ShowRow(string key, bool visible, string caption)
        {
            CheckRowControls checkRow;
            if (this.checkRows.TryGetValue(key, out checkRow))
            {
                checkRow.Shown = visible;
                checkRow.Check.Visible = visible;
                return;
            }

            ComboRowControls comboRow;
            if (this.comboRows.TryGetValue(key, out comboRow))
            {
                comboRow.Shown = visible;
                comboRow.Label.Visible = visible;
                comboRow.Combo.Visible = visible;
                return;
            }

            RowControls row;
            if (!this.rows.TryGetValue(key, out row))
            {
                return;
            }

            if (row.Caption == null)
            {
                row.Caption = row.Label.Text;
            }

            row.Label.Text = string.IsNullOrEmpty(caption) ? row.Caption : caption;
            row.Shown = visible;
            row.Label.Visible = visible;
            row.Box.Visible = visible;
            row.Units.Visible = visible;
        }

        /// <summary>
        /// Пересобрать столбик строк панели: видимые встают подряд, снятые не
        /// оставляют дыры. Панель ужимается по последней строке — под ней стоят
        /// вещества, и лишняя пустота уехала бы вместе с ними.
        /// </summary>
        void Reflow(Control parent)
        {
            int y = 0;
            foreach (KeyValuePair<Control, string> pair in this.rowOrder)
            {
                if (pair.Key != parent)
                {
                    continue;
                }

                CheckRowControls checkRow;
                if (this.checkRows.TryGetValue(pair.Value, out checkRow))
                {
                    if (checkRow.Shown)
                    {
                        checkRow.Check.Top = y + 2;
                        y += 28;
                    }

                    continue;
                }

                ComboRowControls comboRow;
                if (this.comboRows.TryGetValue(pair.Value, out comboRow))
                {
                    if (comboRow.Shown)
                    {
                        comboRow.Label.Top = y + 4;
                        comboRow.Combo.Top = y;
                        y += 28;
                    }

                    continue;
                }

                RowControls row = this.rows[pair.Value];
                if (!row.Shown)
                {
                    continue;
                }

                row.Label.Top = y + 4;
                row.Box.Top = y;
                row.Units.Top = y + 4;
                y += 28;
            }

            this.FitPanel(parent);
        }

        /// <summary>
        /// Наполнить список веществ: сначала СВОЙ вид, потом «прочие» — порядок и состав строк в
        /// <see cref="GeometryMaterialLibrary.ForSlot"/> (`AMBER332`: тот же список берёт окно импорта GDML).
        /// </summary>
        static void FillMaterialCombo(ComboBox combo, GeometryMaterialLibrary.MaterialKind kind)
        {
            foreach (GeometryMaterialLibrary.Entry entry in GeometryMaterialLibrary.ForSlot(kind))
            {
                combo.Items.Add(entry);
            }
        }

        /// <summary>Строка «вещество — плотность — состав».</summary>
        void MaterialRow(Control parent, ref int y, string key, string caption,
                         GeometryMaterialLibrary.MaterialKind kind)
        {
            List<Control> group = new List<Control>();
            this.materialRows[key] = group;
            Label title = new Label
            {
                AutoSize = true,
                Location = new Point(14, y + 4),
                Text = caption,
            };

            parent.Controls.Add(title);
            group.Add(title);

            ComboBox combo = new ComboBox
            {
                Location = new Point(160, y),
                Size = new Size(230, 21),
                DropDownStyle = ComboBoxStyle.DropDownList,
            };
            FillMaterialCombo(combo, kind);
            combo.SelectedIndexChanged += (s, e) => this.MaterialChanged(key);
            parent.Controls.Add(combo);
            group.Add(combo);
            this.materials[key] = combo;
            this.materialKinds[key] = kind;

            TextBox density = new TextBox
            {
                Location = new Point(396, y),
                Size = new Size(70, 20),
                TextAlign = HorizontalAlignment.Right,
            };
            density.TextChanged += this.ValueChanged;
            // (`AMBER94`) Плотность пробы — вход полевой сцены (`SceneDetectorFields`).
            density.Leave += (s, e) => this.FieldLeft(key + ".Density");
            parent.Controls.Add(density);
            group.Add(density);
            this.fields[key + ".Density"] = density;

            Label densityUnits = new Label
            {
                AutoSize = true,
                ForeColor = Color.DimGray,
                Location = new Point(472, y + 4),
                Text = Resources.GeometryEditorUnitDensity,
            };

            parent.Controls.Add(densityUnits);
            group.Add(densityUnits);

            // E20: список веществ правится отсюда. Кнопка стоит у КАЖДОЙ строки
            // нарочно: своё вещество заводят тогда, когда в списке его не нашли,
            // — то есть глядя ровно в этот список, а не разыскивая пункт меню.
            Button edit = new Button
            {
                Location = new Point(520, y - 1),
                Size = new Size(30, 22),
                Text = Resources.GeometryEditorMaterialsEdit,
                UseVisualStyleBackColor = true,
            };
            this.fieldTips.SetToolTip(edit, AppUi.WrapTip(Resources.GeometryEditorMaterialsEditHint));
            edit.Click += (s, e) => this.EditMaterials(key, kind);
            parent.Controls.Add(edit);
            group.Add(edit);

            Label composition = new Label
            {
                AutoSize = true,
                ForeColor = Color.DimGray,
                Location = new Point(160, y + 24),
                MaximumSize = new Size(440, 0),
            };
            parent.Controls.Add(composition);
            group.Add(composition);
            this.compositions[key] = composition;

            y += 48;
        }

        /// <summary>
        /// Контролы строки вещества — чтобы снимать её целиком: у съёмок в поле
        /// сосуда НЕТ, и «стенка сосуда — полиэтилен» под ними была неправдой
        /// (замечание Amber 16.08.2026). Вещество при этом остаётся в модели как
        /// было: стенка нулевой толщины ничего не меняет, а стирать чужой выбор
        /// ради вида — хуже.
        /// </summary>
        readonly Dictionary<string, List<Control>> materialRows =
            new Dictionary<string, List<Control>>(StringComparer.Ordinal);

        /// <summary>Показана ли строка вещества по нашему решению — см. RowControls.Shown.</summary>
        readonly Dictionary<string, bool> materialRowShown =
            new Dictionary<string, bool>(StringComparer.Ordinal);

        /// <summary>Показать строку вещества или снять её; строки сдвигаются.</summary>
        void ShowMaterialRow(string key, bool visible)
        {
            List<Control> group;
            if (!this.materialRows.TryGetValue(key, out group))
            {
                return;
            }

            this.materialRowShown[key] = visible;
            foreach (Control c in group)
            {
                c.Visible = visible;
            }
        }

        /// <summary>Пересобрать столбик строк веществ, как <see cref="Reflow"/>.</summary>
        void ReflowMaterials()
        {
            int y = 0;
            foreach (string key in new[] { "BeakerWall", "Source" })
            {
                List<Control> group;
                bool shown;
                if (!this.materialRows.TryGetValue(key, out group)
                    || (this.materialRowShown.TryGetValue(key, out shown) && !shown))
                {
                    continue;
                }

                // Подпись строки стоит на четыре точки ниже её верха — сдвиг
                // считается от неё, а прикладывается ко всей группе разом.
                int shift = y + 4 - group[0].Top;
                foreach (Control c in group)
                {
                    c.Top += shift;
                }

                y += 48;
            }

            this.FitPanel(this.sourceMaterialsPanel);
            this.ReflowShield();
        }

        // ------------------------------------------------------------------
        // Данные
        // ------------------------------------------------------------------

        bool loading;

        /// <summary>
        /// Поле формы и его место в модели. ОДНА таблица на чтение и на запись:
        /// раздельные списки уже подвели — «расстояние до детектора» у маринелли
        /// заводилось, писалось при сохранении, но не читалось при загрузке, и
        /// правка готового файла молча обнуляла его. Здесь такое невозможно по
        /// построению: поле без места в модели не создать (Row бросит), а место
        /// без поля видно в проверке ниже.
        /// </summary>
        sealed class FieldMap
        {
            public string Key;
            public Func<GeometryModel, double> Read;
            public Action<GeometryModel, double> Write;
        }

        static readonly List<FieldMap> Map = BuildMap();

        static List<FieldMap> BuildMap()
        {
            List<FieldMap> map = new List<FieldMap>();
            Action<string, Func<GeometryModel, double>, Action<GeometryModel, double>> add =
                (key, read, write) => map.Add(new FieldMap { Key = key, Read = read, Write = write });

            // Размеры кристалла. У бруска, которого в файле ещё не было,
            // подставляются габариты цилиндра — чтобы поля не открывались
            // пустыми и не превращались в нули при первом же сохранении.
            //
            // ⛔ (`A94`, решение Amber 04.09.2026) ПОЛЕ ЧУЖОЙ ФОРМЫ НЕ ПИШЕТСЯ В
            // МОДЕЛЬ, А СНИМАЕТСЯ. Панель невыбранной формы и так скрыта, но
            // `BuildModel` проходит по ВСЕМУ этому списку, и у бруска в модели
            // оседали размеры цилиндра: задать их было можно, а увидеть негде —
            // ни в файле, ни в отпечатке, ни в сцене. Ровно об это сломался
            // сторож `A47`.
            //
            // На ЧТЕНИЕ поле показывает то, чем эта форма обернётся в файле
            // (у бруска — производный цилиндр равной площади торца), чтобы
            // переключение формы не открывало пустых строк. Приём не новый:
            // тем же способом ниже подставляются габариты бруска у цилиндра.
            add("CrystalDiameter",
                g => g.Shape == CrystalShape.Box
                     ? GeometryWriter.EquivalentDiameter(g.CrystalBoxX, g.CrystalBoxY)
                     : g.CrystalDiameter,
                (g, v) => g.CrystalDiameter = g.Shape == CrystalShape.Box ? 0.0 : v);
            add("CrystalHeight",
                g => g.Shape == CrystalShape.Box ? g.CrystalBoxZ : g.CrystalHeight,
                (g, v) => g.CrystalHeight = g.Shape == CrystalShape.Box ? 0.0 : v);
            add("CrystalBoxX", g => g.CrystalBoxX > 0.0 ? g.CrystalBoxX : g.CrystalDiameter,
                (g, v) => g.CrystalBoxX = g.Shape == CrystalShape.Box ? v : 0.0);
            add("CrystalBoxY", g => g.CrystalBoxY > 0.0 ? g.CrystalBoxY : g.CrystalDiameter,
                (g, v) => g.CrystalBoxY = g.Shape == CrystalShape.Box ? v : 0.0);
            add("CrystalBoxZ", g => g.CrystalBoxZ > 0.0 ? g.CrystalBoxZ : g.CrystalHeight,
                (g, v) => g.CrystalBoxZ = g.Shape == CrystalShape.Box ? v : 0.0);
            add("FrontReflectorThickness", g => g.FrontReflectorThickness, (g, v) => g.FrontReflectorThickness = v);
            add("SideReflectorThickness", g => g.SideReflectorThickness, (g, v) => g.SideReflectorThickness = v);
            add("FrontGapThickness", g => g.FrontGapThickness, (g, v) => g.FrontGapThickness = v);
            add("SideGapThickness", g => g.SideGapThickness, (g, v) => g.SideGapThickness = v);
            // (`AMBER323`) Магнитный экран: толщина и длина от тыла кристалла.
            add("MagneticShieldThickness", g => g.MagneticShieldThickness, (g, v) => g.MagneticShieldThickness = v);
            add("MagneticShieldLength", g => g.MagneticShieldLength, (g, v) => g.MagneticShieldLength = v);
            add("FrontCladdingThickness", g => g.FrontCladdingThickness, (g, v) => g.FrontCladdingThickness = v);
            add("SideCladdingThickness", g => g.SideCladdingThickness, (g, v) => g.SideCladdingThickness = v);
            add("MountingThickness", g => g.MountingThickness, (g, v) => g.MountingThickness = v);

            // Проценты, не миллиметры: Scaled() это поле сознательно не трогает.
            add("FwhmAt662Percent", g => g.FwhmAt662Percent, (g, v) => g.FwhmAt662Percent = v);

            add("PointDistance", g => g.PointDistance, (g, v) => g.PointDistance = v);
            // (`AMBER274`) Плёнка капсулы точечного источника. Ноль — голая точка: вещество
            // и кольцо снимаются вместе с ней. Ненулевая после голой точки — капсула ОСГИ
            // целиком, с кольцом (`Р6`: прежде кольцо не возвращалось); у капсулы с плёнкой
            // меняется только толщина. Отрицательная пишется как есть — её останавливает
            // проверка длин (`GeometryScenes.Inconsistencies`), а не тихий ноль. ⛔ (`A94`) У
            // не точечной сцены поле в модель не пишется: капсула остаётся умолчанием и в
            // файл не уезжает.
            add("SourceCapsuleThickness", g => g.SourceCapsuleThickness, (g, v) =>
            {
                if (!g.HasSourceCapsule)
                {
                    return;
                }

                bool wasBare = g.SourceCapsule == null || g.SourceCapsule.IsEmpty || !(g.SourceCapsuleThickness > 0.0);
                g.SourceCapsuleThickness = v;
                if (v == 0.0)
                {
                    g.SourceCapsule = new GeometryMaterial();
                    g.SourceCapsuleRingHeight = 0.0;
                }
                else if (v > 0.0 && wasBare)
                {
                    g.SourceCapsule = GeometryModel.OsgiFilm();
                    g.SourceCapsuleRingHeight = GeometryModel.OsgiRingHeightMm;
                    g.SourceCapsuleRingInnerDiameter = GeometryModel.OsgiRingInnerMm;
                    g.SourceCapsuleRingOuterDiameter = GeometryModel.OsgiRingOuterMm;
                }
            });
            // (`AMBER13` (б)) Радиус сферы поля — читается и пишется только у
            // сцены поля: у прочих в модели остаётся ноль, и ключ в файл не
            // уезжает (клеймо прежних сцен не меняется).
            add("FieldRadius", g => g.FieldRadius,
                (g, v) => g.FieldRadius = g.Scene == GeometrySceneKind.Iso ? v : 0.0);

            add("BeakerDiameter", g => g.BeakerDiameter, (g, v) => g.BeakerDiameter = v);
            add("BeakerHeight", g => g.BeakerHeight, (g, v) => g.BeakerHeight = v);
            add("BeakerSideWallThickness", g => g.BeakerSideWallThickness, (g, v) => g.BeakerSideWallThickness = v);
            add("BeakerEndWallThickness", g => g.BeakerEndWallThickness, (g, v) => g.BeakerEndWallThickness = v);
            // (`f8cyl`) Дальнее дно — только у цилиндра-сосуда (`A94`, `A134`: вид источника решён
            // до полей): у грунта и прочих видов в модели ноль, и строки в `.in` нет.
            add("BeakerFarEndWallThickness", g => g.BeakerFarEndWallThickness,
                (g, v) => g.BeakerFarEndWallThickness =
                    g.SourceType == GeometrySourceType.Cylinder && g.Scene == GeometrySceneKind.None ? v : 0.0);
            add("SourceHeight", g => g.SourceHeight, (g, v) => g.SourceHeight = v);
            add("BeakerToDetectorDistance", g => g.BeakerToDetectorDistance,
                (g, v) => g.BeakerToDetectorDistance = v);

            add("MarinelliBeakerDiameter", g => g.MarinelliBeakerDiameter, (g, v) => g.MarinelliBeakerDiameter = v);
            add("MarinelliBeakerHeight", g => g.MarinelliBeakerHeight, (g, v) => g.MarinelliBeakerHeight = v);
            add("MarinelliHoleDiameter", g => g.MarinelliHoleDiameter, (g, v) => g.MarinelliHoleDiameter = v);
            add("MarinelliHoleHeight", g => g.MarinelliHoleHeight, (g, v) => g.MarinelliHoleHeight = v);
            add("MarinelliSideThickness", g => g.MarinelliSideThickness, (g, v) => g.MarinelliSideThickness = v);
            add("MarinelliEndWallThickness", g => g.MarinelliEndWallThickness,
                (g, v) => g.MarinelliEndWallThickness = v);
            add("MarinelliHoleSideThickness", g => g.MarinelliHoleSideThickness,
                (g, v) => g.MarinelliHoleSideThickness = v);
            add("MarinelliHoleEndWallThickness", g => g.MarinelliHoleEndWallThickness,
                (g, v) => g.MarinelliHoleEndWallThickness = v);
            add("MarinelliSourceHeight", g => g.MarinelliSourceHeight, (g, v) => g.MarinelliSourceHeight = v);
            add("MarinelliToDetectorDistance", g => g.MarinelliToDetectorDistance,
                (g, v) => g.MarinelliToDetectorDistance = v);

            // (`AMBER282`) Трапеция колодца — ПРОСВЕТ. ⛔ (`A94`) У круглого колодца поля
            // в модель не пишутся: модель, XML и `.in` у него побайтно прежние. На чтении
            // пустая трапеция подсказывает диаметр круглого — квадрат того же просвета.
            add("MarinelliHoleBase1", g => g.MarinelliHoleBase1 > 0.0 ? g.MarinelliHoleBase1 : g.MarinelliHoleDiameter,
                (g, v) => g.MarinelliHoleBase1 = g.HasTrapezoidHole ? v : 0.0);
            add("MarinelliHoleBase2", g => g.MarinelliHoleBase2 > 0.0 ? g.MarinelliHoleBase2 : g.MarinelliHoleDiameter,
                (g, v) => g.MarinelliHoleBase2 = g.HasTrapezoidHole ? v : 0.0);
            add("MarinelliHoleWidth", g => g.MarinelliHoleWidth > 0.0 ? g.MarinelliHoleWidth : g.MarinelliHoleDiameter,
                (g, v) => g.MarinelliHoleWidth = g.HasTrapezoidHole ? v : 0.0);

            // (`AMBER282`) Полость защиты в расчёте — только при галке и у обычной сцены;
            // иначе ноль, и в XML её нет (слоёв тоже нет — `BuildModel`).
            add("ShieldInnerDiameter", g => g.ShieldInnerDiameter,
                (g, v) => g.ShieldInnerDiameter = ShieldFieldsApply(g) ? v : 0.0);
            add("ShieldInnerHeight", g => g.ShieldInnerHeight,
                (g, v) => g.ShieldInnerHeight = ShieldFieldsApply(g) ? v : 0.0);
            add("ShieldFloorGap", g => g.ShieldFloorGap,
                (g, v) => g.ShieldFloorGap = ShieldFieldsApply(g) ? v : 0.0);

            // Прямоугольная кювета. Пока её размеров в модели нет, поля
            // открываются цилиндрическими — так же, как брусок кристалла
            // подставляет габариты цилиндра: иначе переключение типа источника
            // показывает пустые поля, а первое же сохранение делает из них нули.
            // Сторона по умолчанию равна диаметру, а не стороне равной площади:
            // пользователь меряет кювету линейкой, и подсказка должна быть той
            // величиной, которую он в неё впишет.
            //
            // ⛔ (`A134`, 04.09.2026) ЧУЖОМУ ВИДУ ИСТОЧНИКА ЭТИ ПОЛЯ СНИМАЮТСЯ —
            // тем же правилом `A94`, каким снимаются размеры цилиндра у бруска.
            // Подсказка на ЧТЕНИИ остаётся подсказкой; в модель она попадает,
            // только если прямоугольная кювета ВЫБРАНА.
            //
            // Что было. `BuildModel` проходит по всему списку, вид источника при
            // этом не спрашивался, и у цилиндрической (точечной, маринелли)
            // геометрии подсказка оседала в модели как настоящие размеры. Дальше
            // `GeometryWriter` пишет `SB_*` всегда, а `ResponseMatrix.ComputeStamp`
            // берёт ИМЕННО ЭТОТ ТЕКСТ — значит простое открытие-сохранение
            // геометрии двигало отпечаток и объявляло посчитанную матрицу
            // устаревшей при той же сцене. Измерено 04.09.2026 на всех 66 файлах
            // склада: отпечаток менялся у 66 из 66, ключи `SB_*` — у 65
            // (единственный, у кого не менялся, — сама кювета `Nano16Pro_box.in`).
            add("BoxSourceX", g => g.BoxSourceX > 0.0 ? g.BoxSourceX : g.BeakerDiameter,
                (g, v) => g.BoxSourceX = g.SourceType == GeometrySourceType.Box ? v : 0.0);
            add("BoxSourceY", g => g.BoxSourceY > 0.0 ? g.BoxSourceY : g.BeakerDiameter,
                (g, v) => g.BoxSourceY = g.SourceType == GeometrySourceType.Box ? v : 0.0);
            add("BoxSourceHeight", g => g.BoxSourceHeight > 0.0 ? g.BoxSourceHeight : g.SourceHeight,
                (g, v) => g.BoxSourceHeight = g.SourceType == GeometrySourceType.Box ? v : 0.0);
            add("BoxSideWallThickness",
                g => g.BoxSideWallThickness > 0.0 ? g.BoxSideWallThickness : g.BeakerSideWallThickness,
                (g, v) => g.BoxSideWallThickness = g.SourceType == GeometrySourceType.Box ? v : 0.0);
            add("BoxEndWallThickness",
                g => g.BoxEndWallThickness > 0.0 ? g.BoxEndWallThickness : g.BeakerEndWallThickness,
                (g, v) => g.BoxEndWallThickness = g.SourceType == GeometrySourceType.Box ? v : 0.0);
            add("BoxToDetectorDistance",
                g => g.BoxToDetectorDistance > 0.0 ? g.BoxToDetectorDistance : g.BeakerToDetectorDistance,
                (g, v) => g.BoxToDetectorDistance = g.SourceType == GeometrySourceType.Box ? v : 0.0);
            return map;
        }

        /// <summary>(`AMBER282`) Поля защиты в расчёте относятся к этой модели: галка поднята, сцена обычная.</summary>
        static bool ShieldFieldsApply(GeometryModel g)
        {
            return g.InShield && g.Scene == GeometrySceneKind.None;
        }

        static FieldMap Find(string key)
        {
            foreach (FieldMap field in Map)
            {
                if (string.Equals(field.Key, key, StringComparison.Ordinal))
                {
                    return field;
                }
            }

            return null;
        }

        void LoadFromModel()
        {
            this.loading = true;
            try
            {
                GeometryModel g = this.model;
                foreach (FieldMap field in Map)
                {
                    this.Set(field.Key, field.Read(g));
                }

                // Состав пришедшей геометрии СОХРАНЯЕТСЯ (`A139`): открытие —
                // не правка, и подменять доли библиотечными нельзя.
                this.SelectMaterial("Crystal", g.Crystal, true);
                this.SelectMaterial("Reflector", g.Reflector, true);
                this.SelectMaterial("Gap", g.Gap, true);
                this.SelectMaterial("Cladding", g.Cladding, true);
                this.SelectMaterial("MagneticShield", g.MagneticShield, true);    // (`AMBER323`)
                this.SelectMaterial("BeakerWall", g.BeakerWall, true);
                this.SelectMaterial("Source", g.Source, true);

                this.boxRadio.Checked = g.Shape == CrystalShape.Box;
                this.cylinderRadio.Checked = g.Shape != CrystalShape.Box;
                // Та же беда, что при постройке: у геометрии ТОЙ ЖЕ формы
                // переключатель не меняется, события нет, и строка зазора
                // осталась бы от прошлой геометрии.
                this.UpdateGapRows(g.Shape == CrystalShape.Box);
                // E21: сторона, обращённая к пробе. Ставится ПОСЛЕ формы —
                // ShapeChanged гасит выбор у цилиндра, и порядок значим.
                this.facingCombo.Enabled = g.Shape == CrystalShape.Box;
                this.facingCombo.SelectedIndex =
                    g.Facing == GeometryDetectorFacing.Side && g.Shape == CrystalShape.Box ? 1 : 0;
                // Строка списка — это ПАРА «форма плюс вид съёмки» (E27), и
                // ищется она по обоим полям сразу: у съёмки в поле форма та же,
                // что у обычного цилиндра, и по одной форме их не различить.
                this.sourceTypeCombo.SelectedIndex = IndexOfSource(g);
                this.sceneShown = g.Scene != GeometrySceneKind.None;
                // (`AMBER12`) Защита от вида съёмки не зависит: домик бывает
                // и у точки, и у маринелли, поэтому это отдельная галка, а не
                // строка списка сцен.
                if (this.shieldCheck != null)
                {
                    this.shieldCheck.Checked = g.InShield;
                }

                // (`AMBER282`) Форма колодца и слои защиты в расчёте.
                if (this.holeShapeCombo != null)
                {
                    this.holeShapeCombo.SelectedIndex = g.MarinelliHoleShape == GeometryHoleShape.Trapezoid ? 1 : 0;
                }

                // Сквозной колодец — по прежним полям: глубина во всю высоту пробы, торца нет.
                if (this.holeThroughCheck != null)
                {
                    this.holeThroughCheck.Checked = g.SourceType == GeometrySourceType.Marinelli
                        && g.Scene == GeometrySceneKind.None && g.MarinelliSourceHeight > 0.0
                        && g.MarinelliHoleHeight >= g.MarinelliSourceHeight && g.MarinelliHoleEndWallThickness == 0.0;
                }

                this.SetShieldLayers(g.ShieldLayers);
            }
            finally
            {
                this.loading = false;
            }

            this.ShapeChanged(null, EventArgs.Empty);
            this.SourceTypeChanged(null, EventArgs.Empty);
            this.RefreshSketch();
        }

        /// <summary>
        /// Подсветить размер на обоих чертежах. Обоих, а не только видимого:
        /// вкладку переключают, и разбираться, какой чертёж сейчас на экране,
        /// здесь незачем — невидимый всё равно не рисуется.
        /// </summary>
        void SetHighlight(string key)
        {
            if (this.detectorSketch != null)
            {
                this.detectorSketch.HighlightKey = key;
            }

            if (this.sourceSketch != null)
            {
                this.sourceSketch.HighlightKey = key;
            }

            if (this.shieldSketch != null)
            {
                this.shieldSketch.HighlightKey = key;
            }
        }

        /// <summary>
        /// Перерисовать чертёж по тому, что сейчас в полях. Модель собирается
        /// заново на каждое изменение: чертёж обязан показывать НЫНЕШНИЕ числа,
        /// иначе он врёт убедительнее, чем пустое место.
        /// </summary>
        void RefreshSketch()
        {
            if (this.detectorSketch == null || this.sourceSketch == null)
            {
                return;
            }

            GeometryModel g = this.BuildModel();
            this.detectorSketch.SetModel(g);
            this.sourceSketch.SetModel(g);
            if (this.shieldSketch != null)
            {
                this.shieldSketch.SetModel(g);
            }

            // Признак правки взводится ЗДЕСЬ, а не в каждом обработчике: через
            // перерисовку чертежа проходит любое изменение геометрии — поле,
            // форма кристалла, тип источника, вещество, готовый детектор. Точка
            // одна, и добавленное завтра поле попадёт в неё само.
            //
            // Загрузка модели чертёж тоже обновляет, но правкой не является,
            // поэтому под флагом.
            if (!this.loading)
            {
                this.RaiseChanged();
            }
        }

        /// <param name="keepComposition">
        /// ⛔ ПОКАЗАТЬ вещество — не значит ЗАМЕНИТЬ его составом из библиотеки
        /// (`A139`, тем же правилом, каким `A134` решает вид источника: чтение
        /// поля остаётся подсказкой и данными не становится).
        ///
        /// `true` — открывается ЧУЖАЯ геометрия, и её состав обязан пережить
        /// открытие-сохранение дословно. Прежде состав подменялся библиотечным
        /// всякий раз, когда имя вещества в ней НАХОДИЛОСЬ, и у импортированных из
        /// ЛСРМ файлов это двигало десять строк долей (`SC_FractionsWall`,
        /// `SC_FractionsSource` и их близнецы в блоке маринелли): файл хранит
        /// 0.04196, библиотека — 0.0419585. Текст `.in` менялся, отпечаток
        /// матрицы вместе с ним, человек ничего не правил. У 44 корпусных
        /// геометрий разницы не было: они писаны нашим писателем из той же
        /// библиотеки, и числа совпадали.
        ///
        /// `false` — вернулись из правки БИБЛИОТЕКИ, И ЭТО ВЕЩЕСТВО ею тронуто:
        /// новый состав взять неоткуда, кроме неё, он и есть смысл той правки.
        /// ⛔ Слоты, которых правка не касалась, идут сюда с `true` (`A262`):
        /// решает не «откуда пришли», а «изменилось ли ЭТО вещество».
        /// </param>
        void SelectMaterial(string key, GeometryMaterial material, bool keepComposition)
        {
            ComboBox combo = this.materials[key];
            int index = -1;
            for (int i = 0; i < combo.Items.Count; i++)
            {
                GeometryMaterialLibrary.Entry entry = (GeometryMaterialLibrary.Entry)combo.Items[i];
                if (material != null && string.Equals(entry.Name, material.Name, StringComparison.OrdinalIgnoreCase))
                {
                    index = i;
                    break;
                }
            }

            // ⛔ (П223, 02.10.2026) Вещество есть в БИБЛИОТЕКЕ, но другого вида,
            // чем список этой строки (свой вид + «прочие»), — его строка
            // ДОБАВЛЯЕТСЯ в список, а не теряется. Иначе «найденное в
            // библиотеке имя даёт строку списка» (абзац ниже) держалось только
            // для своего вида: шаблоны «RadiaCode-101/103» с П223 ставят корпусу
            // полиэтилен, а он в библиотеке — «стенка сосуда», и строка корпуса
            // стояла ПУСТОЙ при составе «H 0.1437, C 0.8563» рядом (замер
            // `PresetUiProbeP223`). Состав по-прежнему берётся пришедший
            // (`keepComposition`), физика от строки не зависит — это то, что
            // человек видит.
            if (index < 0 && material != null && !string.IsNullOrEmpty(material.Name))
            {
                GeometryMaterialLibrary.Entry known = GeometryMaterialLibrary.ByName(material.Name);
                if (known != null)
                {
                    index = combo.Items.Add(known);
                }
            }

            // Вещество из файла может не значиться в библиотеке — тогда оно
            // остаётся как есть: список пустеет (выбирать его строку значило бы
            // врать), состав из файла написан рядом, а первый осознанный выбор
            // из списка вещество заменяет. Раньше здесь выбиралась первая
            // строка библиотеки, и первый же коммит подменял состав файла ею.
            //
            // Найденное же в библиотеке имя даёт СТРОКУ СПИСКА, а состав всё
            // равно остаётся пришедшим (`keepComposition`): осознанная замена —
            // это выбор из списка руками, и её ловит `MaterialChanged`.
            if (material != null && material.Fractions.Count > 0 && (index < 0 || keepComposition))
            {
                this.foreignMaterials[key] = material.Clone();
                combo.SelectedIndex = index;
            }
            else
            {
                // ⛔ НЕ НАЙДЕННОЕ ВЕЩЕСТВО ОСТАВЛЯЕТ СПИСОК ПУСТЫМ, А НЕ БЕРЁТ
                // ПЕРВУЮ СТРОКУ (`A303`). Здесь стояло
                // `index >= 0 ? index : (combo.Items.Count > 0 ? 0 : -1)`, и
                // первая строка подставлялась молча — в том числе ПУСТОМУ
                // веществу, которого в файле нет вовсе. Цена измерена
                // 10.09.2026: у 14 геометрий `tools/effmaker/models` из 14
                // блока зазора в файле нет, а круг «открыл — сохранил» писал
                // туда `M_DS_Gap.MName = Water, liquid`, `DS_RoCrystalGap` 0 →
                // 1, `DS_nCrystalGapElements` 0 → 2. Вода — не случайность и не
                // умолчание зазора: список у зазора взят у ПРОБ (`AMBER1`), а
                // первая строка проб в библиотеке — `Water, liquid`.
                //
                // ⚠ Сегодня сцена от этого не двигалась (толщина зазора у всех
                // нулевая), и потому подмена не ловилась ни отпечатком, ни
                // расчётом: вред ждал первого, кто наберёт толщину, — ровно
                // того случая, ради которого `Blank()` ставит зазору `Air, dry`
                // заранее, «чтобы человек, набрав толщину, не получил
                // молчаливый вакуум».
                //
                // Пустой список — это и есть «вещество не задано»: писатель
                // возвращает в файл тот же пустой блок, что там был, а слой с
                // толщиной, но без вещества, ловит разбор геометрии
                // (`GeometryModel.CheckLayers`, строка про зазор) и говорит о
                // нём в журнале расчёта. Довод тот же, что абзацем выше про
                // вещество, которого нет в библиотеке: выбрать за человека
                // строку списка значит соврать.
                this.foreignMaterials.Remove(key);
                combo.SelectedIndex = index;
            }

            double density = material != null && material.Density > 0.0
                ? material.Density
                : (combo.SelectedIndex >= 0
                   ? ((GeometryMaterialLibrary.Entry)combo.Items[combo.SelectedIndex]).Density : 0.0);
            this.Set(key + ".Density", density);
            this.compositions[key].Text = GeometryMaterialLibrary.Describe(
                this.MaterialOf(key, density));
            this.ReflowAfterComposition(key);
        }

        /// <summary>
        /// Пересобрать ту вкладку, где стоит строка вещества: её состав только
        /// что переписан, а подпись состава AutoSize и может стать двустрочной.
        /// </summary>
        void ReflowAfterComposition(string key)
        {
            Label composition;
            if (!this.compositions.TryGetValue(key, out composition))
            {
                return;
            }

            if (composition.Parent == this.sourceMaterialsPanel)
            {
                this.ReflowSource();
            }
            else
            {
                this.ReflowDetector();
            }
        }

        GeometryMaterial MaterialOf(string key, double density)
        {
            GeometryMaterial foreign;
            if (this.foreignMaterials.TryGetValue(key, out foreign))
            {
                GeometryMaterial copy = foreign.Clone();
                copy.Density = density > 0.0 ? density : foreign.Density;
                return copy;
            }

            ComboBox combo = this.materials[key];
            if (combo.SelectedIndex < 0)
            {
                return new GeometryMaterial();
            }

            GeometryMaterialLibrary.Entry entry = (GeometryMaterialLibrary.Entry)combo.Items[combo.SelectedIndex];
            return GeometryMaterialLibrary.Make(entry, density);
        }

        /// <summary>
        /// Открыть библиотеку веществ (E20) и, если её сохранили, пересобрать
        /// ВСЕ списки — не только тот, из которого пришли: правка библиотеки
        /// общая, и вещество могло уехать из одного вида в другой.
        ///
        /// Выбранное запоминается ВЕЩЕСТВОМ, а не номером строки: номера после
        /// правки чужие. Вернуть его берётся тот же `SelectMaterial`, что
        /// работает при открытии геометрии, — и переименованное вещество он
        /// оставит как есть, а список опустошит, вместо того чтобы молча выбрать
        /// первое попавшееся.
        ///
        /// ⛔ Состав из библиотеки берётся ТОЛЬКО у слотов, чьё вещество эта
        /// правка и правда изменила (`A262`). Прежде он брался у всех пяти —
        /// и «ОК», нажатый без единой правки, двигал клеймо сцены, объявляя
        /// посчитанную матрицу устаревшей на пустом месте: у файлов ЛСРМ доли
        /// записаны короче библиотечных (`0.04196` против `0.0419585`), а
        /// отпечатку эта разница неотличима от настоящей. Кого правка
        /// коснулась, решает <see cref="GeometryMaterialLibrary.CompositionChanged"/>
        /// по снимкам библиотеки ДО и ПОСЛЕ окна.
        /// </summary>
        void EditMaterials(string key, GeometryMaterialLibrary.MaterialKind kind)
        {
            Dictionary<string, GeometryMaterial> was =
                new Dictionary<string, GeometryMaterial>(StringComparer.Ordinal);
            foreach (KeyValuePair<string, ComboBox> pair in this.materials)
            {
                was[pair.Key] = this.MaterialOf(pair.Key, this.Get(pair.Key + ".Density"));
            }

            List<GeometryMaterialLibrary.Entry> before = SnapshotMaterials();

            using (GeometryMaterialEditorForm form = new GeometryMaterialEditorForm(kind))
            {
                if (form.ShowDialog(this) != DialogResult.OK)
                {
                    return;
                }
            }

            this.ApplyLibraryEdit(was, before, SnapshotMaterials());
        }

        /// <summary>
        /// Библиотеку правили и сохранили: пересобрать списки и довезти
        /// правленый состав до слотов (<see cref="EditMaterials"/>). Отдельным
        /// методом — чтобы путь после окна проверялся без окна
        /// (`GeometryEditorP150Probe`, `AMBER106`).
        /// </summary>
        void ApplyLibraryEdit(Dictionary<string, GeometryMaterial> was,
                              List<GeometryMaterialLibrary.Entry> before,
                              List<GeometryMaterialLibrary.Entry> after)
        {
            bool sourceTouched = false;
            bool wasLoading = this.loading;
            this.loading = true;
            try
            {
                foreach (KeyValuePair<string, ComboBox> pair in this.materials)
                {
                    pair.Value.Items.Clear();
                    FillMaterialCombo(pair.Value, this.materialKinds[pair.Key]);

                    // Состав из библиотеки — только там, где правка его и
                    // изменила (`A139` живёт, `A262` вылечена): осознанная
                    // правка обязана доехать до геометрии, а нетронутое
                    // вещество обязано остаться СВОИМ, до последнего знака
                    // записи. Отличается ровно этим и от загрузки, и от
                    // прежнего поведения.
                    GeometryMaterial material;
                    was.TryGetValue(pair.Key, out material);
                    bool touched = material != null
                        && GeometryMaterialLibrary.CompositionChanged(material.Name, before, after);
                    this.SelectMaterial(pair.Key, material, !touched);
                    if (touched && pair.Key == "Source")
                    {
                        sourceTouched = true;
                    }
                }

                // (`AMBER282`) Списки слоёв защиты — тем же ходом (`A262`): состав из
                // библиотеки только у вещества, которое правка тронула.
                foreach (ShieldLayerRow layer in this.shieldLayerRows)
                {
                    double density;
                    double.TryParse((layer.Density.Text ?? "").Trim().Replace(',', '.'), NumberStyles.Float,
                                    CultureInfo.InvariantCulture, out density);
                    GeometryMaterial current = this.LayerMaterial(layer, density);
                    layer.Material.Items.Clear();
                    FillMaterialCombo(layer.Material, GeometryMaterialLibrary.MaterialKind.Cladding);
                    bool touched = GeometryMaterialLibrary.CompositionChanged(current.Name, before, after);
                    this.SelectLayerMaterial(layer, current);
                    if (touched && layer.Material.SelectedIndex >= 0)
                    {
                        layer.Loaded = null;
                        this.UpdateLayerTip(layer);
                    }
                }
            }
            finally
            {
                this.loading = wasLoading;
            }

            // (`AMBER332`, критик `crit332`) Список «вещество пробы из редактора геометрии» блока «Сопоставление» — те же
            // вещества: перезаполняется тем же ходом, выбор остаётся.
            if (this.gdmlMapping != null)
            {
                this.gdmlMapping.RefillMaterials();
            }

            // Состав правленого вещества мог измениться — а он ХРАНИТСЯ в
            // геометрии, долями элементов, а не именем. Значит, это правка, и
            // «Сохранить» обязана ожить: иначе библиотека уже новая, а в
            // конфигурации прибора остался прежний состав.
            this.RefreshSketch();

            // ⛔ (`AMBER106`, П172 28.09.2026) Вещество пробы задаёт свободный
            // пробег, из которого посчитана полевая сцена (`AMBER94`), — и
            // правка его СОСТАВА в библиотеке такой же вход, как выбор другого
            // вещества в списке (`MaterialChanged`). Прежде путь через «…» шёл
            // под `loading` и сцену не трогал: замер `GeometryEditorP150Probe`
            // — грунт → свинец, глубина 638.6 мм осталась при 551.1 по формуле
            // (4.06 λ вместо 3.5). У обычной пробы `RecomputeScene` молчит сам.
            if (sourceTouched)
            {
                this.RecomputeScene();
            }
        }

        /// <summary>
        /// Снимок действующей библиотеки — СВОИМИ копиями, а не ссылками: после
        /// правки `GeometryMaterialStore` держит уже другой список, а прежние
        /// записи должны пережить окно, иначе сравнивать «до» будет не с чем.
        /// </summary>
        static List<GeometryMaterialLibrary.Entry> SnapshotMaterials()
        {
            List<GeometryMaterialLibrary.Entry> copy = new List<GeometryMaterialLibrary.Entry>();
            foreach (GeometryMaterialLibrary.Entry entry in GeometryMaterialStore.Entries)
            {
                if (entry != null)
                {
                    copy.Add(entry.Clone());
                }
            }

            return copy;
        }

        void MaterialChanged(string key)
        {
            if (this.loading)
            {
                return;
            }

            ComboBox combo = this.materials[key];
            if (combo.SelectedIndex >= 0)
            {
                // Выбор из списка — осознанная замена: вещество из файла с
                // этого момента забыто.
                this.foreignMaterials.Remove(key);
                GeometryMaterialLibrary.Entry entry = (GeometryMaterialLibrary.Entry)combo.Items[combo.SelectedIndex];
                this.Set(key + ".Density", entry.Density);
            }

            this.compositions[key].Text = GeometryMaterialLibrary.Describe(
                this.MaterialOf(key, this.Get(key + ".Density")));
            this.ReflowAfterComposition(key);

            // (`AMBER94`) Вещество пробы задаёт свободный пробег, из которого
            // посчитана полевая сцена.
            if (key == "Source")
            {
                this.RecomputeScene();
            }

            // (`AMBER321`) Вещество кристалла задаёт пресет разрешения.
            if (key == "Crystal")
            {
                this.CrystalMaybeChanged();
            }
        }

        void ValueChanged(object sender, EventArgs e)
        {
            if (this.loading)
            {
                return;
            }

            this.ApplyHoleThrough();

            this.MarkBadValues();
            this.UpdateEquivalent();
            foreach (string key in new[] { "Crystal", "Reflector", "Gap", "MagneticShield", "Cladding", "BeakerWall", "Source" })
            {
                this.compositions[key].Text = GeometryMaterialLibrary.Describe(
                    this.MaterialOf(key, this.Get(key + ".Density")));
            }

            // Состав — тоже AutoSize: у сложного вещества он переносится, и
            // строка под ним обрезалась бы краем панели.
            this.ReflowDetector();
            this.ReflowSource();

            this.UpdateSceneHint("");
            this.RefreshSketch();
        }

        void UpdateEquivalent()
        {
            double d = GeometryWriter.EquivalentDiameter(this.Get("CrystalBoxX"), this.Get("CrystalBoxY"));
            // Диаметр — в миллиметрах, как и поля рядом. Объём кристалла
            // остаётся в см³: так его называют в паспорте детектора, и 16.2 см³
            // читаются, а 16200 мм³ — нет.
            double volume = this.Get("CrystalBoxX") * this.Get("CrystalBoxY") * this.Get("CrystalBoxZ")
                            / (GeometryModel.MmPerCm * GeometryModel.MmPerCm * GeometryModel.MmPerCm);
            this.equivalentLabel.Text = string.Format(CultureInfo.InvariantCulture,
                Resources.GeometryEditorEquivalent, d, volume);

            // Подпись AutoSize и в русском переносится на вторую строку: панель
            // размеров от этого выше, а обвязка с веществами под ней — ниже.
            this.ReflowDetector();
        }

        /// <summary>
        /// Подставить готовый детектор — вшитый или свой шаблон. Меняется
        /// ТОЛЬКО детектор: источник остаётся тот, что выбран на своей вкладке
        /// — один и тот же кристалл меряют и в маринелли, и точечным
        /// источником.
        ///
        /// ⛔ Список ПОМНИТ выбранный (`AMBER24`, решение Amber 13.09.2026
        /// вопросником: «Список помнит выбранный»). До этого он возвращался к
        /// приглашению («это действие, а не состояние»); теперь выбранная
        /// строка — то, что перепишет «Сохранить» и снимет «Удалить», и
        /// стоять она обязана. Что имя «лжёт», как только тронуто поле, —
        /// цена решения, и она названа.
        /// </summary>
        void PresetChanged(object sender, EventArgs e)
        {
            if (this.loading)
            {
                return;
            }

            this.UpdateTemplateButtons();
            if (this.presetCombo.SelectedIndex <= 0)
            {
                return;
            }

            GeometryPresets.Preset preset = this.presetCombo.SelectedItem as GeometryPresets.Preset;
            GeometryTemplate own = this.SelectedOwnTemplate;
            if (preset == null && own == null)
            {
                return;
            }

            this.ApplyTemplatePart(g =>
            {
                if (preset != null)
                {
                    preset.Apply(g);
                }
                else
                {
                    own.Apply(g);
                }
            });

            // (`AMBER321`) Шаблон детектора задаёт и разрешение — число ЕГО кристалла:
            // «шаблон», а не «задано человеком», и смена вещества после него ставит пресет
            // нового вещества. Ноль шаблона (у «Atom Spectra Pro 40x40» — нарочно) остаётся нулём.
            this.fwhmSource = GeometryFwhmOrigin.Template;
            this.fwhmCrystalName = this.CurrentCrystalName();
        }

        /// <summary>
        /// Наложить шаблон — детектора или образца — на то, что сейчас в полях,
        /// и показать итог. Один ход на оба списка: правила «нечитаемое поле,
        /// которого шаблон не касается, остаётся набранным» и «сцена — из
        /// детектора» у них общие, и двумя копиями они разошлись бы.
        /// </summary>
        void ApplyTemplatePart(Action<GeometryModel> apply)
        {
            // (`AMBER201`, Р4, мелочь 8.9) Нечитаемое поле, которого шаблон НЕ
            // касается, остаётся тем, что набрано. Прежде `BuildModel` читал его
            // нулём, загрузка модели писала «0» в поле, и опечатка в расстоянии
            // до пробы молча становилась нулём при выборе детектора — красная
            // подсветка снималась вместе с ней.
            Dictionary<string, string> unread = new Dictionary<string, string>();
            foreach (FieldMap field in Map)
            {
                TextBox box;
                double ignored;
                if (this.fields.TryGetValue(field.Key, out box)
                    && !string.IsNullOrWhiteSpace(box.Text) && !this.TryGet(field.Key, out ignored))
                {
                    unread[field.Key] = box.Text;
                }
            }

            GeometryModel g = this.BuildModel();
            GeometryModel built = g.Clone();
            apply(g);

            this.model = g;
            this.LoadFromModel();

            // Сцена считается ИЗ ДЕТЕКТОРА, а пресет его целиком и подменяет
            // (E32): без пересчёта в полях остались бы размеры от прежнего
            // прибора — молча, и это худший вид ошибки. (`AMBER230`) У шаблона
            // образца с полевой сценой — то же: её размеры, снятые при другом
            // приборе, пересчитываются по нынешнему, как при выборе строки
            // списка типов источника.
            this.RecomputeScene();

            if (unread.Count > 0)
            {
                this.loading = true;
                try
                {
                    foreach (FieldMap field in Map)
                    {
                        string text;
                        TextBox box;
                        // Шаблон поле тронул — в нём его число, набранное уходит.
                        if (unread.TryGetValue(field.Key, out text)
                            && field.Read(built).Equals(field.Read(this.model))
                            && this.fields.TryGetValue(field.Key, out box))
                        {
                            box.Text = text;
                        }
                    }
                }
                finally
                {
                    this.loading = false;
                }

                this.MarkBadValues();
                this.RefreshSketch();
            }
        }

        // ------------------------------------------------------------------
        // Свои шаблоны детектора (`AMBER24`)
        // ------------------------------------------------------------------

        /// <summary>
        /// Строка списка со СВОИМ шаблоном. Своя обёртка, а не сам шаблон:
        /// в одном списке со вшитыми свой обязан быть отличим на глаз (решение
        /// Amber 13.09.2026), и пометка «(свой)» ставится здесь, а не в имени
        /// файла — имя в файле остаётся тем, что набрал человек.
        /// </summary>
        sealed class OwnTemplateRow
        {
            public GeometryTemplate Template;

            public override string ToString()
            {
                return string.Format(CultureInfo.InvariantCulture,
                                     Resources.GeometryEditorTemplateOwn, this.Template.Name);
            }
        }

        Button TemplateButton(Control parent, ref int left, string text, string tip)
        {
            Button button = new Button
            {
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                MinimumSize = new Size(72, TemplateButtonHeight),
                Location = new Point(left, TemplateButtonsTop),
                Text = text,
                UseVisualStyleBackColor = true,
            };
            // Ширину меряем сами, той же меркой, что и AutoSize: кнопка
            // ставится ДО разметки, а следующая встаёт от её правого края.
            Size want = button.GetPreferredSize(Size.Empty);
            button.Size = new Size(Math.Max(button.MinimumSize.Width, want.Width), TemplateButtonHeight);
            this.fieldTips.SetToolTip(button, AppUi.WrapTip(tip));
            parent.Controls.Add(button);
            left = button.Right + 6;
            return button;
        }

        /// <summary>
        /// Свой шаблон, выбранный в списке; null — выбрана подсказка или
        /// вшитый.
        /// </summary>
        public GeometryTemplate SelectedOwnTemplate
        {
            get
            {
                OwnTemplateRow row = this.presetCombo != null
                    ? this.presetCombo.SelectedItem as OwnTemplateRow : null;
                return row != null ? row.Template : null;
            }
        }

        /// <summary>
        /// Вшитый детектор, выбранный в списке; null — подсказка или свой.
        /// </summary>
        public GeometryPresets.Preset SelectedBuiltinPreset
        {
            get
            {
                return this.presetCombo != null
                    ? this.presetCombo.SelectedItem as GeometryPresets.Preset : null;
            }
        }

        /// <summary>
        /// Имена строк списка по порядку — как их видит человек (для проб).
        /// </summary>
        public List<string> PresetRowTexts()
        {
            List<string> list = new List<string>();
            foreach (object item in this.presetCombo.Items)
            {
                list.Add(item.ToString());
            }

            return list;
        }

        /// <summary>
        /// Пересобрать список: подсказка, вшитые, потом свои (в порядке файла).
        /// <paramref name="select"/> — что оставить выбранным (свой шаблон);
        /// null — подсказку. Смена строки здесь — не действие: шаблон не
        /// накладывается, только кнопки обновляются.
        /// </summary>
        void RefreshPresetList(GeometryTemplate select)
        {
            bool wasLoading = this.loading;
            this.loading = true;
            try
            {
                this.presetCombo.Items.Clear();
                this.presetCombo.Items.Add(Resources.GeometryEditorPresetPrompt);
                foreach (GeometryPresets.Preset preset in GeometryPresets.Items)
                {
                    this.presetCombo.Items.Add(preset);
                }

                int selected = 0;
                foreach (GeometryTemplate t in GeometryTemplateStore.Items)
                {
                    int i = this.presetCombo.Items.Add(new OwnTemplateRow { Template = t });
                    if (ReferenceEquals(t, select))
                    {
                        selected = i;
                    }
                }

                this.presetCombo.SelectedIndex = selected;
            }
            finally
            {
                this.loading = wasLoading;
            }

            this.UpdateTemplateButtons();
        }

        /// <summary>Встать на строку списка, ничего не накладывая.</summary>
        void SelectPresetRow(int index)
        {
            if (this.presetCombo == null || index < 0 || index >= this.presetCombo.Items.Count)
            {
                return;
            }

            bool wasLoading = this.loading;
            this.loading = true;
            try
            {
                this.presetCombo.SelectedIndex = index;
            }
            finally
            {
                this.loading = wasLoading;
            }

            this.UpdateTemplateButtons();
        }

        /// <summary>
        /// Выбрать строку списка ПО ИМЕНИ шаблона (свой или вшитый) — и
        /// наложить его, как выбором руками. false — такой строки нет.
        /// Для проб: щелчок по списку без окна не послать.
        /// </summary>
        public bool SelectPresetByName(string name)
        {
            for (int i = 1; i < this.presetCombo.Items.Count; i++)
            {
                object item = this.presetCombo.Items[i];
                GeometryPresets.Preset preset = item as GeometryPresets.Preset;
                OwnTemplateRow row = item as OwnTemplateRow;
                string itemName = preset != null ? preset.Name : row != null ? row.Template.Name : null;
                if (string.Equals(itemName, name, StringComparison.OrdinalIgnoreCase))
                {
                    if (this.presetCombo.SelectedIndex == i)
                    {
                        // Та же строка второй раз события не даёт — наложить
                        // руками, как сделал бы выбор.
                        this.PresetChanged(this.presetCombo, EventArgs.Empty);
                    }
                    else
                    {
                        this.presetCombo.SelectedIndex = i;
                    }

                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// «Сохранить» и «Удалить» живут только на СВОЁМ шаблоне; «Клонировать»
        /// — всегда: она берёт текущие поля, и от чего они — от вшитого, от
        /// своего или набраны руками — ей всё равно.
        /// </summary>
        void UpdateTemplateButtons()
        {
            if (this.templateSaveButton == null)
            {
                return;
            }

            bool own = this.SelectedOwnTemplate != null;
            this.templateSaveButton.Enabled = own;
            this.templateDeleteButton.Enabled = own;
            this.templateCloneButton.Enabled = true;
        }

        /// <summary>Причина отказа шаблонов — окном в приложении, строкой без окон.</summary>
        static void RefuseTemplate(string text)
        {
            AppUi.Report(text, Resources.GeometryEditorTitle, MessageBoxIcon.Warning);
        }

        /// <summary>
        /// Текущие поля детектора — годной моделью, или null с уже названной
        /// причиной: шаблон из нечитаемого числа сохранял бы ноль на месте
        /// опечатки, как когда-то расчёт.
        /// </summary>
        GeometryModel CurrentForTemplate()
        {
            if (!this.MarkBadValues())
            {
                RefuseTemplate(Resources.GeometryEditorErrorNumber);
                return null;
            }

            return this.BuildModel();
        }

        /// <summary>
        /// Файл шаблонов не прочитан — писать поверх него нельзя: человек
        /// потерял бы то, что там лежит, а он его даже не видел.
        /// </summary>
        bool TemplateFileReadable()
        {
            return TemplateFileReadable(GeometryTemplateStore.LoadError,
                                        Resources.GeometryEditorTemplateLoadError);
        }

        /// <param name="error">Причина, по которой файл не прочитан; пусто — прочитан.</param>
        /// <param name="format">Текст отказа своего списка — детектора или образца.</param>
        static bool TemplateFileReadable(string error, string format)
        {
            if (string.IsNullOrEmpty(error))
            {
                return true;
            }

            RefuseTemplate(string.Format(CultureInfo.InvariantCulture, format, error));
            return false;
        }

        /// <summary>Имя не годится — назвать почему; true — годится.</summary>
        static bool TemplateNameFree(string name, GeometryTemplate except)
        {
            return TemplateNameFree(name, GeometryTemplateStore.NameConflict(name, except));
        }

        /// <summary>
        /// То же по уже найденному разряду отказа — общее у шаблонов детектора и
        /// образца: тексты «пустое» и «занято своим» у них одни.
        /// </summary>
        static bool TemplateNameFree(string name, GeometryTemplateStore.NameProblem problem)
        {
            switch (problem)
            {
                case GeometryTemplateStore.NameProblem.Empty:
                    RefuseTemplate(Resources.GeometryEditorTemplateNameEmpty);
                    return false;
                case GeometryTemplateStore.NameProblem.Builtin:
                    RefuseTemplate(string.Format(CultureInfo.InvariantCulture,
                                                 Resources.GeometryEditorTemplateNameBuiltin, name));
                    return false;
                case GeometryTemplateStore.NameProblem.Taken:
                    RefuseTemplate(string.Format(CultureInfo.InvariantCulture,
                                                 Resources.GeometryEditorTemplateNameTaken, name));
                    return false;
                default:
                    return true;
            }
        }

        /// <summary>
        /// «Сохранить»: переписать выбранный СВОЙ шаблон текущими полями
        /// детектора. false — отказ, причина уже названа. На вшитом и на
        /// подсказке — отказ без окна: кнопка там неактивна, а прямой вызов
        /// (проба) получает false.
        /// </summary>
        public bool SaveTemplate()
        {
            GeometryTemplate own = this.SelectedOwnTemplate;
            if (own == null || !this.TemplateFileReadable())
            {
                return false;
            }

            GeometryModel g = this.CurrentForTemplate();
            if (g == null)
            {
                return false;
            }

            try
            {
                GeometryTemplateStore.Replace(own, g);
            }
            catch (Exception e)
            {
                RefuseTemplate(string.Format(CultureInfo.InvariantCulture,
                                             Resources.GeometryEditorTemplateWriteError, e.Message));
                return false;
            }

            return true;
        }

        /// <summary>
        /// «Клонировать»: новый свой шаблон из ТЕКУЩИХ полей детектора с
        /// именем из диалога; работает и от вшитого, и от подсказки. Новый
        /// становится выбранным — его и перепишет следующее «Сохранить».
        /// false — отказ (пустое имя, имя вшитого или своего, не записалось),
        /// причина названа.
        /// </summary>
        public bool CloneTemplate()
        {
            if (!this.TemplateFileReadable())
            {
                return false;
            }

            GeometryModel g = this.CurrentForTemplate();
            if (g == null)
            {
                return false;
            }

            // Подсказка имени — свободная: от выбранной строки, чтобы
            // «Клонировать» на RadiaCode-101 предложил «RadiaCode-101 2», а не
            // имя, которое тут же отвергнется как вшитое.
            GeometryPresets.Preset preset = this.SelectedBuiltinPreset;
            GeometryTemplate own = this.SelectedOwnTemplate;
            string sample = preset != null ? preset.Name : own != null ? own.Name : "";
            string name = this.AskTemplateName(GeometryTemplateStore.FreeName(sample));
            if (string.IsNullOrEmpty(name))
            {
                return false;                         // отказ человека — не беда
            }

            name = name.Trim();
            if (!TemplateNameFree(name, null))
            {
                return false;
            }

            GeometryTemplate added;
            try
            {
                added = GeometryTemplateStore.Add(name, g);
            }
            catch (Exception e)
            {
                RefuseTemplate(string.Format(CultureInfo.InvariantCulture,
                                             Resources.GeometryEditorTemplateWriteError, e.Message));
                return false;
            }

            this.RefreshPresetList(added);
            return true;
        }

        /// <summary>
        /// «Удалить»: снять выбранный СВОЙ шаблон, с подтверждением; после —
        /// подсказка. Поля детектора не трогаются: удалён шаблон, а не
        /// геометрия. false — не свой, отказ человека или не записалось.
        /// </summary>
        public bool DeleteTemplate()
        {
            GeometryTemplate own = this.SelectedOwnTemplate;
            if (own == null || !this.TemplateFileReadable())
            {
                return false;
            }

            if (!this.ConfirmTemplateDelete(own.Name))
            {
                return false;
            }

            try
            {
                GeometryTemplateStore.Remove(own);
            }
            catch (Exception e)
            {
                RefuseTemplate(string.Format(CultureInfo.InvariantCulture,
                                             Resources.GeometryEditorTemplateWriteError, e.Message));
                return false;
            }

            this.RefreshPresetList(null);
            return true;
        }

        string AskTemplateName(string proposed)
        {
            return this.AskTemplateName(proposed, Resources.GeometryEditorTemplateNameTitle);
        }

        /// <param name="title">Заголовок окна — шаблон детектора или образца.</param>
        string AskTemplateName(string proposed, string title)
        {
            if (this.TemplateNamePrompt != null)
            {
                return this.TemplateNamePrompt(proposed);
            }

            if (!AppUi.HasWindows)
            {
                throw new InvalidOperationException(
                    "BecqMoni: " + title
                    + " — спросить имя шаблона без окон некому; проба обязана подменить TemplateNamePrompt.");
            }

            return DeviceConfigForm.AskName(this, title, proposed);
        }

        bool ConfirmTemplateDelete(string name)
        {
            return this.ConfirmTemplateDelete(name, Resources.GeometryEditorTemplateDeleteConfirm);
        }

        /// <param name="format">Вопрос — об удалении шаблона детектора или образца.</param>
        bool ConfirmTemplateDelete(string name, string format)
        {
            string question = string.Format(CultureInfo.InvariantCulture, format, name);
            if (this.TemplateDeleteConfirm != null)
            {
                return this.TemplateDeleteConfirm(name);
            }

            if (!AppUi.HasWindows)
            {
                throw new InvalidOperationException(
                    "BecqMoni: " + question
                    + " — ответить без окон некому; проба обязана подменить TemplateDeleteConfirm.");
            }

            return MessageBox.Show(this, question, Resources.ConfirmationDialogTitle,
                                   MessageBoxButtons.OKCancel, MessageBoxIcon.Exclamation)
                   == DialogResult.OK;
        }

        // ------------------------------------------------------------------
        // Свои шаблоны образца (`AMBER230`)
        // ------------------------------------------------------------------

        /// <summary>
        /// Подставить свой шаблон образца: меняется ТОЛЬКО вкладка источника,
        /// детектор остаётся тем, что стоит, — зеркало <see cref="PresetChanged"/>.
        /// Список, как и детекторный, помнит выбранную строку: её перепишет
        /// «Сохранить» и снимет «Удалить».
        /// </summary>
        void SampleChanged(object sender, EventArgs e)
        {
            if (this.loading)
            {
                return;
            }

            this.UpdateSampleButtons();
            SampleTemplate own = this.SelectedSampleTemplate;
            if (own == null)
            {
                return;
            }

            this.ApplyTemplatePart(own.Apply);
        }

        /// <summary>Свой шаблон образца, выбранный в списке; null — подсказка.</summary>
        public SampleTemplate SelectedSampleTemplate
        {
            get
            {
                return this.sampleCombo != null
                    ? this.sampleCombo.SelectedItem as SampleTemplate : null;
            }
        }

        /// <summary>Имена строк списка образцов по порядку — как их видит человек (для проб).</summary>
        public List<string> SampleRowTexts()
        {
            List<string> list = new List<string>();
            foreach (object item in this.sampleCombo.Items)
            {
                list.Add(item.ToString());
            }

            return list;
        }

        /// <summary>
        /// Пересобрать список: подсказка, потом свои (в порядке файла). Пометки
        /// «(свой)» нет: вшитых образцов нет (решение Amber «Только свои»), и
        /// отличать свой здесь не от чего. Смена строки — не действие.
        /// </summary>
        void RefreshSampleList(SampleTemplate select)
        {
            bool wasLoading = this.loading;
            this.loading = true;
            try
            {
                this.sampleCombo.Items.Clear();
                this.sampleCombo.Items.Add(Resources.GeometryEditorPresetPrompt);
                int selected = 0;
                foreach (SampleTemplate t in SampleTemplateStore.Items)
                {
                    int i = this.sampleCombo.Items.Add(t);
                    if (ReferenceEquals(t, select))
                    {
                        selected = i;
                    }
                }

                this.sampleCombo.SelectedIndex = selected;
            }
            finally
            {
                this.loading = wasLoading;
            }

            this.UpdateSampleButtons();
        }

        /// <summary>Встать на строку списка образцов, ничего не накладывая.</summary>
        void SelectSampleRow(int index)
        {
            if (this.sampleCombo == null || index < 0 || index >= this.sampleCombo.Items.Count)
            {
                return;
            }

            bool wasLoading = this.loading;
            this.loading = true;
            try
            {
                this.sampleCombo.SelectedIndex = index;
            }
            finally
            {
                this.loading = wasLoading;
            }

            this.UpdateSampleButtons();
        }

        /// <summary>
        /// Выбрать свой шаблон образца ПО ИМЕНИ — и наложить его, как выбором
        /// руками. false — такой строки нет. Для проб.
        /// </summary>
        public bool SelectSampleByName(string name)
        {
            for (int i = 1; i < this.sampleCombo.Items.Count; i++)
            {
                SampleTemplate t = this.sampleCombo.Items[i] as SampleTemplate;
                if (t != null && string.Equals(t.Name, name, StringComparison.OrdinalIgnoreCase))
                {
                    if (this.sampleCombo.SelectedIndex == i)
                    {
                        this.SampleChanged(this.sampleCombo, EventArgs.Empty);
                    }
                    else
                    {
                        this.sampleCombo.SelectedIndex = i;
                    }

                    return true;
                }
            }

            return false;
        }

        /// <summary>«Сохранить» и «Удалить» — только на своём; «Клонировать» — всегда.</summary>
        void UpdateSampleButtons()
        {
            if (this.sampleSaveButton == null)
            {
                return;
            }

            bool own = this.SelectedSampleTemplate != null;
            this.sampleSaveButton.Enabled = own;
            this.sampleDeleteButton.Enabled = own;
            this.sampleCloneButton.Enabled = true;
        }

        bool SampleFileReadable()
        {
            return TemplateFileReadable(SampleTemplateStore.LoadError,
                                        Resources.GeometryEditorSampleTemplateLoadError);
        }

        /// <summary>
        /// «Сохранить»: переписать выбранный свой шаблон текущими полями
        /// источника. false — отказ, причина названа; на подсказке — без окна.
        /// </summary>
        public bool SaveSampleTemplate()
        {
            SampleTemplate own = this.SelectedSampleTemplate;
            if (own == null || !this.SampleFileReadable())
            {
                return false;
            }

            GeometryModel g = this.CurrentForTemplate();
            if (g == null)
            {
                return false;
            }

            try
            {
                SampleTemplateStore.Replace(own, g);
            }
            catch (Exception e)
            {
                RefuseTemplate(string.Format(CultureInfo.InvariantCulture,
                                             Resources.GeometryEditorSampleTemplateWriteError, e.Message));
                return false;
            }

            return true;
        }

        /// <summary>
        /// «Клонировать»: новый свой шаблон из ТЕКУЩИХ полей источника с
        /// именем из диалога; новый становится выбранным. false — отказ.
        /// </summary>
        public bool CloneSampleTemplate()
        {
            if (!this.SampleFileReadable())
            {
                return false;
            }

            GeometryModel g = this.CurrentForTemplate();
            if (g == null)
            {
                return false;
            }

            // Подсказка имени — от выбранного своего, а без него — от типа
            // источника («Маринелли»): имя «sample» человеку ничего не скажет.
            SampleTemplate own = this.SelectedSampleTemplate;
            string stem = own != null ? own.Name
                        : this.sourceTypeCombo.SelectedItem != null ? this.sourceTypeCombo.SelectedItem.ToString() : "";
            string name = this.AskTemplateName(SampleTemplateStore.FreeName(stem),
                                               Resources.GeometryEditorSampleTemplateNameTitle);
            if (string.IsNullOrEmpty(name))
            {
                return false;                         // отказ человека — не беда
            }

            name = name.Trim();
            if (!TemplateNameFree(name, SampleTemplateStore.NameConflict(name, null)))
            {
                return false;
            }

            SampleTemplate added;
            try
            {
                added = SampleTemplateStore.Add(name, g);
            }
            catch (Exception e)
            {
                RefuseTemplate(string.Format(CultureInfo.InvariantCulture,
                                             Resources.GeometryEditorSampleTemplateWriteError, e.Message));
                return false;
            }

            this.RefreshSampleList(added);
            return true;
        }

        /// <summary>
        /// «Удалить»: снять выбранный свой шаблон, с подтверждением; после —
        /// подсказка. Поля источника не трогаются: удалён шаблон, а не геометрия.
        /// </summary>
        public bool DeleteSampleTemplate()
        {
            SampleTemplate own = this.SelectedSampleTemplate;
            if (own == null || !this.SampleFileReadable())
            {
                return false;
            }

            if (!this.ConfirmTemplateDelete(own.Name, Resources.GeometryEditorSampleTemplateDeleteConfirm))
            {
                return false;
            }

            try
            {
                SampleTemplateStore.Remove(own);
            }
            catch (Exception e)
            {
                RefuseTemplate(string.Format(CultureInfo.InvariantCulture,
                                             Resources.GeometryEditorSampleTemplateWriteError, e.Message));
                return false;
            }

            this.RefreshSampleList(null);
            return true;
        }

        /// <summary>
        /// Строка под списком сцен: из чего сложились размеры и во что это
        /// обошлось. Молчит, пока сцену не выбрали, — рассказывать про
        /// свободный пробег у банки с водой незачем; зато после выбора идёт за
        /// полями, чтобы не остаться числами, которых в полях уже нет.
        /// </summary>
        void UpdateSceneHint(string substituted)
        {
            if (this.sceneLabel == null)
            {
                return;
            }

            // (остаток `AMBER102`, П172 28.09.2026; решение Amber 28.09.2026
            // «приписка на экране + подсказка «ISO»») У ПРОБЫ строка говорит,
            // для чего годится эта кривая: мощность дозы по ней — для пробы в
            // этой геометрии, а фон (поле со всех сторон) по ней занижен
            // (A_точки/A_ISO 1.10 на 662 кэВ … 2.6 на 20 кэВ) — для фона нужна
            // своя кривая со сценой ISO. Та же мысль, что приписка П165 у
            // строки дозы «(по геометрии пробы; для фона — сцена ISO)», но
            // здесь — там, где кривую заводят.
            int kind = this.sourceTypeCombo != null ? this.sourceTypeCombo.SelectedIndex : -1;
            if (kind >= 0 && kind < SourceKinds.Length && SourceKinds[kind].Value == GeometrySceneKind.None)
            {
                this.sceneLabel.Text = Resources.GeometryEditorSceneIsoHint;
                return;
            }

            if (!this.sceneShown)
            {
                this.sceneLabel.Text = "";
                return;
            }

            GeometryModel g = this.BuildModel();

            // (`AMBER13` (б)) У поля ни пробега, ни пробы: строка говорит,
            // ЧТО считается — эффективная площадь в см², — и что радиус
            // ответа не меняет; без неё число в см² на месте долей читалось
            // бы как ошибка.
            if (g.Scene == GeometrySceneKind.Iso)
            {
                this.sceneLabel.Text = string.Format(CultureInfo.InvariantCulture,
                    Resources.GeometryEditorSceneIso, g.FieldRadius / GeometryModel.MmPerCm,
                    GeometryScenes.MinFieldRadiusMm(g) / GeometryModel.MmPerCm,
                    GeometryScenes.MaxFieldRadiusMm / GeometryModel.MmPerCm);
                return;
            }

            double mfp = GeometryScenes.MeanFreePathMm(g.Source, this.sceneEnergyKev);
            double volume = GeometryScenes.SampleVolumeCm3(g);
            double mass = volume * (g.Source != null ? g.Source.Density : 0.0);
            string text = string.Format(CultureInfo.InvariantCulture, Resources.GeometryEditorScene,
                                        mfp / GeometryModel.MmPerCm, this.sceneEnergyKev,
                                        volume / 1000.0, mass / 1000.0);
            if (substituted.Length > 0)
            {
                text += string.Format(CultureInfo.InvariantCulture,
                                      Resources.GeometryEditorSceneMaterial, substituted);
            }

            this.sceneLabel.Text = text;
        }

        /// <summary>Показывать ли строку про сцену — см. UpdateSceneHint.</summary>
        bool sceneShown;

        /// <summary>Идёт пересчёт сцены — сторож против рекурсии.</summary>
        bool applyingScene;

        /// <summary>
        /// ⛔ (`AMBER274`, полоса `f8diag` 02.11.2026) ВОЗВРАТ ИЗ ПОЛЕВОЙ СЦЕНЫ К СОСУДУ НЕ
        /// ПЕРЕНОСИТ РАЗМЕРЫ СЦЕНЫ В СОСУД. Поля сосуда и сцены — одни и те же
        /// (`BeakerDiameter` у цилиндра и у «на земле», поля маринелли у «в лунке»,
        /// `PointDistance` у точки и у поля ISO), и формула сцены
        /// (<see cref="GeometryScenes.Apply"/>) их переписывает. Обратного хода не было с
        /// `E27` (16.08.2026): цилиндр 70×20 → «на земле» → «цилиндр» давал «сосуд»
        /// Ø 3719.8 × 881.9 мм грунта без стенок и без зазора (RC-103, верх 3000 кэВ; замер
        /// `GeometrySceneReturnProbeF8`, так же на снимке до Э1), проверка
        /// <see cref="Validate"/> его пропускала, и кривая считалась по такой «пробе» молча, а
        /// набранные человеком размеры сосуда терялись. Теперь при выборе сцены человеком
        /// поля, которые она переписывает, запоминаются (<see cref="vesselBeforeScene"/>), и
        /// при выборе человеком сосуда возвращаются; своих чисел нет (геометрию открыли
        /// сценой, сцену принёс шаблон) — встают числа заготовки <see cref="Blank"/>.
        /// Вещество пробы, подменённое сцене грунтом (<see cref="GeometryScenes.EnsureSample"/>,
        /// только у газовой пробы, и сказано на экране), не возвращается.
        /// </summary>
        readonly Dictionary<string, string> vesselBeforeScene = new Dictionary<string, string>(StringComparer.Ordinal);

        /// <summary>(`f8diag`) Поля, в которых сейчас стоят числа полевой сцены.</summary>
        readonly HashSet<string> sceneWritten = new HashSet<string>(StringComparer.Ordinal);

        /// <summary>(`f8diag`) Вид съёмки строки списка, показанной до нынешней смены.</summary>
        GeometrySceneKind shownScene = GeometrySceneKind.None;

        /// <summary>
        /// (`f8diag`) Поля, которые переписывает формула сцены — ровно присваивания
        /// <c>GeometryScenes.Ground</c> / <c>Borehole</c> / <c>Iso</c> (радиус поля ISO —
        /// своё поле сцены, у сосуда его нет). Новое присваивание там — строка здесь.
        /// </summary>
        static string[] SceneFields(GeometrySceneKind scene)
        {
            switch (scene)
            {
                case GeometrySceneKind.Ground:
                    return new[]
                    {
                        "BeakerToDetectorDistance", "BeakerSideWallThickness", "BeakerEndWallThickness",
                        "BeakerFarEndWallThickness", "SourceHeight", "BeakerDiameter", "BeakerHeight",
                    };

                case GeometrySceneKind.Borehole:
                    return new[]
                    {
                        "MarinelliHoleDiameter", "MarinelliToDetectorDistance", "MarinelliHoleHeight",
                        "MarinelliSourceHeight", "MarinelliBeakerDiameter", "MarinelliBeakerHeight",
                        "MarinelliSideThickness", "MarinelliEndWallThickness", "MarinelliHoleSideThickness",
                        "MarinelliHoleEndWallThickness",
                    };

                case GeometrySceneKind.Iso:
                    return new[] { "PointDistance" };

                default:
                    return new string[0];
            }
        }

        /// <summary>
        /// (`f8diag`) Сцена сейчас перепишет свои поля: отметить их, а при выборе ЧЕЛОВЕКОМ
        /// (<paramref name="remember"/>) — запомнить, что в них стояло до первой записи сцены.
        /// Уже отмеченное не перезапоминается: в нём число сцены, а не сосуда.
        /// </summary>
        void NoteSceneFields(GeometrySceneKind scene, bool remember)
        {
            foreach (string key in SceneFields(scene))
            {
                TextBox box;
                if (this.sceneWritten.Add(key) && remember && this.fields.TryGetValue(key, out box))
                {
                    this.vesselBeforeScene[key] = box.Text;
                }
            }
        }

        /// <summary>
        /// (`f8diag`) Человек ушёл из полевой сцены к сосуду: поля, переписанные сценой, —
        /// обратно (запомненное или число заготовки).
        /// </summary>
        void RestoreVesselFields()
        {
            if (this.sceneWritten.Count == 0)
            {
                return;
            }

            GeometryModel blank = Blank();
            this.loading = true;
            try
            {
                foreach (string key in this.sceneWritten)
                {
                    string text;
                    if (!this.vesselBeforeScene.TryGetValue(key, out text))
                    {
                        FieldMap field = Find(key);
                        if (field == null)
                        {
                            continue;
                        }

                        text = field.Read(blank).ToString("G8", CultureInfo.InvariantCulture);
                    }

                    TextBox box;
                    if (this.fields.TryGetValue(key, out box))
                    {
                        box.Text = text;
                    }
                }
            }
            finally
            {
                this.loading = false;
            }

            this.MarkBadValues();
        }

        /// <summary>
        /// Поля ДЕТЕКТОРА, из которых формула считает размеры сцены (E32).
        ///
        /// Список поимённый, а не «все поля»: пересчёт переписывает размеры
        /// ИСТОЧНИКА, и запускать его от правки самого источника значило бы
        /// стирать её на месте. Сюда входит ровно то, что читают
        /// <c>GeometryScenes.DetectorOuterDiameterMm</c> (лунка) и
        /// <c>CrystalHeightAboveSampleMm</c> (радиус на земле).
        /// </summary>
        static readonly string[] SceneDetectorFields =
        {
            "CrystalDiameter", "CrystalHeight",
            "CrystalBoxX", "CrystalBoxY", "CrystalBoxZ",
            "FrontReflectorThickness", "SideReflectorThickness",
            // (`AMBER1`) Зазор — такой же вынос детектора, как обвязка:
            // торцевой углубляет кристалл под корпусом, боковой раздувает
            // поперечник. Обе величины читает `GeometryScenes`, и пропуск их
            // здесь оставил бы сцену посчитанной по прежнему прибору.
            "FrontGapThickness", "SideGapThickness",
            "FrontCladdingThickness", "SideCladdingThickness",
            // (`AMBER323`) Магнитный экран раздувает поперечник, как боковая обвязка.
            "MagneticShieldThickness",
            // (`AMBER94`, П150) Плотность пробы — через свободный пробег; её
            // вещество зовёт пересчёт из `MaterialChanged`, верх энергии — из
            // `SetSceneEnergy`. Пробег читают и глубина, и радиус сцены.
            "Source.Density",
        };

        /// <summary>
        /// Пересчитать размеры сцены, если выбран автосчитаемый источник (E32,
        /// задача Amber 17.08.2026).
        ///
        /// Зачем. Формула срабатывала ровно один раз — когда строку выбрали в
        /// списке источников. После этого можно было сменить пресет детектора
        /// или набрать другой кристалл, и сцена оставалась от ПРЕЖНЕГО прибора:
        /// поля заполнены, числа правдоподобны, а посчитаны по чужому детектору.
        ///
        /// ⛔ При ЗАГРУЗКЕ геометрии не зовётся никогда. Сохранённые размеры
        /// принадлежат человеку — он мог поправить их руками, — и пересчёт за
        /// ним при каждом открытии стирал бы правку. Отсюда же и сторож
        /// <c>loading</c>: <c>LoadFromModel</c> сам двигает поля и без него
        /// пересчёт вызывал бы себя без конца.
        /// </summary>
        void RecomputeScene()
        {
            // (П150) `suppressChanged` — идёт `SetModel`: хвост `LoadFromModel`
            // зовёт `ShapeChanged` уже со снятым `loading`, и открытая полевая
            // сцена пересчитывалась, стирая сохранённые размеры (замер
            // `GeometryEditorP150Probe`: Ø 1234.5 → 3075.3 мм при открытии).
            if (this.loading || this.applyingScene || this.suppressChanged)
            {
                return;
            }

            int index = this.sourceTypeCombo.SelectedIndex;
            if (index < 0 || index >= SourceKinds.Length)
            {
                return;
            }

            GeometrySceneKind scene = SourceKinds[index].Value;
            if (scene == GeometrySceneKind.None)
            {
                return;
            }

            // Пересчитывать по недочитанным полям нельзя: на месте опечатки
            // стоял бы ноль, и сцена вышла бы нулевого размера молча.
            if (!this.MarkBadValues())
            {
                return;
            }

            // (`AMBER105`) И по плотности ≤ 0 / веществу без состава: модель
            // подставила бы библиотечную плотность (или пустоту), и сцена
            // посчиталась бы не по тому, что стоит в полях.
            if (this.MaterialProblem(null) != null)
            {
                return;
            }

            this.applyingScene = true;
            try
            {
                GeometryModel g = this.BuildModel();
                g.Scene = scene;
                string substituted = GeometryScenes.Apply(g, this.sceneEnergyKev);
                this.model = g;
                this.sceneShown = true;
                this.LoadFromModel();
                this.UpdateSceneHint(substituted);
            }
            finally
            {
                this.applyingScene = false;
            }

            this.RaiseChanged();
        }

        /// <summary>
        /// Правка поля закончена (фокус ушёл). Пересчёт сцены висит именно здесь,
        /// а не на <c>TextChanged</c>: пересчёт переписывает ВСЕ поля, и на
        /// каждом нажатии клавиши он выдёргивал бы число из-под набирающего.
        /// </summary>
        void FieldLeft(string key)
        {
            this.SetHighlight(null);
            if (Array.IndexOf(SceneDetectorFields, key) >= 0)
            {
                this.RecomputeScene();
            }
        }

        void ShapeChanged(object sender, EventArgs e)
        {
            bool box = this.boxRadio.Checked;
            this.boxSizePanel.Visible = box;
            this.cylinderSizePanel.Visible = !box;
            this.UpdateGapRows(box);
            if (box)
            {
                this.UpdateEquivalent();
            }
            else if (this.facingCombo != null && this.facingCombo.SelectedIndex != 0)
            {
                // Переключились на цилиндр — боковая постановка перестала быть
                // выразимой, и оставлять её выбранной нельзя: сцена собралась бы
                // передней, а в поле стояло бы «сбоку».
                this.facingCombo.SelectedIndex = 0;
            }

            if (this.facingCombo != null)
            {
                this.facingCombo.Enabled = box;
            }

            this.RefreshSketch();

            // Форма кристалла — тоже размер детектора (E32): в лунку брусок
            // входит ДИАГОНАЛЬЮ обвязки, цилиндр — диаметром, и переключение
            // формы меняет поперечник, из которого лунка и посчитана.
            this.RecomputeScene();
        }

        void FacingChanged(object sender, EventArgs e)
        {
            this.RefreshSketch();
            this.ValueChanged(sender, e);

            // (`AMBER64`) СТОРОНА — ТОТ ЖЕ РАЗМЕР ДЕТЕКТОРА, что и форма
            // кристалла (`ShapeChanged` выше), и меняет его СИЛЬНЕЕ: у бруска,
            // повёрнутого к пробе боком, к ней обращена боковая обвязка, а на
            // боках лежит торцевая. У RC-103 (зазор 3.5 мм у торца, 0 с бока)
            // поперечник 29.698 мм против 19.799, и лунка, посчитанная по
            // прежней постановке, остаётся в полях правдоподобными числами от
            // ДРУГОГО прибора. Список `SceneDetectorFields` сюда не достаёт:
            // он сверяется с именем ТЕКСТОВОГО поля в `FieldLeft`, а сторона
            // стоит списком (замер П131 22.09.2026, `SceneFacingProbe` §6).
            this.RecomputeScene();
        }

        void SourceTypeChanged(object sender, EventArgs e)
        {
            int index = this.sourceTypeCombo.SelectedIndex;
            if (index < 0 || index >= SourceKinds.Length)
            {
                return;
            }

            GeometrySourceType type = SourceKinds[index].Key;
            GeometrySceneKind scene = SourceKinds[index].Value;
            // (`f8diag`) Строку выбрал человек — событие списка вне загрузки и пересчёта; хвост
            // `LoadFromModel` зовёт обработчик с пустым отправителем.
            bool byPerson = sender != null && !this.loading && !this.applyingScene && !this.suppressChanged;
            GeometrySceneKind previous = this.shownScene;

            // Выбрали съёмку в поле (E27) — размеры считаются формулой ЗДЕСЬ,
            // при выборе, а не потом: смысл этих двух строк списка ровно в том,
            // что руками такую сцену не набирают. Не при загрузке модели:
            // сохранённые размеры принадлежат человеку, и пересчитывать их за
            // ним значило бы стирать правку при каждом открытии.
            if (scene != GeometrySceneKind.None && !this.loading && !this.applyingScene
                && !this.suppressChanged)
            {
                // (`f8diag`) Размеры сосуда, которые сцена сейчас перепишет, — запомнить.
                this.NoteSceneFields(scene, byPerson);

                // Сторож против рекурсии: LoadFromModel в конце сам зовёт этот
                // обработчик, и без него пересчёт вызывал бы сам себя без конца.
                this.applyingScene = true;
                try
                {
                    GeometryModel g = this.BuildModel();
                    g.Scene = scene;
                    string substituted = GeometryScenes.Apply(g, this.sceneEnergyKev);
                    this.model = g;
                    this.sceneShown = true;
                    this.LoadFromModel();
                    this.UpdateSceneHint(substituted);
                }
                finally
                {
                    this.applyingScene = false;
                }

                return;
            }

            // (`f8diag`) Человек ушёл из полевой сцены к сосуду — размеры сцены в сосуд не
            // переезжают. Сосуд показан — числа в полях его; сцена показана (открыта,
            // принесена шаблоном) — её поля отмечаются, запомнить из них нечего.
            if (scene == GeometrySceneKind.None && byPerson && previous != GeometrySceneKind.None)
            {
                this.RestoreVesselFields();
            }

            if (scene == GeometrySceneKind.None)
            {
                this.sceneWritten.Clear();
                this.vesselBeforeScene.Clear();
            }
            else
            {
                this.NoteSceneFields(scene, false);
            }

            this.shownScene = scene;
            this.model.Scene = scene;
            this.pointPanel.Visible = type == GeometrySourceType.Point;
            this.cylinderPanel.Visible = type == GeometrySourceType.Cylinder;
            this.marinelliPanel.Visible = type == GeometrySourceType.Marinelli;
            this.boxPanel.Visible = type == GeometrySourceType.Box;

            this.ApplySceneFields(scene);

            // Вещества подтягиваются под видимый набор полей: стенка сосуда у
            // точечного источника не спрашивается вовсе, но само вещество пробы
            // нужно всегда. Какая панель показана, `ReflowSource` спрашивает у
            // того же списка — второй копии этого выбора здесь не держим.
            this.ReflowSource();

            this.UpdateSceneHint("");
            this.RefreshSketch();
        }

        /// <summary>
        /// Какие поля источника показывать и как их называть при съёмке в поле
        /// (E27, замечание Amber: «сосуда здесь нет как такового»).
        ///
        /// У прибора на земле и в лунке СОСУДА НЕТ: стенки нулевые, и строки про
        /// них — не «нули по умолчанию», а вопрос ни о чём. Снимаются и они, и
        /// строка вещества стенки, а оставшиеся размеры называются своими
        /// именами: сцена, грунт, лунка — а не «сосуд» и «колодец».
        ///
        /// Само ВЕЩЕСТВО стенки в модели остаётся нетронутым: при нулевой
        /// толщине оно ни на что не влияет, а стирать чужой выбор ради вида —
        /// хуже, чем не показывать его.
        /// </summary>
        void ApplySceneFields(GeometrySceneKind scene)
        {
            bool ground = scene == GeometrySceneKind.Ground;
            bool hole = scene == GeometrySceneKind.Borehole;
            bool iso = scene == GeometrySceneKind.Iso;
            bool vessel = !ground && !hole && !iso;

            // (`AMBER13` (б)) Изотропное поле: из полей точки остаётся один
            // радиус сферы, расстояние до детектора снимается — расстояния
            // у поля нет. Вещество ПРОБЫ тоже снимается: пробы нет, а не
            // «проба из воздуха». Само вещество в модели остаётся нетронутым,
            // как и стенка сосуда у грунта.
            this.ShowRow("PointDistance", !iso, null);
            this.ShowRow("SourceCapsuleThickness", !iso, null);    // (`AMBER274`)
            this.ShowRow("FieldRadius", iso, null);
            this.Reflow(this.pointPanel);

            this.ShowRow("BeakerHeight", vessel, null);
            this.ShowRow("BeakerSideWallThickness", vessel, null);
            this.ShowRow("BeakerEndWallThickness", vessel, null);
            this.ShowRow("BeakerFarEndWallThickness", vessel, null);    // (`f8cyl`)
            this.ShowRow("BeakerDiameter", true,
                         ground ? Resources.GeometryEditorSceneDiameter : null);
            this.ShowRow("SourceHeight", true,
                         ground ? Resources.GeometryEditorSceneDepth : null);
            this.ShowRow("BeakerToDetectorDistance", true,
                         ground ? Resources.GeometryEditorSceneGap : null);

            this.ShowRow("MarinelliBeakerHeight", vessel, null);
            this.ShowRow("MarinelliSideThickness", vessel, null);
            this.ShowRow("MarinelliEndWallThickness", vessel, null);
            this.ShowRow("MarinelliHoleSideThickness", vessel, null);
            this.ShowRow("MarinelliHoleEndWallThickness", vessel, null);
            this.ShowRow("MarinelliBeakerDiameter", true,
                         hole ? Resources.GeometryEditorSceneDiameter : null);
            // (`AMBER282`) Форма колодца — только у стакана: лунка в грунте круглая по
            // построению (её размеры ставит формула). У трапеции диаметр снят, у
            // круга сняты поля трапеции.
            bool trapezoid = vessel && this.holeShapeCombo != null && this.holeShapeCombo.SelectedIndex == 1;
            this.ShowRow("MarinelliHoleShape", vessel, null);
            this.ShowRow("MarinelliHoleThrough", vessel, null);
            this.ShowRow("MarinelliHoleBase1", trapezoid, null);
            this.ShowRow("MarinelliHoleBase2", trapezoid, null);
            this.ShowRow("MarinelliHoleWidth", trapezoid, null);
            this.ShowRow("MarinelliHoleDiameter", !trapezoid,
                         hole ? Resources.GeometryEditorSceneHoleDiameter : null);
            this.ShowRow("MarinelliHoleHeight", true,
                         hole ? Resources.GeometryEditorSceneHoleDepth : null);
            this.ShowRow("MarinelliSourceHeight", true,
                         hole ? Resources.GeometryEditorSceneDepth : null);
            this.ShowRow("MarinelliToDetectorDistance", true,
                         hole ? Resources.GeometryEditorSceneStandoff : null);

            this.Reflow(this.cylinderPanel);
            this.Reflow(this.marinelliPanel);

            this.ShowMaterialRow("BeakerWall", vessel);
            this.ShowMaterialRow("Source", !iso);
            this.UpdateShieldSceneVisibility();
            this.ApplyHoleThrough();
            this.ReflowMaterials();
        }

        void Set(string key, double value)
        {
            TextBox box;
            if (this.fields.TryGetValue(key, out box))
            {
                box.Text = value.ToString("G8", CultureInfo.InvariantCulture);
            }
        }

        double Get(string key)
        {
            double value;
            TryGet(key, out value);
            return value;
        }

        bool TryGet(string key, out double value)
        {
            value = 0.0;
            TextBox box;
            if (!this.fields.TryGetValue(key, out box))
            {
                return false;
            }

            // Запятая принимается наравне с точкой: раскладка русская, и на
            // цифровом блоке там запятая.
            if (double.TryParse((box.Text ?? "").Trim().Replace(',', '.'), NumberStyles.Float,
                                CultureInfo.InvariantCulture, out value)
                && !double.IsNaN(value) && !double.IsInfinity(value))
                return true;

            value = 0.0;
            return false;
        }

        static readonly Color BadValueColor = Color.FromArgb(0xFF, 0xE0, 0xE0);

        /// <summary>
        /// Пометить поля, значение которых не прочиталось. Молчать здесь нельзя:
        /// неразобранное число превращалось в НОЛЬ, и опечатка в толщине
        /// отражателя тихо убирала отражатель совсем — расчёт при этом честно
        /// доводился до конца и выдавал кривую не той геометрии.
        /// </summary>
        bool MarkBadValues()
        {
            this.firstBadBox = null;
            // Не участвуют в модели ровно поля невыбранной формы кристалла и
            // невыбранных типов источника. Определять это по Visible нельзя:
            // видимость эффективная, и когда коммит приходит с ДРУГОЙ вкладки
            // конструктора (кнопка расчёта, общий Save), скрыта вся панель —
            // каждое поле отчитывалось «не относится», и опечатки снова молча
            // превращались в ноль.
            List<Control> inactive = new List<Control>
            {
                this.boxRadio.Checked ? this.cylinderSizePanel : this.boxSizePanel,
            };
            // ⚠ По НОМЕРУ строки списка судить нельзя, только по её типу
            // источника. С появлением съёмок в поле (E27) строк стало шесть, и
            // номера 4 и 5 — это тоже цилиндр и маринелли: сравнение с 1 и 2
            // объявляло их панели неотносящимися, и опечатка в размерах сцены
            // снова молча уезжала нулём. Найдено 17.08.2026 при E33.
            int index = this.sourceTypeCombo.SelectedIndex;
            GeometrySourceType source = index >= 0 && index < SourceKinds.Length
                ? SourceKinds[index].Key : GeometrySourceType.Point;
            if (source != GeometrySourceType.Point)
            {
                inactive.Add(this.pointPanel);
            }

            if (source != GeometrySourceType.Cylinder)
            {
                inactive.Add(this.cylinderPanel);
            }

            if (source != GeometrySourceType.Marinelli)
            {
                inactive.Add(this.marinelliPanel);
            }

            if (source != GeometrySourceType.Box)
            {
                inactive.Add(this.boxPanel);
            }

            // (`AMBER282`) Поля защиты в расчёте снятые — в модель не идут.
            if (!this.shieldSceneShown && this.shieldScenePanel != null)
            {
                inactive.Add(this.shieldScenePanel);
            }

            bool ok = true;
            foreach (KeyValuePair<string, TextBox> pair in this.fields)
            {
                double value;
                bool good = TryGet(pair.Key, out value);
                pair.Value.BackColor = good ? SystemColors.Window : BadValueColor;
                if (!good && this.IsInputShown(pair.Key) && !IsUnder(pair.Value, inactive))
                {
                    if (ok)
                    {
                        this.firstBadBox = pair.Value;
                    }

                    ok = false;
                }
            }

            // Связки размеров подсвечиваются ТУТ ЖЕ, а не только при сохранении
            // (E33, вопрос Amber «ограничивать ввод или предъявлять список»):
            // ограничение на месте не даёт набрать промежуточное число, а один
            // только список при сохранении оставляет человека гадать, какое из
            // двадцати полей спорит. Подсветка не мешает набирать и показывает
            // поле; список при сохранении остаётся и называет причину словами.
            //
            // Возвращаемое значение при этом НЕ трогается: несогласованные
            // размеры — не «поле не читается», их ловит Validate.
            if (ok)
            {
                foreach (GeometryScenes.Issue issue in
                         GeometryScenes.Inconsistencies(this.BuildModel()))
                {
                    TextBox box;
                    if (issue.Field != null && this.fields.TryGetValue(issue.Field, out box)
                        && this.IsInputShown(issue.Field) && !IsUnder(box, inactive))
                    {
                        box.BackColor = BadValueColor;
                    }
                }

                // (`AMBER105`) Плотность ≤ 0 у выбранного вещества — тем же
                // цветом и тоже без смены возвращаемого: словами её называет
                // Validate.
                List<string> badDensities = new List<string>();
                this.MaterialProblem(badDensities);
                foreach (string key in badDensities)
                {
                    TextBox box;
                    if (this.fields.TryGetValue(key, out box))
                    {
                        box.BackColor = BadValueColor;
                    }
                }
            }

            return ok;
        }

        bool IsInputShown(string key)
        {
            if (this.rows.TryGetValue(key, out RowControls row))
                return row.Shown;

            const string densitySuffix = ".Density";
            return !key.EndsWith(densitySuffix, StringComparison.Ordinal)
                || !this.materialRowShown.TryGetValue(key.Substring(0, key.Length - densitySuffix.Length), out bool shown)
                || shown;
        }

        static bool IsUnder(Control control, List<Control> containers)
        {
            for (Control c = control; c != null; c = c.Parent)
            {
                if (containers.Contains(c))
                {
                    return true;
                }
            }

            return false;
        }

        GeometryModel BuildModel()
        {
            // КОПИЯ, а не this.model. Собирать поверх своей же модели нельзя:
            // чертёж пересобирается на каждое изменение поля, а загрузка эти
            // изменения и порождает — и первое же поле переписывало только что
            // загруженную модель тем, что ЕЩЁ стоит в полях. Числа это
            // переживало (загрузка идёт дальше и дописывает их), а тип источника
            // и форма кристалла — нет: их LoadFromModel читает из модели ПОСЛЕ
            // полей, то есть уже из затёртой. Маринелли молча превращался в
            // точку на девяноста сантиметрах — все размеры на месте, сцена
            // другая.
            GeometryModel g = this.model.Clone();
            g.IsScintillator = true;
            g.Shape = this.boxRadio.Checked ? CrystalShape.Box : CrystalShape.Cylinder;
            // Боковая постановка только у бруска: у цилиндра она не
            // осесимметрична, и молча собрать сцену «как-нибудь» нельзя.
            g.Facing = this.facingCombo != null && this.facingCombo.SelectedIndex == 1
                       && g.Shape == CrystalShape.Box
                ? GeometryDetectorFacing.Side
                : GeometryDetectorFacing.Front;

            // (`AMBER12`) Измерение в защите.
            g.InShield = this.shieldCheck != null && this.shieldCheck.Checked;

            // (`AMBER321`) Откуда число FWHM — едет с геометрией в конфигурацию.
            g.FwhmOrigin = this.fwhmSource;

            // ⛔ (`A134`) ВИД ИСТОЧНИКА РЕШАЕТСЯ ДО ПОЛЕЙ, а не после. Тем же
            // правилом, каким `A94` решает форму кристалла: карта полей
            // спрашивает у модели, СВОЯ ли ей эта строка, и чужой форме поле
            // снимает. Пока вид источника ставился ПОСЛЕ перебора, спросить
            // было не у кого — писатели видели вид, оставшийся от предыдущей
            // модели, и подсказка прямоугольной кюветы оседала в цилиндрической
            // геометрии настоящими числами.
            int kind = this.sourceTypeCombo.SelectedIndex;
            if (kind < 0 || kind >= SourceKinds.Length)
            {
                kind = 0;
            }

            g.SourceType = SourceKinds[kind].Key;
            g.Scene = SourceKinds[kind].Value;

            // (`AMBER282`) Форма колодца — тоже ДО полей (`A134`): поля трапеции
            // спрашивают у модели, своя ли им строка. У прочих сцен — круг.
            g.MarinelliHoleShape = this.TrapezoidSelected ? GeometryHoleShape.Trapezoid : GeometryHoleShape.Round;

            foreach (FieldMap field in Map)
            {
                if (this.TryGet(field.Key, out double value) || this.IsInputShown(field.Key))
                    field.Write(g, value);
            }

            // (`AMBER282`) У трапеции диаметр круглого колодца не читает ни перенос, ни
            // чертёж; в `.in` он уходит ключом `SM_BeakerHoleDiameter`, и программа ЛСРМ,
            // не знающая трапеции, прочтёт файл КРУГЛЫМ колодцем этого диаметра. Пишется
            // поэтому равноплощадный просвету — тем же правилом, что равнообъёмный
            // цилиндр у бруска, а не число, набранное когда-то для круга.
            if (g.HasTrapezoidHole)
            {
                double area = g.TrapezoidHoleArea(0.0);
                if (area > 0.0)
                {
                    g.MarinelliHoleDiameter = 2.0 * Math.Sqrt(area / Math.PI);
                }
            }

            // (`AMBER282`) Сквозной колодец: глубина — во всю высоту пробы, торца нет.
            if (this.HoleThroughOn)
            {
                g.MarinelliHoleHeight = g.MarinelliSourceHeight;
                g.MarinelliHoleEndWallThickness = 0.0;
            }

            // (`AMBER282`) Слои защиты — только при галке и у обычной сцены; иначе пусто,
            // и модель, XML и `.in` прежние (`AMBER12`).
            g.ShieldLayers = ShieldFieldsApply(g) ? this.LayersFromRows() : new List<GeometryShieldLayer>();

            g.Crystal = this.MaterialOf("Crystal", this.Get("Crystal.Density"));
            g.Reflector = this.MaterialOf("Reflector", this.Get("Reflector.Density"));
            g.Gap = this.MaterialOf("Gap", this.Get("Gap.Density"));

            // (`AMBER323`) Прежде здесь у цилиндра боковой зазор ставился нулём (правило `AMBER1`
            // 07.09.2026 «у цилиндра бока у зазора нет»). Amber 13.11.2026 вопросником, дословно:
            // «Разрешить, умолчание 0 (Рекомендую)» — поле видно у обеих форм и уходит в расчёт как набрано.
            g.Cladding = this.MaterialOf("Cladding", this.Get("Cladding.Density"));
            g.MagneticShield = this.MaterialOf("MagneticShield", this.Get("MagneticShield.Density"));    // (`AMBER323`)
            if (this.TryGet("BeakerWall.Density", out double wallDensity)
                || (g.Scene == GeometrySceneKind.None && this.IsInputShown("BeakerWall.Density")))
                g.BeakerWall = this.MaterialOf("BeakerWall", wallDensity);
            if (this.TryGet("Source.Density", out double sourceDensity)
                || (g.Scene != GeometrySceneKind.Iso && this.IsInputShown("Source.Density")))
                g.Source = this.MaterialOf("Source", sourceDensity);
            return g;
        }

        /// <summary>
        /// Что проверяется перед записью. Не «всё подряд», а то, от чего расчёт
        /// молча меняет смысл: нулевой размер кристалла даёт пустую сцену и
        /// нулевую кривую, колодец шире стакана — вывернутую наизнанку пробу.
        /// </summary>
        string Validate(GeometryModel g)
        {
            this.problemPage = null;
            if (g.Shape == CrystalShape.Box)
            {
                if (!(g.CrystalBoxX > 0.0) || !(g.CrystalBoxY > 0.0) || !(g.CrystalBoxZ > 0.0))
                {
                    return Resources.GeometryEditorErrorCrystal;
                }
            }
            else if (!(g.CrystalDiameter > 0.0) || !(g.CrystalHeight > 0.0))
            {
                return Resources.GeometryEditorErrorCrystal;
            }

            // (`AMBER105`) Плотность и состав веществ — по ПОЛЯМ, а не по
            // модели: модель плотность ≤ 0 уже заменила библиотечной.
            string materialProblem = this.MaterialProblem(null);
            if (materialProblem != null)
            {
                this.problemPage = this.materialProblemInShield ? this.shieldPage : null;
                return materialProblem;
            }

            if (!(g.Crystal.Density > 0.0))
            {
                return Resources.GeometryEditorErrorDensity;
            }

            int missingZ;
            if (!g.Crystal.IsKnown(out missingZ))
            {
                return string.Format(CultureInfo.InvariantCulture, Resources.EfficiencyMakerGeometryUnknownElement, missingZ);
            }

            if (g.SourceType == GeometrySourceType.Marinelli)
            {
                if (!(g.MarinelliBeakerDiameter > g.MarinelliHoleDiameter))
                {
                    return Resources.GeometryEditorErrorMarinelliHole;
                }

                if (!(g.MarinelliSourceHeight > 0.0) || !(g.MarinelliBeakerHeight > 0.0))
                {
                    return Resources.GeometryEditorErrorSourceSize;
                }

                // (`AMBER282`) Трапеция без размера — не колодец: перенос откажет.
                if (g.HasTrapezoidHole
                    && (!(g.MarinelliHoleBase1 > 0.0) || !(g.MarinelliHoleBase2 > 0.0) || !(g.MarinelliHoleWidth > 0.0)))
                {
                    return Resources.GeometryEditorErrorSourceSize;
                }
            }
            else if (g.SourceType == GeometrySourceType.Cylinder
                     && (!(g.BeakerDiameter > 0.0) || !(g.SourceHeight > 0.0)))
            {
                return Resources.GeometryEditorErrorSourceSize;
            }
            else if (g.SourceType == GeometrySourceType.Box
                     && (!(g.BoxSourceX > 0.0) || !(g.BoxSourceY > 0.0)
                         || !(g.BoxSourceHeight > 0.0)))
            {
                return Resources.GeometryEditorErrorSourceSize;
            }

            // (`AMBER282`) Защита в расчёте: со слоями нужна полость, и слой без
            // единой толщины — не слой. Без слоёв галка значит прежнее (`AMBER12`).
            if (ShieldFieldsApply(g) && g.ShieldLayers.Count > 0)
            {
                if (!(g.ShieldInnerDiameter > 0.0) || !(g.ShieldInnerHeight > 0.0))
                {
                    this.problemPage = this.shieldPage;
                    return Resources.GeometryEditorErrorShieldCavity;
                }

                for (int i = 0; i < g.ShieldLayers.Count; i++)
                {
                    GeometryShieldLayer layer = g.ShieldLayers[i];
                    if (!(layer.SideThickness > 0.0) && !(layer.FloorThickness > 0.0) && !(layer.LidThickness > 0.0))
                    {
                        this.problemPage = this.shieldPage;
                        return string.Format(CultureInfo.InvariantCulture, Resources.GeometryEditorErrorShieldLayerEmpty,
                                             GeometryModel.ShieldLayerCaption(i));
                    }
                }
            }

            // Связки «детектор — источник» и «сосуд — проба» (E33). Списком, а
            // не первой попавшейся: несогласованность обычно не одна, и человек,
            // поправив названную, тут же получал бы следующую.
            List<GeometryScenes.Issue> issues = GeometryScenes.Inconsistencies(g);
            if (issues.Count > 0)
            {
                TextBox issueBox;
                this.problemPage = issues[0].Field != null && this.fields.TryGetValue(issues[0].Field, out issueBox)
                    ? PageOf(issueBox) : null;
                StringBuilder text = new StringBuilder(Resources.GeometryEditorErrorLinked);
                foreach (GeometryScenes.Issue issue in issues)
                {
                    text.AppendLine();
                    text.Append("   • ");
                    text.Append(IssueText(issue));
                }

                return text.ToString();
            }

            return null;
        }

        /// <summary>
        /// (`AMBER105`, П172 28.09.2026) Что не так с веществами в ПОЛЯХ,
        /// словами; null — всё годно. <paramref name="badFields"/> (может быть
        /// null) получает ключи полей плотности, которые надо подсветить.
        ///
        /// Прежде плотность ≤ 0 в поле молча заменялась библиотечной
        /// (<see cref="MaterialOf"/>, <c>GeometryMaterialLibrary.Make</c>): на
        /// экране «−1.5» или «0», а в расчёте и в записанном `.in` —
        /// библиотечная, поле не краснело, а проверка плотности кристалла в
        /// <see cref="Validate"/> смотрела уже подменённую. Теперь — отказ
        /// словами, как у длины (`AMBER98`). Смотрятся строки, которые ПОКАЗАНЫ
        /// (у изотропного поля строки пробы нет, у съёмок в поле — стенки) и в
        /// которых вещество ВЫБРАНО: пустой список — это «вещество не задано»
        /// (`A303`), и ноль плотности у него не число человека.
        ///
        /// Там же (`AMBER104`) — выбранное вещество без состава: формула
        /// библиотеки, которую обновление 24.09.2026 читает иначе, теряет
        /// состав с причиной, и посчитать слой молча вакуумом нельзя.
        /// </summary>
        string MaterialProblem(List<string> badFields)
        {
            string first = null;
            this.materialProblemInShield = false;
            foreach (string key in new[] { "Crystal", "Reflector", "Gap", "MagneticShield", "Cladding", "BeakerWall", "Source" })
            {
                bool shown;
                ComboBox combo;
                if ((this.materialRowShown.TryGetValue(key, out shown) && !shown)
                    || !this.materials.TryGetValue(key, out combo)
                    || (combo.SelectedIndex < 0 && !this.foreignMaterials.ContainsKey(key)))
                {
                    continue;
                }

                double density;
                if (!this.TryGet(key + ".Density", out density))
                {
                    // Нечитаемое число — забота MarkBadValues.
                    continue;
                }

                List<Control> row;
                string caption = this.materialRows.TryGetValue(key, out row) && row.Count > 0
                    ? row[0].Text.TrimEnd(':', ' ') : key;
                string problem = null;
                if (!(density > 0.0))
                {
                    if (badFields != null)
                    {
                        badFields.Add(key + ".Density");
                    }

                    problem = string.Format(CultureInfo.InvariantCulture, Resources.GeometryEditorErrorDensityField,
                                            caption, density.ToString("G8", CultureInfo.InvariantCulture));
                }
                else
                {
                    GeometryMaterial material = this.MaterialOf(key, density);
                    if (material.Fractions.Count == 0)
                    {
                        problem = string.Format(CultureInfo.InvariantCulture, Resources.GeometryEditorErrorMaterialEmpty,
                                                caption, material.Name);
                    }
                }

                if (first == null)
                {
                    first = problem;
                }
            }

            // (`AMBER282`) Слои защиты в расчёте — тем же правилом: плотность > 0 и
            // состав. Вещество слоя не выбрано — тоже отказ: слой с толщиной и без
            // вещества посчитался бы пустотой молча.
            if (this.shieldSceneShown)
            {
                for (int i = 0; i < this.shieldLayerRows.Count; i++)
                {
                    double density;
                    if (!this.TryGet(LayerKey(i, "Density"), out density))
                    {
                        continue;
                    }

                    string caption = GeometryModel.ShieldLayerCaption(i);
                    string problem = null;
                    if (!(density > 0.0))
                    {
                        if (badFields != null)
                        {
                            badFields.Add(LayerKey(i, "Density"));
                        }

                        problem = string.Format(CultureInfo.InvariantCulture, Resources.GeometryEditorErrorDensityField,
                                                caption, density.ToString("G8", CultureInfo.InvariantCulture));
                    }
                    else
                    {
                        GeometryMaterial material = this.LayerMaterial(this.shieldLayerRows[i], density);
                        if (material.Fractions.Count == 0)
                        {
                            problem = string.Format(CultureInfo.InvariantCulture, Resources.GeometryEditorErrorMaterialEmpty,
                                                    caption, material.Name);
                        }
                    }

                    if (first == null && problem != null)
                    {
                        first = problem;
                        this.materialProblemInShield = true;
                    }
                }
            }

            return first;
        }

        /// <summary>Текст несогласованности своей строкой ресурсов (E33); {2} — подпись поля (`AMBER98`).</summary>
        string IssueText(GeometryScenes.Issue issue)
        {
            string format = Resources.ResourceManager.GetString(issue.Resource);
            if (string.IsNullOrEmpty(format))
            {
                return issue.Resource;
            }

            RowControls row;
            string own;
            string caption = issue.Field != null && this.rows.TryGetValue(issue.Field, out row)
                ? row.Label.Text
                : (issue.Field != null && this.fieldCaptions.TryGetValue(issue.Field, out own) ? own : issue.Field);
            return string.Format(CultureInfo.InvariantCulture, format, issue.Value, issue.Limit, caption);
        }

    }
}
