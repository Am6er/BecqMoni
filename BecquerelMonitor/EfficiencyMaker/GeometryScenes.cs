using System;
using System.Collections.Generic;
using System.Globalization;

namespace BecquerelMonitor.EfficiencyMaker
{
    /// <summary>
    /// Размеры двух геометрий съёмки в поле — «детектор на земле» и «детектор в
    /// лунке» (E27, 16.08.2026). Они стоят в списке источников рядом с точкой,
    /// цилиндром и маринелли (<see cref="GeometrySceneKind"/>), и отличаются от
    /// соседей не формой, а тем, ОТКУДА берутся их размеры.
    ///
    /// Зачем это отдельным правилом. У банки размеры меряют линейкой, а здесь
    /// вопрос другой: докуда считать грунт, чтобы сцена держала сигнал. Ответ —
    /// в свободных пробегах, а не в сантиметрах, и человек его на глаз не
    /// назовёт.
    ///
    /// Что здесь НЕ считается: сама эффективность. Правило расставляет размеры
    /// формулами за одно движение — «просто формулы для быстрого изменения
    /// размеров», постановка Amber, — а считает по ним обычный расчёт прежним
    /// кодом.
    ///
    /// ⛔ Полупространства в формате нет. Прибор на земле — это полубесконечная
    /// среда, и её приходится подменять цилиндром «побольше»; насколько побольше
    /// — и есть предмет формул ниже. Лунку подменять не нужно: это в точности
    /// маринелли (колодец = лунка, проба вокруг и снизу, стенок сосуда нет).
    ///
    /// Откуда коэффициенты. Посчитаны нерассеянным потоком от равномерно
    /// активного грунта — `tools/effmaker/ground_halfspace.py` (полупространство,
    /// радиальный интеграл берётся аналитически через E₁) и
    /// `tools/effmaker/borehole.py` (лунка, счёт по направлениям из точки
    /// кристалла). Оба сверены: полупространство — лобовым двумерным
    /// интегрированием (сходится до 0.01 %) и полем зрения врезной съёмки на
    /// высоте 1 м (90 % с радиуса 8 м — как в литературе по in-situ), лунка —
    /// с прежними числами журнала (0.3 м радиуса и −3 % за широкую лунку
    /// воспроизвелись).
    ///
    /// ⚠ Считался только НЕРАССЕЯННЫЙ поток. Для площади фотопика это и есть
    /// ответ (рассеявшийся квант в пик не попадает), для континуума сцену надо
    /// брать шире.
    ///
    /// Третья сцена — ИЗОТРОПНОЕ ПОЛЕ (`AMBER13` (б), 12.09.2026) — устроена
    /// иначе: пробы у неё нет, единственный размер (радиус сферы розыгрыша)
    /// ответа не меняет, и правило здесь лишь ставит умолчание и стережёт
    /// нижнюю границу. См. <see cref="Iso"/>.
    /// </summary>
    public static class GeometryScenes
    {
        /// <summary>
        /// ПОЛЕВАЯ сцена — прибор на земле или в лунке (`E29`, решение Amber
        /// 13.09.2026 «ВКЛ автоматически для полевых сцен (Ground/Borehole)»).
        /// Это сцены, у которых проба — грунт в тысячи литров, и равномерный
        /// розыгрыш точки вылета уходит в дальний грунт, который ничего не
        /// даёт (П18 §3.3: 26…56 % разброса на узел при штатных 200 000
        /// историй); путь кривой (<see cref="EfficiencyCalculation.Run"/>)
        /// включает у них важностный розыгрыш сам. Изотропное поле
        /// (<see cref="GeometrySceneKind.Iso"/>) сюда не входит нарочно: пробы
        /// у него нет, и розыгрышу точки вылета там нечего двигать.
        /// </summary>
        public static bool IsField(GeometryModel g)
        {
            return g != null
                   && (g.Scene == GeometrySceneKind.Ground || g.Scene == GeometrySceneKind.Borehole);
        }

        /// <summary>
        /// Разложить размеры сцены по её виду. Возвращает имя вещества, которое
        /// пришлось подставить пробе, или пустую строку; для обычных сцен не
        /// делает ничего.
        ///
        /// <paramref name="topEnergyKev"/> — ВЕРХНЯЯ энергия расчёта, см.
        /// <see cref="MeanFreePathMm"/>.
        /// </summary>
        public static string Apply(GeometryModel g, double topEnergyKev)
        {
            switch (g.Scene)
            {
                case GeometrySceneKind.Ground:
                    return Ground(g, topEnergyKev);

                case GeometrySceneKind.Borehole:
                    return Borehole(g, topEnergyKev);

                case GeometrySceneKind.Iso:
                    return Iso(g);

                default:
                    return "";
            }
        }

        // ------------------------------------------------------------------
        // Изотропное поле (`AMBER13` (б))
        // ------------------------------------------------------------------

        /// <summary>
        /// Умолчание радиуса сферы розыгрыша поля: 500 мм. Число взято из
        /// постановки (`E35`: «посчитать на 50 и на 100 см»); физического
        /// смысла у него нет — ответ от радиуса не зависит, лишь бы сфера
        /// накрывала детектор с обвязкой (<see cref="MinFieldRadiusMm"/>).
        /// </summary>
        public const double DefaultFieldRadiusMm = 500.0;

        /// <summary>
        /// Во сколько раз радиус поля обязан превосходить габарит детектора.
        /// Двойка — запас: конус наведения (`EfficiencySimulator.OneHistory`)
        /// строится на объемлющую сферу ДЕТЕКТОРА, а сцена с оправой бывает
        /// чуть шире неё; при двукратном запасе точка розыгрыша заведомо вне
        /// обеих.
        /// </summary>
        public const double FieldRadiusMargin = 2.0;

        /// <summary>
        /// ⛔ (`AMBER97`, П147 24.09.2026) НАИБОЛЬШИЙ радиус сферы поля, мм:
        /// 100 м. До физики 24 верхняя граница была, но НЕВИДИМАЯ: предел пути
        /// симулятора (`40·sphereR + 200` см) засчитывал подлёт от сферы к
        /// прибору, и у RC-103 поле радиусом больше 257.7 см давало ноль во всех
        /// узлах без единого слова (замер П147: A_пик 0.0721 см² на 50 см и
        /// 0.0000 на 300 см). Предел пути теперь от габарита сцены
        /// (`EfficiencySimulator.PathLimit`), и ответ от радиуса не зависит;
        /// граница здесь — то, докуда это ПРОВЕРЕНО (`IsoFieldProbe`: RC-103
        /// до 10 000 см в пределах 3σ), а не свойство физики. Больше — отказ
        /// словами (`GeometryEditorErrorFieldRadiusLarge`), а не ноль.
        /// </summary>
        public const double MaxFieldRadiusMm = 100000.0;

