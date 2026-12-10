using BecquerelMonitor;
using BecquerelMonitor.EfficiencyMaker;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Xml;
using System.Xml.Serialization;

// B1, шаг 3: привязать посчитанное к спектрам понятной части.
//
// Зачем отдельный шаг. Геометрия и матрица, лежащие файлами рядом с корпусом,
// сами по себе не значат ничего: разбор берёт матрицу у `ResultData.Efficiency`
// по её Guid (`FsaAnalysisSession.cs:518` -> `ResponseMatrixStore.Load`), а
// кривую — оттуда же.
// Спектр без этой записи считается СТАРЫМ путём, и «понятная часть» осталась бы
// понятной только на бумаге. Это ровно та ошибка, которой в проекте уже есть
// имя: признак заведён, потребитель не написан.
//
// Что делается на каждую геометрию:
//
//   1. считается КРИВАЯ тем же расчётом, что и в приложении
//      (`EfficiencyCalculation.Run`, умолчания класса: 5–3000 кэВ, штатная
//      сетка, 200 тыс. историй на узел) — она нужна разбору наравне с матрицей.
//      ⚠ Нижняя граница была 40 кэВ и стала 5 (`E36`, 23.08.2026); проба
//      границ не задаёт, а берёт умолчания `EfficiencyCalculationOptions` и
//      печатает их строкой ниже — числа здесь для чтения, а не для сверки;
//   2. собирается `EfficiencyConfigData` с ПОСТОЯННЫМ Guid, выведенным из
//      имени геометрии. Постоянным, а не случайным, нарочно: Guid — это ключ,
//      по которому ищется файл матрицы, и случайный при каждом прогоне
//      оставлял бы сиротами все прежние `.rmx`;
//   3. матрица кладётся под этим Guid в `geometries/response/<guid>.rmx` —
//      каталог готов к тому, чтобы лечь в рабочий каталог прогона целиком;
//   4. запись вставляется в КАЖДЫЙ спектр этой геометрии.
//
// Вставка ХИРУРГИЧЕСКАЯ, а не круговоротом через `XmlSerializer`: файл спектра
// несёт то, чего у нашей модели нет (у `ResultData` пятнадцать свойств помечены
// `[XmlIgnore]`, а в файлах корпуса лежит ещё и то, что писал сборщик), и
// круговорот вычистил бы это молча. Поэтому документ читается `XmlDocument`,
// узел `<Efficiency>` вставляется на своё место по порядку свойств
// (`SampleInfo`, `DeviceConfigReference`, `ROIConfigReference`, **Efficiency**,
// `BackgroundSpectrumFile`, …), остальное не трогается.
//
//   corpuseffprobe [--dir=tools\CORPUS\corpus\geometries]
//                  [--spectra=tools\CORPUS\corpus\spectra] [--n=200000]
//                  [--only=<ключ геометрии>] [--dry] [--imp=0|1] [--allow-noisy] [--log]
//                  [--ecomp=0|1] [--bpath=0|1|2]
//
// `--ecomp=`, `--bpath=` (П44 13.09.2026, `N4`/`F11` (г), `M3`) — физика
// кривой ключами склада (умолчания с 14.09.2026 — `ecomp=1`, `bpath=2`, физика 18,
// П50); в клеймо кривой — `ecomp=1`, `bpath=N` только включёнными.
//
// ⛔ ПРИЗНАК РАЗБРОСА НА УЗЕЛ (`E29`, П41 13.09.2026). Кривая — Монте-Карло, и
// её узлы шумят; на полевой сцене («детектор на земле») при штатных 200 000
// историй узел нёс 26…56 % разброса и отдавался МОЛЧА (П18 §3.3). Проба
// печатает по каждой кривой сводку `EfficiencyCalculation.NodeSpread` (та же
// мерка, что в журнале расчёта приложения) и ШУМНУЮ кривую — медиана узлов
// выше `NodeSpreadWarnPercent` — в спектры НЕ ПИШЕТ, а прогон кончает кодом 1.
// `--allow-noisy` снимает отказ (только для замера, не для склада). `--log`
// печатает журнал расчёта приложения (`EfficiencyCalculation.Run` → `log`)
// как есть — те самые строки, что видит человек в окне «Посчитать из
// геометрии», включая сводку разброса и предупреждение о шумной кривой.
//
// ⛔ (`AMBER274`, Н6 критика `critpt30` 02.11.2026) Гвард «кривая свежая» судит ещё и
// ОТПЕЧАТОК ГЕОМЕТРИИ (`ResponseMatrix.GeometryFingerprint` — фотонная сцена со сдвигом
// точки `srcoff`), который проба теперь пишет в узел, как приложение; и свежая кривая
// больше не пропускает сцену целиком: `response\<guid>.rmx` сверяется с `<ключ>.rmx`
// побайтно и при расхождении заменяется — с отметкой в печати и итогом.
//
// `--imp=0|1` (`E29`) — важностный розыгрыш точки вылета на пути КРИВОЙ,
// ЯВНЫМ значением: оно сильнее автоматики в обе стороны. Без ключа — то, чем
// считает приложение (`EfficiencyCalculation.ImportanceSamplingFor`, П43,
// решение Amber 13.09.2026 «ВКЛ автоматически для полевых сцен
// (Ground/Borehole)»): полевая сцена — ВКЛ, клеймо кривой `imp=1`; сосуд и
// точка — умолчание склада (`ResponseMatrixOptions.ImportanceSampling`, ВЫКЛ
// по решению 10.09.2026), клеймо посимвольно прежнее. `--imp=0` на полевой
// сцене — абляция: кривая шумная, признак разброса обязан отказать.
class CorpusEffProbe
{
    // Порядок свойств ResultData, по которому XmlSerializer читает файл:
    // Efficiency стоит сразу за этими тремя. Список короткий нарочно — он
    // повторяет ровно ту часть объявления, до которой нам есть дело.
    static readonly string[] Before =
        { "DeviceConfigReference", "SampleInfo" };

