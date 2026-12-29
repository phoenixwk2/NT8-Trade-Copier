using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using NinjaTrader.Cbi;

namespace NinjaTrader.NinjaScript.AddOns.TradeCopier
{
    /// <summary>
    /// Copies one Copy Group's Master to its Followers. Ported from reference/SimpleTradeCopierV5.cs, which is the
    /// authority on trading behavior; docs/spec.md lists the differences.
    /// </summary>
    /// <remarks>
    /// Threading rules, kept from V5:
    ///   - syncLock guards only the engine's own bookkeeping. Nothing that calls into NinjaTrader (Submit, Change, Cancel,
    ///     CreateOrder, locking Positions/Executions/Orders, reading order state) runs while it is held.
    ///   - NinjaTrader event handlers only capture data, do brief bookkeeping, and hand work off.
    ///   - All copy work runs on one worker thread per engine, so Follower orders go out in Master-event order and
    ///     enabling and RESET are serialized with live copying.
    ///   - ToggleCopying and Reset validate and prompt on the caller's thread, then hand off to the worker.
    /// </remarks>
    public sealed partial class CopyEngine : IDisposable
    {
        #region Constants

        private const string OrderNamePrefix = "TCA";
        private const string V5OrderNamePrefix = "TCv5";
        private const string TwinNameTag = "_O_";
        private const int OrderNameMaxLength = 50;
        private const int CleanupIntervalSeconds = 120;
        private const int ExecutionRetentionMinutes = 60;
        public const int ResetLockoutMs = 5000;
        private const int StuckOrderSeconds = 60;
        private const int MaxPlanLinesShown = 15;
        private const int PartFillSettleMs = 1000;
        private const int AfterMarketOrderMs = 250;
        private const int AdoptSettleMs = 250;
        private const int AdoptSettleMaxMs = 3000;
        private const int SnapshotRetries = 5;
        private const int SnapshotRetryDelayMs = 50;

        private const int ModeOrder = 1;

        private const int ActCreate = 0;
        private const int ActCancel = 1;
        private const int ActChange = 2;

        #endregion

        #region Fields

        private readonly ICopyLog log;

        // Replaced as a whole and only while unlocked (see IsLocked), never changed in place
        private volatile CopyGroupSettings settings;
        private volatile Account masterAccount;
        private volatile List<Account> followerAccounts = new List<Account>();

        // Worker thread - every step that calls into NinjaTrader runs here, serialized
        private BlockingCollection<System.Action> jobQueue;
        private Thread workerThread;
        private volatile bool terminated;
        private int commandBusy;                // 1 = ToggleCopying, Reset or TrySetSettings is running

        // Copier bookkeeping - guarded by syncLock (pure in-memory state only)
        private readonly object syncLock = new object();
        private readonly Dictionary<string, int> masterNet = new Dictionary<string, int>();      // instrument FullName -> signed qty
        private readonly Dictionary<string, int> commanded = new Dictionary<string, int>();      // follower|instrument -> signed qty ordered toward
        private readonly Dictionary<Order, TrackedOrder> trackedOrders = new Dictionary<Order, TrackedOrder>();
        private readonly Dictionary<string, DateTime> processedExecutions = new Dictionary<string, DateTime>();
        private readonly Dictionary<string, SlipStat> slipStats = new Dictionary<string, SlipStat>();
        private DateTime lastCleanupTime = DateTime.MinValue;
        private int copyGeneration;

        // Order Mode bookkeeping - guarded by syncLock
        private readonly Dictionary<Order, MirrorGroup> groups = new Dictionary<Order, MirrorGroup>();      // master order -> mirror group
        private readonly Dictionary<Order, MirrorTwin> twinByOrder = new Dictionary<Order, MirrorTwin>();   // follower order -> twin
        private readonly System.Collections.Concurrent.ConcurrentDictionary<Order, bool> queuedOrders
            = new System.Collections.Concurrent.ConcurrentDictionary<Order, bool>();                         // master orders whose events still wait for the worker
        private readonly Dictionary<Order, int> uncopiedFills = new Dictionary<Order, int>();               // master order not copied yet -> fills already in masterNet
        private readonly HashSet<Order> ignoredMasterOrders = new HashSet<Order>();                         // master orders working at Enable
        private int reconcileQueued;
        private readonly Dictionary<string, DateTime> ocoFills = new Dictionary<string, DateTime>();       // follower OCO id -> when a member filled
        private readonly Dictionary<string, DateTime> masterOcoFills = new Dictionary<string, DateTime>(); // master OCO id -> when a member filled
        private string ocoSessionSuffix = string.Empty;                                                     // new at every enable: ids sent before may be spent
        private readonly Dictionary<string, string> ocoSuffix = new Dictionary<string, string>();          // master OCO|follower -> suffix of the follower OCO id in use (NinjaTrader never lets an OCO id be reused)
        private System.Threading.Timer reconcileTimer;                                                      // delayed reconcile for throttled modifies

