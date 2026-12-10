﻿using BecquerelMonitor;
using BecquerelMonitor.EfficiencyMaker;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;

// B1, шаг 2: матрица отклика НА КАЖДУЮ геометрию понятной части корпуса.
//
// Матрица считается из геометрии и своя на каждую: измерено, что один кристалл
// в трёх расположениях источника даёт долю пика 0.848 / 0.822 / 0.815 и до
// четверти разброса в континууме. Поэтому девять геометрий, построенных
// `CorpusGeomProbe`, — это девять матриц, а не одна.
//
// Настройки — УМОЛЧАНИЯ `ResponseMatrixOptions` (5–3000 кэВ, 140 узлов, бин
// 2 кэВ, 3 млн историй, останов по шуму 3 %, вся физика включена). Здесь они
// не переписываются нарочно: матрица корпуса обязана быть такой же, какую
// получит человек, нажавший «посчитать» в приложении.
//
// ⚠ ЧИСЛА ВЫШЕ — СПРАВКА, А НЕ ИСТОЧНИК: проба не задаёт ни одного из них, она
// берёт `new ResponseMatrixOptions()`. Спрашивать умолчание надо ТАМ
// (`ResponseMatrix.cs`, поля `MinEnergyKev`/`NodeCount`/`Histories`), а не
// здесь. Цена привычки читать комментарий как код измерена 05.09.2026 (`S132`):
// решение Amber «пересчитать все 44 матрицы под 3 млн историй» было принято по
// строке этого комментария, где стояло «300 тыс.», — а код к тому времени три
// дня как считал 3 млн, и склад уже был пересчитан 03.09.2026.
//
// Печатается по каждой: клеймо, время на часах и ЦП, мкс на историю, счётчики
// обхода (T43) и ВЗВЕШЕННАЯ ошибка континуума (T15) — та, по которой форма
// предупреждает о шуме. Порог там 5 %. ⚠ Доля пика на 662 кэВ НЕ печатается
// (шапка обещала её до 13.09.2026, а блока такого не было — П37): пик и сумму
// узла читать `MatrixDiffProbe` (медиана/худший) или
// `handover/p37-store/rmx_nodes.py` (заданные узлы двух файлов рядом).
//
//   corpusmatrixprobe [--dir=tools\CORPUS\corpus\geometries] [--only=<ключ>]
//                     [--n=3000000] [--nodes=140] [--bin=2] [--threads=N] [--force]
//                     [--pairth=1] [--positron=1] [--posoffset=0] [--rayl2=1]
//                     [--cone=1] [--peakw=1] [--peakb=1] [--xrkl=1] [--kdip=1] [--eta=0.33]
//                     [--lbin=1] [--pkch=1] [--lys=1|2] [--etr=1] [--imp=1]
//                     [--ecomp=1] [--bpath=0|1|2] [--eltr=1] [--elmix=1] [--lbrem=1] [--lbang=0|1] [--estr=0|1] [--emix=0|1] [--mott=0|1]
//                     [--eref=0|1] [--dpwa=0|1] [--ckv=0|1]
//                     [--xray=0] [--coh=0] [--brem=0] [--bremsb=0]
//                     [--gpu | --gpu=<dll>] [--gpu-check=N [--gpu-branch=0,1] [--gpu-node=i,j]]
//                     [--crystal-own=1]
//
// `--crystal-own=1` (`AMBER274`, полоса `a274m` 14.11.2026) — РАЗДЕЛ СЛОЯ СОБСТВЕННОЙ АКТИВНОСТИ
// КРИСТАЛЛА (`CWNA`) в файл матрицы сцен с лантаном, церием или лютецием в кристалле (класс
// `CrystalLayer` в конце файла). Сцена с годной матрицей НЕ пересчитывается: раздел дописывается
// к готовому файлу, остальное остаётся побайтно прежним (сверка sha256 на месте). Счёт — ЦП,
// секунды на сцену; GPU не нужен. Раздел не собран — код 4. Без ключа проба раздел не пишет и
// не трогает; разбор берёт его только при `CorpusFsaProbe --crystal-own=1` (слой ВЫКЛ умолчанием).
// Рецепт слоя — прибора сцены (`<Efficiency>` её спектров по `index.csv`: источник QF альф, форма
// групп), как у разбора `FsaMatrixBinding.BindDevice` (`З2` критика `crit274f`, полоса `a274w`).
//
// ⚡ `--gpu` (`AMBER160`, П221; решения Amber 02.10.2026 «float + статистика
// (Рекомендую)» и «Только оснастка (Рекомендую)») — УЗЛЫ матрицы на GPU:
// `tools\effmaker\gpu\bin\rmgpu_f.dll` (float, Philox), κ пар — прежним кодом на ЦП.
// Только плоский счёт (`--target=0`): останов по шуму GPU-путь не повторяет и
// отказывает. `--gpu-check=N` — ступень 1 приёмки: на узлах `--gpu-node` (умолчание
// — четыре по сетке) CPU и GPU (`rmgpu.dll`, double, тот же xorshift64*) гонят одни и
// те же N историй ветвей `--gpu-branch` и сравниваются поштучно; матрицы не пишутся.
// Устройство порта — `tools\effmaker\gpu\README.md`, исполнитель — `GpuMatrixRun.cs`.
//
// `--lbrem=1` (`M13`, вторая половина, П106 19.09.2026) — ТОРМОЗНОЕ ЭЛЕКТРОНА В
// СЛОЯХ ОБВЯЗКИ ПО ХОДУ ПЕРЕНОСА (только под `eltr=1`): кванты тонкой мишени
// вещества текущего слоя на шагах переноса, направление по электрону (Цай);
// толстые мишени в точке рождения (`OutsideBremsstrahlung`) и в точке выхода
// (`LayerBremsstrahlung`) у ведомых электронов не разыгрываются. Входит в
// клеймо (`lbrem=1`), хвост `LBRM`. ✅ ВКЛ умолчанием с 19.09.2026 — физика 21
// (П107: единый счёт склада 49 сцен, база `out_rev31_*`; решение Amber 19.09.2026
// по приёмке П106, дословно: «ВКЛ сейчас, единый счёт ночью»; арбитр: тормозное
// электронов обвязки толстой мишенью у нас ×2.19 Geant4 в 0–50 кэВ RC103 при
// 2614). `--lbrem=0` — плечо «как физика 20»: тело побитово = склад rev30.
//
// `--lbang=1` (`M13`, остаток «0.73 квантов на электрон», П111 19.09.2026) —
// НАПРАВЛЕНИЕ КВАНТА ТОРМОЗНОГО В СЛОЯХ ОБВЯЗКИ по 2BS Коха—Моца (как
// `G4Generator2BS` у арбитра option4) вместо модифицированного Цая; только под
// `lbrem=1`, в кристалле (`bpath=2`) не трогается. Входит в клеймо (`lbang=1`),
// хвост `LBAN`. ✅ ВКЛ умолчанием с 19–21.09.2026 — физика 22 (П114: единый
// счёт склада 49 сцен, база `out_rev32_*`; решение Amber 19.09.2026 по приёмке
// П111, дословно: «ВКЛ единым счётом ночью»; стенд пластин П111: доля квантов
// назад у Цая ×0.6…0.75 от арбитра, плечо тормозного обвязки 0.87 → 0.91 ± 0.07).
// `--lbang=0` — плечо «как физика 21»: тело побитово = склад rev31.
//
// `--elmix=1` (`M13`, П100 18.09.2026) — СМЕШАННАЯ СХЕМА УПРУГОГО РАССЕЯНИЯ В
// СЛОЯХ ОБВЯЗКИ (только под `eltr=1`): жёсткие столкновения выше 20° — по
// одному по экранированному Резерфорду с поправкой Мотта, мягкие — шарниром
// с шириной из транспортного сечения ниже отсечки; в кристалле не трогается.
// Входит в клеймо (`elmix=1`), хвост `ELMX`. ✅ ВКЛ умолчанием с 19.09.2026 —
// физика 20 (П103: единый счёт склада 49 сцен, база `out_rev30_*`; решение
// Amber 18.09.2026 по приёмке П100, дословно: «ВКЛ сейчас, единый счёт ночью»);
// `--elmix=0` — абляция «как физика 19»: тело побитово = склад rev29, клеймо
// отличается только `phys=`.
//
// `--eltr=1` (`AMBER44` + правка заноса `M12`, П94 17.09.2026; решения Amber
// 15.09.2026 «Перенос в слоях обвязки» и 17.09.2026 «Одной полосой с AMBER44»)
// — ПЕРЕНОС ЭЛЕКТРОНА В СЛОЯХ ОБВЯЗКИ: вылетевший из кристалла электрон
// ведётся в слоях (ESTAR слоя, Хайленд, переходы между слоями) и может
// вернуться; занос рождённого в слое — тем же переносом с направлением по
// процессу, дошедший — в перенос по кристаллу вместо куска без переноса.
// Входит в клеймо (`eltr=1`), хвост `ELTR`. ✅ ВКЛ умолчанием с 18.09.2026 —
// физика 19 (П97: единый счёт склада 46 сцен, база `out_rev28_*`; решение
// Amber 17.09.2026 «ВКЛ сейчас, единый счёт ночью»); `--eltr=0` — абляция
// «как физика 18» (тело побайтно = склад физики 18, клеймо только `phys=`).
//
// `--ecomp=1` (`N4`/`F11` (г), П44 13.09.2026) — ЭЛЕКТРОН В ПРОИЗВОЛЬНОМ
// ВЕЩЕСТВЕ: пробег заносимого электрона по составу слоя (ESTAR из `matdb`, а
// не вода), тормозное электронов, рождённых в пробе/оправе/стенке, по
// сечениям их вещества (до П44 не считалось вовсе), кривая света LaBr₃/CeBr₃
// из тормозной по составу. `--bpath=N` (`M3`) — тормозное ВДОЛЬ ПУТИ
// переноса (1 — изотропно, 2 — по электрону, Цай) вместо точки рождения;
// требует `etr=1`. С 14.09.2026 — умолчания класса (`ecomp=1`, `bpath=2`),
// физика 18, единым счётом склада (П50; решение Amber 13.09.2026 «ecomp=1 +
// bpath=2»); ключи `--ecomp=0 --bpath=0` — рычаги абляции, матрица без них
// честно другая по клейму.
//
// `--imp=1` (`E29`, решение Amber 10.09.2026 «Ключом, ВЫКЛ по умолчанию,
// только полевым», П41) — ВАЖНОСТНЫЙ розыгрыш точки вылета у объёмной пробы
// (цилиндр/маринелли, то есть и полевые сцены `Ground`/`Borehole`): точка из
// `exp(−μd)/s²` с весом-компенсацией, ожидание прежнее, дисперсия — у
// «детектора на земле» на три порядка меньше. Умолчанием ВЫКЛ; включённый
// входит в клеймо (`imp=1`), меняет поток случайных чисел и в склад не ляжет.
//
// ⛔ `--lbin=1`, `--pkch=1`, `--lys=2`, `--etr=1`, `--positron=1`,
// `--posoffset=1`, `--rayl2=1` — С 13.09.2026 УМОЛЧАНИЯ КЛАССА
// (`ResponseMatrixOptions`), ФИЗИКА 17, включённые ОДНИМ единым счётом склада
// (П37, ночь 13.09.2026; семь решений Amber 12.09.2026: по `A267`/`A306`/`M9`
// «в СЛЕДУЮЩИЙ единый счёт склада», по `A72` «Вести электрон переносом», по
// `S126`/`S127` «Оба ВКЛ в единый счёт, rayl2 только с pkch=1»). До того все
// были ключами ВЫКЛ (П23, П27, П30) с измеренной побитовостью при ВЫКЛ. Ключи
// оставлены как рычаги АБЛЯЦИИ (`--lbin=0` … `--rayl2=0`): матрица без любого
// из них честно другая по клейму (`lbin=1`, `pkch=1`, `lys=N`, `etr=1`,
// `e+tr=1;e+off=N`, `rayl2=1` пишутся ВКЛЮЧЁННЫМИ) и в склад не ляжет.
// ⚠ `--rayl2=1` при `--pkch=0` — не физика, а переразметка (до 14 % ФЭП в
// `compton`, П30 §9.2); `--lys=2` без таблицы `coster_kronig` в `matdb`
// отказывает на первом узле, а не откатывается.
//
// `--etr=1` (`A72`) — электрон ведётся ПЕРЕНОСОМ по кристаллу (направление
// рождения по процессу, шаг по пробегу, многократное рассеяние, вылет по
// грани) вместо эффективной глубины; цена по времени узла ×1.00…1.18, а не
// «разы» (П27 §5, ранний выход по ближайшей грани), выигрыш — пик 1461 кэВ
// мелких кристаллов и полосы 0–25 / 50–100 %E против Geant4 (П27 §3).
//
// `--lbin=1` (`A267`) — свет истории в бин её ВЕСА (`ScoreLight` → `BinOf`):
// якорь световой шкалы перестаёт пилить по узлам (до +2.70 % на 32.993 кэВ).
// `--pkch=1` (`A306`) — канал `Peak` принимает рассеявшуюся до кристалла
// историю, чей суммарный недобор в допуске (4.14 % бина на 32.194 кэВ
// лежало в `compton`); сумма строки та же.
// `--lys=1` (`M9`) — ω_L1/L2/L3 из поставки xraylib (`fluorescence_yield`) и
// переходы Костера—Кронига f12/f13/f23 по EADL; `--lys=2` — и переходы из
// xraylib (таблица `coster_kronig`, без неё отказ).
//
// `--peakw=1` (`E34`) — допуск пика сборщика из геометрии вместо нуля; тоже
// выключен умолчанием и тоже входит в клеймо.
//
// ⛔ `--peakb=1`, `--xrkl=1`, `--kdip=1` — С 12.09.2026 УМОЛЧАНИЯ КЛАССА
// (`ResponseMatrixOptions`), включённые тем же движением, каким посчитан склад
// (П20, ночь 12.09.2026, решение Amber «Запустить сейчас, на ночь»: 44 сцены,
// 472.7 мин; П21/П21б перенесла его в `corpus/geometries`). Ключи оставлены
// как рычаги АБЛЯЦИИ (`--peakb=0`, `--xrkl=0`, `--kdip=0`) — матрица без них
// честно другая по клейму и в склад не ляжет. `--eta=` умолчанием 0 —
// табличное η (решение Amber 11.09.2026 «Оставить 0.33»; с П200 01.10.2026 табличное —
// 0.412 у NaI:Tl и 0.398 у CsI:Tl, AMBER152, решение Amber 01.10.2026 «Разрешаю писать агенту»).
//
// `--peakb=1` (`AMBER16`, решение Amber 11.09.2026 «Допуск по БИНУ, а не по
// ПШПВ») — допуск пика равен ПОЛУБИНУ сетки. Старше него только
// `--peakw=1`. Входит в клеймо (`peakb=1`).
//
// `--xrkl=1` (`AMBER16` п. 1, решение Amber 11.09.2026 «Развести K и L
// отдельными каналами») — L-вылет рентгена уходит в свой ШЕСТОЙ канал, а № 3
// держит только K. Входит в клеймо (`xrkl=1`).
//
// `--kdip=1` (`F11` (а), П17) — K-провал кривой света, обе половины; входит в
// клеймо (`kdip=N`).
//
// Четыре перед ними — рычаги физики 02.09.2026 (`S130`); умолчанием все
// выключены, включённый входит в клеймо и честно гонит матрицу в пересчёт.
//
// ⛔ ПОСЛЕДНИЕ ПЯТЬ ЗАВЕДЕНЫ 06.09.2026 СВОДКОЙ `T242`, и завелись они потому,
// что сводка их НЕДОСЧИТАЛАСЬ. `BinKev`, `XrayEscape`, `CoherentPassesThrough`,
// `Bremsstrahlung` и `BremFromData` объявлены в `ResponseMatrixOptions`, входят
// в клеймо и сохраняются в файл матрицы — а сдвинуть их было НЕЧЕМ: ни ключа
// пробы, ни поля формы (у `BinKev` поле формы есть, ключа не было). То есть
// абляция четырёх ключей физики была невыполнима, как были невыполнимы замеры
// `S125`–`S127` до `S130`. Умолчания не тронуты, клеймо прежнее: ключ, оставленный
// в покое, не меняет ни бита.
class CorpusMatrixProbe
{
    /// <summary>
    /// Строгий разбор булева ключа (`A77`). Принимает РОВНО `0` и `1`; на всё
    /// остальное бросает, и прогон кончается в первую секунду.
    ///
    /// ⛔ Так сделано не из аккуратности, а по цене. Прежний разбор был
    /// `a.Substring(n) != "0"` — то есть ЛЮБОЕ неизвестное значение он толковал
    /// как истину и молчал. 02.09.2026 к `--cone=` добавили третье значение
    /// `far`, а прогон пошёл каталогом проб, собранным ДО правки: старый разбор
    /// сравнил «far» с «0», получил «не ноль» и включил конус ВСЕМ 44 сценам.
    /// Ни отказа, ни предупреждения — ключ синтаксически прежний, значение
    /// просто «истинное». ⚠ Ни побитовый замер, ни клеймо этого не ловят:
    /// содержимое матриц вышло верным (на ближних сценах конус тождественен),
    /// испорчено ПРОИСХОЖДЕНИЕ — они пометились `cone=on`, и следующий прочёл
    /// бы их как «посчитаны с наведением». Цена молчания — три часа счёта.
    ///
    /// Именно поэтому отказ, а не предупреждение: предупреждение в начале
    /// трёхчасового прогона никто не читает.
    /// </summary>
    static bool Flag(string arg, int prefix, string alsoNamed = null)
    {
        string key = arg.Substring(0, prefix);
        string value = arg.Substring(prefix);
        if (value == "0") return false;
        if (value == "1") return true;
        throw new ArgumentException(
            "ключ " + key + " понимает только "
            + (alsoNamed == null ? "0 и 1" : "0, 1 и " + alsoNamed)
            + ", а получил «" + value + "».");
    }

