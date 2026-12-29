using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using NinjaTrader.Cbi;

namespace NinjaTrader.NinjaScript.AddOns.TradeCopier
{
    // Execution Mode: Master fills, Follower market orders and their results.
    public sealed partial class CopyEngine
    {
        // Runs on NinjaTrader's thread: capture the data and hand off. No locks, no NinjaTrader calls.
        private void OnMasterExecutionUpdate(object sender, ExecutionEventArgs e)
        {
            Execution ex = e.Execution;
            if (ex == null || masterAccount == null || ex.Account != masterAccount) return;
            if (!isCopyEnabled && !enablePending) return;
            if (ex.Instrument == null) return;
            if (string.IsNullOrEmpty(ex.ExecutionId) || ex.Quantity <= 0) return;

            Interlocked.Exchange(ref lastMasterFillTicks, DateTime.UtcNow.Ticks);

            FillJob job = new FillJob();
            job.Received = Stopwatch.GetTimestamp();
            job.ExecutionId = ex.ExecutionId;
            job.Instrument = ex.Instrument;
            job.Side = ex.MarketPosition;
            job.Quantity = ex.Quantity;
            job.Price = ex.Price;

            if (CopyMode == ModeOrder)
                Enqueue("Master fill", () => ProcessMasterFillTrackOnly(job));
            else
                Enqueue("Master fill", () => ProcessMasterFill(job));
        }

        private static string DescribeFill(FillJob job)
        {
            return "Master execution " + job.ExecutionId + ": " + job.Side + " " + job.Quantity + " " + job.Instrument.FullName + " @ " + Px(job.Price);
        }

        // Worker thread
        private void ProcessMasterFill(FillJob job)
        {
            if (log.DebugOn) LogDebug(DescribeFill(job));

            // NinjaTrader reads happen first, outside syncLock
            Dictionary<Account, FollowerState> states = ReadFollowerStates(job.Instrument);
            List<PendingMove> moves = null;

            lock (syncLock)
            {
                if (!isCopyEnabled) return;
                if (processedExecutions.ContainsKey(job.ExecutionId)) return;
                processedExecutions[job.ExecutionId] = DateTime.Now;

                int signedFill = 0;
                if (job.Side == MarketPosition.Long)
                    signedFill = job.Quantity;
                else if (job.Side == MarketPosition.Short)
                    signedFill = -job.Quantity;

                if (signedFill == 0)
                {
                    outOfSync = true;
                    LogWarning("WARNING: Master execution " + job.ExecutionId + " has no side - NOT copied. Verify followers and RESET.");
                }
                else
                {
                    string instKey = job.Instrument.FullName;
                    int newNet = GetMasterNet(instKey) + signedFill;
                    masterNet[instKey] = newNet;
                    int target = ScaleTarget(newNet);

                    Log("Master fill " + instKey + " " + (signedFill > 0 ? "+" : "") + signedFill
                        + " -> master " + FormatPos(newNet) + ", follower target " + FormatPos(target));

                    moves = PlanMoves(job.Instrument, target, states, "COPY", job);
                }

                CleanupOldExecutions();
            }

            if (moves != null)
                SubmitMoves(moves);

            UpdateStatusAsync();
        }

        // Worker thread. Order Mode: followers are driven by master ORDERS, so a master fill only
        // updates the master's net position (used to classify later orders as entry vs exit).
        // Because this runs in the same queue as the order events, the position is correct at the
        // moment each order is first processed.
        private void ProcessMasterFillTrackOnly(FillJob job)
        {
            if (log.DebugOn) LogDebug(DescribeFill(job));

            lock (syncLock)
            {
                if (!isCopyEnabled) return;
                if (processedExecutions.ContainsKey(job.ExecutionId)) return;
                processedExecutions[job.ExecutionId] = DateTime.Now;

                int signedFill = 0;
                if (job.Side == MarketPosition.Long)
                    signedFill = job.Quantity;
                else if (job.Side == MarketPosition.Short)
                    signedFill = -job.Quantity;

                if (signedFill == 0)
                {
                    outOfSync = true;
                    LogWarning("WARNING: Master execution " + job.ExecutionId + " has no side - master position tracking may be wrong.");
                }
                else
                {
                    string instKey = job.Instrument.FullName;
                    int newNet = GetMasterNet(instKey) + signedFill;
                    masterNet[instKey] = newNet;
                    Log("Master fill " + instKey + " " + (signedFill > 0 ? "+" : "") + signedFill
                        + " -> master " + FormatPos(newNet) + " (Order Mode: tracking only)");
                }

                CleanupOldExecutions();
            }
        }

