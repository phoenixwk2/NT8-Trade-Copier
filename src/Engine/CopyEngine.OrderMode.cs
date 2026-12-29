using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using NinjaTrader.Cbi;

namespace NinjaTrader.NinjaScript.AddOns.TradeCopier
{
    // Order Mode: one Twin per Follower for each Master order, exit gating and modifies.
    public sealed partial class CopyEngine
    {
        // Whole-number multiplier (Enable refuses anything else in Order Mode). Minimum 1 contract.
        private int ScaleOrderQty(int q)
        {
            int mult = UseQuantityMultiplier
                ? (int)Math.Round(QuantityMultiplier, MidpointRounding.AwayFromZero)
                : 1;
            return Math.Max(1, q * Math.Max(1, mult));
        }

        private static int DirOf(OrderAction a)
        {
            return a == OrderAction.Buy || a == OrderAction.BuyToCover ? 1 : -1;
        }

        private static string ShortId(string id)
        {
            if (string.IsNullOrEmpty(id)) return "?";
            return id.Length > 8 ? id.Substring(id.Length - 8) : id;
        }

        // Follower-side OCO id: same master OCO + same follower = same id, so legs of one bracket stay OCO'd per follower
        private static string BuildTwinOco(string masterOco, Account f, string suffix)
        {
            string tail = masterOco.Length > 20 ? masterOco.Substring(masterOco.Length - 20) : masterOco;
            return OrderNamePrefix + "_C_" + tail + "_" + f.Name + (suffix ?? string.Empty);
        }

        // Unique in time (milliseconds, in hex to keep the id short)
        private static string NewOcoSuffix()
        {
            return "_" + (DateTime.UtcNow.Ticks / TimeSpan.TicksPerMillisecond).ToString("x");
        }

        private void OnReconcileTimer(object state)
        {
            if (!terminated)
                RequestReconcile();
        }

        // Safe from any thread: run another reconcile pass after a throttled modify becomes due
        private void ScheduleReconcile(int delayMs)
        {
            System.Threading.Timer t = reconcileTimer;
            if (t == null || terminated) return;
            try { t.Change(delayMs, Timeout.Infinite); }
            catch (ObjectDisposedException) { }
        }

        private static string BuildOrderName(MirrorGroup g)
        {
            return BuildOrderNameFromId(g.MasterId);
        }

        private static string BuildOrderNameFromId(string masterId)
        {
            string head = OrderNamePrefix + TwinNameTag;
            string id = masterId ?? string.Empty;
            int room = OrderNameMaxLength - head.Length;
            if (room < 1) room = 1;
            if (id.Length > room) id = id.Substring(id.Length - room);
            return head + id;
        }

        private static bool PriceDiff(double a, double b)
        {
            return Math.Abs(a - b) > 1e-9;
        }

        private static string Px(double v)
        {
            return v.ToString("0.#####", System.Globalization.CultureInfo.InvariantCulture);
        }

        private static string TypeLabel(OrderType t)
        {
            if (t == OrderType.Market) return "MKT";
            if (t == OrderType.Limit) return "LMT";
            if (t == OrderType.StopMarket) return "STP";
            if (t == OrderType.StopLimit) return "STPLMT";
            return t.ToString();
        }

        private static string PriceLabel(OrderType t, double limit, double stop)
        {
            if (t == OrderType.Market) return string.Empty;
            if (t == OrderType.Limit) return " @ " + Px(limit);
            if (t == OrderType.StopMarket) return " @ " + Px(stop);
            if (t == OrderType.StopLimit) return " stop " + Px(stop) + " limit " + Px(limit);
            return " @ " + Px(stop) + "/" + Px(limit);
        }

        // Runs on NinjaTrader's thread: capture the order's values and hand off. No locks, no NinjaTrader calls
        // beyond reading properties of the order itself.
        private void OnMasterOrderUpdate(object sender, OrderEventArgs e)
        {
            if (CopyMode != ModeOrder) return;
            if (!isCopyEnabled && !enablePending) return;

            Order o = e.Order;
            if (o == null || masterAccount == null) return;

            Instrument inst = o.Instrument;
            if (inst == null) return;

            string nm = o.Name;
            if (nm != null && nm.StartsWith(OrderNamePrefix, StringComparison.Ordinal)) return;   // never mirror our own

            MasterOrderEvent ev = new MasterOrderEvent();
            ev.Order = o;
            ev.State = e.OrderState;
            ev.Instrument = inst;
            ev.Action = o.OrderAction;
            ev.Type = o.OrderType;
            ev.Tif = o.TimeInForce;
            ev.Quantity = o.Quantity;
            ev.Filled = o.Filled;
            ev.LimitPrice = o.LimitPrice;
            ev.StopPrice = o.StopPrice;
            ev.AvgFill = e.AverageFillPrice;
            ev.Oco = o.Oco;
            ev.OrderId = o.OrderId;

            if (StartsCopying(ev.State))
                queuedOrders[o] = true;
            Enqueue("Master order event", () => ProcessMasterOrderEvent(ev));
        }

        // States in which a master order not seen before is copied
        private static bool StartsCopying(OrderState s)
        {
            return s == OrderState.Submitted || s == OrderState.Accepted || s == OrderState.Working || s == OrderState.TriggerPending;
        }

