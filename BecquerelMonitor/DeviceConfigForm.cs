using BecquerelMonitor.Hash;
using BecquerelMonitor.Properties;
using MathNet.Numerics;
using MathNet.Numerics.Interpolation;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using System.Xml.Serialization;
using XPTable.Editors;
using XPTable.Events;
using XPTable.Models;
using static BecquerelMonitor.AppUi;

namespace BecquerelMonitor
{
    // Token: 0x02000066 RID: 102
    public partial class DeviceConfigForm : Form
    {
        // Token: 0x1700019A RID: 410
        // (get) Token: 0x06000511 RID: 1297 RVA: 0x00020428 File Offset: 0x0001E628
        // (set) Token: 0x06000512 RID: 1298 RVA: 0x00020430 File Offset: 0x0001E630
        public DeviceConfigInfo ActiveDeviceConfig
        {
            get
            {
                return this.activeDeviceConfig;
            }
            set
            {
                this.activeDeviceConfig = value;
            }
        }

        // Token: 0x06000513 RID: 1299 RVA: 0x0002043C File Offset: 0x0001E63C
        public DeviceConfigForm()
        {
            this.InitializeComponent();
            // (`AMBER264`) Подсказки из дизайнера — блоком (кривизна тракта — 85 знаков).
            AppUi.WrapToolTips(this.hints, this);
            base.Icon = Resources.becqmoni;
            this.expGaussExpLeftLabelText = this.leftSkewlabel.Text;
            this.expGaussExpRightLabelText = this.rightSkewlabel.Text;
            this.BuildEfficiencyTab();
            this.HideTempcoTabPage();
            this.button4.Enabled = false;
            this.DisableForm();
            this.button3.Enabled = true;
            this.button4.Enabled = false;
            this.button12.Enabled = false;
            this.button6.Enabled = false;
            this.button5.Enabled = true;
            GlobalConfigInfo globalConfig = this.globalConfigManager.GlobalConfig;
            this.comboBox4.Items.Clear();
            foreach (DeviceType item in DeviceType.DeviceTypeList)
            {
                this.comboBox4.Items.Add(item);
            }
            foreach (ThermometerType item2 in ThermometerType.ThermometerTypeList)
            {
                this.comboBox1.Items.Add(item2);
            }
            // (`AMBER201`, Р4) Ширины колонок — из общей конфигурации, а там
            // массив бывает КОРОЧЕ числа колонок или вовсе пустым (файл прежней
            // версии, правленый руками): прежде `[i]` бросал из конструктора, и
            // форма прибора не открывалась. Недостающая колонка остаётся с
            // шириной из дизайнера.
            int[] deviceConfigListColumnSizes = this.globalConfigManager.GlobalConfig.DeviceConfigListColumnSizes;
            for (int i = 0; i < this.columnModel1.Columns.Count; i++)
            {
                if (deviceConfigListColumnSizes == null || i >= deviceConfigListColumnSizes.Length)
                {
                    break;
                }

                this.columnModel1.Columns[i].Width = ((deviceConfigListColumnSizes[i] > 32) ? deviceConfigListColumnSizes[i] : 32);
            }
            this.groupBox2.Top = 24;
            this.peakSpecgroupBox.Top = this.groupBox2.Bottom + 6;
        }

        void HideTempcoTabPage()
        {
            if (this.tabControl1.TabPages.Contains(this.tabPage6))
            {
                this.tabControl1.TabPages.Remove(this.tabPage6);
            }
        }

        // Token: 0x06000514 RID: 1300 RVA: 0x0002067C File Offset: 0x0001E87C
        void DeviceConfigForm_Load(object sender, EventArgs e)
        {
            this.ListupConfigFiles();
        }

        // Token: 0x06000515 RID: 1301 RVA: 0x00020684 File Offset: 0x0001E884
        void DeviceConfigForm_FormClosing(object sender, FormClosingEventArgs e)
        {
            if (this.PulseStopInProgress || !this.ConfirmSaveDeviceConfig(true) || !this.TryStopPulseBeforeReplacing(null))
            {
                // Actually cancel the close. A bare return let the form close anyway
                // while skipping the cleanup below (the 50 ms AudioInputDeviceForm timer
                // then kept poking disposed controls).
                e.Cancel = true;
                return;
            }
            // `AMBER186`: вопрос о сохранении пройден — ничьих временных матриц
            // больше нет; оставшиеся (кривая заведена и удалена до записи)
            // снимаются, на склад они не попадут.
            EfficiencyMaker.ResponseMatrixStore.DiscardAllPending();
            if (this.inputDeviceForm != null)
            {
                this.inputDeviceForm.FormClosing();
            }
            this.globalConfigManager.GlobalConfig.DeviceConfigFormWidth = base.Width;
            this.globalConfigManager.GlobalConfig.DeviceConfigFormHeight = base.Height;
            int[] array = new int[this.columnModel1.Columns.Count];
            this.globalConfigManager.GlobalConfig.DeviceConfigListColumnSizes = array;
            for (int i = 0; i < this.columnModel1.Columns.Count; i++)
            {
                array[i] = this.columnModel1.Columns[i].Width;
            }
        }

        /// <summary>
        /// (П318, находка П316) Закрыть окно — крестиком, Alt+F4, «Закрыть» — можно и с
        /// нечислом в поле. Форма немодальная (<c>MainForm.ShowDeviceConfigForm</c> зовёт
        /// <c>Show</c>), и на WM_CLOSE проверяет активное поле (<c>Form.WmClose</c> →
        /// <c>Validate(true)</c>): поле <see cref="DoubleTextBox"/>/<see cref="IntegerTextBox"/>
        /// с нечислом отменяло закрытие — даже после ответа «Нет» на «Сохранить?». Замер
        /// (`P318RevertAndCloseProbe`): «шаг канала» = abc — «Закрыть» не срабатывал вовсе,
        /// крестик спрашивал «Сохранить?», а на «Нет» окно оставалось открытым. Тот же приём,
        /// что у настроек программы (`GlobalConfigForm`, П316 Н14): на время закрытия
        /// неявная проверка снимается; у кнопки «Закрыть» <c>CausesValidation = false</c>
        /// (дизайнер).
        ///
        /// С П320 (решение Amber 15.10.2026 вопросником, дословно: «Вернуть прежнее
        /// (Рекомендую)») числовое поле закрытия не держит и само: уход с нечислом молча
        /// возвращает в поле ПРЕЖНЕЕ число, без окна и без <c>e.Cancel</c>. Снятие неявной
        /// проверки на время закрытия оставлено — от поведения поля оно не зависит. Нечисло
        /// в запись не уходит и теперь, но запись больше НЕ отказывает: ответ «Да» на
        /// «Сохранить?» и кнопка «Сохранить» прогоняют проверку всех полей
        /// (<see cref="FieldsValid"/>), поле с нечислом к записи уже держит прежнее число,
        /// и запись идёт им, молча (следствие принято Amber тем же днём: «Оставить
        /// (Рекомендую)»; замер — `P318RevertAndCloseProbe`, раздел D).
        /// </summary>
        protected override void WndProc(ref Message m)
        {
            const int WM_CLOSE = 0x0010;
            if (m.Msg != WM_CLOSE)
            {
                base.WndProc(ref m);
                return;
            }
            AutoValidate previous = this.AutoValidate;
            this.AutoValidate = AutoValidate.Disable;
            try
            {
                base.WndProc(ref m);
            }
            finally
            {
                if (!this.IsDisposed)
                {
                    this.AutoValidate = previous;
                }
            }
        }

        /// <summary>
        /// (П318) Все числовые поля окна — и вложенных форм прибора — проходят свою
        /// проверку (<c>Validating</c> полей <see cref="DoubleTextBox"/>/<see cref="IntegerTextBox"/>).
        /// Зовётся перед КАЖДОЙ записью: фокус мог уйти с поля без проверки — на «Закрыть»
        /// (у неё проверка снята) или крестиком, — а <c>SaveFormContents</c> отказ вложенной
        /// формы не читает (её поля разбираются после записей в конфигурацию).
        /// <c>ValidateChildren</c> работает и при <see cref="AutoValidate.Disable"/>;
        /// <see cref="ValidationConstraints.None"/> — поля всех вкладок, не только видимой.
        ///
        /// С П320 (решение Amber 15.10.2026 «Вернуть прежнее (Рекомендую)») проверка
        /// числового поля не отказывает и окна не поднимает: поле с нечислом молча
        /// возвращает ПРЕЖНЕЕ число (поставленное кодом или прошедшее проверку ухода), и
        /// запись идёт этим прежним числом (следствие — «Оставить (Рекомендую)», тем же
        /// днём). Прежде здесь поле называло беду окном «Введите число», и запись
        /// отказывала. Ложь отсюда теперь — только от иной проверки, отменяющей уход
        /// (<c>e.Cancel</c>); у числовых полей её больше нет.
        /// </summary>
        bool FieldsValid()
        {
            return this.ValidateChildren(ValidationConstraints.None);
        }

        // Token: 0x06000516 RID: 1302 RVA: 0x00020748 File Offset: 0x0001E948
        public void ListupConfigFiles()
        {
            this.ListupConfigFiles(false);
        }

        /// <summary>
        /// Перестроить список конфигураций.
        ///
        /// ⛔ (`AMBER184`, 05.10.2026; решение Amber вопросником, дословно: «Не
        /// закрывать (Рекомендую)») <paramref name="keepActive"/> = true — после
        /// своего «Сохранить» и ответа на вопрос о сохранении: клон, который
        /// правит форма, только что записан (или только что снят с менеджера) и
        /// совпадает с записью менеджера, поэтому строка активной конфигурации
        /// несёт ТОТ ЖЕ объект, а не свежий клон. Прежде клон подменялся всегда,
        /// и привязанные к прежнему клону конструкторы кривой (с их счётом)
        /// закрывались (вместе с точками многоточечной калибровки, снятой `AMBER280`).
        ///
        /// false — активный объект мог разойтись с менеджером (сохранение мимо
        /// формы — панель калибровки, `UpdateModifiedConfigFile`) или ещё не клон
        /// вовсе (новая и копия — объект менеджера): строка получает свежий клон,
        /// а конструкторы прежнего клона закрываются, как и прежде, — их
        /// «Сохранить» писало бы в объект, до которого больше никому нет дела.
        /// </summary>
        void ListupConfigFiles(bool keepActive)
        {
            // (`AMBER184`) Повторный вход — из вопроса о сохранении, поднятого
            // событием выбора посреди перестройки: вложенная перестройка
            // добавляла свои строки, а внешняя затем ещё раз все — дубли.
            if (this.listRebuilding)
            {
                return;
            }
            this.listRebuilding = true;
            try
            {
                this.table1.SuspendLayout();
                this.tableModel1.Rows.Clear();
                this.tableModel1.Selections.Clear();
                foreach (DeviceConfigInfo deviceConfigInfo in this.manager.DeviceConfigList)
                {
                    DeviceConfigInfo deviceConfigInfo2 = deviceConfigInfo.Clone();
                    bool isActive = this.activeDeviceConfig != null && this.activeDeviceConfig.Guid == deviceConfigInfo2.Guid;
                    // Запись менеджера не менялась с тех пор, как снят клон
                    // (сохранение мимо формы ставит LastUpdated), — подменять
                    // клон незачем и при keepActive = false. Объект самого
                    // менеджера (новая, копия) форма не правит никогда.
                    // (`AMBER184`, остаток) Держится только СВОЙ клон формы
                    // (<see cref="activeBaselineOwner"/>): объект, пришедший
                    // снаружи (`MainForm.ShowDeviceConfigForm` даёт копию из
                    // спектра), правиться формой не должен — прежде при равном
                    // LastUpdated он оставался активным, и правки формы шли в
                    // копию открытого спектра.
                    bool keep = isActive
                        && object.ReferenceEquals(this.activeDeviceConfig, this.activeBaselineOwner)
                        && !object.ReferenceEquals(deviceConfigInfo, this.activeDeviceConfig)
                        && (keepActive || deviceConfigInfo.LastUpdated == this.activeDeviceConfig.LastUpdated);
                    if (keep)
                    {
                        deviceConfigInfo2 = this.activeDeviceConfig;
                    }
                    Row row = new Row();
                    row.Cells.Add(new Cell(deviceConfigInfo2.Name));
                    row.Cells.Add(new Cell(deviceConfigInfo2.LastUpdated.ToShortDateString() + " " + deviceConfigInfo2.LastUpdated.ToLongTimeString()));
                    row.Tag = deviceConfigInfo2;
                    this.tableModel1.Rows.Add(row);
                    if (isActive)
                    {
                        List<string> restored = null;
                        if (!object.ReferenceEquals(this.activeDeviceConfig, deviceConfigInfo2))
                        {
                            // Клон подменяется. (`AMBER184`, остаток) Конструкторы
                            // кривой ТОЙ ЖЕ конфигурации перепривязываются к новому
                            // клону, а не закрываются; чужой (новая, копия) —
                            // закрываются.
                            this.AdoptClone(deviceConfigInfo2, deviceConfigInfo);
                            restored = this.RebindEfficiencyMakers(deviceConfigInfo2);
                        }
                        this.activeDeviceConfig = deviceConfigInfo2;
                        if (restored != null && restored.Count > 0)
                        {
                            this.SetActiveDeviceConfigDirty();
                        }
                        this.tableModel1.Selections.AddCell(row.Index, 0);
                    }
                    if (this.table1.SortingColumn != -1)
                    {
                        this.table1.Sort();
                    }
                }
                this.table1.ResumeLayout();
            }
            finally
            {
                this.listRebuilding = false;
            }
        }

        // (`AMBER184`) Идёт перестройка списка (ListupConfigFiles): выбор в
        // таблице меняется сам, а не человеком.
        bool listRebuilding;

        /// <summary>
        /// (`AMBER184`, остаток) Исходный снимок записи менеджера для клона
        /// <see cref="activeBaselineOwner"/> — какой она была, когда клон снят
        /// или последний раз сведён с ней (своё «Сохранить», ответ «Нет»). По нему
        /// <see cref="AdoptOutsideChanges"/> отличает поле, которое правила форма,
        /// от поля, которое переписали мимо неё.
        /// </summary>
        DeviceConfigInfo activeBaseline;

        /// <summary>
        /// (`AMBER184`) Клон, снятый САМОЙ формой, к которому относится
        /// <see cref="activeBaseline"/>. Объект, пришедший снаружи, своим не
        /// считается.
        /// </summary>
        DeviceConfigInfo activeBaselineOwner;

        /// <summary>
        /// (`AMBER184`) Сделать клон своим и запомнить запись менеджера, с
        /// которой он снят (или сведён), исходным снимком.
        /// </summary>
        void AdoptClone(DeviceConfigInfo clone, DeviceConfigInfo record)
        {
            this.activeBaselineOwner = clone;
            this.activeBaseline = record == null ? null : record.Clone();
        }

        /// <summary>Запись менеджера той же конфигурации, что клон; null — нет.</summary>
        DeviceConfigInfo ManagerRecordOf(DeviceConfigInfo config)
        {
            DeviceConfigInfo record;
            if (config == null || string.IsNullOrEmpty(config.Guid)
                || !this.manager.DeviceConfigMap.TryGetValue(config.Guid, out record))
            {
                return null;
            }

            return record;
        }

        /// <summary>
        /// ⛔ (`AMBER184`, остаток (2), 05.10.2026) ПОЛЯ, КОТОРЫЕ ПИШУТ МИМО ФОРМЫ,
        /// ФОРМА НЕ ЗАТИРАЕТ. Пока форма открыта, запись менеджера меняют:
        ///
        ///   * семь флажков разбора окна отчёта FSA (тихая запись окна отчёта;
        ///     ⚠ с `AMBER212`, 07.10.2026, окно отчёта прибор НЕ пишет — флажки
        ///     живут общей настройкой приложения, и их слияние ниже ничего не
        ///     берёт, пока кто-то другой не начнёт писать эти поля мимо формы);
        ///   * калибровка энергии и ПШПВ из панелей калибровки («Сохранить в
        ///     прибор»).
        ///
        /// Своё «Сохранить» (и «Да» вопроса) писало клон формы целиком поверх —
        /// снятый флажок FSA возвращался молча (экраном 05.10.2026), калибровка
        /// из панели откатывалась к той, что была при открытии формы.
        ///
        /// Теперь — слияние трёх: клон F (что пишет форма), исходный снимок B
        /// (<see cref="activeBaseline"/>), запись менеджера M. Поле, в котором
        /// F совпадает с B (форма его не правила), а M от B отличается (его
        /// переписали мимо формы), берётся из M. Поле, которое правила сама форма
        /// (калибровка, прочитанная с устройства, форма пика), остаётся её — это
        /// правка человека в этом окне. (`AMBER280`: многоточечной калибровки и
        /// ручного ввода коэффициентов в окне больше нет — коэффициенты только
        /// показываются.) Калибровка энергии сравнивается
        /// с допуском: поля формы печатают коэффициенты строкой, и обратный
        /// разбор не обязан вернуть последний бит.
        /// </summary>
        /// <returns>true — что-то взято из записи менеджера (поля формы стоит перечитать).</returns>
        bool AdoptOutsideChanges(DeviceConfigInfo clone)
        {
            DeviceConfigInfo baseline = this.activeBaseline;
            if (clone == null || baseline == null || !object.ReferenceEquals(clone, this.activeBaselineOwner))
            {
                return false;
            }

            DeviceConfigInfo record = this.ManagerRecordOf(clone);
            if (record == null || object.ReferenceEquals(record, clone))
            {
                return false;
            }

            return AdoptOutsideChanges(clone, baseline, record);
        }

