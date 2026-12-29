using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using NinjaTrader.Cbi;

namespace NinjaTrader.NinjaScript.AddOns.TradeCopier
{
    // Auto-Correct: the periodic check of Followers against their Follower Target.
    public sealed partial class CopyEngine
    {
        // Safe from any thread. (Re)starts the periodic drift check once copying is ON, if Auto-Correct is enabled.
        private void StartAutoCorrect()
        {
            System.Threading.Timer t = autoTimer;
            if (t == null || terminated || !AutoCorrect) return;

            Interlocked.Exchange(ref autoReset, 1);
            Interlocked.Exchange(ref lastMasterFillTicks, DateTime.UtcNow.Ticks);

            int ms = Math.Max(3, AutoCorrectIntervalSec) * 1000;
            try { t.Change(ms, ms); }
            catch (ObjectDisposedException) { return; }

            Log("Auto-correct ON: check every " + (ms / 1000) + " s, settle " + AutoCorrectSettleSec + " s, max "
                + AutoCorrectMaxAttempts + " attempt(s) / " + AutoCorrectCooldownSec + " s apart, missed entries: "
                + (AutoCorrectMissedEntries ? "market-correct" : "alert only"));
        }

        private void StopAutoCorrect()
        {
            System.Threading.Timer t = autoTimer;
            if (t == null) return;
            try { t.Change(Timeout.Infinite, Timeout.Infinite); }
            catch (ObjectDisposedException) { }
        }

        private void OnAutoCorrectTimer(object state)
        {
            if (terminated || !isCopyEnabled || !AutoCorrect) return;
            if (Interlocked.Exchange(ref autoCheckQueued, 1) == 0)
                Enqueue("Auto-Correct check", RunAutoCorrect);
        }

        // No locks held on entry. Working orders on follower f / instrument inst that would REVERSE a position of the
        // given sign once it is flat: sells for a long, buy-to-covers for a short, any name (ATM stops/targets included).
        // Excludes orders the copier is managing or has in flight, market orders, and orders already being cancelled.
        private List<LeftoverOrder> ReadClosingSideOrders(Account f, Instrument inst, int position)
        {
            List<LeftoverOrder> list = new List<LeftoverOrder>();
            if (position == 0) return list;

            OrderAction closing = position > 0 ? OrderAction.Sell : OrderAction.BuyToCover;
            List<Order> found = new List<Order>();
            lock (f.Orders)
            {
                foreach (Order o in f.Orders)
                {
                    if (o.Instrument == null || o.Instrument.FullName != inst.FullName) continue;
                    if (o.OrderAction != closing) continue;
                    if (o.OrderType == OrderType.Market) continue;
                    OrderState os = o.OrderState;
                    if (IsTerminal(os) || os == OrderState.Initialized
                        || os == OrderState.CancelPending || os == OrderState.CancelSubmitted) continue;
                    found.Add(o);
                }
            }

            foreach (Order o in found)
            {
                bool managed;
                lock (syncLock)
                {
                    managed = twinByOrder.ContainsKey(o) || trackedOrders.ContainsKey(o);
                }
                if (managed) continue;

                LeftoverOrder lo = new LeftoverOrder();
                lo.Account = f;
                lo.Order = o;
                list.Add(lo);
            }
            return list;
        }

        // Worker thread. The copier's own live exits on this follower and instrument, marked as being cancelled by us.
        private List<LeftoverOrder> TakeManagedExits(Account f, Instrument inst)
        {
            List<LeftoverOrder> list = new List<LeftoverOrder>();
            lock (syncLock)
            {
                foreach (KeyValuePair<Order, MirrorTwin> kv in twinByOrder)
                {
                    MirrorTwin tw = kv.Value;
                    if (tw.Account != f || !tw.Group.IsExit || tw.Group.Instrument.FullName != inst.FullName) continue;
                    tw.CancelRequested = true;
                    tw.ReHold = !tw.Group.MasterTerminal;
                    list.Add(new LeftoverOrder { Account = f, Order = kv.Key });
                }
            }
            return list;
        }

