using System;
using System.Collections.Generic;
using System.Xml.Serialization;

namespace BecquerelMonitor
{
    // Token: 0x020000FA RID: 250
    public class DeviceConfigInfo : IComparable
    {
        // Token: 0x17000327 RID: 807
        // (get) Token: 0x06000BF9 RID: 3065 RVA: 0x00048094 File Offset: 0x00046294
        // (set) Token: 0x06000BFA RID: 3066 RVA: 0x0004809C File Offset: 0x0004629C
        public string FormatVersion
        {
            get
            {
                return this.formatVersion;
            }
            set
            {
                this.formatVersion = value;
            }
        }

        // Token: 0x17000328 RID: 808
        // (get) Token: 0x06000BFB RID: 3067 RVA: 0x000480A8 File Offset: 0x000462A8
        // (set) Token: 0x06000BFC RID: 3068 RVA: 0x000480B0 File Offset: 0x000462B0
        public string Guid
        {
            get
            {
                return this.guid;
            }
            set
            {
                this.guid = value;
            }
        }

        // Token: 0x17000329 RID: 809
        // (get) Token: 0x06000BFD RID: 3069 RVA: 0x000480BC File Offset: 0x000462BC
        // (set) Token: 0x06000BFE RID: 3070 RVA: 0x000480C4 File Offset: 0x000462C4
        [XmlIgnore]
        public string Filename
        {
            get
            {
                return this.filename;
            }
            set
            {
                this.filename = value;
            }
        }

        // Token: 0x1700032A RID: 810
        // (get) Token: 0x06000BFF RID: 3071 RVA: 0x000480D0 File Offset: 0x000462D0
        // (set) Token: 0x06000C00 RID: 3072 RVA: 0x000480D8 File Offset: 0x000462D8
        [XmlIgnore]
        public string OriginalFilename
        {
            get
            {
                return this.originalFilename;
            }
            set
            {
                this.originalFilename = value;
            }
        }

        // Token: 0x1700032B RID: 811
        // (get) Token: 0x06000C01 RID: 3073 RVA: 0x000480E4 File Offset: 0x000462E4
        // (set) Token: 0x06000C02 RID: 3074 RVA: 0x000480EC File Offset: 0x000462EC
        public string Name
        {
            get
            {
                return this.name;
            }
            set
            {
                this.name = value;
            }
        }

        /// <summary>
        /// Имя прибора. Конфигурация попадает в списки выбора как есть
        /// (PickOneForm при недостающей ПШПВ-калибровке, выбор запасной
        /// конфигурации в конструкторе кривой), и без этого там стояло бы имя
        /// типа на каждой строке.
        /// </summary>
        public override string ToString()
        {
            return this.name ?? "";
        }

        // Token: 0x1700032C RID: 812
        // (get) Token: 0x06000C03 RID: 3075 RVA: 0x000480F8 File Offset: 0x000462F8
        // (set) Token: 0x06000C04 RID: 3076 RVA: 0x00048100 File Offset: 0x00046300
        public DateTime LastUpdated
        {
            get
            {
                return this.lastUpdated;
            }
            set
            {
                this.lastUpdated = value;
            }
        }

        // Token: 0x1700032D RID: 813
        // (get) Token: 0x06000C05 RID: 3077 RVA: 0x0004810C File Offset: 0x0004630C
        // (set) Token: 0x06000C06 RID: 3078 RVA: 0x00048114 File Offset: 0x00046314
        public int DefaultMeasurementTime
        {
            get
            {
                return this.defaultMeasurementTime;
            }
            set
            {
                this.defaultMeasurementTime = value;
            }
        }

        // Token: 0x1700032E RID: 814
        // (get) Token: 0x06000C07 RID: 3079 RVA: 0x00048120 File Offset: 0x00046320
        // (set) Token: 0x06000C08 RID: 3080 RVA: 0x00048128 File Offset: 0x00046328
        public double ChannelPitch
        {
            get
            {
                return this.channelPitch;
            }
            set
            {
                this.channelPitch = value;
            }
        }

