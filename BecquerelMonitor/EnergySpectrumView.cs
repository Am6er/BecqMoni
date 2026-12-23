using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using BecquerelMonitor.Properties;
using BecquerelMonitor.Utils;

namespace BecquerelMonitor
{
    public partial class EnergySpectrumView : UserControl
    {
        /// <summary>
        /// Выход линии, ниже которого активность по ней НЕ показывается, % на
        /// распад родителя. Решение Amber 26.08.2026 (`S99`).
        /// </summary>
        /// <remarks>
        /// ⚠ Число НЕ новое: это тот же порог, по которому уже отбираются
        /// линии в нуклидный сет (`I_min` = 1 %). Одно число на проект вместо
        /// двух — так решено сознательно, и менять его надо в обоих местах
        /// либо не менять вовсе.
        /// </remarks>
        public const double MinimumActivityYieldPercent = 1.0;

        // Token: 0x1700017F RID: 383
        // (get) Token: 0x06000487 RID: 1159 RVA: 0x0001628C File Offset: 0x0001448C
        // (set) Token: 0x06000488 RID: 1160 RVA: 0x00016294 File Offset: 0x00014494
        public List<ResultData> ResultDataList
        {
            get
            {
                return this.resultDataList;
            }
            set
            {
                this.resultDataList = value;
                this.InvalidatePreparedViewData();
            }
        }

        // Token: 0x17000180 RID: 384
        // (get) Token: 0x06000489 RID: 1161 RVA: 0x000162A0 File Offset: 0x000144A0
        // (set) Token: 0x0600048A RID: 1162 RVA: 0x000162A8 File Offset: 0x000144A8
        public int ActiveResultDataIndex
        {
            get
            {
                return this.activeResultDataIndex;
            }
            set
            {
                this.activeResultDataIndex = value;
                ResultData previous = this.activeResultData;
                if (this.resultDataList != null)
                {
                    this.activeResultData = this.resultDataList[this.activeResultDataIndex];
                }
                // Разложение принадлежит спектру, по которому его считали.
                // Сменился спектр — прежний стек надо забыть, иначе он
                // дорисовывается поверх нового до конца пересчёта. Сравнение по
                // ссылке, а не по индексу: индекс переставляют и тем же
                // значением, на каждом обновлении набора.
                if (!object.ReferenceEquals(previous, this.activeResultData))
                {
                    this.ResetFsaOverlay();
                }
                this.InvalidatePreparedViewData();
            }
        }

        // Token: 0x17000181 RID: 385
        // (get) Token: 0x0600048B RID: 1163 RVA: 0x000162D4 File Offset: 0x000144D4
        // (set) Token: 0x0600048C RID: 1164 RVA: 0x000162DC File Offset: 0x000144DC
        public int SelectionStart
        {
            get
            {
                return this.selectionStart;
            }
            set
            {
                this.selectionStart = value;
                this.InvalidateSelectionAnalytics();
            }
        }

        // Token: 0x17000182 RID: 386
        // (get) Token: 0x0600048D RID: 1165 RVA: 0x000162E8 File Offset: 0x000144E8
        // (set) Token: 0x0600048E RID: 1166 RVA: 0x000162F0 File Offset: 0x000144F0
        public int SelectionEnd
        {
            get
            {
                return this.selectionEnd;
            }
            set
            {
                this.selectionEnd = value;
                this.InvalidateSelectionAnalytics();
            }
        }

        // Token: 0x17000183 RID: 387
        // (get) Token: 0x0600048F RID: 1167 RVA: 0x000162FC File Offset: 0x000144FC
        // (set) Token: 0x06000490 RID: 1168 RVA: 0x00016304 File Offset: 0x00014504
        public int CursorX
        {
            get
            {
                return this.cursorX;
            }
            set
            {
                this.cursorX = value;
            }
        }

        // Token: 0x17000184 RID: 388
        // (get) Token: 0x06000491 RID: 1169 RVA: 0x00016310 File Offset: 0x00014510
        // (set) Token: 0x06000492 RID: 1170 RVA: 0x00016318 File Offset: 0x00014518
        public int CursorChannel
        {
            get
            {
                return this.cursorChannel;
            }
            set
            {
                this.cursorChannel = value;
            }
        }

        public event EnergySpectrumView.PeakPickupedEventHandler PeakPickuped;

        // Token: 0x17000185 RID: 389
        // (get) Token: 0x06000495 RID: 1173 RVA: 0x0001639C File Offset: 0x0001459C
        // (set) Token: 0x06000496 RID: 1174 RVA: 0x000163A4 File Offset: 0x000145A4
        public BackgroundMode BackgroundMode
        {
            get
            {
                return this.backgroundMode;
            }
            set
            {
                if (this.backgroundMode == value)
                {
                    return;
                }
                this.backgroundMode = value;
                this.InvalidatePreparedViewData();
            }
        }

        // Token: 0x17000186 RID: 390
        // (get) Token: 0x06000497 RID: 1175 RVA: 0x000163B0 File Offset: 0x000145B0
        // (set) Token: 0x06000498 RID: 1176 RVA: 0x000163B8 File Offset: 0x000145B8
        public DrawingMode DrawingMode
        {
            get
            {
                return this.drawingMode;
            }
            set
            {
                this.drawingMode = value;
            }
        }

        // Token: 0x17000187 RID: 391
        // (get) Token: 0x06000499 RID: 1177 RVA: 0x000163C4 File Offset: 0x000145C4
        // (set) Token: 0x0600049A RID: 1178 RVA: 0x000163CC File Offset: 0x000145CC
        public HorizontalUnit HorizontalUnit
        {
            get
            {
                return this.horizontalUnit;
            }
            set
            {
                if (this.horizontalUnit == value)
                {
                    return;
                }
                this.horizontalUnit = value;
                this.InvalidateViewportData();
            }
        }

        // Token: 0x17000188 RID: 392
        // (get) Token: 0x0600049B RID: 1179 RVA: 0x000163D8 File Offset: 0x000145D8
        // (set) Token: 0x0600049C RID: 1180 RVA: 0x000163E0 File Offset: 0x000145E0
        public VerticalUnit VerticalUnit
        {
            get
            {
                return this.verticalUnit;
            }
            set
            {
                if (this.verticalUnit == value)
                {
                    return;
                }
                this.verticalUnit = value;
                this.InvalidateViewportData();
            }
        }

        // Token: 0x17000189 RID: 393
        // (get) Token: 0x0600049D RID: 1181 RVA: 0x000163EC File Offset: 0x000145EC
        // (set) Token: 0x0600049E RID: 1182 RVA: 0x000163F4 File Offset: 0x000145F4
        public ChartType ChartType
        {
            get
            {
                return this.chartType;
            }
            set
            {
                if (this.chartType == value)
                {
                    return;
                }
                this.chartType = value;
                this.InvalidateViewportData();
            }
        }

        // Token: 0x1700018A RID: 394
        // (get) Token: 0x0600049F RID: 1183 RVA: 0x00016400 File Offset: 0x00014600
        // (set) Token: 0x060004A0 RID: 1184 RVA: 0x00016408 File Offset: 0x00014608
        public VerticalScaleType VerticalScaleType
        {
            get
            {
                return this.verticalScaleType;
            }
            set
            {
                if (this.verticalScaleType == value)
                {
                    return;
                }
                this.verticalScaleType = value;
                this.InvalidateViewportData();
            }
        }

        // Token: 0x1700018B RID: 395
        // (get) Token: 0x060004A1 RID: 1185 RVA: 0x00016414 File Offset: 0x00014614
        // (set) Token: 0x060004A2 RID: 1186 RVA: 0x0001641C File Offset: 0x0001461C
        public VerticalFittingMode VerticalFittingMode
        {
            get
            {
                return this.fittingMode;
            }
            set
            {
                this.fittingMode = value;
                this.InvalidateViewportData();
                if (this.resultDataList != null)
                {
                    this.RecalcScrollBar();
                }
            }
        }

        // Token: 0x1700018C RID: 396
        // (get) Token: 0x060004A3 RID: 1187 RVA: 0x00016434 File Offset: 0x00014634
        // (set) Token: 0x060004A4 RID: 1188 RVA: 0x0001643C File Offset: 0x0001463C
        public SmoothingMethod SmoothingMethod
        {
            get
            {
                return this.smoothingMethod;
            }
            set
            {
                if (this.smoothingMethod == value)
                {
                    return;
                }
                this.smoothingMethod = value;
                this.InvalidatePreparedViewData();
            }
        }

        // Token: 0x1700018D RID: 397
        // (get) Token: 0x060004A5 RID: 1189 RVA: 0x00016448 File Offset: 0x00014648
        // (set) Token: 0x060004A6 RID: 1190 RVA: 0x00016450 File Offset: 0x00014650
        public PeakMode PeakMode
        {
            get
            {
                return this.peakMode;
            }
            set
            {
                if (this.peakMode == value)
                {
                    return;
                }
                this.peakMode = value;
                this.InvalidateSelectionAnalytics();
                this.InvalidateViewportData();
            }
        }

        /// <summary>
        /// (`A255`, решение Amber 06.09.2026: «метка сверху и полоса шириной в
        /// ПШПВ») ВЫДЕЛЕННЫЕ ПИКИ — те, чьи строки выбраны в таблице поиска
        /// пиков (<see cref="DCPeakDetectionView"/>); null или пусто — выбора нет.
        ///
        /// Каждый выделенный пик получает полупрозрачную полосу шириной в свою
        /// ПШПВ (<see cref="ShowHighlightedPeakBands"/>) и треугольную метку над
        /// вершиной (<see cref="ShowHighlightedPeakMarkers"/>). Строк выбрано
        /// несколько — выделены все: таблица показывает N выбранных, и график
        /// обязан показывать те же N, а не последний из них.
        ///
        /// ⛔ Ни расчёта, ни представления это не трогает — по образцу
        /// <see cref="FsaHighlight"/>: сеттер делает РОВНО <c>Invalidate()</c>,
        /// ни снимок представления, ни кадровые массивы не сбрасываются,
        /// пересчёт не заказывается. Пик рисуется по своим <see cref="Peak.Channel"/>
        /// и <see cref="Peak.FWHM"/> ТОЙ ЖЕ проекцией, какой рисуются линии и
        /// флажки пиков (<see cref="PeakX"/>, <see cref="PeakTopY"/>).
        /// </summary>
        internal IList<Peak> HighlightedPeaks
        {
            get
            {
                return this.highlightedPeaks;
            }

            set
            {
                IList<Peak> next = value == null || value.Count == 0 ? null : value;
                if (SamePeaks(this.highlightedPeaks, next))
                {
                    return;
                }

                this.highlightedPeaks = next;
                this.Invalidate();
            }
        }

        /// <summary>Те же пики в том же порядке (по ссылкам) — перерисовывать нечего.</summary>
        static bool SamePeaks(IList<Peak> a, IList<Peak> b)
        {
            if (ReferenceEquals(a, b))
            {
                return true;
            }
            if (a == null || b == null || a.Count != b.Count)
            {
                return false;
            }
            for (int i = 0; i < a.Count; i++)
            {
                if (!ReferenceEquals(a[i], b[i]))
                {
                    return false;
                }
            }
            return true;
        }

        // Token: 0x1700018E RID: 398
        // (get) Token: 0x060004A7 RID: 1191 RVA: 0x0001645C File Offset: 0x0001465C
        // (set) Token: 0x060004A8 RID: 1192 RVA: 0x00016464 File Offset: 0x00014664
        public double HorizontalScale
        {
            get
            {
                return this.horizontalScale;
            }
            set
            {
                this.horizontalScale = value;
                this.InvalidateViewportData();
                if (this.resultDataList != null)
                {
                    this.RecalcScrollBar();
                }
            }
        }

        public HorizontalMagnification HorizontalMagnification
        {
            get
            {
                return this.horizontalMagnification;
            }
            set
            {
                this.horizontalMagnification = value;
            }
        }

        // Token: 0x1700018F RID: 399
        // (get) Token: 0x060004A9 RID: 1193 RVA: 0x00016480 File Offset: 0x00014680
        // (set) Token: 0x060004AA RID: 1194 RVA: 0x00016488 File Offset: 0x00014688
        public double VerticalScale
        {
            get
            {
                return this.verticalScale;
            }
            set
            {
                this.verticalScale = value;
                this.InvalidateViewportData();
                if (this.resultDataList != null)
                {
                    this.RecalcScrollBar();
                }
            }
        }

        // Token: 0x060004AB RID: 1195 RVA: 0x000164A4 File Offset: 0x000146A4
        static EnergySpectrumView()
        {
            try
            {
                EnergySpectrumView.logoImage = Image.FromFile("config\\logo.png");
            }
            catch (Exception)
            {
                EnergySpectrumView.logoImage = null;
            }
        }

        // Token: 0x060004AC RID: 1196 RVA: 0x000164E4 File Offset: 0x000146E4
        public EnergySpectrumView()
        {
            bool isDesignerContext = IsDesignerContext();
            this.globalConfigManager = CreateGlobalConfigManagerFallback();
            this.nuclideManager = CreateNuclideDefinitionManagerFallback();

            try
            {
                this.InitializeComponent();
                this.SetStyle(ControlStyles.AllPaintingInWmPaint, true);
                this.SetStyle(ControlStyles.UserPaint, true);
                this.SetStyle(ControlStyles.OptimizedDoubleBuffer, true);
                this.InitializeDesignerFallback();
                if (isDesignerContext)
                {
                    return;
                }

                this.TryLoadRuntimeDependencies();
                if (this.button1 != null && this.button1.Image is Bitmap bitmap1)
                {
                    bitmap1.MakeTransparent();
                }
                if (this.button2 != null && this.button2.Image is Bitmap bitmap2)
                {
                    bitmap2.MakeTransparent();
                }
                this.hScrollBar1.Visible = true;
                this.vScrollBar1.Visible = true;
            }
            catch (Exception)
            {
                if (isDesignerContext || IsDesignerContext())
                {
                    this.InitializeDesignerFallback();
                    return;
                }
                throw;
            }
        }

        static bool IsDesignerContext()
        {
            if (LicenseManager.UsageMode == LicenseUsageMode.Designtime)
            {
                return true;
            }

            try
            {
                string processName = Process.GetCurrentProcess().ProcessName;
                return processName.IndexOf("devenv", StringComparison.OrdinalIgnoreCase) >= 0
                    || processName.IndexOf("xdesproc", StringComparison.OrdinalIgnoreCase) >= 0;
            }
            catch
            {
                return false;
            }
        }

        void InitializeDesignerFallback()
        {
            this.farFormat = new StringFormat();
            this.farFormat.Alignment = StringAlignment.Far;
            this.centerFormat = new StringFormat();
            this.centerFormat.Alignment = StringAlignment.Center;
            this.BackColor = Color.White;
            this.DoubleBuffered = true;
        }

        static GlobalConfigManager CreateGlobalConfigManagerFallback()
        {
            GlobalConfigManager manager = new GlobalConfigManager();
            GlobalConfigInfo config = new GlobalConfigInfo();
            if (config.ColorConfig != null &&
                (config.ColorConfig.SpectrumColorList == null || config.ColorConfig.SpectrumColorList.Count == 0))
            {
                config.ColorConfig.InitializeSpectrumColor();
            }
            manager.GlobalConfig = config;
            return manager;
        }

        static NuclideDefinitionManager CreateNuclideDefinitionManagerFallback()
        {
            return new NuclideDefinitionManager()
            {
                NuclideDefinitionFile = new NuclideDefinitionFile()
            };
        }

        void TryLoadRuntimeDependencies()
        {
            try
            {
                this.globalConfigManager = GlobalConfigManager.GetInstance();
            }
            catch
            {
            }

            try
            {
                this.nuclideManager = NuclideDefinitionManager.GetInstance();
            }
            catch
            {
            }
        }

        void InvalidatePreparedViewData()
        {
            this.preparedViewDataDirty = true;
            this.InvalidateSelectionAnalytics();
            this.InvalidateViewportData();
        }

        void InvalidateSelectionAnalytics()
        {
            this.selectionAnalyticsDirty = true;
            this.selectionAnalytics = null;
            this.selectionFWHM = -1.0;
            this.selectionFullWidth = 0;
            this.selectionCentroidCh = 0;
            this.selectionCentroidkeV = 0.0;
            this.selectionFWHMinkev = 0.0;
        }

        public void RefreshSelectionOverlay()
        {
            if (this.selectionStart == -1 || this.selectionEnd == -1)
            {
                return;
            }

            this.InvalidateSelectionAnalytics();
            base.Invalidate();
        }

        void InvalidateViewportData()
        {
            this.viewportDataDirty = true;
            this.nuclideCursorPeakDirty = true;
        }

        void RefreshViewportData()
        {
            if (this.resultDataList == null || this.activeResultData == null || this.energySpectrum == null)
            {
                return;
            }
            this.CalculateDrawingDataBoundaries();
            if (this.fittingMode != VerticalFittingMode.None)
            {
                this.RecalcScrollBar();
            }
            this.viewportDataDirty = false;
        }

        void EnsureViewData()
        {
            if (this.resultDataList == null)
            {
                return;
            }
            if (this.preparedViewDataDirty || this.activeResultData == null || this.energySpectrum == null)
            {
                this.PrepareViewData();
                return;
            }
            if (this.viewportDataDirty)
            {
                this.RefreshViewportData();
            }
        }

        bool TryGetSelectionBounds(out int startChannel, out int endChannel)
        {
            startChannel = -1;
            endChannel = -1;

            if (this.energySpectrum == null || this.selectionStart < 0 || this.selectionEnd < 0)
            {
                return false;
            }

            startChannel = Math.Min(this.selectionStart, this.selectionEnd);
            endChannel = Math.Max(this.selectionStart, this.selectionEnd);

            if (endChannel >= this.energySpectrum.NumberOfChannels)
            {
                return false;
            }

            return true;
        }

        // A bad background must never be treated as an absent or zero-rate background.
        internal static string LiveTimeWarning(EnergySpectrum spectrum)
        {
            if (spectrum == null) return null;
            var exposure = spectrum.Exposure;
            if (spectrum.HasUnreliableLiveTime)
            {
                string message = Resources.LiveTimeUnreliable;
                if (exposure != null && exposure.OverloadIntervals > 0)
                    message += Environment.NewLine + string.Format(CultureInfo.InvariantCulture,
                        Resources.LiveTimeOverloadHistory, exposure.FirstOverloadSecond,
                        exposure.LastOverloadSecond, exposure.OverloadSeconds);
                return message;
            }
            if (exposure?.Status == LiveTimeStatus.HighDeadTime)
                return string.Format(CultureInfo.InvariantCulture, Resources.LiveTimeHighWarning,
                    100 * exposure.PeakDeadFraction);
            return null;
        }

        internal bool CanCompareExposure(ResultData other)
        {
            return other.EnergySpectrum?.HasUnreliableLiveTime != true &&
                (this.backgroundMode != BackgroundMode.Substract ||
                 other.BackgroundEnergySpectrum?.HasUnreliableLiveTime != true);
        }

        internal string LiveTimeRefusal
        {
            get
            {
                if (this.activeResultData?.EnergySpectrum?.HasUnreliableLiveTime == true)
                    return LiveTimeWarning(this.activeResultData.EnergySpectrum);
                if (this.backgroundMode != BackgroundMode.Invisible &&
                    this.activeResultData?.BackgroundEnergySpectrum?.HasUnreliableLiveTime == true)
                    return Resources.LiveTimeBackgroundUnreliable + Environment.NewLine +
                        LiveTimeWarning(this.activeResultData.BackgroundEnergySpectrum);

                return null;
            }
        }

        void EnsureSelectionAnalytics()
        {
            // Selection statistics use the attached background even if the curve is hidden.
            if (this.LiveTimeRefusal != null || this.activeResultData?.BackgroundEnergySpectrum?.HasUnreliableLiveTime == true)
            {
                this.selectionAnalytics = new SelectionAnalytics();
                this.selectionAnalyticsDirty = true;
                return;
            }
            if (!this.selectionAnalyticsDirty)
            {
                return;
            }

            this.selectionAnalytics = new SelectionAnalytics();
            if (!this.TryGetSelectionBounds(out int startChannel, out int endChannel))
            {
                this.selectionAnalyticsDirty = false;
                return;
            }

            SelectionAnalytics analytics = this.selectionAnalytics;
            analytics.HasSelection = true;
            analytics.StartChannel = startChannel;
            analytics.EndChannel = endChannel;
            analytics.StartEnergy = this.energyCalibration.ChannelToEnergy((double)startChannel);
            analytics.EndEnergy = this.energyCalibration.ChannelToEnergy((double)endChannel);

            if (startChannel != endChannel)
            {
                EnergySpectrum fwhmSpectrum = this.energySpectrum;
                if (this.backgroundMode == BackgroundMode.Substract && this.backgroundEnergySpectrum != null && this.substractedEnergySpectrum != null && this.backgroundEnergySpectrum.EffectiveLiveTime != 0.0)
                {
                    fwhmSpectrum = this.substractedEnergySpectrum;
                }
                else if (this.backgroundMode == BackgroundMode.NormalizeByEfficiency)
                {
                    fwhmSpectrum = this.normByEffEnergySpectrum;
                }

                // ⛔ (`A45`) В РЕЖИМЕ FSA СЧИТАТЬ НАДО ПО ТОМУ, ЧТО НАРИСОВАНО.
                //
                // На экране там спектр ЗА ВЫЧЕТОМ ФОНА, а перебор выше о таком
                // режиме не знал и отдавал сырой спектр — жёлтые линии полуширины
                // вставали на уровнях сырых отсчётов, то есть висели над кривой,
                // а центроид тянуло фоном. Тот же разбор, что у заливки выделения
                // (`A27`), и тот же источник: «чистый спектр» у разложения
                // (`S88`), один на вид и на пробы.
                double[] fsaNet = this.FsaNetSpectrum;
                analytics.FwhmResult = fsaNet != null
                    ? EnergyResolutionCalculator.CalculateFWHM(
                        fsaNet, this.energySpectrum.NumberOfChannels, this.energyCalibration,
                        startChannel, endChannel)
                    : EnergyResolutionCalculator.CalculateFWHM(fwhmSpectrum, startChannel, endChannel);
                if (analytics.FwhmResult != null)
                {
                    this.selectionFWHM = analytics.FwhmResult.Resolution;
                    // (`AMBER181`, 05.10.2026) Ширина — ДРОБНАЯ: прежнее `(int)` усекало её до
                    // целого канала (пик 6.7 канала уходил опорой в кривую ПШПВ как 6, −10 %).
                    this.selectionFullWidth = analytics.FwhmResult.RightChannel - analytics.FwhmResult.LeftChannel;
                    this.selectionFWHMinkev = analytics.FwhmResult.ResolutionInkeV;

                    // Центроид отображаемого пика: по умолчанию (флаг выключен) —
                    // прежний argmax (MaxChannel); при включённом UseCenterOfMassCentroid —
                    // центр масс по ядру пика (тот же метод, что и в детекции).
                    double centroidChannel = analytics.FwhmResult.MaxChannel;
                    bool useComCentroid = true;
                    if (this.activeResultData.PeakDetectionMethodConfig is FWHMPeakDetectionMethodConfig centroidConfig)
                    {
                        useComCentroid = centroidConfig.UseCenterOfMassCentroid;
                    }
                    if (useComCentroid)
                    {
                        SpectrumAriphmetics centroidSa = new SpectrumAriphmetics();
                        centroidChannel = fsaNet != null
                            ? centroidSa.FindCentroid(
                                fsaNet,
                                this.energySpectrum.NumberOfChannels,
                                (int)analytics.FwhmResult.MaxChannel,
                                startChannel,
                                endChannel,
                                true)
                            : centroidSa.FindCentroid(
                                fwhmSpectrum,
                                (int)analytics.FwhmResult.MaxChannel,
                                startChannel,
                                endChannel,
                                true);
                    }
                    this.selectionCentroidCh = centroidChannel;
                    this.selectionCentroidkeV = this.energyCalibration.ChannelToEnergy(centroidChannel);
                }
            }

            analytics.SelectionFWHM = this.selectionFWHM;
            analytics.SelectionFullWidth = this.selectionFullWidth;
            analytics.SelectionCentroidCh = this.selectionCentroidCh;
            analytics.SelectionCentroidkeV = this.selectionCentroidkeV;
            analytics.SelectionFWHMinkev = this.selectionFWHMinkev;

            // ⛔ (`AMBER35`, решение Amber 15.09.2026 «согласовать все
            // связанные пути по живому времени») Знаменатель выделения —
            // `EffectiveLiveTime`: живое время, если задано (> 0), иначе
            // полное; фон — отношением живых. Это правило разбора FSA, и
            // с 15.09.2026 оно же у зон, дозы, вычитания фона и у ВСЕЙ
            // отрисовки этого вида в имп/с (`EffectiveLiveTime` стоит во всех
            // ~80 местах вида, где прежде было полное время). Прежде здесь
            // было полное время, и при мёртвом времени d одна линия на одном
            // экране несла две скорости: n/T_живое в отчёте FSA и n/T_полное
            // на этой панели, а Бк, Бк/кг, Бк/л были занижены на d. Спектр
            // без живого — побитово прежние числа.
            double fgTime = this.activeResultData.EnergySpectrum.EffectiveLiveTime;
            double bgTime = this.backgroundEnergySpectrum?.EffectiveLiveTime ?? 0.0;
            int[] fgSpectrum = this.energySpectrum.Spectrum;
            int[] bgSpectrum = this.backgroundEnergySpectrum != null
                ? this.backgroundEnergySpectrum.Spectrum
                : null;

            double fgCounts = 0.0;
            double bgCounts = 0.0;
            double peakCounts = 0.0;

            for (int i = startChannel; i <= endChannel; i++)
            {
                int fgCountsInChannel = fgSpectrum[i];
                fgCounts += fgCountsInChannel;

                double adjBgCountsInChannel = 0.0;
                if (bgTime > 0)
                {
                    int bgChannel = i;
                    if (!this.baseEnergyCalibration.Equals(this.backgroundEnergyCalibration))
                    {
                        bgChannel = NearestChannel(PolynomialEnergyCalibration.ChannelOf(this.backgroundEnergyCalibration, this.baseEnergyCalibration.ChannelToEnergy((double)i), this.backgroundEnergySpectrum.NumberOfChannels));
                    }
                    if (bgChannel >= 0 && bgChannel < this.backgroundNumberOfChannels)
                    {
                        int bgCountsInChannel = bgSpectrum[bgChannel];
                        bgCounts += bgCountsInChannel;
                        adjBgCountsInChannel = bgCountsInChannel * fgTime / bgTime;
                    }
                }

                bool isSubtract = this.backgroundMode == BackgroundMode.Substract;
                int[] peakSpectrum = isSubtract
                    ? this.substractedEnergySpectrum.Spectrum
                    : fgSpectrum;
                int continuumFrom = peakSpectrum[startChannel];
                int continuumTo = peakSpectrum[endChannel];
                double continuum = SpectrumAriphmetics.getY(i, startChannel, endChannel, continuumFrom, continuumTo);
                if (!isSubtract)
                {
                    continuum = Math.Max(adjBgCountsInChannel, continuum);
                }
                // (`AMBER201`, мелочь 6.12, 05.10.2026) Сравнивается то же, что
                // суммируется. Прежде условие брало СЫРОЙ спектр, а слагаемое —
                // вычтенный: в режиме вычитания фона сырой почти всюду выше
                // подложки, и в «Peak counts» шли отрицательные каналы, которые
                // обычный режим отбрасывает. Без вычитания `peakSpectrum` и есть
                // сырой спектр — там числа побитово прежние.
                if (peakSpectrum[i] > continuum)
                {
                    peakCounts += peakSpectrum[i] - continuum;
                }
            }

            analytics.GrossCounts = fgCounts;
            analytics.FgCounts = fgCounts;
            analytics.BgCounts = bgCounts;
            analytics.PeakCounts = peakCounts;
            if (bgTime > 0)
            {
                analytics.AdjBgCounts = bgCounts * fgTime / bgTime;
            }

            if (fgTime > 0)
            {
                double detectionLevel = (double)this.globalConfigManager.GlobalConfig.MeasurementConfig.DetectionLevel;
                double errorLevel = (double)this.globalConfigManager.GlobalConfig.MeasurementConfig.ErrorLevel;
                double limitsConfidenceLevel = (double)this.globalConfigManager.GlobalConfig.ChartViewConfig.ConfidenceLevel;

                if (bgTime > 0)
                {
                    analytics.NetCounts = ROIAriphmetics.CalculateNetCount(fgCounts, fgTime, bgCounts, bgTime);
                    analytics.NetCountsErr = ROIAriphmetics.CalculateNetCountError(fgCounts, fgTime, bgCounts, bgTime, errorLevel);

                    if (analytics.NetCounts > 0)
                    {
                        analytics.Lc = ROIAriphmetics.CalculateLc(bgCounts, bgTime, fgTime, limitsConfidenceLevel);
                        analytics.Lu = ROIAriphmetics.CalculateLu(fgCounts, fgTime, bgCounts, bgTime, limitsConfidenceLevel);
                        analytics.Ld = ROIAriphmetics.CalculateLd(bgCounts, bgTime, fgTime, limitsConfidenceLevel);

                        Peak detectedPeak = this.FindActivityPeak(analytics);
                        if (detectedPeak != null)
                        {
                            this.AssignActivityLabel(detectedPeak, analytics);

                            if (analytics.ActivityRefusal == null)
                            {
                                BecquerelCoefficient.LineResult coeff = BecquerelCoefficient.ForLine(
                                    detectedPeak.Energy, detectedPeak.Nuclide.Intencity,
                                    this.activeResultData.Efficiency);
                                if (coeff.Ok)
                                {
                                    double bqCoeff = coeff.Value;
                                    double bqCoeffError = coeff.Error;
                                    // ⛔ (`AMBER133`, П167) Каскадное суммирование — тем же
                                    // путём, что у зон (`BecquerelCoefficient.Summing`):
                                    // суммирователь FSA на матрице кривой плюс чужие суммы в
                                    // окне выделения. Поправки нет — причина строкой панели.
                                    BecquerelCoefficient.SummingResult summing = BecquerelCoefficient.Summing(
                                        detectedPeak.Nuclide.Name, detectedPeak.Nuclide.Energy, detectedPeak.Nuclide.Intencity,
                                        this.energyCalibration.ChannelToEnergy(startChannel - 0.5),
                                        this.energyCalibration.ChannelToEnergy(endChannel + 0.5),
                                        this.activeResultData);
                                    if (summing.Applied)
                                    {
                                        bqCoeff *= summing.Factor;
                                        bqCoeffError *= summing.Factor;
                                    }
                                    analytics.ActivitySummingNote = summing.Note != null ? summing.Problem : null;
                                    // ⛔ (`AMBER148`, П192 01.10.2026) К КАКОМУ МОМЕНТУ
                                    //    отнесены беккерели. Счёт за набор даёт СРЕДНЮЮ
                                    //    активность, и прежде панель печатала её, не
                                    //    называя момента: у I-131 за сутки набора это −4.2 %
                                    //    к активности начала, у Pb-214 за час — вдвое. Теперь
                                    //    режим окна результатов «поправка на полураспад»
                                    //    (`DCResultView.HalfLifeCorrectionShown`) приводит
                                    //    число к дате отбора тем же множителем, что у зон
                                    //    (`MeasurementResultManager.DecayToSamplingFactor`),
                                    //    а строка под подписью линии называет момент в
                                    //    обоих случаях. Все беккерели панели линейны по
                                    //    (K, σK) — множитель входит в K, как у суммирования.
                                    bool decayCorrected = DCResultView.HalfLifeCorrectionShown();
                                    // (`AMBER195`) У линии ряда — период КОРНЯ, как у зоны.
                                    double halfLifeYears = NuclideDefinition.DecayHalfLifeYears(
                                        detectedPeak.Nuclide, this.nuclideManager?.NuclideDefinitions);
                                    double decayFactor = decayCorrected
                                        ? MeasurementResultManager.DecayToSamplingFactor(halfLifeYears,
                                              this.activeResultData.SampleInfo.Time,
                                              this.activeResultData.StartTime, this.activeResultData.EndTime)
                                        : 1.0;
                                    bqCoeff *= decayFactor;
                                    bqCoeffError *= decayFactor;
                                    analytics.ActivityDecayFactor = decayFactor;
                                    analytics.ActivityMoment = DCResultView.SelectionMomentText(
                                        decayCorrected, halfLifeYears > 0.0, this.activeResultData.SampleInfo.Time, decayFactor);
                                    analytics.Activity =ROIAriphmetics.CalculateActivity(bqCoeff, fgCounts, fgTime, bgCounts, bgTime);
                                    analytics.ActivityError = ROIAriphmetics.CalculateActivityError(bqCoeff, bqCoeffError, fgCounts, fgTime, bgCounts, bgTime, errorLevel);
                                    analytics.ActivityUpperLimit = ROIAriphmetics.CalculateActivityUpperLimit(bqCoeff, bqCoeffError, fgCounts, fgTime, bgCounts, bgTime, limitsConfidenceLevel);
                                    if (this.activeResultData.SampleInfo.Weight > 0)
                                    {
                                        analytics.ActivityByMass = analytics.Activity / this.activeResultData.SampleInfo.Weight;
                                        analytics.ActivityByMassError = analytics.ActivityError / this.activeResultData.SampleInfo.Weight;
                                        analytics.ActivityByMassUpperLimit = analytics.ActivityUpperLimit / this.activeResultData.SampleInfo.Weight;
                                    }

                                    if (this.activeResultData.SampleInfo.Volume > 0)
                                    {
                                        analytics.ActivityByVolume = analytics.Activity / this.activeResultData.SampleInfo.Volume;
                                        analytics.ActivityByVolumeError = analytics.ActivityError / this.activeResultData.SampleInfo.Volume;
                                        analytics.ActivityByVolumeUpperLimit = analytics.ActivityUpperLimit / this.activeResultData.SampleInfo.Volume;
                                    }
                                }
                                else
                                {
                                    // ⛔ (05.09.2026) Раньше здесь стоял голый `false` от
                                    // `TryForLine`, и при энергии пика ЗА КРАЕМ кривой ветка
                                    // уже начиналась (подпись поставлена, кривая есть, пик
                                    // один), но ни числа, ни отказа не появлялось — на панели
                                    // это неотличимо от «кривой нет вовсе». Измерено
                                    // `BqActivityProbe`: обе границы кривой — «молча ничего».
                                    // Теперь причина называется словами, как у зон в
                                    // `BecquerelCoefficient.Resolve`.
                                    analytics.ActivityRefusal = ActivityCurveRefusal(
                                        detectedPeak.Energy, coeff, this.activeResultData.Efficiency == null);
                                }
                            }
                        }

                        // ⛔ (`A259`, решение Amber 06.09.2026 «отказ словами») ТРЕТЬЕ
                        //    молчание панели выделения: фоновый спектр ЕСТЬ, но в
                        //    полосе выделения у него НИ ОДНОГО отсчёта, и потому
                        //    Lc = 0 (`CalculateLc` от нулевого фона — ноль). Число
                        //    при этом ПОСЧИТАНО целиком — измерено `BqActivityProbe`
                        //    (плечо «Lc = 0», A = 1.43183E+06), — но на панель не
                        //    выходит: и оно, и весь блок порога обнаружения стоят
                        //    под `Lc > 0`. Человек видел пустое место, неотличимое
                        //    от «кривой нет» (~~`A193`~~) и «фона нет» (~~`A192`~~).
                        //    Цена решения Amber названа и принята: числа он не
                        //    увидит и теперь, но узнает ПРИЧИНУ. Поведение самого
                        //    числа не менялось.
                        //
                        //    Порядок тот же, что у `RefuseActivity`: отказы подписи
                        //    (рентген, выход ниже порога) и «кривая не даёт числа»
                        //    уже стоят выше и НЕ перебиваются — причина состояния
                        //    идёт последней. Без найденного пика ветки активности
                        //    нет вовсе, и отказывать не в чем.
                        if (detectedPeak != null && analytics.Lc <= 0.0 && analytics.ActivityRefusal == null)
                        {
                            analytics.ActivityRefusal = Resources.ActivityLcZeroRefused;
                        }
                    }
                    else
                    {
                        // ⛔ (`A193`, решение Amber 06.09.2026) Нетто ≤ 0 при фоне:
                        // Lc/Ld выше не считаются вовсе, число — тоже; так было и
                        // раньше, но панель молчала, как и при «кривой нет». Текст
                        // нарочно не спорит с порогом обнаружения: строк Lc/Ld на
                        // панели в этом состоянии нет (они под `Lc > 0`), а нетто
                        // человек видит строкой выше. Само поведение числа не менялось.
                        this.RefuseActivity(analytics, Resources.ActivityNetNotPositiveRefused);
                    }
                }
                else
                {
                    analytics.NetCounts = ROIAriphmetics.CalculateNetCount(fgCounts, fgTime, 0, 0);
                    analytics.NetCountsErr = ROIAriphmetics.CalculateNetCountError(fgCounts, fgTime, 0, 0, errorLevel);

                    // ⛔ (05.09.2026) Без фонового спектра беккерели НЕ считаются —
                    // так было и раньше, но об этом не говорилось: ветка активности
                    // целиком лежала под `bgTime > 0`, и без фона панель молчала так
                    // же, как при отсутствующей кривой (измерено `BqActivityProbe`).
                    // Само поведение НЕ менялось: считать ли активность без фона —
                    // решение Amber, а не полосы; здесь только причина словами.
                    // (`A193`) «Кривой нет» идёт впереди — см. `RefuseActivity`.
                    this.RefuseActivity(analytics, this.backgroundCalibrationRefusal ?? Resources.ActivityNoBackgroundRefused);
                }

                analytics.NetCps = analytics.NetCounts / fgTime;
                analytics.NetCpsErr = analytics.NetCountsErr / fgTime;
            }

            this.selectionAnalyticsDirty = false;
        }

