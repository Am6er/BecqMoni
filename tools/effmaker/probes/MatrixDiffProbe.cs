using BecquerelMonitor.EfficiencyMaker;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

/// <summary>
/// Сравнение ДВУХ матриц отклика — приёмка правок, которые обязаны считать то
/// же самое (`T43`, ускорение обхода сцены).
///
/// Зачем отдельная проба. Ускоряя счёт, легко получить «быстро и не то», и
/// взвешенного шума на это НЕ ХВАТАЕТ: он говорит, насколько зашумлена матрица,
/// а не совпала ли она с прежней. Совпадение мерится строка к строке.
///
/// ⚠ Побитового совпадения требовать НЕЛЬЗЯ, и это не оговорка на всякий
/// случай. Аналоговая ветка континуума тянет пробег на КАЖДЫЙ шаг обхода
/// (`AnalogContinuumRun`), поэтому любая правка, меняющая ЧИСЛО шагов, меняет и
/// число розыгрышей — поток случайных чисел уходит целиком, и две матрицы
/// становятся двумя независимыми выборками одного и того же. Само по себе это
/// не порок: пробег экспоненциален, а экспонента без памяти — перезапуск её на
/// границе отрезка распределения не меняет.
///
/// Отсюда правило пользования: ЧИСЛО ЭТОЙ ПРОБЫ САМО ПО СЕБЕ НИЧЕГО НЕ ЗНАЧИТ.
/// Оно значит что-то только рядом со вторым числом — расхождением двух прогонов
/// ОДНОГО И ТОГО ЖЕ кода на разных зёрнах (`CorpusMatrixProbe --seed=`). Если
/// «было против стало» не больше, чем «зерно против зерна», — правка считает то
/// же самое. Если заметно больше — не то же.
///
///   matrixdiffprobe --a=было.rmx --b=стало.rmx [--min-sum=1e-6]
///
/// Печатается расхождение в ПРОЦЕНТАХ: пик (последний бин), сумма строки
/// (эффективность узла) и форма (L1 к сумме) — медиана и худший узел.
///
/// (`AMBER46`, П87 16.09.2026) Файл ПРЕЖНЕГО формата проба читает ради
/// сравнения — `ResponseMatrix.Load(…, legacyFormatForComparison:
/// ResponseMatrix.PreviousFormatVersion)`. Тогда прежним был 8, и матрица
/// формата 9 обязана была давать ТОТ ЖЕ отпечаток тела, а разница — только
/// блок Q_k. (`AMBER52`, П125 22.09.2026) С формата 10 прежний — 9, и тела по
/// отпечатку РАЗЛИЧНЫ ПО ПОСТРОЕНИЮ (седьмой канал `AnnihilationOutside`
/// вынут из `Compton`): сходиться обязаны Σ каналов узла (`Rows`, здесь —
/// «сумма строки», в шуме float32) и Q_k; побитовость каналов 0…5 ниже
/// порога пар меряет `ComptonMapProbe --compare=`. Блок Q_k сличается
/// отдельно: «есть у обеих / у одной / ни у одной», по узлам — побитово,
/// наибольшее |Δ| и в σ обеих; формат каждого файла печатается. Годным
/// старый файл от этого не становится — приложение его не читает.
/// </summary>
static class MatrixDiffProbe
{
    static double RowSum(float[] row)
    {
        double s = 0.0;
        foreach (float v in row) s += v;
        return s;
    }

    static int Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;

        string aPath = null, bPath = null;
        // (`AMBER160`, П221) Порог значимости узла по сумме строки A: узлы с откликом
        // практически ноль (у G1S24 на 6…7 кэВ — 1e-20: квант не проходит корпус)
        // пропускаются и пересчитываются отдельно. Относительное расхождение на них —
        // деление на ноль: CPU против GPU float там давал «2·10¹⁶ %» при разнице 1e-20.
        // 0 (умолчание) — прежнее поведение.
        double minSum = 0.0;
        foreach (string s in args)
        {
            if (s.StartsWith("--min-sum=", StringComparison.Ordinal))
                minSum = double.Parse(s.Substring(10), CultureInfo.InvariantCulture);
            else if (s.StartsWith("--a=", StringComparison.Ordinal)) aPath = s.Substring(4);
            else if (s.StartsWith("--b=", StringComparison.Ordinal)) bPath = s.Substring(4);
            else { Console.Error.WriteLine("неизвестный ключ: " + s); return 2; }
        }

