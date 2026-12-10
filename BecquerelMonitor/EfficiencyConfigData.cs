using System;
using System.Collections.Generic;
using System.Xml.Serialization;
using BecquerelMonitor.EfficiencyMaker;

namespace BecquerelMonitor
{
    /// <summary>Откуда взялась кривая. Влияет на то, что с ней можно делать.</summary>
    public enum EfficiencyOrigin
    {
        /// <summary>Посчитана из геометрии монте-карловским переносом.</summary>
        Simulation,

        /// <summary>
        /// Импортирована из файла LSRM (`.txt`, `.efa`, `.efr`) в конструкторе
        /// кривой, геометрия — полями или `.in` (`AMBER226`); до 15.10.2026 ещё и
        /// кнопкой вкладки прибора (`AMBER13`/`AMBER18`, снята — `AMBER227`).
        /// </summary>
        Lsrm,

        /// <summary>
        /// Восстановлена по измеренным спектрам (форма — из равновесия).
        /// Сам путь снят 13.09.2026 (`AMBER25`, решение Amber); значение
        /// остаётся, чтобы читались конфигурации, записанные до того, —
        /// `Origin` хранится в файле.
        /// </summary>
        Measurement,

        /// <summary>Введена руками или взята из чужого файла.</summary>
        Manual
    }

    /// <summary>
    /// (`AMBER274` Э3, полоса `a274f` 14.11.2026) ФОРМА ГРУПП АЛЬФ кристалла этого прибора — замер по его защищённым
    /// фонам. Решение Amber 14.11.2026 вопросником, дословно: «Мерить форму по фону». Параметры — те, что кладёт в
    /// слой <see cref="FullSpectrumAnalysis.CrystalOwnParts"/>: добавочная FWHM групп (доля места группы, сверх
    /// приборной), доля событий в низкой полке и длина полки (доля места).
    ///
    /// ⛔ Почему полем прибора, а не строкой `matdb.scint_alpha_quenching` рядом с QF: форма измерена на ОДНОМ
    /// кристалле одного прибора и описывает его, а не вещество (ширина и полка групп — свойство сбора света и
    /// упаковки этого кристалла; QF — тоже замер одного кристалла, но таблица QF уже заведена словом Amber, а
    /// новые её столбцы — запись в базу и смена схемы, на которую слова нет). Поле едет с конфигурацией прибора
    /// и со снимком кривой в файле спектра; числа формы входят в клеймо раздела слоя значением
    /// (`RecipeStamp`, `:aw/:af/:al`), так что правка поля раздел отвергает сама. Действует только вместе с
    /// источником QF (<see cref="EfficiencyConfigData.AlphaQuenchingSource"/>): без QF альф в слое нет.
    /// </summary>
    public class AlphaGroupShape
    {
        /// <summary>Добавочная FWHM группы альф, доля места группы на шкале (сверх приборной FWHM, в квадратуре).</summary>
        public double ExtraFwhmShare { get; set; }

        /// <summary>Доля событий альфы в низкой полке, 0…1.</summary>
        public double ShelfShare { get; set; }

        /// <summary>Длина полки, доля места группы.</summary>
        public double ShelfLength { get; set; }

        /// <summary>Чем измерено (метка замера) — человеку, на числа не влияет.</summary>
        public string Origin { get; set; }

        public AlphaGroupShape Clone()
        {
            return (AlphaGroupShape)this.MemberwiseClone();
        }
    }

    /// <summary>
    /// (`AMBER274` Э3, полоса `a274f` 14.11.2026) АКТИВНОСТЬ РЯДА Ac-227 КРИСТАЛЛА этого прибора: активность головы
    /// ряда и дата, на которую она задана (по счёту альф фонов). Решение Amber 14.11.2026 вопросником, дословно:
    /// «По фону с распадом (Рекомендую)»: когда счёт ряда по альфам спектра не годен (в окне альф линии пробы),
    /// разбор берёт ряд отсюда с распадом головы (T½ — `nucdb`). Имени нуклида в поле нет: голова ряда — запись
    /// раздела слоя.
    /// </summary>
    public class CrystalSeriesActivity
    {
        /// <summary>Активность головы ряда на дату <see cref="Date"/>, Бк.</summary>
        public double ActivityBq { get; set; }