        // Token: 0x1700032F RID: 815
        // (get) Token: 0x06000C09 RID: 3081 RVA: 0x00048134 File Offset: 0x00046334
        // (set) Token: 0x06000C0A RID: 3082 RVA: 0x0004813C File Offset: 0x0004633C
        public int NumberOfChannels
        {
            get
            {
                return this.numberOfChannels;
            }
            set
            {
                this.numberOfChannels = value;
            }
        }

        // Token: 0x17000330 RID: 816
        // (get) Token: 0x06000C0B RID: 3083 RVA: 0x00048148 File Offset: 0x00046348
        // (set) Token: 0x06000C0C RID: 3084 RVA: 0x00048150 File Offset: 0x00046350
        public string DeviceType
        {
            get
            {
                return this.deviceType;
            }
            set
            {
                this.deviceType = value;
            }
        }

        // Token: 0x17000331 RID: 817
        // (get) Token: 0x06000C0D RID: 3085 RVA: 0x0004815C File Offset: 0x0004635C
        // (set) Token: 0x06000C0E RID: 3086 RVA: 0x00048164 File Offset: 0x00046364
        public string ThermometerType
        {
            get
            {
                return this.thermometerType;
            }
            set
            {
                this.thermometerType = value;
            }
        }

        // Token: 0x17000332 RID: 818
        // (get) Token: 0x06000C0F RID: 3087 RVA: 0x00048170 File Offset: 0x00046370
        // (set) Token: 0x06000C10 RID: 3088 RVA: 0x00048178 File Offset: 0x00046378
        public string EnergyCalibrationType
        {
            get
            {
                return this.energyCalibrationType;
            }
            set
            {
                this.energyCalibrationType = value;
            }
        }

        // Token: 0x17000333 RID: 819
        // (get) Token: 0x06000C11 RID: 3089 RVA: 0x00048184 File Offset: 0x00046384
        // (set) Token: 0x06000C12 RID: 3090 RVA: 0x0004818C File Offset: 0x0004638C
        public CDATA Note
        {
            get
            {
                return this.note;
            }
            set
            {
                this.note = value;
            }
        }

        // Token: 0x17000334 RID: 820
        // (get) Token: 0x06000C13 RID: 3091 RVA: 0x00048198 File Offset: 0x00046398
        // (set) Token: 0x06000C14 RID: 3092 RVA: 0x000481A0 File Offset: 0x000463A0
        [XmlElement(typeof(SerialInputDeviceConfig))]
        [XmlElement(typeof(AudioInputDeviceConfig))]
        [XmlElement(typeof(AtomSpectraDeviceConfig))]
        [XmlElement(typeof(RadiaCodeDeviceConfig))]
        [XmlElement(typeof(ObsidianDeviceConfig))]
        [XmlElement(typeof(AmplitudaUsbDeviceConfig))]
        [XmlElement(typeof(AmplitudaSerialDeviceConfig))]
        [XmlElement(typeof(AtomSpectraTcpDeviceConfig))]
        public InputDeviceConfig InputDeviceConfig
        {
            get
            {
                return this.inputDeviceConfig;
            }
            set
            {
                this.inputDeviceConfig = value;
            }
        }

        // Token: 0x17000335 RID: 821
        // (get) Token: 0x06000C15 RID: 3093 RVA: 0x000481AC File Offset: 0x000463AC
        // (set) Token: 0x06000C16 RID: 3094 RVA: 0x000481B4 File Offset: 0x000463B4
        [XmlElement(typeof(BuiltinThermometerConfig))]
        [XmlElement(typeof(USBThermometerConfig))]
        public ThermometerConfig ThermometerConfig
        {
            get
            {
                return this.thermometerConfig;
            }
            set
            {
                this.thermometerConfig = value;
            }
        }

