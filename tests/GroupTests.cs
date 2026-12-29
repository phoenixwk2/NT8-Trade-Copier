using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NinjaTrader.Cbi;
using NinjaTrader.NinjaScript.AddOns.TradeCopier;

namespace TradeCopier.Tests
{
    /// <summary>Saved settings, and the list of Copy Groups the add-on owns.</summary>
    internal static class GroupTests
    {
        private sealed class Folder : IDisposable
        {
            public readonly string Dir = Path.Combine(Path.GetTempPath(), "TradeCopierTests-" + Guid.NewGuid().ToString("N"));
            public string File { get { return Path.Combine(Dir, "settings.xml"); } }
            public string[] Copies { get { return Directory.GetFiles(Dir, "settings-unreadable-*.xml"); } }
            public Folder(string content = null)
            {
                Directory.CreateDirectory(Dir);
                if (content != null) System.IO.File.WriteAllText(File, content);
            }
            public void Dispose() { Directory.Delete(Dir, true); }
        }

        private static void True(bool ok, string what) { if (!ok) throw new Exception(what); }
        private static void Eq<T>(T expected, T actual, string what) { True(Equals(expected, actual), what + ": expected " + expected + ", got " + actual); }

        private static string Save(CopyGroups g, CopyEngine e, CopyGroupSettings s)
        {
            bool applied;
            string problem = g.Save(e, s, out applied);
            Eq(problem == null, applied, "applied");
            return problem;
        }

        private static string Dump(CopyGroupSettings s)
        {
            return string.Join("|", typeof(CopyGroupSettings).GetFields().Where(f => !f.IsStatic && f.Name != "FollowerAccounts")
                .Select(f => f.Name + "=" + f.GetValue(s))) + "|" + string.Join(",", s.FollowerAccounts);
        }

        // ---------------------------------------------------------------- the file

        public static void File_EverySettingSurvives()
        {
            using (Folder f = new Folder())
            {
                CopyGroupSettings s = new CopyGroupSettings
                {
                    Name = "A <&\"> é", MasterAccount = "M 1", FollowerAccounts = new List<string> { "F1", " F2 " }, Mode = CopyGroupMode.Order,
                    UseQuantityMultiplier = true, QuantityMultiplier = 2.5, MaxPositionPerAccount = 11, ModifyThrottleMs = 300, AutoCorrect = true,
                    CorrectMissedEntries = true, AutoCorrectIntervalSec = 12, AutoCorrectSettleSec = 4, AutoCorrectMaxAttempts = 3, AutoCorrectCooldownSec = 61
                };
                // Fails if a setting is added and this test, or the file, forgets it
                CopyGroupSettings plain = new CopyGroupSettings();
                foreach (var field in typeof(CopyGroupSettings).GetFields().Where(x => !x.IsStatic))
                    True(!Equals(field.GetValue(s), field.GetValue(plain)), field.Name + " is not covered by this test");

                new SettingsFile(f.File).Save(new[] { s, plain });
                string problem;
                List<CopyGroupSettings> back = new SettingsFile(f.File).Load(out problem);
                Eq(null, problem, "problem");
                Eq(2, back.Count, "groups");
                Eq(Dump(s), Dump(back[0]), "first group");
                Eq(Dump(plain), Dump(back[1]), "second group");
                True(!File.Exists(f.File + ".tmp"), "temporary file left behind");
            }
        }

        public static void File_MissingFileOrValueGivesDefaults()
        {
            using (Folder f = new Folder())
            {
                string problem;
                Eq(0, new SettingsFile(f.File).Load(out problem).Count, "no file, no groups");
                Eq(null, problem, "no file is no problem");
                File.WriteAllText(f.File, "<TradeCopier version='1'><CopyGroup name='A'/></TradeCopier>");
                CopyGroupSettings s = new SettingsFile(f.File).Load(out problem).Single();
                Eq(null, problem, "a missing value is no problem");
                Eq(Dump(new CopyGroupSettings { Name = "A" }), Dump(s), "defaults");
            }
        }