        // Worker thread
        private void ProcessMasterOrderEvent(MasterOrderEvent ev)
        {
            bool unused;
            queuedOrders.TryRemove(ev.Order, out unused);

            if (log.DebugOn)
                LogDebug("Master order " + ShortId(ev.OrderId) + " " + ev.State + ": " + ev.Action + " " + ev.Quantity + " " + ev.Instrument.FullName
                    + " " + TypeLabel(ev.Type) + PriceLabel(ev.Type, ev.LimitPrice, ev.StopPrice) + ", filled " + ev.Filled
                    + (string.IsNullOrEmpty(ev.Oco) ? string.Empty : ", OCO " + ev.Oco));

            MirrorGroup g = null;
            bool ignored = false;

            lock (syncLock)
            {
                if (!isCopyEnabled) return;

                if (ev.State == OrderState.Filled && !string.IsNullOrEmpty(ev.Oco))
                    masterOcoFills[ev.Oco] = DateTime.Now;

                if (ignoredMasterOrders.Contains(ev.Order))
                {
                    ignored = true;
                    if (IsTerminal(ev.State))
                        ignoredMasterOrders.Remove(ev.Order);
                }
                else
                {
                    groups.TryGetValue(ev.Order, out g);
                }
            }

            if (ignored)
            {
                if (ev.State == OrderState.ChangeSubmitted || IsTerminal(ev.State))
                    Log("Master order " + ShortId(ev.OrderId) + " " + ev.State
                        + " ignored: it was already working when copying was enabled");
                return;
            }

            if (g == null)
            {
                if (StartsCopying(ev.State))
                    CreateGroup(ev, null, false, null);
                return;
            }

            UpdateGroup(g, ev);
            UpdateStatusAsync();
        }

