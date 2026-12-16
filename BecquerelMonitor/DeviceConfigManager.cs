using BecquerelMonitor.Properties;
using System;
using System.Collections.Generic;
using System.Deployment.Application;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows.Forms;
using System.Xml;
using System.Xml.Linq;
using System.Xml.Serialization;
using WinMM;

namespace BecquerelMonitor
{
    // Token: 0x02000075 RID: 117
    public partial class DeviceConfigManager
    {
        // Token: 0x14000015 RID: 21
        // (add) Token: 0x060005F3 RID: 1523 RVA: 0x000256C0 File Offset: 0x000238C0
        // (remove) Token: 0x060005F4 RID: 1524 RVA: 0x000256FC File Offset: 0x000238FC
        public event DeviceConfigManager.DeviceConfigChangedEventHandler DeviceConfigListChanged;

        // Token: 0x170001D0 RID: 464
        // (get) Token: 0x060005F5 RID: 1525 RVA: 0x00025738 File Offset: 0x00023938
        // (set) Token: 0x060005F6 RID: 1526 RVA: 0x00025740 File Offset: 0x00023940
        public List<DeviceConfigInfo> DeviceConfigList
        {
            get
            {
                return this.deviceConfigList;
            }
            set
            {
                this.deviceConfigList = value;
            }
        }

        // Token: 0x170001D1 RID: 465
        // (get) Token: 0x060005F7 RID: 1527 RVA: 0x0002574C File Offset: 0x0002394C
        // (set) Token: 0x060005F8 RID: 1528 RVA: 0x00025754 File Offset: 0x00023954
        public Dictionary<string, DeviceConfigInfo> DeviceConfigMap
        {
            get
            {
                return this.deviceConfigMap;
            }
            set
            {
                this.deviceConfigMap = value;
            }
        }

        // Token: 0x060005F9 RID: 1529 RVA: 0x00025760 File Offset: 0x00023960
        public static DeviceConfigManager GetInstance()
        {
            DeviceConfigManager.instance.LoadAllConfigFiles();
            return DeviceConfigManager.instance;
        }