        /// <summary>
        /// Слияние трёх (см. перегрузку без снимка) — статическое и без окна,
        /// чтобы его мерила проба.
        /// </summary>
        internal static bool AdoptOutsideChanges(DeviceConfigInfo clone, DeviceConfigInfo baseline,
                                                 DeviceConfigInfo record)
        {
            bool adopted = false;
            FWHMPeakDetectionMethodConfig f = clone.PeakDetectionMethodConfig as FWHMPeakDetectionMethodConfig;
            FWHMPeakDetectionMethodConfig b = baseline.PeakDetectionMethodConfig as FWHMPeakDetectionMethodConfig;
            FWHMPeakDetectionMethodConfig m = record.PeakDetectionMethodConfig as FWHMPeakDetectionMethodConfig;
            if (f != null && b != null && m != null)
            {
                bool v;
                v = Pick(f.DbLookupsForFsa, b.DbLookupsForFsa, m.DbLookupsForFsa, ref adopted); f.DbLookupsForFsa = v;
                v = Pick(f.ChainEquilibrium, b.ChainEquilibrium, m.ChainEquilibrium, ref adopted); f.ChainEquilibrium = v;
                v = Pick(f.AtomicXrayForFsa, b.AtomicXrayForFsa, m.AtomicXrayForFsa, ref adopted); f.AtomicXrayForFsa = v;
                v = Pick(f.CascadeSummingForFsa, b.CascadeSummingForFsa, m.CascadeSummingForFsa, ref adopted); f.CascadeSummingForFsa = v;
                v = Pick(f.BackscatterForFsa, b.BackscatterForFsa, m.BackscatterForFsa, ref adopted); f.BackscatterForFsa = v;
                v = Pick(f.EscapeAndAnnihilationForFsa, b.EscapeAndAnnihilationForFsa, m.EscapeAndAnnihilationForFsa, ref adopted); f.EscapeAndAnnihilationForFsa = v;
                v = Pick(f.PileUpForFsa, b.PileUpForFsa, m.PileUpForFsa, ref adopted); f.PileUpForFsa = v;

                // Кривая ПШПВ (панель калибровки ПШПВ). Форма правит у неё
                // только форму пика — она и переносится на взятую кривую.
                if (SameFwhmCurve(f.FwhmCalibration, b.FwhmCalibration)
                    && !SameFwhmCurve(m.FwhmCalibration, b.FwhmCalibration)
                    && m.FwhmCalibration != null)
                {
                    FwhmCalibration shape = f.FwhmCalibration;
                    FwhmCalibration taken = m.FwhmCalibration.Clone();
                    if (shape != null)
                    {
                        taken.PeakType = shape.PeakType;
                        taken.ExpGaussExpLeftTail = shape.ExpGaussExpLeftTail;
                        taken.ExpGaussExpRightTail = shape.ExpGaussExpRightTail;
                        taken.VoigtSigma = shape.VoigtSigma;
                        taken.VoigtGamma = shape.VoigtGamma;
                    }
                    f.FwhmCalibration = taken;
                    adopted = true;
                }
            }

            // Плата AtomSpectra: адрес и MAC запоминаются при подключении.
            if (clone.InputDeviceConfig is AtomSpectraTcpDeviceConfig boardClone
                && baseline.InputDeviceConfig is AtomSpectraTcpDeviceConfig boardBase
                && record.InputDeviceConfig is AtomSpectraTcpDeviceConfig boardRecord
                && boardClone.SamePlace(boardBase) && !boardRecord.SamePlace(boardBase))
            {
                boardClone.TakeBoardPlace(boardRecord);
                adopted = true;
            }

            // Калибровка энергии (панель калибровки энергии) — вместе с копией
            // калибровки прибора RadiaCode / Obsidian, которую пишет та же кнопка.
            if (SameEnergyCalibration(clone.EnergyCalibration, baseline.EnergyCalibration)
                && !SameEnergyCalibration(record.EnergyCalibration, baseline.EnergyCalibration)
                && record.EnergyCalibration != null)
            {
                clone.EnergyCalibration = record.EnergyCalibration.Clone();
                if (clone.InputDeviceConfig is RadiaCodeDeviceConfig rcClone
                    && record.InputDeviceConfig is RadiaCodeDeviceConfig rcRecord)
                {
                    rcClone.RC_EnergyCalibration = rcRecord.RC_EnergyCalibration == null
                        ? null
                        : (PolynomialEnergyCalibration)rcRecord.RC_EnergyCalibration.Clone();
                }
                else if (clone.InputDeviceConfig is ObsidianDeviceConfig obsClone
                         && record.InputDeviceConfig is ObsidianDeviceConfig obsRecord)
                {
                    obsClone.OBS_EnergyCalibration = obsRecord.OBS_EnergyCalibration == null
                        ? null
                        : (PolynomialEnergyCalibration)obsRecord.OBS_EnergyCalibration.Clone();
                }
                adopted = true;
            }

            return adopted;
        }

        static bool Pick(bool form, bool baseline, bool record, ref bool adopted)
        {
            if (form == baseline && record != baseline)
            {
                adopted = true;
                return record;
            }

            return form;
        }

        /// <summary>
        /// Одна ли калибровка энергии: тип, порядок и коэффициенты с допуском
        /// 1e-9 относительно (поля формы — строки, `A6`/`A242`). Не
        /// полиномиальную сравнивать не берёмся — считаем разной только саму с
        /// собой по ссылке, то есть не сливаем.
        /// </summary>
        internal static bool SameEnergyCalibration(EnergyCalibration a, EnergyCalibration b)
        {
            if (object.ReferenceEquals(a, b))
            {
                return true;
            }

            PolynomialEnergyCalibration pa = a as PolynomialEnergyCalibration;
            PolynomialEnergyCalibration pb = b as PolynomialEnergyCalibration;
            if (pa == null || pb == null)
            {
                return false;
            }

            if (pa.PolynomialOrder != pb.PolynomialOrder)
            {
                return false;
            }

            double[] ca = pa.Coefficients;
            double[] cb = pb.Coefficients;
            if (ca == null || cb == null)
            {
                return ca == cb;
            }

            int n = Math.Min(Math.Min(ca.Length, cb.Length), pa.PolynomialOrder + 1);
            for (int i = 0; i < n; i++)
            {
                double scale = Math.Max(Math.Abs(ca[i]), Math.Abs(cb[i]));
                if (Math.Abs(ca[i] - cb[i]) > 1e-9 * scale)
                {
                    return false;
                }
            }

            return true;
        }

        /// <summary>Одна ли кривая ПШПВ: тип и коэффициенты точно (форма их не правит).</summary>
        internal static bool SameFwhmCurve(FwhmCalibration a, FwhmCalibration b)
        {
            if (object.ReferenceEquals(a, b))
            {
                return true;
            }

            if (a == null || b == null || a.GetType() != b.GetType())
            {
                return false;
            }

            double[] ca = a.Coefficients;
            double[] cb = b.Coefficients;
            if (ca == null || cb == null)
            {
                return ca == cb;
            }

            if (ca.Length != cb.Length)
            {
                return false;
            }

            for (int i = 0; i < ca.Length; i++)
            {
                if (!ca[i].Equals(cb[i]))
                {
                    return false;
                }
            }

            return true;
        }

        // Token: 0x06000517 RID: 1303 RVA: 0x00020894 File Offset: 0x0001EA94
        void UpdateConfigFilesList()
        {
            foreach (object obj in this.tableModel1.Rows)
            {
                Row row = (Row)obj;
                DeviceConfigInfo deviceConfigInfo = (DeviceConfigInfo)row.Tag;
                row.Cells[0].Text = deviceConfigInfo.Name;
                row.Cells[1].Text = deviceConfigInfo.LastUpdated.ToShortDateString() + " " + deviceConfigInfo.LastUpdated.ToLongTimeString();
            }
        }

        // Token: 0x06000518 RID: 1304 RVA: 0x00020954 File Offset: 0x0001EB54
        public void UpdateModifiedConfigFile()
        {
            // ⛔ (`AMBER184`, остаток (2)) Зовут после записи в менеджер МИМО
            // формы (панели калибровки энергии и ПШПВ). Прежде перестройка списка
            // поднимала посреди себя вопрос «сохранить?» у «грязной» формы, и «Да»
            // писало клон формы поверх только что сохранённой калибровки.
            // Теперь «грязная» форма держит свой клон и свои правки, вопроса нет;
            // запись мимо формы и правки формы сходятся при её сохранении
            // (<see cref="AdoptOutsideChanges"/>). «Чистая» — берёт свежий клон
            // (конструкторы кривой перепривязываются) и перечитывает поля.
            // ⚠ Список при этом НЕ перестраивается: перестройка выбирает строку
            // заново, а обработчик выбора перечитывает поля формы из клона —
            // правки, ещё не положенные в клон (они живут в полях до
            // «Сохранить»), пропадали молча (замер экраном 05.10.2026: «Notes»).
            if (this.activeDeviceConfig != null && this.activeDeviceConfig.Dirty
                && object.ReferenceEquals(this.activeDeviceConfig, this.activeBaselineOwner))
            {
                this.UpdateConfigFilesList();
                return;
            }
            this.ListupConfigFiles();
            if (this.activeDeviceConfig != null)
            {
                this.LoadFormContents(this.activeDeviceConfig);
            }
        }

        // Token: 0x06000519 RID: 1305 RVA: 0x00020974 File Offset: 0x0001EB74
        void button3_Click(object sender, EventArgs e)
        {
            // (`AMBER184`) Переход на новую конфигурацию — конструкторы кривой
            // прежней уходят, как при смене строки списка.
            if (!this.ConfirmSaveDeviceConfig(true))
            {
                return;
            }
            string text = this.AssignNewFilename();
            if (text == null)
            {
                return;
            }
            DeviceConfigInfo config = this.manager.CreateConfig(text);
            this.activeDeviceConfig = config;
            this.LoadFormContents(config);
            this.ListupConfigFiles();
            this.textBox1.SelectAll();
            this.textBox1.Focus();
        }

        // Token: 0x0600051A RID: 1306 RVA: 0x000209D8 File Offset: 0x0001EBD8
        void button12_Click(object sender, EventArgs e)
        {
            // (`AMBER184`) Переход на новую конфигурацию — конструкторы кривой
            // прежней уходят, как при смене строки списка.
            if (!this.ConfirmSaveDeviceConfig(true))
            {
                return;
            }
            string filename = Path.GetFileNameWithoutExtension(this.activeDeviceConfig.Filename) + " (Copy).xml";
            DeviceConfigInfo deviceConfigInfo = this.manager.DuplicateConfig(this.activeDeviceConfig, filename);
            if (deviceConfigInfo == null)
            {
                return;
            }
            this.activeDeviceConfig = deviceConfigInfo;
            this.LoadFormContents(deviceConfigInfo);
            this.ListupConfigFiles();
            this.textBox1.SelectAll();
            this.textBox1.Focus();
        }
        /// <summary>
        /// Смена вкладки: сперва предложить сохранить набранное.
        /// </summary>
        /// <remarks>
        /// ⛔ `A18`. Прежде обработчик был объявлен с `EventArgs`, а не с
        /// `TabControlCancelEventArgs`. Это КОМПИЛИРУЕТСЯ (у делегата
        /// параметр можно принимать базовым типом) и обработчик
        /// вызывался — но `e.Cancel` он не видел, поэтому его `return`
        /// при отказе не отменял НИЧЕГО и вкладка переключалась всё
        /// равно: человек уходил со страницы, чьи правки сохранить не
        /// удалось.
        ///
        /// Запереть человека на вкладке это не может: отказ наступает
        /// только после его же ответа «да, сохранить», а ответ «нет»
        /// возвращает конфигурацию с диска и переход пропускает — тот же
        /// порядок, что у `*_FormClosing` в этой форме.
        /// </remarks>
        private void tabControl1_Selecting(object sender, TabControlCancelEventArgs e)
        {
            if (!this.ConfirmSaveDeviceConfig())
            {
                e.Cancel = true;
            }
        }

        // Token: 0x0600051B RID: 1307 RVA: 0x00020A58 File Offset: 0x0001EC58
        void button4_Click(object sender, EventArgs e)
        {
            if (this.activeDeviceConfig == null)
            {
                return;
            }
            DialogResult dialogResult = MessageBox.Show(string.Format(Resources.MessageRemoveDeviceConfig, this.activeDeviceConfig.Name), Resources.ConfirmationDialogTitle, MessageBoxButtons.OKCancel, MessageBoxIcon.Exclamation);
            if (dialogResult == DialogResult.OK)
            {
                // ⛔ `A19`. Форма гасится ТОЛЬКО при удавшемся удалении.
                // Прежде это делалось безусловно, и после отказа (файл
                // занят, нет прав) строка возвращалась в список — но
                // форма пустела и выбор слетал: человеку надо было
                // заново ткнуть в строку, которую он и не терял.
                if (!this.manager.DeleteConfig(this.activeDeviceConfig))
                {
                    return;
                }
                this.activeDeviceConfig = null;
                this.DisableForm();
                this.ListupConfigFiles();
            }
        }

        // Token: 0x0600051C RID: 1308 RVA: 0x00020AC4 File Offset: 0x0001ECC4
        //Save button from device configuration form
        void button6_Click(object sender, EventArgs e)
        {
            if (this.activeDeviceConfig == null)
            {
                return;
            }
            // (П318) Поле, покинутое без проверки, проверяется здесь (`FieldsValid`); с П320
            // («Вернуть прежнее») нечисло в нём молча становится прежним числом, и запись идёт им.
            if (!this.FieldsValid())
            {
                return;
            }
            if (!this.SaveFormContents(this.activeDeviceConfig))
            {
                // (П316, Н12) Отказ, уже названный словами, общим «Некорректная
                // форма ввода» не дублируется.
                if (!this.saveRefusalReported)
                {
                    MessageBox.Show(Resources.ERRInvalidInputForm);
                }
                return;
            }
            // `AMBER186`: кривые конфигурации на диске — снимок ДО записи.
            List<string> efficiencyBefore = this.SavedEfficiencyGuids(this.activeDeviceConfig);
            // `AMBER184` (2): записанное мимо формы (флажки FSA, калибровки
            // панелей) не затирается — поля, которые форма не правила, берутся
            // из записи менеджера.
            // Поля формы перечитываются из клона перестройкой списка ниже
            // (обработчик выбора), то есть взятое покажется.
            this.AdoptOutsideChanges(this.activeDeviceConfig);
            if (!this.manager.SaveConfig(this.activeDeviceConfig))
            {
                MessageBox.Show(Resources.ERRDuplicateConfigName);
                return;
            }
            // `AMBER186`: записано — временные матрицы окна матрицы на склад,
            // матрицы удалённых кривых со склада.
            this.CommitResponseMatrices(this.activeDeviceConfig, efficiencyBefore);
            this.AdoptClone(this.activeDeviceConfig, this.ManagerRecordOf(this.activeDeviceConfig));
            this.ResetActiveDeviceConfigDirty();
            // `AMBER184`: свой клон остаётся активным — конструкторы кривой живут.
            this.ListupConfigFiles(true);
        }

        // Token: 0x0600051D RID: 1309 RVA: 0x00020B2C File Offset: 0x0001ED2C
        string ConvertNameToFilename(string name)
        {
            char[] invalidFileNameChars = Path.GetInvalidFileNameChars();
            foreach (char oldChar in invalidFileNameChars)
            {
                name = name.Replace(oldChar, '_');
            }
            return name + ".xml";
        }

        // Token: 0x0600051E RID: 1310 RVA: 0x00020B70 File Offset: 0x0001ED70
        string AssignNewFilename()
        {
            for (int i = 1; i < 999; i++)
            {
                string text = Resources.NewDeviceConfigPrefix + "(" + i.ToString(CultureInfo.InvariantCulture) + ").xml";
                // `T266`: занятым считается и незагрузившийся файл на диске.
                if (!this.manager.IsFilenameTaken(text))
                {
                    return text;
                }
            }
            return null;
        }

        // Token: 0x0600051F RID: 1311 RVA: 0x00020C20 File Offset: 0x0001EE20
        void button5_Click(object sender, EventArgs e)
        {
            if (this.PulseStopInProgress || !this.ConfirmSaveDeviceConfig(true) || !this.TryStopPulseBeforeReplacing(null))
            {
                return;
            }
            base.Close();
        }

        // Token: 0x06000520 RID: 1312 RVA: 0x00020C34 File Offset: 0x0001EE34
        bool PulseStopInProgress => this.inputDeviceForm is AudioInputDeviceForm audio && audio.PulseStopInProgress;

        bool TryStopPulseBeforeReplacing(DeviceType type)
        {
            return !(this.inputDeviceForm is AudioInputDeviceForm audio)
                || type?.DeviceConfigFormType == typeof(AudioInputDeviceForm)
                || audio.TryStopPulseRecordingBeforeLeaving();
        }

        void PrepareDeviceForm(DeviceType type)
        {
            if (type != null)
            {
                if (this.inputDeviceForm == null || this.inputDeviceForm.GetType() != type.DeviceConfigFormType)
                {
                    if (this.inputDeviceForm != null)
                    {
                        this.inputDeviceForm.FormClosing();
                    }
                    this.inputDeviceForm = (InputDeviceForm)Activator.CreateInstance(type.DeviceConfigFormType, new object[]
                    {
                        this
                    });
                    this.tabPage3.Controls.Clear();
                    this.tabPage3.Controls.Add(this.inputDeviceForm);
                    // by the type Id, not by Name: Name is the caption from the resources ("AtomSpectra TCP/REST"),
                    // and the case labels are Ids - by Name the AtomSpectra TCP/REST branch was never taken (AMBER265)
                    switch (type.Id)
                    {
                        case "AtomSpectraVCP":
                            {
                                this.button13.Enabled = true;
                                this.button13.Visible = true;
                                this.button14.Enabled = true;
                                this.button14.Visible = true;

                                this.integerTextBox1.Enabled = true;
                                this.doubleTextBox6.Enabled = false;
                                this.doubleTextBox6.Text = "1";
                                this.ActiveDeviceConfig.ChannelPitch = 1;
                                break;
                            }
                        case "RadiaCode":
                            {
                                this.button13.Enabled = true;
                                this.button13.Visible = true;
                                this.button14.Enabled = false;
                                this.button14.Visible = false;

                                // set channels 1024, pitch = 1
                                this.integerTextBox1.Enabled = false;
                                this.doubleTextBox6.Enabled = false;
                                this.integerTextBox1.Text = "1024";
                                this.doubleTextBox6.Text = "1";
                                this.ActiveDeviceConfig.NumberOfChannels = 1024;
                                this.ActiveDeviceConfig.ChannelPitch = 1;
                                break;
                            }
                        case "Obsidian":
                            {
                                this.button13.Enabled = true;
                                this.button13.Visible = true;
                                this.button14.Enabled = false;
                                this.button14.Visible = false;

                                this.integerTextBox1.Enabled = false;
                                this.doubleTextBox6.Enabled = false;
                                this.integerTextBox1.Text = "1024";
                                this.doubleTextBox6.Text = "1";
                                this.ActiveDeviceConfig.NumberOfChannels = 1024;
                                this.ActiveDeviceConfig.ChannelPitch = 1;
                                break;
                            }
                        case AtomSpectraTcpDeviceConfig.DeviceTypeId:
                            {
                                // read the calibration from the device (-cal); writing it over TCP is not offered
                                this.button13.Enabled = true;
                                this.button13.Visible = true;
                                this.button14.Enabled = false;
                                this.button14.Visible = false;

                                this.integerTextBox1.Enabled = true;
                                this.doubleTextBox6.Enabled = false;
                                this.doubleTextBox6.Text = "1";
                                this.ActiveDeviceConfig.ChannelPitch = 1;
                                break;
                            }
                        case "AmplitudaUSB":
                            {
                                // no device-side calibration to read or write
                                this.button13.Enabled = false;
                                this.button13.Visible = false;
                                this.button14.Enabled = false;
                                this.button14.Visible = false;

                                // the 12-bit ADC code maps onto 4096/2048/1024/512/256 channels, pitch = 1
                                this.integerTextBox1.Enabled = true;
                                this.doubleTextBox6.Enabled = false;
                                this.doubleTextBox6.Text = "1";
                                this.ActiveDeviceConfig.ChannelPitch = 1;
                                int amplitudaShift;
                                if (!AmplitudaUsbAccumulator.TryGetShift(this.ActiveDeviceConfig.NumberOfChannels, out amplitudaShift))
                                {
                                    this.integerTextBox1.Text = "4096";
                                    this.ActiveDeviceConfig.NumberOfChannels = 4096;
                                }
                                break;
                            }
                        case "AmplitudaSerial":
                            {
                                // no device-side calibration to read or write
                                this.button13.Enabled = false;
                                this.button13.Visible = false;
                                this.button14.Enabled = false;
                                this.button14.Visible = false;

                                // the block sends pages of 512 channels, pitch = 1
                                this.integerTextBox1.Enabled = true;
                                this.doubleTextBox6.Enabled = false;
                                this.doubleTextBox6.Text = "1";
                                this.ActiveDeviceConfig.ChannelPitch = 1;
                                if (!AmplitudaSerialProtocol.IsValidChannelCount(this.ActiveDeviceConfig.NumberOfChannels))
                                {
                                    this.integerTextBox1.Text = "1024";
                                    this.ActiveDeviceConfig.NumberOfChannels = 1024;
                                }
                                break;
                            }
                        default:
                            {
                                this.button13.Enabled = false;
                                this.button13.Visible = false;
                                this.button14.Enabled = false;
                                this.button14.Visible = false;

                                this.integerTextBox1.Enabled = true;
                                this.doubleTextBox6.Enabled = true;
                                break;
                            }
                    }

                    this.inputDeviceForm.Initialize();
                    this.comboBox4.SelectedItem = type;
                    this.selectedDeviceIndex = this.comboBox4.SelectedIndex;
                    return;
                }
            }
            else
            {
                this.inputDeviceForm?.FormClosing();
                this.inputDeviceForm = new InputDeviceForm();
                this.comboBox4.SelectedItem = null;
                this.selectedDeviceIndex = -1;
                this.tabPage3.Controls.Clear();
                this.tabPage3.Controls.Add(this.inputDeviceForm);
            }
        }