        // Worker thread. First sight of a live master order: classify, create the group, create follower twins.
        // relink: follower name -> existing follower order to attach (Enable); relinkMode: the master order was
        // mirrored before, so followers WITHOUT an existing order get no new entry order (it may have filled meanwhile).
        // shortfall: see PlanShortfalls (Enable).
        private void CreateGroup(MasterOrderEvent ev, Dictionary<string, Order> relink, bool relinkMode, Dictionary<string, int> shortfall)
        {
            int dir = DirOf(ev.Action);
            int scaled = ScaleOrderQty(ev.Quantity);
            int max = MaxQuantityPerAccount;

            // Existing follower orders: read their values outside syncLock
            Dictionary<string, RelinkInfo> links = null;
            if (relink != null && relink.Count > 0)
            {
                links = new Dictionary<string, RelinkInfo>();
                foreach (KeyValuePair<string, Order> kv in relink)
                {
                    Order ro = kv.Value;
                    RelinkInfo ri = new RelinkInfo();
                    ri.Order = ro;
                    ri.Qty = ro.Quantity;
                    ri.Limit = ro.LimitPrice;
                    ri.Stop = ro.StopPrice;
                    ri.Oco = ro.Oco;
                    links[kv.Key] = ri;
                }
            }

            // NinjaTrader reads outside syncLock
            double tick = ev.Instrument.MasterInstrument.TickSize;
            Dictionary<Account, FollowerState> states = ReadFollowerStates(ev.Instrument);

            List<TwinAction> actions = new List<TwinAction>();
            MirrorGroup g = new MirrorGroup();

            lock (syncLock)
            {
                if (!isCopyEnabled) return;
                if (groups.ContainsKey(ev.Order)) return;

                int masterPos = GetMasterNet(ev.Instrument.FullName);
                if (shortfall == null)
                {
                    // Placed while a snapshot was read: judge it by the position before its own fills and those of later orders
                    masterPos -= UncopiedNet(uncopiedFills, ev.Instrument);
                    uncopiedFills.Remove(ev.Order);
                }
                bool isExit = dir * masterPos < 0;

                g.MasterId = ev.OrderId;
                g.Instrument = ev.Instrument;
                g.TickSize = tick;
                g.Dir = dir;
                g.IsExit = isExit;
                g.Type = ev.Type;
                g.Tif = ev.Tif;
                g.MasterOco = ev.Oco ?? string.Empty;
                g.MasterQty = ev.Quantity;
                g.Limit = ev.LimitPrice;
                g.Stop = ev.StopPrice;
                if (ev.Filled > 0 && ev.AvgFill > 0)
                {
                    g.MasterAvgFill = ev.AvgFill;
                    g.HasMasterFill = true;
                }
                groups[ev.Order] = g;

                Log("MASTER ORDER " + ShortId(ev.OrderId) + " " + ev.Action + " " + ev.Quantity + " "
                    + ev.Instrument.FullName + " " + TypeLabel(ev.Type) + PriceLabel(ev.Type, ev.LimitPrice, ev.StopPrice)
                    + " -> " + (isExit ? "EXIT" : "ENTRY") + " (master " + FormatPos(masterPos) + ")"
                    + (relinkMode ? " [re-link]" : (relink != null ? " [adopted]" : string.Empty)));

                if (isExit && ev.Quantity > Math.Abs(masterPos))
                    Log("  NOTE: exit quantity " + ev.Quantity + " exceeds master position " + Math.Abs(masterPos)
                        + " - treated as an exit; followers are capped to their own position");

                if (!string.IsNullOrEmpty(ev.Oco))
                    Log("  NOTE: master order is OCO'd - follower twins get a per-follower OCO id");

                foreach (Account f in followerAccounts)
                {
                    FollowerState st;
                    if (!states.TryGetValue(f, out st)) continue;

                    MirrorTwin tw = new MirrorTwin();
                    tw.Account = f;
                    tw.Group = g;
                    tw.EntryCap = int.MaxValue;
                    g.Twins[f.Name] = tw;

                    // An entry the Master had part-filled: leave out what this Follower already holds of that part
                    if (!isExit && ev.FilledAtSnapshot > 0)
                    {
                        int lacks = 0;
                        if (shortfall != null) shortfall.TryGetValue(f.Name, out lacks);
                        tw.QtyOffset = ScaleOrderQty(ev.FilledAtSnapshot) - lacks;
                    }

                    // Attach an existing follower order (re-link)
                    RelinkInfo li;
                    if (links != null && links.TryGetValue(f.Name, out li))
                    {
                        tw.Order = li.Order;
                        tw.SentQty = li.Qty;
                        tw.SentLimit = li.Limit;
                        tw.SentStop = li.Stop;
                        tw.Oco = li.Oco ?? string.Empty;
                        // Remember which OCO id suffix this adopted order carries, so a later rebuild never reuses the spent id
                        string relinkSfx = string.Empty;
                        if (!string.IsNullOrEmpty(g.MasterOco) && !string.IsNullOrEmpty(tw.Oco))
                        {
                            string baseOco = BuildTwinOco(g.MasterOco, f, string.Empty);
                            if (tw.Oco.StartsWith(baseOco, StringComparison.Ordinal))
                                relinkSfx = tw.Oco.Substring(baseOco.Length);
                            string rkey = g.MasterOco + "|" + f.Name;
                            if (!ocoSuffix.ContainsKey(rkey)) ocoSuffix[rkey] = relinkSfx;
                        }
                        tw.OcoUsedSuffix = relinkSfx;
                        twinByOrder[li.Order] = tw;
                        if (!isExit)
                        {
                            int heldPos = (st.Position * dir > 0) ? Math.Abs(st.Position) : 0;
                            tw.EntryCap = Math.Max(li.Qty, max - heldPos - PendingEntryQty(f, ev.Instrument.FullName, dir));
                        }
                        Log("  " + f.Name + ": re-linked existing follower order (" + li.Qty + ")");
                        continue;
                    }

                    if (relinkMode)
                    {
                        if (!isExit)
                        {
                            // Holding a position this way round: it filled while copying was off, ahead of the Master
                            if (st.Position * dir > 0) { tw.Done = true; tw.Filled = true; }
                            else g.Twins.Remove(f.Name);
                            Log("  " + f.Name + ": no follower order found for master order " + ShortId(ev.OrderId)
                                + " (filled, cancelled or never mirrored) - entry NOT recreated");
                        }
                        continue;       // exit twins stay HELD until the follower holds a position
                    }

                    if (!st.Connected)
                    {
                        FailTwinLocked(tw, "SKIP " + f.Name + ": not connected - order " + ShortId(ev.OrderId) + " NOT copied");
                        continue;
                    }

                    if (scaled > 2 * max)
                    {
                        FailTwinLocked(tw, "BLOCKED " + f.Name + " " + ev.Instrument.FullName + ": order size " + scaled
                            + " exceeds 2 x Max Position");
                        continue;
                    }

                    if (log.DebugOn)
                        LogDebug(f.Name + ": holds " + FormatPos(st.Position) + ", scaled quantity " + scaled + ", max position " + max);

                    if (isExit)
                        continue;       // held until the follower holds a position (released by ReconcileAll)

                    // Entry: cap by remaining room under Max Position Per Account
                    int held = (st.Position * dir > 0) ? Math.Abs(st.Position) : 0;
                    int room = max - held - PendingEntryQty(f, ev.Instrument.FullName, dir);

                    int wanted = scaled - tw.QtyOffset;
                    if (log.DebugOn)
                        LogDebug(f.Name + ": room for " + room + " more on this side, wants " + wanted);
                    if (tw.QtyOffset > 0)
                        Log("  " + f.Name + ": already holds " + tw.QtyOffset + " of this order - sending " + wanted + " of " + scaled);
                    if (wanted <= 0)
                    {
                        tw.Done = true;     // the Master's order finished meanwhile and this Follower has it all
                        tw.Filled = true;
                        continue;
                    }

                    int qty = Math.Min(wanted, room);
                    if (qty <= 0)
                    {
                        FailTwinLocked(tw, "SKIP " + f.Name + " " + ev.Instrument.FullName + ": no room under Max Position ("
                            + max + ") - entry NOT copied");
                        continue;
                    }
                    if (qty < wanted)
                        Log("  " + f.Name + ": entry capped " + wanted + " -> " + qty + " by Max Position");

                    tw.EntryCap = room;

                    TwinAction a = new TwinAction();
                    a.Kind = ActCreate;
                    a.Twin = tw;
                    a.Qty = qty;
                    a.Limit = g.Limit;
                    a.Stop = g.Stop;
                    a.FollowerPos = st.Position;
                    actions.Add(a);
                }
            }

            foreach (TwinAction a in actions)
                ExecuteCreate(a);

            if (g.IsExit)
                ReconcileAll();     // releases exit twins whose follower already holds a position

            UpdateStatusAsync();
        }

        // Inside syncLock. Sum of working entry quantity this follower already has resting in this direction.
        private int PendingEntryQty(Account f, string instName, int dir)
        {
            int sum = 0;
            foreach (MirrorGroup og in groups.Values)
            {
                if (og.IsExit || og.Dir != dir || og.Instrument.FullName != instName) continue;
                MirrorTwin ot;
                if (og.Twins.TryGetValue(f.Name, out ot) && ot.Order != null)
                    sum += ot.SentQty;
            }
            return sum;
        }

        // Inside syncLock
        private void FailTwinLocked(MirrorTwin tw, string why)
        {
            tw.Failed = true;
            figures.AddFailed();
            outOfSync = true;
            LogWarning(why + " - Order Mode does not retry; check follower, then RESET/flatten as needed");
        }

