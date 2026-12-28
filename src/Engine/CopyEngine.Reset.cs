using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using NinjaTrader.Cbi;

namespace NinjaTrader.NinjaScript.AddOns.TradeCopier
{
    // RESET, and the position comparison it shares with enabling and Auto-Correct.
    public sealed partial class CopyEngine
    {
        // Validates, previews and confirms, then hands off to the worker. Call from the thread that shows the prompts.
        // Returns true if market orders are on the way; the caller should then block RESET for ResetLockoutMs.
        public bool Reset(ICopyPrompts prompts)
        {
            if (!TryBeginCommand()) return false;
            try { return TryReset(prompts); }
            finally { EndCommand(); }
        }

        private bool TryReset(ICopyPrompts prompts)
        {
            bool active = isCopyEnabled || enablePending;
            ResolvedAccounts found = null;
            if (!active)
            {
                if (IsResetRunning)
                {
                    Warn(prompts, "RESET is still running. Wait for it to finish, then try again.");
                    return false;
                }

                string invalid = settings.Validate();
                if (invalid != null) { Warn(prompts, invalid); return false; }

                found = ResolveAccounts();
                foreach (string name in found.Missing)
                    Log("WARNING: account '" + name + "' not found - RESET leaves it out");
                if (found.Master == null || found.Followers.Count == 0)
                {
                    Warn(prompts, "Master and at least one follower must be configured and found.");
                    return false;
                }
            }

            // Without a connection the Master's positions may read as flat
            Account master = found != null ? found.Master : masterAccount;
            if (!IsConnected(master))
            {
                Warn(prompts, "Master account '" + master.Name + "' is not connected, so its positions cannot be trusted. RESET is refused.\n\n"
                     + "Reconnect it, check its positions, then try again.");
                return false;
            }

            if (HasWorkingCopierOrders())
            {
                Warn(prompts, "Copier orders are still working. Wait for them to finish before syncing.");
                return false;
            }

            // Hold the accounts until the worker is done, so no other group can start on them meanwhile
            string conflict;
            if (!TryClaimAccounts(found ?? CurrentAccounts(), true, out conflict))
            {
                Warn(prompts, "Account '" + conflict + "' belongs to another active Copy Group. RESET is refused.");
                return false;
            }

            bool queued = false;
            try
            {
                if (found != null)
                    CommitAccounts(found);
                return PreviewReset(prompts, out queued);
            }
            finally
            {
                if (!queued)
                    EndResetHold();
            }
        }

        private void EnqueueReset(List<SyncItem> confirmed, List<LeftoverOrder> shown, List<LeftoverOrder> cancelFirst)
        {
            Enqueue(() =>
            {
                try { RunReset(confirmed, shown, cancelFirst); }
                finally { EndResetHold(); }
            });
        }