        // Auto-correct. autoStates is touched ONLY by the worker thread.
        private System.Threading.Timer autoTimer;
        private int autoCheckQueued;
        private int autoReset;                  // 1 = clear mismatch history at the next check
        private long lastMasterFillTicks;       // UTC ticks of the last master execution (Interlocked)
        private readonly Dictionary<string, AutoState> autoStates = new Dictionary<string, AutoState>();

        private bool masterDown;                // worker thread only: the current Master disconnect was already flagged

        private volatile bool isCopyEnabled;
        private volatile bool enablePending;
        private volatile bool outOfSync;        // FAILURE causes - stay until RESET / next Enable
        private volatile bool outOfSyncPos;     // POSITION causes - auto-correct clears it once every follower matches

        // Stats (Interlocked)
        private int ordersSent;
        private int ordersFilled;
        private int ordersFailed;

        #endregion

        #region Settings

        private int CopyMode { get { return (int)settings.Mode; } }
        private bool UseQuantityMultiplier { get { return settings.UseQuantityMultiplier; } }
        private double QuantityMultiplier { get { return settings.QuantityMultiplier; } }
        private int MaxQuantityPerAccount { get { return settings.MaxPositionPerAccount; } }
        private int ModifyThrottleMs { get { return settings.ModifyThrottleMs; } }
        private bool AutoCorrect { get { return settings.AutoCorrect; } }
        private bool AutoCorrectMissedEntries { get { return settings.CorrectMissedEntries; } }
        private int AutoCorrectIntervalSec { get { return settings.AutoCorrectIntervalSec; } }
        private int AutoCorrectSettleSec { get { return settings.AutoCorrectSettleSec; } }
        private int AutoCorrectMaxAttempts { get { return settings.AutoCorrectMaxAttempts; } }
        private int AutoCorrectCooldownSec { get { return settings.AutoCorrectCooldownSec; } }

        private string ModeName()
        {
            return CopyMode == ModeOrder ? "ORDER" : "EXECUTION";
        }

        public CopyGroupSettings GetSettings()
        {
            return settings.Clone();
        }

        /// <summary>Accounts and settings are locked while copying, enabling or resetting.</summary>
        public bool IsLocked
        {
            get { return isCopyEnabled || enablePending || IsResetRunning; }
        }

        /// <summary>Returns false, changing nothing, while the group is locked.</summary>
        public bool TrySetSettings(CopyGroupSettings value)
        {
            if (!TryBeginCommand()) return false;
            try
            {
                if (IsLocked) return false;
                settings = value.Clone();
                return true;
            }
            finally { EndCommand(); }
        }

        // One command at a time: a prompt may be open on another thread
        private bool TryBeginCommand()
        {
            return !terminated && Interlocked.CompareExchange(ref commandBusy, 1, 0) == 0;
        }

        private void EndCommand()
        {
            Interlocked.Exchange(ref commandBusy, 0);
        }

        #endregion

        #region Lifetime

        public CopyEngine(CopyGroupSettings settings, ICopyLog log)
        {
            this.settings = settings.Clone();
            this.log = log;
            StartWorker();
            Connection.ConnectionStatusUpdate += OnConnectionStatusUpdate;
        }

        /// <summary>
        /// Disposes the engine, unless the group is locked or a copy sent before copying was turned off is still
        /// working: those are followed to the end.
        /// </summary>
        public bool TryClose()
        {
            if (!TryBeginCommand()) return false;
            try
            {
                if (IsLocked || HasWorkingCopierOrders()) return false;
                Dispose();
                return true;
            }
            finally { EndCommand(); }
        }

        public void Dispose()
        {
            if (terminated) return;
            terminated = true;
            bool wasCopying = isCopyEnabled;
            isCopyEnabled = false;
            enablePending = false;

            Connection.ConnectionStatusUpdate -= OnConnectionStatusUpdate;
            StopWorker();
            System.Threading.Timer rt = reconcileTimer;
            reconcileTimer = null;
            if (rt != null)
                rt.Dispose();
            System.Threading.Timer at = autoTimer;
            autoTimer = null;
            if (at != null)
                at.Dispose();

            if (wasCopying)
            {
                Log("Copying stopped: the add-on is closing");
                if (CopyMode == ModeOrder)
                    LogOrderModeShutdownWarning();
            }

            ReleaseAllClaims();
            SubscribeAccounts(null, new List<Account>());

            lock (syncLock)
            {
                masterNet.Clear();
                commanded.Clear();
                trackedOrders.Clear();
                groups.Clear();
                twinByOrder.Clear();
                ignoredMasterOrders.Clear();
                ClearHistoryLocked();
            }
        }

