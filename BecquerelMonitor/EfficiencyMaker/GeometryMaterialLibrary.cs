using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using BecquerelMonitor.Properties;

namespace BecquerelMonitor.EfficiencyMaker
{
    /// <summary>
    /// Вещества для конструктора геометрий.
    ///
    /// Состав задаётся ФОРМУЛОЙ, а массовые доли считаются из атомных масс
    /// (<see cref="AttenuationData.AtomicMass"/>) при обращении. Вписывать доли
    /// руками нельзя нарочно: в файлах LSRM они записаны шестью знаками
    /// (0.488451 / 0.511549 у иодида цезия), и опечатка в такой строке не
    /// бросается в глаза, а кривую портит молча.
    ///
    /// Доли получаются МАССОВЫЕ — это то, чего ждёт и формат (FractionType =
    /// MASS), и наш расчёт ослабления по правилу Брэгга.
    ///
    /// Смесь задаётся иначе — списком ВЕЩЕСТВ с массовыми весами
    /// (<see cref="Entry.Components"/>): так устроен формат `.in` и так
    /// называют пробу («песок с водой пополам»), а сводить смесь к одной
    /// формуле пришлось бы руками — то есть ровно тем счётом, ради ухода от
    /// которого формулы здесь и появились.
    ///
    /// Сам список с 15.08.2026 живёт в конфигурации пользователя
    /// (<see cref="GeometryMaterialStore"/>), а вшитый — только засев для того,
    /// у кого файла ещё нет (`E20`).
    /// </summary>
    public static class GeometryMaterialLibrary
    {
        /// <summary>Вещество библиотеки: имя как в файлах LSRM, формула, плотность.</summary>
        public sealed class Entry
        {
            /// <summary>
            /// Имя ровно как в файлах LSRM. В список оно и пишется — иначе их
            /// программа не узнает вещество.
            /// </summary>
            public string Name;

            /// <summary>
            /// Привычное сокращение: CsI, NaI, HPGe. В файл не попадает, но в
            /// списке стоит первым — по «Cesium iodide» кристалл ищут глазами
            /// дольше, чем по «CsI».
            /// </summary>
            public string Abbr;

            public string Formula;
            public double Density;
            public MaterialKind Kind;

            /// <summary>
            /// (`AMBER104`, П172 28.09.2026) Формула из файла библиотеки
            /// ПРЕЖНЕГО поколения, которую прежний разбор (до 24.09.2026, без
            /// учёта регистра) читал иначе, чем нынешний: «CS1 I1» было Cs I, а
            /// стало C S I. Пока формула та же, состава у вещества НЕТ, а
            /// причина названа словами (<see cref="LegacyFormulaProblem"/>):
            /// угадать, что человек имел в виду, нечем, а молча поменять
            /// вещество — ровно тот дефект. В файл не пишется: ставит его
            /// только чтение (<c>GeometryMaterialStore</c>), снимает — правка
            /// формулы.
            /// </summary>
            public string LegacyFormula;

            /// <summary>
            /// Смесь: имена веществ этой же библиотеки и их массовые веса. Пуст
            /// у вещества, заданного формулой; непуст — формула не смотрится
            /// вовсе.
            /// </summary>
            public readonly List<GeometryMaterialComponent> Components =
                new List<GeometryMaterialComponent>();

            /// <summary>
            /// Массовые доли элементов, заданные ПРЯМО: Z -> доля. Третий способ
            /// описать вещество, и он старше двух других — смотрится первым.
            ///
            /// Заведён под таблицу ЛСРМ (`materials.dat`, 287 веществ): у 39 из
            /// них формулы нет вовсе — ткани ICRU, сплавы, воздух описаны только
            /// долями, и вывести их не из чего. А у остальных формулу брать
            /// НЕЛЬЗЯ ещё и потому, что записана она там для человека, а не для
            /// разбора: полимеры стоят как `(C2F4)n`, а у воды — прямая опечатка
            /// `H20`, которая нашим разбором формулы прочлась бы как двадцать
            /// водородов. Доли в том же файле — величины NIST и сходятся к
            /// единице у всех 287 строк.
            ///
            /// Правило «руками доли не вписывают» этим не нарушено: сюда они
            /// попадают ИМПОРТОМ из файла поставщика, а не с клавиатуры, и
            /// редактор их не показывает полем для правки.
            /// </summary>
            public readonly Dictionary<int, double> ElementFractions = new Dictionary<int, double>();

            public bool IsMixture
            {
                get { return this.Components.Count > 0; }
            }

            public Entry Clone()
            {
                Entry copy = new Entry
                {
                    Name = this.Name,
                    Abbr = this.Abbr,
                    Formula = this.Formula,
                    Density = this.Density,
                    Kind = this.Kind,
                    LegacyFormula = this.LegacyFormula,
                };

                foreach (GeometryMaterialComponent component in this.Components)
                {
                    copy.Components.Add(new GeometryMaterialComponent
                    {
                        Material = component.Material,
                        Weight = component.Weight,
                    });
                }

                foreach (KeyValuePair<int, double> pair in this.ElementFractions)
                {
                    copy.ElementFractions[pair.Key] = pair.Value;
                }

                return copy;
            }

            public override string ToString()
            {
                return string.IsNullOrEmpty(this.Abbr) ? this.Name : this.Abbr + " — " + this.Name;
            }
        }

        /// <summary>Куда вещество годится — чтобы список в UI не был на сорок строк.</summary>
        public enum MaterialKind
        {
            Crystal,
            Reflector,
            Cladding,
            BeakerWall,
            Source,

            /// <summary>
            /// Место не назначено. Сюда попадают 258 веществ таблицы ЛСРМ
            /// (`materials.dat`): у них в файле никакого «куда годится» нет, а
            /// разложить их по видам можно было бы только УГАДЫВАНИЕМ — свинец
            /// это оправа или проба, стекло это сосуд или образец, зависит от
            /// съёмки, а не от вещества.
            ///
            /// В списках редактора геометрии они идут ПОСЛЕ веществ своего вида,
            /// за разделителем: короткий выверенный список остаётся сверху, а
            /// спрятано при этом ничего. Назначить вид можно в редакторе
            /// веществ — это одно движение, и оно запоминается.
            /// </summary>
            Other
        }

        /// <summary>
        /// Действующая библиотека — та, что в конфигурации пользователя. Вшитый
        /// список отдаётся, только пока файла нет.
        /// </summary>
        static List<Entry> All
        {
            get { return GeometryMaterialStore.Entries; }
        }