        /// <summary>
        /// Толщины обвязки В СИСТЕМЕ СЦЕНЫ (`AMBER64`): <paramref name="toSample"/>
        /// — слой между пробой и кристаллом, <paramref name="lateral"/> — слой
        /// на боковых гранях.
        ///
        /// ⛔ ЧИТАТЬ `Front*`/`Side*` «КАК НАЗВАНО» НЕЛЬЗЯ. При боковой
        /// постановке (<see cref="GeometryDetectorFacing.Side"/>) к пробе
        /// обращена БОКОВАЯ грань, и `EfficiencySimulator.Build` (~~`E21`~~),
        /// `DoseRateGeometry` и `GeometrySketch` меняют толщины местами ещё до
        /// того, как строить сцену. Размеры бруска сюда приходят уже
        /// развёрнутыми (<see cref="GeometryModel.CrystalBoxInScene"/>), а
        /// обвязка приходила неразвёрнутой, и три функции ниже считали
        /// полумеру: у RC-103 (куб 10 мм, зазор 3.5 мм у торца и 0 с бока)
        /// поперечник выходил 19.799 мм против 29.698 в самой сцене, вынос
        /// середины кристалла 10.5 против 7.0, наименьший радиус поля 25.773
        /// против 32.419; колодец `Borehole` — Ø 39.799 вместо 49.698, просвет
        /// до угла корпуса 5.05 мм вместо обещанных 10, и точки пробы ложились
        /// бы ВНУТРЬ корпуса без единого отказа (замер П131 22.09.2026,
        /// `SceneFacingProbe`).
        ///
        /// Перестановка ровно та же, что в `Build`, и живёт ЗДЕСЬ в
        /// единственном месте: три функции ниже читают обвязку только отсюда.
        /// </summary>
        public static void WrappingInScene(GeometryModel g, out double toSample, out double lateral)
        {
            double front = Math.Max(0.0, g.FrontReflectorThickness)
                           + Math.Max(0.0, g.FrontGapThickness)
                           + Math.Max(0.0, g.FrontCladdingThickness);
            double side = Math.Max(0.0, g.SideReflectorThickness)
                          + Math.Max(0.0, g.SideGapThickness)
                          + Math.Max(0.0, g.SideCladdingThickness);
            // (`AMBER323`) Магнитный экран — боковая рубашка под корпусом: раздувает поперечник.
            if (g.HasMagneticShield)
            {
                side += g.MagneticShieldThickness;
            }

            if (g.Facing == GeometryDetectorFacing.Side)
            {
                toSample = side;
                lateral = front;
            }
            else
            {
                toSample = front;
                lateral = side;
            }
        }

        /// <summary>
        /// Наименьший радиус сферы поля, мм: габарит детектора с обвязкой и
        /// оправой (половина диагонали описанного цилиндра) с запасом
        /// <see cref="FieldRadiusMargin"/>. Считается из тех же полей, что
        /// <see cref="DetectorOuterDiameterMm"/> и
        /// <see cref="CrystalHeightAboveSampleMm"/>.
        /// </summary>
        public static double MinFieldRadiusMm(GeometryModel g)
        {
            double halfWidth = 0.5 * DetectorOuterDiameterMm(g);
            // (`AMBER64`) Обвязка — РАЗВЁРНУТАЯ: к пробе обращён слой той
            // стороны, которой прибор к ней повёрнут.
            double front, lateral;
            WrappingInScene(g, out front, out lateral);
            double depth;
            if (g.Shape == CrystalShape.Box)
            {
                double halfX, halfY;
                g.CrystalBoxInScene(out halfX, out halfY, out depth);
            }
            else
            {
                depth = g.CrystalHeight;
            }

            // Длина вдоль оси: передняя обвязка, кристалл и оправа за ним.
            // Оправа считается ПОЗАДИ (умолчание симулятора, MountingInFront
            // выключен) — впереди она входила бы в `front`, и половина
            // диагонали была бы та же.
            double length = front + Math.Max(0.0, depth) + Math.Max(0.0, g.MountingThickness);
            return FieldRadiusMargin * Math.Sqrt(halfWidth * halfWidth + 0.25 * length * length);
        }

        /// <summary>
        /// Изотропное внешнее поле: прибор в центре ламбертовой сферы радиуса
        /// <see cref="GeometryModel.FieldRadius"/>. Пробы и сосуда нет, форма
        /// источника — точка (см. <see cref="GeometrySceneKind.Iso"/>).
        ///
        /// В отличие от грунта и лунки, размер здесь не считается из пробега:
        /// радиус — свободный параметр, от которого ответ не зависит. Поэтому
        /// набранный человеком радиус СОХРАНЯЕТСЯ, если он годен; ставится
        /// умолчание только на месте нуля или радиуса меньше габарита.
        /// `pdistance` файла ставится равным радиусу — так программа ЛСРМ,
        /// не знающая ключа, увидит точечный источник на том же расстоянии,
        /// а в клеймо не попадает случайное число от прежней сцены.
        ///
        /// Возвращает пустую строку всегда: вещества пробы у поля нет, и
        /// подменять нечего.
        /// </summary>
        public static string Iso(GeometryModel g)
        {
            g.Scene = GeometrySceneKind.Iso;
            g.SourceType = GeometrySourceType.Point;
            double floor = MinFieldRadiusMm(g);
            if (!(g.FieldRadius >= floor))
            {
                g.FieldRadius = Math.Max(DefaultFieldRadiusMm, floor);
            }

            g.PointDistance = g.FieldRadius;
            return "";
        }

        // ------------------------------------------------------------------
        // Коэффициенты сцен, в свободных пробегах пробы
        // ------------------------------------------------------------------

        /// <summary>Глубина цилиндра на грунте: 3.5 пробега.</summary>
        public const double GroundDepthMfp = 3.5;

        /// <summary>
        /// Радиус цилиндра на грунте: 4 пробега плюс 60 высот кристалла над
        /// грунтом. Второе слагаемое — не украшение, а главный член: у
        /// приподнятого кристалла далёкий грунт виден под скользящими углами,
        /// где путь по грунту короткий, и хвост спадает всего как h/R. Прибор,
        /// лежащий вплотную (h → 0), обходится 3.9 пробега; кристалл на 3 см
        /// требует уже полутора метров.
        /// </summary>
        public const double GroundRadiusMfp = 4.0;

