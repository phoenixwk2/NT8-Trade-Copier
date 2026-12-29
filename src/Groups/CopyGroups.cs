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
        private readonly CopyFigures figures = new CopyFigures();
        private bool disposed;
        private bool logDaysUnsaved;    // in use, but not in the file

        /// <summary>Raised on the calling thread when a group was added, removed or saved. Handlers must only post.</summary>
        public event Action Changed;

        /// <summary>Why the saved groups could not be read, or null. Cleared by the next successful save.</summary>
        public string LoadProblem { get; private set; }

        public FileLog Log { get { return log; } }

        /// <summary>What all groups did this trading day, removed ones included.</summary>
        public CopyFigures Figures { get { return figures; } }

        public CopyGroups(string folder, string version)
        {
            file = new SettingsFile(Path.Combine(folder, "settings.xml"));
            string problem;
            List<CopyGroupSettings> saved = file.Load(out problem);

            log = new FileLog(Path.Combine(folder, "logs"), file.KeepLogDays);
            log.Write(LogKind.Info, "Trade Copier " + version + " started, log files are kept for " + file.KeepLogDays + " day(s)");
            foreach (CopyGroupSettings s in saved)
                engines.Add(new CopyEngine(s, log, figures));
            LoadProblem = problem;
            if (problem != null) LogWarning(problem);
            else log.Write(LogKind.Info, engines.Count + " Copy Group(s) loaded");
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
                added = new CopyEngine(new CopyGroupSettings { Name = "Copy Group " + n }, log, figures);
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
                log.Write(LogKind.Info, "[" + s.Name + "] Settings saved");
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
                log.Write(LogKind.Info, "[" + engine.GetSettings().Name + "] Copy Group removed");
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
        private bool IsAllowed(CopyEngine engine, ICopyPrompts prompts)
        {
            List<string> refused = AccountDirectory.NotAllowed(engine.GetSettings());
            if (refused.Count == 0) return true;
            string text = "Only simulation accounts can be used for now. Remove from the group: " + string.Join(", ", refused) + ".";
            LogWarning("[" + engine.GetSettings().Name + "] " + text);
            prompts.Warn(text);
            return false;
        }

        /// <summary>Counts from the next time old files are deleted. Also saved, unless that returns a problem.</summary>
        public string SetKeepLogDays(int days)
        {
            string invalid = FileLog.KeepDaysLimit.Check(days);
            if (invalid != null) return invalid;
            lock (gate)
            {
                if (disposed) return null;      // the groups are gone from memory: writing now would erase them from the file
                if (days == file.KeepLogDays && !logDaysUnsaved) return null;
                if (days != file.KeepLogDays) log.Write(LogKind.Info, "Log files are now kept for " + days + " day(s)");
                file.KeepLogDays = log.KeepDays = days;
                logDaysUnsaved = true;
                // Writing now would replace the unreadable file, which only a change to the groups should do
                return LoadProblem != null ? "Not saved while the saved Copy Groups cannot be read." : WriteFile();
            }
        }

        private void LogWarning(string text)
        {
            log.Write(LogKind.Warning, "WARNING: " + text);
        }

        // Inside gate
        private string WriteFile()
        {
            try
            {
                file.Save(engines.Select(e => e.GetSettings()));
                LoadProblem = null;
                logDaysUnsaved = false;
                return null;
            }
            catch (Exception exc)
            {
                string problem = "The change is in use now but could not be written to disk, so it will be lost when NinjaTrader closes: " + exc.Message;
                LogWarning(problem);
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
