using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using NinjaTrader.Cbi;

namespace NinjaTrader.NinjaScript.AddOns.TradeCopier
{
    // Working orders found at enable (Order Mode: re-link, adopt, Orphans; Execution Mode: what Order Mode left) and verified cancels.
    public sealed partial class CopyEngine
    {
        // Inside syncLock. Live = a real order on the follower; held = exit waiting for a position.
        private void CountTwinsLocked(out int live, out int held, HashSet<string> accounts)
        {
            live = 0;
            held = 0;
            foreach (MirrorGroup g in groups.Values)
            {
                foreach (MirrorTwin tw in g.Twins.Values)
                {
                    if (tw.Done || tw.Failed) continue;
                    if (tw.Order != null)
                    {
                        live++;
                        if (accounts != null) accounts.Add(tw.Account.Name);
                    }
                    else
                    {
                        held++;
                    }
                }
            }
        }

        private bool HasActiveTwins()
        {
            int live;
            int held;
            lock (syncLock)
            {
                CountTwinsLocked(out live, out held, null);
            }
            return live > 0 || held > 0;
        }

        // Working master orders (non-terminal, in scope, not our own). Takes the master's Orders lock - not for use under syncLock.
        private List<Order> ReadMasterWorkingOrders()
        {
            List<Order> list = new List<Order>();
            lock (masterAccount.Orders)
            {
                foreach (Order o in masterAccount.Orders)
                {
                    OrderState s = o.OrderState;
                    if (IsTerminal(s) || s == OrderState.Initialized) continue;
                    if (o.Instrument == null) continue;
                    string nm = o.Name;
                    if (nm != null && nm.StartsWith(OrderNamePrefix, StringComparison.Ordinal)) continue;
                    list.Add(o);
                }
            }
            return list;
        }

        // Tagged (TCA_O_...) follower orders still working that no twin currently manages. Not for use under syncLock.
        private List<LeftoverOrder> ReadLeftoverTaggedOrders()
        {
            List<LeftoverOrder> list = new List<LeftoverOrder>();
            string tag = OrderNamePrefix + TwinNameTag;
            foreach (Account f in followerAccounts)
            {
                List<Order> found = new List<Order>();
                lock (f.Orders)
                {
                    foreach (Order o in f.Orders)
                    {
                        string nm = o.Name;
                        if (nm == null || !nm.StartsWith(tag, StringComparison.Ordinal)) continue;
                        OrderState s = o.OrderState;
                        if (IsTerminal(s) || s == OrderState.Initialized) continue;
                        found.Add(o);
                    }
                }

                foreach (Order o in found)
                {
                    bool managed;
                    lock (syncLock)
                    {
                        managed = twinByOrder.ContainsKey(o);
                    }
                    if (managed) continue;

                    LeftoverOrder lo = new LeftoverOrder();
                    lo.Account = f;
                    lo.Order = o;
                    list.Add(lo);
                }
            }
            return list;
        }

        private static string DescribeOrder(Order o)
        {
            string inst = o.Instrument != null ? o.Instrument.FullName : "?";
            return o.OrderAction + " " + o.Quantity + " " + inst + " " + TypeLabel(o.OrderType)
                   + PriceLabel(o.OrderType, o.LimitPrice, o.StopPrice);
        }

        private static List<string> LeftoverLines(List<LeftoverOrder> orders)
        {
            return orders.Select(lo => "  " + lo.Account.Name + ": " + DescribeOrder(lo.Order)).ToList();
        }

        private string FormatLines(List<string> lines)
        {
            StringBuilder sb = new StringBuilder();
            int shown = 0;
            foreach (string l in lines)
            {
                if (shown++ >= MaxPlanLinesShown)
                {
                    sb.AppendLine("  ...and " + (lines.Count - MaxPlanLinesShown) + " more");
                    break;
                }
                sb.AppendLine(l);
            }
            return sb.ToString();
        }