        // Token: 0x17000336 RID: 822
        // (get) Token: 0x06000C17 RID: 3095 RVA: 0x000481C0 File Offset: 0x000463C0
        // (set) Token: 0x06000C18 RID: 3096 RVA: 0x000481C8 File Offset: 0x000463C8
        [XmlElement(typeof(NonlinearEnergyCalibration))]
        [XmlElement(typeof(PolynomialEnergyCalibration))]
        public EnergyCalibration EnergyCalibration
        {
            get
            {
                return this.energyCalibration;
            }
            set
            {
                this.energyCalibration = value;
            }
        }

        // ⛔ `StabilizerConfig` СНЯТ ЦЕЛИКОМ (`AMBER280`, 29.10.2026). Amber,
        // консоль, дословно: «1. Автокалибратор - полностью удалить из
        // бекмони.» Здесь стояли опорные пики стабилизатора (`TargetPeaks`:
        // нуклид, энергия, допуск %), по которым `PeakStabilizer` раз в
        // секунду двигал шкалу спектра при галке «Автокалибровка». Сняты
        // классы `StabilizerConfig`, `TargetPeak`, `PeakStabilizer`, галка и
        // панель «Настройки автокалибратора». Старые файлы с элементом
        // `<StabilizerConfig>` (поставочные и корпусные несут его с пустым
        // `<TargetPeaks />`) читаются как прежде: незнакомый элемент
        // `XmlSerializer` пропускает молча, при пересохранении он не пишется —
        // тем же путём, что `DoseRateConfig` ниже. Поставочные
        // `config/device/*.xml` не трогаются (приказ 05.09.2026).

        // ⛔ `DoseRateConfig` СНЯТ ЦЕЛИКОМ (`AMBER18`, решение (4) Amber
        // 11.09.2026: «Снять целиком»). Здесь стояло свойство с ручными
        // точками калибровки мощности дозы; доза теперь считается от кривой
        // эффективности, выбранной на панели (`DoseRateManager`). Старые
        // файлы с элементом `<DoseRateConfig>` читаются как прежде: незнакомый
        // элемент `XmlSerializer` пропускает молча, а при пересохранении он не
        // пишется — «рудимент исчезнет» дословно. Поставочные
        // `config/device/*.xml` не трогаются (приказ 05.09.2026): 36 точек
        // `RC-103.xml` остаются на месте, их просто перестают читать.

        // Token: 0x17000339 RID: 825
        // (get) Token: 0x06000C1D RID: 3101 RVA: 0x000481FC File Offset: 0x000463FC
        // (set) Token: 0x06000C1E RID: 3102 RVA: 0x00048204 File Offset: 0x00046404
        [XmlElement(typeof(FWHMPeakDetectionMethodConfig))]
        public PeakDetectionMethodConfig PeakDetectionMethodConfig
        {
            get
            {
                return this.peakDetectionMethodConfig;
            }
            set
            {
                this.peakDetectionMethodConfig = value;
            }
        }

        // Token: 0x1700033A RID: 826
        // (get) Token: 0x06000C1F RID: 3103 RVA: 0x00048210 File Offset: 0x00046410
        // (set) Token: 0x06000C20 RID: 3104 RVA: 0x00048218 File Offset: 0x00046418
        public string BackgroundSpectrumPathname
        {
            get
            {
                return this.backgroundSpectrumPathname;
            }
            set
            {
                this.backgroundSpectrumPathname = value;
            }
        }