    /// <summary>
    /// (`AMBER160`) Путь к сборке GPU в ДЕРЕВЕ: `tools\effmaker\gpu\bin\<имя>` ближайшего
    /// предка каталога пробы. В каталог проб библиотека не копируется — план каталога
    /// (`appwd_plan.ps1`) о ней не знает и знать не обязан.
    /// </summary>
    static string GpuDefaultPath(string name)
    {
        for (DirectoryInfo d = new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory); d != null; d = d.Parent)
        {
            string p = Path.Combine(d.FullName, "tools", "effmaker", "gpu", "bin", name);
            if (File.Exists(p)) return p;
        }

        return Path.Combine("tools", "effmaker", "gpu", "bin", name);
    }

    static int Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;
        Thread.CurrentThread.CurrentCulture = CultureInfo.InvariantCulture;

        string dir = Path.Combine("tools", "CORPUS", "corpus", "geometries");
        string only = null;
        string dump = null;
        bool force = false;
        // (`AMBER220`, П246) `--progress` — печать отчётов хода полосы (процент, узлы,
        // блоки κ) с самопроверкой: процент не убывает, 100 % — только последним.
        bool showProgress = false;
        var options = new ResponseMatrixOptions();
        bool coneFar = false;                    // `A57`: конус только дальним
        // ⚡ (`AMBER160`, П221) GPU-путь: путь к `rmgpu*.dll` (null — CPU), ступень 1
        // приёмки (`--gpu-check=N` историй на узел), её ветви и узлы. Описание — в
        // шапке `GpuMatrixRun.cs` и `tools/effmaker/gpu/README.md`.
        string gpuPath = null;
        int gpuCheck = 0;
        string gpuBranches = "0,1";
        string gpuNodes = null;
        long gpuStack = 65536;
        bool crystalOwn = false;                 // (`AMBER274`, `a274m`) `--crystal-own=1`: раздел слоя кристалла
        try
        {
        foreach (string a in args)
        {
            if (a.StartsWith("--dir=", StringComparison.Ordinal)) dir = a.Substring(6);
            else if (a.StartsWith("--only=", StringComparison.Ordinal)) only = a.Substring(7);
            else if (a.StartsWith("--n=", StringComparison.Ordinal))
                options.Histories = int.Parse(a.Substring(4), CultureInfo.InvariantCulture);
            else if (a.StartsWith("--nodes=", StringComparison.Ordinal))
                options.NodeCount = int.Parse(a.Substring(8), CultureInfo.InvariantCulture);
            else if (a.StartsWith("--bin=", StringComparison.Ordinal))
                // `T242`: ширина бина строки матрицы. Поле формы у неё есть с
                // рождения, ключа пробы не было — то есть сравнить корпусный
                // счёт с UI на НЕумолчательном бине было нечем. Входит в клеймо
                // (`bin=`) и в файл, так что матрица с другим бином честно другая.
                options.BinKev = double.Parse(a.Substring(6), CultureInfo.InvariantCulture);
            else if (a.StartsWith("--threads=", StringComparison.Ordinal))
                // T35, дешёвый выигрыш №4: параллелить ПО СЦЕНАМ, а не внутри
                // сцены. Ключ нужен, чтобы запустить несколько процессов по
                // нескольку потоков и замерить, что выходит быстрее.
                options.Threads = int.Parse(a.Substring(10), CultureInfo.InvariantCulture);
            else if (a.StartsWith("--target=", StringComparison.Ordinal))
                // T35, дешёвый выигрыш №3: считать узел ДО ЗАДАННОГО ШУМА, а не
                // плоским числом историй. Ноль — прежний плоский счёт, для A/B.
                options.ContinuumErrorTarget = double.Parse(a.Substring(9), CultureInfo.InvariantCulture);
            else if (a.StartsWith("--edges=", StringComparison.Ordinal))
                // `E31`: разрешать K-края веществ сцены в сетке. Включено
                // умолчанием; ключ нужен, чтобы выделить вклад краёв отдельно от
                // остального — иначе пересчёт меняет две вещи разом.
                options.ResolveEdges = Flag(a, 8);
            else if (a.StartsWith("--emin=", StringComparison.Ordinal))
                // Диапазон сетки — чтобы профилировать ОДИН узел, как требует
                // раздел Profiling в AGENTS.md: профиль всей сцены смешивает
                // низкие узлы (одно взаимодействие) с высокими (пары, вторички).
                options.MinEnergyKev = double.Parse(a.Substring(7), CultureInfo.InvariantCulture);
            else if (a.StartsWith("--emax=", StringComparison.Ordinal))
                options.MaxEnergyKev = double.Parse(a.Substring(7), CultureInfo.InvariantCulture);
            else if (a.StartsWith("--jnodes=", StringComparison.Ordinal))
                // `S112`: узлов сетки совместной эффективности пар; 0 — не
                // считать её вовсе (в клейме `nojoint=1`). Ключ нужен затем,
                // чтобы плечо «без κ» строилось ТЕМ ЖЕ прогоном, а не старым
                // бинарём.
                options.JointNodes = int.Parse(a.Substring(9), CultureInfo.InvariantCulture);
            else if (a.StartsWith("--jn=", StringComparison.Ordinal))
                // Точек на замер κ (историй вдвое больше на каждый узел сетки).
                options.JointHistories = int.Parse(a.Substring(5), CultureInfo.InvariantCulture);
            else if (a.StartsWith("--jtarget=", StringComparison.Ordinal))
                // (`AMBER147`, П199) Цель шума таблицы κ, %; 0 — прежний счёт
                // (`S112`): фиксированные точки, без единицы у точки и без
                // подстановки. Плечо «как до П199» тем же двоичным файлом.
                options.JointNoiseTarget = double.Parse(a.Substring(10), CultureInfo.InvariantCulture);
            else if (a.StartsWith("--jper=", StringComparison.Ordinal))
                // (`AMBER147`) Историй на энергию в наборе точки κ.
                options.JointHistoriesPerPoint = int.Parse(a.Substring(7), CultureInfo.InvariantCulture);
            else if (a.StartsWith("--clambda=", StringComparison.Ordinal))
                // (`AMBER274`/`AMBER315`, a315u) ключ λ: тело фото от него не зависит, ставится ради единого набора ключей склада
                BecquerelMonitor.FullSpectrumAnalysis.FsaBetaLibrary.CoulombLambda = Flag(a, 10);
            else if (a.StartsWith("--l0=", StringComparison.Ordinal))
                // (`AMBER274`/`AMBER315`, a315u) ключ L0 — то же
                BecquerelMonitor.FullSpectrumAnalysis.FsaBetaLibrary.FermiFiniteSize = Flag(a, 5);
            else if (a.StartsWith("--screening=", StringComparison.Ordinal))
                // (`AMBER274`, a274s 13.11.2026) ключ экранирования в функции Ферми — то же, что `--l0=`
                BecquerelMonitor.FullSpectrumAnalysis.FsaBetaLibrary.FermiScreening = Flag(a, 12);
            else if (a.StartsWith("--crystal-own=", StringComparison.Ordinal))
                // (`AMBER274`, полоса `a274m` 14.11.2026) РАЗДЕЛ СЛОЯ собственной активности кристалла (`CWNA`) —
                // в файл матрицы сцен, чей кристалл её имеет (La, Ce, Lu — по составу вещества, без имён в ключе).
                // Тело фото и раздел электрона НЕ пересчитываются: у сцены с годной матрицей раздел дописывается к
                // готовому файлу, и побайтная сохранность всего прочего сверяется на месте. Без ключа — как прежде.
                crystalOwn = Flag(a, 14);
            else if (a.StartsWith("--seed=", StringComparison.Ordinal))
                // `T43`: независимая выборка тем же кодом. Нужна для приёмки
                // правок, меняющих ЧИСЛО розыгрышей: сравнивать «было/стало»
                // можно только с шумом ГСЧ, а его измеряет второе зерно.
                options.Seed = int.Parse(a.Substring(7), CultureInfo.InvariantCulture);
            else if (a.StartsWith("--dump=", StringComparison.Ordinal))
                // `T43`: поузловая раскладка в CSV. Сводных чисел мало — надо
                // видеть, ГДЕ потрачены истории и какой узел не дотянул.
                dump = a.Substring(7);
            else if (a.StartsWith("--acont=", StringComparison.Ordinal))
                // АБЛЯЦИЯ, не режим счёта: выключенный ключ возвращает прежний
                // взвешенный континуум с его измеренным недобором. Нужен, чтобы
                // узнать, во что обходится аналоговая ветка — она гонит СВОИ n
                // историй поверх взвешенных, и без замера доля её работы
                // неизвестна. Матрицу, посчитанную так, в дело не пускать.
                options.AnalogContinuum = Flag(a, 8);
            else if (a.StartsWith("--scat=", StringComparison.Ordinal))
                // АБЛЯЦИЯ, как и `--acont=`: выключает однократное рассеяние по
                // дороге к кристаллу (и вместе с ним проводку промахнувшихся
                // лучей до выхода из сцены). Даёт долю времени, которую эта
                // поправка стоит; вклад её в полную эффективность ~15 %.
                options.SingleScatter = Flag(a, 7);
            else if (a.StartsWith("--bound=", StringComparison.Ordinal))
                // АБЛЯЦИЯ: рассеяние на СВЯЗАННОМ электроне (физика 7) — угол со
                // множителем отбора, доплеровское размытие, когерентное своим
                // каналом. Всё это отбором с перебросом, то есть недёшево;
                // ключ показывает, сколько именно оно стоит.
                options.BoundScattering = Flag(a, 8);
            else if (a.StartsWith("--roulette=", StringComparison.Ordinal))
                // `T43`, решение Amber: рулетка по весу поправки на однократное
                // рассеяние. Ноль — прежний счёт. ⚠ Судить её временем прогона
                // НЕЛЬЗЯ: она размен времени на шум, и мерилом служит время до
                // цели по шуму (гнать с `--target=`).
                options.ScatterRoulette = double.Parse(a.Substring(11), CultureInfo.InvariantCulture);
            else if (a.StartsWith("--npl=", StringComparison.Ordinal))
                // АБЛЯЦИЯ (`F11`): отклик в шкале СВЕТА — каждый электронный
                // вклад взвешивается кривой L(E), бины пересчитываются с якорем
                // по пику. Выключенный ключ возвращает шкалу энергии. Нужен,
                // чтобы понять, отчего линия флуоресценции в строке матрицы
                // стоит не на своей энергии (`F27`).
                options.LightNonproportionality = Flag(a, 6);
            else if (a.StartsWith("--pairth=", StringComparison.Ordinal))
                // `S121`/`S130`: пороговая интерполяция сечения рождения пар
                // (XCOM). С физики 24 — умолчанием ВКЛ (решение Amber 24.09.2026
                // «ВКЛ в физике 24 (Рекомендую)», П147, вместе с `AMBER80` —
                // и в полном ослаблении); `--pairth=0` — абляция «как физика 23»,
                // её матрица честно другая по клейму (нет `pairth=1`).
                options.XcomPairThreshold = Flag(a, 9);
            else if (a.StartsWith("--positron=", StringComparison.Ordinal))
                // `S120`/`S130`: раздельный перенос e− и e+ пары. Рычаг замера
                // `S126`, ПЕРВАЯ его половина. Умолчанием ВКЛ с 13.09.2026
                // (физика 17, П37, решение Amber «Оба ВКЛ в единый счёт»);
                // `--positron=0` — абляция.
                options.PositronTransport = Flag(a, 11);
            else if (a.StartsWith("--posoffset=", StringComparison.Ordinal))
                // ВТОРАЯ половина `S126`: смещать ли точку аннигиляции на конец
                // пробега позитрона. Мерить порознь — ошибки разные и могут
                // погасить друг друга. Действует только с `--positron=1`.
                options.PositronOffset = Flag(a, 12);
            else if (a.StartsWith("--klcasc=", StringComparison.Ordinal))
                // `A101`: атомный каскад K→L — одно поглощение отдаёт ДВА
                // кванта. С 04.09.2026 УМОЛЧАНИЕ (физика 16, решение Amber);
                // ключ остался АБЛЯЦИЕЙ — `--klcasc=0` возвращает прежний счёт
                // и пишется в клеймо, то есть такая матрица честно другая.
                options.KLCascade = Flag(a, 9);
            else if (a.StartsWith("--rayl2=", StringComparison.Ordinal))
                // `N13`/`S130`: когерентное своим каналом во ВЗВЕШЕННОЙ ветви
                // (проводка к кристаллу). Рычаг замера `S127`. Умолчанием ВКЛ
                // с 13.09.2026 (физика 17, П37, «rayl2 только с pkch=1»);
                // `--rayl2=0` — абляция.
                options.RayleighToCrystal = Flag(a, 8);
            else if (a.StartsWith("--cone=", StringComparison.Ordinal))
                // `A57`: наводить аналоговый розыгрыш конусом на габарит СЦЕНЫ
                // (не детектора — иначе режется вещество пробы). Это оценщик, а
                // не физика: ожидание то же, дисперсия меньше — на дальней сцене
                // шум континуума 11.26 → 0.95 % при тех же историях. Умолчанием
                // ВЫКЛЮЧЕН, включённый меняет клеймо.
                // `far` (решение Amber 02.09.2026) — включить конус ТОЛЬКО там,
                // где источник дальний, то есть где он вне габарита сцены и
                // конусу есть куда наводиться. Ближние сцены считаются как
                // считались, и под новый код не попадают.
            {
                coneFar = a.Substring(7) == "far";
                options.AnalogConeSampling = !coneFar && Flag(a, 7, "far");
            }
            else if (a.StartsWith("--peakw=", StringComparison.Ordinal))
                // ⛔ `E34`, решение Amber 02.09.2026 (ветка «б»): допуск пика у
                // сборщика — ИЗ ГЕОМЕТРИИ, а не ноль. Нулевой запирал поправку
                // на однократное рассеяние: `InPeak` требует «недобрало не
                // больше допуска», а у рассеявшегося кванта недобор
                // положителен всегда.
                //
                // Умолчанием ВЫКЛЮЧЕН — включение двигает ПИК всех матриц, то
                // есть требует пересчёта склада и новой базы корпуса (`B24`).
                // Включённый входит в клеймо (`peakw=1`), поэтому такая матрица
                // честно другая и поверх поставочной не ляжет.
                options.PeakToleranceFromGeometry = Flag(a, 8);
            else if (a.StartsWith("--peakb=", StringComparison.Ordinal))
                // ⛔ `AMBER16`, решение Amber 11.09.2026, дословно: «Допуск по
                // БИНУ, а не по ПШПВ». Полубин сетки вместо ПШПВ(E)/2: на
                // 32.194 кэВ ПШПВ/2 равна 5.584 кэВ — 17.3 % энергии линии, —
                // и зачитывает полным поглощением то, что рассеялось до
                // кристалла (комптоновский канал вдвое), а заодно гасит канал
                // вылета рентгена в семнадцать раз. Полубин от прибора не
                // зависит вовсе, потому и снимает зависимость полной
                // эффективности от заявленного разрешения.
                //
                // Входит в клеймо (`peakb=1`). Умолчанием ВКЛЮЧЁН с 12.09.2026
                // — единым счётным заходом склада (П20/П21) вместе с `--xrkl=1`
                // и `--kdip=1`; ключ остался рычагом абляции (`--peakb=0`).
                options.PeakToleranceHalfBin = Flag(a, 8);
            else if (a.StartsWith("--xrkl=", StringComparison.Ordinal))
                // ⛔ `AMBER16` п. 1, решение Amber 11.09.2026, дословно:
                // «Развести K и L отдельными каналами». Канал № 3 звался «вылет
                // K-рентгена», а на 32.194 кэВ все 22 его истории были L-серией
                // иода и цезия (2.68…5.02 кэВ): K-края 33.17 и 35.99 там ещё
                // закрыты, L-края 4.56 и 5.01 — уже открыты. С ключом L-вылет
                // уходит в свой ШЕСТОЙ канал, и № 3 держит только то, чем назван.
                //
                // Входит в клеймо (`xrkl=1`). Умолчанием ВКЛЮЧЁН с 12.09.2026
                // — единым счётным заходом склада (П20/П21) вместе с
                // `--peakb=1` и `--kdip=1`; ключ остался рычагом абляции.
                options.SplitXrayShells = Flag(a, 7);
            else if (a.StartsWith("--kdip=", StringComparison.Ordinal))
                // ⛔ `F11` (а), решение Amber 11.09.2026, дословно: «F11 (а)
                // K-провал — следующей полосой». 1 — кривая электронов в коде
                // (продолжение ниже 1 кэВ + обрыв короткого трека) И раздельный
                // оже-каскад по EADL; 2 — только кривая; 3 — только каскад
                // (половины меряются порознь). Входит в клеймо (`kdip=N`).
                // Умолчанием 1 с 12.09.2026 — единым счётным заходом склада
                // (П20/П21) вместе с `--peakb=1 --xrkl=1`; `--kdip=0` — абляция.
                options.KDipLight = int.Parse(a.Substring(7), CultureInfo.InvariantCulture);
            else if (a.StartsWith("--eta=", StringComparison.Ordinal))
                // ⛔ `F11`, решение Amber 11.09.2026, дословно: «В единый счёт
                // склада, ключом» — η модели Пейна вместо табличного (0.412 у
                // NaI:Tl), перекалиброванное по 1.12 на 10 кэВ (Ходюк—Доренбос
                // 2012, табл. I). Умолчанием 0 — табличное; входит в клеймо
                // (`leta=`). Число с точкой.
                options.LightEtaEh = double.Parse(a.Substring(6), CultureInfo.InvariantCulture);
            else if (a.StartsWith("--lbin=", StringComparison.Ordinal))
                // ⛔ `A267`, решение Amber 12.09.2026, дословно: «BinOf — в
                // СЛЕДУЮЩИЙ единый счёт склада». Свет истории — в бин её
                // веса; входит в клеймо (`lbin=1`). Умолчанием ВКЛ с
                // 13.09.2026 (физика 17, П37); `--lbin=0` — абляция.
                options.LightBinUnified = Flag(a, 7);
            else if (a.StartsWith("--pkch=", StringComparison.Ordinal))
                // ⛔ `A306`, решение Amber 12.09.2026, дословно: «Канал Peak
                // принимает историю в допуске». Правило одно на бин и на
                // канал; входит в клеймо (`pkch=1`). Умолчанием ВКЛ с
                // 13.09.2026 (физика 17, П37); `--pkch=0` — абляция, и при
                // `rayl2=1` она переразмечает ФЭП в `compton` (П30 §9.2).
                options.PeakChannelByTolerance = Flag(a, 7);
            else if (a.StartsWith("--lys=", StringComparison.Ordinal))
                // ⛔ `M9`, решение Amber 12.09.2026, дословно: «ω_L из
                // fluorescence_yield + f13 в СЛЕДУЮЩИЙ единый счёт склада».
                // 1 — ω_L из xraylib + переходы EADL; 2 — и переходы из
                // xraylib (таблица `coster_kronig`, без неё отказ). Входит в
                // клеймо (`lys=N`). Умолчанием 2 с 13.09.2026 (физика 17,
                // П37; таблица занесена Amber `639bfee9`); `--lys=0` — абляция.
                options.LYieldSupply = int.Parse(a.Substring(6), CultureInfo.InvariantCulture);
            else if (a.StartsWith("--etr=", StringComparison.Ordinal))
                // ⛔ `A72`, решение Amber 12.09.2026, дословно: «Вести
                // электрон переносом». Перенос вместо эффективной глубины
                // вылета; входит в клеймо (`etr=1`). Умолчанием ВКЛ с
                // 13.09.2026 (физика 17, П37); `--etr=0` — абляция.
                options.ElectronTransport = Flag(a, 6);
            else if (a.StartsWith("--imp=", StringComparison.Ordinal))
                // ⛔ `E29`, решение Amber 10.09.2026, дословно: «Ключом, ВЫКЛ
                // по умолчанию, только полевым». Важностный розыгрыш точки
                // вылета с весом-компенсацией; входит в клеймо (`imp=1`).
                // Умолчанием ВЫКЛ — склад остаётся аналоговым.
                options.ImportanceSampling = Flag(a, 6);
            else if (a.StartsWith("--ecomp=", StringComparison.Ordinal))
                // `N4`/`F11` (г), П44: электрон в произвольном веществе —
                // пробег и тормозное по составу любого слоя; клеймо `ecomp=1`.
                options.ElectronAnyMaterial = Flag(a, 8);
            else if (a.StartsWith("--eltr=", StringComparison.Ordinal))
                // ⛔ `AMBER44`/`M12`, П94: перенос электрона в слоях обвязки —
                // занос и возврат; входит в клеймо (`eltr=1`). ВКЛ умолчанием
                // с физики 19 (П97, 18.09.2026); `--eltr=0` — абляция, матрица
                // честно другая по клейму (без `eltr=1;`).
                options.ElectronLayerTransport = Flag(a, 7);
            else if (a.StartsWith("--elmix=", StringComparison.Ordinal))
                // ⛔ `M13`, П100: смешанная схема упругого рассеяния в слоях
                // обвязки; входит в клеймо (`elmix=1`). ВКЛ умолчанием с
                // физики 20 (П103, 19.09.2026); `--elmix=0` — абляция, матрица
                // честно другая по клейму (без `elmix=1;`).
                options.ElectronLayerMixedScattering = Flag(a, 8);
            else if (a.StartsWith("--lbrem=", StringComparison.Ordinal))
                // ⛔ `M13`, П106: тормозное электрона в слоях обвязки по ходу
                // переноса; входит в клеймо (`lbrem=1`). ВКЛ умолчанием с
                // физики 21 (П107, 19.09.2026); `--lbrem=0` — абляция, матрица
                // честно другая по клейму (без `lbrem=1;`).
                options.ElectronLayerBremAlongPath = Flag(a, 8);
            else if (a.StartsWith("--lbang=", StringComparison.Ordinal))
                // ⛔ `M13`, П111: направление кванта тормозного в слоях обвязки —
                // 2BS Коха—Моца (как у арбитра option4) вместо Цая; входит в
                // клеймо (`lbang=1`), хвост `LBAN`. ВКЛ умолчанием с физики 22
                // (П114, 19–21.09.2026); `--lbang=0` — абляция, матрица
                // честно другая по клейму (без `lbang=1;`).
                options.ElectronLayerBremAngular2BS = Flag(a, 8);
            else if (a.StartsWith("--estr=", StringComparison.Ordinal))
                // ⛔ `AMBER274`, физика 28: страгглинг потерь электрона по модели
                // Урбана у всех электронов переноса; входит в клеймо (`estr=1`),
                // хвост `ESTR`. ВКЛ умолчанием с физики 28; `--estr=0` — абляция:
                // тело матрицы побайтно = физика 27 (положительный контроль подъёма).
                options.ElectronStraggling = Flag(a, 7);
            else if (a.StartsWith("--emix=", StringComparison.Ordinal))
                // ⛔ `AMBER274`, физика 29: перенос электрона, сходящийся по шагу —
                // сечения слоёв в середине шага и смешанная схема в кристалле; входит в
                // клеймо (`emix=1`), хвост `EMIX`. ВКЛ умолчанием с физики 29;
                // `--emix=0 --mott=0` (с физики 30 — и `--eref=0 --dpwa=0 --ckv=0`) — абляция: тело матрицы
                // побайтно = физика 28 (одно `--emix=0` при mott=1 — НЕТ: Мотт и в слоях, Н2 критика кода).
                options.ElectronMixedTransport = Flag(a, 7);
            else if (a.StartsWith("--mott=", StringComparison.Ordinal))
                // ⛔ `AMBER274`, физика 29, полоса `phys29b`: поправка Мотта при Z > 30
                // (подгонка `G4MottData.hh`); входит в клеймо (`mott=1`), хвост `MOTT`. ВКЛ
                // умолчанием; `--mott=0` — абляция: тело матрицы = физика 29 полосы `phys29`.
                options.ElectronMottHeavy = Flag(a, 7);
            else if (a.StartsWith("--eref=", StringComparison.Ordinal))
                // ⛔ `AMBER274`, физика 30, полоса `phys29c`: правки критиков физики 29 (части Z² и Z
                // порознь, предел e–e, Мотт у всех Z, позитрон, пересчёт долей, мажоранта шага); клеймо
                // `eref=1`, хвост `EREF`. ВКЛ умолчанием; `--eref=0 --dpwa=0 --ckv=0` — тело = физика 29.
                options.ElectronElasticRefine = Flag(a, 7);
            else if (a.StartsWith("--dpwa=", StringComparison.Ordinal))
                // ⛔ `AMBER274`, физика 30, Ф1: ядерная часть упругого рассеяния по DPWA (таблица
                // `matdb.elastic_screening_dpwa`); клеймо `dpwa=1`, хвост `DPWA`. ВКЛ умолчанием.
                options.ElectronScreeningDpwa = Flag(a, 7);
            else if (a.StartsWith("--ckv=", StringComparison.Ordinal))
                // ⛔ `AMBER274`, физика 30: вакансия L-кванта после перехода Костера—Кронига (Kα2 → L2 → L3);
                // клеймо `ckv=1`, хвост `CKVA`. ВКЛ умолчанием.
                options.CascadeCkVacancy = Flag(a, 6);
            else if (a.StartsWith("--sim-cstep=", StringComparison.Ordinal)
                     || a.StartsWith("--sim-rparts=", StringComparison.Ordinal))
            {
                // (`AMBER274`, физика 30) РЫЧАГИ ЗАМЕРА симулятора (доля шага кристалла, части
                // ElectronRefineParts) через `ResponseMatrixBuilder.ProbeTweak` — цена и смещение на ЦП и GPU;
                // матрица с ними — замер, не склад (клеймо их не знает).
                bool cstep = a.StartsWith("--sim-cstep=", StringComparison.Ordinal);
                string v = a.Substring(cstep ? 12 : 13);
                var field = typeof(ResponseMatrixBuilder).GetField("ProbeTweak",
                    System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
                var prev = (Action<EfficiencySimulator>)field.GetValue(null);
                Action<EfficiencySimulator> next;
                if (cstep)
                {
                    double f = double.Parse(v, CultureInfo.InvariantCulture);
                    next = s => s.ElectronCrystalStepFraction = f;
                }
                else
                {
                    int r = int.Parse(v, CultureInfo.InvariantCulture);
                    next = s => s.ElectronRefineParts = r;
                }

                field.SetValue(null, prev == null ? next : (Action<EfficiencySimulator>)(s => { prev(s); next(s); }));
                Console.WriteLine("⚠ рычаг замера " + a + " — матрица НЕ для склада");
            }
            else if (a.StartsWith("--bpath=", StringComparison.Ordinal))
            {
                // `M3`, П44: тормозное вдоль пути переноса, уровень 0/1/2;
                // клеймо `bpath=N`. Разбор строгий, как у `Flag` (`A77`).
                string v = a.Substring(8);
                if (v != "0" && v != "1" && v != "2")
                {
                    throw new ArgumentException("ключ --bpath= понимает только 0, 1 и 2, а получил «" + v + "»");
                }

                options.BremAlongPath = int.Parse(v, CultureInfo.InvariantCulture);
            }
            else if (a.StartsWith("--fluo=", StringComparison.Ordinal))
                // `F27`, АБЛЯЦИЯ: флуоресценция пробы и обвязки. Выключенный
                // ключ возвращает прежнее «фотон погиб вне кристалла» — только
                // так и меряется, что она даёт, без смены версии физики.
                options.SampleFluorescence = Flag(a, 7);
            else if (a.StartsWith("--xray=", StringComparison.Ordinal))
                // ⛔ ЧЕТЫРЕ АБЛЯЦИИ, ЗАВЕДЁННЫЕ СВОДКОЙ `T242` 06.09.2026.
                // Все четыре поля были в `ResponseMatrixOptions`, в клейме и в
                // файле матрицы — и НИ ОДНИМ рычагом не двигались: ни ключа
                // пробы, ни поля формы. Это тот же разряд, что `S130` («ключ,
                // не доехавший до построителя, мёртв»), только с другого конца:
                // здесь мёртв был не путь до симулятора, а путь до человека.
                //
                // `--xray=0` — вылет K-рентгена кристалла (`XrayEscape`); журнал
                // говорит, что он поднял 40 кэВ с 1.37 до 1.07 от Geant4, но
                // перемерить это штатной пробой было нельзя.
                options.XrayEscape = Flag(a, 7);
            else if (a.StartsWith("--coh=", StringComparison.Ordinal))
                // `--coh=0` — считать когерентное рассеяние НЕ проходящим
                // насквозь (`CoherentPassesThrough`).
                options.CoherentPassesThrough = Flag(a, 6);
            else if (a.StartsWith("--brem=", StringComparison.Ordinal))
                // `--brem=0` — тормозное излучение электронов целиком выключено.
                // ⚠ Не путать с `--bremsb=`: этот гасит ветку, тот выбирает,
                // чем считать её спектр.
                options.Bremsstrahlung = Flag(a, 7);
            else if (a.StartsWith("--bremsb=", StringComparison.Ordinal))
                // `--bremsb=0` — спектр тормозного приближением Крамерса
                // dN/dk = C/k вместо сечений Зельцера — Бергера (физика 8).
                // Действует только при `--brem=1`.
                options.BremFromData = Flag(a, 9);
            else if (a.StartsWith("--deep=", StringComparison.Ordinal))
            {
                // (`AMBER315`) Глубокий шаг переноса в слоях: `0` — прежний путь, `1` — умолчание,
                // иное число — запас в см (испорченный контроль: `-1e9`, матрица обязана разойтись).
                string deep = a.Substring(7);
                if (deep == "0") EfficiencySimulator.LayerDeepStep = false;
                else if (deep != "1") EfficiencySimulator.LayerDeepMarginCm = double.Parse(deep, System.Globalization.CultureInfo.InvariantCulture);
            }
            else if (a == "--recollect")
                // `T43`, ЗАМЕР: разбирать луч заново на каждом шаге. Считается
                // то же самое, но разборов становится столько же, сколько шагов;
                // по разности времени и разности их числа видно, чего стоит один
                // разбор. Заведён, когда профиль снять было нечем; с 17.08.2026
                // профиль снимается без запроса прав (`AGENTS.md` §Profiling,
                // задания `BqPerfView*`), ключ остаётся дешёвой мерой рядом с ним.
                // В счёте не применять.
                EfficiencySimulator.MeasureCollectCost = true;
            else if (a == "--gpu")
                // ⚡ (`AMBER160`, решение Amber 02.10.2026 «float + статистика»):
                // узлы матрицы на GPU, рабочая float-сборка из дерева.
                gpuPath = GpuDefaultPath("rmgpu_f.dll");
            else if (a.StartsWith("--gpu=", StringComparison.Ordinal))
                gpuPath = a.Substring(6);
            else if (a.StartsWith("--gpu-check=", StringComparison.Ordinal))
                // Ступень 1 приёмки: N историй на узел, CPU и GPU (double) по
                // историям; матрицы не считаются и не пишутся.
                gpuCheck = int.Parse(a.Substring(12), CultureInfo.InvariantCulture);
            else if (a.StartsWith("--gpu-branch=", StringComparison.Ordinal))
                gpuBranches = a.Substring(13);
            else if (a.StartsWith("--gpu-node=", StringComparison.Ordinal))
                gpuNodes = a.Substring(11);
            else if (a.StartsWith("--gpu-stack=", StringComparison.Ordinal))
                gpuStack = long.Parse(a.Substring(12), CultureInfo.InvariantCulture);
            else if (a == "--force") force = true;
            else if (a == "--progress") showProgress = true;
            // `A60`, АБЛЯЦИЯ: склад без вылета L-рентгена. Входит в
            // клеймо (`nolx=1`), то есть такая матрица честно другая.
            else if (a == "--no-lxray") options.LXrayEscape = false;

            else { Console.Error.WriteLine("неизвестный ключ: " + a); return 2; }
        }
        }
        catch (ArgumentException e)
        {
            // `A77`: отказ, а не предупреждение. Прогон склада идёт часами, и
            // предупреждение в его первой строке никто не прочтёт — а мёртвый
            // ключ виден только по клейму, то есть уже после счёта.
            Console.Error.WriteLine("⛔ " + e.Message);
            return 2;
        }

        if (!Directory.Exists(dir))
        {
            Console.Error.WriteLine("нет каталога геометрий: " + dir);
            return 2;
        }

        GlobalConfigManager.GetInstance();

        List<string> files = new List<string>(Directory.GetFiles(dir, "*.in"));
        files.Sort(StringComparer.Ordinal);
        if (only != null)
        {
            // Список через запятую — как у `CorpusFsaProbe`. Нужен, чтобы
            // раздать сцены нескольким процессам (T35, дешёвый выигрыш №4):
            // по одному ключу за запуск это столько же запусков, сколько сцен.
            List<string> wanted = new List<string>(only.Split(','));
            files.RemoveAll(f => !wanted.Contains(Path.GetFileNameWithoutExtension(f)));
            if (files.Count == 0)
            {
                Console.Error.WriteLine("нет геометрий «" + only + "» в " + dir);
                return 2;
            }
        }

        Console.WriteLine("Матрицы отклика понятной части корпуса (B1)");
        Console.WriteLine("сетка: {0} узлов {1:F0}-{2:F0} кэВ, бин {3:F0} кэВ, {4} историй на узел",
                          options.NodeCount, options.MinEnergyKev, options.MaxEnergyKev,
                          options.BinKev, options.Histories);

        // ⚠ ЗАДАННОЕ ЗЕРНО НАДО НАЗЫВАТЬ ВСЛУХ (`T114`, 31.08.2026). Зерно
        // входит в КЛЕЙМО (`ResponseMatrix.ComputeStamp`: `seed=` пишется, если
        // оно не штатное), поэтому матрица с ним — ЗАКОННАЯ, но ДРУГАЯ: её
        // отпечаток не совпадает с поставочным, и подложить её в рабочий
        // каталог можно только осознанно, ради A/B.
        //
        // ⛔ До 31.08.2026 такая матрица не годилась вовсе: зерно шло в клеймо,
        // а в файл не писалось, и после чтения с диска `Options.Seed` = 0 —
        // клеймо пересчитывалось БЕЗ `seed=` и не сходилось само с собой,
        // `IsValidFor` отвечал «нет» навсегда, разбор печатал «БЕЗ МАТРИЦЫ» у
        // всех спектров сцены. Починено подъёмом формата 6 → 7 по решению
        // Amber; здесь остаётся предупреждение, потому что тихо подменённая
        // матрица другого розыгрыша — ровно тот сорт ошибки, который не
        // проявляется, а смещает результат.
        if (options.Seed != 0)
        {
            Console.WriteLine();
            Console.WriteLine("⚠ ЗЕРНО ЗАДАНО ({0}) — это ДРУГАЯ матрица, не поставочная.", options.Seed);
            Console.WriteLine("  Зерно входит и в файл, и в клеймо (формат 7), поэтому разбор её ПРИМЕТ —");
            Console.WriteLine("  но только там, куда её положили нарочно. Для A/B по шуму это и нужно;");
            Console.WriteLine("  случайно оставленная в рабочем каталоге, она молча сместит числа. T114.");
        }
        // ⛔ `E34`: ключ, двигающий ПИК, называется вслух — по тому же доводу,
        // что и зерно выше. Матрица с ним законная, но ДРУГАЯ: её клеймо несёт
        // `peakw=1`, и в поставочный склад она годится только нарочно.
        //
        // ⚠ 11.09.2026 предупреждение на полдня было перевёрнуто — вместе с
        // умолчанием, включённым для пересчёта склада. Счёт остановлен решением
        // Amber на девятой сцене из сорока четырёх («разобрать `AMBER16`, потом
        // посчитать ОДИН раз»), умолчание возвращено, и вместе с ним вернулся
        // прежний текст. Включать оба обратно — тем же движением, каким пойдёт
        // счёт склада.
        if (options.PeakToleranceFromGeometry)
        {
            Console.WriteLine();
            Console.WriteLine("⚠ ДОПУСК ПИКА ИЗ ГЕОМЕТРИИ (--peakw=1, `E34`) — это ДРУГАЯ матрица, не поставочная.");
            Console.WriteLine("  Пик считается по допуску ПШПВ(E)/2 вместо нуля; клеймо несёт peakw=1.");
        }

        if (options.ContinuumErrorTarget > 0.0)
        {
            Console.WriteLine("останов по шуму: цель {0:F1} % на узел, проба 1/{1}, потолок x{2} (T35)",
                              options.ContinuumErrorTarget, options.PilotDivisor,
                              options.MaxHistoriesFactor);
            Console.WriteLine("  «историй на узел» выше — НОМИНАЛ, от которого считаются проба и потолок;");
            Console.WriteLine("  сколько потрачено на самом деле, печатается у каждой сцены");
        }
        else
        {
            Console.WriteLine("останов по шуму ВЫКЛЮЧЕН — плоский счёт (T35)");
        }

        Console.WriteLine();

        // ⚡ (`AMBER160`, П221) GPU: библиотека грузится ОДИН раз на прогон. Ступень 1
        // приёмки (`--gpu-check`) матриц не считает и не пишет — только сверяет
        // истории CPU и GPU на заданных узлах и выходит.
        RmGpu gpu = null;
        if (gpuPath != null || gpuCheck > 0)
        {
            if (gpuPath == null) gpuPath = GpuDefaultPath("rmgpu.dll");
            gpu = new RmGpu(gpuPath, gpuStack);
            Console.WriteLine("GPU: {0} (real = {1} байт)", gpu.Path, gpu.RealBytes);
            Console.WriteLine();
        }

        if (gpuCheck > 0)
        {
            int bad = 0;
            foreach (string path in files)
            {
                string key = Path.GetFileNameWithoutExtension(path);
                GeometryModel geometry = GeometryModel.Load(path);
                if (coneFar)
                {
                    options.AnalogConeSampling = new EfficiencySimulator(geometry).SourceOutsideScene();
                }

                Console.WriteLine("== {0} ==", key);
                int nodes = options.BuildGrid(geometry).Length;
                string list = gpuNodes ?? string.Format(CultureInfo.InvariantCulture, "0,{0},{1},{2}",
                                                        nodes / 3, (2 * nodes) / 3, nodes - 1);
                foreach (string ns in list.Split(','))
                {
                    int index = int.Parse(ns, CultureInfo.InvariantCulture);
                    if (index < 0 || index >= nodes)
                    {
                        // У сцен разное число узлов (края K веществ): номер за краем сетки
                        // этой сцены пропускается вслух, а не роняет прогон.
                        Console.WriteLine("   узла {0} у сцены нет (узлов {1}) — пропущен", index, nodes);
                        continue;
                    }

                    foreach (string bs in gpuBranches.Split(','))
                    {
                        bad += GpuCheck.Run(gpu, geometry, options, index, gpuCheck,
                                            int.Parse(bs, CultureInfo.InvariantCulture), Console.Out) > 0 ? 1 : 0;
                    }
                }

                Console.WriteLine();
            }

            Console.WriteLine("сверка: прогонов с развилками {0}", bad);
            return 0;
        }

        bool quiet = true;
        int skipped = 0, built = 0;
        int skippedStamp = 0, skippedDenser = 0;   // (П209/П211) причины пропуска порознь
        // (`AMBER274`, `a274m`) раздел слоя кристалла: посчитан, уже годен, кристаллу не положен, не собран
        int layerAttached = 0, layerKept = 0, layerNone = 0, layerFailed = 0;
        var total = Stopwatch.StartNew();
        foreach (string path in files)
        {
            string key = Path.GetFileNameWithoutExtension(path);
            GeometryModel geometry = GeometryModel.Load(path);

            // ⛔ КОНУС — ПО СВОЙСТВУ СЦЕНЫ, А НЕ ПО СПИСКУ (`A57`).
            //
            // Решение Amber 02.09.2026: включать наведение там, где источник
            // ДАЛЬНИЙ. Спрашиваем это у самой сцены (`SourceOutsideScene`), а не
            // держим список геометрий: список пришлось бы править при каждой
            // новой сцене и однажды забыть, а забытая сцена молча получила бы
            // матрицу с шумом 4.5 % — тот самый, при котором волны видны глазом.
            //
            // Ставится ДО гварда: ключ входит в клеймо, и матрица с конусом
            // обязана отличаться от матрицы без него.
            if (coneFar)
            {
                var probe = new EfficiencySimulator(geometry);
                options.AnalogConeSampling = probe.SourceOutsideScene();
            }

            // ГВАРД ГЛОБАЛЬНОГО ПЕРЕСЧЁТА (указание Amber 16.08.2026).
            //
            // Считать надо ТОЛЬКО то, что изменилось. Глобальный пересчёт
            // осмыслен, когда изменилась картина целиком — например поднялась
            // версия физики переноса; тогда клеймо не сойдётся СРАЗУ У ВСЕХ, и
            // пропусков не будет ни одного. Отдельный ключ на это не нужен, и
            // в этом суть: признак «пора считать всё» вычисляется, а не
            // объявляется руками.
            //
            // Клеймо (`ResponseMatrix.ComputeStamp`) покрывает версию физики,
            // ВСЕ параметры расчёта и полный текст геометрии, поэтому «сошлось»
            // значит «эта матрица посчитана ровно из этого и ровно так».
            //
            // ⚠ Зачем это заведено. Прогон без `--only` пересчитывал ВСЁ
            // подряд: 16.08.2026 так ушло 35 минут на кривые, которые не
            // менялись (и `T36` — тем же способом гущая матрица молча вернулась
            // к штатной густоте). Ручной `--only` для этого не годится: он
            // требует, чтобы человек ЗАРАНЕЕ знал список изменившегося, а
            // ошибка в списке молчит.
            string outPathExisting = Path.Combine(dir, key + ".rmx");
            if (!force && File.Exists(outPathExisting))
            {
                ResponseMatrix have = ResponseMatrix.Load(outPathExisting);
                if (have != null && have.IsValidFor(geometry, options))
                {
                    Console.WriteLine("== {0} ==", key);
                    Console.WriteLine("   пропущена: клеймо сошлось, пересчитывать нечего");
                    if (crystalOwn)
                    {
                        layerFailed += CrystalLayer.Ensure(geometry, dir, key, have, outPathExisting, ref layerAttached, ref layerKept, ref layerNone);
                    }

                    Console.WriteLine();
                    skipped++;
                    skippedStamp++;
                    continue;
                }

                // ⛔ ГУЩЕ ШТАТНОЙ — НЕ ТРОГАТЬ. Это `T36` дословно: «проба
                // должна отказываться понижать густоту без ключа».
                //
                // Клеймо не сходится и тогда, когда матрица посчитана ЛУЧШЕ
                // требуемого — историй в ней больше, чем в умолчаниях. Считать
                // такую «устаревшей» и молча переписывать штатной — это ровно
                // та потеря, ради которой строка `T36` и заведена: 16.08.2026
                // густая `G1S_point25` (1.2 М историй, шум 2.84 %) была так
                // затёрта штатной (300 к, 5.67 %) ДВАЖДЫ — второй раз этим
                // самым гвардом, пока в нём не было этой ветки.
                //
                // Проверяется годность по ЕЁ СОБСТВЕННЫМ параметрам: геометрия
                // и версия физики те же, разошлись только историй. Тогда она не
                // устарела, а лучше, и пересчёт был бы понижением.
                if (have != null && have.IsValidFor(geometry) && have.Histories > options.Histories)
                {
                    Console.WriteLine("== {0} ==", key);
                    Console.WriteLine("   пропущена: посчитана ГУЩЕ штатной ({0} историй против {1}),"
                                      + " понижать без --force не буду (T36)",
                                      have.Histories, options.Histories);
                    if (crystalOwn)
                    {
                        layerFailed += CrystalLayer.Ensure(geometry, dir, key, have, outPathExisting, ref layerAttached, ref layerKept, ref layerNone);
                    }

                    Console.WriteLine();
                    skipped++;
                    skippedDenser++;
                    continue;
                }
            }

            ResponseMatrixBuilder.ResetWalkCounters();
            TimeSpan cpuBefore = Process.GetCurrentProcess().TotalProcessorTime;
            var watch = Stopwatch.StartNew();
            ProgressSink sink = showProgress ? new ProgressSink(Console.Out) : null;
            ResponseMatrix matrix = gpu != null
                ? (sink != null
                    ? GpuBuild.Build(gpu, geometry, options, sink, CancellationToken.None, Console.Out)
                    : GpuBuild.Build(gpu, geometry, options, Console.Out))
                : ResponseMatrixBuilder.Build(geometry, options, sink, CancellationToken.None);
            watch.Stop();
            if (sink != null) sink.Summary(Console.Out);
            if (gpu != null)
            {
                Console.WriteLine("   GPU      : узлы {0:F1} с, κ пар (ЦП) {1:F1} с",
                                  GpuBuild.LastGpuSeconds, GpuBuild.LastJointSeconds);
            }
            double cpuSeconds = (Process.GetCurrentProcess().TotalProcessorTime - cpuBefore)
                                .TotalSeconds;

            string outPath = Path.Combine(dir, key + ".rmx");
            // (`AMBER274`, `a274m`) Раздел слоя — к свежей матрице до записи: один файл, одна запись.
            string layerLine = null;
            if (crystalOwn)
            {
                layerFailed += CrystalLayer.Attach(geometry, dir, key, matrix, ref layerAttached, ref layerNone, out layerLine);
            }

            matrix.Save(outPath);
            built++;

            // Порог приёмки — та цель, до которой считали, а не назначенные
            // когда-то 5 %: с 17.08.2026 цель по измерению 3 % (`T35`), и
            // сравнивать достигнутое надо с ней. При выключенном останове
            // остаётся прежний порог — иначе плоские прогоны для A/B стали бы
            // «шумными» задним числом.
            double noiseLimit = options.ContinuumErrorTarget > 0.0
                ? options.ContinuumErrorTarget : 5.0;
            bool noisy = matrix.ContinuumWeightedError > noiseLimit;
            quiet &= !noisy;
            Console.WriteLine("== {0} ==", key);
            Console.WriteLine("   клеймо   : {0}", matrix.Stamp);
            if (layerLine != null)
            {
                Console.WriteLine(layerLine);
            }

            // Время НА ЧАСАХ про эту машину, а не про этот счёт, и путать их
            // дорого: T28 трое суток числилась «матрица подорожала вдвое»
            // (34.7 → 67.3 мин на девяти геометриях, результат тот же). Замер
            // 13.08.2026 на ОДНОЙ геометрии: 106 с, 184 с и — когда рядом
            // считалась вторая такая же — 351 с, при неизменном шуме 1.52 %.
            // Часами тут мерить нечего.
            //
            // Поэтому рядом печатается ЦП-время на историю: оно про код и ни
            // про что больше. Подорожал счёт — вырастет оно; забрал ядра
            // сосед — вырастут только часы, а доля ядер покажет, кто виноват.
            int threads = options.Threads > 0
                ? options.Threads
                : Math.Max(1, Environment.ProcessorCount - 1);
            double share = watch.Elapsed.TotalSeconds > 0.0
                ? cpuSeconds / watch.Elapsed.TotalSeconds : 0.0;
            // ⚠ Историй берётся ПОТРАЧЕННОЕ, а не «узлы × номинал»: при останове
            // по шуму (`T35`) у каждого узла своё число, и произведение врёт в
            // разы — а на нём стоит единственная величина, которой меряют код.
            double histories = matrix.HistoriesSpent > 0
                ? matrix.HistoriesSpent
                : (double)options.NodeCount * options.Histories;
            double flat = (double)matrix.Energies.Length * options.Histories;
            Console.WriteLine("   время    : {0:F1} с на часах, ядер {1:F1} из {2}{3}",
                              watch.Elapsed.TotalSeconds, share, threads,
                              share < 0.5 * threads ? "  — МАШИНУ ДЕЛИМ" : "");
            Console.WriteLine("   счёт     : {0:F1} с ЦП, {1:F2} мкс на историю  <- сравнивать надо ЭТО",
                              cpuSeconds, histories > 0.0 ? 1.0E6 * cpuSeconds / histories : 0.0);
            // (П45, 13.09.2026) Сетка κ пар считается ТЕМИ ЖЕ секундами ЦП, а в
            // «истории» выше НЕ входит. До П199 это было 9.6 М против 420 М (2 %);
            // с `AMBER147` на точку идут 4 истории на энергию плюс оценка
            // следующего события, и замер П221 02.10.2026 (`G1S_denta120_…_p24`,
            // 300 тыс. историй на узел) дал κ ≈ 560 с ЦП против 711 с всех узлов,
            // то есть ≈ 7 % при штатных 3 млн. У замера двух узлов по 400 k κ —
            // 92 % времени, и «мкс на историю» выходило 26 вместо 2.7. Называется
            // числом, чтобы мерящий видел, чем делили; замер узлов — с `--jnodes=0`.
            if (matrix.JointPoints > 0)
            {
                // (`AMBER147`, П199) Историй на точку — 2·узлов κ·(историй на энергию).
                int perPoint = matrix.JointMode == JointKappaMode.Adaptive
                    ? Math.Max(1, options.JointHistoriesPerPoint) : 1;
                Console.WriteLine(string.Format(CultureInfo.InvariantCulture,
                                  "   сетка κ  : {0:F0} точек по 2×{1} истории на энергию — в «мкс на историю» НЕ входят"
                                  + " (замер узлов — с --jnodes=0)",
                                  (double)matrix.JointPoints, perPoint));
            }

            // (`AMBER147`, П199) Режим таблицы κ и её шум ДО подстановки: у
            // точечной сцены κ ≡ 1 без таблицы, у сосуда — добор до цели и
            // гладкая подстановка шумных ячеек.
            if (matrix.JointMode == JointKappaMode.Point)
            {
                Console.WriteLine("   κ пар    : точечная сцена — κ ≡ 1, таблицы нет (AMBER147)");
            }
            else if (matrix.JointMode == JointKappaMode.Adaptive)
            {
                Console.WriteLine(string.Format(CultureInfo.InvariantCulture,
                                  "   κ пар    : цель {0:F1} %; шум ячеек ≥ 100 кэВ до подстановки — медиана {1:F2} %, max {2:F1} %;"
                                  + " подставлено ячеек {3} (из них ≥ 100 кэВ — в мерке {4})",
                                  options.JointNoiseTarget, matrix.JointRawMedianNoise, matrix.JointRawMaxNoise,
                                  matrix.JointSubstituted, matrix.JointCellsCounted));
            }

            // (`AMBER145`, П199) Пиковая эффективность по разрешению против Σ
            // канала `Peak` — у трёх энергий, чтобы было видно, что блок `EPRS`
            // доехал до файла и каков его ход.
            if (matrix.PeakEfficiencyResolution != null)
            {
                var sbPeak = new System.Text.StringBuilder();
                float[][] peakRows = matrix.ChannelRows[(int)EfficiencySimulator.ResponseChannel.Peak];
                foreach (double probeKev in new[] { 32.0, 60.0, 122.0, 662.0 })
                {
                    int node = 0;
                    for (int i = 1; i < matrix.Energies.Length; i++)
                    {
                        if (Math.Abs(matrix.Energies[i] - probeKev) < Math.Abs(matrix.Energies[node] - probeKev))
                        {
                            node = i;
                        }
                    }

                    double channel = 0.0;
                    foreach (float v in peakRows[node])
                    {
                        channel += v;
                    }

                    sbPeak.Append(string.Format(CultureInfo.InvariantCulture, "  {0:F1} кэВ {1:F4}",
                                                matrix.Energies[node],
                                                channel > 0.0 ? matrix.PeakEfficiencyResolution[node] / channel : 0.0));
                }

                Console.WriteLine("   ε_p разр.: {0}; ε_p(ПШПВ/2) / Σ канала Peak:{1}",
                                  matrix.PeakResolutionFromGeometry ? "допуск ПШПВ/2 геометрии" : "у геометрии нет разрешения — Σ канала Peak",
                                  sbPeak.ToString());
            }
            if (options.ContinuumErrorTarget > 0.0)
            {
                // ⛔ ЗНАК НАЗЫВАЕТСЯ СЛОВОМ, А НЕ ВЫВОДИТСЯ ЧИТАТЕЛЕМ ИЗ ЧИСЛА
                // (`S132`, 05.09.2026). Прежде здесь стояло «в {N} раза
                // дешевле» безусловно, и на физике 16 строка вышла «в 0.5 раза
                // дешевле» — при том, что догонка потратила 899.7 млн историй
                // против 420 млн плоских, то есть ВДВОЕ ДОРОЖЕ. Число было
                // верным, слово — нет, а решения принимаются по словам: ровно
                // на такой строке комментария и стояла посылка `S132`.
                double ratio = matrix.HistoriesSpent > 0
                    ? flat / matrix.HistoriesSpent : 0.0;
                // ⛔ `T246`: `F0`, а не `N0` — группировки разрядов быть не должно
                // (решение Amber 05.09.2026).
                Console.WriteLine(string.Format(CultureInfo.InvariantCulture,
                                  "   историй  : {0:F0} против {1:F0} плоских — в {2:F1} раза {3}; "
                                  + "самый дорогой узел {4:F0}",
                                  (double)matrix.HistoriesSpent, flat,
                                  ratio >= 1.0 ? ratio : (ratio > 0.0 ? 1.0 / ratio : 0.0),
                                  ratio >= 1.0 ? "дешевле" : "ДОРОЖЕ",
                                  (double)matrix.HistoriesWorstNode));
            }

            // `T43`: цена истории почти не зависит от энергии — значит время
            // съедает обход сцены, а не транспорт. Эти три числа говорят, сколько
            // его: сколько раз на историю спрошены область, граница и ослабление.
            if (ResponseMatrixBuilder.WalkHistories > 0)
            {
                double perHistory = (double)ResponseMatrixBuilder.WalkHistories;
                Console.WriteLine("   обход    : на историю {0:F1} шага границ, {1:F1} поиска области, "
                                  + "{2:F1} интерполяции μ, {3:F2} сбора пересечений",
                                  ResponseMatrixBuilder.WalkStep / perHistory,
                                  ResponseMatrixBuilder.WalkAt / perHistory,
                                  ResponseMatrixBuilder.WalkMu / perHistory,
                                  ResponseMatrixBuilder.WalkCollect / perHistory);
            }

            Console.WriteLine("   шум конт.: взвешенная {0:F2} %  {1}",
                              matrix.ContinuumWeightedError,
                              noisy ? string.Format(CultureInfo.InvariantCulture,
                                                    "ВЫШЕ ПОРОГА {0:F1} %", noiseLimit)
                                    : "тихо");
            // (`AMBER46`, П87) Q_k угловой корреляции — из тех же историй,
            // блок формата 9; печатается, чтобы было видно, что блок доехал
            // до файла: узел у 662 кэВ и худший шум по узлам.
            AngularAttenuation qk = matrix.AngularQk;
            if (qk != null && qk.Count == matrix.Energies.Length)
            {
                int i662 = 0;
                double worstQk = 0.0;
                for (int i = 0; i < qk.Count; i++)
                {
                    if (Math.Abs(qk.Energies[i] - 661.7) < Math.Abs(qk.Energies[i662] - 661.7)) i662 = i;
                    worstQk = Math.Max(worstQk, Math.Max(qk.Q2Err[i], qk.Q4Err[i]));
                }

                Console.WriteLine(string.Format(CultureInfo.InvariantCulture,
                                  "   Q_k      : узлов {0}; у {1:F1} кэВ Q2 {2:F4} ± {3:F4}, Q4 {4:F4} ± {5:F4}, Q2T {6:F4}, Q4T {7:F4}; худший шум Q_k {8:F4}",
                                  qk.Count, qk.Energies[i662], qk.Q2[i662], qk.Q2Err[i662], qk.Q4[i662], qk.Q4Err[i662],
                                  qk.Q2T[i662], qk.Q4T[i662], worstQk));
            }
            else
            {
                Console.WriteLine("   Q_k      : ⛔ БЛОКА НЕТ — построитель не положил таблицу угловой корреляции");
            }
            if (dump != null && matrix.NodeHistories != null)
            {
                string dumpPath = files.Count > 1
                    ? Path.Combine(Path.GetDirectoryName(dump) ?? ".",
                                   Path.GetFileNameWithoutExtension(dump) + "-" + key + ".csv")
                    : dump;
                using (var w = new StreamWriter(dumpPath, false, new UTF8Encoding(true)))
                {
                    // `seconds_wall` — время прохода узла по часам, не ЦП: при 15
                    // потоках на 8 ядрах завышено, но узлы между собой сравнимы.
                    // `dropped_pct` — замер к `S55`: доля историй аналоговой
                    // ветки, выброшенных правилом «округлилось в бин пика».
                    // (`AMBER46`) Q_k узла — те же числа, что в блоке ANGK файла.
                    w.WriteLine("node,energy_kev,histories,error_pct,seconds_wall,dropped,scored,dropped_pct,dropped_scat,scat_pct,q2,q4,dq2,dq4,q2t,q4t,dq2t,dq4t,eps_peak,eps_total,qk_histories");
                    long[] dropped = ResponseMatrixBuilder.NodeDropped;
                    long[] scored = ResponseMatrixBuilder.NodeScored;
                    long[] droppedScat = ResponseMatrixBuilder.NodeDroppedScattered;
                    for (int i = 0; i < matrix.Energies.Length; i++)
                    {
                        long d = dropped != null && i < dropped.Length ? dropped[i] : 0L;
                        long sc = scored != null && i < scored.Length ? scored[i] : 0L;
                        long ds = droppedScat != null && i < droppedScat.Length ? droppedScat[i] : 0L;
                        AngularAttenuation q = matrix.AngularQk;
                        bool hasQ = q != null && q.Count == matrix.Energies.Length;
                        w.WriteLine(string.Format(CultureInfo.InvariantCulture,
                            "{0},{1:F3},{2},{3:F3},{4:F3},{5},{6},{7:F3},{8},{9:F3},{10:R},{11:R},{12:R},{13:R},{14:R},{15:R},{16:R},{17:R},{18:R},{19:R},{20}",
                            i, matrix.Energies[i],
                            matrix.NodeHistories[i],
                            matrix.NodeErrors != null ? matrix.NodeErrors[i] : 0.0,
                            matrix.NodeSeconds != null ? matrix.NodeSeconds[i] : 0.0,
                            d, sc, d + sc > 0L ? 100.0 * d / (d + sc) : 0.0,
                            ds, d + sc > 0L ? 100.0 * ds / (d + sc) : 0.0,
                            hasQ ? q.Q2[i] : 0.0, hasQ ? q.Q4[i] : 0.0, hasQ ? q.Q2Err[i] : 0.0, hasQ ? q.Q4Err[i] : 0.0,
                            hasQ ? q.Q2T[i] : 0.0, hasQ ? q.Q4T[i] : 0.0, hasQ ? q.Q2TErr[i] : 0.0, hasQ ? q.Q4TErr[i] : 0.0,
                            hasQ ? q.PeakEff[i] : 0.0, hasQ ? q.TotalEff[i] : 0.0, hasQ ? q.Histories[i] : 0L));
                    }
                }

                Console.WriteLine("   раскладка: {0}", dumpPath);
            }

            Console.WriteLine("   файл     : {0} ({1:F1} МБ)",
                              outPath, new FileInfo(outPath).Length / 1048576.0);
            Console.WriteLine();
        }

        total.Stop();
        // Пропущенное называется ЧИСЛОМ, а не молчанием: «посчитано 0 из 45» —
        // это нормальный исход, когда ничего не менялось, и он должен читаться
        // как нормальный, а не как «проба не сработала».
        //
        // (П211, находка П209) Причины пропуска — порознь: прежняя строка
        // писала «(клеймо сошлось)» про ВСЕ пропуски, и матрица, оставленная
        // потому, что она ГУЩЕ штатной (`T36`), читалась как сошедшаяся по
        // клейму — то есть посчитанная ровно этой физикой и этими ключами.
        Console.WriteLine("матриц: {0} — посчитано {1}, пропущено {2}: клеймо сошлось {3}, гуще штатной {4};"
                          + " всего {5:F1} мин",
                          files.Count, built, skipped, skippedStamp, skippedDenser,
                          total.Elapsed.TotalMinutes);
        if (built == 0 && skipped > 0)
        {
            Console.WriteLine("ничего не изменилось — пересчитывать было нечего");
        }
        else if (skipped == 0 && built > 1)
        {
            Console.WriteLine("пересчитаны ВСЕ — значит изменилась картина целиком"
                              + " (версия физики или параметры расчёта)");
        }

        // ⛔ ТИХАЯ ПОТЕРЯ КВАНТА — ОТДЕЛЬНАЯ СТРОКА ОТЧЁТА (`A65`).
        // Очереди переноса конечны (вылеты и отложенные кванты истории), и
        // при переполнении квант отбрасывается. Замер 02.09.2026: на 59.5 и
        // 662 кэВ отброса нет вовсе, на 2614 — 3 кванта на 2 млн историй, то
        // есть 1.5e-6 на историю при шуме розыгрыша 0.5 %. Но молчащий отброс
        // однажды вырастет и никем не будет замечен, поэтому он печатается
        // ВСЕГДА, когда он ненулевой, — и печатается ДОЛЕЙ, а не штуками.
        long droppedTotal = EfficiencySimulator.TotalEscapeDropped
                       + EfficiencySimulator.TotalPendingDropped;
        if (droppedTotal > 0)
        {
            Console.WriteLine("⚠ отброшено переполнением очередей: вылетов {0}, отложенных {1}",
                              EfficiencySimulator.TotalEscapeDropped,
                              EfficiencySimulator.TotalPendingDropped);
        }

        // (`AMBER274`, `a274m`) Раздел слоя — своей строкой итога и своим кодом: «матриц посчитано 0» при ключе
        // слоя не должно читаться как «ничего не сделано».
        if (crystalOwn)
        {
            Console.WriteLine("раздел слоя кристалла (--crystal-own=1): посчитан у {0}, уже годен у {1},"
                              + " кристаллу не положен у {2}, НЕ СОБРАН у {3}",
                              layerAttached, layerKept, layerNone, layerFailed);
            if (layerFailed > 0)
            {
                Console.WriteLine("⛔ РАЗДЕЛ СЛОЯ НЕ СОБРАН — см. строки сцен выше");
                return 4;
            }
        }

        Console.WriteLine(quiet ? "ВСЕ СОШЛИСЬ" : "ЕСТЬ ШУМНЫЕ");
        return quiet ? 0 : 1;
    }
}

