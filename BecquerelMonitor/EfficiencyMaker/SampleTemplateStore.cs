using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Xml.Serialization;

namespace BecquerelMonitor.EfficiencyMaker
{
    /// <summary>
    /// Свой шаблон образца (`AMBER230`, задача Amber 16.10.2026): то же, что
    /// свой шаблон детектора (<see cref="GeometryTemplate"/>, `AMBER24`), но для
    /// вкладки «Источник» редактора геометрий. Не привязан к <c>DeviceConfig</c>
    /// и лежит в общем файле конфигурации — доступен любому прибору.
    ///
    /// ⛔ СОСТАВ — «Вся вкладка «Источник»» (решение Amber 16.10.2026,
    /// вопросником). Шаблон переносит ровно то, что задаётся на этой вкладке:
    /// <list type="bullet">
    /// <item>тип источника — форма и вид съёмки: <c>SourceType</c>, <c>Scene</c>;</item>
    /// <item>точка и поле: <c>PointDistance</c>, <c>FieldRadius</c>;</item>
    /// <item>цилиндрический сосуд — шесть полей <c>Beaker*</c> и <c>SourceHeight</c>;</item>
    /// <item>маринелли — десять полей <c>Marinelli*</c>;</item>
    /// <item>прямоугольная кювета — шесть полей <c>Box*</c>;</item>
    /// <item>вещества стенки и пробы: <c>BeakerWall</c>, <c>Source</c> — с
    /// плотностью и составом, как они стоят в геометрии;</item>
    /// <item>измерение в защите: <c>InShield</c>;</item>
    /// <item>(`AMBER282`) форма колодца маринелли и трапеция (<c>MarinelliHole*</c>), защита в
    /// расчёте — полость и слои (<c>Shield*</c>); в файл — только когда они есть.</item>
    /// </list>
    /// Размеры ВСЕХ форм, а не только выбранной: так же их держит сама
    /// геометрия, и чужую форму редактор снимает сам (`A134`), когда собирает
    /// модель. Детектор, сторона к пробе (<c>Facing</c>, это пара «кристалл и
    /// проба», но поле стоит на вкладке детектора) и имя геометрии НЕ
    /// переносятся — один и тот же стакан ставят на разные приборы.
    /// </summary>
    public sealed class SampleTemplate
    {
        [XmlAttribute]
        public string Name = "";

        public GeometrySourceType SourceType = GeometrySourceType.Point;
        public GeometrySampleMesh SampleMesh;
        public bool ShouldSerializeSampleMesh() { return SourceType == GeometrySourceType.Mesh && SampleMesh != null; }
        public GeometrySceneKind Scene = GeometrySceneKind.None;
        public bool InShield;

        public double PointDistance;
        public double FieldRadius;

        public double BeakerToDetectorDistance;
        public double BeakerDiameter;
        public double BeakerHeight;
        public double BeakerSideWallThickness;
        public double BeakerEndWallThickness;
        public double SourceHeight;

        /// <summary>(`f8cyl`) Дальнее дно цилиндра, мм (<see cref="GeometryModel.BeakerFarEndWallThickness"/>).</summary>
        public double BeakerFarEndWallThickness;

        /// <summary>(`f8cyl`) В файл шаблонов — только ненулевое: прежние шаблоны прежними до знака.</summary>
        public bool ShouldSerializeBeakerFarEndWallThickness()
        {
            return this.BeakerFarEndWallThickness > 0.0;
        }

        public double MarinelliBeakerDiameter;
        public double MarinelliBeakerHeight;
        public double MarinelliHoleDiameter;
        public double MarinelliHoleHeight;
        public double MarinelliSideThickness;
        public double MarinelliEndWallThickness;
        public double MarinelliHoleSideThickness;
        public double MarinelliHoleEndWallThickness;
        public double MarinelliSourceHeight;
        public double MarinelliToDetectorDistance;

        /// <summary>(`AMBER282`) Форма колодца и трапеция (просвет), мм. В файл — только у трапеции: прежние шаблоны прежними до знака.</summary>
        public GeometryHoleShape MarinelliHoleShape = GeometryHoleShape.Round;
        public double MarinelliHoleBase1;
        public double MarinelliHoleBase2;
        public double MarinelliHoleWidth;