        /// <summary>
        /// Пик, по которому считается активность выделения: ровно ОДИН найденный
        /// пик внутри выделения, и он подписан линией с выходом. Null — ветки
        /// активности нет: пиков в выделении нет или больше одного, подписи нет,
        /// режим пиков не Visible, ПШПВ выделения не измерена, спектр снят с
        /// показа.
        ///
        /// Один на обе ветки — с фоновым спектром и без него (05.09.2026): до
        /// этого отбор жил внутри ветки с фоном, и без фона панель молчала.
        ///
        /// ⛔ (`A193`, решение Amber 06.09.2026) ОТСУТСТВИЕ КРИВОЙ ЗДЕСЬ БОЛЬШЕ
        /// НЕ ВОРОТА: раньше `Efficiency == null` возвращал null, ветка не
        /// начиналась, и человек без кривой у прибора видел пустое место — то
        /// же, что видел до ~~`A189`~~ при энергии за краем. Теперь пик находится,
        /// подпись ставится, а «кривой нет» называет `BecquerelCoefficient.ForLine`
        /// (`LineProblem.NoCurve`) — тем же правилом, что и путь зон.
        /// </summary>
        Peak FindActivityPeak(SelectionAnalytics analytics)
        {
            if (this.peakMode != PeakMode.Visible || !(analytics.SelectionFWHM > 0.0) ||
                !this.activeResultData.Visible)
            {
                return null;
            }

            int numberOfPeaks = 0;
            Peak detectedPeak = null;
            foreach (Peak peak in this.activeResultData.DetectedPeaks)
            {
                if (analytics.StartEnergy < peak.Energy && analytics.EndEnergy > peak.Energy)
                {
                    numberOfPeaks++;
                    detectedPeak = peak;
                }
            }

            if (numberOfPeaks != 1 || detectedPeak == null || detectedPeak.Nuclide == null ||
                !(detectedPeak.Nuclide.Intencity > 0))
            {
                return null;
            }

            return detectedPeak;
        }

        /// <summary>
        /// Подпись, по которой куплены беккерели, спор соседей и отказы, не
        /// зависящие от кривой (рентген, выход ниже порога). Общее для ветки с
        /// фоном и без фона; что делать дальше — решает вызывающий.
        /// </summary>
        void AssignActivityLabel(Peak detectedPeak, SelectionAnalytics analytics)
        {
            // ⛔ S96. Отсюда и до конца ветки число ПОКУПАЕТСЯ
            // ПОДПИСЬЮ: I% ниже — выход того нуклида, которого
            // поставил `PeakDetector.MatchNuclide` по одной лишь
            // близости энергии. Кто это был и по какой линии —
            // обязано быть видно, а заведомо бессмысленный случай
            // обязан быть ОТКАЗОМ, а не числом.
            analytics.ActivityLabel = detectedPeak.Nuclide.Name;
            analytics.ActivityLineKev = detectedPeak.Nuclide.Energy;
            analytics.ActivityIntensity = detectedPeak.Nuclide.Intencity;
            this.ScanActivityRivals(detectedPeak, analytics);

            // ⛔ Отказ — ОДНИМ правилом на подпись и на спор соседей
            // (`A190`, 06.09.2026): см. `ActivityLineRefusal`.
            analytics.ActivityRefusal = ActivityLineRefusal(detectedPeak.Nuclide);

            // ⚠ ЧЕГО ЭТИ ТРИ ПРИЗНАКА НЕ ЛОВЯТ. ⛔ Числа
            // ПЕРЕМЕРЕНЫ 05.09.2026 (`S96`) и заменяют
            // прежние («678 пиков, 59 отказов, 282 спора,
            // 337 = 49.7 % голых»), которые записал
            // оборванный агент и которые не воспроизвелись:
            // спор разошёлся вдвое, доля голых — в полтора
            // раза. Мерено `s109activityprobe` и
            // `bqactivityprobe` по всему корпусу (129
            // спектров, 82 с кривой), поставочная
            // `config/NuclideDefinition.xml`, выделение в
            // одну ПШПВ пика:
            //
            //   до ветки активности доходят     716 пиков
            //   ОТКАЗ рентген                    57
            //   ОТКАЗ выход ниже порога          31 (19 из них ниже 0.01 %)
            //   показано СО СПОРОМ              134
            //   показано ГОЛЫМ ЧИСЛОМ           494  (69.0 % от 716)
            //
            // ⛔⛔ ВСТРЕЧНАЯ ПРОВЕРКА 05.09.2026 ОТОЗВАЛА
            // ЧЕТЫРЕ ИЗ ЭТИХ ШЕСТИ ЧИСЕЛ. Проба подставляла
            // в `SelectionFWHMinkev` поле `Peak.FWHM`, а оно
            // В КАНАЛАХ, не в кэВ — то есть окно спора было
            // растянуто (или сжато) в «кэВ-на-канал» раз.
            // Измерено, а не вычитано: ширина того же пика,
            // снятая по отсчётам тем же `EnergyResolutionCalculator`,
            // что меряет выделение человека, на 104 спектрах
            // корпуса, у которых кэВ-на-канал отличается от
            // единицы не меньше чем в полтора раза, даёт
            // Peak.FWHM / ширина_в_каналах = 0.974, а
            // Peak.FWHM / ширина_в_кэВ = 0.382; вердикт
            // КАНАЛЫ у 104 из 104. Разбор —
            // `handover/handover-2026-09-05-c10-shirina-pshpv.md`.
            //
            // ⚠ САМО ПРИЛОЖЕНИЕ ЕДИНИЦЫ НЕ ПУТАЕТ: окно ниже
            // берётся от `SelectionFWHMinkev`, и она честно в
            // кэВ (сцена 0.25 кэВ/канал: приложение вернуло
            // 28.18 кэВ при истинных 28.26 кэВ = 113.03
            // канала). Дефект был только в пробе.
            //
            // Перемер тем же `bqactivityprobe` окном В КЭВ,
            // 129 спектров, поставочная библиотека (152
            // записи, sha 7aaa0b01c9bd). ⚠ Приведённые ниже
            // числа сняты УЖЕ С ПРАВКОЙ `S134` в
            // `PeakDetector` (порог выхода подписи 0.1 %),
            // поэтому разряды до ветки тоже сдвинулись:
            //
            //   до ветки активности доходят     711 пиков
            //   ОТКАЗ рентген                    57  (не изменилось)
            //   ОТКАЗ выход ниже порога          12  (было 31; −19 забрала `S134`)
            //   показано СО СПОРОМ              293  (было 134)
            //   показано ГОЛЫМ ЧИСЛОМ           349  (49.1 % от 711; было 494 = 69.0 %)
            //
            // ⛔ И вот чего не ловит спор: его окно — ровно
            // ПОЛОВИНА ПШПВ, а подпись выбирал `MatchNuclide`
            // допуском в ПРОЦЕНТАХ. У 132 из 349 голых чисел
            // есть линия-нуклид в полосе 0.5…1.0 ПШПВ — она
            // ложится в пик краем, спутать её правдоподобно,
            // а спор про неё МОЛЧИТ; худшее отношение выходов
            // в этой полосе 53.1×. Отдельной строкой TODO.
            // (Прежние «100 из 494» и «58.5×» посчитаны тем же
            // растянутым окном и сняты.)
        }

        /// <summary>
        /// ⛔ ЛИНИЯ, ПО КОТОРОЙ АКТИВНОСТЬ НЕ СЧИТАЕТСЯ ВОВСЕ. Возвращает текст
        /// отказа либо <c>null</c>, если считать можно.
        ///
        /// ⛔ ОДНО МЕСТО НА ДВА ЧИТАТЕЛЯ (`A190`, решение Amber 06.09.2026).
        /// Правило спрашивают ДВОЕ: подпись, которой куплены беккерели
        /// (<see cref="AssignActivityLabel"/>), и спор соседей
        /// (<see cref="ScanActivityRivals"/>) — линия, по которой приложение
        /// САМО отказывает считать, соперником не бывает. Порознь эти два
        /// прочтения уже разошлись: спор считал соперником любую видимую линию
        /// с выходом больше нуля, и на корпусе это давало 19 предупреждений
        /// там, где неверного числа быть не может, и 41 завышенный множитель
        /// (худший — `G1S24_Bi207_P5` @370.819 кэВ: панель «до ×50937.50» при
        /// настоящих ×2.28). Вторая копия правила и была дефектом, поэтому
        /// правило здесь одно.
        ///
        /// ⛔ ОТКАЗ, а не предупреждение: у характеристического
        /// рентгена выхода НА РАСПАД не существует вовсе (см.
        /// `NuclideDefinition.IsElementXrayName`) — число в поле
        /// `Intencity` у него значит долю внутри K-серии, и
        /// A = N·100/(ε·I) по нему физического смысла не имеет.
        /// Тем же правилом такие линии уже исключены из
        /// построения кривой эффективности.
        ///
        /// ⛔ ЧИСЛА ЗДЕСЬ ПЕРЕМЕРЕНЫ 05.09.2026 (`S96`):
        /// прежние («59 из 678 на 53 спектрах из 81, до
        /// 2.3·10^5 Бк») записал агент, оборванный на
        /// пределе сессии, и встречной проверки они не
        /// проходили. Перемер — `s109activityprobe` по
        /// всему корпусу (129 спектров, 82 из них с
        /// кривой), поставочная `config/NuclideDefinition.xml`
        /// (152 записи, sha256 082c331db48f): до ветки
        /// активности доходят 716 пиков, из них рентгеном
        /// подписаны 57 на 50 спектрах — «Pb x-ray» 40 и
        /// «W x-ray» 17. Величину показанных за них
        /// беккерелей перемер НЕ ВОССТАНАВЛИВАЛ, и
        /// прежнее «до 2.3·10^5 Бк» снято как
        /// неподтверждённое.
        ///
        /// ⛔ `S99`, РЕШЕНИЕ Amber 26.08.2026: активность
        /// НЕ показывать, если выход линии ниже 1 % на
        /// распад родителя — тем же числом, что уже
        /// принято критерием отбора линий в нуклидный сет
        /// (`I_min` = 1 %). Одно число на проект вместо
        /// двух, и оно уже обосновано.
        ///
        /// Довод не в аккуратности: A = N·100/(ε·I), и
        /// крошечное I в знаменателе превращает шум в
        /// гигабеккерели. Спор соседей тут не
        /// спасает — у слабой линии соседей в пике может
        /// не быть вовсе, и он молчит.
        ///
        /// Цена измерена 28.08.2026 ПО САМОЙ библиотеке:
        /// в поставочной `config/NuclideDefinition.xml`
        /// из 73 видимых линий с проставленным выходом
        /// ниже 1 % ровно ШЕСТЬ, и среди них обе, ради
        /// которых строка заведена — Pu-238 152.0 кэВ
        /// (I = 0.0009 %) и Pu-239 375.0 кэВ (0.0016 %).
        /// Ни одна из шести не рентген, то есть с отказом
        /// выше они не пересекаются: поводы независимы.
        ///
        /// ⚠ Выход, РАВНЫЙ нулю, значит «не проставлен», а не «нулевой», и
        /// порогом судится наравне с крошечным нарочно: по линии без выхода
        /// беккерели тоже не считаются — <see cref="FindActivityPeak"/>
        /// требует <c>Intencity &gt; 0</c> и до ветки такую подпись не пускает.
        /// </summary>
        static string ActivityLineRefusal(NuclideDefinition line)
        {
            if (line == null)
            {
                return null;
            }

            if (NuclideDefinition.IsElementXrayName(line.Name))
            {
                return Resources.ActivityXrayRefused;
            }

            if (line.Intencity < MinimumActivityYieldPercent)
            {
                return string.Format(
                    CultureInfo.InvariantCulture,
                    Resources.ActivityLowYieldRefused,
                    MinimumActivityYieldPercent);
            }

            return null;
        }

        /// <summary>
        /// Отказ словами, когда коэффициент по кривой не получен (05.09.2026).
        /// ⛔ Не `BqCoeffOutOfRange` дословно: та строка кончается «Взято
        /// сохранённое значение», а у выделения сохранённого значения нет вовсе.
        ///
        /// (`A193`, 06.09.2026) «Кривой нет» — своим словом `ActivityNoCurveRefused`:
        /// первая фраза та же, что у панели зон (`BqCoeffNoCurve`), а хвост
        /// «взято сохранённое значение» снят по той же причине, что и у
        /// `BqCoeffOutOfRange`. ⚠ Только когда кривой НЕТ (<paramref name="noCurve"/>,
        /// то есть `Efficiency == null`): `ForLine` отвечает `NoCurve` и на кривую
        /// без двух годных точек (`FsaEfficiency.FromConfig` их не различает), а
        /// человеку, у которого кривая ВЫБРАНА, говорить «не выбрана» нельзя — для
        /// него остаётся отказ ~~`A189`~~ «кривая не даёт значения» (плечо «нет ε»
        /// `BqActivityProbe` этим и держится). Остальное сводится к тому же:
        /// кривая не даёт числа на этой энергии.
        /// </summary>
        static string ActivityCurveRefusal(double energyKev, BecquerelCoefficient.LineResult coeff, bool noCurve)
        {
            if (coeff.Problem == BecquerelCoefficient.LineProblem.OutOfRange)
            {
                return string.Format(CultureInfo.InvariantCulture, Resources.ActivityOutOfCurveRefused,
                                     energyKev, coeff.CurveMin, coeff.CurveMax);
            }

            if (coeff.Problem == BecquerelCoefficient.LineProblem.NoCurve && noCurve)
            {
                return Resources.ActivityNoCurveRefused;
            }

            // (`AMBER34`, П79 15.09.2026) Кривая СЦЕНЫ ПОЛЯ — см² на единичный
            // флюенс: активность по ней не считается, и причина — та же, что у
            // зон (`BecquerelCoefficient.Resolve`), тем же местом, что
            // «за краем» и «кривой нет». У выделения ручного режима нет —
            // здесь всегда отказ (решение Amber 15.09.2026).
            if (coeff.Problem == BecquerelCoefficient.LineProblem.FieldCurve)
            {
                return string.Format(CultureInfo.InvariantCulture, Resources.ActivityFieldCurveRefused,
                                     coeff.Refusal ?? "");
            }

            // (`AMBER34`) Кривая ОТВЕРГНУТА с названной точкой (доля выше
            // единицы): человеку — саму причину, а не «кривая не даёт числа».
            if (coeff.Problem == BecquerelCoefficient.LineProblem.CurveRefused)
            {
                return string.Format(CultureInfo.InvariantCulture, Resources.ActivityCurveRefused,
                                     coeff.Refusal ?? "");
            }

            return string.Format(CultureInfo.InvariantCulture, Resources.ActivityNoEpsilonRefused, energyKev);
        }

        // ⛔ (`AMBER2`) Здесь жила `RefusalHeight` — мерка переноса слов отказа
        // в ширину панели. Отказ на панель не выходит, мерить нечего, и метод
        // снят целиком, а не оставлен «на всякий случай»: его ОТСУТСТВИЕ —
        // признак, по которому `SelectionPanelProbeG10` узнаёт сборку с этой
        // правкой и выбирает правило сличения (у неё уже два таких признака —
        // `RefuseActivity` для `A193`/`A195` и ресурс `ActivityLcZeroRefused`
        // для `A259`). Вернуть метод — значит соврать пробе о сборке.

        /// <summary>
        /// (`A193`, решение Amber 06.09.2026 «оба, отказом на панели») Отказ вслух
        /// в состоянии, где число НЕ СЧИТАЕТСЯ ВОВСЕ — фонового спектра нет либо
        /// нетто ≤ 0 при фоне. Порядок тот же, что на пути с числом: подпись и её
        /// отказы (рентген, выход ниже порога) первыми, затем «кривой нет» — тем
        /// же `ForLine`, что и там, — и только потом причина состояния. Иначе
        /// человек без кривой у прибора и без фона видел бы ДВА разных молчания.
        /// Само поведение числа не менялось.
        /// </summary>
        void RefuseActivity(SelectionAnalytics analytics, string stateRefusal)
        {
            Peak detectedPeak = this.FindActivityPeak(analytics);
            if (detectedPeak == null)
            {
                return;
            }

            this.AssignActivityLabel(detectedPeak, analytics);
            if (analytics.ActivityRefusal != null)
            {
                return;
            }

            // Только «кривой НЕТ» идёт впереди причины состояния; кривая, которая
            // есть, но пуста или не покрывает энергию, судится, когда число
            // считается вообще (с фоном и нетто > 0) — как и до `A193`.
            bool noCurve = this.activeResultData.Efficiency == null;
            BecquerelCoefficient.LineResult coeff = BecquerelCoefficient.ForLine(
                detectedPeak.Energy, detectedPeak.Nuclide.Intencity, this.activeResultData.Efficiency);
            analytics.ActivityRefusal = noCurve && coeff.Problem == BecquerelCoefficient.LineProblem.NoCurve
                ? ActivityCurveRefusal(detectedPeak.Energy, coeff, true)
                : stateRefusal;
        }

        /// <summary>
        /// (S96) Кто ЕЩЁ мог получить эту подпись и во сколько раз тогда
        /// разъедутся беккерели.
        ///
        /// ⛔ Соперник — линия, по которой ЧИСЛО ПОКАЗАЛОСЬ БЫ. Линии, по
        /// которым сама эта ветка отказывает (<see cref="ActivityLineRefusal"/>
        /// — рентген элемента, выход ниже порога), в спор не пускаются вовсе:
        /// `A190`, решение Amber 06.09.2026; цена названа у самой проверки.
        ///
        /// Прочий отбор — тот же, что у <c>PeakDetector.MatchNuclide</c>
        /// (видимая линия с энергией, из того же набора), но окно берётся не
        /// допуском поиска, а РАЗРЕШЕНИЕМ: линия считается соперником, если она
        /// попадает в тот же пик, то есть отстоит от него не дальше половины
        /// ПШПВ выделения. Так и надо: допуск поиска задан в ПРОЦЕНТАХ
        /// (у корпусных приборов 10 %, то есть ±146 кэВ на калии), и по нему
        /// «соперником» оказывается пол-библиотеки, а различает подписи именно
        /// разрешение прибора — линии внутри одного пика неразличимы по
        /// положению в принципе (`S64`), и выбор между ними стоит числа.
        ///
        /// ⛔ ОКНО ЗДЕСЬ В КЭВ, и это ИЗМЕРЕНО (встречная проверка 05.09.2026):
        /// <c>SelectionFWHMinkev</c> приходит из
        /// <c>EnergyResolutionCalculator</c> как разность энергий на полувысоте,
        /// а <c>definition.Energy</c> — тоже кэВ. На сцене 0.25 кэВ/канал
        /// приложение вернуло 28.18 кэВ при истинной ширине 28.26 кэВ = 113.03
        /// канала, а подставная линия в полутора окнах ПО КЭВ (то есть внутри
        /// канального окна, будь оно канальным) соперником НЕ засчиталась.
        /// ⚠ Прежняя сцена проверки была ровно 1 кэВ = 1 канал и на этот вопрос
        /// отвечала «сошлось» при любом ответе. ⛔ Не путать с
        /// <c>Peak.FWHM</c>: та В КАНАЛАХ, и подставлять её сюда нельзя —
        /// именно на этом ошиблись пробы `bqactivityprobe` и
        /// `s109activityprobe`.
        ///
        /// Цена считается по выходам: ε берётся по ЭНЕРГИИ ПИКА, а не линии
        /// (см. вызов <c>BecquerelCoefficient.TryForLine</c> выше), поэтому
        /// подмена подписи меняет ровно множитель 1/I% — это следует из самого
        /// вызова, а не из счёта. ⚠ Прежняя приписка «проверено счётом на
        /// корпусе: у всех 2138 пар» СНЯТА: числа 2138 нет ни в одной выгрузке,
        /// и повторить его не по чему. Пар «пик — соперник» на корпусе с
        /// правильным окном — 549 (было 218 тем же прогоном с канальным).
        /// </summary>
        void ScanActivityRivals(Peak peak, SelectionAnalytics analytics)
        {
            analytics.ActivityRivals = 0;
            analytics.ActivityRivalFactor = 1.0;
            if (peak == null || peak.Nuclide == null || !(peak.Nuclide.Intencity > 0.0))
            {
                return;
            }

            double window = 0.5 * analytics.SelectionFWHMinkev;
            if (!(window > 0.0) || this.nuclideManager == null)
            {
                return;
            }

            List<NuclideDefinition> definitions = this.nuclideManager.NuclideDefinitions;
            if (definitions == null)
            {
                return;
            }

            NuclideSet set = this.nuclideManager.ActiveSet;
            foreach (NuclideDefinition definition in definitions)
            {
                if (definition == null || !definition.Visible || definition.Energy == 0.0)
                {
                    continue;
                }

                if (set != null && (definition.Sets == null || !definition.Sets.Contains(set.Id)))
                {
                    continue;
                }

                if (!(definition.Intencity > 0.0))
                {
                    continue;
                }

                // ⛔ ОТКАЗНАЯ ЛИНИЯ СОПЕРНИКОМ НЕ БЫВАЕТ ВОВСЕ (`A190`, решение
                // Amber 06.09.2026). Спор отвечает на вопрос «кто ЕЩЁ мог бы
                // получить эту подпись и во сколько раз тогда разъедутся
                // беккерели», а по линии, которой приложение само отказывает
                // считать (рентген элемента, выход ниже порога), беккерелей не
                // бывает: подставив её, человек увидел бы не другое число, а
                // ОТКАЗ. Множитель по ней бессмыслен вдвойне — у рентгена
                // `Intencity` значит долю внутри K-серии, а не выход на распад.
                //
                // Правило спрашивается ОДНО И ТО ЖЕ, что у подписи
                // (`ActivityLineRefusal`): вторая копия этих двух признаков и
                // была дефектом `A190`.
                //
                // ⚠ ЦЕНА НАЗВАНА И ПРИНЯТА: теряется предупреждение «подпись
                // может быть рентгеном». Измерено по корпусу (129 спектров,
                // поставочная библиотека, 568 показанных чисел): линия рентгена
                // стоит в том же пике у 8 подписей на 8 спектрах, и все восемь
                // теряют спор целиком («Pb x-ray» 7, «W x-ray» 1). Отвергнута
                // постановка «пускать соперниками, но не в множитель»: она
                // оставляла бы на панели «1 соперник, до ×1.0».
                if (ActivityLineRefusal(definition) != null)
                {
                    continue;
                }

                // Сама подпись соперником себе не бывает. Сравнение по имени И
                // энергии, а не по ссылке: список нуклидов панель поиска пиков
                // пересобирает, и ссылка у подписи может быть уже не из него.
                if (definition.Name == peak.Nuclide.Name
                    && Math.Abs(definition.Energy - peak.Nuclide.Energy) < 1E-09)
                {
                    continue;
                }

                if (Math.Abs(definition.Energy - peak.Energy) > window)
                {
                    continue;
                }

                analytics.ActivityRivals++;
                double factor = peak.Nuclide.Intencity / definition.Intencity;
                if (factor < 1.0)
                {
                    factor = 1.0 / factor;
                }

                if (factor > analytics.ActivityRivalFactor)
                {
                    analytics.ActivityRivalFactor = factor;
                }
            }
        }

        int VisibleLeftPixel
        {
            get
            {
                return this.left + 1;
            }
        }

        int VisibleRightPixel
        {
            get
            {
                return this.left + this.width;
            }
        }

        /// <summary>
        /// ⛔ `AMBER88` (П146, 24.09.2026): НОМЕР КАНАЛА — ЕГО ЦЕНТР, И НА ГРАФИКЕ
        /// ТОЖЕ. Приложение объявило (`AMBER71`/`AMBER73`): энергия канала k —
        /// `ChannelToEnergy(k)`, канал занимает отрезок k ± ½. График же жил по
        /// соглашению «край»: точка канала — `ChannelToEnergy(k + 0.5)` (в режиме
        /// каналов `(k + 0.5) · hs`), карта «пиксель → канал» — отбрасыванием
        /// дробной части. Линии библиотеки, линейка, пределы ROI и опоры FSA
        /// стоят ровно в E — и кривая, ленты FSA, флажки пиков и курсор были на
        /// h/2 правее их (`ChartCentreProbeP146`: при h = 2.5 кэВ — 1.25 кэВ,
        /// курсор на вершине пика показывал E + h/2). Теперь точка канала — его
        /// центр, а дробная позиция относится к БЛИЖАЙШЕМУ центру — этим
        /// методом, одним на весь вид (и соответствие каналов фона каналам
        /// спектра при разных калибровках — тоже).
        /// </summary>
        static int NearestChannel(double channel)
        {
            return (int)Math.Floor(channel + 0.5);
        }

        bool TryMapPixelToChannel(int pixelX, EnergySpectrum spectrum, EnergyCalibration calibration, bool isBackground, out int channel)
        {
            channel = 0;
            if (spectrum == null || calibration == null || spectrum.NumberOfChannels <= 0)
            {
                return false;
            }

            if (this.horizontalUnit == HorizontalUnit.Energy)
            {
                double energy = (double)(pixelX - this.scrollX - this.left) / this.horizontalScale / this.pixelPerEnergy + this.energyViewOffset;
                channel = NearestChannel(PolynomialEnergyCalibration.ChannelOf(calibration, energy, spectrum.NumberOfChannels));
            }
            else if (isBackground && this.backgroundEnergyCalibration != null && !this.baseEnergyCalibration.Equals(this.backgroundEnergyCalibration))
            {
                double baseChannel = (double)(pixelX - this.scrollX - this.left) / this.horizontalScale;
                double energy = this.baseEnergyCalibration.ChannelToEnergy(baseChannel);
                channel = NearestChannel(PolynomialEnergyCalibration.ChannelOf(this.backgroundEnergyCalibration, energy, spectrum.NumberOfChannels));
            }
            else
            {
                channel = NearestChannel((double)(pixelX - this.scrollX - this.left) / this.horizontalScale);
            }

            if (channel < 0)
            {
                channel = 0;
            }
            else if (channel >= spectrum.NumberOfChannels)
            {
                channel = spectrum.NumberOfChannels - 1;
            }

            return true;
        }

        bool TryGetVisibleChannelRange(EnergySpectrum spectrum, EnergyCalibration calibration, bool isBackground, out int startChannel, out int endChannel)
        {
            startChannel = 0;
            endChannel = -1;

            if (spectrum == null || spectrum.NumberOfChannels <= 0 || calibration == null)
            {
                return false;
            }

            int margin = 2;
            bool hasStart = this.TryMapPixelToChannel(this.VisibleLeftPixel, spectrum, calibration, isBackground, out startChannel);
            bool hasEnd = this.TryMapPixelToChannel(this.VisibleRightPixel, spectrum, calibration, isBackground, out endChannel);

            if (!hasStart)
            {
                startChannel = 0;
            }
            if (!hasEnd)
            {
                endChannel = spectrum.NumberOfChannels - 1;
            }

            if (startChannel > endChannel)
            {
                int tmp = startChannel;
                startChannel = endChannel;
                endChannel = tmp;
            }

            startChannel = Math.Max(0, startChannel - margin);
            endChannel = Math.Min(spectrum.NumberOfChannels - 1, endChannel + margin);
            return endChannel >= startChannel;
        }

        /// <summary>
        /// ⛔ ФЛАЖОК ПОД КУРСОРОМ — ПОДСКАЗКА ПО ВСЕЙ БИБЛИОТЕКЕ НУКЛИДОВ, а не
        /// подпись пика (`AMBER21`, задача Amber 12.09.2026, консоль, дословно:
        /// «Раньше при движении мышки на позицию отрисовки курсора отображались
        /// флажки из всей библиотеки изотопов, радиус подбора — согласно
        /// настройке [«Mouse cursor peak settings», Pitch / Percent]. Сейчас
        /// отображаются флажки только обнаруженных пиков» → «вернуть отображение
        /// как было … флажок под курсором перебирал ВСЮ библиотеку нуклидов сам
        /// — отбор „ближайшая видимая линия в окне Pitch + E·Percent/100“ и
        /// только про него»).
        ///
        /// ⛔ ЭТО РЕШЕНИЕ Amber 12.09.2026 ПОВЕРХ РЕШЕНИЯ 06.09.2026, А НЕ ОТКАТ
        /// ПО НЕДОСМОТРУ. Полоса F49 (`A228`, коммит `fe5ba764`) по решению
        /// «свести отбор в одно место» сделала подпись под курсором подписью
        /// ближайшего найденного пика (`DetectedPeaks`, окно
        /// <see cref="PeakDetector.MaximumLabelMissInFwhm"/>) — и цену того
        /// решения измерила: имя нуклида над голым континуумом исчезло
        /// (80333 положений курсора → 0), курсор в найденном пике сошёлся с
        /// таблицей (679 расхождений из 1522 → 0). Amber посмотрела на результат
        /// и назвала подсказку по библиотеке под курсором ОТДЕЛЬНОЙ ФУНКЦИЕЙ, а
        /// не вторым путём подписи: человек ведёт курсор по шкале и хочет
        /// видеть, какая линия библиотеки ближе всего к этой энергии, — в том
        /// числе там, где найденного пика нет. Цена возврата принята той же
        /// задачей: флажок под курсором и таблица состава снова расходятся
        /// (порядок 679 пиков из 1522 на корпусе с поставочной библиотекой), и
        /// имя стоит над континуумом (порядок 122936 положений из 333316 вне
        /// пиков). Замер полосы П15 — `handover/handover-2026-09-12-p15-cursor-library.md`.
        ///
        /// Тело ниже — ДОСЛОВНО состояние `fe5ba764^` (`git show
        /// fe5ba764^:BecquerelMonitor/EnergySpectrumView.cs`, строки 1211–1256):
        /// вся библиотека `nuclideManager.NuclideDefinitions`, только `Visible`
        /// (галка «показывать» в `NuclideDefinitionForm`, `S31`), окно
        /// `(int)EnergyPitch + E·(int)EnergyPercent/100` из `ChartViewConfig`
        /// («Mouse cursor peak settings» в `GlobalConfigForm`, умолчания
        /// 5 кэВ и 1 %), ближайшая по |ΔE|, синтетический `Peak{Energy, Nuclide}`
        /// — его рисует тот же `DrawPeakFlag` → `PeakDetector.PeakLabel` одним
        /// именем (`NuclideCandidates` без списка отдаёт победителя).
        ///
        /// ⛔ Подпись САМОГО ПИКА (таблица состава, флажок над пиком) этим не
        /// трогается: она по-прежнему идёт `PeakDetector.MatchNuclides` +
        /// `ConfirmLabels` (`S134`, `S64`, `A197`, `A227`), и `LabelTruthProbe`
        /// обязан давать Δ = 0 по всем разрядам. Встроенное ожидание
        /// `LabelPathProbeF49` «0 расхождений курсора с таблицей» с 12.09.2026
        /// ОТКАЗЫВАЕТ по построению — это положительный контроль возврата, а
        /// не дефект; число прогона задаётся ключом `--expect-cursor-mismatch=`.
        /// </summary>
        void EnsureCursorNuclidePeak()
        {
            if (!this.nuclideCursorPeakDirty)
            {
                return;
            }

            this.nuclideCursorPeak = null;
            this.nuclideCursorPeakDirty = false;

            if (!this.validCursor || this.cursorChannel < 0 || this.nuclideManager == null || this.nuclideManager.NuclideDefinitions == null)
            {
                return;
            }

            int percent = (int)this.globalConfigManager.GlobalConfig.ChartViewConfig.EnergyPercent;
            int pitch = (int)this.globalConfigManager.GlobalConfig.ChartViewConfig.EnergyPitch;
            double bestEnergy = 0.0;
            NuclideDefinition bestNuclide = null;

            foreach (NuclideDefinition nuclideDefinition in this.nuclideManager.NuclideDefinitions)
            {
                if (!nuclideDefinition.Visible)
                {
                    continue;
                }

                double delta = (double)pitch + nuclideDefinition.Energy * (double)percent / 100.0;
                if (this.cursorEnergy < nuclideDefinition.Energy - delta || this.cursorEnergy > nuclideDefinition.Energy + delta)
                {
                    continue;
                }

                if (bestNuclide == null || Math.Abs(this.cursorEnergy - bestEnergy) > Math.Abs(this.cursorEnergy - nuclideDefinition.Energy))
                {
                    bestEnergy = nuclideDefinition.Energy;
                    bestNuclide = nuclideDefinition;
                }
            }

            if (bestNuclide != null)
            {
                Peak peak = new Peak();
                peak.Energy = bestEnergy;
                peak.Nuclide = bestNuclide;
                this.nuclideCursorPeak = peak;
            }
        }