/// <summary>
/// (`AMBER274`, полоса `a274m` 14.11.2026) РАЗДЕЛ СЛОЯ собственной активности кристалла в файле матрицы склада —
/// ключ `--crystal-own=1`. Считает раздел тот же вход, что у замеров
/// (<see cref="ResponseMatrixBuilder.AttachCrystalSection"/>, ЦП, секунды на сцену), хранит файл матрицы
/// (хвост `CWNA` перед `ELSC`), берёт разбор сверкой клейма (<see cref="ResponseMatrix.CrystalSectionFor"/>).
///
/// ⛔ ПОСЧИТАННОЕ НЕ ПЕРЕСЧИТЫВАЕТСЯ (правило Amber 13.11.2026): у сцены с годной матрицей раздел дописывается к
/// готовому файлу. Сохранность всего прочего доказывается на месте: файл с разделом читается, раздел из него
/// снимается, запись без раздела обязана побайтно (sha256) равняться исходному файлу; не равна — исходный файл
/// возвращается, сцена идёт в «не собран».
///
/// ⛔ (`З2` критика `crit274f`, полоса `a274w` 14.11.2026) РЕЦЕПТ СЛОЯ — ПРИБОРА СЦЕНЫ, как у разбора. Разбор
/// (`CorpusFsaProbe`, приложение) привязывает матрицу через `FsaMatrixBinding.BindDevice` и сверяет раздел с рецептом
/// прибора спектра (источник QF альф, форма групп — поля `<Efficiency>`); раздел, собранный рецептом умолчания, у
/// прибора с источником QF отвергается (`OtherRecipe`). Поэтому проба берёт прибор сцены тем же путём, каким склад
/// раскладывается по guid (`mx_swap.py`): спектры сцены из `index.csv` каталога сцен, их узел `<Efficiency>`. Спектры
/// одной сцены, расходящиеся рецептом слоя, — отказ сцены (раздел в файле один). Нет `index.csv` или ни у одного
/// спектра нет `<Efficiency>` — рецепт без полей прибора (`ResponseCrystalSection.RecipeFor(geometry, null)`), как
/// прежде. Прибор читается только у сцен, чьему кристаллу слой положен: склад корпуса (таких сцен 0 из 51) не читает
/// ни одного спектра.
/// </summary>
static class CrystalLayer
{
    /// <summary>Раздел к матрице в памяти. Возвращает 1, если кристаллу слой положен, а раздел не собран.</summary>
    public static int Attach(GeometryModel geometry, string dir, string key, ResponseMatrix matrix, ref int attached, ref int none,
                             out string line)
    {
        if (!BecquerelMonitor.FullSpectrumAnalysis.CrystalOwnActivityBuilder.HasOwnActivity(geometry))
        {
            none++;
            line = "   слой     : собственной активности у кристалла нет — раздел не положен";
            return 0;
        }

        EfficiencyConfigData device;
        string deviceNote;
        if (!DeviceOf(dir, key, geometry, out device, out deviceNote))
        {
            line = "   слой     : ⛔ раздел НЕ СОБРАН — " + deviceNote;
            return 1;
        }

        int failed = AttachWith(geometry, device, matrix, ref attached, out line);
        line = "   прибор   : " + deviceNote + "\n" + line;
        return failed;
    }