        public bool ShouldSerializeMarinelliHoleShape() { return this.MarinelliHoleShape != GeometryHoleShape.Round; }
        public bool ShouldSerializeMarinelliHoleBase1() { return this.MarinelliHoleShape != GeometryHoleShape.Round; }
        public bool ShouldSerializeMarinelliHoleBase2() { return this.MarinelliHoleShape != GeometryHoleShape.Round; }
        public bool ShouldSerializeMarinelliHoleWidth() { return this.MarinelliHoleShape != GeometryHoleShape.Round; }

        /// <summary>
        /// (`AMBER282`) Защита в расчёте — полость и слои (вкладка «Источник», под галкой
        /// «в защите»). В файл — только при слоях: прежние шаблоны прежними до знака.
        /// </summary>
        public double ShieldInnerDiameter;
        public double ShieldInnerHeight;
        public double ShieldFloorGap;

        [XmlArray("ShieldLayers")]
        [XmlArrayItem("Layer")]
        public List<GeometryShieldLayer> ShieldLayers = new List<GeometryShieldLayer>();

        bool HasShieldLayers { get { return this.ShieldLayers != null && this.ShieldLayers.Count > 0; } }

        public bool ShouldSerializeShieldInnerDiameter() { return this.HasShieldLayers; }
        public bool ShouldSerializeShieldInnerHeight() { return this.HasShieldLayers; }
        public bool ShouldSerializeShieldFloorGap() { return this.HasShieldLayers; }
        public bool ShouldSerializeShieldLayers() { return this.HasShieldLayers; }

        public double BoxSourceX;
        public double BoxSourceY;
        public double BoxSourceHeight;
        public double BoxToDetectorDistance;
        public double BoxSideWallThickness;
        public double BoxEndWallThickness;

        public GeometryMaterial BeakerWall = new GeometryMaterial();
        public GeometryMaterial Source = new GeometryMaterial();

        public override string ToString()
        {
            return this.Name;
        }

        /// <summary>Снять часть образца с геометрии — новым шаблоном.</summary>
        public static SampleTemplate FromModel(string name, GeometryModel g)
        {
            SampleTemplate t = new SampleTemplate { Name = name ?? "" };
            t.CaptureFrom(g);
            return t;
        }

        /// <summary>
        /// Переписать шаблон полями образца геометрии. Вещества — КОПИЯМИ, по
        /// тому же доводу, что у шаблона детектора: шаблон живёт дольше окна.
        /// </summary>
        public void CaptureFrom(GeometryModel g)
        {
            this.SourceType = g.SourceType;
            this.SampleMesh = g.SourceType == GeometrySourceType.Mesh ? g.SampleMesh?.Clone() : null;
            this.Scene = g.Scene;
            this.InShield = g.InShield;

            this.PointDistance = g.PointDistance;
            this.FieldRadius = g.FieldRadius;

            this.BeakerToDetectorDistance = g.BeakerToDetectorDistance;
            this.BeakerDiameter = g.BeakerDiameter;
            this.BeakerHeight = g.BeakerHeight;
            this.BeakerSideWallThickness = g.BeakerSideWallThickness;
            this.BeakerEndWallThickness = g.BeakerEndWallThickness;
            this.BeakerFarEndWallThickness = g.BeakerFarEndWallThickness;
            this.SourceHeight = g.SourceHeight;

            this.MarinelliBeakerDiameter = g.MarinelliBeakerDiameter;
            this.MarinelliBeakerHeight = g.MarinelliBeakerHeight;
            this.MarinelliHoleDiameter = g.MarinelliHoleDiameter;
            this.MarinelliHoleHeight = g.MarinelliHoleHeight;
            this.MarinelliSideThickness = g.MarinelliSideThickness;
            this.MarinelliEndWallThickness = g.MarinelliEndWallThickness;
            this.MarinelliHoleSideThickness = g.MarinelliHoleSideThickness;
            this.MarinelliHoleEndWallThickness = g.MarinelliHoleEndWallThickness;
            this.MarinelliSourceHeight = g.MarinelliSourceHeight;
            this.MarinelliToDetectorDistance = g.MarinelliToDetectorDistance;
            this.MarinelliHoleShape = g.MarinelliHoleShape;
            this.MarinelliHoleBase1 = g.MarinelliHoleBase1;
            this.MarinelliHoleBase2 = g.MarinelliHoleBase2;
            this.MarinelliHoleWidth = g.MarinelliHoleWidth;

            this.ShieldInnerDiameter = g.ShieldInnerDiameter;
            this.ShieldInnerHeight = g.ShieldInnerHeight;
            this.ShieldFloorGap = g.ShieldFloorGap;
            this.ShieldLayers = CopyLayers(g.ShieldLayers);

            this.BoxSourceX = g.BoxSourceX;
            this.BoxSourceY = g.BoxSourceY;
            this.BoxSourceHeight = g.BoxSourceHeight;
            this.BoxToDetectorDistance = g.BoxToDetectorDistance;
            this.BoxSideWallThickness = g.BoxSideWallThickness;
            this.BoxEndWallThickness = g.BoxEndWallThickness;

            this.BeakerWall = Copy(g.BeakerWall);
            this.Source = Copy(g.Source);
        }

