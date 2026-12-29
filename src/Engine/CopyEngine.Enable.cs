using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using NinjaTrader.Cbi;

namespace NinjaTrader.NinjaScript.AddOns.TradeCopier
{
    // Turning copying on and off, and the Master snapshot taken when it is turned on.
    public sealed partial class CopyEngine
    {
        // Turns copying on or off. Call from the thread that shows the prompts; it blocks while they are open.
        public void ToggleCopying(ICopyPrompts prompts)
        {
            if (isCopyEnabled || enablePending)
            {
                DisableCopying(prompts);
                return;
            }

            if (!TryBeginCommand()) return;
            try { TryEnableCopying(prompts); }
            finally { EndCommand(); }
        }

        private void TryEnableCopying(ICopyPrompts prompts)
        {
            // A RESET that is still running uses the resolved accounts
            if (IsResetRunning)
            {
                Warn(prompts, "RESET is still running. Wait for it to finish, then try again.");
                return;
            }

            string invalid = settings.Validate();
            if (invalid != null) { Warn(prompts, invalid); return; }

            bool orderMode = CopyMode == ModeOrder;

            if (!settings.MultiplierFitsMode)
            {
                Warn(prompts, "Order Mode requires a WHOLE-NUMBER Quantity Multiplier (for example 1, 2 or 3). Current value: "
                     + QuantityMultiplier.ToString("0.##") + ".\n\nChange it in the group's settings, or switch to Execution Mode.");
                return;
            }

            ResolvedAccounts found = ResolveAccounts();
            if (found.Missing.Count > 0)
            {
                Warn(prompts, "These saved accounts could not be found: " + string.Join(", ", found.Missing)
                     + ".\n\nConnect them, or remove them from the group, then try again.");
                return;
            }
            if (found.Master == null) { Warn(prompts, "No master account configured."); return; }
            if (found.Followers.Count == 0) { Warn(prompts, "No valid follower accounts configured."); return; }
            if (found.Master.Connection == null || found.Master.Connection.Status != ConnectionStatus.Connected)
            {
                Warn(prompts, "Master account '" + found.Master.Name + "' is not connected.");
                return;
            }

            string v5Account = FindAccountWithV5Orders(found);
            if (v5Account != null)
            {
                Warn(prompts, "Account '" + v5Account + "' has working orders from the Simple Trade Copier V5 indicator.\n\n"
                     + "Turn V5 off and cancel its orders first. Never run both copiers on the same accounts.");
                return;
            }

            string conflict;
            if (!TryClaimAccounts(found, false, out conflict))
            {
                Warn(prompts, "Account '" + conflict + "' is already in use by another active Copy Group.\n\n"
                     + "Turn that group off first. Running two copiers on the same accounts duplicates orders.");
                return;
            }

            // Whatever stops the enable, an error included, must not leave the accounts claimed
            bool queued = false;
            try { queued = PreviewEnable(prompts, found, orderMode); }
            finally
            {
                if (!queued)
                    ReleaseClaims();
            }
        }