        /// <summary>
        /// ВЕЩЕСТВО КРИСТАЛЛА — ссылка на вещество библиотеки по его имени
        /// (`A276`, решение Amber 06.09.2026: «поле в конфигурации прибора,
        /// выбор вещества из библиотеки»).
        ///
        /// Зачем оно тут, а не в сцене. Кристалл — свойство ПРИБОРА, а не
        /// съёмки: один и тот же NaI меряют и в маринелли, и точечным
        /// источником, и вещество от этого не меняется. Человек знает его
        /// всегда, даже когда геометрии нет вовсе, и заполняет один раз.
        ///
        /// Чем оно кормится. Массовые доли элементов кристалла нужны отбору
        /// родителей образов вылета (<c>FsaLibrary.EscapeImages</c>): вес
        /// образа считается по доле рождения пар, а она — по составу. До
        /// сегодня доли брались ТОЛЬКО из геометрии
        /// (<c>FsaCompositionInference</c> заполнял состав из неё же), и у
        /// прибора без геометрии от починки ~~`A271`~~ работала одна половина —
        /// запас над порогом пар. Это поле и есть вторая.
        ///
        /// ⛔ ГЕОМЕТРИЯ ПЕРВИЧНА. Поле — ЗАПАСНОЙ источник: пока у сцены есть
        /// геометрия, доли берутся из неё, и поле не меняет ничего (сверено
        /// поячеечно на малой базе корпуса). Порядок держит одно место —
        /// <c>FsaSampleLibrary.CrystalFractionsOf</c>.
        ///
        /// ⚠ Хранится ИМЯ вещества библиотеки (<c>Entry.Name</c>: «Sodium
        /// iodide»), а не состав и не сокращение. Имя — ссылка: состав правится
        /// в редакторе веществ, и прибор едет за ним. Пусто — вещество не
        /// названо, и это ЗАКОННОЕ состояние: старые конфигурации, где элемента
        /// нет вовсе, читаются им же и ведут себя ровно как прежде.
        /// </summary>
        public string CrystalMaterialName
        {
            get
            {
                return this.crystalMaterialName;
            }
            set
            {
                this.crystalMaterialName = value;
            }
        }

        /// <summary>
        /// (`AMBER155` (в), П220 02.10.2026) КРИВИЗНА ТРАКТА ПРИБОРА, 1/МэВ:
        /// насколько тракт (ФЭУ, АЦП) отходит от прямой «свет → канал» —
        /// c = c₀ + v·(1 + κ·L/1000), L — свет в кэВ. Плюс — растягивает
        /// большие амплитуды, минус — сжимает (насыщение ячеек кремниевого
        /// ФЭУ). Нуль — тракт прямой; это и умолчание, и состояние старых
        /// конфигураций, где элемента нет. Читает его только разбор FSA с
        /// прямой картой и матрицей отклика (<c>FsaAnalyzer.AdcTractCurvature</c>).
        /// Свойство ПРИБОРА, а не вещества: у двух NaI G1S растяжение
        /// измерено сумм-пиками без модели света (≈ +0.0023…+0.0026 1/МэВ,
        /// журнал П218 §3), у CsI оно разное у трёх приборов одного вещества.
        /// </summary>
        public double TractCurvature
        {
            get
            {
                return this.tractCurvature;
            }
            set
            {
                this.tractCurvature = value;
            }
        }

        /// <summary>
        /// Кривые эффективности этого прибора. Их может быть много: один и тот
        /// же кристалл меряют и в маринелли, и точечным источником, и на пяти
        /// сантиметрах — это разные геометрии и разные кривые, а прибор один.
        ///
        /// Раньше кривая лежала секцией в ROI-конфиге, а прибор ссылался на неё
        /// через <c>EfficencyROIGuid</c> (снято 07.10.2026) — одной штукой на прибор и в
        /// чужой сущности.
        /// </summary>
        public List<EfficiencyConfigData> EfficiencyConfigs
        {
            get
            {
                return this.efficiencyConfigs;
            }
            set
            {
                this.efficiencyConfigs = value ?? new List<EfficiencyConfigData>();
            }
        }

        /// <summary>
        /// Какая из них сейчас действует. Пусто — ни одна: тогда активность не
        /// считается, и об этом говорится, а не подставляется что попало.
        /// </summary>
        public string ActiveEfficiencyGuid
        {
            get
            {
                return this.activeEfficiencyGuid;
            }
            set
            {
                this.activeEfficiencyGuid = value;
            }
        }