        /// <summary>
        /// Наложить шаблон на геометрию: только образец, детектор и всё
        /// остальное остаются как были. Обратный ход <see cref="CaptureFrom"/>
        /// по тому же списку полей — на нём держится и <see cref="CopyFrom"/>.
        /// </summary>
        public void Apply(GeometryModel g)
        {
            g.SourceType = this.SourceType;
            g.SampleMesh = this.SampleMesh?.Clone();
            g.Scene = this.Scene;
            g.InShield = this.InShield;

            g.PointDistance = this.PointDistance;
            g.FieldRadius = this.FieldRadius;

            g.BeakerToDetectorDistance = this.BeakerToDetectorDistance;
            g.BeakerDiameter = this.BeakerDiameter;
            g.BeakerHeight = this.BeakerHeight;
            g.BeakerSideWallThickness = this.BeakerSideWallThickness;
            g.BeakerEndWallThickness = this.BeakerEndWallThickness;
            g.BeakerFarEndWallThickness = this.BeakerFarEndWallThickness;
            g.SourceHeight = this.SourceHeight;

            g.MarinelliBeakerDiameter = this.MarinelliBeakerDiameter;
            g.MarinelliBeakerHeight = this.MarinelliBeakerHeight;
            g.MarinelliHoleDiameter = this.MarinelliHoleDiameter;
            g.MarinelliHoleHeight = this.MarinelliHoleHeight;
            g.MarinelliSideThickness = this.MarinelliSideThickness;
            g.MarinelliEndWallThickness = this.MarinelliEndWallThickness;
            g.MarinelliHoleSideThickness = this.MarinelliHoleSideThickness;
            g.MarinelliHoleEndWallThickness = this.MarinelliHoleEndWallThickness;
            g.MarinelliSourceHeight = this.MarinelliSourceHeight;
            g.MarinelliToDetectorDistance = this.MarinelliToDetectorDistance;
            g.MarinelliHoleShape = this.MarinelliHoleShape;
            g.MarinelliHoleBase1 = this.MarinelliHoleBase1;
            g.MarinelliHoleBase2 = this.MarinelliHoleBase2;
            g.MarinelliHoleWidth = this.MarinelliHoleWidth;

            g.ShieldInnerDiameter = this.ShieldInnerDiameter;
            g.ShieldInnerHeight = this.ShieldInnerHeight;
            g.ShieldFloorGap = this.ShieldFloorGap;
            g.ShieldLayers = CopyLayers(this.ShieldLayers);

            g.BoxSourceX = this.BoxSourceX;
            g.BoxSourceY = this.BoxSourceY;
            g.BoxSourceHeight = this.BoxSourceHeight;
            g.BoxToDetectorDistance = this.BoxToDetectorDistance;
            g.BoxSideWallThickness = this.BoxSideWallThickness;
            g.BoxEndWallThickness = this.BoxEndWallThickness;

            g.BeakerWall = Copy(this.BeakerWall);
            g.Source = Copy(this.Source);
        }

        public SampleTemplate Clone()
        {
            SampleTemplate copy = (SampleTemplate)this.MemberwiseClone();
            copy.SampleMesh = this.SampleMesh?.Clone();
            copy.BeakerWall = Copy(this.BeakerWall);
            copy.Source = Copy(this.Source);
            copy.ShieldLayers = CopyLayers(this.ShieldLayers);
            return copy;
        }

        /// <summary>
        /// Перенять поля другого шаблона (имя тоже) — откат после неудачной
        /// записи. Через геометрию-посредника: третьего списка полей, который
        /// разошёлся бы с первыми двумя при следующей правке, здесь нет.
        /// </summary>
        public void CopyFrom(SampleTemplate other)
        {
            GeometryModel carrier = new GeometryModel();
            other.Apply(carrier);
            this.CaptureFrom(carrier);
            this.Name = other.Name;
        }