        // Otherwise unticking the account would remove only one of them, and it would still be copied
        public static void File_RepeatedFollowerIsReadOnce()
        {
            using (Folder f = new Folder("<TradeCopier version='1'><CopyGroup name='A'><Follower name='F1'/><Follower name='F2'/><Follower name='F1'/></CopyGroup></TradeCopier>"))
            {
                string problem;
                Eq("F1,F2", string.Join(",", new SettingsFile(f.File).Load(out problem).Single().FollowerAccounts), "Followers");
            }
        }

        public static void File_UnreadableIsKeptWhenOverwritten()
        {
            foreach (string bad in new[]
            {
                "", "not xml", "<TradeCopier version='1'><CopyGroup", "<Other/>", "<TradeCopier version='2'/>",
                "<TradeCopier version='1'><CopyGroup name='A' maxPositionPerAccount='ten'/></TradeCopier>",
                "<TradeCopier version='1'><CopyGroup name='A' mode='1'/></TradeCopier>",
                "<TradeCopier version='1'><CopyGroup name='A' autoCorrect='maybe'/></TradeCopier>"
            })
                using (Folder f = new Folder(bad))
                {
                    SettingsFile file = new SettingsFile(f.File);
                    string problem;
                    Eq(0, file.Load(out problem).Count, "groups from: " + bad);
                    True(problem != null, "no problem reported for: " + bad);
                    Eq(bad, File.ReadAllText(f.File), "loading must not change the file");
                    file.Save(new[] { new CopyGroupSettings() });
                    Eq(bad, File.ReadAllText(f.Copies.Single()), "kept copy");
                    file.Save(new[] { new CopyGroupSettings() });
                    Eq(1, f.Copies.Length, "a good file needs no copy");
                }
        }

        public static void File_LockedFileIsNotOverwritten()
        {
            using (Folder f = new Folder("<TradeCopier version='1'><CopyGroup name='A'/></TradeCopier>"))
            {
                string before = File.ReadAllText(f.File), problem;
                SettingsFile file = new SettingsFile(f.File);
                using (new FileStream(f.File, FileMode.Open, FileAccess.Read, FileShare.None))
                {
                    file.Load(out problem);
                    True(problem != null, "locked file reported");
                    bool threw = false;
                    try { file.Save(new CopyGroupSettings[0]); } catch (IOException) { threw = true; }
                    True(threw, "saving should fail");
                }
                Eq(before, File.ReadAllText(f.File), "file");
            }
        }

        // ---------------------------------------------------------------- the list

        public static void Groups_AreSavedAndComeBackOff()
        {
            using (Folder f = new Folder())
            using (Bench b = new Bench())
            {
                using (CopyGroups g = new CopyGroups(f.Dir, "test"))
                {
                    CopyEngine e;
                    Eq(null, g.Add(out e), "add");
                    b.Settings.Mode = CopyGroupMode.Order;
                    Eq(null, Save(g, e, b.Settings), "save");
                    b.Engine = e;
                    g.Toggle(e, b);
                    b.Until(() => e.GetStatus().Copying, "copying");
                }
                using (CopyGroups g = new CopyGroups(f.Dir, "test"))
                {
                    CopyEngine e = g.Engines.Single();
                    Eq(Dump(b.Settings), Dump(e.GetSettings()), "settings after a restart");
                    True(!e.IsLocked, "copying starts off");
                }
            }
        }

        public static void Groups_SaveRefusesBadValues()
        {
            using (Folder f = new Folder())
            using (CopyGroups g = new CopyGroups(f.Dir, "test"))
            {
                CopyEngine a, c;
                g.Add(out a);
                g.Add(out c);
                Eq("Copy Group 1,Copy Group 2", string.Join(",", g.Engines.Select(e => e.GetSettings().Name)), "names");
                string file = File.ReadAllText(f.File);
                foreach (Action<CopyGroupSettings> spoil in new Action<CopyGroupSettings>[]
                {
                    s => s.Name = "  ", s => s.Name = "copy group 1 ", s => s.MaxPositionPerAccount = 0, s => s.QuantityMultiplier = double.NaN,
                    s => { s.Mode = CopyGroupMode.Order; s.UseQuantityMultiplier = true; s.QuantityMultiplier = 1.5; }
                })
                {
                    CopyGroupSettings s = c.GetSettings();
                    spoil(s);
                    True(Save(g, c, s) != null, "should be refused: " + Dump(s));
                    Eq(Dump(new CopyGroupSettings { Name = "Copy Group 2" }), Dump(c.GetSettings()), "settings in use");
                }
                Eq(file, File.ReadAllText(f.File), "file");
            }
        }