        /// <summary>Конфигурация по идентификатору, или null.</summary>
        public EfficiencyConfigData FindEfficiency(string guid)
        {
            if (string.IsNullOrEmpty(guid) || this.efficiencyConfigs == null)
            {
                return null;
            }

            foreach (EfficiencyConfigData config in this.efficiencyConfigs)
            {
                if (config != null && config.Guid == guid)
                {
                    return config;
                }
            }

            return null;
        }

        /// <summary>
        /// Действующая конфигурация. Молчаливой подстановки «первой попавшейся»
        /// здесь нет нарочно: именно так вела себя привязка через ROI —
        /// <c>ROIConfigList[0]</c> при непроставленном Guid, — и активность
        /// считалась по чужой кривой, ничем это не обозначая.
        /// </summary>
        [XmlIgnore]
        public EfficiencyConfigData ActiveEfficiency
        {
            get
            {
                return this.FindEfficiency(this.activeEfficiencyGuid);
            }
        }

        // Token: 0x1700033B RID: 827
        // (get) Token: 0x06000C21 RID: 3105 RVA: 0x00048224 File Offset: 0x00046424
        // (set) Token: 0x06000C22 RID: 3106 RVA: 0x0004822C File Offset: 0x0004642C
        [XmlIgnore]
        public bool Dirty
        {
            get
            {
                return this.dirty;
            }
            set
            {
                this.dirty = value;
            }
        }

        // Token: 0x06000C23 RID: 3107 RVA: 0x00048238 File Offset: 0x00046438
        public DeviceConfigInfo()
        {
            this.inputDeviceConfig = new AudioInputDeviceConfig();
            this.energyCalibration = new PolynomialEnergyCalibration();
            this.peakDetectionMethodConfig = new FWHMPeakDetectionMethodConfig();
        }

        // Token: 0x06000C24 RID: 3108 RVA: 0x00048320 File Offset: 0x00046520
        public void InitFormatVersion()
        {
            this.formatVersion = "120920";
        }