        /// <summary>Сколько радиуса добавляет высота кристалла над грунтом.</summary>
        public const double GroundRadiusPerHeight = 60.0;

        /// <summary>
        /// Глубина лунки: 3 пробега. Это НЕ размер сцены, а совет, сколько
        /// копать: глубже счёт не растёт (3 пробега дают 98 % того, что даёт
        /// бесконечно глубокая лунка). У кого лунка своя — поле правится.
        /// </summary>
        public const double BoreholeDepthMfp = 3.0;

        /// <summary>Грунт вокруг лунки, от её стенки: 4 пробега.</summary>
        public const double BoreholeSideMfp = 4.0;

        /// <summary>Грунт под дном лунки: 3 пробега.</summary>
        public const double BoreholeBottomMfp = 3.0;

        /// <summary>
        /// Зазор лунки: по 10 мм на сторону шире прибора и 20 мм под носом.
        /// Ширина почти бесплатна — лунка Ø200 против Ø40 отнимает 3 %, потому
        /// что вынутый грунт стоял бы столбом над прибором и занимает малый
        /// телесный угол, — а лопата тесной ямы не роет.
        /// </summary>
        public const double BoreholeClearanceMm = 10.0;

        /// <summary>Нос прибора над дном лунки, мм.</summary>
        public const double BoreholeStandoffMm = 20.0;

        /// <summary>
        /// Плотность, ниже которой вещество пробы считается ГАЗОМ и сценой быть
        /// не может: 0.05 г/см³. Воздух в заготовке стоит нарочно (это «пробы
        /// ещё нет»), но пробег в нём стометровый, и сцена по нему выходит в
        /// сорок метров.
        /// </summary>
        public const double GasDensity = 0.05;

        /// <summary>Чем подменяется газ, когда сцену считать не по чему.</summary>
        public const string DefaultSampleMaterial = "Soil";

        // ------------------------------------------------------------------
        // Сцены
        // ------------------------------------------------------------------

        /// <summary>
        /// Прибор лежит на земле, лицом вниз. Грунт — цилиндр под ним, стенок
        /// нет, зазора нет.
        /// </summary>
        public static string Ground(GeometryModel g, double topEnergyKev)
        {
            string substituted = EnsureSample(g);
            double mfp = MeanFreePathMm(g.Source, topEnergyKev);
            double height = CrystalHeightAboveSampleMm(g);

            g.Scene = GeometrySceneKind.Ground;
            g.SourceType = GeometrySourceType.Cylinder;
            g.BeakerToDetectorDistance = 0.0;
            g.BeakerSideWallThickness = 0.0;
            g.BeakerEndWallThickness = 0.0;
            g.BeakerFarEndWallThickness = 0.0;      // (`f8cyl`) у грунта дна нет
            g.SourceHeight = GroundDepthMfp * mfp;
            g.BeakerDiameter = 2.0 * (GroundRadiusMfp * mfp + GroundRadiusPerHeight * height);
            // Высота сосуда = высоте пробы: стенок нет, и сцена счёта с
            // `AMBER205` (стенка на полную высоту сосуда) строится той же —
            // побитово прежней, без `bmscene` в клейме. Поле уезжает в `.in`.
            g.BeakerHeight = g.SourceHeight;
            return substituted;
        }

        /// <summary>
        /// Прибор опущен в лунку. Колодец маринелли — сама лунка, проба вокруг
        /// и снизу — грунт, стенок сосуда нет ни у колодца, ни снаружи.
        ///
        /// Глубина лунки прибор НЕ подгоняется под длину прибора нарочно: если
        /// он длиннее лунки, его хвост торчит наружу, и грунт его законно не
        /// окружает — так оно и в поле.
        /// </summary>
        public static string Borehole(GeometryModel g, double topEnergyKev)
        {
            string substituted = EnsureSample(g);
            double mfp = MeanFreePathMm(g.Source, topEnergyKev);
            double hole = DetectorOuterDiameterMm(g) + 2.0 * BoreholeClearanceMm;

            g.Scene = GeometrySceneKind.Borehole;
            g.SourceType = GeometrySourceType.Marinelli;
            g.MarinelliHoleDiameter = hole;
            g.MarinelliToDetectorDistance = BoreholeStandoffMm;
            g.MarinelliHoleHeight = BoreholeDepthMfp * mfp;
            g.MarinelliSourceHeight = g.MarinelliHoleHeight + BoreholeBottomMfp * mfp;
            g.MarinelliBeakerDiameter = hole + 2.0 * BoreholeSideMfp * mfp;
            // Как и у цилиндра: высота стакана = высоте пробы, стенок и донышка
            // нет — сцена счёта `AMBER205` та же, побитово; стакан ниже своей
            // пробы выглядел бы ошибкой.
            g.MarinelliBeakerHeight = g.MarinelliSourceHeight;

            // Сосуда нет: лунка — это дырка в грунте, а не стакан.
            g.MarinelliSideThickness = 0.0;
            g.MarinelliEndWallThickness = 0.0;
            g.MarinelliHoleSideThickness = 0.0;
            g.MarinelliHoleEndWallThickness = 0.0;
            return substituted;
        }

        // ------------------------------------------------------------------
        // Из чего считаются размеры
        // ------------------------------------------------------------------

        /// <summary>
        /// Свободный пробег в веществе пробы на заданной энергии, ММ.
        ///
        /// Энергия — ВЕРХНЯЯ энергия расчёта, а не 662 кэВ (решение Amber
        /// 16.08.2026). Пробег растёт с энергией вдвое от 662 к 3000 кэВ, и
        /// сцена, размеченная по 662, на 2614 держит только 93 % — то есть
        /// занижает ВЕРХ кривой относительно её низа. Это перекос формы, а не
        /// общий множитель, и вычесть его потом нечем.
        /// </summary>
        public static double MeanFreePathMm(GeometryMaterial sample, double energyKev)
        {
            double mu = sample != null ? sample.LinearAttenuation(energyKev) : 0.0;
            if (!(mu > 0.0))
            {
                return 0.0;
            }

            return GeometryModel.MmPerCm / mu;
        }