        // Decides what to do with every working master order and every leftover tagged follower order:
        //   - master order with matching follower orders: RE-LINK it
        //   - any other working master order ("fresh"): adopt if adoptFresh, else ignore
        //   - placed after the preview, so nobody was asked: adopt, like any order placed while copying is on
        //   - tagged follower orders matching no working master order: ORPHANS
        private AdoptionPlan BuildAdoptionPlan(bool adoptFresh, HashSet<Order> previewed)
        {
            AdoptionPlan p = new AdoptionPlan();
            List<Order> masters = ReadMasterWorkingOrders();
            List<LeftoverOrder> leftovers = ReadLeftoverTaggedOrders();
            HashSet<LeftoverOrder> used = new HashSet<LeftoverOrder>();

            foreach (Order m in masters)
            {
                p.Seen.Add(m);
                string tag = BuildOrderNameFromId(m.OrderId);
                string instName = m.Instrument.FullName;
                Dictionary<string, Order> relink = new Dictionary<string, Order>();

                foreach (LeftoverOrder lo in leftovers)
                {
                    if (used.Contains(lo)) continue;
                    Order fo = lo.Order;
                    if (fo.Name != tag) continue;
                    if (fo.Instrument == null || fo.Instrument.FullName != instName) continue;
                    if (relink.ContainsKey(lo.Account.Name)) continue;
                    relink[lo.Account.Name] = fo;
                    used.Add(lo);
                }

                AdoptItem item = new AdoptItem();
                item.Master = m;
                item.Relink = relink;

                if (relink.Count > 0)
                {
                    item.RelinkMode = true;
                    p.Adopt.Add(item);
                    p.RelinkedOrders += relink.Count;
                    p.RelinkedMasters++;
                }
                else
                {
                    p.Fresh.Add(m);
                    bool appeared = previewed != null && !previewed.Contains(m);
                    if (appeared) p.Appeared++;
                    if (adoptFresh || appeared)
                    {
                        item.RelinkMode = false;
                        p.Adopt.Add(item);
                    }
                    else
                    {
                        p.Ignore.Add(m);
                    }
                }
            }

            foreach (LeftoverOrder lo in leftovers)
            {
                if (!used.Contains(lo))
                    p.Orphans.Add(lo);
            }

            return p;
        }

        // Worker thread. Same fields the order-update handler captures, read from the Order itself.
        private MasterOrderEvent EventFromOrder(Order o)
        {
            MasterOrderEvent ev = new MasterOrderEvent();
            ev.Order = o;
            ev.State = o.OrderState;
            ev.Instrument = o.Instrument;
            ev.Action = o.OrderAction;
            ev.Type = o.OrderType;
            ev.Tif = o.TimeInForce;
            ev.Quantity = o.Quantity;
            ev.Filled = o.Filled;
            ev.LimitPrice = o.LimitPrice;
            ev.StopPrice = o.StopPrice;
            ev.AvgFill = o.AverageFillPrice;
            ev.Oco = o.Oco;
            ev.OrderId = o.OrderId;
            return ev;
        }

        // A follower's position once the fills of master orders still waiting to be copied have reached it too.
        // Exits only reduce what the follower holds, as in CreateGroup.
        private int PositionOnceCopied(int pos, Instrument inst, MasterSnapshot snap)
        {
            int master;
            snap.Net.TryGetValue(inst.FullName, out master);
            master -= UncopiedNet(snap.UncopiedFills, inst);
            foreach (KeyValuePair<Order, int> kv in snap.UncopiedFills)
            {
                if (kv.Key.Instrument.FullName != inst.FullName) continue;
                int dir = DirOf(kv.Key.OrderAction);
                int qty = ScaleOrderQty(kv.Value);
                if (dir * master < 0)
                    qty = pos * dir < 0 ? Math.Min(qty, Math.Abs(pos)) : 0;
                pos += dir * qty;
                master += dir * kv.Value;
            }
            return pos;
        }