        // Token: 0x06000C25 RID: 3109 RVA: 0x00048330 File Offset: 0x00046530
        public DeviceConfigInfo(DeviceConfigInfo info)
        {
            this.originalFilename = string.Copy(info.originalFilename);
            this.formatVersion = string.Copy(info.formatVersion);
            this.guid = string.Copy(info.guid);
            this.filename = string.Copy(info.filename);
            this.name = string.Copy(info.name);
            this.lastUpdated = info.lastUpdated;
            this.defaultMeasurementTime = info.defaultMeasurementTime;
            this.numberOfChannels = info.numberOfChannels;
            this.channelPitch = info.ChannelPitch;
            this.deviceType = string.Copy(info.deviceType);
            this.thermometerType = string.Copy(info.thermometerType);
            this.energyCalibrationType = string.Copy(info.energyCalibrationType);
            this.note = string.Copy(info.note);
            LiveTimeWarningFraction = info.LiveTimeWarningFraction;
            this.inputDeviceConfig = info.inputDeviceConfig.Clone();
            if (info.thermometerConfig != null)
            {
                this.thermometerConfig = info.thermometerConfig.Clone();
            }
            this.energyCalibration = info.energyCalibration.Clone();
            this.peakDetectionMethodConfig = info.peakDetectionMethodConfig.Clone();
            if (this.peakDetectionMethodConfig is FWHMPeakDetectionMethodConfig fwhmConfig)
            {
                if (fwhmConfig.FwhmCalibration == null)
                {
                    // ⛔ ПРИЧИНА ОТКАЗА ЗДЕСЬ НЕ НУЖНА, И ЭТО РЕШЕНИЕ (`A240`,
                    //    полоса F62, 06.09.2026). Это конструктор ГЛУБОКОЙ
                    //    КОПИИ: человека в нём нет вовсе, окна поднимать
                    //    неоткуда и некому, а копий снимается много (список
                    //    конфигураций, каждая строка формы конфигураций) — то
                    //    есть голос отсюда был бы не читателем, а очередью
                    //    одинаковых окон на ровном месте.
                    //    ⚠ Причина при этом не теряется: `DefaultCalibration`
                    //    ничего не меняет и зависит ТОЛЬКО от трёх чисел
                    //    настроек и энергетической кривой, поэтому спросить её
                    //    заново может любой читатель, у которого человек есть, —
                    //    так и устроен `DocumentManager.WhyNoFwhmCalibration`.
                    //    Отсутствие кривой у копии — законное состояние
                    //    (~~`A212`~~), о нём говорят двери открытия и импорта
                    //    (~~`A234`~~) и показывает вкладка ПШПВ
                    //    (`DCFwhmCalibrationView.ApplyFwhmRefusalHint`).
                    fwhmConfig.FwhmCalibration = FwhmCalibration.DefaultCalibration(fwhmConfig, energyCalibration);
                }
            }
            this.backgroundSpectrumPathname = string.Copy(info.backgroundSpectrumPathname);
            // Копия ГЛУБОКАЯ, как и всё выше. Форма конфигураций правит не
            // объект менеджера, а его копию (ListupConfigFiles кладёт Clone() в
            // строку таблицы), и общий список означал бы, что правка кривой
            // переживает «Отмена». Пропуск же этих двух полей означал обратное
            // и худшее: список кривых пуст уже при открытии формы, а сохранение
            // уносит пустоту на диск.
            this.efficiencyConfigs = new List<EfficiencyConfigData>();
            if (info.efficiencyConfigs != null)
            {
                foreach (EfficiencyConfigData config in info.efficiencyConfigs)
                {
                    this.efficiencyConfigs.Add(config == null ? null : config.Copy());
                }
            }
            this.activeEfficiencyGuid = info.activeEfficiencyGuid;
            // Строка неизменяема — копировать её нечем и незачем; `string.Copy`
            // выше стоит у полей, которые декомпилятор так и оставил, и заводить
            // его у нового поля значило бы копировать привычку, а не смысл.
            this.crystalMaterialName = info.crystalMaterialName;
            // (`AMBER155` (в), П220) кривизна тракта
            this.tractCurvature = info.tractCurvature;
        }

        // Token: 0x06000C26 RID: 3110 RVA: 0x0004854C File Offset: 0x0004674C
        public DeviceConfigInfo(DeviceConfigInfo_097b old)
        {
            this.formatVersion = "120920";
            this.originalFilename = old.OriginalFilename;
            this.guid = old.Guid;
            this.filename = old.Filename;
            this.name = old.Name;
            this.lastUpdated = old.LastUpdated;
            this.defaultMeasurementTime = old.DefaultMeasurementTime;
            this.numberOfChannels = old.NumberOfChannels;
            this.channelPitch = old.ChannelPitch;
            this.deviceType = "AudioInputDevice";
            this.thermometerType = "None";
            this.energyCalibrationType = "Polynomial";
            this.note = old.Note;
            AudioInputDeviceConfig audioInputDeviceConfig = new AudioInputDeviceConfig();
            this.inputDeviceConfig = audioInputDeviceConfig;
            audioInputDeviceConfig.AudioInputDevice = old.RecordingDevice;
            audioInputDeviceConfig.SamplesPerSecond = old.SamplesPerSecond;
            audioInputDeviceConfig.BitsPerSample = old.BitsPerSample;
            audioInputDeviceConfig.Volume = old.Volume;
            audioInputDeviceConfig.AutoVolumeSetting = old.AutoVolumeSetting;
            audioInputDeviceConfig.NegativePolarity = old.NegativePolarity;
            audioInputDeviceConfig.PulseDetectionMethodConfig = old.PulseDetectionMethodConfig;
            this.thermometerConfig = null;
            PolynomialEnergyCalibration polynomialEnergyCalibration = new PolynomialEnergyCalibration();
            polynomialEnergyCalibration.PolynomialOrder = 2;
            PolynomialEnergyCalibration polynomialEnergyCalibration2 = polynomialEnergyCalibration;
            double[] array = new double[3];
            array[0] = old.EnergyOffset;
            array[1] = old.EnergyCoefficient;
            polynomialEnergyCalibration2.Coefficients = array;
            this.energyCalibration = polynomialEnergyCalibration;
            this.peakDetectionMethodConfig = old.PeakDetectionMethodConfig;
            this.backgroundSpectrumPathname = old.BackgroundSpectrumPathname;
        }

