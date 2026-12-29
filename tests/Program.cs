using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using NinjaTrader.Cbi;

namespace TradeCopier.Tests
{
    internal static class Program
    {
        private static readonly Type[] TestClasses = { typeof(EngineTests), typeof(GroupTests), typeof(LogTests), typeof(DashboardTests), typeof(ViewTests) };

        // Every public static method of the test classes is a test. An argument runs only the tests whose name contains it,
        // or with a minus in front, only the others.
        private static int Main(string[] args)
        {
            if (args.Length == 2 && args[0] == "render")
            {
                ViewTests.Render(args[1]);
                return 0;
            }
            if (args.Length == 2 && args[0] == "screenshots")
            {
                ViewTests.DocScreenshots(args[1]);
                return 0;
            }

            ThreadPool.SetMinThreads(32, 32);
            List<MethodInfo> tests = TestClasses.SelectMany(t => t.GetMethods(BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly))
                .Where(m => m.GetParameters().Length == 0 && (args.Length == 0 || (args[0].StartsWith("-") ? !m.Name.Contains(args[0].Substring(1)) : m.Name.Contains(args[0]))))
                .OrderByDescending(m => m.Name.StartsWith("Auto_")).ToList();       // the slow ones first
            int failed = 0;
            Stopwatch w = Stopwatch.StartNew();
            Parallel.ForEach(Partitioner.Create(tests, EnumerablePartitionerOptions.NoBuffering), new ParallelOptions { MaxDegreeOfParallelism = 24 }, m =>
            {
                try { m.Invoke(null, null); Console.WriteLine("ok   " + m.Name); }
                catch (Exception e)
                {
                    Interlocked.Increment(ref failed);
                    Console.WriteLine("FAIL " + m.Name + ": " + (e.InnerException ?? e).Message + "\n");
                }
            });

            string violation;
            if (LockRule.Violations.TryPeek(out violation))
            {
                failed++;
                Console.WriteLine("FAIL lock rule, " + LockRule.Violations.Count + " violation(s), first: " + violation);
            }
            Console.WriteLine(tests.Count + " tests, " + failed + " failed, " + w.Elapsed.TotalSeconds.ToString("0.0") + " s");
            return failed == 0 && tests.Count > 0 ? 0 : 1;
        }
    }
}
