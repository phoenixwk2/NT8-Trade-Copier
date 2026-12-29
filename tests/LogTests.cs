using System;
using System.IO;
using System.Linq;
using NinjaTrader.Cbi;
using NinjaTrader.NinjaScript.AddOns.TradeCopier;

namespace TradeCopier.Tests
{
    /// <summary>The log files, what goes to NinjaTrader's Log tab, and what the engine logs at each level.</summary>
    internal static class LogTests
    {
        private static readonly DateTime Today = DateTime.Today;

        private static void True(bool ok, string what) { if (!ok) throw new Exception(what); }
        private static void Eq<T>(T expected, T actual, string what) { True(Equals(expected, actual), what + ": expected " + expected + ", got " + actual); }

        private static void InFolder(Action<string> test)
        {
            string dir = Path.Combine(Path.GetTempPath(), "TradeCopierTests-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try { test(dir); }
            finally { Directory.Delete(dir, true); }
        }

        private static string Name(DateTime day, string part = "") { return "TradeCopier-" + day.ToString("yyyy-MM-dd") + part + ".log"; }
        private static string Names(string dir) { return string.Join(",", Directory.GetFiles(dir).Select(Path.GetFileName).OrderBy(n => n, StringComparer.Ordinal)); }

        /// <summary>All log files of a folder, also while they are being written.</summary>
        public static string Read(string dir)
        {
            return string.Join("\n", Directory.GetFiles(dir).Select(f =>
            {
                using (StreamReader r = new StreamReader(new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))) return r.ReadToEnd();
            }));
        }

        public static void FileLog_WritesEveryLineInOrder()
        {
            InFolder(dir =>
            {
                using (FileLog log = new FileLog(dir)) for (int i = 0; i < 5000; i++) log.Write(LogKind.Info, "line " + i);
                string[] lines = File.ReadAllLines(Directory.GetFiles(dir).Single());
                True(lines.Length == 5000 && Enumerable.Range(0, 5000).All(i => lines[i].EndsWith(" line " + i)), "lines lost or reordered: " + lines.Length);
            });
        }

        public static void FileLog_BadFolderNeverThrows()
        {
            using (FileLog log = new FileLog("Z?:\\<bad>")) { log.Write(LogKind.Info, "a"); log.Write(LogKind.Info, "b"); }
        }

        public static void FileLog_FullFileIsFollowedByAnother()
        {
            InFolder(dir =>
            {
                string text = new string('é', 30);
                using (FileLog log = new FileLog(dir, 30, 1000)) for (int i = 0; i < 40; i++) log.Write(LogKind.Info, i + " " + text);
                string[] files = Directory.GetFiles(dir);
                True(files.Length == 4, "files: " + Names(dir));
                True(files.All(f => new FileInfo(f).Length <= 1000), "a file is over the cap");
                Eq(string.Join(",", Enumerable.Range(0, 40)), string.Join(",", new[] { "", "-2", "-3", "-4" }
                    .SelectMany(p => File.ReadAllLines(Path.Combine(dir, Name(Today, p)))).Select(l => l.Split(' ')[1])), "lines");

                // A restart goes on in the last file, or after it if it is full
                using (FileLog log = new FileLog(dir, 30, 1000)) log.Write(LogKind.Info, "after restart");
                True(File.ReadAllText(Path.Combine(dir, Name(Today, "-4"))).Contains("after restart"), "not in the last file");
                using (FileLog log = new FileLog(dir, 30, 100)) log.Write(LogKind.Info, "after restart 2");
                True(File.ReadAllText(Path.Combine(dir, Name(Today, "-5"))).Contains("after restart 2"), "not in a new file");
            });
        }

        public static void FileLog_LineOverTheCapIsStillWritten()
        {
            InFolder(dir =>
            {
                using (FileLog log = new FileLog(dir, 30, 50)) for (int i = 0; i < 3; i++) log.Write(LogKind.Info, new string('x', 200));
                Eq(3, Directory.GetFiles(dir).Length, "one file each");
            });
        }

