using BecquerelMonitor.EfficiencyMaker;
using BecquerelMonitor.Properties;
using System;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace BecquerelMonitor
{
    /// <summary>
    /// Создание и пересоздание матрицы отклика для геометрии выбранной кривой
    /// эффективности.
    ///
    /// Что делает форма при открытии: ищет матрицу этой геометрии, проверяет её
    /// годность по отпечатку и говорит одно из трёх — нет, устарела, годна. У
    /// годной показывает подробности. Проверка нужна именно по отпечатку, а не
    /// по наличию файла: геометрию могли поправить после расчёта, и посчитать
    /// спектр по матрице чужой геометрии хуже, чем не посчитать вовсе.
    ///
    /// Счёт идёт в фоне, с прогрессом, оценкой остатка и отменой: даже минута
    /// без признаков жизни выглядит как зависшая программа. Оценка остатка
    /// берётся от времени УЖЕ посчитанных узлов, а не от их доли: узлы наверху
    /// шкалы дороже нижних, и пропорция «сделано к общему» врала бы.
    ///
    /// Сохранение — отдельной кнопкой и только по нажатию: посчитанная матрица
    /// живёт в памяти формы, пока человек не решил, что она ему нужна.
    ///
    /// ⛔ (`AMBER305`) Счёт — это фотонная матрица И раздел электрона пробы, рецептом
    /// склада корпуса: иначе разбор на матрице окна и на матрице склада расходится молча.
    /// </summary>
    public partial class ResponseMatrixForm : Form
    {
        readonly EfficiencyConfigData config;

        Label stateLabel, versionsLabel, progressLabel;
        Panel detailsPanel;
        string detailsText = "";
        ProgressBar progressBar;
        Button computeButton, cancelButton, saveButton, closeButton;
        NumericUpDown minEnergyBox, maxEnergyBox, nodesBox, binBox, historiesBox, threadsBox;

        /// <summary>
        /// ⛔ (`AMBER318`, решение Amber 07.11.2026 вопросником, дословно: «Свое поле, дефолт 800000 с
        /// остановкой по шуму») «Истории бета» — номинал историй на строку раздела электрона пробы.
        /// Умолчание — рецепт склада (<see cref="ElectronSectionRecipe.StoreHistories"/>); номинал
        /// идёт в клеймо раздела (`n=`), на ЦП строка считается до шума 3 % (не больше 8× номинала),
        /// на GPU — ровно номинал. Рычаг проб <see cref="ElectronSectionRecipe.Histories"/> окно не читает.
        /// </summary>
        NumericUpDown betaHistoriesBox;

        /// <summary>(`AMBER318`) Подсказка поля «Истории бета».</summary>
        ToolTip betaHistoriesTip;

        // (`AMBER219`) Галка «Use Nvidia GPU», её панель (носитель подсказки) и подсказка.
        Panel gpuPanel;
        GpuCheckBox gpuCheck;
        ToolTip gpuTip;

        /// <summary>Ответ <see cref="RmGpu.Probe"/> при открытии окна; null — не спрашивали.</summary>
        GpuProbe gpuProbe;

        /// <summary>(`AMBER261`) Ответ дочерней пробы GPU на весь сеанс приложения; null — ещё не спрашивали.</summary>
        static GpuProbe sessionGpuProbe;

        /// <summary>
        /// (П345) Сколько историй на узел НАБРАЛА прежняя матрица, вверх до миллиона и не
        /// выше поля; 0 — прежней нет или набрала не больше поля. Поле поднимается до него,
        /// пока стоит галка GPU (<see cref="ApplyGpuHistoriesFloor"/>).
        /// </summary>
        decimal gpuHistoriesFloor;

        /// <summary>Набранное прежней матрицей на узел, как есть, — для строки подробностей.</summary>
        double gpuSpentPerNode;

        /// <summary>Значение поля историй до подъёма под GPU; −1 — поле не поднималось.</summary>
        decimal historiesBeforeGpuFloor = -1;

        /// <summary>До чего поле поднято под GPU — чтобы снять подъём, только если его не трогали руками.</summary>
        decimal historiesRaisedForGpu;

        /// <summary>
        /// Подробности прежней матрицы, как их собрал <see cref="LoadExisting"/>; null — в
        /// подробностях уже другая матрица (посчитанная), и строку подъёма к ним не клеить.
        /// </summary>
        string existingDetails;

        /// <summary>
        /// С какой ошибки интеграла континуума строки предупреждать, %.
        ///
        /// Считается по ВЗВЕШЕННОЙ величине
        /// (<see cref="EfficiencyMaker.ResponseMatrix.ContinuumWeightedError"/>), а не
        /// по худшему узлу: довод «на контактной геометрии узел набирает доли
        /// процента» измерением не подтвердился — верх шкалы голодает и на
        /// контакте (11.25 % против 3.6 % на 662 той же геометрии), и порог 2 %
        /// по худшему узлу горел ВСЕГДА. Предупреждение, которое горит всегда,
        /// никто не читает (T15).
        ///
        /// Величина порога взята по замеру: цилиндр на 50 мм, умолчания (100
        /// узлов, 300 тыс. историй) дают 4.57 % взвешенной при 20.00 % худшей.
        /// То есть при умолчаниях на обычной геометрии порог молчит, а вчетверо
        /// большее число историй уводит величину к 2.3 % — предупреждение
        /// гаснет ровно от того действия, которое само же и советует.
        /// </summary>
        const double ContinuumNoiseWarnPercent = 5.0;

        CancellationTokenSource cancellation;
        ResponseMatrix computed;
        bool busy;

        // Номер ПОСЛЕДНЕГО запроса оценки времени. Загрузка формы дёргает
        // ValueChanged у пяти полей подряд, и без номера ярлык доставался
        // последней ФИНИШИРОВАВШЕЙ задаче, а не последней запрошенной.


        /// <summary>
        /// Матрица записана в склад (`AMBER48`). Вкладка Efficiency читает
        /// поколение матрицы из ЗАГОЛОВКА ФАЙЛА склада, а не из конфигурации, —
        /// после записи файл сменил поколение, и подпись «two generations side
        /// by side» обязана уйти тут же: вкладка видна за этим модальным окном
        /// (снимок Amber 18.09.2026, «Нажал сохранить… Предупреждение не
        /// исчезло»).
        /// </summary>
        public event EventHandler MatrixSaved;

        void OnMatrixSaved()
        {
            EventHandler handler = this.MatrixSaved;
            if (handler != null)
            {
                handler(this, EventArgs.Empty);
            }
        }

        public ResponseMatrixForm(EfficiencyConfigData config)
        {
            this.config = config;
            this.BuildLayout();
            this.LoadExisting();
            this.ProbeGpu();
        }

        ResponseMatrixOptions CurrentOptions()
        {
            var options = new ResponseMatrixOptions
            {
                MinEnergyKev = (double)this.minEnergyBox.Value,
                MaxEnergyKev = (double)this.maxEnergyBox.Value,
                NodeCount = (int)this.nodesBox.Value,
                BinKev = (double)this.binBox.Value,
                Histories = (int)this.historiesBox.Value,
                Threads = (int)this.threadsBox.Value
            };

            // (`AMBER219`) GPU считает только плоско — решение Amber 07.10.2026,
            // дословно: «Плоско, как склад». Останов по шуму 3 % в клеймо не
            // входит (`ComputeStamp`), так что матрица с него и матрица CPU с
            // остановом — одного клейма, различаются лишь набранной статистикой.
            if (this.UseGpu)
            {
                options.ContinuumErrorTarget = 0.0;
            }

            return options;
        }

        /// <summary>Галка GPU стоит и годна — счёт идёт на устройстве.</summary>
        bool UseGpu
        {
            get
            {
                return this.gpuCheck != null && this.gpuCheck.Checked && this.GpuUsable;
            }
        }

        /// <summary>
        /// GPU-путь годен для ЭТОГО окна: устройство и библиотека годны
        /// (<see cref="RmGpu.Probe"/>) И порт умеет сцену геометрии
        /// (<see cref="GpuPack.SceneProblem"/>, П253).
        /// </summary>
        bool GpuUsable
        {
            get
            {
                return this.gpuProbe != null && this.gpuProbe.Available && this.gpuSceneProblem == null;
            }
        }

        /// <summary>
        /// (П253) Чего GPU-порт не умеет в сцене этой геометрии; null — умеет. Снимается
        /// при открытии вместе с годностью устройства: геометрия окна за его жизнь не
        /// меняется (счёт берёт её клон из той же конфигурации).
        /// </summary>
        string gpuSceneProblem;

        /// <summary>
        /// (`AMBER219`) Годность GPU при открытии окна: негодная галка снята и
        /// выключена, причина — подсказкой на её панели; годная получает значение
        /// из общих настроек (`GlobalConfigInfo.UseGpuForResponseMatrix`, умолчание
        /// ВЫКЛ) и подсказку с именем карты. Сохранённое «вкл» на машине без GPU
        /// не трогается: это настройка приложения, а не этой машины.
        ///
        /// Подсказка собирается из ключей ресурсов по коду причины
        /// (<see cref="GpuProbeReason"/>), а не из английского текста пробы:
        /// текст пробы идёт в журнал, подпись окна обязана быть на языке окна.
        /// </summary>
        void ProbeGpu()
        {
            // ⛔ (`AMBER261`, 23.10.2026) Проба — дочерним процессом и один раз за сеанс:
            // сбой в драйвере NVIDIA прежде ронял приложение молча, на нажатии кнопки
            // «Матрица отклика...» (`RmGpu.ProbeIsolated`). Устройство за сеанс не
            // меняется, а упавшая проба второй раз не пускается.
            if (sessionGpuProbe == null)
            {
                Stopwatch clock = Stopwatch.StartNew();
                sessionGpuProbe = RmGpu.ProbeIsolated(RmGpu.DefaultPath);
                Trace.WriteLine("Response matrix: GPU check (child process, "
                                + clock.Elapsed.TotalSeconds.ToString("F1", CultureInfo.InvariantCulture) + " s): "
                                + (sessionGpuProbe.Available
                                    ? "available, " + sessionGpuProbe.DeviceName + ", " + sessionGpuProbe.BuildInfo
                                    : "not available, " + sessionGpuProbe.ReasonCode + ": " + sessionGpuProbe.Reason));
            }

            this.gpuProbe = sessionGpuProbe;
            // ⛔ (П253, 14.10.2026) Сцена, которую GPU-порт не умеет (изотропное поле ISO),
            // — тот же «критерий расчёта не удовлетворён», что и негодное устройство
            // (постановка `AMBER219`: «галка недоступна к выбору и ToolTip с объяснением
            // причины»). Прежде галка оставалась годной, и счёт отказывал уже ПОСЛЕ
            // нажатия «Посчитать» — внутренним русским текстом упаковщика в английском
            // окне, а таблица κ пар на ЦП при этом продолжала считать в фоне (замер П253).
            this.gpuSceneProblem = this.config != null && this.config.HasGeometry
                ? GpuPack.SceneProblem(this.config.Geometry, this.CurrentOptions())
                : null;
            string tip;
            if (this.gpuProbe.Available && this.gpuSceneProblem != null)
            {
                // Ключ ресурса заводит распорядитель (общий `Resources.resx` занят другой
                // полосой); до того — английский текст, как у `ResponseMatrixCloseUnsaved`.
                tip = Resources.ResourceManager.GetString("ResponseMatrixGpuSceneIso", Resources.Culture);
                if (string.IsNullOrEmpty(tip))
                {
                    tip = "Not available for this geometry: the isotropic field (ISO) scene is not ported to the GPU. "
                          + "The matrix is computed on the CPU.";
                }
            }
            else if (this.gpuProbe.Available)
            {
                tip = string.Format(CultureInfo.InvariantCulture, Resources.ResponseMatrixGpuReady,
                                    this.gpuProbe.DeviceName,
                                    ComputeCapability(this.gpuProbe.ComputeCapability),
                                    CudaVersion(this.gpuProbe.DriverVersion));
            }
            else
            {
                switch (this.gpuProbe.ReasonCode)
                {
                    case GpuProbeReason.NoLibrary:
                        tip = Resources.ResponseMatrixGpuNoLibrary;
                        break;
                    case GpuProbeReason.LoadFailed:
                        tip = string.Format(CultureInfo.InvariantCulture, Resources.ResponseMatrixGpuLoadFailed, this.gpuProbe.Reason);
                        break;
                    case GpuProbeReason.OldLibrary:
                        tip = Resources.ResponseMatrixGpuOldLibrary;
                        break;
                    case GpuProbeReason.PhysicsMismatch:
                        tip = string.Format(CultureInfo.InvariantCulture, Resources.ResponseMatrixGpuPhysicsMismatch,
                                            this.gpuProbe.LibraryPhysics, ResponseMatrix.PhysicsVersion);
                        break;
                    case GpuProbeReason.NoDevice:
                        tip = Resources.ResponseMatrixGpuNoDevice;
                        break;
                    case GpuProbeReason.DriverTooOld:
                        tip = string.Format(CultureInfo.InvariantCulture, Resources.ResponseMatrixGpuDriverTooOld,
                                            CudaVersion(this.gpuProbe.DriverVersion), CudaVersion(this.gpuProbe.RuntimeVersion));
                        break;
                    case GpuProbeReason.DeviceTooOld:
                        tip = string.Format(CultureInfo.InvariantCulture, Resources.ResponseMatrixGpuDeviceTooOld,
                                            this.gpuProbe.DeviceName, ComputeCapability(this.gpuProbe.ComputeCapability),
                                            ComputeCapability(RmGpu.MinComputeCapability));
                        break;
                    case GpuProbeReason.ProbeCrashed:
                        tip = string.Format(CultureInfo.InvariantCulture, Resources.ResponseMatrixGpuProbeCrashed,
                                            RmGpu.ExitCodeText(this.gpuProbe.ChildExitCode));
                        break;
                    case GpuProbeReason.ProbeTimeout:
                        tip = string.Format(CultureInfo.InvariantCulture, Resources.ResponseMatrixGpuProbeTimeout,
                                            RmGpu.ProbeChildTimeoutMs / 1000);
                        break;
                    default:
                        tip = string.Format(CultureInfo.InvariantCulture, Resources.ResponseMatrixGpuRuntimeError, this.gpuProbe.Reason);
                        break;
                }
            }

            // (`AMBER263`) Блоком по 80 знаков, как прочие подсказки приложения: одной строкой
            // подсказка уходила за край окна (снимок Amber 23.10.2026).
            tip = AppUi.WrapTip(tip);
            this.gpuTip.SetToolTip(this.gpuPanel, tip);
            this.gpuTip.SetToolTip(this.gpuCheck, tip);
            // Негодная галка остаётся живой для мыши (ради подсказки), но
            // рисуется выключенной и не переключается — `GpuCheckBox`.
            this.gpuCheck.Unavailable = !this.GpuUsable;
            if (this.GpuUsable)
            {
                GlobalConfigManager manager = GlobalConfigManager.GetInstance();
                this.gpuCheck.Checked = manager != null && manager.GlobalConfig != null
                                        && manager.GlobalConfig.UseGpuForResponseMatrix;
            }

            this.ApplyGpuHistoriesFloor();
        }

        /// <summary>«8.6» из 86 — как печатает `nvidia-smi`.</summary>
        static string ComputeCapability(int cc)
        {
            return string.Format(CultureInfo.InvariantCulture, "{0}.{1}", cc / 10, cc % 10);
        }

        /// <summary>«13.0» из 13000 — версия драйвера/рантайма CUDA числом рантайма.</summary>
        static string CudaVersion(int v)
        {
            return string.Format(CultureInfo.InvariantCulture, "{0}.{1}", v / 1000, (v % 1000) / 10);
        }

        /// <summary>
        /// Переключение галки — сразу в общие настройки и на диск (постановка
        /// Amber: «запоминается глобально в приложении»). Пока окно только
        /// раскладывается, галка выключена и сюда не попадает; выключенная
        /// (негодная) галка значение не пишет.
        /// </summary>
        void GpuCheckChanged(object sender, EventArgs e)
        {
            this.ApplyGpuHistoriesFloor();
            if (!this.GpuUsable)
            {
                return;
            }

            GlobalConfigManager manager = GlobalConfigManager.GetInstance();
            if (manager == null || manager.GlobalConfig == null)
            {
                return;
            }

            if (manager.GlobalConfig.UseGpuForResponseMatrix != this.gpuCheck.Checked)
            {
                manager.GlobalConfig.UseGpuForResponseMatrix = this.gpuCheck.Checked;
                manager.SaveConfigFile();
            }
        }

        // ------------------------------------------------------------------
        // Состояние
        // ------------------------------------------------------------------

        void LoadExisting()
        {
            // ⛔ ШТАТНОЕ ЧИСЛО ИСТОРИЙ СНИМАЕТСЯ С ПОЛЯ ДО ТОГО, КАК ЕГО ТРОНУТ.
            // На входе сюда поле стоит на умолчании разметки (3 млн, `A39`), и
            // это единственное место, где умолчание ещё известно: ниже поле
            // перепишется тем, чем посчитана прежняя матрица.
            decimal nominalHistories = this.historiesBox.Value;
            // (`AMBER318`) Номинал раздела электрона — тем же приёмом: умолчание разметки (рецепт склада).
            decimal nominalBetaHistories = this.betaHistoriesBox.Value;

            if (this.config == null || !this.config.HasGeometry)
            {
                this.stateLabel.Text = Resources.ResponseMatrixNoGeometry;
                this.ShowVersions(0, 0, false);
                this.SetDetails("");
                this.computeButton.Enabled = false;
                return;
            }

            // ⛔ (`AMBER267`) Без кривой «Посчитать» заперта, и об этом сказано
            // первой строкой подробностей — и у посчитанной матрицы тоже.
            this.computeButton.Enabled = this.CanCompute;

            // ⛔ (`A50`) ОТКАЗ ЧИТАТЬ МАТРИЦУ СПРАШИВАЕТСЯ У САМОГО ЧТЕНИЯ, а не
            // угадывается по заголовку. Причину знает `Load`, и она называет
            // себя (`MatrixRefusal`); форма обязана сказать её словами.
            MatrixRefusal refusal;
            int fileFormat;
            // (`AMBER186`) Матрица, записанная этим окном и ждущая сохранения
            // конфигурации прибора, новее склада — показывается она.
            this.shownSource = ResponseMatrixStore.EditingSource(this.config.Guid);
            ResponseMatrix existing = ResponseMatrixStore.Load(this.config.Guid, this.shownSource,
                                                              out refusal, out fileFormat);
            if (existing == null)
            {
                this.SayRefusal(refusal, fileFormat);

                // E18. Матрицы ещё нет — а именно за первым расчётом форму и
                // открывают. Раньше поля стояли на умолчаниях разметки, и
                // человек, выставивший кривой нижнюю границу 20 кэВ, молча
                // получал матрицу с 30: кривая и матрица описывают ОДИН прибор
                // в ОДНОЙ геометрии, и разъехавшийся диапазон — не выбор, а
                // недосмотр. Границы берём у кривой.
                this.SetDetails(this.WithNoCurveNote(this.ApplyCurveRange()));
                return;
            }

            // Параметры берутся ИЗ САМОЙ матрицы, где они и сохранены:
            // сравнивать её с тем, что сейчас выставлено в полях, значило бы
            // объявлять устаревшей любую матрицу, стоило человеку тронуть
            // ползунок. Восстанавливать их из краёв сетки тоже нельзя —
            // `exp(log(30))` даёт 30.000000000000004, и отпечаток не сходится.
            int physics = ResponseMatrix.PhysicsFromStamp(existing.Stamp);
            bool versionsMatch = physics == ResponseMatrix.PhysicsVersion;
            bool valid = versionsMatch && existing.IsValidFor(this.config.Geometry);
            this.stateLabel.Text = valid
                ? this.ValidState(existing)
                : versionsMatch
                    ? Resources.ResponseMatrixStateStale
                    : Resources.ResponseMatrixStateStaleVersions;
            // (`AMBER274`, `Д6`) Формат — ФАЙЛА (11 без раздела электронов, 12 с ним), а не
            // нынешний номер кода: прежде у файла формата 11 окно печатало «формат 12».
            this.ShowVersions(physics, fileFormat, !versionsMatch);
            this.computeButton.Text = Resources.ResponseMatrixRecompute;

            // Поля выставляются по тому, чем матрица посчитана, — чтобы
            // «Пересчитать» повторяло её, а не умолчания формы. С зажимом в
            // границы контролов: `.rmx` с параметрами вне диапазонов UI (чужой
            // или посчитанный другой сборкой) ронял форму
            // ArgumentOutOfRangeException, и матрицу нельзя было даже
            // пересчитать.
            if (existing.Options != null)
            {
                SetClampedDouble(this.minEnergyBox, existing.Options.MinEnergyKev);
                SetClampedDouble(this.maxEnergyBox, existing.Options.MaxEnergyKev);
                SetClamped(this.nodesBox, existing.Options.NodeCount);
                SetClampedDouble(this.binBox, existing.Options.BinKev);

                // ⛔ ИСТОРИЙ — НЕ НИЖЕ ШТАТНОГО. Число историй — УСИЛИЕ, а не
                // содержание (так и сказано в `ComputeStamp` про цели останова),
                // и наследовать его от УСТАРЕВШЕЙ матрицы значит повторять её
                // шум. Найдено 05.09.2026 разбором `A122`: подъём умолчания до
                // 3 млн (`A39`) не доехал до кнопки «Пересчитать» — форма
                // подставляла 300 000 из прежнего файла, и `a6ac85bb` 04.09
                // получила вдесятеро меньше трёх соседей, поднятых рукой.
                // Границы, узлы и бин выше наследуются по-прежнему: они —
                // содержание, другая сетка даёт другую матрицу и другое клеймо.
                // Матрица, посчитанная ГУЩЕ штатного, тоже наследуется —
                // правило `T36` «посчитана гуще штатной — не понижать».
                SetClamped(this.historiesBox,
                           Math.Max(existing.Options.Histories, nominalHistories));

                // ⛔ (П345, 20.10.2026) ПОД GPU — НЕ НИЖЕ НАБРАННОГО. Матрица ЦП с
                // остановом по шуму набирает на узел больше заказанного (на складе
                // Amber — до 20.4 млн при заказанных 3), а GPU считает только плоско
                // (`AMBER219`), и «Пересчитать» с галкой давало 3 млн: шум 2.9 → ~7.6 %,
                // молча. Решение Amber 20.10.2026 вопросником, дословно: «Да, не ниже
                // набранного (Рекомендую)». Сам подъём — по галке, ниже.
                if (existing.NodeCount > 0 && existing.HistoriesSpent > 0)
                {
                    this.gpuSpentPerNode = (double)existing.HistoriesSpent / existing.NodeCount;
                    decimal floor = Math.Min(this.historiesBox.Maximum,
                                             (decimal)(Math.Ceiling(this.gpuSpentPerNode / 1e6) * 1e6));
                    this.gpuHistoriesFloor = floor > this.historiesBox.Value ? floor : 0;
                }
            }

            // (`AMBER318`) Номинал раздела — тем же правилом, что фотонные истории: не ниже штатного,
            // а раздел, посчитанный гуще штатного, наследуется (`T36`). Номинал прежнего раздела —
            // его клеймо (`n=`): «Пересчитать» с ним даёт то же клеймо, и раздел переносится без счёта.
            int sectionNominal;
            if (existing.ElectronSection != null
                && int.TryParse(existing.ElectronSection.StampField("n"), NumberStyles.Integer, CultureInfo.InvariantCulture,
                                out sectionNominal))
            {
                SetClamped(this.betaHistoriesBox, Math.Max(sectionNominal, nominalBetaHistories));
            }

            // E18 (б). Матрица есть — она и выигрывает: поля обязаны повторять
            // ТО, ЧЕМ ОНА ПОСЧИТАНА, иначе «Пересчитать» даст другую матрицу.
            // Но кривую с тех пор могли пересчитать в другом диапазоне, и это
            // расхождение надо НАЗЫВАТЬ, а не прятать: молчащее несогласие
            // ровно того сорта, из-за которого и заведена эта правка.
            this.existingDetails = this.WithNoCurveNote(
                this.Describe(existing) + this.DescribeRangeMismatch(existing)
                + DescribeInheritedHistories(existing, nominalHistories)
                + this.DescribePending());
            this.SetDetails(this.existingDetails);
        }

        /// <summary>
        /// ⛔ (`AMBER267`, решение Amber 28.10.2026 вопросником, дословно:
        /// «Пометка в окне матрицы + не давать считать матрицу, пока не будет
        /// посчитана кривая эффективности») Считать можно только при геометрии
        /// И посчитанной кривой. Прежде кнопка требовала одной геометрии:
        /// пользователь сохранил геометрию без «Посчитать из геометрии»,
        /// посчитал матрицу, окно сказало «Годна для текущей геометрии», а
        /// разбор FSA отказывал — кривая пустая.
        /// </summary>
        bool CanCompute
        {
            get { return this.config != null && this.config.HasGeometry && this.config.HasCurve; }
        }

        /// <summary>
        /// (`AMBER267`) Подробности с пометкой «кривая не посчитана» первой
        /// строкой — у геометрии без кривой; иначе подробности как есть.
        /// </summary>
        string WithNoCurveNote(string details)
        {
            if (this.config == null || !this.config.HasGeometry || this.config.HasCurve)
            {
                return details;
            }

            return string.IsNullOrEmpty(details)
                ? Resources.ResponseMatrixNoCurve
                : Resources.ResponseMatrixNoCurve + Environment.NewLine + details;
        }

        /// <summary>
        /// (П345) Поле историй под галку GPU: стоит галка и годна — поле не ниже набранного
        /// прежней матрицей на узел (<see cref="gpuHistoriesFloor"/>); галку сняли — поле
        /// возвращается к прежнему значению, если после подъёма его не трогали руками (ЦП
        /// сам доберёт останов по шуму). Подъём называется строкой подробностей прежней
        /// матрицы. Зовут <see cref="ProbeGpu"/> (галка ставится из общих настроек) и
        /// <see cref="GpuCheckChanged"/>; занятая форма галку не переключает.
        ///
        /// Клеймо от числа историй не зависит (`ComputeStamp`: усилие, а не содержание),
        /// так что подъём меняет только набранную статистику.
        /// </summary>
        void ApplyGpuHistoriesFloor()
        {
            if (this.busy || this.historiesBox == null)
            {
                return;
            }

            if (this.UseGpu)
            {
                if (this.gpuHistoriesFloor > this.historiesBox.Value)
                {
                    this.historiesBeforeGpuFloor = this.historiesBox.Value;
                    SetClamped(this.historiesBox, this.gpuHistoriesFloor);
                    this.historiesRaisedForGpu = this.historiesBox.Value;
                }
            }
            else if (this.historiesBeforeGpuFloor >= 0)
            {
                if (this.historiesBox.Value == this.historiesRaisedForGpu)
                {
                    SetClamped(this.historiesBox, this.historiesBeforeGpuFloor);
                }

                this.historiesBeforeGpuFloor = -1;
            }

            if (this.existingDetails != null)
            {
                this.SetDetails(this.existingDetails
                                + (this.historiesBeforeGpuFloor >= 0
                                    ? Environment.NewLine + string.Format(CultureInfo.InvariantCulture,
                                          Resources.ResponseMatrixGpuSpentHistories,
                                          this.gpuSpentPerNode, this.historiesRaisedForGpu)
                                    : ""));
            }
        }

        /// <summary>
        /// (`AMBER186`) Откуда показана матрица: со склада или из временного
        /// файла, ждущего сохранения конфигурации прибора.
        /// </summary>
        ResponseMatrixSource shownSource = ResponseMatrixSource.Store;

        /// <summary>
        /// Матрицу записали во временный файл (`AMBER186`): вкладке прибора —
        /// пометить конфигурацию изменённой, иначе вопрос «сохранить?» не
        /// прозвучит, и временный снимется при закрытии формы молча.
        /// </summary>
        public bool MatrixSavedPending { get; private set; }

        /// <summary>Строка «ждёт сохранения конфигурации» — только у временной.</summary>
        string DescribePending()
        {
            return this.shownSource == ResponseMatrixSource.Pending
                ? Environment.NewLine + Resources.ResponseMatrixPendingNote
                : "";
        }

        /// <summary>
        /// Назвать СЛОВАМИ, почему матрица не прочиталась (`A50`, решение Amber
        /// 05.09.2026: «матрица формата 6, нужен 7 — пересчитайте»).
        ///
        /// Прежде форма причину не спрашивала, а ВЫВОДИЛА: заглядывала в
        /// заголовок сама (<see cref="ResponseMatrix.PeekVersions"/>) и на любой
        /// прочитанный заголовок говорила «устарела: посчитана другим
        /// поколением ПЕРЕНОСА». Это неправда дважды. У файла прежнего ФОРМАТА
        /// физика могла совпадать с нынешней — названа была не та причина, и
        /// номеров формата в предложении не стояло вовсе (они уходили в серую
        /// строку версий). У ОБРУБКА нынешнего формата совпадают и физика, и
        /// формат, а форма всё равно говорила «устарела» и красила строку
        /// версий красным — то есть указывала на согласные числа как на
        /// причину.
        ///
        /// Теперь причину называет само чтение, а заголовок читается только
        /// ради номера ФИЗИКИ для строки версий: в отказе его нет, а показать
        /// поколение матрицы человеку всё равно надо.
        /// </summary>
        void SayRefusal(MatrixRefusal refusal, int fileFormat)
        {
            int headerFormat, headerPhysics;
            bool header = ResponseMatrix.PeekVersions(ResponseMatrixStore.PathOf(this.config.Guid, this.shownSource),
                                                     out headerFormat, out headerPhysics);
            switch (refusal)
            {
                case MatrixRefusal.OldFormat:
                    this.stateLabel.Text = string.Format(CultureInfo.InvariantCulture,
                                                         Resources.ResponseMatrixStateOldFormat,
                                                         fileFormat, ResponseMatrix.FormatVersion);
                    this.ShowVersions(headerPhysics, fileFormat, true);
                    this.computeButton.Text = Resources.ResponseMatrixRecompute;
                    break;

                case MatrixRefusal.Unreadable:
                    // Файл наш и формат нынешний — чтение оборвалось на теле.
                    // Красным строку версий красить не за что: подсветка
                    // означает «поколения разошлись», а здесь они сошлись.
                    this.stateLabel.Text = Resources.ResponseMatrixStateUnreadable;
                    this.ShowVersions(headerPhysics, header ? headerFormat : 0,
                                      header && (headerPhysics != ResponseMatrix.PhysicsVersion
                                                 || !ResponseMatrix.IsCurrentFormat(headerFormat)));
                    this.computeButton.Text = Resources.ResponseMatrixRecompute;
                    break;

                case MatrixRefusal.NotOurs:
                    // Метки `BQRM` нет — поколений у такого файла не бывает, и
                    // печатать нечего, кроме нынешних.
                    this.stateLabel.Text = Resources.ResponseMatrixStateNotOurs;
                    this.ShowVersions(0, 0, false);
                    this.computeButton.Text = Resources.ResponseMatrixCompute;
                    break;

                default:
                    // `NoFile` — матрицу этой геометрии не считали вовсе.
                    this.stateLabel.Text = Resources.ResponseMatrixStateMissing;
                    this.ShowVersions(0, 0, false);
                    this.computeButton.Text = Resources.ResponseMatrixCompute;
                    break;
            }
        }

        /// <summary>
        /// Строка о том, что прежняя матрица посчитана РЕЖЕ штатного числа
        /// историй и поле поднято до штатного (`A122`). Пусто, когда матрица не
        /// беднее штатной: «поднято до 3 000 000» у матрицы на 3 000 000
        /// объясняло бы то, чего не происходило.
        ///
        /// ✅ Текст — В РЕСУРСАХ (`A187`, 06.09.2026). До этого дня он выбирался
        /// здесь по <c>CurrentUICulture</c> своей парой литералов: 05.09.2026
        /// общий `Resources.resx` правила другая полоса, и трогать его было
        /// нельзя. Ключ — `ResponseMatrixInheritedHistories`, обе культуры.
        ///
        /// ⛔ `F0`, а не `N0` (`A244`, решение Amber 05.09.2026): группировки
        /// разрядов в приложении нет вовсе — `N0` на инварианте дал бы
        /// «3,000,000», запятую в группах. Формат живёт В ЗНАЧЕНИИ ресурса, и
        /// перевод обязан его сохранить.
        /// </summary>
        static string DescribeInheritedHistories(ResponseMatrix matrix, decimal nominalHistories)
        {
            if (matrix == null || matrix.Options == null
                || matrix.Options.Histories >= nominalHistories)
            {
                return "";
            }

            return Environment.NewLine
                   + string.Format(CultureInfo.InvariantCulture,
                                   Resources.ResponseMatrixInheritedHistories,
                                   matrix.Options.Histories, nominalHistories);
        }

        static void SetClamped(NumericUpDown box, decimal value)
        {
            box.Value = Math.Min(box.Maximum, Math.Max(box.Minimum, value));
        }

        static void SetClampedDouble(NumericUpDown box, double value)
        {
            double bounded = Math.Min((double)box.Maximum, Math.Max((double)box.Minimum, value));
            SetClamped(box, (decimal)bounded);
        }

        /// <summary>
        /// Края кривой эффективности этой конфигурации, кэВ. Ложь — кривой нет
        /// (<see cref="EfficiencyConfigData.HasCurve"/>) или все точки в одной
        /// энергии, то есть диапазона из неё не выходит.
        ///
        /// Берётся МИНИМУМ и МАКСИМУМ, а не первая и последняя точка: порядок
        /// списка — соглашение, а не проверяемое свойство, и кривая, введённая
        /// руками или собранная из нескольких источников, может прийти
        /// неотсортированной. Цена проверки — один проход по десяткам точек.
        /// </summary>
        bool CurveRange(out double lo, out double hi)
        {
            lo = 0.0;
            hi = 0.0;
            if (this.config == null || !this.config.HasCurve)
            {
                return false;
            }

            bool any = false;
            foreach (ROIEfficiencyData point in this.config.Curve)
            {
                if (point == null || !(point.Energy > 0.0) || double.IsInfinity(point.Energy))
                {
                    continue;
                }

                if (!any || point.Energy < lo) lo = point.Energy;
                if (!any || point.Energy > hi) hi = point.Energy;
                any = true;
            }

            return any && hi > lo;
        }

        /// <summary>
        /// E18 (а): подставить в поля диапазон кривой, когда матрицы ещё нет.
        /// Возвращает строку для подробностей — пусто, если подставлять нечего.
        ///
        /// Берутся ТОЛЬКО границы. Число историй у кривой в клейме есть
        /// (`hist=` в <see cref="EfficiencyConfigData.ComputeStamp"/>), а узлы и
        /// бин выводятся из её сетки, но переносить их нельзя: кривая — один
        /// вектор, матрица — квадрат, и та же статистика на узел стоит здесь на
        /// порядки дороже. Умолчания формы для них подобраны замером (см.
        /// <see cref="ContinuumNoiseWarnPercent"/>), а границы — это не цена
        /// счёта, а постановка задачи: диапазон, в котором прибор описан.
        /// </summary>
        string ApplyCurveRange()
        {
            double lo, hi;
            if (!this.CurveRange(out lo, out hi))
            {
                // (в) кривой нет вовсе — остаются прежние умолчания разметки.
                return "";
            }

            SetClampedDouble(this.minEnergyBox, lo);
            SetClampedDouble(this.maxEnergyBox, hi);
            return string.Format(CultureInfo.InvariantCulture,
                                 Resources.ResponseMatrixRangeFromCurve, lo, hi);
        }

        /// <summary>
        /// E18 (б): строка о расхождении диапазонов кривой и готовой матрицы.
        /// Пусто, когда кривой нет или края сходятся. Порог — полкэВ: узлы
        /// матрицы кладутся по логарифмической сетке, и точное равенство краёв
        /// не гарантировано даже при одинаковой постановке.
        /// </summary>
        string DescribeRangeMismatch(ResponseMatrix matrix)
        {
            double lo, hi;
            if (matrix == null || matrix.NodeCount < 1 || !this.CurveRange(out lo, out hi))
            {
                return "";
            }

            double mlo = matrix.Energies[0];
            double mhi = matrix.Energies[matrix.NodeCount - 1];
            if (Math.Abs(mlo - lo) < 0.5 && Math.Abs(mhi - hi) < 0.5)
            {
                return "";
            }

            return Environment.NewLine + string.Format(CultureInfo.InvariantCulture,
                                                       Resources.ResponseMatrixRangeDiffers,
                                                       lo, hi, mlo, mhi);
        }

        /// <summary>
        /// Строка версий генерации. Ноль в версии матрицы — матрицы нет, тогда
        /// печатаются только текущие версии кода; несовпадение подсвечивается,
        /// потому что именно оно браковало матрицу молча.
        /// </summary>
        void ShowVersions(int matrixPhysics, int matrixFormat, bool mismatch)
        {
            this.versionsLabel.Text = matrixPhysics > 0 || matrixFormat > 0
                ? string.Format(CultureInfo.InvariantCulture, Resources.ResponseMatrixVersionsBoth,
                                matrixPhysics, matrixFormat,
                                ResponseMatrix.PhysicsVersion, ResponseMatrix.FormatVersion)
                : string.Format(CultureInfo.InvariantCulture, Resources.ResponseMatrixVersionsCurrent,
                                ResponseMatrix.PhysicsVersion, ResponseMatrix.FormatVersion);
            this.versionsLabel.ForeColor = mismatch ? Color.Firebrick : SystemColors.GrayText;
        }

        /// <summary>
        /// Число узлов в подробностях: сколько их СТАЛО и, если разошлось,
        /// сколько ЗАКАЗАНО в поле формы.
        ///
        /// Расходятся они законно и оба числа ВЕРНЫ: при <c>ResolveEdges</c>
        /// (умолчание) <c>BuildGrid(geometry)</c> добирает узлы вокруг K-краёв
        /// веществ пробы (`T42`), и сетка выходит длиннее заказанной — заказ 10
        /// даёт 12. На экране стояло одно число, и оно читалось как несогласие
        /// поля ввода с подробностями (`A93`).
        ///
        /// Вторая цифра печатается ТОЛЬКО при расхождении: «12 (заказано 12)»
        /// объясняло бы то, чего не происходило. У старой матрицы
        /// <c>Options</c> может не быть вовсе (по ней и поля формы не
        /// выставляются, см. <see cref="LoadExisting"/>) — тогда сравнивать не
        /// с чем, и печатается одно число.
        /// </summary>
        string DescribeNodes(ResponseMatrix matrix)
        {
            int made = matrix.NodeCount;
            if (matrix.Options == null || matrix.Options.NodeCount == made)
            {
                return made.ToString(CultureInfo.InvariantCulture);
            }

            return string.Format(CultureInfo.InvariantCulture,
                                 Resources.ResponseMatrixNodesRequested,
                                 made, matrix.Options.NodeCount);
        }

        /// <summary>
        /// ⛔ (`AMBER305`, решение Amber 05.11.2026 вопросником, дословно: «Строить в окне
        /// (Рекомендую)») РАЗДЕЛ ЭЛЕКТРОНА ПРОБЫ К ПОСЧИТАННОЙ МАТРИЦЕ — тем же рецептом и тем же
        /// построителем, что у склада корпуса (<see cref="ResponseMatrixBuilder.AttachElectronSection"/>).
        /// Прежде окно раздел только переносило, а склад строил, и разбор на матрице окна и на
        /// матрице склада расходился молча. Прежний раздел (несохранённый в окне, затем с диска)
        /// берётся без счёта, только если он ровно такой, какой дал бы счёт.
        ///
        /// Отмена уходит наверх как у всего счёта. Отказ раздела фотонную матрицу НЕ снимает:
        /// геометрия, которую фотоны считают, а раздел нет, прежде считалась, и часы счёта
        /// пропадать не должны; возвращается причина для строки хода, а состояние и подробности
        /// скажут, что нужен пересчёт. Отказ самого GPU-пути (<see cref="ThrownByGpuPath"/>) называется
        /// на языке окна с советом снять галку (`Н7`): внутренний текст библиотеки — только в журнал.
        /// Счёт идёт на потоке задачи, форма не тронута.
        /// </summary>
        static string AddElectronSection(GeometryModel geometry, ResponseMatrix matrix, ResponseElectronSection unsaved,
                                         string guid, ResponseMatrixSource source, RmGpu gpu, int threads,
                                         int histories, double errorTarget,
                                         IProgress<ResponseMatrixProgress> progress, CancellationToken token)
        {
            try
            {
                ResponseElectronSection previous = unsaved;
                if (previous == null)
                {
                    MatrixRefusal refusal;
                    int format;
                    ResponseMatrix stored = ResponseMatrixStore.Load(guid, source, out refusal, out format);
                    previous = stored != null ? stored.ElectronSection : null;
                }

                Stopwatch clock = Stopwatch.StartNew();
                // ⛔ (`AMBER318`) Номинал — из поля «Истории бета», цель останова — та же, что у фотонных
                // узлов этого счёта (на GPU — ноль: плоско, `AMBER219`).
                ElectronSectionOutcome outcome = ResponseMatrixBuilder.AttachElectronSection(
                    geometry, matrix, previous, gpu, threads, progress, token, null, histories, errorTarget);
                // «Посчитано за» в окне и в свойствах матрицы — всё ожидание человека, с разделом.
                matrix.BuildSeconds += clock.Elapsed.TotalSeconds;
                Trace.WriteLine("Response matrix: electron section " + outcome + ", "
                                + clock.Elapsed.TotalSeconds.ToString("F1", CultureInfo.InvariantCulture) + " s");
                return null;
            }
            catch (Exception ex) when (!token.IsCancellationRequested)
            {
                Trace.WriteLine("Response matrix: electron section not built: " + ex);
                return ThrownByGpuPath(ex)
                    ? string.Format(CultureInfo.InvariantCulture, Resources.ResponseMatrixGpuFailed, Resources.ResponseMatrixUseGpu)
                    : AppUi.Reason(ex);
            }
            catch (Exception) when (token.IsCancellationRequested)
            {
                // Отказ потока, совпавший с отменой (`AggregateException` из `Parallel.For`), — та же отмена.
                throw new OperationCanceledException(token);
            }
        }

        /// <summary>
        /// (`AMBER274`, полоса `a274w` 14.11.2026; решение Amber 14.11.2026 вопросником, дословно: «Да, отдельной полосой
        /// (Рекомендую)») РАЗДЕЛ СОБСТВЕННОЙ АКТИВНОСТИ КРИСТАЛЛА К ПОСЧИТАННОЙ МАТРИЦЕ — тем же входом, что у склада и
        /// замеров (<see cref="ResponseMatrixBuilder.AttachCrystalSection(GeometryModel, ResponseMatrix, EfficiencyConfigData)"/>),
        /// с полями ПРИБОРА <paramref name="device"/> (источник QF альф, форма групп альф): разбор
        /// (`FsaMatrixBinding.BindDevice`) сверяет раздел с рецептом того же прибора и берёт его. Кристалл без
        /// собственной активности (решает состав кристалла, а не имена нуклидов) — раздела нет и счёта нет, матрица
        /// побитно та же, что без этого шага. Счёт — секунды ЦП, и на GPU-пути тоже.
        /// Слой в разборе ВКЛЮЧЁН умолчанием с 15.11.2026 (`FsaAnalyzer.CrystalOwnLayer`, полоса `a274v`): годный раздел
        /// разбор вычитает. Отказ раздела фотонную матрицу и раздел электрона НЕ снимает: возвращается строка для хода на языке
        /// окна, внутренний текст причины — только в журнал (`AppLog`), как у отказа GPU (`Н7`).
        /// </summary>
        static string AddCrystalSection(GeometryModel geometry, ResponseMatrix matrix, EfficiencyConfigData device,
                                        IProgress<ResponseMatrixProgress> progress, CancellationToken token)
        {
            if (!FullSpectrumAnalysis.CrystalOwnActivityBuilder.HasOwnActivity(geometry))
            {
                return null;
            }

            token.ThrowIfCancellationRequested();
            if (progress != null)
            {
                progress.Report(new ResponseMatrixProgress { CrystalSection = true });
            }

            Stopwatch clock = Stopwatch.StartNew();
            string why;
            try
            {
                ResponseMatrixBuilder.AttachCrystalSection(geometry, matrix, device);
                CrystalSectionRefusal refusal;
                string detail;
                ResponseCrystalSection own = matrix.CrystalSectionFor(geometry, device, out refusal, out detail);
                why = own != null ? null : ResponseCrystalSection.RefusalText(refusal, detail);
            }
            catch (Exception ex)
            {
                matrix.CrystalSection = null;
                why = ex.ToString();
            }

            // ⛔ (`Д-1` критика `crit274w`) «Отмена» во время раздела — отмена всего счёта, как у фотонов и раздела
            // электрона (П291, Н6, решение Amber 14.10.2026: отменённый пересчёт `computed` не трогает). Построитель
            // раздела токена не принимает (секунды ЦП), поэтому отмена исполняется здесь, сразу по его окончании, — вне
            // `catch (Exception)`, иначе она проглатывалась и счёт кончался «Готово» с заменой прежнего результата.
            token.ThrowIfCancellationRequested();

            // «Посчитано за» — всё ожидание человека, с разделами.
            matrix.BuildSeconds += clock.Elapsed.TotalSeconds;
            Trace.WriteLine("Response matrix: crystal own-activity section "
                            + (why == null ? "built" : "not built: " + why) + ", "
                            + clock.Elapsed.TotalSeconds.ToString("F1", CultureInfo.InvariantCulture) + " s");
            return why == null ? null : SectionText("ResponseMatrixCrystalSectionFailed");
        }

        /// <summary>Строка раздела по имени ключа; свойств в `Resources.Designer.cs` у них нет.</summary>
        static string SectionText(string key)
        {
            return Resources.ResourceManager.GetString(key, Resources.Culture);
        }

        /// <summary>
        /// ⛔ (`AMBER305`) Состояние окна у матрицы, годной для геометрии: без годного раздела
        /// электронов нынешнего рецепта — «нужен пересчёт». Признак один, тот же, что читает разбор
        /// (<see cref="ResponseMatrix.NeedsElectronSection"/>, `FsaMatrixBinding`).
        /// </summary>
        string ValidState(ResponseMatrix matrix)
        {
            return matrix.NeedsElectronSection(this.config.Geometry)
                ? SectionText("ResponseMatrixStateNeedsSection")
                : Resources.ResponseMatrixStateValid;
        }

        /// <summary>
        /// Слой «собственная активность кристалла» в разборе включён — умолчание анализатора
        /// (<see cref="FullSpectrumAnalysis.FsaAnalyzer.CrystalOwnLayer"/>; с 15.11.2026 ВКЛ, полоса `a274v`). <see cref="crystalLayerForProbe"/> —
        /// только для пробы окна (положительный контроль подсказки при включённом слое), приложение его не ставит.
        /// </summary>
        static bool CrystalLayerOn
        {
            get { return crystalLayerForProbe ?? new FullSpectrumAnalysis.FsaAnalyzer().CrystalOwnLayer; }
        }

        /// <summary>Подмена признака слоя для пробы окна (отражением); null — умолчание анализатора.</summary>
        static bool? crystalLayerForProbe = null;

        /// <summary>
        /// (`AMBER274`, полоса `a274w` 14.11.2026) Строка подробностей о разделе собственной активности кристалла —
        /// той же сверкой, что у разбора (<see cref="ResponseMatrix.CrystalSectionFor(GeometryModel, EfficiencyConfigData, out CrystalSectionRefusal, out string)"/>
        /// с полями этого прибора): годен — чьи строки в нём (имена — из самого раздела, не из кода) и, при альфах, источник
        /// QF; нет или есть, но не годен (другой кристалл, физика, данные распада или рецепт прибора) — «пересчитайте»
        /// (с причиной словами окна), но ТОЛЬКО при включённом слое (<see cref="CrystalLayerOn"/>; решение Amber 14.11.2026
        /// «Только при включённом слое (Рекомендую)»). Кристалл без собственной активности — строки нет вовсе.
        /// </summary>
        string DescribeCrystalSection(ResponseMatrix matrix)
        {
            GeometryModel geometry = this.config != null ? this.config.Geometry : null;
            if (matrix == null || geometry == null
                || !FullSpectrumAnalysis.CrystalOwnActivityBuilder.HasOwnActivity(geometry))
            {
                return "";
            }

            CrystalSectionRefusal refusal;
            string detail;
            ResponseCrystalSection own = matrix.CrystalSectionFor(geometry, this.config, out refusal, out detail);
            if (own == null)
            {
                // ⛔ Решение Amber 14.11.2026 вопросником, дословно: «Только при включённом слое (Рекомендую)» — подсказка
                // «раздела нет, пересчитайте» (и «не годен, пересчитайте» — тот же совет) только когда слой в разборе
                // включён: при выключенном раздел разбору не нужен, и совет пересчитать матрицу человеку не нужен тоже.
                // Раздел при «Посчитать» считается всё равно.
                if (!CrystalLayerOn)
                {
                    return "";
                }

                return Environment.NewLine + SectionText(refusal == CrystalSectionRefusal.Missing
                    ? "ResponseMatrixCrystalSectionMissing"
                    : "ResponseMatrixCrystalSectionStale");
            }

            // имена в разделе — `nucid` базы («138LA»); человеку — «La-138» (`FsaSampleLibrary.PrettyName`)
            var names = new System.Collections.Generic.List<string>();
            foreach (CrystalOwnEntry entry in own.Entries)
            {
                string name = string.IsNullOrEmpty(entry.Nuclide) ? null : FullSpectrumAnalysis.FsaSampleLibrary.PrettyName(entry.Nuclide);
                if (name != null && !names.Contains(name))
                {
                    names.Add(name);
                }
            }

            string text = string.Format(CultureInfo.InvariantCulture, SectionText("ResponseMatrixCrystalSectionRows"),
                                        string.Join(", ", names.ToArray()));
            string recipeNote;
            if (ResponseCrystalSection.RecipeFor(geometry, this.config, out recipeNote).HasAlpha)
            {
                // источник — строка таблицы, по которой рецепт взят (поле прибора пусто — строка «по веществу»)
                string source = this.config.AlphaQuenchingSource;
                FullSpectrumAnalysis.ScintAlphaQuenching.Law law = FullSpectrumAnalysis.ScintAlphaQuenching.Find(
                    EfficiencySimulator.ScintillatorNameOf(geometry), string.IsNullOrEmpty(source) ? null : source);
                text += string.Format(CultureInfo.InvariantCulture, SectionText("ResponseMatrixCrystalSectionAlphas"),
                                      law != null ? law.Source : source);
            }

            return Environment.NewLine + text;
        }

        /// <summary>
        /// (`AMBER305`) Строка подробностей о разделе электрона: есть и годен — сколько строк;
        /// нет или негоден — что это значит и что делать; строка отчёта FSA при `Missing` не
        /// печатается вовсе (`FSAReportView.SampleBetaText`), окно называет это само.
        /// У сцены изотропного поля раздела не бывает — строки нет.
        /// </summary>
        string DescribeElectronSection(ResponseMatrix matrix)
        {
            GeometryModel geometry = this.config != null ? this.config.Geometry : null;
            if (matrix == null || geometry == null || geometry.Scene == GeometrySceneKind.Iso)
            {
                return "";
            }

            ElectronSectionRefusal refusal;
            ResponseElectronSection section = matrix.ElectronSectionFor(geometry, out refusal);
            return Environment.NewLine + (section != null
                ? string.Format(CultureInfo.InvariantCulture,
                                SectionText("ResponseMatrixSectionRows"),
                                section.NodeCount, section.LineCount, section.BranchCount)
                : SectionText("ResponseMatrixSectionMissing"));
        }

        string Describe(ResponseMatrix matrix)
        {
            // ⛔ (П292, находка П291; решение Amber 14.10.2026 вопросником, дословно:
            // «“file: not saved” / “не сохранена”». Описание выбранного: «Пока матрица не
            // сохранена — слова вместо числа; после «Сохранить» — размер нового файла.
            // Один ключ en/ru.») Посчитанная в окне и ещё НЕ записанная матрица файла не
            // имеет: `FileSize` отвечал размером файла ПРЕЖНЕЙ матрицы на складе (замер
            // П291: склад 65 252 байта при 74 КБ данных новой) или нулём, если склада нет, —
            // оба неправда о ЭТОЙ матрице. Теперь у неё формат `ResponseMatrixDetailsNotSaved`
            // (те же четыре строки, в третьей вместо «файл: N КБ» — слова); «Сохранить»
            // (`SaveClick`) ставит `savedComputed` ДО этого вызова, и тогда матрица
            // перестаёт быть несохранённой — размер читается с только что записанного файла.
            // Матрица со склада (`LoadExisting`) — не `computed`, прежний текст побайтно.
            // ⚠ Новый формат — копия прежнего, отличается ТОЛЬКО третьей строкой: правя
            // `ResponseMatrixDetails`, править и его (проба `MatrixWindowDetailsProbeP292`,
            // раздел S0, сверяет строки 1, 2, 4 и начало третьей слово в слово).
            bool unsaved = object.ReferenceEquals(matrix, this.computed) && this.HasUnsavedResult;
            long fileBytes = unsaved
                ? 0
                : ResponseMatrixStore.FileSize(this.config.Guid, this.shownSource);
            return string.Format(CultureInfo.InvariantCulture,
                                 unsaved ? Resources.ResponseMatrixDetailsNotSaved : Resources.ResponseMatrixDetails,
                                 this.DescribeNodes(matrix),
                                 matrix.Energies[0],
                                 matrix.Energies[matrix.NodeCount - 1],
                                 matrix.BinKev,
                                 matrix.Histories,
                                 matrix.DataBytes / 1024.0,
                                 fileBytes / 1024.0,
                                 // ⚠ ЕДИНСТВЕННОЕ место файла, оставленное на
                                 // культуре потока (`A244`): это ДАТА, а не
                                 // число. Дробной части у неё нет, правило
                                 // Amber про разделитель её не касается, а
                                 // инвариант дал бы русскому пользователю
                                 // американский порядок «09/05/2026». Обратной
                                 // стороны у неё тоже нет: в файл время уходит
                                 // тиками (`CreatedUtc.Ticks`), а не текстом,
                                 // так что «записали точкой — прочли запятой»
                                 // здесь невозможно.
                                 matrix.CreatedUtc.ToLocalTime().ToString("g", CultureInfo.CurrentCulture),
                                 matrix.BuildSeconds)
                   + DescribeFingerprint(matrix)
                   + this.DescribeElectronSection(matrix)
                   + this.DescribeCrystalSection(matrix);
        }

        /// <summary>
        /// Строка про ОТПЕЧАТОК ТЕЛА (`A121`, решение Amber 05.09.2026): первые
        /// 16 знаков SHA-256 строк матрицы — чтобы «те же числа» проверялось
        /// глазами так же однострочно, как «то же клеймо» — версиями. Три
        /// состояния: у файла до 05.09.2026 хвоста нет («не записан»); у
        /// свежего — сходится; у правленого тела — НЕ СХОДИТСЯ, и это надо
        /// видеть. У только что посчитанной и ещё не сохранённой матрицы
        /// отпечатка нет вовсе — он снимается с байтов файла.
        ///
        /// ✅ Текст — В РЕСУРСАХ (`A187`, 06.09.2026), четырьмя ключами
        /// `ResponseMatrixFingerprint*`: подпись строки и три её состояния.
        /// Раньше выбирался здесь по <c>CurrentUICulture</c> — по той же
        /// причине, что у <see cref="DescribeInheritedHistories"/>.
        ///
        /// ⚠ Три состояния — три ОТДЕЛЬНЫХ ключа, а не склейка подписи с
        /// хвостом: в другом языке хвост может стоять перед числом, и склейка
        /// связала бы переводчику руки.
        /// </summary>
        static string DescribeFingerprint(ResponseMatrix matrix)
        {
            string value;
            if (matrix == null || string.IsNullOrEmpty(matrix.BodyFingerprint))
            {
                value = Resources.ResponseMatrixFingerprintNone;
            }
            else
            {
                string head = matrix.BodyFingerprint.Substring(0, 16) + "…";
                value = matrix.StoredBodyFingerprint == null
                    ? string.Format(CultureInfo.InvariantCulture,
                                    Resources.ResponseMatrixFingerprintNotStored, head)
                    : matrix.BodyFingerprintMatches
                        ? head
                        : string.Format(CultureInfo.InvariantCulture,
                                        Resources.ResponseMatrixFingerprintMismatch, head);
            }

            return Environment.NewLine
                   + string.Format(CultureInfo.InvariantCulture,
                                   Resources.ResponseMatrixFingerprint, value);
        }

        // ⛔ (`A46`) ПРЕДВАРИТЕЛЬНОЙ ОЦЕНКИ ВРЕМЕНИ БОЛЬШЕ НЕТ — решение Amber
        // 02.09.2026 «убирай ETA, оно всегда врёт». Здесь стоял
        // `UpdateEstimateAsync`, считавший её в фоне при каждой правке поля
        // (полторы-две секунды на каждую). Разбор, почему точной она стать не
        // могла, — в `A44`; код в коммите 818732b2.
        //
        // ⚠ `Duration` остался: время СЧИТАННОЙ матрицы («Done in 5:06», «took
        // 57 s» в её свойствах) — это факт о результате, а не прогноз хода.

        static string Duration(double seconds)
        {
            if (seconds < 0.0)
            {
                return "?";
            }

            TimeSpan span = TimeSpan.FromSeconds(seconds);
            return span.TotalHours >= 1.0
                ? string.Format(CultureInfo.InvariantCulture, "{0:%h}:{0:mm}:{0:ss}", span)
                : string.Format(CultureInfo.InvariantCulture, "{0:%m}:{0:ss}", span);
        }

        // ------------------------------------------------------------------
        // Счёт
        // ------------------------------------------------------------------

        async void ComputeClick(object sender, EventArgs e)
        {
            if (this.busy || !this.CanCompute)
            {
                return;
            }

            GeometryModel geometry = this.config.Geometry.Clone();
            ResponseMatrixOptions options = this.CurrentOptions();
            // (`AMBER318`) Номинал раздела электрона — из своего поля, снимается до `SetBusy`, как всё прочее.
            int betaHistories = (int)this.betaHistoriesBox.Value;
            // ⛔ (`AMBER219`) Решение «GPU или CPU» снимается с галки ДО `SetBusy`:
            // занятая форма галку выключает, а `UseGpu` читает именно `Enabled`
            // — снятое после, оно всегда говорило бы «CPU». Оплачено 07.10.2026
            // на первой же проверке экраном: цель останова стояла нулём (её
            // `CurrentOptions` снял вовремя), а счёт пошёл на ЦП плоско, 3 млн
            // историй на узел, — ни строка хода, ни загрузка GPU этого не прятали.
            bool useGpu = this.UseGpu;
            this.computingOnGpu = useGpu;
            this.photonShare = geometry.Scene == GeometrySceneKind.Iso ? 1.0 : PhotonProgressShare;
            ResponseElectronSection unsavedSection = this.computed != null ? this.computed.ElectronSection : null;
            string guid = this.config.Guid;
            ResponseMatrixSource source = this.shownSource;
            string sectionFailure = null;
            // (`AMBER274`, `a274w`) Раздел собственной активности кристалла — с полями ЭТОГО прибора (источник QF альф,
            // форма групп): тем же рецептом его сверит разбор (`FsaMatrixBinding.BindDevice`).
            EfficiencyConfigData device = this.config;
            string crystalFailure = null;
            this.cancellation = new CancellationTokenSource();
            this.SetBusy(true);
            this.progressBar.Value = 0;

            // Полоса — в ТЫСЯЧНЫХ ДОЛЯХ, а не в узлах (`W27`). Узлами её мерить
            // нельзя по двум причинам сразу: при останове по шуму узел
            // проходится до трёх раз, и полоса замирала полной с сотого прогона
            // из трёхсот; а сетка при `ResolveEdges` (умолчание) добирает узлы
            // на К-краях вещества, и `NodeCount` из поля формы меньше
            // фактической длины сетки даже при одном проходе.
            this.progressBar.Maximum = ProgressScale;

            var progress = new Progress<ResponseMatrixProgress>(this.ShowProgress);
            try
            {
                CancellationToken token = this.cancellation.Token;
                ResponseMatrix matrix = await Task.Run(
                    () =>
                    {
                        if (!useGpu)
                        {
                            ResponseMatrix onCpu = ResponseMatrixBuilder.Build(geometry, options, progress, token);
                            sectionFailure = AddElectronSection(geometry, onCpu, unsavedSection, guid, source, null,
                                                                options.Threads, betaHistories, options.ContinuumErrorTarget,
                                                                progress, token);
                            crystalFailure = AddCrystalSection(geometry, onCpu, device, progress, token);
                            return onCpu;
                        }

                        try
                        {
                            // (`AMBER219`) Устройство берётся на время счёта и отдаётся
                            // в `finally`: контекст CUDA между счётами держать незачем,
                            // а живым должен быть один `RmGpu` на процесс.
                            ResponseMatrix onGpu;
                            using (var gpu = new RmGpu(RmGpu.DefaultPath, RmGpu.DefaultStackBytes))
                            {
                                onGpu = GpuBuild.Build(gpu, geometry, options, progress, token, null);
                                sectionFailure = AddElectronSection(geometry, onGpu, unsavedSection, guid, source, gpu,
                                                                    options.Threads, betaHistories, 0.0, progress, token);
                            }

                            // (`a274w`) раздел слоя кристалла — на ЦП, устройство уже отдано
                            crystalFailure = AddCrystalSection(geometry, onGpu, device, progress, token);
                            return onGpu;
                        }
                        catch (Exception ex)
                        {
                            // (П291, Н7) Разбор — ЗДЕСЬ, на месте отказа: стек исключения
                            // полон от бросившего до этой рамки, и чтение его не зависит
                            // от того, как `await` перебросит исключение дальше.
                            if (ThrownByGpuPath(ex))
                            {
                                throw new GpuRunFailedException(ex);
                            }

                            throw;
                        }
                    },
                    token);

                this.computed = matrix;
                this.progressBar.Value = this.progressBar.Maximum;
                this.progressLabel.Text = string.Format(CultureInfo.InvariantCulture,
                    Resources.ResponseMatrixDone, Duration(matrix.BuildSeconds))
                    + ContinuumNoiseNote(matrix)
                    + (sectionFailure != null
                        ? " " + string.Format(CultureInfo.InvariantCulture,
                                              SectionText("ResponseMatrixSectionFailed"),
                                              sectionFailure)
                        : "")
                    + (crystalFailure != null ? " " + crystalFailure : "");

                this.SetDetails(this.Describe(matrix));
                this.stateLabel.Text = this.ValidState(matrix);
                this.ShowVersions(ResponseMatrix.PhysicsVersion, matrix.WrittenFormatVersion, false);
            }
            // ⛔ (П291, Н6, находка П253; решение Amber 14.10.2026 вопросником,
            // дословно: «Вернуть прежний результат» — «Прежний несохранённый результат
            // возвращается вместе со своими подробностями, кнопка «Сохранить»
            // остаётся.») Отменённый или отказавший пересчёт `computed` НЕ ТРОГАЕТ.
            // Прежде здесь стояло `computed = null`, а подробности, состояние и строка
            // версий не менялись (до удачного конца счёт их не трогает) — и окно
            // описывало матрицу, которой больше нет («Computed: …, took 117 s»), при
            // погашенной «Сохранить», тогда как на складе лежала другая. Теперь окно
            // возвращается в состояние ДО пересчёта само: прежний несохранённый
            // результат — с его подробностями и живой «Сохранить» (`SetBusy`); не было
            // его — подробности те, что были, то есть склада, как при открытии.
            catch (OperationCanceledException)
            {
                this.progressBar.Value = 0;
                // Шум континуума — свойство ВОЗВРАЩЁННОГО результата: стоял в строке
                // хода после его счёта и уходит вместе с ней — повторяется здесь.
                this.progressLabel.Text = Resources.ResponseMatrixCancelled
                    + (this.HasUnsavedResult ? ContinuumNoiseNote(this.computed) : "");
            }
            catch (GpuRunFailedException ex)
            {
                // ⛔ (П291, Н7, находка П253; решение Amber 14.10.2026 вопросником,
                // дословно: «Текст на языке окна + совет» — «Понятный текст на языке
                // окна и совет «снимите галку Use Nvidia GPU — посчитается на
                // процессоре». Один ключ en/ru.») Прежде здесь был общий отказ:
                // «Could not compute the matrix: InvalidOperationException: GPU
                // rm_run(ветвь 1): …» — внутренний русский текст в английском окне и
                // ни слова о том, что делать.
                //
                // Внутренний текст — в ЖУРНАЛ приложения (`AppLog`, «Показать
                // журнал»), а не в окно ни целиком, ни второй строкой: он из трёх
                // рук — подпись `RmGpu.Ok` (русская), место в библиотеке (русское) и
                // фраза рантайма CUDA (английская), так что на языке окна его нет НИ
                // В ОДНОЙ культуре. Прочие отказы окна причину показывают
                // (`ResponseMatrixFailed`, подсказки галки), но там она — либо слова
                // для человека (геометрия, вещество), либо английская строка пробы в
                // подсказке; здесь человеку причина ничего не даёт — совет один при
                // TDR, нехватке памяти и ошибке библиотеки, — а разбирающему она
                // нужна целиком, со стеком, и журнал её хранит.
                this.progressBar.Value = 0;
                this.progressLabel.Text = string.Format(CultureInfo.InvariantCulture,
                    Resources.ResponseMatrixGpuFailed, Resources.ResponseMatrixUseGpu);
                Trace.WriteLine("Response matrix: GPU computation failed, the window advised unchecking the GPU box: "
                                + ex.InnerException);
            }
            catch (Exception ex)
            {
                this.progressBar.Value = 0;
                // (`AMBER201`, Р4, мелочь G.6) Причина — цепочкой вложенных, а
                // не `ex.Message`. Узлы считаются в `Parallel.ForEach`, и отказ
                // внутри узла приходит `AggregateException` со своим общим
                // «Произошла одна или несколько ошибок» — до человека доходила
                // только эта фраза, а настоящая причина (вещество без таблиц,
                // негодная сцена) терялась.
                this.progressLabel.Text = string.Format(CultureInfo.InvariantCulture,
                    Resources.ResponseMatrixFailed, AppUi.Reason(ex));
            }
            finally
            {
                this.computingOnGpu = false;
                this.SetBusy(false);
                if (this.cancellation != null)
                {
                    this.cancellation.Dispose();
                    this.cancellation = null;
                }
            }
        }

        /// <summary>(`AMBER219`) Идущий счёт — на GPU; снимается с галки до `SetBusy`, читает строка хода.</summary>
        bool computingOnGpu;

        /// <summary>
        /// Строка о шуме континуума посчитанной матрицы — дописывается к строке хода;
        /// пусто, когда шум в пределах <see cref="ContinuumNoiseWarnPercent"/>.
        ///
        /// Континуум набирается аналоговой веткой полной сферой, и на дальней
        /// геометрии до кристалла доходит доля телесного угла: пик остаётся точным,
        /// а континуум может оказаться шумом. Без этой строки различить нечем —
        /// оценка ошибки, что стоит выше, описывает пик (F23).
        /// </summary>
        static string ContinuumNoiseNote(ResponseMatrix matrix)
        {
            if (matrix == null || !(matrix.ContinuumWeightedError > ContinuumNoiseWarnPercent))
            {
                return "";
            }

            return string.Format(CultureInfo.InvariantCulture, Resources.ResponseMatrixContinuumNoise,
                                 // `f1`, а не `n1` (`A244`): группировки разрядов нет.
                                 matrix.ContinuumWeightedError.ToString("f1", CultureInfo.InvariantCulture));
        }

        /// <summary>
        /// В окне посчитанная и ещё НЕ сохранённая матрица: «Сохранить» доступна, а
        /// закрытие спрашивает (<see cref="OnFormClosing"/>). Сохранённая остаётся в
        /// <see cref="computed"/> (П291, Н6: отменённый пересчёт её не снимает), но
        /// второй раз не предлагается.
        /// </summary>
        bool HasUnsavedResult
        {
            get { return this.computed != null && !object.ReferenceEquals(this.computed, this.savedComputed); }
        }

        /// <summary>
        /// (П291, Н7) Отказ GPU-пути, который снимается галкой: ЦП посчитает. Носит
        /// исходное исключение (<see cref="Exception.InnerException"/>) — для журнала.
        /// </summary>
        sealed class GpuRunFailedException : Exception
        {
            public GpuRunFailedException(Exception inner)
                : base(inner.Message, inner)
            {
            }
        }

        /// <summary>
        /// Типы GPU-пути: библиотека (<see cref="RmGpu"/>: загрузка, `rm_init`,
        /// `rm_cfg_*`, `rm_load`, `rm_run` — TDR, нехватка памяти устройства, отказ
        /// запуска ядра), узел на устройстве (<see cref="GpuNode"/>) и упаковка сцены
        /// для устройства (<see cref="GpuPack"/> и его помощники).
        ///
        /// ⛔ <see cref="GpuBuild"/> сюда НЕ входит нарочно: сам он бросает только
        /// отказы, ОБЩИЕ с ЦП-путём, — боковая постановка цилиндра, элемент вне таблиц
        /// (те же проверки, что у <see cref="ResponseMatrixBuilder.Build"/>, `AMBER201`),
        /// и κ пар, которая и на GPU-пути считается на ЦП (её отказ он перебрасывает
        /// `throw e.InnerException`, то есть от своего имени). Совет «снимите галку —
        /// посчитается на процессоре» там солгал бы: процессор откажет так же.
        /// </summary>
        static readonly Type[] GpuPathTypes =
        {
            typeof(RmGpu), typeof(GpuNode), typeof(GpuPack), typeof(GpuWriter),
            typeof(GpuRegistry), typeof(GpuPackContext)
        };

        /// <summary>
        /// (П291, Н7) Бросил ли исключение сам GPU-путь (<see cref="GpuPathTypes"/>).
        ///
        /// Бросивший — ПЕРВАЯ рамка стека из сборки приложения: рамки библиотеки .NET
        /// пропускаются (`long.Parse` внутри `RmGpu.RunChunked` бросает из `System`, а
        /// отказ — GPU-пути), вложенные типы (делегаты `RmGpu`, замыкания) сводятся к
        /// внешнему. Бросивший вне GPU-пути — общий счёт (`ResponseMatrixBuilder`,
        /// `EfficiencySimulator`, `GpuBuild`): отказал бы и ЦП, текст прежний.
        ///
        /// Отмена — не отказ: <see cref="OperationCanceledException"/> бросает
        /// `ThrowIfCancellationRequested` из рамки `RmGpu.RunChunked`, и без этой
        /// проверки отмена читалась бы отказом устройства.
        /// </summary>
        static bool ThrownByGpuPath(Exception ex)
        {
            if (ex == null || ex is OperationCanceledException)
            {
                return false;
            }

            var aggregate = ex as AggregateException;
            if (aggregate != null)
            {
                foreach (Exception inner in aggregate.Flatten().InnerExceptions)
                {
                    if (ThrownByGpuPath(inner))
                    {
                        return true;
                    }
                }

                return false;
            }

            StackFrame[] frames = new StackTrace(ex, false).GetFrames();
            if (frames != null)
            {
                Assembly own = typeof(ResponseMatrixForm).Assembly;
                foreach (StackFrame frame in frames)
                {
                    MethodBase method = frame.GetMethod();
                    Type type = method != null ? method.DeclaringType : null;
                    if (type == null || type.Assembly != own)
                    {
                        continue;
                    }

                    while (type.DeclaringType != null)
                    {
                        type = type.DeclaringType;
                    }

                    return Array.IndexOf(GpuPathTypes, type) >= 0;
                }
            }

            // Ни одной своей рамки (исключение пришло обёрнутым из чужого кода) —
            // решает вложенное.
            return ThrownByGpuPath(ex.InnerException);
        }

        /// <summary>
        /// Делений у полосы хода. Доля идёт по ДОСЧИТАННЫМ УЗЛАМ (`A46`):
        /// досчитанный узел досчитан навсегда, поэтому полоса движется только
        /// вперёд. Прежде она шла по цене узлов в потокосекундах и пятилась
        /// назад, когда узел просил второго прохода.
        /// </summary>
        const int ProgressScale = 1000;

        /// <summary>
        /// (`AMBER305`) Доля полосы у фотонной матрицы, остальное — у раздела электрона: полоса
        /// идёт только вперёд (`A46`) и полна, лишь когда досчитано всё. Величина — по замеру на
        /// GPU при 800 тыс. историй на строку: фото и раздел сравнимы (журнал `fix305`). Прежний
        /// раздел, взятый без счёта, просто доводит полосу до конца.
        /// </summary>
        const double PhotonProgressShare = 0.5;

        /// <summary>Доля полосы у фотонной части этого счёта; у сцены без раздела — вся.</summary>
        double photonShare = 1.0;

        void ShowProgress(ResponseMatrixProgress p)
        {
            if (this.IsDisposed)
            {
                return;
            }

            // (`AMBER274`, `a274w`) Раздел собственной активности кристалла — только подпись: хода внутри нет,
            // а полоса стоит там, куда её довели фотоны и раздел электрона.
            if (p.CrystalSection)
            {
                this.progressLabel.Text = SectionText("ResponseMatrixCrystalSectionProgress");
                return;
            }

            double fraction = p.SectionTotal > 0
                ? this.photonShare + (1.0 - this.photonShare) * p.Percent / 100.0
                : this.photonShare * p.Percent / 100.0;
            int value = (int)Math.Round(fraction * ProgressScale);
            this.progressBar.Value = Math.Min(this.progressBar.Maximum, Math.Max(0, value));

            if (p.SectionTotal > 0)
            {
                this.progressLabel.Text = string.Format(CultureInfo.InvariantCulture,
                    this.computingOnGpu
                        ? SectionText("ResponseMatrixSectionGpuProgress")
                        : SectionText("ResponseMatrixSectionProgress"),
                    p.SectionDone, p.SectionTotal);
                return;
            }

            // ⛔ (`A46`) ВРЕМЕНИ В СТРОКЕ НЕТ — решение Amber 02.09.2026. Стоит
            // число узлов, ВЗЯТЫХ В РАБОТУ, из общего числа узлов сетки: оно
            // постоянно, в отличие от числа прогонов, которое росло по ходу
            // (140 → 155 → 156 → 157 на снимках одного расчёта).
            // (`AMBER220`) Узлы досчитаны, а таблица κ пар на процессоре ещё нет —
            // подпись называет её блоки по ТЕКУЩЕМУ плану (проба, затем доборы);
            // полоса при этом идёт по предельному плану и до 100 % не доходит,
            // пока матрица не собрана. Снимок Amber 07.10.2026: «GPU: node 144 of
            // 144» при полной полосе — и ожидание κ, которого не видно.
            if (p.JointPending)
            {
                this.progressLabel.Text = string.Format(CultureInfo.InvariantCulture,
                    Resources.ResponseMatrixJointProgress, p.JointDone, p.JointPlannedNow);
                return;
            }

            // (`AMBER219`) На GPU строка хода называет устройство: человек должен
            // видеть, ЧЕМ считается, — у CPU и GPU одна полоса и одни поля.
            this.progressLabel.Text = string.Format(CultureInfo.InvariantCulture,
                this.computingOnGpu ? Resources.ResponseMatrixGpuProgress : Resources.ResponseMatrixProgress,
                p.StartedNodes, p.TotalNodes, p.LastEnergyKev);
        }

        void CancelClick(object sender, EventArgs e)
        {
            if (this.cancellation != null)
            {
                this.cancellation.Cancel();
            }
        }

        void SaveClick(object sender, EventArgs e)
        {
            if (this.computed == null || this.config == null)
            {
                return;
            }

            try
            {
                // ⛔ (`AMBER186`, решение Amber 05.10.2026 «Временный файл +
                // перенос») НЕ НА СКЛАД. Геометрия, для которой матрица
                // посчитана, живёт в клоне конфигурации прибора; на склад
                // матрицу переносит сохранение конфигурации, а отказ от него
                // временный файл снимает. Прежде запись шла прямо на склад, и
                // ответ «Нет» оставлял прежнюю геометрию при затёртой матрице.
                ResponseMatrixStore.SavePending(this.config.Guid, this.computed);
                this.savedComputed = this.computed;
                this.shownSource = ResponseMatrixSource.Pending;
                this.MatrixSavedPending = true;
                this.progressLabel.Text = string.Format(CultureInfo.InvariantCulture,
                    Resources.ResponseMatrixSaved,
                    ResponseMatrixStore.PathOf(this.config.Guid, ResponseMatrixSource.Pending));
                this.saveButton.Enabled = false;
                // Отпечаток тела появляется при ЗАПИСИ (`A121`) — подробности
                // после неё обязаны его показать, а не «нет».
                this.SetDetails(this.Describe(this.computed) + this.DescribePending());
                this.OnMatrixSaved();
            }
            catch (Exception ex)
            {
                // `AppUi.Report`, не `MessageBox.Show`: обработчик назван в
                // пробе `CurveGenerationProbe` (`AMBER48`) и стоит на
                // безоконном пути (`S100`) — модальное окно там повесило бы
                // пробу; в приложении `Report` показывает то же окно.
                AppUi.Report(ex.Message, Resources.ResponseMatrixTitle, MessageBoxIcon.Warning);
            }
        }

        void SetBusy(bool value)
        {
            this.busy = value;
            this.computeButton.Enabled = !value && this.CanCompute;
            this.cancelButton.Enabled = value;
            // (П291, Н6) Сохранённая матрица после отменённого пересчёта остаётся в
            // `computed`, но «Сохранить» второй раз её не предлагает.
            this.saveButton.Enabled = !value && this.HasUnsavedResult;
            this.closeButton.Enabled = !value;
            this.minEnergyBox.Enabled = !value;
            this.maxEnergyBox.Enabled = !value;
            this.nodesBox.Enabled = !value;
            this.binBox.Enabled = !value;
            this.historiesBox.Enabled = !value;
            this.betaHistoriesBox.Enabled = !value;
            this.threadsBox.Enabled = !value;
            // (`AMBER219`) Галка GPU на время счёта тоже замирает (настоящим
            // `Enabled`, подсказка на время счёта не нужна); негодная после
            // счёта снова живая для мыши, но нарисована выключенной.
            this.gpuCheck.Enabled = !value;
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            // Пока идёт счёт, закрывать нельзя: фоновая задача пишет в поля
            // формы, и закрытие оставило бы её работать в никуда.
            if (this.busy)
            {
                e.Cancel = true;
                if (this.cancellation != null)
                {
                    this.cancellation.Cancel();
                }

                return;
            }

            // (`AMBER201`, Р4, подозрение полосы 9) Посчитанная и НЕ сохранённая
            // матрица — вопрос перед закрытием. Прежде окно закрывалось молча, и
            // часы счёта пропадали одним нажатием «Закрыть» или крестика.
            // Окно модальное: закрытие кнопкой приходит с `CloseReason.None`.
            if (this.HasUnsavedResult
                && (e.CloseReason == CloseReason.UserClosing || e.CloseReason == CloseReason.None)
                && AppUi.HasWindows)
            {
                string text = Resources.ResourceManager.GetString("ResponseMatrixCloseUnsaved", Resources.Culture);
                if (string.IsNullOrEmpty(text))
                {
                    text = "The computed response matrix is not saved." + Environment.NewLine
                           + Environment.NewLine + "Close the window and discard it?";
                }

                if (MessageBox.Show(this, text, this.Text, MessageBoxButtons.YesNo,
                                    MessageBoxIcon.Warning) != DialogResult.Yes)
                {
                    e.Cancel = true;
                    return;
                }
            }

            base.OnFormClosing(e);
        }

        /// <summary>(`AMBER201`) Посчитанная матрица, уже записанная «Сохранить».</summary>
        ResponseMatrix savedComputed;
    }
}