        // Token: 0x06000521 RID: 1313 RVA: 0x00020D64 File Offset: 0x0001EF64
        void PrepareThermometerForm(ThermometerType type)
        {
            if (type != null)
            {
                if (this.thermometerForm == null || this.thermometerForm.GetType() != type.ThermometerFormType)
                {
                    if (this.thermometerForm != null)
                    {
                        this.thermometerForm.FormClosing();
                    }
                    this.thermometerForm = (ThermometerForm)Activator.CreateInstance(type.ThermometerFormType, new object[]
                    {
                        this
                    });
                    this.tabPage6.Controls.Clear();
                    this.tabPage6.Controls.Add(this.thermometerForm);
                    this.thermometerForm.Initialize();
                    this.comboBox1.SelectedItem = type;
                    this.selectedThermometerIndex = this.comboBox1.SelectedIndex;
                    return;
                }
            }
            else
            {
                this.thermometerForm = new ThermometerForm();
                this.comboBox1.SelectedItem = null;
                this.selectedThermometerIndex = -1;
                this.tabPage6.Controls.Clear();
                this.tabPage6.Controls.Add(this.thermometerForm);
            }
        }

        // Token: 0x06000522 RID: 1314 RVA: 0x00020E94 File Offset: 0x0001F094
        void LoadFormContents(DeviceConfigInfo config)
        {
            DeviceType.DeviceTypeMap.TryGetValue(config.DeviceType, out DeviceType type);
            if (!this.TryStopPulseBeforeReplacing(type))
            {
                return;
            }

            this.contentsLoading = true;
            this.LoadEfficiencyTab(config);
            this.LoadCrystalMaterial(config);
            this.textBox1.Text = config.Name;
            this.doubleTextBox5.Text = config.DefaultMeasurementTime.ToString(CultureInfo.InvariantCulture);
            this.integerTextBox1.Text = config.NumberOfChannels.ToString(CultureInfo.InvariantCulture);
            this.doubleTextBox6.Text = config.ChannelPitch.ToString(CultureInfo.InvariantCulture);
            this.tractCurvatureTextBox.Text = TractCurvatureText(config.TractCurvature);
            this.textBox19.Text = config.Note;
            this.deviceFormLoading = true;
            try
            {
                this.PrepareDeviceForm(type);
            }
            catch (Exception)
            {
                // ⛔ `T106`. Метод зовут отражением из пробы, то есть это
                // безоконный путь (`S100`): модальное окно здесь вешало бы
                // прогон насмерть. Сторож этого не видел, пока не научился
                // разбирать вызовы через отражение.
                AppUi.Report(Resources.ERRBTNotSupportedByOS,
                             Resources.ErrorDialogTitle, MessageBoxIcon.Hand);
                this.PrepareDeviceForm(null);
                this.DisableForm();
            }

            if (this.inputDeviceForm != null)
            {
                this.inputDeviceForm.LoadFormContents(config.InputDeviceConfig);
            }
            ThermometerType type2 = null;
            ThermometerType.ThermometerTypeMap.TryGetValue(config.ThermometerType, out type2);
            this.PrepareThermometerForm(type2);
            this.thermometerForm.LoadFormContents(config.ThermometerConfig);
            this.deviceFormLoading = false;
            var polynomial = config.EnergyCalibration as PolynomialEnergyCalibration;
            System.Windows.Forms.Control[] coefficientFields =
                { this.numericUpDown7, this.numericUpDown2, this.numericUpDown1, this.numericUpDown9, this.numericUpDown8 };
            for (int i = 0; i < coefficientFields.Length; i++)
            {
                coefficientFields[i].Enabled = polynomial != null;
                coefficientFields[i].Text = polynomial == null ? string.Empty
                    : i < polynomial.Coefficients.Length && i <= polynomial.PolynomialOrder
                        ? polynomial.Coefficients[i].ToString(CultureInfo.InvariantCulture) : "0";
            }
            this.textBox16.Text = string.Empty;
            if (polynomial == null)
            {
                this.textBox16.Text = Resources.ERRDeviceCalibrationUnsupported;
            }
            // (`AMBER280`) по Id типа, а не по имени (имя — подпись из ресурсов, `AMBER265`)
            else if (type != null && type.Id == "RadiaCode")
            {
                RadiaCodeDeviceConfig rc_config = (RadiaCodeDeviceConfig)config.InputDeviceConfig;
                if (rc_config.RC_EnergyCalibration != null)
                {
                    this.textBox16.Text = rc_config.RC_EnergyCalibration.ToString();
                    this.button14.Enabled = true;
                    this.button14.Visible = true;
                }
                else
                {
                    this.button14.Enabled = false;
                    this.button14.Visible = true;
                }
            }
            else if (type != null && type.Id == "Obsidian")
            {
                ObsidianDeviceConfig obs_config = (ObsidianDeviceConfig)config.InputDeviceConfig;
                this.button13.Enabled = true;
                this.button13.Visible = true;
                if (obs_config.OBS_EnergyCalibration != null)
                {
                    this.textBox16.Text = obs_config.OBS_EnergyCalibration.ToString();
                    this.button14.Enabled = true;
                    this.button14.Visible = true;
                }
                else
                {
                    this.button14.Enabled = false;
                    this.button14.Visible = true;
                }
            }

            // ⛔ `AMBER13`, решение Amber 10.09.2026 («Убрать в коде работу с
            // этими точками. При пересохранении конфига этот рудимент
            // исчезнет. Это legacy.»): ручной таблицы точек калибровки дозы на
            // вкладке больше нет, и читать их в форму больше некуда.
            FWHMPeakDetectionMethodConfig FWHMPeakDetectionMethodConfig = (FWHMPeakDetectionMethodConfig)config.PeakDetectionMethodConfig;
            this.numericUpDown4.Minimum = 1;
            this.numericUpDown4.Maximum = 10000;
            this.numericUpDown4.Increment = 1;
            this.numericUpDown4.Value = ClampNumericValue(this.numericUpDown4, FWHMPeakDetectionMethodConfig.Min_SNR);

            this.numericUpDown3.Minimum = 1;
            this.numericUpDown3.Maximum = 1000;
            this.numericUpDown3.Increment = 1;
            this.numericUpDown3.Value = ClampNumericValue(this.numericUpDown3, (decimal)FWHMPeakDetectionMethodConfig.Max_Items);

            this.numericUpDown6.Minimum = 0;
            this.numericUpDown6.Maximum = 100;
            this.numericUpDown6.Increment = 1;
            this.numericUpDown6.Value = ClampNumericValue(this.numericUpDown6, FWHMPeakDetectionMethodConfig.Tolerance);

            this.numericUpDown12.Minimum = 1;
            this.numericUpDown12.Maximum = 10000;
            this.numericUpDown12.Increment = 1;
            this.numericUpDown12.Value = ClampNumericValue(this.numericUpDown12, FWHMPeakDetectionMethodConfig.Min_Range);

            this.numericUpDown13.Minimum = 1;
            this.numericUpDown13.Maximum = 10000;
            this.numericUpDown13.Increment = 1;
            this.numericUpDown13.Value = ClampNumericValue(this.numericUpDown13, FWHMPeakDetectionMethodConfig.Max_Range);

            this.numericUpDown14.Minimum = 1;
            this.numericUpDown14.Maximum = 99;
            this.numericUpDown14.Increment = 1;
            this.numericUpDown14.Value = ClampNumericValue(this.numericUpDown14, FWHMPeakDetectionMethodConfig.Min_FWHM_Tol);

            this.numericUpDown15.Minimum = 101;
            this.numericUpDown15.Maximum = 199;
            this.numericUpDown15.Increment = 1;
            this.numericUpDown15.Value = ClampNumericValue(this.numericUpDown15, FWHMPeakDetectionMethodConfig.Max_FWHM_Tol);

            this.numericUpDown16.Minimum = 256;
            this.numericUpDown16.Maximum = config.NumberOfChannels;
            this.numericUpDown16.Increment = 1;
            if (FWHMPeakDetectionMethodConfig.Ch_Concat < config.NumberOfChannels && FWHMPeakDetectionMethodConfig.Ch_Concat > 256)
            {
                this.numericUpDown16.Value = (decimal)FWHMPeakDetectionMethodConfig.Ch_Concat;
            } else
            {
                this.numericUpDown16.Value = (decimal)config.NumberOfChannels;
            }

            this.numericUpDownWidenFactor.Minimum = (decimal)1.0;
            this.numericUpDownWidenFactor.Maximum = (decimal)3.0;
            this.numericUpDownWidenFactor.Increment = (decimal)0.05;
            this.numericUpDownWidenFactor.Value = ClampNumericValue(this.numericUpDownWidenFactor, (decimal)FWHMPeakDetectionMethodConfig.PeakWidthWidenFactor);
            this.centroidComCheckBox.Checked = FWHMPeakDetectionMethodConfig.UseCenterOfMassCentroid;

            LoadPeakShapeControls(FWHMPeakDetectionMethodConfig.FwhmCalibration);


            this.textBox17.Text = config.BackgroundSpectrumPathname;

            this.contentsLoading = false;

            // (`AMBER285`) Пустое «Вещество кристалла» — умолчанием из геометрии
            // кривых прибора. ПОСЛЕ снятия contentsLoading: выбор в списке
            // помечает прибор изменённым, в файл он уходит только «Сохранить».
            this.OfferCrystalFromGeometry(config);
        }

        public void LoadPeakFinderPresetContents(DeviceConfigInfo config)
        {
            this.contentsLoading = true;
            FWHMPeakDetectionMethodConfig FWHMPeakDetectionMethodConfig = (FWHMPeakDetectionMethodConfig)config.PeakDetectionMethodConfig;
            this.numericUpDown14.Value = ClampNumericValue(this.numericUpDown14, FWHMPeakDetectionMethodConfig.Min_FWHM_Tol);
            this.numericUpDown15.Value = ClampNumericValue(this.numericUpDown15, FWHMPeakDetectionMethodConfig.Max_FWHM_Tol);
            this.numericUpDown16.Value = ClampNumericValue(this.numericUpDown16, (decimal)FWHMPeakDetectionMethodConfig.Ch_Concat);
            this.numericUpDownWidenFactor.Value = ClampNumericValue(this.numericUpDownWidenFactor, (decimal)FWHMPeakDetectionMethodConfig.PeakWidthWidenFactor);
            this.centroidComCheckBox.Checked = FWHMPeakDetectionMethodConfig.UseCenterOfMassCentroid;
            this.numericUpDown12.Value = ClampNumericValue(this.numericUpDown12, FWHMPeakDetectionMethodConfig.Min_Range);
            LoadPeakShapeControls(FWHMPeakDetectionMethodConfig.FwhmCalibration);
            this.contentsLoading = false;
        }

        private static decimal ClampPeakShapeParameter(double value)
        {
            if (Double.IsNaN(value) || Double.IsInfinity(value))
            {
                return 1.0m;
            }

            if (value <= 0.1)
            {
                return 0.1m;
            }
            if (value >= 5.0)
            {
                return 5.0m;
            }

            return (decimal)value;
        }

        void LoadPeakShapeControls(FwhmCalibration fwhmCalibration)
        {
            expGaussExpLeftValue = ClampPeakShapeParameter(fwhmCalibration.ExpGaussExpLeftTail);
            expGaussExpRightValue = ClampPeakShapeParameter(fwhmCalibration.ExpGaussExpRightTail);
            voigtSigmaValue = ClampPeakShapeParameter(fwhmCalibration.VoigtSigma);
            voigtGammaValue = ClampPeakShapeParameter(fwhmCalibration.VoigtGamma);

            int peakType = fwhmCalibration.PeakType;
            if (!FwhmCalibration.IsSupportedPeakType(peakType))
            {
                peakType = FwhmCalibration.GaussianPeakType;
                fwhmCalibration.PeakType = peakType;
            }

            this.peakTypecomboBox.SelectedIndex = peakType;
            UpdatePeakShapeControlState();
        }

        void StoreCurrentPeakShapeParameters()
        {
            if (this.contentsLoading)
            {
                return;
            }

            if (this.peakTypecomboBox.SelectedIndex == FwhmCalibration.ExpGaussExpPeakType)
            {
                expGaussExpLeftValue = leftSkewnumericUpDown.Value;
                expGaussExpRightValue = rightSkewnumericUpDown.Value;
            }
            else if (this.peakTypecomboBox.SelectedIndex == FwhmCalibration.VoigtPeakType)
            {
                voigtSigmaValue = leftSkewnumericUpDown.Value;
                voigtGammaValue = rightSkewnumericUpDown.Value;
            }
        }

        void UpdatePeakShapeControlState()
        {
            bool showParameters = this.peakTypecomboBox.SelectedIndex != FwhmCalibration.GaussianPeakType;
            this.leftSkewlabel.Visible = showParameters;
            this.leftSkewnumericUpDown.Visible = showParameters;
            this.rightSkewlabel.Visible = showParameters;
            this.rightSkewnumericUpDown.Visible = showParameters;

            if (!showParameters)
            {
                return;
            }

            if (this.peakTypecomboBox.SelectedIndex == FwhmCalibration.ExpGaussExpPeakType)
            {
                this.leftSkewlabel.Text = expGaussExpLeftLabelText;
                this.rightSkewlabel.Text = expGaussExpRightLabelText;
                this.leftSkewnumericUpDown.Value = expGaussExpLeftValue;
                this.rightSkewnumericUpDown.Value = expGaussExpRightValue;
            }
            else
            {
                this.leftSkewlabel.Text = Resources.ResourceManager.GetString("VoigtRelativeSigmaLabel");
                this.rightSkewlabel.Text = Resources.ResourceManager.GetString("VoigtRelativeGammaLabel");
                this.leftSkewnumericUpDown.Value = voigtSigmaValue;
                this.rightSkewnumericUpDown.Value = voigtGammaValue;
            }
        }

        // Token: 0x06000523 RID: 1315 RVA: 0x000212F0 File Offset: 0x0001F4F0
        bool SaveFormContents(DeviceConfigInfo config)
        {
            this.saveRefusalReported = false;
            if (!DeviceConfigManager.TryGetPolynomialCalibration(config, out PolynomialEnergyCalibration polynomial))
            {
                this.saveRefusalReported = true;
                return false;
            }
            try
            {
                // ⛔ Три числа с шапки окна разбираются ДО первой записи (`A6`):
                //    прежде имя, файл и тип прибора были уже переписаны, когда
                //    разбор спотыкался на времени измерения или числе каналов, —
                //    и конфигурация, одна на всех, оставалась смесью нового со
                //    старым. (`AMBER280`) Разбора коэффициентов калибровки после
                //    записей больше нет вовсе: поля коэффициентов только
                //    показывают шкалу конфигурации.
                int defaultMeasurementTime = UserNumber.ParseInt(this.doubleTextBox5.Text);
                int numberOfChannels = UserNumber.ParseInt(this.integerTextBox1.Text);
                double channelPitch = UserNumber.ParseDouble(this.doubleTextBox6.Text);
                // (П316, Н12) Границы — тоже до первой записи (`A6`). Число каналов
                // ≤ 0 и отрицательный лимит времени прежде записывались в файл без
                // слова: прибор с «−5» каналами дал бы спектр отрицательной длины.
                // (П322, решения Amber 15.10.2026) Каналы — «64…65536 (Рекомендую)»:
                // те же границы, что у «Изменить число каналов» (`ChannelCountLimits`),
                // 2000000000 прежде записывалось и роняло набор нехваткой памяти.
                // Лимит времени — «0 — отказ (Рекомендую)»: 0 значил «предел уже
                // достигнут», и набор с такой конфигурацией молча не стартовал. Путь
                // набора не тронут — отказ здесь, в форме, как у отрицательного.
                if (!ChannelCountLimits.Accepts(numberOfChannels))
                {
                    AppUi.Report(string.Format(CultureInfo.InvariantCulture,
                                               Resources.ERRDeviceConfigChannelsNotPositive, this.integerTextBox1.Text,
                                               ChannelCountLimits.Min, ChannelCountLimits.Max),
                                 Resources.InvalidValueDialogTitle, MessageBoxIcon.Exclamation);
                    this.saveRefusalReported = true;
                    return false;
                }
                if (defaultMeasurementTime <= 0)
                {
                    AppUi.Report(string.Format(CultureInfo.InvariantCulture,
                                               Resources.ERRDeviceConfigTimeLimitNegative, this.doubleTextBox5.Text),
                                 Resources.InvalidValueDialogTitle, MessageBoxIcon.Exclamation);
                    this.saveRefusalReported = true;
                    return false;
                }
                // `AMBER155` (в): кривизна тракта разбирается ТУТ ЖЕ, до первой
                // записи (`A6`) — нечисло не должно оставить конфигурацию смесью.
                Action saveBleSelection = null;
                if ((this.inputDeviceForm is RadiaCodeDeviceForm radiaCodeForm
                        && !radiaCodeForm.TryPrepareSave(config.InputDeviceConfig, out saveBleSelection))
                    || (this.inputDeviceForm is ObsidianDeviceForm obsidianForm
                        && !obsidianForm.TryPrepareSave(config.InputDeviceConfig, out saveBleSelection)))
                {
                    return false;
                }

                double tractCurvature = this.TractCurvatureFromForm();
                if (config.Guid == null || config.Guid == "")
                {
                    config.Guid = Guid.NewGuid().ToString();
                }
                config.Name = this.textBox1.Text;
                config.Filename = this.textBox18.Text;
                DeviceType deviceType = (DeviceType)this.comboBox4.SelectedItem;
                ThermometerType thermometerType = (ThermometerType)this.comboBox1.SelectedItem;
                config.DeviceType = ((deviceType != null) ? deviceType.Id : "");
                config.ThermometerType = ((thermometerType != null) ? thermometerType.Id : "None");
                config.DefaultMeasurementTime = defaultMeasurementTime;
                config.NumberOfChannels = numberOfChannels;
                config.ChannelPitch = channelPitch;
                config.TractCurvature = tractCurvature;
                config.Note = this.textBox19.Text;
                // `A276`: вещество кристалла — ссылка на строку библиотеки, и
                // писать её надо ровно так же, как читаются имя и заметка:
                // разбора здесь нет, значит и спотыкаться нечему.
                config.CrystalMaterialName = this.CrystalMaterialFromForm();
                this.SaveEfficiencyTab(config);
                // (`AMBER280`) Калибровка 2-го порядка, которую пишет в прибор
                // «Записать в устройство» (Amber, дословно: «3. Оставить калибровку 2
                // порядка для устройств RadiaCode.»; Obsidian — «Да, как RadiaCode
                // (Рекомендую)»): шкала конфигурации степени 2 — она сама (копией).
                // Шкалу другой степени даёт калибровка спектра («Сохр. в конф. устр.»
                // кладёт рядом свою квадратичную подгонку) — запись формы её не трогает.
                // Прежде сюда же шла подгонка «Многоточечной калибровки» окна (снята).
                if (config.InputDeviceConfig is RadiaCodeDeviceConfig rc_config)
                {
                    if (polynomial.PolynomialOrder == 2)
                    {
                        rc_config.RC_EnergyCalibration = (PolynomialEnergyCalibration)polynomial.Clone();
                    }
                }
                else if (config.InputDeviceConfig is ObsidianDeviceConfig obs_config)
                {
                    if (polynomial.PolynomialOrder == 2)
                    {
                        obs_config.OBS_EnergyCalibration = (PolynomialEnergyCalibration)polynomial.Clone();
                    }
                }
                if (saveBleSelection != null)
                {
                    saveBleSelection();
                }
                else
                {
                    this.inputDeviceForm.SaveFormContents(config.InputDeviceConfig);
                }
                this.thermometerForm.SaveFormContents(config.ThermometerConfig);
                // ⛔ (`AMBER280`, 29.10.2026) КОЭФФИЦИЕНТЫ ШКАЛЫ ИЗ ПОЛЕЙ НЕ РАЗБИРАЮТСЯ.
                // Вопросником Amber того же дня, дословно: коэффициенты — «Только
                // показ». Шкалу конфигурации меняют калибровка спектра («Сохр. в
                // конф. устр.») и «Читать с устройства» — оба пишут саму шкалу, а
                // поля лишь показывают её. Прежде запись разбирала текст полей
                // обратно: поле печатает double пятнадцатью знаками, и шкала,
                // прочитанная из прибора, уходила в файл (и кнопкой «Записать в
                // устройство» обратно в прибор) соседним double, а не своей.
                // Опорные пики автокалибратора (`StabilizerConfig`) сняты вместе с ним
                // (Amber: «Автокалибратор - полностью удалить из бекмони.»).
                // ⛔ `AMBER13`/`AMBER18`: точек калибровки дозы у конфигурации
                // больше нет вовсе — `DeviceConfigInfo.DoseRateConfig` снят
                // целиком 12.09.2026 (решение (4) Amber 11.09.2026). Старый
                // элемент `<DoseRateConfig>` при чтении пропускается молча и
                // при пересохранении не пишется — рудимент исчезает, как
                // сказала Amber 10.09.2026; поставочные файлы не трогаются.
                FWHMPeakDetectionMethodConfig FWHMPeakDetectionMethodConfig = (FWHMPeakDetectionMethodConfig)config.PeakDetectionMethodConfig;
                FWHMPeakDetectionMethodConfig.Min_SNR = (double)this.numericUpDown4.Value;
                FWHMPeakDetectionMethodConfig.Max_Items = (int)this.numericUpDown3.Value;
                FWHMPeakDetectionMethodConfig.Tolerance = (double)this.numericUpDown6.Value;
                FWHMPeakDetectionMethodConfig.Min_Range = (double)this.numericUpDown12.Value;
                FWHMPeakDetectionMethodConfig.Max_Range = (double)this.numericUpDown13.Value;
                FWHMPeakDetectionMethodConfig.Min_FWHM_Tol = this.numericUpDown14.Value;
                FWHMPeakDetectionMethodConfig.Max_FWHM_Tol = this.numericUpDown15.Value;
                FWHMPeakDetectionMethodConfig.Ch_Concat = (int)this.numericUpDown16.Value;
                FWHMPeakDetectionMethodConfig.PeakWidthWidenFactor = (double)this.numericUpDownWidenFactor.Value;
                FWHMPeakDetectionMethodConfig.UseCenterOfMassCentroid = this.centroidComCheckBox.Checked;
                StoreCurrentPeakShapeParameters();
                FWHMPeakDetectionMethodConfig.FwhmCalibration.PeakType = peakTypecomboBox.SelectedIndex;
                FWHMPeakDetectionMethodConfig.FwhmCalibration.ExpGaussExpLeftTail = (double)expGaussExpLeftValue;
                FWHMPeakDetectionMethodConfig.FwhmCalibration.ExpGaussExpRightTail = (double)expGaussExpRightValue;
                FWHMPeakDetectionMethodConfig.FwhmCalibration.VoigtSigma = (double)voigtSigmaValue;
                FWHMPeakDetectionMethodConfig.FwhmCalibration.VoigtGamma = (double)voigtGammaValue;
                config.BackgroundSpectrumPathname = this.textBox17.Text;
            }
            catch (DeviceSaveRefusedException)
            {
                // (PR #37) The device page has already said in its own window why it refuses:
                // the general "Invalid input form" is not shown after it (as П316, Н12).
                this.saveRefusalReported = true;
                return false;
            }
            catch (Exception)
            {
                return false;
            }
            return true;
        }