        // Why a position order of this size cannot be sent to this follower now, or null if it can
        private string WhyBlocked(Account f, Instrument inst, int delta, bool connected)
        {
            if (Math.Abs(delta) > 2 * MaxQuantityPerAccount)
                return "BLOCKED " + f.Name + " " + inst.FullName + ": order size " + Math.Abs(delta)
                    + " exceeds 2 x Max Position. Check positions, then RESET.";
            if (!connected)
                return "SKIP " + f.Name + ": not connected (will catch up on next master fill or RESET)";
            return null;
        }

        // Inside syncLock. Pure bookkeeping: records intent in `commanded` and returns orders to send.
        // masterFill: the fill being copied, or null
        private List<PendingMove> PlanMoves(Instrument inst, int target, Dictionary<Account, FollowerState> states, string reason, FillJob masterFill)
        {
            List<PendingMove> moves = new List<PendingMove>();

            foreach (Account f in followerAccounts)
            {
                FollowerState st;
                if (!states.TryGetValue(f, out st)) continue;

                string key = FollowerKey(f, inst);
                int current;
                if (!commanded.TryGetValue(key, out current))
                {
                    current = st.Position;
                    commanded[key] = current;
                }

                int delta = target - current;
                if (log.DebugOn)
                    LogDebug(f.Name + " " + inst.FullName + ": holds " + FormatPos(st.Position) + ", ordered toward " + FormatPos(current)
                        + ", target " + FormatPos(target) + (delta == 0 ? " - nothing to send" : string.Empty) + " [" + reason + "]");
                if (delta == 0) continue;

                string blocked = WhyBlocked(f, inst, delta, st.Connected);
                if (blocked != null)
                {
                    LogWarning(blocked);
                    figures.AddFailed();
                    outOfSync = true;
                    continue;
                }

                PendingMove m = new PendingMove();
                m.Account = f;
                m.Instrument = inst;
                m.Quantity = Math.Abs(delta);
                m.Direction = Math.Sign(delta);
                m.Key = key;
                m.Reason = reason;
                m.FromPos = current;
                m.ToPos = target;
                if (masterFill != null)
                {
                    m.MasterPrice = masterFill.Price;
                    m.HasMasterPrice = true;
                    m.MasterReceived = masterFill.Received;
                }
                // One order per move; reversals go through zero in a single order
                if (delta > 0)
                    m.Action = current < 0 ? OrderAction.BuyToCover : OrderAction.Buy;
                else
                    m.Action = current > 0 ? OrderAction.Sell : OrderAction.SellShort;

                commanded[key] = target;
                moves.Add(m);
            }

            return moves;
        }

        // Worker thread. Calls into NinjaTrader with NO locks held; takes syncLock only for bookkeeping.
        private void SubmitMoves(List<PendingMove> moves)
        {
            foreach (PendingMove m in moves)
            {
                if (terminated)
                {
                    RollbackMove(m, "copier terminated");
                    continue;
                }

                Order order;
                try
                {
                    order = m.Account.CreateOrder(
                        m.Instrument,
                        m.Action,
                        OrderType.Market,
                        OrderEntry.Automated,
                        TimeInForce.Day,
                        m.Quantity,
                        0, 0,
                        string.Empty,
                        OrderNamePrefix + "_" + m.Reason,
                        Core.Globals.MaxDate,
                        null);
                }
                catch (Exception exc)
                {
                    RollbackMove(m, "CreateOrder failed: " + exc.Message);
                    continue;
                }

                if (order == null)
                {
                    RollbackMove(m, "CreateOrder returned null");
                    continue;
                }

                // Track BEFORE submitting so an immediate reject callback finds it
                lock (syncLock)
                {
                    TrackedOrder t = new TrackedOrder();
                    t.Key = m.Key;
                    t.Direction = m.Direction;
                    t.AccountName = m.Account.Name;
                    t.SubmitTime = DateTime.Now;
                    t.InstrumentName = m.Instrument.FullName;
                    t.Reason = m.Reason;
                    t.TickSize = m.Instrument.MasterInstrument.TickSize;
                    t.MasterPrice = m.MasterPrice;
                    t.HasMasterPrice = m.HasMasterPrice;
                    t.MasterReceived = m.MasterReceived;
                    trackedOrders[order] = t;
                }

                long started = Stopwatch.GetTimestamp();
                try
                {
                    m.Account.Submit(new Order[] { order });
                    figures.AddSent();
                    Log("  " + m.Account.Name + ": " + m.Action + " " + m.Quantity + " " + m.Instrument.FullName
                        + " (" + FormatPos(m.FromPos) + " -> " + FormatPos(m.ToPos) + ") [" + m.Reason + "]");
                    if (log.DebugOn) LogDebug(m.Account.Name + ": Submit returned after " + MsSince(started));
                }
                catch (Exception exc)
                {
                    bool stillTracked;
                    lock (syncLock)
                    {
                        stillTracked = trackedOrders.Remove(order);
                    }

                    if (stillTracked)
                        RollbackMove(m, "Submit failed: " + exc.Message);
                    else
                        LogError("Submit error on " + m.Account.Name + " (already rolled back by reject): " + exc.Message);
                }
            }
        }

