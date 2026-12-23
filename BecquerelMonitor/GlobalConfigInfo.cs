using System;
using System.Xml.Serialization;

namespace BecquerelMonitor
{
    // Round-trip newer settings without interpreting them. XmlSerializer still
    // binds recognised fields to their typed properties and validates them.
    public abstract class ExtensibleConfigSection
    {
        [XmlAnyElement]
        public System.Xml.XmlElement[] ExtraElements { get; set; }

        [XmlNamespaceDeclarations]
        public XmlSerializerNamespaces ExtraNamespaces { get; set; }

        [XmlAnyAttribute]
        public System.Xml.XmlAttribute[] ExtraAttributes { get; set; }
    }

    // Token: 0x0200011D RID: 285
    public class GlobalConfigInfo : ExtensibleConfigSection
    {
        public SpectrogramSettings Spectrogram { get; set; } = new SpectrogramSettings();

        // Token: 0x170003DB RID: 987
        // (get) Token: 0x06000F15 RID: 3861 RVA: 0x00056BB4 File Offset: 0x00054DB4
        // (set) Token: 0x06000F16 RID: 3862 RVA: 0x00056BBC File Offset: 0x00054DBC
        public int MainFormTop
        {
            get
            {
                return this.mainFormTop;
            }
            set
            {
                this.mainFormTop = value;
            }
        }

        // Token: 0x170003DC RID: 988
        // (get) Token: 0x06000F17 RID: 3863 RVA: 0x00056BC8 File Offset: 0x00054DC8
        // (set) Token: 0x06000F18 RID: 3864 RVA: 0x00056BD0 File Offset: 0x00054DD0
        public int MainFormLeft
        {
            get
            {
                return this.mainFormLeft;
            }
            set
            {
                this.mainFormLeft = value;
            }
        }

        // Token: 0x170003DD RID: 989
        // (get) Token: 0x06000F19 RID: 3865 RVA: 0x00056BDC File Offset: 0x00054DDC
        // (set) Token: 0x06000F1A RID: 3866 RVA: 0x00056BE4 File Offset: 0x00054DE4
        public int MainFormWidth
        {
            get
            {
                return this.mainFormWidth;
            }
            set
            {
                this.mainFormWidth = value;
            }
        }

        // Token: 0x170003DE RID: 990
        // (get) Token: 0x06000F1B RID: 3867 RVA: 0x00056BF0 File Offset: 0x00054DF0
        // (set) Token: 0x06000F1C RID: 3868 RVA: 0x00056BF8 File Offset: 0x00054DF8
        public int MainFormHeight
        {
            get
            {
                return this.mainFormHeight;
            }
            set
            {
                this.mainFormHeight = value;
            }
        }

        // Token: 0x170003DF RID: 991
        // (get) Token: 0x06000F1D RID: 3869 RVA: 0x00056C04 File Offset: 0x00054E04
        // (set) Token: 0x06000F1E RID: 3870 RVA: 0x00056C0C File Offset: 0x00054E0C
        public bool MainFormMaximized
        {
            get
            {
                return this.mainFormMaximized;
            }
            set
            {
                this.mainFormMaximized = value;
            }
        }

        // Token: 0x170003E0 RID: 992
        // (get) Token: 0x06000F1F RID: 3871 RVA: 0x00056C18 File Offset: 0x00054E18
        // (set) Token: 0x06000F20 RID: 3872 RVA: 0x00056C20 File Offset: 0x00054E20
        public int DeviceConfigFormWidth
        {
            get
            {
                return this.deviceConfigFormWidth;
            }
            set
            {
                this.deviceConfigFormWidth = value;
            }
        }

        // Token: 0x170003E1 RID: 993
        // (get) Token: 0x06000F21 RID: 3873 RVA: 0x00056C2C File Offset: 0x00054E2C
        // (set) Token: 0x06000F22 RID: 3874 RVA: 0x00056C34 File Offset: 0x00054E34
        public int DeviceConfigFormHeight
        {
            get
            {
                return this.deviceConfigFormHeight;
            }
            set
            {
                this.deviceConfigFormHeight = value;
            }
        }