        // ⛔ `getDouble` снят вместе с таблицей точек дозы (`AMBER13`,
        // 10.09.2026): единственными его читателями были четыре ячейки
        // `tableModel4`.

        // Token: 0x06000524 RID: 1316 RVA: 0x00021668 File Offset: 0x0001F868
        void EnableForm()
        {
            this.tabControl1.Enabled = true;
        }

        // Token: 0x06000525 RID: 1317 RVA: 0x00021678 File Offset: 0x0001F878
        void DisableForm()
        {
            this.tabControl1.Enabled = false;
        }

        // Token: 0x06000526 RID: 1318 RVA: 0x00021688 File Offset: 0x0001F888
        void table1_SelectionChanged(object sender, SelectionEventArgs e)
        {
            if (this.reenter)
            {
                return;
            }
            this.reenter = true;
            DeviceConfigInfo deviceConfigInfo = null;
            Row row = null;
            if (this.table1.SelectedItems.Length > 0)
            {
                deviceConfigInfo = (DeviceConfigInfo)this.table1.SelectedItems[0].Tag;
                row = this.table1.SelectedItems[0];
            }
            // ⛔ (`AMBER184`, 05.10.2026; решение Amber: «Не закрывать
            // (Рекомендую)») Переход — только выбор ДРУГОЙ конфигурации (по
            // Guid). Прежде сравнивались объекты, и перестройка списка после
            // своего «Сохранить» (Selections.Clear даёт пустой выбор, строка
            // получает новый клон) считалась переходом: конструктор кривой со
            // счётом закрывался, точки многоточечной калибровки стирались.
            bool switching = deviceConfigInfo != null
                && (this.activeDeviceConfig == null || deviceConfigInfo.Guid != this.activeDeviceConfig.Guid);
            if (switching && this.PulseStopInProgress)
            {
                this.ListupConfigFiles(true);
                this.reenter = false;
                return;
            }
            if (switching)
            {
                // Конструкторы кривой привязаны к прежнему клону конфигурации:
                // вместе с ним они и уходят, иначе их «Сохранить» писало бы в
                // объект, который больше ниоткуда не достижим. Закрываются ДО
                // вопроса о сохранении: закрытие помечает конфигурацию
                // изменённой, и сохранённую в конструкторе кривую можно
                // записать ответом «Да».
                this.CloseEfficiencyMakers();
            }
            // (`AMBER184`, остаток (2)) Посреди перестройки списка выбор
            // меняется сам — вопроса о сохранении здесь не задаём: его «Да» из
            // `UpdateModifiedConfigFile` писало клон формы поверх калибровки,
            // только что сохранённой панелью. Перестройка перехода не делает
            // (выбирается та же конфигурация), её вызывающие спрашивают сами.
            if (!this.listRebuilding && !this.ConfirmSaveDeviceConfig())
            {
                this.ListupConfigFiles(true);
                this.reenter = false;
                return;
            }
            if (switching)
            {
                DeviceType.DeviceTypeMap.TryGetValue(deviceConfigInfo.DeviceType, out DeviceType type);
                if (!this.TryStopPulseBeforeReplacing(type))
                {
                    this.ListupConfigFiles(true);
                    this.reenter = false;
                    return;
                }
            }
            if (deviceConfigInfo != null && row != null && row.TableModel != this.tableModel1)
            {
                // (`AMBER184`) Вопрос о сохранении перестроил список: прежняя
                // строка из таблицы снята, её Index не указывает никуда. Цель —
                // строка той же конфигурации в текущей таблице.
                foreach (Row current in this.tableModel1.Rows)
                {
                    DeviceConfigInfo currentInfo = current.Tag as DeviceConfigInfo;
                    if (currentInfo != null && currentInfo.Guid == deviceConfigInfo.Guid)
                    {
                        row = current;
                        deviceConfigInfo = currentInfo;
                        break;
                    }
                }
            }
            if (deviceConfigInfo != null && switching)
            {
                // (`AMBER184`, остаток (2)) Клон строки снят при перестройке
                // списка и мог устареть (флажки FSA пишутся в менеджер тихо, без
                // перестройки). Делаемая активной конфигурация получает свежий
                // клон и исходный снимок того же мгновения.
                DeviceConfigInfo record = this.ManagerRecordOf(deviceConfigInfo);
                if (record != null && !object.ReferenceEquals(record, deviceConfigInfo))
                {
                    deviceConfigInfo = record.Clone();
                    row.Tag = deviceConfigInfo;
                }
                this.AdoptClone(deviceConfigInfo, record);
            }
            if (deviceConfigInfo != null)
            {
                this.activeDeviceConfig = deviceConfigInfo;
                this.tableModel1.Selections.Clear();
                this.tableModel1.Selections.AddCell(row.Index, 0);
                try
                {
                    this.LoadFormContents(this.activeDeviceConfig);
                } catch (Exception ex)
                {
                    MessageBox.Show($"{Resources.ERRBTNotSupportedByOS} Message: {ex.Message}");
                    this.button4.Enabled = false;
                    this.button12.Enabled = false;
                    this.DisableForm();
                    this.reenter = false;
                    return;
                }
                this.button4.Enabled = true;
                this.button12.Enabled = true;
                this.EnableForm();
            }
            else
            {
                this.button4.Enabled = false;
                this.button12.Enabled = false;
                this.DisableForm();
            }
            this.reenter = false;
        }

        // Token: 0x06000527 RID: 1319 RVA: 0x000217AC File Offset: 0x0001F9AC
        /// <summary>
        /// Вторая дверь к сохранению конфигурации прибора — вопрос «сохранить
        /// изменения?» при закрытии окна, при заведении и копировании
        /// конфигурации и при переходе на другую строку списка.
        ///
        /// ⛔ Прежде она звала <see cref="SaveFormContents"/> и ВЫБРАСЫВАЛА его
        /// ответ (`A6`), тогда как кнопка «Сохранить» тот же ответ читала и
        /// ругалась <c>ERRInvalidInputForm</c>. Одна и та же введённая ерунда по
        /// кнопке отвергалась, а по вопросу проглатывалась — и уезжала на диск.
        ///
        /// ⚠ Почему при отказе окно ОСТАЁТСЯ ОТКРЫТЫМ: человек ответил «да,
        /// сохранить», сохранить нельзя, и превращать его «да» в «нет» молча
        /// нельзя — отказ от правок у него уже есть отдельной кнопкой «Нет».
        /// Обе соседние беды этого же метода (<c>CalibrationFunctionError</c>,
        /// <c>ERRDuplicateConfigName</c>) поступают так же.
        /// </summary>
        bool ConfirmSaveDeviceConfig()
        {
            return this.ConfirmSaveDeviceConfig(false);
        }

        /// <param name="leaving">(`AMBER184`) Форма уходит с этой конфигурации —
        /// закрывается или переходит на новую/копию: конструкторы кривой уходят
        /// вместе с конфигурацией (как при смене строки списка), перепривязывать
        /// их незачем.</param>
        bool ConfirmSaveDeviceConfig(bool leaving)
        {
            if (this.activeDeviceConfig != null && this.activeDeviceConfig.Dirty)
            {
                // (проверка экраном 07.11.2026) изменение, сделанное окном, а не человеком, названо в вопросе
                string question = Resources.MSGConfirmSaveConfig;
                string offered = this.CrystalOfferNote();
                if (offered != null)
                {
                    question += "\n\n" + offered;
                }
                DialogResult dialogResult = MessageBox.Show(question, Resources.ConfirmationDialogTitle, MessageBoxButtons.YesNo, MessageBoxIcon.Exclamation);
                if (dialogResult == DialogResult.Yes)
                {
                    if (!DeviceConfigManager.TryGetPolynomialCalibration(this.activeDeviceConfig, out PolynomialEnergyCalibration pe)) return false;
                    if (!pe.CheckCalibration(channels: this.activeDeviceConfig.NumberOfChannels))
                    {
                        MessageBox.Show(Resources.CalibrationFunctionError);
                        return false;
                    }
                    // (П318) «Да» — это запись: поле, покинутое без проверки («Закрыть»,
                    // крестик), проверяется здесь (`FieldsValid`); с П320 («Вернуть прежнее»)
                    // нечисло в нём молча становится прежним числом, и запись идёт им.
                    if (!this.FieldsValid())
                    {
                        return false;
                    }
                    if (!this.SaveFormContents(this.activeDeviceConfig))
                    {
                        if (!this.saveRefusalReported)
                        {
                            MessageBox.Show(Resources.ERRInvalidInputForm);
                        }
                        return false;
                    }
                    // `AMBER186`: снимок кривых на диске ДО записи — см. `button6_Click`.
                    List<string> efficiencyBefore = this.SavedEfficiencyGuids(this.activeDeviceConfig);
                    // `AMBER184` (2): записанное мимо формы не затирается — см. `button6_Click`.
                    this.AdoptOutsideChanges(this.activeDeviceConfig);
                    if (!this.manager.SaveConfig(this.activeDeviceConfig))
                    {
                        MessageBox.Show(Resources.ERRDuplicateConfigName);
                        return false;
                    }
                    this.CommitResponseMatrices(this.activeDeviceConfig, efficiencyBefore);
                    this.AdoptClone(this.activeDeviceConfig, this.ManagerRecordOf(this.activeDeviceConfig));
                }
                else
                {
                    DeviceConfigInfo rejected = this.activeDeviceConfig;
                    DeviceConfigInfo record = this.ManagerRecordOf(rejected);
                    List<string> restored = new List<string>();
                    // (`AMBER285`) «Нет» при кристалле, подставленном окном из
                    // геометрии, — отказ и от него: перечитанный ниже прибор
                    // кристалла снова не получает, пока окно открыто.
                    if (rejected.Guid != null && rejected.Guid == this.crystalDefaultOffered)
                    {
                        this.crystalDefaultDeclined.Add(rejected.Guid);
                    }
                    if (record == null)
                    {
                        // (`AMBER201`, Р4) Возвращаться НЕКУДА: у отвергнутого
                        // объекта нет записи в менеджере. Так бывает с объектом,
                        // пришедшим снаружи, — `MainForm.ShowDeviceConfigForm`
                        // отдаёт форме конфигурацию из спектра, а спектр бывает
                        // снят чужим прибором, которого в списке нет. Прежде
                        // `DeviceConfigMap[…]` бросал `KeyNotFoundException`
                        // из ответа «Нет». Правки отвергнуты — форма гаснет, как
                        // после удаления конфигурации; конструкторы кривой уходят
                        // вместе с объектом.
                        this.CloseEfficiencyMakers();
                        EfficiencyMaker.ResponseMatrixStore.DiscardPending(EfficiencyGuids(rejected));
                        this.ResetActiveDeviceConfigDirty();
                        this.activeDeviceConfig = null;
                        this.DisableForm();
                        this.ListupConfigFiles();
                        return true;
                    }
                    if (leaving)
                    {
                        // Форма уходит с конфигурации — конструкторы вместе с ней.
                        this.CloseEfficiencyMakers();
                        this.activeDeviceConfig = record.Clone();
                        this.AdoptClone(this.activeDeviceConfig, record);
                    }
                    else
                    {
                        // ⛔ (`AMBER184`, остаток (1), 05.10.2026; решение Amber
                        // вопросником, дословно: «Не закрывать (Рекомендую)»)
                        // Правки отвергнуты, клон заменяется свежим — открытые
                        // на прежнем клоне конструкторы кривой ПЕРЕПРИВЯЗЫВАЮТСЯ
                        // к той же кривой нового клона. Прежде они закрывались:
                        // после «New...» (метит конфигурацию изменённой ДО
                        // открытия конструктора) ответ «Нет» на смене вкладки
                        // уносил геометрию, посчитанную кривую и идущий счёт.
                        // Кривой в сохранённой конфигурации нет — окно с
                        // несохранённой работой спрашивает, вернуть ли её.
                        // Новый клон делается активным ДО перепривязки: окно,
                        // которое закроется, не должно пометить изменённым его.
                        this.activeDeviceConfig = record.Clone();
                        this.AdoptClone(this.activeDeviceConfig, record);
                        restored = this.RebindEfficiencyMakers(this.activeDeviceConfig);
                    }
                    // `AMBER186`: правки отвергнуты — временные матрицы окна
                    // матрицы снимаются, склад остаётся прежним вместе с геометрией.
                    // (`AMBER184`) Кроме возвращённых в конфигурацию кривых: их
                    // матрица ждёт сохранения вместе с ними.
                    List<string> discard = new List<string>();
                    foreach (string guid in EfficiencyGuids(rejected))
                    {
                        if (!restored.Contains(guid))
                        {
                            discard.Add(guid);
                        }
                    }
                    EfficiencyMaker.ResponseMatrixStore.DiscardPending(discard);
                    this.ResetActiveDeviceConfigDirty();
                    if (restored.Count > 0)
                    {
                        this.SetActiveDeviceConfigDirty();
                    }
                    this.ListupConfigFiles(true);
                    return true;
                }
                this.ResetActiveDeviceConfigDirty();
                // `AMBER184`: активный клон — записанный или только что снятый
                // с менеджера — остаётся в строке тем же объектом.
                this.ListupConfigFiles(true);
            }
            return true;
        }

        // Token: 0x06000528 RID: 1320 RVA: 0x00021858 File Offset: 0x0001FA58
        void textBox1_TextChanged(object sender, EventArgs e)
        {
            this.textBox18.Text = this.ConvertNameToFilename(this.textBox1.Text);
            this.SetActiveDeviceConfigDirty();
        }

        // Token: 0x06000529 RID: 1321 RVA: 0x0002187C File Offset: 0x0001FA7C
        void doubleTextBox5_TextChanged(object sender, EventArgs e)
        {
            this.SetActiveDeviceConfigDirty();
        }

        // Token: 0x0600052A RID: 1322 RVA: 0x00021884 File Offset: 0x0001FA84
        void integerTextBox1_TextChanged(object sender, EventArgs e)
        {
            this.SetActiveDeviceConfigDirty();
        }

        // Token: 0x0600052B RID: 1323 RVA: 0x0002188C File Offset: 0x0001FA8C
        void doubleTextBox6_TextChanged(object sender, EventArgs e)
        {
            this.SetActiveDeviceConfigDirty();
        }

        // Token: 0x0600052C RID: 1324 RVA: 0x00021894 File Offset: 0x0001FA94
        void textBox19_TextChanged(object sender, EventArgs e)
        {
            this.SetActiveDeviceConfigDirty();
        }

        // ------------------------------------------------------------------
        // КРИВИЗНА ТРАКТА (`AMBER155` (в), П220; графа — решение Amber
        // 02.10.2026 «Да, после слияния П220 (Рекомендую)», полоса П230).
        //
        // Поле `DeviceConfigInfo.TractCurvature` (κ, 1/МэВ, умолчание 0)
        // читает разбор FSA (`FsaAnalyzer.AdoptDevice`); до П230 задать его
        // можно было только правкой XML руками.
        //
        // Ввод разбирается ТЕМ ЖЕ `UserNumber`, что у соседних графок
        // (`A244`): сперва инвариант (точка), затем культура системы, без
        // разделителя разрядов. Отказ ввода словами даёт сам `DoubleTextBox`
        // (`ERRInputNumber`, как у шага канала), отказ сохранения —
        // `ERRInvalidInputForm` у вызывающих `SaveFormContents`.
        // ------------------------------------------------------------------

        /// <summary>
        /// Число графы для показа: инвариант, без группировки, «R» — круг
        /// «показ → сохранение» не теряет ни знака (0.0026 остаётся 0.0026).
        /// </summary>
        static string TractCurvatureText(double curvature)
        {
            double shown = double.IsNaN(curvature) || double.IsInfinity(curvature) ? 0.0 : curvature;
            return shown.ToString("R", CultureInfo.InvariantCulture);
        }