        // Undo one planned move's intent (relative, so concurrent reject rollbacks stay correct)
        private void RollbackMove(PendingMove m, string why)
        {
            lock (syncLock)
            {
                int cur;
                if (commanded.TryGetValue(m.Key, out cur))
                    commanded[m.Key] = cur - m.Direction * m.Quantity;
            }
            figures.AddFailed();
            outOfSync = true;
            LogError("ERROR " + m.Account.Name + ": " + why + " - order NOT sent; will retry on next master fill or RESET");
        }

        // Runs on NinjaTrader's thread. Reads the order first, then brief bookkeeping under syncLock.
        private void OnFollowerOrderUpdate(object sender, OrderEventArgs e)
        {
            long received = Stopwatch.GetTimestamp();
            Order o = e.Order;
            if (o == null) return;

            OrderState state = e.OrderState;
            if (log.DebugOn) LogFollowerOrderEvent(o, e);

            if (!IsTerminal(state))
            {
                // Order Mode: a twin reaching Working/Accepted may now be changeable - re-check pending changes
                if (CopyMode == ModeOrder && (state == OrderState.Working || state == OrderState.Accepted || state == OrderState.PartFilled))
                {
                    bool isTwin;
                    lock (syncLock)
                    {
                        isTwin = twinByOrder.ContainsKey(o);
                    }
                    if (isTwin)
                        RequestReconcile();
                }
                return;
            }

            int quantity = o.Quantity;
            int filled = o.Filled;
            double avgFill = e.AverageFillPrice;
            string detail = e.Error.ToString();

            bool handled = false;
            lock (syncLock)
            {
                TrackedOrder t;
                MirrorTwin tw;
                if (trackedOrders.TryGetValue(o, out t))
                {
                    if (state == OrderState.Filled && t.MasterReceived != 0)
                        figures.AddDelay((received - t.MasterReceived) * 1000.0 / Stopwatch.Frequency);
                    HandleTerminalOrder(o, t, state, quantity, filled, avgFill, detail);
                    handled = true;
                }
                else if (twinByOrder.TryGetValue(o, out tw))
                {
                    HandleTwinTerminal(o, tw, state, quantity, filled, avgFill, detail);
                    handled = true;
                }
            }

            if (handled)
                UpdateStatusAsync();
        }

        // Only the copier's own orders
        private void LogFollowerOrderEvent(Order o, OrderEventArgs e)
        {
            string name = o.Name;
            if (name == null || !name.StartsWith(OrderNamePrefix, StringComparison.Ordinal)) return;
            string account = o.Account != null ? o.Account.Name : "?";      // must not throw: the order is handled after this
            LogDebug(account + " order " + ShortId(o.OrderId) + " " + e.OrderState + ": " + DescribeOrder(o) + ", filled " + o.Filled
                + (e.AverageFillPrice > 0 ? " @ " + Px(e.AverageFillPrice) : string.Empty) + ", error " + e.Error + " [" + name + "]");
        }