        // Token: 0x170003E4 RID: 996
        // (get) Token: 0x06000F27 RID: 3879 RVA: 0x00056C68 File Offset: 0x00054E68
        // (set) Token: 0x06000F28 RID: 3880 RVA: 0x00056C70 File Offset: 0x00054E70
        [XmlArrayItem("ColumnSize")]
        public int[] DeviceConfigListColumnSizes
        {
            get
            {
                return this.deviceConfigListColumnSizes;
            }
            set
            {
                this.deviceConfigListColumnSizes = value;
            }
        }

        // Token: 0x170003E6 RID: 998
        // (get) Token: 0x06000F2B RID: 3883 RVA: 0x00056C90 File Offset: 0x00054E90
        // (set) Token: 0x06000F2C RID: 3884 RVA: 0x00056C98 File Offset: 0x00054E98
        public bool ShowPulseShape
        {
            get
            {
                return this.showPulseShape;
            }
            set
            {
                this.showPulseShape = value;
            }
        }

        // Token: 0x170003E7 RID: 999
        // (get) Token: 0x06000F2D RID: 3885 RVA: 0x00056CA4 File Offset: 0x00054EA4
        // (set) Token: 0x06000F2E RID: 3886 RVA: 0x00056CAC File Offset: 0x00054EAC
        public bool AntiAliasingPulseView
        {
            get
            {
                return this.antiAliasingPulseView;
            }
            set
            {
                this.antiAliasingPulseView = value;
            }
        }

        // Token: 0x170003E8 RID: 1000
        // (get) Token: 0x06000F2F RID: 3887 RVA: 0x00056CB8 File Offset: 0x00054EB8
        // (set) Token: 0x06000F30 RID: 3888 RVA: 0x00056CC0 File Offset: 0x00054EC0
        public bool DoSaveRawPulseData
        {
            get
            {
                return this.doSaveRawPulseData;
            }
            set
            {
                this.doSaveRawPulseData = value;
            }
        }

        // Token: 0x170003E9 RID: 1001
        // (get) Token: 0x06000F31 RID: 3889 RVA: 0x00056CCC File Offset: 0x00054ECC
        // (set) Token: 0x06000F32 RID: 3890 RVA: 0x00056CD4 File Offset: 0x00054ED4
        public ResultTranslation ResultTranslation
        {
            get
            {
                return this.resultTranslation;
            }
            set
            {
                this.resultTranslation = value;
            }
        }

        // Token: 0x170003EA RID: 1002
        // (get) Token: 0x06000F33 RID: 3891 RVA: 0x00056CE0 File Offset: 0x00054EE0
        // (set) Token: 0x06000F34 RID: 3892 RVA: 0x00056CE8 File Offset: 0x00054EE8
        public LayoutMode LayoutMode
        {
            get
            {
                return this.layoutMode;
            }
            set
            {
                this.layoutMode = value;
            }
        }

        // Token: 0x170003EB RID: 1003
        // (get) Token: 0x06000F35 RID: 3893 RVA: 0x00056CF4 File Offset: 0x00054EF4
        // (set) Token: 0x06000F36 RID: 3894 RVA: 0x00056CFC File Offset: 0x00054EFC
        public string Language
        {
            get
            {
                return this.language;
            }
            set
            {
                this.language = value;
            }
        }

        // Token: 0x170003EC RID: 1004
        // (get) Token: 0x06000F37 RID: 3895 RVA: 0x00056D08 File Offset: 0x00054F08
        // (set) Token: 0x06000F38 RID: 3896 RVA: 0x00056D10 File Offset: 0x00054F10
        public string OptionString
        {
            get
            {
                return this.optionString;
            }
            set
            {
                this.optionString = value;
            }
        }

        // Token: 0x170003ED RID: 1005
        // (get) Token: 0x06000F39 RID: 3897 RVA: 0x00056D1C File Offset: 0x00054F1C
        // (set) Token: 0x06000F3A RID: 3898 RVA: 0x00056D24 File Offset: 0x00054F24
        public ChartViewConfig ChartViewConfig
        {
            get
            {
                return this.chartViewConfig;
            }
            set
            {
                this.chartViewConfig = value;
            }
        }

