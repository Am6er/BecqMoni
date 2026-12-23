namespace BecquerelMonitor
{
    // Token: 0x0200011F RID: 287
    public class ChartViewConfig : ExtensibleConfigSection
    {
        // Token: 0x170003F8 RID: 1016
        // (get) Token: 0x06000F51 RID: 3921 RVA: 0x00056F30 File Offset: 0x00055130
        // (set) Token: 0x06000F52 RID: 3922 RVA: 0x00056F38 File Offset: 0x00055138
        public VerticalUnit DefaultVerticalUnit
        {
            get
            {
                return this.defaultVerticalUnit;
            }
            set
            {
                this.defaultVerticalUnit = value;
            }
        }

        // Token: 0x170003F9 RID: 1017
        // (get) Token: 0x06000F53 RID: 3923 RVA: 0x00056F44 File Offset: 0x00055144
        // (set) Token: 0x06000F54 RID: 3924 RVA: 0x00056F4C File Offset: 0x0005514C
        public VerticalScaleType DefaultVerticalScaleType
        {
            get
            {
                return this.defaultVerticalScaleType;
            }
            set
            {
                this.defaultVerticalScaleType = value;
            }
        }

        // Token: 0x170003FA RID: 1018
        // (get) Token: 0x06000F55 RID: 3925 RVA: 0x00056F58 File Offset: 0x00055158
        // (set) Token: 0x06000F56 RID: 3926 RVA: 0x00056F60 File Offset: 0x00055160
        public ChartType DefaultChartType
        {
            get
            {
                return this.defaultChartType;
            }
            set
            {
                this.defaultChartType = value;
            }
        }

        // Token: 0x170003FB RID: 1019
        // (get) Token: 0x06000F57 RID: 3927 RVA: 0x00056F6C File Offset: 0x0005516C
        // (set) Token: 0x06000F58 RID: 3928 RVA: 0x00056F74 File Offset: 0x00055174
        public VerticalFittingMode DefaultVerticalFittingMode
        {
            get
            {
                return this.defaultVerticalFittingMode;
            }
            set
            {
                this.defaultVerticalFittingMode = value;
            }
        }

        // Token: 0x170003FC RID: 1020
        // (get) Token: 0x06000F59 RID: 3929 RVA: 0x00056F80 File Offset: 0x00055180
        // (set) Token: 0x06000F5A RID: 3930 RVA: 0x00056F88 File Offset: 0x00055188
        public SmoothingMethod DefaultSmoothingMothod
        {
            get
            {
                return this.defaultSmoothingMethod;
            }
            set
            {
                this.defaultSmoothingMethod = value;
            }
        }

        // Token: 0x170003FD RID: 1021
        // (get) Token: 0x06000F5B RID: 3931 RVA: 0x00056F94 File Offset: 0x00055194
        // (set) Token: 0x06000F5C RID: 3932 RVA: 0x00056F9C File Offset: 0x0005519C
        public HorizontalUnit DefaultHorizontalUnit
        {
            get
            {
                return this.defaultHorizontalUnit;
            }
            set
            {
                this.defaultHorizontalUnit = value;
            }
        }

        // Token: 0x170003FE RID: 1022
        // (get) Token: 0x06000F5D RID: 3933 RVA: 0x00056FA8 File Offset: 0x000551A8
        // (set) Token: 0x06000F5E RID: 3934 RVA: 0x00056FB0 File Offset: 0x000551B0
        public BackgroundMode DefaultBackgroundMode
        {
            get
            {
                return this.defaultBackgroundMode;
            }
            set
            {
                // (`AMBER328`, 12.11.2026) FSA больше не режим фона «по умолчанию», а
                // глобальная галочка (<see cref="FsaModeEnabled"/>). Старый конфиг с
                // `<DefaultBackgroundMode>ShowFSA</DefaultBackgroundMode>` значил «новые
                // вкладки — сразу в FSA»: он читается как галочка FSA ВКЛ и фон
                // «Показать» под ней. Элемент `FsaModeEnabled` в файле стоит ПОСЛЕ этого
                // (порядок объявления), так что записанное новым приложением значение
                // галочки перекрывает этот перенос; старый файл его не несёт.
                if (value == BackgroundMode.ShowFSA)
                {
                    this.fsaModeEnabled = true;
                    value = BackgroundMode.Visible;
                }
                this.defaultBackgroundMode = value;
            }
        }

        /// <summary>
        /// (`AMBER328`, решение Amber 12.11.2026) Режим FSA включён ПОЛЬЗОВАТЕЛЕМ —
        /// кнопкой рядом с кнопкой пиков, на всех вкладках разом, и запоминается между
        /// запусками. Это намерение, а не показ: вкладка рисует FSA, только пока на
        /// ней включён поиск пиков (<c>DocEnergySpectrum.IsFsaShownBy</c>). Пики
        /// выключили — показ гаснет, а галочка остаётся; включили снова — FSA
        /// возвращается сам. Умолчание — выкл (как и прежнее умолчание режима фона
        /// «Показать»).
        /// </summary>
        public bool FsaModeEnabled
        {
            get
            {
                return this.fsaModeEnabled;
            }
            set
            {
                this.fsaModeEnabled = value;
            }
        }

        // Token: 0x170003FF RID: 1023
        // (get) Token: 0x06000F5F RID: 3935 RVA: 0x00056FBC File Offset: 0x000551BC
        // (set) Token: 0x06000F60 RID: 3936 RVA: 0x00056FC4 File Offset: 0x000551C4
        public PeakMode DefaultPeakMode
        {
            get
            {
                return this.defaultPeakMode;
            }
            set
            {
                this.defaultPeakMode = value;
            }
        }

        // Token: 0x17000400 RID: 1024
        // (get) Token: 0x06000F61 RID: 3937 RVA: 0x00056FD0 File Offset: 0x000551D0
        // (set) Token: 0x06000F62 RID: 3938 RVA: 0x00056FD8 File Offset: 0x000551D8
        public HorizontalMagnification DefaultHorizontalMagnification
        {
            get
            {
                return this.defaultHorizontalMagnification;
            }
            set
            {
                this.defaultHorizontalMagnification = value;
            }
        }

        // Token: 0x17000401 RID: 1025
        // (get) Token: 0x06000F63 RID: 3939 RVA: 0x00056FE4 File Offset: 0x000551E4
        // (set) Token: 0x06000F64 RID: 3940 RVA: 0x00056FEC File Offset: 0x000551EC
        public DrawingMode DefaultDrawingMode
        {
            get
            {
                return this.defaultDrawingMode;
            }
            set
            {
                this.defaultDrawingMode = value;
            }
        }

        // Token: 0x17000402 RID: 1026
        // (get) Token: 0x06000F65 RID: 3941 RVA: 0x00056FF8 File Offset: 0x000551F8
        // (set) Token: 0x06000F66 RID: 3942 RVA: 0x00057000 File Offset: 0x00055200
        public double Energy2ndCoefficientStep
        {
            get
            {
                return this.energy2ndCoefficientStep;
            }
            set
            {
                this.energy2ndCoefficientStep = value;
            }
        }

        public decimal EnergyPitch
        {
            get
            {
                return this.energyPitch;
            }
            set
            {
                this.energyPitch = value;
            }
        }

        public decimal EnergyPercent
        {
            get
            {
                return this.energyPercent;
            }
            set
            {
                this.energyPercent = value;
            }
        }

        // Token: 0x17000403 RID: 1027
        // (get) Token: 0x06000F67 RID: 3943 RVA: 0x0005700C File Offset: 0x0005520C
        // (set) Token: 0x06000F68 RID: 3944 RVA: 0x00057014 File Offset: 0x00055214
        public double EnergyCoefficientStep
        {
            get
            {
                return this.energyCoefficientStep;
            }
            set
            {
                this.energyCoefficientStep = value;
            }
        }

        // Token: 0x17000404 RID: 1028
        // (get) Token: 0x06000F69 RID: 3945 RVA: 0x00057020 File Offset: 0x00055220
        // (set) Token: 0x06000F6A RID: 3946 RVA: 0x00057028 File Offset: 0x00055228
        public double EnergyOffsetStep
        {
            get
            {
                return this.energyOffsetStep;
            }
            set
            {
                this.energyOffsetStep = value;
            }
        }

        // Token: 0x17000405 RID: 1029
        // (get) Token: 0x06000F6B RID: 3947 RVA: 0x00057034 File Offset: 0x00055234
        // (set) Token: 0x06000F6C RID: 3948 RVA: 0x0005703C File Offset: 0x0005523C
        public int NumberOfSMADataPoints
        {
            get
            {
                return this.numberOfSMADataPoints;
            }
            set
            {
                this.numberOfSMADataPoints = value;
            }
        }

        // Token: 0x17000406 RID: 1030
        // (get) Token: 0x06000F6D RID: 3949 RVA: 0x00057048 File Offset: 0x00055248
        // (set) Token: 0x06000F6E RID: 3950 RVA: 0x00057050 File Offset: 0x00055250
        public int NumberOfWMADataPoints
        {
            get
            {
                return this.numberOfWMADataPoints;
            }
            set
            {
                this.numberOfWMADataPoints = value;
            }
        }

        // Token: 0x17000407 RID: 1031
        // (get) Token: 0x06000F6F RID: 3951 RVA: 0x0005705C File Offset: 0x0005525C
        // (set) Token: 0x06000F70 RID: 3952 RVA: 0x00057064 File Offset: 0x00055264
        public int ChartRefreshCycle
        {
            get
            {
                return this.chartRefreshCycle;
            }
            set
            {
                this.chartRefreshCycle = value;
            }
        }

        // Token: 0x17000408 RID: 1032
        // (get) Token: 0x06000F71 RID: 3953 RVA: 0x00057070 File Offset: 0x00055270
        // (set) Token: 0x06000F72 RID: 3954 RVA: 0x00057078 File Offset: 0x00055278
        public MagnificationReference MagnificationReference
        {
            get
            {
                return this.magnificationReference;
            }
            set
            {
                this.magnificationReference = value;
            }
        }

        public int CountLimit
        {
            get
            {
                return this.countlimit;
            }
            set
            {
                this.countlimit = value;
            }
        }

        public bool ProgresiveSmooth
        {
            get
            {
                return this.progressiveSmooth;
            }
            set
            {
                this.progressiveSmooth = value;
            }
        }

        public double HorizontalScale
        {
            get
            {
                return this.horizontalScale;
            }
            set
            {
                this.horizontalScale = value;
            }
        }

        public double PowNum
        {
            get
            {
                return this.pownum;
            }
            set
            {
                this.pownum = value;
            }
        }

        /// <summary>
        /// Statistical limits confidence (single-sided).
        /// </summary>
        public decimal ConfidenceLevel
        {
            get
            {
                return this.confidenceLevel;
            }
            set
            {
                this.confidenceLevel = value;
            }
        }

        decimal confidenceLevel = 1.645m;

        // Token: 0x040008CC RID: 2252
        VerticalUnit defaultVerticalUnit;

        // Token: 0x040008CD RID: 2253
        VerticalScaleType defaultVerticalScaleType = VerticalScaleType.LogarithmicScale;

        // Token: 0x040008CE RID: 2254
        ChartType defaultChartType;

        // Token: 0x040008CF RID: 2255
        VerticalFittingMode defaultVerticalFittingMode = VerticalFittingMode.MinMax;

        // Token: 0x040008D0 RID: 2256
        SmoothingMethod defaultSmoothingMethod;

        // Token: 0x040008D1 RID: 2257
        HorizontalUnit defaultHorizontalUnit = HorizontalUnit.Energy;

        // Token: 0x040008D2 RID: 2258
        BackgroundMode defaultBackgroundMode;

        bool fsaModeEnabled;

        // Token: 0x040008D3 RID: 2259
        DrawingMode defaultDrawingMode = DrawingMode.Normal;

        // Token: 0x040008D4 RID: 2260
        PeakMode defaultPeakMode;

        // Token: 0x040008D5 RID: 2261
        HorizontalMagnification defaultHorizontalMagnification;

        // Token: 0x040008D6 RID: 2262
        double energy2ndCoefficientStep = 1E-05;

        // Token: 0x040008D7 RID: 2263
        double energyCoefficientStep = 0.01;

        // Token: 0x040008D8 RID: 2264
        double energyOffsetStep = 1.0;

        // Token: 0x040008D9 RID: 2265
        int numberOfSMADataPoints = 11;

        // Token: 0x040008DA RID: 2266
        int numberOfWMADataPoints = 11;

        int countlimit = 100;

        bool progressiveSmooth = false;

        // Token: 0x040008DB RID: 2267
        int chartRefreshCycle = 500;

        decimal energyPitch = 5;

        decimal energyPercent = 1;

        double horizontalScale = 1.0;

        double pownum = 4.0;

        // Token: 0x040008DC RID: 2268
        MagnificationReference magnificationReference;
    }
}