    static int Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;
        Thread.CurrentThread.CurrentCulture = CultureInfo.InvariantCulture;

        string dir = Path.Combine("tools", "CORPUS", "corpus", "geometries");
        string spectraDir = Path.Combine("tools", "CORPUS", "corpus", "spectra");
        string only = null;
        bool dry = false;
        bool force = false;
        bool allowNoisy = false;
        bool echoLog = false;
        var options = new EfficiencyCalculationOptions();
        // Физика кривой — умолчания склада, как в приложении. `--imp=` — ЯВНОЕ
        // значение розыгрыша точки вылета (`E29`, П43): null — автоматика
        // пути кривой (полевая сцена ВКЛ, прочие — умолчание склада).
        var physics = new ResponseMatrixOptions();
        bool? importance = null;
        foreach (string a in args)
        {
            if (a.StartsWith("--dir=", StringComparison.Ordinal)) dir = a.Substring(6);
            else if (a.StartsWith("--spectra=", StringComparison.Ordinal)) spectraDir = a.Substring(10);
            else if (a.StartsWith("--n=", StringComparison.Ordinal))
                options.Histories = int.Parse(a.Substring(4), CultureInfo.InvariantCulture);
            else if (a.StartsWith("--only=", StringComparison.Ordinal)) only = a.Substring(7);
            else if (a.StartsWith("--imp=", StringComparison.Ordinal))
            {
                // Разбор строгий, как у `CorpusMatrixProbe.Flag` (`A77`): ровно
                // 0 и 1, всё прочее — отказ, а не «истина».
                string v = a.Substring(6);
                if (v != "0" && v != "1")
                {
                    Console.Error.WriteLine("⛔ ключ --imp= понимает только 0 и 1, а получил «" + v + "»");
                    return 2;
                }

                importance = v == "1";
            }
            else if (a.StartsWith("--ecomp=", StringComparison.Ordinal))
            {
                string v = a.Substring(8);
                if (v != "0" && v != "1")
                {
                    Console.Error.WriteLine("⛔ ключ --ecomp= понимает только 0 и 1, а получил «" + v + "»");
                    return 2;
                }

                physics.ElectronAnyMaterial = v == "1";
            }
            else if (a.StartsWith("--bpath=", StringComparison.Ordinal))
            {
                string v = a.Substring(8);
                if (v != "0" && v != "1" && v != "2")
                {
                    Console.Error.WriteLine("⛔ ключ --bpath= понимает только 0, 1 и 2, а получил «" + v + "»");
                    return 2;
                }

                physics.BremAlongPath = int.Parse(v, CultureInfo.InvariantCulture);
            }
            else if (a == "--allow-noisy") allowNoisy = true;
            else if (a == "--log") echoLog = true;
            else if (a == "--force") force = true;
            else if (a == "--dry") dry = true;
            else { Console.Error.WriteLine("неизвестный ключ: " + a); return 2; }
        }

        string indexPath = Path.Combine(dir, "index.csv");
        if (!File.Exists(indexPath))
        {
            Console.Error.WriteLine("нет описи " + indexPath + " — сначала corpusgeomprobe");
            return 2;
        }

        var byGeometry = new Dictionary<string, List<string>>();
        var order = new List<string>();
        string[] indexLines = File.ReadAllLines(indexPath);
        for (int i = 1; i < indexLines.Length; i++)
        {
            if (string.IsNullOrWhiteSpace(indexLines[i])) continue;
            string[] parts = indexLines[i].Split(',');
            if (parts.Length < 2 || string.IsNullOrWhiteSpace(parts[0]) || string.IsNullOrWhiteSpace(parts[1]))
            {
                Console.Error.WriteLine($"{indexPath}, строка {i + 1} — нужны ключ геометрии и имя спектра");
                return 2;
            }
            if (!byGeometry.ContainsKey(parts[0]))
            {
                byGeometry[parts[0]] = new List<string>();
                order.Add(parts[0]);
            }

            byGeometry[parts[0]].Add(parts[1]);
        }