        // Inside syncLock. Slippage = ticks the follower's average fill was WORSE than the master fill
        // that triggered the copy (+ = worse, - = better). Buys: follower - master. Sells: master - follower.
        private void LogSlippage(TrackedOrder t, int qty, double avgFill)
        {
            System.Globalization.CultureInfo inv = System.Globalization.CultureInfo.InvariantCulture;
            string side = t.Direction > 0 ? "BUY" : "SELL";

            if (avgFill <= 0)
            {
                Log("FILL " + t.AccountName + " " + t.InstrumentName + " " + side + " " + qty
                    + " [" + t.Reason + "] - fill price unavailable");
                return;
            }

            string px = avgFill.ToString("0.#####", inv);

            if (!t.HasMasterPrice || t.TickSize <= 0)
            {
                Log("FILL " + t.AccountName + " " + t.InstrumentName + " " + side + " " + qty + " @ " + px
                    + " [" + t.Reason + " - no master fill to compare]");
                return;
            }

            double ticks = Math.Round(t.Direction * (avgFill - t.MasterPrice) / t.TickSize, 2);

            SlipStat st;
            if (!slipStats.TryGetValue(t.AccountName, out st))
            {
                st = new SlipStat();
                slipStats[t.AccountName] = st;
            }
            st.Count++;
            st.SumTicks += ticks;
            figures.AddSlippage(ticks);

            string verdict = ticks > 0 ? "worse" : (ticks < 0 ? "better" : "same");
            Log("SLIP " + t.AccountName + " " + t.InstrumentName + " " + side + " " + qty
                + ": follower " + px + " vs master " + t.MasterPrice.ToString("0.#####", inv)
                + " = " + ticks.ToString("+0.##;-0.##;0", inv) + " ticks (" + verdict + ")"
                + " | session avg " + (st.SumTicks / st.Count).ToString("+0.##;-0.##;0", inv)
                + " over " + st.Count + " fill" + (st.Count == 1 ? "" : "s"));
        }

        // Inside syncLock. Pure bookkeeping - all order values are passed in.
        private void HandleTerminalOrder(Order o, TrackedOrder t, OrderState state, int quantity, int filled, double avgFill, string detail)
        {
            trackedOrders.Remove(o);
            if (filled > 0)
                lastClose[t.Key] = DateTime.UtcNow;

            // Exits held back while this order was working may go out now. The pause lets the position catch up.
            if (CopyMode == ModeOrder)
                ScheduleReconcile(AfterMarketOrderMs);

            if (state == OrderState.Filled)
            {
                figures.AddFilled();
                LogSlippage(t, quantity, avgFill);
                return;
            }

            // Rejected / Cancelled: roll back the unfilled part of our intent
            int unfilled = Math.Max(0, quantity - filled);
            int cur;
            if (unfilled > 0 && commanded.TryGetValue(t.Key, out cur))
                commanded[t.Key] = cur - t.Direction * unfilled;

            figures.AddFailed();
            outOfSync = true;
            LogError("ORDER " + state + " on " + t.AccountName + " (" + unfilled + " unfilled, " + detail
                + "). Will retry on next master fill; RESET to force now. See Log tab for broker message.");
        }

        private static bool IsTerminal(OrderState s)
        {
            return s == OrderState.Filled || s == OrderState.Cancelled || s == OrderState.Rejected;
        }

        /// <summary>True for an order that is with the broker, or on its way there or back.</summary>
        internal static bool IsLive(OrderState s)
        {
            return !IsTerminal(s) && s != OrderState.Initialized;
        }

        // Returns true if any copier order is still working. Reconciles terminal orders whose events were missed.
        // Order state is read outside syncLock.
        private bool HasWorkingCopierOrders()
        {
            List<KeyValuePair<Order, TrackedOrder>> snapshot;
            lock (syncLock)
            {
                snapshot = trackedOrders.ToList();
            }

            bool working = false;
            foreach (KeyValuePair<Order, TrackedOrder> kv in snapshot)
            {
                OrderState s = kv.Key.OrderState;
                if (IsTerminal(s))
                {
                    int quantity = kv.Key.Quantity;
                    int filled = kv.Key.Filled;
                    double avgFill = kv.Key.AverageFillPrice;
                    lock (syncLock)
                    {
                        if (trackedOrders.ContainsKey(kv.Key))
                            HandleTerminalOrder(kv.Key, kv.Value, s, quantity, filled, avgFill, "reconciled");
                    }
                }
                else
                {
                    working = true;
                    if ((DateTime.Now - kv.Value.SubmitTime).TotalSeconds > StuckOrderSeconds)
                        LogWarning("WARNING: Copier order on " + kv.Value.AccountName + " still " + s
                            + " after " + StuckOrderSeconds + "s - check it manually in the Orders tab");
                }
            }
            return working;
        }
    }
}