        /// <summary>Дата, на которую задана активность.</summary>
        public DateTime Date { get; set; }

        /// <summary>Чем измерено (метка замера) — человеку.</summary>
        public string Origin { get; set; }

        public CrystalSeriesActivity Clone()
        {
            return (CrystalSeriesActivity)this.MemberwiseClone();
        }
    }

    /// <summary>
    /// Кривая эффективности регистрации вместе с геометрией, в которой она
    /// получена. Живёт в конфигурации устройства: кривая привязана к ПРИБОРУ И
    /// ГЕОМЕТРИИ, а не к набору зон, — эффективность полного поглощения зависит
    /// от телесного угла и самопоглощения в пробе, и один и тот же кристалл в
    /// маринелли и с точечным источником даёт разные кривые. Раньше она лежала
    /// секцией в ROI-конфиге, где ей было не место: ROI — это набор окон.
    ///
    /// Структура САМОДОСТАТОЧНА: чтобы открыть её в конструкторе кривой, не
    /// нужны ни файл геометрии `.in`, ни файл кривой. Это нужно не для красоты
    /// — файл спектра несёт копию активной конфигурации и уходит другому
    /// пользователю, у которого этого прибора нет вовсе; он обязан получить всё
    /// то же самое.
    /// </summary>
    public class EfficiencyConfigData
    {
        public string Guid
        {
            get { return this.guid; }
            set { this.guid = value; }
        }

        public string Name
        {
            get { return this.name; }
            set { this.name = value; }
        }

        public DateTime LastUpdated
        {
            get { return this.lastUpdated; }
            set { this.lastUpdated = value; }
        }

        public EfficiencyOrigin Origin
        {
            get { return this.origin; }
            set { this.origin = value; }
        }

        /// <summary>
        /// Точки кривой по возрастанию энергии: энергия, эффективность долей,
        /// погрешность в процентах. Тип тот же, что был в ROI, — числа и их
        /// смысл переезд не меняет.
        /// </summary>
        public List<ROIEfficiencyData> Curve
        {
            get { return this.curve; }
            set { this.curve = value; }
        }

        /// <summary>
        /// Геометрия, в которой кривая получена. Может отсутствовать: кривая,
        /// восстановленная по спектрам, геометрии не имеет и пересчитана быть
        /// не может — но пользоваться ею можно, для активности нужна только
        /// эффективность.
        ///
        /// Размеры — в МИЛЛИМЕТРАХ, как и везде в <see cref="GeometryModel"/>.
        ///
        /// (`AMBER47`) Зазору без вещества ставится воздух ПРИ ПРИСВОЕНИИ —
        /// это и есть вход геометрии из XML: `XmlSerializer` собирает
        /// `GeometryModel` целиком и лишь потом зовёт сеттер, так что сюда
        /// приезжает конфигурация прибора до 08.09.2026 (без `&lt;Gap&gt;`
        /// вовсе), файл с пустым блоком `&lt;Gap /&gt;` и спектр, несущий
        /// свою кривую с геометрией. Заданное вещество (вода в живом конфиге
        /// Amber в том числе) не трогается — <see cref="GeometryModel.ApplyGapDefault"/>.
        /// </summary>
        public GeometryModel Geometry
        {
            get
            {
                var current = geometry;
                var import = gdmlImport;
                if (current != null && import != null && string.IsNullOrEmpty(current.TransportScene?.Packed))
                    gdmlRestore.Update(current, import);
                return current;
            }
            set
            {
                this.geometry = value;
                if (value != null)
                {
                    value.ApplyGapDefault();

                    // (`AMBER67`) ...и ТУТ ЖЕ перенос вещества слотов на состав
                    // действующей библиотеки: конфигурация прибора несёт
                    // вещество СНИМКОМ, и правка засева до неё иначе не
                    // доезжает. Трогается только снимок, побитово равный
                    // прежнему засеву, — см. <see cref="GeometryMaterialStore.MigrateGeometry"/>.
                    GeometryMaterialStore.MigrateGeometry(value);
                }
            }
        }