        /// <summary>
        /// Часть образца одной строкой, инвариантной культурой — для сравнения
        /// в пробах. Имя в строку НЕ входит. Собирается из геометрии-посредника
        /// по <see cref="Apply"/>, так что поле, забытое здесь, не может быть
        /// перенесено там.
        /// </summary>
        public string Fingerprint()
        {
            GeometryModel g = new GeometryModel();
            this.Apply(g);
            return SampleFingerprint(g);
        }

        /// <summary>Та же строка — прямо по геометрии (для сравнения «до/после» в пробах).</summary>
        public static string SampleFingerprint(GeometryModel g)
        {
            StringBuilder sb = new StringBuilder();
            CultureInfo ic = CultureInfo.InvariantCulture;
            sb.Append("type=").Append(g.SourceType);
            if (g.SourceType == GeometrySourceType.Mesh) sb.Append(";mesh=").Append(g.SampleMesh?.Packed);
            sb.Append(";scene=").Append(g.Scene);
            sb.Append(";shield=").Append(g.InShield ? "1" : "0");
            double[] values =
            {
                g.PointDistance, g.FieldRadius,
                g.BeakerToDetectorDistance, g.BeakerDiameter, g.BeakerHeight,
                g.BeakerSideWallThickness, g.BeakerEndWallThickness, g.SourceHeight,
                g.MarinelliBeakerDiameter, g.MarinelliBeakerHeight, g.MarinelliHoleDiameter,
                g.MarinelliHoleHeight, g.MarinelliSideThickness, g.MarinelliEndWallThickness,
                g.MarinelliHoleSideThickness, g.MarinelliHoleEndWallThickness,
                g.MarinelliSourceHeight, g.MarinelliToDetectorDistance,
                g.BoxSourceX, g.BoxSourceY, g.BoxSourceHeight, g.BoxToDetectorDistance,
                g.BoxSideWallThickness, g.BoxEndWallThickness,
            };
            foreach (double v in values)
            {
                sb.Append(';').Append(v.ToString("R", ic));
            }

            // (`f8cyl`) Дальнее дно — только ненулевое: строка прежних шаблонов та же.
            if (g.BeakerFarEndWallThickness > 0.0)
            {
                sb.Append(";far=").Append(g.BeakerFarEndWallThickness.ToString("R", ic));
            }

            // (`AMBER282`) Трапеция и слои защиты — только когда они есть: строка прежних шаблонов та же.
            if (g.MarinelliHoleShape != GeometryHoleShape.Round)
            {
                sb.Append(";hole=").Append(g.MarinelliHoleShape)
                  .Append('/').Append(g.MarinelliHoleBase1.ToString("R", ic))
                  .Append('/').Append(g.MarinelliHoleBase2.ToString("R", ic))
                  .Append('/').Append(g.MarinelliHoleWidth.ToString("R", ic));
            }

            if (g.ShieldLayers != null && g.ShieldLayers.Count > 0)
            {
                sb.Append(";shieldcavity=").Append(g.ShieldInnerDiameter.ToString("R", ic))
                  .Append('/').Append(g.ShieldInnerHeight.ToString("R", ic))
                  .Append('/').Append(g.ShieldFloorGap.ToString("R", ic));
                for (int i = 0; i < g.ShieldLayers.Count; i++)
                {
                    GeometryShieldLayer layer = g.ShieldLayerOrEmpty(i);
                    sb.Append(";layer").Append(i.ToString(ic)).Append('=')
                      .Append(layer.SideThickness.ToString("R", ic)).Append('/')
                      .Append(layer.FloorThickness.ToString("R", ic)).Append('/')
                      .Append(layer.LidThickness.ToString("R", ic));
                    Describe(sb, "layer" + i.ToString(ic) + "material", layer.Material);
                }
            }

            Describe(sb, "wall", g.BeakerWall);
            Describe(sb, "source", g.Source);
            return sb.ToString();
        }

        static void Describe(StringBuilder sb, string key, GeometryMaterial m)
        {
            CultureInfo ic = CultureInfo.InvariantCulture;
            sb.Append(';').Append(key).Append('=');
            if (m == null)
            {
                sb.Append("<null>");
                return;
            }

            sb.Append(m.Name ?? "").Append('@').Append(m.Density.ToString("R", ic));
            List<int> order = new List<int>(m.Fractions.Keys);
            order.Sort();
            foreach (int z in order)
            {
                sb.Append('/').Append(z.ToString(ic)).Append(':')
                  .Append(m.Fractions[z].ToString("R", ic));
            }
        }