        // Worker thread, no locks held. True if this Master exit was cancelled because its OCO sibling filled. The
        // sibling's own event may still be on its way, so its order is checked too.
        private bool CancelledBySibling(MirrorGroup g, MasterOrderEvent ev)
        {
            if (!g.IsExit || ev.State != OrderState.Cancelled || string.IsNullOrEmpty(g.MasterOco)) return false;

            List<Order> siblings = new List<Order>();
            lock (syncLock)
            {
                if (masterOcoFills.ContainsKey(g.MasterOco)) return true;
                foreach (KeyValuePair<Order, MirrorGroup> kv in groups)
                {
                    if (kv.Value != g && kv.Value.MasterOco == g.MasterOco)
                        siblings.Add(kv.Key);
                }
            }
            foreach (Order o in siblings)
            {
                if (o.OrderState == OrderState.Filled) return true;
            }
            return false;
        }

        // Worker thread. Handles a later event for an already-mirrored master order.
        private void UpdateGroup(MirrorGroup g, MasterOrderEvent ev)
        {
            List<TwinAction> cancels = new List<TwinAction>();
            bool dirty = false;
            bool bySibling = CancelledBySibling(g, ev);

            lock (syncLock)
            {
                if (!isCopyEnabled) return;

                if (ev.Filled > 0 && ev.AvgFill > 0)
                {
                    g.MasterAvgFill = ev.AvgFill;
                    g.HasMasterFill = true;
                }

                if (IsTerminal(ev.State))
                {
                    if (g.HasMasterFill)
                    {
                        foreach (MirrorTwin tw in g.Twins.Values)
                        {
                            if (tw.UncomparedFill <= 0) continue;
                            LogTwinSlippage(tw, tw.SentQty, tw.UncomparedFill, g.MasterAvgFill, "master fill");
                            tw.UncomparedFill = 0;
                        }
                    }
                    if (!g.MasterTerminal)
                    {
                        g.MasterTerminal = true;
                        g.MasterFilled = ev.Filled;
                        // The Master is out through the other leg. A Follower still in the position needs its bracket:
                        // cancelling this leg would take the other one with it.
                        bool cancelLive = ev.State != OrderState.Filled && !bySibling;
                        Log("Master order " + ShortId(g.MasterId) + " " + ev.State
                            + (bySibling ? " (its OCO sibling filled)" : string.Empty)
                            + (cancelLive ? " -> cancelling follower twins" : " -> follower twins keep working, held exits dropped"));

                        foreach (MirrorTwin tw in g.Twins.Values)
                        {
                            if (g.IsExit && tw.Filled) OweExitLocked(tw, tw.SentQty);
                            if (tw.Done || tw.Failed) continue;

                            if (tw.Order == null)
                            {
                                tw.Done = true;     // held exit that never went live
                                if (g.IsExit) OweExitLocked(tw, 0);
                                continue;
                            }

                            if (cancelLive && !tw.CancelRequested)
                            {
                                tw.CancelRequested = true;
                                tw.ReHold = false;
                                TwinAction a = new TwinAction();
                                a.Kind = ActCancel;
                                a.Twin = tw;
                                a.Order = tw.Order;
                                cancels.Add(a);
                            }
                        }
                        PruneGroups();
                    }
                }
                else if (ev.State != OrderState.Initialized && ev.State != OrderState.CancelPending
                         && ev.State != OrderState.CancelSubmitted && !g.MasterTerminal)
                {
                    if (ev.Quantity != g.MasterQty || PriceDiff(ev.LimitPrice, g.Limit) || PriceDiff(ev.StopPrice, g.Stop))
                    {
                        Log("Master order " + ShortId(g.MasterId) + " MODIFY: qty " + g.MasterQty + " -> " + ev.Quantity
                            + (g.Type == OrderType.Market ? string.Empty : "," + PriceLabel(g.Type, ev.LimitPrice, ev.StopPrice)));
                        g.MasterQty = ev.Quantity;
                        g.Limit = ev.LimitPrice;
                        g.Stop = ev.StopPrice;
                        dirty = true;
                    }
                }
            }

            foreach (TwinAction a in cancels)
                ExecuteCancel(a);

            if (dirty)
                RequestReconcile();     // coalesced: a burst of master modifies becomes one pass (throttled per order)
        }

        // Inside syncLock. Drop groups whose master order is finished and whose twins are all finished.
        private void PruneGroups()
        {
            List<Order> dead = null;
            foreach (KeyValuePair<Order, MirrorGroup> kv in groups)
            {
                MirrorGroup g = kv.Value;
                if (!g.MasterTerminal) continue;

                bool open = false;
                foreach (MirrorTwin tw in g.Twins.Values)
                {
                    if (!tw.Done && !tw.Failed) { open = true; break; }
                }

                if (!open)
                {
                    if (dead == null) dead = new List<Order>();
                    dead.Add(kv.Key);
                }
            }

            if (dead != null)
            {
                foreach (Order o in dead)
                    groups.Remove(o);
            }
        }

        // Safe from any thread. Coalesces bursts of triggers into one worker job.
        private void RequestReconcile()
        {
            if (!isCopyEnabled || CopyMode != ModeOrder) return;
            if (Interlocked.Exchange(ref reconcileQueued, 1) == 0)
                Enqueue("Order check", RunReconcile);
        }

        private void RunReconcile()
        {
            Interlocked.Exchange(ref reconcileQueued, 0);
            CloseLateEntries();
            ReconcileAll();
        }

        // Follower position changed: exit gating may now release, cap, or pull exit twins
        private void OnFollowerPositionUpdate(object sender, PositionEventArgs e)
        {
            if (!isCopyEnabled || CopyMode != ModeOrder) return;

            bool any;
            lock (syncLock)
            {
                any = groups.Count > 0 || lateExits.Count > 0;
            }
            if (any)
            {
                Position p = e.Position;
                if (log.DebugOn && p != null && p.Instrument != null)
                    LogDebug("Follower position changed: " + p.Instrument.FullName + " " + FormatPos(SignedQty(p)));
                RequestReconcile();
            }
        }