        private bool PreviewReset(ICopyPrompts prompts, out bool queued)
        {
            queued = false;
            List<SyncItem> plan = BuildSyncPlan();

            // Live or held Order Mode orders: RESET may only run when it would send nothing (everything already matches)
            if (plan.Count > 0 && HasActiveTwins())
            {
                Warn(prompts, "Order Mode follower orders are still working or held, and followers need position changes. RESET is refused while they exist "
                     + "(it would market-sync positions underneath them).\n\nWait for them to finish, or turn copying off and cancel them.");
                return false;
            }

            List<LeftoverOrder> unmanaged = ReadLeftoverTaggedOrders();
            // Followers RESET is about to flatten or reverse: their working exit-side orders (ATM stops/targets etc.) would reverse them
            foreach (SyncItem item in plan)
            {
                if (!EndsPosition(item.Current, item.Target)) continue;
                List<LeftoverOrder> exits = ReadClosingSideOrders(item.Follower, item.Instrument, item.Current);
                if (IsBlocked(item))
                {
                    RemoveOrders(unmanaged, exits);     // the position stays, so its stops must stay too
                    continue;
                }
                foreach (LeftoverOrder lo in exits)
                {
                    if (!unmanaged.Any(x => x.Order == lo.Order))
                        unmanaged.Add(lo);
                }
            }
            List<LeftoverOrder> cancelFirst = null;
            if (unmanaged.Count > 0)
            {
                List<string> unmanagedLines = new List<string>();
                foreach (LeftoverOrder lo in unmanaged)
                    unmanagedLines.Add("  " + lo.Account.Name + ": " + DescribeOrder(lo.Order));

                PromptAnswer choice = prompts.AskYesNoCancel(
                    unmanaged.Count + " follower order(s) are still working that RESET would leave behind (Trade Copier orders, and exit-side orders such as ATM stops/targets on positions being flattened or reversed):\n\n"
                    + FormatLines(unmanagedLines)
                    + "\nRESET uses market orders, so these could fill afterwards and open or add to a position.\n\n"
                    + "YES = cancel them, then sync\nNO = sync without cancelling them\nCANCEL = abort RESET",
                    "Trade Copier - Unmanaged Follower Orders");

                if (choice == PromptAnswer.Yes)
                {
                    cancelFirst = unmanaged;
                }
                else if (choice == PromptAnswer.No)
                {
                    Log("RESET: " + unmanaged.Count + " unmanaged follower order(s) left working (you chose not to cancel them)");
                }
                else
                {
                    Log("RESET aborted at the unmanaged-orders prompt");
                    return false;
                }
            }

            if (plan.Count == 0)
            {
                Log("RESET: all followers already match master - refreshing copier state");
                queued = true;
                EnqueueReset(plan, unmanaged, cancelFirst);
                prompts.Inform("All followers already match the master.");
                return false;
            }

            string msg = "RESET will send market orders to bring followers in line with the master:\n\n"
                         + FormatPlan(plan) + "\nProceed?";
            if (!prompts.Confirm(msg, "Trade Copier - Confirm Position Sync"))
            {
                Log("RESET cancelled at the position-sync prompt");
                return false;
            }

            Interlocked.Exchange(ref ordersSent, 0);
            Interlocked.Exchange(ref ordersFilled, 0);
            Interlocked.Exchange(ref ordersFailed, 0);

            Log("=== RESET: syncing positions ===");
            queued = true;
            EnqueueReset(plan, unmanaged, cancelFirst);

            UpdateStatusAsync();
            return true;
        }

        // True if every move was in the preview the user confirmed. A confirmed move that is no longer needed is fine.
        private static bool AllConfirmed(List<SyncItem> needed, List<SyncItem> confirmed)
        {
            return needed.All(n => confirmed.Any(c => c.Follower == n.Follower && c.Instrument.FullName == n.Instrument.FullName
                                                      && c.Current == n.Current && c.Target == n.Target));
        }

        // No locks held. True if RESET could not send this move now
        private bool IsBlocked(SyncItem item)
        {
            return WhyBlocked(item.Follower, item.Instrument, item.Target - item.Current, IsConnected(item.Follower)) != null;
        }

        private static void RemoveOrders(List<LeftoverOrder> from, List<LeftoverOrder> orders)
        {
            from.RemoveAll(x => orders.Any(o => o.Order == x.Order));
        }

        // Worker thread. Why RESET must stop if a position it is about to end has an exit order the user was not shown, else
        // null. Exit orders of a position that cannot be moved are taken off both lists, so they are left working.
        private string FindNewExitOrder(List<SyncItem> confirmed, List<LeftoverOrder> shown, List<LeftoverOrder> cancelFirst)
        {
            foreach (SyncItem item in confirmed)
            {
                if (!EndsPosition(item.Current, item.Target)) continue;
                List<LeftoverOrder> exits = ReadClosingSideOrders(item.Follower, item.Instrument, item.Current);
                if (IsBlocked(item))
                {
                    RemoveOrders(shown, exits);
                    if (cancelFirst != null) RemoveOrders(cancelFirst, exits);
                }
                else if (exits.Any(lo => !shown.Any(x => x.Order == lo.Order)))
                {
                    return "a new exit order appeared on " + item.Follower.Name + " after the preview";
                }
            }
            return null;
        }