        /// <summary>
        /// Вшитый список — ЗАСЕВ библиотеки. Правкой этого метода вещество
        /// пользователю больше не заводится (для этого есть редактор): сюда оно
        /// попадает только затем, чтобы стоять в списке у того, кто программу
        /// поставил впервые. Добавили строку — поднимите
        /// <see cref="GeometryMaterialStore.CurrentSeedVersion"/>, иначе к тем,
        /// у кого файл уже есть, новое вещество не доедет.
        /// </summary>
        public static List<Entry> Seed()
        {
            List<Entry> list = new List<Entry>();
            Action<string, string, string, double, MaterialKind> add =
                (abbr, name, formula, density, kind) => list.Add(new Entry
                {
                    Abbr = abbr, Name = name, Formula = formula, Density = density, Kind = kind
                });

            // Кристаллы. Имена — как в файлах LSRM, чтобы сохранённый файл
            // читался их же программой без переименований; сокращение только для
            // списка. HPGe — не отдельное вещество, а тот же германий: приставка
            // говорит о чистоте, а не о составе.
            add("CsI", "Cesium iodide", "Cs1 I1", 4.51, MaterialKind.Crystal);
            add("NaI", "Sodium iodide", "Na1 I1", 3.667, MaterialKind.Crystal);
            add("BGO", "Bismuth germanate", "Bi4 Ge3 O12", 7.13, MaterialKind.Crystal);
            add("LaBr3", "Lanthanum bromide", "La1 Br3", 5.08, MaterialKind.Crystal);
            // (`AMBER274`, `a274s`) 5.18 г/см³ — Quarati и др., NIM A 729 (2013) 596; прежде 5.1.
            // Решение Amber 12.11.2026 вопросником, дословно: «Исправить на 5.18 (Рекомендую)».
            // К тем, у кого файл библиотеки уже есть, доезжает переносом поколения 14
            // (`GeometryMaterialStore.SeedErrata`, только побитово прежняя запись 5.1); готовая
            // геометрия несёт свою плотность в файле сцены и не переписывается.
            add("CeBr3", "Cerium bromide", "Ce1 Br3", 5.18, MaterialKind.Crystal);
            add("SrI2", "Strontium iodide", "Sr1 I2", 4.55, MaterialKind.Crystal);
            add("CdTe", "Cadmium telluride", "Cd1 Te1", 5.85, MaterialKind.Crystal);
            add("CZT", "Cadmium zinc telluride", "Cd9 Zn1 Te10", 5.78, MaterialKind.Crystal);
            add("GSO", "Gadolinium oxyorthosilicate", "Gd2 Si1 O5", 6.71, MaterialKind.Crystal);
            add("HPGe", "Germanium", "Ge1", 5.323, MaterialKind.Crystal);

            // Отражатели
            add("PTFE", "Polytetrafluoroethylene", "C2 F4", 2.25, MaterialKind.Reflector);
            add("MgO", "Magnesium oxide", "Mg1 O1", 3.58, MaterialKind.Reflector);
            add("TiO2", "Titanium dioxide", "Ti1 O2", 4.23, MaterialKind.Reflector);

            // Отражающая КРАСКА на диоксиде титана (пигмент в водорастворимом
            // связующем) — отражатель RadiaCode-101/103 (`AMBER162`, П233; Amber
            // 05.10.2026 вопросником, дословно: «Это краска»). Не сплошной TiO2
            // 4.23 строкой выше: 1 мм монолита гасит Ba K 32 кэВ втрое (×0.31)
            // и несовместим с рентгеном RC-103. Состав и плотность ЗАДАНЫ
            // паспортом, а не подобраны: Eljen Technology, EJ-510 «Reflective
            // paint» (https://eljentechnology.com/products/accessories/ej-510) —
            // сухой слой 13 мг/см², три слоя 0.11 мм (отсюда 1.18 г/см³), атомов
            // на см²: Ti 6.71e19, C 1.12e20, H 2.25e20, O 1.90e20 — они и есть
            // формула (×1e19): по массе Ti 0.411, O 0.389, C 0.172, H 0.029, то
            // есть TiO2 68.5 %. ⚠ Паспорт открытой краски того же устройства, а
            // не замер RadiaCode: чем именно окрашен их кристалл, не известно.
            add("TiO2 paint", "TiO2 reflective paint", "Ti6.71 C11.2 H22.5 O19", 1.18, MaterialKind.Reflector);
            add("Al2O3", "Aluminum oxide", "Al2 O3", 3.97, MaterialKind.Reflector);

            // Корпус и оправа
            add("Al", "Aluminum", "Al1", 2.7, MaterialKind.Cladding);
            add("Ti", "Titanium", "Ti1", 4.51, MaterialKind.Cladding);
            add("Fe", "Iron", "Fe1", 7.874, MaterialKind.Cladding);
            add("C", "Carbon", "C1", 1.7, MaterialKind.Cladding);

            // (`AMBER307`) ABS — корпус и капсула RadiaCode-110, шаблон «RadiaCode-110». Плотность и
            // массовые доли — из самого файла модели прибора (`RC110_detector.gdml`, вещество
            // `Case_ABS`): ρ 1.05 г/см³, C 0.85, H 0.08, N 0.07. Паспорта пластика нет, это числа
            // модели прибора.
            {
                Entry abs = new Entry
                {
                    Abbr = "ABS", Name = "ABS plastic", Formula = "",
                    Density = 1.05, Kind = MaterialKind.Cladding,
                };
                foreach (KeyValuePair<int, double> pair in GeometryMaterialSeed.Fractions("1:0.08 6:0.85 7:0.07"))
                {
                    abs.ElementFractions[pair.Key] = pair.Value;
                }

                list.Add(abs);
            }

            // (`AMBER282`) Углеродистая сталь — защита пробы Amber («Завести «Steel»»,
            // вопросником 03.11.2026). Готовые данные: PNNL Compendium of Material
            // Composition Data for Radiation Transport Modeling, PIET-43741-TM-963 /
            // PNNL-15870 Rev. 1 (04.03.2011), запись 294 «Steel, Carbon», с. 281:
            // ρ = 7.82 г/см³, массовые доли C 0.005, Fe 0.995 (ссылка в записи — Brewer
            // 2009). Имя — PNNL, сокращение «Steel» — для списка и легенды эскиза.
            {
                Entry steel = new Entry
                {
                    Abbr = "Steel", Name = "Steel, Carbon", Formula = "",
                    Density = 7.82, Kind = MaterialKind.Cladding,
                };
                foreach (KeyValuePair<int, double> pair in GeometryMaterialSeed.Fractions("6:0.005 26:0.995"))
                {
                    steel.ElementFractions[pair.Key] = pair.Value;
                }

                list.Add(steel);
            }

            // (`AMBER323`, полоса `a323` 13.11.2026) ПЕРМАЛЛОЙ — магнитный экран прибора на LaBr3
            // («магнитный экран из пермаллоя (никель 79-80%, железо - почти всё остальное емнип)»,
            // Amber 11.11.2026). Состав — решение Amber того же дня вопросником, дословно: «пермаллой
            // Ni 80 % / Fe 20 % — материалом конфигурации, не в базе»: массовые доли Ni 0.80, Fe 0.20.
            // Плотность 8.7 г/см³ — справочная плотность пермаллоя 80Ni-20Fe; правило смеси по массе
            // из плотностей чистых металлов (Ni 8.908, Fe 7.874) даёт 8.68 — те же 8.7 до разряда.
            // Сокращение «Py» — принятое обозначение пермаллоя. Вид — корпус: в его списке металлы.
            {
                Entry permalloy = new Entry
                {
                    Abbr = "Py", Name = "Permalloy", Formula = "",
                    Density = 8.7, Kind = MaterialKind.Cladding,
                };
                foreach (KeyValuePair<int, double> pair in GeometryMaterialSeed.Fractions("26:0.2 28:0.8"))
                {
                    permalloy.ElementFractions[pair.Key] = pair.Value;
                }

                list.Add(permalloy);
            }

            // Стенки сосудов
            add("PET", "Polyethylene terephthalate", "C10 H8 O4", 1.38, MaterialKind.BeakerWall);
            add("PE", "Polyethylene", "C2 H4", 0.94, MaterialKind.BeakerWall);
            add("PP", "Polypropylene", "C3 H6", 0.905, MaterialKind.BeakerWall);
            add("PS", "Polystyrene", "C8 H8", 1.06, MaterialKind.BeakerWall);

            // Стекло сосуда — «Glass, plate» NIST (`AMBER53`, П123 22.09.2026):
            // ρ 2.40, O/Na/Si/Ca, строкой таблицы ЛСРМ ниже. До того здесь
            // стояло «Glass» = кварц `Si1 O2` 2.32 — это NIST «Silicon dioxide»,
            // а не стекло: без натрия и кальция стенка 2 мм на 60 кэВ пропускала
            // 0.890 против 0.871 (+2.2 %), на 30 кэВ +16.6 %; измерено
            // `MaterialAirGlassProbe`. Имя — родное NIST/ЛСРМ, чтобы файл `.in`
            // читался их программой; сокращение «Glass» — для списка.
            list.Add(Nist("Glass", "Glass, plate", "Glass, plate", MaterialKind.BeakerWall));

            // Пробы
            add("H2O", "Water, liquid", "H2 O1", 1.0, MaterialKind.Source);

            // Воздух — состав NIST «Air, dry (near sea level)» (`AMBER53`): N
            // 0.7553, O 0.2318, Ar 0.0128, C 0.0001. До того — формула `N2 O1`
            // (N 0.6365 / O 0.3635, без аргона): μ/ρ на 30 кэВ 0.3325 против
            // 0.3538 см²/г (−6.0 %), на 60 кэВ −1.3 %; на самом толстом зазоре
            // поставки 21.7 мм пропускание расходится на 5.6e-5 — невидимо,
            // но формула была не воздухом. Имя «Air, dry» ОСТАВЛЕНО: оно
            // зашито умолчанием зазора (<see cref="GeometryModel.DefaultGapMaterialName"/>),
            // пресетами, 49 сценами корпуса и оснасткой; строка ЛСРМ «Air, dry
            // (near sea level)» ниже остаётся рядом тем же составом.
            list.Add(Nist("Air", "Air, dry", "Air, dry (near sea level)", MaterialKind.Source));
            add("SiO2", "Silicon dioxide", "Si1 O2", 1.6, MaterialKind.Source);
            add("CaCO3", "Calcium carbonate", "Ca1 C1 O3", 1.5, MaterialKind.Source);
            add("KCl", "Potassium chloride", "K1 Cl1", 1.0, MaterialKind.Source);

            // Оксид лютеция — проба трёх спектров Lu-176 (ASN16, AS80x80,
            // RC-103, одна банка 50 мл Ø40 × h15). Заведён 15.08.2026 как
            // ЗАТЫЧКА, потому что редактора веществ ещё не было; сегодня он тут
            // на правах засева — без него геометрию этих съёмок нельзя было
            // назвать иначе как воздухом, а цена такой подмены измерена —
            // кривая AS80x80 завышалась в 2.6 раза (`E19`, §13ж журнала
            // матрицы).
            //
            // ⚠ Плотность здесь — МОНОЛИТНАЯ (9.42), в отличие от остальных
            // проб этого списка, где стоит насыпная: у порошка оксида она в
            // разы меньше и НЕ ИЗВЕСТНА, пока банку не взвесили. Значение из
            // списка — только умолчание поля; настоящая всегда подаётся в
            // `Make(entry, density)` и считается от массы.
            add("Lu2O3", "Lutetium oxide", "Lu2 O3", 9.42, MaterialKind.Source);

            // Двуокись тория — по указанию Amber 16.08.2026, в ОБЩИЙ засев.
            // Понадобилась на «Электродах WT-20»: их 2 % тория связаны в ThO2,
            // а в библиотеке торий и кислород лежали порознь, и кислород —
            // ГАЗООБРАЗНЫЙ. От этого плотность из состава выходила 0.535 г/см³
            // вместо 18.92 — 0.24 % массы занимали 97 % объёма (`E26`).
            // С этой строкой WT-20 записывается вольфрамом 0.98 плюс ThO2 0.02
            // и даёт 18.937 против введённых Amber 18.92.
            //
            // Плотность 9.86 — монолитная (кристаллическая 10.0; у спечённой
            // керамики 9.7–9.9), вид `Source`: в наших съёмках ThO2 встречается
            // добавкой в пробе, а не обвязкой.
            add("ThO2", "Thorium dioxide", "Th1 O2", 9.86, MaterialKind.Source);

            // Набивки поверочных эталонов ЛСРМ (`B12`, 16.08.2026). Состав взят
            // ИЗ ЗАГОЛОВКОВ самих спектров поверки (`MATERIAL={"Compound":…}`),
            // а не выведен: там он записан массовыми долями по Z и сходится к
            // единице. Плотность здесь НОМИНАЛЬНАЯ — настоящая у каждой съёмки
            // своя (масса на объём, от 0.55 до 1.67) и подаётся расчёту
            // отдельно, как у всех проб.
            //
            // ⚠ Зачем это заведено: до сегодня сосудные геометрии корпуса
            // считались с `Silicon dioxide`, а в банках ДВЕ ТРЕТИ ЖЕЛЕЗА по
            // массе — самопоглощение отличается в разы.
            // Имя — РОДНОЕ, как в заголовках самих спектров ЛСРМ: оно же
            // уезжает в файл `.in`, и их программа узнаёт вещество по нему.
            Action<string, string, double, string> fill = (abbr, name, density, fractions) =>
            {
                Entry entry = new Entry
                {
                    Abbr = abbr, Name = name, Formula = "",
                    Density = density, Kind = MaterialKind.Source,
                };

                foreach (KeyValuePair<int, double> pair in GeometryMaterialSeed.Fractions(fractions))
                {
                    entry.ElementFractions[pair.Key] = pair.Value;
                }

                list.Add(entry);
            };

            fill("", "ОИСН-06", 0.6,
                 "1:0.0813492063492063 6:0.609126984126984 7:0.0714285714285714 8:0.238095238095238");
            fill("", "ОИСН-10", 1.0,
                 "1:0.041 6:0.39 7:0.016 8:0.094 26:0.459");
            fill("", "ОИСН-16", 1.6,
                 "1:0.0248262164846077 6:0.218470705064548 7:0.0228401191658391 "
                 + "8:0.0784508440913605 26:0.655412115193644");
            fill("", "РИСН-379", 1.0,
                 "1:0.043043043043043 6:0.33033033033033 7:0.012012012012012 "
                 + "8:0.348348348348348 11:0.041041041041041 12:0.022022022022022 "
                 + "20:0.203203203203203");

            // ⛔ ВТОРАЯ ЭПОХА ПОВЕРКИ тех же эталонов — отдельными именами
            // (решение Amber 06.09.2026, `A181`; разбор `B13` от 16.08.2026).
            //
            // Поставка ЛСРМ ПЕРЕОБЪЯВИЛА набивку, не сменив имени: у ОИСН-06
            // 2016 года железа нет вовсе, у 2024-го его 15.1 % массы; у ОИСН-16
            // железа 65.5 % против 71.4 %. Это не опечатка и не беспорядок —
            // доказано тем, что один и тот же спектр
            // `K40_420-7-20_Маринелли_0cm.spe` лежит в обеих поверках с
            // одинаковыми массой и объёмом, а состав в заголовке разный.
            // Хранить два вещества под одним именем нельзя: библиотека ищет
            // ИМЕНЕМ, и сцена молча считалась бы чужой набивкой.
            //
            // ⚠ Цена, названная и принятая: голое имя остаётся поверкой 2016 —
            // у 44 корпусных сцен клеймо от этого не двигается ни одно, и ни
            // одна готовая матрица не устаревает. Имя со скобками в файл `.in`
            // уедет как есть, и программа ЛСРМ такого вещества не узнает — это
            // сознательная плата за то, чтобы наш расчёт не путал две набивки.
            //
            // Доли — ДОСЛОВНО из заголовков спектров поверки 2024 года
            // (`MATERIAL={"Compound":…}`), через
            // `tools/CORPUS/data/lsrm_spectrum_geometry.csv` (12 съёмок на
            // каждое вещество) и корпусные сцены `*_p24.in`. Округление
            // паспорта своё: у ОИСН-06 доли сходятся к 0.999, а не к единице, и
            // подгонять их рукой нельзя — <see cref="Compose"/> нормирует любое
            // вещество сам, а поправленная руками цифра перестала бы сходиться
            // с поставкой.
            fill("", "ОИСН-06 (2024)", 0.6,
                 "1:0.064 6:0.612 7:0.021 8:0.151 26:0.151");
            fill("", "ОИСН-16 (2024)", 1.6,
                 "1:0.022 6:0.206 7:0.009 8:0.049 26:0.714");

            // Грунт (`E27`, 16.08.2026, решение Amber «завести в засев»). Нужен
            // двум готовым сценам съёмки в поле — «детектор на земле» и
            // «детектор в лунке» (<see cref="GeometrySourcePresets"/>): их
            // размеры считаются из СВОБОДНОГО ПРОБЕГА в пробе, а пробегом
            // воздуха сцена выходит в сорок метров.
            //
            // ⚠ Состав — МОДЕЛЬ, а не измерение и не чужая таблица, и назвать
            // её надо вслух: кварц 70 % + глинозём 12 % + окись железа 5 % +
            // карбонат 5 % + вода 8 % по массе, пересчитанные в доли элементов.
            // Ставить сюда «типичный грунт» из памяти было бы хуже: у грунтов
            // состав гуляет от места к месту сильнее, чем любая такая таблица.
            //
            // Почему модели ХВАТАЕТ там, ради чего вещество заведено: выше
            // ~150 кэВ ослабление держится комптоном, то есть отношением Z/A, а
            // оно у этой смеси 0.5015 против 0.4993 у чистого кварца — разница
            // в пробеге меньше половины процента, и габариты сцены от состава
            // почти не зависят. НИЖЕ 150 кэВ это уже не так (фотоэффект на
            // железе и кальции), и там состав надо задавать своим.
            //
            // Плотность 1.5 — НОМИНАЛЬНАЯ насыпная, как у SiO₂ 1.6 и CaCO₃ 1.5
            // из списка выше (`M5`: насыпные плотности у нас приняты, а не
            // измерены). Настоящая у съёмки своя и подаётся расчёту отдельно.
            fill("", "Soil", 1.5,
                 "1:0.008953 6:0.006000 8:0.539337 13:0.063511 14:0.327206 "
                 + "20:0.020022 26:0.034972");

            // Ториевое стекло (`AMBER3`, 10.09.2026). Заведено ПРЯМЫМ словом
            // Amber того же дня: «Заведи отдельно Ториевое стекло с этой
            // плотностью» — то есть своим веществом, а НЕ поправкой плотности
            // у `Glass, plate`.
            //
            // Зачем. Ториевый диск Ø40 × 5 мм (съёмка `!AS80x80\калибровка
            // 08.09.2026\Th-232.xml`, кривая «Th медальон») стоял в геометрии
            // как `Glass, plate` 2.4 г/см³. Amber взвесила диск: **27.3 г** на
            // 6.283 см³, то есть **4.345 г/см³** — вдвое плотнее; а без тория
            // (Z = 90), лантана и бария в составе самопоглощение в пяти
            // миллиметрах на 70–95 кэВ (там 11 % всех отсчётов) занижено в
            // разы. С чужим веществом пробы матрица отклика этой сцены давала
            // модель ХУЖЕ, чем расчёт вовсе без матрицы (χ²/ndf 4.83 против
            // 2.77).
            //
            // ⚠ Состав — МОДЕЛЬ, как у `Soil` выше, и назвать её надо вслух.
            // Семейство взято опубликованное: лантан-бариевое ториевое
            // боратное оптическое стекло Морея (Corning), патент US 2,466,392
            // (1949) — набор окислов B₂O₃–La₂O₃–ThO₂–BaO–CaO, лантана и тория
            // «в примерно равных долях, каждого больше десяти процентов».
            // Именно эти три тяжёлых элемента и видны в спектре замером
            // `A280`: Ba Kα 31.82/32.19, La Kα 33.03/33.44 и Kα тория 90.17.
            //
            // ⛔ Доли ПОДОБРАНЫ под ИЗМЕРЕННУЮ плотность, а не взяты у примера
            // патента: пример (B₂O₃ 36 / ThO₂ 12 / La₂O₃ 12 / BaO 20 / CaO 20)
            // по правилу аддитивности объёмов даёт 3.08 г/см³ — на 29 % легче
            // взвешенного диска, то есть это стекло не оно. Принятые доли по
            // массе: B₂O₃ 17.4, La₂O₃ 30.3, BaO 30.3, ThO₂ 16.0, CaO 6.0 —
            // 4.349 г/см³ против измеренных 4.345 (0.09 %). Само правило
            // проверено на трёх стёклах этой же библиотеки: `Glass, plate`
            // 2.421 против 2.40, `Glass, borosilicate` 2.258 против 2.23,
            // `Glass, lead` 5.992 против 6.22.
            //
            // ⚠ Что осталось допущением: состав ИМЕННО ЭТОГО диска не
            // анализирован. Плотностью закреплена суммарная доля тяжёлых
            // окислов (76.6 % массы), а её раскладка между La, Ba и Th — из
            // семейства; на 70–95 кэВ μ/ρ у La и Ba близки, так что ошибка
            // раскладки стоит много меньше ошибки самой доли.
            fill("", "Ториевое стекло", 4.345,
                 "5:0.054040 8:0.232722 20:0.042882 56:0.271383 57:0.258363 "
                 + "90:0.140610");

            // Таблица веществ ЛСРМ (`materials.dat` их же GeometryMaster, 2008;
            // импорт 16.08.2026 — `tools/effmaker/import_lsrm_materials.py`).
            // Двадцать девять строк выше — НАШИ, выверенные руками, и таблица их
            // не трогает: у двух плотность отличается НАРОЧНО (`SiO2` 1.6 и
            // `CaCO3` 1.5 — насыпные, `M5`, против монолитных 2.32 и 2.8), а
            // «Glass, plate» стоит выше СВОИМ видом (`BeakerWall`) и здесь
            // пропускается по имени — состав и плотность у неё те же, что в
            // строке таблицы (`AMBER53`).
            //
            // Состав импортированных задан массовыми долями, а не формулой, и вид у
            // них `Other`: «куда годится» в файле ЛСРМ нет, а разложить 287
            // веществ по пяти видам можно было бы только угадыванием.
            HashSet<string> already = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (Entry entry in list)
            {
                already.Add(entry.Name);
            }

            foreach (string[] row in GeometryMaterialSeed.Rows)
            {
                if (already.Contains(row[0]))
                {
                    continue;
                }

                double density;
                if (!double.TryParse(row[2], NumberStyles.Float, CultureInfo.InvariantCulture, out density)
                    || !(density > 0.0))
                {
                    continue;
                }

                Entry imported = new Entry
                {
                    Abbr = "",
                    Name = row[0],
                    Formula = "",
                    Density = density,
                    Kind = MaterialKind.Other,
                };

                // Формула из файла кладётся ПОДПИСЬЮ, а не источником состава:
                // разбирать её нельзя (`(C2F4)n`, опечатка `H20` у воды).
                foreach (KeyValuePair<int, double> pair in GeometryMaterialSeed.Fractions(row[3]))
                {
                    imported.ElementFractions[pair.Key] = pair.Value;
                }

                if (imported.ElementFractions.Count > 0)
                {
                    list.Add(imported);
                }
            }

            return list;
        }