        /// <summary>
        /// Кривизна тракта из графы. Пусто — умолчание 0 (прямой тракт), как у
        /// конфигурации без элемента. ⛔ Нечисло, NaN и бесконечность — ОТКАЗ
        /// исключением (окна здесь нет: метод зовёт и проба отражением):
        /// `double.TryParse` берёт «NaN» и «Infinity», а такое κ разбор молча
        /// сбросил бы в нуль (`AdoptDevice`) — человек думал бы, что задал.
        /// </summary>
        double TractCurvatureFromForm()
        {
            string text = (this.tractCurvatureTextBox.Text ?? "").Trim();
            if (text.Length == 0)
            {
                return 0.0;
            }

            double value = UserNumber.ParseDouble(text);
            if (double.IsNaN(value) || double.IsInfinity(value))
            {
                throw new FormatException(text + " is not a finite number");
            }

            return value;
        }

        void tractCurvatureTextBox_TextChanged(object sender, EventArgs e)
        {
            this.SetActiveDeviceConfigDirty();
        }

        // ------------------------------------------------------------------
        // ВЕЩЕСТВО КРИСТАЛЛА (`A276`, решение Amber 06.09.2026: «поле в
        // конфигурации прибора, выбор вещества из библиотеки»).
        //
        // Почему список, а не ввод имени руками. Имя здесь — ССЫЛКА на строку
        // библиотеки веществ, и по опечатке состава не найти: `CrystalFractionsOf`
        // вернула бы пусто, отбор родителей образов вылета остался бы при одном
        // запасе по энергии, и человек об этом никак бы не узнал. Список
        // опечатку исключает по устройству.
        //
        // ⛔ Имён веществ в коде при этом НЕ ПОЯВЛЯЕТСЯ (решение Amber
        // 01.09.2026): список берётся у библиотеки целиком, а в конфигурацию
        // уезжает `Entry.Name` той строки, которую человек выбрал.
        // ------------------------------------------------------------------

        /// <summary>
        /// «Вещество не названо» — своим ТИПОМ, а не пустой строкой.
        ///
        /// ⚠ Отличать пункт «не задано» от имени вещества по ТЕКСТУ нельзя:
        /// текст переводится, а сравнение с переводом молча разошлось бы с
        /// русским сателлитом. По ссылке на строку — тоже: интернирование строк
        /// делает <c>ReferenceEquals</c> непредсказуемым. Отдельный тип
        /// отвечает на вопрос «это пункт „не задано“?» однозначно и без текста.
        /// </summary>
        sealed class CrystalMaterialNone
        {
            readonly string caption;

            public CrystalMaterialNone(string caption)
            {
                this.caption = caption ?? "";
            }

            public override string ToString()
            {
                return this.caption;
            }
        }

        /// <summary>
        /// Наполнить список веществ кристалла и выбрать в нём то, что названо у
        /// прибора.
        ///
        /// Список строится ПРИ КАЖДОЙ ЗАГРУЗКЕ конфигурации, а не один раз в
        /// конструкторе: библиотеку веществ правит человек (редактор веществ
        /// открывается из того же окна, `E20`), и список, собранный при
        /// открытии формы, показывал бы вчерашнюю библиотеку.
        ///
        /// ⛔ ВЕЩЕСТВО, КОТОРОГО В СПИСКЕ НЕТ, ДОБАВЛЯЕТСЯ ОТДЕЛЬНОЙ СТРОКОЙ, и
        /// это не украшение. Имя в конфигурации могло пережить правку
        /// библиотеки (вещество переименовали, сменили ему вид, удалили).
        /// Молча показать «не задано» значило бы стереть настройку человека
        /// первым же сохранением — и стереть незаметно, потому что окно
        /// выглядело бы так, будто её и не было.
        /// </summary>
        void LoadCrystalMaterial(DeviceConfigInfo config)
        {
            ComboBox combo = this.crystalMaterialCombo;
            combo.Items.Clear();

            var none = new CrystalMaterialNone(this.CrystalMaterialNotSetCaption());
            combo.Items.Add(none);
            object chosen = none;

            string wanted = config != null ? config.CrystalMaterialName : null;
            foreach (BecquerelMonitor.EfficiencyMaker.GeometryMaterialLibrary.Entry entry
                     in BecquerelMonitor.EfficiencyMaker.GeometryMaterialLibrary.Of(
                         BecquerelMonitor.EfficiencyMaker.GeometryMaterialLibrary.MaterialKind.Crystal))
            {
                combo.Items.Add(entry);
            }

            if (!string.IsNullOrEmpty(wanted))
            {
                chosen = this.CrystalComboItem(wanted, true);
            }

            combo.SelectedItem = chosen;
        }

        /// <summary>
        /// Строка списка веществ кристалла для имени вещества — то сопоставление,
        /// которым <see cref="LoadCrystalMaterial"/> ищет поле прибора, а
        /// (`AMBER285`) окно — кристалл геометрии: по имени вещества без учёта
        /// регистра, первая подходящая строка списка (кристаллы библиотеки).
        /// Нет среди них — запасной путь: вещество с таким именем в библиотеке ещё
        /// есть, но лежит уже не среди кристаллов, — берётся оно как есть; нет
        /// вовсе — остаётся само имя, чтобы сохранение его не потеряло. Запасная
        /// строка добавляется в список, только если <paramref name="add"/>.
        /// </summary>
        object CrystalComboItem(string name, bool add)
        {
            ComboBox combo = this.crystalMaterialCombo;
            foreach (object item in combo.Items)
            {
                var entry = item as BecquerelMonitor.EfficiencyMaker.GeometryMaterialLibrary.Entry;
                string itemName = entry != null ? entry.Name : item as string;
                if (itemName != null && string.Equals(itemName, name, StringComparison.OrdinalIgnoreCase))
                {
                    return item;
                }
            }

            BecquerelMonitor.EfficiencyMaker.GeometryMaterialLibrary.Entry aside =
                BecquerelMonitor.EfficiencyMaker.GeometryMaterialLibrary.ByName(name);
            object fallback = aside != null ? (object)aside : name;
            if (add)
            {
                combo.Items.Add(fallback);
            }

            return fallback;
        }

        /// <summary>
        /// Имя вещества, выбранного в списке, для записи в конфигурацию. Пункт
        /// «не задано» даёт пустую строку — то же самое, что у конфигурации, где
        /// этого поля нет вовсе.
        /// </summary>
        string CrystalMaterialFromForm()
        {
            object item = this.crystalMaterialCombo.SelectedItem;
            var entry = item as BecquerelMonitor.EfficiencyMaker.GeometryMaterialLibrary.Entry;
            if (entry != null)
            {
                return entry.Name ?? "";
            }

            // Строкой в списке лежит только имя, пережившее пропажу вещества из
            // библиотеки (см. LoadCrystalMaterial): его надо вернуть в файл, а
            // не потерять.
            string lost = item as string;
            return lost ?? "";
        }

        /// <summary>
        /// Подпись пункта «не задано». Берётся из ресурсов САМОЙ ФОРМЫ (пара
        /// <c>DeviceConfigForm.resx</c> / <c>DeviceConfigForm.ru.resx</c>), там
        /// же, где лежат подпись поля и раскладка, — а не из общих
        /// <c>Properties.Resources</c>: строка нужна ровно этому списку и
        /// нигде больше.
        /// </summary>
        string CrystalMaterialNotSetCaption()
        {
            string caption = new ComponentResourceManager(typeof(DeviceConfigForm))
                .GetString("crystalMaterialNotSet");
            return caption ?? "";
        }

        void crystalMaterialCombo_SelectedIndexChanged(object sender, EventArgs e)
        {
            if (this.contentsLoading)
            {
                return;
            }

            this.SetActiveDeviceConfigDirty();
        }

        // ------------------------------------------------------------------
        // ВЕЩЕСТВО КРИСТАЛЛА УМОЛЧАНИЕМ ИЗ ГЕОМЕТРИИ (`AMBER285`, 02.11.2026).
        //
        // Amber, консоль, дословно: «Запиши задачу, если в геометрии у прибора,
        // задаётся кристалл детектора, то брать его умолчанием где указано на
        // картинке. Если создаётся геометрия с другим кристаллом детектора в этом
        // приборе, спрашивать про это умолчание.» Вопросником того же дня,
        // дословно: существующие приборы — «При открытии в окне прибора, файл —
        // вашим «Сохранить» (Рекомендую)»; когда спрашивать — «При сохранении
        // новой и изменённой геометрии (Рекомендую)».
        //
        // ⛔ Заполняет только ОКНО. Загрузка конфигураций (`DeviceConfigManager`),
        // пробы и корпус поля не трогают: в файл оно попадает лишь кнопкой
        // «Сохранить» (или «Да» на «Сохранить изменения?»). Геометрия кривой
        // спектра первична и для кривой света вкладки FWHM, и для FSA; поле —
        // их запасной источник (`A276`), порядок не меняется.
        // ------------------------------------------------------------------

        /// <summary>
        /// (`AMBER285`) Guid приборов, у которых человек В ЭТОМ ОКНЕ отказался от
        /// кристалла геометрии: ответил «Нет» на «Сохранить изменения?», когда
        /// кристалл был предложен окном, или «Оставить не заданным» при разных
        /// кристаллах. Без этого «Нет» не держалось бы: ответ перечитывает прибор
        /// из файла (<see cref="ConfirmSaveDeviceConfig(bool)"/>), загрузка снова
        /// подставила бы кристалл и пометила прибор изменённым, и вопрос
        /// «Сохранить?» вставал бы на каждой смене вкладки. Живёт, пока открыто
        /// окно; открытое заново предлагает снова.
        /// </summary>
        readonly HashSet<string> crystalDefaultDeclined = new HashSet<string>(StringComparer.Ordinal);

        /// <summary>(`AMBER285`) Guid прибора, которому окно последним подставило кристалл геометрии.</summary>
        string crystalDefaultOffered;

        /// <summary>(проверка экраном 07.11.2026) Имя кристалла, подставленного прибору <see cref="crystalDefaultOffered"/>.</summary>
        string crystalDefaultOfferedName;

        /// <summary>(проверка экраном 07.11.2026, критик `critUi2`) Кристалл <see cref="crystalDefaultOfferedName"/> выбрал человек, а не окно.</summary>
        bool crystalDefaultChosenByPerson;

