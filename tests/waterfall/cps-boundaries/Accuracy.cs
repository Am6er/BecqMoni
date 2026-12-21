using System;
using System.Collections;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Threading;

// Accuracy.exe path-to-assembly [new.csv]. Fixed design. Do not use for threshold selection.
// CSV times are zero-based minutes [start, end). Trials are numbered from one.
internal static class Accuracy
{
    const int Seed = 1661175929, Trials = 540, Minutes = 54 * 60;
    const BindingFlags F = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
    delegate void Feed(long row, DateTime start, DateTime end, double seconds, double counts,
        bool sessionChange, bool hardBreak);
    enum Shape { Flat, Pulse, Step, Cosine, Smoothstep, Early, Late, Trapezoid, SkewTrapezoid, ReverseTrapezoid, SteepTrapezoid, WeakWave }

    static double Profile(Shape shape, double x, double skew, double edge, double power)
    {
        if (x <= 0 || x >= 1 || shape == Shape.Flat || shape == Shape.Pulse) return 0;
        if (shape == Shape.Step) return 1;
        if (shape == Shape.Trapezoid || shape == Shape.SkewTrapezoid ||
            shape == Shape.ReverseTrapezoid || shape == Shape.SteepTrapezoid)
        {
            double ramps = 0.31 + 0.45 * edge;
            if (shape == Shape.SteepTrapezoid) ramps = 0.07 + 0.20 * edge;
            double fraction = shape == Shape.SkewTrapezoid ? skew :
                shape == Shape.ReverseTrapezoid ? 1 - skew : 0.5;
            double up = ramps * fraction;
            double down = ramps - up;
            return Math.Min(1, Math.Min(x / up, (1 - x) / down));
        }
        double peak = shape == Shape.Early ? skew : shape == Shape.Late ? 1 - skew : 0.5;
        double t = x < peak ? x / peak : (1 - x) / (1 - peak);
        double value = shape == Shape.Smoothstep ? t * t * (3 - 2 * t) : (1 - Math.Cos(Math.PI * t)) / 2;
        return Math.Pow(value, power);
    }

    sealed class Score
    {
        public int N, Any, Matches, Extra, Bad;
        public double Iou;
        public long LeftError, RightError;

        public void Record(IList list, FieldInfo left, FieldInfo right, int start, int stop, bool signal,
            TextWriter csv = null, string scenario = null, int trial = 0)
        {
            N++;
            Extra += list.Count;
            if (list.Count > 0) Any++;
            long length = stop - start, a = 0, b = 0, excess = 0;
            long foundStart = 0, foundEnd = 0;
            double best = 0;
            foreach (object rise in list)
            {
                long first = (long)left.GetValue(rise), end = (long)right.GetValue(rise) + 1;
                if (first < 0 || end > Minutes || first >= end) throw new InvalidDataException("Invalid rise bounds");
                long overlap = Math.Min(end, stop) - Math.Max(first, start);
                if (!signal || 2 * overlap <= length) continue;
                double iou = (double)overlap / (length + end - first - overlap);
                long da = Math.Abs(first - start), db = Math.Abs(end - stop);
                if (iou > best || (iou == best && da + db < a + b))
                {
                    best = iou;
                    foundStart = first;
                    foundEnd = end;
                    a = da;
                    b = db;
                    excess = end - first - overlap;
                }
            }
            if (csv != null)
            {
                bool matched = best > 0;
                csv.WriteLine(string.Join(",", new string[] {
                    scenario, trial.ToString(), signal ? start.ToString() : "", signal ? stop.ToString() : "",
                    matched ? foundStart.ToString() : "", matched ? foundEnd.ToString() : "",
                    signal ? best.ToString("R") : "", matched ? a.ToString() : "", matched ? b.ToString() : "",
                    (list.Count - (matched ? 1 : 0)).ToString(), signal ? (matched ? "0" : "1") : "",
                    matched ? (4 * excess > length ? "1" : "0") : ""
                }));
            }
            if (best == 0) return;
            Matches++;
            Extra--;
            Iou += best;
            LeftError += a;
            RightError += b;
            if (4 * excess > length) Bad++;
        }