        /// <summary>
        /// Вещество засева СТРОКОЙ таблицы NIST/ЛСРМ (<see cref="GeometryMaterialSeed.Rows"/>):
        /// массовые доли и плотность — из строки <paramref name="rowName"/>, имя,
        /// сокращение и вид — свои (`AMBER53`). Так у «Air, dry» и стекла сосуда
        /// состав — тот же NIST, что у остальных 268 строк, а не формула,
        /// набранная рядом от руки: у формулы `N2 O1` не было аргона, а кварц
        /// стоял стеклом.
        ///
        /// Строки нет — отказ, а не пустое вещество: таблица генерируется
        /// вместе с кодом, и пропавшая строка — дефект сборки, который обязан
        /// быть виден на первом же обращении к библиотеке, а не молча дать
        /// воздуху пустой состав.
        /// </summary>
        static Entry Nist(string abbr, string name, string rowName, MaterialKind kind)
        {
            foreach (string[] row in GeometryMaterialSeed.Rows)
            {
                if (!string.Equals(row[0], rowName, StringComparison.Ordinal))
                {
                    continue;
                }

                double density;
                if (!double.TryParse(row[2], NumberStyles.Float, CultureInfo.InvariantCulture, out density)
                    || !(density > 0.0))
                {
                    break;
                }

                Entry entry = new Entry
                {
                    Abbr = abbr, Name = name, Formula = "", Density = density, Kind = kind,
                };

                foreach (KeyValuePair<int, double> pair in GeometryMaterialSeed.Fractions(row[3]))
                {
                    entry.ElementFractions[pair.Key] = pair.Value;
                }

                if (entry.ElementFractions.Count > 0)
                {
                    return entry;
                }

                break;
            }

            throw new InvalidOperationException(
                "в таблице веществ засева (GeometryMaterialSeed) нет строки «" + rowName + "»");
        }

