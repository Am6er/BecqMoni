using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace BecquerelMonitor.FullSpectrumAnalysis
{
    /// <summary>
    /// (`A145`, этап 2) СЕАНС ПОЛНОСПЕКТРАЛЬНОГО РАЗБОРА — расчётная половина
    /// прежнего <c>FsaOverlay</c>, без единой обязанности UI.
    ///
    /// Принадлежит ДОКУМЕНТУ (<see cref="DocEnergySpectrum"/>), а не окну:
    /// график и будущее окно отчёта подписываются на один и тот же сеанс и
    /// строят представление из одного снимка результата
    /// (<see cref="FsaPresentationBuilder"/>). Второго запуска разбора и
    /// второго кэша быть не должно — это критерий 4 приёмки `A145`.
    ///
    /// Что здесь живёт: запуск в фоне, отпечаток входных данных
    /// (<see cref="BuildStamp(ResultData, bool, FsaCalculationOptions)"/>),
    /// кэш последнего результата, защита поколением, решение о матрице
    /// отклика и строка состояния. Чего здесь НЕТ и быть не должно: слоёв,
    /// цветов, строк таблицы, группировки родители/дочерние — всё это
    /// представление, и на отпечаток оно не влияет (критерий 7).
    ///
    /// Считать синхронно нельзя: полный проход по сетке дрейфа занимает
    /// десятые доли секунды, а перерисовка графика идёт по таймеру набора,
    /// и фит на UI-потоке подвесил бы окно на каждом обновлении. Поэтому
    /// результат кэшируется по отпечатку и пересчитывается только когда
    /// отпечаток сменился.
    ///
    /// ⛔ ПРАВИЛО ПОСЛЕДНЕГО СНИМКА (критерий 10). Если во время счёта входные
    /// данные сменились ещё раз (быстрая серия переключений), новый снимок
    /// становится в ОЧЕРЕДЬ ИЗ ОДНОГО МЕСТА (<see cref="pending"/>): каждый
    /// следующий вытесняет предыдущий, а по окончании текущего счёта очередь
    /// запускается сама. Результат счёта, который к моменту окончания уже
    /// вытеснен, НЕ ПУБЛИКУЕТСЯ — промежуточное значение никогда не остаётся
    /// «актуальным», и на серию из N переключений приходится ровно одна
    /// публикация, с отпечатком последнего снимка. Смена спектра
    /// (<see cref="Reset"/>) поднимает поколение, и вернувшийся счёт чужого
    /// поколения тоже молчит.
    /// </summary>
    /// <summary>
    /// (`AMBER208` (в), П236 06.10.2026) ПОЧЕМУ РАЗБОР ИДЁТ БЕЗ МАТРИЦЫ ОТКЛИКА —
    /// решение сеанса, названное словом. До этого дня отчёт писал «не учтена»,
    /// окно результата — «Бк по кривой», и у KCl в маринелли человек не видел,
    /// что матрица склада ЕСТЬ, но посчитана по геометрии кривой прибора, а
    /// разбор идёт по кривой из файла спектра от 14.08.2026 с другой геометрией.
    /// Лечение у каждой причины своё (посчитать / пересчитать / включить /
    /// выбрать кривую прибора), поэтому причина — перечислением, а не флагом.
    /// </summary>
    public enum FsaMatrixSkip
    {
        /// <summary>Матрица применена (или решение ещё не принималось).</summary>
        None,

        /// <summary>У кривой нет геометрии — матрицы быть не может, говорить не о чем.</summary>
        NoGeometry,

        /// <summary>Выключена галкой «Матрица отклика» в форме кривой (W11).</summary>
        SwitchedOff,

        /// <summary>Файла на складе нет — для этой геометрии не считали.</summary>
        NotComputed,

        /// <summary>Файл прежнего формата — пересчитать (`A50`).</summary>
        OldFormat,

        /// <summary>Файл не наш или оборван.</summary>
        Unreadable,

        /// <summary>
        /// Матрица есть и читается, но её клеймо не сходится с геометрией
        /// кривой разбора: геометрия или параметры менялись после расчёта,
        /// либо кривая в файле спектра старше кривой прибора.
        /// </summary>
        StaleGeometry
    }

    /// <summary>
    /// (`AMBER329`, 15.11.2026) ПОЧЕМУ FSA ВЫКЛЮЧЕН — ворота разбора. Amber, дословно: «Если кнопка
    /// FSA выключена, то вообще никакого разбора FSA быть не должно. … Эта кнопка ГЛОБАЛЬНО
    /// выключает FSA ПОЛНОСТЬЮ.» Вопросником того же дня: разбор идёт ровно тогда, когда FSA
    /// показан (`DocEnergySpectrum.IsFsaShownBy`), а окна пишут свою причину — кнопка или пики.
    /// </summary>
    public enum FsaOffReason
    {
        /// <summary>FSA включён — разбор заказывается как прежде.</summary>
        None,

        /// <summary>Выключена кнопка-флажок FSA на панели графика (`AMBER328`).</summary>
        Button,

        /// <summary>Кнопка FSA включена, но выключен поиск пиков — FSA не показан.</summary>
        Peaks
    }

    [Flags]
    internal enum FsaActivityMethods
    {
        None = 0,
        Curve = 1,
        Matrix = 2,
        Both = Curve | Matrix
    }

    public sealed class FsaAnalysisSession
    {
        readonly object sync = new object();

        FsaResult result;
        ResultData resultSource;
        bool resultUsesBackground;

        bool UnreliableResult()
        {
            return resultSource?.EnergySpectrum?.HasUnreliableLiveTime == true ||
                (resultUsesBackground && resultSource?.BackgroundEnergySpectrum?.HasUnreliableLiveTime == true);
        }
        string stamp = "";
        CancellationTokenSource activeCancellation;
        bool documentClosed;
        string status;

        /// <summary>Снимок, ожидающий окончания текущего счёта (не более одного).</summary>
        Job pending;

        /// <summary>Отпечаток снимка, который считается сейчас.</summary>
        string activeStamp;

        // (П261) Счёт, досчитанный по спектру, чьи пики ещё ИЩУТСЯ, — отложен до конца
        // поиска (<see cref="PeakSearchEnded"/>), см. <see cref="PeakSearchStarted"/>.
        // Пока он здесь, сеанс занят (<see cref="IsRunning"/>), под <see cref="sync"/>.
        Job withheldJob;
        FsaResult withheldResult;
        string withheldMessage;

        // (`A50`) Матрица отклика ЕСТЬ, но прежнего формата. Держится отдельно
        // от результата: решение «с матрицей или без» принимается ДО фонового
        // счёта, а сказать о нём надо и тогда, когда счёт ничего не вернул.
        bool matrixOldFormat;

        bool matrixFromSpectrum;

        FsaMatrixSkip matrixSkip;

        string spectrumMatrixRefusal;

        // Заготовленное человеку сообщение и ключ уже сказанного. Ключ нужен,
        // потому что снимок берётся при каждом устаревании отпечатка — на
        // каждый тик набора, — а окно об одном и том же файле человек обязан
        // увидеть ОДИН раз.
        string matrixNotice;
        string matrixNoticeSaid;

        // Поколение результата. Сброс (смена активного спектра) его увеличивает,
        // и уже запущенный счёт, вернувшись, увидит чужой номер и промолчит:
        // иначе разложение прежнего спектра воскресало бы поверх нового уже
        // ПОСЛЕ сброса, и забыть его было бы нечем.
        int generation;

        /// <summary>
        /// Задвижка ПРОБ: пока она поднята и не сигналит, фоновый счёт стоит
        /// перед самым разбором. Без неё гонку «сменили спектр посреди счёта»
        /// не воспроизвести: разбор малого спектра занимает десятки
        /// миллисекунд, и проба всегда опаздывает. Ставится отражением
        /// (`FsaSessionProbe`); в приложении всегда null и не стоит ничего.
        /// </summary>
        static WaitHandle probeGate = null;

        /// <summary>
        /// ⚠ ПРОТОТИП ПОЛОСЫ П236 (06.10.2026): крючок проб для развёрток
        /// внутренних ключей разбора (веса, Хубер, шум) на ТОМ ЖЕ сеансе, что
        /// у окна. Ставится только пробой (`FsaBqProbe`); в приложении — null.
        /// </summary>
        public static Action<FsaAnalyzer> ProbeAnalyzerHook = null;

        /// <summary>
        /// (`AMBER315`, полоса `a315f`) Полная сборка мусора со сжатием кучи больших объектов, когда сеанс
        /// отдал результат и встал (<see cref="Finish"/>). Разбор оставляет после себя сотни мегабайт мусора
        /// (выходные массивы уширения, колонки фита), а приложение, стоящее без дела, сборок не делает: частная
        /// память после разбора тория держалась ~1.1 ГБ, живого в ней — ~60 МБ (опись `a315f`, §8). Amber
        /// 15.11.2026 вопросником, дословно: «Режим 1 + чистка (Рекомендую)». Ставит только приложение
        /// (<c>Program</c>): пробам и корпусу лишняя сборка не нужна; числа разбора от неё не зависят.
        /// </summary>
        public static bool CompactHeapAfterAnalysis = false;

        /// <summary>
        /// (`AMBER211`, П238 07.10.2026) ЧАСЫ ПАУЗЫ ПРИ ЗАПИСИ — подменяются ТОЛЬКО пробами
        /// (`FsaThrottleProbeP238`): с поддельными часами проверка паузы детерминирована
        /// и не зависит от скорости счёта. Приложение часов не трогает.
        /// </summary>
        public static Func<DateTime> Clock = () => DateTime.UtcNow;

        /// <summary>
        /// (`AMBER211`) Переопределение интервала паузы при записи, секунд, — ТОЛЬКО для проб;
        /// null — интервал берётся из глобальных настроек
        /// (<see cref="GlobalConfigInfo.FsaAcquisitionIntervalSeconds"/>).
        /// </summary>
        public static double? AcquisitionIntervalOverride = null;

        /// <summary>(`AMBER211`) Интервал паузы при записи, секунд: переопределение проб или настройки.</summary>
        static double AcquisitionIntervalSeconds
        {
            get
            {
                if (AcquisitionIntervalOverride.HasValue)
                {
                    return AcquisitionIntervalOverride.Value;
                }

                GlobalConfigManager manager = GlobalConfigManager.GetInstance();
                return manager != null && manager.GlobalConfig != null ? manager.GlobalConfig.FsaAcquisitionIntervalSeconds : 0.0;
            }
        }

        /// <summary>(`AMBER211`) Когда начался последний счёт (по <see cref="Clock"/>); под <see cref="sync"/>.</summary>
        DateTime lastStartUtc = DateTime.MinValue;

        /// <summary>
        /// (`AMBER210`) Линии библиотеки приложения — имя и энергия каждого определения — для
        /// <see cref="FsaAnalyzer.LibraryLines"/>. Выход у определения не хранится, поэтому
        /// интенсивность линии нуль; определение без имени или с неположительной энергией пропускается.
        /// </summary>
        static List<FsaLine> LibraryLinesOf(List<NuclideDefinition> definitions)
        {
            var lines = new List<FsaLine>();
            if (definitions == null)
            {
                return lines;
            }

            foreach (NuclideDefinition d in definitions)
            {
                if (d != null && !string.IsNullOrEmpty(d.Name) && d.Energy > 0.0)
                {
                    lines.Add(new FsaLine(d.Name, d.Energy, 0.0));
                }
            }

            return lines;
        }

        /// <summary>
        /// (`AMBER329`) ИСТОЧНИК ВОРОТ: почему FSA сейчас выключен для спектра этого сеанса. Ставит
        /// владелец — документ (`DocEnergySpectrum`), по кнопке FSA и пикам своей вкладки; у сеанса
        /// без документа (пробы, корпус, витрина) источника нет, и ворота всегда открыты. Читается
        /// на UI-потоке — из <see cref="EnsureUpToDate(ResultData, bool, FsaCalculationOptions)"/> и
        /// окнами, которые пишут причину.
        /// </summary>
        public Func<FsaOffReason> OffReasonSource;

        /// <summary>(`AMBER329`) Почему FSA выключен; <see cref="FsaOffReason.None"/> — включён.</summary>
        public FsaOffReason OffReason
        {
            get
            {
                Func<FsaOffReason> source = this.OffReasonSource;
                return source != null ? source() : FsaOffReason.None;
            }
        }

        /// <summary>
        /// (`AMBER329`) Строка окна при выключенном FSA — одна на окно отчёта и окно результата
        /// (решение Amber 15.11.2026 «Строка «FSA выключен» (Рекомендую)»); null — FSA включён.
        /// </summary>
        public static string OffText(FsaOffReason reason)
        {
            switch (reason)
            {
                case FsaOffReason.Button:
                    return Properties.Resources.FSAOffByButton;
                case FsaOffReason.Peaks:
                    return Properties.Resources.FSAOffByPeaks;
                default:
                    return null;
            }
        }

        // Выбор действует в сеансе документа, без записи в кривую и конфигурацию прибора.
        internal bool UseEfficiencyCurve { get; set; }

        string activityMethodsStamp;
        FsaActivityMethods activityMethods;

        internal FsaActivityMethods ActivityMethodsFor(ResultData data)
        {
            if (data?.Efficiency == null)
            {
                return FsaActivityMethods.None;
            }

            string stamp = MatrixInputStamp(data.Efficiency);
            lock (this.sync)
            {
                return stamp == this.activityMethodsStamp ? this.activityMethods : FsaActivityMethods.None;
            }
        }

        /// <summary>Готовое разложение или null, пока его нет.</summary>
        public FsaResult Result
        {
            get
            {
                lock (this.sync)
                {
                    return UnreliableResult() ? null : this.result;
                }
            }
        }

        // During acquisition the last fit can still describe this spectrum while
        // its calibration, geometry, activity method and matrix source match.
        internal FsaResult ResultFor(ResultData source)
        {
            if (source?.EnergySpectrum == null) return null;
            string input = ResultInputStamp(source.Efficiency, this.UseEfficiencyCurve,
                source.EnergySpectrum, source.FwhmCalibration);
            lock (this.sync)
            {
                return !UnreliableResult() && ReferenceEquals(source, this.resultSource) && this.result?.ActivityInputStamp == input
                    ? this.result : null;
            }
        }

        static string ResultInputStamp(EfficiencyConfigData efficiency, bool useEfficiencyCurve,
                                       EnergySpectrum spectrum, FwhmCalibration calibration, string matrixInputStamp = null)
        {
            return (matrixInputStamp ?? MatrixInputStamp(efficiency))
                + CurveSelectionStamp(efficiency, useEfficiencyCurve)
                + "|" + CalibrationStamp(spectrum, calibration);
        }

        static string CurveSelectionStamp(EfficiencyConfigData efficiency, bool useEfficiencyCurve)
        {
            return useEfficiencyCurve && efficiency?.HasCurve == true && efficiency.HasGeometry
                && FsaMeasurementResult.HasAbsoluteCurveOrigin(efficiency.Origin)
                && !FsaMeasurementResult.IsFieldGeometry(efficiency) && !FsaMeasurementResult.IsFieldCurve(efficiency)
                ? "|curve-only" : "";
        }

        internal static FsaAnalysisSession ForReportImage(FsaResult result, bool oldFormat)
        {
            return new FsaAnalysisSession { result = result, matrixOldFormat = oldFormat };
        }

        /// <summary>Отпечаток входных данных, которому отвечает <see cref="Result"/>; пусто — результата нет.</summary>
        public string Stamp
        {
            get
            {
                lock (this.sync)
                {
                    return this.stamp;
                }
            }
        }

        /// <summary>
        /// Идёт расчёт (в том числе стоящий в очереди следующий снимок и счёт, отложенный
        /// до конца поиска пиков спектра, — П261).
        /// </summary>
        public bool IsRunning
        {
            get
            {
                lock (this.sync)
                {
                    return this.activeCancellation != null || this.withheldJob != null;
                }
            }
        }

        /// <summary>Сообщение для полки графика: «считается», причина отказа.</summary>
        public string Status
        {
            get
            {
                lock (this.sync)
                {
                    return this.status;
                }
            }
        }

        /// <summary>
        /// (`A50`) У кривой ЛЕЖИТ матрица, но прежнего формата: разложение
        /// считается без неё. Отличается от «матрицы нет вовсе» тем, что
        /// лечится пересчётом, а не расчётом с нуля, — и строка качества
        /// обязана говорить об этом отдельной пометкой.
        /// </summary>
        public bool ResponseMatrixOldFormat
        {
            get
            {
                lock (this.sync)
                {
                    return this.matrixOldFormat;
                }
            }
        }

        /// <summary>
        /// (`AMBER202`) Матрица разбора взята из ФАЙЛА СПЕКТРА, а не со склада:
        /// окно отчёта говорит об этом в строке «Матрица отклика».
        /// </summary>
        public bool ResponseMatrixFromSpectrum
        {
            get
            {
                lock (this.sync)
                {
                    return this.matrixFromSpectrum;
                }
            }
        }

        /// <summary>
        /// (`AMBER208` (в)) Почему разбор идёт без матрицы отклика — для окна
        /// результата и отчёта; <see cref="FsaMatrixSkip.None"/> — применена.
        /// </summary>
        public FsaMatrixSkip ResponseMatrixSkip
        {
            get
            {
                lock (this.sync)
                {
                    return this.matrixSkip;
                }
            }
        }

        /// <summary>(`AMBER208` (в)) Отказ чтения склада — причиной для человека.</summary>
        static FsaMatrixSkip SkipOf(EfficiencyMaker.MatrixRefusal refusal)
        {
            switch (refusal)
            {
                case EfficiencyMaker.MatrixRefusal.OldFormat:
                    return FsaMatrixSkip.OldFormat;
                case EfficiencyMaker.MatrixRefusal.NotOurs:
                case EfficiencyMaker.MatrixRefusal.Unreadable:
                    return FsaMatrixSkip.Unreadable;
                default:
                    return FsaMatrixSkip.NotComputed;
            }
        }

        /// <summary>
        /// (`AMBER202`) Почему матрица из файла спектра НЕ взята — словами;
        /// пусто — её не было или она взята.
        /// </summary>
        public string SpectrumMatrixRefusal
        {
            get
            {
                lock (this.sync)
                {
                    return this.spectrumMatrixRefusal ?? "";
                }
            }
        }

        /// <summary>
        /// Забрать заготовленное человеку сообщение об отвергнутой матрице —
        /// ОДИН раз на файл. Пусто, если говорить не о чем или уже сказано.
        ///
        /// ⛔ Почему сообщение забирают, а не показывают на месте: решение о
        /// матрице принимается при снимке, а тот зовётся из подготовки данных
        /// вида, то есть ИЗ ОТРИСОВКИ (<c>OnPaint</c> → <c>EnsureViewData</c> →
        /// <c>PrepareViewData</c>). Модальное окно там прокачивает очередь
        /// сообщений и входит в отрисовку повторно. Поэтому потребитель
        /// забирает строку в обработчике <see cref="Completed"/>, уже вне
        /// отрисовки, и показывает её сам.
        /// </summary>
        public string TakeResponseMatrixNotice()
        {
            lock (this.sync)
            {
                string notice = this.matrixNotice;
                this.matrixNotice = null;
                return notice;
            }
        }

        /// <summary>
        /// Счёт закончился и очередь пуста — потребителям пора перечитать
        /// <see cref="Result"/>/<see cref="Status"/>. Приходит из ФОНОВОГО
        /// потока; на серию переключений приходит один раз.
        /// </summary>
        public event EventHandler Completed;

        /// <summary>
        /// (`AMBER201`, мелочь 6.9, 05.10.2026) Пересчёт НАЧАЛСЯ — потребителям пора
        /// показать «идёт расчёт». Без него окно отчёта узнавало о счёте только по
        /// <see cref="Completed"/>, и всё время пересчёта строка состояния стояла
        /// зелёным «готово» над прежними числами. Приходит с потока, позвавшего
        /// <see cref="EnsureUpToDate(ResultData, bool, FsaCalculationOptions)"/>
        /// (вид спектра — поток окон), вне замка; на постановку в очередь при
        /// уже идущем счёте не приходит — «идёт расчёт» уже показано.
        /// </summary>
        public event EventHandler Started;

        /// <summary>
        /// Забыть результат: он принадлежит прежнему спектру. Поднимает
        /// поколение — идущий счёт по возвращении промолчит.
        /// </summary>
        public void Reset()
        {
            lock (this.sync)
            {
                this.ResetLocked();
            }
        }

        void ResetLocked()
        {
            this.result = null;
            this.resultSource = null;
            this.stamp = "";
            this.pending = null;
            this.status = null;
            this.activityMethodsStamp = null;
            this.DropWithheld();
            this.generation++;
        }

        // Отмена при глобальном Off опережает сохранение настроек и перерисовку окон.
        internal void CancelRunningCalculation(bool documentClosed = false)
        {
            lock (this.sync)
            {
                this.documentClosed |= documentClosed;
                this.ResetLocked();
                this.activeStamp = null;
                this.lastStartUtc = DateTime.MinValue;
                this.activeCancellation?.Cancel();
            }
        }

        /// <summary>
        /// Обесценить кэш, НЕ трогая результат: следующий
        /// <see cref="EnsureUpToDate(ResultData, bool)"/> посчитает заново.
        /// Для случая «параметры сменились, а потребителя нет»: тяжёлый счёт
        /// откладывается до его появления (`A145`, «Связь окна с главным
        /// интерфейсом»).
        /// </summary>
        public void Invalidate()
        {
            lock (this.sync)
            {
                this.stamp = "";
            }
        }

        /// <summary>
        /// Соответствует ли готовый результат этим входным данным. Считает
        /// отпечаток, поэтому звать с UI-потока.
        /// </summary>
        public bool IsUpToDate(ResultData resultData, bool subtractBackground)
        {
            if (resultData == null || resultData.EnergySpectrum == null || resultData.EnergySpectrum.Spectrum == null)
            {
                return false;
            }

            string currentStamp = this.StampOf(resultData, subtractBackground, FsaCalculationOptions.Of(resultData));
            lock (this.sync)
            {
                return this.activeCancellation == null && this.withheldJob == null && currentStamp == this.stamp;
            }
        }

        /// <summary>
        /// Убедиться, что разложение соответствует текущему спектру, и запустить
        /// расчёт, если нет. Настройки расчёта снимаются с активной копии
        /// конфигурации спектра (<see cref="FsaCalculationOptions.Of"/>).
        /// Вызывать с UI-потока: снимок списка нуклидов и конфигураций
        /// снимается здесь, в фон уходят уже копии.
        /// </summary>
        public void EnsureUpToDate(ResultData resultData, bool subtractBackground)
        {
            this.EnsureUpToDate(resultData, subtractBackground, FsaCalculationOptions.Of(resultData));
        }

        /// <summary>
        /// То же — с явным снимком настроек расчёта. Пять флажков `*ForFsa`,
        /// источник состава и равновесие доезжают до анализатора ТОЛЬКО этой
        /// дорогой (<see cref="FsaCalculationOptions.ApplyTo(FsaAnalyzer)"/>,
        /// <see cref="FsaCalculationOptions.ApplyTo(FsaSampleSpec)"/>), и их
        /// отпечаток (<see cref="FsaCalculationOptions.Stamp"/>) — часть общего.
        /// </summary>
        public void EnsureUpToDate(ResultData resultData, bool subtractBackground, FsaCalculationOptions options)
        {
            if (resultData == null || resultData.EnergySpectrum == null || resultData.EnergySpectrum.Spectrum == null)
            {
                return;
            }

            // ⛔ (`AMBER329`) ВОРОТА: FSA выключен (кнопка FSA или пики) — разбора нет ни у одного
            // потребителя. Здесь, а не у каждого: заказчиков три (график, окно отчёта, окно
            // результата), и четвёртый, заведённый мимо правила, был бы тем же дефектом. Снимок
            // спектра не снимается, отпечаток не считается, счёт не ставится.
            if (this.OffReason != FsaOffReason.None)
            {
                return;
            }

            // Reject before the acquisition throttle can retain a previous fit.
            if (resultData.EnergySpectrum.HasUnreliableLiveTime ||
                (subtractBackground && resultData.BackgroundEnergySpectrum?.HasUnreliableLiveTime == true))
            {
                lock (this.sync)
                {
                    this.ResetLocked();
                    this.status = Properties.Resources.LiveTimeUnreliable;
                    this.lastStartUtc = DateTime.MinValue;
                    this.activeCancellation?.Cancel();
                }
                return;
            }

            if (options == null)
            {
                options = FsaCalculationOptions.Of(resultData);
            }

            bool useEfficiencyCurve = this.UseEfficiencyCurve;
            string currentStamp = BuildStamp(resultData, subtractBackground, options, this.OwnSet(), useEfficiencyCurve);

            // (`AMBER211`, решение Amber 07.10.2026 вопросником, дословно: «Не чаще раза в
            // 30 с и только для видимых»; консоль, дословно: «30 секунд - вынеси в
            // настройки») ПРИ ЗАПИСИ СПЕКТРА новый счёт — не раньше интервала настроек
            // после начала предыдущего: отпечаток меняется каждый тик набора, и без паузы
            // разбор шёл бы счёт за счётом, занимая ядро постоянно. «Только для видимых» —
            // устройством самого заказа: расчёт заказывают лишь видимые потребители (слой
            // FSA графика, окно отчёта, окно результата), спящим никто не считает. Отказ
            // здесь спектр не теряет: следующий тик спросит снова, и по истечении
            // интервала счёт пойдёт. Тот же отпечаток, что считается или уже посчитан,
            // паузой не задерживается — ниже он и так не даёт нового счёта.
            if (resultData.ResultDataStatus != null && resultData.ResultDataStatus.Recording)
            {
                double interval = AcquisitionIntervalSeconds;
                if (interval > 0.0)
                {
                    lock (this.sync)
                    {
                        bool same = currentStamp == this.stamp || (this.activeCancellation != null && currentStamp == this.activeStamp);
                        if (!same && (Clock() - this.lastStartUtc).TotalSeconds < interval)
                        {
                            return;
                        }
                    }
                }
            }

            int myGeneration;
            lock (this.sync)
            {
                if (this.documentClosed)
                {
                    return;
                }

                // (П261) Счёт ЭТОГО ЖЕ снимка отложен до конца поиска пиков — второй не нужен:
                // ответ даст конец поиска (`PeakSearchEnded`). Снимок сменился (пики пришли,
                // настройки, спектр) — отложенный счёт больше никому не отвечает.
                if (this.withheldJob != null)
                {
                    if (currentStamp == this.withheldJob.Stamp)
                    {
                        return;
                    }

                    this.DropWithheld();
                }

                if (this.activeCancellation != null)
                {
                    // Считается ровно это — очередь не нужна (и если там
                    // лежало что-то другое, оно больше не нужно тоже).
                    if (currentStamp == this.activeStamp)
                    {
                        this.pending = null;
                        return;
                    }

                    // Это уже стоит в очереди.
                    if (this.pending != null && this.pending.Stamp == currentStamp)
                    {
                        return;
                    }
                }
                else if (currentStamp == this.stamp)
                {
                    return;
                }

                myGeneration = this.generation;
            }

            // Со снятого флага и до Task.Run всё идёт под try: снимок трогает
            // менеджеры и списки, и брошенное здесь исключение ушло бы в
            // отрисовку, у которой обработчика нет.
            Job job;
            try
            {
                job = this.Capture(resultData, subtractBackground, options, currentStamp, myGeneration, useEfficiencyCurve);
            }
            catch (Exception ex)
            {
                Trace.WriteLine("FSA start failed: " + ex);
                string said = FailureText(ex);
                lock (this.sync)
                {
                    // ⛔ (П261, 14.10.2026) ОТКАЗ ПОДГОТОВКИ ПУБЛИКУЕТСЯ ТАК ЖЕ, КАК ОТКАЗ СЧЁТА:
                    // с пустым результатом. Прежде здесь менялась одна строка состояния, а
                    // разбор ПРЕЖНИХ входных данных оставался «готовым»: окно результата и
                    // отчёт показывали его строки как свежие (зелёным «завершён»), а причина
                    // не доходила ни до одного читателя, смотрящего на результат первым
                    // (`FsaSessionStatesProbeP261`, путь «исключение в подготовке снимка при
                    // прежнем результате»). Отпечаток сбрасывается: следующий заказ подготовит
                    // снимок заново (как и прежде — каждый), и возврат входных данных к
                    // прежним не упрётся в отпечаток разбора, которого больше нет.
                    if (myGeneration != this.generation || this.OffReason != FsaOffReason.None)
                    {
                        return;
                    }
                    this.result = null;
                    this.resultSource = resultData;
                    this.stamp = "";
                    this.status = said;
                    this.activityMethodsStamp = null;
                }

                return;
            }

            lock (this.sync)
            {
                if (myGeneration != this.generation || this.OffReason != FsaOffReason.None)
                {
                    return;
                }
                if (this.activeCancellation != null)
                {
                    // Очередь из одного места: последний снимок вытесняет
                    // предыдущий (критерий 10).
                    this.pending = job;
                    this.status = Properties.Resources.FSACalculating;
                    return;
                }

                this.Start(job);
            }

            EventHandler started = this.Started;
            if (started != null)
            {
                started(this, EventArgs.Empty);
            }
        }

        /// <summary>
        /// Сколько раз сеанс ЗАПУСКАЛ фоновый счёт за всё время жизни.
        /// Читатель — приёмка `A145` (критерии 4 и 7): «переключение
        /// родители/дочерние не запускает FSA» и «расчётный флаг даёт ровно
        /// один пересчёт» доказываются этим числом, а не отсутствием
        /// событий — событие приходит один раз на серию, и пересчёт, съеденный
        /// очередью, через него не виден.
        /// </summary>
        public int RunCount
        {
            get
            {
                lock (this.sync)
                {
                    return this.runCount;
                }
            }
        }

        int runCount;

        /// <summary>Запуск под <see cref="sync"/>.</summary>
        void Start(Job job)
        {
            this.activeCancellation = new CancellationTokenSource();
            CancellationToken cancellation = this.activeCancellation.Token;
            job.Analyzer.CancellationToken = cancellation;
            this.runCount++;
            this.activeStamp = job.Stamp;
            this.lastStartUtc = Clock();
            this.status = Properties.Resources.FSACalculating;
            Task.Run(() => this.Compute(job, cancellation));
        }

        /// <summary>
        /// ⛔ ОТКАЗ РАЗЛОЖЕНИЯ НАЗЫВАЕТ ПРИЧИНУ (`A95`).
        ///
        /// Оба перехвата — подготовки (<see cref="EnsureUpToDate(ResultData, bool, FsaCalculationOptions)"/>)
        /// и самого счёта — писали в строку состояния ОДИН И ТОТ ЖЕ текст
        /// «Полноспектральное разложение не удалось, подробности в журнале», а
        /// причина уходила только в <see cref="Trace"/>, которого при обычном
        /// запуске никто не читает. Отсюда разряд дефекта, стоивший заходов:
        /// снимок спектра без энергетической калибровки падал пустым NRE, и
        /// обе половины опыта молчали одинаково — положительный контроль
        /// проходил ВПУСТУЮ.
        ///
        /// Слова собираются той же дверью, что у отвергнутой матрицы (`A50`) и
        /// у менеджеров-одиночек (`A22`, `A25`): <see cref="AppUi.Reason"/> —
        /// единственное соглашение о том, как называется причина, и оно
        /// обязательно с ВЛОЖЕННЫМ исключением. Второго заводить нельзя.
        ///
        /// Читателей у признака два, и оба уже есть: без окон — поток ошибок
        /// (<see cref="AppUi.Note"/>), его видят пробы и корпусные прогоны; с
        /// окнами — сама строка состояния, которую вид печатает под графиком с
        /// переносом по ширине. Модальным окном здесь сказать нельзя:
        /// <c>EnsureUpToDate</c> зовётся из подготовки данных вида, то есть
        /// изнутри отрисовки (см. <see cref="NoteOldMatrixFormat"/>).
        ///
        /// Подпись причины (<c>ERRFailureReason</c>) переведена в обе культуры;
        /// сам текст исключения приходит от платформы и переводу не подлежит.
        /// </summary>
        static string FailureText(Exception ex)
        {
            string text = Properties.Resources.FSAFailed + " "
                          + string.Format(System.Globalization.CultureInfo.InvariantCulture,
                                          Properties.Resources.ERRFailureReason,
                                          AppUi.Reason(ex));
            AppUi.Note(text);
            return text;
        }

        /// <summary>
        /// (`A312`) СЛОВА ОТКАЗА <see cref="FsaAnalyzer.Analyze"/> — по причине
        /// <see cref="FsaAnalyzer.Refusal"/>, на языке окна (обе культуры в
        /// `Resources.resx` / `Resources.ru.resx`).
        ///
        /// До 21.09.2026 слова были у ОДНОЙ причины из семи (геометрия,
        /// `A277`), остальные шесть сливались в `FSANotPossible`, и на спектре
        /// Amber `Am-241` (состав из NucBase — один образ рентгена кристалла,
        /// который матрица отклика снимает по `AMBER4`) человек читал
        /// «разложение невозможно», хотя лечится это одним нуклидом в составе.
        ///
        /// ⛔ Имён нуклидов и образов здесь нет и быть не должно: причина
        /// называет РОД лекарства (состав, полоса, калибровка), а не то, что
        /// именно снято, — подробность с числами уходит в `Trace`
        /// (<see cref="FsaAnalyzer.RefusalNote"/>). Числа порогов приходят
        /// аргументами из констант анализатора, копии в ресурсах нет.
        ///
        /// (`AMBER34`) Кривая выбрана и ОТВЕРГНУТА (точка выше единицы у долей):
        /// гейт геометрии сработал от `efficiency == null`, но чинить надо
        /// точку, а не геометрию, — называется причина кривой.
        /// `FSANotPossible` остаётся ТОЛЬКО на причину, которой этот список не
        /// знает (новый член перечисления без слов), — и это заметно.
        ///
        /// Открыт (а не <c>static</c> внутри) ради приёмки: `FsaReportViewProbe`
        /// (раздел 14) судит, что у КАЖДОГО члена перечисления есть свои слова
        /// в обеих культурах и ни один не падает в `FSANotPossible`.
        /// </summary>
        public static string RefusalText(FsaRefusal refusal, string efficiencyRefusal)
        {
            return RefusalText(refusal, efficiencyRefusal, null);
        }

        /// <summary>
        /// (`AMBER267`, 28.10.2026) То же, плюс третий случай гейта геометрии:
        /// <paramref name="uncomputedCurve"/> — имя выбранной кривой, у которой
        /// геометрия ЕСТЬ, а годных точек меньше двух (конструктор сохраняет
        /// геометрию и без «Посчитать из геометрии»). Прежде человек читал
        /// «нужна геометрия» при описанной геометрии и годной матрице — видео
        /// пользователя 28.10.2026: «он мне пишет нужна геометрия, почему она
        /// нужна, если я её уже выбрал».
        /// </summary>
        public static string RefusalText(FsaRefusal refusal, string efficiencyRefusal, string uncomputedCurve)
        {
            return RefusalText(refusal, efficiencyRefusal, uncomputedCurve,
                               DocumentManager.DeviceMatch.Guid, null, null, null, null);
        }

        /// <summary>
        /// (`AMBER307`, 06.11.2026) То же, плюс ПРИБОР спектра: гейт геометрии срабатывает и
        /// тогда, когда прибор спектра в конфигурации не найден (<c>MatchDeviceConfig</c>), и
        /// человек читал «опишите кристалл» про прибор, которого спектру не назначено, — проверка
        /// RC-110 05.11.2026 (`AMBER296`): геометрия тут ни при чём, чинить надо прибор.
        /// <paramref name="deviceMatch"/> <see cref="DocumentManager.DeviceMatch.None"/> — не
        /// найден, <see cref="DocumentManager.DeviceMatch.Ambiguous"/> — подходят несколько;
        /// <paramref name="listedDevice"/> — имя прибора, который в списке ЕСТЬ, а спектру НЕ
        /// НАЗНАЧЕН (<see cref="DeviceSituation"/>): дверь открытия зовётся только при открытии, и
        /// прибор, заведённый при открытом спектре, до него сам не доходит. Иначе — прибор
        /// назначен. <paramref name="curveWaiting"/> — имя назначенного прибора, у которого кривая с
        /// геометрией есть, а спектру она не выбрана: окно выбора кривой открывается только по щелчку
        /// «Show FSA», а разбор на панели молча отказывал «опишите кристалл». Иначе остаётся прежний
        /// текст о геометрии. Кривая, отвергнутая или не посчитанная,
        /// старше: она уже выбрана, и чинить надо её.
        /// </summary>
        public static string RefusalText(FsaRefusal refusal, string efficiencyRefusal, string uncomputedCurve,
                                         DocumentManager.DeviceMatch deviceMatch, string deviceName, string deviceSerial,
                                         string listedDevice, string curveWaiting)
        {
            if (refusal == FsaRefusal.Geometry && efficiencyRefusal == null && uncomputedCurve == null)
            {
                bool nameless = string.IsNullOrWhiteSpace(deviceName) && string.IsNullOrWhiteSpace(deviceSerial);
                if (deviceMatch == DocumentManager.DeviceMatch.None && nameless)
                {
                    return Properties.Resources.FSADeviceNone;
                }

                if (deviceMatch == DocumentManager.DeviceMatch.None
                    || deviceMatch == DocumentManager.DeviceMatch.Ambiguous)
                {
                    return string.Format(CultureInfo.InvariantCulture,
                                         deviceMatch == DocumentManager.DeviceMatch.None
                                             ? Properties.Resources.FSADeviceNotFound
                                             : Properties.Resources.FSADeviceAmbiguous,
                                         string.IsNullOrWhiteSpace(deviceName) ? "—" : deviceName.Trim(),
                                         string.IsNullOrWhiteSpace(deviceSerial) ? "—" : deviceSerial.Trim());
                }

                if (listedDevice != null)
                {
                    return string.Format(CultureInfo.InvariantCulture,
                                         Properties.Resources.FSADeviceNotAssigned, listedDevice);
                }

                if (curveWaiting != null)
                {
                    return string.Format(CultureInfo.InvariantCulture,
                                         Properties.Resources.FSACurveNotChosen, curveWaiting);
                }
            }

            switch (refusal)
            {
                case FsaRefusal.Geometry:
                    if (efficiencyRefusal != null)
                    {
                        return string.Format(CultureInfo.InvariantCulture,
                                             Properties.Resources.FSACurveRefused, efficiencyRefusal);
                    }

                    return uncomputedCurve != null
                        ? string.Format(CultureInfo.InvariantCulture,
                                        Properties.Resources.FSACurveNotComputed, uncomputedCurve)
                        : Properties.Resources.FSANoGeometry;
                case FsaRefusal.LibraryEmptied:
                    return Properties.Resources.FSALibraryEmptied;
                case FsaRefusal.NarrowBand:
                    return string.Format(CultureInfo.InvariantCulture,
                                         Properties.Resources.FSABandTooNarrow, FsaAnalyzer.MinBandChannels);
                case FsaRefusal.FewChannels:
                    return string.Format(CultureInfo.InvariantCulture,
                                         Properties.Resources.FSATooFewChannels, FsaAnalyzer.MinChannels);
                case FsaRefusal.NoFit:
                    return Properties.Resources.FSANoFit;
                case FsaRefusal.Input:
                    return Properties.Resources.FSANoCalibration;
                case FsaRefusal.NoLiveTime:
                    return Properties.Resources.FSANoLiveTime;
                default:
                    return Properties.Resources.FSANotPossible;
            }
        }

        /// <summary>
        /// (`A205`) НАСКОЛЬКО СИЛЬНЕЙШИЙ КАНДИДАТ НЕ ДОТЯНУЛ — приписка к «нет
        /// компонентов», без которой пустой разбор молчит о причине.
        ///
        /// Выходит «(Th-232 23 % &lt; 30 %)»: имя нуклида, его доля и порог. Ни
        /// одного переводимого слова здесь нет НАРОЧНО — новая строка ресурса
        /// потребовала бы правки обоих `Resources.resx`, а причина нужна на
        /// обоих языках одинаково. Числа печатаются инвариантной культурой
        /// (`A242`), группировки разрядов нет (`A244`).
        ///
        /// ⚠ Пусто — сказать нечего: кандидатов не было вовсе, и это ДРУГОЙ
        /// случай, чем «кандидат был и не дотянул». Молчать о нём честнее, чем
        /// печатать ноль как долю.
        /// </summary>
        static string Shortfall(FsaCompositionInference.Report report)
        {
            if (report == null || report.Candidates.Count == 0)
            {
                return null;
            }

            FsaParentEvidence best = null;
            double top = -1.0;
            foreach (FsaParentEvidence candidate in report.Candidates)
            {
                double share = double.IsNaN(candidate.HeadCoverage)
                    ? candidate.Coverage
                    : Math.Max(candidate.Coverage, candidate.HeadCoverage);
                if (best == null || share > top)
                {
                    best = candidate;
                    top = share;
                }
            }

            return string.Format(CultureInfo.InvariantCulture, "({0} {1} % < {2} %)",
                                 best.Name,
                                 (100.0 * top).ToString("F0", CultureInfo.InvariantCulture),
                                 (100.0 * report.Coverage).ToString("F0", CultureInfo.InvariantCulture));
        }

        /// <summary>
        /// Всё, что фоновому счёту нужно от UI-потока, — одним снимком.
        /// Снимается целиком ДО <c>Task.Run</c>: во время набора UI
        /// перезаписывает <c>Spectrum[]</c>, правит списки нуклидов и
        /// конфигурации, и фит, читающий живые объекты, собрал бы левую
        /// половину модели по старому спектру, правую — по новому.
        /// </summary>
        sealed class Job
        {
            public string Stamp;
            public string ActivityInputStamp;
            public int Generation;
            public EnergySpectrum Spectrum;
            public EnergySpectrum Background;
            public FwhmCalibration FwhmCalibration;
            public FsaEfficiency Efficiency;

            /// <summary>
            /// (`AMBER34`) Кривая выбрана, но ОТВЕРГНУТА с причиной
            /// (<see cref="FsaEfficiency.FromConfig(EfficiencyConfigData, out string)"/>);
            /// null — кривая есть либо не выбрана. Без этого отказ гейта
            /// геометрии называл бы геометрию там, где чинить надо точку.
            /// </summary>
            public string EfficiencyRefusal;

            /// <summary>
            /// (`AMBER267`) Имя выбранной кривой, у которой геометрия есть, а
            /// годных точек нет (не посчитана); null — не этот случай.
            /// </summary>
            public string UncomputedCurve;

            /// <summary>
            /// (`AMBER307`) Как нашёлся прибор спектра, снято при постановке: окно отказа гейта
            /// геометрии говорит о приборе, если его нет. Считается только у спектра без
            /// геометрии, у прочих остаётся <see cref="DocumentManager.DeviceMatch.Guid"/>.
            /// </summary>
            public DocumentManager.DeviceMatch DeviceMatch = DocumentManager.DeviceMatch.Guid;

            /// <summary>(`AMBER307`) Имя и номер прибора из файла спектра — для того же текста.</summary>
            public string DeviceName;
            public string DeviceSerial;

            /// <summary>(`AMBER307`) Прибор есть в списке, а спектру не назначен, — его имя; иначе null.</summary>
            public string DeviceListed;

            /// <summary>(`AMBER307`) Прибор назначен, кривая у него есть, спектру не выбрана, — имя прибора; иначе null.</summary>
            public string DeviceCurveWaiting;
            public ResultData CompositionInput;
            public List<NuclideDefinition> Definitions;
            public List<Peak> Peaks;
            public int[] WidthPeakChannels;
            /// <summary>(П236) Активный сет на момент постановки — источник состава «из сета».</summary>
            public NuclideSet Set;
            public FsaAnalyzer Analyzer;
            public FsaCalculationOptions Options;

            /// <summary>
            /// (П261) ЖИВОЙ спектр, с которого снят снимок, — ключ поиска пиков
            /// (<see cref="PeakSearchStarted"/>); фоновым счётом НЕ читается.
            /// </summary>
            public ResultData Source;

            /// <summary>(П261) Довод «фон вычитается» снимка — для сверки отпечатка по концу поиска пиков.</summary>
            public bool SubtractBackground;

            /// <summary>(П261) Снимок снят во время записи спектра — такой счёт не откладывается.</summary>
            public bool Recording;
        }

        Job Capture(ResultData resultData, bool subtractBackground, FsaCalculationOptions options,
                    string currentStamp, int myGeneration, bool useEfficiencyCurve)
        {
            Job job = new Job
            {
                Stamp = currentStamp,
                Generation = myGeneration,
                Options = options,
                Source = resultData,
                SubtractBackground = subtractBackground,
                Recording = resultData.ResultDataStatus != null && resultData.ResultDataStatus.Recording
            };

            // Снимок самого измерения обязателен: во время набора UI
            // перезаписывает Spectrum[], а FSA ниже читает его в Task.Run.
            // Калибровки входят в тот же снимок по той же причине.
            job.Spectrum = resultData.EnergySpectrum.Clone();
            job.Background = subtractBackground && resultData.BackgroundEnergySpectrum != null
                ? resultData.BackgroundEnergySpectrum.Clone()
                : null;
            job.FwhmCalibration = resultData.FwhmCalibration != null
                ? resultData.FwhmCalibration.Clone()
                : null;
            // Кривая эффективности: сначала СВОЯ кривая спектра — та, что
            // выбрана в панели измерения и лежит в его файле. Кривая переехала
            // из набора зон в конфигурацию прибора, и разложение обязано брать
            // её оттуда же, откуда её берёт активность: две разные кривые в
            // одном спектре — два разных ответа на один вопрос.
            EfficiencyConfigData efficiencyConfig = resultData.Efficiency != null
                ? resultData.Efficiency.Copy()
                : null;
            // (`AMBER34`) Кривая сцены поля (см²) доезжает до разбора КАК ФОРМА
            // — `FromConfig` не отвечает на неё null (иначе гейт геометрии
            // отказал бы разбору целиком, вопреки решению Amber 15.09.2026
            // «Разбор идёт, Бк скрыты с причиной»); признак нормировки несёт
            // сама кривая, читает его `FsaAnalyzer` → `FsaResult` → окно отчёта.
            // Отвергнутая кривая (точка выше единицы у долей) — причина словами.
            job.Efficiency = FsaEfficiency.FromConfig(efficiencyConfig, out job.EfficiencyRefusal);
            // (`AMBER267`) Геометрия есть, кривой из неё не вышло без названной
            // причины — значит точек нет: «Посчитать из геометрии» не нажимали.
            if (job.Efficiency == null && job.EfficiencyRefusal == null
                && efficiencyConfig != null && efficiencyConfig.HasGeometry)
            {
                job.UncomputedCurve = efficiencyConfig.Name ?? string.Empty;
            }
            // (`AMBER307`) Гейт геометрии сработает (`FsaAnalyzer.RequireGeometry`) — спросить той
            // же цепочкой, что и дверь открытия файла, есть ли у спектра прибор. Здесь, а не в
            // фоне: список приборов правит UI-поток.
            if (job.Efficiency == null || !job.Efficiency.HasGeometry)
            {
                job.DeviceMatch = DeviceSituation(resultData, out job.DeviceListed, out job.DeviceCurveWaiting);
                job.DeviceName = resultData.DeviceConfigReference != null ? resultData.DeviceConfigReference.Name : null;
                job.DeviceSerial = DocumentManager.SerialOfSpectrum(resultData);
            }
            job.CompositionInput = CompositionInput(resultData.PeakDetectionMethodConfig,
                                                    efficiencyConfig, job.Spectrum, job.FwhmCalibration,
                                                    resultData.DeviceConfig);

            // Снимок списков: их правит UI-поток (конструктор сетов, NucBase),
            // а перечисление живого списка в фоне ловит «Collection was modified».
            NuclideDefinitionManager nuclideManager = NuclideDefinitionManager.GetInstance();
            job.Definitions = new List<NuclideDefinition>(nuclideManager.NuclideDefinitions);
            // (`fixFsa2`) набор СВОЕГО документа, тот же, что в отпечатке (`OwnSet`)
            job.Set = this.OwnSet();
            job.Peaks = resultData.DetectedPeaks != null
                ? new List<Peak>(resultData.DetectedPeaks)
                : new List<Peak>();

            var centers = new SortedSet<int>();
            foreach (Peak peak in job.Peaks)
                if (peak != null) centers.Add(peak.Channel);
            job.WidthPeakChannels = new int[centers.Count];
            centers.CopyTo(job.WidthPeakChannels);

            FsaAnalyzer analyzer = new FsaAnalyzer();

            // (`A170`) Пользовательские настройки — во внутренние ключи ОДНИМ
            // фасадом; `BackscatterWithMatrix` при этом опускается, `EscapeGate`
            // не трогается.
            options.ApplyTo(analyzer);

            // (`AMBER210`) линии библиотеки приложения — называть пики вне состава;
            // имён в коде нет, всё из определений менеджера
            analyzer.LibraryLines = LibraryLinesOf(job.Definitions);

            Action<FsaAnalyzer> probeHook = ProbeAnalyzerHook;

            // (`A320`, П323 15.10.2026; решение Amber вопросником, дословно: «Только
            // для проб (Рекомендую)») ПОВТОР СТРАЖА НУЛЯ — НЕ В ПРИЛОЖЕНИИ. Повтор
            // отданного разбора нужен лишь тому, кто читает анализатор после
            // разбора; сеанс берёт только `FsaResult` (и `Refusal` при null) и
            // анализатор выбрасывает, а у сработавшего стража повтор — полный
            // разбор лишний (П310, находка 2). Крючок проб — признак такого
            // читателя (`FsaBqProbe`, `FsaLinePosProbeP255`, `FsaAnchorZeroProbeP258`,
            // `FsaComptonEdgeProbeP281` читают анализатор после разбора): с ним
            // повтор остаётся, как прежде; крючок волен поставить ключ сам.
            analyzer.AnchorZeroGuardReplay = probeHook != null;
            if (probeHook != null)
            {
                probeHook(analyzer);
            }

            // (`AMBER155` (в), П220) свойства прибора — тем же местом, что у проб,
            // снимком на UI-потоке; (`AMBER271`) кривизна тракта — СПЕКТРА: своя
            // из файла, а у файла без поля — прибора (`ResultData.TractCurvature`)
            analyzer.AdoptSpectrum(resultData);

            // Матрица отклика берётся у ТОЙ ЖЕ кривой, что и эффективность, и
            // только если её отпечаток сходится с нынешней геометрией. Не
            // сошёлся — работаем без неё, старым путём: посчитать спектр по
            // матрице чужой геометрии хуже, чем не посчитать вовсе.
            // Годность матрицы нужна переключателю и при выбранном счёте по кривой.
            // UseResponseMatrix оставляет пробам возможность пропустить чтение матрицы.
            bool oldFormat = false;
            bool fromSpectrum = false;
            string spectrumRefusal = "";
            FsaMatrixSkip skip = FsaMatrixSkip.None;
            string matrixInputStamp = MatrixInputStamp(efficiencyConfig);
            job.ActivityInputStamp = ResultInputStamp(efficiencyConfig, useEfficiencyCurve,
                job.Spectrum, job.FwhmCalibration, matrixInputStamp);
            bool sourceGeometry = job.Efficiency != null && job.Efficiency.HasGeometry && !FsaMeasurementResult.IsFieldGeometry(efficiencyConfig);
            FsaActivityMethods methods = sourceGeometry && !job.Efficiency.IsPerUnitFluence && FsaMeasurementResult.HasAbsoluteCurveOrigin(efficiencyConfig.Origin)
                ? FsaActivityMethods.Curve : FsaActivityMethods.None;
            if (efficiencyConfig != null && efficiencyConfig.HasGeometry
                && efficiencyConfig.UseResponseMatrix)
            {
                // ⛔ (`A50`) ОТКАЗ ЧИТАТЬ МАТРИЦУ ОБЯЗАН НАЗЫВАТЬ СЕБЯ. Прежде
                // `Load` возвращал `null` молча — и «файла нет» было
                // неотличимо от «файл есть, но посчитан прежним форматом»: в
                // легенде обоим доставалась одна пометка «· без матрицы».
                // Лечится это по-разному (посчитать против пересчитать), и
                // сказать человеку, что именно с ним случилось, было нечем.
                //
                // (`AMBER202`) Матрица — ОБЩИМ путём читателей: склад, а нет на
                // нём годной — приехавшая в файле спектра (в памяти). Отказ
                // встроенной называет себя строкой окна отчёта.
                EfficiencyMaker.MatrixRefusal refusal;
                int fileFormat;
                EfficiencyMaker.ResponseMatrixSource source;
                EfficiencyMaker.ResponseMatrix matrix =
                    EfficiencyMaker.ResponseMatrixStore.Resolve(efficiencyConfig, out refusal, out fileFormat,
                                                                out source, out spectrumRefusal);
                fromSpectrum = source == EfficiencyMaker.ResponseMatrixSource.Spectrum;
                if (refusal == EfficiencyMaker.MatrixRefusal.OldFormat)
                {
                    oldFormat = true;
                    this.NoteOldMatrixFormat(efficiencyConfig, fileFormat);
                }

                if (matrix != null && matrix.IsValidFor(efficiencyConfig.Geometry))
                {
                    // ⛔ Матрица кладётся ОДНИМ движением и общим кодом
                    // (`FsaMatrixBinding`, `AMBER12`): вместе с нею едут вещество
                    // кристалла (`S20`) и признак защиты. Пробы зовут его же —
                    // иначе стенд и экран расходятся молча, а снимок «до/после»
                    // выходит побитово одинаковым.
                    // (`AMBER274` Э3, `a274f`) привязка — с прибором: его поля слоя кристалла (источник QF альф,
                    // форма групп, активность ряда); у прибора без них — ровно прежняя привязка по геометрии
                    if (sourceGeometry && matrix.Normalization == EfficiencyMaker.ResponseMatrixNormalization.PerEmittedQuantum)
                    {
                        methods |= FsaActivityMethods.Matrix;
                    }

                    if (useEfficiencyCurve && methods == FsaActivityMethods.Both)
                    {
                        skip = FsaMatrixSkip.SwitchedOff;
                        fromSpectrum = false;
                    }
                    else
                    {
                        FsaMatrixBinding.BindDevice(analyzer, efficiencyConfig, matrix);
                    }
                }
                else
                {
                    // (`AMBER208` (в)) матрица прочиталась, а клеймо не сошлось —
                    // «посчитана для другой геометрии»; не прочиталась — отказ
                    // склада словом (нет файла / прежний формат / не читается)
                    skip = matrix != null ? FsaMatrixSkip.StaleGeometry : SkipOf(refusal);
                }
            }
            else
            {
                skip = efficiencyConfig != null && efficiencyConfig.HasGeometry
                    ? FsaMatrixSkip.SwitchedOff
                    : FsaMatrixSkip.NoGeometry;
            }

            // Решение о матрице — сразу, как и прежде: о нём спрашивают и до
            // того, как счёт вернулся (`ResponseMatrixFormProbe`).
            lock (this.sync)
            {
                this.matrixOldFormat = oldFormat;
                this.matrixFromSpectrum = fromSpectrum;
                this.spectrumMatrixRefusal = spectrumRefusal;
                this.matrixSkip = skip;
                this.activityMethods = methods;
                this.activityMethodsStamp = matrixInputStamp;
            }

            analyzer.CoincidenceWindowSec = DeadTimeOf(resultData);

            if (resultData.PeakDetectionMethodConfig is FWHMPeakDetectionMethodConfig peakConfig)
            {
                // Диапазон поиска пиков передаётся анализатору, но при
                // FitWholeSpectrum (умолчание) он им не пользуется — читает его
                // только запасной знаменатель при вырожденной калибровке.
                analyzer.MinEnergy = peakConfig.Min_Range;
                analyzer.MaxEnergy = peakConfig.Max_Range;
            }

            job.Analyzer = analyzer;

            return job;
        }

        /// <summary>Фоновая половина: библиотека, разбор, публикация.</summary>
        void Compute(Job job, CancellationToken cancellation)
        {
            FsaResult computed = null;
            string message = null;

            // ⛔ (`AMBER199`, 05.10.2026) Собиратель отказов чтения баз — на весь
            // фоновый счёт: сборка библиотеки, разбор, расхождения поставок.
            // Отказ НЕ кэшируется читателями (следующий пересчёт спросит базу
            // снова) и доходит до человека: строкой окна отчёта при результате,
            // припиской к причине — без него.
            FsaDatabaseFailures.Begin();
            List<string> databaseFailures;
            try
            {
                WaitHandle gate = probeGate;
                if (gate != null)
                {
                    WaitHandle.WaitAny(new[] { gate, cancellation.WaitHandle });
                }
                cancellation.ThrowIfCancellationRequested();

                // ⛔ Сборка библиотеки здесь ОДНА на обе ветки, и вторую
                // заводить нельзя. Развилка касается только того, ОТКУДА
                // берётся состав: подписи пиков как есть (прежний путь) или
                // цепочка родителя из баз (`S57`). Собирает образы в обоих
                // случаях `FsaSampleLibrary`/`FsaLibrary` — двух сборок с
                // разными правилами о линиях и рентгене в проекте быть не
                // должно.
                List<FsaComponent> library;
                // (`A205`) Чем кончился вывод состава — человеку, а не только в
                // журнал трассировки: пустой разбор при источнике «Из NucBase»
                // до 06.09.2026 не называл ни одной причины.
                string shortfall = null;
                List<FsaSampleChain> setChains = null;
                List<string> setNuclides = null;
                // (`AMBER221`) отчёт вывода — и для строки о родителях сета вне
                // состава; null — состав не выводился (из сета, по подписям)
                FsaCompositionInference.Report inferred = null;
                bool declaredBySet = false;
                if (job.Options.FromSet)
                {
                    // (П236; решение Amber 06.10.2026 «Из сета нуклидов») Состав —
                    // родители активного сета, как объявленный состав корпусных
                    // проб (`--chain=`/`--sample=`): ряд по метке `Chain`, одиночка
                    // по имени. Пики не читаются: нуклид сета без пика остаётся
                    // кандидатом и получает предел обнаружения.
                    FsaMeasurementResult.DeclaredOf(job.Set, job.Definitions, out setChains, out setNuclides);
                }
                if (setChains != null && (setChains.Count > 0 || setNuclides.Count > 0))
                {
                    FsaSampleSpec spec = FsaSampleSpec.Declared(job.CompositionInput, setChains, setNuclides,
                                                                job.Options.ChainEquilibrium, job.Options.AtomicXray);
                    job.Options.ApplyTo(spec);
                    Trace.WriteLine("FSA composition: nuclide set, chains " + setChains.Count
                                    + ", nuclides " + setNuclides.Count);
                    library = FsaSampleLibrary.Build(spec, cancellation);
                    declaredBySet = true;
                }
                else if (job.Options.DbLookups)
                {
                    FsaSampleSpec spec = FsaCompositionInference.Infer(job.Peaks, job.CompositionInput, out inferred, cancellation);
                    job.Options.ApplyTo(spec);
                    Trace.WriteLine("FSA composition: " + inferred);
                    shortfall = Shortfall(inferred);
                    library = FsaSampleLibrary.Build(spec, cancellation);
                }
                else
                {
                    // ⛔ (`AMBER306`) Метки выбирают нуклиды, образы — той же сборкой из баз,
                    // в той же обстановке спектра, что две ветки выше.
                    FsaSampleSpec spec = FsaSampleSpec.Declared(job.CompositionInput, null, null,
                                                                job.Options.ChainEquilibrium, job.Options.AtomicXray);
                    job.Options.ApplyTo(spec);
                    FsaLibrary.LabelReport labels;
                    library = FsaLibrary.BuildFromLabels(job.Peaks, job.Definitions, spec, out labels, cancellation);
                    Trace.WriteLine("FSA composition: " + labels);
                }

                if (library.Count == 0)
                {
                    message = Properties.Resources.FSANoComponents
                              + (shortfall != null ? " " + shortfall : "");
                }
                else
                {
                    // (П254) Доли «свой распад на единицу амплитуды» у членов рядов —
                    // по библиотеке ДО разбора: анализатор строит из неё свои копии.
                    Dictionary<string, double> memberRatios = MemberActivityRatiosOf(library, job.Definitions, cancellation);
                    if (job.Analyzer.AnchorWidth && job.Efficiency != null
                        && !FsaMeasurementResult.IsFieldGeometry(job.CompositionInput.Efficiency)
                        && (!job.Efficiency.IsPerUnitFluence || job.Analyzer.ResponseMatrix?.Normalization == EfficiencyMaker.ResponseMatrixNormalization.PerEmittedQuantum))
                    {
                        job.Analyzer.UseSpectrumWidth(FsaSpectrumWidth.Measure(job.Spectrum, job.Background,
                            job.FwhmCalibration, job.WidthPeakChannels, job.Analyzer.KernelChannelMean, job.Analyzer.AnchorWidthMaxRatio,
                            job.Analyzer.AnchorWidthFloor, cancellation));
                    }
                    computed = job.Analyzer.Analyze(job.Spectrum, job.Background, job.FwhmCalibration,
                                                    library, job.Efficiency);
                    cancellation.ThrowIfCancellationRequested();
                    if (computed != null)
                    {
                        RememberMemberActivityRatios(computed, memberRatios);
                        FsaMeasurementResult.RememberScale(job.CompositionInput, computed);
                        computed.ActivityInputStamp = job.ActivityInputStamp;
                        computed.CalculationOptions = job.Options;
                        computed.EfficiencyCurveName = job.Efficiency?.Name;
                        if (computed.ResponseMatrixUsed && job.Analyzer.ResponseMatrix != null)
                        {
                            computed.MatrixStamp = job.Analyzer.ResponseMatrix.Stamp;
                            computed.MatrixFileVersion = job.Analyzer.ResponseMatrix.WrittenFormatVersion;
                        }

                        // (`S187`) Расхождения поставок у нуклидов состава — здесь,
                        // в фоне: чтение базы не должно идти в окне отчёта.
                        computed.SupplyDiscrepancies = FsaCascadeSummer.SupplyDiscrepanciesOf(computed, cancellation);

                        // (`AMBER236`) Изотопный состав элемента (обеднённый уран) — тоже
                        // в фоне: читается база.
                        computed.IsotopeRatios = FsaSampleLibrary.IsotopeRatiosOf(computed, job.Analyzer.LimitQuantileK, cancellation);

                        // (`AMBER221`) родители сета вне состава — строкой отчёта;
                        // состав, объявленный сетом, их не теряет по построению
                        if (!declaredBySet)
                        {
                            computed.SetOmissions.AddRange(FsaCompositionInference.SetOmissions(
                                job.Set, job.Definitions, inferred, job.Peaks, library, cancellation));
                        }
                    }

                    if (computed == null)
                    {
                        // ⛔ (`A277`, `A312`) ОТКАЗ НАЗЫВАЕТ СЕБЯ. Гаснущий
                        // экран без слов — это ровно «признак без читателя»:
                        // человек видит пустоту и не знает, что лечится она
                        // одним описанием кристалла в редакторе геометрии —
                        // или одним нуклидом в составе. Решение о самом
                        // отказе принято ОДНИМ местом (`FsaAnalyzer.Refuse`,
                        // причина — `FsaAnalyzer.Refusal`), здесь только слова.
                        message = RefusalText(job.Analyzer.Refusal, job.EfficiencyRefusal, job.UncomputedCurve,
                                              job.DeviceMatch, job.DeviceName, job.DeviceSerial, job.DeviceListed,
                                              job.DeviceCurveWaiting);
                        // (`AMBER274`, Ф14) состав опустел снятием строк по сплошному спектру —
                        // назвать их и причину, иначе «состав пуст» при объявленном Sr-90
                        string betaOnly = job.Analyzer.Refusal == FsaRefusal.LibraryEmptied
                            ? BecquerelMonitor.FSAReportView.BetaOnlyRefusalText(job.Analyzer.BetaOnlyRemoved,
                                                                                  job.Analyzer.BetaOnlyRemovedReason,
                                                                                  job.Analyzer.BetaOnlySectionRefusal)
                            : null;
                        if (betaOnly != null)
                        {
                            message += " " + betaOnly;
                        }
                        Trace.WriteLine("FSA refused: " + job.Analyzer.Refusal
                                        + (job.Analyzer.RefusalNote != null ? " — " + job.Analyzer.RefusalNote : ""));
                    }
                }
            }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
            {
                // Finish освобождает сеанс и запускает новый заказ, если FSA уже включили снова.
            }
            catch (Exception ex)
            {
                Trace.WriteLine("FSA failed: " + ex);
                // (`A95`) Тот же приём, что у перехвата подготовки: причина
                // называется, а не остаётся в журнале трассировки.
                message = FailureText(ex);
            }
            finally
            {
                databaseFailures = FsaDatabaseFailures.End();
            }

            if (computed != null)
            {
                computed.DatabaseFailures = databaseFailures;
            }
            else if (databaseFailures.Count > 0 && message != null)
            {
                message += " " + DatabaseFailureText(databaseFailures);
            }

            this.Finish(job, computed, message);
        }

        /// <summary>
        /// ⛔ (П254, 14.10.2026) СВОИХ РАСПАДОВ ЧЛЕНА РЯДА НА ЕДИНИЦУ АМПЛИТУДЫ ЕГО КОЛОНКИ.
        ///
        /// Амплитуда разбора — в единицах того, на что даны выходы линий образа. У члена
        /// ряда они даны на распад КОРНЯ: путь из баз кладёт линию с долей ветвления от
        /// корня (<c>FsaSampleLibrary.Build</c>: выход × равновесное отношение члена к
        /// корню — и при выключенном равновесии тоже). ⛔ (`AMBER306`) Путь по меткам тех же
        /// выходов не берёт: нуклид объявлен сам, выход на свой распад, и доля выходит
        /// единицей; прежде он брал выходы библиотеки (у Amber «Tl-208 (Th-232)» 2614 —
        /// 35.85 % на распад Th-232, а не 99.75 % на свой). Строка свободного члена в окне
        /// результата — это «активность каждого изотопа в отдельности» (решение Amber
        /// 07.10.2026, `AMBER211`), и без этой доли окно печатало Tl-208 в беккерелях
        /// Bi-212: на Th232_29.07.2022 при равновесии ВЫКЛ 648.5 Бк против своих 233.1.
        ///
        /// Доля = выход линии члена в образе / выход той же линии на его СОБСТВЕННЫЙ распад
        /// по базе (<see cref="FsaSampleLibrary.DecayLines"/>, совпадение энергии 0.05 кэВ —
        /// тот же допуск «та же линия», что у сборок), группой равных отношений
        /// (<see cref="DominantRatio"/>). Считается только у членов
        /// ряда — у колонки с происхождением в ряду (<see cref="FsaComponent.DecayChainRoot"/>,
        /// путь из баз) либо у нуклида, чья строка библиотеки несёт ряд другого корня (путь
        /// по подписям); у одиночного нуклида амплитуда — его собственные распады по
        /// построению, и выходы библиотеки человека здесь не «поправляются» базой.
        /// Корень ряда своей доли не получает: она единица. Ключ — нуклид линии
        /// (<see cref="FsaLine.Nuclide"/>), то есть имя строки результата члена.
        /// </summary>
        static Dictionary<string, double> MemberActivityRatiosOf(List<FsaComponent> library,
                                                                 List<NuclideDefinition> definitions, CancellationToken cancellation)
        {
            var ratios = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
            if (library == null)
            {
                return ratios;
            }

            try
            {
                var report = new FsaSampleLibrary.Report();
                foreach (FsaComponent component in library)
                {
                    cancellation.ThrowIfCancellationRequested();
                    // (`AMBER274`, Ф14) у строки по сплошному спектру линий нет — доля по бете
                    if (component != null && component.BetaOnly)
                    {
                        BetaOnlyRatios(component, definitions, ratios, cancellation);
                        continue;
                    }

                    if (component == null || component.Kind == FsaComponentKind.Nuisance || component.Lines.Count == 0)
                    {
                        continue;
                    }

                    var members = new Dictionary<string, List<FsaLine>>(StringComparer.OrdinalIgnoreCase);
                    foreach (FsaLine line in component.Lines)
                    {
                        string member = string.IsNullOrEmpty(line.Nuclide) ? component.Name : line.Nuclide;
                        List<FsaLine> lines;
                        if (!members.TryGetValue(member, out lines))
                        {
                            lines = new List<FsaLine>();
                            members[member] = lines;
                        }

                        lines.Add(line);
                    }

                    foreach (KeyValuePair<string, List<FsaLine>> member in members)
                    {
                        cancellation.ThrowIfCancellationRequested();
                        string nucid = FsaSampleLibrary.NucidOf(member.Key);
                        if (nucid.Length == 0 || ratios.ContainsKey(member.Key)
                            || !IsChainMember(component, nucid, definitions))
                        {
                            continue;
                        }

                        List<double[]> own = FsaSampleLibrary.DecayLines(nucid, report, cancellation);
                        if (own == null || own.Count == 0)
                        {
                            continue;
                        }

                        double ratio = DominantRatio(member.Value, own, cancellation);
                        if (ratio > 0.0 && !double.IsInfinity(ratio))
                        {
                            ratios[member.Key] = ratio;
                        }
                    }
                }
            }
            catch (Exception ex) when (!cancellation.IsCancellationRequested)
            {
                // Без доли строка члена остаётся в распадах корня — как до П254; молча нельзя.
                Trace.WriteLine("FSA member activity ratios failed: " + ex);
            }

            return ratios;
        }

        /// <summary>
        /// (`AMBER274`, Ф14) Доля «свой распад на единицу амплитуды» у членов строки по
        /// сплошному спектру — тем же смыслом, что по линиям (П254), но по ВЕТВЯМ беты:
        /// Σ выходов сплошных ветвей члена в образе / Σ выходов его ветвей на собственный распад
        /// (<see cref="FsaBetaLibrary.Branches"/>). Только у члена ряда (<see cref="IsChainMember"/>):
        /// строка ряда Sr-90 при выключенном равновесии печатает Y-90 в его собственных распадах.
        /// </summary>
        static void BetaOnlyRatios(FsaComponent component, List<NuclideDefinition> definitions,
                                   Dictionary<string, double> ratios, CancellationToken cancellation)
        {
            var inImage = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
            foreach (FsaBeta beta in component.Betas)
            {
                if (!beta.IsLine && beta.Intensity > 0.0)
                {
                    double had;
                    inImage[beta.Nuclide] = (inImage.TryGetValue(beta.Nuclide, out had) ? had : 0.0) + beta.Intensity;
                }
            }

            foreach (KeyValuePair<string, double> member in inImage)
            {
                cancellation.ThrowIfCancellationRequested();
                string nucid = FsaSampleLibrary.NucidOf(member.Key);
                if (nucid.Length == 0 || ratios.ContainsKey(member.Key) || !IsChainMember(component, nucid, definitions))
                {
                    continue;
                }

                double own = 0.0;
                foreach (FsaBeta beta in FsaBetaLibrary.Branches(nucid, cancellation))
                {
                    if (!beta.IsLine && beta.Intensity > 0.0)
                    {
                        own += beta.Intensity;
                    }
                }

                double ratio = own > 0.0 ? member.Value / own : 0.0;
                if (ratio > 0.0 && !double.IsInfinity(ratio))
                {
                    ratios[member.Key] = ratio;
                }
            }
        }

        /// <summary>
        /// (П254) Доля по линиям: у каждой линии образа, нашедшей свою на собственный распад
        /// (0.05 кэВ), — отношение выходов; берётся группа РАВНЫХ отношений (до 10⁻⁶) с
        /// наибольшим суммарным выходом в образе. Сумма по всем линиям не годится: L-серию
        /// рентгена сборка образа сводит иначе, чем строки базы лежат подряд (у Tl-208 на
        /// 12.66 кэВ отношение 1.155 при 0.3594 у остальных 41 линии), и доля съезжала на
        /// 0.2 %. Путь из баз даёт одну группу (доля ветвления × множитель равновесия), путь
        /// по меткам — выходы базы, отношение единица; рукописная линия нуклида без базы
        /// сюда не доходит: собственных линий у него нет.
        /// </summary>
        static double DominantRatio(List<FsaLine> lines, List<double[]> own, CancellationToken cancellation)
        {
            var pairs = new List<KeyValuePair<double, double>>();
            foreach (FsaLine line in lines)
            {
                cancellation.ThrowIfCancellationRequested();
                if (!(line.Intensity > 0.0))
                {
                    continue;
                }

                for (int k = 0; k < own.Count; k++)
                {
                    if (Math.Abs(own[k][0] - line.Energy) < 0.05 && own[k][1] > 0.0)
                    {
                        pairs.Add(new KeyValuePair<double, double>(line.Intensity / own[k][1], line.Intensity));
                        break;
                    }
                }
            }

            if (pairs.Count == 0)
            {
                return 0.0;
            }

            pairs.Sort((x, y) => x.Key.CompareTo(y.Key));
            double bestWeight = -1.0, bestRatio = 0.0;
            int start = 0;
            while (start < pairs.Count)
            {
                int end = start;
                double weight = 0.0, weighted = 0.0;
                while (end < pairs.Count && Math.Abs(pairs[end].Key - pairs[start].Key) <= 1e-6 * pairs[start].Key)
                {
                    weight += pairs[end].Value;
                    weighted += pairs[end].Value * pairs[end].Key;
                    end++;
                }

                if (weight > bestWeight)
                {
                    bestWeight = weight;
                    bestRatio = weighted / weight;
                }

                start = end;
            }

            return bestRatio;
        }

        /// <summary>
        /// (П254) Член ряда, а не корень и не одиночка: у колонки есть происхождение в ряду
        /// с другим корнем (путь из баз), либо строка библиотеки этого нуклида несёт ряд
        /// другого корня (путь по подписям, импорт с рядом).
        /// </summary>
        static bool IsChainMember(FsaComponent component, string nucid, List<NuclideDefinition> definitions)
        {
            string root = FsaSampleLibrary.NucidOf(component.DecayChainRoot ?? "");
            if (root.Length > 0)
            {
                return root != nucid;
            }

            if (definitions != null)
            {
                foreach (NuclideDefinition definition in definitions)
                {
                    if (definition == null || FsaSampleLibrary.NucidOf(definition.NuclideName ?? "") != nucid)
                    {
                        continue;
                    }

                    string chain = FsaSampleLibrary.NucidOf((definition.Chain ?? "").Trim());
                    if (chain.Length > 0 && chain != nucid)
                    {
                        return true;
                    }
                }
            }

            return false;
        }

        /// <summary>(П254) Доли членов — при результате, которому они отвечают; живут, пока жив результат.</summary>
        static readonly ConditionalWeakTable<FsaResult, Dictionary<string, double>> MemberRatios =
            new ConditionalWeakTable<FsaResult, Dictionary<string, double>>();

        static void RememberMemberActivityRatios(FsaResult result, Dictionary<string, double> ratios)
        {
            if (result == null || ratios == null)
            {
                return;
            }

            lock (MemberRatios)
            {
                MemberRatios.Remove(result);
                MemberRatios.Add(result, ratios);
            }
        }

        /// <summary>
        /// (П254) Своих распадов члена ряда <paramref name="member"/> на единицу амплитуды
        /// колонки в разборе <paramref name="result"/> (см. <see cref="MemberActivityRatiosOf"/>);
        /// единица — у корня, одиночки, приборного образа и у результата, собранного не
        /// сеансом (сцены проб).
        /// </summary>
        public static double MemberActivityRatio(FsaResult result, string member)
        {
            if (result == null || string.IsNullOrEmpty(member))
            {
                return 1.0;
            }

            Dictionary<string, double> ratios;
            lock (MemberRatios)
            {
                if (!MemberRatios.TryGetValue(result, out ratios))
                {
                    return 1.0;
                }
            }

            double ratio;
            return ratios.TryGetValue(member, out ratio) && ratio > 0.0 && !double.IsInfinity(ratio) ? ratio : 1.0;
        }

        /// <summary>
        /// (`AMBER199`) Слова об отказе чтения баз: подпись (обе культуры) и
        /// первая строка отказа; остальные — числом. Строки отказа — имя файла,
        /// ключ и сообщение платформы, переводу не подлежат.
        /// </summary>
        public static string DatabaseFailureText(List<string> failures)
        {
            if (failures == null || failures.Count == 0)
            {
                return string.Empty;
            }

            string text = string.Format(CultureInfo.InvariantCulture,
                                        Properties.Resources.FSADatabaseFailed, failures[0]);
            if (failures.Count > 1)
            {
                text += string.Format(CultureInfo.InvariantCulture, " (+{0})", failures.Count - 1);
            }

            return text;
        }

        /// <summary>
        /// Публикация — или отказ от неё. Публикуется только счёт СВОЕГО
        /// поколения и только если за ним никто не стоит в очереди: иначе
        /// это промежуточный результат, и «актуальным» ему быть нельзя
        /// (критерий 10). Очередь запускается отсюда же, без потребителя.
        /// </summary>
        void Finish(Job job, FsaResult computed, string message)
        {
            bool idle;
            bool cancelled;
            lock (this.sync)
            {
                cancelled = this.activeCancellation.IsCancellationRequested;
                this.activeCancellation.Dispose();
                this.activeCancellation = null;
                this.activeStamp = null;
                Job next = this.pending;
                this.pending = null;
                bool withheld = false;

                if (!cancelled && next == null && job.Generation == this.generation)
                {
                    // ⛔ (П261) Снимок снят БЕЗ ПИКОВ, а пики этого спектра ещё ищутся — счёт
                    // отвечает на вопрос, которого через секунду не будет. Публиковать его
                    // нельзя: отказ «нет компонентов» / «в составе ничего не осталось» висел
                    // в отчёте всё время второго, настоящего прохода (П259, находка 6).
                    // Счёт откладывается до конца поиска (`PeakSearchEnded`): пики пришли —
                    // он выбрасывается, и потребители считают с ними; не пришли — он и есть
                    // ответ и публикуется.
                    if (!job.Recording && job.Peaks != null && job.Peaks.Count == 0
                        && this.WaitForPeakSearch(job.Source))
                    {
                        this.withheldJob = job;
                        this.withheldResult = computed;
                        this.withheldMessage = message;
                        withheld = true;
                    }
                    else
                    {
                        this.stamp = job.Stamp;
                        this.result = computed;
                        this.resultSource = job.Source;
                        this.resultUsesBackground = job.SubtractBackground;
                        this.status = message;
                    }
                }
                // Иначе: сброс уже случился (считали прежний спектр) либо
                // снимок вытеснен более поздним — публиковать нечего.
                // Отпечаток остаётся прежним, и следующий проход подготовки
                // вида закажет счёт заново, если очередь пуста.

                if (next != null)
                {
                    this.Start(next);
                }

                // Отложенный счёт событием не кончается: сеанс по-прежнему занят, и
                // потребители, перечитав его, увидели бы то же «идёт расчёт».
                idle = next == null && !withheld;
            }

            if (idle)
            {
                EventHandler handler = this.Completed;
                if (handler != null)
                {
                    handler(this, EventArgs.Empty);
                }

                // (`AMBER315`, a315f) чистка после разбора — см. CompactHeapAfterAnalysis; результат уже отдан
                if (CompactHeapAfterAnalysis && !cancelled)
                {
                    System.Runtime.GCSettings.LargeObjectHeapCompactionMode =
                        System.Runtime.GCLargeObjectHeapCompactionMode.CompactOnce;
                    GC.Collect();
                }
            }
        }

        // ------------------------------------------------------------------
        // (П261) Поиск пиков спектра и первый проход сеанса
        // ------------------------------------------------------------------

        /// <summary>Поиск пиков одного спектра: сколько поисков начато и не кончено, кто ждёт конца.</summary>
        sealed class PeakSearch
        {
            public int Pending;
            public readonly List<WeakReference> Waiters = new List<WeakReference>();
        }

        static readonly ConditionalWeakTable<ResultData, PeakSearch> PeakSearches =
            new ConditionalWeakTable<ResultData, PeakSearch>();

        /// <summary>Замок реестра поисков. Порядок замков: <see cref="sync"/> сеанса → этот, не наоборот.</summary>
        static readonly object PeakSearchSync = new object();

        /// <summary>
        /// ⛔ (П261, 14.10.2026) ПОИСК ПИКОВ СПЕКТРА НАЧАЛСЯ — первый проход сеанса без пиков
        /// подождёт его конца.
        ///
        /// Найденные пики в файл спектра не пишутся (`[XmlIgnore]`), и у открытого документа их
        /// НЕТ, пока вкладку не выберут: поиск идёт только у активного документа и только в фоне
        /// (<c>DCPeakDetectionView.UpdatePeakDetectionResult</c>). А разбор заказывают раньше —
        /// окно результата (<c>MainForm.ShowMeasurementResult</c> стоит в
        /// <c>dockPanel1_ActiveDocumentChanged</c> ДО поиска), окно отчёта, график. Первый проход
        /// сеанса поэтому шёл по спектру без пиков: из NucBase выводился пустой состав, анализатор
        /// снимал последние приборные образы и отказывал `FSALibraryEmptied` («…добавьте нуклид в
        /// состав»). Если поиск возвращался позже этого прохода (поток окон занят, поиск прежней
        /// вкладки ещё идёт — `refreshPending`), отказ публиковался и стоял в таблице отчёта всё
        /// время второго, настоящего прохода под жёлтым «идёт расчёт» — 20–40 с на ториевых
        /// спектрах Amber (П259, находка 6). Отказа на самом деле не было: были ненайденные пики.
        ///
        /// Ключ — живой <see cref="ResultData"/> (не документ: у документа их список). Начало и
        /// конец обязаны идти парой (<see cref="PeakSearchFinished"/>); звать с потока окон.
        /// Пробам и корпусу звать не нужно: без отметки сеанс ведёт себя как прежде.
        /// </summary>
        public static void PeakSearchStarted(ResultData resultData)
        {
            if (resultData == null)
            {
                return;
            }

            lock (PeakSearchSync)
            {
                PeakSearches.GetOrCreateValue(resultData).Pending++;
            }
        }

        /// <summary>
        /// (П261) Поиск пиков спектра кончился. <paramref name="searched"/> — список пиков спектра
        /// теперь ответ поиска (успех, отказ поиска, нет калибровки ПШПВ); <c>false</c> — отметка
        /// снимается БЕЗ поиска (очередь поиска ушла к другой вкладке): отложенный счёт тогда
        /// выбрасывается молча, и следующий заказ посчитает заново. Когда кончился последний
        /// начатый поиск спектра, ждавшие сеансы решают: отпечаток не сменился — отложенный счёт
        /// публикуется (ноль пиков — настоящий ответ), сменился — выбрасывается, и потребители
        /// по <see cref="Completed"/> заказывают счёт с найденными пиками.
        /// </summary>
        public static void PeakSearchFinished(ResultData resultData, bool searched)
        {
            if (resultData == null)
            {
                return;
            }

            var wake = new List<FsaAnalysisSession>();
            lock (PeakSearchSync)
            {
                PeakSearch search;
                if (!PeakSearches.TryGetValue(resultData, out search))
                {
                    return;
                }

                if (search.Pending > 0)
                {
                    search.Pending--;
                }

                if (search.Pending > 0)
                {
                    return;
                }

                foreach (WeakReference waiter in search.Waiters)
                {
                    FsaAnalysisSession session = waiter.Target as FsaAnalysisSession;
                    if (session != null)
                    {
                        wake.Add(session);
                    }
                }

                search.Waiters.Clear();
            }

            // вне замка реестра: сеанс берёт свой замок (порядок замков — см. PeakSearchSync)
            foreach (FsaAnalysisSession session in wake)
            {
                session.PeakSearchEnded(resultData, searched);
            }
        }

        /// <summary>(П261) Ищутся ли сейчас пики этого спектра.</summary>
        public static bool IsPeakSearchPending(ResultData resultData)
        {
            if (resultData == null)
            {
                return false;
            }

            lock (PeakSearchSync)
            {
                PeakSearch search;
                return PeakSearches.TryGetValue(resultData, out search) && search.Pending > 0;
            }
        }

        /// <summary>
        /// (П261) Встать в ожидание конца поиска пиков спектра — ЕСЛИ он идёт. Проверка и запись
        /// одним движением под замком реестра: иначе поиск, кончившийся между ними, не разбудил
        /// бы сеанс никогда. Зовётся под <see cref="sync"/>.
        /// </summary>
        bool WaitForPeakSearch(ResultData resultData)
        {
            if (resultData == null)
            {
                return false;
            }

            lock (PeakSearchSync)
            {
                PeakSearch search;
                if (!PeakSearches.TryGetValue(resultData, out search) || search.Pending == 0)
                {
                    return false;
                }

                foreach (WeakReference waiter in search.Waiters)
                {
                    if (ReferenceEquals(waiter.Target, this))
                    {
                        return true;
                    }
                }

                search.Waiters.Add(new WeakReference(this));
                return true;
            }
        }

        /// <summary>(П261) Забыть отложенный счёт; под <see cref="sync"/>.</summary>
        void DropWithheld()
        {
            this.withheldJob = null;
            this.withheldResult = null;
            this.withheldMessage = null;
        }

        /// <summary>
        /// (П261) Поиск пиков, которого ждал отложенный счёт, кончился. Отпечаток считается
        /// заново (поток окон — оттуда зовёт поиск): тот же — пиков у спектра так и нет, счёт и
        /// есть ответ, публикуется; другой — выбрасывается. В обоих случаях —
        /// <see cref="Completed"/>: потребители перечитывают сеанс и заказывают счёт, если он
        /// нужен. Конец без поиска (<paramref name="searched"/> = false) выбрасывает молча.
        /// </summary>
        void PeakSearchEnded(ResultData resultData, bool searched)
        {
            Job job;
            FsaResult computed;
            string message;
            lock (this.sync)
            {
                if (this.withheldJob == null || !ReferenceEquals(this.withheldJob.Source, resultData))
                {
                    return;
                }

                job = this.withheldJob;
                computed = this.withheldResult;
                message = this.withheldMessage;
                this.DropWithheld();
                if (!searched || job.Generation != this.generation)
                {
                    // счёт никому не отвечает; «считается…» прежнего снимка не оставлять
                    if (this.activeCancellation == null && this.result == null)
                    {
                        this.status = null;
                    }

                    return;
                }
            }

            bool same;
            try
            {
                same = this.StampOf(resultData, job.SubtractBackground, FsaCalculationOptions.Of(resultData)) == job.Stamp;
            }
            catch (Exception ex)
            {
                Trace.WriteLine("FSA: отпечаток по концу поиска пиков не снят: " + ex);
                same = false;
            }

            lock (this.sync)
            {
                if (this.activeCancellation != null || this.pending != null || this.withheldJob != null || job.Generation != this.generation)
                {
                    // за это время заказали новый счёт — он и ответит
                    return;
                }

                if (same)
                {
                    this.stamp = job.Stamp;
                    this.result = computed;
                    this.resultSource = job.Source;
                    this.resultUsesBackground = job.SubtractBackground;
                    this.status = message;
                }
                else if (this.result == null)
                {
                    this.status = null;
                }
            }

            EventHandler handler = this.Completed;
            if (handler != null)
            {
                handler(this, EventArgs.Empty);
            }
        }

        /// <summary>
        /// (`A50`) Сказать о матрице ПРЕЖНЕГО ФОРМАТА — громче пометки в
        /// легенде и ровно один раз на файл.
        ///
        /// Приём тот же, каким приложение говорит о непрочитанной конфигурации
        /// прибора (<see cref="AppUi"/>): без окон — строка в поток ошибок,
        /// чтобы её видели пробы и корпусные прогоны; с окнами — сообщение,
        /// которое показывает ПОТРЕБИТЕЛЬ, забрав строку в
        /// <see cref="TakeResponseMatrixNotice"/> (окно посреди отрисовки
        /// открывать нельзя, см. там же).
        ///
        /// Ключ уже сказанного — путь, время записи и размер файла: пересчитали
        /// матрицу — скажем снова, а на каждый тик набора об одном и том же
        /// файле человек не услышит ничего.
        /// </summary>
        void NoteOldMatrixFormat(EfficiencyConfigData efficiency, int fileFormat)
        {
            string path = EfficiencyMaker.ResponseMatrixStore.PathOf(efficiency.Guid);
            string key;
            try
            {
                var file = new System.IO.FileInfo(path);
                key = path + ":" + file.LastWriteTimeUtc.Ticks + ":" + file.Length;
            }
            catch (Exception)
            {
                key = path;
            }

            string text = string.Format(System.Globalization.CultureInfo.InvariantCulture,
                                        Properties.Resources.FSAMatrixOldFormat,
                                        efficiency.Name, fileFormat,
                                        EfficiencyMaker.ResponseMatrix.FormatVersion,
                                        AppUi.Where(path));
            lock (this.sync)
            {
                if (key == this.matrixNoticeSaid)
                {
                    return;
                }

                this.matrixNoticeSaid = key;
                this.matrixNotice = text;
            }

            // Молчит, когда есть окна: там строку заберёт и покажет потребитель.
            AppUi.Note(text);
        }

        /// <summary>
        /// Минимальный снимок <see cref="ResultData"/>, который нужен выводу
        /// состава из баз. Полный <c>ResultData.Clone</c> здесь избыточен: FSA
        /// не читает импульсы, ROI и метаданные, а три используемых входа уже
        /// сняты до фоновой задачи.
        ///
        /// (`AMBER180`, 05.10.2026) Прибор едет сюда тоже — ради ОДНОГО поля,
        /// вещества кристалла (`FsaSampleSpec.OfSpectrum` → `CrystalMaterialName`,
        /// второй источник долей по `A276`). До этого дня снимок его не нёс, и
        /// на пути «из баз» у кривой без геометрии отбор родителей образов
        /// вылета оставался без долей кристалла, хотя прибор их называл.
        /// Снимком служит минимальная копия с одним этим полем: прибор правит
        /// UI-поток, а читается поле уже в фоне.
        /// </summary>
        static ResultData CompositionInput(PeakDetectionMethodConfig peakConfig,
                                           EfficiencyConfigData efficiency,
                                           EnergySpectrum spectrum,
                                           FwhmCalibration fwhmCalibration,
                                           DeviceConfigInfo device)
        {
            return new ResultData
            {
                PeakDetectionMethodConfig = PeakConfigInput(peakConfig),
                Efficiency = efficiency,
                EnergySpectrum = spectrum,
                FwhmCalibration = fwhmCalibration,
                DeviceConfig = DeviceInput(device)
            };
        }

        /// <summary>
        /// (`AMBER180`) Минимальный снимок прибора для вывода состава: только
        /// вещество кристалла. Полная копия (<c>new DeviceConfigInfo(info)</c>)
        /// клонирует тракт ввода и калибровки, которые выводу не нужны.
        /// </summary>
        static DeviceConfigInfo DeviceInput(DeviceConfigInfo device)
        {
            if (device == null || string.IsNullOrEmpty(device.CrystalMaterialName))
            {
                return null;
            }

            return new DeviceConfigInfo { CrystalMaterialName = device.CrystalMaterialName };
        }

        /// <summary>
        /// Выводу состава от конфигурации поиска нужны только полоса и порог
        /// SNR. Остальные настройки остаются вне фонового снимка намеренно.
        /// </summary>
        static PeakDetectionMethodConfig PeakConfigInput(PeakDetectionMethodConfig source)
        {
            FWHMPeakDetectionMethodConfig fwhm = source as FWHMPeakDetectionMethodConfig;
            if (fwhm == null)
            {
                return null;
            }

            return new FWHMPeakDetectionMethodConfig
            {
                Min_Range = fwhm.Min_Range,
                Max_Range = fwhm.Max_Range,
                Min_SNR = fwhm.Min_SNR
            };
        }

        /// <summary>Отпечаток с настройками, снятыми с активной копии конфигурации спектра.</summary>
        public static string BuildStamp(ResultData resultData, bool subtractBackground)
        {
            return BuildStamp(resultData, subtractBackground, FsaCalculationOptions.Of(resultData));
        }

        /// <summary>
        /// ОТПЕЧАТОК ВХОДНЫХ ДАННЫХ: всё, от чего зависит разбор, и НИЧЕГО из
        /// того, что меняет только показ. Группировки родители/дочерние здесь
        /// нет и быть не должно (критерий 7); семь настроек расчёта входят
        /// строкой <see cref="FsaCalculationOptions.Stamp"/>.
        /// </summary>
        public static string BuildStamp(ResultData resultData, bool subtractBackground,
                                        FsaCalculationOptions options)
        {
            NuclideDefinitionManager manager = NuclideDefinitionManager.GetInstance();
            return BuildStamp(resultData, subtractBackground, options, manager != null ? manager.ActiveSet : null);
        }

        /// <summary>
        /// ⛔ (`fixFsa2`, 07.11.2026) ИСТОЧНИК НАБОРА НУКЛИДОВ — ДОКУМЕНТ СЕАНСА. Набор входит в
        /// отпечаток (<see cref="NuclideSetStamp"/>) и в снимок счёта (`job.Set`), а читали его из
        /// ОБЩЕГО <c>NuclideDefinitionManager.ActiveSet</c> — выбора панели пиков для АКТИВНОГО
        /// документа. Сеанс любого другого документа, спрошенный в неудачный миг, считал чужим
        /// набором: при смене документа окно результата заказывало разбор раньше, чем панель
        /// переставит набор (проверка экраном 07.11.2026, 1–2 мин лишнего счёта), а
        /// `MainForm.RefreshAllView` (окно общих настроек) зовёт подготовку вида у ВСЕХ документов,
        /// и фоновый документ в режиме «Show FSA» заказывал разбор набором активного.
        /// Документ ставит сюда свой выбор (<c>DocEnergySpectrum.SelectedNuclideSet</c>); без
        /// источника (пробы, вид без документа) — прежний общий набор.
        /// </summary>
        public Func<NuclideSet> NuclideSetSource { get; set; }

        /// <summary>
        /// (`fixFsa2`) Набор этого сеанса: источник документа, а без него — общий выбор. Набор,
        /// которого в библиотеке больше нет (удалён или библиотека сброшена), — «все», как у
        /// панели пиков (`DCPeakDetectionView.ShowNuclideSetOf`).
        /// </summary>
        NuclideSet OwnSet()
        {
            NuclideDefinitionManager manager = NuclideDefinitionManager.GetInstance();
            Func<NuclideSet> source = this.NuclideSetSource;
            if (source == null)
            {
                return manager != null ? manager.ActiveSet : null;
            }

            NuclideSet set = source();
            return set != null && manager != null && manager.NuclideSets != null && manager.NuclideSets.Contains(set)
                ? set
                : null;
        }

        /// <summary>(`fixFsa2`) Отпечаток с набором ЭТОГО сеанса — им судят «тот ли вход» сеанс и его читатели.</summary>
        public string StampOf(ResultData resultData, bool subtractBackground, FsaCalculationOptions options)
        {
            return BuildStamp(resultData, subtractBackground, options, this.OwnSet(), this.UseEfficiencyCurve);
        }

        /// <summary>То же с явным набором нуклидов (null — «все»).</summary>
        public static string BuildStamp(ResultData resultData, bool subtractBackground,
                                        FsaCalculationOptions options, NuclideSet set)
        {
            return BuildStamp(resultData, subtractBackground, options, set, false);
        }

        static string BuildStamp(ResultData resultData, bool subtractBackground,
                                 FsaCalculationOptions options, NuclideSet set, bool useEfficiencyCurve)
        {
            EnergySpectrum spectrum = resultData.EnergySpectrum;
            EnergySpectrum background = resultData.BackgroundEnergySpectrum;
            if (options == null)
            {
                options = FsaCalculationOptions.Of(resultData);
            }

            // Состав библиотеки задаётся найденными пиками, поэтому их набор
            // входит в отпечаток: сменился список пиков — разложение устарело.
            StringBuilder peakStamp = new StringBuilder();
            if (resultData.DetectedPeaks != null)
            {
                foreach (Peak peak in resultData.DetectedPeaks)
                {
                    if (peak != null) peakStamp.Append('#').Append(peak.Channel.ToString(CultureInfo.InvariantCulture));
                    if (peak != null && peak.Nuclide != null)
                    {
                        // (`A36`) В отпечаток идёт и ПОЛОЖЕНИЕ пика, а не только
                        // имя: на найденных пиках держится шкала модели, и два
                        // разбора с одинаковым списком имён, но разными
                        // центроидами — это два разных разбора.
                        peakStamp.Append(peak.Nuclide.Name).Append('@')
                                 .Append(peak.Energy.ToString("F1",
                                     System.Globalization.CultureInfo.InvariantCulture))
                                 .Append(';');
                    }
                }
            }

            // ⛔ (`A244`) Числа отпечатка печатаются ИНВАРИАНТОМ, а не культурой
            // потока. Отпечаток снимается и с UI-потока, и из фоновой задачи, а
            // культуру с подменённым разделителем ставит себе только первый:
            // «12,5» из задачи и «12.5» с формы — это два РАЗНЫХ отпечатка у
            // одного и того же спектра, то есть вечное «устарело».
            return string.Concat(
                resultData.GetHashCode().ToString(CultureInfo.InvariantCulture),
                "|", spectrum.NumberOfChannels.ToString(CultureInfo.InvariantCulture),
                "|", spectrum.TotalPulseCount.ToString(CultureInfo.InvariantCulture),
                "|", spectrum.MeasurementTime.ToString("F1", CultureInfo.InvariantCulture),
                // ⛔ (`AMBER180`, 05.10.2026) ЖИВОЕ ВРЕМЯ — в отпечатке. Разбор
                // делит на `EffectiveLiveTime` и по `LiveTime` выбирает убыль
                // наложений (`FsaAnalyzer.PileUpLossFor`, `PileUpCapFor`), а
                // «Применить поправку на мёртвое время» меняет ТОЛЬКО его: без
                // этой части отчёт FSA показывал прежние Бк, а панель выделения
                // и ось имп/с — новые. "R" — поправка бывает меньше десятой
                // доли секунды, и округление её съело бы.
                "|", spectrum.LiveTime.ToString("R", CultureInfo.InvariantCulture), spectrum.HasUnreliableLiveTime ? "!" : "",
                "|", subtractBackground ? "bg" : "nobg",
                "|", BackgroundStamp(background),
                "|", MatrixInputStamp(resultData.Efficiency),
                "|", CalibrationStamp(spectrum, resultData.FwhmCalibration),
                // (`AMBER180`) Полоса и порог поиска: `Min_Range`/`Max_Range`
                // уходят в `analyzer.MinEnergy/MaxEnergy` и в спецификацию
                // состава (`FsaSampleSpec.OfSpectrum`), `Min_SNR` — в порог
                // ожидаемых линий вывода состава (`FsaCompositionInference.Score`)
                // прямо, а не только через список пиков.
                "|", PeakConfigStamp(resultData.PeakDetectionMethodConfig),
                // (`AMBER180`) Прибор: кривизна тракта (`AdoptSpectrum`, `AMBER271`), мёртвое
                // время — окно совпадения (`CoincidenceWindowSec`) — и вещество
                // кристалла (запасной источник долей без геометрии, `A276`).
                "|", DeviceStamp(resultData),
                "|", DeviceMatchStamp(resultData),
                // Семь настроек расчёта (`A170`): источник состава (S57),
                // равновесие (S70) и пять компонентов модели. Каждая меняет
                // САМУ библиотеку или матрицу задачи, и без неё в отпечатке
                // на экране висело бы прежнее разложение.
                "|", options.Stamp,
                // (`A31`) Набор нуклидов — часть отпечатка. Состав библиотеки
                // идёт от ПОДПИСЕЙ пиков, а подписи ставит набор, и пока
                // менялись только его члены, отпечаток оставался прежним:
                // добавленный в набор нуклид на экране не появлялся, пока
                // человек не трогал что-нибудь ещё.
                "|", NuclideSetStamp(set),
                "|", peakStamp.ToString(),
                CurveSelectionStamp(resultData.Efficiency, useEfficiencyCurve));
        }

        /// <summary>
        /// Отпечаток активного набора: его имя, галка «прятать неопознанные» и
        /// СОСТАВ — число нуклидов, у которых этот набор отмечен. Правка
        /// членства меняет число, а переименование и смена набора — имя.
        ///
        /// ⚠ Считается перебором определений (полторы сотни записей), потому
        /// что членство хранится у НУКЛИДА (<see cref="NuclideDefinition.Sets"/>),
        /// а не у набора. Проход идёт на UI-потоке, там же, где снимаются
        /// остальные части отпечатка.
        /// </summary>
        static string NuclideSetStamp(NuclideSet active)
        {
            NuclideDefinitionManager manager = NuclideDefinitionManager.GetInstance();
            List<NuclideDefinition> definitions = manager != null ? manager.NuclideDefinitions : null;
            if (active == null)
            {
                // (`AMBER180`) и без набора линии образа берутся из определений
                return "all:" + DefinitionsHash(definitions).ToString(CultureInfo.InvariantCulture);
            }

            int members = 0;
            if (definitions != null)
            {
                foreach (NuclideDefinition definition in definitions)
                {
                    if (definition != null && definition.Sets != null
                        && definition.Sets.Contains(active.Id))
                    {
                        members++;
                    }
                }
            }

            return string.Concat(active.Name, ":",
                                 members.ToString(CultureInfo.InvariantCulture),
                                 active.HideUnknownPeaks ? ":hide" : "",
                                 ":", DefinitionsHash(definitions).ToString(CultureInfo.InvariantCulture));
        }

        /// <summary>
        /// (`AMBER180`, 05.10.2026) СОДЕРЖАНИЕ ОПРЕДЕЛЕНИЙ НУКЛИДОВ — свёрткой.
        /// Путь по меткам (<c>FsaLibrary.BuildFromLabels</c>) читает определения дважды:
        /// какие нуклиды есть в базе и, у подписей без базы, энергию и выход (`AMBER306`), —
        /// и правка линии в редакторе нуклидов отпечатка не меняла: разложение
        /// со старым выходом держалось на экране. Свёртка — внутри процесса
        /// (хэши строк в отпечатке живут столько же, сколько он сам).
        /// </summary>
        static int DefinitionsHash(List<NuclideDefinition> definitions)
        {
            int hash = 17;
            if (definitions == null)
            {
                return hash;
            }

            unchecked
            {
                foreach (NuclideDefinition definition in definitions)
                {
                    if (definition == null)
                    {
                        hash = hash * 31;
                        continue;
                    }

                    hash = hash * 31 + (definition.Name != null ? definition.Name.GetHashCode() : 0);
                    hash = hash * 31 + definition.Energy.GetHashCode();
                    hash = hash * 31 + definition.Intencity.GetHashCode();
                }
            }

            return hash;
        }

        /// <summary>
        /// (`AMBER180`) Фон в отпечатке: его отсчёты, число каналов (не то —
        /// фон отвергается), живое и полное время (знаменатель нормировки фона,
        /// `backgroundScale = liveTime / backgroundLive`) и его собственная
        /// шкала — по ней фон перекладывается в шкалу пробы
        /// (<c>RebinBackgroundToSpectrum</c>). Прежде здесь было одно число
        /// отсчётов.
        /// </summary>
        static string BackgroundStamp(EnergySpectrum background)
        {
            if (background == null)
            {
                return "-";
            }

            return string.Concat(
                background.TotalPulseCount.ToString(CultureInfo.InvariantCulture),
                ":", background.NumberOfChannels.ToString(CultureInfo.InvariantCulture),
                ":", background.LiveTime.ToString("R", CultureInfo.InvariantCulture), background.HasUnreliableLiveTime ? "!" : "",
                ":", background.MeasurementTime.ToString("R", CultureInfo.InvariantCulture),
                ":", CalibrationStamp(background, null));
        }

        /// <summary>(`AMBER180`) Полоса и порог поиска пиков — входы разбора и вывода состава.</summary>
        static string PeakConfigStamp(PeakDetectionMethodConfig config)
        {
            FWHMPeakDetectionMethodConfig fwhm = config as FWHMPeakDetectionMethodConfig;
            if (fwhm == null)
            {
                return "-";
            }

            return string.Concat(
                fwhm.Min_Range.ToString("R", CultureInfo.InvariantCulture),
                ":", fwhm.Max_Range.ToString("R", CultureInfo.InvariantCulture),
                ":", fwhm.Min_SNR.ToString("R", CultureInfo.InvariantCulture));
        }

        /// <summary>
        /// (`AMBER180`) Свойства прибора, которые снимок передаёт разбору:
        /// кривизна тракта, мёртвое время (окно совпадения) и вещество
        /// кристалла. Мёртвое время берётся тем же <see cref="DeadTimeOf"/>,
        /// что и снимок, — с его же перехватом заглушки.
        /// </summary>
        static string DeviceStamp(ResultData resultData)
        {
            DeviceConfigInfo device = resultData.DeviceConfig;
            if (device == null)
            {
                return "-";
            }

            // ⛔ (`AMBER271`) κ — та, которую возьмёт разбор (`FsaAnalyzer.AdoptSpectrum`):
            // своя спектра, без неё — прибора. Прежде здесь стояла κ ПРИБОРА, и у
            // спектра со своей κ отпечаток следовал бы правке окна прибора, которой
            // разбор не видит, а смены κ спектра не видел бы вовсе.
            return string.Concat(
                resultData.TractCurvature.ToString("R", CultureInfo.InvariantCulture),
                ":", DeadTimeOf(resultData).ToString("R", CultureInfo.InvariantCulture),
                ":", device.CrystalMaterialName ?? string.Empty);
        }

        /// <summary>
        /// (`AMBER307`) Нашёлся ли прибор — у спектра без геометрии, чей разбор кончится отказом:
        /// от этого зависят слова отказа. Без этой части отпечатка назначение прибора (или
        /// заведение его в конфигурации) оставляло на экране «прибор не найден», когда у нового
        /// прибора те же κ, мёртвое время и кристалл. У спектра с геометрией разбор от неё не
        /// зависит — прочерк.
        /// </summary>
        static string DeviceMatchStamp(ResultData resultData)
        {
            if (resultData.Efficiency != null && resultData.Efficiency.HasGeometry)
            {
                return "-";
            }

            string listed, curveWaiting;
            DocumentManager.DeviceMatch how = DeviceSituation(resultData, out listed, out curveWaiting);
            return how.ToString() + ":" + (listed ?? string.Empty) + ":" + (curveWaiting ?? string.Empty);
        }

        /// <summary>
        /// (`AMBER307`) Что с прибором спектра: как нашёлся бы он дверью открытия и, если нашёлся,
        /// назначен ли спектру. «Есть в списке» и «назначен» — разные вещи: дверь
        /// (<see cref="DocumentManager.AttachDeviceConfig"/>) зовётся при открытии файла, а прибор,
        /// заведённый позже, спектру кривых не приносит. <paramref name="listed"/> — имя такого
        /// прибора; null, если он назначен или не найден. Сверка по Guid: у документа лежит копия.
        /// <paramref name="curveWaiting"/> — имя назначенного прибора с кривой с геометрией, когда
        /// спектру кривая не выбрана; у спектра со своей кривой без геометрии это другой случай.
        /// </summary>
        static DocumentManager.DeviceMatch DeviceSituation(ResultData resultData, out string listed, out string curveWaiting)
        {
            DocumentManager.DeviceMatch how;
            List<DeviceConfigInfo> candidates;
            DeviceConfigInfo found = DocumentManager.MatchDeviceConfig(
                resultData, DeviceConfigManager.GetInstance().DeviceConfigList, out how, out candidates);
            DeviceConfigInfo own = resultData.DeviceConfig;
            listed = found != null
                     && (own == null || !string.Equals(own.Guid, found.Guid, StringComparison.OrdinalIgnoreCase))
                ? found.Name ?? string.Empty
                : null;
            curveWaiting = found != null && listed == null && resultData.Efficiency == null
                           && found.EfficiencyConfigs != null && found.EfficiencyConfigs.Exists(c => c != null && c.HasGeometry)
                ? found.Name ?? string.Empty
                : null;
            return how;
        }

        /// <summary>
        /// Файл матрицы отклика в отпечатке. Счёт решает «с матрицей или без»
        /// по файлу `.rmx` кривой — значит, устаревание обязано видеть его
        /// появление, пересчёт и удаление, иначе разложение «без матрицы»
        /// висит на экране и после того, как матрицу посчитали (и наоборот).
        /// Сам файл не читается — в отпечаток идут время записи и размер.
        /// </summary>
        static string MatrixInputStamp(EfficiencyConfigData efficiency)
        {
            return EfficiencyStamp(efficiency) + "|" + MatrixFileStamp(efficiency);
        }

        static string MatrixFileStamp(EfficiencyConfigData efficiency)
        {
            if (efficiency == null || !efficiency.HasGeometry)
            {
                return "-";
            }

            // Выключатель (W11) — часть отпечатка: переключение галки обязано
            // устаревать готовое разложение, иначе «с матрицей» висит на
            // экране и после выключения (и наоборот).
            if (!efficiency.UseResponseMatrix)
            {
                return "off";
            }

            // (`AMBER202`) отметка ОБОИХ источников матрицы — склада и блока из
            // файла спектра — общим местом читателей
            return EfficiencyMaker.ResponseMatrixStore.SourceStamp(efficiency);
        }

        /// <summary>
        /// Кривая эффективности в отпечатке. Счёт берёт её из
        /// resultData.Efficiency, значит и устаревание обязано на неё смотреть:
        /// выбранная в панели измерения кривая раньше в отпечаток не входила, и
        /// разложение «без кривой» держалось на экране, пока не менялось
        /// что-нибудь постороннее.
        /// </summary>
        static string EfficiencyStamp(EfficiencyConfigData efficiency)
        {
            if (efficiency == null)
            {
                return "-";
            }

            return string.Concat(
                efficiency.Guid, ":", efficiency.Origin, ":", DoseRateInput.StampNormalization(efficiency.ComputeStamp),
                ":", EfficiencyMaker.ResponseMatrix.NormalizationOf(efficiency.Geometry),
                ":", efficiency.LastUpdated.Ticks.ToString(CultureInfo.InvariantCulture),
                ":", efficiency.Curve != null
                         ? efficiency.Curve.Count.ToString(CultureInfo.InvariantCulture)
                         : "0");
        }

        /// <summary>
        /// Обе калибровки в отпечатке — от них зависят и положения, и ширины
        /// линий образа. Энергетическая снимается пробами по трём каналам, а не
        /// коэффициентами: у неё несколько представлений (полином, нелинейная),
        /// и пробы покрывают любое.
        /// </summary>
        static string CalibrationStamp(EnergySpectrum spectrum, FwhmCalibration fwhmCalibration)
        {
            StringBuilder sb = new StringBuilder();
            EnergyCalibration energy = spectrum.EnergyCalibration;
            int channels = spectrum.NumberOfChannels;
            if (energy != null && channels > 0)
            {
                sb.Append(energy.ChannelToEnergy(0.0).ToString("R", CultureInfo.InvariantCulture));
                sb.Append(',').Append(energy.ChannelToEnergy(channels / 2.0)
                                            .ToString("R", CultureInfo.InvariantCulture));
                sb.Append(',').Append(energy.ChannelToEnergy(channels - 1.0)
                                            .ToString("R", CultureInfo.InvariantCulture));
            }

            if (fwhmCalibration == null) return sb.ToString();
            sb.Append(';').Append(fwhmCalibration.GetType().Name)
              .Append(';').Append(fwhmCalibration.PeakType.ToString(CultureInfo.InvariantCulture));
            if (fwhmCalibration.PeakType == FwhmCalibration.ExpGaussExpPeakType)
            {
                sb.Append(';').Append(fwhmCalibration.ExpGaussExpLeftTail.ToString("R", CultureInfo.InvariantCulture))
                  .Append(';').Append(fwhmCalibration.ExpGaussExpRightTail.ToString("R", CultureInfo.InvariantCulture));
            }
            else if (fwhmCalibration.PeakType == FwhmCalibration.VoigtPeakType)
            {
                sb.Append(';').Append(fwhmCalibration.VoigtSigma.ToString("R", CultureInfo.InvariantCulture))
                  .Append(';').Append(fwhmCalibration.VoigtGamma.ToString("R", CultureInfo.InvariantCulture));
            }

            double[] fwhm = fwhmCalibration.Coefficients;
            if (fwhm != null)
            {
                foreach (double coefficient in fwhm)
                {
                    sb.Append(';').Append(coefficient.ToString("R", CultureInfo.InvariantCulture));
                }
            }

            return sb.ToString();
        }

        /// <summary>
        /// Мёртвое время прибора, снявшего спектр, — оно же ОКНО СОВПАДЕНИЯ
        /// каскадного суммирования (S27): длительность импульса и есть тот
        /// промежуток, внутри которого два кванта складываются в один отсчёт.
        /// Ноль — прибор его не назвал, суммирователь возьмёт своё умолчание.
        ///
        /// ⚠ Вызов обёрнут НЕ на всякий случай: `SerialInputDeviceConfig.DeadTime()`
        /// — заглушка декомпилятора и бросает `NotImplementedException`, а класс
        /// объявлен одним из вариантов `[XmlElement]` для `InputDeviceConfig`,
        /// то есть такая конфигурация читается штатно (TODO T48). Ронять из-за
        /// этого разложение нельзя: мёртвое время — уточнение поправки, а не
        /// условие её существования.
        /// </summary>
        static double DeadTimeOf(ResultData resultData)
        {
            try
            {
                if (resultData == null || resultData.DeviceConfig == null
                    || resultData.DeviceConfig.InputDeviceConfig == null)
                {
                    return 0.0;
                }

                double deadTime = resultData.DeviceConfig.InputDeviceConfig.DeadTime();
                return deadTime > 0.0 ? deadTime : 0.0;
            }
            catch (Exception ex)
            {
                Trace.WriteLine("FSA: мёртвое время недоступно, окно совпадения по умолчанию: " + ex.Message);
                return 0.0;
            }
        }

        /// <summary>(П195) Умолчание карточки пробы — вес, кг (`SampleInfoData`).</summary>
        public const double DefaultCardWeightKg = 1.0;

        /// <summary>(П195) Умолчание карточки пробы — объём, л (`SampleInfoData`).</summary>
        public const double DefaultCardVolumeL = 1.0;

        /// <summary>
        /// (`AMBER159`, П195 01.10.2026; решение Amber «Предупреждение с
        /// величиной») ПЛОТНОСТЬ ПРОБЫ ПРОТИВ ПЛОТНОСТИ СЦЕНЫ. Разбор считает
        /// активность матрицей (и кривой из геометрии) с плотностью вещества
        /// источника сцены (<see cref="EfficiencyMaker.GeometryModel.Source"/>),
        /// а вес и объём пробы человек вписывает в карточку
        /// (<see cref="SampleInfoData.Weight"/>, кг; <see cref="SampleInfoData.Volume"/>,
        /// л — единицы хранения, `DCSampleInfoView`), и до 01.10.2026 их никто
        /// не сверял: проба 1.3 г/см³ в маринелли со сценой 0.66 давала
        /// активность ниже на 15 % при 60 кэВ и на 7 % при 662 — молча.
        ///
        /// Поправка активности НЕ делается (решение Amber: делается только
        /// сверка); здесь — расхождение и оценка цены. null — сверять нечего:
        /// нет веса или объёма (нуль — «не вписан»), нет геометрии, у сцены нет
        /// пробы (точечный источник).
        ///
        /// Зовёт окно отчёта при каждом заполнении, а не сеанс при счёте:
        /// вес и объём в отпечаток разбора не входят (на разложение они не
        /// влияют), и строка, посчитанная при счёте, осталась бы старой после
        /// правки карточки.
        ///
        /// ⚠ Цена — ОЦЕНКА, названная так и в строке окна: наклон ln ε по
        /// плотности из прямого счёта П191 на маринелли 1 л
        /// (`Nano16Pro_Marinelli.in`, ρ 0.66 / 1.3, 3 М историй на узел, шум
        /// узла 1.3…1.8 %): ε(0.66)/ε(1.3) = 1.177 при 60 кэВ и 1.078 при 662 —
        /// у другого сосуда и другой высоты пробы наклон другой.
        /// </summary>
        public static FsaSampleDensityCheck CheckSampleDensity(SampleInfoData sample,
                                                               EfficiencyMaker.GeometryModel geometry)
        {
            if (sample == null || geometry == null || geometry.Source == null
                || !geometry.HasSampleVolume
                || !(sample.Weight > 0.0) || !(sample.Volume > 0.0)
                || double.IsInfinity(sample.Weight) || double.IsInfinity(sample.Volume)
                || !(geometry.Source.Density > 0.0))
            {
                return null;
            }

            // ⚠ (П195) 1 кг и 1 л РОВНО — умолчание карточки (`SampleInfoData`:
            // `weight = 1.0`, `volume = 1.0`), а не вписанные числа: так стоит у
            // 112 из 131 спектра корпуса и у спектров витрины Amber. Посылка
            // решения «нуль — не вписан» уже реальности; сверять умолчание значило
            // бы красить «+52 %» почти каждое измерение в маринелли ОИСН 0.66.
            // Цена — настоящая проба 1 кг в 1 л не сверяется; выбор — за Amber.
            if (sample.Weight == DefaultCardWeightKg && sample.Volume == DefaultCardVolumeL)
            {
                return null;
            }

            // кг/л = г/см³
            double sampleDensity = sample.Weight / sample.Volume;
            double sceneDensity = geometry.Source.Density;
            double delta = sampleDensity - sceneDensity;
            return new FsaSampleDensityCheck
            {
                SampleDensity = sampleDensity,
                SceneDensity = sceneDensity,
                DeviationPercent = 100.0 * (sampleDensity / sceneDensity - 1.0),
                Efficiency60Percent = 100.0 * (Math.Exp(-FsaSampleDensityCheck.LogSlope60 * delta) - 1.0),
                Efficiency662Percent = 100.0 * (Math.Exp(-FsaSampleDensityCheck.LogSlope662 * delta) - 1.0)
            };
        }
    }

    /// <summary>
    /// (`AMBER159`, П195) Итог сверки плотности пробы с плотностью сцены —
    /// <see cref="FsaAnalysisSession.CheckSampleDensity"/>; читает окно отчёта.
    /// </summary>
    public sealed class FsaSampleDensityCheck
    {
        /// <summary>
        /// Наклон −d ln ε / dρ пика при 60 кэВ, см³/г: ln(0.01705/0.01449)/0.64
        /// по прямому счёту П191 (маринелли 1 л, ρ 0.66 против 1.3).
        /// </summary>
        public const double LogSlope60 = 0.2542;

        /// <summary>То же при 662 кэВ: ln(0.00371/0.00344)/0.64.</summary>
        public const double LogSlope662 = 0.1181;

        /// <summary>
        /// Порог предупреждения по |расхождению плотностей|, % — из решения
        /// Amber 01.10.2026 («при |Z| &gt; 10 % — предупреждение в окне отчёта»).
        /// </summary>
        public const double WarningPercent = 10.0;

        /// <summary>Плотность пробы W/V, г/см³.</summary>
        public double SampleDensity { get; set; }

        /// <summary>Плотность вещества источника сцены, г/см³.</summary>
        public double SceneDensity { get; set; }

        /// <summary>(ρ пробы / ρ сцены − 1) · 100, %.</summary>
        public double DeviationPercent { get; set; }

        /// <summary>
        /// Оценка ε пробы против ε сцены при 60 кэВ, % (знак: минус — у пробы
        /// эффективность ниже, активность разбора занижена так же).
        /// </summary>
        public double Efficiency60Percent { get; set; }

        /// <summary>То же при 662 кэВ, %.</summary>
        public double Efficiency662Percent { get; set; }

        /// <summary>|расхождение| выше порога — строка окна красная.</summary>
        public bool Warning
        {
            get { return Math.Abs(this.DeviationPercent) > WarningPercent; }
        }
    }

    /// <summary>
    /// ⛔ (`AMBER326`, a326p; решение Amber 11.11.2026 вопросником, дословно: «Прогрев в фоне при запуске
    /// (Рекомендую)») ПРОГРЕВ FSA ПРИ ЗАПУСКЕ ПРОГРАММЫ. Первый разбор процесса платил за то, чего второй уже
    /// не платит: компиляцию кода разбора при первом исполнении и первое открытие базы нуклидов. Здесь то и
    /// другое делается заранее, в фоновом потоке с пониженным приоритетом, по образцу фонового отпечатка
    /// `matdb` (<c>MaterialDatabase.PrefetchSimulatorDataFingerprint</c>):
    ///   1. база нуклидов открывается на чтение и закрывается — грузится библиотека SQLite и её родная часть;
    ///   2. методы разбора компилируются без исполнения (<see cref="RuntimeHelpers.PrepareMethod(RuntimeMethodHandle)"/>):
    ///      ни один расчёт не идёт, статических кэшей прогрев не трогает — числа разбора от него не зависят.
    /// Отказ любого шага молчалив: прогрев ничего не обещает, первый разбор без него идёт как прежде.
    /// </summary>
    public static class FsaWarmup
    {
        static int started;
        static readonly ManualResetEventSlim Finished = new ManualResetEventSlim(false);

        /// <summary>Сколько методов скомпилировано и за сколько миллисекунд — пробам; до конца прогрева нули.</summary>
        public static int MethodsPrepared { get; private set; }

        /// <summary>См. <see cref="MethodsPrepared"/>.</summary>
        public static double Milliseconds { get; private set; }

        /// <summary>Запустить прогрев в фоне; повторный вызов ничего не делает.</summary>
        public static void Start()
        {
            if (Interlocked.Exchange(ref started, 1) != 0)
            {
                return;
            }

            var thread = new Thread(Run)
            {
                IsBackground = true,
                Priority = ThreadPriority.BelowNormal,
                Name = "FSA warm-up"
            };
            thread.Start();
        }

        /// <summary>Дождаться конца прогрева (пробам: «как приложение, в котором человек успел открыть спектр»).</summary>
        public static bool Wait(int milliseconds)
        {
            return Finished.Wait(milliseconds);
        }

        static void Run()
        {
            Stopwatch clock = Stopwatch.StartNew();
            int prepared = 0;
            try
            {
                OpenNuclideDatabase();
                foreach (Type type in WarmTypes())
                {
                    prepared += Prepare(type);
                }
            }
            catch (Exception)
            {
                // прогрев ничего не обещает
            }
            finally
            {
                MethodsPrepared = prepared;
                Milliseconds = clock.Elapsed.TotalMilliseconds;
                Finished.Set();
            }
        }

        static void OpenNuclideDatabase()
        {
            try
            {
                string path = System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "nucdb.sqlite");
                if (!System.IO.File.Exists(path))
                {
                    return;
                }

                using (var connection = new Microsoft.Data.Sqlite.SqliteConnection(
                    EfficiencyMaker.MaterialDatabase.ReadOnlyConnection(path, true)))
                {
                    connection.Open();
                    using (Microsoft.Data.Sqlite.SqliteCommand command = connection.CreateCommand())
                    {
                        command.CommandText = "SELECT count(*) FROM sqlite_master";
                        command.ExecuteScalar();
                    }
                }
            }
            catch (Exception)
            {
                // отказ базы назовёт себя сам при первом настоящем чтении
            }
        }

        /// <summary>Типы разбора: всё пространство имён FSA и матрица отклика с её вложенными типами.</summary>
        static List<Type> WarmTypes()
        {
            Type[] all;
            try
            {
                all = typeof(FsaWarmup).Assembly.GetTypes();
            }
            catch (System.Reflection.ReflectionTypeLoadException error)
            {
                all = error.Types;
            }

            string fsa = typeof(FsaWarmup).Namespace;
            string matrix = typeof(EfficiencyMaker.ResponseMatrix).FullName;
            var types = new List<Type>();
            foreach (Type type in all)
            {
                if (type == null || type.ContainsGenericParameters || type.IsInterface)
                {
                    continue;
                }

                string name = type.FullName ?? string.Empty;
                if (type.Namespace == fsa || name == matrix || name.StartsWith(matrix + "+", StringComparison.Ordinal))
                {
                    types.Add(type);
                }
            }

            return types;
        }

        static int Prepare(Type type)
        {
            const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Static
                | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic
                | System.Reflection.BindingFlags.DeclaredOnly;
            int prepared = 0;
            var methods = new List<System.Reflection.MethodBase>();
            methods.AddRange(type.GetMethods(flags));
            methods.AddRange(type.GetConstructors(flags));
            foreach (System.Reflection.MethodBase method in methods)
            {
                // статический конструктор не трогаем: его время — первое обращение к типу, как и было
                if (method.IsAbstract || method.ContainsGenericParameters || (method.IsConstructor && method.IsStatic)
                    || (method.GetMethodImplementationFlags() & System.Reflection.MethodImplAttributes.InternalCall) != 0
                    || (method.Attributes & System.Reflection.MethodAttributes.PinvokeImpl) != 0)
                {
                    continue;
                }

                try
                {
                    RuntimeHelpers.PrepareMethod(method.MethodHandle);
                    prepared++;
                }
                catch (Exception)
                {
                    // метод, который не компилируется заранее, скомпилируется при первом вызове
                }
            }

            return prepared;
        }
    }
}