        /// <summary>
        /// Высота СЕРЕДИНЫ кристалла над поверхностью пробы, мм: зазор до пробы
        /// плюс передняя обвязка плюс половина глубины кристалла.
        ///
        /// Почему середина, а не передний торец. Скользящий луч из далёкого
        /// грунта входит в кристалл СБОКУ и взаимодействует по всей его глубине,
        /// а вклад далёкого грунта пропорционален высоте точки взаимодействия.
        /// Это допущение (взвешивание по глубине принято равномерным), и оно не
        /// мелочь: у кристалла 63 мм середина стоит на 3.7 см, а это вдвое
        /// больший радиус сцены, чем у переднего торца.
        ///
        /// Оправа сюда НЕ входит: по умолчанию она стоит за кристаллом
        /// (<c>EfficiencySimulator.MountingInFront</c> выключен), и между пробой
        /// и кристаллом её нет.
        /// </summary>
        public static double CrystalHeightAboveSampleMm(GeometryModel g)
        {
            // (`AMBER1`) Зазор между отражателем и корпусом ВХОДИТ В ВЫНОС:
            // расстояния сцены отсчитываются от переднего торца корпуса, и
            // зазор углубляет кристалл ровно на свою толщину.
            // (`AMBER64`) И берётся он у ТОЙ стороны, которой прибор повёрнут
            // к пробе, — см. <see cref="WrappingInScene"/>.
            double front, lateral;
            WrappingInScene(g, out front, out lateral);

            double depth;
            if (g.Shape == CrystalShape.Box)
            {
                double halfX, halfY;
                g.CrystalBoxInScene(out halfX, out halfY, out depth);
            }
            else
            {
                depth = g.CrystalHeight;
            }

            return front + 0.5 * Math.Max(0.0, depth);
        }

        /// <summary>
        /// Внешний поперечник прибора, мм — то, что должно пролезть в лунку:
        /// кристалл плюс боковой отражатель и корпус. У бруска берётся
        /// ДИАГОНАЛЬ обвязанного сечения: в круглую лунку он входит именно ею.
        /// </summary>
        public static double DetectorOuterDiameterMm(GeometryModel g)
        {
            // (`AMBER64`) Боковой слой — тот, что при этой постановке
            // действительно лежит на боках, а не тот, что так назван в файле.
            double toSample, side;
            WrappingInScene(g, out toSample, out side);

            if (g.Shape == CrystalShape.Box)
            {
                double halfX, halfY, depth;
                g.CrystalBoxInScene(out halfX, out halfY, out depth);
                double x = halfX + side, y = halfY + side;
                return 2.0 * Math.Sqrt(x * x + y * y);
            }

            return g.CrystalDiameter + 2.0 * side;
        }

        // ------------------------------------------------------------------
        // Связки размеров (E33)
        // ------------------------------------------------------------------

        /// <summary>Несогласованный размер: за какое поле держаться и что не так.</summary>
        public sealed class Issue
        {
            /// <summary>Ключ поля редактора — по нему поле подсвечивается.</summary>
            public string Field;

            /// <summary>Имя строки ресурсов с текстом.</summary>
            public string Resource;

            /// <summary>Числа для подстановки в текст: что стоит и чему мешает.</summary>
            public double Value;

            /// <summary>Предел, в который размер обязан уложиться.</summary>
            public double Limit;
        }