        // Mismatches are counted from the start again next time
        private void SkipAutoCorrect(string why)
        {
            if (log.DebugOn) LogDebug("Auto-Correct check skipped: " + why);
            foreach (AutoState a in autoStates.Values)
                a.Seen = 0;
        }

        // Worker thread. One drift check. NinjaTrader reads happen outside syncLock; planning inside it is pure bookkeeping.
        private void RunAutoCorrect()
        {
            Interlocked.Exchange(ref autoCheckQueued, 0);

            if (terminated || !isCopyEnabled || enablePending || !AutoCorrect) return;

            if (Interlocked.Exchange(ref autoReset, 0) == 1)
                autoStates.Clear();

            // Anything that makes a comparison unreliable: skip, and start counting mismatches again next time
            if (masterAccount == null || masterAccount.Connection == null
                || masterAccount.Connection.Status != ConnectionStatus.Connected)
            {
                SkipAutoCorrect("the Master is not connected");
                return;
            }

            double sinceFill = (DateTime.UtcNow - new DateTime(Interlocked.Read(ref lastMasterFillTicks), DateTimeKind.Utc)).TotalSeconds;
            if (sinceFill < AutoCorrectSettleSec)
            {
                SkipAutoCorrect("the Master filled less than the settle time ago");
                return;
            }

            if (HasWorkingCopierOrders())
            {
                SkipAutoCorrect("copier orders are still working");
                return;
            }

            MasterSnapshot snap = ReadMasterSnapshot();
            if (!snap.Stable)
            {
                SkipAutoCorrect("the Master kept filling");
                return;
            }

            Dictionary<string, Instrument> insts = GetInstrumentsToCheck();
            foreach (KeyValuePair<string, Instrument> kv in snap.Instruments)
                insts[kv.Key] = kv.Value;

            // Keep checking any key with an open episode, so it can be seen matching again even when both sides are flat
            foreach (AutoState keep in autoStates.Values)
            {
                if (keep.Instrument != null && (keep.Attempts > 0 || keep.GaveUp || keep.Alerted || keep.Seen > 0))
                    insts[keep.Instrument.FullName] = keep.Instrument;
            }

            // Order Mode: while a follower entry order is working the position is EXPECTED to lag the master, and once
            // it has filled ahead of the master's own order the position is EXPECTED to lead it
            HashSet<string> entryBusy = new HashSet<string>();
            HashSet<string> exitedFirst = new HashSet<string>();
            if (CopyMode == ModeOrder)
            {
                lock (syncLock)
                {
                    foreach (LateExit le in lateExits)
                        entryBusy.Add(FollowerKey(le.Account, le.Instrument));      // about to be closed, or given up within a second
                    foreach (MirrorGroup g in groups.Values)
                    {
                        foreach (MirrorTwin tw in g.Twins.Values)
                        {
                            bool ahead = tw.Filled && !g.MasterTerminal;
                            if (g.IsExit)
                            {
                                if (ahead) exitedFirst.Add(FollowerKey(tw.Account, g.Instrument));
                            }
                            else if (ahead || (!tw.Done && !tw.Failed && tw.Order != null))
                            {
                                entryBusy.Add(FollowerKey(tw.Account, g.Instrument));
                            }
                        }
                    }
                }
            }

            List<AutoItem> acts = new List<AutoItem>();
            bool allMatch = true;       // every follower / instrument checked this pass equals its target
            foreach (KeyValuePair<string, Instrument> kv in insts)
            {
                int masterSigned;
                snap.Net.TryGetValue(kv.Key, out masterSigned);
                int target = ScaleTarget(masterSigned);

                foreach (Account f in followerAccounts)
                {
                    string key = FollowerKey(f, kv.Value);
                    AutoState st;
                    if (!autoStates.TryGetValue(key, out st))
                    {
                        st = new AutoState();
                        autoStates[key] = st;
                    }
                    st.Instrument = kv.Value;

                    if (f.Connection == null || f.Connection.Status != ConnectionStatus.Connected)
                    {
                        st.Seen = 0;
                        allMatch = false;
                        continue;
                    }

                    int cur = GetSignedPosition(f, kv.Value);
                    if (cur == target)
                    {
                        if (st.GaveUp || st.Alerted || st.Attempts > 0)
                            Log("AUTO-CORRECT: " + f.Name + " " + kv.Key + " back in sync (" + FormatPos(cur) + ")");
                        st.Seen = 0;
                        st.Attempts = 0;
                        st.GaveUp = false;
                        st.Alerted = false;
                        continue;
                    }

                    allMatch = false;

                    if (entryBusy.Contains(key))
                    {
                        if (log.DebugOn)
                            LogDebug("Auto-Correct: " + f.Name + " " + kv.Key + " is " + FormatPos(cur) + ", target " + FormatPos(target)
                                + " - an entry is still on its way");
                        st.Seen = 0;
                        continue;
                    }

                    // Same mismatch on consecutive checks
                    if (st.Seen > 0 && st.Cur == cur && st.Target == target)
                    {
                        st.Seen++;
                    }
                    else
                    {
                        st.Seen = 1;
                        st.Cur = cur;
                        st.Target = target;
                    }
                    if (log.DebugOn)
                        LogDebug("Auto-Correct: " + f.Name + " " + kv.Key + " is " + FormatPos(cur) + ", target " + FormatPos(target)
                            + ", seen " + st.Seen + " time(s), attempts " + st.Attempts + (st.GaveUp ? ", gave up" : string.Empty));
                    if (st.Seen < 2) continue;

                    string kind;
                    bool correct;
                    if (target == 0)
                    {
                        kind = "stray position, master flat";
                        correct = true;
                    }
                    else if (EndsPosition(cur, target))
                    {
                        kind = "wrong side";
                        correct = true;
                    }
                    else if (Math.Abs(cur) > Math.Abs(target))
                    {
                        kind = "oversized";
                        correct = true;
                    }
                    else
                    {
                        kind = cur == 0 ? "missed entry" : "undersized";
                        correct = AutoCorrectMissedEntries;
                        if (exitedFirst.Contains(key))
                        {
                            kind = "exited before the master";     // never buy back in
                            correct = false;
                        }
                    }

                    if (!correct)
                    {
                        if (!st.Alerted)
                        {
                            st.Alerted = true;
                            outOfSyncPos = true;
                            LogWarning("AUTO-CORRECT: " + f.Name + " " + kv.Key + " is " + FormatPos(cur) + ", master target "
                                + FormatPos(target) + " - " + kind + " NOT corrected (alert only)");
                            UpdateStatusAsync();
                        }
                        continue;
                    }

                    if (st.GaveUp) continue;

                    if (st.Attempts >= AutoCorrectMaxAttempts)
                    {
                        st.GaveUp = true;
                        outOfSyncPos = true;
                        LogWarning("WARNING: AUTO-CORRECT gave up on " + f.Name + " " + kv.Key + " after " + st.Attempts
                            + " attempt(s): " + FormatPos(cur) + " vs target " + FormatPos(target) + ". Fix it manually or RESET.");
                        UpdateStatusAsync();
                        continue;
                    }

                    if (st.Attempts > 0 && (DateTime.UtcNow - st.LastAttempt).TotalSeconds < AutoCorrectCooldownSec)
                        continue;

                    AutoItem item = new AutoItem();
                    item.Follower = f;
                    item.Instrument = kv.Value;
                    item.Cur = cur;
                    item.Target = target;
                    item.Kind = kind;
                    item.State = st;
                    acts.Add(item);
                }
            }

            foreach (AutoItem a in acts)
            {
                if (terminated || !isCopyEnabled) return;

                a.State.Attempts++;
                a.State.LastAttempt = DateTime.UtcNow;

                // Position being flattened or reversed: cancel that follower's working exit-side orders on the instrument
                // (ATM stops/targets and any other name) and, in Order Mode, its leftover tagged orders - never correct
                // underneath orders that could not be cancelled
                if (EndsPosition(a.Cur, a.Target))
                {
                    // A position that cannot be corrected stays, so its stops must stay too
                    string blocked = WhyBlocked(a.Follower, a.Instrument, a.Target - a.Cur, IsConnected(a.Follower));
                    if (blocked != null)
                    {
                        Interlocked.Increment(ref ordersFailed);
                        outOfSync = true;
                        LogWarning("AUTO-CORRECT: " + blocked + " Its exit orders are left working.");
                        UpdateStatusAsync();
                        continue;
                    }

                    List<LeftoverOrder> stale = ReadClosingSideOrders(a.Follower, a.Instrument, a.Cur);
                    stale.AddRange(TakeManagedExits(a.Follower, a.Instrument));
                    if (CopyMode == ModeOrder)
                    {
                        foreach (LeftoverOrder lo in ReadLeftoverTaggedOrders())
                        {
                            if (lo.Account == a.Follower && lo.Order.Instrument != null
                                && lo.Order.Instrument.FullName == a.Instrument.FullName
                                && !stale.Any(x => x.Order == lo.Order))
                                stale.Add(lo);
                        }
                    }
                    int filledBefore = TotalFilled(stale);
                    bool cancelled = stale.Count == 0 || CancelOrphans(stale, "AUTO-CORRECT: exit order");
                    if (TotalFilled(stale) != filledBefore)
                    {
                        // The position may not show that fill yet: selling now could reverse it
                        a.State.Seen = 0;
                        a.State.Attempts--;     // nothing was sent
                        Log("AUTO-CORRECT: an exit order on " + a.Follower.Name + " filled while it was being cancelled - checking again before correcting");
                        continue;
                    }
                    if (!cancelled)
                    {
                        outOfSync = true;
                        LogWarning("AUTO-CORRECT: leftover orders on " + a.Follower.Name + " could not be cancelled - NOT correcting");
                        UpdateStatusAsync();
                        continue;
                    }
                }

                // The cancel above can take a moment: use the position as it is NOW
                int nowPos = GetSignedPosition(a.Follower, a.Instrument);
                if (nowPos == a.Target) continue;

                Log("AUTO-CORRECT: " + a.Follower.Name + " " + a.Instrument.FullName + " is " + FormatPos(nowPos)
                    + ", master target " + FormatPos(a.Target) + " (" + a.Kind + ") - correcting (attempt "
                    + a.State.Attempts + "/" + AutoCorrectMaxAttempts + ")");

                FollowerState fs = new FollowerState();
                fs.Position = nowPos;
                fs.Connected = IsConnected(a.Follower);
                Dictionary<Account, FollowerState> one = new Dictionary<Account, FollowerState>();
                one[a.Follower] = fs;

                List<PendingMove> moves;
                lock (syncLock)
                {
                    if (!isCopyEnabled || terminated) return;
                    commanded.Remove(FollowerKey(a.Follower, a.Instrument));     // plan from the REAL position
                    moves = PlanMoves(a.Instrument, a.Target, one, "AUTO", 0, false);
                }

                SubmitMoves(moves);
            }

            // Everything matches: the position-type OUT OF SYNC causes are resolved (failure causes stay)
            if (allMatch && acts.Count == 0 && outOfSyncPos)
            {
                outOfSyncPos = false;
                Log("AUTO-CORRECT: all followers match the master - position OUT OF SYNC cleared");
                UpdateStatusAsync();
            }

            if (acts.Count > 0)
                UpdateStatusAsync();
        }
    }
}