        GlobalConfigManager.GetInstance();
        try
        {
            using (var pending = dry ? null : new AttachmentBatch(spectraDir))
            {
                return Run(dir, spectraDir, only, dry, force, allowNoisy, echoLog, options,
                           physics, importance, byGeometry, order, pending);
            }
        }
        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is XmlException)
        {
            Console.Error.WriteLine("Привязка прервана — " + ex.Message);
            return 1;
        }
    }

    static int Run(string dir, string spectraDir, string only, bool dry, bool force, bool allowNoisy, bool echoLog,
                   EfficiencyCalculationOptions options, ResponseMatrixOptions physics, bool? importance,
                   Dictionary<string, List<string>> byGeometry, List<string> order, AttachmentBatch pending)
    {
        string responseDir = Path.Combine(dir, "response");
        bool ok = true;
        int attached = 0;
        int skippedCurves = 0;
        int responseRefreshed = 0;   // (Н6 `critpt30`) старых `response\<guid>.rmx` при свежей кривой

        Console.WriteLine("Привязка кривой и матрицы к спектрам понятной части (B1)");
        Console.WriteLine("кривая: {0:F0}-{1:F0} кэВ, {2} историй на узел; розыгрыш точки вылета: {3};"
                          + " порог шумной кривой (медиана узлов от 40 кэВ, `AMBER128`) {4:F0} %",
                          options.MinEnergyKev, options.MaxEnergyKev, options.Histories,
                          importance.HasValue
                              ? (importance.Value
                                     ? "ВАЖНОСТНЫЙ ЯВНО (--imp=1, клеймо imp=1)"
                                     : "равномерный ЯВНО (--imp=0, на полевой сцене — абляция)")
                              : (physics.ImportanceSampling
                                     ? "автоматика (умолчание склада ВКЛ — важностный у всех)"
                                     : "автоматика (полевая сцена — важностный, клеймо imp=1; прочие — равномерный)"),
                          EfficiencyCalculation.NodeSpreadWarnPercent);
        Console.WriteLine();
        int noisyCurves = 0;

        // ⛔ Взятых В РАБОТУ, а не всех из описи. До 08.09.2026 итог считал
        // `order.Count - skippedCurves`, а `--only` отсекал соседей ДО
        // счётчика, и строка «геометрий: 44 — посчитано 44» стояла над
        // прогоном, тронувшим ОДНУ сцену. Число из неё читается как «пересчёт
        // всего склада», то есть три часа счёта, — а его не было.
        int taken = 0;

        foreach (string key in order)
        {
            // --only= держит пересчёт хирургическим: кривая — Монте-Карло, и
            // прогон «на все геометрии» ПЕРЕПИСАЛ бы уже привязанные кривые
            // понятной части свежим шумом — база уехала бы молча.
            if (only != null && key != only)
            {
                continue;
            }

            taken++;

            string geomPath = Path.Combine(dir, key + ".in");
            string matrixPath = Path.Combine(dir, key + ".rmx");
            Console.WriteLine("== {0} ==", key);
            if (!File.Exists(geomPath))
            {
                Console.WriteLine("   НЕТ ГЕОМЕТРИИ {0}", geomPath);
                ok = false;
                continue;
            }

            GeometryModel geometry = GeometryModel.Load(geomPath);
            string guid = StableGuid(key);

            // (`E29`, П43) Розыгрыш ЭТОЙ кривой — тем же правилом, что путь
            // кривой (`S37`): гвард пересчёта ниже сверяет клеймо с тем, что
            // кривая получила бы сейчас, а не с ключом прогона.
            bool curveImportance = EfficiencyCalculation.ImportanceSamplingFor(geometry, physics, importance);
            Console.WriteLine("   розыгрыш : {0}",
                              curveImportance
                                  ? (importance.HasValue
                                         ? "важностный (--imp=1)"
                                         : GeometryScenes.IsField(geometry)
                                               ? "важностный — полевая сцена, автоматика (клеймо imp=1)"
                                               : "важностный — умолчание склада")
                                  : (importance.HasValue
                                         ? (GeometryScenes.IsField(geometry)
                                                ? "равномерный (--imp=0 на полевой сцене — абляция)"
                                                : "равномерный (--imp=0)")
                                         : "равномерный"));

            // ГВАРД ГЛОБАЛЬНОГО ПЕРЕСЧЁТА (указание Amber 16.08.2026), пара к
            // такому же в `CorpusMatrixProbe`. Кривая — Монте-Карло, и считать
            // её заново, когда ни геометрия, ни физика не менялись, значит жечь
            // время (16.08 так ушло 35 минут) и рисковать сдвигом базы.
            //
            // Признак «готово» берётся из САМОГО узла в спектре: он хранит и
            // геометрию, которой посчитан, и клеймо (версия физики, число
            // историй, сетка). Сошлись обе — считать нечего. Поднимется версия
            // физики — не сойдётся сразу у всех, и пересчёт станет глобальным
            // сам, без ключа: ровно тот случай, ради которого глобальный и
            // нужен.
            string staleWhy = null;
            if (!force && CurveIsCurrent(spectraDir, byGeometry[key], geometry, guid, options,
                                         curveImportance, out staleWhy))
            {
                Console.WriteLine("   пропущена: клеймо, геометрия и её отпечаток сошлись у всех её спектров");
                // ⛔ (`AMBER274`, Н6 критика `critpt30` 02.11.2026) КРИВАЯ СВЕЖАЯ — НЕ ЗНАЧИТ
                // «МАТРИЦА В response СВЕЖАЯ». Прежде пропуск кривой пропускал сцену ЦЕЛИКОМ, и
                // матрица, пересчитанная после кривой (раздел электрона, откат Ф6), в
                // `response\<guid>.rmx` не доезжала — разбор читал старую молча. Теперь
                // `response` сверяется с `<ключ>.rmx` побайтно и при расхождении заменяется.
                if (!SyncResponse(matrixPath, responseDir, key, guid, pending, ref responseRefreshed))
                {
                    ok = false;
                }

                Console.WriteLine();
                skippedCurves++;
                continue;
            }

            if (!force && staleWhy != null)
            {
                Console.WriteLine("   пересчёт : {0}", staleWhy);
            }

            Action<string> log = null;
            if (echoLog)
            {
                log = line => Console.WriteLine("   | " + line);
            }
            EfficiencyFitResult result = EfficiencyCalculation.Run(geometry, options, log, null, physics,
                                                                   importance);
            if (!string.IsNullOrEmpty(result.Error))
            {
                Console.WriteLine("   РАСЧЁТ КРИВОЙ НЕ ПОШЁЛ: {0}", result.Error);
                ok = false;
                continue;
            }

            // (`E29`, П41) Разброс по узлам — той же меркой, что журнал
            // приложения; шумная кривая в спектры не пишется.
            EfficiencyNodeSpread spread = EfficiencyCalculation.NodeSpread(result.Curve, options.Histories);
            // (`AMBER128`, П164) медиана и счёт шумных — по рабочему диапазону
            // (от 40 кэВ), низкая полоса — отдельно; худший узел — по всей кривой.
            Console.WriteLine("   разброс  : медиана {0:F2} % (узлы от {8:F0} кэВ), худший узел {1:F2} % на {2:F1} кэВ"
                              + " (ESS {3:F0} из {4} историй), узлов выше {5:F0} %: {6} из {7}; ниже {8:F0} кэВ — медиана {9} (узлов {10})",
                              spread.MedianPercent, spread.WorstPercent, spread.WorstEnergy,
                              spread.WorstEss, options.Histories,
                              EfficiencyCalculation.NodeSpreadWarnPercent, spread.NoisyNodes, spread.Nodes,
                              spread.WorkFromKev,
                              spread.LowNodes > 0 ? spread.LowMedianPercent.ToString("F2", CultureInfo.InvariantCulture) + " %" : "—",
                              spread.LowNodes);
            if (spread.Noisy)
            {
                noisyCurves++;
                Console.WriteLine("   ⛔ КРИВАЯ ШУМНАЯ: типичный узел {0:F1} % при пороге {1:F0} %{2}",
                                  spread.MedianPercent, EfficiencyCalculation.NodeSpreadWarnPercent,
                                  allowNoisy ? " — записана по --allow-noisy" : " — НЕ ЗАПИСАНА");
                if (!allowNoisy)
                {
                    ok = false;
                    Console.WriteLine();
                    continue;
                }
            }

            var config = new EfficiencyConfigData(key)
            {
                Guid = guid,
                Origin = EfficiencyOrigin.Simulation,
                Geometry = geometry,
                Curve = result.Curve,
                ComputeStamp = result.ComputeStamp ?? "",
                // (`AMBER274`, Н6 `critpt30`) Отпечаток геометрии, ДЛЯ КОТОРОЙ кривая посчитана
                // (`ResponseMatrix.GeometryFingerprint`: фотонный текст сцены со строкой сдвига
                // точки `srcoff`) — как его пишет приложение (`EfficiencyCalculation.Run` →
                // `EfficiencyConfigData.GeometryFingerprint`). Без него гвард ниже не отличал
                // кривую до сдвига точки от кривой после: текст `.in` у них один.
                GeometryFingerprint = result.GeometryFingerprint ?? "",
                UseResponseMatrix = true,
            };

            Console.WriteLine("   guid     : {0}", guid);
            Console.WriteLine("   кривая   : {0} точек, клеймо {1}",
                              config.Curve.Count, config.ComputeStamp);

            if (File.Exists(matrixPath))
            {
                if (pending != null)
                {
                    Directory.CreateDirectory(responseDir);
                    string target = Path.Combine(responseDir, guid + ".rmx");
                    pending.StageMatrix(matrixPath, target, ExistingHash(target), Sha256(matrixPath));
                }

                Console.WriteLine("   матрица  : {0} -> response\\{1}.rmx", key + ".rmx", guid);
            }
            else
            {
                Console.WriteLine("   МАТРИЦЫ НЕТ ({0}) — сначала corpusmatrixprobe", matrixPath);
                ok = false;
            }

            string fragment = Serialize(config);
            foreach (string spectrum in byGeometry[key])
            {
                string path = Path.Combine(spectraDir, spectrum + ".xml");
                if (!File.Exists(path))
                {
                    Console.WriteLine("   НЕТ СПЕКТРА {0}", path);
                    ok = false;
                    continue;
                }

                int touched = dry ? Count(path) : Attach(path, fragment, pending);
                attached += touched;
                Console.WriteLine("   спектр   : {0} ({1} записей ResultData)", spectrum, touched);
            }

            Console.WriteLine();
        }

        if (ok && pending != null)
            pending.Publish();
        if (!ok && pending != null)
            Console.WriteLine("Подготовленные изменения не опубликованы");

        Console.WriteLine("геометрий в описи: {0}{1} — посчитано {2}, пропущено {3}"
                          + " (клеймо и геометрия сошлись); записей проставлено: {4}{5}",
                          order.Count,
                          only == null
                              ? ""
                              : string.Format(CultureInfo.InvariantCulture,
                                              ", взято по --only={0}: {1}", only, taken),
                          taken - skippedCurves, skippedCurves, attached,
                          dry ? " (--dry, ничего не записано)" : ok ? "" : " (запись отменена)");
        if (only != null && taken == 0)
        {
            // Опечатка в ключе не должна выглядеть как «всё уже сошлось»:
            // прогон, не тронувший ни одной сцены, обязан назвать себя.
            Console.WriteLine("НЕТ ТАКОЙ ГЕОМЕТРИИ: --only={0} не совпал ни с одним"
                              + " ключом описи", only);
            ok = false;
        }
        else if (skippedCurves == taken && taken > 0)
        {
            Console.WriteLine(responseRefreshed == 0
                                  ? "ничего не изменилось — пересчитывать было нечего"
                                  : "кривые пересчитывать было нечего");
        }

        if (responseRefreshed > 0)
        {
            // (Н6 `critpt30`) не молча: число замен печатается итогом
            Console.WriteLine("матриц в response при свежей кривой {0}: {1} (были старше `<ключ>.rmx`)",
                              dry ? "БЫЛО БЫ заменено (--dry)" : ok ? "заменено" : "подготовлено", responseRefreshed);
        }
        if (noisyCurves > 0)
        {
            Console.WriteLine("шумных кривых (медиана узлов выше {0:F0} %): {1}{2}",
                              EfficiencyCalculation.NodeSpreadWarnPercent, noisyCurves,
                              allowNoisy ? " (записаны по --allow-noisy)" : " — не записаны, код 1");
        }

        Console.WriteLine(ok ? "ВСЕ СОШЛИСЬ" : "ЕСТЬ НЕСОШЕДШИЕСЯ");
        return ok ? 0 : 1;
    }

    /// <summary>
    /// Guid, выведенный из имени геометрии: одно и то же имя даёт один и тот же
    /// Guid в любом прогоне. MD5 берётся не ради стойкости, а ради ста двадцати
    /// восьми бит — ровно столько в Guid.
    /// </summary>
    static string StableGuid(string key)
    {
        using (MD5 md5 = MD5.Create())
        {
            byte[] hash = md5.ComputeHash(Encoding.UTF8.GetBytes("corpus-efficiency:" + key));
            return new Guid(hash).ToString();
        }
    }

    /// <summary>
    /// Кривая геометрии уже посчитана И ровно из этого: у КАЖДОГО её спектра
    /// стоит узел с тем же guid, тем же клеймом расчёта и той же геометрией.
    ///
    /// Сверяется не «есть ли узел», а ЧЕМ он посчитан. Геометрия сравнивается
    /// отрисовкой тем же писателем, что кладёт её на диск, — так же, как это
    /// делает отпечаток матрицы; клеймо даёт версию физики и число историй.
    /// Хватает одного спектра без узла или с чужим, чтобы кривую пересчитать:
    /// «почти у всех» — это молчаливая дыра, а не готовность.
    /// </summary>
    static bool CurveIsCurrent(string spectraDir, List<string> spectra,
                               GeometryModel geometry, string guid,
                               EfficiencyCalculationOptions options, bool importance, out string why)
    {
        why = null;
        string want;
        try
        {
            want = GeometryWriter.Render(geometry);
        }
        catch (Exception)
        {
            why = "геометрия сцены не отрисовывается";
            return false;
        }

        // ⛔ (`AMBER274`, Н6 критика `critpt30` 02.11.2026) ОТПЕЧАТОК ГЕОМЕТРИИ — фотонный
        // текст сцены СО СТРОКОЙ СДВИГА ТОЧКИ В КАПСУЛЕ (`srcoff`, Ф6), тот же, что несёт
        // клеймо матрицы (`ResponseMatrix.GeometryFingerprint`). Текст `.in` (сверка ниже)
        // сдвига не несёт: он выводится кодом из капсулы, и при Ф6 и при его откате файл
        // сцены один — а кривая и матрица разные. Прежде гвард судил только текст `.in` и
        // клеймо, и кривая, посчитанная до сдвига (или до его отката), считалась свежей.
        string fingerprintWant = ResponseMatrix.GeometryFingerprint(geometry);
        bool sceneHasOffset = !string.IsNullOrEmpty(ResponseMatrix.GeometryFingerprintBeforeSourceOffset(geometry));

        string physWant = "phys=" + ResponseMatrix.PhysicsVersion.ToString(CultureInfo.InvariantCulture) + ";";
        string histWant = "hist=" + options.Histories.ToString(CultureInfo.InvariantCulture) + ";";

        foreach (string spectrum in spectra)
        {
            string path = Path.Combine(spectraDir, spectrum + ".xml");
            if (!File.Exists(path))
            {
                why = spectrum + ": спектра нет";
                return false;
            }

            EfficiencyConfigData have = ReadNode(path);
            if (have == null || have.Geometry == null)
            {
                why = spectrum + ": узла кривой нет";
                return false;
            }

            if (!string.Equals(have.Guid, guid, StringComparison.OrdinalIgnoreCase))
            {
                why = spectrum + ": guid кривой чужой";
                return false;
            }

            string stamp = have.ComputeStamp ?? "";
            if (stamp.IndexOf(physWant, StringComparison.Ordinal) < 0
                || stamp.IndexOf(histWant, StringComparison.Ordinal) < 0)
            {
                why = spectrum + ": клеймо другой физики или другого числа историй";
                return false;
            }

            // (`E29`) Розыгрыш точки вылета — в клейме `imp=1` только
            // включённым; кривая с другим розыгрышем — другая кривая.
            if ((stamp.IndexOf("imp=1", StringComparison.Ordinal) >= 0) != importance)
            {
                why = spectrum + ": другой розыгрыш точки вылета";
                return false;
            }

            // (`S208`, П216) Пик окном полной строки ±ПШПВ/2 — в клейме
            // `peps=fwhm` у геометрии с разрешением: кривая той же физики 26
            // без куска посчитана прежним определением пика и пересчитывается.
            if ((stamp.IndexOf(EfficiencyCalculation.PeakWindowStamp, StringComparison.Ordinal) >= 0)
                != EfficiencyCalculation.PeakWindowExpected(geometry))
            {
                why = spectrum + ": прежнее определение пика";
                return false;
            }

            // (`AMBER205`, П235) Сцена сосуда полной высоты — в клейме
            // `bmscene=1` там, где сцена другая: кривая прежней сцены стакана
            // или маринелли с запасом пересчитывается, прочие — нет.
            if ((stamp.IndexOf(EfficiencyCalculation.VesselStamp, StringComparison.Ordinal) >= 0)
                != EfficiencyCalculation.VesselStampExpected(geometry))
            {
                why = spectrum + ": прежняя сцена сосуда";
                return false;
            }

            try
            {
                if (!string.Equals(GeometryWriter.Render(have.Geometry), want, StringComparison.Ordinal))
                {
                    why = spectrum + ": геометрия в узле кривой не та, что у сцены";
                    return false;
                }
            }
            catch (Exception)
            {
                why = spectrum + ": геометрия в узле кривой не отрисовывается";
                return false;
            }

            // (Н6) Отпечаток при кривой записан — он обязан совпасть с нынешним. Не записан
            // (кривые этой пробы до 02.11.2026: она его не переносила) — кривая годна, только
            // если у сцены сдвига точки НЕТ: тогда отпечаток без сдвига и есть нынешний, и
            // сказать «кривая посчитана для другой сцены» нечем. Со сдвигом кривая без
            // отпечатка — не доказана, пересчёт.
            string fingerprintHave = have.GeometryFingerprint ?? "";
            if (fingerprintHave.Length > 0)
            {
                if (!string.Equals(fingerprintHave, fingerprintWant, StringComparison.Ordinal))
                {
                    why = string.Format(CultureInfo.InvariantCulture,
                                        "{0}: отпечаток геометрии при кривой {1}, у сцены {2} — кривая посчитана для другой фотонной сцены{3}",
                                        spectrum, fingerprintHave, fingerprintWant,
                                        string.Equals(fingerprintHave,
                                                      ResponseMatrix.GeometryFingerprintBeforeSourceOffset(geometry),
                                                      StringComparison.Ordinal)
                                            ? " (до сдвига точки в капсуле, Ф6)" : "");
                    return false;
                }
            }
            else if (sceneHasOffset)
            {
                why = spectrum + ": отпечатка геометрии при кривой нет, а у сцены есть сдвиг точки в капсуле (srcoff) — "
                      + "посчитана ли кривая с ним, не доказано";
                return false;
            }
        }

        if (spectra.Count == 0)
        {
            why = "у сцены нет спектров";
            return false;
        }

        return true;
    }

    /// <summary>
    /// (`AMBER274`, Н6 критика `critpt30`) Матрица разбора `response\&lt;guid&gt;.rmx` — побайтно
    /// `&lt;ключ&gt;.rmx` сцены. Нет её или она другая — заменяется копией (в `--dry` только
    /// называется) и считается в <paramref name="refreshed"/>; нет `&lt;ключ&gt;.rmx` — отказ
    /// (false), как у пути расчёта кривой.
    /// </summary>
    static bool SyncResponse(string matrixPath, string responseDir, string key, string guid, AttachmentBatch pending,
                             ref int refreshed)
    {
        if (!File.Exists(matrixPath))
        {
            Console.WriteLine("   МАТРИЦЫ НЕТ ({0}) — сначала corpusmatrixprobe", matrixPath);
            return false;
        }

        string target = Path.Combine(responseDir, guid + ".rmx");
        string have = ExistingHash(target);
        string want = Sha256(matrixPath);
        if (string.Equals(have, want, StringComparison.Ordinal))
        {
            Console.WriteLine("   матрица  : response\\{0}.rmx = {1}.rmx побайтно ({2})", guid, key, want.Substring(0, 12));
            return true;
        }

        refreshed++;
        Console.WriteLine("   ⚠ матрица: response\\{0}.rmx {1} — {2} копией {3}.rmx ({4})",
                          guid, have == null ? "НЕТ" : "СТАРАЯ (" + have.Substring(0, 12) + ")",
                          pending == null ? "БЫЛА БЫ заменена (--dry)" : "подготовлена", key, want.Substring(0, 12));
        if (pending != null)
        {
            Directory.CreateDirectory(responseDir);
            pending.StageMatrix(matrixPath, target, have, want);
        }

        return true;
    }

    static string Sha256(string path)
    {
        using (SHA256 sha = SHA256.Create())
        using (FileStream stream = File.OpenRead(path))
        {
            byte[] hash = sha.ComputeHash(stream);
            var hex = new StringBuilder(64);
            foreach (byte b in hash)
            {
                hex.Append(b.ToString("x2", CultureInfo.InvariantCulture));
            }

            return hex.ToString();
        }
    }

    static string ExistingHash(string path)
    {
        return File.Exists(path) ? Sha256(path) : null;
    }

    /// <summary>Узел `&lt;Efficiency&gt;` первой записи спектра; null, если его нет.</summary>
    static EfficiencyConfigData ReadNode(string path)
    {
        try
        {
            var document = new XmlDocument();
            document.Load(path);
            XmlNode node = document.SelectSingleNode("//ResultDataList/ResultData/Efficiency");
            if (node == null || node.SelectSingleNode("Guid") == null)
            {
                return null;
            }

            var serializer = new XmlSerializer(typeof(EfficiencyConfigData),
                                               new XmlRootAttribute("Efficiency"));
            using (var reader = new StringReader(node.OuterXml))
            {
                return (EfficiencyConfigData)serializer.Deserialize(reader);
            }
        }
        catch (Exception)
        {
            return null;
        }
    }

    static string Serialize(EfficiencyConfigData config)
    {
        var serializer = new XmlSerializer(typeof(EfficiencyConfigData),
                                           new XmlRootAttribute("Efficiency"));
        var namespaces = new XmlSerializerNamespaces();
        namespaces.Add("", "");
        var settings = new XmlWriterSettings { OmitXmlDeclaration = true, Indent = true };
        var text = new StringBuilder();
        using (XmlWriter writer = XmlWriter.Create(text, settings))
        {
            serializer.Serialize(writer, config, namespaces);
        }

        return text.ToString();
    }

    static int Count(string path)
    {
        var document = new XmlDocument();
        document.Load(path);
        return document.SelectNodes("//ResultDataList/ResultData").Count;
    }

    static int Attach(string path, string fragment, AttachmentBatch pending)
    {
        string before = Sha256(path);
        var document = new XmlDocument { PreserveWhitespace = true };
        document.Load(path);
        var holder = new XmlDocument();
        holder.LoadXml(fragment);
        if (holder.DocumentElement.Name != "Efficiency")
            throw new IOException("Ожидался узел Efficiency для " + path);
        int touched = 0;
        foreach (XmlNode data in document.SelectNodes("//ResultDataList/ResultData"))
        {
            XmlNode node = document.ImportNode(holder.DocumentElement, true);

            XmlNode existing = data["Efficiency"];
            if (existing != null)
            {
                data.ReplaceChild(node, existing);
            }
            else
            {
                XmlNode after = null;
                foreach (string name in Before)
                {
                    after = data[name];
                    if (after != null) break;
                }

                if (after != null) data.InsertAfter(node, after);
                else data.PrependChild(node);
            }

            touched++;
        }

        if (touched == 0)
            throw new IOException("В спектре нет записей ResultData — " + path);
        pending.Stage(path, before, document.Save, staged =>
        {
            var check = new XmlDocument { PreserveWhitespace = true };
            check.Load(staged);
            if (check.DocumentElement.OuterXml != document.DocumentElement.OuterXml)
                throw new IOException("Перечитанный спектр отличается от подготовленного — " + path);
        });
        return touched;
    }

    // Все выходы подготавливаются до первой замены. Журнал и резервные копии
    // остаются доступными при прерывании между заменами.
    sealed class AttachmentBatch : IDisposable
    {
        sealed class Change
        {
            internal string Target, Prepared, Backup, PreviousHash;
            internal bool Published;
        }

        readonly string journal;
        readonly List<Change> changes = new List<Change>();
        readonly HashSet<string> targets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        bool preserveRecovery;

        internal AttachmentBatch(string spectraDir)
        {
            journal = Path.Combine(Path.GetFullPath(spectraDir), ".corpuseff-attach.pending");
            if (File.Exists(journal))
                throw new IOException("Обнаружена прерванная привязка. Проверьте журнал " + journal);
        }

        internal void Stage(string target, string previousHash, Action<Stream> write, Action<string> validate)
        {
            target = Path.GetFullPath(target);
            if (!targets.Add(target))
                throw new IOException("Выход объявлен дважды — " + target);
            string temporary = Path.Combine(Path.GetDirectoryName(target), Guid.NewGuid().ToString("N"));
            var change = new Change
            {
                Target = target, Prepared = temporary + ".new", Backup = temporary + ".bak", PreviousHash = previousHash,
            };
            using (var stream = new FileStream(change.Prepared, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                changes.Add(change);
                write(stream);
                stream.Flush(true);
            }
            validate(change.Prepared);
        }

        internal void StageMatrix(string source, string target, string previousHash, string sourceHash)
        {
            Stage(target, previousHash, stream =>
            {
                using (var input = File.OpenRead(source))
                    input.CopyTo(stream);
            }, staged =>
            {
                if (Sha256(staged) != sourceHash)
                    throw new IOException("Копия матрицы отличается от источника — " + source);
            });
        }

        internal void Publish()
        {
            if (changes.Count == 0) return;
            WriteJournal();

            try
            {
                foreach (Change change in changes)
                {
                    if (ExistingHash(change.Target) != change.PreviousHash)
                        throw new IOException("Выход изменился после подготовки — " + change.Target);
                }
                foreach (Change change in changes)
                {
                    if (change.PreviousHash != null)
                        File.Replace(change.Prepared, change.Target, change.Backup);
                    else
                        File.Move(change.Prepared, change.Target);
                    change.Published = true;
                }
            }
            catch
            {
                for (int i = changes.Count - 1; i >= 0; i--)
                {
                    Change change = changes[i];
                    try
                    {
                        if (File.Exists(change.Backup))
                        {
                            if (File.Exists(change.Target))
                                File.Replace(change.Backup, change.Target, null);
                            else
                                File.Move(change.Backup, change.Target);
                        }
                        else if (change.Published && change.PreviousHash == null)
                            File.Delete(change.Target);
                        else if (change.Published)
                            throw new IOException("Резервная копия отсутствует — " + change.Backup);
                    }
                    catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                    {
                        preserveRecovery = true;
                        Console.Error.WriteLine("Откат не завершён, см. " + journal + " — " + ex.Message);
                    }
                }
                if (!preserveRecovery)
                    RemoveJournalAfterFailure();
                throw;
            }
            preserveRecovery = true;
            File.Delete(journal);
            preserveRecovery = false;
        }

        void WriteJournal()
        {
            bool created = false;
            try
            {
                using (var stream = new FileStream(journal, FileMode.CreateNew, FileAccess.Write, FileShare.Read))
                {
                    created = true;
                    using (var writer = new StreamWriter(stream, new UTF8Encoding(false)))
                    {
                        foreach (Change change in changes)
                            writer.WriteLine($"{change.Target}\t{change.Prepared}\t{change.Backup}\t{change.PreviousHash ?? "new"}");
                        writer.Flush();
                        stream.Flush(true);
                    }
                }
            }
            catch
            {
                if (created)
                    RemoveJournalAfterFailure();
                throw;
            }
        }

        void RemoveJournalAfterFailure()
        {
            try { File.Delete(journal); }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                preserveRecovery = true;
                Console.Error.WriteLine("Журнал остался — " + ex.Message);
            }
        }

        public void Dispose()
        {
            if (preserveRecovery) return;
            foreach (Change change in changes)
            {
                DeleteTemporary(change.Prepared);
                DeleteTemporary(change.Backup);
            }
        }

        static void DeleteTemporary(string path)
        {
            try { File.Delete(path); }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                Console.Error.WriteLine("Временный файл остался — " + ex.Message);
            }
        }
    }
}