        // Worker thread
        private void AbortReset(string why)
        {
            outOfSync = true;
            Log("RESET aborted: " + why + " - no position orders sent. Check the accounts, then RESET again");
            UpdateStatusAsync();
        }

        // Worker thread. Serialized with fill processing, so live copying (if on) resumes
        // cleanly from the new snapshot. Copy on/off state is left as it was.
        private void RunReset(List<SyncItem> confirmed, List<LeftoverOrder> shown, List<LeftoverOrder> cancelFirst)
        {
            if (HasWorkingCopierOrders())
            {
                outOfSync = true;
                Log("RESET aborted: copier orders still working");
                UpdateStatusAsync();
                return;
            }

            if (!IsConnected(masterAccount))
            {
                AbortReset("the Master is not connected");
                return;
            }

            // Checked before anything is cancelled, so an aborted RESET leaves the Followers' stops alone
            if (!AllConfirmed(BuildSyncPlan(), confirmed))
            {
                AbortReset("positions changed after the preview");
                return;
            }
            string newExit = FindNewExitOrder(confirmed, shown, cancelFirst);
            if (newExit != null)
            {
                AbortReset(newExit);
                return;
            }

            Interlocked.Exchange(ref autoReset, 1);     // RESET starts auto-correct's episode history over

            // Cancel unmanaged tagged follower orders first (chosen in the RESET prompt). Never flatten
            // underneath orders that could not be cancelled.
            if (cancelFirst != null && cancelFirst.Count > 0)
            {
                int filledBefore = TotalFilled(cancelFirst);
                bool cancelled = CancelOrphans(cancelFirst, "RESET: unmanaged order");
                if (TotalFilled(cancelFirst) != filledBefore)
                {
                    AbortReset("an order filled while it was being cancelled");
                    return;
                }
                if (!cancelled)
                {
                    outOfSync = true;
                    Log("RESET aborted: tagged follower orders could not be cancelled");
                    UpdateStatusAsync();
                    return;
                }
            }

            // Cancelling can take seconds: a new stop may have appeared, or a blocked follower may have become free to move
            string cancelledNote = cancelFirst != null && cancelFirst.Count > 0 ? " and exit orders were already CANCELLED" : string.Empty;
            newExit = FindNewExitOrder(confirmed, shown, cancelFirst);
            if (newExit != null)
            {
                AbortReset(newExit + cancelledNote);
                return;
            }

            // All NinjaTrader reads first, outside syncLock
            MasterSnapshot snap = ReadMasterSnapshot();
            if (!IsConnected(masterAccount))
            {
                AbortReset("the Master disconnected");
                return;
            }

            Dictionary<string, Instrument> insts = GetInstrumentsToCheck();
            foreach (KeyValuePair<string, Instrument> kv in snap.Instruments)
                insts[kv.Key] = kv.Value;

            Dictionary<string, Dictionary<Account, FollowerState>> states = new Dictionary<string, Dictionary<Account, FollowerState>>();
            foreach (KeyValuePair<string, Instrument> kv in insts)
                states[kv.Key] = ReadFollowerStates(kv.Value);

            List<SyncItem> needed = new List<SyncItem>();
            foreach (KeyValuePair<string, Instrument> kv in insts)
            {
                int net;
                snap.Net.TryGetValue(kv.Key, out net);
                foreach (KeyValuePair<Account, FollowerState> fst in states[kv.Key])
                {
                    if (fst.Value.Position != ScaleTarget(net))
                        needed.Add(new SyncItem { Follower = fst.Key, Instrument = kv.Value, Current = fst.Value.Position, Target = ScaleTarget(net) });
                }
            }
            if (!AllConfirmed(needed, confirmed))
            {
                AbortReset("positions changed after the preview" + cancelledNote);
                return;
            }

            // Live or held Order Mode orders: only proceed when no position needs to change
            if (HasActiveTwins())
            {
                if (needed.Count > 0)
                {
                    outOfSync = true;
                    Log("RESET aborted: follower orders still working or held and followers need position changes");
                    UpdateStatusAsync();
                    return;
                }
            }

            List<PendingMove> moves = new List<PendingMove>();
            int revived = 0;
            int notRebuilt = 0;
            lock (syncLock)
            {
                ApplyMasterSnapshot(snap);
                commanded.Clear();

                // Order Mode: rebuild follower exits that were lost (cancelled or rejected) while the master order is still working.
                // A failed exit twin goes back to HELD; ReconcileAll re-creates it once the follower holds a position.
                // Failed ENTRY twins are not rebuilt (an entry may no longer be wanted) - they keep the flag set.
                if (isCopyEnabled && CopyMode == ModeOrder)
                {
                    foreach (MirrorGroup rg in groups.Values)
                    {
                        if (rg.MasterTerminal) continue;
                        foreach (MirrorTwin rt in rg.Twins.Values)
                        {
                            if (!rt.Failed || rt.Done || rt.Order != null) continue;
                            if (rg.IsExit)
                            {
                                rt.Failed = false;
                                rt.CancelRequested = false;
                                rt.ReHold = false;
                                revived++;
                            }
                            else
                            {
                                notRebuilt++;
                            }
                        }
                    }
                }

                outOfSync = !snap.Stable || notRebuilt > 0;
                outOfSyncPos = false;

                foreach (KeyValuePair<string, Instrument> kv in insts)
                {
                    int target = ScaleTarget(GetMasterNet(kv.Key));
                    moves.AddRange(PlanMoves(kv.Value, target, states[kv.Key], "SYNC", 0, false));
                }
            }

            if (moves.Count > 0)
            {
                lock (syncLock) { ClearLateExitsLocked(); }     // these moves already bring every follower into line
            }
            SubmitMoves(moves);
            Log("=== RESET: " + moves.Count + " order(s) submitted ===");

            if (revived > 0)
            {
                Log("RESET: rebuilding " + revived + " lost follower exit order(s)");
                ReconcileAll();
            }
            if (notRebuilt > 0)
                Log("RESET: " + notRebuilt + " failed follower entry order(s) NOT rebuilt - position OUT OF SYNC stays until the master order is gone or copying is re-enabled");
            RecheckMasterConnection();
            UpdateStatusAsync();
        }