    static int AttachWith(GeometryModel geometry, EfficiencyConfigData device, ResponseMatrix matrix, ref int attached, out string line)
    {
        var watch = Stopwatch.StartNew();
        ResponseMatrixBuilder.AttachCrystalSection(geometry, matrix, device);
        watch.Stop();
        CrystalSectionRefusal refusal;
        string detail;
        ResponseCrystalSection own = matrix.CrystalSectionFor(geometry, device, out refusal, out detail);
        if (own == null)
        {
            line = "   слой     : ⛔ раздел НЕ СОБРАН — " + ResponseCrystalSection.RefusalText(refusal, detail);
            return 1;
        }

        attached++;
        var names = new List<string>();
        foreach (CrystalOwnEntry entry in own.Entries)
        {
            names.Add(string.Format(CultureInfo.InvariantCulture, "{0} {1}", entry.Nuclide,
                                    entry.Free ? "свободная" : entry.ActivityBq.ToString("F4", CultureInfo.InvariantCulture) + " Бк"));
        }

        line = string.Format(CultureInfo.InvariantCulture,
                             "   слой     : раздел посчитан за {0:F1} с на часах (ЦП) — {1}; {2} историй на нуклид\n   клеймо сл.: {3}",
                             watch.Elapsed.TotalSeconds, string.Join(", ", names.ToArray()), own.Histories, own.Stamp);
        return 0;
    }

