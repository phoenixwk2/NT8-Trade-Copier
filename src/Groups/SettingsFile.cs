using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Xml.Linq;

namespace NinjaTrader.NinjaScript.AddOns.TradeCopier
{
    /// <summary>The add-on's own file with all Copy Groups. It never holds whether copying was on.</summary>
    public sealed class SettingsFile
    {
        private const int Version = 1;

        private readonly string path;
        private bool unreadable;

        /// <summary>Days to keep log files, for all groups. Written by Save.</summary>
        public int KeepLogDays = FileLog.DefaultKeepDays;

        public SettingsFile(string path)
        {
            this.path = path;
        }

        /// <summary>Never throws. A file that cannot be read gives no groups and a problem to show.</summary>
        public List<CopyGroupSettings> Load(out string problem)
        {
            problem = null;
            try
            {
                if (!File.Exists(path)) return new List<CopyGroupSettings>();

                XElement root = XDocument.Load(path).Root;
                if (root.Name != "TradeCopier") throw new FormatException("not a Trade Copier settings file");
                int version = Read(root, "version", Version);
                if (version != Version) throw new FormatException("written by a different version (" + version + ")");
                List<CopyGroupSettings> groups = root.Elements("CopyGroup").Select(ReadGroup).ToList();
                KeepLogDays = ReadKeepLogDays(root);
                return groups;
            }
            catch (Exception exc)
            {
                unreadable = true;
                KeepLogDays = (int)FileLog.KeepDaysLimit.Max;
                problem = "The saved Copy Groups could not be read: " + exc.Message
                    + " The file has not been changed. If you save now, a copy of it is kept next to it.";
                return new List<CopyGroupSettings>();
            }
        }

        /// <summary>Throws if the file cannot be written; the old file is then still there.</summary>
        public void Save(IEnumerable<CopyGroupSettings> groups)
        {
            string folder = Path.GetDirectoryName(path);
            Directory.CreateDirectory(folder);
            if (unreadable && File.Exists(path))
                File.Copy(path, Path.Combine(folder, "settings-unreadable-" + DateTime.Now.ToString("yyyyMMdd-HHmmss-fff") + ".xml"), false);

            // Written beside the old file and then swapped, so a crash cannot leave half a file
            string temp = path + ".tmp";
            new XDocument(new XElement("TradeCopier", new XAttribute("version", Version), new XAttribute("keepLogDays", KeepLogDays), groups.Select(WriteGroup))).Save(temp);
            if (File.Exists(path))
                File.Replace(temp, path, null);
            else
                File.Move(temp, path);
            unreadable = false;
        }

        // Nothing here changes what is traded, so a bad value does not fail the file. When in doubt, logs are kept.
        private static int ReadKeepLogDays(XElement root)
        {
            int days;
            try { days = Read(root, "keepLogDays", FileLog.DefaultKeepDays); }
            catch (FormatException) { days = 0; }
            return FileLog.KeepDaysLimit.Check(days) == null ? days : (int)FileLog.KeepDaysLimit.Max;
        }

        private static XElement WriteGroup(CopyGroupSettings s)
        {
            return new XElement("CopyGroup",
                new XAttribute("name", s.Name),
                new XAttribute("master", s.MasterAccount),
                new XAttribute("mode", s.Mode),
                new XAttribute("useQuantityMultiplier", s.UseQuantityMultiplier),
                new XAttribute("quantityMultiplier", s.QuantityMultiplier),
                new XAttribute("maxPositionPerAccount", s.MaxPositionPerAccount),
                new XAttribute("modifyThrottleMs", s.ModifyThrottleMs),
                new XAttribute("autoCorrect", s.AutoCorrect),
                new XAttribute("correctMissedEntries", s.CorrectMissedEntries),
                new XAttribute("autoCorrectIntervalSec", s.AutoCorrectIntervalSec),
                new XAttribute("autoCorrectSettleSec", s.AutoCorrectSettleSec),
                new XAttribute("autoCorrectMaxAttempts", s.AutoCorrectMaxAttempts),
                new XAttribute("autoCorrectCooldownSec", s.AutoCorrectCooldownSec),
                s.FollowerAccounts.Select(f => new XElement("Follower", new XAttribute("name", f))));
        }

        // A missing value gets its default. A value that is there but makes no sense fails the whole file: guessing a
        // size or a mode could change what is traded. Out-of-range numbers are kept, and refused when enabling.
        private static CopyGroupSettings ReadGroup(XElement e)
        {
            CopyGroupSettings s = new CopyGroupSettings();
            s.Name = Read(e, "name", s.Name);
            s.MasterAccount = Read(e, "master", s.MasterAccount);
            string mode = Read(e, "mode", s.Mode.ToString());
            if (!Enum.GetNames(typeof(CopyGroupMode)).Contains(mode)) throw new FormatException("unknown mode '" + mode + "'");
            s.Mode = (CopyGroupMode)Enum.Parse(typeof(CopyGroupMode), mode);
            s.UseQuantityMultiplier = Read(e, "useQuantityMultiplier", s.UseQuantityMultiplier);
            s.QuantityMultiplier = Read(e, "quantityMultiplier", s.QuantityMultiplier);
            s.MaxPositionPerAccount = Read(e, "maxPositionPerAccount", s.MaxPositionPerAccount);
            s.ModifyThrottleMs = Read(e, "modifyThrottleMs", s.ModifyThrottleMs);
            s.AutoCorrect = Read(e, "autoCorrect", s.AutoCorrect);
            s.CorrectMissedEntries = Read(e, "correctMissedEntries", s.CorrectMissedEntries);
            s.AutoCorrectIntervalSec = Read(e, "autoCorrectIntervalSec", s.AutoCorrectIntervalSec);
            s.AutoCorrectSettleSec = Read(e, "autoCorrectSettleSec", s.AutoCorrectSettleSec);
            s.AutoCorrectMaxAttempts = Read(e, "autoCorrectMaxAttempts", s.AutoCorrectMaxAttempts);
            s.AutoCorrectCooldownSec = Read(e, "autoCorrectCooldownSec", s.AutoCorrectCooldownSec);
            s.FollowerAccounts = e.Elements("Follower").Select(f => Read(f, "name", string.Empty)).Distinct().ToList();
            return s;
        }

        private static T Read<T>(XElement e, string name, T missing)
        {
            XAttribute a = e.Attribute(name);
            if (a == null) return missing;
            try { return (T)Convert.ChangeType(a.Value, typeof(T), CultureInfo.InvariantCulture); }
            catch (Exception exc) { throw new FormatException("'" + a.Value + "' is not a valid " + name, exc); }
        }
    }
}