        /// <summary>
        /// Размеры, которые поодиночке годны, а вместе невозможны (E33, задача
        /// Amber 17.08.2026).
        ///
        /// Зачем отдельной функцией, а не в <c>GeometryEditorPanel.Validate</c>.
        /// Проверка перед сохранением ловила только вырожденное — нулевой
        /// кристалл, нулевую плотность, колодец шире стакана, — и невозможная
        /// сцена принималась молча: расчёт доводился до конца и выдавал
        /// правдоподобную ЧУЖУЮ кривую. Правило же тут не про форму ввода, а про
        /// геометрию, поэтому живёт рядом с ней и проверяется пробой
        /// (<c>GeometryLimitsProbe</c>), а не глазами по экрану.
        ///
        /// ⚠ Смысл размеров взят у того, кто по ним СЧИТАЕТ (<see cref="SampleVolumeCm3"/>
        /// и <c>EfficiencySimulator</c>), а не у их названий: у цилиндра и короба
        /// размер ВНЕШНИЙ, и проба занимает просвет за вычетом стенок, а у
        /// маринелли проба — кольцо между колодцем и стенкой стакана.
        ///
        /// Чего здесь нет нарочно: «прибор длиннее лунки». Хвост прибора,
        /// торчащий наружу, — не ошибка, а обычная полевая съёмка, и
        /// <see cref="Borehole"/> глубину под прибор нарочно не подгоняет.
        /// </summary>
        public static List<Issue> Inconsistencies(GeometryModel g)
        {
            List<Issue> issues = new List<Issue>();
            if (g == null)
            {
                return issues;
            }

            // (`AMBER98`, П150 24.09.2026) Длина не бывает отрицательной. Чертёж
            // такие числа зажимал в ноль, а расчёт брал как есть: у RC-103
            // расстояние −5 мм ставило точку в торцевой отражатель, и
            // эффективность на 60 кэВ выходила ×3.2 при «на торце» на чертеже.
            // Проверяются только поля, которые сцена ЧИТАЕТ: у точки минус в
            // полях маринелли ни на что не влияет и сохранению не мешает.
            foreach (KeyValuePair<string, double> length in Lengths(g))
            {
                // (`AMBER187`, G.4) Не число и бесконечность — тоже отказ:
                // разбор поля «NaN» и «Infinity» принимает, а `< 0` их
                // пропускал, и сцена строилась из NaN молча.
                if (double.IsNaN(length.Value) || double.IsInfinity(length.Value))
                {
                    issues.Add(new Issue
                    {
                        Field = length.Key,
                        Resource = "GeometryEditorErrorNotFiniteLength",
                        Value = length.Value,
                        Limit = 0.0,
                    });
                }
                else if (length.Value < 0.0)
                {
                    issues.Add(new Issue
                    {
                        Field = length.Key,
                        Resource = "GeometryEditorErrorNegativeLength",
                        Value = length.Value,
                        Limit = 0.0,
                    });
                }
            }

            if (g.Scene == GeometrySceneKind.Iso)
            {
                // (`AMBER13` (б)) Сфера поля обязана накрывать детектор с
                // обвязкой: точка розыгрыша внутри габарита — не поле, а
                // источник в приборе, и конус наведения на ней не строится.
                double floor = MinFieldRadiusMm(g);
                if (!(g.FieldRadius >= floor))
                {
                    issues.Add(new Issue
                    {
                        Field = "FieldRadius",
                        Resource = "GeometryEditorErrorFieldRadiusSmall",
                        Value = g.FieldRadius,
                        Limit = floor,
                    });
                }
                else if (g.FieldRadius > MaxFieldRadiusMm)
                {
                    // (`AMBER97`) Сверху — граница проверенного: отказ словами
                    // вместо молчаливого нуля, каким он был до физики 24.
                    issues.Add(new Issue
                    {
                        Field = "FieldRadius",
                        Resource = "GeometryEditorErrorFieldRadiusLarge",
                        Value = g.FieldRadius,
                        Limit = MaxFieldRadiusMm,
                    });
                }

                return issues;
            }

            // (`AMBER282`) Сцена обязана влезть в полость защиты — тем же габаритом, что
            // проверяет перенос (`EfficiencySimulator.AddShield` откажет с числами); здесь —
            // до расчёта и с подсветкой поля.
            if (g.ShieldInScene)
            {
                double radius, top, bottom;
                if (SceneEnvelopeMm(g, out radius, out top, out bottom))
                {
                    if (2.0 * radius > g.ShieldInnerDiameter + EnvelopeToleranceMm)
                    {
                        issues.Add(new Issue
                        {
                            Field = "ShieldInnerDiameter",
                            Resource = "GeometryEditorErrorShieldNarrow",
                            Value = g.ShieldInnerDiameter,
                            Limit = 2.0 * radius,
                        });
                    }

                    double need = bottom - top + Math.Max(0.0, g.ShieldFloorGap);
                    if (need > g.ShieldInnerHeight + EnvelopeToleranceMm)
                    {
                        issues.Add(new Issue
                        {
                            Field = "ShieldInnerHeight",
                            Resource = "GeometryEditorErrorShieldLow",
                            Value = g.ShieldInnerHeight,
                            Limit = need,
                        });
                    }
                }
            }

            if (g.SourceType == GeometrySourceType.Marinelli && g.HasTrapezoidHole)
            {
                TrapezoidIssues(g, issues);
            }
            else if (g.SourceType == GeometrySourceType.Marinelli)
            {
                // (а) В колодец прибор обязан пролезть. У бруска — диагональю:
                // именно ею он входит в круглую лунку.
                double outer = DetectorOuterDiameterMm(g);
                if (outer > 0.0 && g.MarinelliHoleDiameter < outer)
                {
                    issues.Add(new Issue
                    {
                        Field = "MarinelliHoleDiameter",
                        Resource = "GeometryEditorErrorHoleNarrow",
                        Value = g.MarinelliHoleDiameter,
                        Limit = outer,
                    });
                }

                // (б, г) Кольцо пробы обязано существовать: внешний радиус за
                // вычетом стенки больше внутреннего вместе со стенкой колодца.
                double rIn = 0.5 * g.MarinelliHoleDiameter + g.MarinelliHoleSideThickness;
                double rOut = 0.5 * g.MarinelliBeakerDiameter - g.MarinelliSideThickness;
                if (!(rOut > rIn))
                {
                    issues.Add(new Issue
                    {
                        Field = "MarinelliBeakerDiameter",
                        Resource = "GeometryEditorErrorRingGone",
                        Value = 2.0 * rOut,
                        Limit = 2.0 * rIn,
                    });
                }

                // (в) Колодец не может быть глубже пробы: ниже его дна лежит
                // столб пробы, и отрицательным он не бывает.
                if (g.MarinelliHoleHeight > g.MarinelliSourceHeight)
                {
                    issues.Add(new Issue
                    {
                        Field = "MarinelliHoleHeight",
                        Resource = "GeometryEditorErrorHoleDeeper",
                        Value = g.MarinelliHoleHeight,
                        Limit = g.MarinelliSourceHeight,
                    });
                }
                // (`AMBER282`) Колодец во всю высоту пробы при стенке у его торца: торец
                // вылез бы за пробу. Сквозной колодец — это торец 0 (галка «Под колодцем
                // пробы нет»); отказ — с подсветкой глубины.
                else if (g.MarinelliHoleHeight >= g.MarinelliSourceHeight && g.MarinelliHoleEndWallThickness > 0.0
                         && g.MarinelliSourceHeight > 0.0)
                {
                    issues.Add(new Issue { Field = "MarinelliHoleHeight", Resource = "GeometryEditorErrorHoleThroughWall",
                                           Value = g.MarinelliHoleEndWallThickness, Limit = g.MarinelliSourceHeight });
                }

                // ...а стакан — ниже своей пробы.
                if (g.MarinelliBeakerHeight > 0.0
                    && g.MarinelliSourceHeight > g.MarinelliBeakerHeight)
                {
                    issues.Add(new Issue
                    {
                        Field = "MarinelliSourceHeight",
                        Resource = "GeometryEditorErrorSampleTaller",
                        Value = g.MarinelliSourceHeight,
                        Limit = g.MarinelliBeakerHeight,
                    });
                }
            }
            else if (g.SourceType == GeometrySourceType.Cylinder)
            {
                // (г) Стенка не может съесть весь просвет: радиус пробы — это
                // ПОЛОВИНА диаметра за вычетом стенки (см. SampleVolumeCm3).
                if (!(0.5 * g.BeakerDiameter > g.BeakerSideWallThickness))
                {
                    issues.Add(new Issue
                    {
                        Field = "BeakerSideWallThickness",
                        Resource = "GeometryEditorErrorWallEatsSample",
                        Value = g.BeakerSideWallThickness,
                        Limit = 0.5 * g.BeakerDiameter,
                    });
                }

                if (g.BeakerHeight > 0.0 && g.SourceHeight > g.BeakerHeight)
                {
                    issues.Add(new Issue
                    {
                        Field = "SourceHeight",
                        Resource = "GeometryEditorErrorSampleTaller",
                        Value = g.SourceHeight,
                        Limit = g.BeakerHeight,
                    });
                }
            }
            else if (g.SourceType == GeometrySourceType.Box)
            {
                // (б) У короба стенка снимается с ОБЕИХ сторон, поэтому предел
                // вдвое строже, чем у цилиндра с его радиусом.
                if (!(g.BoxSourceX > 2.0 * g.BoxSideWallThickness)
                    || !(g.BoxSourceY > 2.0 * g.BoxSideWallThickness))
                {
                    issues.Add(new Issue
                    {
                        Field = "BoxSideWallThickness",
                        Resource = "GeometryEditorErrorWallEatsSample",
                        Value = g.BoxSideWallThickness,
                        Limit = 0.5 * Math.Min(g.BoxSourceX, g.BoxSourceY),
                    });
                }
            }

            return issues;
        }

        /// <summary>Допуск сравнения габарита сцены с полостью защиты, мм.</summary>
        const double EnvelopeToleranceMm = 1e-3;