        public CDATA Note
        {
            get { return this.note; }
            set { this.note = value; }
        }

        /// <summary>
        /// Клеймо «чем посчитана» для кривой из геометрии (E12): версия физики
        /// переноса, историй на узел, сетка — инвариантной строкой вида
        /// `phys=6; hist=200000; grid=40-3000 keV/34 std`. Пусто у кривой,
        /// восстановленной по измерениям или введённой руками. Без клейма
        /// кривая в конфигурации неотличима от посчитанной другой физикой.
        /// </summary>
        public string ComputeStamp
        {
            get { return this.computeStamp; }
            set { this.computeStamp = value; }
        }

        /// <summary>
        /// (`AMBER185`, решение Amber 05.10.2026 «Отпечаток + предупреждение»)
        /// Отпечаток геометрии, ДЛЯ КОТОРОЙ посчитана кривая
        /// (<see cref="ResponseMatrix.GeometryFingerprint"/>): ставится вместе с
        /// кривой и только ею. Правка одной геометрии (её сохранение само по
        /// себе законно) кривую не трогает и отпечаток не двигает — расхождение
        /// и есть признак «кривая посчитана для другой геометрии»
        /// (<see cref="CurveGeometryMismatch"/>). Пусто у кривой, посчитанной до
        /// 05.10.2026, у ручной и у восстановленной по измерениям: о них
        /// сказать нечего, и предупреждения нет.
        /// </summary>
        public string GeometryFingerprint
        {
            get { return this.geometryFingerprint; }
            set { this.geometryFingerprint = value ?? ""; }
        }

        /// <summary>
        /// (`AMBER322`) Геометрия импортирована из файла GDML: имя файла, sha256 копии рядом с конфигурацией и
        /// что из файла взято. null — обычная геометрия, элемента в XML нет (прежние файлы побайтно прежние).
        /// </summary>
        public BecquerelMonitor.EfficiencyMaker.GdmlImportInfo GdmlImport
        {
            get { return this.gdmlImport; }
            set { this.gdmlImport = value; }
        }

        public bool ShouldSerializeGdmlImport()
        {
            return this.gdmlImport != null;
        }

        /// <summary>
        /// (`AMBER274` Э3, полоса `a274n`, 14.11.2026) ИСТОЧНИК ГАШЕНИЯ АЛЬФ кристалла этого прибора — имя строки
        /// (`source`) таблицы `matdb.scint_alpha_quenching` (<see cref="FullSpectrumAnalysis.ScintAlphaQuenching"/>).
        /// Решение Amber 14.11.2026 вопросником, дословно: «Источник QF — полем прибора (Рекомендую)». QF альф LaBr₃
        /// измерен на ОДНОМ кристалле (второй прибор, строка `a274a_bg_vertices`, `is_default = 0`), и брать его «по
        /// веществу» нельзя: у `LABR_BRIL` (тот же LaBr₃) альфы не включаются (решение Amber 13.11.2026). Поэтому
        /// источник называет ПРИБОР: заполнено — слой кристалла берёт альфы с этим QF; пусто — строка `is_default = 1`
        /// вещества, а её нет — альф нет, как прежде. Пустое поле в XML не пишется — прежние конфигурации и
        /// спектры побайтно прежние.
        /// </summary>
        public string AlphaQuenchingSource
        {
            get { return this.alphaQuenchingSource; }
            set { this.alphaQuenchingSource = value ?? ""; }
        }

        public bool ShouldSerializeAlphaQuenchingSource()
        {
            return !string.IsNullOrEmpty(this.alphaQuenchingSource);
        }

        /// <summary>
        /// (`AMBER274` Э3, полоса `a274f` 14.11.2026) Форма групп альф кристалла прибора (<see cref="BecquerelMonitor.AlphaGroupShape"/>).
        /// null — формы нет: элемента в XML нет, прежние конфигурации и спектры побайтно прежние; альфы слоя (если
        /// задан источник QF) ложатся без формы.
        /// </summary>
        public AlphaGroupShape AlphaGroupShape
        {
            get { return this.alphaGroupShape; }
            set { this.alphaGroupShape = value; }
        }