        // Token: 0x170003EE RID: 1006
        // (get) Token: 0x06000F3B RID: 3899 RVA: 0x00056D30 File Offset: 0x00054F30
        // (set) Token: 0x06000F3C RID: 3900 RVA: 0x00056D38 File Offset: 0x00054F38
        public ColorConfig ColorConfig
        {
            get
            {
                return this.colorConfig;
            }
            set
            {
                this.colorConfig = value;
            }
        }

        // Token: 0x170003EF RID: 1007
        // (get) Token: 0x06000F3D RID: 3901 RVA: 0x00056D44 File Offset: 0x00054F44
        // (set) Token: 0x06000F3E RID: 3902 RVA: 0x00056D4C File Offset: 0x00054F4C
        public MeasurementConfig MeasurementConfig
        {
            get
            {
                return this.measurementConfig;
            }
            set
            {
                this.measurementConfig = value;
            }
        }

        // Token: 0x170003F1 RID: 1009
        // (get) Token: 0x06000F41 RID: 3905 RVA: 0x00056D6C File Offset: 0x00054F6C
        // (set) Token: 0x06000F42 RID: 3906 RVA: 0x00056D74 File Offset: 0x00054F74
        public SoundConfig SoundConfig
        {
            get
            {
                return this.soundConfig;
            }
            set
            {
                this.soundConfig = value;
            }
        }

        public int AutosavePeriod
        {
            get
            {
                return this.autosaveperiod;
            }
            set
            {
                this.autosaveperiod = value;
            }
        }

        /// <summary>
        /// (`AMBER211`, П238 07.10.2026; решения Amber вопросником, дословно: «Не чаще раза
        /// в 30 с и только для видимых», консоль: «30 секунд - вынеси в настройки») ПАУЗА
        /// МЕЖДУ СЧЁТАМИ ПОЛНОСПЕКТРАЛЬНОГО РАЗБОРА, ПОКА СПЕКТР ПИШЕТСЯ, секунд: новый счёт
        /// — не раньше этого срока после начала предыдущего. Нуль — без паузы (счёт за
        /// счётом, как до П238). Читает <c>FsaAnalysisSession.EnsureUpToDate</c>; поле —
        /// вкладка «System» общих настроек. Старые файлы настроек без элемента получают
        /// умолчание поля.
        /// </summary>
        public int FsaAcquisitionIntervalSeconds
        {
            get
            {
                return this.fsaAcquisitionIntervalSeconds;
            }
            set
            {
                this.fsaAcquisitionIntervalSeconds = value;
            }
        }

        /// <summary>
        /// (`AMBER212`, П240 07.10.2026; поставлено Amber консолью, дословно: «Почему не
        /// сохраняется последнее состояние Radio button "Composition source"?»; решения
        /// вопросником того же дня, дословно: «Одно на приложение, плюс по умолчанию "From
        /// Nucbase"», «Все семь одинаково») СЕМЬ РАСЧЁТНЫХ ПЕРЕКЛЮЧАТЕЛЕЙ ОКНА FSA REPORT —
        /// одна настройка приложения. Прежде (`S70`, `A145`) они жили умолчанием ПРИБОРА и
        /// копией спектра: у спектра, чей прибор не заведён в конфигурации, выбор сохранить
        /// было некуда, и он молча возвращался к «From labels». Читает
        /// <see cref="FullSpectrumAnalysis.FsaCalculationOptions.Of"/> через
        /// <see cref="FullSpectrumAnalysis.FsaCalculationOptions.ApplicationSource"/>,
        /// который ставит только <c>Program.Main</c>. Старые файлы без элемента получают
        /// умолчания (<see cref="FsaCalculationSettings"/>).
        /// </summary>
        public FsaCalculationSettings FsaCalculation
        {
            get
            {
                return this.fsaCalculation;
            }
            set
            {
                this.fsaCalculation = value ?? new FsaCalculationSettings();
            }
        }