        // Token: 0x060004AD RID: 1197 RVA: 0x00016630 File Offset: 0x00014830
        int CalcMaximumXValue()
        {
            return CalcXValue(this.numberOfChannels);
        }

        int CalcXValue(int channel)
        {
            if (this.dirty)
            {
                RecalcChartParameters();
                this.dirty = false;
            }
            return (int)((this.energyCalibration.ChannelToEnergy((double)channel) - this.energyViewOffset) * this.pixelPerEnergy * this.horizontalScale);
        }

        int CalcChanValue(int scrollBarPos)
        {
            if (this.dirty)
            {
                RecalcChartParameters();
                this.dirty = false;
            }
            return (int)(PolynomialEnergyCalibration.ChannelOf(this.energyCalibration, (double)(scrollBarPos) / this.pixelPerEnergy / this.horizontalScale + this.energyViewOffset, this.energySpectrum.NumberOfChannels));
        }

        // Token: 0x060004AE RID: 1198 RVA: 0x0001666C File Offset: 0x0001486C
        public void RecalcScrollBar()
        {
            if (this.resultDataList == null)
            {
                this.hScrollBar1.Enabled = false;
                this.hScrollBar1.Value = 0;
                this.vScrollBar1.Enabled = false;
                this.vScrollBar1.Value = 0;
                return;
            }
            this.totalMaxChannel = 0;
            foreach (ResultData resultData in this.resultDataList)
            {
                int num = resultData.EnergySpectrum.NumberOfChannels;
                if (num > this.totalMaxChannel)
                {
                    this.totalMaxChannel = num;
                }
            }
            int num2 = this.CalcMaximumXValue() + 5;
            int num3 = base.Height - this.bottom - this.hScrollBar1.Height;
            int num4 = base.Width - this.left - this.vScrollBar1.Width;
            // ⛔ (П271, 14.10.2026) Правый край спектра левее нуля (масштаб ноль или
            // отрицательный) — прокручивать нечего. Прежде ветка ставила `Minimum = 0`,
            // затем `Maximum = num2 < 0`: полоса опускала `Minimum` и `Value` до `num2`,
            // `ValueChanged` → `RefreshViewportData` → сюда же снова `Minimum = 0` …
            // — `Value` металась между нулём и `num2` без конца, `StackOverflowException`
            // (сворачивание окна в режиме «Fit», П270). При обычных размерах `num2` ≥ 5,
            // и условие ничего не меняет.
            if (num2 > 0 && num2 - num4 > 0)
            {
                this.hScrollBar1.Enabled = true;
                Size size = this.hScrollBar1.Size;
                this.hScrollBar1.Minimum = 0;
                this.hScrollBar1.Maximum = num2;
                if (num4 < 0)
                {
                    this.hScrollBar1.LargeChange = 0;
                }
                else
                {
                    this.hScrollBar1.LargeChange = num4;
                }
                this.hScrollBar1.SmallChange = 100;
                if (this.hScrollBar1.Value > num2 - num4)
                {
                    this.hScrollBar1.Value = num2 - num4;
                }
                if (this.hScrollBar1.Value < this.hScrollBar1.Minimum)
                {
                    this.hScrollBar1.Value = this.hScrollBar1.Minimum;
                }
            }
            else
            {
                this.hScrollBar1.Enabled = false;
                this.hScrollBar1.Maximum = 0;
                this.hScrollBar1.Minimum = 0;
                this.hScrollBar1.Value = 0;
            }
            int num5 = (int)((double)num3 * this.verticalScale);
            if (num5 - num3 > 0)
            {
                this.vScrollBar1.Enabled = true;
                this.vScrollBar1.Minimum = 0;
                this.vScrollBar1.Maximum = num5;
                if (num3 < 0)
                {
                    this.vScrollBar1.LargeChange = 0;
                }
                else
                {
                    this.vScrollBar1.LargeChange = num3;
                }
                this.vScrollBar1.SmallChange = 100;
                if (this.scrollY > num5 - num3)
                {
                    this.scrollY = num5 - num3;
                }
                if (this.scrollY < this.vScrollBar1.Minimum)
                {
                    this.scrollY = this.vScrollBar1.Minimum;
                }
                this.vScrollBar1.Value = this.scrollY;
                return;
            }
            this.vScrollBar1.Enabled = false;
            this.vScrollBar1.Maximum = 0;
            this.vScrollBar1.Minimum = 0;
            this.vScrollBar1.Value = 0;
        }

        // Token: 0x17000190 RID: 400
        // (get) Token: 0x060004AF RID: 1199 RVA: 0x0001694C File Offset: 0x00014B4C
        public ScrollBar ScrollBar
        {
            get
            {
                return this.vScrollBar1;
            }
        }