        // No locks held
        private List<SyncItem> BuildSyncPlan()
        {
            List<SyncItem> plan = new List<SyncItem>();
            foreach (Instrument inst in GetInstrumentsToCheck().Values)
            {
                int target = ScaleTarget(GetSignedPosition(masterAccount, inst));
                foreach (Account f in followerAccounts)
                {
                    int cur = GetSignedPosition(f, inst);
                    if (cur != target)
                    {
                        SyncItem item = new SyncItem();
                        item.Follower = f;
                        item.Instrument = inst;
                        item.Current = cur;
                        item.Target = target;
                        plan.Add(item);
                    }
                }
            }
            return plan;
        }

        // No locks held (reads NinjaTrader positions)
        private Dictionary<string, Instrument> GetInstrumentsToCheck()
        {
            Dictionary<string, Instrument> map = new Dictionary<string, Instrument>();

            AddOpenInstruments(masterAccount, map);
            foreach (Account f in followerAccounts)
                AddOpenInstruments(f, map);

            return map;
        }

        private static void AddOpenInstruments(Account acc, Dictionary<string, Instrument> map)
        {
            lock (acc.Positions)
            {
                foreach (Position p in acc.Positions)
                {
                    if (p.MarketPosition != MarketPosition.Flat && !map.ContainsKey(p.Instrument.FullName))
                        map[p.Instrument.FullName] = p.Instrument;
                }
            }
        }

        private string FormatPlan(List<SyncItem> plan)
        {
            StringBuilder sb = new StringBuilder();
            int shown = 0;
            foreach (SyncItem i in plan)
            {
                if (shown++ >= MaxPlanLinesShown)
                {
                    sb.AppendLine("  ...and " + (plan.Count - MaxPlanLinesShown) + " more");
                    break;
                }
                sb.AppendLine("  " + i.Follower.Name + "  " + i.Instrument.FullName + ":  "
                              + FormatPos(i.Current) + "  ->  " + FormatPos(i.Target));
            }
            return sb.ToString();
        }
    }
}