    /// <summary>
    /// Раздел к ГОТОВОМУ файлу матрицы: годен — не трогать; нет или негоден — посчитать и дописать, тело и раздел
    /// электрона не пересчитывая. Возвращает 1 при отказе.
    /// </summary>
    public static int Ensure(GeometryModel geometry, string dir, string key, ResponseMatrix have, string path,
                             ref int attached, ref int kept, ref int none)
    {
        CrystalSectionRefusal refusal;
        string detail;
        // (`a274w`, `З2`) прибор сцены — только там, где слой положен; иначе прибора не читаем вовсе
        EfficiencyConfigData device = null;
        if (BecquerelMonitor.FullSpectrumAnalysis.CrystalOwnActivityBuilder.HasOwnActivity(geometry))
        {
            string deviceNote;
            if (!DeviceOf(dir, key, geometry, out device, out deviceNote))
            {
                Console.WriteLine("   слой     : ⛔ ОТКАЗ — " + deviceNote + "; файл не тронут");
                return 1;
            }

            Console.WriteLine("   прибор   : " + deviceNote);
            have.ElectronSectionFor(geometry, out ElectronSectionRefusal electronRefusal);
            if (electronRefusal == ElectronSectionRefusal.OtherPhysics)
            {
                Console.WriteLine("   слой     : ⛔ ОТКАЗ — существующий ELSC посчитан с другой физикой. Требуется согласованный пересчёт разделов.");
                Console.WriteLine("   клеймо ELSC: " + have.ElectronSection.Stamp);
                return 1;
            }
        }

        if (have.CrystalSectionFor(geometry, device, out refusal, out detail) != null)
        {
            kept++;
            Console.WriteLine("   слой     : раздел в файле годен — не пересчитывается");
            return 0;
        }

        if (refusal == CrystalSectionRefusal.NoOwnActivity)
        {
            none++;
            Console.WriteLine("   слой     : собственной активности у кристалла нет — раздел не положен, файл не тронут");
            return 0;
        }

        Console.WriteLine("   слой     : в файле раздела нет или он негоден ({0}) — считается, тело и раздел электрона не пересчитываются",
                          ResponseCrystalSection.RefusalText(refusal, detail));

        // Эталон сохранности: исходный файл БЕЗ раздела слоя. Если раздела в нём не было — это он сам.
        string work = path + "." + Guid.NewGuid().ToString("N");
        string scratch = work + ".check";
        string candidate = work + ".new";
        ResponseCrystalSection originalSection = have.CrystalSection;
        string originalDamage = have.CrystalSectionDamage;
        int originalAttached = attached;
        bool published = false;
        try
        {
            string before = Sha256(path);
            string baseline = before;
            if (have.CrystalSection != null && have.CrystalSection.Count > 0)
            {
                // (Д2 критика `crit274m`) И в ветви замены: запись прочитанного обязана вернуть тот же файл —
                // иначе «файл без раздела слоя» мерился бы не с исходным файлом, а с тем, что о нём понял читатель.
                have.Save(scratch);
                string same = Sha256(scratch);
                if (same != before)
                {
                    Console.WriteLine("   слой     : ⛔ ОТКАЗ — запись прочитанной матрицы не равна файлу побайтно ({0} против {1});"
                                      + " заменять раздел в таком файле нельзя, файл не тронут", same, before);
                    return 1;
                }

                ResponseCrystalSection old = have.CrystalSection;
                have.CrystalSection = null;
                have.Save(scratch);
                baseline = Sha256(scratch);
                have.CrystalSection = old;
            }
            else if (refusal == CrystalSectionRefusal.Damaged)
            {
                // (Д1 критика `crit274m`) РАЗДЕЛ `CWNA` В ФАЙЛЕ ИСПОРЧЕН: читатель его снял, матрица годна. Побайтно
                // вернуть такой файл записью нельзя по построению (порченые байты не пишутся), поэтому эталон —
                // запись прочитанной матрицы без раздела, как в ветви замены; раздел считается заново и дописывается.
                Console.WriteLine("   слой     : раздел CWNA в файле испорчен ({0}) — чинится: эталон — прочитанная матрица без раздела",
                                  detail ?? "причина не названа");
                have.Save(scratch);
                baseline = Sha256(scratch);
            }
            else
            {
                // Запись прочитанного обязана вернуть тот же файл — иначе дописывать к нему нельзя.
                have.Save(scratch);
                string again = Sha256(scratch);
                if (again != before)
                {
                    Console.WriteLine("   слой     : ⛔ ОТКАЗ — запись прочитанной матрицы не равна файлу побайтно ({0} против {1});"
                                      + " дописывать раздел к такому файлу нельзя, файл не тронут", again, before);
                    return 1;
                }
            }

            string line;
            int failed = AttachWith(geometry, device, have, ref attached, out line);
            Console.WriteLine(line);
            if (failed != 0)
            {
                return 1;
            }

            have.Save(candidate);

            // Сверка: прочитать записанное, снять раздел, записать — обязан выйти эталон.
            ResponseMatrix back = ResponseMatrix.Load(candidate);
            ResponseCrystalSection read = back != null ? back.CrystalSectionFor(geometry, device, out refusal, out detail) : null;
            string stripped = null;
            if (back != null)
            {
                back.CrystalSection = null;
                back.Save(scratch);
                stripped = Sha256(scratch);
            }

            if (read == null || stripped != baseline)
            {
                Console.WriteLine("   слой     : ⛔ ОТКАЗ — {0}; исходный файл сохранён (sha256 {1})",
                                  read == null ? "записанный раздел не читается годным: " + ResponseCrystalSection.RefusalText(refusal, detail)
                                               : "файл без раздела слоя перестал равняться исходному (" + stripped + " против " + baseline + ")",
                                  before);
                return 1;
            }

            string replacementHash = Sha256(candidate);
            long replacementLength = new FileInfo(candidate).Length;
            if (Sha256(path) != before)
            {
                Console.WriteLine("   слой     : ⛔ ОТКАЗ — исходная матрица изменилась во время подготовки");
                return 1;
            }
            File.Replace(candidate, path, null);
            published = true;
            Console.WriteLine("   слой     : дописан; без раздела слоя файл побайтно прежний (sha256 {0}); новый sha256 {1}, {2:F1} МБ",
                              baseline, replacementHash, replacementLength / 1048576.0);
            return 0;
        }
        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
        {
            Console.Error.WriteLine("   слой     : ⛔ ОТКАЗ — " + ex.Message);
            return 1;
        }
        finally
        {
            if (!published)
            {
                have.CrystalSection = originalSection;
                have.CrystalSectionDamage = originalDamage;
                attached = originalAttached;
            }
            foreach (string temporary in new[] { scratch, candidate, scratch + ".tmp", candidate + ".tmp" })
            {
                try { File.Delete(temporary); }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                {
                    Console.Error.WriteLine("   временный файл остался — " + ex.Message);
                }
            }
        }
    }