        public static void Groups_LockedGroupCannotBeSavedOrRemoved()
        {
            using (Folder f = new Folder())
            using (Bench b = new Bench())
            using (CopyGroups g = new CopyGroups(f.Dir, "test"))
            {
                CopyEngine e;
                g.Add(out e);
                Save(g, e, b.Settings);
                b.Engine = e;
                g.Toggle(e, b);
                b.Until(() => e.GetStatus().Copying, "copying");
                CopyGroupSettings s = e.GetSettings();
                s.MaxPositionPerAccount = 99;
                True(Save(g, e, s) != null, "save refused");
                Eq(10, e.GetSettings().MaxPositionPerAccount, "setting in use");
                True(g.Remove(e) != null, "remove refused");
                g.Toggle(e, b);
                Eq(null, g.Remove(e), "remove once off");
                Eq(0, g.Engines.Count, "groups");
            }
            using (Folder f = new Folder())
            using (CopyGroups g = new CopyGroups(f.Dir, "test"))
                Eq(0, g.Engines.Count, "nothing carried over");
        }

        public static void Groups_RemoveWaitsForWorkingCopies()
        {
            using (Folder f = new Folder())
            using (Bench b = new Bench(1))
            using (CopyGroups g = new CopyGroups(f.Dir, "test"))
            {
                CopyEngine e;
                g.Add(out e);
                Save(g, e, b.Settings);
                b.Engine = e;
                g.Toggle(e, b);
                b.Until(() => e.GetStatus().Copying, "copying");
                b.F[0].HoldMarketOrders = true;
                b.Place(b.M, OrderAction.Buy, 1);
                g.Toggle(e, b);
                True(g.Remove(e) != null, "remove refused while a copy is working");
                b.Fill(b.F[0].LiveOrders.Single());
                Eq(null, g.Remove(e), "remove");
            }
        }

        public static void Groups_AnyAccountTypeCanBeUsed()
        {
            using (Folder f = new Folder())
            using (Bench b = new Bench())
            using (CopyGroups g = new CopyGroups(f.Dir, "test"))
            {
                b.M.Provider = b.F[1].Provider = Provider.Provider1;
                CopyEngine e;
                g.Add(out e);
                Save(g, e, b.Settings);
                b.Engine = e;
                True(AccountDirectory.Read().ContainsKey(b.M.Name) && AccountDirectory.Read().ContainsKey(b.F[1].Name), "live accounts listed");
                g.Toggle(e, b);
                b.Settle();
                True(e.GetStatus().Copying, "copying");
                b.Place(b.M, OrderAction.Buy, 1);
                b.Nets("copied to a simulation and a live account", 1, 1);
                b.SetPosition(b.F[1], 0);
                g.Reset(e, b);
                b.Settle();
                b.Nets("RESET corrects the live account", 1, 1);
                Eq(0, b.Warnings.Count, "warnings");
            }
        }

        public static void Groups_ResetIsLockedOutAfterSending()
        {
            using (Folder f = new Folder())
            using (Bench b = new Bench(1))
            using (CopyGroups g = new CopyGroups(f.Dir, "test"))
            {
                CopyEngine e;
                g.Add(out e);
                Save(g, e, b.Settings);
                b.Engine = e;
                g.Reset(e, b);
                b.Settle();
                True(!g.IsResetLockedOut(e), "nothing was sent");
                b.SetPosition(b.M, 1);
                g.Reset(e, b);
                True(g.IsResetLockedOut(e), "locked out");
                b.Settle();
                b.Nets("reset", 1);
            }
        }

        public static void Groups_UnwritableFolderIsReported()
        {
            using (Folder f = new Folder())
            using (CopyGroups g = new CopyGroups(f.Dir, "test"))
            {
                CopyEngine e;
                Directory.CreateDirectory(f.File);      // a folder where the file should go
                string problem = g.Add(out e);
                True(problem != null && problem.Contains("could not be written"), "problem: " + problem);
                Eq(1, g.Engines.Count, "group still usable");
            }
        }
    }
}