        if (aPath == null || bPath == null)
        {
            Console.Error.WriteLine("нужны --a= и --b=");
            return 2;
        }

        if (!File.Exists(aPath) || !File.Exists(bPath))
        {
            Console.Error.WriteLine("нет файла: " + (File.Exists(aPath) ? bPath : aPath));
            return 2;
        }

        // Отказ чтения НАЗЫВАЕТ СЕБЯ (`A50`): «не прочиталась» без причины
        // заставляло угадывать между прежним форматом и обрубком.
        MatrixRefusal refusalA, refusalB;
        int formatA, formatB;
        ResponseMatrix a = ResponseMatrix.Load(aPath, out refusalA, out formatA, ResponseMatrix.PreviousFormatVersion);
        ResponseMatrix b = ResponseMatrix.Load(bPath, out refusalB, out formatB, ResponseMatrix.PreviousFormatVersion);
        if (a == null || b == null)
        {
            Console.Error.WriteLine(string.Format(
                "матрица не прочиталась: A {0}{1}, B {2}{3} (читаем формат {4})",
                refusalA, refusalA == MatrixRefusal.OldFormat ? " формат " + formatA : "",
                refusalB, refusalB == MatrixRefusal.OldFormat ? " формат " + formatB : "",
                ResponseMatrix.FormatVersion));
            return 2;
        }

        if (a.BinKev != b.BinKev)
        {
            Console.Error.WriteLine("разный шаг бина: A {0:R} кэВ, B {1:R} кэВ", a.BinKev, b.BinKev);
            return 2;
        }

        if (a.Energies.Length != b.Energies.Length)
        {
            Console.Error.WriteLine(string.Format("узлов разное число: {0} против {1} — сравнивать нечего",
                                                  a.Energies.Length, b.Energies.Length));
            return 2;
        }

        // ⛔ ПРОВЕРКА СЕТКИ И СТРОК, а не только ЧИСЛА узлов (`T111`, 31.08.2026).
        // Сверка выше спрашивала лишь `Energies.Length`, и на двух настоящих
        // матрицах корпуса (`G1S_point5` против `G1S_point25`) проба падала
        // НЕОБРАБОТАННЫМ `IndexOutOfRangeException` в `Main`: узлов поровну, а
        // строк у одной меньше. Падение — негодный способ сказать «сравнивать
        // нечего»: из него не видно ни причины, ни того, чем матрицы разошлись.
        //
        // ⚠ И совпадения ЧИСЛА узлов мало по существу. Строки сличаются по
        // НОМЕРУ узла, поэтому при разных ЭНЕРГИЯХ узлов сравнение вышло бы
        // бессмысленным молча: строка i у A и строка i у B — про разные энергии.
        if (a.Rows == null || b.Rows == null)
        {
            Console.Error.WriteLine("у одной из матриц нет строк вовсе — сравнивать нечего");
            return 2;
        }

        if (a.Rows.Length < a.Energies.Length || b.Rows.Length < b.Energies.Length)
        {
            Console.Error.WriteLine(string.Format(
                "строк меньше, чем узлов: A {0} строк при {1} узлах, B {2} при {3} — сравнивать нечего",
                a.Rows.Length, a.Energies.Length, b.Rows.Length, b.Energies.Length));
            return 2;
        }

        for (int i = 0; i < a.Energies.Length; i++)
        {
            if (Math.Abs(a.Energies[i] - b.Energies[i]) > 1e-6)
            {
                Console.Error.WriteLine(string.Format(
                    "сетки узлов РАЗНЫЕ: узел {0} — {1:F3} кэВ против {2:F3} кэВ. Строки сличаются по номеру "
                    + "узла, значит сравнение сравнивало бы разные энергии.",
                    i, a.Energies[i], b.Energies[i]));
                return 2;
            }

        }