    /// <summary>
    /// (`a274w`, `З2` критика `crit274f`) ПРИБОР СЦЕНЫ <paramref name="key"/> — узел `<Efficiency>` её спектров:
    /// `index.csv` каталога сцен <paramref name="dir"/> называет спектры сцены, сами спектры лежат в `spectra` рядом
    /// с каталогом сцен (раскладка корпуса; тот же путь у `mx_swap.py`, а разбор берёт ровно этот узел спектра —
    /// `rd.Efficiency`). Спектр читается тем же `XmlSerializer(ResultDataFile)`, что у `CorpusFsaProbe`. Спектры сцены
    /// с РАЗНЫМ рецептом слоя (`ResponseCrystalSection.RecipeFor` → `RecipeStamp`) — false и причина: раздел в файле
    /// один, и половина спектров его не взяла бы. Прибора нет — true и null (рецепт без полей прибора), с причиной.
    /// </summary>
    static bool DeviceOf(string dir, string key, GeometryModel geometry, out EfficiencyConfigData device, out string note)
    {
        device = null;
        string index = Path.Combine(dir, "index.csv");
        if (!File.Exists(index))
        {
            note = "в каталоге сцен нет index.csv — прибора сцены нет, рецепт слоя без полей прибора";
            return true;
        }

        string parent = Path.GetDirectoryName(Path.GetFullPath(dir).TrimEnd('\\', '/'));
        string spectra = Path.Combine(parent ?? "", "spectra");
        List<string[]> rows = ReadCsv(index);
        if (rows.Count == 0)
        {
            note = "index.csv пуст — прибора сцены нет, рецепт слоя без полей прибора";
            return true;
        }

        int geometryColumn = Array.IndexOf(rows[0], "geometry");
        int spectrumColumn = Array.IndexOf(rows[0], "spectrum");
        if (geometryColumn < 0 || spectrumColumn < 0)
        {
            note = "в index.csv нет столбцов geometry/spectrum — прибор сцены не найти";
            return false;
        }

        string firstName = null, firstRecipe = null;
        int agreed = 0;
        for (int i = 1; i < rows.Count; i++)
        {
            string[] row = rows[i];
            if (row.Length <= Math.Max(geometryColumn, spectrumColumn)
                || !string.Equals(row[geometryColumn], key, StringComparison.Ordinal))
            {
                continue;
            }

            string file = Path.Combine(spectra, row[spectrumColumn] + ".xml");
            if (!File.Exists(file))
            {
                continue;
            }

            EfficiencyConfigData eff = LoadEfficiency(file);
            if (eff == null)
            {
                continue;
            }

            string ignored;
            string recipe = BecquerelMonitor.FullSpectrumAnalysis.CrystalOwnActivityBuilder.RecipeStamp(
                ResponseCrystalSection.RecipeFor(geometry, eff, out ignored));
            if (device == null)
            {
                device = eff;
                firstName = row[spectrumColumn];
                firstRecipe = recipe;
            }
            else if (!string.Equals(recipe, firstRecipe, StringComparison.Ordinal))
            {
                note = string.Format(CultureInfo.InvariantCulture,
                                     "спектры сцены расходятся рецептом слоя: {0} «{1}» против {2} «{3}» — раздел в файле один",
                                     firstName, firstRecipe, row[spectrumColumn], recipe);
                device = null;
                return false;
            }

            agreed++;
        }

        if (device == null)
        {
            note = "ни один спектр сцены в index.csv не несёт <Efficiency> — рецепт слоя без полей прибора";
            return true;
        }

        note = string.Format(CultureInfo.InvariantCulture,
                             "<Efficiency> спектра {0} («{1}», источник QF «{2}»); рецептом сошлись спектров: {3}; рецепт {4}",
                             firstName, device.Name, device.AlphaQuenchingSource ?? "", agreed, firstRecipe);
        return true;
    }