        // Worker thread. Compares each open twin with what it should be and fixes the difference:
        //   - held exit twin + follower now holds a position  -> create it (qty capped to the position)
        //   - live exit twin + follower flat / wrong side     -> cancel (back to held, or dropped if master finished)
        //   - live twin whose master price/qty changed        -> Account.Change (only while Working/Accepted)
        // NinjaTrader reads happen outside syncLock; planning is pure bookkeeping inside it; calls happen after.
        private void ReconcileAll()
        {
            List<MirrorTwin> twins = new List<MirrorTwin>();
            lock (syncLock)
            {
                if (!isCopyEnabled) return;
                foreach (MirrorGroup g in groups.Values)
                {
                    foreach (MirrorTwin tw in g.Twins.Values)
                    {
                        if (!tw.Done && !tw.Failed)
                            twins.Add(tw);
                    }
                }
            }

            if (twins.Count == 0) return;

            Dictionary<string, int> pos = new Dictionary<string, int>();
            Dictionary<MirrorTwin, OrderState> states = new Dictionary<MirrorTwin, OrderState>();
            Dictionary<MirrorTwin, int> fills = new Dictionary<MirrorTwin, int>();
            Dictionary<MirrorTwin, int> quantities = new Dictionary<MirrorTwin, int>();
            Dictionary<MirrorTwin, TermInfo> terms = new Dictionary<MirrorTwin, TermInfo>();
            foreach (MirrorTwin tw in twins)
            {
                string key = FollowerKey(tw.Account, tw.Group.Instrument);
                if (!pos.ContainsKey(key))
                    pos[key] = GetSignedPosition(tw.Account, tw.Group.Instrument);

                Order ord = tw.Order;
                if (ord != null)
                {
                    OrderState os = ord.OrderState;
                    states[tw] = os;
                    fills[tw] = ord.Filled;
                    quantities[tw] = ord.Quantity;
                    if (IsTerminal(os))
                    {
                        TermInfo ti = new TermInfo();
                        ti.Qty = ord.Quantity;
                        ti.Filled = ord.Filled;
                        ti.Avg = ord.AverageFillPrice;
                        terms[tw] = ti;
                    }
                }
            }

            double minWait = -1;
            List<TwinAction> actions = new List<TwinAction>();
            lock (syncLock)
            {
                if (!isCopyEnabled) return;

                foreach (MirrorTwin tw in twins)
                {
                    if (tw.Done || tw.Failed) continue;

                    MirrorGroup g = tw.Group;
                    int fpos = pos[FollowerKey(tw.Account, g.Instrument)];

                    // An order's quantity includes what it has already filled
                    int filled = 0;
                    if (tw.Order != null) fills.TryGetValue(tw, out filled);

                    int desired;
                    int avail = 0;
                    if (g.IsExit)
                    {
                        avail = (fpos * g.Dir < 0) ? Math.Abs(fpos) : 0;
                        desired = Math.Min(ScaleOrderQty(g.MasterQty), avail + filled);
                    }
                    else
                    {
                        desired = Math.Min(ScaleOrderQty(g.MasterQty) - tw.QtyOffset, tw.EntryCap);
                    }

                    Order ord = tw.Order;

                    if (ord == null)
                    {
                        // HELD exit twin
                        if (g.MasterTerminal)
                        {
                            tw.Done = true;
                            continue;
                        }

                        // Not while a market order of ours is about to change this position
                        bool marketOrderWorking = HasTrackedOrderLocked(FollowerKey(tw.Account, g.Instrument));
                        if (log.DebugOn && (desired <= 0 || marketOrderWorking))
                            LogDebug(tw.Account.Name + ": exit order " + ShortId(g.MasterId) + " stays held, position " + FormatPos(fpos)
                                + (marketOrderWorking ? ", a market order is still working" : string.Empty));
                        if (g.IsExit && desired > 0 && !marketOrderWorking)
                        {
                            TwinAction c = new TwinAction();
                            c.Kind = ActCreate;
                            c.Twin = tw;
                            c.Qty = desired;
                            c.Limit = g.Limit;
                            c.Stop = g.Stop;
                            c.FollowerPos = fpos;
                            actions.Add(c);
                        }
                        continue;
                    }

                    OrderState s;
                    if (!states.TryGetValue(tw, out s)) continue;     // went live after the snapshot; next pass
                    if (IsTerminal(s))
                    {
                        // Order finished but its event was never handled (e.g. re-linked just after it ended)
                        TermInfo tinfo;
                        if (terms.TryGetValue(tw, out tinfo) && twinByOrder.ContainsKey(ord))
                            HandleTwinTerminal(ord, tw, s, tinfo.Qty, tinfo.Filled, tinfo.Avg, "reconciled");
                        continue;
                    }
                    if (s == OrderState.CancelPending || s == OrderState.CancelSubmitted || tw.CancelRequested)
                        continue;

                    // Finished; its last event is on the way. Not SentQty: a change can be rejected.
                    if (filled > 0 && filled >= quantities[tw]) continue;

                    if (desired <= filled)
                    {
                        tw.CancelRequested = true;
                        tw.ReHold = g.IsExit && avail == 0 && !g.MasterTerminal;
                        TwinAction x = new TwinAction();
                        x.Kind = ActCancel;
                        x.Twin = tw;
                        x.Order = ord;
                        actions.Add(x);
                        if (!g.IsExit || avail > 0)
                        {
                            // The Master cut its order to no more than this Follower has already filled
                            if (filled > desired) outOfSync = true;
                            WriteLog(filled > desired ? LogKind.Warning : LogKind.Info,
                                "  " + tw.Account.Name + ": order " + ShortId(g.MasterId) + " already filled " + filled + ", master now wants "
                                + desired + " - cancelling the rest" + (filled > desired ? " (follower is OUT OF SYNC)" : string.Empty));
                            continue;
                        }
                        Log("  " + tw.Account.Name + ": follower position " + FormatPos(fpos) + " no longer supports exit order "
                            + ShortId(g.MasterId) + " - cancelling" + (tw.ReHold ? " (held again)" : string.Empty));
                        continue;
                    }

                    if (g.Type == OrderType.Market) continue;
                    if (s != OrderState.Working && s != OrderState.Accepted && s != OrderState.PartFilled)
                    {
                        if (log.DebugOn)
                            LogDebug(tw.Account.Name + ": order " + ShortId(g.MasterId) + " cannot be changed while " + s);
                        continue;
                    }

                    // Just after a partial fill the position can lag the order, which makes an exit look too small.
                    // Let it grow only if that lasts.
                    if (g.IsExit && filled > 0 && desired > tw.SentQty)
                    {
                        if (tw.GrowSince == default(DateTime)) tw.GrowSince = DateTime.UtcNow;
                        double growWait = PartFillSettleMs - (DateTime.UtcNow - tw.GrowSince).TotalMilliseconds;
                        if (growWait > 0)
                        {
                            desired = tw.SentQty;
                            if (log.DebugOn)
                                LogDebug(tw.Account.Name + ": exit order " + ShortId(g.MasterId) + " part-filled, waiting for the position to settle");
                            if (minWait < 0 || growWait < minWait) minWait = growWait;
                        }
                    }
                    else
                    {
                        tw.GrowSince = default(DateTime);
                    }

                    bool limitChanged = PriceDiff(g.Limit, tw.SentLimit);
                    bool stopChanged = PriceDiff(g.Stop, tw.SentStop);
                    bool needsChange = desired > 0 && (desired != tw.SentQty || limitChanged || stopChanged);
                    if (needsChange)
                    {
                        // Modify throttle: at most one Change per order every ModifyThrottleMs; the latest master values win
                        double sinceMs = (DateTime.UtcNow - tw.LastChange).TotalMilliseconds;
                        if (sinceMs < ModifyThrottleMs)
                        {
                            double wait = ModifyThrottleMs - sinceMs;
                            if (minWait < 0 || wait < minWait) minWait = wait;
                            needsChange = false;
                            if (log.DebugOn)
                                LogDebug(tw.Account.Name + ": change of order " + ShortId(g.MasterId) + " throttled for " + (int)Math.Ceiling(wait) + " ms");
                        }
                    }
                    if (needsChange)
                    {
                        TwinAction ch = new TwinAction();
                        ch.Kind = ActChange;
                        ch.Twin = tw;
                        ch.Order = ord;
                        ch.Qty = desired;
                        ch.Limit = g.Limit;
                        ch.Stop = g.Stop;
                        ch.LimitChanged = limitChanged;
                        ch.StopChanged = stopChanged;
                        actions.Add(ch);

                        // Record intent now so the same change is not sent twice; a failed Change is logged, never retried
                        tw.SentQty = desired;
                        tw.SentLimit = g.Limit;
                        tw.SentStop = g.Stop;
                        tw.LastChange = DateTime.UtcNow;
                    }
                }

                PruneGroups();
            }

            if (minWait > 0)
                ScheduleReconcile((int)Math.Ceiling(minWait) + 20);

            foreach (TwinAction a in actions)
            {
                if (a.Kind == ActCreate) ExecuteCreate(a);
                else if (a.Kind == ActCancel) ExecuteCancel(a);
                else ExecuteChange(a);
            }

            UpdateStatusAsync();
        }