        public static void FileLog_OnlyItsOwnOldFilesAreDeleted()
        {
            InFolder(dir =>
            {
                string[] keep =
                {
                    Name(Today.AddDays(-30)), Name(Today.AddDays(-1), "-2"), "notes.txt", "TradeCopier-2001-01-01.txt", "TradeCopier-2001-01-01-old.log",
                    "Copy of TradeCopier-2001-01-01.log", "TradeCopier-2001-99-01.log"
                };
                string[] old = { Name(Today.AddDays(-31)), Name(Today.AddDays(-31), "-2"), "TradeCopier-2001-01-01.log" };
                foreach (string f in keep.Concat(old)) File.WriteAllText(Path.Combine(dir, f), "x");
                using (FileLog log = new FileLog(dir, 30)) log.Write(LogKind.Info, "a");
                Eq(string.Join(",", keep.Concat(new[] { Name(Today) }).OrderBy(n => n, StringComparer.Ordinal)), Names(dir), "files left");
            });
        }

        public static void FileLog_NewDayStartsAFileAndDeletesAgain()
        {
            InFolder(dir =>
            {
                using (FileLog log = new FileLog(dir, 30))
                {
                    log.Write(Today, LogKind.Info, "first");
                    log.KeepDays = 1;       // counts from the next day on
                    log.Write(Today, LogKind.Info, "same day");
                    log.Write(Today.AddDays(1), LogKind.Info, "second");
                    log.Write(Today.AddDays(2), LogKind.Info, "third");
                }
                Eq(Name(Today.AddDays(1)) + "," + Name(Today.AddDays(2)), Names(dir), "files left");
            });
        }

        public static void FileLog_FileOpenElsewhereDoesNotStopTheLog()
        {
            InFolder(dir =>
            {
                string old = Path.Combine(dir, "TradeCopier-2001-01-01.log");
                using (new FileStream(old, FileMode.Create, FileAccess.Write, FileShare.None))
                using (FileLog log = new FileLog(dir)) log.Write(LogKind.Info, "still written");
                True(File.Exists(old), "the open file");
                True(File.ReadAllText(Path.Combine(dir, Name(Today))).Contains("still written"), "today's file");
            });
        }

        public static void FileLog_WarningsAndErrorsReachTheLogTab()
        {
            InFolder(dir =>
            {
                string id = Guid.NewGuid().ToString("N");
                using (FileLog log = new FileLog(dir))
                    foreach (LogKind kind in new[] { LogKind.Info, LogKind.Debug, LogKind.Warning, LogKind.Error }) log.Write(kind, id);
                Eq("Warning Trade Copier " + id + ",Error Trade Copier " + id,
                    string.Join(",", NinjaTrader.NinjaScript.NinjaScript.LogTab.Where(l => l.Contains(id))), "Log tab");
            });
        }

        public static void File_DaysToKeepLogsSurvive()
        {
            InFolder(dir =>
            {
                string path = Path.Combine(dir, "settings.xml"), problem;
                using (CopyGroups g = new CopyGroups(dir, "test"))
                {
                    Eq(30, g.Log.KeepDays, "default");
                    True(g.SetKeepLogDays(0) != null && g.SetKeepLogDays(366) != null, "out of range");
                    Eq(null, g.SetKeepLogDays(7), "problem");
                    g.Log.DebugOn = true;
                    CopyEngine e;
                    Eq(null, g.Add(out e), "saving a group");
                }
                using (CopyGroups g = new CopyGroups(dir, "test"))
                {
                    Eq(7, g.Log.KeepDays, "after a restart");
                    True(!g.Log.DebugOn, "debug starts off");
                }

                // A value that makes no sense must neither cost the groups nor delete logs early
                foreach (string bad in new[] { "0", "-5", "366", "x", "" })
                {
                    File.WriteAllText(path, "<TradeCopier version='1' keepLogDays='" + bad + "'><CopyGroup name='A'/></TradeCopier>");
                    SettingsFile file = new SettingsFile(path);
                    Eq(1, file.Load(out problem).Count, "groups with keepLogDays " + bad);
                    Eq(365, file.KeepLogDays, "days for " + bad);
                }
            });
        }

        public static void Groups_LogDaysThatCouldNotBeSavedCanBeTriedAgain()
        {
            InFolder(dir =>
            {
                string path = Path.Combine(dir, "settings.xml");
                using (CopyGroups g = new CopyGroups(dir, "test"))
                {
                    Directory.CreateDirectory(path);      // a folder where the file should go
                    True(g.SetKeepLogDays(7) != null, "first try");
                    Eq(7, g.Log.KeepDays, "in use");
                    True(g.SetKeepLogDays(7) != null, "still not saved, and said so");
                    Directory.Delete(path);
                    Eq(null, g.SetKeepLogDays(7), "third try");
                    True(File.ReadAllText(path).Contains("keepLogDays=\"7\""), "saved");
                }
            });
        }