        private static int UncopiedNet(Dictionary<Order, int> uncopied, Instrument inst)
        {
            return uncopied.Where(kv => kv.Key.Instrument.FullName == inst.FullName).Sum(kv => DirOf(kv.Key.OrderAction) * kv.Value);
        }

        // Worker thread, no locks held. For each working master entry that has already filled in part: how much of that
        // part each follower still lacks (master order -> follower name -> quantity). A follower's total shortfall is
        // shared out once over all entries on that side, so two entries never make up the same contracts.
        private Dictionary<Order, Dictionary<string, int>> PlanShortfalls(AdoptionPlan ap, MasterSnapshot snap)
        {
            Dictionary<Order, Dictionary<string, int>> result = new Dictionary<Order, Dictionary<string, int>>();
            foreach (AdoptItem item in ap.Adopt)
                result[item.Master] = new Dictionary<string, int>();

            foreach (IGrouping<string, AdoptItem> side in ap.Adopt.GroupBy(i => i.Master.Instrument.FullName + "|" + DirOf(i.Master.OrderAction)))
            {
                Instrument inst = side.First().Master.Instrument;
                int dir = DirOf(side.First().Master.OrderAction);
                int net;
                snap.Net.TryGetValue(inst.FullName, out net);
                if (net * dir < 0) continue;        // exits
                int target = net == 0 ? 0 : ScaleOrderQty(Math.Abs(net));

                foreach (Account f in followerAccounts)
                {
                    int lacking = target - PositionOnceCopied(ap.FollowerPos[FollowerKey(f, inst)], inst, snap) * dir;
                    foreach (AdoptItem item in side)
                    {
                        Order own;
                        if (item.Relink.TryGetValue(f.Name, out own)) lacking += ap.FollowerFills[own];    // counted in that order's quantity
                    }

                    // First what each re-linked order's present size already allows for, so it is not changed needlessly
                    foreach (bool keepSize in new[] { true, false })
                    {
                        foreach (AdoptItem item in side)
                        {
                            int filled;
                            if (!snap.OrderFills.TryGetValue(item.Master, out filled)) continue;

                            Order own;
                            item.Relink.TryGetValue(f.Name, out own);
                            if (own == null && (keepSize || item.RelinkMode)) continue;

                            int most = ScaleOrderQty(filled);
                            if (keepSize)
                                most -= Math.Max(0, ScaleOrderQty(item.Master.Quantity) - own.Quantity);

                            int sofar;
                            result[item.Master].TryGetValue(f.Name, out sofar);
                            int add = Math.Max(0, Math.Min(lacking, most - sofar));
                            result[item.Master][f.Name] = sofar + add;
                            lacking -= add;
                        }
                    }
                }
            }
            return result;
        }

        private void FlagUnmanagedOrders(List<LeftoverOrder> orders, string what)
        {
            if (orders.Count == 0) return;

            outOfSync = true;
            LogWarning("WARNING: " + orders.Count + " " + what);
            foreach (string line in LeftoverLines(orders))
                LogWarning(line);
        }

        // Worker thread, right after copying is enabled (inside RunEnable). Orphans left working, re-links, adoptions.
        private void ApplyAdoptionPlan(AdoptionPlan ap, MasterSnapshot snap)
        {
            if (ap.Ignore.Count > 0)
                Log("NOTE: " + ap.Ignore.Count + " working master order(s) are NOT mirrored (not adopted)");

            if (ap.Appeared > 0)
                Log("NOTE: " + ap.Appeared + " master order(s) placed while copying was being turned on - mirroring them");

            FlagUnmanagedOrders(ap.Orphans, "tagged follower order(s) match no working master order and are NOT managed:");

            if (ap.RelinkedMasters > 0)
                Log("RE-LINK: " + ap.RelinkedOrders + " follower order(s) re-linked to " + ap.RelinkedMasters + " working master order(s)");

            Dictionary<Order, Dictionary<string, int>> shortfalls = PlanShortfalls(ap, snap);

            // Re-links first: a new leg of the same bracket must join the OCO id its sibling already carries
            foreach (AdoptItem item in ap.Adopt.OrderByDescending(i => i.RelinkMode))
            {
                MasterOrderEvent ev = EventFromOrder(item.Master);
                snap.OrderFills.TryGetValue(item.Master, out ev.FilledAtSnapshot);
                CreateGroup(ev, item.Relink, item.RelinkMode, shortfalls[item.Master]);
            }

            ReconcileAll();
            UpdateStatusAsync();
        }