        // ⛔ ПУСТОЙ УЗЕЛ — НОРМА, А НЕ ПОВОД ОТКАЗАТЬ. У всех матриц корпуса
        // нулевой узел (5 кэВ) пуст: отклика там нет. Именно на нём проба и
        // падала — `ra[ra.Length - 1]` на строке нулевой длины. Отказывать на
        // таком узле значило бы сделать пробу бесполезной на настоящих
        // матрицах, то есть сторожем, который отказывает всегда. Пустые узлы
        // ПРОПУСКАЮТСЯ и ПЕРЕСЧИТЫВАЮТСЯ, а число их печатается: молча
        // выбрасывать часть сетки нельзя, читатель обязан знать, по скольким
        // узлам считалась медиана.
        int skipped = 0, belowMin = 0;
        var live = new List<int>();
        for (int i = 0; i < a.Energies.Length; i++)
        {
            int lengthA = a.Rows[i]?.Length ?? 0;
            int lengthB = b.Rows[i]?.Length ?? 0;
            if (lengthA != lengthB)
            {
                Console.Error.WriteLine("узел {0} ({1:F3} кэВ): длины строк A {2}, B {3}",
                                        i, a.Energies[i], lengthA, lengthB);
                return 2;
            }
            if (lengthA == 0)
            {
                skipped++;
            }
            else if (minSum > 0.0 && RowSum(a.Rows[i]) < minSum)
            {
                belowMin++;
            }
            else
            {
                live.Add(i);
            }
        }

        if (live.Count == 0)
        {
            Console.Error.WriteLine("у обеих матриц пусты ВСЕ узлы — сравнивать нечего");
            return 2;
        }

        Console.WriteLine("Расхождение двух матриц (T43)");
        Console.WriteLine("  A: {0}  (формат {1}{2})", Path.GetFileName(aPath), formatA,
                          formatA == ResponseMatrix.FormatVersion ? "" : " — ПРЕЖНИЙ, прочитан только для сравнения");
        Console.WriteLine("  B: {0}  (формат {1}{2})", Path.GetFileName(bPath), formatB,
                          formatB == ResponseMatrix.FormatVersion ? "" : " — ПРЕЖНИЙ, прочитан только для сравнения");
        // Взвешенный шум и потраченные истории в файле НЕ ХРАНЯТСЯ (см.
        // `ResponseMatrix.Save`), поэтому здесь их нет и выдумывать нечего:
        // шум печатает та проба, которая матрицу построила.
        Console.WriteLine("  клейма {0}", a.Stamp == b.Stamp ? "одинаковые" : "РАЗНЫЕ — считались не из одного");
        if (a.Stamp != b.Stamp)
        {
            // ⛔ «РАЗНЫЕ» без самих клейм — признак без читателя (`T111`).
            // Отпечаток есть `phys=<версия>;<хэш геометрии и настроек>`, и по
            // нему видно, РАСХОДИТСЯ ли физика или геометрия: 31.08.2026 матрица,
            // посчитанная из `G1S_point5.in`, не принялась спектром корпуса, и
            // без печати клейм причину пришлось бы угадывать.
            Console.WriteLine("     A: {0}", a.Stamp ?? "(нет)");
            Console.WriteLine("     B: {0}", b.Stamp ?? "(нет)");
            Console.WriteLine("  настройки, которыми матрицы считались:");
            Console.WriteLine("     A: {0}", Describe(a.Options));
            Console.WriteLine("     B: {0}", Describe(b.Options));
        }