        // The add-on closes its groups first and its windows after that, and a closing window saves the days typed in it
        public static void Groups_LogDaysAfterClosingKeepTheSavedGroups()
        {
            InFolder(dir =>
            {
                CopyEngine added;
                CopyGroups g = new CopyGroups(dir, "test");
                Eq(null, g.Add(out added), "add");
                g.Dispose();
                g.SetKeepLogDays(60);
                using (CopyGroups again = new CopyGroups(dir, "test"))
                    Eq(1, again.Engines.Count, "saved groups");
            });
        }

        public static void Groups_LogDaysDoNotReplaceAnUnreadableFile()
        {
            InFolder(dir =>
            {
                string path = Path.Combine(dir, "settings.xml");
                Directory.CreateDirectory(Path.Combine(dir, "logs"));
                string old = Path.Combine(dir, "logs", Name(Today.AddDays(-100)));
                File.WriteAllText(old, "x");
                File.WriteAllText(path, "broken");
                using (CopyGroups g = new CopyGroups(dir, "test"))
                {
                    True(g.SetKeepLogDays(200) != null, "reported as not saved");
                    True(g.LoadProblem != null, "problem still shown");
                }
                Eq("broken", File.ReadAllText(path), "file");
                True(File.Exists(old), "a log was deleted although the days to keep could not be read");
            });
        }

        // ---------------------------------------------------------------- what the engine logs

        public static void Log_DebugAddsDetailAndNothingElseChanges()
        {
            foreach (CopyGroupMode mode in new[] { CopyGroupMode.Execution, CopyGroupMode.Order })
                using (Bench b = new Bench())
                {
                    b.Settings.Mode = mode;
                    b.DebugOn = false;
                    b.Enable();
                    b.Place(b.M, OrderAction.Buy, 1);
                    b.Eq("", b.DebugLog, mode + ": debug lines while off");
                    b.DebugOn = true;
                    b.Place(b.M, OrderAction.Buy, 1);
                    foreach (string part in new[] { "Master fill: waited", "Submit returned after", " Filled: ", mode == CopyGroupMode.Order ? "Master order " : "ordered toward" })
                        b.True(b.DebugLog.Contains(part), mode + ": no debug line with '" + part + "'\n" + b.DebugLog);
                    b.DebugOn = false;
                    b.Settle();
                    string before = b.DebugLog;
                    b.Place(b.M, OrderAction.Sell, 2);
                    b.Eq(before, b.DebugLog, mode + ": debug lines after switching off");
                    b.Nets(mode + ": copied throughout", 0, 0);
                    b.True(b.Alerts.Count == 0, "alerts: " + string.Join("\n", b.Alerts));
                }
        }

        public static void Log_FailuresAreWarningsOrErrors()
        {
            using (Bench b = new Bench(2))
            {
                b.Settings.MaxPositionPerAccount = 3;
                b.SetPosition(b.F[0], 9);
                b.Enable();
                b.F[1].RejectNext = 1;
                b.Place(b.M, OrderAction.Buy, 1);
                b.True(b.Alerts.Any(a => a.StartsWith("Warning ") && a.Contains("BLOCKED")), "blocked");
                b.True(b.Alerts.Any(a => a.StartsWith("Error ") && a.Contains("ORDER Rejected")), "rejected");
            }
            using (Bench b = new Bench(1))
            {
                b.Settings.Mode = CopyGroupMode.Order;
                b.Enable();
                b.F[0].Connection.Set(ConnectionStatus.Disconnected);
                b.Place(b.M, OrderAction.Buy, 1, OrderType.Limit, 4990);
                b.True(b.Alerts.Any(a => a.StartsWith("Warning ") && a.Contains("SKIP")), "skipped");
                b.M.Connection.Set(ConnectionStatus.Disconnected);
                b.Settle();
                b.True(b.Alerts.Any(a => a.StartsWith("Warning ") && a.Contains("disconnected")), "Master disconnected");
            }
        }
    }
}