        /// <summary>
        /// Сухой воздух ЗАСЕВА — «Air, dry» составом NIST «Air, dry (near sea
        /// level)», плотность 0.001205 г/см³. Это умолчание для мест, которые
        /// НЕ должны зависеть от библиотеки пользователя (её он правит):
        /// «пустое место» сосуда у писателя `.in` (`GeometryWriter.CarrySlot`),
        /// а с ним и клеймо матрицы, которое считается с того же текста. Для
        /// зазора геометрии умолчание другое — <see cref="GeometryModel.DefaultGapMaterial"/>,
        /// оно нарочно идёт через действующую библиотеку (`AMBER47`).
        ///
        /// Базу веществ не трогает: состав задан долями, атомные массы не нужны.
        /// </summary>
        public static GeometryMaterial SeedVacuum()
        {
            var vacuum = new GeometryMaterial { Name = "vacuum", Density = 1e-25 };
            vacuum.Fractions[1] = 1;
            return vacuum;
        }

        public static GeometryMaterial SeedAir()
        {
            Entry air = Nist("Air", "Air, dry", "Air, dry (near sea level)", MaterialKind.Source);
            return Make(air, air.Density, name => null);
        }

        /// <summary>Вещества, годные для этого места сцены.</summary>
        public static List<Entry> Of(MaterialKind kind)
        {
            List<Entry> list = new List<Entry>();
            foreach (Entry entry in All)
            {
                if (entry.Kind == kind)
                {
                    list.Add(entry);
                }
            }

            return list;
        }