        /// <summary>
        /// ⛔ (`AMBER269`, 01.11.2026) КРИВАЯ FWHM ПРИБОРА, РАВНАЯ ВСТРОЕННОЙ ЗАГЛУШКЕ,
        /// СЧИТАЕТСЯ ПО ТРЁМ ЧИСЛАМ ПРИБОРА. Решение Amber 01.11.2026 вопросником,
        /// дословно: «Строить по трём числам (Рекомендую)».
        ///
        /// Было: у прибора, заведённого заготовкой RadiaCode, и у прибора, в файле
        /// которого элемента кривой нет вовсе, кривая оставалась встроенной
        /// 15/3756/103 (<see cref="FWHMPeakDetectionMethodConfig.IsBuiltInStandIn"/>),
        /// а три числа прибора — свои (у заготовки RadiaCode-103/110 — 4/266/26).
        /// «Применить» и новый документ ставили спектру эту заглушку, а открытие
        /// файла того же спектра — кривую по трём числам: модель разрешения зависела
        /// от того, каким движением спектр к прибору пришёл.
        ///
        /// Стало: заглушка заменяется кривой по трём числам — ТЕМ ЖЕ правилом, что
        /// у спектра без своей кривой (<see cref="FwhmCalibration.DefaultCalibration(FWHMPeakDetectionMethodConfig, EnergyCalibration, out string)"/>,
        /// его зовёт и <c>DocumentManager.StandInFwhm</c>), на шкале прибора; форма
        /// пика (вид, хвосты, параметры Фойгта) переносится с заглушки — её правят в
        /// окне прибора отдельно от кривой. Настоящая кривая (любая другая) не
        /// трогается. Три числа, по которым кривая не строится (ширина убывает),
        /// заглушку оставляют: пустая кривая прибора окну прибора не годна, а
        /// спектр без своей кривой и так узнаёт причину при открытии.
        ///
        /// Зовёт чтение конфигураций (<see cref="DeviceConfigManager.LoadAllConfigFiles"/>);
        /// файл конфигурации НЕ переписывается — новая кривая уйдёт в него, когда
        /// человек сам сохранит прибор. Возвращает true, если кривая заменена.
        ///
        /// ⚠ (`AMBER269`, 02.11.2026) С решением Amber «Кривую прибора» спектр без своей
        /// кривой получает СОХРАНЁННУЮ кривую прибора (<see cref="FwhmCalibration.StandInFromDevice"/>)
        /// — то есть ровно ту, что оставила здесь эта замена; правило одно: у прибора с
        /// заглушкой это кривая по трём числам, у прибора с подогнанной — подогнанная.
        /// Заглушка, которую замена оставила (три числа кривую не строят), спектру не
        /// подставляется — там отказ с причиной, как прежде.
        ///
        /// ⚠ (`AMBER269`, 02.11.2026, полоса a269fix6) Та же заглушка в ФАЙЛЕ СПЕКТРА
        /// снимается при чтении спектра (<see cref="DocumentManager.ForgetFileStandInFwhm"/>),
        /// и спектр получает кривую прибора по правилу выше; файл спектра, как и файл
        /// прибора, не переписывается.
        /// </summary>
        public bool ResolveBuiltInFwhm()
        {
            FWHMPeakDetectionMethodConfig cfg = this.peakDetectionMethodConfig as FWHMPeakDetectionMethodConfig;
            if (cfg == null || this.energyCalibration == null
                || !FWHMPeakDetectionMethodConfig.IsBuiltInStandIn(cfg.FwhmCalibration))
            {
                return false;
            }
            string refusal;
            // Форма пика — с заглушки (cfg.FwhmCalibration), тем же правилом, что у
            // спектра без своей кривой (`FwhmCalibration.StandInCalibration`).
            FwhmCalibration built = FwhmCalibration.StandInCalibration(cfg, this.energyCalibration, out refusal);
            if (built == null)
            {
                return false;
            }
            cfg.FwhmCalibration = built;
            return true;
        }