        /// <summary>
        /// (`AMBER282`) Связки колодца-трапеции: прибор пролезает в просвет, колодец
        /// со стенкой не вылезает за пробу, колодец не глубже пробы, стакан не ниже
        /// своей пробы. Последние две — те же, что у круглого.
        /// </summary>
        static void TrapezoidIssues(GeometryModel g, List<Issue> issues)
        {
            double a = g.MarinelliHoleBase1, b = g.MarinelliHoleBase2, w = g.MarinelliHoleWidth;
            if (a > 0.0 && b > 0.0 && w > 0.0)
            {
                // (а) Прибор в просвете, ось прибора — на оси трапеции. Полуширина
                // просвета на высоте y: c + k·y, c = (a + b)/4, k = (b − a)/(2w).
                double c = 0.25 * (a + b), k = (b - a) / (2.0 * w);
                double toSample, side;
                WrappingInScene(g, out toSample, out side);
                if (g.Shape == CrystalShape.Box)
                {
                    double hx, hy, depth;
                    g.CrystalBoxInScene(out hx, out hy, out depth);
                    double halfX = hx + side, halfY = hy + side;
                    if (2.0 * halfY > w)
                    {
                        issues.Add(new Issue { Field = "MarinelliHoleWidth", Resource = "GeometryEditorErrorHoleNarrow",
                                               Value = w, Limit = 2.0 * halfY });
                    }
                    else if (halfX > c - Math.Abs(k) * halfY)
                    {
                        // Узкое основание — то, о которое упирается брусок.
                        string field = a <= b ? "MarinelliHoleBase1" : "MarinelliHoleBase2";
                        double narrow = Math.Min(a, b);
                        double needed = narrow + 2.0 * (halfX - (c - Math.Abs(k) * halfY));
                        issues.Add(new Issue { Field = field, Resource = "GeometryEditorErrorHoleNarrow",
                                               Value = narrow, Limit = needed });
                    }
                }
                else
                {
                    double r = 0.5 * g.CrystalDiameter + side;
                    double toEdge = c / Math.Sqrt(1.0 + k * k);
                    if (2.0 * r > w)
                    {
                        issues.Add(new Issue { Field = "MarinelliHoleWidth", Resource = "GeometryEditorErrorHoleNarrow",
                                               Value = w, Limit = 2.0 * r });
                    }
                    else if (r > toEdge)
                    {
                        string field = a <= b ? "MarinelliHoleBase1" : "MarinelliHoleBase2";
                        issues.Add(new Issue { Field = field, Resource = "GeometryEditorErrorHoleNarrow",
                                               Value = Math.Min(a, b), Limit = Math.Min(a, b) + 2.0 * (r - toEdge) * Math.Sqrt(1.0 + k * k) });
                    }
                }

                // (б) Колодец со стенкой — внутри пробы: самая дальняя вершина
                // наружного контура не дальше просвета стакана.
                double[] xs = new double[4], ys = new double[4];
                if (g.TrapezoidHoleVertices(Math.Max(0.0, g.MarinelliHoleSideThickness), xs, ys))
                {
                    double reach = 0.0;
                    for (int i = 0; i < 4; i++)
                    {
                        reach = Math.Max(reach, Math.Sqrt(xs[i] * xs[i] + ys[i] * ys[i]));
                    }

                    double rOut = 0.5 * g.MarinelliBeakerDiameter - g.MarinelliSideThickness;
                    if (!(rOut > reach))
                    {
                        issues.Add(new Issue { Field = "MarinelliBeakerDiameter", Resource = "GeometryEditorErrorRingGone",
                                               Value = 2.0 * rOut, Limit = 2.0 * reach });
                    }
                }
            }

            if (g.MarinelliHoleHeight > g.MarinelliSourceHeight)
            {
                issues.Add(new Issue { Field = "MarinelliHoleHeight", Resource = "GeometryEditorErrorHoleDeeper",
                                       Value = g.MarinelliHoleHeight, Limit = g.MarinelliSourceHeight });
            }
            // (`AMBER282`) Колодец во всю высоту пробы при стенке у его торца: торец
            // вылез бы за пробу. Сквозной колодец — это торец 0 (галка «Под колодцем
            // пробы нет»); отказ — с подсветкой глубины.
            else if (g.MarinelliHoleHeight >= g.MarinelliSourceHeight && g.MarinelliHoleEndWallThickness > 0.0
                     && g.MarinelliSourceHeight > 0.0)
            {
                issues.Add(new Issue { Field = "MarinelliHoleHeight", Resource = "GeometryEditorErrorHoleThroughWall",
                                       Value = g.MarinelliHoleEndWallThickness, Limit = g.MarinelliSourceHeight });
            }

            if (g.MarinelliBeakerHeight > 0.0 && g.MarinelliSourceHeight > g.MarinelliBeakerHeight)
            {
                issues.Add(new Issue { Field = "MarinelliSourceHeight", Resource = "GeometryEditorErrorSampleTaller",
                                       Value = g.MarinelliSourceHeight, Limit = g.MarinelliBeakerHeight });
            }
        }

        /// <summary>
        /// (`AMBER282`) Ключ поля редактора у слоя защиты: `ShieldLayer0.Side` и т. п.
        /// Одно правило редактору (поле и подсветка) и проверке длин здесь.
        /// </summary>
        public static string ShieldLayerField(int index, string part)
        {
            return "ShieldLayer" + index.ToString(CultureInfo.InvariantCulture) + "." + part;
        }