        /// <summary>
        /// (проверка экраном 07.11.2026) Почему прибор изменён, если человек его не правил: окно
        /// само подставило кристалл геометрии в пустое поле (`AMBER285`, решение Amber 02.11.2026
        /// «При открытии в окне прибора, файл — вашим «Сохранить»»). Вопрос «Конфигурационный
        /// файл был изменён. Сохранить?» вставал после одного выбора строки и просмотра окна
        /// матрицы (прибор с пустым полем и кривой, у геометрии которой есть кристалл) — и читался
        /// как ложный: правок не было. Теперь он называет подстановку. Кристалл, выбранный
        /// человеком (окно выбора из разных кристаллов, «Да» на вопрос о новой геометрии),
        /// назван выбором человека (`crystalChosenNote`), а не подстановкой окна. null —
        /// подстановки нет, её сменили в списке или она уже в файле. Открыто пробе.
        /// </summary>
        internal string CrystalOfferNote()
        {
            DeviceConfigInfo config = this.activeDeviceConfig;
            if (config == null || string.IsNullOrEmpty(config.Guid) || config.Guid != this.crystalDefaultOffered
                || string.IsNullOrEmpty(this.crystalDefaultOfferedName)
                || !string.Equals(this.CrystalMaterialFromForm(), this.crystalDefaultOfferedName, StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            DeviceConfigInfo saved = this.ManagerRecordOf(config);
            if (saved != null && string.Equals(saved.CrystalMaterialName ?? "", this.crystalDefaultOfferedName, StringComparison.OrdinalIgnoreCase))
            {
                return null;   // уже в файле
            }

            string format = new ComponentResourceManager(typeof(DeviceConfigForm))
                .GetString(this.crystalDefaultChosenByPerson ? "crystalChosenNote" : "crystalOfferedNote");
            if (string.IsNullOrEmpty(format))
            {
                return null;
            }

            return string.Format(CultureInfo.InvariantCulture, format,
                                 Convert.ToString(this.CrystalComboItem(this.crystalDefaultOfferedName, false), CultureInfo.InvariantCulture));
        }

        /// <summary>(`AMBER285`) Guid прибора, для которого выбор из разных кристаллов уже ждёт в очереди окна.</summary>
        string crystalChoiceQueued;

        /// <summary>(`AMBER285`) Кристалл геометрий прибора и кривые, у которых он стоит.</summary>
        internal sealed class GeometryCrystal
        {
            public string Name;
            public readonly List<string> Curves = new List<string>();
        }

        /// <summary>
        /// (`AMBER285`) Имя вещества кристалла геометрии; пусто — геометрии нет
        /// или кристалл в ней не назван.
        /// </summary>
        internal static string CrystalNameOf(EfficiencyMaker.GeometryModel geometry)
        {
            if (geometry == null || geometry.Crystal == null || geometry.Crystal.Name == null)
            {
                return "";
            }

            return geometry.Crystal.Name.Trim();
        }

        /// <summary>
        /// (`AMBER285`) Разные кристаллы геометрий кривых прибора — по имени
        /// вещества без учёта регистра (как сопоставляет <see cref="LoadCrystalMaterial"/>),
        /// в порядке кривых. Кривые без геометрии и геометрии без названного
        /// кристалла не в счёт. Без окна — его мерит проба.
        /// </summary>
        internal static List<GeometryCrystal> GeometryCrystalsOf(DeviceConfigInfo config)
        {
            var list = new List<GeometryCrystal>();
            if (config == null || config.EfficiencyConfigs == null)
            {
                return list;
            }

            foreach (EfficiencyConfigData curve in config.EfficiencyConfigs)
            {
                string name = CrystalNameOf(curve == null ? null : curve.Geometry);
                if (name.Length == 0)
                {
                    continue;
                }

                GeometryCrystal found = list.Find(
                    c => string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase));
                if (found == null)
                {
                    found = new GeometryCrystal { Name = name };
                    list.Add(found);
                }

                found.Curves.Add(curve.Name ?? "");
            }

            return list;
        }

        /// <summary>
        /// (`AMBER285`) Загрузка прибора в окно: поле «Вещество кристалла» пустое,
        /// а у кривых прибора есть геометрия с кристаллом, — окно показывает этот
        /// кристалл вместо «(не задано)» и помечает прибор изменённым.
        ///
        ///   * кристалл у всех геометрий один — он и ставится;
        ///   * кристаллы РАЗНЫЕ — окно не выбирает само (решение Amber: «тоже
        ///     спрашиваем, а не выбираем сами»), а спрашивает, какой взять
        ///     (<see cref="QueueCrystalChoice"/>); ответ «Оставить не заданным»
        ///     оставляет поле пустым;
        ///   * геометрии с кристаллом нет — поле не трогается.
        ///
        /// Только у прибора, который окно правит (<see cref="activeDeviceConfig"/>):
        /// проба, зовущая загрузку отражением на чужом объекте, поля не получает.
        /// </summary>
        void OfferCrystalFromGeometry(DeviceConfigInfo config)
        {
            if (config == null || !object.ReferenceEquals(config, this.activeDeviceConfig)
                || !string.IsNullOrEmpty(config.CrystalMaterialName)
                || (config.Guid != null && this.crystalDefaultDeclined.Contains(config.Guid)))
            {
                return;
            }

            List<GeometryCrystal> crystals = GeometryCrystalsOf(config);
            if (crystals.Count == 0)
            {
                return;
            }

            if (crystals.Count > 1)
            {
                this.QueueCrystalChoice(config.Guid);
                return;
            }

            this.SetCrystalFromGeometry(crystals[0].Name);
        }

        /// <summary>
        /// (`AMBER285`) Поставить кристалл геометрии в список и пометить прибор
        /// изменённым (выбор в списке зовёт <see cref="SetActiveDeviceConfigDirty"/>
        /// и сам; явный вызов — на случай, когда строка уже стояла).
        /// <paramref name="chosenByPerson"/> — кристалл выбрал человек (окно выбора из разных
        /// кристаллов, «Да» на вопрос о новой геометрии), а не окно само: так его и называет
        /// вопрос «Сохранить?» (<see cref="CrystalOfferNote"/>).
        /// </summary>
        void SetCrystalFromGeometry(string crystal, bool chosenByPerson = false)
        {
            this.crystalMaterialCombo.SelectedItem = this.CrystalComboItem(crystal, true);
            if (this.activeDeviceConfig != null)
            {
                this.crystalDefaultOffered = this.activeDeviceConfig.Guid;
                this.crystalDefaultOfferedName = crystal;
                this.crystalDefaultChosenByPerson = chosenByPerson;
            }

            this.SetActiveDeviceConfigDirty();
        }

        /// <summary>
        /// (`AMBER285`) Разные кристаллы у кривых — спросить, какой взять. Вопрос
        /// ставится в очередь окна (<c>BeginInvoke</c>), а не задаётся посреди
        /// загрузки: загрузку зовут обработчик выбора строки, перестройка списка и
        /// событие <c>Load</c>, когда окно ещё не на экране. К моменту вопроса
        /// прибор перечитывается заново — по Guid: строка списка могла получить
        /// свежий клон.
        ///
        /// ⛔ Без окон (`S100`, проба зовёт загрузку отражением — память
        /// `headless-run-blocks-on-dialog`) вопроса нет: поле остаётся пустым.
        /// Шов стенда (<see cref="AppUi.Probe"/>) отвечает только «да/нет» — выбора
        /// из списка он не умеет, и при нём поле тоже остаётся пустым.
        /// </summary>
        void QueueCrystalChoice(string guid)
        {
            if (!AppUi.HasWindows || AppUi.Probe != null || this.IsDisposed || !this.IsHandleCreated
                || string.IsNullOrEmpty(guid) || guid == this.crystalChoiceQueued)
            {
                return;
            }

            this.crystalChoiceQueued = guid;
            this.BeginInvoke((MethodInvoker)delegate
            {
                this.crystalChoiceQueued = null;
                DeviceConfigInfo now = this.activeDeviceConfig;
                if (this.IsDisposed || !this.Visible || now == null || now.Guid != guid
                    || !string.IsNullOrEmpty(now.CrystalMaterialName)
                    || this.CrystalMaterialFromForm().Length > 0
                    || this.crystalDefaultDeclined.Contains(guid))
                {
                    return;
                }

                List<GeometryCrystal> crystals = GeometryCrystalsOf(now);
                if (crystals.Count == 0)
                {
                    return;
                }

                string chosen = crystals.Count == 1 ? crystals[0].Name : this.AskCrystalChoice(crystals);
                if (chosen == null)
                {
                    this.crystalDefaultDeclined.Add(guid);
                    return;
                }

                this.SetCrystalFromGeometry(chosen, crystals.Count > 1);
            });
        }

        /// <summary>
        /// (`AMBER285`) Окно выбора кристалла: по строке на каждый кристалл (имя —
        /// как в списке «Вещество кристалла», в скобках — кривые с ним) и две
        /// кнопки. null — «Оставить не заданным» или окно закрыто.
        /// </summary>
        string AskCrystalChoice(List<GeometryCrystal> crystals)
        {
            using (Form dialog = new Form())
            {
                dialog.Text = FormString("crystalFromGeometryChoiceTitle", "Crystal Material");
                dialog.FormBorderStyle = FormBorderStyle.FixedDialog;
                dialog.MinimizeBox = false;
                dialog.MaximizeBox = false;
                dialog.ShowInTaskbar = false;
                dialog.StartPosition = FormStartPosition.CenterParent;
                dialog.Icon = Resources.becqmoni;
                dialog.AutoSize = true;
                dialog.AutoSizeMode = AutoSizeMode.GrowAndShrink;
                dialog.Padding = new Padding(12);

                FlowLayoutPanel column = new FlowLayoutPanel
                {
                    FlowDirection = FlowDirection.TopDown,
                    WrapContents = false,
                    AutoSize = true,
                    AutoSizeMode = AutoSizeMode.GrowAndShrink,
                    Dock = DockStyle.Fill,
                };

                column.Controls.Add(new Label
                {
                    AutoSize = true,
                    MaximumSize = new Size(440, 0),
                    Margin = new Padding(0, 0, 0, 8),
                    Text = FormString("crystalFromGeometryChoicePrompt",
                        "The geometries of this device's efficiency curves have different crystals."
                        + " Which one should be the device's crystal material?"),
                });

                string itemFormat = FormString("crystalFromGeometryChoiceItem", "{0} (curves: {1})");
                List<RadioButton> options = new List<RadioButton>();
                foreach (GeometryCrystal crystal in crystals)
                {
                    RadioButton option = new RadioButton
                    {
                        AutoSize = true,
                        MaximumSize = new Size(440, 0),
                        Text = string.Format(CultureInfo.InvariantCulture, itemFormat,
                                             this.CrystalComboItem(crystal.Name, false),
                                             string.Join(", ", crystal.Curves.ToArray())),
                        Tag = crystal.Name,
                        Checked = options.Count == 0,
                    };
                    options.Add(option);
                    column.Controls.Add(option);
                }

                FlowLayoutPanel buttons = new FlowLayoutPanel
                {
                    FlowDirection = FlowDirection.RightToLeft,
                    AutoSize = true,
                    AutoSizeMode = AutoSizeMode.GrowAndShrink,
                    Anchor = AnchorStyles.Right,
                    Margin = new Padding(0, 12, 0, 0),
                };
                Button leave = new Button
                {
                    AutoSize = true,
                    Text = FormString("crystalFromGeometryChoiceLeave", "Leave not specified"),
                    DialogResult = DialogResult.Cancel,
                };
                Button take = new Button
                {
                    AutoSize = true,
                    Text = FormString("crystalFromGeometryChoiceTake", "Use selected"),
                    DialogResult = DialogResult.OK,
                };
                buttons.Controls.Add(leave);
                buttons.Controls.Add(take);
                column.Controls.Add(buttons);

                dialog.Controls.Add(column);
                dialog.AcceptButton = take;
                dialog.CancelButton = leave;

                if (dialog.ShowDialog(this) != DialogResult.OK)
                {
                    return null;
                }

                foreach (RadioButton option in options)
                {
                    if (option.Checked)
                    {
                        return option.Tag as string;
                    }
                }

                return null;
            }
        }

        /// <summary>
        /// (`AMBER285`) «Сохранить» конструктора кривой положил в прибор
        /// геометрию с НОВЫМ для кривой кристаллом X (кривая была без геометрии
        /// или с другим кристаллом, <see cref="EfficiencyMakerForm.SavedCrystalIsNew"/>):
        ///
        ///   * поле прибора пустое — X ставится без вопроса;
        ///   * поле Y непустое и не X — вопрос «У геометрии кристалл X, у прибора —
        ///     Y. Сделать X веществом прибора?»; «Да» ставит X и помечает прибор
        ///     изменённым, «Нет» поле не трогает;
        ///   * поле уже X — ничего.
        ///
        /// Имена в вопросе — как в списке «Вещество кристалла». Без окон вопроса
        /// нет (`S100`): поле остаётся прежним.
        /// </summary>
        void OfferCrystalOfSavedGeometry(IWin32Window owner, EfficiencyConfigData curve)
        {
            string crystal = CrystalNameOf(curve == null ? null : curve.Geometry);
            if (crystal.Length == 0 || this.activeDeviceConfig == null)
            {
                return;
            }

            string field = this.CrystalMaterialFromForm();
            if (string.Equals(field, crystal, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            if (field.Length > 0)
            {
                if (!AppUi.HasWindows || this.IsDisposed || !this.Visible)
                {
                    return;
                }

                string shown = Convert.ToString(this.CrystalComboItem(crystal, false), CultureInfo.InvariantCulture);
                string current = Convert.ToString(this.crystalMaterialCombo.SelectedItem, CultureInfo.InvariantCulture);
                string question = string.Format(CultureInfo.InvariantCulture,
                    FormString("crystalFromGeometryQuestion",
                        "The geometry has crystal {0}, the device has {1}. Make {0} the device's crystal material?"),
                    shown, current);
                if (!AppUi.AskYesNo(owner ?? this, question, Resources.ConfirmationDialogTitle,
                                    MessageBoxIcon.Question, false))
                {
                    return;
                }
            }

            this.SetCrystalFromGeometry(crystal, field.Length > 0);
        }

        /// <summary>
        /// Строка из ресурсов САМОЙ ФОРМЫ (<c>DeviceConfigForm.resx</c> /
        /// <c>DeviceConfigForm.ru.resx</c>), как <see cref="CrystalMaterialNotSetCaption"/>;
        /// нет её — английский запасной текст.
        /// </summary>
        static string FormString(string key, string fallback)
        {
            try
            {
                string value = new ComponentResourceManager(typeof(DeviceConfigForm)).GetString(key);
                return string.IsNullOrEmpty(value) ? fallback : value;
            }
            catch (Exception)
            {
                return fallback;
            }
        }

        // ⛔ (`AMBER280`, 29.10.2026) Ручной ввод коэффициентов шкалы снят: поля
        // коэффициентов — только показ (вопросником Amber, дословно: «Только показ»).
        // Сняты `setNewCalibration`, `fromStringtoDouble` и обработчики `KeyDown`/`Leave`
        // пяти полей; поля в дизайнере — `ReadOnly`.

        private bool TryReserveAtomSpectraCalibration(DeviceConfigInfo config, out AtomSpectraVCPIn device, out string leaseKey)
        {
            device = null;
            leaseKey = null;
            string guid = config.Guid;
            if (!string.IsNullOrEmpty(guid)
                && config.InputDeviceConfig is AtomSpectraDeviceConfig vcp
                && !MeasurementController.IsVcpPortBeingProbed(vcp.ComPortName))
            {
                bool reserved = MeasurementController.TryAcquireTroubleshootLease(guid, out bool diagnosticsActive);
                device = AtomSpectraVCPIn.tryGetInstance(guid);
                if (reserved)
                {
                    leaseKey = guid;
                    return true;
                }
                if (!diagnosticsActive && device != null && MeasurementController.TryAcquireRecordingVcpPort(
                    device, guid, vcp.ComPortName, vcp.BaudRate, null, out leaseKey)) return true;
            }
            AppUi.Report(string.Format(CultureInfo.InvariantCulture, Resources.ERRDeviceBusy, config.Name),
                Resources.ErrorExclamation, MessageBoxIcon.Error);
            return false;
        }

        private static void ReleaseAtomSpectraCalibration(AtomSpectraVCPIn device, bool created, string leaseKey)
        {
            try
            {
                if (created) AtomSpectraVCPIn.CleanUpInstance(device);
            }
            finally
            {
                if (leaseKey != null) MeasurementController.ReleaseTroubleshootLease(leaseKey);
            }
        }

        void button13_Click(object sender, EventArgs e)
        {
            if (!DeviceConfigManager.TryGetPolynomialCalibration(this.activeDeviceConfig, out _)) return;
            if (this.activeDeviceConfig.DeviceType == "AtomSpectraVCP")
            {
                AtomSpectraDeviceConfig deviceconfig = (AtomSpectraDeviceConfig)this.activeDeviceConfig.InputDeviceConfig;
                string guid = this.activeDeviceConfig.Guid;
                if (!TryReserveAtomSpectraCalibration(this.activeDeviceConfig, out AtomSpectraVCPIn device, out string leaseKey)) return;
                bool createdInstance = false;
                try
                {
                    if (device == null)
                    {
                        device = AtomSpectraVCPIn.getInstance(guid, out createdInstance);
                        if (createdInstance) device.setPort(deviceconfig.ComPortName, deviceconfig.BaudRate);
                    }
                    string reply;
                    lock (device.CommandSync)
                    {
                        device.sendCommand("-cal");
                        reply = device.ReadCalibrationForValidation(2000);
                    }
                    AtomSpectraTcpCalibrationResult result = AtomSpectraTcpCalibrationReader.Parse(reply);
                    if (result.Failure != AtomSpectraTcpCalibrationFailure.None)
                    {
                        string message;
                        switch (result.Failure)
                        {
                            case AtomSpectraTcpCalibrationFailure.NoAnswer:
                                message = string.Format(CultureInfo.InvariantCulture, Resources.ERRReadDataFromPort, deviceconfig.ComPortName);
                                break;
                            case AtomSpectraTcpCalibrationFailure.BadCrc:
                                message = Resources.ERRIncorrectCRC;
                                break;
                            case AtomSpectraTcpCalibrationFailure.EmptyCoefficients:
                                message = Resources.ERREmptyCoefficients;
                                break;
                            default:
                                message = Resources.ERRAtomSpectraCalibrationFormat + Environment.NewLine + result.Error;
                                break;
                        }
                        AppUi.Report(message, Resources.ErrorExclamation, MessageBoxIcon.Error);
                        return;
                    }
                    this.ApplyAtomSpectraCalibration(result.Coefficients);
                }
                catch (Exception ex)
                {
                    AppUi.Report(Resources.ERRReadDataFromPort_Empty + Environment.NewLine + ex.Message,
                        Resources.ErrorExclamation, MessageBoxIcon.Error);
                }
                finally
                {
                    ReleaseAtomSpectraCalibration(device, createdInstance, leaseKey);
                }
            } else if (this.activeDeviceConfig.DeviceType == "RadiaCode")
            {
                string guid = this.activeDeviceConfig.Guid;
                if (MeasurementController.HasTroubleshootLease(guid) || IsRadiaCodeCalibrationUploadActive(guid))
                {
                    ShowOwnedMessageBox(string.Format(Resources.ERRRadiaCodeOperationBusy, this.activeDeviceConfig.Name));
                    return;
                }

                RadiaCodeDeviceConfig deviceconfig = (RadiaCodeDeviceConfig)this.activeDeviceConfig.InputDeviceConfig;
                if (!TryGetRadiaCodeCalibrationAddress(deviceconfig.AddressBLE, out ulong address))
                {
                    ShowOwnedMessageBox(Resources.ERRRadiaCodeCalibrationAddress);
                    return;
                }
                if (!TryOpenRadiaCodeCalibrationReader(guid, deviceconfig.DeviceSerial, address, out RadiaCodeIn device, out bool temporary))
                {
                    ShowOwnedMessageBox(Resources.ERRRadiaCodeCalibrationAddressChanged);
                    return;
                }

                try
                {
                    if (temporary)
                    {
                        device.sendCommand("Start");
                    }
                    PolynomialEnergyCalibration polynomialEnergyCalibration;
                    for (int i = 0; i < 50; i++)
                    {
                        Thread.Sleep(200);
                        polynomialEnergyCalibration = device.GetCalibration(address);
                        if (polynomialEnergyCalibration != null)
                        {
                            this.activeDeviceConfig.EnergyCalibration = polynomialEnergyCalibration;

                            this.numericUpDown1.Text = "0";
                            this.numericUpDown2.Text = "0";
                            this.numericUpDown7.Text = "0";
                            this.numericUpDown8.Text = "0";
                            this.numericUpDown9.Text = "0";

                            this.numericUpDown7.Text = polynomialEnergyCalibration.Coefficients[0].ToString(CultureInfo.InvariantCulture);
                            this.numericUpDown2.Text = polynomialEnergyCalibration.Coefficients[1].ToString(CultureInfo.InvariantCulture);
                            this.numericUpDown1.Text = polynomialEnergyCalibration.Coefficients[2].ToString(CultureInfo.InvariantCulture);
                            SetActiveDeviceConfigDirty();
                            return;
                        }
                    }
                    MessageBox.Show(String.Format(Resources.ERRReadDataFromPort, deviceconfig.DeviceSerial));
                }
                catch
                {
                    MessageBox.Show(Resources.ERRReadDataFromPort_Empty);
                }
                finally
                {
                    if (temporary)
                    {
                        CloseRadiaCodeCalibrationReader(guid, device);
                    }
                }
            }
            else if (this.activeDeviceConfig.DeviceType == "Obsidian")
            {
                ObsidianDeviceConfig deviceconfig = (ObsidianDeviceConfig)this.activeDeviceConfig.InputDeviceConfig;
                try
                {
                    using (ObsidianCalibrationIO device = new ObsidianCalibrationIO())
                    {
                        if (!device.Connect(deviceconfig.AddressBLE))
                        {
                            this.ReportObsidianReadFailure(deviceconfig.DeviceSerial, device.LastFailure);
                            return;
                        }

                        PolynomialEnergyCalibration polynomialEnergyCalibration = device.ReadCalibration();
                        if (polynomialEnergyCalibration != null)
                        {
                            this.activeDeviceConfig.EnergyCalibration = polynomialEnergyCalibration;
                            deviceconfig.OBS_EnergyCalibration = (PolynomialEnergyCalibration)polynomialEnergyCalibration.Clone();

                            this.numericUpDown1.Text = "0";
                            this.numericUpDown2.Text = "0";
                            this.numericUpDown7.Text = "0";
                            this.numericUpDown8.Text = "0";
                            this.numericUpDown9.Text = "0";

                            this.numericUpDown7.Text = polynomialEnergyCalibration.Coefficients[0].ToString(CultureInfo.InvariantCulture);
                            this.numericUpDown2.Text = polynomialEnergyCalibration.Coefficients[1].ToString(CultureInfo.InvariantCulture);
                            this.numericUpDown1.Text = polynomialEnergyCalibration.Coefficients[2].ToString(CultureInfo.InvariantCulture);
                            this.textBox16.Text = deviceconfig.OBS_EnergyCalibration.ToString();
                            this.button14.Enabled = true;
                            SetActiveDeviceConfigDirty();
                            return;
                        }

                        this.ReportObsidianReadFailure(deviceconfig.DeviceSerial, device.LastFailure);
                    }
                }
                catch (Exception ex)
                {
                    this.ReportObsidianReadFailure(deviceconfig.DeviceSerial, ex.Message);
                }
            }
            else if (this.activeDeviceConfig.DeviceType == AtomSpectraTcpDeviceConfig.DeviceTypeId)
            {
                // AtomSpectra TCP: read-only -cal on a worker thread (AtomSpectraTcpCalibrationReader).
                DeviceConfigInfo asked = this.activeDeviceConfig;
                int editedChannels = ChannelsBeingEdited(asked);   // from the field, as at this click (not the saved profile)
                // the address, port and transport as the device page says at this click (they reach the profile only at Save)
                AtomSpectraTcpDeviceConfig saved = (AtomSpectraTcpDeviceConfig)asked.InputDeviceConfig;
                AtomSpectraTcpDeviceForm page = this.inputDeviceForm as AtomSpectraTcpDeviceForm;
                bool refused = false;
                AtomSpectraTcpDeviceConfig edited = page == null ? null : page.EditedConnection(saved, out refused);
                if (refused)
                {
                    return;   // an invalid board URL: the page has said so in its own window
                }
                // a switch of rows and back makes a fresh clone of the same profile (table1_SelectionChanged, AMBER184): still "the same" by its Guid
                string askedGuid = asked.Guid;
                AtomSpectraTcpCalibrationReader.ReadIntoFormAsync(edited ?? saved, this, this.button13,
                    () => this.activeDeviceConfig?.EnergyCalibration is PolynomialEnergyCalibration
                        && (ReferenceEquals(asked, this.activeDeviceConfig) || (!string.IsNullOrEmpty(askedGuid) && this.activeDeviceConfig.Guid == askedGuid)),
                    () => this.activeDeviceConfig.EnergyCalibration as PolynomialEnergyCalibration,
                    new System.Windows.Forms.Control[] { this.numericUpDown7, this.numericUpDown2, this.numericUpDown1, this.numericUpDown9, this.numericUpDown8 },
                    SetActiveDeviceConfigDirty, () => editedChannels);   // the channels of the profile being edited
            }
        }

        // the number of channels in the field of the form (it reaches the profile only at "Save"); an unreadable field: the saved value
        public int ChannelsEdited()   // for the AtomSpectra page (AtomSpectraTcpDeviceForm), which sits inside this form
        {
            return this.activeDeviceConfig == null ? 0 : ChannelsBeingEdited(this.activeDeviceConfig);
        }

        int ChannelsBeingEdited(DeviceConfigInfo saved)
        {
            int n;
            string text = (this.integerTextBox1.Text ?? "").Trim();
            if (int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out n) && n > 0) return n;
            return saved.NumberOfChannels;
        }

        internal static bool TryGetRadiaCodeCalibrationAddress(string address, out ulong value)
        {
            return ulong.TryParse(address, NumberStyles.Integer, CultureInfo.InvariantCulture, out value)
                && value != 0;
        }

        internal static bool TryOpenRadiaCodeCalibrationReader(string guid, string serial, ulong address,
            out RadiaCodeIn device, out bool temporary)
        {
            device = RadiaCodeIn.getAllInstances().Find(instance =>
                instance.GUID == guid && instance.MatchesCalibrationAddress(address));
            temporary = device == null;
            if (!temporary)
            {
                return true;
            }
            // Reserve the profile while a temporary reader uses its newly selected address.
            // A matching reader can still supply calibration during measurement.
            if (!MeasurementController.TryAcquireTroubleshootLease(guid))
            {
                return false;
            }
            try
            {
                device = RadiaCodeIn.CreateCalibrationReader(guid);
                device.setDeviceSerial(serial, address.ToString(CultureInfo.InvariantCulture));
                return true;
            }
            catch
            {
                CloseRadiaCodeCalibrationReader(guid, device);
                throw;
            }
        }

        private static void CloseRadiaCodeCalibrationReader(string guid, RadiaCodeIn device)
        {
            if (device == null)
            {
                MeasurementController.ReleaseTroubleshootLease(guid);
                return;
            }

            System.Threading.Tasks.Task.Run(() =>
            {
                try
                {
                    device.StopAndWaitForTroubleshoot();
                }
                catch (Exception ex)
                {
                    AppLog.TryTraceError("RadiaCode calibration reader shutdown", ex);
                }
                finally
                {
                    MeasurementController.ReleaseTroubleshootLease(guid);
                }
            });
        }

        // Accessed by setup windows and completion callbacks on the UI thread.
        static readonly HashSet<string> radiaCodeCalibrationUploads = new HashSet<string>();
        int activeCalibrationUploads;
        bool previousCalibrationWaitCursor;

        void ReportObsidianReadFailure(string serial, string reason)
        {
            string message = Resources.ResourceManager.GetString("ObsCalReadFailed");
            if (!string.IsNullOrWhiteSpace(serial))
            {
                message += " (" + serial + ")";
            }
            if (!string.IsNullOrEmpty(reason))
            {
                message += Environment.NewLine + reason;
            }
            AppUi.Report(message, Resources.ErrorDialogTitle, MessageBoxIcon.Exclamation);
        }

        void BeginCalibrationUploadWait()
        {
            if (this.activeCalibrationUploads++ == 0)
            {
                this.previousCalibrationWaitCursor = this.UseWaitCursor;
                this.UseWaitCursor = true;
            }
        }

        void EndCalibrationUploadWait()
        {
            if (--this.activeCalibrationUploads == 0 && !this.IsDisposed && !this.Disposing)
            {
                this.UseWaitCursor = this.previousCalibrationWaitCursor;
            }
        }

        internal static bool IsRadiaCodeCalibrationUploadActive(string guid)
        {
            return radiaCodeCalibrationUploads.Contains(guid);
        }

        void button14_Click(object sender, EventArgs e)
        {
            if (!DeviceConfigManager.TryGetPolynomialCalibration(this.activeDeviceConfig, out PolynomialEnergyCalibration uploadCalibration)) return;
            this.button14.Enabled = false;

            // Capture UI state on the UI thread: DoWork used to read this.button6.Enabled
            // from the worker thread (illegal cross-thread control access).
            bool configNotSaved = this.button6.Enabled;
            // (`AMBER201`, Р4) Конфигурация — тоже снимком на UI-потоке. Прежде
            // фоновый поток читал `this.activeDeviceConfig` по ходу выгрузки
            // (тип, калибровку, Guid, порт), а человек тем временем мог перейти
            // на другую строку списка: часть команд `-cal` уходила бы с
            // коэффициентами одной конфигурации в порт другой. Нет активной —
            // нечего и выгружать (прежде — NRE в фоновом потоке).
            DeviceConfigInfo uploadConfig = this.activeDeviceConfig;
            if (uploadConfig == null)
            {
                this.button14.Enabled = true;
                return;
            }

            string calibrationGuid = uploadConfig.DeviceType == "RadiaCode" ? uploadConfig.Guid : null;
            if (calibrationGuid != null
                && (MeasurementController.HasTroubleshootLease(calibrationGuid)
                    || IsRadiaCodeCalibrationUploadActive(calibrationGuid)))
            {
                this.button14.Enabled = true;
                ShowOwnedMessageBox(string.Format(Resources.ERRRadiaCodeOperationBusy, uploadConfig.Name));
                return;
            }

            ulong radiaCodeAddress = 0;
            string radiaCodeSerial = null;
            PolynomialEnergyCalibration radiaCodeCalibration = null;
            if (calibrationGuid != null && !configNotSaved)
            {
                RadiaCodeDeviceConfig config = (RadiaCodeDeviceConfig)uploadConfig.InputDeviceConfig;
                if (!TryGetRadiaCodeCalibrationAddress(config.AddressBLE, out radiaCodeAddress))
                {
                    this.button14.Enabled = true;
                    ShowOwnedMessageBox(Resources.ERRRadiaCodeCalibrationAddress);
                    return;
                }
                radiaCodeSerial = config.DeviceSerial;
                radiaCodeCalibration = (PolynomialEnergyCalibration)config.RC_EnergyCalibration?.Clone();
            }

            AtomSpectraVCPIn uploadInput = null;
            string uploadLeaseKey = null;
            if (uploadConfig.DeviceType == "AtomSpectraVCP" && !configNotSaved
                && !TryReserveAtomSpectraCalibration(uploadConfig, out uploadInput, out uploadLeaseKey))
            {
                this.button14.Enabled = true;
                return;
            }

            BackgroundWorker worker = new BackgroundWorker();
            worker.WorkerReportsProgress = true;
            worker.DoWork += new DoWorkEventHandler(delegate (object o, DoWorkEventArgs args)
            {
                BackgroundWorker b = o as BackgroundWorker;


                if (uploadConfig.DeviceType == "AtomSpectraVCP")
                {
                    if (configNotSaved)
                    {
                        ShowOwnedMessageBox(Resources.MSGSaveBeforeWritingData);
                        return;
                    }
                    string guid = uploadConfig.Guid;
                    bool createdInstance = false;
                    AtomSpectraVCPIn device = uploadInput;
                    try
                    {
                        b.ReportProgress(0);
                        List<string> result_list = new List<string>();
                        for (int i = 0; i < uploadCalibration.Coefficients.Length; i++)
                        {
                            string result_str = BitConverter.DoubleToInt64Bits(uploadCalibration.Coefficients[i]).ToString("X", CultureInfo.InvariantCulture);
                            if (result_str == "0")
                            {
                                result_list.Add("00000000");
                                result_list.Add("00000000");
                            }
                            else
                            {
                                result_list.Add(result_str.Substring(0, result_str.Length / 2));
                                result_list.Add(result_str.Substring(result_str.Length / 2));
                            }
                        }

                        if (result_list.Count < 9)
                        {
                            for (int i = result_list.Count; i <= 9; i++)
                            {
                                result_list.Add("00000000");
                            }
                        }

                        string result_string = "";
                        for (int i = 0; i < 10; i++)
                        {
                            result_string = result_string + result_list[i];
                        }

                        byte[] bytes = Encoding.ASCII.GetBytes(result_string);
                        uint crc32 = Crc32.Compute(bytes);

                        result_list.Add(crc32.ToString("X", CultureInfo.InvariantCulture));

                        bool commands_accepted = true;
                        System.Diagnostics.Trace.WriteLine("commands_accepted = " + commands_accepted);
                        AtomSpectraDeviceConfig deviceconfig = (AtomSpectraDeviceConfig)uploadConfig.InputDeviceConfig;
                        if (device == null)
                        {
                            device = AtomSpectraVCPIn.getInstance(guid, out createdInstance);
                            if (createdInstance) device.setPort(deviceconfig.ComPortName, deviceconfig.BaudRate);
                        }
                        string status_msg = "";
                        for (int i = 0; i < result_list.Count; i++)
                        {
                            int percent = (int)(100*i)/(result_list.Count - 1);
                            b.ReportProgress(percent);
                            bool result;
                            lock (device.CommandSync)
                            {
                                device.sendCommand("-cal " + i.ToString(CultureInfo.InvariantCulture) + " " + result_list[i]);
                                result = device.waitForAnswer("ok", 2000);
                            }
                            commands_accepted &= result;
                            System.Diagnostics.Trace.WriteLine("result = " + result);
                            status_msg = status_msg + "-cal " + i.ToString(CultureInfo.InvariantCulture) + " " + result_list[i] + " -- result: " + result + Environment.NewLine;
                        }
                        if (commands_accepted)
                        {
                            ShowOwnedMessageBox(Resources.MSGCoefficientsUploadedSuccessful);
                        }
                        else
                        {
                            //Workaround with some command -cal not responded
                            string result;
                            lock (device.CommandSync)
                            {
                                device.sendCommand("-cal");
                                result = device.ReadCalibrationForValidation(2000);
                            }
                            if (string.IsNullOrEmpty(result))
                            {
                                ShowOwnedMessageBox(Resources.ERRUploadCoefficientsToDevice + Environment.NewLine
                                    + string.Format(CultureInfo.InvariantCulture, Resources.ERRReadDataFromPort, deviceconfig.ComPortName));
                                return;
                            }
                            string[] separator = new string[] { "\r\n" };
                            string[] result_arr = result.Split(separator, StringSplitOptions.None);
                            if (result_arr.Length < result_list.Count)
                            {
                                ShowOwnedMessageBox(Resources.ERRUploadCoefficientsToDevice + Environment.NewLine
                                    + Resources.ERRAtomSpectraCalibrationFormat + Environment.NewLine + status_msg);
                                return;
                            }
                            for (int i = 0; i < result_list.Count; i++)
                            {
                                if (result_list[i] != result_arr[i])
                                {
                                    ShowOwnedMessageBox(Resources.ERRUploadCoefficientsToDevice + Environment.NewLine + status_msg);
                                    return;
                                }
                            }
                            ShowOwnedMessageBox(Resources.MSGCoefficientsUploadedSuccessful);
                        }
                    }
                    catch (Exception ex)
                    {
                        ShowOwnedMessageBox(Resources.ERRUploadCoefficientsToDevice + Environment.NewLine + ex.Message);
                    }
                    finally
                    {
                        ReleaseAtomSpectraCalibration(device, createdInstance, uploadLeaseKey);
                    }
                } else if (uploadConfig.DeviceType == "RadiaCode")
                {
                    if (configNotSaved)
                    {
                        ShowOwnedMessageBox(Resources.MSGSaveBeforeWritingData);
                        return;
                    }
                    try
                    {
                        b.ReportProgress(0);
                        if (radiaCodeCalibration == null)
                        {
                            ShowOwnedMessageBox(Resources.ERRUploadCoefficientsToDevice + Environment.NewLine + "Empty calibration");
                            return;
                        }
                        if (!TryOpenRadiaCodeCalibrationReader(calibrationGuid, radiaCodeSerial, radiaCodeAddress,
                            out RadiaCodeIn device, out bool temporary))
                        {
                            ShowOwnedMessageBox(Resources.ERRRadiaCodeCalibrationAddressChanged);
                            return;
                        }

                        bool commands_accepted = false;
                        try
                        {
                            device.BeginCalibration(radiaCodeAddress, radiaCodeCalibration);

                            for (int i = 0; i < 100; i++)
                            {
                                Thread.Sleep(100);
                                if (device.getStateString() == "Calibration done")
                                {
                                    commands_accepted = true;
                                    b.ReportProgress(100);
                                    break;
                                } else if (device.getStateString() == "Calibration fail")
                                {
                                    commands_accepted = false;
                                    b.ReportProgress(100);
                                    break;
                                }
                            }
                        }
                        finally
                        {
                            if (temporary)
                            {
                                CloseRadiaCodeCalibrationReader(calibrationGuid, device);
                            } else
                            {
                                device.sendCommand("Continue");
                            }
                        }
                        if (commands_accepted)
                        {
                            ShowOwnedMessageBox(Resources.MSGCoefficientsUploadedSuccessful);
                        }
                        else
                        {
                            // ⛔ `A15`. Здесь стояла склейка с `status_msg`,
                            //    которая в ЭТОЙ ветви заводилась пустой и не
                            //    заполнялась ничем: человек получал «Ошибка
                            //    записи коэффициентов» и пустую строку под ней.
                            //    Причину знает сам прибор — разбор у
                            //    `RadiaCodeIn.CalibrationFailureText`.
                            ShowOwnedMessageBox(RadiaCodeIn.CalibrationFailureText(device));
                        }
                    }
                    catch (Exception ex)
                    {
                        ShowOwnedMessageBox(Resources.ERRUploadCoefficientsToDevice + Environment.NewLine + ex.Message);
                    }
                }
                else if (uploadConfig.DeviceType == "Obsidian")
                {
                    if (configNotSaved)
                    {
                        ShowOwnedMessageBox(Resources.MSGSaveBeforeWritingData);
                        return;
                    }
                    try
                    {
                        b.ReportProgress(0);
                        ObsidianDeviceConfig obs_config = (ObsidianDeviceConfig)uploadConfig.InputDeviceConfig;
                        PolynomialEnergyCalibration polynomialEnergyCalibration = obs_config.OBS_EnergyCalibration;
                        if (polynomialEnergyCalibration == null)
                        {
                            ShowOwnedMessageBox(Resources.ERRUploadCoefficientsToDevice + Environment.NewLine + "Empty calibration");
                            return;
                        }

                        bool commands_accepted;
                        // ⛔ `A20`. Причина отказа теперь СОХРАНЯЕТСЯ прибором
                        // и читается здесь: прежде окно показывало одно
                        // «не удалось записать» без единого слова о том,
                        // что случилось.
                        string obsFailure = "";
                        using (ObsidianCalibrationIO device = new ObsidianCalibrationIO())
                        {
                            commands_accepted = device.Connect(obs_config.AddressBLE) && device.WriteCalibration(polynomialEnergyCalibration);
                            obsFailure = device.LastFailure;
                        }

                        b.ReportProgress(100);
                        if (commands_accepted)
                        {
                            ShowOwnedMessageBox(Resources.MSGCoefficientsUploadedSuccessful);
                        }
                        else
                        {
                            ShowOwnedMessageBox(string.IsNullOrEmpty(obsFailure)
                                ? Resources.ERRUploadCoefficientsToDevice
                                : Resources.ERRUploadCoefficientsToDevice + Environment.NewLine + obsFailure);
                        }
                    }
                    catch (Exception ex)
                    {
                        ShowOwnedMessageBox(Resources.ERRUploadCoefficientsToDevice + Environment.NewLine + ex.Message);
                    }
                }


            });

            MainForm mainForm = this.Owner as MainForm;

            worker.ProgressChanged += new ProgressChangedEventHandler(delegate (object o, ProgressChangedEventArgs args)
            {
                if (mainForm != null && !mainForm.IsDisposed)
                {
                    mainForm.SetStatusTextLeft(string.Format(CultureInfo.InvariantCulture, Resources.WriteCalibrationToAtomProProgress, args.ProgressPercentage));
                }
            });

            worker.RunWorkerCompleted += new RunWorkerCompletedEventHandler(delegate (object o, RunWorkerCompletedEventArgs args)
            {
                if (calibrationGuid != null)
                {
                    radiaCodeCalibrationUploads.Remove(calibrationGuid);
                }
                this.EndCalibrationUploadWait();
                if (!this.IsDisposed && !this.Disposing)
                {
                    this.button14.Enabled = true;
                }
                if (this.activeCalibrationUploads == 0 && mainForm != null && !mainForm.IsDisposed)
                {
                    mainForm.ClearStatusTextLeft();
                }
                // Errors from DoWork used to be silently swallowed.
                if (args.Error != null)
                {
                    ShowOwnedMessageBox(Resources.ERRUploadCoefficientsToDevice + Environment.NewLine + args.Error.Message);
                }
            });

            if (calibrationGuid != null)
            {
                radiaCodeCalibrationUploads.Add(calibrationGuid);
            }
            try
            {
                this.BeginCalibrationUploadWait();
                worker.RunWorkerAsync();
            }
            catch
            {
                this.EndCalibrationUploadWait();
                this.button14.Enabled = true;
                if (uploadLeaseKey != null) MeasurementController.ReleaseTroubleshootLease(uploadLeaseKey);
                if (calibrationGuid != null)
                {
                    radiaCodeCalibrationUploads.Remove(calibrationGuid);
                }
                throw;
            }
        }

        // Token: 0x06000530 RID: 1328 RVA: 0x000218B4 File Offset: 0x0001FAB4
        void textBox17_TextChanged(object sender, EventArgs e)
        {
            this.SetActiveDeviceConfigDirty();
        }

        // Token: 0x06000531 RID: 1329 RVA: 0x000218BC File Offset: 0x0001FABC
        void button7_Click(object sender, EventArgs e)
        {
            OpenFileDialog openFileDialog = new OpenFileDialog();
            string text = this.textBox17.Text;
            if (text != null && !(text == ""))
            {
                openFileDialog.InitialDirectory = Path.GetDirectoryName(text);
                openFileDialog.FileName = Path.GetFileName(text);
            }
            openFileDialog.Title = Resources.BackgroundSelectionDialogTitle;
            openFileDialog.Filter = Resources.SpectrumFileFilter;
            openFileDialog.FilterIndex = 1;
            openFileDialog.RestoreDirectory = true;
            if (openFileDialog.ShowDialog() != DialogResult.OK)
            {
                return;
            }
            this.textBox17.Text = openFileDialog.FileName;
            this.SetActiveDeviceConfigDirty();
        }

        // Token: 0x06000532 RID: 1330 RVA: 0x00021958 File Offset: 0x0001FB58
        public void SetActiveDeviceConfigDirty()
        {
            if (this.contentsLoading)
            {
                return;
            }
            if (this.activeDeviceConfig == null)
            {
                return;
            }
            this.activeDeviceConfig.Dirty = true;
            this.button6.Enabled = true;
        }

        // Token: 0x06000533 RID: 1331 RVA: 0x0002198C File Offset: 0x0001FB8C
        public void ResetActiveDeviceConfigDirty()
        {
            if (this.activeDeviceConfig == null)
            {
                return;
            }
            this.activeDeviceConfig.Dirty = false;
            this.button6.Enabled = false;
        }

        // the AtomSpectra TCP/REST device page puts the board calibration on the Energy Calibration page
        // after its own "Test connection (REST)" / "Refresh" - the same fill as "Read from device" (button13), saved with the config.
        public void ApplyAtomSpectraCalibration(double[] coefficients)
        {
            if (this.activeDeviceConfig == null || coefficients == null || coefficients.Length < 2) return;
            if (!this.TryApplyAtomSpectraCalibration(coefficients))
            {
                DeviceConfigManager.TryGetPolynomialCalibration(this.activeDeviceConfig, out _);
            }
        }

        internal bool TryApplyAtomSpectraCalibration(double[] coefficients)
        {
            if (!(this.activeDeviceConfig?.EnergyCalibration is PolynomialEnergyCalibration calibration)
                || coefficients == null || coefficients.Length < 2) return false;
            AtomSpectraTcpCalibrationReader.ApplyToFields(calibration, coefficients,
                new System.Windows.Forms.Control[] { this.numericUpDown7, this.numericUpDown2, this.numericUpDown1, this.numericUpDown9, this.numericUpDown8 });
            this.SetActiveDeviceConfigDirty();
            return true;
        }

        // ⛔ (`AMBER280`, 29.10.2026) «Многоточечная калибровка» вкладки снята целиком —
        // таблица точек (`table2`), «Выбрать канал», «Удалить», «Выполнить калибровку»,
        // «Отмена» и подписка на `EnergySpectrumView.ChannelPickuped`. Amber, консоль,
        // дословно: «2. Во вкладке убрать функциональность калибровки и оставить только
        // данные. Кнопки чтения калибровки и записи калибровки в устройство - оставить,
        // это важно.» Калибруется спектр — единая вкладка «Калибровка» (`AMBER276`), в
        // прибор — её кнопкой «Сохр. в конф. устр.».

        // Token: 0x0600053E RID: 1342 RVA: 0x00022254 File Offset: 0x00020454
        public void SetLowerThreshold(DeviceConfigInfo deviceConfig, double threshold)
        {
            bool flag = false;
            foreach (object obj in this.tableModel1.Rows)
            {
                Row row = (Row)obj;
                DeviceConfigInfo deviceConfigInfo = (DeviceConfigInfo)row.Tag;
                if (deviceConfig.Guid == deviceConfigInfo.Guid)
                {
                    flag = true;
                    this.tableModel1.Selections.Clear();
                    this.tableModel1.Selections.AddCell(row.Index, 0);
                    break;
                }
            }
            if (!flag)
            {
                return;
            }
            this.tabControl1.SelectedTab = this.tabPage3;
            TextBox lowerThresholdTextBox = this.inputDeviceForm.LowerThresholdTextBox;
            if (lowerThresholdTextBox != null)
            {
                lowerThresholdTextBox.Text = threshold.ToString(CultureInfo.InvariantCulture);
                lowerThresholdTextBox.SelectAll();
                lowerThresholdTextBox.Focus();
            }
        }

        // Token: 0x0600053F RID: 1343 RVA: 0x00022350 File Offset: 0x00020550
        public void SetUpperThreshold(DeviceConfigInfo deviceConfig, double threshold)
        {
            bool flag = false;
            foreach (object obj in this.tableModel1.Rows)
            {
                Row row = (Row)obj;
                DeviceConfigInfo deviceConfigInfo = (DeviceConfigInfo)row.Tag;
                if (deviceConfig.Guid == deviceConfigInfo.Guid)
                {
                    flag = true;
                    this.tableModel1.Selections.Clear();
                    this.tableModel1.Selections.AddCell(row.Index, 0);
                    break;
                }
            }
            if (!flag)
            {
                return;
            }
            this.tabControl1.SelectedTab = this.tabPage3;
            TextBox upperThresholdTextBox = this.inputDeviceForm.UpperThresholdTextBox;
            if (upperThresholdTextBox != null)
            {
                upperThresholdTextBox.Text = threshold.ToString(CultureInfo.InvariantCulture);
                upperThresholdTextBox.SelectAll();
                upperThresholdTextBox.Focus();
            }
        }

        // Token: 0x06000541 RID: 1345 RVA: 0x00022514 File Offset: 0x00020714
        void numericUpDown4_ValueChanged(object sender, EventArgs e)
        {
            this.SetActiveDeviceConfigDirty();
        }

        // Token: 0x06000542 RID: 1346 RVA: 0x00022578 File Offset: 0x00020778
        void numericUpDown3_ValueChanged(object sender, EventArgs e)
        {
            this.SetActiveDeviceConfigDirty();
        }

        // Token: 0x06000544 RID: 1348 RVA: 0x00022604 File Offset: 0x00020804
        void numericUpDown6_ValueChanged(object sender, EventArgs e)
        {
            this.SetActiveDeviceConfigDirty();
        }

        void numericUpDown12_ValueChanged(object sender, EventArgs e)
        {
            if (this.numericUpDown12.Value >= this.numericUpDown13.Value)
            {
                this.numericUpDown13.Value = this.numericUpDown12.Value + 1;
            }
            this.SetActiveDeviceConfigDirty();
        }

        void numericUpDown13_ValueChanged(object sender, EventArgs e)
        {
            if (this.numericUpDown12.Value >= this.numericUpDown13.Value)
            {
                this.numericUpDown13.Value = this.numericUpDown12.Value + 1;
            }
            this.SetActiveDeviceConfigDirty();
        }

        void numericUpDown14_ValueChanged(object sender, EventArgs e)
        {
            this.SetActiveDeviceConfigDirty();
        }

        void numericUpDown15_ValueChanged(object sender, EventArgs e)
        {
            this.SetActiveDeviceConfigDirty();
        }

        void numericUpDown16_ValueChanged(object sender, EventArgs e)
        {
            this.SetActiveDeviceConfigDirty();
        }

        void numericUpDownWidenFactor_ValueChanged(object sender, EventArgs e)
        {
            this.SetActiveDeviceConfigDirty();
        }

        void centroidComCheckBox_CheckedChanged(object sender, EventArgs e)
        {
            this.SetActiveDeviceConfigDirty();
        }

        // Token: 0x06000545 RID: 1349 RVA: 0x0002260C File Offset: 0x0002080C
        void comboBox4_SelectedIndexChanged(object sender, EventArgs e)
        {
            if (this.deviceFormLoading || this.selectedDeviceIndex == this.comboBox4.SelectedIndex)
            {
                return;
            }
            if (DialogResult.No == MessageBox.Show(Resources.MSGDeviceTypeChanging, Resources.ConfirmationDialogTitle, MessageBoxButtons.YesNo, MessageBoxIcon.Exclamation))
            {
                this.deviceFormLoading = true;
                this.comboBox4.SelectedIndex = this.selectedDeviceIndex;
                this.deviceFormLoading = false;
                return;
            }
            DeviceType deviceType = (DeviceType)this.comboBox4.SelectedItem;
            this.deviceFormLoading = true;
            if (!this.TryStopPulseBeforeReplacing(deviceType))
            {
                this.comboBox4.SelectedIndex = this.selectedDeviceIndex;
                this.deviceFormLoading = false;
                return;
            }
            this.selectedDeviceIndex = this.comboBox4.SelectedIndex;
            try
            {
                this.PrepareDeviceForm(deviceType);
            } catch (Exception)
            {
                MessageBox.Show(Resources.ERRBTNotSupportedByOS);
                this.DisableForm();
            }
            
            InputDeviceConfig inputDeviceConfig = (InputDeviceConfig)Activator.CreateInstance(deviceType.DeviceConfigType);
            this.activeDeviceConfig.InputDeviceConfig = inputDeviceConfig;
            try
            {
                this.inputDeviceForm.LoadFormContents(inputDeviceConfig);
            }
            catch (Exception)
            {
                MessageBox.Show(Resources.ERRBTNotSupportedByOS);
                this.DisableForm();
            }

            this.deviceFormLoading = false;
            this.SetActiveDeviceConfigDirty();
        }

        // Token: 0x06000546 RID: 1350 RVA: 0x000226E0 File Offset: 0x000208E0
        void comboBox1_SelectedIndexChanged(object sender, EventArgs e)
        {
            if (this.deviceFormLoading || this.selectedThermometerIndex == this.comboBox1.SelectedIndex)
            {
                return;
            }
            if (DialogResult.No == MessageBox.Show(Resources.MSGThermometerTypeChanging, Resources.ConfirmationDialogTitle, MessageBoxButtons.YesNo, MessageBoxIcon.Exclamation))
            {
                this.deviceFormLoading = true;
                this.comboBox1.SelectedIndex = this.selectedThermometerIndex;
                this.deviceFormLoading = false;
                return;
            }
            this.selectedThermometerIndex = this.comboBox1.SelectedIndex;
            ThermometerType thermometerType = (ThermometerType)this.comboBox1.SelectedItem;
            this.deviceFormLoading = true;
            this.PrepareThermometerForm(thermometerType);
            ThermometerConfig thermometerConfig = (ThermometerConfig)Activator.CreateInstance(thermometerType.ThermometerConfigType);
            if (thermometerType.Id == "None")
            {
                this.activeDeviceConfig.ThermometerConfig = null;
            }
            else
            {
                this.activeDeviceConfig.ThermometerConfig = thermometerConfig;
            }
            this.thermometerForm.LoadFormContents(thermometerConfig);
            this.deviceFormLoading = false;
            this.SetActiveDeviceConfigDirty();
        }

        void ShowOwnedMessageBox(string message)
        {
            if (this.IsDisposed)
            {
                return;
            }
            if (this.InvokeRequired)
            {
                this.Invoke((MethodInvoker)delegate
                {
                    ShowOwnedMessageBox(message);
                });
                return;
            }
            MessageBox.Show(this, message);
        }

        // ⛔ (`AMBER280`, 29.10.2026) Панель «Настройки автокалибратора» (`table3`,
        // «Новый», «Удалить») снята вместе со стабилизатором пиков. Amber, дословно:
        // «1. Автокалибратор - полностью удалить из бекмони.»

        // ⛔ `AMBER13`, решение Amber 10.09.2026 «Снять целиком»: обработчики
        // ручной таблицы точек дозы (`table4_EditingStopped`, `button15_Click`
        // — «Создать», `button16_Click` — «Удалить») сняты вместе с таблицей.
        // Полей «поправка к показанию» на их место не заводится — довод в
        // строке реестра: 0 из 4 существующих наборов построены расчётом, у
        // поставочного RC-103 CPS = 100 у всех 36 точек, а две живые ASN16
        // задают форму, расходящуюся в 3.370 / 2.367 / 0.684 раза.

        // Token: 0x040002BB RID: 699
        DeviceConfigManager manager = DeviceConfigManager.GetInstance();

        // Token: 0x040002BC RID: 700
        DeviceConfigInfo activeDeviceConfig;

        // Token: 0x040002BD RID: 701
        GlobalConfigManager globalConfigManager = GlobalConfigManager.GetInstance();

        // Token: 0x040002BE RID: 702
        bool contentsLoading;

        /// <summary>
        /// (П316, Н12) <see cref="SaveFormContents"/> отказал И уже назвал причину
        /// словами — вызывающий не добавляет общее «Некорректная форма ввода».
        /// </summary>
        bool saveRefusalReported;

        decimal expGaussExpLeftValue = 1.0m;

        decimal expGaussExpRightValue = 1.0m;

        decimal voigtSigmaValue = 1.0m;

        decimal voigtGammaValue = 1.0m;

        string expGaussExpLeftLabelText;

        string expGaussExpRightLabelText;

        // Token: 0x040002C3 RID: 707
        InputDeviceForm inputDeviceForm;

        // Token: 0x040002C4 RID: 708
        ThermometerForm thermometerForm;

        // Token: 0x040002C5 RID: 709
        bool reenter;

        // Token: 0x040002C6 RID: 710
        int selectedDeviceIndex = -1;

        // Token: 0x040002C7 RID: 711
        bool deviceFormLoading;

        // Token: 0x040002C8 RID: 712
        int selectedThermometerIndex = -1;


        // --- `AMBER13` (10.09.2026) и `AMBER18` (11–12.09.2026), решения Amber ---
        //
        // ⛔ Вкладки `Dose Rate` (`tabPage7`) В ФОРМЕ БОЛЬШЕ НЕТ. 10.09.2026 с
        // неё сняты ручная таблица точек, эталонный спектр с объявленной дозой,
        // кнопка оценки и импорт ЛСРМ (уехал на вкладку Efficiency, а 15.10.2026,
        // `AMBER227`, снят и оттуда — кривая ЛСРМ импортируется в конструкторе); остался
        // один список `comboDoseRateEfficiency`, и 11.09.2026 по снимку с ним
        // Amber сказала дословно: «Привязаться к текущей выбранной
        // эффективности на ControlPanel. Этот Combobox удалить, вся привязка
        // уже должна быть на Control Panel саму вкладку - удалить.»
        //
        // Сняты 12.09.2026: `tabPage7`, `comboDoseRateEfficiency`,
        // `LoadDoseRateTab`, `FillDoseRateEfficiencyCombo`,
        // `comboDoseRateEfficiency_SelectedIndexChanged`, поле `efficiencyCurve`
        // (три записи, ноль чтений), обе пары ресурсов в `.resx`/`.ru.resx`.
        // Мощность дозы считается от кривой, выбранной на панели, —
        // `DoseRateManager.Calculate(ResultData)`.

        // ⛔ `AMBER13`, решение Amber 10.09.2026 «Чистить сразу»: импорт
        // эталонного спектра (`buttonLoadDoseRateSpectrum_Click`) снят вместе
        // с самим эталоном — он был входом расчёта точек, а не параметром
        // прибора, и в конфигурации не хранился.

        /// <summary>
        /// Общий разбор текстового экспорта ЛСРМ (собственное `TODO: create
        /// shared method for LSRM file read`). Статический и без формы нарочно:
        /// так его можно проверить пробой, не поднимая окна.
        ///
        /// Что проверяется, чего раньше не проверялось вовсе: файл читается, в
        /// нём есть строки, числа разбираются, и точек набралось хотя бы две.
        /// Прежде разбор молча глотал исключение, отдавал пустой список и
        /// строил по нему сплайн.
        /// </summary>
        /// <summary>
        /// Число из файла ЛСРМ. Пробуются ОБА разделителя дробной части.
        ///
        /// ⛔ Найдено 05.09.2026 (`C4(а)`). Прежде здесь стоял
        /// `Convert.ToDouble(string)` — он разбирает по ТЕКУЩЕЙ культуре, а
        /// файл приходит с той, в которой его записали. На русской системе
        /// «0.0386379» ловит `FormatException`, старый разбор его глотал,
        /// отдавал пустой список и строил по нему сплайн; на английской то же
        /// самое случалось с «0,0386379». Читатель файла обязан быть безразличен
        /// к культуре машины, на которой файл открывают.
        /// </summary>
        static double ParseLsrmDouble(string text)
        {
            text = text == null ? "" : text.Trim();
            double value;
            if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value))
            {
                return value;
            }

            if (double.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out value))
            {
                return value;
            }