        /// <summary>
        /// Строки списка веществ редактора геометрии для места этого вида: сначала СВОЙ вид, потом «прочие».
        ///
        /// Прочие — 268 веществ таблицы ЛСРМ (`materials.dat`), у которых
        /// назначения в файле нет. Разложить их по нашим пяти видам можно было
        /// бы только угадыванием — свинец это оправа или проба, стекло сосуд
        /// или образец, зависит от съёмки. Поэтому они идут ПОСЛЕ выверенного
        /// короткого списка, а не вместо него и не вместо выбора человека: и
        /// привычные вещества остаются сверху, и не спрятано ничего.
        ///
        /// (`AMBER332`) Один источник на всех: строки «Вещество пробы» редактора и список «вещество пробы из
        /// редактора» окна импорта GDML берут вещества отсюда, а не каждый свою копию.
        /// </summary>
        public static List<Entry> ForSlot(MaterialKind kind)
        {
            List<Entry> list = Of(kind);

            // (`AMBER282`) Стенка сосуда бывает и металлической — гильза колодца пробы
            // Amber алюминиевая (её слово 02.11.2026: «алюминий толщина 0.45 мм»). Металлы
            // библиотеки значатся у корпуса, а «прочие» таблицы ЛСРМ одноимённых строк не
            // несут (их место занято нашими), и выбрать алюминий стенке было нельзя вовсе.
            if (kind == MaterialKind.BeakerWall)
            {
                list.AddRange(Of(MaterialKind.Cladding));
            }

            if (kind != MaterialKind.Other)
            {
                list.AddRange(Of(MaterialKind.Other));
            }

            return list;
        }

        public static Entry ByName(string name)
        {
            foreach (Entry entry in All)
            {
                if (string.Equals(entry.Name, name, StringComparison.OrdinalIgnoreCase))
                {
                    return entry;
                }
            }

            return null;
        }

