using System;
using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Threading;

namespace AmplitudaSerialTests
{
    // Minimal assertion helpers; a failed check is reported and counted, the run continues.
    public static class T
    {
        public static int Failed;
        public static int Passed;

        public static void True(bool condition, string what)
        {
            if (condition) { Passed++; return; }
            Failed++;
            Console.WriteLine("  FAIL: " + what);
        }

        public static void Eq(long expected, long actual, string what)
        {
            True(expected == actual, what + " (expected " + expected.ToString(CultureInfo.InvariantCulture) + ", got " + actual.ToString(CultureInfo.InvariantCulture) + ")");
        }

        public static void Near(double expected, double actual, double tolerance, string what)
        {
            True(Math.Abs(expected - actual) <= tolerance, what + " (expected " + expected.ToString(CultureInfo.InvariantCulture) + " +/- " + tolerance.ToString(CultureInfo.InvariantCulture) + ", got " + actual.ToString(CultureInfo.InvariantCulture) + ")");
        }

        // Real-time wait for something another thread does.
        public static bool Wait(Func<bool> condition, int timeoutMs)
        {
            Stopwatch clock = Stopwatch.StartNew();
            while (clock.ElapsedMilliseconds < timeoutMs)
            {
                if (condition()) return true;
                Thread.Sleep(1);
            }
            return condition();
        }
    }

    static class Program
    {
        const int MinimumUnitTestCount = 91;

        static int Main(string[] args)
        {
            if (args.Length > 0 && args[0] == "--live") return RunLive(args);

            // Every public static parameterless Test* method of every *Tests class is a test.
            int tests = 0;
            foreach (Type type in Assembly.GetExecutingAssembly().GetTypes())
            {
                if (!type.Name.EndsWith("Tests")) continue;
                foreach (MethodInfo method in type.GetMethods(BindingFlags.Public | BindingFlags.Static))
                {
                    if (!method.Name.StartsWith("Test") || method.GetParameters().Length != 0) continue;
                    tests++;
                    Console.WriteLine(type.Name + "." + method.Name);
                    try { method.Invoke(null, null); }
                    catch (TargetInvocationException ex)
                    {
                        T.Failed++;
                        Console.WriteLine("  EXCEPTION: " + ex.InnerException);
                    }
                }
            }
            Console.WriteLine();
            Console.WriteLine("tests {0}, passed {1}, failed {2}", tests, T.Passed, T.Failed);
            if (tests < MinimumUnitTestCount)
            {
                Console.WriteLine("Expected at least {0} unit tests.", MinimumUnitTestCount);
                return 1;
            }
            return T.Failed == 0 ? 0 : 1;
        }

        // Looked up by reflection so that this file compiles before LiveSmoke.cs exists.
        static int RunLive(string[] args)
        {
            Type live = Assembly.GetExecutingAssembly().GetType("AmplitudaSerialTests.LiveSmoke");
            if (live == null) { Console.WriteLine("LiveSmoke is not built yet."); return 2; }
            return (int)live.GetMethod("Run").Invoke(null, new object[] { args });
        }
    }
}
