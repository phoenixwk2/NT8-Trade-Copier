using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using NinjaTrader.Cbi;

namespace NinjaTrader.NinjaScript.AddOns.TradeCopier
{
    public sealed class LogLine
    {
        public LogKind Kind { get; internal set; }
        public string Text { get; internal set; }
    }

    /// <summary>
    /// Daily log files, each with a size cap, deleted when they are too old. Write only queues the line; a background
    /// thread does the rest, and an error there never reaches the caller.
    /// </summary>
    public sealed class FileLog : ICopyLog, IDisposable
    {
        public const int RecentLines = 1000;
        public const int DefaultKeepDays = 30;
        public static readonly SettingLimit KeepDaysLimit = new SettingLimit("Days to keep logs", 1, 365);

        private const string DayFormat = "yyyy-MM-dd";
        private static readonly Regex OwnFile = new Regex(@"^TradeCopier-(\d{4}-\d{2}-\d{2})(?:-(\d{1,6}))?\.log$");

        private readonly BlockingCollection<Entry> queue = new BlockingCollection<Entry>();
        private readonly Queue<LogLine> recent = new Queue<LogLine>();      // guards itself and written
        private readonly long maxFileBytes;
        private readonly Thread writer;
        private long written;
        private volatile bool debugOn;
        private volatile int keepDays;

        private struct Entry
        {
            public DateTime Time;
            public LogKind Kind;
            public string Text;
        }

        public string Folder { get; private set; }

        /// <summary>Off at every start. May be switched at any time.</summary>
        public bool DebugOn
        {
            get { return debugOn; }
            set
            {
                if (debugOn == value) return;
                debugOn = value;
                Write(LogKind.Info, "Debug logging " + (value ? "ON" : "OFF"));
            }
        }

        /// <summary>Used the next time old files are deleted: at the first line of a run and of each day.</summary>
        public int KeepDays
        {
            get { return keepDays; }
            set { keepDays = value; }
        }

        public FileLog(string folder, int keepDays = DefaultKeepDays, long maxFileBytes = 10 * 1024 * 1024)
        {
            Folder = folder;
            this.keepDays = keepDays;
            this.maxFileBytes = maxFileBytes;
            writer = new Thread(WriteLoop) { IsBackground = true, Name = "TradeCopier log" };
            writer.Start();
        }

        public void Write(LogKind kind, string text)
        {
            Write(DateTime.Now, kind, text);
        }

        internal void Write(DateTime time, LogKind kind, string text)
        {
            try { queue.Add(new Entry { Time = time, Kind = kind, Text = text }); }
            catch (InvalidOperationException) { }       // closed
        }

        /// <summary>
        /// The lines written since position, oldest first, but never more than the last RecentLines. Moves position on;
        /// start with 0.
        /// </summary>
        public List<LogLine> ReadNew(ref long position)
        {
            lock (recent)
            {
                int count = (int)Math.Min(written - position, recent.Count);
                position = written;
                return recent.Skip(recent.Count - count).ToList();
            }
        }

        private void WriteLoop()
        {
            StreamWriter file = null;
            DateTime day = DateTime.MinValue;       // of the open file
            DateTime cleaned = DateTime.MinValue;
            long size = 0;
            Queue<Entry> forLogTab = new Queue<Entry>();

            foreach (Entry item in queue.GetConsumingEnumerable())
            {
                string line = item.Time.ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture) + " " + item.Text;
                try
                {
                    if (cleaned != item.Time.Date)
                    {
                        cleaned = item.Time.Date;
                        DeleteOldFiles(cleaned);
                    }

                    int bytes = Encoding.UTF8.GetByteCount(line) + Environment.NewLine.Length;
                    if (file == null || day != item.Time.Date || (size > 0 && size + bytes > maxFileBytes))
                    {
                        if (file != null) file.Dispose();
                        file = null;
                        FileStream stream = OpenFile(item.Time.Date, bytes);
                        size = stream.Length;
                        file = new StreamWriter(stream, new UTF8Encoding(false));
                        day = item.Time.Date;
                    }
                    file.WriteLine(line);
                    size += bytes;
                    if (queue.Count == 0) file.Flush();
                }
                catch (Exception)
                {
                    // Try again with a new file handle on the next line
                    try { if (file != null) file.Dispose(); }
                    catch (Exception) { }
                    file = null;
                }

                lock (recent)
                {
                    recent.Enqueue(new LogLine { Kind = item.Kind, Text = line });
                    if (recent.Count > RecentLines) recent.Dequeue();
                    written++;
                }

                if (item.Kind == LogKind.Warning || item.Kind == LogKind.Error)
                    forLogTab.Enqueue(item);

                // Only once the file has every line, in case NinjaTrader keeps this thread waiting
                while (queue.Count == 0 && forLogTab.Count > 0)
                    ShowInLogTab(forLogTab.Dequeue());
            }

            while (forLogTab.Count > 0) ShowInLogTab(forLogTab.Dequeue());

            try { if (file != null) file.Dispose(); }
            catch (Exception) { }
        }

        private static void ShowInLogTab(Entry item)
        {
            try { NinjaScript.Log("Trade Copier " + item.Text, item.Kind == LogKind.Error ? LogLevel.Error : LogLevel.Warning); }
            catch (Exception) { }
        }

        // The day's last file, or the next one if this line no longer fits in it
        private FileStream OpenFile(DateTime day, int bytes)
        {
            Directory.CreateDirectory(Folder);
            int part = OwnFiles().Where(f => f.Day == day).Select(f => f.Part).DefaultIfEmpty(1).Max();
            string path = PathOf(day, part);
            FileInfo last = new FileInfo(path);
            if (last.Exists && last.Length > 0 && last.Length + bytes > maxFileBytes) path = PathOf(day, part + 1);
            return new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
        }

        private string PathOf(DateTime day, int part)
        {
            return Path.Combine(Folder, "TradeCopier-" + day.ToString(DayFormat, CultureInfo.InvariantCulture) + (part > 1 ? "-" + part : string.Empty) + ".log");
        }

        private void DeleteOldFiles(DateTime today)
        {
            if (!Directory.Exists(Folder)) return;
            foreach (OwnLogFile f in OwnFiles().Where(f => f.Day < today.AddDays(-keepDays)))
            {
                try { File.Delete(f.Path); }
                catch (Exception) { }       // open elsewhere: tried again tomorrow
            }
        }

        private struct OwnLogFile
        {
            public string Path;
            public DateTime Day;
            public int Part;
        }

        // Only names this class gives. Anything else in the folder is the user's.
        private List<OwnLogFile> OwnFiles()
        {
            List<OwnLogFile> found = new List<OwnLogFile>();
            foreach (string path in Directory.GetFiles(Folder))
            {
                Match m = OwnFile.Match(Path.GetFileName(path));
                DateTime day;
                if (m.Success && DateTime.TryParseExact(m.Groups[1].Value, DayFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out day))
                    found.Add(new OwnLogFile { Path = path, Day = day, Part = m.Groups[2].Success ? int.Parse(m.Groups[2].Value) : 1 });
            }
            return found;
        }

        /// <summary>Writes what is queued, waiting at most two seconds.</summary>
        public void Dispose()
        {
            queue.CompleteAdding();
            writer.Join(2000);
        }
    }
}