        public bool ShouldSerializeAlphaGroupShape()
        {
            return this.alphaGroupShape != null;
        }

        /// <summary>
        /// (`AMBER274` Э3, полоса `a274f` 14.11.2026) Активность ряда Ac-227 кристалла прибора и её дата
        /// (<see cref="BecquerelMonitor.CrystalSeriesActivity"/>) — запасной путь счёта ряда по альфам. null — поля нет:
        /// элемента в XML нет, негодный счёт оставляет строку ряда свободной, как прежде.
        /// </summary>
        public CrystalSeriesActivity CrystalSeriesActivity
        {
            get { return this.crystalSeriesActivity; }
            set { this.crystalSeriesActivity = value; }
        }

        public bool ShouldSerializeCrystalSeriesActivity()
        {
            return this.crystalSeriesActivity != null;
        }

        /// <summary>
        /// Пустой отпечаток в XML не пишется: конфигурации и спектры без
        /// кривой из геометрии остаются побайтно прежними (образец `XmlSerializer`
        /// «ShouldSerialize&lt;имя&gt;»).
        /// </summary>
        public bool ShouldSerializeGeometryFingerprint()
        {
            return !string.IsNullOrEmpty(this.geometryFingerprint);
        }

        /// <summary>
        /// (`AMBER185`) Кривая есть, геометрия есть, отпечаток при кривой
        /// записан — и не сходится с геометрией, что лежит рядом. Пустой
        /// отпечаток — «не знаем», и это НЕ расхождение.
        /// </summary>
        [XmlIgnore]
        public bool CurveGeometryMismatch
        {
            get
            {
                return this.HasCurve && this.HasGeometry
                       && !string.IsNullOrEmpty(this.geometryFingerprint)
                       && !string.Equals(this.geometryFingerprint,
                                         ResponseMatrix.GeometryFingerprint(this.Geometry),
                                         StringComparison.Ordinal);
            }
        }

        /// <summary>
        /// ⛔ (`AMBER269` дефект 5, полоса `phys29b` 02.11.2026) Расхождение отпечатка
        /// (<see cref="CurveGeometryMismatch"/>) — НЕ правка геометрии: отпечаток при кривой
        /// равен отпечатку этой же геометрии без строки сдвига точки в капсуле
        /// (<see cref="ResponseMatrix.GeometryFingerprintBeforeSourceOffset"/>). Кривая
        /// посчитана прежней версией программы — до того, как точку источника отодвинули
        /// от корпуса (Ф6, 30.10.2026), — и
        /// предупреждение обязано назвать эту причину, а не «геометрию правили после расчёта».
        /// </summary>
        [XmlIgnore]
        public bool CurveBeforeSourceOffset
        {
            get
            {
                return this.CurveGeometryMismatch
                       && string.Equals(this.geometryFingerprint,
                                        ResponseMatrix.GeometryFingerprintBeforeSourceOffset(this.geometry),
                                        StringComparison.Ordinal);
            }
        }

        /// <summary>
        /// Пускать ли матрицу отклика этой кривой в полноспектральный разбор
        /// (W11): раньше годная матрица включалась сама и выключателя не было.
        /// Галка в форме «Матрица отклика» снята 07.10.2026 (П242, Amber: «Эту
        /// галку убрать. Значение по умолчанию взять - включена.»), и вместе с
        /// ней — ЧТЕНИЕ ключа из файлов: `[XmlIgnore]` нарочно. Сохранённое
        /// прежде `false` (в конфигурации прибора или в кривой файла спектра)
        /// без галки выключало бы матрицу невидимо и навсегда — теперь такой
        /// файл читается со «вкл». В памяти выключатель остаётся для проб,
        /// которые меряют разбор без матрицы.
        /// </summary>
        [XmlIgnore]
        public bool UseResponseMatrix
        {
            get { return this.useResponseMatrix; }
            set { this.useResponseMatrix = value; }
        }