        static GeometryMaterial Copy(GeometryMaterial m)
        {
            return m != null ? m.Clone() : new GeometryMaterial();
        }

        /// <summary>(`AMBER282`) Слои защиты — своими копиями, с веществами.</summary>
        static List<GeometryShieldLayer> CopyLayers(List<GeometryShieldLayer> layers)
        {
            List<GeometryShieldLayer> copy = new List<GeometryShieldLayer>();
            if (layers != null)
            {
                foreach (GeometryShieldLayer layer in layers)
                {
                    copy.Add(layer != null ? layer.Clone() : new GeometryShieldLayer());
                }
            }

            return copy;
        }
    }

    /// <summary>Файл своих шаблонов образцов целиком.</summary>
    [XmlRoot("SampleTemplates")]
    public sealed class SampleTemplateConfig
    {
        [XmlArray("Templates")]
        [XmlArrayItem("Template")]
        public SampleTemplate[] Templates;
    }

    /// <summary>
    /// Хранилище своих шаблонов образцов: `config\SampleTemplates.xml`, СВОИМ
    /// файлом рядом с `GeometryTemplates.xml` (решение Amber 16.10.2026) и по
    /// образцу <see cref="GeometryTemplateStore"/> во всём: путь через
    /// <see cref="Package"/>, <see cref="LoadError"/> при битом файле,
    /// <see cref="Reload"/>, <see cref="PathOverride"/> для проб, запись через
    /// временный файл, правка и удаление ПО ИМЕНИ.
    ///
    /// Вшитых образцов нет (решение Amber 16.10.2026 «Только свои»): список —
    /// подсказка и свои, и пустой файл — законное состояние. Отказ по имени
    /// поэтому один — занято своим (без учёта регистра).
    /// </summary>
    public static class SampleTemplateStore
    {
        static List<SampleTemplate> items;

        /// <summary>Подмена пути для ПРОБ — см. <see cref="GeometryTemplateStore.PathOverride"/>.</summary>
        public static string PathOverride;

        /// <summary>
        /// Чем кончилась загрузка файла: пусто — в порядке (и когда файла нет
        /// вовсе), непусто — своих шаблонов сейчас НЕТ, и запись отказывается.
        /// </summary>
        public static string LoadError
        {
            get
            {
                lock (Gate)
                    return loadError;
            }
        }

        static string loadError;

        public static string FilePath
        {
            get
            {
                return string.IsNullOrEmpty(PathOverride)
                    ? Package.GetInstance().SampleTemplates
                    : PathOverride;
            }
        }

        public static List<SampleTemplate> Items
        {
            get
            {
                lock (Gate)
                {
                    if (items == null)
                        LoadLocked();

                    return items;
                }
            }
        }

        /// <summary>Перечитать с диска после внешней правки файла.</summary>
        public static void Reload()
        {
            lock (Gate)
            {
                items = null;
                loadError = null;
            }
        }

        static readonly object Gate = new object();

        static void LoadLocked()
        {
            SampleTemplateConfig config = null;
            try
            {
                string path = FilePath;
                if (File.Exists(path))
                {
                    XmlSerializer serializer = new XmlSerializer(typeof(SampleTemplateConfig));
                    using (FileStream stream = new FileStream(path, FileMode.Open, FileAccess.Read))
                    {
                        config = (SampleTemplateConfig)serializer.Deserialize(stream);
                    }
                }
            }
            catch (Exception e)
            {
                // Пустой список с НАЗВАННОЙ причиной: молча показать список без
                // шаблонов человека значит сказать ему, что они пропали.
                loadError = e.Message;
                config = null;
            }

            List<SampleTemplate> list = new List<SampleTemplate>();
            if (config != null && config.Templates != null)
            {
                foreach (SampleTemplate t in config.Templates)
                {
                    if (t != null && !string.IsNullOrEmpty(t.Name))
                    {
                        list.Add(t);
                    }
                }
            }

            items = list;
        }

        /// <summary>Свой шаблон по имени (без учёта регистра); null — нет такого.</summary>
        public static SampleTemplate Find(string name)
        {
            foreach (SampleTemplate t in Items)
            {
                if (string.Equals(t.Name, name, StringComparison.OrdinalIgnoreCase))
                {
                    return t;
                }
            }

            return null;
        }