        // ⛔ ОТПЕЧАТОК ТЕЛА — ВТОРОЕ УТВЕРЖДЕНИЕ, НЕЗАВИСИМОЕ ОТ КЛЕЙМА (`A121`,
        // решение Amber 05.09.2026). Одинаковое клеймо не обещает одинаковых
        // чисел (`A104`), а численная сверка ниже говорит «насколько», но не
        // «побайтно ли». Отпечаток пересчитан `Load` по байтам файла; рядом —
        // записанный в хвосте, и их расхождение значит, что тело правлено
        // после записи. Файл до 05.09.2026 хвоста не несёт — «нет», не отказ.
        Console.WriteLine("  отпечаток тела (SHA-256 сетки и строк):");
        Console.WriteLine("     A: {0}", Fingerprint(a));
        Console.WriteLine("     B: {0}", Fingerprint(b));
        bool bodiesKnown = a.BodyFingerprint != null && b.BodyFingerprint != null;
        bool bodiesSame = bodiesKnown && a.BodyFingerprint == b.BodyFingerprint;
        Console.WriteLine("  {0}", !bodiesKnown ? "тела не сверены: отпечаток не снялся"
                                  : bodiesSame ? "ТЕЛА ТОЖДЕСТВЕННЫ (побайтно, по отпечатку)"
                                               : "ТЕЛА РАЗЛИЧНЫ (по отпечатку)");
        bool corrupt = (a.StoredBodyFingerprint != null && !a.BodyFingerprintMatches)
                       || (b.StoredBodyFingerprint != null && !b.BodyFingerprintMatches);
        if (corrupt)
        {
            Console.WriteLine("  ⛔ ОТПЕЧАТОК НЕ СХОДИТСЯ С ЗАПИСАННЫМ: тело файла правлено после записи");
        }

        // (`AMBER46`) Блок Q_k — ОТДЕЛЬНО от тела: он в отпечаток не входит
        // нарочно, и «тело побайтно, Q_k добавлен» — штатный итог сравнения
        // матрицы формата 8 с её пересчётом форматом 9.
        CompareAngular(a, b);
        Console.WriteLine();

        int n = live.Count;
        var peak = new double[n];
        var sum = new double[n];
        var shape = new double[n];
        var peakSigned = new double[n];
        var sumSigned = new double[n];
        var shapeNorm = new double[n];
        var peakFracA = new double[n];
        var peakFracB = new double[n];
        int wp = 0, ws = 0, wf = 0, wn = 0;

        for (int i = 0; i < n; i++)
        {
            int node = live[i];
            float[] ra = a.Rows[node], rb = b.Rows[node];
            int m = ra.Length;
            double sa = 0.0, sb = 0.0, l1 = 0.0;
            for (int k = 0; k < m; k++)
            {
                sa += ra[k];
                sb += rb[k];
                l1 += Math.Abs(ra[k] - rb[k]);
            }

            double pa = ra[ra.Length - 1], pb = rb[rb.Length - 1];
            peakSigned[i] = pa > 0.0 ? 100.0 * (pb - pa) / pa : 0.0;
            sumSigned[i] = sa > 0.0 ? 100.0 * (sb - sa) / sa : 0.0;
            peak[i] = Math.Abs(peakSigned[i]);
            sum[i] = Math.Abs(sumSigned[i]);
            shape[i] = sa > 0.0 ? 100.0 * l1 / sa : 0.0;
            if (peak[i] > peak[wp]) wp = i;
            if (sum[i] > sum[ws]) ws = i;
            if (shape[i] > shape[wf]) wf = i;

            // ⛔ ФОРМА ОТДЕЛЬНО ОТ МАСШТАБА (`T111`, 31.08.2026). Строки выше
            // считаны БЕЗ нормировки, и для двух прогонов ОДНОЙ геометрии это
            // верно: масштаб у них общий. Но матрицы РАЗНЫХ постановок
            // различаются прежде всего телесным углом — у пары `G1S_point5` и
            // `G1S_point25` сумма расходится на 92 %, — и все три числа выше
            // меряют тогда одно только расстояние до источника. Фиту же
            // масштаб безразличен: амплитуда образа свободна. Поэтому строки
            // сличаются ЕЩЁ РАЗ, приведёнными к единичной сумме, и рядом
            // печатается доля пика — она от нормировки не зависит вовсе.
            shapeNorm[i] = (sa > 0.0 && sb > 0.0) ? 100.0 * NormalizedL1(ra, rb, m, sa, sb) : 0.0;
            peakFracA[i] = sa > 0.0 ? pa / sa : 0.0;
            peakFracB[i] = sb > 0.0 ? pb / sb : 0.0;
            if (shapeNorm[i] > shapeNorm[wn]) wn = i;
        }