        // Inside syncLock
        private bool HasTrackedOrderLocked(string key)
        {
            foreach (TrackedOrder t in trackedOrders.Values)
            {
                if (t.Key == key) return true;
            }
            return false;
        }

        // Worker thread, no locks held
        private void ExecuteCreate(TwinAction a)
        {
            MirrorTwin tw = a.Twin;
            MirrorGroup g = tw.Group;

            lock (syncLock)
            {
                if (!isCopyEnabled || tw.Failed || tw.Done || tw.Order != null) return;
            }

            OrderAction action;
            if (g.IsExit)
                action = g.Dir > 0 ? OrderAction.BuyToCover : OrderAction.Sell;
            else if (g.Dir > 0)
                action = a.FollowerPos < 0 ? OrderAction.BuyToCover : OrderAction.Buy;
            else
                action = a.FollowerPos > 0 ? OrderAction.Sell : OrderAction.SellShort;

            // NinjaTrader never accepts an OCO id that has been used before. A twin that already went live once (cancelled,
            // rejected, held again) gets a fresh suffix; legs of one bracket rebuilt together share the same new id.
            string oco = string.Empty;
            string ocoSfx = string.Empty;
            if (!string.IsNullOrEmpty(g.MasterOco))
            {
                string ocoKey = g.MasterOco + "|" + tw.Account.Name;
                lock (syncLock)
                {
                    if (!ocoSuffix.TryGetValue(ocoKey, out ocoSfx)) ocoSfx = ocoSessionSuffix;
                    if (tw.OcoUsedSuffix != null && tw.OcoUsedSuffix == ocoSfx)
                    {
                        ocoSfx = NewOcoSuffix();
                        ocoSuffix[ocoKey] = ocoSfx;
                    }
                }
                oco = BuildTwinOco(g.MasterOco, tw.Account, ocoSfx);
            }

            Order order;
            try
            {
                order = tw.Account.CreateOrder(
                    g.Instrument,
                    action,
                    g.Type,
                    OrderEntry.Automated,
                    g.Tif,
                    a.Qty,
                    a.Limit,
                    a.Stop,
                    oco,
                    BuildOrderName(g),
                    Core.Globals.MaxDate,
                    null);
            }
            catch (Exception exc)
            {
                FailTwin(tw, "ERROR " + tw.Account.Name + ": CreateOrder failed: " + exc.Message);
                return;
            }

            if (order == null)
            {
                FailTwin(tw, "ERROR " + tw.Account.Name + ": CreateOrder returned null");
                return;
            }

            bool abort = false;
            lock (syncLock)
            {
                if (!isCopyEnabled)
                {
                    abort = true;
                }
                else
                {
                    // Track BEFORE submitting so an immediate reject callback finds it
                    tw.Order = order;
                    tw.SentQty = a.Qty;
                    tw.SentLimit = a.Limit;
                    tw.SentStop = a.Stop;
                    tw.CancelRequested = false;
                    tw.Oco = oco;
                    tw.OcoUsedSuffix = ocoSfx;
                    twinByOrder[order] = tw;
                }
            }
            if (abort) return;

            long started = Stopwatch.GetTimestamp();
            try
            {
                tw.Account.Submit(new Order[] { order });
                figures.AddSent();
                Log("  " + tw.Account.Name + ": " + action + " " + a.Qty + " " + g.Instrument.FullName + " "
                    + TypeLabel(g.Type) + PriceLabel(g.Type, a.Limit, a.Stop)
                    + " [" + (g.IsExit ? "EXIT" : "ENTRY") + " " + ShortId(g.MasterId) + "]");
                if (log.DebugOn)
                    LogDebug(tw.Account.Name + ": Submit returned after " + MsSince(started) + (oco.Length > 0 ? ", OCO " + oco : string.Empty));
            }
            catch (Exception exc)
            {
                bool stillTracked;
                lock (syncLock)
                {
                    stillTracked = twinByOrder.Remove(order);
                    if (stillTracked)
                        tw.Order = null;
                }

                if (stillTracked)
                    FailTwin(tw, "ERROR " + tw.Account.Name + ": Submit failed: " + exc.Message);
                else
                    LogError("Submit error on " + tw.Account.Name + " (already handled by reject): " + exc.Message);
            }
        }

