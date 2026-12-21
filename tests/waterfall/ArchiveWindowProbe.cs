using System;
using System.Collections;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using Aswf;

// Compile beside an isolated Release build with csc /r:BecquerelMonitor.exe.
// Arguments: fresh fixture directory, optionally an existing ASWF v7 recording.
static class ArchiveWindowProbe
{
    static readonly DateTime Epoch = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc);
    const BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;
    static Type BM(string name) => typeof(Spectrum).Assembly.GetType("BecquerelMonitor." + name, true);
    static readonly Type Scan = BM("WaterfallSearch"), Doc = BM("DocWaterfall");
    static T Field<T>(object o, string name) => (T)o.GetType().GetField(name, All).GetValue(o);
    static void Set(object o, string name, object value) => o.GetType().GetField(name, All).SetValue(o, value);
    static string Note(object result, object hit) =>
        (string)Doc.GetMethod("ArchiveWindowNote", All).Invoke(null, new[] { result, hit });
    static string Evidence(object result, object hit) =>
        (string)Doc.GetMethod("SearchEvidence", All).Invoke(null, new[] { result, hit });
    static void Check(bool ok, string detail)
    {
        if (!ok) throw new Exception(detail);
    }

    static object Study(string path, int model = 0)
    {
        var settings = Activator.CreateInstance(Scan.GetNestedType("Settings", All), true);
        Set(settings, "Model", model);
        Set(settings, "Threshold", 5.0);
        Set(settings, "Extended", false);
        using (var reader = (IDisposable)Activator.CreateInstance(BM("AswfV7Reader"), All, null, new object[] { path }, null))
        {
            long count = (long)BM("IWaterfallReader").GetProperty("Count").GetValue(reader);
            return Scan.GetMethod("Study", All).Invoke(null, new object[] {
                reader, 0L, count - 1, -1, -1, CancellationToken.None, null, settings });
        }
    }

    enum Case { Continuous, Session, Sequence, Pause, Restart }

    static object Fixture(string dir, Case change)
    {
        string path = Path.Combine(dir, change + ".aswf");
        bool sessionChange = change == Case.Session || change == Case.Restart;
        bool pause = change == Case.Pause || change == Case.Restart;
        using (var writer = AswfWriter.CreateLive(path, 1024))
        {
            long origin = (new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc) - Epoch).Ticks;
            for (uint i = 0; i < 128; i++)
            {
                bool second = i >= 64;
                var bins = new uint[1024];
                bins[100] = second ? 344u : 330u;
                bins[200] = second ? 516u : 495u;
                writer.Write(new Spectrum {
                    Session = second && sessionChange ? 2u : 1u,
                    Sequence = second && change == Case.Sequence ? i + 1 : i,
                    EndTicks = origin + ((i + 1) * 5L + (second && pause ? 43 : 0)) * TimeSpan.TicksPerSecond,
                    DurationUs = 5000000, Counts = bins });
            }
            writer.Complete();
        }
        var result = Study(path);
        Check(Field<IList>(result, "Periods").Count == 0, "short recording " + change);
        Check(Field<IList>(result, "Rises").Count == 0, "short recording rise " + change);
        bool split = change != Case.Continuous;
        Check(Field<long>(result, "Valid") == 128 && Field<long>(result, "Skipped") == 0, "coverage " + change);
        Check(Field<int>(result, "Segments") == (split ? 2 : 1), "segments " + change);
        Check(Field<long>(result, "SessionChanges") == (sessionChange ? 1 : 0), "sessions " + change);
        var gaps = Field<IList>(result, "Gaps");
        Check(gaps.Count == (split ? 1 : 0), "break count " + change);
        var hits = Field<IList>(result, "Hits");
        if (split)
        {
            Check(Field<long>(gaps[0], "First") == 64 && Field<long>(gaps[0], "Last") == 64 &&
                Field<string>(gaps[0], "Reason") == (sessionChange ? "StudySessionBreak" : "StudyBreak"),
                "break details " + change);
            Check(hits.Count == 0, "compared across " + change);
        }
        else
        {
            Check(hits.Count == 1, "continuous hit count");
            var h = hits[0];
            Check(Field<long>(h, "First") == 64 && Field<long>(h, "Last") == 127 &&
                Field<double>(h, "Observed") == 860 * 64 && Field<double>(h, "Expected") == 825 * 64 &&
                Math.Abs(Field<double>(h, "Score") - 6.82) < 0.02, "half-window comparison");
        }
        return result;
    }

    static void CheckOverview(string dir)
    {
        string path = Path.Combine(dir, "hours.aswf");
        var origin = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var time = origin;
        using (var writer = AswfWriter.CreateLive(path, 1024))
        {
            // Each complete hour has two different rates and exposures.
            // Weighted rates are 165 and 172 CPS. Row 17 is an incomplete hour.
            for (int i = 0; i < 17; i++)
            {
                if (i == 12) time = time.AddSeconds(61);
                int seconds = i % 2 == 0 ? 1200 : 2400;
                int rate = (i < 8 ? 165 : 172) + (i % 2 == 0 ? 2 : -1);
                var bins = new uint[1024];
                bins[100] = (uint)(seconds * rate);
                time = time.AddSeconds(seconds);
                writer.Write(new Spectrum {
                    Session = i < 4 ? 1u : i < 12 ? 2u : 3u, Sequence = (uint)i,
                    EndTicks = (time - Epoch).Ticks, DurationUs = (ulong)seconds * 1000000, Counts = bins });
            }
            writer.Complete();
        }
        var result = Study(path);
        var periods = Field<IList>(result, "Periods");
        Check(periods.Count == 3 && Field<long>(result, "Valid") == 17, "overview coverage");
        for (int i = 0; i < periods.Count; i++)
        {
            object p = periods[i];
            int first = i == 0 ? 0 : i == 1 ? 8 : 12;
            int hours = i == 0 ? 4 : 2;
            var start = origin.AddHours(first / 2).AddSeconds(i == 2 ? 61 : 0);
            Check(Field<long>(p, "First") == first && Field<long>(p, "Last") == first + 2 * hours - 1 &&
                Field<int>(p, "Hours") == hours && Field<DateTime>(p, "Start") == start &&
                Field<DateTime>(p, "End") == start.AddHours(hours), "period boundaries " + i);
            Check(Field<double>(p, "Seconds") == hours * 3600 &&
                Field<double>(p, "Counts") == (i == 0 ? 165 : 172) * hours * 3600, "exposure weighting " + i);
            Check(Field<int>(p, "Sessions") == (i == 0 ? 1 : 0) &&
                (i == 0 || Field<bool>(p, "BreakBefore") == (i == 2)), "period continuity " + i);
        }
        var overview = Field<object>(result, "Overview");
        Check((long)overview.GetType().GetProperty("OmittedRows", All).GetValue(overview) == 1 &&
            (double)overview.GetType().GetProperty("OmittedSeconds", All).GetValue(overview) == 1200, "partial hour");
        var rise = Field<IList>(result, "Rises").Cast<object>().Single();
        Check(Field<int>(rise, "StepHours") == 1 && Field<long>(rise, "First") == 8 &&
            Field<long>(rise, "Last") == 11 && Field<double>(rise, "Observed") == 172 * 7200 &&
            Field<double>(rise, "Expected") == 165 * 7200, "hourly rise");
        Console.WriteLine("PASS overview: step, weighted rates, session, pause, partial hour");
    }

    static object RateSeries(string dir, string name, int rows, int seconds, Func<int, int> rate, int bad = -1,
        Func<int, int> countAdjustment = null)
    {
        string path = Path.Combine(dir, name + ".aswf");
        using (var writer = AswfWriter.CreateLive(path, 16))
        {
            long origin = (new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc) - Epoch).Ticks;
            for (int i = 0; i < rows; i++)
            {
                var bins = new uint[16];
                bins[5] = checked((uint)(rate(i) * seconds + (countAdjustment == null ? 0 : countAdjustment(i))));
                var row = new Spectrum {
                    Session = 1, Sequence = (uint)i, EndTicks = origin + (i + 1L) * seconds * TimeSpan.TicksPerSecond,
                    DurationUs = (ulong)seconds * 1000000, Counts = bins };
                if (i == bad) row.Fields[4] = new byte[] { 4, 0, 0, 0, 0, 0, 0, 0 }; // Data loss.
                writer.Write(row);
            }
            writer.Complete();
        }
        var result = Study(path);
        int skipped = bad < 0 ? 0 : 1;
        Check(Field<long>(result, "Valid") == rows - skipped && Field<long>(result, "Skipped") == skipped,
            name + " coverage");
        return result;
    }

    static void CheckRiseCases(string dir)
    {
        // Appending one background bin must not erase a sustained two-bin step.
        foreach (int hours in new[] { 4, 6, 5 })
        {
            var shortRun = RateSeries(dir, "short-rise-" + hours, hours, 3600,
                i => i == 2 || i == 3 ? 172 : 165);
            var marks = Field<IList>(shortRun, "Rises");
            Check(marks.Count == 1 && Field<long>(marks[0], "First") == 2 &&
                Field<long>(marks[0], "Last") == 3, "two-hour step in " + hours + " hours");
        }
        Console.WriteLine("PASS two-hour step with zero, one or two background hours appended");

        var uneven = RateSeries(dir, "eight-minute", 90, 480, i => i < 45 ? 165 : 172);
        var rise = Field<IList>(uneven, "Rises").Cast<object>().Single();
        Check(Field<long>(rise, "First") == 45 && Field<long>(rise, "Last") == 89 &&
            Field<double>(rise, "Observed") == 172 * 21600 && Field<double>(rise, "Expected") == 165 * 21600,
            "eight-minute rows");

        var peaked = RateSeries(dir, "initial-peak", 15, 3600,
            i => i < 4 || i >= 11 ? 165 : i == 4 ? 200 : 172);
        rise = Field<IList>(peaked, "Rises").Cast<object>().Single();
        Check(Field<long>(rise, "First") == 4 && Field<long>(rise, "Last") == 10 &&
            Field<long>(rise, "SearchLeft") == 0 && Field<double>(rise, "ReferenceSeconds") == 4 * 3600 &&
            Field<double>(rise, "Observed") == (200 + 6 * 172) * 3600 &&
            Field<double>(rise, "Expected") == 7 * 165 * 3600, "initial peak followed by plateau");

        var pulse = RateSeries(dir, "two-minute", 480, 60, i => i == 239 || i == 240 ? 585 : 165);
        Check(Field<IList>(pulse, "Periods").Count > 0 && Field<IList>(pulse, "Rises").Count == 0,
            "two minutes across an hour boundary must not become a two-hour rise");

        var descending = RateSeries(dir, "two-step-peak", 16, 3600,
            i => i < 4 || i >= 12 ? 165 : i == 4 ? 200 : i == 5 ? 195 : 172);
        rise = Field<IList>(descending, "Rises").Cast<object>().Single();
        Check(Field<long>(rise, "First") == 4 && Field<long>(rise, "Last") == 11 &&
            Field<double>(rise, "Exposure") == 8 * 3600 &&
            Field<double>(rise, "Observed") == (200 + 195 + 6 * 172) * 3600 &&
            Field<double>(rise, "Expected") == 8 * 165 * 3600, "two descending steps and plateau");
        var shoulder = RateSeries(dir, "falling-shoulder", 16, 3600,
            i => i < 4 || i >= 12 ? 165 : i < 6 || i >= 10 ? 168 : 172);
        rise = Field<IList>(shoulder, "Rises").Cast<object>().Single();
        Check(Field<long>(rise, "First") == 4 && Field<long>(rise, "Last") == 11,
            "retain the falling shoulder until the return to baseline");

        int[] ramp = { 229, 415, 602, 602, 415, 229 };
        var clean = RateSeries(dir, "flat-shoulders", 34 * 12, 300, i => 100,
            countAdjustment: i => i / 12 < 14 || i / 12 >= 20 ? 0 : ramp[i / 12 - 14]);
        rise = Field<IList>(clean, "Rises").Cast<object>().Single();
        Check(Field<long>(rise, "First") == 14 * 12 && Field<long>(rise, "Last") == 20 * 12 - 1,
            "a fitted curve must not extend into constant background");

        // An elevated intermediate plateau is not part of the reference.
        var weak = RateSeries(dir, "weak-plateau", 220, 3600, i => 0,
            countAdjustment: i => i < 200 ? 100 : i < 208 ? 124 : 400);
        Check(Field<IList>(weak, "Rises").Cast<object>().Any(h =>
            Field<int>(h, "StepHours") == 1 && Field<long>(h, "First") == 200 &&
            Field<long>(h, "Last") == 219), "weak leading plateau lost");
        var trim = BM("WaterfallCpsOverview").GetMethod("CanTrim", All);
        bool Allowed(int x, int y, int l, int r, bool evidence) =>
            (bool)trim.Invoke(null, new object[] { x, y, l, r, evidence });
        Check(Allowed(3, 16, 6, 0, true) && Allowed(3, 16, 0, 6, true) &&
            !Allowed(3, 16, 6, 1, true) && !Allowed(3, 16, 1, 0, false) &&
            !Allowed(0, int.MaxValue, int.MaxValue, int.MaxValue, true),
            "trim budget and evidence");

        var dip = RateSeries(dir, "one-hour-dip", 11, 3600, i => i == 4 ? 130 : 165);
        Check(Field<IList>(dip, "Rises").Count == 0, "recovery after one low hour");
        // Perturb the first minute of each quarter without changing any hourly total.
        var perturbed = RateSeries(dir, "two-minute-perturbed", 480, 60, i => i == 239 || i == 240 ? 585 : 165,
            countAdjustment: i => i % 15 != 0 ? 0 : i % 60 == 45 ? -300 : 100);
        Check(Field<IList>(perturbed, "Rises").Count == 0, "short pulse with quarter-hour variation");
        Console.WriteLine("PASS two-step peak, recovery after dip, perturbed two-minute pulse");

        var sparse = RateSeries(dir, "sparse-pulses", 480, 60,
            i => i == 240 || i == 255 || i == 300 || i == 315 || i == 330 ? 585 : 165);
        Check(Field<IList>(sparse, "Rises").Count == 0, "isolated pulses within two hours");

        var pulses = RateSeries(dir, "pulses-before-rise", 600, 60,
            i => i >= 480 ? 180 : i >= 240 && i % 60 == 0 ? 585 : 165);
        rise = Field<IList>(pulses, "Rises").Cast<object>().Single();
        Check(Field<long>(rise, "First") == 480 && Field<long>(rise, "Last") == 599,
            "rejected pulse train must not consume a sustained step");

        var stable = RateSeries(dir, "stable", 480, 60, i => 165);
        Check(Field<IList>(stable, "Periods").Count == 1 && Field<IList>(stable, "Rises").Count == 0 &&
            Field<IList>(stable, "Hits").Count == 0, "constant rate");
        var loss = RateSeries(dir, "loss", 481, 60, i => i < 240 ? 165 : 172, 240);
        var periods = Field<IList>(loss, "Periods");
        Check(periods.Count == 2 && Field<long>(periods[0], "Last") == 239 &&
            Field<long>(periods[1], "First") == 241 && Field<bool>(periods[1], "BreakBefore") &&
            Field<IList>(loss, "Rises").Count == 0, "reference must not cross a rejected row");
        Console.WriteLine("PASS eight-minute rows, initial peak, short pulse, stable rate, rejected row");
    }

    static void CheckSmoothRise(string dir)
    {
        const int rows = 48 * 60, onset = 18 * 60, stop = 30 * 60, baseline = 170 * 60;
        var origin = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var delta = new int[rows];
        var sum = new long[rows + 1];
        for (int i = 0; i < rows; i++)
        {
            if (i >= onset && i < stop)
            {
                double s = Math.Sin(Math.PI * (i + 0.5 - onset) / (stop - onset));
                delta[i] = (int)Math.Round(baseline * 0.015 * s * s);
            }
            sum[i + 1] = sum[i] + baseline + delta[i];
        }

        // Reject a minute on the weak falling edge in the second recording.
        foreach (int bad in new[] { -1, stop - 23 })
        {
            string name = bad < 0 ? "smooth" : "smooth-loss";
            var result = RateSeries(dir, name, rows, 60, i => 170, bad, i => delta[i]);
            var rise = Field<IList>(result, "Rises").Cast<object>().Single();
            long first = Field<long>(rise, "First"), end = Field<long>(rise, "Last") + 1;
            long left = Field<long>(rise, "SearchLeft");
            Check(Field<int>(rise, "StepHours") == 1 && left >= 0 && left < first &&
                first <= (onset + stop) / 2 && end > (onset + stop) / 2 && end <= rows &&
                Field<long>(rise, "SearchRight") == end - 1, name + " search range");
            Check(Math.Abs(first - onset) <= 60, name + " onset error");
            if (bad < 0) Check(Math.Abs(end - stop) <= 60, name + " end error");
            else Check(end <= bad, name + " crossed rejected minute");
            Check(Field<DateTime>(rise, "Start") == origin.AddMinutes(first) &&
                Field<DateTime>(rise, "End") == origin.AddMinutes(end), name + " timestamps");

            // Recompute the sums from the exact integer counts written to the source rows.
            double exposure = (end - first) * 60, reference = (first - left) * 60;
            double counts = sum[first] - sum[left];
            Check(Field<double>(rise, "Exposure") == exposure &&
                Field<double>(rise, "Observed") == sum[end] - sum[first], name + " candidate totals");
            Check(Field<double>(rise, "ReferenceSeconds") == reference &&
                Field<double>(rise, "ReferenceCounts") == counts &&
                Math.Abs(Field<double>(rise, "Expected") - counts / reference * exposure) < 1e-6,
                name + " reference totals");
        }
        Console.WriteLine("PASS smooth rise boundaries, counts, exposure, reference and interrupted edge");
    }

    static void CheckLongRise(string dir)
    {
        // Beyond the hourly limit. Offset the step by two days so daily and weekly
        // candidates do not have identical bounds and collapse into a single hit.
        const int first = 52 * 168 + 48, end = first + 16 * 168, length = 78 * 168;
        string path = Path.Combine(dir, "weeks.aswf");
        using (var writer = AswfWriter.CreateLive(path, 16))
        {
            long origin = (new DateTime(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc) - Epoch).Ticks;
            for (int i = 0; i < length; i++)
            {
                var bins = new uint[16];
                bins[5] = (i >= first && i < end ? 172u : 165u) * 3600;
                writer.Write(new Spectrum {
                    Session = 1, Sequence = (uint)i, EndTicks = origin + (i + 1) * TimeSpan.TicksPerHour,
                    DurationUs = 3600000000UL, Counts = bins });
            }
            writer.Complete();
        }
        var result = Study(path);
        Check(Field<long>(result, "Valid") == length, "long archive coverage");
        var rises = Field<IList>(result, "Rises").Cast<object>().ToArray();
        foreach (int step in new[] { 24, 168 })
        {
            var rise = rises.Single(h => Field<int>(h, "StepHours") == step &&
                Field<long>(h, "First") <= (first + end) / 2 && Field<long>(h, "Last") >= (first + end) / 2);
            long left = Field<long>(rise, "First"), right = Field<long>(rise, "Last") + 1;
            Check(left % step == 0 && right % step == 0 && Math.Abs(left - first) < step &&
                Math.Abs(right - end) < step, "plateau and return " + step);
            long elevated = Math.Min(right, end) - Math.Max(left, first);
            Check(Field<double>(rise, "Observed") == (165L * (right - left) + 7L * elevated) * 3600 &&
                Field<double>(rise, "Observed") > Field<double>(rise, "Expected"), "long rise counts " + step);
        }
        Console.WriteLine("PASS daily and weekly rises with return to baseline");
    }

    static void CheckText(object continuous, object session, object sequence, object forecast)
    {
        var hit = Field<IList>(continuous, "Hits")[0];
        foreach (string language in new[] { "en-US", "ru-RU" })
        {
            Thread.CurrentThread.CurrentUICulture = CultureInfo.GetCultureInfo(language);
            string window = Note(continuous, hit);
            string summary = Note(continuous, null);
            Check(summary.StartsWith(window) && summary.Contains(language == "en-US" ?
                "Four consecutive bins" : "четырёх последовательных"), "coverage warning");
            Check(window.Contains(language == "en-US" ? "return to background" : "возврата к фону"), language);
            string evidence = Evidence(continuous, hit);
            Check(evidence.Contains(window), "candidate note");
            Check(evidence.Contains(language == "en-US" ? "Window of greatest difference" : "Окно наибольшего отличия") &&
                evidence.Contains("65–128") && evidence.Contains("1–64"), "original window and background");
            Check(Note(session, null).StartsWith(summary) && Note(session, null).Contains("1") &&
                Note(sequence, null) == summary, "summary count");
            Check(Note(forecast, null) == "" && Note(forecast, hit) == "", "forecast mode");

            // Constant halves produce no actual hit. Exercise each boundary of a mock search range.
            var mock = Activator.CreateInstance(Scan.GetNestedType("Hit", All), true);
            foreach (long left in new long[] { 0, 64 })
            {
                Set(mock, "SearchLeft", left);
                Set(mock, "SearchRight", left + 63);
                var note = Note(session, mock);
                Check(note.Contains(language == "en-US" ? "64 and 65" : "64 и 65") &&
                    Evidence(session, mock).Contains(note), "adjacent session");
                Check(Note(sequence, mock) == window, "sequence break mislabeled");
            }
            Set(mock, "SearchLeft", 65L);
            Check(Note(session, mock) == window, "unrelated boundary");
        }
    }

    static void Main(string[] args)
    {
        Thread.CurrentThread.CurrentCulture = CultureInfo.InvariantCulture;
        Check(args.Length == 1 || args.Length == 2, "usage: ArchiveWindowProbe fresh-directory [archive.aswf]");
        var dir = Path.GetFullPath(args[0]);
        Check(!Directory.Exists(dir), "fixture directory already exists");
        Directory.CreateDirectory(dir);
        CheckOverview(dir);
        CheckRiseCases(dir);
        CheckSmoothRise(dir);
        CheckLongRise(dir);
        var continuous = Fixture(dir, Case.Continuous);
        var session = Fixture(dir, Case.Session);
        var sequence = Fixture(dir, Case.Sequence);
        foreach (var change in new[] { Case.Pause, Case.Restart })
        {
            var withPause = Fixture(dir, change);
            var mock = Activator.CreateInstance(Scan.GetNestedType("Hit", All), true);
            Set(mock, "SearchLeft", 64L);
            Set(mock, "SearchRight", 127L);
            string note = Note(withPause, mock);
            Check(note.Contains("43") && note.Contains("64") && note.Contains("65"), "pause position and duration");
        }
        var forecast = Study(Path.Combine(dir, "Session.aswf"), 1);
        CheckText(continuous, session, sequence, forecast);
        Console.WriteLine("PASS 128 rows: continuous, session, sequence, archive vs forecast, EN/RU");
        if (args.Length == 2)
        {
            var result = Study(Path.GetFullPath(args[1]));
            var hits = Field<IList>(result, "Hits");
            var rises = Field<IList>(result, "Rises");
            Console.WriteLine("Archive rises={0}", rises.Count);
            foreach (object h in rises)
                Console.WriteLine("Rise {0}-{1} observed={2:R} expected={3:R} step={4}",
                    Field<long>(h, "First") + 1, Field<long>(h, "Last") + 1,
                    Field<double>(h, "Observed"), Field<double>(h, "Expected"), Field<int>(h, "StepHours"));
            Console.WriteLine("Archive hits={0}, session changes={1}", hits.Count, Field<long>(result, "SessionChanges"));
            foreach (object p in Field<IList>(result, "Periods"))
                Console.WriteLine("Period {0}-{1} hours={2} counts={3:R} seconds={4:R} sessions={5} break={6}",
                    Field<long>(p, "First") + 1, Field<long>(p, "Last") + 1, Field<int>(p, "Hours"),
                    Field<double>(p, "Counts"), Field<double>(p, "Seconds"), Field<int>(p, "Sessions"),
                    Field<bool>(p, "BreakBefore"));
            foreach (object h in hits)
            {
                Check(Evidence(result, h).Contains(Note(result, h)), "archive evidence");
                Console.WriteLine("{0}-{1} observed={2:R} expected={3:R} {4}",
                    Field<long>(h, "First") + 1, Field<long>(h, "Last") + 1,
                    Field<double>(h, "Observed"), Field<double>(h, "Expected"), Note(result, h));
            }
        }
    }
}