        // Token: 0x060005FB RID: 1531 RVA: 0x00025794 File Offset: 0x00023994
        /// <summary>
        /// ⛔ Этот менеджер ВЕШАЛ безоконный прогон, и стоял он МЕЖДУ двумя уже
        /// починенными (<c>S100</c>): <c>CorpusFsaProbe</c> зовёт подряд
        /// <c>GlobalConfigManager</c> → <c>DeviceConfigManager</c> →
        /// <c>NuclideDefinitionManager</c>, и прикрыт соседями он не был.
        /// Измерено 27.08.2026 на собранном коде, две сцены: каталога
        /// <c>config\device</c> нет (1 прогон) и «дубль GUID» — два файла с
        /// одним <c>Guid</c> (4 прогона). Во ВСЕХ пяти процесс убит по сроку
        /// 15–20 с, класс окна <c>#32770</c>, заголовок «Ошибка».
        ///
        /// ⛔ Поправка к <c>S100</c>: наблюдение «один прогон из четырёх в сцене
        /// „дубль GUID“ завершился с кодом 0» ЗДЕСЬ НЕ ВОСПРОИЗВЕЛОСЬ — висли
        /// все четыре. После правки те же четыре дают код 0 все четыре.
        ///
        /// Теперь все сообщения этого файла идут единственной дверью
        /// <see cref="AppUi"/>: в окнах — прежнее модальное окно, без окон —
        /// строка в поток ошибок. А отказ, после которого продолжать НЕЛЬЗЯ —
        /// каталога конфигураций нет вовсе, — без окон бросает: список устройств
        /// остался бы пустым, спектр не нашёл бы своей конфигурации, и числа
        /// были бы не «хуже», а чужими.
        ///
        /// ⚠ Пустой, но существующий каталог сюда НЕ попадает:
        /// <c>Directory.GetFiles</c> отдаёт пустой список без исключения. То
        /// есть отказ поднимается ровно там, где прежде висело окно.
        /// </summary>
        public void LoadAllConfigFiles()
        {
            if (this.listLoaded)
            {
                return;
            }
            this.deviceConfigList.Clear();
            this.deviceConfigMap.Clear();
            XmlSerializer xmlSerializer = new XmlSerializer(typeof(DeviceConfigInfo_097b));
            XmlSerializer xmlSerializer2 = new XmlSerializer(typeof(DeviceConfigInfo));
            try
            {
                string[] files = Directory.GetFiles(userDirectoryConfigDevice, "*.xml");
                foreach (string path in files)
                {
                    // Per-file try: one broken XML used to abort loading of ALL remaining
                    // device configs (the try wrapped the whole loop).
                    try
                    {
                        DeviceConfigInfo deviceConfigInfo;
                        // `T266`: только на чтение и с разделением записи — довод
                        // в `GlobalConfigManager.LoadConfigFile`. Прежний голый
                        // `FileMode.Open` просил ЗАПИСЬ: файл «только чтение» или
                        // занятый вторым экземпляром выпадал из списка приборов.
                        using (FileStream fileStream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                        {
                            XElement config;
                            using (var reader = XmlReader.Create(fileStream))
                                config = XElement.Load(reader);
                            XElement versionElement = config.Element(nameof(DeviceConfigInfo.FormatVersion));
                            string version = versionElement?.Value.Trim();
                            if (version == "120920")
                            {
                                using (var currentReader = config.CreateReader())
                                    deviceConfigInfo = (DeviceConfigInfo)xmlSerializer2.Deserialize(currentReader);
                            }
                            else
                            {
                                if (!string.IsNullOrEmpty(version) && version != "0.97b" && version != "097b")
                                    throw new InvalidDataException(string.Format(CultureInfo.CurrentCulture,
                                        Resources.ResourceManager.GetString("ERRUnsupportedDeviceConfigVersion", CultureInfo.CurrentUICulture),
                                        version));

                                string legacyError = Resources.ResourceManager.GetString(
                                    "ERRInvalidLegacyDeviceConfig", CultureInfo.CurrentUICulture);
                                if (config.Element(nameof(DeviceConfigInfo_097b.EnergyOffset)) == null
                                    || config.Element(nameof(DeviceConfigInfo_097b.EnergyCoefficient)) == null)
                                    throw new InvalidDataException(legacyError);

                                versionElement?.Remove();
                                using (var legacyReader = config.CreateReader())
                                {
                                    // The legacy serializer normally discards fields it does not recognize.
                                    // A mixed document must be refused before it can become a lossy migration.
                                    bool unknownField = false;
                                    var events = new XmlDeserializationEvents
                                    {
                                        OnUnknownElement = (sender, args) => unknownField = true,
                                    };
                                    var old = (DeviceConfigInfo_097b)xmlSerializer.Deserialize(legacyReader, events);
                                    if (unknownField)
                                        throw new InvalidDataException(legacyError);

                                    deviceConfigInfo = new DeviceConfigInfo(old);
                                }
                            }
                        }
                        deviceConfigInfo.OriginalFilename = Path.GetFileName(path);
                        deviceConfigInfo.Filename = Path.GetFileName(path);
                        // (`AMBER269`, 01.11.2026) Встроенная заглушка кривой FWHM —
                        // кривой по трём числам прибора; файл не переписывается.
                        deviceConfigInfo.ResolveBuiltInFwhm();
                        if (this.deviceConfigMap.ContainsKey(deviceConfigInfo.Guid))
                        {
                            AppUi.Report(string.Format(Resources.ERRDuplicateDeviceConfigGUID, deviceConfigInfo.Filename), Resources.ErrorDialogTitle, MessageBoxIcon.Exclamation);
                        }
                        else
                        {
                            this.deviceConfigList.Add(deviceConfigInfo);
                            this.deviceConfigMap.Add(deviceConfigInfo.Guid, deviceConfigInfo);
                        }
                    }
                    catch (InvalidDataException ex)
                    {
                        AppUi.Report(Resources.ERRLoadingDeviceConfigFailed + "\n" + path + "\n" + ex.Message,
                                     Resources.ErrorDialogTitle, MessageBoxIcon.Hand);
                    }
                    catch (Exception)
                    {
                        AppUi.Report(Resources.ERRLoadingDeviceConfigFailed + "\n" + path, Resources.ErrorDialogTitle, MessageBoxIcon.Hand);
                    }
                }
            }
            catch (Exception ex)
            {
                if (!AppUi.HasWindows)
                {
                    throw new InvalidOperationException(
                        "BecqMoni: the device configuration directory could not be read and there is no UI to report it to: "
                        + AppUi.Where(userDirectoryConfigDeviceDir)
                        + ". Continuing would leave the device list EMPTY, and a spectrum that cannot find its device "
                        + "configuration is analysed with someone else's calibration and resolution. "
                        + "Run from a directory that has config\\device.",
                        ex);
                }
                // Каталог заводится ТОЛЬКО в окнах: пустая заготовка, оставленная
                // пробой в чужом каталоге, — ровно тот случай, из-за которого
                // завели `S100`.
                Directory.CreateDirectory(userDirectoryConfigDeviceDir);
                AppUi.Report(Resources.ERRLoadingDeviceConfigFailed, Resources.ErrorDialogTitle, MessageBoxIcon.Hand);
            }
            this.deviceConfigList.Sort();
            this.listLoaded = true;
            // `S102`: назвать ОТКРЫТЫЙ каталог и то, сколько из него взято.
            AppUi.Note("device configs: " + AppUi.Where(userDirectoryConfigDeviceDir) + ": "
                + this.deviceConfigList.Count.ToString(CultureInfo.InvariantCulture) + " loaded");
        }

        /// <summary>
        /// `T266`: занято ли имя файла для новой конфигурации — конфигурацией из
        /// списка ИЛИ файлом в каталоге, который в список не попал (не
        /// прочитался, битый, дубль GUID). Прежде <c>AssignNewFilename</c>
        /// формы смотрел только список, и новая конфигурация молча затирала
        /// незагрузившийся файл того же имени.
        /// </summary>
        public bool IsFilenameTaken(string filename)
        {
            foreach (DeviceConfigInfo other in this.deviceConfigList)
            {
                if (string.Equals(other.Filename, filename, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
            return File.Exists(userDirectoryConfigDevice + filename);
        }

        // Token: 0x060005FC RID: 1532 RVA: 0x00025990 File Offset: 0x00023B90
        public DeviceConfigInfo CreateConfig(string filename)
        {
            DeviceConfigInfo deviceConfigInfo = new DeviceConfigInfo();
            deviceConfigInfo.InitFormatVersion();
            deviceConfigInfo.Guid = Guid.NewGuid().ToString();
            deviceConfigInfo.OriginalFilename = filename;
            deviceConfigInfo.Filename = filename;
            deviceConfigInfo.Name = Path.GetFileNameWithoutExtension(filename);
            string path = userDirectoryConfigDevice + deviceConfigInfo.Filename;
            AudioInputDeviceConfig audioInputDeviceConfig = (AudioInputDeviceConfig)deviceConfigInfo.InputDeviceConfig;
            WaveInDeviceCaps audioInputDevice = null;
            if (WaveIn.Devices.Count > 0)
            {
                audioInputDevice = WaveIn.Devices[0];
            }
            audioInputDeviceConfig.AudioInputDevice = audioInputDevice;
            try
            {
                Utils.AtomicFileWriter.Write(path, fileStream =>
                {
                    XmlSerializer xmlSerializer = new XmlSerializer(typeof(DeviceConfigInfo));
                    xmlSerializer.Serialize(fileStream, deviceConfigInfo);
                });
            }
            catch (Exception)
            {
                AppUi.Report(Resources.ERRSavingDeviceConfigFailed, Resources.ErrorDialogTitle, MessageBoxIcon.Hand);
                return null;
            }
            this.deviceConfigList.Add(deviceConfigInfo);
            this.deviceConfigMap.Add(deviceConfigInfo.Guid, deviceConfigInfo);
            this.deviceConfigList.Sort();
            if (this.DeviceConfigListChanged != null)
            {
                this.DeviceConfigListChanged(this, new DeviceConfigChangedEventArgs(deviceConfigInfo.Guid));
            }
            return deviceConfigInfo;
        }

        // Token: 0x060005FD RID: 1533 RVA: 0x00025AE8 File Offset: 0x00023CE8
        public DeviceConfigInfo DuplicateConfig(DeviceConfigInfo config, string filename)
        {
            DeviceConfigInfo deviceConfigInfo = config.Clone();
            deviceConfigInfo.InitFormatVersion();
            deviceConfigInfo.Guid = Guid.NewGuid().ToString();
            deviceConfigInfo.OriginalFilename = filename;
            deviceConfigInfo.Filename = filename;
            deviceConfigInfo.Name = config.Name + Resources.CopyPostfix;
            try
            {
                string path = userDirectoryConfigDevice + deviceConfigInfo.Filename;
                Utils.AtomicFileWriter.Write(path, fileStream =>
                {
                    XmlSerializer xmlSerializer = new XmlSerializer(typeof(DeviceConfigInfo));
                    xmlSerializer.Serialize(fileStream, deviceConfigInfo);
                });
            }
            catch (Exception)
            {
                AppUi.Report(Resources.ERRSavingDeviceConfigFailed, Resources.ErrorDialogTitle, MessageBoxIcon.Hand);
                return null;
            }
            this.deviceConfigList.Add(deviceConfigInfo);
            this.deviceConfigMap.Add(deviceConfigInfo.Guid, deviceConfigInfo);
            this.deviceConfigList.Sort();
            if (this.DeviceConfigListChanged != null)
            {
                this.DeviceConfigListChanged(this, new DeviceConfigChangedEventArgs(deviceConfigInfo.Guid));
            }
            return deviceConfigInfo;
        }

        // Token: 0x060005FE RID: 1534 RVA: 0x00025C10 File Offset: 0x00023E10
        internal static bool TryGetPolynomialCalibration(DeviceConfigInfo config, out PolynomialEnergyCalibration calibration)
        {
            calibration = config?.EnergyCalibration as PolynomialEnergyCalibration;
            if (calibration != null) return true;
            AppUi.Report(Resources.ERRDeviceCalibrationUnsupported, Resources.ErrorDialogTitle, MessageBoxIcon.Exclamation);
            return false;
        }

        public bool SaveConfig(DeviceConfigInfo devConfig)
        {
            if (!TryGetPolynomialCalibration(devConfig, out PolynomialEnergyCalibration pe)) return false;
            if (!pe.CheckCalibration(channels: devConfig.NumberOfChannels))
            {
                AppUi.Report(Resources.CalibrationFunctionError, Resources.ErrorDialogTitle, MessageBoxIcon.Exclamation);
                // Was "return true" - the caller believed the config was saved, closed
                // the form and the user's edits silently disappeared.
                return false;
            }
            DeviceConfigInfo deviceConfigInfo = null;
            if (!string.IsNullOrEmpty(devConfig.Guid))
            {
                this.deviceConfigMap.TryGetValue(devConfig.Guid, out deviceConfigInfo);
            }
            if (deviceConfigInfo == null)
            {
                deviceConfigInfo = this.deviceConfigList.Find(config => config.Guid == devConfig.Guid);
            }
            // ⛔ `A8`: снятая отсюда запись — ЕДИНСТВЕННОЕ, чем конфигурация
            // представлена во всех выпадающих списках программы. Каждый выход
            // ниже обязан вернуть её на место через <see cref="RestoreConfig"/>.
            DeviceConfigInfo removed = deviceConfigInfo;
            if (removed != null)
            {
                this.deviceConfigMap.Remove(removed.Guid);
                this.deviceConfigList.Remove(removed);
            }
            if (devConfig.OriginalFilename != devConfig.Filename)
            {
                // Новое имя файла занято ДРУГОЙ конфигурацией. Записать по нему —
                // значит затереть её файл, а сама она останется в списке и до
                // перезапуска будет показывать чужие настройки. Измерено
                // 31.08.2026 на сборке до правки: переименование A → «DupB.xml»
                // вернуло true, и DupB.xml стал файлом A — конфигурация B погибла
                // молча.
                //
                // ⚠ И это ЕДИНСТВЕННАЯ причина отказа, которой соответствует
                // `Resources.ERRDuplicateConfigName` — сообщение, которое
                // вызывающие (`DeviceConfigForm`) показывают на ЛЮБОЙ false.
                // Прежде ей не соответствовала ни одна: проверки занятого имени
                // тут не было вовсе.
                //
                // ⚠ Проверка стоит ВНУТРИ переименования нарочно. Из окон иначе
                // столкнуться именами нельзя: имя файла выводится из имени
                // конфигурации, а новым его даёт `AssignNewFilename`, который
                // занятые перебирает. Снаружи же остаётся сохранение БЕЗ
                // переименования — там совпадение имён означает лишь мусор,
                // оставшийся в каталоге от прошлого прогона оснастки, и отказывать
                // из-за него значило бы ломать то, что сегодня работает.
                foreach (DeviceConfigInfo other in this.deviceConfigList)
                {
                    if (string.Equals(other.Filename, devConfig.Filename, StringComparison.OrdinalIgnoreCase))
                    {
                        this.RestoreConfig(removed);
                        return false;
                    }
                }
                // `T266`: имя занято и ФАЙЛОМ, которого в списке нет, — тем, что
                // не загрузился (занят, битый, дубль GUID). Запись по его имени
                // молча затёрла бы его. Смена одного регистра — тот же файл.
                if (!string.Equals(devConfig.Filename, devConfig.OriginalFilename, StringComparison.OrdinalIgnoreCase)
                    && File.Exists(userDirectoryConfigDevice + devConfig.Filename))
                {
                    this.RestoreConfig(removed);
                    return false;
                }
                try
                {
                    File.Delete(userDirectoryConfigDevice + devConfig.OriginalFilename);
                }
                catch (Exception ex)
                {
                    // Переименование не состоялось — и дальше НЕ идём. Записать
                    // новый файл, не сумев убрать старый, значит оставить на диске
                    // ДВА файла с одним `Guid`, а `LoadAllConfigFiles` берёт из
                    // такой пары произвольный: правки человека молча заменились бы
                    // старым файлом при следующем запуске. Отказ здесь ничего на
                    // диске не меняет, правки остаются в форме несохранёнными, и
                    // повторить сохранение можно, освободив файл.
                    Trace.WriteLine("device config rename failed: " + ex);
                    this.RestoreConfig(removed);
                    AppUi.Report(string.Format(Resources.ERRConfigFileRenameFailed, devConfig.OriginalFilename),
                        Resources.ErrorDialogTitle, MessageBoxIcon.Hand);
                    return false;
                }
            }
            devConfig.OriginalFilename = devConfig.Filename;
            devConfig.LastUpdated = DateTime.Now;
            deviceConfigInfo = devConfig.Clone();
            try
            {
                string path = userDirectoryConfigDevice + deviceConfigInfo.Filename;
                Utils.AtomicFileWriter.Write(path, fileStream =>
                {
                    XmlSerializer xmlSerializer = new XmlSerializer(typeof(DeviceConfigInfo));
                    xmlSerializer.Serialize(fileStream, deviceConfigInfo);
                });
            }
            catch (Exception ex)
            {
                // Сообщение здесь было и раньше, а вот запись со списков снималась
                // и не возвращалась: человеку говорили «не удалось сохранить», и
                // одновременно конфигурация исчезала отовсюду (`A8`).
                //
                // ⚠ Если переименование выше УСПЕЛО убрать старый файл, а запись
                // нового отказала, на диске конфигурации нет вовсе, и возвращённая
                // строка диску не соответствует. Так всё же лучше: правки живы в
                // форме и сохранение можно повторить, а снятая строка не оставляет
                // человеку ничего. Окно при этом сказано честно.
                Trace.WriteLine("device config save failed: " + ex);
                this.RestoreConfig(removed);
                AppUi.Report(Resources.ERRSavingDeviceConfigFailed, Resources.ErrorDialogTitle, MessageBoxIcon.Hand);
                return false;
            }
            this.deviceConfigList.Add(deviceConfigInfo);
            this.deviceConfigMap.Add(deviceConfigInfo.Guid, deviceConfigInfo);
            this.deviceConfigList.Sort();
            if (this.DeviceConfigListChanged != null)
            {
                this.DeviceConfigListChanged(this, new DeviceConfigChangedEventArgs(deviceConfigInfo.Guid));
            }
            devConfig.Dirty = false;
            return true;
        }

        /// <summary>
        /// Вернуть в списки запись, снятую в начале <see cref="SaveConfig"/>.
        ///
        /// ⛔ Без этого возврата отказ сохранения УНОСИЛ конфигурацию из всех
        /// выпадающих списков программы до перезапуска, хотя файл на диске цел
        /// (`A8`). Измерено 31.08.2026 на сборке ДО правки, сцена «переименование
        /// при захваченном старом файле»: вернул False, «в списке НЕТ, в карте
        /// НЕТ, старый файл на диске да», сообщений — ни одного.
        /// </summary>
        void RestoreConfig(DeviceConfigInfo removed)
        {
            if (removed == null || this.deviceConfigMap.ContainsKey(removed.Guid))
            {
                return;
            }
            this.deviceConfigList.Add(removed);
            this.deviceConfigMap.Add(removed.Guid, removed);
            this.deviceConfigList.Sort();
        }

        // Token: 0x060005FF RID: 1535 RVA: 0x00025D88 File Offset: 0x00023F88
        /// <summary>
        /// ⛔ `A9`: строка снимается ТОЛЬКО после того, как файл действительно
        /// исчез. Прежде <c>File.Delete</c> стоял в ПУСТОМ <c>catch</c>, а снятие
        /// со списков шло ВСЕГДА: человек подтверждал удаление, строка пропадала —
        /// и после перезапуска конфигурация оказывалась на месте. Измерено
        /// 31.08.2026 на сборке до правки при захваченном файле: «в списке НЕТ,
        /// в карте НЕТ, файл на диске да», сообщений ноль.
        ///
        /// У отказа есть читатель, и это не признак, а сам список: вызывающий
        /// (<c>DeviceConfigForm.button4_Click</c>) сразу перечитывает список
        /// <c>ListupConfigFiles</c>, и неудалённая конфигурация возвращается на
        /// экран — рядом с окном о том, почему.
        ///
        /// ⚠ Отсутствующий файл отказом НЕ считается: <c>File.Delete</c> на нём
        /// не бросает, так что убранная руками конфигурация уходит из списка.
        /// </summary>
        /// <summary>
        /// Удалить конфигурацию прибора. Возвращает <c>false</c>, если файл
        /// удалить не удалось: тогда строка ОСТАЁТСЯ в списке, и вызвавший
        /// обязан не гасить форму (`A19`).
        /// </summary>
        public bool DeleteConfig(DeviceConfigInfo devConfig)
        {
            if (string.IsNullOrEmpty(devConfig?.Guid)
                || !this.deviceConfigMap.TryGetValue(devConfig.Guid, out DeviceConfigInfo deviceConfigInfo))
            {
                AppUi.Report(Resources.ResourceManager.GetString("ERRDeviceConfigNotInList", CultureInfo.CurrentUICulture),
                             Resources.ErrorDialogTitle, MessageBoxIcon.Exclamation);
                return false;
            }

            try
            {
                File.Delete(userDirectoryConfigDevice + deviceConfigInfo.OriginalFilename);
            }
            catch (Exception ex)
            {
                Trace.WriteLine("device config delete failed: " + ex);
                AppUi.Report(string.Format(Resources.ERRConfigFileDeleteFailed, deviceConfigInfo.OriginalFilename),
                    Resources.ErrorDialogTitle, MessageBoxIcon.Hand);
                return false;
            }
            this.deviceConfigList.Remove(deviceConfigInfo);
            this.deviceConfigMap.Remove(deviceConfigInfo.Guid);
            DeleteResponseMatricesOf(deviceConfigInfo, devConfig, this.deviceConfigList);
            if (this.DeviceConfigListChanged != null)
            {
                this.DeviceConfigListChanged(this, new DeviceConfigChangedEventArgs(deviceConfigInfo.Guid));
            }
            return true;
        }

        /// <summary>
        /// ⛔ (`AMBER184`, остаток (3), 05.10.2026; решение Amber вопросником,
        /// дословно: «Снимать (Рекомендую)») Конфигурация прибора удалена ЦЕЛИКОМ —
        /// со склада снимаются матрицы отклика её кривых (`.rmx`) и ждущие
        /// сохранения временные (`.rmx.pending`). Прежде они оставались на диске
        /// навсегда: снятие было только у кривой, удалённой из живой конфигурации
        /// (`AMBER186`, <see cref="EfficiencyMaker.ResponseMatrixStore.DeleteRemoved"/>).
        ///
        /// Кривые берутся и у записи менеджера (что на диске), и у клона формы
        /// (заведённые после сохранения — у них бывает только временный файл).
        /// ⚠ Guid кривой, живой у ДРУГОЙ конфигурации, не трогается: копия
        /// конфигурации наследует Guid кривых и делит с прежней файл склада.
        /// Зовётся только после удавшегося удаления файла и уже без удалённой
        /// записи в <paramref name="remaining"/>.
        /// </summary>
        internal static void DeleteResponseMatricesOf(DeviceConfigInfo record, DeviceConfigInfo edited,
                                                      IEnumerable<DeviceConfigInfo> remaining)
        {
            List<string> removed = new List<string>();
            foreach (DeviceConfigInfo source in new[] { record, edited })
            {
                if (source == null || source.EfficiencyConfigs == null)
                {
                    continue;
                }

                foreach (EfficiencyConfigData curve in source.EfficiencyConfigs)
                {
                    if (curve != null && !string.IsNullOrEmpty(curve.Guid) && !removed.Contains(curve.Guid))
                    {
                        removed.Add(curve.Guid);
                    }
                }
            }

            if (removed.Count == 0)
            {
                return;
            }

            HashSet<string> referenced = new HashSet<string>(StringComparer.Ordinal);
            if (remaining != null)
            {
                foreach (DeviceConfigInfo other in remaining)
                {
                    if (other == null || other.EfficiencyConfigs == null)
                    {
                        continue;
                    }

                    foreach (EfficiencyConfigData curve in other.EfficiencyConfigs)
                    {
                        if (curve != null && !string.IsNullOrEmpty(curve.Guid))
                        {
                            referenced.Add(curve.Guid);
                        }
                    }
                }
            }

            EfficiencyMaker.ResponseMatrixStore.DeleteRemoved(removed, referenced);
        }

        string userDirectory = BecquerelMonitor.Package.GetInstance().UserDirectory;

        string userDirectoryConfigDevice = BecquerelMonitor.Package.GetInstance().Device;

        string userDirectoryConfigDeviceDir = BecquerelMonitor.Package.GetInstance().DeviceDir;

        // Token: 0x04000328 RID: 808
        List<DeviceConfigInfo> deviceConfigList = new List<DeviceConfigInfo>();

        // Token: 0x04000329 RID: 809
        Dictionary<string, DeviceConfigInfo> deviceConfigMap = new Dictionary<string, DeviceConfigInfo>();

        // Token: 0x0400032A RID: 810
        bool listLoaded;

        // Token: 0x0400032C RID: 812
        static DeviceConfigManager instance = new DeviceConfigManager();

        // Token: 0x02000222 RID: 546
        // (Invoke) Token: 0x06001933 RID: 6451
        public delegate void DeviceConfigChangedEventHandler(object sender, DeviceConfigChangedEventArgs e);
    }
}