        // Worker thread, no locks held
        private void ExecuteCancel(TwinAction a)
        {
            long started = Stopwatch.GetTimestamp();
            try
            {
                a.Twin.Account.Cancel(new Order[] { a.Order });
                if (log.DebugOn)
                    LogDebug(a.Twin.Account.Name + ": Cancel of order " + ShortId(a.Twin.Group.MasterId) + " returned after " + MsSince(started));
            }
            catch (Exception exc)
            {
                // An OCO sibling filling (or the broker) may already have cancelled/finished it - not an error
                OrderState cs = a.Order.OrderState;
                if (IsTerminal(cs) || cs == OrderState.CancelPending || cs == OrderState.CancelSubmitted)
                {
                    Log("  " + a.Twin.Account.Name + ": cancel skipped - order already " + cs);
                    return;
                }

                outOfSync = true;
                LogError("ERROR " + a.Twin.Account.Name + ": Cancel failed: " + exc.Message + " - check the order manually");
                UpdateStatusAsync();
            }
        }

        // Worker thread, no locks held
        private void ExecuteChange(TwinAction a)
        {
            long started = Stopwatch.GetTimestamp();
            try
            {
                Order o = a.Order;
                o.QuantityChanged = a.Qty;
                if (a.LimitChanged) o.LimitPriceChanged = a.Limit;
                if (a.StopChanged) o.StopPriceChanged = a.Stop;
                a.Twin.Account.Change(new Order[] { o });
                Log("  " + a.Twin.Account.Name + ": MODIFY " + ShortId(a.Twin.Group.MasterId) + " qty " + a.Qty
                    + PriceLabel(a.Twin.Group.Type, a.Limit, a.Stop));
                if (log.DebugOn) LogDebug(a.Twin.Account.Name + ": Change returned after " + MsSince(started));
            }
            catch (Exception exc)
            {
                outOfSync = true;
                LogError("ERROR " + a.Twin.Account.Name + ": Change failed: " + exc.Message
                    + " - follower order may not match master; not retried");
                UpdateStatusAsync();
            }
        }

        // No locks held
        private void FailTwin(MirrorTwin tw, string why)
        {
            lock (syncLock)
            {
                tw.Failed = true;
            }
            figures.AddFailed();
            outOfSync = true;
            LogError(why + " - order NOT sent; Order Mode does not retry");
            UpdateStatusAsync();
        }

