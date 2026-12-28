using System;
using System.Collections.Concurrent;
using System.IO;
using System.Text;
using System.Threading;

namespace NinjaTrader.NinjaScript.AddOns.TradeCopier
{
    /// <summary>
    /// Basic daily log file. Write only queues the line; a background thread does the disk work, and a disk error
    /// never reaches the caller.
    /// </summary>
    public sealed class FileLog : IDisposable
    {
        private readonly BlockingCollection<Line> queue = new BlockingCollection<Line>();
        private readonly Thread writer;

        private struct Line
        {
            public DateTime Time;
            public string Text;
        }

        /// <summary>Raised on the log's own thread for each line. Handlers must only post to their own thread.</summary>
        public event Action<string> LineWritten;

        public string Folder { get; private set; }

        public FileLog(string folder)
        {
            Folder = folder;
            writer = new Thread(WriteLoop) { IsBackground = true, Name = "TradeCopier log" };
            writer.Start();
        }

        public void Write(string text)
        {
            try { queue.Add(new Line { Time = DateTime.Now, Text = text }); }
            catch (InvalidOperationException) { }       // closed
        }

        private void WriteLoop()
        {
            StreamWriter file = null;
            DateTime day = DateTime.MinValue;

            foreach (Line item in queue.GetConsumingEnumerable())
            {
                string line = item.Time.ToString("HH:mm:ss.fff") + " " + item.Text;
                try
                {
                    if (file == null || day != item.Time.Date)
                    {
                        if (file != null) file.Dispose();
                        file = null;
                        Directory.CreateDirectory(Folder);
                        string path = Path.Combine(Folder, "TradeCopier-" + item.Time.ToString("yyyy-MM-dd") + ".log");
                        file = new StreamWriter(new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite), new UTF8Encoding(false));
                        day = item.Time.Date;
                    }
                    file.WriteLine(line);
                    if (queue.Count == 0) file.Flush();
                }
                catch (Exception)
                {
                    // Try again with a new file handle on the next line
                    try { if (file != null) file.Dispose(); }
                    catch (Exception) { }
                    file = null;
                }

                Action<string> handler = LineWritten;
                if (handler != null)
                {
                    try { handler(line); }
                    catch (Exception) { }
                }
            }

            try { if (file != null) file.Dispose(); }
            catch (Exception) { }
        }

        /// <summary>Writes what is queued, waiting at most two seconds.</summary>
        public void Dispose()
        {
            queue.CompleteAdding();
            writer.Join(2000);
        }
    }
}