            // Последняя попытка: запятая как дробная часть на любой системе.
            if (text.IndexOf(',') >= 0
                && double.TryParse(text.Replace(',', '.'), NumberStyles.Float,
                                   CultureInfo.InvariantCulture, out value))
            {
                return value;
            }

            throw new FormatException(string.Format(CultureInfo.CurrentCulture,
                "«{0}» — не число ни с точкой, ни с запятой", text));
        }

        /// <summary>
        /// ⛔ ПРАВИЛО «ТОЧКЕ С ПОГРЕШНОСТЬЮ ВЫШЕ 100 % НЕ ВЕРИТЬ» — решение
        /// Amber 05.09.2026 (`T174`). Экспорт ЛСРМ несёт третьей колонкой
        /// ЗАЯВЛЕННУЮ САМИМ ЛСРМ погрешность точки в процентах, и первая точка
        /// каждого из восьми настоящих экспортов в дереве заявлена с
        /// погрешностью от 554 до 3830 % — то есть значение известно хуже, чем
        /// «неизвестно вовсе». Такая точка не мнение о кривой, а шум, и в
        /// кривую она не берётся. Правило одинаково для всех файлов, порога «по
        /// вкусу» здесь нет.
        ///
        /// ⚠ Что этим действительно выбрасывается (замер 05.09.2026 по восьми
        /// файлам): РОВНО ПО ОДНОЙ точке из каждого — первая, 20.0 кэВ (у
        /// `Nano 16 - marinelli` — 10.0 кэВ). Ни в одном файле второй такой
        /// точки нет: следующая по счёту (40 кэВ) заявлена с 30.5…65.9 %. Заодно
        /// это снимает единственное физически невозможное значение во всём
        /// наборе — `Obsidian - marinelli 0.5`, 20 кэВ, эффективность
        /// 1.47185E+03, то есть 147 тысяч процентов.
        /// </summary>
        internal const double LsrmMaxErrorPercent = 100.0;