        /// <summary>
        /// (`AMBER222`, П248 12.10.2026) Галка «Spectral data» группы показа окна FSA
        /// Report — рисовать ли на графике FSA линию измеренного спектра. Постановка
        /// Amber 12.10.2026, дословно: «Значение по умолчанию - включено. Настройка
        /// запоминается так же, как и остальные настройки в окне FSA Report.»; решение
        /// вопросником того же дня, дословно: «На диск: Spectral data + Model residual
        /// (Рекомендую)». Настройка ПОКАЗА: в отпечаток разбора не входит, пересчёта не
        /// заказывает. Старым файлам без элемента — умолчание поля, включено.
        /// </summary>
        public bool FsaShowSpectralData
        {
            get
            {
                return this.fsaShowSpectralData;
            }
            set
            {
                this.fsaShowSpectralData = value;
            }
        }

        /// <summary>
        /// (`AMBER222`) Галка «Model residual» (`A248`) — рисовать ли ленту невязки.
        /// До `AMBER222` жила в окне только до закрытия программы; тем же решением
        /// Amber пишется на диск рядом с <see cref="FsaShowSpectralData"/>. Умолчание —
        /// включено, как было.
        /// </summary>
        public bool FsaShowResidual
        {
            get
            {
                return this.fsaShowResidual;
            }
            set
            {
                this.fsaShowResidual = value;
            }
        }

        public bool AutosaveDefaultPolicy
        {
            get
            {
                return this.autosavedefaultpolicy;
            }
            set
            {
                this.autosavedefaultpolicy = value;
            }
        }
        
        public bool ImportSpectrumWithEmptyConfig
        {
            get
            {
                return this.importSpectrumWithEmptyConfig;
            }
            set
            {
                this.importSpectrumWithEmptyConfig = value;
            }
        }

        /// <summary>
        /// (`AMBER202`, решение Amber 05.10.2026 «Настройка, умолчание ВКЛ
        /// (Рекомендую)») Класть ли матрицу отклика выбранной кривой в файл
        /// спектра (`ResultData.EmbeddedResponseMatrix`). Файлам конфигурации
        /// без элемента остаётся умолчание поля — включено.
        /// </summary>
        public bool SaveResponseMatrixInSpectrum
        {
            get
            {
                return this.saveResponseMatrixInSpectrum;
            }
            set
            {
                this.saveResponseMatrixInSpectrum = value;
            }
        }

        /// <summary>
        /// (`AMBER219`, П245 07.10.2026) Галка «Use Nvidia GPU» окна матрицы отклика —
        /// одна на приложение, запоминается при каждом переключении. Постановка Amber
        /// 07.10.2026, дословно: «Значение галки по умолчанию - выключено. Текущая
        /// настройка запоминается глобально в приложении.» Галка годна только там, где
        /// <see cref="EfficiencyMaker.RmGpu.Probe"/> нашла устройство; сохранённое «вкл»
        /// на машине без него окно показывает снятым и недоступным, значение не трогая.
        /// </summary>
        public bool UseGpuForResponseMatrix
        {
            get
            {
                return this.useGpuForResponseMatrix;
            }
            set
            {
                this.useGpuForResponseMatrix = value;
            }
        }

        /// <summary>
        /// (`AMBER325`) С какой стороны второй вид чертежа вкладки «Источник» редактора геометрии: снято
        /// (умолчание) — со стороны детектора, поставлено — со стороны пробы. Постановка Amber 11.11.2026,
        /// дословно: «Сделай в скетче CheckBox - с какой стороны показывать образец. С верху или с низу.
        /// Пускай пользователь решает.»; умолчание вопросником того же дня, дословно: «Со стороны детектора,
        /// помнить в настройках (Рекомендую)». Одна настройка на приложение, на все кривые; настройка
        /// РИСУНКА — кривая и матрица от неё не зависят. Старым файлам без элемента — умолчание поля,
        /// со стороны детектора. Пишет галка самого чертежа (`GeometrySketch.PlanSideStore`).
        /// </summary>
        public bool GeometrySketchPlanFromSample
        {
            get
            {
                return this.geometrySketchPlanFromSample;
            }
            set
            {
                this.geometrySketchPlanFromSample = value;
            }
        }