        // Inside syncLock. Pure bookkeeping - all order values are passed in.
        private void HandleTwinTerminal(Order o, MirrorTwin tw, OrderState state, int quantity, int filled, double avgFill, string detail)
        {
            twinByOrder.Remove(o);
            tw.Order = null;
            MirrorGroup g = tw.Group;

            if (filled > 0 && g.IsExit)
                lastClose[FollowerKey(tw.Account, g.Instrument)] = DateTime.UtcNow;
            else if (filled > 0)
            {
                filledEntries.RemoveAll(x => !IsRecent(x.At));
                filledEntries.Add(new FilledEntry { Twin = tw, Order = o, At = DateTime.UtcNow });
            }
            if (lateExits.Count > 0)
                RequestReconcile();

            if (state == OrderState.Filled)
            {
                tw.Done = true;
                tw.Filled = true;
                figures.AddFilled();
                if (!string.IsNullOrEmpty(tw.Oco))
                    ocoFills[tw.Oco] = DateTime.Now;     // OCO siblings are about to be cancelled by NinjaTrader - expected
                if (g.IsExit && g.MasterTerminal)
                    OweExitLocked(tw, filled);
                LogTwinFill(tw, quantity, avgFill);
            }
            else if (state == OrderState.Cancelled)
            {
                if (tw.CancelRequested)
                {
                    tw.CancelRequested = false;
                    if (tw.ReHold && !g.MasterTerminal)
                    {
                        tw.ReHold = false;      // back to HELD; ReconcileAll releases it when the follower has a position again
                        Log("  " + tw.Account.Name + ": exit order " + ShortId(g.MasterId) + " cancelled by copier - held");
                    }
                    else
                    {
                        tw.Done = true;
                        Log("  " + tw.Account.Name + ": order " + ShortId(g.MasterId) + " cancelled");
                    }
                }
                else if (!string.IsNullOrEmpty(tw.Oco) && ocoFills.ContainsKey(tw.Oco))
                {
                    tw.Done = true;
                    Log("  " + tw.Account.Name + ": order " + ShortId(g.MasterId) + " cancelled by its OCO sibling filling");
                }
                else
                {
                    tw.Failed = true;
                    figures.AddFailed();
                    outOfSync = true;
                    LogWarning("ORDER Cancelled on " + tw.Account.Name + " (not requested by copier, " + detail
                        + ") for master order " + ShortId(g.MasterId) + " - follower may be out of sync");
                }

                // This exit no longer covers the part of an entry that has yet to fill
                if (tw.Done && g.IsExit && g.MasterTerminal)
                    OweExitLocked(tw, filled);
            }
            else
            {
                tw.Failed = true;
                figures.AddFailed();
                outOfSync = true;
                LogError("ORDER " + state + " on " + tw.Account.Name + " for master order " + ShortId(g.MasterId)
                    + " (" + detail + "). Not retried; see Log tab for broker message.");
            }

            PruneGroups();
        }

        // Inside syncLock. Slippage in ticks (+ = worse than the reference, - = better):
        //   market -> vs the master's average fill, once its order is done, limit -> vs limit price, stops -> vs stop price.
        private void LogTwinFill(MirrorTwin tw, int qty, double avgFill)
        {
            MirrorGroup g = tw.Group;
            string side = g.Dir > 0 ? "BUY" : "SELL";
            string kind = g.IsExit ? "EXIT" : "ENTRY";

            if (avgFill <= 0)
            {
                Log("FILL " + tw.Account.Name + " " + g.Instrument.FullName + " " + side + " " + qty
                    + " [" + kind + " " + TypeLabel(g.Type) + "] - fill price unavailable");
                return;
            }

            double refPx = 0;
            string refName = null;
            if (g.Type == OrderType.Market)
            {
                if (g.HasMasterFill && g.MasterTerminal) { refPx = g.MasterAvgFill; refName = "master fill"; }
            }
            else if (g.Type == OrderType.Limit)
            {
                refPx = tw.SentLimit; refName = "limit";
            }
            else if (g.Type == OrderType.StopMarket || g.Type == OrderType.StopLimit)
            {
                refPx = tw.SentStop; refName = "stop";
            }

            if (refName == null || g.TickSize <= 0)
            {
                if (g.Type == OrderType.Market && g.TickSize > 0 && !g.MasterTerminal)
                    tw.UncomparedFill = avgFill;        // compared when the master's order is done
                Log("FILL " + tw.Account.Name + " " + g.Instrument.FullName + " " + side + " " + qty + " @ " + Px(avgFill)
                    + " [" + kind + " " + TypeLabel(g.Type) + " - no price to compare" + (tw.UncomparedFill > 0 ? " yet" : string.Empty) + "]");
                return;
            }

            LogTwinSlippage(tw, qty, avgFill, refPx, refName);
        }

        // Inside syncLock
        private void LogTwinSlippage(MirrorTwin tw, int qty, double avgFill, double refPx, string refName)
        {
            MirrorGroup g = tw.Group;
            string side = g.Dir > 0 ? "BUY" : "SELL";
            string kind = g.IsExit ? "EXIT" : "ENTRY";
            double ticks = Math.Round(g.Dir * (avgFill - refPx) / g.TickSize, 2);

            string statKey = tw.Account.Name + "/" + TypeLabel(g.Type);
            SlipStat st;
            if (!slipStats.TryGetValue(statKey, out st))
            {
                st = new SlipStat();
                slipStats[statKey] = st;
            }
            st.Count++;
            st.SumTicks += ticks;
            if (g.Type == OrderType.Market) figures.AddSlippage(ticks);     // the others are measured against their own price

            System.Globalization.CultureInfo inv = System.Globalization.CultureInfo.InvariantCulture;
            string verdict = ticks > 0 ? "worse" : (ticks < 0 ? "better" : "same");
            Log("SLIP " + tw.Account.Name + " " + g.Instrument.FullName + " " + side + " " + qty
                + " [" + kind + " " + TypeLabel(g.Type) + "]: follower " + Px(avgFill) + " vs " + refName + " " + Px(refPx)
                + " = " + ticks.ToString("+0.##;-0.##;0", inv) + " ticks (" + verdict + ")"
                + " | avg " + (st.SumTicks / st.Count).ToString("+0.##;-0.##;0", inv)
                + " over " + st.Count + " fill" + (st.Count == 1 ? "" : "s") + " (" + TypeLabel(g.Type) + ")");
        }
    }
}