        /// <summary>
        /// ⛔ Сколько точек обязано ОСТАТЬСЯ после отсечения (моё решение,
        /// названо вслух — решением Amber этот случай не покрыт). Двух хватает
        /// ровно потому, что двух требует потребитель: <c>DoseRateCurve</c>
        /// строится сплайном по строго растущим узлам, и на одном узле сплайна
        /// нет. Меньше двух — ОТКАЗ, и отказ называет ОБА числа: сколько точек
        /// файл нёс и сколько отсечено, — иначе «в файле мало точек» неотличимо
        /// от «правило съело файл».
        ///
        /// ⚠ На восьми настоящих экспортах этот случай не наступает ни разу:
        /// после отсечения остаётся 149…150 точек (у `Nano 16 - marinelli` —
        /// 59). Ветка проверена подставным файлом в `DoseRateProbe`.
        /// </summary>
        internal const int LsrmMinPoints = 2;

        internal static List<ROIEfficiencyData> ReadLsrmEfficiencyExport(string path, out string problem)
        {
            problem = null;
            var points = new List<ROIEfficiencyData>();
            int dropped = 0;
            int lineNumber = 0;
            try
            {
                using (StreamReader streamReader = new StreamReader(path, Encoding.GetEncoding(65001)))
                {
                    // ⛔ Шапка ПРОВЕРЯЕТСЯ, а не проглатывается (`T174`). Прежде
                    // первая строка отбрасывалась безусловно: файл без шапки
                    // молча терял первую точку, а файл с переставленными
                    // колонками читался как ЛСРМ-овский и давал числа не о том.
                    // Шапка — единственное, что закрепляет порядок колонок
                    // (энергия, эффективность, погрешность в процентах), и без
                    // неё разбор был бы догадкой.
                    string header = streamReader.ReadLine();
                    lineNumber = 1;
                    string headerText = (header ?? "").ToLowerInvariant();
                    if (headerText.IndexOf("energy", StringComparison.Ordinal) < 0
                        || headerText.IndexOf("efficiency", StringComparison.Ordinal) < 0
                        || headerText.IndexOf("uncertainty", StringComparison.Ordinal) < 0)
                    {
                        problem = string.Format(CultureInfo.CurrentCulture,
                            DoseRateCoefficients.Text("DoseRateLsrmNoHeader",
                                "Dose rate: {0} does not start with the LSRM header"
                                + " \"Energy, keV / Efficiency / Uncertainty, %\" — the first line reads \"{1}\"."),
                            path, header ?? "");
                        return new List<ROIEfficiencyData>();
                    }

                    while (streamReader.Peek() != -1)
                    {
                        lineNumber++;
                        string line = streamReader.ReadLine();
                        if (string.IsNullOrEmpty(line) || line.Trim().Length == 0)
                        {
                            continue;
                        }

                        // ⛔ Пустые поля выбрасываются, КРАТНОСТЬ табуляций
                        // ничего не значит. Настоящий экспорт разделяет колонки
                        // двумя-тремя табуляциями подряд (шесть полей на строку),
                        // и прежний разбор именно на этом и держался: строка
                        // короче шести полей ПРОПУСКАЛАСЬ МОЛЧА. Тот же файл с
                        // одиночными табуляциями — а это ровно то, что делает с
                        // ним любой текстовый редактор, — читался как пустой.
                        List<string> cells = line.Split('\t')
                                                 .Select(c => c.Trim())
                                                 .Where(c => c.Length > 0)
                                                 .ToList();
                        if (cells.Count < 3)
                        {
                            // ⛔ ОТКАЗ, а не `continue`. Строка, не давшая точки,
                            // — это потерянная точка; молча прочитанная половина
                            // файла хуже непрочитанного файла, потому что по ней
                            // строится кривая.
                            problem = string.Format(CultureInfo.InvariantCulture,
                                DoseRateCoefficients.Text("DoseRateLsrmShortLine",
                                    "Dose rate: {0} (line {1}) has {2} column(s) instead of three"
                                    + " (energy, efficiency, uncertainty): \"{3}\"."),
                                path, lineNumber, cells.Count, line);
                            return new List<ROIEfficiencyData>();
                        }

                        double error = ParseLsrmDouble(cells[2]);
                        if (!(error <= LsrmMaxErrorPercent))
                        {
                            // Точка, которой сам ЛСРМ не верит. Отбрасывается
                            // ЧИСЛОМ, а не молча: счётчик уходит в отказ ниже.
                            dropped++;
                            continue;
                        }

                        points.Add(new ROIEfficiencyData()
                        {
                            Energy = ParseLsrmDouble(cells[0]),
                            Efficiency = ParseLsrmDouble(cells[1]),
                            ErrorPercent = error
                        });
                    }
                }
            }
            catch (Exception ex)
            {
                problem = string.Format(CultureInfo.InvariantCulture, "{0} (line {1}): {2}",
                                        path, lineNumber, ex.Message);
                return new List<ROIEfficiencyData>();
            }

            if (points.Count < LsrmMinPoints)
            {
                problem = string.Format(CultureInfo.InvariantCulture,
                    DoseRateCoefficients.Text("DoseRateLsrmNoPoints",
                        "Dose rate: {0} yielded {1} curve point(s) — at least {2} are needed"
                        + " ({3} more were dropped as declared to more than {4:f0} % uncertainty)."),
                    path, points.Count, LsrmMinPoints, dropped, LsrmMaxErrorPercent);
                return new List<ROIEfficiencyData>();
            }

            return points;
        }

        // ⛔ `AMBER13`, решения Amber 10.09.2026. Сняты вместе со своими
        // контролами:
        //
        //  * `buttonLoadEff_Click` — решение «Снять и завести ввоз на
        //    Efficiency»: импорт экспорта ЛСРМ переехал на вкладку Efficiency
        //    (кнопкой «Импорт ЛСРМ...»), где импортированная кривая СОХРАНЯЛАСЬ в
        //    конфигурации прибора. Здесь она жила в поле формы и пропадала с
        //    закрытием окна. 15.10.2026 (`AMBER227`) кнопка снята и с Efficiency:
        //    кривую ЛСРМ заводит «Импорт из LSRM…» конструктора (`AMBER226`);
        //  * `buttonEstimateDRConf_Click` и `CalculateDoseRateConfig` — оценка
        //    точек по эталону, решение «Чистить сразу»;
        //  * `EvaluateButtonEstimateDRState` — состояние снятой кнопки;
        //  * `buttonClearDoseRate_Click` — очистка снятой таблицы.
        //
        // ⛔ 12.09.2026 (`AMBER18`): генератор точек `DoseRateEstimator.Estimate`
        // снят вместе с самими точками — расчёт идёт от кривой панели одним
        // проходом в `DoseRateManager`. `ReadLsrmEfficiencyExport` выше
        // остаётся: её зовёт импорт `.txt` в конструкторе кривой
        // (`EfficiencyMakerForm.ImportCurveFile`, `AMBER226`).

        private void peakTypecomboBox_SelectedIndexChanged(object sender, EventArgs e)
        {
            UpdatePeakShapeControlState();
            this.SetActiveDeviceConfigDirty();
        }

        private void leftSkewnumericUpDown_ValueChanged(object sender, EventArgs e)
        {
            StoreCurrentPeakShapeParameters();
            this.SetActiveDeviceConfigDirty();
        }

        private void rightSkewnumericUpDown_ValueChanged(object sender, EventArgs e)
        {
            StoreCurrentPeakShapeParameters();
            this.SetActiveDeviceConfigDirty();
        }
    }

    /// <summary>
    /// (PR #37) A device page (<see cref="InputDeviceForm.SaveFormContents"/>) refuses to save and has ALREADY
    /// shown its reason in its own window. <see cref="DeviceConfigForm"/> then sets <c>saveRefusalReported</c>
    /// and does not add the general «Invalid input form» (П316, Н12: one refusal, one window).
    /// A <see cref="FormatException"/>, so the page's own callers that catch that keep working.
    /// </summary>
    public sealed class DeviceSaveRefusedException : FormatException
    {
        public DeviceSaveRefusedException(string message) : base(message)
        {
        }
    }
}