        /// <summary>
        /// (`AMBER202`) Нынешнее значение настройки для сериализации спектра.
        /// Недоступная конфигурация (проба, отказ чтения) — умолчание «писать».
        /// </summary>
        public static bool SaveResponseMatrixInSpectrumNow()
        {
            try
            {
                GlobalConfigInfo config = GlobalConfigManager.GetInstance().GlobalConfig;
                return config == null || config.SaveResponseMatrixInSpectrum;
            }
            catch (Exception)
            {
                return true;
            }
        }

        public bool ControlPanelisDateTimeFormat
        {
            get
            {
                return this.controlPanelisDateTimeFormat;
            }
            set
            {
                this.controlPanelisDateTimeFormat = value;
            }
        }

        // Token: 0x040008AF RID: 2223
        int mainFormTop = 100;

        // Token: 0x040008B0 RID: 2224
        int mainFormLeft = 100;

        // Token: 0x040008B1 RID: 2225
        int mainFormWidth = 1120;

        // Token: 0x040008B2 RID: 2226
        int mainFormHeight = 850;

        // Token: 0x040008B3 RID: 2227
        bool mainFormMaximized;

        // Token: 0x040008B4 RID: 2228
        int deviceConfigFormWidth = 926;

        // Token: 0x040008B5 RID: 2229
        int deviceConfigFormHeight = 655;

        // Token: 0x040008B8 RID: 2232
        int[] deviceConfigListColumnSizes = new int[]
        {
            240,
            120
        };

        // Token: 0x040008BA RID: 2234
        bool showPulseShape = true;

        // Token: 0x040008BB RID: 2235
        bool antiAliasingPulseView;

        // Token: 0x040008BC RID: 2236
        bool doSaveRawPulseData = true;

        //in minutes
        int autosaveperiod = 15;

        bool autosavedefaultpolicy = false;

        // (`AMBER211`) секунд; решение Amber 07.10.2026 «Не чаще раза в 30 с»
        int fsaAcquisitionIntervalSeconds = 30;

        // (`AMBER212`) семь расчётных переключателей FSA — одна настройка приложения
        FsaCalculationSettings fsaCalculation = new FsaCalculationSettings();

        // (`AMBER222`) две галки показа окна FSA Report; умолчание ВКЛ (Amber 12.10.2026)
        bool fsaShowSpectralData = true;

        bool fsaShowResidual = true;

        bool importSpectrumWithEmptyConfig = false;

        bool saveResponseMatrixInSpectrum = true;

        // (`AMBER219`) галка «Use Nvidia GPU» окна матрицы отклика; умолчание ВЫКЛ (Amber 07.10.2026)
        bool useGpuForResponseMatrix = false;

        // (`AMBER325`) второй вид чертежа «Источника»; умолчание — со стороны детектора (Amber 11.11.2026)
        bool geometrySketchPlanFromSample = false;

        // Token: 0x040008BD RID: 2237
        ResultTranslation resultTranslation = ResultTranslation.Becquerels;

        // Token: 0x040008BE RID: 2238
        LayoutMode layoutMode;

        // Token: 0x040008BF RID: 2239
        string language = "OS";

        // Token: 0x040008C0 RID: 2240
        string optionString = "";

        // Token: 0x040008C1 RID: 2241
        ColorConfig colorConfig = new ColorConfig();

        // Token: 0x040008C2 RID: 2242
        ChartViewConfig chartViewConfig = new ChartViewConfig();

        // Token: 0x040008C3 RID: 2243
        MeasurementConfig measurementConfig = new MeasurementConfig();

        // Token: 0x040008C5 RID: 2245
        SoundConfig soundConfig = new SoundConfig();

        bool controlPanelisDateTimeFormat = false;
    }
    /// <summary>
    /// (`AMBER212`) Семь расчётных переключателей окна FSA Report — элемент
    /// <c>FsaCalculation</c> файла общих настроек. Имена и смысл — те же, что у полей
    /// <see cref="FWHMPeakDetectionMethodConfig"/> (копия спектра держится в согласии с
    /// этой настройкой окном отчёта). ⛔ Умолчание источника состава — «From NucBase»
    /// (решение Amber 07.10.2026), остальные шесть — включены, как у полей прибора.
    /// </summary>
    public class FsaCalculationSettings : ExtensibleConfigSection
    {
        public bool DbLookupsForFsa { get; set; } = true;