        // Returns true if the enable was handed to the worker
        private bool PreviewEnable(ICopyPrompts prompts, ResolvedAccounts found, bool orderMode)
        {
            if (HasWorkingCopierOrders())
            {
                Warn(prompts, "Copier orders from a previous session are still working. Wait for them to finish, then try again.");
                return false;
            }

            CommitAccounts(found);

            List<SyncItem> plan = BuildSyncPlan();
            if (plan.Count > 0)
            {
                string acNote = !AutoCorrect
                    ? "Auto-Correct is OFF."
                    : "Auto-Correct is ON: it fixes stray, oversized and wrong-side positions, and "
                      + (AutoCorrectMissedEntries ? "corrects missed entries at market." : "only flags missed entries (Correct Missed Entries is OFF).");
                string msg = "These followers don't match the master:\n\n" + FormatPlan(plan)
                             + (orderMode
                                ? "\nIn Order Mode copying itself does not bring followers into line. " + acNote
                                  + " Exit orders are held until the follower holds a position.\n\n"
                                  + "Recommended: click No, then use RESET to sync now.\n\nEnable copying anyway?"
                                : "\nIf you enable anyway, they will be brought into line by market orders on the NEXT master fill. " + acNote + "\n\n"
                                  + "Recommended: click No, then use RESET to sync now.\n\nEnable copying anyway?");
                if (!prompts.Confirm(msg, "Trade Copier - Followers Out Of Sync"))
                {
                    Log("Enable cancelled at the out-of-sync prompt");
                    return false;
                }
            }

            // Order Mode: preview of leftover state (re-link / adopt / orphans). Decisions are carried out by the worker.
            bool adoptFresh = false;
            bool cancelOrphans = false;
            HashSet<Order> previewed = null;
            if (orderMode)
            {
                AdoptionPlan ap = BuildAdoptionPlan(false, null);
                previewed = ap.Seen;
                string relinkLine = ap.RelinkedMasters > 0
                    ? ap.RelinkedOrders + " tagged follower order(s) will be re-linked to " + ap.RelinkedMasters + " working master order(s).\n\n"
                    : string.Empty;
                bool prompted = false;

                if (ap.Fresh.Count > 0)
                {
                    List<string> freshLines = new List<string>();
                    foreach (Order fo in ap.Fresh)
                        freshLines.Add("  " + DescribeOrder(fo));

                    adoptFresh = prompts.Confirm(relinkLine + ap.Fresh.Count + " master order(s) are already working:\n\n" + FormatLines(freshLines)
                        + "\nAdopt them now?\n\nYES = mirror them to followers (exit orders are held until a follower holds a position)"
                        + "\nNO = ignore them (they will not be mirrored)",
                        "Trade Copier - Master Orders Already Working");
                    Log("Enable: adopt " + ap.Fresh.Count + " working master order(s) = " + (adoptFresh ? "YES" : "NO"));
                    relinkLine = string.Empty;
                    prompted = true;
                }

                if (ap.Orphans.Count > 0)
                {
                    cancelOrphans = prompts.Confirm(relinkLine + ap.Orphans.Count + " follower order(s) tagged by Trade Copier match no working master order:\n\n"
                        + FormatLines(LeftoverLines(ap.Orphans)) + "\nThey will not be managed.\n\nYES = cancel them now"
                        + "\nNO = leave them working (flagged OUT OF SYNC)",
                        "Trade Copier - Orphan Follower Orders");
                    Log("Enable: cancel " + ap.Orphans.Count + " orphan follower order(s) = " + (cancelOrphans ? "YES" : "NO"));
                    relinkLine = string.Empty;
                    prompted = true;
                }

                if (!prompted && relinkLine.Length > 0)
                    prompts.Inform(relinkLine.Trim());
            }
            else if (!AskAboutOrderModeCopies(prompts, out cancelOrphans))
            {
                return false;
            }

            int gen;
            lock (syncLock)
            {
                copyGeneration++;
                gen = copyGeneration;
                enablePending = true;
            }

            UpdateStatusAsync();

            bool mismatch = plan.Count > 0;
            Enqueue("Enable", () => RunEnable(gen, mismatch, adoptFresh, cancelOrphans, previewed));
            return true;
        }

        // Execution Mode does not manage the orders Order Mode left working, but they can still fill on top of its
        // own copies. Returns false if the user chose not to turn copying on.
        private bool AskAboutOrderModeCopies(ICopyPrompts prompts, out bool cancel)
        {
            cancel = false;
            List<LeftoverOrder> left = ReadLeftoverTaggedOrders();
            if (left.Count == 0) return true;

            PromptAnswer choice = prompts.AskYesNoCancel(left.Count + " follower order(s) placed by Order Mode are still working:\n\n"
                + FormatLines(LeftoverLines(left))
                + "\nExecution Mode does not manage them. If they fill, a follower can end up with a bigger position than the Master.\n"
                + "Stops and targets among them may be protecting open positions: cancelling those leaves the positions without them.\n\n"
                + "YES = cancel them, then turn copying on\nNO = leave them working and turn copying on (flagged OUT OF SYNC)\n"
                + "CANCEL = leave copying off (to re-link them instead, switch to Order Mode and turn copying on)",
                "Trade Copier - Follower Orders Still Working");
            Log("Enable: " + left.Count + " follower order(s) left by Order Mode - "
                + (choice == PromptAnswer.Yes ? "cancel them" : choice == PromptAnswer.No ? "leave them working" : "enable cancelled"));
            cancel = choice == PromptAnswer.Yes;
            return choice != PromptAnswer.Cancel;
        }