        /// <summary>
        /// (`AMBER202`) Матрица отклика, приехавшая с этой кривой В ФАЙЛЕ
        /// СПЕКТРА (блок `ResultData.EmbeddedResponseMatrix`). Только в памяти:
        /// `[XmlIgnore]` нарочно — запись кривой сериализуется и в
        /// конфигурацию прибора (`config\device\*.xml`), а матрице там не
        /// место (шапка <see cref="ResponseMatrixSource"/>). Читатели берут её
        /// через <see cref="ResponseMatrixStore.Resolve"/>, когда на складе нет
        /// годной.
        /// </summary>
        [XmlIgnore]
        public EmbeddedResponseMatrix EmbeddedMatrix
        {
            get { return this.embeddedMatrix; }
            set { this.embeddedMatrix = value; }
        }

        [XmlIgnore]
        public bool HasCurve
        {
            get { return this.curve != null && this.curve.Count > 1; }
        }

        [XmlIgnore]
        public bool HasGeometry
        {
            get { return this.geometry != null; }
        }

        public EfficiencyConfigData()
        {
        }

        public EfficiencyConfigData(string name)
        {
            this.guid = System.Guid.NewGuid().ToString();
            this.name = name;
            this.lastUpdated = DateTime.Now;
        }

        /// <summary>
        /// Полная копия с НОВЫМ идентификатором — для кнопки «Дублировать».
        /// Сохранить прежний значило бы завести двух разных с одним именем в
        /// ссылках, а по ссылке их потом ищут.
        /// </summary>
        public EfficiencyConfigData Duplicate(string newName)
        {
            EfficiencyConfigData copy = this.Copy();
            copy.guid = System.Guid.NewGuid().ToString();
            copy.name = newName;
            copy.lastUpdated = DateTime.Now;
            // (`AMBER202`) приехавшая матрица — прежнего Guid, новой кривой она не своя
            copy.embeddedMatrix = null;
            return copy;
        }

        /// <summary>
        /// Полная копия, идентификатор ТОТ ЖЕ — для снимка в файл спектра.
        /// Идентификатор здесь и нужен: по нему видно, из какой конфигурации
        /// прибора снимок сделан, даже когда самого прибора у читателя нет.
        /// </summary>
        public EfficiencyConfigData Copy()
        {
            EfficiencyConfigData copy = new EfficiencyConfigData
            {
                guid = this.guid,
                name = this.name,
                lastUpdated = this.lastUpdated,
                origin = this.origin,
                note = this.note,
                computeStamp = this.computeStamp,
                geometryFingerprint = this.geometryFingerprint,
                useResponseMatrix = this.useResponseMatrix,
                // (`AMBER202`) блок неизменяем — копии делят его ссылкой
                embeddedMatrix = this.embeddedMatrix,
                geometry = this.geometry == null ? null : this.geometry.Clone(),
                gdmlImport = this.gdmlImport == null ? null : this.gdmlImport.Clone(),
                alphaQuenchingSource = this.alphaQuenchingSource,     // (`a274n`) источник QF альф прибора
                alphaGroupShape = this.alphaGroupShape == null ? null : this.alphaGroupShape.Clone(),                 // (`a274f`)
                crystalSeriesActivity = this.crystalSeriesActivity == null ? null : this.crystalSeriesActivity.Clone(),
                curve = new List<ROIEfficiencyData>(),
            };

            if (this.curve != null)
            {
                foreach (ROIEfficiencyData point in this.curve)
                {
                    copy.curve.Add(point.Clone());
                }
            }

            return copy;
        }

        public override string ToString()
        {
            return this.name;
        }

        string guid = "";

        string name = "";

        DateTime lastUpdated = DateTime.Now;

        EfficiencyOrigin origin = EfficiencyOrigin.Manual;

        string computeStamp = "";

        string geometryFingerprint = "";

        bool useResponseMatrix = true;

        EmbeddedResponseMatrix embeddedMatrix;

        List<ROIEfficiencyData> curve = new List<ROIEfficiencyData>();

        GeometryModel geometry;
        readonly GdmlTransportScene.RestoreAttempt gdmlRestore = new GdmlTransportScene.RestoreAttempt();
        BecquerelMonitor.EfficiencyMaker.GdmlImportInfo gdmlImport;

        string alphaQuenchingSource = "";

        AlphaGroupShape alphaGroupShape;

        CrystalSeriesActivity crystalSeriesActivity;

        CDATA note = new CDATA("");
    }
}