    static EfficiencyConfigData LoadEfficiency(string path)
    {
        var serializer = new System.Xml.Serialization.XmlSerializer(typeof(ResultDataFile));
        using (FileStream stream = File.OpenRead(path))
        {
            var file = (ResultDataFile)serializer.Deserialize(stream);
            return file != null && file.ResultDataList != null && file.ResultDataList.Count > 0
                ? file.ResultDataList[0].Efficiency
                : null;
        }
    }

    /// <summary>CSV с кавычками (`index.csv` корпуса: последний столбец в кавычках и с запятыми); BOM снимается.</summary>
    static List<string[]> ReadCsv(string path)
    {
        var rows = new List<string[]>();
        foreach (string raw in File.ReadAllLines(path, Encoding.UTF8))
        {
            if (raw.Length == 0)
            {
                continue;
            }

            var cells = new List<string>();
            var cell = new StringBuilder();
            bool quoted = false;
            for (int i = 0; i < raw.Length; i++)
            {
                char c = raw[i];
                if (quoted)
                {
                    if (c == '"' && i + 1 < raw.Length && raw[i + 1] == '"') { cell.Append('"'); i++; }
                    else if (c == '"') quoted = false;
                    else cell.Append(c);
                }
                else if (c == '"') quoted = true;
                else if (c == ',') { cells.Add(cell.ToString()); cell.Clear(); }
                else cell.Append(c);
            }

            cells.Add(cell.ToString());
            rows.Add(cells.ToArray());
        }

        return rows;
    }