        // Inside syncLock
        private void ClearHistoryLocked()
        {
            uncopiedFills.Clear();
            processedExecutions.Clear();
            slipStats.Clear();
            ocoFills.Clear();
            masterOcoFills.Clear();
            ocoSuffix.Clear();
        }

        #endregion

        #region Worker Thread

        private void StartWorker()
        {
            if (workerThread != null) return;

            jobQueue = new BlockingCollection<System.Action>(new ConcurrentQueue<System.Action>());
            reconcileTimer = new System.Threading.Timer(OnReconcileTimer, null, Timeout.Infinite, Timeout.Infinite);
            autoTimer = new System.Threading.Timer(OnAutoCorrectTimer, null, Timeout.Infinite, Timeout.Infinite);
            workerThread = new Thread(WorkerLoop);
            workerThread.IsBackground = true;
            workerThread.Name = "TradeCopier";
            workerThread.Start();
        }

        private void WorkerLoop()
        {
            BlockingCollection<System.Action> q = jobQueue;
            try
            {
                foreach (System.Action job in q.GetConsumingEnumerable())
                {
                    if (terminated) continue;
                    try
                    {
                        job();
                    }
                    catch (Exception exc)
                    {
                        outOfSync = true;
                        LogError("WORKER ERROR: " + exc.Message);
                        UpdateStatusAsync();
                    }
                }
            }
            catch (Exception exc)
            {
                LogError("Worker stopped: " + exc.Message);
            }
        }

        private void StopWorker()
        {
            BlockingCollection<System.Action> q = jobQueue;
            if (q == null) return;
            try { q.CompleteAdding(); }
            catch (Exception) { }
        }

        // what: named in the debug log, with how long the job waited and took
        private void Enqueue(string what, System.Action job)
        {
            BlockingCollection<System.Action> q = jobQueue;
            if (q == null || terminated) return;
            if (log.DebugOn)
            {
                System.Action plain = job;
                long queued = Stopwatch.GetTimestamp();
                job = () =>
                {
                    string waited = MsSince(queued);
                    long started = Stopwatch.GetTimestamp();
                    try { plain(); }
                    finally { LogDebug(what + ": waited " + waited + ", took " + MsSince(started) + ", " + q.Count + " job(s) waiting"); }
                };
            }
            try { q.Add(job); }
            catch (InvalidOperationException) { }
        }

        #endregion

        #region Status / Log

        /// <summary>Raised from any thread when GetStatus may have changed. Handlers must only post to their own thread.</summary>
        public event System.Action StatusChanged;

        private void UpdateStatusAsync()
        {
            System.Action handler = StatusChanged;
            if (handler == null || terminated) return;
            try { handler(); }
            catch (Exception exc) { LogError("Status display error: " + exc.Message); }
        }

        public CopyStatus GetStatus()
        {
            CopyStatus s = new CopyStatus();
            s.Copying = isCopyEnabled;
            s.Enabling = enablePending;
            s.OutOfSync = outOfSync || outOfSyncPos;
            s.OrdersSent = ordersSent;
            s.OrdersFilled = ordersFilled;
            s.OrdersFailed = ordersFailed;
            lock (syncLock)
            {
                CountTwinsLocked(out s.TwinsLive, out s.TwinsHeld, null);
            }
            return s;
        }

        private void Warn(ICopyPrompts prompts, string text)
        {
            LogWarning("WARNING: " + text.Replace("\n", " "));
            prompts.Warn(text);
        }

        private void Log(string msg) { WriteLog(LogKind.Info, msg); }
        private void LogWarning(string msg) { WriteLog(LogKind.Warning, msg); }
        private void LogError(string msg) { WriteLog(LogKind.Error, msg); }

        // Check log.DebugOn first, so that the text is not even built while debug is off
        private void LogDebug(string msg) { WriteLog(LogKind.Debug, "DEBUG " + msg); }

        private void WriteLog(LogKind kind, string msg)
        {
            log.Write(kind, "[" + settings.Name + "] " + msg);
        }

        private static string MsSince(long timestamp)
        {
            double ms = (Stopwatch.GetTimestamp() - timestamp) * 1000.0 / Stopwatch.Frequency;
            return ms.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + " ms";
        }

        #endregion
    }

    public sealed class CopyStatus
    {
        public bool Copying;
        public bool Enabling;
        public bool OutOfSync;
        public int OrdersSent;
        public int OrdersFilled;
        public int OrdersFailed;
        public int TwinsLive;
        public int TwinsHeld;
    }
}