        public bool ChainEquilibrium { get; set; } = true;

        public bool AtomicXrayForFsa { get; set; } = true;

        public bool CascadeSummingForFsa { get; set; } = true;

        public bool BackscatterForFsa { get; set; } = true;

        public bool EscapeAndAnnihilationForFsa { get; set; } = true;

        public bool PileUpForFsa { get; set; } = true;

        /// <summary>
        /// (`AMBER269`; решение Amber 02.11.2026 вопросником, дословно: «Да, настройкой FSA с
        /// умолчанием 40 (Рекомендую)»; число понижено решением Amber 02.11.2026, дословно: «Слой FSA:
        /// граница 40 кэВ - это оставь, но понизь до 28 kev»; `AMBER274` — умолчание снято до нуля
        /// решением Amber 03.11.2026 вопросником, дословно: «Правило порога + откат с шириной
        /// (Рекомендую)», числа — у <see cref="FullSpectrumAnalysis.FsaBand.ShippedFitLowerBoundKev"/>)
        /// НИЖНЯЯ ГРАНИЦА РАЗБОРА FSA, кэВ — поле окна FSA Report, настройка остаётся;
        /// 0 — прежнее правило пола по порогу АЦП. Старые файлы без элемента получают умолчание
        /// поставки (<see cref="FullSpectrumAnalysis.FsaBand.ShippedFitLowerBoundKev"/>). В копию
        /// конфигурации спектра не пишется: это настройка приложения.
        /// </summary>
        public double FitLowerBoundKev { get; set; } = FullSpectrumAnalysis.FsaBand.ShippedFitLowerBoundKev;

        /// <summary>Записать семь значений в копию конфигурации спектра.</summary>
        public void CopyTo(FWHMPeakDetectionMethodConfig config)
        {
            if (config == null)
            {
                return;
            }

            config.DbLookupsForFsa = this.DbLookupsForFsa;
            config.ChainEquilibrium = this.ChainEquilibrium;
            config.AtomicXrayForFsa = this.AtomicXrayForFsa;
            config.CascadeSummingForFsa = this.CascadeSummingForFsa;
            config.BackscatterForFsa = this.BackscatterForFsa;
            config.EscapeAndAnnihilationForFsa = this.EscapeAndAnnihilationForFsa;
            config.PileUpForFsa = this.PileUpForFsa;
        }

        /// <summary>Снять семь значений с копии конфигурации спектра.</summary>
        public void CopyFrom(FWHMPeakDetectionMethodConfig config)
        {
            if (config == null)
            {
                return;
            }

            this.DbLookupsForFsa = config.DbLookupsForFsa;
            this.ChainEquilibrium = config.ChainEquilibrium;
            this.AtomicXrayForFsa = config.AtomicXrayForFsa;
            this.CascadeSummingForFsa = config.CascadeSummingForFsa;
            this.BackscatterForFsa = config.BackscatterForFsa;
            this.EscapeAndAnnihilationForFsa = config.EscapeAndAnnihilationForFsa;
            this.PileUpForFsa = config.PileUpForFsa;
        }

        /// <summary>Снимок для разбора — те же семь полей, что снимает <see cref="FullSpectrumAnalysis.FsaCalculationOptions.FromConfig"/>.</summary>
        public FullSpectrumAnalysis.FsaCalculationOptions ToOptions()
        {
            return new FullSpectrumAnalysis.FsaCalculationOptions
            {
                DbLookups = this.DbLookupsForFsa,
                ChainEquilibrium = this.ChainEquilibrium,
                AtomicXray = this.AtomicXrayForFsa,
                CascadeSumming = this.CascadeSummingForFsa,
                Backscatter = this.BackscatterForFsa,
                EscapeAndAnnihilation = this.EscapeAndAnnihilationForFsa,
                PileUp = this.PileUpForFsa,
                FitLowerBoundKev = this.FitLowerBoundKev > 0.0 ? this.FitLowerBoundKev : 0.0,
            };
        }
    }
}