        // Worker thread. Snapshot and enable are serialized with fill processing.
        // Order Mode also re-links / adopts / ignores master orders and handles orphan follower orders (BuildAdoptionPlan).
        private void RunEnable(int gen, bool mismatch, bool adoptFresh, bool cancelOrphans, HashSet<Order> previewed)
        {
            bool orderMode = CopyMode == ModeOrder;
            AdoptionPlan ap = orderMode ? BuildAdoptionPlan(adoptFresh, previewed) : null;   // NinjaTrader reads, outside syncLock

            // In Execution Mode every follower order Order Mode left behind is an orphan
            List<LeftoverOrder> orphans = orderMode ? ap.Orphans : ReadLeftoverTaggedOrders();

            // Orphans go before positions are read: one may fill instead, and then that follower lacks less. Cancelling can take
            // seconds, so the plan is made again afterwards. Orphans it still finds could not be cancelled.
            if (cancelOrphans && orphans.Count > 0)
            {
                lock (syncLock)
                {
                    if (gen != copyGeneration || terminated) return;
                }
                int filledBefore = TotalFilled(orphans);
                CancelOrphans(orphans, "ORPHAN");
                if (TotalFilled(orphans) != filledBefore)
                {
                    mismatch = true;
                    LogWarning("WARNING: an orphan order filled instead of being cancelled - check follower positions");
                }
                if (orderMode) ap = BuildAdoptionPlan(adoptFresh, previewed);
                orphans = orderMode ? ap.Orphans : ReadLeftoverTaggedOrders();
            }

            MasterSnapshot snap = ap != null ? ReadSettledSnapshot(ap) : ReadMasterSnapshot();
            mismatch = mismatch || BuildSyncPlan().Count > 0;     // the Master may have filled since the preview
            bool enabled = false;

            lock (syncLock)
            {
                if (gen == copyGeneration && !terminated)
                {
                    groups.Clear();
                    ClearLateExitsLocked();
                    ApplyMasterSnapshot(snap);
                    commanded.Clear();
                    twinByOrder.Clear();
                    ignoredMasterOrders.Clear();
                    ocoSuffix.Clear();
                    ocoSessionSuffix = NewOcoSuffix();
                    if (ap != null)
                    {
                        foreach (Order o in ap.Ignore)
                            ignoredMasterOrders.Add(o);
                    }
                    outOfSync = !snap.Stable;
                    outOfSyncPos = mismatch;
                    isCopyEnabled = true;
                    enablePending = false;
                    enabled = true;
                }
            }

            if (enabled)
                Log("Copying ENABLED (" + ModeName() + " mode)"
                    + (mismatch ? " (followers out of sync)" : ""));

            if (enabled && log.DebugOn)
                LogDebug("Settings: " + settings.Describe());

            if (enabled)
                StartAutoCorrect();

            if (enabled && ap != null)
                ApplyAdoptionPlan(ap, snap);
            else if (enabled)
                FlagUnmanagedOrders(orphans, "follower order(s) left by Order Mode are still working and are NOT managed:");

            if (enabled)
                RecheckMasterConnection();

            UpdateStatusAsync();
        }

        private void DisableCopying(ICopyPrompts prompts)
        {
            bool orderMode = CopyMode == ModeOrder;
            int live = 0;
            int held = 0;
            HashSet<string> accts = new HashSet<string>();

            lock (syncLock)
            {
                copyGeneration++;      // cancels any pending enable
                isCopyEnabled = false;
                enablePending = false;

                if (orderMode)
                {
                    CountTwinsLocked(out live, out held, accts);
                    groups.Clear();
                    ClearLateExitsLocked();
                    twinByOrder.Clear();
                    ignoredMasterOrders.Clear();
                }
            }
            StopAutoCorrect();
            ReleaseClaims();
            Log("Copying DISABLED");
            UpdateStatusAsync();

            if (orderMode && (live > 0 || held > 0))
            {
                string msg = "Copying is OFF.\n\n";
                if (live > 0)
                    msg += live + " follower working order(s) on " + accts.Count
                           + " account(s) are still ACTIVE and no longer managed. Cancel them in the Orders tab if you don't want them.\n";
                if (held > 0)
                    msg += held + " held exit order(s) were discarded.\n";
                Warn(prompts, msg);
            }
        }

        // Worker thread, no locks held. Reads master positions bracketed by two reads of the
        // execution list; retries if the master filled mid-read so positions and marked
        // executions describe the same moment.
        private MasterSnapshot ReadMasterSnapshot()
        {
            MasterSnapshot snap = null;

            for (int attempt = 0; attempt < SnapshotRetries; attempt++)
            {
                HashSet<string> before = ReadMasterExecutionIds(null);
                snap = ReadMasterPositions();
                HashSet<string> after = ReadMasterExecutionIds(snap.UncopiedFills);
                snap.ExecutionIds = after;

                if (before.SetEquals(after))
                {
                    if (log.DebugOn)
                        LogDebug("Master positions read: " + (snap.Net.Count == 0 ? "flat" : string.Join(", ", snap.Net.Select(kv => kv.Key + " " + FormatPos(kv.Value))))
                            + ", " + after.Count + " execution(s) already known");
                    snap.Stable = true;
                    return snap;
                }
                Thread.Sleep(SnapshotRetryDelayMs);
            }

            LogWarning("WARNING: Master kept filling during snapshot - verify followers and RESET when the master is idle");
            snap.Stable = false;
            return snap;
        }