        // Token: 0x06000C27 RID: 3111 RVA: 0x00048748 File Offset: 0x00046948
        public DeviceConfigReference CreateReference()
        {
            return new DeviceConfigReference
            {
                Name = this.name,
                Guid = this.guid
            };
        }

        // Token: 0x06000C28 RID: 3112 RVA: 0x00048778 File Offset: 0x00046978
        int IComparable.CompareTo(object obj)
        {
            DeviceConfigInfo deviceConfigInfo = (DeviceConfigInfo)obj;
            return DateTime.Compare(deviceConfigInfo.LastUpdated, this.LastUpdated);
        }

        // Token: 0x06000C29 RID: 3113 RVA: 0x000487A4 File Offset: 0x000469A4
        // Optional validated limit for this device. Zero disables the advisory.
        public double LiveTimeWarningFraction { get; set; }
        public bool ShouldSerializeLiveTimeWarningFraction() => LiveTimeWarningFraction > 0;

        public DeviceConfigInfo Clone()
        {
            return new DeviceConfigInfo(this);
        }

        // Token: 0x0400078D RID: 1933
        const string formatVersionString = "120920";

        // Token: 0x0400078E RID: 1934
        string formatVersion = "";

        // Token: 0x0400078F RID: 1935
        string originalFilename = "";

        // Token: 0x04000790 RID: 1936
        bool dirty;

        // Token: 0x04000791 RID: 1937
        string guid;

        // Token: 0x04000792 RID: 1938
        string filename = "";

        // Token: 0x04000793 RID: 1939
        string name = "";

        // Token: 0x04000794 RID: 1940
        DateTime lastUpdated = DateTime.Now;

        // Token: 0x04000795 RID: 1941
        int defaultMeasurementTime = 360000000;

        // Token: 0x04000796 RID: 1942
        double channelPitch = 0.04;

        // Token: 0x04000797 RID: 1943
        int numberOfChannels = 2500;

        // Token: 0x04000798 RID: 1944
        string deviceType = "AudioInputDevice";

        // Token: 0x04000799 RID: 1945
        string thermometerType = "None";

        // Token: 0x0400079A RID: 1946
        string energyCalibrationType = "Polynomial";

        // Token: 0x0400079B RID: 1947
        CDATA note = "";

        // Token: 0x0400079C RID: 1948
        InputDeviceConfig inputDeviceConfig;

        // Token: 0x0400079D RID: 1949
        ThermometerConfig thermometerConfig;

        // Token: 0x0400079E RID: 1950
        EnergyCalibration energyCalibration;

        // Token: 0x040007A1 RID: 1953
        PeakDetectionMethodConfig peakDetectionMethodConfig;

        // Token: 0x040007A2 RID: 1954
        string backgroundSpectrumPathname = "";

        List<EfficiencyConfigData> efficiencyConfigs = new List<EfficiencyConfigData>();

        string activeEfficiencyGuid;

        // Умолчание — ПУСТО, и это то же значение, какое получает старая
        // конфигурация без этого элемента: `XmlSerializer` отсутствующий
        // элемент не трогает вовсе, поле остаётся с инициализатором. Замерено
        // пробой `CrystalMaterialProbe` (плечо «старый конфиг»).
        string crystalMaterialName = "";

        /// <summary>(`AMBER155` (в), П220) Кривизна тракта, 1/МэВ; 0 — прямой.</summary>
        double tractCurvature;
    }
}