        /// <summary>
        /// (`AMBER282`) Габарит сцены БЕЗ защиты, мм: радиус от оси (самая дальняя
        /// точка детектора с обвязкой и пробы с сосудом) и пределы по оси — `top`
        /// со стороны пробы (дальний от детектора край), `bottom` — за детектором.
        /// Оси те же, что у чертежа (<see cref="GeometrySketch"/>): торец кристалла
        /// при z = 0, проба — при z &lt; 0. Это та сцена, вокруг которой перенос
        /// кладёт полость защиты (`EfficiencySimulator.AddShield`: дно — на
        /// `ShieldFloorGap` дальше дальнего края, крышка — на высоте полости от дна).
        /// Ложь — габарита нет (кристалл не задан, полевая сцена).
        /// </summary>
        public static bool SceneEnvelopeMm(GeometryModel g, out double radius, out double top, out double bottom)
        {
            radius = 0.0;
            top = 0.0;
            bottom = 0.0;
            if (g == null || g.Scene != GeometrySceneKind.None)
            {
                return false;
            }

            double toSample, side;
            WrappingInScene(g, out toSample, out side);
            double depth;
            if (g.Shape == CrystalShape.Box)
            {
                double hx, hy;
                g.CrystalBoxInScene(out hx, out hy, out depth);
            }
            else
            {
                depth = g.CrystalHeight;
            }

            if (!(depth > 0.0))
            {
                return false;
            }

            double zFace = -Math.Max(0.0, toSample);
            double zBack = depth + Math.Max(0.0, g.MountingThickness);
            double left, right, sTop, sBottom;
            GeometrySketch.SourceBounds(g, zFace, out left, out right, out sTop, out sBottom);
            top = Math.Min(zFace, sTop);
            bottom = Math.Max(zBack, sBottom);

            radius = 0.5 * DetectorOuterDiameterMm(g);
            switch (g.SourceType)
            {
                case GeometrySourceType.Point:
                    if (g.HasSourceCapsule && g.SourceCapsuleRingHeight > 0.0)
                    {
                        radius = Math.Max(radius, 0.5 * g.SourceCapsuleRingOuterDiameter);
                    }

                    break;

                case GeometrySourceType.Cylinder:
                    radius = Math.Max(radius, 0.5 * g.BeakerDiameter);
                    break;

                case GeometrySourceType.Box:
                    radius = Math.Max(radius, 0.5 * Math.Sqrt(g.BoxSourceX * g.BoxSourceX + g.BoxSourceY * g.BoxSourceY));
                    break;

                case GeometrySourceType.Marinelli:
                    radius = Math.Max(radius, 0.5 * g.MarinelliBeakerDiameter);
                    break;
            }

            return true;
        }

        /// <summary>
        /// Длины, которые читает сцена этого вида источника (`AMBER98`): обвязка
        /// детектора всегда, размеры источника — только своего вида. Размеры
        /// кристалла сюда не входят: их `GeometryEditorPanel.Validate` требует
        /// строго положительными раньше. Ключ — имя поля редактора (оно же поле
        /// модели), по нему поле подсвечивается.
        /// </summary>
        static IEnumerable<KeyValuePair<string, double>> Lengths(GeometryModel g)
        {
            var list = new List<KeyValuePair<string, double>>
            {
                Length("FrontReflectorThickness", g.FrontReflectorThickness),
                Length("SideReflectorThickness", g.SideReflectorThickness),
                Length("FrontGapThickness", g.FrontGapThickness),
                Length("SideGapThickness", g.SideGapThickness),
                Length("FrontCladdingThickness", g.FrontCladdingThickness),
                Length("SideCladdingThickness", g.SideCladdingThickness),
                Length("MountingThickness", g.MountingThickness),
                // (`AMBER323`) Магнитный экран — тоже длины обвязки.
                Length("MagneticShieldThickness", g.MagneticShieldThickness),
                Length("MagneticShieldLength", g.MagneticShieldLength),
            };

            switch (g.SourceType)
            {
                case GeometrySourceType.Point:
                    // У поля ISO расстояние = радиус сферы, его стережёт
                    // `GeometryEditorErrorFieldRadiusSmall`.
                    if (g.Scene != GeometrySceneKind.Iso)
                    {
                        list.Add(Length("PointDistance", g.PointDistance));
                    }

                    // (`AMBER274`, `Р6`) Плёнка капсулы точки: минус — отказ, а не тихая голая точка.
                    if (g.HasSourceCapsule)
                    {
                        list.Add(Length("SourceCapsuleThickness", g.SourceCapsuleThickness));
                    }

                    break;

                case GeometrySourceType.Cylinder:
                    list.Add(Length("BeakerDiameter", g.BeakerDiameter));
                    list.Add(Length("BeakerHeight", g.BeakerHeight));
                    list.Add(Length("BeakerSideWallThickness", g.BeakerSideWallThickness));
                    list.Add(Length("BeakerEndWallThickness", g.BeakerEndWallThickness));
                    list.Add(Length("BeakerFarEndWallThickness", g.BeakerFarEndWallThickness));   // (`f8cyl`)
                    list.Add(Length("SourceHeight", g.SourceHeight));
                    list.Add(Length("BeakerToDetectorDistance", g.BeakerToDetectorDistance));
                    break;

                case GeometrySourceType.Marinelli:
                    list.Add(Length("MarinelliBeakerDiameter", g.MarinelliBeakerDiameter));
                    list.Add(Length("MarinelliBeakerHeight", g.MarinelliBeakerHeight));
                    list.Add(Length("MarinelliHoleDiameter", g.MarinelliHoleDiameter));
                    list.Add(Length("MarinelliHoleHeight", g.MarinelliHoleHeight));
                    list.Add(Length("MarinelliSideThickness", g.MarinelliSideThickness));
                    list.Add(Length("MarinelliEndWallThickness", g.MarinelliEndWallThickness));
                    list.Add(Length("MarinelliHoleSideThickness", g.MarinelliHoleSideThickness));
                    list.Add(Length("MarinelliHoleEndWallThickness", g.MarinelliHoleEndWallThickness));
                    list.Add(Length("MarinelliSourceHeight", g.MarinelliSourceHeight));
                    list.Add(Length("MarinelliToDetectorDistance", g.MarinelliToDetectorDistance));
                    // (`AMBER282`) Трапеция колодца — у трапеции.
                    if (g.HasTrapezoidHole)
                    {
                        list.Add(Length("MarinelliHoleBase1", g.MarinelliHoleBase1));
                        list.Add(Length("MarinelliHoleBase2", g.MarinelliHoleBase2));
                        list.Add(Length("MarinelliHoleWidth", g.MarinelliHoleWidth));
                    }

                    break;

                case GeometrySourceType.Box:
                    list.Add(Length("BoxSourceX", g.BoxSourceX));
                    list.Add(Length("BoxSourceY", g.BoxSourceY));
                    list.Add(Length("BoxSourceHeight", g.BoxSourceHeight));
                    list.Add(Length("BoxSideWallThickness", g.BoxSideWallThickness));
                    list.Add(Length("BoxEndWallThickness", g.BoxEndWallThickness));
                    list.Add(Length("BoxToDetectorDistance", g.BoxToDetectorDistance));
                    break;
            }

            // (`AMBER282`) Защита в расчёте: полость и толщины слоёв — при галке у обычной
            // сцены со слоями (то, что редактор кладёт в модель).
            if (g.InShield && g.Scene == GeometrySceneKind.None && g.ShieldLayers != null && g.ShieldLayers.Count > 0)
            {
                list.Add(Length("ShieldInnerDiameter", g.ShieldInnerDiameter));
                list.Add(Length("ShieldInnerHeight", g.ShieldInnerHeight));
                list.Add(Length("ShieldFloorGap", g.ShieldFloorGap));
                for (int i = 0; i < g.ShieldLayers.Count; i++)
                {
                    GeometryShieldLayer layer = g.ShieldLayerOrEmpty(i);
                    list.Add(Length(ShieldLayerField(i, "Side"), layer.SideThickness));
                    list.Add(Length(ShieldLayerField(i, "Floor"), layer.FloorThickness));
                    list.Add(Length(ShieldLayerField(i, "Lid"), layer.LidThickness));
                }
            }

            return list;
        }