        public void Print(string name, bool signal)
        {
            Console.Write("{0} N={1} any={2} extra_marks={3}", name, N, Any, Extra);
            if (signal)
            {
                Console.Write(" matched={0} misses={1} IoU_all={2:F5} bad_extensions={3}", Matches, N - Matches, Iou / N, Bad);
                if (Matches == 0) Console.Write(" MAE_min=NA");
                else Console.Write(" MAE_left={0:F2} MAE_right={1:F2} MAE_both={2:F2}",
                    (double)LeftError / Matches, (double)RightError / Matches,
                    (LeftError + RightError) / (2.0 * Matches));
            }
            Console.WriteLine();
        }
    }

    static void Main(string[] args)
    {
        Thread.CurrentThread.CurrentCulture = CultureInfo.InvariantCulture;
        if (args.Length < 1 || args.Length > 2)
            throw new ArgumentException("Usage: Accuracy.exe path-to-assembly [new.csv]");
        var assembly = Assembly.LoadFrom(Path.GetFullPath(args[0]));
        using (var csv = args.Length == 2
            ? new StreamWriter(new FileStream(args[1], FileMode.CreateNew, FileAccess.Write, FileShare.None))
            : null)
        {
            if (csv != null)
                csv.WriteLine("scenario,trial,true_start,true_end,found_start,found_end,iou,abs_start_error,abs_end_error,extra,missed,bad_extension");
            Run(assembly, csv);
        }
    }

    static void Run(Assembly assembly, TextWriter csv)
    {
        var type = assembly.GetType("BecquerelMonitor.WaterfallCpsOverview", true);
        var add = type.GetMethod("Add", F);
        var finish = type.GetMethod("Finish", F);
        var rises = type.GetProperty("Rises", F);
        var hit = rises.PropertyType.GetGenericArguments()[0];
        var left = hit.GetField("First", F);
        var right = hit.GetField("Last", F);
        var origin = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        Console.WriteLine("MVID={0} seed={1} trials/shape={2} minutes={3}", assembly.ManifestModule.ModuleVersionId, Seed, Trials, Minutes);
        Console.WriteLine("Paired normal approximation to Poisson, independent 60 s rows, randomized phase, duration, amplitude and baseline.");
        Console.WriteLine("Match: single rise covering >50% of truth, best IoU, ties by endpoint error. Miss IoU=0. MAE in minutes on matches.");
        Console.WriteLine("Bad extension: matched time outside truth >25% of truth duration. Extra marks: all unmatched rises. Controls have no truth.");
        var total = new Score();
        foreach (Shape shape in Enum.GetValues(typeof(Shape)))
        {
            bool signal = shape != Shape.Flat && shape != Shape.Pulse;
            var design = new Random(Seed);
            var noise = new Random(Seed + 1);
            var score = new Score();
            for (int trial = 0; trial < Trials; trial++)
            {
                int duration = design.Next(365, 1141);
                int start = design.Next(555, Minutes - duration - 555);
                double baseline = 115 + 140 * design.NextDouble();
                double strength = design.NextDouble();
                double amplitude = shape == Shape.WeakWave ? 0.0035 + 0.005 * strength : 0.008 + 0.016 * strength;
                double edge = design.NextDouble();
                double power = 0.72 + 0.93 * design.NextDouble();
                double skew = 0.17 + 0.19 * design.NextDouble();
                double pulse = 1.6 + 2.4 * design.NextDouble();
                var overview = Activator.CreateInstance(type, true);
                var feed = (Feed)Delegate.CreateDelegate(typeof(Feed), overview, add);
                for (int i = 0; i < Minutes; i++)
                {
                    double rate = baseline * (1 + amplitude * Profile(shape, (i + 0.5 - start) / duration, skew, edge, power));
                    if (shape == Shape.Pulse && i == start) rate *= pulse;
                    double z = Math.Sqrt(-2 * Math.Log(1 - noise.NextDouble())) * Math.Cos(2 * Math.PI * noise.NextDouble());
                    double mu = rate * 60;
                    double counts = Math.Max(0, Math.Round(mu + Math.Sqrt(mu) * z));
                    feed(i, origin.AddMinutes(i), origin.AddMinutes(i + 1), 60, counts, false, i == 0);
                }
                finish.Invoke(overview, new object[] { CancellationToken.None });
                var list = (IList)rises.GetValue(overview, null);
                score.Record(list, left, right, start, start + duration, signal, csv, shape.ToString(), trial + 1);
                if (signal) total.Record(list, left, right, start, start + duration, true);
            }
            score.Print(shape.ToString(), signal);
        }
        total.Print("AllSignals", true);
    }
}