        // Token: 0x060004B0 RID: 1200 RVA: 0x00016954 File Offset: 0x00014B54
        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            if (!this.hScrollBar1.Visible)
            {
                return;
            }
            this.EnsureViewData();
            if (this.CtrlKeyPressed)
            {
                // Change Horizontal Scale
                double maxScale = (double)(base.Width - this.left - this.vScrollBar1.Width) / (this.energyCalibration.ChannelToEnergy((double)this.numberOfChannels) * this.pixelPerEnergy + 8.0);
                double newHorizontalScale = this.horizontalScale;
                if (e.Delta < 0)
                {
                    newHorizontalScale = Math.Max(maxScale, 0.9 * newHorizontalScale);
                } else
                {
                    newHorizontalScale = Math.Min(10, 1.1 * newHorizontalScale);
                }
                int screenXOffset = base.Width - this.left - this.vScrollBar1.Width - 5;
                int medCh = CalcChanValue(this.hScrollBar1.Value + screenXOffset / 2);
                this.horizontalScale = newHorizontalScale;
                if (ActionEvent != null) ActionEvent(this, new EnergySpectrumActionEventArgs(true, (decimal)this.horizontalScale));
                this.hScrollBar1.Maximum = this.CalcMaximumXValue() + 5;
                int newValue = CalcXValue(medCh) - screenXOffset / 2;
                if (newValue < 0) { newValue = 0; }
                if (newValue > this.hScrollBar1.Maximum) {  newValue = this.hScrollBar1.Maximum; }
                this.hScrollBar1.Value = newValue;

                this.RefreshViewportData();
                base.Invalidate();
            } else
            {
                // Horizontal scroll
                int num = e.Delta * SystemInformation.MouseWheelScrollLines / 120;
                int num2 = this.hScrollBar1.Value;
                num2 -= num * 15;
                if (num2 < this.hScrollBar1.Minimum)
                {
                    num2 = this.hScrollBar1.Minimum;
                }
                int maximum = this.hScrollBar1.Maximum;
                if (num2 > maximum)
                {
                    num2 = maximum;
                }
                this.hScrollBar1.Value = num2;
                base.Invalidate();
            }
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.A)
            {
                FitHorizontalScale();
                return;
            }
            if (e.KeyCode == Keys.M)
            {
                ZoominSelectedRegion();
                return;
            }
            if (e.KeyCode == Keys.ControlKey)
            {
                this.CtrlKeyPressed = true;
                return;
            }
            base.OnKeyDown(e);
        }

        protected override void OnKeyUp(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.ControlKey)
            {
                this.CtrlKeyPressed = false;
                return;
            }
            base.OnKeyUp(e);
        }

        // Token: 0x060004B1 RID: 1201 RVA: 0x000169E4 File Offset: 0x00014BE4
        protected override void OnPaintBackground(PaintEventArgs e)
        {
            Graphics graphics = e.Graphics;
            if (this.resultDataList == null)
            {
                return;
            }
            using (Brush brush = new SolidBrush(this.globalConfigManager.GlobalConfig.ColorConfig.BackgroundColor.Color))
            {
                graphics.FillRectangle(brush, this.left, 0, this.width, this.height);
            }
        }

        // Token: 0x060004B2 RID: 1202 RVA: 0x00016A60 File Offset: 0x00014C60
        protected override void OnPaint(PaintEventArgs pe)
        {
            Graphics graphics = pe.Graphics;
            if (this.resultDataList == null)
            {
                return;
            }
            if (this.LiveTimeRefusal != null)
            {
                this.DrawUnreliableSpectrum(graphics);
                return;
            }
            this.EnsureViewData();
            var state = graphics.Save();
            this.DrawChart(graphics);
            graphics.Restore(state);
            string warning = LiveTimeWarning(this.activeResultData?.EnergySpectrum);
            if (warning == null)
                warning = LiveTimeWarning(this.activeResultData?.BackgroundEnergySpectrum);
            if (this.resultDataList.Any(item => item != this.activeResultData && item.Visible && !CanCompareExposure(item)))
                warning = Resources.LiveTimeComparisonSkipped;
            if (warning != null)
            {
                var bounds = new Rectangle(8, 8, Math.Max(1, this.ClientSize.Width - 16), 48);
                TextRenderer.DrawText(graphics, warning, this.Font, bounds, Color.DarkOrange,
                    Color.LemonChiffon, TextFormatFlags.WordBreak | TextFormatFlags.NoPadding);
            }
        }

        // Draw only the original channel counts while a quantitative result is unsafe.
        void DrawUnreliableSpectrum(Graphics g)
        {
            g.Clear(this.BackColor);
            var spectrum = this.activeResultData?.EnergySpectrum;
            if (spectrum == null) return;
            string message = this.LiveTimeRefusal;
            int messageWidth = Math.Max(1, this.ClientSize.Width - 16);
            Size messageSize = TextRenderer.MeasureText(message, this.Font,
                new Size(messageWidth, int.MaxValue), TextFormatFlags.WordBreak | TextFormatFlags.NoPadding);
            TextRenderer.DrawText(g, message, this.Font,
                new Rectangle(8, 8, messageWidth, messageSize.Height), Color.DarkRed,
                TextFormatFlags.WordBreak | TextFormatFlags.NoPadding);
            string observed = Resources.LiveTimeObservedCps + ": " +
                spectrum.ObservedCountRate.ToString("f2", CultureInfo.InvariantCulture) + " cps";
            int observedY = 12 + messageSize.Height;
            g.DrawString(observed, this.Font, Brushes.Black, 8, observedY);
            int[] counts = spectrum.Spectrum;
            if (counts == null || counts.Length == 0 || this.ClientSize.Width < 30 || this.ClientSize.Height < 75)
                return;
            int left = 12, right = this.ClientSize.Width - 12, top = observedY + 28, bottom = this.ClientSize.Height - 24;
            if (bottom <= top) return;
            int maximum = 1;
            foreach (int count in counts) maximum = Math.Max(maximum, count);
            g.DrawLine(Pens.Gray, left, bottom, right, bottom);
            g.DrawLine(Pens.Gray, left, top, left, bottom);
            // Preserve narrow peaks when many channels share a screen pixel.
            for (int x = left; x <= right; x++)
            {
                int from = (int)((long)(x - left) * counts.Length / (right - left + 1));
                int end = (int)((long)(x - left + 1) * counts.Length / (right - left + 1));
                end = Math.Min(counts.Length, Math.Max(from + 1, end));
                int peak = 0;
                for (int i = from; i < end; i++) peak = Math.Max(peak, counts[i]);
                int y = bottom - (int)((double)peak / maximum * (bottom - top));
                g.DrawLine(Pens.SteelBlue, x, bottom, x, y);
            }
            g.DrawString(Resources.ChartHeaderChannel + " / " + Resources.ChartHeaderGrossCounts,
                this.Font, Brushes.Black, left, bottom + 2);
        }

        // Token: 0x060004B3 RID: 1203 RVA: 0x00016A8C File Offset: 0x00014C8C
        public void PrepareViewData()
        {
            this.PrepareDrawingData(true);
        }

        private void PrepareDrawingData(bool requestFsa)
        {
            if (this.resultDataList == null)
            {
                return;
            }
            this.energySpectrum = this.activeResultData.EnergySpectrum;
            if (this.LiveTimeRefusal != null)
            {
                this.InvalidateSelectionAnalytics();
                this.preparedViewDataDirty = true;
                return;
            }
            // ⛔ (`AMBER109`, П167 28.09.2026) Фон в чужой калибровке вид держит
            // ПЕРЕЛОЖЕННЫМ в шкалу спектра по перекрытию энергий: панель
            // выделения, фон под курсором, отрисовка и подгонка вертикали брали
            // канал фона ближайшим, без множителя h_спектр/h_фон, и фон в окне
            // уезжал на −18…+7 % (`RC103_Th232WT20`). Равные калибровки — тот
            // же объект документа, побитово прежнее.
            EnergySpectrum background = this.activeResultData.BackgroundEnergySpectrum;
            if (background?.HasUnreliableLiveTime == true && this.backgroundMode == BackgroundMode.Invisible)
                background = null;
            bool backgroundHasNoScale = background != null && background.EnergyCalibration == null;
            this.backgroundCalibrationRefusal = backgroundHasNoScale
                ? Resources.ResourceManager.GetString("ChartBackgroundWithoutCalibration", CultureInfo.CurrentUICulture)
                : null;
            try
            {
                this.backgroundEnergySpectrum = backgroundHasNoScale ? null
                    : SpectrumAriphmetics.BackgroundInScaleOf(background, this.energySpectrum);
            }
            catch (OverflowException)
            {
                this.backgroundEnergySpectrum = null;
                this.backgroundCalibrationRefusal = Resources.ERRChannelLimit;
            }
            if (this.numberOfChannels > 0 && this.numberOfChannels != this.energySpectrum.NumberOfChannels)
            {
                this.dirty = true;
            }
            this.numberOfChannels = this.energySpectrum.NumberOfChannels;
            this.energyCalibration = this.energySpectrum.EnergyCalibration;
            this.baseEnergyCalibration = this.energySpectrum.EnergyCalibration;
            if (this.backgroundEnergySpectrum != null)
            {
                this.backgroundNumberOfChannels = this.backgroundEnergySpectrum.NumberOfChannels;
                this.backgroundEnergyCalibration = this.backgroundEnergySpectrum.EnergyCalibration;
            }
            else
            {
                // (`AMBER182`, 05.10.2026) Фона не стало — калибровка и число каналов
                // фона не должны переживать его: отрисовка континуума при оси X в
                // каналах (`DrawLineChart`, ветка `backgroundEnergyCalibration != null
                // && isBackground`) разыменовывала null-спектр фона.
                this.backgroundNumberOfChannels = 0;
                this.backgroundEnergyCalibration = null;
            }

            this.CalculateDataForSpecificModes(requestFsa);
            this.SetupDrawingData();
            this.CalculateDrawingDataBoundaries();
            this.ApplySmoothingToDrawingData();
            this.preparedViewDataDirty = false;
            this.viewportDataDirty = false;
            this.nuclideCursorPeakDirty = true;
        }

        private void CalculateDataForSpecificModes(bool requestFsa)
        {
            if (this.backgroundMode == BackgroundMode.Substract)
            {
                if (this.backgroundEnergySpectrum != null && this.backgroundEnergySpectrum.EffectiveLiveTime != 0.0)
                {
                    // (`AMBER109`) Фон документа, не переложенная копия вида:
                    // вычитание раскладывает его само, и вычтенный спектр на
                    // экране — ТОТ ЖЕ, что у поиска пиков и экспорта ECSV.
                    SpectrumAriphmetics sa = new SpectrumAriphmetics(this.energySpectrum);
                    this.substractedEnergySpectrum = sa.Substract(this.activeResultData.BackgroundEnergySpectrum);
                    sa.Dispose();
                }
                else
                {
                    this.substractedEnergySpectrum = this.energySpectrum;
                }
            }

            this.continuumRefusal = null;
            if (this.backgroundMode == BackgroundMode.ShowContinuum && this.activeResultData.FwhmCalibration == null)
            {
                // (`AMBER328`, находка Н2 полосы a328; решение Amber 13.11.2026 «Чинить
                // сейчас: отказ с причиной») Без калибровки FWHM континуум не строится:
                // окно SNIP — это ширина пика. Прежде здесь падало приложение
                // (`NullReferenceException` в `SpectrumAriphmetics.FWHM`). Теперь
                // графику нечего рисовать под пиками, а причину он называет тем же
                // способом, что отказ FSA, — строкой на панели под значениями курсора
                // (<see cref="ShowBackgroundRefusal"/>).
                this.continuumEnergySpectrum = null;
                this.peakEnergySpectrum.Clear();
                this.continuumRefusal = Resources.ContinuumNoFwhmRefusal;
            }
            else if (this.backgroundMode == BackgroundMode.ShowContinuum)
            {
                SpectrumAriphmetics sa = new SpectrumAriphmetics(this.activeResultData.FwhmCalibration, this.energySpectrum, this.smoothingMethod);
                List<Peak> peaks = this.activeResultData.DetectedPeaks != null
                    ? new List<Peak>(this.activeResultData.DetectedPeaks)
                    : new List<Peak>();
                double widenFactor = 1.2;
                if (this.activeResultData.PeakDetectionMethodConfig is FWHMPeakDetectionMethodConfig fwhmDetConfig)
                {
                    widenFactor = fwhmDetConfig.PeakWidthWidenFactor;
                }
                this.continuumEnergySpectrum = sa.Continuum(peaks, peakWidthWidenFactor: widenFactor);

                this.peakEnergySpectrum.Clear();
                if (peaks.Count > 0)
                {
                    for (int i = 0; i < peaks.Count; i++)
                    {
                        var peakInfoTuple = sa.GetPeak(peaks[i], this.continuumEnergySpectrum);
                        this.peakEnergySpectrum.Add(new PeakEnergySpectrumInfo(
                            peakInfoTuple.Item1,
                            peakInfoTuple.Item2,
                            peakInfoTuple.Item3,
                            peakInfoTuple.Item4));
                    }
                }

                sa.Dispose();
            }

            if (this.backgroundMode == BackgroundMode.ShowFSA && requestFsa)
            {
                // Полноспектральное разложение считается в фоне: здесь оно
                // только ставится в очередь, если устарело.
                this.UpdateFsaOverlay();
            }

            if (this.backgroundMode == BackgroundMode.NormalizeByEfficiency)
            {
                EfficiencyConfigData efficiency = this.activeResultData.Efficiency;
                if (this.backgroundEnergySpectrum != null && this.backgroundEnergySpectrum.EffectiveLiveTime != 0.0)
                {
                    this.normByEffBgEnergySpectrum = NormalizeForView(this.backgroundEnergySpectrum, efficiency);
                }
                else
                {
                    this.normByEffBgEnergySpectrum = this.backgroundEnergySpectrum;
                }

                this.normByEffEnergySpectrum = NormalizeForView(this.energySpectrum, efficiency);
            }
        }

        private EnergySpectrum NormalizeForView(EnergySpectrum spectrum, EfficiencyConfigData efficiency)
        {
            try
            {
                return SpectrumAriphmetics.NormalizeSpectrum(spectrum, efficiency);
            }
            catch (OverflowException)
            {
                this.backgroundCalibrationRefusal = Resources.ERRChannelLimit;
                return null;
            }
        }

        private void ApplySmoothingToDrawingData()
        {
            if (this.smoothingMethod == SmoothingMethod.SimpleMovingAverage)
            {
                SpectrumAriphmetics sa = new SpectrumAriphmetics();
                int numberOfSMADataPoints = this.globalConfigManager.GlobalConfig.ChartViewConfig.NumberOfSMADataPoints;
                int countlimit = this.globalConfigManager.GlobalConfig.ChartViewConfig.CountLimit;
                bool progressiveSmooth = this.globalConfigManager.GlobalConfig.ChartViewConfig.ProgresiveSmooth;
                foreach (ResultData resultData in this.resultDataList)
                {
                    resultData.EnergySpectrum.DrawingSpectrum = sa.SMA2(resultData.EnergySpectrum.DrawingSpectrum, numberOfSMADataPoints, countlimit: countlimit, progressive: progressiveSmooth);

                }
                if (this.IsBackgroundVisible())
                {
                    this.backgroundEnergySpectrum.DrawingSpectrum = sa.SMA2(this.backgroundEnergySpectrum.DrawingSpectrum, numberOfSMADataPoints, countlimit: countlimit, progressive: progressiveSmooth);
                }
                if (this.backgroundMode == BackgroundMode.ShowContinuum && this.continuumEnergySpectrum != null)
                {
                    this.continuumEnergySpectrum.DrawingSpectrum = sa.SMA2(this.continuumEnergySpectrum.DrawingSpectrum, numberOfSMADataPoints, countlimit: countlimit, progressive: progressiveSmooth);
                }
                for (int i = 0; i < this.peakEnergySpectrum.Count; i++)
                {
                    PeakEnergySpectrumInfo peakInfo = this.peakEnergySpectrum[i];
                    peakInfo.DrawingPeakSpectrum = sa.SMA2((double[])peakInfo.PeakSpectrum.Clone(), numberOfSMADataPoints, countlimit: countlimit, progressive: progressiveSmooth);
                }
                sa.Dispose();
            }
            else if (this.smoothingMethod == SmoothingMethod.WeightedMovingAverage)
            {
                SpectrumAriphmetics sa = new SpectrumAriphmetics();
                int numberOfWMADataPoints = this.globalConfigManager.GlobalConfig.ChartViewConfig.NumberOfWMADataPoints;
                int countlimit = this.globalConfigManager.GlobalConfig.ChartViewConfig.CountLimit;
                bool progressiveSmooth = this.globalConfigManager.GlobalConfig.ChartViewConfig.ProgresiveSmooth;
                foreach (ResultData resultData in this.resultDataList)
                {
                    resultData.EnergySpectrum.DrawingSpectrum = sa.WMA2(resultData.EnergySpectrum.DrawingSpectrum, numberOfWMADataPoints, countlimit: countlimit, progressive: progressiveSmooth);
                }
                if (this.IsBackgroundVisible())
                {
                    this.backgroundEnergySpectrum.DrawingSpectrum = sa.WMA2(this.backgroundEnergySpectrum.DrawingSpectrum, numberOfWMADataPoints, countlimit: countlimit, progressive: progressiveSmooth);
                }
                if (this.backgroundMode == BackgroundMode.ShowContinuum && this.continuumEnergySpectrum != null)
                {
                    this.continuumEnergySpectrum.DrawingSpectrum = sa.WMA2(this.continuumEnergySpectrum.DrawingSpectrum, numberOfWMADataPoints, countlimit: countlimit, progressive: progressiveSmooth);
                }
                for (int i = 0; i < this.peakEnergySpectrum.Count; i++)
                {
                    PeakEnergySpectrumInfo peakInfo = this.peakEnergySpectrum[i];
                    peakInfo.DrawingPeakSpectrum = sa.WMA2((double[])peakInfo.PeakSpectrum.Clone(), numberOfWMADataPoints, countlimit: countlimit, progressive: progressiveSmooth);
                }
                sa.Dispose();
            }
        }

        private void CalculateDrawingDataBoundaries()
        {
            this.height = base.ClientSize.Height - this.bottom - this.hScrollBar1.Height;
            this.width = base.ClientSize.Width - this.left - this.vScrollBar1.Width;
            this.scrollX = -this.hScrollBar1.Value;
            this.scrollY = -this.vScrollBar1.Value;
            this.minChannel = 0;
            this.maxChannel = this.numberOfChannels - 1;
            if (this.fittingMode != VerticalFittingMode.None)
            {
                this.minChannel = Math.Max((int)CalcChanValue(-this.scrollX) - 5, 0);
                // (`AMBER201`, мелочь 6.11, 05.10.2026) Правый край окна — по самому
                // краю поля (+1: цикл ниже исключает `maxChannel`). Прежде здесь
                // стояло «− 5», и шесть правых видимых каналов в подгонку не
                // входили: при увеличении пик у правого края уходил за верх поля.
                // Последний канал спектра цикл по-прежнему не берёт (`k <
                // maxChannel` при `maxChannel = N − 1`) — в нём у Atom Spectra
                // копится переполнение АЦП (21 из 136 спектров корпуса: выше всего
                // спектра), и на полном виде окно от этого не меняется.
                this.maxChannel = Math.Min((int)CalcChanValue(-this.scrollX + this.width) + 1, this.numberOfChannels - 1);
            }

            // compute global min/max over all visible spectra (including background if visible)
            this.totalMaxValue = 0.0;
            this.totalMinValue = double.PositiveInfinity;

            if (this.IsBackgroundVisible())
            {
                for (int i = 0; i < this.numberOfChannels - 1; i++)
                {
                    double e = this.energyCalibration.ChannelToEnergy((double)i);
                    int bgChannel;
                    bgChannel = NearestChannel(PolynomialEnergyCalibration.ChannelOf(this.backgroundEnergyCalibration, e, this.backgroundEnergySpectrum.NumberOfChannels));

                    if (bgChannel < 0 || bgChannel >= this.backgroundEnergySpectrum.NumberOfChannels)
                    {
                        continue;
                    }

                    double bgChannelValue;
                    // (прототип 26.10.2026) при сжатии — сумма окна столбца
                    double bgRaw = this.IsCompressedAt(i)
                        ? this.BoundaryValue(this.backgroundEnergySpectrum.DrawingSpectrum, i, this.backgroundEnergySpectrum, this.backgroundEnergyCalibration)
                        : this.backgroundEnergySpectrum.DrawingSpectrum[bgChannel];
                    if (this.verticalUnit == VerticalUnit.CountsPerSecond)
                    {
                        bgChannelValue = bgRaw / this.backgroundEnergySpectrum.EffectiveLiveTime;
                    }
                    else
                    {
                        bgChannelValue = bgRaw * this.energySpectrum.EffectiveLiveTime / this.backgroundEnergySpectrum.EffectiveLiveTime;
                    }

                    if (bgChannelValue > this.totalMaxValue)
                    {
                        this.totalMaxValue = bgChannelValue;
                    }
                    if (bgChannelValue < this.totalMinValue)
                    {
                        this.totalMinValue = bgChannelValue;
                    }
                }
            }

            foreach (ResultData resultData in this.resultDataList)
            {
                if (resultData != activeResultData && !CanCompareExposure(resultData)) continue;
                EnergySpectrum energySpectrum = resultData.EnergySpectrum;
                for (int j = 0; j < energySpectrum.NumberOfChannels - 1; j++)
                {
                    double channelValue = this.WindowValue(energySpectrum.DrawingSpectrum, j);
                    if (this.verticalUnit == VerticalUnit.CountsPerSecond && energySpectrum.EffectiveLiveTime != 0.0)
                    {
                        channelValue /= energySpectrum.EffectiveLiveTime;
                    }
                    if (channelValue > this.totalMaxValue)
                    {
                        this.totalMaxValue = channelValue;
                    }
                    if (channelValue < this.totalMinValue)
                    {
                        this.totalMinValue = channelValue;
                    }
                }
            }

            // Модель разложения может подниматься выше самого спектра (например
            // на плохо описанном пике): без неё в границах верх стека уходит за
            // край поля и его нельзя ни увидеть, ни отскроллить.
            this.ExtendBoundariesWithFsaModel(0, this.numberOfChannels - 1, ref this.totalMaxValue);

            if (this.verticalUnit == VerticalUnit.Counts)
            {
                if (this.totalMaxValue < 1.0)
                {
                    this.totalMaxValue = 1.0;
                }
            }
            else if (this.totalMaxValue == 0.0)
            {
                this.totalMaxValue = 0.0001;
            }

            if (this.totalMinValue == double.PositiveInfinity)
            {
                this.totalMinValue = 0.0;
            }

            // compute min/max for the visible channel range (or background when fitting requires it)
            this.maxValue = 0.0;
            this.minValue = double.PositiveInfinity;
            bool nonZeroSeen = false;

            // (`AMBER201` Р3, мелочь 6.6) В режиме FSA кадр рисует не сырой спектр,
            // а чистый (за вычетом фона) под стопкой модели — подгонка идёт по
            // нему; модель добирает `ExtendBoundariesWithFsaModel` ниже. Фон в
            // этом режиме не рисуется, поэтому и «по фону» здесь мерить нечего.
            double[] fsaDrawn = this.FsaDrawnMeasurement();
            double fsaScale = this.verticalUnit == VerticalUnit.CountsPerSecond && this.energySpectrum.EffectiveLiveTime != 0.0
                ? 1.0 / this.energySpectrum.EffectiveLiveTime
                : 1.0;

            for (int k = this.minChannel; k < this.maxChannel; k++)
            {
                double channelValue;

                bool useBackground = (this.fittingMode == VerticalFittingMode.BackgroundMinMax || this.energySpectrum.EffectiveLiveTime == 0.0)
                                     && this.backgroundEnergySpectrum != null && this.backgroundEnergySpectrum.EffectiveLiveTime != 0.0;

                if (fsaDrawn != null)
                {
                    channelValue = (k < fsaDrawn.Length ? this.WindowValue(fsaDrawn, k) : 0.0) * fsaScale;
                }
                else if (useBackground)
                {
                    double e2 = this.energyCalibration.ChannelToEnergy((double)k);
                    int bgChannel;
                    bgChannel = NearestChannel(PolynomialEnergyCalibration.ChannelOf(this.backgroundEnergyCalibration, e2, this.backgroundEnergySpectrum.NumberOfChannels));

                    if (bgChannel < 0 || bgChannel >= this.backgroundEnergySpectrum.NumberOfChannels)
                    {
                        continue;
                    }

                    double bgRaw = this.IsCompressedAt(k)
                        ? this.BoundaryValue(this.backgroundEnergySpectrum.DrawingSpectrum, k, this.backgroundEnergySpectrum, this.backgroundEnergyCalibration)
                        : this.backgroundEnergySpectrum.DrawingSpectrum[bgChannel];
                    if (this.verticalUnit == VerticalUnit.CountsPerSecond)
                    {
                        channelValue = bgRaw / this.backgroundEnergySpectrum.EffectiveLiveTime;
                    }
                    else
                    {
                        channelValue = bgRaw * this.energySpectrum.EffectiveLiveTime / this.backgroundEnergySpectrum.EffectiveLiveTime;
                    }
                }
                else
                {
                    channelValue = this.WindowValue(this.energySpectrum.DrawingSpectrum, k);
                    if (this.verticalUnit == VerticalUnit.CountsPerSecond && this.energySpectrum.EffectiveLiveTime != 0.0)
                    {
                        channelValue /= this.energySpectrum.EffectiveLiveTime;
                    }
                }

                if (!nonZeroSeen && channelValue != 0.0)
                {
                    nonZeroSeen = true;
                }

                if (channelValue > this.maxValue)
                {
                    this.maxValue = channelValue;
                }

                if (channelValue < this.minValue && (nonZeroSeen || channelValue != 0.0))
                {
                    this.minValue = channelValue;
                }
            }

            this.ExtendBoundariesWithFsaModel(this.minChannel, this.maxChannel, ref this.maxValue);

            if (this.minValue == double.PositiveInfinity)
            {
                this.minValue = 0.0;
            }

            if (this.verticalUnit == VerticalUnit.Counts)
            {
                if (this.maxValue < 1.0)
                {
                    this.maxValue = 1.0;
                }
            }
            else if (this.fittingMode == VerticalFittingMode.BackgroundMinMax && this.backgroundEnergySpectrum != null && this.backgroundEnergySpectrum.EffectiveLiveTime != 0.0)
            {
                if (this.maxValue < 1.0 / this.backgroundEnergySpectrum.EffectiveLiveTime)
                {
                    this.maxValue = 1.0 / this.backgroundEnergySpectrum.EffectiveLiveTime;
                }
            }
            else if (this.energySpectrum.EffectiveLiveTime != 0.0)
            {
                if (this.maxValue < 1.0 / this.energySpectrum.EffectiveLiveTime)
                {
                    this.maxValue = 1.0 / this.energySpectrum.EffectiveLiveTime;
                }
            }
            else if (this.maxValue < 0.0001)
            {
                this.maxValue = 0.0001;
            }

            double maxYscale = 1.05;
            if (this.verticalScaleType == VerticalScaleType.LogarithmicScale)
            {
                this.totalMaxValue *= Math.Pow(maxYscale, 10);
                this.totalMinValue = 0.0;
                this.maxValue *= Math.Pow(maxYscale, 10);
                this.minValue *= 0.7;
            }
            else if (this.verticalScaleType == VerticalScaleType.PowerScale)
            {
                this.totalMaxValue *= Math.Pow(maxYscale, this.PowNum);
                this.totalMinValue *= 0.98;
                this.maxValue *= Math.Pow(maxYscale, this.PowNum);
                this.minValue *= 0.98;
            }
            else
            {
                this.totalMaxValue *= maxYscale;
                this.totalMinValue *= 0.98;
                this.maxValue *= maxYscale;
                this.minValue *= 0.98;
            }

            // Normalize minimums for log/power scales
            if (this.verticalScaleType == VerticalScaleType.LogarithmicScale || this.verticalScaleType == VerticalScaleType.PowerScale)
            {
                if (this.totalMinValue == 0.0)
                {
                    if (this.verticalUnit == VerticalUnit.Counts)
                    {
                        this.totalMinValue = 0.7;
                    }
                    else if (this.fittingMode == VerticalFittingMode.BackgroundMinMax && this.backgroundEnergySpectrum != null && this.backgroundEnergySpectrum.EffectiveLiveTime != 0.0)
                    {
                        this.totalMinValue = 1.0 / this.backgroundEnergySpectrum.EffectiveLiveTime * 0.7;
                    }
                    else
                    {
                        if (this.energySpectrum.EffectiveLiveTime != 0.0)
                        {
                            this.totalMinValue = 1.0 / this.energySpectrum.EffectiveLiveTime * 0.7;
                            foreach (ResultData resultData2 in this.resultDataList)
                            {
                                if (resultData2 != activeResultData && !CanCompareExposure(resultData2)) continue;
                                double candidate = 1.0 / resultData2.EnergySpectrum.EffectiveLiveTime * 0.7;
                                if (candidate < this.totalMinValue)
                                {
                                    this.totalMinValue = candidate;
                                }
                            }
                        }
                        else
                        {
                            this.totalMinValue = 7E-05;
                        }
                    }
                }

                if (this.minValue == 0.0)
                {
                    if (this.verticalUnit == VerticalUnit.Counts)
                    {
                        this.minValue = 0.7;
                    }
                    else if (this.fittingMode == VerticalFittingMode.BackgroundMinMax && this.backgroundEnergySpectrum != null && this.backgroundEnergySpectrum.EffectiveLiveTime != 0.0)
                    {
                        this.minValue = 1.0 / this.backgroundEnergySpectrum.EffectiveLiveTime * 0.7;
                    }
                    else if (this.energySpectrum.EffectiveLiveTime != 0.0)
                    {
                        this.minValue = 1.0 / this.energySpectrum.EffectiveLiveTime * 0.7;
                    }
                    else
                    {
                        this.minValue = 7E-05;
                    }
                }

                // compute logs/pows used later
                this.maxValueLog = Log10(this.maxValue);
                this.minValueLog = Log10(this.minValue);
                this.totalMaxValueLog = Log10(this.totalMaxValue);
                this.totalMinValueLog = Log10(this.totalMinValue);

                this.maxValuePow = Pow(this.maxValue);
                this.minValuePow = Pow(this.minValue);
                this.totalMaxValuePow = Pow(this.totalMaxValue);
                this.totalMinValuePow = Pow(this.totalMinValue);

                if (this.verticalScaleType == VerticalScaleType.LogarithmicScale)
                {
                    this.valueRangeLog = this.totalMaxValueLog - this.totalMinValueLog;
                }
                else
                {
                    this.valueRangePow = this.totalMaxValuePow - this.totalMinValuePow;
                }
            }
            else
            {
                this.valueRange = this.totalMaxValue - this.totalMinValue;
                this.maxValueLog = Log10(this.maxValue);
                this.minValueLog = Log10(this.minValue);
                this.totalMaxValueLog = Log10(this.totalMaxValue);
                this.totalMinValueLog = Log10(this.totalMinValue);
                this.maxValuePow = Pow(this.maxValue);
                this.minValuePow = Pow(this.minValue);
                this.totalMaxValuePow = Pow(this.totalMaxValue);
                this.totalMinValuePow = Pow(this.totalMinValue);
            }

            this.scrollY = this.vScrollBar1.Value;

            if (this.fittingMode != VerticalFittingMode.None)
            {
                if (this.verticalScaleType == VerticalScaleType.LogarithmicScale)
                {
                    if (this.maxValueLog - this.minValueLog != 0.0)
                    {
                        this.verticalScale = this.valueRangeLog / (this.maxValueLog - this.minValueLog);
                        if (this.verticalScale < 1.0) this.verticalScale = 1.0;
                    }
                    else
                    {
                        this.verticalScale = 1.0;
                    }
                    this.scrollY = (int)((double)this.height * (this.totalMaxValueLog - this.maxValueLog) / this.valueRangeLog * this.verticalScale);
                }
                else if (this.verticalScaleType == VerticalScaleType.PowerScale)
                {
                    if (this.maxValuePow - this.minValuePow != 0.0)
                    {
                        this.verticalScale = this.valueRangePow / (this.maxValuePow - this.minValuePow);
                        if (this.verticalScale < 1.0) this.verticalScale = 1.0;
                    }
                    else
                    {
                        this.verticalScale = 1.0;
                    }
                    this.scrollY = (int)((double)this.height * (this.totalMaxValuePow - this.maxValuePow) / this.valueRangePow * this.verticalScale);
                }
                else
                {
                    if (this.maxValue - this.minValue != 0.0)
                    {
                        this.verticalScale = this.valueRange / (this.maxValue - this.minValue);
                        if (this.verticalScale < 1.0) this.verticalScale = 1.0;
                    }
                    else
                    {
                        this.verticalScale = 1.0;
                    }
                    this.scrollY = (int)((double)this.height * (this.totalMaxValue - this.maxValue) / this.valueRange * this.verticalScale);
                }
            }

            if (this.verticalScale < 1.0)
            {
                this.verticalScale = 1.0;
            }
        }

        private void SetupDrawingData()
        {
            // ensure drawing spectrum arrays
            if (this.backgroundEnergySpectrum != null && this.backgroundEnergySpectrum.Spectrum != null && (this.backgroundEnergySpectrum.DrawingSpectrum == null || this.backgroundNumberOfChannels != this.backgroundEnergySpectrum.DrawingSpectrum.Length))
            {
                this.backgroundEnergySpectrum.DrawingSpectrum = new double[this.backgroundNumberOfChannels];
            }

            foreach (ResultData resultData in this.resultDataList)
            {
                if (resultData.EnergySpectrum.DrawingSpectrum == null || resultData.EnergySpectrum.NumberOfChannels != resultData.EnergySpectrum.DrawingSpectrum.Length)
                {
                    resultData.EnergySpectrum.DrawingSpectrum = new double[resultData.EnergySpectrum.NumberOfChannels];
                }
            }

            if (this.backgroundMode == BackgroundMode.ShowContinuum && this.continuumEnergySpectrum != null && (this.continuumEnergySpectrum.DrawingSpectrum == null || this.continuumEnergySpectrum.NumberOfChannels != this.continuumEnergySpectrum.DrawingSpectrum.Length))
            {
                this.continuumEnergySpectrum.DrawingSpectrum = new double[this.continuumEnergySpectrum.NumberOfChannels];
            }

            // fill arrays with data
            if (this.IsBackgroundVisible())
            {
                EnergySpectrum source = this.backgroundMode == BackgroundMode.NormalizeByEfficiency
                    ? this.normByEffBgEnergySpectrum
                    : this.backgroundEnergySpectrum;
                Parallel.For(0, this.backgroundNumberOfChannels, l =>
                {
                    this.backgroundEnergySpectrum.DrawingSpectrum[l] = source != null ? (double)source.Spectrum[l] : 0.0;
                });
            }

            if (this.backgroundMode == BackgroundMode.ShowContinuum && this.continuumEnergySpectrum != null && this.continuumEnergySpectrum.Spectrum != null)
            {
                Parallel.For(0, this.continuumEnergySpectrum.NumberOfChannels, l =>
                {
                    this.continuumEnergySpectrum.DrawingSpectrum[l] = (double)this.continuumEnergySpectrum.Spectrum[l];
                });
            }

            foreach (ResultData resultData in this.resultDataList)
            {
                EnergySpectrum source;
                if (this.backgroundMode == BackgroundMode.Substract)
                {
                    if (resultData == activeResultData)
                    {
                        source = this.substractedEnergySpectrum;
                    }
                    else if (resultData.BackgroundEnergySpectrum?.EnergyCalibration != null
                             && resultData.EnergySpectrum.EnergyCalibration != null
                             && resultData.BackgroundEnergySpectrum.EffectiveLiveTime > 0)
                    {
                        SpectrumAriphmetics sa = new SpectrumAriphmetics(resultData.EnergySpectrum);
                        source = sa.Substract(resultData.BackgroundEnergySpectrum);
                        sa.Dispose();
                    }
                    else
                    {
                        source = resultData.EnergySpectrum;
                    }
                }
                else if (this.backgroundMode == BackgroundMode.NormalizeByEfficiency)
                {
                    if (resultData == activeResultData)
                    {
                        source = this.normByEffEnergySpectrum;
                    }
                    else if (SpectrumAriphmetics.NormalizeRefusal(resultData.Efficiency) == null)
                    {
                        source = NormalizeForView(resultData.EnergySpectrum, resultData.Efficiency);
                    }
                    else
                    {
                        // У спектра сравнения нет своей кривой: делить не на
                        // что, а рисовать его СЫРЫМ рядом с counts/ε значит
                        // молча класть на одну шкалу разные величины. Пустая
                        // кривая — «нет значения»: спектр уходит в ноль, пока
                        // кривую не выберут.
                        //
                        // (`AMBER34`, П79) Признак — ТОТ ЖЕ предикат, что у
                        // режима и у команды (`NormalizeRefusal`): кривая
                        // сцены поля и отвергнутая кривая ведут себя как
                        // отсутствующая — спектр в ноль, а не поделённый на
                        // см² с обнулёнными каналами. Слов здесь нет по
                        // устройству (это отрисовка спектра сравнения); их
                        // говорит активному спектру пункт меню.
                        source = null;
                    }
                }
                else
                {
                    source = resultData.EnergySpectrum;
                }

                Parallel.For(0, resultData.EnergySpectrum.NumberOfChannels, l =>
                {
                    resultData.EnergySpectrum.DrawingSpectrum[l] = source != null ? (double)source.Spectrum[l] : 0.0;
                });
            }
        }

        // Token: 0x060004B4 RID: 1204 RVA: 0x00017C20 File Offset: 0x00015E20
        void ShowStopwatch(Graphics g)
        {
            if (this.measureDrawingTime)
            {
                g.DrawString(this.stopwatch.ElapsedTicks.ToString(CultureInfo.InvariantCulture), this.Font, Brushes.Black, (float)(base.Width - 400), (float)this.stopwatchY);
                this.stopwatchY += 20;
                this.stopwatch.Reset();
                this.stopwatch.Start();
            }
        }

        // Token: 0x060004B5 RID: 1205 RVA: 0x00017C9C File Offset: 0x00015E9C
        void DrawChart(Graphics g)
        {
            if (this.measureDrawingTime)
            {
                this.stopwatchY = 10;
                this.stopwatch.Start();
            }
            this.scrollX = -this.hScrollBar1.Value;
            this.scrollY = this.vScrollBar1.Value;
            this.scrollBaseY = -((double)this.height * this.verticalScale - (double)this.height);
            // Карта «пиксель -> канал» действительна ровно на один кадр: ниже
            // уже применены свежие scrollX/scrollY, а масштаб и калибровка
            // могли смениться с прошлой отрисовки.
            this.InvalidatePixelChannelMap();
            // (`AMBER222`) Признак «стопка FSA нарисована» живёт ровно один кадр:
            // его ставит `ShowFsaOverlay`, читает конец линии пика.
            this.fsaFrameDrawn = false;
            ColorConfig colorConfig = this.globalConfigManager.GlobalConfig.ColorConfig;
            int num = this.CalcMaximumXValue() + this.scrollX + this.left;
            this.ShowSelectionPart1(g);
            this.ShowStopwatch(g);
            this.ShowVerticalAxis(g);
            this.ShowHorizontalAxis(g);
            g.SetClip(new Rectangle(this.left + 1, 0, num - this.left, this.height));
            this.ShowStopwatch(g);
            if (EnergySpectrumView.logoImage != null)
            {
                g.DrawImage(EnergySpectrumView.logoImage, base.Width - EnergySpectrumView.logoImage.Width - 40, 10, EnergySpectrumView.logoImage.Width, EnergySpectrumView.logoImage.Height);
            }
            if (this.activeResultData.Visible)
            {
                if (this.chartType == ChartType.BarChart)
                {
                    if (colorConfig.SpectrumDrawingOrder == 0)
                    {
                        // draw background/continuum first, then active spectrum
                        if (this.IsBackgroundVisible())
                        {
                            int alpha = (int)(colorConfig.BackgroundSpectrumColorTransparency * 255m / 100m);
                            using (Brush brush = new SolidBrush(Color.FromArgb(alpha, colorConfig.BackgroundSpectrumColor.Color)))
                            {
                                using (new Pen(Color.FromArgb(alpha, colorConfig.BackgroundSpectrumColor.Color)))
                                {
                                    this.DrawBarChart(g, brush, this.backgroundEnergySpectrum, this.backgroundEnergyCalibration, true);
                                }
                            }
                        }

                        if (this.backgroundMode == BackgroundMode.ShowContinuum && this.continuumEnergySpectrum != null)
                        {
                            int alpha = (int)(colorConfig.BackgroundSpectrumColorTransparency * 255m / 100m);
                            using (Brush brush = new SolidBrush(Color.FromArgb(alpha, colorConfig.BackgroundSpectrumColor.Color)))
                            {
                                using (new Pen(Color.FromArgb(alpha, colorConfig.BackgroundSpectrumColor.Color)))
                                {
                                    this.DrawBarChart(g, brush, this.continuumEnergySpectrum, this.continuumEnergySpectrum.EnergyCalibration, true);
                                }
                            }

                            for (int i = 0; i < this.peakEnergySpectrum.Count; i++)
                            {
                                this.DrawPeakOutline(g, this.peakEnergySpectrum[i]);
                            }
                        }

                        if (!this.ShowFsaOverlay(g) && this.energySpectrum.EffectiveLiveTime != 0.0)
                        {
                            int alpha2 = (int)(colorConfig.ActiveSpectrumColorTransparency * 255m / 100m);
                            Color color = this.backgroundMode == BackgroundMode.Substract
                                ? Color.FromArgb(alpha2, colorConfig.BgDiffColor.Color)
                                : Color.FromArgb(alpha2, colorConfig.ActiveSpectrumColor.Color);

                            using (Brush brush2 = new SolidBrush(color))
                            {
                                using (new Pen(Color.FromArgb(alpha2, colorConfig.ActiveSpectrumColor.Color)))
                                {
                                    this.DrawBarChart(g, brush2, this.energySpectrum, this.energyCalibration, false);
                                }
                            }
                        }
                    }
                    else
                    {
                        // draw active spectrum first, then background/continuum
                        if (!this.ShowFsaOverlay(g) && this.energySpectrum.EffectiveLiveTime != 0.0)
                        {
                            int alpha3 = (int)(colorConfig.ActiveSpectrumColorTransparency * 255m / 100m);
                            Color color = this.backgroundMode == BackgroundMode.Substract
                                ? Color.FromArgb(alpha3, colorConfig.BgDiffColor.Color)
                                : Color.FromArgb(alpha3, colorConfig.ActiveSpectrumColor.Color);

                            using (Brush brush3 = new SolidBrush(color))
                            {
                                using (new Pen(Color.FromArgb(alpha3, colorConfig.ActiveSpectrumColor.Color)))
                                {
                                    this.DrawBarChart(g, brush3, this.energySpectrum, this.energyCalibration, false);
                                }
                            }
                        }

                        if (this.IsBackgroundVisible())
                        {
                            int alpha4 = (int)(colorConfig.BackgroundSpectrumColorTransparency * 255m / 100m);
                            using (Brush brush4 = new SolidBrush(Color.FromArgb(alpha4, colorConfig.BackgroundSpectrumColor.Color)))
                            {
                                using (new Pen(Color.FromArgb(alpha4, colorConfig.BackgroundSpectrumColor.Color)))
                                {
                                    this.DrawBarChart(g, brush4, this.backgroundEnergySpectrum, this.backgroundEnergyCalibration, true);
                                }
                            }
                        }

                        if (this.backgroundMode == BackgroundMode.ShowContinuum && this.continuumEnergySpectrum != null)
                        {
                            int alpha4 = (int)(colorConfig.BackgroundSpectrumColorTransparency * 255m / 100m);
                            using (Brush brush4 = new SolidBrush(Color.FromArgb(alpha4, colorConfig.BackgroundSpectrumColor.Color)))
                            {
                                using (new Pen(Color.FromArgb(alpha4, colorConfig.BackgroundSpectrumColor.Color)))
                                {
                                    this.DrawBarChart(g, brush4, this.continuumEnergySpectrum, this.continuumEnergySpectrum.EnergyCalibration, true);
                                }
                            }
                            for (int i = 0; i < this.peakEnergySpectrum.Count; i++)
                            {
                                this.DrawPeakOutline(g, this.peakEnergySpectrum[i]);
                            }
                        }
                    }

                    this.ShowSelectionPart2(g);
                }
                else
                {
                    this.ShowSelectionPart2(g);
                    if (this.drawingMode == DrawingMode.HighDefinition)
                    {
                        g.SmoothingMode = SmoothingMode.AntiAlias;
                        g.PixelOffsetMode = PixelOffsetMode.Half;
                    }
                    if (this.IsBackgroundVisible())
                    {
                        using (Pen pen5 = new Pen(colorConfig.BackgroundSpectrumColor.Color))
                        {
                            this.DrawLineChart(g, pen5, this.backgroundEnergySpectrum, this.backgroundEnergyCalibration, true);
                        }
                    }
                    if (this.backgroundMode == BackgroundMode.ShowContinuum && this.continuumEnergySpectrum != null)
                    {
                        using (Pen pen5 = new Pen(colorConfig.BackgroundSpectrumColor.Color))
                        {
                            pen5.Width = 2;
                            this.DrawLineChart(g, pen5, this.continuumEnergySpectrum, this.continuumEnergySpectrum.EnergyCalibration, true);
                        }
                        for (int i = 0; i < this.peakEnergySpectrum.Count; i++)
                        {
                            this.DrawPeakOutline(g, this.peakEnergySpectrum[i]);
                        }
                    }
                    if (!this.ShowFsaOverlay(g) && this.energySpectrum.EffectiveLiveTime != 0.0)
                    {
                        Color color = this.backgroundMode == BackgroundMode.Substract
                            ? colorConfig.BgDiffColor.Color
                            : colorConfig.ActiveSpectrumColor.Color;

                        using (Pen pen6 = new Pen(color))
                        {
                            this.DrawLineChart(g, pen6, this.energySpectrum, this.energyCalibration, false);
                        }
                    }
                    if (this.drawingMode == DrawingMode.HighDefinition)
                    {
                        g.SmoothingMode = SmoothingMode.Default;
                        g.PixelOffsetMode = PixelOffsetMode.Default;
                    }
                }
                this.ShowNuclideSetIntensities(g);
            }
            this.ShowStopwatch(g);
            if (this.drawingMode == DrawingMode.HighDefinition)
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.PixelOffsetMode = PixelOffsetMode.Half;
            }
            for (int i = 0; i < this.resultDataList.Count; i++)
            {
                ResultData resultData = this.resultDataList[i];
                if (resultData != this.activeResultData && resultData.Visible && CanCompareExposure(resultData))
                {
                    using (Pen pen7 = new Pen(colorConfig.GetSpectrumColor(i)))
                    {
                        EnergySpectrum energySpectrum = resultData.EnergySpectrum;
                        this.DrawLineChart(g, pen7, energySpectrum, energySpectrum.EnergyCalibration, false);
                    }
                }
            }
            if (this.drawingMode == DrawingMode.HighDefinition)
            {
                g.SmoothingMode = SmoothingMode.Default;
                g.PixelOffsetMode = PixelOffsetMode.Default;
            }
            this.ShowStopwatch(g);
            // (`A255`) Полоса выделенного пика ложится ПОД линии и флажки пиков —
            // полупрозрачная краска поверх флажка подкрасила бы его подпись, —
            // а метка над вершиной встаёт ПОВЕРХ них, последней из наложений.
            if (this.peakMode == PeakMode.Visible && this.activeResultData.Visible)
            {
                this.ShowHighlightedPeakBands(g);
            }
            // (`AMBER280`) Здесь рисовались оранжевые метки пиков стабилизатора
            // (`ShowCalibrationPeaks` по `ResultData.CalibrationPeaks`) — сняты вместе
            // с автокалибратором (Amber: «Автокалибратор - полностью удалить из бекмони.»).
            if (this.peakMode == PeakMode.Visible && this.activeResultData.Visible)
            {
                this.ShowDetectedPeaks(g, this.energySpectrum, this.energyCalibration);
                this.ShowHighlightedPeakMarkers(g, this.energySpectrum);
            }
            this.DrawFWHM(g);
            g.ResetClip();
            this.validCursor = (this.cursorX != -1 && this.cursorX >= this.left && this.cursorX <= this.width + this.left);
            this.ShowCursorValues(g);
            this.ShowStopwatch(g);
            if (this.measureDrawingTime)
            {
                this.stopwatch.Stop();
            }
        }

        public double getNumberOfChannels()
        {
            return (double)this.numberOfChannels;
        }

        /// <summary>
        /// Предел координаты для целочисленных <c>Graphics.DrawLine</c> и
        /// родни — запасной ремень `AMBER23` (задача Amber 12.09.2026). GDI+
        /// отвечает <c>OverflowException</c> («Overflow error»), когда
        /// координата по модулю выходит за ≈2³⁰ (замер 12.09.2026 на
        /// <c>Bitmap 800×600</c>: y проходит до 1 073 742 207, отказ с
        /// 1 073 742 208; отрицательная — отказ с −1 073 741 761). Здесь
        /// половина того предела: сложение с <c>scrollX + left</c> после
        /// клипа остаётся в норме, а на экране в 2²⁹ пикселей разницы нет.
        /// Проверяется пробой <c>FwhmOverflowProbe</c> (§1): отрезок между
        /// углами ±предел обязан рисоваться без исключения.
        /// </summary>
        const int GdiCoordinateLimit = 1 << 29;

        /// <summary>
        /// Координата для GDI+: <paramref name="value"/> до приведения к
        /// <c>int</c> зажимается в ±<see cref="GdiCoordinateLimit"/>. Внутри
        /// предела это ровно <c>(int)value</c> — усечение к нулю, как было,
        /// поэтому обычный кадр не меняется ни на пиксель. За пределом
        /// прежнее <c>(int)</c> давало <c>int.MinValue</c> для ЛЮБОГО знака
        /// (и для NaN), а <c>height - int.MinValue</c> ещё и переполнялось —
        /// координата уходила не туда и не в предел. NaN отправляется на
        /// положительный предел: рисовать по нему нечего, пусть будет за
        /// краем.
        /// </summary>
        static int GdiCoordinate(double value)
        {
            if (value > GdiCoordinateLimit)
            {
                return GdiCoordinateLimit;
            }
            if (value < -GdiCoordinateLimit)
            {
                return -GdiCoordinateLimit;
            }
            if (double.IsNaN(value))
            {
                return GdiCoordinateLimit;
            }
            return (int)value;
        }

        // Token: 0x060004B6 RID: 1206 RVA: 0x00018404 File Offset: 0x00016604
        void DrawFWHM(Graphics g)
        {
            this.EnsureSelectionAnalytics();
            if (this.selectionAnalytics == null || !this.selectionAnalytics.HasSelection)
            {
                return;
            }
            EnergyResolutionResult energyResolutionResult = this.selectionAnalytics.FwhmResult;
            if (energyResolutionResult == null)
            {
                return;
            }
            int num3 = -1;
            int y = -1;
            int num8;
            // ⛔ (`AMBER23`, решение Amber 12.09.2026 «Только падение») ЛОМАНАЯ
            // ПОДЛОЖКИ — ТОЛЬКО ПО КАНАЛАМ ВИДИМОГО ОКНА, тем же признаком, что
            // спектр (`DrawLineChart`) и контуры пиков (`DrawPeakLineChart`).
            // Прежде проецировались ВСЕ каналы выделения — единственная
            // отрисовка вида, которая так делала, — а в линейной шкале при
            // подгонке по видимому окну на пустом окне `verticalScale` ≈ M
            // (максимум спектра, отсчётов/канал), и y уходил на ~height·M px:
            // с ≈2³⁰ GDI+ отвечает `OverflowException` из `DrawLine`, и падал
            // КАЖДЫЙ `OnPaint`. Замер полосы П25 (`FwhmOverflowProbe`, холст
            // 800×600, высота поля 564): падение с M = 2·10⁶ при вертикальной
            // прокрутке в начале и с M = 4·10⁶ при прокрутке от подгонки.
            // Подгонку и потолок `verticalScale` по решению Amber НЕ трогать.
            int visibleFrom = (int)energyResolutionResult.StartChannel;
            int visibleTo = (int)energyResolutionResult.EndChannel;
            if (this.TryGetVisibleChannelRange(this.energySpectrum, this.energyCalibration, false,
                                               out int visibleStartChannel, out int visibleEndChannel))
            {
                visibleFrom = Math.Max(visibleFrom, visibleStartChannel);
                visibleTo = Math.Min(visibleTo, visibleEndChannel);
            }
            for (int i = visibleFrom; i <= visibleTo; i++)
            {
                double num4 = energyResolutionResult.StartValue + (energyResolutionResult.EndValue - energyResolutionResult.StartValue) * ((double)i - energyResolutionResult.StartChannel) / (energyResolutionResult.EndChannel - energyResolutionResult.StartChannel);
                num4 *= this.CompressionScaleAt(i);
                if (this.verticalUnit == VerticalUnit.CountsPerSecond && this.energySpectrum.EffectiveLiveTime != 0.0)
                {
                    num4 /= this.energySpectrum.EffectiveLiveTime;
                }
                int num5;
                if (this.verticalScaleType == VerticalScaleType.LinearScale)
                {
                    num5 = this.height - GdiCoordinate((num4 - this.totalMinValue) / this.valueRange * (double)this.height * this.verticalScale + this.scrollBaseY + (double)this.scrollY);
                }
                else if (num4 > 0.0 && this.verticalScaleType == VerticalScaleType.LogarithmicScale)
                {
                    double num6 = Log10(num4);
                    num5 = this.height - GdiCoordinate((num6 - this.totalMinValueLog) / this.valueRangeLog * (double)this.height * this.verticalScale + this.scrollBaseY + (double)this.scrollY);
                }
                else if (num4 > 0.0 && this.verticalScaleType == VerticalScaleType.PowerScale)
                {
                    double num6 = Pow(num4);
                    num5 = this.height - GdiCoordinate((num6 - this.totalMinValuePow) / this.valueRangePow * (double)this.height * this.verticalScale + this.scrollBaseY + (double)this.scrollY);
                }
                else
                {
                    num5 = this.height;
                }
                if (this.horizontalUnit == HorizontalUnit.Energy)
                {
                    double num7 = this.energyCalibration.ChannelToEnergy((double)i);
                    num8 = GdiCoordinate((num7 - this.energyViewOffset) * this.pixelPerEnergy * this.horizontalScale) + this.scrollX + this.left;
                }
                else
                {
                    num8 = GdiCoordinate((double)i * this.horizontalScale) + this.scrollX + this.left;
                }
                if (num3 > 0)
                {
                    g.DrawLine(Pens.Yellow, num3, y, num8, num5);
                }
                num3 = num8;
                y = num5;
            }
            if (this.horizontalUnit == HorizontalUnit.Energy)
            {
                double num9 = this.energyCalibration.ChannelToEnergy(energyResolutionResult.MaxChannel);
                num8 = GdiCoordinate((num9 - this.energyViewOffset) * this.pixelPerEnergy * this.horizontalScale) + this.scrollX + this.left;
            }
            else
            {
                num8 = GdiCoordinate(energyResolutionResult.MaxChannel * this.horizontalScale) + this.scrollX + this.left;
            }
            // (`AMBER266`, 26.10.2026) Значения полуширины — НА КАНАЛ, а столбец при
            // сжатой оси — сумма «каналов на столбец»: без множителя жёлтые линии
            // ложились в разы ниже нарисованного пика (снимок Amber, 0.216 пкс/кан).
            double fwhmScale = this.CompressionScaleAt(energyResolutionResult.MaxChannel);
            double num10 = energyResolutionResult.MaxValue * fwhmScale;
            double num11 = energyResolutionResult.MaxBaseValue * fwhmScale;
            if (this.verticalUnit == VerticalUnit.CountsPerSecond && this.energySpectrum.EffectiveLiveTime != 0.0)
            {
                num10 /= this.energySpectrum.EffectiveLiveTime;
                num11 /= this.energySpectrum.EffectiveLiveTime;
            }
            if (num10 < this.totalMinValue || num11 < this.totalMinValue) return;
            int y2;
            int y3;
            if (this.verticalScaleType == VerticalScaleType.LinearScale)
            {
                y2 = this.height - GdiCoordinate((num10 - this.totalMinValue) / this.valueRange * (double)this.height * this.verticalScale + this.scrollBaseY + (double)this.scrollY);
                y3 = this.height - GdiCoordinate((num11 - this.totalMinValue) / this.valueRange * (double)this.height * this.verticalScale + this.scrollBaseY + (double)this.scrollY);
            } else if (this.verticalScaleType == VerticalScaleType.PowerScale)
            {
                if (num10 > 0.0)
                {
                    y2 = this.height - GdiCoordinate((Pow(num10) - this.totalMinValuePow) / this.valueRangePow * (double)this.height * this.verticalScale + this.scrollBaseY + (double)this.scrollY);
                }
                else
                {
                    y2 = this.height;
                }
                if (num11 > 0.0)
                {
                    y3 = this.height - GdiCoordinate((Pow(num11) - this.totalMinValuePow) / this.valueRangePow * (double)this.height * this.verticalScale + this.scrollBaseY + (double)this.scrollY);
                }
                else
                {
                    y3 = this.height;
                }
            }
            else
            {
                if (num10 > 0.0)
                {
                    y2 = this.height - GdiCoordinate((Log10(num10) - this.totalMinValueLog) / this.valueRangeLog * (double)this.height * this.verticalScale + this.scrollBaseY + (double)this.scrollY);
                }
                else
                {
                    y2 = this.height;
                }
                if (num11 > 0.0)
                {
                    y3 = this.height - GdiCoordinate((Log10(num11) - this.totalMinValueLog) / this.valueRangeLog * (double)this.height * this.verticalScale + this.scrollBaseY + (double)this.scrollY);
                }
                else
                {
                    y3 = this.height;
                }
            }
            if (num8 > this.VisibleRightPixel || y2 > this.height || y3 > this.height || num8 < this.left || y2 < 0 || y3 < 0)
            {
                return;
            }
            g.DrawLine(Pens.Yellow, num8, y2, num8, y3);


            if (energyResolutionResult.LeftChannel < energyResolutionResult.MaxChannel && energyResolutionResult.RightChannel > energyResolutionResult.MaxChannel)
            {
                int x;
                int x2;
                if (this.horizontalUnit == HorizontalUnit.Energy)
                {
                    double num12 = this.energyCalibration.ChannelToEnergy(energyResolutionResult.LeftChannel);
                    double num13 = this.energyCalibration.ChannelToEnergy(energyResolutionResult.RightChannel);
                    x = GdiCoordinate((num12 - this.energyViewOffset) * this.pixelPerEnergy * this.horizontalScale) + this.scrollX + this.left;
                    x2 = GdiCoordinate((num13 - this.energyViewOffset) * this.pixelPerEnergy * this.horizontalScale) + this.scrollX + this.left;
                }
                else
                {
                    x = GdiCoordinate(energyResolutionResult.LeftChannel * this.horizontalScale) + this.scrollX + this.left;
                    x2 = GdiCoordinate(energyResolutionResult.RightChannel * this.horizontalScale) + this.scrollX + this.left;
                }
                // (`AMBER181`, 05.10.2026) Полувысота меряется над НАКЛОННОЙ базой
                // (`EnergyResolutionCalculator`), поэтому и линия полувысоты идёт
                // ПАРАЛЛЕЛЬНО базе: на краях — база в точке пересечения плюс половина
                // высоты. При ровной базе оба конца на прежнем уровне `HalfValue`.
                double baseSlope = (energyResolutionResult.EndChannel != energyResolutionResult.StartChannel)
                    ? (energyResolutionResult.EndValue - energyResolutionResult.StartValue) / (energyResolutionResult.EndChannel - energyResolutionResult.StartChannel)
                    : 0.0;
                double halfLeft = (energyResolutionResult.HalfValue + baseSlope * (energyResolutionResult.LeftChannel - energyResolutionResult.MaxChannel)) * fwhmScale;
                double halfRight = (energyResolutionResult.HalfValue + baseSlope * (energyResolutionResult.RightChannel - energyResolutionResult.MaxChannel)) * fwhmScale;
                if (this.verticalUnit == VerticalUnit.CountsPerSecond && this.energySpectrum.EffectiveLiveTime != 0.0)
                {
                    halfLeft /= this.energySpectrum.EffectiveLiveTime;
                    halfRight /= this.energySpectrum.EffectiveLiveTime;
                }
                int HalfLevelY(double num14)
                {
                    if (this.verticalScaleType == VerticalScaleType.LinearScale)
                    {
                        return this.height - GdiCoordinate((num14 - this.totalMinValue) / this.valueRange * (double)this.height * this.verticalScale + this.scrollBaseY + (double)this.scrollY);
                    }
                    else if (num14 > 0.0 && this.verticalScaleType == VerticalScaleType.LogarithmicScale)
                    {
                        return this.height - GdiCoordinate((Log10(num14) - this.totalMinValueLog) / this.valueRangeLog * (double)this.height * this.verticalScale + this.scrollBaseY + (double)this.scrollY);
                    }
                    else if (num14 > 0.0 && this.verticalScaleType == VerticalScaleType.PowerScale)
                    {
                        return this.height - GdiCoordinate((Pow(num14) - this.totalMinValuePow) / this.valueRangePow * (double)this.height * this.verticalScale + this.scrollBaseY + (double)this.scrollY);
                    }
                    return this.height;
                }
                int num5 = HalfLevelY(halfLeft);
                int num5r = HalfLevelY(halfRight);
                if (num5 > 0 && num5 < this.height && num5r > 0 && num5r < this.height)
                {
                    // История места: было `MessageBox.Show("Found")` в `catch`
                    // на каждый канал каждой отрисовки (`A3`, снято), затем
                    // пустой `catch` «на испорченную калибровку» — `x` и `x2`
                    // не были проверены ничем. С `AMBER23` каждая координата
                    // этого метода проходит `GdiCoordinate` и в предел GDI+
                    // попадает ПО ПОСТРОЕНИЮ; ловить здесь стало нечего, а
                    // ловля вокруг `DrawLine` и была бы лечением симптома.
                    g.DrawLine(Pens.Yellow, x, num5, x2, num5r);
                }
            }
        }

        // Token: 0x060004B7 RID: 1207 RVA: 0x00018A9C File Offset: 0x00016C9C
        void DrawBarChart(Graphics g, Brush brush, EnergySpectrum spectrum, EnergyCalibration calibration, bool isBackground)
        {
            int num = this.CalcMaximumXValue() + this.scrollX + this.left;
            int i = Math.Max(this.VisibleLeftPixel, this.left);
            int maxPixel = Math.Min(this.VisibleRightPixel, num - 1);
            if (i > maxPixel)
            {
                return;
            }

            // Столбики копятся в «лестничный» полигон и заливаются одним
            // FillPath: поколоночный FillRectangle давал по вызову GDI+ на
            // КАЖДЫЙ пиксель ширины, на каждый спектр, каждый кадр.
            this.barChartRun.Clear();
            this.spectrumFillPath.Reset();
            GraphicsPath path = this.spectrumFillPath;
            int runStartX = 0;
            int previousBarX = Int32.MinValue;
            while (i <= maxPixel)
            {
                int num3;
                if (this.horizontalUnit == HorizontalUnit.Energy)
                {
                    double num2 = (double)(i - this.scrollX - this.left) / this.horizontalScale;
                    num3 = NearestChannel(PolynomialEnergyCalibration.ChannelOf(calibration, num2 / this.pixelPerEnergy + this.energyViewOffset, spectrum.NumberOfChannels));
                }
                else
                {
                    num3 = NearestChannel((double)(i - this.scrollX - this.left) / this.horizontalScale);
                    if (this.backgroundEnergyCalibration != null && isBackground && !this.baseEnergyCalibration.Equals(this.backgroundEnergyCalibration))
                    {
                        num3 = NearestChannel(PolynomialEnergyCalibration.ChannelOf(this.backgroundEnergyCalibration, this.baseEnergyCalibration.ChannelToEnergy((double)num3), this.backgroundEnergySpectrum.NumberOfChannels));
                    }
                }

                if (num3 >= 0 && num3 < spectrum.DrawingSpectrum.Length)
                {
                    double num4 = spectrum.DrawingSpectrum[num3];
                    // (прототип 26.10.2026) столбец накрывает больше канала — сумма с долями
                    double spanFrom, spanTo;
                    this.PixelSpan(i, spectrum, calibration, isBackground, out spanFrom, out spanTo);
                    if (IsCompressedSpan(spanFrom, spanTo))
                    {
                        num4 = OverlapSum(spectrum.DrawingSpectrum, spanFrom, spanTo);
                    }
                    if (this.backgroundEnergySpectrum != null && isBackground)
                    {
                        if (this.verticalUnit == VerticalUnit.Counts)
                        {
                            num4 = num4 * this.energySpectrum.EffectiveLiveTime / spectrum.EffectiveLiveTime;
                        }
                        else if (this.backgroundEnergySpectrum.EffectiveLiveTime != 0.0)
                        {
                            num4 /= spectrum.EffectiveLiveTime;
                        }
                    }
                    else if (this.verticalUnit == VerticalUnit.CountsPerSecond && spectrum.EffectiveLiveTime != 0.0)
                    {
                        num4 /= spectrum.EffectiveLiveTime;
                    }
                    if (num4 > 0.0)
                    {
                        int num5;
                        if (this.verticalScaleType == VerticalScaleType.LinearScale)
                        {
                            num5 = this.height - (int)((num4 - this.totalMinValue) / this.valueRange * (double)this.height * this.verticalScale + this.scrollBaseY + (double)this.scrollY);
                        }
                        else if (this.verticalScaleType == VerticalScaleType.PowerScale)
                        {
                            double num6 = Pow(num4);
                            num5 = this.height - (int)((num6 - this.totalMinValuePow) / this.valueRangePow * (double)this.height * this.verticalScale + this.scrollBaseY + (double)this.scrollY);
                        }
                        else
                        {
                            double num6 = Log10(num4);
                            num5 = this.height - (int)((num6 - this.totalMinValueLog) / this.valueRangeLog * (double)this.height * this.verticalScale + this.scrollBaseY + (double)this.scrollY);
                        }
                        // Столбик существует, только если он непустой по высоте:
                        // FillRectangle с нулевой/отрицательной высотой не рисовал
                        // ничего, и полигон тоже не должен его захватывать.
                        if (i > this.left && num5 < this.height)
                        {
                            if (this.barChartRun.Count == 0)
                            {
                                runStartX = i;
                            }
                            else if (i != previousBarX + 1)
                            {
                                // Разрыв: пустые колонки рвут заливку на отдельные
                                // фигуры, соединять их полигоном нельзя.
                                this.FlushBarRun(path, runStartX);
                                runStartX = i;
                            }

                            this.barChartRun.Add(new Point(i, num5));
                            this.barChartRun.Add(new Point(i + 1, num5));
                            previousBarX = i;
                        }
                    }
                }

                i++;
            }

            this.FlushBarRun(path, runStartX);
            if (path.PointCount > 0)
            {
                g.FillPath(brush, path);
            }
        }

        // Закрывает накопленную «лестницу» столбиков в полигон: верх идёт по
        // значениям, низ — общей линией по height. Пиксели те же, что у
        // поколоночного FillRectangle (проверено попиксельно), но вместо
        // тысяч вызовов GDI+ получается один FillPath.
        void FlushBarRun(GraphicsPath path, int runStartX)
        {
            if (this.barChartRun.Count == 0)
            {
                return;
            }

            int lastX = this.barChartRun[this.barChartRun.Count - 1].X;
            this.barChartRun.Add(new Point(lastX, this.height));
            this.barChartRun.Add(new Point(runStartX, this.height));
            path.AddPolygon(this.barChartRun.ToArray());
            this.barChartRun.Clear();
        }

        // Переиспользуемые буферы точек и общий путь заливки для DrawBarChart
        // (лестница столбиков) и DrawPeakBarChart (лента между континуумом и
        // пиком). Оба метода начинают с Reset и одновременно не выполняются.
        // Путь освобождается в Dispose.
        readonly List<Point> barChartRun = new List<Point>();
        readonly List<Point> peakBandTop = new List<Point>();
        readonly List<Point> peakBandBottom = new List<Point>();
        readonly GraphicsPath spectrumFillPath = new GraphicsPath();

        int GetSpectrumValueY(double value)
        {
            if (this.verticalScaleType == VerticalScaleType.LinearScale)
            {
                if (value <= 0.0)
                {
                    return this.height;
                }
                return this.height - GdiCoordinate((value - this.totalMinValue) / this.valueRange * (double)this.height * this.verticalScale + this.scrollBaseY + (double)this.scrollY);
            }
            if (this.verticalScaleType == VerticalScaleType.PowerScale)
            {
                if (value <= 0.0)
                {
                    return this.height + 100;
                }
                double valuePow = Pow(value);
                return this.height - GdiCoordinate((valuePow - this.totalMinValuePow) / this.valueRangePow * (double)this.height * this.verticalScale + this.scrollBaseY + (double)this.scrollY);
            }
            if (value <= 0.0)
            {
                return this.height + 100;
            }
            double valueLog = Log10(value);
            return this.height - GdiCoordinate((valueLog - this.totalMinValueLog) / this.valueRangeLog * (double)this.height * this.verticalScale + this.scrollBaseY + (double)this.scrollY);
        }

        int[] pixelChannelMap;
        double[] pixelSpanFrom;
        double[] pixelSpanTo;
        int pixelChannelMapFirstPixel;
        int pixelChannelMapLength;
        EnergySpectrum pixelChannelMapSpectrum;

        // Карта «пиксель -> канал» на текущую отрисовку. Инвалидируется в начале
        // DrawChart, поэтому переживает только один кадр и не может разойтись с
        // масштабом, прокруткой или калибровкой.
        int[] EnsurePixelChannelMap(EnergySpectrum spectrum, EnergyCalibration calibration, int firstPixel, int lastPixel)
        {
            int length = lastPixel - firstPixel + 1;
            if (this.pixelChannelMap != null &&
                this.pixelChannelMapSpectrum == spectrum &&
                this.pixelChannelMapFirstPixel == firstPixel &&
                this.pixelChannelMapLength == length)
            {
                return this.pixelChannelMap;
            }

            if (this.pixelChannelMap == null || this.pixelChannelMap.Length < length)
            {
                this.pixelChannelMap = new int[length];
                this.pixelSpanFrom = new double[length];
                this.pixelSpanTo = new double[length];
            }

            for (int filled = 0; filled < length; filled++)
            {
                this.pixelChannelMap[filled] = this.ChannelAtPixel(spectrum, calibration, firstPixel + filled);
                // (прототип 26.10.2026) края столбца в дробных каналах — для суммы при сжатии
                this.PixelSpan(firstPixel + filled, spectrum, calibration, false,
                               out this.pixelSpanFrom[filled], out this.pixelSpanTo[filled]);
            }

            this.pixelChannelMapSpectrum = spectrum;
            this.pixelChannelMapFirstPixel = firstPixel;
            this.pixelChannelMapLength = length;
            return this.pixelChannelMap;
        }

        /// <summary>
        /// Канал, который рисуется в экранном столбце <paramref name="pixel"/>, —
        /// единственное правило карты <see cref="EnsurePixelChannelMap"/>. Вынесено
        /// (`AMBER222`), чтобы конец линии пика в режиме FSA брался с ТОГО ЖЕ
        /// канала, что и кромка, которой он касается (<see cref="TryFsaPeakTopY"/>).
        /// </summary>
        int ChannelAtPixel(EnergySpectrum spectrum, EnergyCalibration calibration, int pixel)
        {
            if (this.horizontalUnit == HorizontalUnit.Energy)
            {
                double offset = (double)(pixel - this.scrollX - this.left) / this.horizontalScale;
                return NearestChannel(PolynomialEnergyCalibration.ChannelOf(calibration, offset / this.pixelPerEnergy + this.energyViewOffset, spectrum.NumberOfChannels));
            }

            return NearestChannel((double)(pixel - this.scrollX - this.left) / this.horizontalScale);
        }

        void InvalidatePixelChannelMap()
        {
            this.pixelChannelMapSpectrum = null;
            this.pixelChannelMapLength = 0;
        }

        void DrawPeakBarChart(Graphics g, Brush brush, EnergySpectrum spectrum, EnergyCalibration calibration, double[] peakSpectrum, int min_ch, int max_ch)
        {
            int num = this.CalcMaximumXValue() + this.scrollX + this.left;
            int firstPixel = Math.Max(this.VisibleLeftPixel, this.left);
            int maxPixel = Math.Min(this.VisibleRightPixel, num - 1);
            if (firstPixel > maxPixel)
            {
                return;
            }

            // Соответствие «пиксель -> канал» одинаково для ВСЕХ пиков кадра, а
            // считалось оно заново на каждый пик: N_пиков x ширина_графика
            // вызовов EnergyToChannel с обращением в его ConcurrentDictionary.
            // Теперь строится один раз за отрисовку.
            int[] pixelChannels = this.EnsurePixelChannelMap(spectrum, calibration, firstPixel, maxPixel);

            // Заливка пика — лента между кривой континуума и кривой пика, и
            // рисовалась она столбиком на пиксель. Верх ленты идёт по одной
            // кривой, низ по другой, поэтому непрерывный участок замыкается в
            // полигон и всё уходит одним FillPath (как в DrawBarChart).
            this.spectrumFillPath.Reset();
            this.peakBandTop.Clear();
            this.peakBandBottom.Clear();
            int previousBandX = Int32.MinValue;
            int i = firstPixel;
            while (i <= maxPixel)
            {
                int num3 = pixelChannels[i - firstPixel];
                // (прототип 26.10.2026) при сжатии — сумма: подложка по всему
                // столбцу, пик — только по его каналам [min_ch, max_ch)
                bool compressedColumn = this.IsMappedColumnCompressed(i - firstPixel);
                double spanFrom = this.pixelSpanFrom[i - firstPixel];
                double spanTo = this.pixelSpanTo[i - firstPixel];
                bool inPeak = compressedColumn
                    ? spanTo > min_ch - 0.5 && spanFrom < max_ch - 0.5 && num3 >= 0 && num3 < spectrum.DrawingSpectrum.Length
                    : num3 >= min_ch && num3 < max_ch;
                if (inPeak)
                {
                    double peakv;
                    double num4;
                    if (compressedColumn)
                    {
                        num4 = OverlapSum(spectrum.DrawingSpectrum, spanFrom, spanTo);
                        peakv = num4 + OverlapSum(peakSpectrum, Math.Max(spanFrom, min_ch - 0.5), Math.Min(spanTo, max_ch - 0.5));
                    }
                    else
                    {
                        peakv = spectrum.DrawingSpectrum[num3] + peakSpectrum[num3];
                        num4 = spectrum.DrawingSpectrum[num3];
                    }
                    if (this.verticalUnit == VerticalUnit.CountsPerSecond && spectrum.EffectiveLiveTime != 0.0)
                    {
                        num4 /= spectrum.EffectiveLiveTime;
                        peakv /= spectrum.EffectiveLiveTime;
                    }
                    if (peakv > 0.0)
                    {
                        int num5 = GetSpectrumValueY(num4);
                        int peak = GetSpectrumValueY(peakv);
                        if (i > this.left)
                        {
                            int top = Math.Min(peak, num5);
                            int bottom = Math.Max(peak, num5);
                            if (bottom > top)
                            {
                                // Пропуск колонки рвёт ленту: соседние участки
                                // нельзя замыкать в один полигон.
                                if (this.peakBandTop.Count > 0 && i != previousBandX + 1)
                                {
                                    this.FlushPeakBand();
                                }

                                this.peakBandTop.Add(new Point(i, top));
                                this.peakBandTop.Add(new Point(i + 1, top));
                                this.peakBandBottom.Add(new Point(i, bottom));
                                this.peakBandBottom.Add(new Point(i + 1, bottom));
                                previousBandX = i;
                            }
                        }
                    }
                }

                i++;
            }

            this.FlushPeakBand();
            if (this.spectrumFillPath.PointCount > 0)
            {
                g.FillPath(brush, this.spectrumFillPath);
            }
        }

        // Замыкает накопленный участок ленты: верх слева направо, низ справа
        // налево. Кривые не пересекаются (bottom > top на каждой колонке),
        // поэтому полигон не самопересекается и заливается ровно теми же
        // пикселями, что поколоночные прямоугольники.
        void FlushPeakBand()
        {
            if (this.peakBandTop.Count == 0)
            {
                return;
            }

            Point[] polygon = new Point[this.peakBandTop.Count + this.peakBandBottom.Count];
            this.peakBandTop.CopyTo(polygon, 0);
            for (int k = 0; k < this.peakBandBottom.Count; k++)
            {
                polygon[this.peakBandTop.Count + k] = this.peakBandBottom[this.peakBandBottom.Count - 1 - k];
            }

            this.spectrumFillPath.AddPolygon(polygon);
            this.peakBandTop.Clear();
            this.peakBandBottom.Clear();
        }

        // Token: 0x060004B8 RID: 1208 RVA: 0x00018CD8 File Offset: 0x00016ED8
        int LinePixelX(double value)
        {
            return GdiCoordinate((double)GdiCoordinate(value) + this.scrollX + this.left);
        }

        void DrawLineChart(Graphics g, Pen pen, EnergySpectrum spectrum, EnergyCalibration calibration, bool isBackground)
        {
            int y = this.height;
            int x = 0;
            bool hasPreviousPoint = false;
            if (spectrum.DrawingSpectrum == null) return;
            if (!this.TryGetVisibleChannelRange(spectrum, calibration, isBackground, out int startChannel, out int endChannel))
            {
                return;
            }
            if (this.DrawCompressedLineChart(g, pen, spectrum, calibration, isBackground))
            {
                return;
            }
            for (int i = startChannel; i <= endChannel; i++)
            {
                double num = spectrum.DrawingSpectrum[i];
                if (isBackground)
                {
                    if (this.verticalUnit == VerticalUnit.Counts)
                    {
                        if (spectrum.EffectiveLiveTime != 0.0)
                        {
                            num = num * this.energySpectrum.EffectiveLiveTime / spectrum.EffectiveLiveTime;
                        }
                    }
                    else if (spectrum.EffectiveLiveTime != 0.0)
                    {
                        num /= spectrum.EffectiveLiveTime;
                    }
                }
                else if (this.verticalUnit == VerticalUnit.CountsPerSecond && spectrum.EffectiveLiveTime != 0.0)
                {
                    num /= spectrum.EffectiveLiveTime;
                }
                int num3;
                if (this.horizontalUnit == HorizontalUnit.Energy)
                {
                    double num2 = calibration.ChannelToEnergy((double)i);
                    num3 = this.LinePixelX((num2 - this.energyViewOffset) * this.pixelPerEnergy * this.horizontalScale);
                }
                else if (this.backgroundEnergyCalibration != null && isBackground)
                {
                    double num4 = PolynomialEnergyCalibration.ChannelOf(this.baseEnergyCalibration, this.backgroundEnergyCalibration.ChannelToEnergy((double)i), this.backgroundEnergySpectrum.NumberOfChannels);
                    num3 = this.LinePixelX(num4 * this.horizontalScale);
                }
                else
                {
                    num3 = this.LinePixelX((double)i * this.horizontalScale);
                }
                int num5 = GetSpectrumValueY(num);
                if (num3 > this.left)
                {
                    if (!hasPreviousPoint)
                    {
                        x = num3;
                        y = num5;
                        hasPreviousPoint = true;
                        continue;
                    }
                    g.DrawLine(pen, x, y, num3, num5);
                }
                x = num3;
                y = num5;
            }
        }

        // Контурная отрисовка пика поверх континуума: одна линия насыщенным
        // цветом пика (без заливки и окантовки). Антиалиасинг включается
        // локально: в режиме заливки спектра он глобально выключен, и без
        // него контур рисуется зубчатой лесенкой.
        void DrawPeakOutline(Graphics g, PeakEnergySpectrumInfo peakInfo)
        {
            EnergySpectrum spectrum = this.continuumEnergySpectrum;
            EnergyCalibration calibration = spectrum.EnergyCalibration;

            Color saturated = SaturatePeakColor(peakInfo.PeakColor);

            // Полупрозрачная внутренняя заливка ТЕМ ЖЕ цветом, что и
            // окантовка. Alpha должна быть достаточной, чтобы оттенок
            // ДОМИНИРОВАЛ над ярким фоном спектра (синяя окантовка →
            // видимо синяя заливка), иначе цвет заливки съедается фоном.
            //
            // Заливка рисуется БЕЗ антиалиасинга: это вертикальные полоски
            // шириной 1px, сглаживать в них нечего — края и так по пикселям,
            // а сверху ложится сглаженный контур. Замер (48 пиков, спан
            // 120px): 130 мс/кадр с AA против 56 мс без — именно это
            // подтормаживало при масштабировании.
            using (Brush fillBrush = new SolidBrush(Color.FromArgb(128, saturated)))
            {
                this.DrawPeakBarChart(g, fillBrush, spectrum, calibration, peakInfo.DrawingPeakSpectrum, peakInfo.MinChannel, peakInfo.MaxChannel);
            }

            // Антиалиасинг включается локально и только под контур: в режиме
            // заливки спектра он глобально выключен, и без него контур
            // рисуется зубчатой лесенкой.
            SmoothingMode savedSmoothing = g.SmoothingMode;
            PixelOffsetMode savedPixelOffset = g.PixelOffsetMode;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.Half;
            try
            {
                using (Pen peakPen = new Pen(saturated, 2.1f))
                {
                    peakPen.LineJoin = LineJoin.Round;
                    peakPen.StartCap = LineCap.Round;
                    peakPen.EndCap = LineCap.Round;
                    this.DrawPeakLineChart(g, peakPen, spectrum, calibration, peakInfo.DrawingPeakSpectrum, peakInfo.MinChannel, peakInfo.MaxChannel);
                }
            }
            finally
            {
                g.SmoothingMode = savedSmoothing;
                g.PixelOffsetMode = savedPixelOffset;
            }
        }

        // Насыщенная версия цвета пика: полная сатурация и умеренная яркость,
        // чтобы линия читалась и на заливке спектра, и на тёмном фоне.
        // Ахроматичные цвета (серый дефолт нуклида) не «красим» — лишь
        // затемняем для контраста.
        static Color SaturatePeakColor(Color color)
        {
            double r = color.R / 255.0;
            double gc = color.G / 255.0;
            double b = color.B / 255.0;
            double max = Math.Max(r, Math.Max(gc, b));
            double min = Math.Min(r, Math.Min(gc, b));
            double saturation = max <= 0.0 ? 0.0 : (max - min) / max;

            if (saturation < 0.15)
            {
                int gray = 70;
                return Color.FromArgb(gray, gray, gray);
            }

            double hue = color.GetHue(); // 0..360
            const double S = 1.0;
            const double V = 0.85;
            double c = V * S;
            double x = c * (1.0 - Math.Abs(hue / 60.0 % 2.0 - 1.0));
            double m = V - c;
            double r1, g1, b1;
            if (hue < 60) { r1 = c; g1 = x; b1 = 0; }
            else if (hue < 120) { r1 = x; g1 = c; b1 = 0; }
            else if (hue < 180) { r1 = 0; g1 = c; b1 = x; }
            else if (hue < 240) { r1 = 0; g1 = x; b1 = c; }
            else if (hue < 300) { r1 = x; g1 = 0; b1 = c; }
            else { r1 = c; g1 = 0; b1 = x; }

            return Color.FromArgb(
                (int)Math.Round((r1 + m) * 255.0),
                (int)Math.Round((g1 + m) * 255.0),
                (int)Math.Round((b1 + m) * 255.0));
        }

        void DrawPeakLineChart(Graphics g, Pen pen, EnergySpectrum spectrum, EnergyCalibration calibration, double[] peakSpectrum, int min_ch, int max_ch)
        {
            int y = this.height;
            int x = 0;
            if (!this.TryGetVisibleChannelRange(spectrum, calibration, false, out int visibleStartChannel, out int visibleEndChannel))
            {
                return;
            }
            int startChannel = Math.Max(min_ch, visibleStartChannel);
            int endChannel = Math.Min(max_ch - 1, visibleEndChannel);
            if (startChannel > endChannel)
            {
                return;
            }
            if (this.DrawCompressedPeakLine(g, pen, spectrum, calibration, peakSpectrum, min_ch, max_ch))
            {
                return;
            }
            // Контур копится в буфер и отдаётся ОДНИМ DrawLines. Посегментный
            // DrawLine пером 2.1f с round-капами платит за постановку капов на
            // каждом отрезке: замер (48 пиков, спан 120px) — 18.2 мс/кадр
            // посегментно против 2.3 мс одной ломаной. Форма та же, на изломах
            // вместо пары капов встаёт round-join.
            this.peakOutlineBuffer.Clear();
            bool hasPrevious = false;
            for (int i = startChannel; i <= endChannel; i++)
            {
                double peakv = spectrum.DrawingSpectrum[i] + peakSpectrum[i];
                if (this.verticalUnit == VerticalUnit.CountsPerSecond && spectrum.EffectiveLiveTime != 0.0)
                {
                    peakv /= spectrum.EffectiveLiveTime;
                }
                int num3;
                if (this.horizontalUnit == HorizontalUnit.Energy)
                {
                    double num2 = calibration.ChannelToEnergy((double)i);
                    num3 = this.LinePixelX((num2 - this.energyViewOffset) * this.pixelPerEnergy * this.horizontalScale);
                }
                else
                {
                    num3 = this.LinePixelX((double)i * this.horizontalScale);
                }
                int peak = GetSpectrumValueY(peakv);
                if (num3 > this.left)
                {
                    // Первый попавший в кадр отрезок начинается от предыдущей
                    // точки, даже если та левее границы — так же, как рисовал
                    // посегментный вариант.
                    if (this.peakOutlineBuffer.Count == 0 && hasPrevious)
                    {
                        this.peakOutlineBuffer.Add(new Point(x, y));
                    }

                    this.peakOutlineBuffer.Add(new Point(num3, peak));
                }
                x = num3;
                y = peak;
                hasPrevious = true;
            }

            if (this.peakOutlineBuffer.Count >= 2)
            {
                g.DrawLines(pen, this.peakOutlineBuffer.ToArray());
            }
            else if (this.peakOutlineBuffer.Count == 1)
            {
                // Пик срезан краем экрана до одного канала: посегментный
                // вариант рисовал здесь вырожденный отрезок, дававший точку
                // из round-капа. DrawLines одну точку не принимает.
                Point only = this.peakOutlineBuffer[0];
                g.DrawLine(pen, only, only);
            }
        }

        // Переиспользуемый буфер точек контура пика: DrawPeakLineChart зовётся
        // на каждый пик каждый кадр, заводить список заново незачем.
        readonly List<Point> peakOutlineBuffer = new List<Point>();

        /// <summary>
        /// Вертикальные линии интенсивностей — по ВЫБРАННОМУ НАБОРУ НУКЛИДОВ.
        ///
        /// Раньше их рисовали зоны: под каждый ряд заводился ROI-конфиг вида
        /// «Ra-226 Intensities», у зон которого ничего не измерялось — ни
        /// примитивов, ни коэффициента, только энергия, выход и цвет. Ровно эти
        /// три величины и есть у линии набора. Второго списка одних и тех же
        /// линий больше нет.
        ///
        /// Что показывать, решают ДВОЕ: галка «Линии интенс.» у набора — это
        /// выключатель, — и выбор набора в панели поиска пиков. Выбран
        /// конкретный набор — рисуется только он; выбраны «все нуклиды» —
        /// рисуются все, у кого стоит галка, каждый со своей нормировкой.
        /// Разбор условия и почему оно такое — в
        /// <see cref="NuclideDefinitionManager.IntensityLineSets"/>.
        /// </summary>
        void ShowNuclideSetIntensities(Graphics g)
        {
            if (this.nuclideManager == null)
            {
                return;
            }

            foreach (List<NuclideDefinition> lines in this.nuclideManager.IntensityLineSets())
            {
                this.DrawIntensityLines(g, lines);
            }
        }

        /// <summary>
        /// Линии ОДНОГО набора. Высота — от самой сильной линии этого набора:
        /// смысл картинки в относительных высотах внутри набора, и общий
        /// максимум на два набора сплющил бы слабый.
        /// </summary>
        void DrawIntensityLines(Graphics g, List<NuclideDefinition> lines)
        {
            double intencityMax = 0.0;
            foreach (NuclideDefinition line in lines)
            {
                if (line.Intencity > intencityMax)
                {
                    intencityMax = line.Intencity;
                }
            }

            // Единственная линия набора рисовалась бы в полный рост при любом
            // выходе: делить нечем. Тогда масштаб берётся от 100 %. То же —
            // набор из одних линий без выхода: 0/0 в ветках масштаба давал бы
            // NaN в DrawLine.
            if (lines.Count == 1 || !(intencityMax > 0.0))
            {
                intencityMax = 100.0;
            }

            foreach (NuclideDefinition line in lines)
            {
                double intencityscale;
                if (this.verticalScaleType == VerticalScaleType.LinearScale)
                {
                    intencityscale = 0.8 * line.Intencity / intencityMax;
                }
                else if (this.verticalScaleType == VerticalScaleType.PowerScale)
                {
                    intencityscale = 0.8 * Pow(line.Intencity) / Pow(intencityMax);
                }
                else
                {
                    // Лог-шкала: высота — логарифмическое расстояние линии до
                    // самой сильной, три декады на весь рост, пол 5 % — линия
                    // набора не должна пропадать вовсе. Прежняя формула
                    // 0.8·Log10(I)/Log10(Imax) делила на ноль при Imax = 1
                    // (NaN в DrawLine — исключение в OnPaint), линиям I < 1 %
                    // давала отрицательную высоту, а при Imax < 1 инвертировала
                    // порядок высот; после нормировки выходов на корень ряда и
                    // добора скрытых линий значения меньше 1 % обычны.
                    if (line.Intencity > 0.0 && intencityMax > 0.0)
                    {
                        const double decades = 3.0;
                        intencityscale = 0.8 * Math.Max(
                            0.05, 1.0 + Math.Log10(line.Intencity / intencityMax) / decades);
                    }
                    else
                    {
                        intencityscale = 0.0;
                    }
                }

                float num;
                if (this.horizontalUnit == HorizontalUnit.Channel)
                {
                    num = (float)(PolynomialEnergyCalibration.ChannelOf(this.energyCalibration, line.Energy, this.energySpectrum.NumberOfChannels) * this.horizontalScale) + (float)this.scrollX + (float)this.left;
                }
                else
                {
                    num = (float)((line.Energy - this.energyViewOffset) * this.pixelPerEnergy * this.horizontalScale) + (float)this.scrollX + (float)this.left;
                }

                if (num > (float)this.left)
                {
                    // using: this runs per-line per-paint and used to leak a GDI Pen
                    // handle on every line drawn.
                    using (Pen pen = new Pen(line.NuclideColor.Color, 2))
                    {
                        g.DrawLine(pen, num, (float)((1.0 - intencityscale) * (this.height - 1)), num, (float)(this.height - 1));
                    }
                }
            }
        }

        // Token: 0x060004BC RID: 1212 RVA: 0x00019900 File Offset: 0x00017B00
        void ShowSelectionPart1(Graphics g)
        {
            if (this.selectionStart == -1)
            {
                return;
            }
            ColorConfig colorConfig = this.globalConfigManager.GlobalConfig.ColorConfig;
            using (Brush brush = new SolidBrush(colorConfig.SelectionBackgroundColor.Color))
            {
                int num;
                int num2;
                if (this.selectionStart < this.selectionEnd)
                {
                    num = this.selectionStart;
                    num2 = this.selectionEnd;
                }
                else
                {
                    num = this.selectionEnd;
                    num2 = this.selectionStart;
                }
                num2++;
                if (this.horizontalUnit == HorizontalUnit.Energy)
                {
                    double num3 = this.energyCalibration.ChannelToEnergy((double)num - 0.5);
                    double num4 = this.energyCalibration.ChannelToEnergy((double)num2 - 0.5);
                    int num5 = (int)((num3 - this.energyViewOffset) * this.pixelPerEnergy * this.horizontalScale) + this.scrollX + this.left;
                    int num6 = (int)((num4 - this.energyViewOffset) * this.pixelPerEnergy * this.horizontalScale) + this.scrollX + this.left;
                    g.FillRectangle(brush, num5, 0, num6 - num5, this.height - 1);
                }
                else
                {
                    int num7 = (int)(((double)num - 0.5) * this.horizontalScale) + this.scrollX + this.left;
                    int num8 = (int)(((double)num2 - 0.5) * this.horizontalScale) + this.scrollX + this.left;
                    g.FillRectangle(brush, num7, 0, num8 - num7, this.height - 1);
                }
            }
        }

        // Token: 0x060004BD RID: 1213 RVA: 0x00019A84 File Offset: 0x00017C84
        void ShowSelectionPart2(Graphics g)
        {
            if (this.selectionStart == -1)
            {
                return;
            }
            ColorConfig colorConfig = this.globalConfigManager.GlobalConfig.ColorConfig;
            int num;
            int num2;
            if (this.selectionStart < this.selectionEnd)
            {
                num = this.selectionStart;
                num2 = this.selectionEnd;
            }
            else
            {
                num = this.selectionEnd;
                num2 = this.selectionStart;
            }
            num2++;
            int num5;
            int num6;
            if (this.horizontalUnit == HorizontalUnit.Energy)
            {
                double num3 = this.energyCalibration.ChannelToEnergy((double)num - 0.5);
                double num4 = this.energyCalibration.ChannelToEnergy((double)num2 - 0.5);
                num5 = (int)((num3 - this.energyViewOffset) * this.pixelPerEnergy * this.horizontalScale) + this.scrollX + this.left;
                num6 = (int)((num4 - this.energyViewOffset) * this.pixelPerEnergy * this.horizontalScale) + this.scrollX + this.left;
            }
            else
            {
                num5 = (int)(((double)num - 0.5) * this.horizontalScale) + this.scrollX + this.left;
                num6 = (int)(((double)num2 - 0.5) * this.horizontalScale) + this.scrollX + this.left;
            }
            using (Pen pen = new Pen(colorConfig.SelectionBorderColor.Color))
            {
                if (num5 > this.left)
                {
                    g.DrawLine(pen, num5, 0, num5, this.height - 1);
                }
                if (num6 > this.left)
                {
                    g.DrawLine(pen, num6, 0, num6, this.height - 1);
                }
            }
            // ⛔ (`A27`) В режиме FSA закрашивается ТА ЖЕ кривая, что нарисована,
            // — спектр ЗА ВЫЧЕТОМ ФОНА. Прежде здесь всегда брался полный
            // спектр, а нижняя граница заливки приходила от кривой фона и
            // только при `IsBackgroundVisible()`; в режиме `ShowFSA` это
            // свойство ложно (оно про `Visible`/`NormalizeByEfficiency`), и
            // выделение заливалось от низа поля до ПОЛНОГО измерения — то есть
            // показывало кривую, которой на экране нет. Массив тот же самый, что
            // у линии спектра (`fsaNetSpectrum`), а не посчитанный заново:
            // вторая копия вычитания разъехалась бы с первой молча.
            double[] fsaNet = this.FsaNetSpectrum;
            using (Brush brush = new SolidBrush(colorConfig.SelectionNetColor.Color))
            {
                int i = Math.Max(num5, this.VisibleLeftPixel);
                int maxPixel = Math.Min(num6, this.VisibleRightPixel);
                while (i <= maxPixel)
                {
                    double channelIndex;
                    if (this.horizontalUnit == HorizontalUnit.Energy)
                    {
                        double pixelEnergyPos = (double)(i - this.scrollX - this.left) / this.horizontalScale;
                        channelIndex = PolynomialEnergyCalibration.ChannelOf(this.energyCalibration, pixelEnergyPos / this.pixelPerEnergy + this.energyViewOffset, this.energySpectrum.NumberOfChannels);
                    }
                    else
                    {
                        channelIndex = (double)(i - this.scrollX - this.left) / this.horizontalScale;
                    }

                    int ch = NearestChannel(channelIndex);
                    if (ch >= 0 && ch < this.energySpectrum.Spectrum.Length)
                    {
                        bool fsaNetHere = fsaNet != null && ch < fsaNet.Length;
                        double fgValue = fsaNetHere
                            ? this.ScaleFsaValue(fsaNet[ch])
                            : this.energySpectrum.DrawingSpectrum[ch];
                        // (прототип 26.10.2026) заливка выделения — до той же
                        // суммы столбца, что нарисована
                        double columnFg;
                        bool columnCompressed = this.TryCompressedColumnValue(fsaNetHere ? fsaNet : this.energySpectrum.DrawingSpectrum, i, out columnFg);
                        if (columnCompressed)
                        {
                            fgValue = fsaNetHere ? this.ScaleFsaValue(columnFg) : columnFg;
                        }
                        double bgValue = 0.0;
                        if (!fsaNetHere && this.verticalUnit == VerticalUnit.CountsPerSecond && this.energySpectrum.EffectiveLiveTime != 0.0)
                        {
                            // В ветке FSA делить уже не надо: `ScaleFsaValue`
                            // сделала это тем же правилом, что и для линии.
                            fgValue /= this.energySpectrum.EffectiveLiveTime;
                        }
                        if (this.IsBackgroundVisible())
                        {
                            int bgCh = ch;
                            if (!this.baseEnergyCalibration.Equals(this.backgroundEnergyCalibration))
                            {
                                bgCh = NearestChannel(PolynomialEnergyCalibration.ChannelOf(this.backgroundEnergyCalibration, this.baseEnergyCalibration.ChannelToEnergy(channelIndex), this.backgroundEnergySpectrum.NumberOfChannels));
                            }
                            if (bgCh < 0 || bgCh >= this.backgroundEnergySpectrum.Spectrum.Length)
                            {
                                // background mapping invalid for this pixel -> skip drawing this pixel
                                i++;
                                continue;
                            }
                            double bgRaw = this.backgroundEnergySpectrum.DrawingSpectrum[bgCh];
                            if (columnCompressed)
                            {
                                double bgFrom, bgTo;
                                this.PixelSpan(i, this.backgroundEnergySpectrum, this.backgroundEnergyCalibration, true, out bgFrom, out bgTo);
                                bgRaw = OverlapSum(this.backgroundEnergySpectrum.DrawingSpectrum, bgFrom, bgTo);
                            }
                            if (this.verticalUnit == VerticalUnit.CountsPerSecond)
                            {
                                bgValue = bgRaw / this.backgroundEnergySpectrum.EffectiveLiveTime;
                            }
                            else
                            {
                                bgValue = bgRaw * this.energySpectrum.EffectiveLiveTime / this.backgroundEnergySpectrum.EffectiveLiveTime;
                            }
                        }

                        int y1;
                        int y2;
                        if (this.verticalScaleType == VerticalScaleType.LinearScale)
                        {
                            y1 = this.height - (int)((fgValue - this.totalMinValue) / this.valueRange * (double)this.height * this.verticalScale + this.scrollBaseY + (double)this.scrollY);
                            y2 = this.height - (int)((bgValue - this.totalMinValue) / this.valueRange * (double)this.height * this.verticalScale + this.scrollBaseY + (double)this.scrollY);
                        }
                        else if (this.verticalScaleType == VerticalScaleType.PowerScale)
                        {
                            if (fgValue <= 0.0)
                            {
                                y1 = this.height;
                            }
                            else
                            {
                                y1 = this.height - (int)((Pow(fgValue) - this.totalMinValuePow) / this.valueRangePow * (double)this.height * this.verticalScale + this.scrollBaseY + (double)this.scrollY);
                            }
                            if (y1 > this.height)
                            {
                                y1 = this.height;
                            }
                            if (bgValue <= 0.0)
                            {
                                y2 = this.height;
                            }
                            else
                            {
                                y2 = this.height - (int)((Pow(bgValue) - this.totalMinValuePow) / this.valueRangePow * (double)this.height * this.verticalScale + this.scrollBaseY + (double)this.scrollY);
                            }
                            if (y2 > this.height)
                            {
                                y2 = this.height;
                            }
                        }
                        else
                        {
                            if (fgValue <= 0.0)
                            {
                                y1 = this.height;
                            }
                            else
                            {
                                y1 = this.height - (int)((Log10(fgValue) - this.totalMinValueLog) / this.valueRangeLog * (double)this.height * this.verticalScale + this.scrollBaseY + (double)this.scrollY);
                            }
                            if (y1 > this.height)
                            {
                                y1 = this.height;
                            }
                            if (bgValue <= 0.0)
                            {
                                y2 = this.height;
                            }
                            else
                            {
                                y2 = this.height - (int)((Log10(bgValue) - this.totalMinValueLog) / this.valueRangeLog * (double)this.height * this.verticalScale + this.scrollBaseY + (double)this.scrollY);
                            }
                            if (y2 > this.height)
                            {
                                y2 = this.height;
                            }
                        }
                        if (y1 > y2)
                        {
                            int tmp = y1;
                            y1 = y2;
                            y2 = tmp;
                        }
                        if (i > this.left)
                        {
                            if (this.chartType == ChartType.BarChart)
                            {
                                g.FillRectangle(brush, i, y1, 1, y2 - y1);
                            }
                            else
                            {
                                g.FillRectangle(brush, i, y1, 1, y2 - y1 + 1);
                            }
                        }
                    }
                    i++;
                }
            }
        }

        private bool IsBackgroundVisible()
        {
            return (this.backgroundMode == BackgroundMode.Visible || this.backgroundMode == BackgroundMode.NormalizeByEfficiency)
                && this.backgroundEnergySpectrum != null && this.backgroundEnergySpectrum.EffectiveLiveTime != 0.0;
        }

        String FormatAs10Power(decimal val)
        {
            if (val < 999) return val.ToString(CultureInfo.InvariantCulture);
            string SuperscriptDigits = "\u2070\u00b9\u00b2\u00b3\u2074\u2075\u2076\u2077\u2078\u2079";
            string expstr = String.Format(CultureInfo.InvariantCulture, "{0:0.#E0}", val);

            string[] numparts = expstr.Split('E');
            char[] powerchars = numparts[1].ToArray();
            for (int i = 0; i < powerchars.Length; i++)
            {
                powerchars[i] = (powerchars[i] == '-') ? '\u207b' : SuperscriptDigits[powerchars[i] - '0'];
            }
            numparts[1] = new String(powerchars);
            return String.Join("\u00b710", numparts);
        }

        String FormatAs10Power(double val)
        {
            if (val > 0.01 && val < 999) return val.ToString(CultureInfo.InvariantCulture);
            string SuperscriptDigits = "\u2070\u00b9\u00b2\u00b3\u2074\u2075\u2076\u2077\u2078\u2079";
            string expstr = String.Format(CultureInfo.InvariantCulture, "{0:0.#E0}", val);

            string[] numparts = expstr.Split('E');
            char[] powerchars = numparts[1].ToArray();
            for (int i = 0; i < powerchars.Length; i++)
            {
                powerchars[i] = (powerchars[i] == '-') ? '\u207b' : SuperscriptDigits[powerchars[i] - '0'];
            }
            numparts[1] = new String(powerchars);
            return String.Join("\u00b710", numparts);
        }

        // Token: 0x060004BE RID: 1214 RVA: 0x00019FEC File Offset: 0x000181EC
        void ShowVerticalAxis(Graphics g)
        {
            if (this.totalMinValue == double.PositiveInfinity)
            {
                this.totalMinValue = 0.0;
            }
            int num = this.CalcMaximumXValue() + this.scrollX + this.left;
            ColorConfig colorConfig = this.globalConfigManager.GlobalConfig.ColorConfig;
            using (Brush brush = new SolidBrush(colorConfig.AxisBackgroundColor.Color))
            {
                g.FillRectangle(brush, 0, 0, this.left, this.height);
            }
            if (this.width + this.left > num)
            {
                using (Brush brush2 = new SolidBrush(colorConfig.BlankAreaColor.Color))
                {
                    g.FillRectangle(brush2, num, 0, this.width + this.left - num, this.height);
                    g.DrawLine(Pens.Gray, num, 0, num, this.height);
                }
            }
            Rectangle clip = new Rectangle(0, 0, this.left + 1, this.height + 1);
            using (Pen pen = new Pen(colorConfig.AxisDivisionColor.Color))
            {
                using (Brush brush3 = new SolidBrush(colorConfig.AxisFigureColor.Color))
                {
                    using (Pen pen2 = new Pen(colorConfig.GridColor1.Color))
                    {
                        using (Pen pen3 = new Pen(colorConfig.GridColor2.Color))
                        {
                            if (this.verticalScaleType == VerticalScaleType.LogarithmicScale)
                            {
                                double num2 = Math.Pow(10.0, Math.Floor(this.totalMinValueLog));
                                double num3 = num2;
                                int num4 = this.height;
                                while (num2 < Math.Pow(10.0, this.totalMaxValueLog))
                                {
                                    for (int i = 2; i <= 10; i++)
                                    {
                                        num2 += num3;
                                        num4 = this.height - (int)((Log10(num2) - this.totalMinValueLog) / this.valueRangeLog * (double)this.height * this.verticalScale + this.scrollBaseY + (double)this.scrollY);
                                        Rectangle r = new Rectangle(-20, num4 - 12, 20 + this.left - 3, 12);
                                        if (i != 10)
                                        {
                                            g.DrawLine(pen3, this.left + 1, num4, num - 1, num4);
                                            g.SetClip(clip);
                                            g.DrawLine(pen, this.left - 5, num4, this.left, num4);
                                            g.ResetClip();
                                        }
                                        else
                                        {
                                            g.DrawLine(pen2, this.left + 1, num4, num - 1, num4);
                                            g.SetClip(clip);
                                            g.DrawLine(pen, 0, num4, this.left, num4);
                                            g.DrawString(FormatAs10Power(num2), this.Font, brush3, r, this.farFormat);
                                            g.ResetClip();
                                        }
                                    }
                                    num3 *= 10.0;
                                }
                            }
                            else if (this.verticalScaleType == VerticalScaleType.PowerScale)
                            {
                                double maxValue = this.totalMaxValue;
                                double iterator = Math.Pow(10.0, Math.Floor(Math.Log10(this.totalMinValue)));
                                if (iterator == 0)
                                {
                                    iterator = 1;
                                }
                                if (maxValue / iterator < 10.0)
                                {
                                    iterator = Math.Pow(10.0, Math.Floor(Math.Log10(maxValue / 10.0)));
                                }
                                double increment = iterator;
                                int resultAxis = this.height;
                                
                                while (iterator < maxValue)
                                {
                                    for (int i = 2; i <= 10; i++)
                                    {
                                        iterator += increment;
                                        resultAxis = this.height - (int)((Pow(iterator) - this.totalMinValuePow) / this.valueRangePow * (double)this.height * this.verticalScale + this.scrollBaseY + (double)this.scrollY);
                                        if (resultAxis < 0.0) continue;
                                        Rectangle r = new Rectangle(-20, resultAxis - 12, 20 + this.left - 3, 12);
                                        if (i != 10)
                                        {
                                            //Младшие значения оси
                                            g.DrawLine(pen3, this.left + 1, resultAxis, num - 1, resultAxis);
                                            g.SetClip(clip);
                                            g.DrawLine(pen, this.left - 5, resultAxis, this.left, resultAxis);
                                            g.ResetClip();
                                        }
                                        else
                                        {
                                            //Старшие значения оси с цифрами
                                            g.DrawLine(pen2, this.left + 1, resultAxis, num - 1, resultAxis);
                                            g.SetClip(clip);
                                            g.DrawLine(pen, 0, resultAxis, this.left, resultAxis);
                                            g.DrawString(FormatAs10Power(iterator), this.Font, brush3, r, this.farFormat);
                                            g.ResetClip();
                                        }
                                    }
                                    increment *= 10.0;
                                }
                            }
                            else
                            {
                                double num5 = Math.Floor(Math.Log10(this.valueRange / this.verticalScale));
                                decimal d;
                                if (this.valueRange / Math.Pow(10.0, num5) > 5.0)
                                {
                                    d = (decimal)Math.Pow(10.0, num5);
                                }
                                else
                                {
                                    d = (decimal)(Math.Pow(10.0, num5) / 2.0);
                                }
                                decimal d2 = (decimal)Math.Pow(10.0, num5 - 1.0);
                                decimal num6 = (decimal)((-this.scrollBaseY - (double)this.scrollY) / this.verticalScale / (double)this.height * this.valueRange + this.totalMinValue);
                                if (d2 == 0)
                                {
                                    num6 = 0;
                                } else
                                {
                                    num6 = Math.Floor(num6 / d2) * d2;
                                }
                                double num7 = ((double)this.height - this.scrollBaseY - (double)this.scrollY) / this.verticalScale / (double)this.height * this.valueRange + this.totalMinValue;
                                while ((double)num6 <= num7)
                                {
                                    int num8 = this.height - (int)(((double)num6 - this.totalMinValue) / this.valueRange * (double)this.height * this.verticalScale + this.scrollBaseY + (double)this.scrollY);
                                    Rectangle r2 = new Rectangle(-20, num8 - 12, 20 + this.left - 3, 12);
                                    if (d != 0 && num6 % d != 0m)
                                    {
                                        g.DrawLine(pen3, this.left + 1, num8, num - 1, num8);
                                        g.SetClip(clip);
                                        g.DrawLine(pen, this.left - 5, num8, this.left, num8);
                                        g.ResetClip();
                                    }
                                    else
                                    {
                                        g.DrawLine(pen2, this.left + 1, num8, num - 1, num8);
                                        g.SetClip(clip);
                                        g.DrawLine(pen, 0, num8, this.left, num8);
                                        g.DrawString(FormatAs10Power(num6), this.Font, brush3, r2, this.farFormat);
                                        g.ResetClip();
                                    }
                                    num6 += d2;
                                }
                            }
                            g.DrawLine(pen, this.left, 0, this.left, this.height);
                        }
                    }
                }
            }
        }

        // Token: 0x060004BF RID: 1215 RVA: 0x0001A5F0 File Offset: 0x000187F0
        void ShowHorizontalAxis(Graphics g)
        {
            // (removed an ownerless "new Pen(...)" that leaked a GDI handle every paint)
            ColorConfig colorConfig = this.globalConfigManager.GlobalConfig.ColorConfig;
            using (Brush brush = new SolidBrush(colorConfig.AxisBackgroundColor.Color))
            {
                g.FillRectangle(brush, 0, this.height, this.width + this.left, this.bottom);
            }
            using (Pen pen = new Pen(colorConfig.AxisDivisionColor.Color))
            {
                using (Brush brush2 = new SolidBrush(colorConfig.AxisFigureColor.Color))
                {
                    using (Pen pen2 = new Pen(colorConfig.GridColor2.Color))
                    {
                        if (this.horizontalUnit == HorizontalUnit.Energy)
                        {
                            double num = this.energyCalibration.ChannelToEnergy(50.0 / this.horizontalScale) - this.energyCalibration.ChannelToEnergy(0.0);
                            double num2;
                            if (num > 100.0)
                            {
                                num2 = Math.Floor(num / 100.0) * 100.0;
                            }
                            else if (num > 20.0)
                            {
                                num2 = Math.Floor(num / 20.0) * 20.0;
                            }
                            else if (num > 5.0)
                            {
                                num2 = Math.Floor(num / 5.0) * 5.0;
                            }
                            else
                            {
                                num2 = 5.0;
                            }
                            double num3 = this.energyCalibration.ChannelToEnergy(0.0);
                            double num4 = this.energyCalibration.ChannelToEnergy((double)this.numberOfChannels);
                            double visibleStartEnergy = (double)(this.VisibleLeftPixel - this.scrollX - this.left) / this.horizontalScale / this.pixelPerEnergy + this.energyViewOffset;
                            double visibleEndEnergy = (double)(this.VisibleRightPixel - this.scrollX - this.left) / this.horizontalScale / this.pixelPerEnergy + this.energyViewOffset;
                            double visibleMinEnergy = Math.Max(num3, Math.Min(visibleStartEnergy, visibleEndEnergy) - num2);
                            double visibleMaxEnergy = Math.Min(num4, Math.Max(visibleStartEnergy, visibleEndEnergy) + num2);
                            if (visibleMinEnergy > visibleMaxEnergy)
                            {
                                double tmp = visibleMinEnergy;
                                visibleMinEnergy = visibleMaxEnergy;
                                visibleMaxEnergy = tmp;
                            }
                            double firstTick = Math.Floor(visibleMinEnergy / num2) * num2;
                            if (firstTick < num3)
                            {
                                firstTick = num3;
                            }
                            double num7;
                            for (double num5 = firstTick; num5 <= visibleMaxEnergy; num5 = num7)
                            {
                                int num6 = (int)((num5 - this.energyViewOffset) * this.pixelPerEnergy * this.horizontalScale) + this.scrollX + this.left;
                                g.DrawLine(pen, num6, this.height, num6, base.ClientSize.Height);
                                g.DrawString(num5.ToString("f0", CultureInfo.InvariantCulture), this.Font, brush2, (float)num6, (float)(this.height + 1));
                                if (num6 > this.left)
                                {
                                    g.DrawLine(pen2, num6, 0, num6, this.height - 1);
                                }
                                num7 = (Math.Floor(num5 / num2) + 1.0) * num2;
                                if (num7 - this.energyCalibration.ChannelToEnergy(0.0) < num2 / 2.0)
                                {
                                    num7 += num2;
                                }
                            }
                        }
                        else if (this.horizontalUnit == HorizontalUnit.Channel)
                        {
                            int num8 = (int)(50.0 / this.horizontalScale);
                            int num9;
                            if (num8 > 100)
                            {
                                num9 = num8 / 100 * 100;
                            }
                            else if (num8 > 20)
                            {
                                num9 = num8 / 20 * 20;
                            }
                            else if (num8 > 5)
                            {
                                num9 = num8 / 5 * 5;
                            }
                            else
                            {
                                num9 = 5;
                            }
                            int visibleStartChannel = (int)Math.Floor((double)(this.VisibleLeftPixel - this.scrollX - this.left) / this.horizontalScale);
                            int visibleEndChannel = (int)Math.Ceiling((double)(this.VisibleRightPixel - this.scrollX - this.left) / this.horizontalScale);
                            int firstChannelTick = visibleStartChannel > 0
                                ? visibleStartChannel / num9 * num9
                                : 0;
                            int lastChannelTick = Math.Min(this.totalMaxChannel, visibleEndChannel + num9);
                            for (int i = firstChannelTick; i < lastChannelTick; i += num9)
                            {
                                int num10 = (int)((double)i * this.horizontalScale) + this.scrollX + this.left;
                                g.DrawLine(pen, num10, this.height, num10, base.ClientSize.Height);
                                g.DrawString(i.ToString(CultureInfo.InvariantCulture), this.Font, brush2, (float)num10, (float)(this.height + 1));
                                if (num10 > this.left)
                                {
                                    g.DrawLine(pen2, num10, 0, num10, this.height - 1);
                                }
                            }
                        }
                        g.DrawLine(pen, 0, this.height, this.width + this.left, this.height);
                    }
                }
            }
        }

        // Token: 0x060004C0 RID: 1216 RVA: 0x0001AA58 File Offset: 0x00018C58
        void ShowDetectedPeaks(Graphics g, EnergySpectrum spectrum, EnergyCalibration calibration)
        {
            List<Peak> detectedPeaks = new List<Peak>(this.activeResultData.DetectedPeaks);
            ColorConfig colorConfig = this.globalConfigManager.GlobalConfig.ColorConfig;
            Pen pen = new Pen(colorConfig.PeakLineColor.Color);
            Pen pen2 = new Pen(colorConfig.PeakFigureColor.Color);
            Brush brush = new SolidBrush(colorConfig.PeakFigureColor.Color);
            Brush brush2 = new SolidBrush(colorConfig.PeakBackgroundColor.Color);
            Peak peak = null;
            Peak peak2 = null;
            int num = 0;
            foreach (Peak peak3 in detectedPeaks)
            {
                int channel = peak3.Channel;
                int num2;
                if (this.horizontalUnit == HorizontalUnit.Channel)
                {
                    num2 = (int)((double)channel * this.horizontalScale) + this.scrollX + this.left;
                }
                else
                {
                    double num3 = this.energyCalibration.ChannelToEnergy((double)channel);
                    num2 = (int)((num3 - this.energyViewOffset) * this.pixelPerEnergy * this.horizontalScale + (double)this.scrollX + (double)this.left);
                }
                if (this.cursorX >= num && this.cursorX < num2)
                {
                    peak = peak2;
                }
                num = num2;
                peak2 = peak3;
            }
            if (this.cursorX >= num)
            {
                peak = peak2;
            }
            // Снимок на весь проход: свойство каждый раз перечитывает результат
            // разложения, который публикует фоновый поток. Проверить одно
            // чтение и проиндексировать другое — значит однажды упасть здесь.
            double[] fsaNet = this.FsaNetSpectrum;
            foreach (Peak peak4 in detectedPeaks)
            {
                // (`A255`) Проекция вынесена в `PeakX` / `PeakTopY` — ими же
                // рисуется выделение выбранного пика, и оно обязано лечь ровно
                // туда, где стоит его линия. Числа те же, что стояли здесь.
                int num4 = this.PeakX((double)peak4.Channel);
                int y = this.PeakTopY(peak4, spectrum, fsaNet);
                if (num4 > this.left)
                {
                    g.DrawLine(pen, num4, 12, num4, y);
                }
                if (peak4 != peak)
                {
                    this.DrawPeakFlag(g, peak4, num4, 2, pen2, brush, brush2);
                }
            }
            if (peak != null)
            {
                int channel3 = peak.Channel;
                int px;
                if (this.horizontalUnit == HorizontalUnit.Channel)
                {
                    px = (int)((double)channel3 * this.horizontalScale) + this.scrollX + this.left;
                }
                else
                {
                    double num8 = this.energyCalibration.ChannelToEnergy((double)channel3);
                    px = (int)((num8 - this.energyViewOffset) * this.pixelPerEnergy * this.horizontalScale + (double)this.scrollX + (double)this.left);
                }
                this.DrawPeakFlag(g, peak, px, 0, pen2, brush, brush2);
            }
            pen.Dispose();
            pen2.Dispose();
            brush.Dispose();
            brush2.Dispose();
        }

        // Token: 0x060004C1 RID: 1217 RVA: 0x0001AE94 File Offset: 0x00019094
        void DrawPeakFlag(Graphics g, Peak peak, int px, int py, Pen outlinePen, Brush figureBrush, Brush bgBrush)
        {
            // (`S64`) Надпись — ВЕСЬ список кандидатов, а не одно имя: линии
            // разных родителей внутри одного пика неразличимы по положению, и
            // молчать о втором имени значит утверждать больше измеренного.
            // Победитель стоит первым, флажок растягивается по замеру строки.
            string text = Resources.UnknownNuclide;
            if (peak.Nuclide != null)
            {
                text = PeakDetector.PeakLabel(peak);
            }
            int num = (int)g.MeasureString(text, this.Font).Width;
            if (num < 50)
            {
                num = 50;
            }
            Point[] points = new Point[]
            {
                new Point(px, py + 10),
                new Point(px, py + 14),
                new Point(px + 1, py + 15),
                new Point(px + num + 10, py + 15),
                new Point(px + num + 11, py + 14),
                new Point(px + num + 11, py + 1),
                new Point(px + num + 10, py),
                new Point(px + 10, py)
            };
            g.FillPolygon(bgBrush, points);
            g.DrawPolygon(outlinePen, points);
            Rectangle r = new Rectangle(px + 10, py + 2, num + 2, 16);
            g.DrawString(text, this.Font, figureBrush, r);
        }

        /// <summary>
        /// Экранный X канала (дробного) — ТА ЖЕ проекция, какой ставятся линии и
        /// флажки найденных пиков (<see cref="ShowDetectedPeaks"/>): для целого
        /// канала это середина его столбика.
        /// </summary>
        int PeakX(double channel)
        {
            if (this.horizontalUnit == HorizontalUnit.Channel)
            {
                return (int)(channel * this.horizontalScale) + this.scrollX + this.left;
            }
            double energy = this.energyCalibration.ChannelToEnergy(channel);
            return (int)((energy - this.energyViewOffset) * this.pixelPerEnergy * this.horizontalScale + (double)this.scrollX + (double)this.left);
        }

        /// <summary>
        /// Экранный Y вершины пика — той кривой, что нарисована: при нарисованной
        /// стопке FSA — верх нарисованного в столбце линии (`AMBER222`,
        /// <see cref="TryFsaPeakTopY"/>); в режиме разложения без стопки — спектр
        /// за вычетом фона (<paramref name="fsaNet"/>), в режиме вычитания — он же,
        /// иначе сам спектр. Значение ≤ 0 на нелинейной шкале даёт точку за
        /// краем поля (<c>height + 100</c>) — как и было у линии пика.
        /// </summary>
        int PeakTopY(Peak peak, EnergySpectrum spectrum, double[] fsaNet)
        {
            // (`AMBER222`) Стопка FSA нарисована в этом кадре — линия упирается в
            // верх НАРИСОВАННОГО в своём экранном столбце, а не в измерение,
            // которого на графике может не быть (галочка «Spectral data» снята).
            int fsaTopY;
            if (this.TryFsaPeakTopY(this.PeakX((double)peak.Channel), out fsaTopY))
            {
                return fsaTopY;
            }

            int channel2 = peak.Channel;
            double num6 = 0.0;
            double[] drawn;
            if (fsaNet != null && channel2 >= 0 && channel2 < fsaNet.Length)
            {
                // В режиме разложения на графике нарисован спектр ЗА ВЫЧЕТОМ
                // фона — метка пика должна упираться в ту же кривую, иначе
                // она висит над ней на величину фона (на слабых пробах это
                // 13-50 % высоты пика).
                drawn = fsaNet;
            }
            else if (this.backgroundMode == BackgroundMode.Substract && this.backgroundEnergySpectrum != null && this.backgroundEnergySpectrum.EffectiveLiveTime != 0.0
                && this.substractedEnergySpectrum != null)
            {
                drawn = this.substractedEnergySpectrum.DrawingSpectrum;
            } else
            {
                drawn = spectrum.DrawingSpectrum;
            }
            // (прототип 26.10.2026) при сжатии — сумма каналов столбца пика,
            // то есть верх того, что в этом столбце нарисовано
            if (!this.TryCompressedColumnValue(drawn, this.PeakX((double)channel2), out num6))
            {
                num6 = drawn[channel2];
            }
            if (this.verticalUnit == VerticalUnit.CountsPerSecond && spectrum.EffectiveLiveTime != 0.0)
            {
                num6 /= spectrum.EffectiveLiveTime;
            }
            int y;
            if (this.verticalScaleType == VerticalScaleType.LinearScale)
            {
                if (num6 <= 0.0)
                {
                    y = this.height;
                }
                else
                {
                    y = this.height - (int)((num6 - this.totalMinValue) / this.valueRange * (double)this.height * this.verticalScale + this.scrollBaseY + (double)this.scrollY);
                }
            }
            else if (this.verticalScaleType == VerticalScaleType.PowerScale)
            {
                double num7 = Pow(num6);
                if (num6 <= 0.0)
                {
                    y = this.height + 100;
                }
                else
                {
                    y = this.height - (int)((num7 - this.totalMinValuePow) / this.valueRangePow * (double)this.height * this.verticalScale + this.scrollBaseY + (double)this.scrollY);
                }
            }
            else
            {
                double num7 = Log10(num6);
                if (num6 <= 0.0)
                {
                    y = this.height + 100;
                }
                else
                {
                    y = this.height - (int)((num7 - this.totalMinValueLog) / this.valueRangeLog * (double)this.height * this.verticalScale + this.scrollBaseY + (double)this.scrollY);
                }
            }
            return y;
        }

        /// <summary>Непрозрачность полосы выделенного пика, 0…255 (48 ≈ 19 %).</summary>
        const int HighlightBandAlpha = 48;

        /// <summary>Полуширина основания треугольной метки над вершиной, px.</summary>
        const int HighlightMarkerHalfWidth = 6;

        /// <summary>Высота треугольной метки, px.</summary>
        const int HighlightMarkerHeight = 10;

        /// <summary>Зазор между остриём метки и вершиной пика, px.</summary>
        const int HighlightMarkerGap = 3;

        /// <summary>
        /// (`A255`) ПОЛОСА ШИРИНОЙ В ПШПВ под каждым выделенным пиком — от
        /// <c>Channel − FWHM/2</c> до <c>Channel + FWHM/2</c> той же проекцией
        /// <see cref="PeakX"/>, на всю высоту поля. Пик без измеренной ширины
        /// (ПШПВ ≤ 0 или NaN) полосы не получает — выдуманной ширины у него
        /// нет, остаётся одна метка.
        ///
        /// ⚠ Краска — цвет САМОГО СПЕКТРА (<see cref="ColorConfig.ActiveSpectrumColor"/>)
        /// с малой альфой, а не литерал и не постоянный светлый/тёмный цвет.
        /// Цвет поля задаёт человек (<see cref="ColorConfig.BackgroundColor"/>),
        /// и цвет спектра он подбирает КОНТРАСТНЫМ к нему на любой теме — иначе
        /// не видно самого спектра. Полоса наследует этот контраст: на светлом
        /// поле с тёмным спектром она чуть темнее поля, на тёмном со светлым —
        /// чуть светлее, и в обе стороны на одну и ту же долю
        /// (<see cref="HighlightBandAlpha"/>). Постоянный подмешанный цвет на
        /// одной из тем сливался бы с полем (оговорка <c>A246</c>).
        /// </summary>
        void ShowHighlightedPeakBands(Graphics g)
        {
            IList<Peak> peaks = this.highlightedPeaks;
            if (peaks == null || this.energyCalibration == null)
            {
                return;
            }
            ColorConfig colorConfig = this.globalConfigManager.GlobalConfig.ColorConfig;
            using (Brush brush = new SolidBrush(Color.FromArgb(HighlightBandAlpha, colorConfig.ActiveSpectrumColor.Color)))
            {
                foreach (Peak peak in peaks)
                {
                    if (peak == null || !(peak.FWHM > 0.0) || double.IsNaN(peak.FWHM))
                    {
                        continue;
                    }
                    int x1 = this.PeakX((double)peak.Channel - peak.FWHM / 2.0);
                    int x2 = this.PeakX((double)peak.Channel + peak.FWHM / 2.0);
                    if (x2 < x1)
                    {
                        int t = x1; x1 = x2; x2 = t;
                    }
                    // Узкий пик на сжатой шкале — не уже одного столбика:
                    // полоса нулевой ширины не показала бы ничего.
                    if (x2 == x1)
                    {
                        x2 = x1 + 1;
                    }
                    g.FillRectangle(brush, x1, 0, x2 - x1, this.height);
                }
            }
        }

        /// <summary>
        /// (`A255`) ТРЕУГОЛЬНАЯ МЕТКА над вершиной каждого выделенного пика —
        /// остриём вниз, в ту же точку, куда упирается линия пика
        /// (<see cref="PeakTopY"/>). Вершина у самого верха поля — метка
        /// прижимается к верху и накрывает её: метка, ушедшая за край, не
        /// выделение.
        ///
        /// Заливка — цвет линий пиков (<see cref="ColorConfig.PeakLineColor"/>):
        /// метка принадлежит тому же пику, что и его линия. Обводка — цвет
        /// спектра (<see cref="ColorConfig.ActiveSpectrumColor"/>): он контрастен
        /// полю на любой теме по выбору человека, и метка остаётся видна, даже
        /// если цвет линий пиков к полю близок.
        /// </summary>
        void ShowHighlightedPeakMarkers(Graphics g, EnergySpectrum spectrum)
        {
            IList<Peak> peaks = this.highlightedPeaks;
            if (peaks == null || spectrum == null || this.energyCalibration == null)
            {
                return;
            }
            ColorConfig colorConfig = this.globalConfigManager.GlobalConfig.ColorConfig;
            double[] fsaNet = this.FsaNetSpectrum;
            using (Brush fill = new SolidBrush(colorConfig.PeakLineColor.Color))
            using (Pen outline = new Pen(colorConfig.ActiveSpectrumColor.Color))
            {
                foreach (Peak peak in peaks)
                {
                    if (peak == null || peak.Channel < 0 || peak.Channel >= spectrum.DrawingSpectrum.Length)
                    {
                        continue;
                    }
                    int px = this.PeakX((double)peak.Channel);
                    if (px <= this.left)
                    {
                        continue;
                    }
                    int tip = this.PeakTopY(peak, spectrum, fsaNet) - HighlightMarkerGap;
                    int top = tip - HighlightMarkerHeight;
                    if (top < 0)
                    {
                        top = 0;
                        tip = HighlightMarkerHeight;
                    }
                    Point[] points = new Point[]
                    {
                        new Point(px - HighlightMarkerHalfWidth, top),
                        new Point(px + HighlightMarkerHalfWidth, top),
                        new Point(px, tip)
                    };
                    g.FillPolygon(fill, points);
                    g.DrawPolygon(outline, points);
                }
            }
        }

        // Token: 0x060004C3 RID: 1219 RVA: 0x0001B334 File Offset: 0x00019534
        NuclideDefinitionManager nuclideManager;

        /// <summary>
        /// ШИРИНА ПАНЕЛИ ЗНАЧЕНИЙ КУРСОРА, ПИКСЕЛИ — и ЕДИНСТВЕННОЕ МЕСТО, ГДЕ
        /// ЭТО ЧИСЛО ЖИВЁТ (`A128`).
        /// </summary>
        /// <remarks>
        /// ⛔ Прежде оно было литералом местной переменной
        /// <c>table_width_origin</c> внутри <see cref="ShowCursorValues"/> и
        /// оттуда уходило в <c>ShowFsaTable</c>. Достать его снаружи было
        /// нельзя ни ссылкой, ни отражением, и у сторожа
        /// <c>FsaQualityRowProbe</c> лежала СВОЯ КОПИЯ. Две копии одного числа
        /// расходятся молча, а от этой ширины зависит порог `A127` — сколько
        /// знаков хвоста строки качества помещается и попадает ли туда пометка
        /// «· старая матрица». Мерить порог по чужой ширине значит не мерить
        /// его вовсе.
        ///
        /// ⚠ <c>static readonly</c>, а НЕ <c>const</c>: значение константы
        /// вкомпилируется в пробу, и разойтись копии смогут снова — на этот раз
        /// между свежим приложением и пробой, собранной вчера. Поле читается в
        /// работе, поэтому такого зазора нет.
        ///
        /// ⚠ Число не изменилось: было 230, осталось 230. Отрисовка обязана
        /// совпасть попиксельно, и это проверено, а не заявлено.
        /// </remarks>
        public static readonly int CursorPanelWidth = 230;

        void ShowCursorValues(Graphics g)
        {
            // ⛔ `f`, а НЕ `n` (решение Amber 05.09.2026, `A244`): формат `n…`
            //    несёт разделитель разрядов ДАЖЕ на инвариантной культуре
            //    («1,234.50»), а группировки разрядов не должно быть вовсе.
            //    Культура у каждой печати ниже названа явно — панель под
            //    курсором рисуется и из потока, культуру которого никто не
            //    подменял, и «1,5» вместо «1.5» там появлялось молча.
            string intFormat = "f0";
            string floatFormat = "f2";
            string preciseFloatFormat = "f4";
            double fg_time = this.activeResultData.EnergySpectrum.EffectiveLiveTime;
            double bg_time = this.backgroundEnergySpectrum?.EffectiveLiveTime ?? 0.0;
            int[] fg_spectrum = this.energySpectrum.Spectrum;
            int[] bg_spectrum = this.backgroundEnergySpectrum != null 
                ? this.backgroundEnergySpectrum.Spectrum
                : null;

            // These panels are drawn directly onto the chart, so WinForms does
            // not autoscale their rectangles when the control moves to another
            // monitor. Keep the 96-DPI layout unchanged and scale its geometry
            // with the chart font on higher-DPI displays.
            double scale = Math.Max(this.DeviceDpi / 96.0, this.Font.Height / 14.0);
            int Px(int units) => (int)Math.Round(units * scale, MidpointRounding.AwayFromZero);
            int PairWidth(string label, string value) =>
                (int)Math.Ceiling(g.MeasureString(label, this.Font).Width + g.MeasureString(value, this.Font).Width) + Px(20);

            bool inRange = this.energySpectrum.NumberOfChannels > Math.Max(this.selectionStart, this.selectionEnd);
            bool isRegionSelected = inRange && this.selectionStart != -1 && this.selectionEnd != -1;
            bool showChannel = inRange && this.validCursor && this.cursorChannel >= 0
                && this.cursorChannel < this.energySpectrum.NumberOfChannels;
            int channel_table_width = Px(EnergySpectrumView.CursorPanelWidth);
            int region_table_width = channel_table_width;
            if (isRegionSelected)
            {
                this.EnsureSelectionAnalytics();
            }
            string selectedFwhmText = null;
            string selectedCentroidText = null;
            if (isRegionSelected && this.selectionFWHM > 0.0)
            {
                selectedFwhmText = (this.selectionFWHM * 100.0).ToString(floatFormat, CultureInfo.InvariantCulture) + Resources.PercentCharacter +
                    " (" + this.selectionFWHMinkev.ToString(floatFormat, CultureInfo.InvariantCulture) + " " + Resources.kev + ", " + this.selectionFullWidth.ToString(floatFormat, CultureInfo.InvariantCulture) + " " + Resources.ChartChannelShort + ")";
                selectedCentroidText = this.selectionCentroidkeV.ToString(floatFormat, CultureInfo.InvariantCulture) + " " + Resources.kev +
                    " (" + this.selectionCentroidCh.ToString(floatFormat, CultureInfo.InvariantCulture) + " " + Resources.ChartChannelShort + ")";
                region_table_width = Math.Max(region_table_width,
                    PairWidth(Resources.ChartHeaderFWHM, selectedFwhmText));
                region_table_width = Math.Max(region_table_width,
                    PairWidth(Resources.Centroid, selectedCentroidText));
            }
            double spanFrom = 0.0, spanTo = 0.0;
            int spanFirst = -1, spanLast = -1;
            bool cursorSpan = showChannel && this.TryCursorSpan(out spanFrom, out spanTo, out spanFirst, out spanLast);
            string cursorEnergyText = null;
            if (showChannel)
            {
                double cursorEnergy = this.energyCalibration.ChannelToEnergy(this.cursorChannel);
                cursorEnergyText = cursorSpan
                    ? this.energyCalibration.ChannelToEnergy(spanFirst).ToString(floatFormat, CultureInfo.InvariantCulture) + " - "
                      + this.energyCalibration.ChannelToEnergy(spanLast).ToString(floatFormat, CultureInfo.InvariantCulture)
                    : cursorEnergy.ToString(floatFormat, CultureInfo.InvariantCulture);
                channel_table_width = Math.Max(channel_table_width,
                    PairWidth(Resources.ChartHeaderEnergy, cursorEnergyText));
            }
            int channel_table_x_pos;
            int region_table_x_pos;
            int panelGap = Px(10);
            int bothPanelsWidth = channel_table_width + region_table_width + Px(40);
            bool stackPanels = isRegionSelected && this.width < bothPanelsWidth;
            if (stackPanels)
            {
                region_table_x_pos = this.left + panelGap;
                channel_table_x_pos = region_table_x_pos;
            }
            else if (this.cursorX < base.Width - bothPanelsWidth)
            {
                region_table_x_pos = this.left + this.width - region_table_width - panelGap;
                channel_table_x_pos = isRegionSelected 
                    ? region_table_x_pos - channel_table_width - panelGap
                    : region_table_x_pos;
            }
            else
            {
                region_table_x_pos = this.left + Px(10);
                channel_table_x_pos = isRegionSelected
                    ? region_table_x_pos + region_table_width + panelGap
                    : region_table_x_pos;
            }
            int table_y_pos = Px(10);
            this.ResetCursorPanelBounds(channel_table_x_pos - Px(3), table_y_pos - Px(3));
            ColorConfig colorConfig = this.globalConfigManager.GlobalConfig.ColorConfig;
            if (showChannel)
            {
                // single channel tooltip
                using (Pen pen = new Pen(colorConfig.CursorColor.Color))
                {
                    pen.DashStyle = DashStyle.Dash;
                    int num4;
                    if (this.horizontalUnit == HorizontalUnit.Channel)
                    {
                        num4 = (int)((double)this.cursorChannel * this.horizontalScale) + this.scrollX + this.left;
                    }
                    else
                    {
                        double num5 = this.energyCalibration.ChannelToEnergy((double)this.cursorChannel);
                        num4 = (int)((num5 - this.energyViewOffset) * this.pixelPerEnergy * this.horizontalScale) + this.scrollX + this.left;
                    }
                    g.DrawLine(pen, num4, 0, num4, this.height);
                    this.EnsureCursorNuclidePeak();
                    if (this.nuclideCursorPeak != null)
                    {
                        using (Pen pen2 = new Pen(colorConfig.PeakFigureColor.Color))
                        using (Brush brush = new SolidBrush(colorConfig.PeakFigureColor.Color))
                        using (Brush brush2 = new SolidBrush(colorConfig.PeakBackgroundColor.Color))
                        {
                            this.DrawPeakFlag(g, this.nuclideCursorPeak, this.cursorX, 2, pen2, brush, brush2);
                        }
                    }
                }
                // (прототип 26.10.2026, решение Amber «Диапазон и сумма группы»)
                // столбец под курсором сжат — панель показывает его каналы и их
                // сумму с теми же долями, что у столбца; иначе один канал, как прежде
                double adjBgChannelCounts = 0.0;
                if (bg_spectrum != null && bg_time > 0)
                {
                    int bgChannelIndex;
                    if (this.backgroundEnergyCalibration.Equals(this.baseEnergyCalibration))
                    {
                        bgChannelIndex = this.cursorChannel;
                    }
                    else
                    {
                        bgChannelIndex = NearestChannel(PolynomialEnergyCalibration.ChannelOf(this.backgroundEnergyCalibration, this.baseEnergyCalibration.ChannelToEnergy((double)this.cursorChannel), this.backgroundEnergySpectrum.NumberOfChannels));
                    }
                    if (cursorSpan)
                    {
                        double bgFrom, bgTo;
                        this.PixelSpan(this.cursorX, this.backgroundEnergySpectrum, this.backgroundEnergyCalibration, true, out bgFrom, out bgTo);
                        adjBgChannelCounts = OverlapSum(bg_spectrum, bgFrom, bgTo) * fg_time / bg_time;
                    }
                    else if (bgChannelIndex >= 0 && bgChannelIndex < this.backgroundNumberOfChannels)
                    {
                        adjBgChannelCounts = bg_spectrum[bgChannelIndex];
                        adjBgChannelCounts *= fg_time / bg_time;
                    }
                }
                // ⛔ (`AMBER299`, решение Amber 05.11.2026 вопросником, дословно: «Постоянная высота,
                // «—» (Рекомендую)») При наличии фона высота одна: 16 — «Фоновых имп», 16 — «Проба /
                // фон, %», 16 — (`AMBER245`) слова к проценту. Высота от значения в канале заставляла
                // прыгать на 32 px строку статуса FSA под панелью, пока ведут курсор по графику; при
                // нулевом фоне в канале строка стоит с прочерком, поэтому и пустой полосы нет.
                int table_heigth = Px(62);
                if (bg_spectrum != null)
                {
                    table_heigth += Px(48);
                }
                g.FillRectangle(Brushes.DarkGray, channel_table_x_pos, table_y_pos, channel_table_width, table_heigth);
                g.FillRectangle(Brushes.White, channel_table_x_pos - Px(3), table_y_pos - Px(3), channel_table_width, table_heigth);
                g.DrawRectangle(Pens.Black, channel_table_x_pos - Px(3), table_y_pos - Px(3), channel_table_width, table_heigth);
                this.RegisterCursorPanel(channel_table_x_pos - Px(3), table_y_pos - Px(3), table_heigth);
                Rectangle r = new Rectangle(channel_table_x_pos + Px(5), table_y_pos + Px(4), channel_table_width - Px(12), Px(32));
                g.DrawString(Resources.ChartHeaderChannel, this.Font, Brushes.Black, r);
                string channelText = cursorSpan
                    ? spanFirst.ToString(intFormat, CultureInfo.InvariantCulture) + " - " + spanLast.ToString(intFormat, CultureInfo.InvariantCulture)
                    : this.cursorChannel.ToString(intFormat, CultureInfo.InvariantCulture);
                g.DrawString(channelText, this.Font, Brushes.Black, r, this.farFormat);
                r.Y += Px(16);
                g.DrawString(Resources.ChartHeaderEnergy, this.Font, Brushes.Black, r);
                g.DrawString(cursorEnergyText, this.Font, Brushes.Black, r, this.farFormat);
                r.Y += Px(22);
                g.DrawLine(Pens.LightGray, r.Left, r.Top - Px(6), r.Right, r.Top - Px(6));
                double channelGrossCounts = cursorSpan
                    ? OverlapSum(fg_spectrum, spanFrom, spanTo)
                    : fg_spectrum[this.cursorChannel];
                g.DrawString(Resources.ChartHeaderGrossCounts, this.Font, Brushes.Black, r);
                g.DrawString(channelGrossCounts.ToString(floatFormat, CultureInfo.InvariantCulture), this.Font, Brushes.Black, r, this.farFormat);
                if (bg_spectrum != null)
                {
                    r.Y += Px(16);
                    g.DrawString(Resources.ChartHeaderBGCounts, this.Font, Brushes.Black, r);
                    g.DrawString(adjBgChannelCounts.ToString(floatFormat, CultureInfo.InvariantCulture), this.Font, Brushes.Black, r, this.farFormat);
                    r.Y += Px(16);
                    // Фона в канале нет — отношения нет: прочерк без знака процента.
                    string channelRatio = adjBgChannelCounts != 0.0
                        ? ((double)channelGrossCounts / adjBgChannelCounts * 100.0).ToString(floatFormat, CultureInfo.InvariantCulture) + Resources.PercentCharacter
                        : "\u2014";
                    g.DrawString(Resources.ChartHeaderCountBGRatio, this.Font, Brushes.Black, r);
                    g.DrawString(channelRatio, this.Font, Brushes.Black, r, this.farFormat);
                    // (`AMBER245`) «99059.45 %» без слов читается как ошибка —
                    // слова стоят строкой под числом (место зарезервировано выше).
                    r.Y += Px(16);
                    g.DrawString(Resources.ChartHeaderCountBGRatioHint, this.Font, Brushes.DarkSlateGray, r, this.centerFormat);
                }
                if (stackPanels) table_y_pos += table_heigth + panelGap;
            }
            if (isRegionSelected)
            {
                SelectionAnalytics selection = this.selectionAnalytics;
                if (selection == null || !selection.HasSelection)
                {
                    return;
                }

                int start_channel = selection.StartChannel;
                int end_channel = selection.EndChannel;
                double start_energy = selection.StartEnergy;
                double end_energy = selection.EndEnergy;
                double gross_counts = selection.GrossCounts;
                double adj_bg_counts = selection.AdjBgCounts;
                double peak_counts = selection.PeakCounts;
                double net_counts = selection.NetCounts;
                double net_counts_err = selection.NetCountsErr;
                double net_cps = selection.NetCps;
                double net_cps_err = selection.NetCpsErr;
                double Lc = selection.Lc;
                double Lu = selection.Lu;
                double Ld = selection.Ld;
                // ⚠ ПРОТОТИП П236 (решение Amber 06.10.2026, п. 1: «Это убрать: панель
                // выделения на графике уже считает Бк без всякой ROI…»): активность с
                // панели выделения СНЯТА. Ноль здесь гасит и подпись линии, и момент,
                // и три строки Бк — все они стоят за условием `activity > 0.0`; счёт
                // (NetCounts, Lc, Ld), ПШПВ и центроид остаются. Вычисление
                // активности в `SelectionAnalytics` пока живо (его читает проба).
                double activity = 0.0;
                double activityError = selection.ActivityError;
                double activityUpperLimit = selection.ActivityUpperLimit;
                double activityByMass = selection.ActivityByMass;
                double activityByMassError = selection.ActivityByMassError;
                double activityByMassUpperLimit = selection.ActivityByMassUpperLimit;
                double activityByVolume = selection.ActivityByVolume;
                double activityByVolumeError = selection.ActivityByVolumeError;
                double activityByVolumeUpperLimit = selection.ActivityByVolumeUpperLimit;

                int infopanel_height = 104;
                if (this.selectionFWHM > 0.0)
                {
                    infopanel_height += 46;
                }
                // (`AMBER198`) Без строки Lq — на 16 px меньше в обеих ветках;
                // «≥» — как у отрисовки ниже, где при net = Lc идёт ветка без Lu.
                if (Lc > 0 && net_counts < Lc) {
                    infopanel_height += 72;
                }
                if (Lc > 0 && net_counts >= Lc)
                {
                    infopanel_height += 56;
                }
                if (adj_bg_counts > 0)
                {
                    // 48 — «Фоновых имп», «Проба / фон, %» и «Имп/с над фоном»;
                    // ещё 16 — (`AMBER245`) слова к проценту под ними.
                    infopanel_height += 64;
                }
                // (`A195`, 06.09.2026) Тем же условием, что и отрисовка числа ниже
                // (`Lc > 0 && selectionFWHM > 0 && activity > 0`): без `Lc > 0`
                // при Lc = 0 (фон есть, но в выделении у него нет отсчётов) 54 px
                // резервировались, а число не рисовалось — пустое место.
                if (Lc > 0 && this.selectionFWHM > 0.0 && activity > 0.0)
                {
                    infopanel_height += 54;
                }
                // ⛔ (`AMBER2`, задача Amber 08.09.2026, консоль со снимком)
                // ПОДПИСЬ ВЫХОДИТ НА ПАНЕЛЬ ТОЛЬКО ВМЕСТЕ С ЧИСЛОМ. Ни строки
                // «Activity Bq: no K», ни слов отказа, ни подписи при них на
                // панели больше нет: «при выделении пика информация, указанная
                // в выделении, не нужна» — объём назван вопросником того же
                // дня, ТОЛЬКО КОГДА ЧИСЛА НЕТ.
                //
                // Условие — ТО ЖЕ ТРОЙНОЕ, что у отрисовки самих беккерелей
                // ниже (`Lc > 0 && selectionFWHM > 0 && activity > 0`), слово в
                // слово. Разойтись им нельзя: подпись, показанная без числа,
                // это ровно тот блок, который снимается, а место, занятое без
                // отрисовки, — пустая полоса внизу панели (`A195`).
                //
                // ⚠ Отказ по-прежнему СЧИТАЕТСЯ (`SelectionAnalytics.ActivityRefusal`)
                // и по-прежнему судится `BqActivityProbe`: он остаётся причиной,
                // по которой числа нет, и служит внутренним признаком. Снята
                // только его ПЕЧАТЬ на панели.
                bool activityLabelShown = !string.IsNullOrEmpty(selection.ActivityLabel)
                                          && Lc > 0 && this.selectionFWHM > 0.0
                                          && activity > 0.0;
                // ⛔ КЛЕЙМА `ПАНЕЛЬ:` НИЖЕ ЧИТАЕТ СТОРОЖ (`A273`,
                // `tools/check_selection_panel_height.py`). Каждое слагаемое высоты,
                // зависящее от подписи и отказа, названо, и ровно тот же набор имён
                // обязан стоять в мерке `SelectionPanelProbeG10`. Слагаемое, добавленное
                // сюда без клейма или без пары в пробе, делает сторожа красным: 06.09.2026
                // проба полдня отвергала ВЕРНУЮ отрисовку на сцене со спором подписи
                // (`G1S16_Th228_P5`) ровно потому, что слагаемого «спор» у неё не было.
                if (activityLabelShown)
                {
                    infopanel_height += 16; // ПАНЕЛЬ: подпись
                    if (selection.ActivityRivals > 0)
                    {
                        infopanel_height += 16; // ПАНЕЛЬ: спор
                    }
                    // (`AMBER207`, решение Amber 06.10.2026) Слагаемого «суммирование»
                    // больше нет: строка поправки снята с панели, см. отрисовку ниже.
                    if (!string.IsNullOrEmpty(selection.ActivityMoment))
                    {
                        infopanel_height += 16; // ПАНЕЛЬ: момент (`AMBER148`)
                    }
                }
                // ⛔ (`AMBER2`) СЛАГАЕМЫХ «отказ» И «отступ» БОЛЬШЕ НЕТ, и это
                // не упрощение, а половина задачи. «Отказ» резервировал место
                // под строку «Activity Bq: no K» и перенос слов отказа —
                // рисовать их больше нечего. «Отступ» в 6 px закрывал случай
                // «подпись при Lc = 0», который теперь невозможен: подпись
                // выходит только при `Lc > 0`, а там 6 px уже сидят внутри
                // 88/72. Оба имени сняты и из `SelectionPanelProbeG10`, и из
                // сторожа `tools/check_selection_panel_height.py` — договор
                // клейм судит НАБОРЫ ИМЁН, и оставленное здесь имя без пары
                // сделало бы сторожа красным.
                g.FillRectangle(Brushes.DarkGray, region_table_x_pos, table_y_pos, region_table_width, Px(infopanel_height));
                g.FillRectangle(Brushes.White, region_table_x_pos - Px(3), table_y_pos - Px(3), region_table_width, Px(infopanel_height));
                g.DrawRectangle(Pens.Black, region_table_x_pos - Px(3), table_y_pos - Px(3), region_table_width, Px(infopanel_height));
                this.RegisterCursorPanel(region_table_x_pos - Px(3), table_y_pos - Px(3), Px(infopanel_height));
                Rectangle r2 = new Rectangle(region_table_x_pos + Px(5), table_y_pos + Px(4), region_table_width - Px(12), Px(32));
                g.DrawString(Resources.ChartHeaderSelection, this.Font, Brushes.Black, r2);
                r2.Y += Px(22);
                g.DrawLine(Pens.LightGray, r2.Left, r2.Top - Px(6), r2.Right, r2.Top - Px(6));
                g.DrawString(Resources.ChartHeaderChannel, this.Font, Brushes.Black, r2);
                g.DrawString(start_channel.ToString(intFormat, CultureInfo.InvariantCulture) + " - " + end_channel.ToString(intFormat, CultureInfo.InvariantCulture), this.Font, Brushes.Black, r2, this.farFormat);
                r2.Y += Px(16);
                g.DrawString(Resources.ChartHeaderEnergy, this.Font, Brushes.Black, r2);
                g.DrawString(start_energy.ToString(floatFormat, CultureInfo.InvariantCulture) + " - " + end_energy.ToString(floatFormat, CultureInfo.InvariantCulture), this.Font, Brushes.Black, r2, this.farFormat);
                r2.Y += Px(22);
                g.DrawLine(Pens.LightGray, r2.Left, r2.Top - Px(6), r2.Right, r2.Top - Px(6));
                g.DrawString(Resources.ChartHeaderGrossCounts, this.Font, Brushes.Black, r2);
                g.DrawString(gross_counts.ToString(floatFormat, CultureInfo.InvariantCulture), this.Font, Brushes.Black, r2, this.farFormat);
                if (adj_bg_counts != 0.0)
                {
                    r2.Y += Px(16);
                    g.DrawString(Resources.ChartHeaderBGCounts, this.Font, Brushes.Black, r2);
                    g.DrawString(adj_bg_counts.ToString(floatFormat, CultureInfo.InvariantCulture), this.Font, Brushes.Black, r2, this.farFormat);
                    r2.Y += Px(16);
                    g.DrawString(Resources.ChartHeaderCountBGRatio, this.Font, Brushes.Black, r2);
                    double bg_ratio = gross_counts / adj_bg_counts * 100.0;
                    g.DrawString(bg_ratio.ToString(floatFormat, CultureInfo.InvariantCulture) + Resources.PercentCharacter, this.Font, Brushes.Black, r2, this.farFormat);
                    // (`AMBER245`) Слова к «Проба / фон, %» — строкой под числом,
                    // место зарезервировано в `adj_bg_counts > 0`.
                    r2.Y += Px(16);
                    g.DrawString(Resources.ChartHeaderCountBGRatioHint, this.Font, Brushes.DarkSlateGray, r2, this.centerFormat);
                    r2.Y += Px(16);
                    g.DrawString(Resources.ChartHeaderNetCps, this.Font, Brushes.Black, r2);
                    if (net_cps_err != 0.0)
                    {
                        g.DrawString(net_cps.ToString(preciseFloatFormat, CultureInfo.InvariantCulture) + " " + Resources.PlusMinus + net_cps_err.ToString(preciseFloatFormat, CultureInfo.InvariantCulture), this.Font, Brushes.Black, r2, this.farFormat);
                    }
                    else
                    {
                        g.DrawString(net_cps.ToString(preciseFloatFormat, CultureInfo.InvariantCulture), this.Font, Brushes.Black, r2, this.farFormat);
                    }
                    r2.Y += Px(16);
                    g.DrawString(Resources.ChartHeaderNetCounts, this.Font, Brushes.Black, r2);
                    if (net_counts_err != 0.0)
                    {
                        g.DrawString(net_counts.ToString(floatFormat, CultureInfo.InvariantCulture) + " " + Resources.PlusMinus + net_counts_err.ToString(floatFormat, CultureInfo.InvariantCulture), this.Font, Brushes.Black, r2, this.farFormat);
                    }
                    else
                    {
                        g.DrawString(net_counts.ToString(floatFormat, CultureInfo.InvariantCulture), this.Font, Brushes.Black, r2, this.farFormat);
                    }
                } 
                else
                {
                    r2.Y += Px(16);
                    g.DrawString(Resources.ChartHeaderCPS, this.Font, Brushes.Black, r2);
                    g.DrawString(net_cps.ToString(preciseFloatFormat, CultureInfo.InvariantCulture), this.Font, Brushes.Black, r2, this.farFormat);
                }
                r2.Y += Px(22);
                if (Lc > 0)
                {
                    g.DrawLine(Pens.LightGray, r2.Left, r2.Top - Px(6), r2.Right, r2.Top - Px(6));
                    // `AMBER241`(14): по Карри «обнаружено» — только СТРОГО выше Lc; равенство — нет.
                    if (net_counts <= Lc)
                    {
                        g.DrawString(Resources.NotDetected, this.Font, Brushes.DarkRed, r2, this.centerFormat);
                    } else if (net_counts > Lc && net_counts < Ld)
                    {
                        g.DrawString(Resources.DetectedWithUncertain, this.Font, Brushes.DarkOrange, r2, this.centerFormat);
                    } else
                    {
                        g.DrawString(Resources.Detected, this.Font, Brushes.DarkGreen, r2, this.centerFormat);
                    }
                    r2.Y += Px(16);
                    g.DrawString(Resources.Lc_counts, this.Font, Brushes.Black, r2);
                    g.DrawString(Lc.ToString(floatFormat, CultureInfo.InvariantCulture), this.Font, Brushes.Black, r2, this.farFormat);
                    r2.Y += Px(16);
                    if (net_counts < Lc)
                    {
                        g.DrawString(Resources.Lu_counts, this.Font, Brushes.Black, r2);
                        g.DrawString(Lu.ToString(floatFormat, CultureInfo.InvariantCulture), this.Font, Brushes.Black, r2, this.farFormat);
                        r2.Y += Px(16);
                    }
                    string confidencelevel_str = ConfidenceLevel.GetSingleSideLevel(this.globalConfigManager.GlobalConfig.ChartViewConfig.ConfidenceLevel);
                    g.DrawString(Resources.Ld_counts + " (" + confidencelevel_str + ")", this.Font, Brushes.Black, r2);
                    g.DrawString(Ld.ToString(floatFormat, CultureInfo.InvariantCulture), this.Font, Brushes.Black, r2, this.farFormat);
                    r2.Y += Px(16);
                    // (`AMBER198`, решение Amber 05.10.2026 «Убрать Lq с панели»)
                    // Строки «Lq counts» здесь больше нет.
                }

                // (05.09.2026) Подпись, спор и отказ рисуются и при Lc = 0: без
                // фонового спектра Lc не считается, а отказ «фона нет» стоит именно
                // там. Раньше весь блок лежал внутри `if (Lc > 0)`, и без фона панель
                // про активность молчала. Число (ниже) по-прежнему только при Lc > 0.

                // ⛔ S96. Беккерели ниже посчитаны по ВЫХОДУ ОДНОЙ ЛИНИИ, и
                // выбрал эту линию поиск пиков по одной близости энергии.
                // Без этих строк человек видит число и не видит допущения,
                // на котором оно стоит.
                //
                // (`A33`, указание Amber 01.09.2026) Стоит ВЫШЕ активностей,
                // которые объясняет, и занимает СТРОКУ ЦЕЛИКОМ, по центру:
                // подпись «from line:» слева и значение справа читались как
                // ещё одна пара «величина — число», хотя это заголовок к
                // трём строкам под ним, а не измерение.
                if (activityLabelShown)
                {
                    g.DrawString(selection.ActivityLabel + " " +
                                 selection.ActivityLineKev.ToString(floatFormat, CultureInfo.InvariantCulture) + " " +
                                 Resources.kev + ", " +
                                 // Не "f2" (до `A244` — "n2"): у подписи вроде «Pu-238» выход
                                 // 0.0009 %, и округление до сотых показало
                                 // бы «0.00 %» — то есть спрятало бы ровно
                                 // тот случай, ради которого строка и
                                 // заведена (S96: такая подпись даёт
                                 // показанные 1.5·10^9 Бк).
                                 selection.ActivityIntensity.ToString("g4", CultureInfo.InvariantCulture) +
                                 Resources.PercentCharacter,
                                 this.Font, Brushes.Black, r2, this.centerFormat);
                    r2.Y += Px(16);

                    // (`AMBER207`, решение Amber 06.10.2026 вопросником: «Обе
                    // строки, поправка в числе остаётся») Строки суммирования
                    // («Поправка на каскадное суммирование ×…» / «Без поправки…»)
                    // на панели больше нет: длинная, она не влезала в 16 px,
                    // переносилась на три строки и налезала на строку момента.
                    // Поправка (`AMBER133`) по-прежнему входит в K выше, а
                    // `ActivitySummingNote` считается — его судит `RoiSummingProbeP167`.

                    if (selection.ActivityRivals > 0)
                    {
                        g.DrawString(string.Format(CultureInfo.InvariantCulture,
                                                   Resources.ActivityLabelDisputed,
                                                   selection.ActivityRivals,
                                                   selection.ActivityRivalFactor),
                                     this.Font, Brushes.DarkOrange, r2, this.centerFormat);
                        r2.Y += Px(16);
                    }

                    // (`AMBER148`) Момент, к которому отнесены беккерели ниже:
                    // «среднее за набор» или «на дату отбора … ×множитель».
                    if (!string.IsNullOrEmpty(selection.ActivityMoment))
                    {
                        g.DrawString(selection.ActivityMoment, this.Font, Brushes.DarkSlateGray, r2, this.centerFormat);
                        r2.Y += Px(16);
                    }
                }

                if (Lc > 0 && this.selectionFWHM > 0.0 && activity > 0.0)
                {
                    if (net_counts < Lc)
                    {
                        Brush brush = Brushes.DarkRed;
                        g.DrawString(Resources.Activity + " " + Resources.Bq + ":", this.Font, brush, r2);
                        g.DrawString("< " + activityUpperLimit.ToString(floatFormat, CultureInfo.InvariantCulture),
                            this.Font, brush, r2, this.farFormat);
                        r2.Y += Px(16);

                        g.DrawString(Resources.Activity + " " + Resources.Bqkg + ":", this.Font, brush, r2);
                        g.DrawString("< " + activityByMassUpperLimit.ToString(floatFormat, CultureInfo.InvariantCulture),
                        this.Font, brush, r2, this.farFormat);
                        r2.Y += Px(16);

                        g.DrawString(Resources.Activity + " " + Resources.Bql + ":", this.Font, brush, r2);
                        g.DrawString("< " + activityByVolumeUpperLimit.ToString(floatFormat, CultureInfo.InvariantCulture),
                            this.Font, brush, r2, this.farFormat);
                        r2.Y += Px(16);
                    } 
                    else
                    {
                        Brush brush = Brushes.Black;
                        g.DrawString(Resources.Activity + " " + Resources.Bq + ":", this.Font, brush, r2);
                        g.DrawString(activity.ToString(floatFormat, CultureInfo.InvariantCulture) + " " + Resources.PlusMinus + activityError.ToString(floatFormat, CultureInfo.InvariantCulture),
                            this.Font, brush, r2, this.farFormat);
                        r2.Y += Px(16);

                        g.DrawString(Resources.Activity + " " + Resources.Bqkg + ":", this.Font, brush, r2);
                        g.DrawString(activityByMass.ToString(floatFormat, CultureInfo.InvariantCulture) + " " + Resources.PlusMinus + activityByMassError.ToString(floatFormat, CultureInfo.InvariantCulture),
                        this.Font, brush, r2, this.farFormat);
                        r2.Y += Px(16);

                        g.DrawString(Resources.Activity + " " + Resources.Bql + ":", this.Font, brush, r2);
                        g.DrawString(activityByVolume.ToString(floatFormat, CultureInfo.InvariantCulture) + " " + Resources.PlusMinus + activityByVolumeError.ToString(floatFormat, CultureInfo.InvariantCulture),
                            this.Font, brush, r2, this.farFormat);
                        r2.Y += Px(16);
                    }
                }

                // ⛔ (`AMBER2`) ЗДЕСЬ СТОЯЛ ОТКАЗ — строка «Activity Bq: no K»
                // и слова причины. Снят по задаче Amber 08.09.2026 вместе с
                // подписью при нём. `Resources.ResultNoCoefficient` (то самое
                // «no K») НЕ УДАЛЁН из ресурсов: его зовёт ещё
                // `MeasurementResultManager.cs`, и удаление обесточило бы окно
                // результатов. Шесть строк причин (`Activity*Refused`) тоже
                // остались: их по-прежнему кладёт `RefuseActivity` и по-прежнему
                // судит `BqActivityProbe` — снята печать, а не расчёт.

                // Отступ 6 px перед блоком ПШПВ — только при `Lc > 0`, где он и
                // зарезервирован (внутри 88/72). Прежнее `|| activityLabelShown`
                // закрывало подпись при Lc = 0; такой подписи больше не бывает.
                if (Lc > 0)
                {
                    r2.Y += Px(6);
                }
                if (this.selectionFWHM > 0.0)
                {
                    g.DrawLine(Pens.LightGray, r2.Left, r2.Top - Px(6), r2.Right, r2.Top - Px(6));
                    g.DrawString(Resources.ChartHeaderPeakCounts, this.Font, Brushes.Black, r2);
                    g.DrawString(peak_counts.ToString(floatFormat, CultureInfo.InvariantCulture), this.Font, Brushes.Black, r2, this.farFormat);
                    r2.Y += Px(16);
                    g.DrawString(Resources.ChartHeaderFWHM, this.Font, Brushes.Black, r2);
                    g.DrawString(selectedFwhmText, this.Font, Brushes.Black, r2, this.farFormat);
                    r2.Y += Px(16);
                    //g.DrawString(Resources._2Sigma, this.Font, Brushes.Black, r2);
                    //g.DrawString((this.selectionFullWidth).ToString() + " " + Resources.ChartChannelShort,
                    //    this.Font, Brushes.Black, r2, this.farFormat);
                    //r2.Y += Px(16);
                    g.DrawString(Resources.Centroid, this.Font, Brushes.Black, r2);
                    g.DrawString(selectedCentroidText, this.Font, Brushes.Black, r2, this.farFormat);

                }
            }

            // Состав разложения — одной таблицей под левой панелью курсора.
            this.ShowFsaTable(g, Math.Max(channel_table_width, region_table_width));
            this.ShowBackgroundRefusal(g, Math.Max(channel_table_width, region_table_width));
        }

        double Log10(double x)
        {
            if (x <= 0.0) return 0.0;
            return Math.Log10(x);
        }

        double Pow(double x)
        {
            if (x <= 0.0) return 0.0;
            return Math.Pow(x, 1.0 / pownum);
        }

        // Token: 0x060004C4 RID: 1220 RVA: 0x0001BD50 File Offset: 0x00019F50
        void EnergySpectrumView_SizeChanged(object sender, EventArgs e)
        {
            if (this.resultDataList == null)
            {
                return;
            }
            this.RecalcChartParameters();
            this.EnsureViewData();
            this.RefreshViewportData();
            this.RecalcScrollBar();
            // (П259, 14.10.2026) Режим «Fit» держит спектр во всю ширину и при
            // смене размера поля — окна, соседней панели дока, разворота. Прежде
            // масштаб оставался прежним: сузили окно — правая часть спектра
            // уходила под прокрутку (Th-232 в окне 974 px: видно до 1300 кэВ из
            // 2800), расширили — справа пустое поле. Подгоняется ТОЛЬКО пока
            // человек сам не менял масштаб и не прокручивал с последней подгонки:
            // его увеличение смена размера не трогает.
            // ⛔ (П271, 14.10.2026) И только пока поле графика ЕСТЬ. При
            // сворачивании главного окна DockPanelSuite (`DockingMdi`) отдаёт
            // документу размер 0×0: подгонка в поле отрицательной ширины давала
            // ОТРИЦАТЕЛЬНЫЙ масштаб, `hScrollBar1.Maximum` < 0, и полоса с
            // `RecalcScrollBar` перебрасывали `Value` друг другу без конца —
            // `StackOverflowException`, процесс падал мгновенно, без окна, со
            // всем несохранённым и с идущим набором. Масштаб прежней подгонки
            // остаётся и совпадает с `lastFitHorizontalScale` — развернули окно,
            // и эта же ветка впишет спектр в настоящее поле.
            if (this.horizontalMagnification == HorizontalMagnification.Fit
                && this.horizontalScale == this.lastFitHorizontalScale
                && this.hScrollBar1.Value == 0
                && this.FitFieldWidth() > 0)
            {
                this.FitHorizontalScale();
                return;
            }
            base.Invalidate();
        }

        /// <summary>
        /// (П259) Масштаб, поставленный последней подгонкой во всю ширину
        /// (<see cref="FitHorizontalScale"/>, <see cref="SetDefaultHorizontalScale"/>).
        /// Совпадает с текущим — человек масштаб с тех пор не менял, и смена
        /// размера поля вправе подогнать его заново. NaN — подгонки не было.
        /// </summary>
        double lastFitHorizontalScale = double.NaN;

        /// <summary>
        /// (П271) Ширина поля, в которую подгонка вписывает спектр, пикселей: окно без
        /// левой шкалы, вертикальной полосы и зазора. Ноль и меньше — поля нет (окно
        /// свёрнуто, панель сжата в нитку): подгонять некуда, масштаб из такой ширины
        /// выходит отрицательным.
        /// </summary>
        int FitFieldWidth()
        {
            return base.Width - this.left - this.vScrollBar1.Width - 4;
        }

        /// <summary>
        /// (П271) Подгонка заказана, а поля нет: масштаб не трогается, но помечается
        /// подгонкой, и первая смена размера на настоящее поле
        /// (<see cref="EnergySpectrumView_SizeChanged"/>) впишет спектр. Так приходит
        /// документ, открытый при свёрнутом окне.
        /// </summary>
        void DeferFitUntilFieldExists()
        {
            this.lastFitHorizontalScale = this.horizontalScale;
            if (this.hScrollBar1.Minimum <= 0 && this.hScrollBar1.Maximum >= 0)
            {
                this.hScrollBar1.Value = 0;
            }
        }

        // Token: 0x060004C5 RID: 1221 RVA: 0x0001BD6C File Offset: 0x00019F6C
        public void RecalcChartParameters()
        {
            EnergyCalibration calibration = this.energyCalibration;
            if (calibration == null)
                return;
            if (calibration.GetType() == typeof(NonlinearEnergyCalibration))
                throw new InvalidOperationException(Resources.ERRDeviceCalibrationUnsupported);

            double[] coefficients = (calibration as PolynomialEnergyCalibration)?.Coefficients;
            double offset = coefficients != null && coefficients.Length >= 2
                ? coefficients[0]
                : calibration.ChannelToEnergy(0.0);
            double step = coefficients != null && coefficients.Length >= 2 ? coefficients[1] : 0.0;
            if (!(step > 0.0) || double.IsInfinity(1.0 / step) || double.IsInfinity(step))
                step = calibration.ChannelToEnergy(1.0) - offset;

            double scale = 1.0 / step;
            this.pixelPerEnergy = scale > 0.0 && !double.IsInfinity(scale) ? scale : 1.0;
            this.energyViewOffset = !double.IsNaN(offset) && !double.IsInfinity(offset) ? offset : 0.0;
        }

        // Token: 0x060004C6 RID: 1222 RVA: 0x0001BDBC File Offset: 0x00019FBC
        void hScrollBar1_ValueChanged(object sender, EventArgs e)
        {
            this.RefreshViewportData();
            base.Invalidate();
        }

        // Token: 0x060004C7 RID: 1223 RVA: 0x0001BDD0 File Offset: 0x00019FD0
        void vScrollBar1_ValueChanged(object sender, EventArgs e)
        {
            base.Invalidate();
        }

        // Token: 0x060004C8 RID: 1224 RVA: 0x0001BDD8 File Offset: 0x00019FD8
        void EnergySpectrumView_MouseMove(object sender, MouseEventArgs e)
        {
            int x = e.X;
            if (this.cursorX != x)
            {
                this.cursorX = x;
                this.lastCursorX = x;
                int num = this.cursorChannel;
                if (this.horizontalUnit == HorizontalUnit.Energy)
                {
                    double num2 = (double)(this.cursorX - this.left - this.scrollX) / this.horizontalScale;
                    this.cursorEnergy = num2 / this.pixelPerEnergy + this.energyViewOffset;
                    this.cursorChannel = NearestChannel(PolynomialEnergyCalibration.ChannelOf(this.energyCalibration, this.cursorEnergy, this.energySpectrum.NumberOfChannels));
                }
                else
                {
                    this.cursorChannel = NearestChannel((double)(this.cursorX - this.left - this.scrollX) / this.horizontalScale);
                    this.cursorEnergy = this.energyCalibration.ChannelToEnergy((double)this.CursorChannel);
                }

                if (this.selectionDragging && this.cursorChannel >= 0 && this.cursorChannel <= this.energySpectrum.NumberOfChannels - 1)
                {
                    this.selectionEnd = this.cursorChannel;
                    this.selectionEndEnergy = this.cursorEnergy;
                    this.InvalidateSelectionAnalytics();
                }
                if (num != this.cursorChannel)
                {
                    this.nuclideCursorPeakDirty = true;
                    base.Invalidate();
                }
            }
        }

        // Token: 0x060004C9 RID: 1225 RVA: 0x0001BF1C File Offset: 0x0001A11C
        void EnergySpectrumView_MouseLeave(object sender, EventArgs e)
        {
            if (this.contextMenuOpening)
            {
                this.contextMenuOpening = false;
            }
            else
            {
                this.cursorX = -1;
                this.nuclideCursorPeakDirty = true;
            }
            base.Invalidate();
        }

        // Token: 0x060004CA RID: 1226 RVA: 0x0001BF44 File Offset: 0x0001A144
        public void ShowLastCursorPosition()
        {
            this.cursorX = this.lastCursorX;
            this.nuclideCursorPeakDirty = true;
            this.Refresh();
        }

        // Token: 0x060004CB RID: 1227 RVA: 0x0001BF58 File Offset: 0x0001A158
        void EnergySpectrumView_MouseDown(object sender, MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left)
            {
                int x = e.X;
                double num = this.cursorEnergy;
                int num2 = this.cursorChannel;
                if (x >= this.left && num2 >= 0 && num2 <= this.energySpectrum.NumberOfChannels - 1)
                {
                    if (this.selectionStart != -1 && (Control.ModifierKeys & Keys.Shift) == Keys.Shift)
                    {
                        this.selectionEnd = num2;
                        this.selectionEndEnergy = num;
                        this.InvalidateSelectionAnalytics();
                    }
                    else
                    {
                        this.selectionStart = num2;
                        this.selectionEnd = num2;
                        this.selectionStartEnergy = num;
                        this.selectionEndEnergy = num;
                        this.InvalidateSelectionAnalytics();
                    }
                    this.selectionDragging = true;
                    base.Invalidate();
                    // (`AMBER280`) Событие `ChannelPickuped` снято: его слушала одна
                    // «Многоточечная калибровка» окна прибора («Выбрать канал»), снятая
                    // решением Amber («Во вкладке убрать функциональность калибровки и
                    // оставить только данные»). Пик калибровки спектра — `PeakPickuped`.
                }
                else
                {
                    this.selectionStart = -1;
                    this.InvalidateSelectionAnalytics();
                    base.Invalidate();
                }
            }
            else if (e.Button == MouseButtons.Right)
            {
                this.contextMenuOpening = true;
            }
        }

        // Token: 0x060004CC RID: 1228 RVA: 0x0001C058 File Offset: 0x0001A258
        void EnergySpectrumView_MouseUp(object sender, MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left)
            {
                this.selectionDragging = false;
                this.EnsureSelectionAnalytics();
                if (this.PeakPickuped != null && this.selectionFWHM > 0)
                {
                    this.PeakPickuped(this, new PeakPickupedEventArgs((int)Math.Round(this.selectionCentroidCh),
                        this.selectionCentroidkeV,
                        this.selectionFullWidth,
                        this.SelectionStart,
                        this.SelectionEnd));
                }
                return;
            }
            MouseButtons button = e.Button;
        }

        /// <summary>
        /// (`AMBER276`, 29.10.2026) Пик калибровки по ДИАПАЗОНУ каналов — той же
        /// арифметикой, что выделение мышью (<see cref="EnsureSelectionAnalytics"/>:
        /// показанный спектр — за вычетом фона, нормированный или чистый FSA, — центроид
        /// и FWHM выделения), и с теми же числами, что несёт <see cref="PeakPickuped"/>.
        /// Нужен второму входу единой калибровки — пункту «Добавить в калибровку» таблицы
        /// найденных пиков: Amber 29.10.2026, дословно, о нём — «обрати внимание на форму
        /// поиска пиков»; выбранный там пик идёт в ту же таблицу и с той же подгонкой,
        /// что щелчок по спектру. Выделение на графике не меняется: прежнее
        /// восстанавливается. <c>null</c> — ширину в диапазоне не измерить.
        /// </summary>
        internal PeakPickupedEventArgs PeakPickupFor(int startChannel, int endChannel)
        {
            if (this.energySpectrum == null)
            {
                return null;
            }
            int keepStart = this.selectionStart;
            int keepEnd = this.selectionEnd;
            try
            {
                this.selectionStart = Math.Max(0, Math.Min(startChannel, this.energySpectrum.NumberOfChannels - 1));
                this.selectionEnd = Math.Max(0, Math.Min(endChannel, this.energySpectrum.NumberOfChannels - 1));
                this.InvalidateSelectionAnalytics();
                this.EnsureSelectionAnalytics();
                if (!(this.selectionFWHM > 0))
                {
                    return null;
                }
                return new PeakPickupedEventArgs((int)Math.Round(this.selectionCentroidCh),
                    this.selectionCentroidkeV,
                    this.selectionFullWidth,
                    this.selectionStart,
                    this.selectionEnd);
            }
            finally
            {
                this.selectionStart = keepStart;
                this.selectionEnd = keepEnd;
                this.InvalidateSelectionAnalytics();
            }
        }

        // Token: 0x060004CD RID: 1229 RVA: 0x0001C080 File Offset: 0x0001A280
        void button1_Click(object sender, EventArgs e)
        {
            double num = this.verticalScale;
            int value = this.vScrollBar1.Value;
            this.verticalScale += 0.1;
            this.RecalcScrollBar();
            int num2 = base.Height - this.bottom - this.hScrollBar1.Height;
            double num3 = (double)value + (double)num2 / 2.0;
            double num4 = num3 * this.verticalScale / num;
            int num5 = (int)(num4 - (double)num2 / 2.0);
            if (num5 < this.vScrollBar1.Minimum)
            {
                num5 = this.vScrollBar1.Minimum;
            }
            if (num5 > this.vScrollBar1.Maximum)
            {
                num5 = this.vScrollBar1.Maximum;
            }
            this.vScrollBar1.Value = num5;
            base.Invalidate();
        }

        // Token: 0x060004CE RID: 1230 RVA: 0x0001C15C File Offset: 0x0001A35C
        void button2_Click(object sender, EventArgs e)
        {
            double num = this.verticalScale;
            int value = this.vScrollBar1.Value;
            this.verticalScale -= 0.1;
            if (this.verticalScale < 1.0)
            {
                this.verticalScale = 1.0;
            }
            this.RecalcScrollBar();
            int num2 = base.Height - this.bottom - this.hScrollBar1.Height;
            double num3 = (double)value + (double)num2 / 2.0;
            double num4 = num3 * this.verticalScale / num;
            int num5 = (int)(num4 - (double)num2 / 2.0);
            if (num5 < this.vScrollBar1.Minimum)
            {
                num5 = this.vScrollBar1.Minimum;
            }
            if (num5 > this.vScrollBar1.Maximum)
            {
                num5 = this.vScrollBar1.Maximum;
            }
            this.vScrollBar1.Value = num5;
            base.Invalidate();
        }


        public void zoom(decimal zoomvalue)
        {
            if (this.resultDataList == null)
            {
                return;
            }
            this.EnsureViewData();
            double num = this.horizontalScale;
            int value = this.hScrollBar1.Value;
            this.horizontalScale = (double)zoomvalue;
            int num3 = value;
            int num4 = base.Width - this.left - this.vScrollBar1.Width;
            switch (this.globalConfigManager.GlobalConfig.ChartViewConfig.MagnificationReference)
            {
                case MagnificationReference.Left:
                    {
                        double num5 = (double)value;
                        double num6 = num5 * this.horizontalScale / num;
                        num3 = (int)num6;
                        break;
                    }
                case MagnificationReference.Center:
                    {
                        double num7 = (double)value + (double)num4 / 2.0;
                        double num8 = num7 * this.horizontalScale / num;
                        num3 = (int)(num8 - (double)num4 / 2.0);
                        break;
                    }
                case MagnificationReference.Right:
                    {
                        double num9 = (double)value + (double)num4;
                        double num10 = num9 * this.horizontalScale / num;
                        num3 = (int)(num10 - (double)num4);
                        break;
                    }
            }
            if (num3 < this.hScrollBar1.Minimum)
            {
                num3 = this.hScrollBar1.Minimum;
            }
            if (num3 > this.hScrollBar1.Maximum)
            {
                num3 = this.hScrollBar1.Maximum;
            }
            this.hScrollBar1.Value = num3;
            this.RefreshViewportData();
            base.Invalidate();
        }

        internal static string ScreenshotFileName(Form owner)
        {
            DocEnergySpectrum document = owner as DocEnergySpectrum ?? (owner as MainForm)?.ActiveDocument;
            string title = document?.Text.Trim('*', ' ');
            return string.IsNullOrEmpty(title) ? "spectrum" : title;
        }

        public void takeScreenshot()
        {
            using (SaveFileDialog dialog = new SaveFileDialog())
            {
                // ⚠ `A12`. Заголовок и фильтр были зашиты по-английски.
                dialog.Title = Resources.ScreenshotDialogTitle;
                dialog.Filter = Resources.PNGFileFilter;
                dialog.FilterIndex = 1;
                dialog.RestoreDirectory = true;
                Form owner = this.FindForm();
                dialog.FileName = ScreenshotFileName(owner);
                dialog.DefaultExt = "png";
                if (dialog.ShowDialog(owner) == DialogResult.OK)
                {
                    try
                    {
                        // (`AMBER201`, мелочь 6.13) Кадр освобождается сразу, а не сборщиком.
                        using (Bitmap bitmap = new Bitmap(base.Width - this.vScrollBar1.Width, base.Height - this.hScrollBar1.Height))
                        {
                            base.DrawToBitmap(bitmap, new Rectangle(0, 0, base.Width - this.vScrollBar1.Width, base.Height - this.hScrollBar1.Height));
                            bitmap.Save(dialog.FileName);
                        }
                    }
                    catch (Exception ex)
                    {
                        // ⛔ `A12`. Было `MessageBox.Show("Error while saving
                        // file")` — без причины, без имени файла и мимо
                        // ресурсов. Человеку нечего было ни прочитать, ни
                        // назвать. Образец рядом: `MainForm` при отказе
                        // записи спектра печатает `ERRFileSaveFailure` с
                        // именем файла и текстом ошибки — тем же ресурсом
                        // говорит и снимок графика.
                        MessageBox.Show(
                            string.Format(Resources.ERRFileSaveFailure, dialog.FileName, ex.Message),
                            Resources.ErrorDialogTitle, MessageBoxButtons.OK, MessageBoxIcon.Exclamation);
                    }
                }
            }
        }

        // Token: 0x060004D3 RID: 1235 RVA: 0x0001C674 File Offset: 0x0001A874
        public void ZoominSelectedRegion()
        {
            if (this.selectionStart == -1)
            {
                return;
            }
            this.EnsureViewData();
            if (this.width <= 0)
            {
                // (П271) Поля нет — масштаб из него вышел бы отрицательным (см. `FitHorizontalScale`).
                return;
            }
            int startRegion;
            int endRegion;
            if (this.selectionStart < this.selectionEnd)
            {
                startRegion = this.selectionStart;
                endRegion = this.selectionEnd;
            }
            else
            {
                startRegion = this.selectionEnd;
                endRegion = this.selectionStart;
            }
            this.horizontalScale = (double)this.width / ((double)(endRegion - startRegion) * 1.2);
            if (this.horizontalScale > 10.0)
            {
                this.horizontalScale = 10.0;
            }
            if (ActionEvent != null) ActionEvent(this, new EnergySpectrumActionEventArgs(true, (decimal)this.horizontalScale));
            int maxPos = this.CalcMaximumXValue() + 5;
            this.hScrollBar1.Maximum = maxPos;
            int currPos = (int)(CalcXValue((int)((endRegion + startRegion) / 2.0)) - this.width / 2.0); //5651
            if (currPos < 0)
            {
                currPos = 0;
            }
            if (currPos > maxPos)
            {
                currPos = maxPos;
            }
            this.hScrollBar1.Value = currPos;
            this.RefreshViewportData();
            base.Invalidate();
        }

        // Token: 0x060004D4 RID: 1236 RVA: 0x0001C788 File Offset: 0x0001A988
        public void FitHorizontalScale()
        {
            if (this.resultDataList == null)
            {
                return;
            }
            this.EnsureViewData();
            int num = this.FitFieldWidth();
            if (num <= 0)
            {
                // ⛔ (П271) Поля нет — отрицательный масштаб зацикливал полосу прокрутки
                // (`StackOverflowException`, см. `EnergySpectrumView_SizeChanged`).
                this.DeferFitUntilFieldExists();
                return;
            }
            this.horizontalScale = (double)num / (this.energyCalibration.ChannelToEnergy((double)this.numberOfChannels) * this.pixelPerEnergy + 20.0);
            if (ActionEvent != null) ActionEvent(this, new EnergySpectrumActionEventArgs(true, (decimal)this.horizontalScale));
            // ПОСЛЕ уведомления: поле масштаба документа может вернуть число
            // обратно в `zoom` (см. `DocEnergySpectrum.View_ActionEvent`).
            this.lastFitHorizontalScale = this.horizontalScale;
            int maximum = this.CalcMaximumXValue() + 5;
            this.hScrollBar1.Maximum = maximum;
            this.hScrollBar1.Value = 0;
            this.RefreshViewportData();
            base.Invalidate();
        }

        public double PowNum
        {
            get { return this.pownum; }
            set { this.pownum = value; }
        }

        public void SetScale11()
        {
            if (this.resultDataList == null)
            {
                return;
            }
            this.EnsureViewData();
            int num = base.Width - this.left - this.vScrollBar1.Width;
            this.horizontalScale = 1.0;
            if (ActionEvent != null) ActionEvent(this, new EnergySpectrumActionEventArgs(true, (decimal)this.horizontalScale));
            int maximum = this.CalcMaximumXValue() + 5;
            this.hScrollBar1.Maximum = maximum;
            this.hScrollBar1.Value = 0;
            this.RefreshViewportData();
            base.Invalidate();
        }

        // Token: 0x060004D5 RID: 1237 RVA: 0x0001C828 File Offset: 0x0001AA28
        public void SetDefaultHorizontalScale()
        {
            if (this.resultDataList == null)
            {
                return;
            }
            this.EnsureViewData();
            int num = this.FitFieldWidth();
            if (num <= 0
                && this.globalConfigManager.GlobalConfig.ChartViewConfig.DefaultHorizontalMagnification != HorizontalMagnification.Equal)
            {
                // ⛔ (П271) Подгонка без поля (документ открыт при свёрнутом окне) — как в
                // `FitHorizontalScale`: масштаб не трогается, подгонка ждёт поля.
                this.DeferFitUntilFieldExists();
                return;
            }

            if (this.globalConfigManager.GlobalConfig.ChartViewConfig.DefaultHorizontalMagnification == HorizontalMagnification.Equal)
            {
                this.horizontalScale = this.globalConfigManager.GlobalConfig.ChartViewConfig.HorizontalScale;
            }
            else
            {
                this.horizontalScale = (double)num / (this.energyCalibration.ChannelToEnergy((double)this.numberOfChannels) * this.pixelPerEnergy + 20.0);
                int maximum = this.CalcMaximumXValue() + 5;
                this.hScrollBar1.Maximum = maximum;
                this.hScrollBar1.Value = 0;
            }
            if (ActionEvent != null) ActionEvent(this, new EnergySpectrumActionEventArgs(true, (decimal)this.horizontalScale));
            // (П259) Подгонка во всю ширину запоминается ПОСЛЕ уведомления — см.
            // `FitHorizontalScale`; масштаб «Equal» подгонкой не считается.
            this.lastFitHorizontalScale =
                this.globalConfigManager.GlobalConfig.ChartViewConfig.DefaultHorizontalMagnification == HorizontalMagnification.Equal
                    ? double.NaN
                    : this.horizontalScale;
            this.RefreshViewportData();
            base.Invalidate();
        }


        // Token: 0x040001E9 RID: 489
        GlobalConfigManager globalConfigManager;

        // Token: 0x040001F6 RID: 502
        List<ResultData> resultDataList;

        // Token: 0x040001F7 RID: 503
        int activeResultDataIndex;

        // Token: 0x040001F8 RID: 504
        ResultData activeResultData;

        // Token: 0x040001F9 RID: 505
        EnergySpectrum energySpectrum;

        // Token: 0x040001FA RID: 506
        EnergySpectrum backgroundEnergySpectrum;

        EnergySpectrum substractedEnergySpectrum;

        EnergySpectrum continuumEnergySpectrum;

        /// <summary>
        /// (`AMBER328`, находка Н2) Почему в режиме «континуум» континуума нет — или
        /// null. Ставит <c>CalculateDataForSpecificModes</c>, рисует
        /// <see cref="ShowBackgroundRefusal"/>.
        /// </summary>
        string continuumRefusal;
        string backgroundCalibrationRefusal;

        /// <summary>Причина, по которой континуум не построен (null — построен или режим другой).</summary>
        public string ContinuumRefusal
        {
            get
            {
                return this.backgroundMode == BackgroundMode.ShowContinuum ? this.continuumRefusal : null;
            }
        }

        /// <summary>
        /// (`AMBER328`, находка Н2) Отказ континуума — тем же видом и на том же месте,
        /// что строка отказа FSA (<c>DrawFsaStatus</c>): панель под значениями курсора.
        /// </summary>
        void ShowBackgroundRefusal(Graphics g, int width)
        {
            string text = this.ContinuumRefusal;
            if (this.backgroundMode == BackgroundMode.Visible || this.backgroundMode == BackgroundMode.Substract
                || this.backgroundMode == BackgroundMode.NormalizeByEfficiency)
                text = this.backgroundCalibrationRefusal;
            if (!string.IsNullOrEmpty(text))
            {
                this.DrawStatusPanel(g, this.cursorPanelLeft, this.cursorPanelBottom + 6, width, text);
            }
        }

        List<PeakEnergySpectrumInfo> peakEnergySpectrum = new List<PeakEnergySpectrumInfo>();

        EnergySpectrum normByEffBgEnergySpectrum;

        EnergySpectrum normByEffEnergySpectrum;


        // Token: 0x040001FC RID: 508
        EnergyCalibration energyCalibration;

        // Token: 0x040001FD RID: 509
        EnergyCalibration backgroundEnergyCalibration;

        // Token: 0x040001FE RID: 510
        EnergyCalibration baseEnergyCalibration;

        // Token: 0x040001FF RID: 511
        double horizontalScale = 1.0;

        // Token: 0x04000200 RID: 512
        double verticalScale = 1.0;

        // Token: 0x04000201 RID: 513
        int left = 40;

        // Token: 0x04000202 RID: 514
        int bottom = 16;

        bool CtrlKeyPressed = false;

        // Token: 0x04000203 RID: 515
        BackgroundMode backgroundMode;

        // Token: 0x04000204 RID: 516
        DrawingMode drawingMode = DrawingMode.Normal;

        // Token: 0x04000205 RID: 517
        HorizontalUnit horizontalUnit = HorizontalUnit.Energy;

        // Token: 0x04000206 RID: 518
        VerticalUnit verticalUnit;

        // Token: 0x04000207 RID: 519
        ChartType chartType = ChartType.LineChart;

        // Token: 0x04000208 RID: 520
        VerticalScaleType verticalScaleType = VerticalScaleType.LogarithmicScale;

        // Token: 0x04000209 RID: 521
        VerticalFittingMode fittingMode = VerticalFittingMode.MinMax;

        HorizontalMagnification horizontalMagnification = HorizontalMagnification.Equal;

        // Token: 0x0400020A RID: 522
        SmoothingMethod smoothingMethod;

        // Token: 0x0400020B RID: 523
        PeakMode peakMode;

        /// <summary>(`A255`) Выделенные пики таблицы поиска; null — выбора нет. См. <see cref="HighlightedPeaks"/>.</summary>
        IList<Peak> highlightedPeaks;

        // Token: 0x0400020C RID: 524
        StringFormat farFormat;

        StringFormat centerFormat;

        // Token: 0x0400020D RID: 525
        double pixelPerEnergy = 0.4;

        // Token: 0x0400020E RID: 526
        double energyViewOffset;

        // Token: 0x0400020F RID: 527
        int selectionStart = -1;

        // Token: 0x04000210 RID: 528
        int selectionEnd = -1;

        // Token: 0x04000211 RID: 529
        double selectionFWHM;

        double selectionFullWidth;

        double selectionCentroidCh;

        double selectionCentroidkeV;

        double selectionFWHMinkev;

        // Token: 0x04000212 RID: 530
        int cursorX = -1;

        // Token: 0x04000213 RID: 531
        int lastCursorX;

        // Token: 0x04000214 RID: 532
        int cursorChannel;

        // Token: 0x04000215 RID: 533
        double cursorEnergy;

        // Token: 0x04000216 RID: 534
        double selectionStartEnergy;

        // Token: 0x04000217 RID: 535
        double selectionEndEnergy;

        // Token: 0x04000219 RID: 537
        static Image logoImage;

        class PeakEnergySpectrumInfo
        {
            public PeakEnergySpectrumInfo(int[] peakSpectrum, int minChannel, int maxChannel, Color peakColor)
            {
                double[] values = new double[peakSpectrum.Length];
                for (int i = 0; i < peakSpectrum.Length; i++)
                {
                    values[i] = peakSpectrum[i];
                }

                this.PeakSpectrum = values;
                // Без сглаживания рисуется ровно PeakSpectrum, поэтому копия не
                // нужна: DrawingPeakSpectrum нигде не правится на месте, его
                // только ПЕРЕПРИСВАИВАЕТ ApplySmoothingToDrawingData, и там
                // PeakSpectrum и так клонируется перед SMA2/WMA2. Клон здесь
                // стоил лишний double[NumberOfChannels] на каждый пик.
                this.DrawingPeakSpectrum = values;
                this.MinChannel = minChannel;
                this.MaxChannel = maxChannel;
                this.PeakColor = peakColor;
            }

            public double[] PeakSpectrum { get; private set; }

            public double[] DrawingPeakSpectrum { get; set; }

            public int MinChannel { get; private set; }

            public int MaxChannel { get; private set; }

            public Color PeakColor { get; private set; }
        }

        class SelectionAnalytics
        {
            public bool HasSelection { get; set; }

            public int StartChannel { get; set; }

            public int EndChannel { get; set; }

            public double StartEnergy { get; set; }

            public double EndEnergy { get; set; }

            public EnergyResolutionResult FwhmResult { get; set; }

            public double SelectionFWHM { get; set; } = -1.0;

            public double SelectionFullWidth { get; set; }

            public double SelectionCentroidCh { get; set; }

            public double SelectionCentroidkeV { get; set; }

            public double SelectionFWHMinkev { get; set; }

            public double FgCounts { get; set; }

            public double BgCounts { get; set; }

            public double AdjBgCounts { get; set; }

            public double GrossCounts { get; set; }

            public double PeakCounts { get; set; }

            public double NetCounts { get; set; }

            public double NetCountsErr { get; set; }

            public double NetCps { get; set; }

            public double NetCpsErr { get; set; }

            public double Lc { get; set; }

            public double Lu { get; set; }

            public double Ld { get; set; }

            public double Activity { get; set; }

            public double ActivityError { get; set; }

            public double ActivityUpperLimit { get; set; }

            public double ActivityByMass { get; set; }

            public double ActivityByMassError { get; set; }

            public double ActivityByMassUpperLimit { get; set; }

            public double ActivityByVolume { get; set; }

            public double ActivityByVolumeError { get; set; }

            public double ActivityByVolumeUpperLimit { get; set; }

            /// <summary>
            /// (S96) ПО КАКОЙ ПОДПИСИ посчитаны беккерели: имя линии, её
            /// энергия и выход. Активность выделения считается как
            /// A = N·100/(ε(E)·I%), где I% — выход ТОГО нуклида, которого
            /// поставил <see cref="PeakDetector"/>; неверная подпись даёт не
            /// отказ, а ДРУГОЕ ЧИСЛО, и до 25.08.2026 сказать об этом было
            /// некому — панель показывала беккерели, не называя ни имени, ни
            /// линии. Измерено по корпусу (понятная часть, 81 спектр): у 336
            /// из 678 пиков, по которым панель показала бы число, в тот же пик
            /// попадает ЕЩЁ ОДНА видимая линия библиотеки, и подмена подписи на
            /// ближайшую из них двигает беккерели медианно в 3.7 раза (в 2 и
            /// более раз у 71 % таких пиков).
            /// </summary>
            public string ActivityLabel { get; set; }

            /// <summary>
            /// (`AMBER133`, П167) Что сделано с каскадным суммированием у
            /// беккерелей выделения: применённый множитель или причина, почему
            /// его нет; null — у линии нет каскада, говорить не о чем.
            /// </summary>
            public string ActivitySummingNote { get; set; }

            /// <summary>
            /// (`AMBER148`, П192) К какому моменту отнесены беккерели выделения:
            /// «среднее за набор» либо «на дату отбора … ×множитель» — строка
            /// панели под подписью линии. Null — числа нет, говорить не о чем.
            /// </summary>
            public string ActivityMoment { get; set; }

            /// <summary>
            /// (`AMBER148`) Множитель от средней за набор к дате отбора, вошедший
            /// в беккерели выделения; 1 — без поправки.
            /// </summary>
            public double ActivityDecayFactor { get; set; } = 1.0;

            public double ActivityLineKev { get; set; }

            public double ActivityIntensity { get; set; }

            /// <summary>
            /// (S96) Соперники подписи — видимые линии той же библиотеки,
            /// попадающие в тот же пик (в пределах половины ПШПВ выделения).
            /// Ноль — соперников нет.
            /// </summary>
            public int ActivityRivals { get; set; }

            /// <summary>
            /// (S96) Во сколько раз разъедутся беккерели, если подпись
            /// достанется худшему из соперников: max(I/I', I'/I).
            /// </summary>
            public double ActivityRivalFactor { get; set; }

            /// <summary>
            /// (S96) Почему беккерели НЕ посчитаны, хотя пик подписан и кривая
            /// есть. Пусто — считались либо не запрашивались.
            /// </summary>
            public string ActivityRefusal { get; set; }
        }

        // Token: 0x0400021A RID: 538
        int numberOfChannels;

        public bool dirty = false;

        // Token: 0x0400021B RID: 539
        int backgroundNumberOfChannels;

        // Token: 0x0400021C RID: 540
        int height;

        // Token: 0x0400021D RID: 541
        int width;

        // Token: 0x0400021E RID: 542
        int scrollX;

        // Token: 0x0400021F RID: 543
        int scrollY;

        // Token: 0x04000220 RID: 544
        double scrollBaseY;

        // Token: 0x04000221 RID: 545
        bool validCursor;

        // Token: 0x04000222 RID: 546
        int totalMaxChannel;

        // Token: 0x04000223 RID: 547
        int minChannel;

        // Token: 0x04000224 RID: 548
        int maxChannel;

        // Token: 0x04000225 RID: 549
        double maxValue;

        // Token: 0x04000226 RID: 550
        double minValue;

        // Token: 0x04000227 RID: 551
        double maxValueLog;

        double maxValuePow;

        // Token: 0x04000228 RID: 552
        double minValueLog;

        double minValuePow;

        // Token: 0x04000229 RID: 553
        double totalMaxValue;

        // Token: 0x0400022A RID: 554
        double totalMinValue;

        // Token: 0x0400022B RID: 555
        double totalMaxValueLog;

        double totalMaxValuePow;

        // Token: 0x0400022C RID: 556
        double totalMinValueLog;

        double totalMinValuePow;

        // Token: 0x0400022D RID: 557
        double valueRange;

        // Token: 0x0400022E RID: 558
        double valueRangeLog;

        double valueRangePow;

        // Token: 0x0400022F RID: 559
        bool measureDrawingTime = false;

        // Token: 0x04000230 RID: 560
        Stopwatch stopwatch = new Stopwatch();

        // Token: 0x04000231 RID: 561
        int stopwatchY = 10;

        // Token: 0x04000232 RID: 562
        bool contextMenuOpening;

        // Token: 0x04000233 RID: 563
        bool selectionDragging;

        double pownum = 4;

        bool preparedViewDataDirty = true;

        bool viewportDataDirty = true;

        bool nuclideCursorPeakDirty = true;

        Peak nuclideCursorPeak;

        bool selectionAnalyticsDirty = true;

        SelectionAnalytics selectionAnalytics;

        public delegate void PeakPickupedEventHandler(object sender, PeakPickupedEventArgs e);

        public event EventHandler<EnergySpectrumActionEventArgs> ActionEvent;
    }

    public class EnergySpectrumActionEventArgs : EventArgs
    {
        private bool needUpdateScale;
        private decimal newScaleValue;

        public bool NeedUpdateScale
        {
            get { return this.needUpdateScale; }
        }

        public decimal NewScaleValue
        {
            get { return this.newScaleValue; }
        }

        public EnergySpectrumActionEventArgs(bool needUpdate, decimal newScalevalue)
        {
            this.needUpdateScale = needUpdate;
            this.newScaleValue = newScalevalue;
        }
    }
}