        if (skipped > 0)
        {
            Console.WriteLine("узлов пустых и пропущенных: {0} из {1} (у обеих матриц строка нулевой длины)",
                              skipped, a.Energies.Length);
        }

        if (minSum > 0.0)
        {
            Console.WriteLine("узлов ниже порога значимости (Σ строки A < {0:G3}): {1} — в мерке не участвуют",
                              minSum, belowMin);
        }

        Console.WriteLine("расхождение по {0} узлам, % (медиана / худший):", n);
        Console.WriteLine("   пик       : {0:F3} / {1:F3}   (узел {2}, {3:F0} кэВ)",
                          Median(peak), peak[wp], live[wp], a.Energies[live[wp]]);
        Console.WriteLine("   сумма     : {0:F3} / {1:F3}   (узел {2}, {3:F0} кэВ)",
                          Median(sum), sum[ws], live[ws], a.Energies[live[ws]]);
        Console.WriteLine("   форма, L1 : {0:F2}  / {1:F2}    (узел {2}, {3:F0} кэВ)",
                          Median(shape), shape[wf], live[wf], a.Energies[live[wf]]);

        // ФОРМА БЕЗ МАСШТАБА — единственное, что видит фит со свободной
        // амплитудой. Для двух прогонов одной геометрии эта строка почти
        // повторяет предыдущую; для двух РАЗНЫХ постановок только она и
        // осмысленна.
        Console.WriteLine();
        Console.WriteLine("ФОРМА БЕЗ МАСШТАБА (строки приведены к единичной сумме):");
        Console.WriteLine("   L1        : {0:F2}  / {1:F2}    (узел {2}, {3:F0} кэВ)",
                          Median(shapeNorm), shapeNorm[wn], live[wn], a.Energies[live[wn]]);
        double fa = Median(peakFracA), fb = Median(peakFracB);
        Console.WriteLine("   доля пика : A {0:F4}, B {1:F4}  (медиана по узлам; отношение B/A {2:F4})",
                          fa, fb, fa > 0.0 ? fb / fa : 0.0);

        // СМЕЩЕНИЕ — то, ради чего эта проба и написана. Величина расхождения
        // говорит только «пересдали карты»; вопрос же в другом — не сдвинулось
        // ли СРЕДНЕЕ. У каждого узла свой поток случайных чисел, поэтому знаки
        // независимы, и среднее по узлам чувствительнее одиночного узла в
        // корень из их числа. Смещение видно, когда среднее вылезает за свою
        // же ошибку; «0.3 ± 0.4» — это ноль, «2.1 ± 0.4» — это не ноль.
        double mp, ep, ms, es;
        MeanAndError(peakSigned, out mp, out ep);
        MeanAndError(sumSigned, out ms, out es);
        Console.WriteLine();
        Console.WriteLine("СМЕЩЕНИЕ B относительно A, % (среднее по узлам ± ошибка среднего):");
        Console.WriteLine("   пик       : {0,7:F3} ± {1:F3}{2}", mp, ep, Verdict(mp, ep));
        Console.WriteLine("   сумма     : {0,7:F3} ± {1:F3}{2}", ms, es, Verdict(ms, es));

        // (`AMBER160`, П221) Доля пика ПАРНО: строка «доля пика» выше сравнивает две
        // МЕДИАНЫ разных выборок, и сдвиг медианы не отличить от шума. Здесь — среднее
        // по узлам относительной разности долей (B/A − 1) со своей ошибкой.
        var fracSigned = new double[n];
        for (int i = 0; i < n; i++)
        {
            fracSigned[i] = peakFracA[i] > 0.0 ? 100.0 * (peakFracB[i] / peakFracA[i] - 1.0) : 0.0;
        }