        /// <summary>
        /// Изменила ли правка библиотеки СОСТАВ вещества с этим именем — то
        /// есть касается ли она слота геометрии, в котором это вещество стоит.
        ///
        /// ⛔ Заведено против `A262`. `GeometryEditorPanel.EditMaterials` брал
        /// состав из библиотеки у ВСЕХ ПЯТИ слотов, а не у правленого, и «ОК» в
        /// редакторе веществ двигал клеймо сцены, ничего человеком не изменив:
        /// разница уровня ЗАПИСИ (`0.04196` в файле ЛСРМ против `0.0419585` в
        /// библиотеке) для отпечатка неотличима от настоящей правки состава.
        /// Измерено: у 17 сцен из 21 в `tools/effmaker/models` и
        /// `LSRM Geometries/Models`, где разных веществ нет вовсе.
        ///
        /// Сравнивается именно СОСТАВ, а не запись вещества целиком: плотность
        /// из библиотеки в слот не попадает, пока своя больше нуля (см.
        /// <see cref="Make(Entry,double)"/>), а вид, сокращение и подпись
        /// состава не меняют — считать их правкой значило бы вернуть тот же
        /// дефект через другую дверь.
        ///
        /// Вещество, пропавшее из библиотеки или в ней появившееся, считается
        /// изменённым: и то и другое — осознанное движение человека ровно по
        /// этому имени. Пропавшее при этом ничего не портит и без того —
        /// <see cref="Make(Entry,double)"/> взять состав неоткуда, и слот
        /// остаётся при своём.
        /// </summary>
        public static bool CompositionChanged(string name, List<Entry> before, List<Entry> after)
        {
            if (string.IsNullOrEmpty(name))
            {
                return false;
            }

            Dictionary<int, double> was = CompositionIn(name, before);
            Dictionary<int, double> now = CompositionIn(name, after);
            if (was == null && now == null)
            {
                return false;
            }

            if (was == null || now == null || was.Count != now.Count)
            {
                return true;
            }

            foreach (KeyValuePair<int, double> pair in was)
            {
                double value;
                if (!now.TryGetValue(pair.Key, out value) || value != pair.Value)
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// Состав вещества по имени В ЗАДАННОМ СНИМКЕ библиотеки; <c>null</c> —
        /// имени в снимке нет вовсе.
        ///
        /// ⚠ Смесь разбирается ВНУТРИ своего снимка, а не действующей
        /// библиотекой: составляющая могла измениться той же правкой, и взять
        /// её со стороны значило бы сличать снимок с полуснимком.
        /// </summary>
        static Dictionary<int, double> CompositionIn(string name, List<Entry> list)
        {
            if (list == null)
            {
                return null;
            }

            Func<string, Entry> lookup = delegate(string wanted)
            {
                foreach (Entry entry in list)
                {
                    if (entry != null
                        && string.Equals(entry.Name, wanted, StringComparison.OrdinalIgnoreCase))
                    {
                        return entry;
                    }
                }

                return null;
            };

            Entry found = lookup(name);
            return found == null ? null : Compose(found, lookup, new List<string>());
        }

        // Символы элементов больше не переписаны сюда списком: они есть в
        // `matdb.sqlite` (символы элементов), и второй список означал бы второй
        // источник правды. Сверено перед переносом: 92 символа в коде против
        // 119 в базе, расхождений ноль.
        public static int ZOf(string symbol)
        {
            return MaterialDatabase.ZOf(symbol);
        }

        public static string SymbolOf(int z)
        {
            return MaterialDatabase.SymbolOf(z);
        }

        /// <summary>
        /// Готовое вещество: массовые доли посчитаны из формулы (или сложены из
        /// смеси), плотность взята заданная — у одного и того же вещества она
        /// зависит от набивки, и правит её пользователь.
        /// </summary>
        /// <summary>
        /// Плотность СМЕСИ из плотностей её составляющих: объёмы складываются,
        /// то есть 1/ρ = Σ w_i/ρ_i при массовых долях w_i. Ложь — вывести
        /// нельзя, и тогда <paramref name="problem"/> говорит почему.
        ///
        /// Из ФОРМУЛЫ плотность не выводится вовсе, и делать вид, что выводится,
        /// нельзя: формула задаёт состав, а плотность — упаковку, для которой
        /// нужна кристаллическая структура или справочное значение. Поэтому
        /// метод работает только со смесью, у которой плотность каждой части
        /// уже известна.
        ///
        /// ⚠ Отдельно ловится смесь ГАЗА С ТВЁРДЫМ. Проверено на «Электроды
        /// WT-20» из поставки: вольфрам 0.98 + торий 0.01758 + кислород
        /// газообразный 0.00242 даёт **0.535 г/см³** вместо 18.92, потому что
        /// 0.24 % кислорода при ρ = 0.001332 занимают 97 % объёма. Кислород там
        /// связан в ThO₂ и газом не является: правильная запись — вольфрам 0.98
        /// плюс двуокись тория 0.02, и она даёт **18.94** против введённых
        /// Amber 18.92. То есть правило верное, а состав записан не тем.
        /// Молча выдать 0.535 было бы хуже отказа.
        /// </summary>
        public static bool TryDensityFromComponents(Entry entry, Func<string, Entry> lookup,
                                                    out double density, out string problem)
        {
            density = 0.0;
            problem = null;
            if (entry == null || entry.Components.Count == 0)
            {
                problem = Resources.GeometryMaterialsDensityNeedsMixture;
                return false;
            }

            double weightSum = 0.0;
            foreach (GeometryMaterialComponent component in entry.Components)
            {
                weightSum += UsableAmountOrZero(component.Weight);
            }

            if (!(weightSum > 0.0))
            {
                problem = Resources.GeometryMaterialsDensityNeedsMixture;
                return false;
            }

            double inverse = 0.0;
            double lightest = double.MaxValue;
            double heaviest = 0.0;
            string gassy = null;
            foreach (GeometryMaterialComponent component in entry.Components)
            {
                double weight = UsableAmountOrZero(component.Weight) / weightSum;
                if (weight <= 0.0)
                {
                    continue;
                }

                Entry part = lookup == null ? null : lookup(component.Material);
                if (part == null || !(part.Density > 0.0))
                {
                    problem = string.Format(CultureInfo.InvariantCulture,
                                            Resources.GeometryMaterialsDensityNoPart,
                                            component.Material);
                    return false;
                }

                inverse += weight / part.Density;
                if (part.Density < lightest)
                {
                    lightest = part.Density;
                    gassy = part.Name;
                }

                heaviest = Math.Max(heaviest, part.Density);
            }

            if (!(inverse > 0.0))
            {
                problem = Resources.GeometryMaterialsDensityNeedsMixture;
                return false;
            }

            // Газ вперемешку с конденсированным веществом — не смесь, а ошибка
            // записи состава. Смесь ОДНИХ газов (воздух) при этом считается
            // как считалась: условие требует обеих крайностей сразу.
            if (lightest < 0.05 && heaviest > 1.0)
            {
                problem = string.Format(CultureInfo.InvariantCulture,
                                        Resources.GeometryMaterialsDensityGasInSolid,
                                        gassy, lightest, 1.0 / inverse);
                return false;
            }

            density = 1.0 / inverse;
            return true;
        }

        public static GeometryMaterial Make(Entry entry, double density)
        {
            return Make(entry, density, ByName);
        }

        /// <summary>
        /// То же, но состав смеси ищется НЕ в сохранённой библиотеке, а там, где
        /// скажет вызывающий. Нужно редактору: он показывает состав вещества,
        /// которое ещё правят, и составляющие у него — из рабочего списка, а не
        /// из файла на диске.
        /// </summary>
        public static GeometryMaterial Make(Entry entry, double density, Func<string, Entry> lookup)
        {
            GeometryMaterial material = new GeometryMaterial
            {
                Name = entry.Name,
                Density = density > 0.0 ? density : entry.Density,
            };

            Dictionary<int, double> fractions = Compose(entry, lookup, new List<string>());
            foreach (KeyValuePair<int, double> pair in fractions)
            {
                material.Fractions[pair.Key] = pair.Value;
            }

            return material;
        }

        /// <summary>
        /// Массовые доли элементов: из формулы, а у смеси — сложением долей
        /// составляющих с их весами.
        ///
        /// <paramref name="chain"/> — имена веществ, которые уже разбираются
        /// СЕЙЧАС. Смесь, входящая сама в себя (хоть через три звена), иначе
        /// уводит расчёт в бесконечность; здесь такая составляющая просто
        /// пропускается, а редактор про кольцо говорит отдельно — молчаливо
        /// повисшая программа хуже отказа.
        /// </summary>
        static Dictionary<int, double> Compose(Entry entry, Func<string, Entry> lookup, List<string> chain)
        {
            Dictionary<int, double> result = new Dictionary<int, double>();
            if (entry == null)
            {
                return result;
            }

            // Прямые доли старше всего остального: если они есть, вещество ими и
            // описано, а формула рядом — только для глаз.
            if (entry.ElementFractions.Count > 0)
            {
                double weight = 0.0;
                foreach (KeyValuePair<int, double> pair in entry.ElementFractions)
                {
                    if (pair.Key > 0 && pair.Value > 0.0)
                    {
                        weight += pair.Value;
                    }
                }

                if (!(weight > 0.0))
                {
                    return result;
                }

                // Нормировка на всякий случай: у ЛСРМ суммы сходятся к единице
                // все 287, но библиотека правится человеком, и полагаться на
                // это нельзя.
                foreach (KeyValuePair<int, double> pair in entry.ElementFractions)
                {
                    if (pair.Key > 0 && pair.Value > 0.0)
                    {
                        result[pair.Key] = pair.Value / weight;
                    }
                }

                return result;
            }

            if (!entry.IsMixture)
            {
                // (`AMBER104`) Формула, которую обновление 24.09.2026 читает
                // иначе, чем читал прежний разбор, — отказ, а не выбор за
                // человека (<see cref="Entry.LegacyFormula"/>).
                if (IsLegacyFormula(entry))
                {
                    return result;
                }

                Dictionary<int, double> atoms = ParseFormula(entry.Formula);
                double total = 0.0;
                foreach (KeyValuePair<int, double> pair in atoms)
                {
                    double mass;
                    if (AttenuationData.AtomicMass.TryGetValue(pair.Key, out mass) && mass > 0.0)
                    {
                        total += pair.Value * mass;
                    }
                }

                if (!(total > 0.0))
                {
                    return result;
                }

                foreach (KeyValuePair<int, double> pair in atoms)
                {
                    double mass;
                    if (AttenuationData.AtomicMass.TryGetValue(pair.Key, out mass) && mass > 0.0)
                    {
                        result[pair.Key] = pair.Value * mass / total;
                    }
                }

                return result;
            }

            chain.Add(entry.Name ?? "");
            try
            {
                // Веса относительные — нормируются здесь. «50 и 50» и «1 и 1»
                // обязаны дать одно и то же.
                double weights = 0.0;
                // (`AMBER187`, G.4) Вес годен только конечный и положительный:
                // «Infinity» прежде проходил `> 0`, сумма весов становилась
                // бесконечной, и доли выходили NaN (∞/∞) — состав вещества
                // молча превращался в мусор. Редактор такой вес отвергает
                // (<see cref="IsUsableAmount"/>), а здесь он просто не участвует.
                foreach (GeometryMaterialComponent component in entry.Components)
                {
                    if (IsUsableAmount(component.Weight) && !InChain(chain, component.Material))
                    {
                        weights += component.Weight;
                    }
                }

                if (!(weights > 0.0))
                {
                    return result;
                }

                foreach (GeometryMaterialComponent component in entry.Components)
                {
                    if (!IsUsableAmount(component.Weight) || InChain(chain, component.Material))
                    {
                        continue;
                    }

                    Entry part = lookup != null ? lookup(component.Material) : null;
                    Dictionary<int, double> fractions = Compose(part, lookup, chain);
                    if (fractions.Count == 0)
                    {
                        result.Clear();
                        return result;
                    }

                    double share = component.Weight / weights;
                    foreach (KeyValuePair<int, double> pair in fractions)
                    {
                        double have;
                        result.TryGetValue(pair.Key, out have);
                        result[pair.Key] = have + share * pair.Value;
                    }
                }
            }
            finally
            {
                chain.RemoveAt(chain.Count - 1);
            }

            return result;
        }

        /// <summary>
        /// (`AMBER187`) Годно ли число как вес составляющей или плотность:
        /// конечное и строго положительное. NaN не проходит `&gt; 0` сам, а
        /// бесконечность проходит — её и ловит вторая половина условия.
        /// </summary>
        public static bool IsUsableAmount(double value)
        {
            return value > 0.0 && !double.IsInfinity(value);
        }

        static double UsableAmountOrZero(double value)
        {
            return IsUsableAmount(value) ? value : 0.0;
        }

        static bool InChain(List<string> chain, string name)
        {
            foreach (string item in chain)
            {
                if (string.Equals(item, name, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// Кольцо в составе: входит ли вещество само в себя через свои
        /// составляющие. Вызывает редактор перед сохранением — расчёт такую
        /// составляющую пропустит молча, и состав получится не тот, что виден.
        /// </summary>
        public static bool HasCycle(Entry entry, Func<string, Entry> lookup)
        {
            return HasCycle(entry, lookup, new List<string>());
        }

        static bool HasCycle(Entry entry, Func<string, Entry> lookup, List<string> chain)
        {
            if (entry == null || !entry.IsMixture)
            {
                return false;
            }

            if (InChain(chain, entry.Name))
            {
                return true;
            }

            chain.Add(entry.Name ?? "");
            try
            {
                foreach (GeometryMaterialComponent component in entry.Components)
                {
                    Entry part = lookup != null ? lookup(component.Material) : null;
                    if (part != null && HasCycle(part, lookup, chain))
                    {
                        return true;
                    }
                }
            }
            finally
            {
                chain.RemoveAt(chain.Count - 1);
            }

            return false;
        }

        /// <summary>
        /// «Bi4 Ge3 O12», «Bi4Ge3O12» -> {83:4, 32:3, 8:12}. Пустой словарь —
        /// формула не разобрана; словами причину даёт <see cref="FormulaProblem"/>.
        ///
        /// ⛔ (`AMBER96`, П150 24.09.2026) Разбор — по правилу химической
        /// формулы: символ = заглавная + строчные, за ним необязательное число,
        /// пробелы между частями не нужны; РЕГИСТР ЗНАЧИМ. Прежде часть резалась
        /// на «всё до первой цифры» и остаток, а неразобранный остаток молча
        /// становился единицей: «H2O» давал чистый водород (μ воды ×1.58 на
        /// 60 кэВ), «Bi4Ge3O12» — висмут, а «CO2» без регистра читался кобальтом.
        /// Любой неразобранный кусок — теперь отказ всей формулы, а не её часть:
        /// половина состава опаснее пустого. Записи засева и библиотек («Cs1 I1»)
        /// разбираются побитово как прежде (`GeometryEditorP150Probe`).
        ///
        /// ⛔ (`AMBER104`, П172 28.09.2026) ТОЧКА МЕЖДУ ЧАСТЯМИ — ЗНАК АДДУКТА
        /// (IUPAC Red Book 2005, IR-4.4.3.5, «·»): «C6H12O6.H2O», «NaCl.2H2O»,
        /// «CaSO4*2H2O», «CaSO4·2H2O» — вторая часть со своим множителем
        /// впереди. Прежде цифры и точка набирались одним числом, и
        /// «CaSO4.2H2O» молча давал CaSO5.2H2 (μ ×1.072 на 30 кэВ), «CuSO4.5H2O»
        /// — ×1.31, «Na2SO4.10H2O» — ×1.37. Точка МЕЖДУ ЦИФРАМИ остаётся
        /// дробной частью («Cd0.9Zn0.1Te1», «Si1.5 O3»), кроме записи вида
        /// «O4.2H2O», которая читается двояко — 4.2 атома или гидрат ·2H2O:
        /// ей отказ словами (<c>GeometryMaterialsErrorFormulaDot</c>) с
        /// подсказкой, как записать то и другое, а не выбор за человека.
        /// </summary>
        public static Dictionary<int, double> ParseFormula(string formula)
        {
            Dictionary<int, double> atoms;
            string bad;
            bool ambiguous;
            return TryParseFormula(formula, out atoms, out bad, out ambiguous) ? atoms : new Dictionary<int, double>();
        }

        /// <summary>Что не так с формулой, словами; null — формула годна.</summary>
        public static string FormulaProblem(string formula)
        {
            Dictionary<int, double> atoms;
            string bad;
            bool ambiguous;
            if (!TryParseFormula(formula, out atoms, out bad, out ambiguous))
            {
                return string.Format(CultureInfo.InvariantCulture,
                                     ambiguous ? Resources.GeometryMaterialsErrorFormulaDot
                                               : Resources.GeometryMaterialsErrorFormulaPart, bad);
            }

            return atoms.Count > 0 ? null : Resources.GeometryMaterialsErrorFormula;
        }

        static bool IsDigit(char c)
        {
            return c >= '0' && c <= '9';
        }

        /// <summary>Знак аддукта, не требующий разбора: «*», «·» и его типографские братья.</summary>
        static bool IsAdductSign(char c)
        {
            return c == '*' || c == '·' || c == '•' || c == '∙' || c == '⋅';
        }

        static bool TryParseFormula(string formula, out Dictionary<int, double> atoms, out string bad,
                                    out bool ambiguous)
        {
            atoms = new Dictionary<int, double>();
            bad = null;
            ambiguous = false;
            if (string.IsNullOrWhiteSpace(formula))
            {
                return true;
            }

            // (`AMBER104`) 1. Части аддукта. Точка режет, если по обе стороны
            // от неё НЕ цифры; между цифрами — это дробная часть числа, кроме
            // случая «n.m» + заглавная при n ≥ 1, который читается двояко.
            List<string> segments = new List<string>();
            List<char> signs = new List<char>();
            int start = 0;
            for (int i = 0; i < formula.Length; i++)
            {
                char c = formula[i];
                bool cut = IsAdductSign(c);
                if (c == '.')
                {
                    bool digitBefore = i > 0 && IsDigit(formula[i - 1]);
                    bool digitAfter = i + 1 < formula.Length && IsDigit(formula[i + 1]);
                    if (digitBefore && digitAfter)
                    {
                        int run = i;
                        while (run > 0 && IsDigit(formula[run - 1]))
                        {
                            run--;
                        }

                        int end = i + 1;
                        while (end < formula.Length && IsDigit(formula[end]))
                        {
                            end++;
                        }

                        bool zero = formula.Substring(run, i - run).TrimStart('0').Length == 0;
                        bool formulaFollows = end < formula.Length && formula[end] >= 'A' && formula[end] <= 'Z';
                        if (!zero && formulaFollows)
                        {
                            int from = run;
                            while (from > 0 && char.IsLetter(formula[from - 1]))
                            {
                                from--;
                            }

                            int to = end + 1;
                            while (to < formula.Length && formula[to] >= 'a' && formula[to] <= 'z')
                            {
                                to++;
                            }

                            bad = formula.Substring(from, to - from);
                            ambiguous = true;
                            return false;
                        }
                    }
                    else
                    {
                        cut = true;
                    }
                }

                if (cut)
                {
                    segments.Add(formula.Substring(start, i - start));
                    signs.Add(c);
                    start = i + 1;
                }
            }

            segments.Add(formula.Substring(start));

            // 2. Каждая часть — своя формула; у второй и дальше — множитель впереди.
            for (int k = 0; k < segments.Count; k++)
            {
                string segment = segments[k].Trim(' ', '\t');
                if (segment.Length == 0)
                {
                    // «H2O.», «.H2O», «H2O..H2O» — знак без части рядом.
                    bad = signs[k > 0 ? k - 1 : 0].ToString();
                    return false;
                }

                double multiplier = 1.0;
                if (k > 0 && IsDigit(segment[0]))
                {
                    int j = 0;
                    while (j < segment.Length && (IsDigit(segment[j]) || segment[j] == '.'))
                    {
                        j++;
                    }

                    string number = segment.Substring(0, j);
                    segment = segment.Substring(j).TrimStart(' ', '\t');
                    if (number[number.Length - 1] == '.' || segment.Length == 0
                        || !double.TryParse(number, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture,
                                            out multiplier)
                        || !(multiplier > 0.0))
                    {
                        bad = signs[k - 1] + number;
                        return false;
                    }
                }

                Dictionary<int, double> part;
                if (!TryParseSimple(segment, out part, out bad))
                {
                    return false;
                }

                foreach (KeyValuePair<int, double> pair in part)
                {
                    double have;
                    atoms.TryGetValue(pair.Key, out have);
                    atoms[pair.Key] = have + multiplier * pair.Value;
                }
            }

            return true;
        }

        /// <summary>Одна часть формулы, без знаков аддукта (правило `AMBER96`).</summary>
        static bool TryParseSimple(string formula, out Dictionary<int, double> atoms, out string bad)
        {
            atoms = new Dictionary<int, double>();
            bad = null;
            foreach (string part in formula.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries))
            {
                int i = 0;
                while (i < part.Length)
                {
                    int start = i;
                    if (part[i] < 'A' || part[i] > 'Z')
                    {
                        bad = part.Substring(start);
                        return false;
                    }

                    i++;
                    while (i < part.Length && part[i] >= 'a' && part[i] <= 'z')
                    {
                        i++;
                    }

                    string symbol = part.Substring(start, i - start);
                    int digits = i;
                    while (i < part.Length && (IsDigit(part[i]) || part[i] == '.'))
                    {
                        i++;
                    }

                    // Точка — только МЕЖДУ цифрами: концы числа проверены здесь,
                    // а точка перед буквой до сюда не доходит — она знак аддукта.
                    double count = 1.0;
                    int z = ZOf(symbol);
                    if (z <= 0 || !string.Equals(SymbolOf(z), symbol, StringComparison.Ordinal)
                        || (i > digits && (part[digits] == '.' || part[i - 1] == '.'))
                        || (i > digits && !double.TryParse(part.Substring(digits, i - digits),
                                                           NumberStyles.AllowDecimalPoint,
                                                           CultureInfo.InvariantCulture, out count)))
                    {
                        bad = part.Substring(start, i - start);
                        return false;
                    }

                    if (count > 0.0)
                    {
                        double have;
                        atoms.TryGetValue(z, out have);
                        atoms[z] = have + count;
                    }
                }
            }

            return true;
        }

        /// <summary>
        /// (`AMBER104`) Прежний разбор (до 24.09.2026, П150) — ТОЛЬКО для
        /// сравнения при чтении старого файла библиотеки: часть — «всё до
        /// первой цифры» и число, символ без учёта регистра. null — прежний
        /// разбор эту формулу и сам читал не целиком (кусок терялся молча), и
        /// тогда верить ему не в чем: «H2O» он читал водородом.
        /// </summary>
        static Dictionary<int, double> LegacyParse(string formula)
        {
            Dictionary<int, double> atoms = new Dictionary<int, double>();
            if (string.IsNullOrEmpty(formula))
            {
                return null;
            }

            foreach (string part in formula.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries))
            {
                int split = 0;
                while (split < part.Length && !char.IsDigit(part[split]))
                {
                    split++;
                }

                double count = 1.0;
                if (split < part.Length
                    && !double.TryParse(part.Substring(split), NumberStyles.Float, CultureInfo.InvariantCulture, out count))
                {
                    return null;
                }

                int z = ZOf(part.Substring(0, split));
                if (z <= 0)
                {
                    return null;
                }

                if (count > 0.0)
                {
                    double have;
                    atoms.TryGetValue(z, out have);
                    atoms[z] = have + count;
                }
            }

            return atoms.Count > 0 ? atoms : null;
        }

        /// <summary>
        /// (`AMBER104`) Прочёл бы прежний разбор эту формулу ЦЕЛИКОМ и иначе,
        /// чем нынешний: «CS1 I1» (Cs I → C S I), «NI1», «PB1», «SI1 O2», «CO2»
        /// (Co2 → C O2). Формулы, которые нынешний разбор отвергает, сюда не
        /// идут — у них отказ уже есть, свой.
        /// </summary>
        public static bool LegacyReadingDiffers(string formula)
        {
            Dictionary<int, double> old = LegacyParse(formula);
            Dictionary<int, double> now;
            string bad;
            bool ambiguous;
            if (old == null || !TryParseFormula(formula, out now, out bad, out ambiguous) || now.Count == 0)
            {
                return false;
            }

            if (old.Count != now.Count)
            {
                return true;
            }

            foreach (KeyValuePair<int, double> pair in old)
            {
                double other;
                if (!now.TryGetValue(pair.Key, out other) || other != pair.Value)
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>Помечена ли формула записи при чтении старого файла и не правлена ли с тех пор.</summary>
        static bool IsLegacyFormula(Entry entry)
        {
            return entry != null && entry.LegacyFormula != null && entry.ElementFractions.Count == 0
                && string.Equals(entry.LegacyFormula, entry.Formula ?? "", StringComparison.Ordinal);
        }

        /// <summary>
        /// (`AMBER104`) Словами: формула записи из старого файла читается
        /// после обновления иначе — оба прочтения названы. null — не помечена.
        /// </summary>
        public static string LegacyFormulaProblem(Entry entry)
        {
            if (!IsLegacyFormula(entry))
            {
                return null;
            }

            return string.Format(CultureInfo.InvariantCulture, Resources.GeometryMaterialsErrorFormulaCase,
                                 entry.Formula, Reading(LegacyParse(entry.Formula)),
                                 Reading(ParseFormula(entry.Formula)));
        }

        /// <summary>
        /// Атомы строкой «Cs1 I1» — в порядке, в каком разбор их встретил
        /// (словарь только пополнялся и перечисляется в порядке вставки).
        /// </summary>
        static string Reading(Dictionary<int, double> atoms)
        {
            if (atoms == null || atoms.Count == 0)
            {
                return "—";
            }

            StringBuilder text = new StringBuilder();
            foreach (int z in atoms.Keys)
            {
                if (text.Length > 0)
                {
                    text.Append(' ');
                }

                text.Append(SymbolOf(z)).Append(atoms[z].ToString("0.###", CultureInfo.InvariantCulture));
            }

            return text.ToString();
        }

        /// <summary>Состав одной строкой для показа рядом с выбором вещества.</summary>
        public static string Describe(GeometryMaterial material)
        {
            if (material == null || material.Fractions.Count == 0)
            {
                return "";
            }

            List<int> order = new List<int>(material.Fractions.Keys);
            order.Sort();
            StringBuilder text = new StringBuilder();
            foreach (int z in order)
            {
                if (text.Length > 0)
                {
                    text.Append(", ");
                }

                text.AppendFormat(CultureInfo.InvariantCulture, "{0} {1:F4}",
                                  SymbolOf(z), material.Fractions[z]);
            }

            return text.ToString();
        }
    }
}
