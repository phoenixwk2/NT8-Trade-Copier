using System;
using System.Collections.Generic;
using System.Linq;
using NinjaTrader.Cbi;

namespace NinjaTrader.NinjaScript.AddOns.TradeCopier
{
    // Order Mode: a Master exit that fills before a follower's entry does. The follower had nothing to close then, so it is
    // closed at market once its late entry fills. V5 dropped the exit and left the follower in the position.
    public sealed partial class CopyEngine
    {
        // What one follower still has to close on one side of one instrument
        private class LateExit
        {
            public Account Account;
            public Instrument Instrument;
            public int Dir;                                         // of the exit: -1 closes a long
            public int Owed;
            public int Closed;                                      // sent, whatever became of it: never repeated
            public int Filled;                                      // of the entries, as last seen
            public HashSet<Order> Entries = new HashSet<Order>();   // the follower entries that were behind the master
            public DateTime ActiveAt = DateTime.UtcNow;             // last time more fills could still be on their way
        }

        private class FilledEntry
        {
            public MirrorTwin Twin;
            public Order Order;
            public DateTime At;
        }

        // Guarded by syncLock
        private readonly List<LateExit> lateExits = new List<LateExit>();
        private readonly List<FilledEntry> filledEntries = new List<FilledEntry>();                         // so recent that the position may not show them
        private readonly Dictionary<string, DateTime> lastClose = new Dictionary<string, DateTime>();       // follower|instrument -> when an order of ours last filled

        private static bool IsRecent(DateTime utc)
        {
            return (DateTime.UtcNow - utc).TotalMilliseconds < PartFillSettleMs;
        }

        // Inside syncLock
        private void ClearLateExitsLocked()
        {
            lateExits.Clear();
            filledEntries.Clear();
            lastClose.Clear();
        }

        // Inside syncLock. The master closed more than this exit twin did (sent = what the twin closed, 0 if it was held).
        // Matters only if an entry of this follower is behind the master; otherwise it has nothing more to close.
        private void OweExitLocked(MirrorTwin exit, int sent)
        {
            MirrorGroup g = exit.Group;
            int owed = g.MasterFilled > 0 ? ScaleOrderQty(g.MasterFilled) - sent : 0;
            if (owed <= 0) return;

            filledEntries.RemoveAll(x => !IsRecent(x.At));
            List<Order> behind = filledEntries.Where(x => IsEntryAgainst(x.Twin, exit.Account, g.Instrument, g.Dir)).Select(x => x.Order).ToList();
            behind.AddRange(LiveEntriesLocked(exit.Account, g.Instrument, g.Dir).Where(tw => tw.Group.HasMasterFill).Select(tw => tw.Order));
            if (behind.Count == 0) return;

            LateExit le = lateExits.FirstOrDefault(x => x.Account == exit.Account && x.Dir == g.Dir && x.Instrument.FullName == g.Instrument.FullName);
            if (le == null)
            {
                le = new LateExit { Account = exit.Account, Instrument = g.Instrument, Dir = g.Dir };
                lateExits.Add(le);
            }
            le.Owed += owed;
            le.Entries.UnionWith(behind);
            le.ActiveAt = DateTime.UtcNow;
            Log("  " + exit.Account.Name + ": the master closed " + owed + " before this follower's entry filled - closing it at market when it fills");
            RequestReconcile();
        }

        private static bool IsEntryAgainst(MirrorTwin tw, Account f, Instrument inst, int exitDir)
        {
            return !tw.Group.IsExit && tw.Account == f && tw.Group.Dir == -exitDir && tw.Group.Instrument.FullName == inst.FullName;
        }

        // Inside syncLock
        private IEnumerable<MirrorTwin> LiveEntriesLocked(Account f, Instrument inst, int exitDir)
        {
            return twinByOrder.Values.Where(tw => tw.Order != null && IsEntryAgainst(tw, f, inst, exitDir));
        }

        // Worker thread, no locks held. Closes late entries that have filled: never more than those entries filled, than the
        // master closed, or than the follower holds beyond the master's position.
        private void CloseLateEntries()
        {
            List<LateExit> open;
            Dictionary<LateExit, Order[]> entries = new Dictionary<LateExit, Order[]>();
            lock (syncLock)
            {
                if (!isCopyEnabled || lateExits.Count == 0) return;
                open = lateExits.ToList();
                foreach (LateExit le in open)
                    entries[le] = le.Entries.ToArray();
            }

            Dictionary<LateExit, int> filled = new Dictionary<LateExit, int>();
            Dictionary<LateExit, int> held = new Dictionary<LateExit, int>();
            HashSet<LateExit> working = new HashSet<LateExit>();
            foreach (LateExit le in open)
            {
                if (entries[le].Any(o => !IsTerminal(o.OrderState))) working.Add(le);
                filled[le] = entries[le].Sum(o => o.Filled);
                held[le] = Math.Max(0, -le.Dir * GetSignedPosition(le.Account, le.Instrument));
            }

            List<PendingMove> moves = new List<PendingMove>();
            int again = 0;
            lock (syncLock)
            {
                if (!isCopyEnabled) return;
                foreach (LateExit le in open)
                {
                    // A new fill may not be in the position yet, however long the entry had been waiting
                    if (filled[le] > le.Filled)
                    {
                        le.Filled = filled[le];
                        le.ActiveAt = DateTime.UtcNow;
                    }

                    string key = FollowerKey(le.Account, le.Instrument);
                    DateTime closedAt;
                    bool closing = HasTrackedOrderLocked(key) || (lastClose.TryGetValue(key, out closedAt) && IsRecent(closedAt));
                    bool exitWorking = twinByOrder.Values.Any(tw => tw.Group.IsExit && FollowerKey(tw.Account, tw.Group.Instrument) == key);
                    int masterHolds = Math.Max(0, -le.Dir * ScaleTarget(GetMasterNet(le.Instrument.FullName)));

                    int due = Math.Min(Math.Min(le.Owed, filled[le]) - le.Closed, held[le] - masterHolds);
                    if (due > 0 && !closing && !exitWorking)
                    {
                        le.Closed += due;
                        PendingMove m = new PendingMove();
                        m.Account = le.Account;
                        m.Instrument = le.Instrument;
                        m.Quantity = due;
                        m.Direction = le.Dir;
                        m.Key = key;
                        m.Reason = "LATE";
                        m.FromPos = -le.Dir * held[le];
                        m.ToPos = -le.Dir * (held[le] - due);
                        m.Action = le.Dir > 0 ? OrderAction.BuyToCover : OrderAction.Sell;
                        moves.Add(m);
                    }

                    bool entryLeft = working.Contains(le) || LiveEntriesLocked(le.Account, le.Instrument, le.Dir).Any();
                    if (entryLeft || closing)
                        le.ActiveAt = DateTime.UtcNow;

                    // Done, or nothing came of it: the entry was cancelled, or the position was closed by other means
                    if (le.Closed >= le.Owed || !IsRecent(le.ActiveAt))
                        lateExits.Remove(le);
                    else if (closing || !entryLeft)
                        again = AfterMarketOrderMs;
                    else if (filled[le] > le.Closed && again == 0)
                        again = PartFillSettleMs;       // filled, but not beyond the master's position yet
                }
            }

            if (again > 0) ScheduleReconcile(again);
            SubmitMoves(moves);
        }
    }
}