        static KeyValuePair<string, double> Length(string field, double value)
        {
            return new KeyValuePair<string, double>(field, value);
        }

        /// <summary>
        /// Объём пробы сцены, см³. Считается по тем же областям, что строит
        /// расчёт (<c>EfficiencySimulator.Build</c>): у маринелли это кольцо
        /// вокруг колодца ПЛЮС столб под его дном.
        /// </summary>
        public static double SampleVolumeCm3(GeometryModel g)
        {
            if (g.TransportScene != null && g.TransportScene.Problem() == null && g.TransportScene.Geometry.Sample != null)
                return g.TransportScene.Geometry.Sample.OwnVolumeCm3;
            const double Mm3PerCm3 = 1000.0;
            switch (g.SourceType)
            {
                case GeometrySourceType.Cylinder:
                {
                    double r = Math.Max(0.0, 0.5 * g.BeakerDiameter - g.BeakerSideWallThickness);
                    return Math.PI * r * r * Math.Max(0.0, g.SourceHeight) / Mm3PerCm3;
                }
                case GeometrySourceType.Mesh:
                    return g.SampleMesh?.Solid?.VolumeCm3 ?? 0;

                case GeometrySourceType.Box:
                    return Math.Max(0.0, g.BoxSourceX - 2.0 * g.BoxSideWallThickness)
                           * Math.Max(0.0, g.BoxSourceY - 2.0 * g.BoxSideWallThickness)
                           * Math.Max(0.0, g.BoxSourceHeight) / Mm3PerCm3;

                case GeometrySourceType.Marinelli:
                {
                    // (`AMBER282`) Колодец-трапеция: цилиндр пробы радиусом
                    // max(дальняя вершина гильзы, просвет стакана) минус наружный
                    // контур гильзы на глубину колодца — ровно так его кладёт
                    // `EfficiencySimulator.BuildTrapezoidMarinelli`.
                    if (g.HasTrapezoidHole)
                    {
                        double[] xs = new double[4], ys = new double[4];
                        double ths = Math.Max(0.0, g.MarinelliHoleSideThickness);
                        if (!g.TrapezoidHoleVertices(ths, xs, ys))
                        {
                            return 0.0;
                        }

                        double reach = 0.0;
                        for (int i = 0; i < 4; i++)
                        {
                            reach = Math.Max(reach, Math.Sqrt(xs[i] * xs[i] + ys[i] * ys[i]));
                        }

                        double rSrc = Math.Max(reach, 0.5 * g.MarinelliBeakerDiameter - g.MarinelliSideThickness);
                        double hsT = Math.Max(0.0, g.MarinelliSourceHeight);
                        double hhT = Math.Max(0.0, g.MarinelliHoleHeight);
                        double well = g.TrapezoidHoleArea(ths) * Math.Min(hsT, hhT);
                        return Math.Max(0.0, Math.PI * rSrc * rSrc * hsT - well) / Mm3PerCm3;
                    }

                    // Кольцо идёт на всю высоту пробы, а столб — только ниже
                    // дна колодца: ровно так их кладёт EfficiencySimulator.
                    double rIn = 0.5 * g.MarinelliHoleDiameter + g.MarinelliHoleSideThickness;
                    double rOut = Math.Max(rIn, 0.5 * g.MarinelliBeakerDiameter - g.MarinelliSideThickness);
                    double hole = Math.Max(0.0, g.MarinelliHoleHeight);
                    double total = Math.Max(0.0, g.MarinelliSourceHeight);
                    double ring = Math.PI * (rOut * rOut - rIn * rIn) * total;
                    double cap = Math.PI * rIn * rIn * Math.Max(0.0, total - hole);
                    return (ring + cap) / Mm3PerCm3;
                }

                default:
                    return 0.0;
            }
        }

        /// <summary>
        /// Объём кристалла, см³ (`AMBER225`) — без отражателя, зазора и
        /// корпуса: так объём детектора называют в паспорте. Постановка
        /// (<see cref="GeometryModel.Facing"/>) брусок только разворачивает,
        /// объёма она не меняет, поэтому берутся сами поля X, Y, Z.
        /// </summary>
        public static double CrystalVolumeCm3(GeometryModel g)
        {
            const double Mm3PerCm3 = 1000.0;
            if (g.Shape == CrystalShape.Box)
            {
                return Math.Max(0.0, g.CrystalBoxX) * Math.Max(0.0, g.CrystalBoxY)
                       * Math.Max(0.0, g.CrystalBoxZ) / Mm3PerCm3;
            }

            double r = 0.5 * Math.Max(0.0, g.CrystalDiameter);
            return Math.PI * r * r * Math.Max(0.0, g.CrystalHeight) / Mm3PerCm3;
        }

        /// <summary>
        /// Убедиться, что вещество пробы годится сцене, и подменить его грунтом,
        /// если нет. Возвращает имя подставленного вещества; пусто — не трогали.
        ///
        /// Подмена НЕ молчаливая: имя возвращается наружу, редактор его говорит,
        /// а в списке веществ видно новое. Молча подставлять нельзя — на этом
        /// уже обжигались (проба, оставшаяся воздухом, завысила кривую AS80x80
        /// в 2.6 раза, `E19`), но и считать сцену по воздуху нельзя тем более:
        /// пробег в нём стометровый.
        /// </summary>
        public static string EnsureSample(GeometryModel g)
        {
            if (g.Source != null && g.Source.Density > GasDensity
                && g.Source.Fractions.Count > 0)
            {
                return "";
            }

            GeometryMaterialLibrary.Entry entry =
                GeometryMaterialLibrary.ByName(DefaultSampleMaterial);
            if (entry == null)
            {
                return "";
            }

            g.Source = GeometryMaterialLibrary.Make(entry, entry.Density);
            return entry.Name;
        }
    }
}