        // Worker thread, no locks held. Cancels each account's orders in ONE request, verifies they really
        // reach a terminal state (retrying once) and returns true only if all did. 'label' prefixes the log lines.
        private bool CancelOrphans(List<LeftoverOrder> orphans, string label)
        {
            for (int attempt = 1; attempt <= 2; attempt++)
            {
                Dictionary<Account, List<Order>> byAccount = new Dictionary<Account, List<Order>>();
                foreach (LeftoverOrder lo in orphans)
                {
                    if (IsTerminal(lo.Order.OrderState)) continue;
                    List<Order> list;
                    if (!byAccount.TryGetValue(lo.Account, out list))
                    {
                        list = new List<Order>();
                        byAccount[lo.Account] = list;
                    }
                    list.Add(lo.Order);
                }
                if (byAccount.Count == 0) break;

                if (attempt == 2)
                    Log("NOTE: " + label + " cancel not confirmed yet - retrying");

                foreach (KeyValuePair<Account, List<Order>> kv in byAccount)
                {
                    try
                    {
                        kv.Key.Cancel(kv.Value.ToArray());
                    }
                    catch (Exception exc)
                    {
                        outOfSync = true;
                        LogError("ERROR " + kv.Key.Name + ": could not cancel order(s): " + exc.Message);
                    }
                }

                DateTime until = DateTime.UtcNow.AddSeconds(3);
                while (DateTime.UtcNow < until)
                {
                    bool pending = false;
                    foreach (LeftoverOrder lo in orphans)
                    {
                        if (!IsTerminal(lo.Order.OrderState)) { pending = true; break; }
                    }
                    if (!pending) break;
                    Thread.Sleep(100);
                }
            }

            bool allDone = true;
            foreach (LeftoverOrder lo in orphans)
            {
                OrderState st = lo.Order.OrderState;
                if (st == OrderState.Cancelled)
                    Log(label + " cancelled on " + lo.Account.Name + ": " + DescribeOrder(lo.Order));
                else if (IsTerminal(st))
                    Log(label + ": already " + st + " on " + lo.Account.Name + ": " + DescribeOrder(lo.Order));
                else
                {
                    allDone = false;
                    outOfSync = true;
                    LogWarning("WARNING: " + label + " cancel NOT confirmed on " + lo.Account.Name + " (state " + st + "): "
                        + DescribeOrder(lo.Order) + " - cancel it in the Orders tab");
                }
            }
            return allDone;
        }

        // No locks held. Compare before and after a cancel: a fill in between means the position is still catching up.
        private static int TotalFilled(List<LeftoverOrder> orders)
        {
            int sum = 0;
            foreach (LeftoverOrder lo in orders)
                sum += lo.Order.Filled;
            return sum;
        }

        // Called from Dispose while Order Mode copying was ON
        private void LogOrderModeShutdownWarning()
        {
            int live;
            int held;
            HashSet<string> accts = new HashSet<string>();
            lock (syncLock)
            {
                CountTwinsLocked(out live, out held, accts);
            }

            if (live > 0)
                LogWarning("WARNING: copier stopped. " + live + " follower working order(s) on " + accts.Count
                    + " account(s) remain ACTIVE and are UNMANAGED - check the Orders tab and cancel them if not wanted. "
                    + "Turning copying on in Order Mode offers to re-link them.");
            if (held > 0)
                Log("NOTE: " + held + " held exit order(s) were discarded.");
        }
    }
}