        // Worker thread, while copying is still off. NinjaTrader shows a fill on the order before it shows in the position,
        // so when an order being adopted is part-filled, wait until orders and positions have stopped changing.
        private MasterSnapshot ReadSettledSnapshot(AdoptionPlan ap)
        {
            string last = null;
            DateTime start = DateTime.UtcNow;
            DateTime since = start;
            while (true)
            {
                MasterSnapshot snap = ReadMasterSnapshot();
                foreach (Order o in ap.Seen)
                    snap.UncopiedFills.Remove(o);       // adopted or ignored with the plan
                ap.FollowerPos.Clear();
                ap.FollowerFills.Clear();

                bool partFilled = false;
                List<int> seen = new List<int>();
                foreach (AdoptItem item in ap.Adopt)
                {
                    int filled;
                    int net;
                    if (snap.OrderFills.TryGetValue(item.Master, out filled)) partFilled = true;
                    snap.Net.TryGetValue(item.Master.Instrument.FullName, out net);
                    seen.Add(filled);
                    seen.Add(net);
                    foreach (Account f in followerAccounts)
                    {
                        int pos = GetSignedPosition(f, item.Master.Instrument);
                        ap.FollowerPos[FollowerKey(f, item.Master.Instrument)] = pos;
                        seen.Add(pos);

                        Order own;
                        if (!item.Relink.TryGetValue(f.Name, out own)) continue;
                        ap.FollowerFills[own] = own.Filled;
                        seen.Add(ap.FollowerFills[own]);
                    }
                }
                if (!partFilled || terminated) return snap;

                string now = string.Join(",", seen);
                if (now != last)
                {
                    last = now;
                    since = DateTime.UtcNow;
                }
                else if ((DateTime.UtcNow - since).TotalMilliseconds >= AdoptSettleMs)
                {
                    return snap;
                }

                if ((DateTime.UtcNow - start).TotalMilliseconds > AdoptSettleMaxMs)
                {
                    LogWarning("WARNING: orders kept filling while they were being adopted - check follower quantities");
                    snap.Stable = false;
                    return snap;
                }
                Thread.Sleep(SnapshotRetryDelayMs);
            }
        }

        private MasterSnapshot ReadMasterPositions()
        {
            MasterSnapshot snap = new MasterSnapshot();
            if (CopyMode == ModeOrder)
            {
                lock (masterAccount.Orders)
                {
                    foreach (Order o in masterAccount.Orders)
                    {
                        if (o.Filled > 0) snap.OrderFills[o] = o.Filled;
                    }
                }
            }
            lock (masterAccount.Positions)
            {
                foreach (Position p in masterAccount.Positions)
                {
                    if (p.MarketPosition != MarketPosition.Flat)
                    {
                        snap.Net[p.Instrument.FullName] = SignedQty(p);
                        snap.Instruments[p.Instrument.FullName] = p.Instrument;
                    }
                }
            }
            return snap;
        }

        // uncopied (optional) receives the fills of orders whose events are still waiting for this thread
        private HashSet<string> ReadMasterExecutionIds(Dictionary<Order, int> uncopied)
        {
            HashSet<string> ids = new HashSet<string>();
            List<Execution> fills = new List<Execution>();
            lock (masterAccount.Executions)
            {
                foreach (Execution ex in masterAccount.Executions)
                {
                    if (!string.IsNullOrEmpty(ex.ExecutionId) && ids.Add(ex.ExecutionId))
                        fills.Add(ex);
                }
            }

            // Outside the lock: reading an execution's order may take locks of NinjaTrader's own
            if (uncopied != null && !queuedOrders.IsEmpty)
            {
                foreach (Execution ex in fills)
                {
                    Order o = ex.Order;
                    if (o == null || !queuedOrders.ContainsKey(o)) continue;
                    int filled;
                    uncopied.TryGetValue(o, out filled);
                    uncopied[o] = filled + ex.Quantity;
                }
            }
            return ids;
        }

        // Inside syncLock. Pure bookkeeping.
        private void ApplyMasterSnapshot(MasterSnapshot snap)
        {
            masterNet.Clear();
            foreach (KeyValuePair<string, int> kv in snap.Net)
                masterNet[kv.Key] = kv.Value;

            uncopiedFills.Clear();
            foreach (KeyValuePair<Order, int> kv in snap.UncopiedFills)
            {
                if (!groups.ContainsKey(kv.Key) && !ignoredMasterOrders.Contains(kv.Key))    // neither gets copied anew
                    uncopiedFills[kv.Key] = kv.Value;
            }

            DateTime now = DateTime.Now;
            foreach (string id in snap.ExecutionIds)
                processedExecutions[id] = now;
        }
    }
}
