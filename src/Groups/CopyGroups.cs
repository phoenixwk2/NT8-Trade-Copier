using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;

namespace NinjaTrader.NinjaScript.AddOns.TradeCopier
{
    /// <summary>
    /// All Copy Groups, their saved settings and the log. Owned by the add-on; windows only view it. Safe to call from
    /// any window's thread. Methods that return a string return what to tell the user, or null.
    /// </summary>
    public sealed class CopyGroups : IDisposable
    {
        private readonly object gate = new object();
        private readonly List<CopyEngine> engines = new List<CopyEngine>();
        private readonly Dictionary<CopyEngine, DateTime> resetTimes = new Dictionary<CopyEngine, DateTime>();
        private readonly SettingsFile file;
        private readonly FileLog log;
        private bool disposed;

        /// <summary>Raised on the calling thread when a group was added, removed or saved. Handlers must only post.</summary>
        public event Action Changed;

        /// <summary>Why the saved groups could not be read, or null. Cleared by the next successful save.</summary>
        public string LoadProblem { get; private set; }

        public string LogFolder { get { return log.Folder; } }

        public CopyGroups(string folder, string version)
        {
            log = new FileLog(Path.Combine(folder, "logs"));
            log.Write("Trade Copier " + version + " started");
            file = new SettingsFile(Path.Combine(folder, "settings.xml"));

            string problem;
            foreach (CopyGroupSettings s in file.Load(out problem))
                engines.Add(new CopyEngine(s, log.Write));
            LoadProblem = problem;
            log.Write(problem != null ? "WARNING: " + problem : engines.Count + " Copy Group(s) loaded");
        }

        public List<CopyEngine> Engines
        {
            get { lock (gate) { return engines.ToList(); } }
        }

        public string Add(out CopyEngine added)
        {
            string problem;
            lock (gate)
            {
                added = null;
                if (disposed) return "The add-on is closing.";
                HashSet<string> names = new HashSet<string>(engines.Select(e => e.GetSettings().Name), StringComparer.OrdinalIgnoreCase);
                int n = 1;
                while (names.Contains("Copy Group " + n)) n++;
                added = new CopyEngine(new CopyGroupSettings { Name = "Copy Group " + n }, log.Write);
                engines.Add(added);
                problem = WriteFile();
            }
            RaiseChanged();
            return problem;
        }

        /// <param name="applied">True if the group now uses the settings, even if writing them to disk failed.</param>
        public string Save(CopyEngine engine, CopyGroupSettings value, out bool applied)
        {
            applied = false;
            string problem;
            lock (gate)
            {
                CopyGroupSettings s = value.Clone();
                s.Name = s.Name.Trim();
                if (s.Name.Length == 0) return "The group needs a name.";
                if (engines.Any(e => e != engine && string.Equals(e.GetSettings().Name, s.Name, StringComparison.OrdinalIgnoreCase)))
                    return "Another group is already called '" + s.Name + "'.";
                string invalid = s.Validate();
                if (invalid != null) return invalid;
                if (!s.MultiplierFitsMode) return "Order Mode needs a whole-number quantity multiplier.";
                if (!engines.Contains(engine) || !engine.TrySetSettings(s))
                    return "The group is in use or was removed, so nothing was saved.";
                applied = true;
                log.Write("[" + s.Name + "] Settings saved");
                problem = WriteFile();
            }
            RaiseChanged();
            return problem;
        }

        public string Remove(CopyEngine engine)
        {
            string problem;
            lock (gate)
            {
                if (!engines.Contains(engine)) return null;
                if (!engine.TryClose())
                    return "The group is in use, or orders it sent are still working. Wait for them to finish, then try again.";
                engines.Remove(engine);
                resetTimes.Remove(engine);
                log.Write("[" + engine.GetSettings().Name + "] Copy Group removed");
                problem = WriteFile();
            }
            RaiseChanged();
            return problem;
        }

        /// <summary>Turns the group on or off. Call from the thread that shows the prompts.</summary>
        public void Toggle(CopyEngine engine, ICopyPrompts prompts)
        {
            CopyStatus s = engine.GetStatus();
            if (s.Copying || s.Enabling || IsAllowed(engine, prompts))
                engine.ToggleCopying(prompts);
        }

        /// <summary>Call from the thread that shows the prompts.</summary>
        public void Reset(CopyEngine engine, ICopyPrompts prompts)
        {
            if (!IsAllowed(engine, prompts) || !engine.Reset(prompts)) return;
            lock (gate) { resetTimes[engine] = DateTime.UtcNow; }
        }

        /// <summary>True for a few seconds after a RESET sent orders.</summary>
        public bool IsResetLockedOut(CopyEngine engine)
        {
            DateTime sent;
            lock (gate)
            {
                return resetTimes.TryGetValue(engine, out sent)
                       && Math.Abs((DateTime.UtcNow - sent).TotalMilliseconds) < CopyEngine.ResetLockoutMs;
            }
        }

        // The window does not offer such accounts, but the file can be edited by hand
        private static bool IsAllowed(CopyEngine engine, ICopyPrompts prompts)
        {
            List<string> refused = AccountDirectory.NotAllowed(engine.GetSettings());
            if (refused.Count == 0) return true;
            prompts.Warn("Only simulation accounts can be used for now. Remove from the group: " + string.Join(", ", refused) + ".");
            return false;
        }

        // Inside gate
        private string WriteFile()
        {
            try
            {
                file.Save(engines.Select(e => e.GetSettings()));
                LoadProblem = null;
                return null;
            }
            catch (Exception exc)
            {
                string problem = "The change is in use now but could not be written to disk, so it will be lost when NinjaTrader closes: " + exc.Message;
                log.Write("WARNING: " + problem);
                return problem;
            }
        }

        private void RaiseChanged()
        {
            Action handler = Changed;
            if (handler != null) handler();
        }

        public void Dispose()
        {
            List<CopyEngine> old;
            lock (gate)
            {
                if (disposed) return;
                disposed = true;
                old = engines.ToList();
                engines.Clear();
            }
            foreach (CopyEngine e in old) e.Dispose();
            log.Dispose();
        }
    }
}