        double mf, ef;
        MeanAndError(fracSigned, out mf, out ef);
        Console.WriteLine("   доля пика : {0,7:F3} ± {1:F3}{2}  (парно, B/A − 1)", mf, ef, Verdict(mf, ef));
        Console.WriteLine();
        Console.WriteLine("⚠ сравнивать ЭТИ числа надо с такими же для двух зёрен одного кода");

        // Код 1 — ТОЛЬКО за тело, не отвечающее своему же хвосту: это порча
        // файла, а не расхождение прогонов. Разные тела у двух матриц — штатный
        // предмет этой пробы, и кодом их не судят.
        return corrupt ? 1 : 0;
    }

    /// <summary>
    /// Блок Q_k двух матриц (`AMBER46`): есть ли, и насколько расходится по
    /// узлам — побитово, наибольшее |Δ| и в σ обеих (для двух зёрен одного
    /// кода ожидание — в 3 σ; для того же зерна и числа историй — до бита).
    /// </summary>
    static void CompareAngular(ResponseMatrix a, ResponseMatrix b)
    {
        AngularAttenuation qa = a.AngularQk, qb = b.AngularQk;
        Console.WriteLine("  блок Q_k угловой корреляции (формат 9):");
        if (qa == null && qb == null)
        {
            Console.WriteLine("     нет ни у одной");
            return;
        }

        if (qa == null || qb == null)
        {
            AngularAttenuation q = qa ?? qb;
            Console.WriteLine("     Q_k ДОБАВЛЕН у {0}: у {1} блока нет (прежний формат либо собрана не построителем), у {0} {2} узлов",
                              qa == null ? "B" : "A", qa == null ? "A" : "B", q.Count);
            int i662 = 0;
            for (int i = 0; i < q.Count; i++)
            {
                if (Math.Abs(q.Energies[i] - 661.7) < Math.Abs(q.Energies[i662] - 661.7)) i662 = i;
            }

            Console.WriteLine("     у узла {0:F1} кэВ: Q2 {1:F4} ± {2:F4}, Q4 {3:F4} ± {4:F4}, Q2T {5:F4}, Q4T {6:F4}, историй {7}",
                              q.Energies[i662], q.Q2[i662], q.Q2Err[i662], q.Q4[i662], q.Q4Err[i662],
                              q.Q2T[i662], q.Q4T[i662], q.Histories[i662]);
            return;
        }

        if (qa.Count != qb.Count)
        {
            Console.WriteLine("     узлов РАЗНОЕ число: A {0}, B {1}", qa.Count, qb.Count);
            return;
        }

        int bitwise = 0, worstNode = 0;
        double worstAbs = 0.0, worstSigma = 0.0;
        for (int i = 0; i < qa.Count; i++)
        {
            bool same = qa.Q2[i] == qb.Q2[i] && qa.Q4[i] == qb.Q4[i] && qa.Q2T[i] == qb.Q2T[i] && qa.Q4T[i] == qb.Q4T[i]
                        && qa.Q2Err[i] == qb.Q2Err[i] && qa.Q4Err[i] == qb.Q4Err[i]
                        && qa.PeakEff[i] == qb.PeakEff[i] && qa.TotalEff[i] == qb.TotalEff[i]
                        && qa.Histories[i] == qb.Histories[i];
            if (same) bitwise++;
            double[] da = { qa.Q2[i] - qb.Q2[i], qa.Q4[i] - qb.Q4[i], qa.Q2T[i] - qb.Q2T[i], qa.Q4T[i] - qb.Q4T[i] };
            double[] sa = { qa.Q2Err[i], qa.Q4Err[i], qa.Q2TErr[i], qa.Q4TErr[i] };
            double[] sb = { qb.Q2Err[i], qb.Q4Err[i], qb.Q2TErr[i], qb.Q4TErr[i] };
            for (int c = 0; c < 4; c++)
            {
                double d = Math.Abs(da[c]);
                double s = Math.Sqrt(sa[c] * sa[c] + sb[c] * sb[c]);
                double z = s > 0.0 ? d / s : (d > 0.0 ? double.PositiveInfinity : 0.0);
                if (d > worstAbs) worstAbs = d;
                if (z > worstSigma) { worstSigma = z; worstNode = i; }
            }
        }

        Console.WriteLine("     есть у обеих, узлов {0}: побитово {1}; наибольшее |Δ| {2:F5}, худший узел в σ {3} (узел {4}, {5:F1} кэВ)",
                          qa.Count, bitwise, worstAbs,
                          double.IsInfinity(worstSigma) ? "∞ (σ = 0)" : worstSigma.ToString("F2", CultureInfo.InvariantCulture),
                          worstNode, qa.Energies[worstNode]);
    }

    /// <summary>Отпечаток тела словами: пересчитанный, и сходится ли с записанным.</summary>
    static string Fingerprint(ResponseMatrix m)
    {
        if (m.BodyFingerprint == null)
        {
            return "(не снялся)";
        }

        string head = m.BodyFingerprint.Substring(0, 16) + "…";
        if (m.StoredBodyFingerprint == null)
        {
            return head + "  в файле не записан (файл до 05.09.2026)";
        }

        return head + (m.BodyFingerprintMatches
            ? "  сходится с записанным"
            : "  НЕ СХОДИТСЯ с записанным " + m.StoredBodyFingerprint.Substring(0, 16) + "…");
    }

    static string Verdict(double mean, double error)
    {
        double t = error > 0.0 ? Math.Abs(mean) / error : 0.0;
        if (t <= 2.0) return "   — ноль в пределах ошибки";
        return t <= 3.0 ? "   — на грани, мерить гуще" : "   — СМЕЩЕНИЕ, это не пересдача карт";
    }

    static void MeanAndError(double[] v, out double mean, out double error)
    {
        mean = 0.0;
        error = 0.0;
        if (v.Length == 0)
        {
            return;
        }

        foreach (double x in v) mean += x;
        mean /= v.Length;
        if (v.Length < 2)
        {
            return;
        }

        double s2 = 0.0;
        foreach (double x in v) s2 += (x - mean) * (x - mean);
        error = Math.Sqrt(s2 / (v.Length - 1) / v.Length);
    }

    /// <summary>
    /// Настройки, которыми матрица считалась. Нужны рядом с клеймом: клеймо
    /// хэширует геометрию И настройки, поэтому «клейма РАЗНЫЕ» само по себе не
    /// говорит, разошлась ли сцена или ключи счёта (`T111`).
    /// </summary>
    static string Describe(ResponseMatrixOptions o)
    {
        if (o == null)
        {
            return "(в файле нет)";
        }

        // ⚠ Зерно печатается ИЗ ФАЙЛА, и это не украшение: оно входит в клеймо,
        // а вот пишется ли оно в файл — вопрос, который здесь и виден.
        return string.Format(CultureInfo.InvariantCulture,
                             "узлов {0}, {1:G6}–{2:G6} кэВ, бин {3:G6} кэВ, историй {4}, зерно {5}",
                             o.NodeCount, o.MinEnergyKev, o.MaxEnergyKev, o.BinKev, o.Histories, o.Seed);
    }

    /// <summary>
    /// Расстояние L1 между двумя строками, приведёнными к единичной сумме, —
    /// то есть расхождение ФОРМЫ без масштаба. Величина лежит в 0…2 (полное
    /// несовпадение двух распределений даёт 2), поэтому наверху она умножается
    /// на 100 и читается как проценты «до двухсот».
    /// </summary>
    static double NormalizedL1(float[] ra, float[] rb, int m, double sa, double sb)
    {
        double d = 0.0;
        for (int k = 0; k < m; k++)
        {
            d += Math.Abs(ra[k] / sa - rb[k] / sb);
        }

        return d;
    }

    static double Median(double[] v)
    {
        var c = (double[])v.Clone();
        Array.Sort(c);
        return c.Length == 0 ? 0.0
             : (c.Length % 2 == 1 ? c[c.Length / 2] : 0.5 * (c[c.Length / 2 - 1] + c[c.Length / 2]));
    }
}