    static string Sha256(string path)
    {
        using (var sha = System.Security.Cryptography.SHA256.Create())
        using (FileStream stream = File.OpenRead(path))
        {
            var sb = new StringBuilder();
            foreach (byte b in sha.ComputeHash(stream))
            {
                sb.Append(b.ToString("x2", CultureInfo.InvariantCulture));
            }

            return sb.ToString();
        }
    }
}

/// <summary>
/// (`AMBER220`, П246) Приёмник отчётов хода для ключа `--progress`: печатает отчёт при
/// смене целого процента или фазы (узлы / «узлы досчитаны, κ») и ведёт самопроверку —
/// процент не убывает ни разу, а 100 % появляется ТОЛЬКО последним отчётом (решение Amber
/// 07.10.2026 «Узлы + блоки κ, план κ — предельный 96»). Зовётся из потоков счёта — замок.
/// </summary>
sealed class ProgressSink : IProgress<ResponseMatrixProgress>
{
    readonly TextWriter log;
    readonly object gate = new object();
    readonly Stopwatch watch = Stopwatch.StartNew();
    int reports, backwards, fullBeforeLast;
    double lastPercent = -1.0;
    bool lastPending;
    bool seenFull;

    public ProgressSink(TextWriter log) { this.log = log; }

    public void Report(ResponseMatrixProgress p)
    {
        lock (this.gate)
        {
            this.reports++;
            double percent = p.Percent;
            if (percent < this.lastPercent - 1e-9) this.backwards++;
            // 100 % до этого отчёта уже было — значит, полная полоса стояла, а работа шла.
            if (this.seenFull) this.fullBeforeLast++;
            if (percent >= 100.0 - 1e-9) this.seenFull = true;
            bool phase = p.JointPending != this.lastPending;
            if (phase || (int)percent != (int)this.lastPercent || this.reports == 1)
            {
                this.log.WriteLine(string.Format(CultureInfo.InvariantCulture,
                    "   ход {0,7:F1} с: {1,5:F1} % — узлы {2}/{3} (взято {4}), κ блоки {5}/{6} (план сейчас {7}){8}",
                    this.watch.Elapsed.TotalSeconds, percent, p.SettledNodes, p.TotalNodes, p.StartedNodes,
                    p.JointDone, p.JointPlanned, p.JointPlannedNow, p.JointPending ? " — ждём κ" : ""));
            }

            this.lastPercent = percent;
            this.lastPending = p.JointPending;
        }
    }

    public void Summary(TextWriter log)
    {
        lock (this.gate)
        {
            bool ok = this.backwards == 0 && this.fullBeforeLast == 0 && this.seenFull;
            log.WriteLine(string.Format(CultureInfo.InvariantCulture,
                "   ход: отчётов {0}, назад {1}, 100 % раньше последнего {2}, последний {3:F1} % — {4}",
                this.reports, this.backwards, this.fullBeforeLast, this.lastPercent,
                ok ? "ПОЛОСА ЧЕСТНАЯ" : "⛔ ПОЛОСА ВРЁТ"));
        }
    }
}