        /// <summary>
        /// Годится ли имя новому шаблону. Разряды отказа — те же, что у
        /// шаблонов детектора; <see cref="GeometryTemplateStore.NameProblem.Builtin"/>
        /// здесь не бывает: вшитых образцов нет.
        /// </summary>
        public static GeometryTemplateStore.NameProblem NameConflict(string name, SampleTemplate except)
        {
            if (name == null || name.Trim().Length == 0)
            {
                return GeometryTemplateStore.NameProblem.Empty;
            }

            SampleTemplate other = Find(name);
            if (other != null && !ReferenceEquals(other, except))
            {
                return GeometryTemplateStore.NameProblem.Taken;
            }

            return GeometryTemplateStore.NameProblem.None;
        }

        /// <summary>Свободное имя по образцу: само имя или «имя 2», «имя 3», …</summary>
        public static string FreeName(string sample)
        {
            string stem = (sample ?? "").Trim();
            if (stem.Length == 0)
            {
                stem = "sample";
            }

            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (SampleTemplate template in Items)
                names.Add(template.Name);

            string candidate = stem;
            for (int i = 2; names.Contains(candidate); i++)
                candidate = stem + " " + i.ToString(CultureInfo.InvariantCulture);

            return candidate;
        }

        /// <summary>Новый свой шаблон из части образца геометрии — и сразу в файл.</summary>
        public static SampleTemplate Add(string name, GeometryModel g)
        {
            lock (Gate)
            {
                string trimmed = (name ?? "").Trim();
                GeometryTemplateStore.NameProblem problem = NameConflict(trimmed, null);
                if (problem == GeometryTemplateStore.NameProblem.Empty)
                    throw new ArgumentException(Properties.Resources.GeometryEditorTemplateNameEmpty, nameof(name));
                if (problem == GeometryTemplateStore.NameProblem.Taken)
                    throw new ArgumentException(string.Format(CultureInfo.CurrentCulture,
                        Properties.Resources.GeometryEditorTemplateNameTaken, trimmed), nameof(name));

                SampleTemplate t = SampleTemplate.FromModel(trimmed, g);
                List<SampleTemplate> next = new List<SampleTemplate>(Items) { t };
                Write(next);
                return t;
            }
        }

        /// <summary>
        /// Переписать свой шаблон частью образца геометрии — и в файл, ПО ИМЕНИ
        /// (довод — у <see cref="GeometryTemplateStore.Replace"/>). Отказ записи
        /// возвращает шаблон в памяти к прежним полям.
        /// </summary>
        public static void Replace(SampleTemplate t, GeometryModel g)
        {
            lock (Gate)
            {
                SampleTemplate before = t.Clone();
                t.CaptureFrom(g);
                try
                {
                    List<SampleTemplate> next = new List<SampleTemplate>(Items);
                    int i = IndexOf(next, t.Name);
                    if (i >= 0)
                    {
                        next[i] = t;
                    }
                    else
                    {
                        next.Add(t);
                    }

                    Write(next);
                }
                catch (Exception)
                {
                    t.CopyFrom(before);
                    throw;
                }
            }
        }

        /// <summary>Убрать свой шаблон — и из файла тоже, по имени.</summary>
        public static void Remove(SampleTemplate t)
        {
            lock (Gate)
            {
                List<SampleTemplate> next = new List<SampleTemplate>(Items);
                int i = IndexOf(next, t.Name);
                if (i >= 0)
                {
                    next.RemoveAt(i);
                }

                Write(next);
            }
        }

        static int IndexOf(List<SampleTemplate> list, string name)
        {
            for (int i = 0; i < list.Count; i++)
            {
                if (string.Equals(list[i].Name, name, StringComparison.OrdinalIgnoreCase))
                {
                    return i;
                }
            }

            return -1;
        }

        /// <summary>
        /// Записать список целиком (зовёт ТОЛЬКО редактор). Через временный
        /// файл и замену; отказ — исключение наружу, список в памяти при этом
        /// не меняется.
        /// </summary>
        static void Write(List<SampleTemplate> next)
        {
            if (!string.IsNullOrEmpty(loadError))
                throw new InvalidOperationException(loadError);

            SampleTemplateConfig config = new SampleTemplateConfig
            {
                Templates = next.ToArray(),
            };

            string path = FilePath;
            string dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
            {
                Directory.CreateDirectory(dir);
            }

            XmlSerializer serializer = new XmlSerializer(typeof(SampleTemplateConfig));
            Utils.AtomicFileWriter.Write(path, stream => serializer.Serialize(stream, config));

            items = next;
        }
    }
}
