using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using NinjaTrader.Cbi;
using NinjaTrader.NinjaScript.AddOns.TradeCopier;

namespace TradeCopier.Tests
{
    internal static class EngineTests
    {
        // ---------------------------------------------------------------- Execution Mode

        public static void Exec_EntryAddPartialExitReversalFlat()
        {
            using (Bench b = new Bench())
            {
                b.Enable();
                b.Place(b.M, OrderAction.Buy, 2); b.Nets("entry", 2, 2);
                b.Place(b.M, OrderAction.Buy, 1); b.Nets("add", 3, 3);
                b.Place(b.M, OrderAction.Sell, 2); b.Nets("partial exit", 1, 1);
                b.Place(b.M, OrderAction.Sell, 4); b.Nets("reversal", -3, -3);
                b.Place(b.M, OrderAction.BuyToCover, 3); b.Nets("flat", 0, 0);
                b.Eq(5, b.F[0].Submits, "one order per move, reversal included");
                b.Eq(10, b.Engine.GetStatus().OrdersFilled, "filled count");
                b.True(b.F[0].AllOrders.All(o => o.Name == "TCA_COPY"), "order tag");
                b.True(!b.OutOfSync, "in sync");
            }
        }

        public static void Exec_MasterPartialFills()
        {
            using (Bench b = new Bench())
            {
                b.Enable();
                Order o = b.Place(b.M, OrderAction.Buy, 5, OrderType.Limit, 4990);
                b.Nets("resting master order copies nothing", 0, 0);
                b.Fill(o, 2); b.Nets("first partial", 2, 2);
                b.Fill(o, 3); b.Nets("rest", 5, 5);
            }
        }

        public static void Exec_BurstOfFillsEndsExact()
        {
            using (Bench b = new Bench(5))
            {
                b.Settings.MaxPositionPerAccount = 1000;
                b.Enable();
                Random r = new Random(7);
                for (int i = 0; i < 200; i++)
                    b.Place(b.M, r.Next(2) == 0 ? OrderAction.Buy : OrderAction.Sell, r.Next(1, 5), settle: false);
                b.Settle();
                int m = b.M.Net(b.Es);
                b.Nets("after 200 random fills", m, m, m, m, m);
                b.True(!b.OutOfSync, "in sync");
            }
        }

        public static void Exec_RepeatedExecutionEventCopiedOnce()
        {
            foreach (CopyGroupMode mode in new[] { CopyGroupMode.Execution, CopyGroupMode.Order })
                using (Bench b = new Bench(1))
                {
                    b.Settings.Mode = mode;
                    b.Enable();
                    b.Place(b.M, OrderAction.Buy, 1);
                    b.Market.Post(() => b.M.Raise(b.M.Executions.Single())); b.Settle();
                    b.Nets(mode + ": repeated event", 1);
                    // A wrong Master count would make this sell an ENTRY and leave the next one an exit
                    b.Place(b.M, OrderAction.Sell, 1); b.Nets(mode + ": flat", 0);
                    b.Place(b.M, OrderAction.SellShort, 1); b.Nets(mode + ": short", -1);
                    b.True(!b.Log.Contains("Long 2"), "Master counted twice");
                }
        }

        public static void Exec_AllInstrumentsCopied()
        {
            using (Bench b = new Bench(1))
            {
                b.Enable();
                Order o = b.M.CreateOrder(b.Nq, OrderAction.SellShort, OrderType.Market, OrderEntry.Manual, TimeInForce.Day, 2, 0, 0, "", "", DateTime.MaxValue, null);
                b.M.Submit(new[] { o });
                b.Place(b.M, OrderAction.Buy, 1);
                b.Eq(-2, b.F[0].Net(b.Nq), "NQ"); b.Eq(1, b.F[0].Net(b.Es), "ES");
            }
        }

        public static void Exec_MultiplierRoundsAwayFromZeroMinimumOne()
        {
            using (Bench b = new Bench(1))
            {
                b.Settings.UseQuantityMultiplier = true; b.Settings.QuantityMultiplier = 0.5;
                b.Enable();
                b.Place(b.M, OrderAction.Buy, 1); b.Nets("0.5 -> 1", 1);
                b.Place(b.M, OrderAction.Buy, 4); b.Nets("2.5 -> 3", 3);
                b.Place(b.M, OrderAction.Sell, 5); b.Nets("flat", 0);
            }
        }

        public static void Exec_CapAtMaxPosition()
        {
            using (Bench b = new Bench(1))
            {
                b.Settings.MaxPositionPerAccount = 3;
                b.Enable();
                b.Place(b.M, OrderAction.Buy, 8); b.Nets("capped", 3);
                b.Place(b.M, OrderAction.Sell, 16); b.Nets("reversed to the cap", -3);
            }
        }

        public static void Exec_BlocksOrderOverTwiceMax()
        {
            using (Bench b = new Bench(2))
            {
                b.Settings.MaxPositionPerAccount = 3;
                b.SetPosition(b.F[0], 9);
                b.Enable();
                b.Place(b.M, OrderAction.Buy, 1);
                b.Nets("first follower blocked, second copied", 9, 1);
                b.True(b.OutOfSync && b.Log.Contains("BLOCKED"), "blocked and flagged");
            }
        }

        public static void Exec_RejectFlagsThenCatchesUpOnNextFill()
        {
            using (Bench b = new Bench())
            {
                b.Enable();
                b.F[0].RejectNext = 1;
                b.Place(b.M, OrderAction.Buy, 1); b.Nets("one rejected", 0, 1);
                b.True(b.OutOfSync, "flagged"); b.Eq(1, b.Engine.GetStatus().OrdersFailed, "failed count");
                b.Place(b.M, OrderAction.Buy, 1); b.Nets("caught up", 2, 2);
                b.True(b.OutOfSync, "a failure flag stays until RESET");
                b.Reset(); b.True(!b.OutOfSync, "RESET clears it");
            }
        }

        public static void Exec_DisconnectedFollowerSkippedThenCatchesUp()
        {
            using (Bench b = new Bench())
            {
                b.Enable();
                b.F[1].Connection.Set(ConnectionStatus.Disconnected);
                b.Place(b.M, OrderAction.Buy, 1); b.Nets("skipped", 1, 0); b.True(b.OutOfSync, "flagged");
                b.F[1].Connection.Set(ConnectionStatus.Connected);
                b.Place(b.M, OrderAction.Buy, 1); b.Nets("caught up", 2, 2);
            }
        }

        public static void Exec_OrderInFlightIsFollowedAfterDisable()
        {
            using (Bench b = new Bench(1))
            {
                b.Enable();
                b.F[0].HoldMarketOrders = true;
                b.Place(b.M, OrderAction.Buy, 1);
                b.Disable();
                b.EnableRefused("still working");
                b.Fill(b.F[0].LiveOrders.Single());
                b.Eq(1, b.Engine.GetStatus().OrdersFilled, "fill counted after disable");
                b.Enable(); b.True(!b.OutOfSync, "in sync");
            }
        }

        public static void Exec_OffCopiesNothing()
        {
            using (Bench b = new Bench(1))
            {
                b.Enable(); b.Disable();
                b.Place(b.M, OrderAction.Buy, 1); b.Nets("off", 0);
            }
        }

        // ---------------------------------------------------------------- Order Mode

        private static Bench OrderBench(int followers = 2)
        {
            Bench b = new Bench(followers);
            b.Settings.Mode = CopyGroupMode.Order;
            return b;
        }

        public static void Order_AllTypesMirrored()
        {
            using (Bench b = OrderBench(1))
            {
                b.Enable();
                b.Place(b.M, OrderAction.Buy, 1, OrderType.Limit, 4990);
                b.Place(b.M, OrderAction.Buy, 1, OrderType.StopMarket, 0, 5010);
                b.Place(b.M, OrderAction.Buy, 1, OrderType.StopLimit, 5012, 5011);
                b.Place(b.M, OrderAction.Buy, 1, OrderType.MIT, 0, 4980);
                Order[] m = b.M.AllOrders.ToArray(), f = b.F[0].AllOrders.ToArray();
                b.Eq(4, f.Length, "twins");
                for (int i = 0; i < 4; i++)
                    b.True(f[i].OrderType == m[i].OrderType && f[i].LimitPrice == m[i].LimitPrice && f[i].StopPrice == m[i].StopPrice
                        && f[i].TimeInForce == m[i].TimeInForce && f[i].Name == "TCA_O_" + m[i].OrderId, "twin " + i + " matches");
                b.Place(b.M, OrderAction.Buy, 1); b.Nets("market", 1);
            }
        }

        public static void Order_ModifyAndCancel()
        {
            using (Bench b = OrderBench())
            {
                b.Enable();
                Order o = b.Place(b.M, OrderAction.Buy, 2, OrderType.Limit, 4990);
                Thread.Sleep(300);
                b.Modify(o, 3, 4985, 0);
                b.True(b.F.All(f => f.LiveOrders.Single().LimitPrice == 4985 && f.LiveOrders.Single().Quantity == 3), "modified");
                b.M.Cancel(new[] { o }); b.Settle();
                b.True(b.F.All(f => f.LiveOrders.Count == 0), "cancelled"); b.True(!b.OutOfSync, "in sync");
            }
        }

        public static void Order_TrailingStopIsThrottledAndEndsExact()
        {
            using (Bench b = OrderBench(1))
            {
                b.Enable();
                b.Place(b.M, OrderAction.Buy, 1);
                Order stop = b.Place(b.M, OrderAction.Sell, 1, OrderType.StopMarket, 0, 4990);
                for (int i = 1; i <= 40; i++) { b.Modify(stop, 1, 0, 4990 + i * 0.25, settle: false); Thread.Sleep(10); }
                b.Until(() => b.F[0].LiveOrders.Single().StopPrice == 5000, "last trail price", 2000);
                b.True(b.F[0].Changes < 10, "throttled, sent " + b.F[0].Changes);
            }
        }

        public static void Order_BracketHeldUntilFollowerFills_ThenOco()
        {
            using (Bench b = OrderBench(1))
            {
                b.Enable();
                Order entry = b.Place(b.M, OrderAction.Buy, 2, OrderType.Limit, 4990);
                b.Fill(entry);
                b.Place(b.M, OrderAction.Sell, 2, OrderType.StopMarket, 0, 4980, "brk");
                Order target = b.Place(b.M, OrderAction.Sell, 2, OrderType.Limit, 5010, 0, "brk");
                b.Eq(1, b.F[0].LiveOrders.Count, "only the entry is live"); b.Eq(2, b.Engine.GetStatus().TwinsHeld, "held exits");
                b.Fill(b.F[0].LiveOrders.Single());
                Order[] legs = b.F[0].LiveOrders.ToArray();
                b.Eq(2, legs.Length, "exits released"); b.True(legs[0].Oco != "" && legs[0].Oco == legs[1].Oco, "legs share an OCO id");
                b.Fill(legs.Single(x => x.OrderType == OrderType.Limit)); b.Fill(target);
                b.Nets("flat", 0); b.Eq(0, b.F[0].LiveOrders.Count, "stop cancelled by OCO"); b.True(!b.OutOfSync, "sibling cancel is expected");
            }
        }

        public static void Order_MasterTargetFillsFirst_FollowerKeepsBracket()
        {
            using (Bench b = OrderBench(1))
            {
                b.Enable();
                b.Place(b.M, OrderAction.Buy, 2);
                b.Place(b.M, OrderAction.Sell, 2, OrderType.StopMarket, 0, 4980, "brk");
                Order target = b.Place(b.M, OrderAction.Sell, 2, OrderType.Limit, 5010, 0, "brk");
                b.Fill(target);
                b.Nets("still long", 2); b.Eq(2, b.F[0].LiveOrders.Count, "bracket still protects it"); b.True(!b.OutOfSync, "not flagged");
                b.Fill(b.F[0].LiveOrders.Single(o => o.OrderType == OrderType.Limit));
                b.Nets("flat", 0); b.Eq(0, b.F[0].LiveOrders.Count, "stop gone"); b.True(!b.OutOfSync, "in sync");
            }
        }

        public static void Order_MasterCancelsBracketByHand_FollowerCancelsToo()
        {
            using (Bench b = OrderBench(1))
            {
                b.Enable();
                b.Place(b.M, OrderAction.Buy, 1);
                Order stop = b.Place(b.M, OrderAction.Sell, 1, OrderType.StopMarket, 0, 4980, "brk");
                b.Place(b.M, OrderAction.Sell, 1, OrderType.Limit, 5010, 0, "brk");
                b.M.Cancel(new[] { stop }); b.Settle();
                b.Eq(0, b.F[0].LiveOrders.Count, "bracket cancelled");
            }
        }

        public static void Order_OcoEntries_UnfilledPairIsStillCancelled()
        {
            using (Bench b = OrderBench(1))
            {
                b.Enable();
                Order buy = b.Place(b.M, OrderAction.Buy, 1, OrderType.Limit, 4990, 0, "ent");
                b.Place(b.M, OrderAction.SellShort, 1, OrderType.Limit, 5010, 0, "ent");
                b.Fill(buy);
                b.True(b.F[0].LiveOrders.All(o => o.OrderAction != OrderAction.SellShort), "no entry left on the wrong side");
            }
        }

        public static void Order_ReAdoptedBracketGetsUnusedOco()
        {
            using (Bench b = OrderBench(1))
            {
                b.Enable();
                b.Place(b.M, OrderAction.Buy, 1);
                b.Place(b.M, OrderAction.Sell, 1, OrderType.StopMarket, 0, 4980, "brk");
                b.Place(b.M, OrderAction.Sell, 1, OrderType.Limit, 5010, 0, "brk");
                b.Disable(); b.F[0].Cancel(b.F[0].LiveOrders); b.Settle(); b.Enable();
                Order[] legs = b.F[0].LiveOrders.ToArray();
                b.Eq(2, legs.Length, "bracket live again"); b.True(legs[0].Oco == legs[1].Oco, "legs share an id"); b.True(!b.OutOfSync, "in sync");
            }
        }

        public static void Order_NewLegJoinsRelinkedOco()
        {
            using (Bench b = OrderBench(1))
            {
                b.Enable();
                b.Place(b.M, OrderAction.Buy, 1);
                Order target = b.Place(b.M, OrderAction.Sell, 1, OrderType.Limit, 5010, 0, "brk");
                b.Disable();
                // Listed before the re-linked leg, so the order of adoption matters
                Order stop = b.Place(b.M, OrderAction.Sell, 1, OrderType.StopMarket, 0, 4980, "brk");
                lock (b.M.Orders) { b.M.Orders.Remove(stop); b.M.Orders.Insert(0, stop); }
                b.Enable();
                Order[] legs = b.F[0].LiveOrders.ToArray();
                b.Eq(2, legs.Length, "both legs live"); b.Eq(legs[0].Oco, legs[1].Oco, "shared OCO id");
            }
        }

        public static void Order_PartFilledTwinFollowsMasterPrice()
        {
            using (Bench b = OrderBench(1))
            {
                b.Enable();
                Order o = b.Place(b.M, OrderAction.Buy, 3, OrderType.Limit, 4990);
                Order twin = b.F[0].LiveOrders.Single();
                b.Fill(twin, 1); Thread.Sleep(300);
                b.Modify(o, 3, 4995, 0);
                b.Until(() => twin.LimitPrice == 4995, "price to follow", 1500); b.Eq(3, twin.Quantity, "quantity kept");
                b.Fill(twin); b.Nets("filled", 3); b.True(!b.OutOfSync, "in sync");
            }
        }

        public static void Order_PartFilledStopKeepsCoveringTheRest()
        {
            using (Bench b = OrderBench(1))
            {
                b.Enable();
                b.Place(b.M, OrderAction.Buy, 3);
                Order stop = b.Place(b.M, OrderAction.Sell, 3, OrderType.StopMarket, 0, 4980);
                Order twin = b.F[0].LiveOrders.Single();
                b.Fill(twin, 1); Thread.Sleep(300);
                b.Modify(stop, 3, 0, 4985);
                b.Until(() => twin.StopPrice == 4985, "stop to follow", 1500);
                Thread.Sleep(1500); b.Settle();
                b.Eq(3, twin.Quantity, "1 filled + 2 still held"); b.Fill(twin); b.Nets("flat", 0);
            }
        }

        public static void Order_RejectedChangeDoesNotLeaveAnExitBehind()
        {
            using (Bench b = OrderBench(1))
            {
                b.Enable();
                b.Place(b.M, OrderAction.Buy, 3);
                Order stop = b.Place(b.M, OrderAction.Sell, 3, OrderType.StopMarket, 0, 4980);
                Order twin = b.F[0].LiveOrders.Single();
                b.Fill(twin, 1); Thread.Sleep(300);
                b.F[0].RejectChanges = true;
                b.Modify(stop, 2, 0, 4980); Thread.Sleep(300); b.Settle();
                b.Eq(3, twin.Quantity, "change rejected");
                b.Fill(twin, 1); b.SetPosition(b.F[0], 0);
                b.True(!twin.Live, "nothing left working on a flat follower");
            }
        }

        public static void Order_MasterShrinksBelowFollowerFill_RestCancelled()
        {
            using (Bench b = OrderBench(1))
            {
                b.Enable();
                Order o = b.Place(b.M, OrderAction.Buy, 3, OrderType.Limit, 4990);
                b.Fill(b.F[0].LiveOrders.Single(), 2); Thread.Sleep(300);
                b.Modify(o, 1, 4990, 0); Thread.Sleep(400); b.Settle();
                b.Eq(0, b.F[0].LiveOrders.Count, "rest cancelled"); b.True(b.OutOfSync, "flagged, it holds 2 of 1");
            }
        }

        public static void Order_AdoptPartFilledEntryEndsLikeMaster()
        {
            foreach (int already in new[] { 2, 0 })
                using (Bench b = OrderBench(1))
                {
                    Order o = b.Place(b.M, OrderAction.Buy, 5, OrderType.Limit, 4990); b.Fill(o, 2);
                    if (already > 0) b.SetPosition(b.F[0], already);
                    b.Enable();
                    Order twin = b.F[0].LiveOrders.Single();
                    b.Eq(5 - already, twin.Quantity, "sends what the follower lacks"); b.Eq(0, b.F[0].Changes, "right from the start");
                    Thread.Sleep(300); b.Modify(o, 5, 4985, 0);
                    b.Until(() => twin.LimitPrice == 4985, "modify", 1500); b.Eq(5 - already, twin.Quantity, "quantity after a modify");
                    b.Disable(); b.Enable(); Thread.Sleep(300); b.Modify(o, 5, 4984, 0);
                    b.Until(() => twin.LimitPrice == 4984, "modify after re-link", 1500); b.Eq(5 - already, twin.Quantity, "quantity after a re-link");
                    b.Fill(o); b.Fill(twin); b.Nets("same as master", 5);
                }
        }

        public static void Order_AdoptTwoPartFilledEntriesEndsLikeMaster()
        {
            foreach (int already in new[] { 4, 2, 0 })
                using (Bench b = OrderBench(1))
                {
                    b.Settings.MaxPositionPerAccount = 50;
                    Order[] m = { b.Place(b.M, OrderAction.Buy, 5, OrderType.Limit, 4990), b.Place(b.M, OrderAction.Buy, 5, OrderType.Limit, 4985) };
                    foreach (Order o in m) b.Fill(o, 2);
                    if (already > 0) b.SetPosition(b.F[0], already);
                    b.Enable();
                    int[] sizes = b.F[0].LiveOrders.Select(o => o.Quantity).ToArray();
                    b.Eq(10 - already, sizes.Sum(), "sends only what is missing, holding " + already);
                    b.Fill(b.F[0].LiveOrders[0], 1);        // part-filled twins must survive a re-link unchanged
                    int changes = b.F[0].Changes;
                    b.Disable(); b.Enable(); Thread.Sleep(300); b.Settle();
                    b.Eq(string.Join(",", sizes), string.Join(",", b.F[0].LiveOrders.Select(o => o.Quantity)), "sizes after a re-link"); b.Eq(changes, b.F[0].Changes, "no needless changes");
                    foreach (Order o in m.Concat(b.F[0].LiveOrders)) b.Fill(o);
                    b.Nets("same as master", 10);
                }
        }

        public static void Order_FillWhileAdoptingIsNotDropped()
        {
            using (Bench b = OrderBench(1))
            {
                Order o = b.Place(b.M, OrderAction.Buy, 5, OrderType.Limit, 4990);
                b.OnLog = line =>
                {
                    if (!line.Contains("Copying ENABLED")) return;
                    b.OnLog = null;
                    b.Fill(o, 2, false);
                    b.Until(() => b.M.Net(b.Es) == 2, "fill");
                };
                b.Enable();
                b.Eq(5, b.F[0].LiveOrders.Single().Quantity, "whole order sent");
                b.Fill(o); b.Fill(b.F[0].LiveOrders.Single()); b.Nets("same as master", 5);
            }
        }

        public static void Order_RelinkAfterMasterWentFlatKeepsTwinSize()
        {
            using (Bench b = OrderBench(1))
            {
                b.Enable();
                Order o = b.Place(b.M, OrderAction.Buy, 5, OrderType.Limit, 4990);
                Order twin = b.F[0].LiveOrders.Single();
                b.Fill(o, 2); b.Fill(twin, 2);
                b.Place(b.M, OrderAction.Sell, 2); b.Nets("both flat", 0);
                b.Disable(); b.Enable(); Thread.Sleep(300); b.Settle();
                b.Eq(5, twin.Quantity, "order size");
                b.Fill(o); b.Fill(twin); b.Nets("same as master", 3);
            }
        }

        public static void Order_AdoptWaitsForMasterPositionToCatchUp()
        {
            using (Bench b = OrderBench(1))
            {
                Order o = b.Place(b.M, OrderAction.Buy, 5, OrderType.Limit, 4990);
                b.M.FillLagMs = 150;
                b.OnPrompt = () => { b.Fill(o, 2, false); b.Until(() => o.Filled == 2, "fill"); };
                b.Enable();
                b.Eq(5, b.F[0].LiveOrders.Single().Quantity, "whole order sent");
                b.Fill(o); b.Fill(b.F[0].LiveOrders.Single()); b.Nets("same as master", 5);
            }
        }

        // As after a restart or a mode change: a new engine, with the old one's orders still working
        private static void NewEngineInMode(Bench b, CopyGroupMode mode)
        {
            b.Engine.Dispose();
            b.Settings.Mode = mode;
            b.Engine = b.NewEngine(b.Settings);
        }

        // Order Mode's working copy is still on each follower, and copying is about to go on in Execution Mode
        private static Order LeaveCopiesThenSwitchToExecution(Bench b)
        {
            b.Enable();
            Order o = b.Place(b.M, OrderAction.Buy, 1, OrderType.Limit, 4990);
            NewEngineInMode(b, CopyGroupMode.Execution);
            return o;
        }

        public static void Exec_LeftoverCopiesCancelledAtEnable()
        {
            using (Bench b = OrderBench(2))
            {
                Order o = LeaveCopiesThenSwitchToExecution(b);
                b.Enable();
                b.True(b.Prompts.Any(p => p.Contains("Follower Orders Still Working")), "asked about the leftovers");
                b.Eq(0, b.F[0].LiveOrders.Count + b.F[1].LiveOrders.Count, "copies cancelled");
                b.Eq(1, b.M.LiveOrders.Count, "the Master's order is left alone");
                b.True(!b.OutOfSync, "in sync");
                b.Fill(o); b.Nets("copied once", 1, 1);
            }
        }

        public static void Exec_LeftoverCopiesLeftWorkingAreFlagged()
        {
            using (Bench b = OrderBench(2))
            {
                LeaveCopiesThenSwitchToExecution(b);
                b.Answers["Follower Orders Still Working"] = PromptAnswer.No;
                b.Enable();
                b.Eq(2, b.F[0].LiveOrders.Count + b.F[1].LiveOrders.Count, "copies left working");
                b.True(b.OutOfSync, "flagged");
                b.True(b.Log.Contains("NOT managed"), "logged");

                // What the prompt warns about: the market copy and the old limit both fill
                b.Fill(b.M.LiveOrders.Single());
                foreach (Account f in b.F) b.Fill(f.LiveOrders.Single());
                b.Nets("bigger than the Master", 2, 2);
            }
        }

        public static void Exec_LeftoverPromptCancelLeavesCopyingOff()
        {
            using (Bench b = OrderBench(2))
            {
                LeaveCopiesThenSwitchToExecution(b);
                b.Answers["Follower Orders Still Working"] = PromptAnswer.Cancel;
                b.Engine.ToggleCopying(b); b.Settle();
                b.True(!b.Engine.GetStatus().Copying && !b.Engine.GetStatus().Enabling, "copying stays off");
                b.Eq(2, b.F[0].LiveOrders.Count + b.F[1].LiveOrders.Count, "copies untouched");
                NewEngineInMode(b, CopyGroupMode.Order);
                b.Enable();
                b.True(b.Log.Contains("RE-LINK: 2"), "accounts were released, so Order Mode can re-link");
            }
        }

        public static void Order_RelinkWaitsForFollowerPositionToCatchUp()
        {
            using (Bench b = OrderBench(1))
            {
                Order o = b.Place(b.M, OrderAction.Buy, 5, OrderType.Limit, 4990);
                b.Fill(o, 2); b.SetPosition(b.F[0], 2);
                b.Enable();
                Order twin = b.F[0].LiveOrders.Single();
                b.Eq(3, twin.Quantity, "only the rest");
                b.Disable();
                b.Place(b.F[0], OrderAction.Buy, 1, OrderType.Limit, 4900, name: "TCA_O_gone");      // to get a prompt
                b.Answers["Orphan"] = PromptAnswer.No;
                b.F[0].FillLagMs = 150;
                b.OnPrompt = () => { b.Fill(twin, 1, false); b.Until(() => twin.Filled == 1, "fill"); };
                b.Enable(); Thread.Sleep(300); b.Settle();
                b.Eq(3, twin.Quantity, "order size");
                b.Fill(o); b.Fill(twin); b.Nets("same as master", 5);
            }
        }

        public static void Order_RelinkDoesNotSwapSizesBetweenOrders()
        {
            using (Bench b = OrderBench(1))
            {
                b.Settings.MaxPositionPerAccount = 50;
                Order first = b.Place(b.M, OrderAction.Buy, 5, OrderType.Limit, 4990), second = b.Place(b.M, OrderAction.Buy, 5, OrderType.Limit, 4985);
                b.Fill(first, 2); b.SetPosition(b.F[0], 2);
                b.Enable();
                b.Eq("3,5", string.Join(",", b.F[0].LiveOrders.Select(o => o.Quantity)), "adopted sizes");
                b.Disable(); b.Fill(second, 2); b.Enable(); Thread.Sleep(300); b.Settle();
                b.Eq(0, b.F[0].Changes, "changes");
                foreach (Order o in new[] { first, second }.Concat(b.F[0].LiveOrders)) b.Fill(o);
                b.Nets("same as master", 10);
            }
        }

        public static void Order_RelinkSkipsAnOrderTheFollowerNoLongerHas()
        {
            using (Bench b = OrderBench(2))
            {
                b.Settings.MaxPositionPerAccount = 50;
                b.Enable();
                Order first = b.Place(b.M, OrderAction.Buy, 5, OrderType.Limit, 4990);
                b.F[1].Cancel(new[] { b.F[1].LiveOrders[0] }); b.Settle();
                b.Disable();
                Order second = b.Place(b.M, OrderAction.Buy, 5, OrderType.Limit, 4985);
                b.Fill(first, 2); b.Fill(second, 2); b.SetPosition(b.F[1], 2);
                b.Enable();
                b.Eq(5, b.F[1].LiveOrders.Single().Quantity, "the order it does get makes up the shortfall");
            }
        }

        public static void Order_NonstopFillsWhileAdoptingAreFlagged()
        {
            using (Bench b = OrderBench(1))
            {
                b.Settings.MaxPositionPerAccount = 200;
                Order o = b.Place(b.M, OrderAction.Buy, 100, OrderType.Limit, 4990);
                b.M.FillLagMs = 60;
                b.OnPrompt = () => { for (int i = 0; i < 70; i++) b.Fill(o, 1, false); b.Until(() => o.Filled > 0, "fill"); };
                b.Enable();
                b.True(b.Log.Contains("kept filling"), "logged");
                b.True((bool)Bench.Private(b.Engine, "outOfSync"), "flagged for good, not only until positions match");
            }
        }

        public static void Order_CancelledWhileAdoptingIsCancelledOnFollower()
        {
            using (Bench b = OrderBench(1))
            {
                Order o = b.Place(b.M, OrderAction.Buy, 5, OrderType.Limit, 4990);
                b.OnLog = line => { if (line.Contains("Copying ENABLED")) { b.OnLog = null; b.M.Cancel(new[] { o }); b.Until(() => !o.Live, "cancel"); } };
                b.Enable();
                b.Eq(0, b.F[0].LiveOrders.Count, "live follower orders");
            }
        }

        public static void Order_MasterIncreaseWhileOffIsFollowedAfterRelink()
        {
            using (Bench b = OrderBench(1))
            {
                b.Enable();
                Order o = b.Place(b.M, OrderAction.Buy, 3, OrderType.Limit, 4990);
                b.Disable(); b.Fill(o, 2); b.Modify(o, 5, 4990, 0); b.Enable();
                Order twin = b.F[0].LiveOrders.Single();
                b.Until(() => twin.Quantity == 5, "twin to grow", 1500);
                b.Fill(o); b.Fill(twin); b.Nets("same as master", 5);
            }
        }

        public static void Order_RelinkedPartAdoptionFollowsMasterQuantity()
        {
            using (Bench b = OrderBench(1))
            {
                Order o = b.Place(b.M, OrderAction.Buy, 5, OrderType.Limit, 4990); b.Fill(o, 2); b.SetPosition(b.F[0], 2);
                b.Enable(); b.Disable(); b.Enable();
                Order twin = b.F[0].LiveOrders.Single();
                b.Modify(o, 4, 4990, 0); b.Until(() => twin.Quantity == 2, "master 4 = 2 held + 2", 1500);
                Thread.Sleep(300);
                b.Modify(o, 6, 4990, 0); b.Until(() => twin.Quantity == 4, "master 6 = 2 held + 4", 1500);
            }
        }

        public static void Order_PlacedWhileEnablingIsMirrored()
        {
            using (Bench b = OrderBench(1))
            {
                b.Place(b.F[0], OrderAction.Buy, 1, OrderType.Limit, 4990, name: "TCA_O_gone");
                b.OnPrompt = () => b.Place(b.M, OrderAction.Buy, 1, OrderType.Limit, 4985);
                b.Enable();
                b.Eq(4985.0, b.F[0].LiveOrders.Single().LimitPrice, "mirrored");
            }
        }

        public static void Order_DeclinedOrdersStayIgnoredWhenOneIsPlacedWhileEnabling()
        {
            using (Bench b = OrderBench(1))
            {
                b.Answers["Already Working"] = PromptAnswer.No;
                b.Place(b.M, OrderAction.Buy, 1, OrderType.Limit, 4990);
                b.OnPrompt = () => b.Place(b.M, OrderAction.Buy, 1, OrderType.Limit, 4985);
                b.Enable();
                b.Eq(4985.0, b.F[0].LiveOrders.Single().LimitPrice, "only the new one is mirrored");
            }
        }

        public static void Order_MasterFillsWhileEnablingIsFlagged()
        {
            using (Bench b = OrderBench(1))
            {
                b.Place(b.F[0], OrderAction.Buy, 1, OrderType.Limit, 4990, name: "TCA_O_gone");
                b.OnPrompt = () => b.SetPosition(b.M, 1);
                b.Enable();
                b.True(b.OutOfSync, "flagged");
            }
        }

        // Runs the action on another thread once the worker is waiting for fills to settle
        private static void WhileAdopting(Bench b, Action action)
        {
            b.Engine = b.NewEngine(b.Settings);
            int started = 0;
            b.Engine.StatusChanged += () =>
            {
                if (b.Engine.GetStatus().Enabling && Interlocked.Exchange(ref started, 1) == 0)
                    Task.Run(() => { Thread.Sleep(100); action(); });
            };
        }

        public static void Order_MasterExitWhileAdoptingIsNotCopiedAsAnEntry()
        {
            foreach (int held in new[] { 0, 2, 5 })
                using (Bench b = OrderBench(1))
                {
                    b.SetPosition(b.M, 3);
                    Order o = b.Place(b.M, OrderAction.Buy, 5, OrderType.Limit, 4990);
                    b.Fill(o, 2); b.SetPosition(b.F[0], held);
                    WhileAdopting(b, () => b.Place(b.M, OrderAction.Sell, 5, settle: false));
                    b.Enable();
                    b.Eq(0, b.M.Net(b.Es), "master"); b.Nets("flat like the master, held " + held, 0);
                    b.Fill(o); b.Fill(b.F[0].LiveOrders.Single()); b.Nets("same as master", 3);
                }
        }

        public static void Order_MasterEntryWhileAdoptingIsNotCountedTwice()
        {
            foreach (int held in new[] { 0, 2 })
                using (Bench b = OrderBench(1))
                {
                    b.Settings.MaxPositionPerAccount = 50;
                    Order o = b.Place(b.M, OrderAction.Buy, 5, OrderType.Limit, 4990);
                    b.Fill(o, 2); b.SetPosition(b.F[0], held);
                    WhileAdopting(b, () => b.Place(b.M, OrderAction.Buy, 3, settle: false));
                    b.Enable();
                    b.Fill(o); b.Fill(b.F[0].LiveOrders.Single()); b.Nets("same as master, held " + held, 8);
                }
        }

        public static void Order_RoundTripWhileAdoptingIsClassedInOrder()
        {
            using (Bench b = OrderBench(1))
            {
                Order o = b.Place(b.M, OrderAction.Buy, 5, OrderType.Limit, 4990);
                b.Fill(o, 2);
                WhileAdopting(b, () => { b.Place(b.M, OrderAction.Buy, 3, settle: false); b.Place(b.M, OrderAction.Sell, 3, settle: false); });
                b.Enable();
                b.True(b.Log.Contains("ENTRY (master Long 2)\n") && b.Log.Contains("EXIT (master Long 5)"), "buy is an entry, sell is an exit");
            }
        }

        public static void Order_MasterExitDuringResetIsNotCopiedAsAnEntry()
        {
            using (Bench b = OrderBench(1))
            {
                b.SetPosition(b.M, 5); b.Enable();
                Order left = b.Place(b.F[0], OrderAction.Buy, 1, OrderType.Limit, 4980, name: "TCA_O_gone");
                b.F[0].IgnoreCancels = true;
                b.Engine.Reset(b);
                b.Until(() => b.F[0].Cancels > 0, "cancel");
                Order exit = b.Place(b.M, OrderAction.Sell, 5, settle: false);
                b.Until(() => b.M.Net(b.Es) == 0, "the exit");
                b.Market.Post(() => b.Market.DoCancel(left));
                b.Until(() => b.Log.Contains("order(s) submitted ===") || b.Log.Contains("RESET aborted"), "RESET to end"); b.Settle();
                b.Nets("flat like the master", 0);
            }
        }

        public static void Order_IgnoredOrderChangedDuringResetIsNotCountedAgain()
        {
            using (Bench b = OrderBench(1))
            {
                Order ignored = b.Place(b.M, OrderAction.Buy, 5, OrderType.Limit, 4990);
                b.Answers["Already Working"] = PromptAnswer.No;
                b.Enable();
                b.Fill(ignored, 2);
                Order left = b.Place(b.F[0], OrderAction.Buy, 1, OrderType.Limit, 4980, name: "TCA_O_gone");
                b.F[0].IgnoreCancels = true;
                b.Engine.Reset(b);
                b.Until(() => b.F[0].Cancels > 0, "cancel");
                // NinjaTrader may report a part-filled order as Accepted again when it is changed
                b.Market.Post(() => b.M.Raise(ignored, OrderState.Accepted));
                b.Until(() => b.Market.Idle, "the event");
                b.Market.Post(() => b.Market.DoCancel(left));
                b.Until(() => b.Log.Contains("order(s) submitted ===") || b.Log.Contains("RESET aborted"), "RESET to end"); b.Settle();
                b.Nets("synced", 2);
                b.SetPosition(b.F[0], 0);       // the follower is already out
                b.Place(b.M, OrderAction.Sell, 2);
                b.Nets("the master's exit opens nothing", 0);
            }
        }

        public static void Order_TurnedOffWhileOrphansAreCancelled()
        {
            using (Bench b = OrderBench(1))
            {
                b.Place(b.M, OrderAction.Buy, 1, OrderType.Limit, 4990);
                Order orphan = b.Place(b.F[0], OrderAction.Buy, 1, OrderType.Limit, 4985, name: "TCA_O_gone");
                b.F[0].IgnoreCancels = true;
                b.Engine = b.NewEngine(b.Settings); b.Engine.ToggleCopying(b);
                b.Until(() => b.F[0].Cancels > 0, "cancel");
                b.Engine.ToggleCopying(b);
                b.Market.Post(() => b.Market.DoCancel(orphan)); b.Settle(300);
                b.True(!b.Engine.GetStatus().Copying && !b.Engine.IsLocked, "stays off"); b.Eq(0, b.F[0].LiveOrders.Count, "nothing sent");
            }
        }

        public static void Order_OrphanThatFillsWhileAdoptingIsCounted()
        {
            using (Bench b = OrderBench(1))
            {
                Order o = b.Place(b.M, OrderAction.Buy, 5, OrderType.Limit, 4990);
                b.Fill(o, 2);
                Order orphan = b.Place(b.F[0], OrderAction.Buy, 1, OrderType.Limit, 4985, name: "TCA_O_gone");
                b.F[0].IgnoreCancels = true; b.F[0].FillLagMs = 150;
                Task.Run(() => { b.Until(() => b.F[0].Cancels > 0, "cancel"); b.Fill(orphan, 1, false); });
                b.Enable();
                b.Fill(o); b.Fill(b.F[0].LiveOrders.Single()); b.Nets("same as master", 5);
            }
        }

        // ---------------------------------------------------------------- Late entries: the Master is out before the Follower is in

        public static void Late_FastRoundTripClosesFollower()
        {
            foreach (bool isLong in new[] { true, false })
                foreach (int lag in new[] { 0, 150 })
                    using (Bench b = OrderBench(1))
                    {
                        b.Settings.UseQuantityMultiplier = true; b.Settings.QuantityMultiplier = 2;
                        b.Enable();
                        b.F[0].HoldMarketOrders = true; b.F[0].FillLagMs = lag;
                        b.Place(b.M, isLong ? OrderAction.Buy : OrderAction.SellShort, 2); b.Place(b.M, isLong ? OrderAction.Sell : OrderAction.BuyToCover, 2);
                        Order entry = b.F[0].LiveOrders.Single();
                        b.F[0].HoldMarketOrders = false; b.Fill(entry); b.Settle(1300);
                        b.Nets("flat like the master", 0); b.Eq(2, b.F[0].Submits, "one entry, one close"); b.True(!b.OutOfSync, "in sync");
                    }
        }

        public static void Late_RoundTripBeforeThePositionShows()
        {
            using (Bench b = OrderBench(1))
            {
                b.Enable();
                b.F[0].FillLagMs = 300;
                b.Place(b.M, OrderAction.Buy, 2, settle: false);
                b.Until(() => b.F[0].AllOrders.Any(o => o.Filled == 2), "entry to fill, position not showing yet");
                b.M.Market = new FakeMarket();      // the Master's exit does not wait behind the lag
                b.Place(b.M, OrderAction.Sell, 2, settle: false); b.Settle(1300);
                b.Nets("flat like the master", 0); b.Eq(2, b.F[0].Submits, "one entry, one close");
                b.M.Market.Dispose();
            }
        }

        public static void Late_LimitEntryFillsAfterMasterTarget()
        {
            using (Bench b = OrderBench(1))
            {
                b.Enable();
                b.Fill(b.Place(b.M, OrderAction.Buy, 2, OrderType.Limit, 4990));
                b.Place(b.M, OrderAction.Sell, 2, OrderType.StopMarket, 0, 4980, "brk");
                b.Fill(b.Place(b.M, OrderAction.Sell, 2, OrderType.Limit, 5010, 0, "brk"));
                Order entry = b.F[0].LiveOrders.Single();
                b.Settle(1300); b.True(entry.Live, "the entry is left alone");
                b.Fill(entry); b.Settle(1300);
                b.Nets("flat like the master", 0); b.Eq(0, b.F[0].LiveOrders.Count, "nothing left working"); b.Eq(2, b.F[0].Submits, "one close");
            }
        }

        public static void Late_EntryThatWaitedFillsBeforeThePositionShows()
        {
            foreach (bool isLong in new[] { true, false })
                using (Bench b = OrderBench(1))
                {
                    b.Enable();
                    b.Fill(b.Place(b.M, isLong ? OrderAction.Buy : OrderAction.SellShort, 1, OrderType.Limit, isLong ? 4990 : 5010));
                    b.Place(b.M, isLong ? OrderAction.Sell : OrderAction.BuyToCover, 1);
                    Order entry = b.F[0].LiveOrders.Single();
                    b.Settle(1300);             // long enough for nothing to have looked at the close that is due
                    b.F[0].FillLagMs = 150;     // the order shows filled before the position does
                    b.Fill(entry); b.Settle(1300);
                    b.Nets("flat like the master, long " + isLong, 0); b.Eq(2, b.F[0].Submits, "one entry, one close");
                }
        }

        public static void Late_RestOfPartFilledEntryIsClosed()
        {
            using (Bench b = OrderBench(1))
            {
                b.Enable();
                b.Fill(b.Place(b.M, OrderAction.Buy, 5, OrderType.Limit, 4990));
                Order entry = b.F[0].LiveOrders.Single();
                b.Fill(entry, 2);
                b.Place(b.M, OrderAction.Sell, 5); b.Nets("what it held is sold", 0);
                b.Fill(entry, 1); b.Settle(1300); b.Nets("next part closed", 0);
                b.Fill(entry); b.Settle(1300); b.Nets("rest closed", 0);
            }
        }

        public static void Late_RestIsClosedAfterItsBracketEnded()
        {
            foreach (bool byHand in new[] { false, true })
                using (Bench b = OrderBench(1))
                {
                    b.Enable();
                    b.Fill(b.Place(b.M, OrderAction.Buy, 5, OrderType.Limit, 4990));
                    Order entry = b.F[0].LiveOrders.Single(); b.Fill(entry, 2);
                    b.Place(b.M, OrderAction.Sell, 5, OrderType.StopMarket, 0, 4980, "brk");
                    b.Fill(b.Place(b.M, OrderAction.Sell, 5, OrderType.Limit, 5010, 0, "brk"));
                    b.Eq(3, b.F[0].LiveOrders.Count, "entry and bracket");
                    if (byHand) b.SetPosition(b.F[0], 0);
                    else b.Fill(b.F[0].LiveOrders.Single(o => o.OrderType == OrderType.StopMarket));
                    b.Settle(1300); b.Nets("out of the first part", 0); b.True(entry.Live, "entry still working");
                    b.Fill(entry); b.Settle(1300);
                    b.Nets("rest closed, by hand " + byHand, 0); b.Eq(0, b.F[0].LiveOrders.Count, "nothing left working");
                }
        }

        public static void Late_ScaleOutThenLateEntry()
        {
            using (Bench b = OrderBench(1))
            {
                b.Enable();
                b.Fill(b.Place(b.M, OrderAction.Buy, 3, OrderType.Limit, 4990));
                Order entry = b.F[0].LiveOrders.Single();
                b.Place(b.M, OrderAction.Sell, 1);
                b.Fill(entry); b.Settle(1300); b.Nets("only what the master sold", 2);
                b.Place(b.M, OrderAction.Sell, 2); b.Settle(1300); b.Nets("flat", 0);
            }
        }

        public static void Late_MasterBackInKeepsTheNewEntry()
        {
            foreach (bool lateFirst in new[] { true, false })
                using (Bench b = OrderBench(1))
                {
                    b.Enable();
                    b.F[0].HoldMarketOrders = true;
                    b.Place(b.M, OrderAction.Buy, 3); b.Place(b.M, OrderAction.Sell, 3); b.Place(b.M, OrderAction.Buy, 3);
                    Order[] two = b.F[0].LiveOrders.ToArray(); b.Eq(2, two.Length, "both entries wait");
                    b.F[0].HoldMarketOrders = false;
                    b.Fill(two[lateFirst ? 0 : 1]); b.Settle(1300); b.Nets("as the master", 3);
                    b.Fill(two[lateFirst ? 1 : 0]); b.Settle(1300); b.Nets("still as the master", 3);
                }
        }

        public static void Late_OtherWorkingEntryIsNotClosed()
        {
            foreach (bool followerFirst in new[] { true, false })
                using (Bench b = OrderBench(1))
                {
                    b.Enable();
                    Order a = b.Place(b.M, OrderAction.Buy, 3, OrderType.Limit, 4990);
                    b.F[0].Cancel(b.F[0].LiveOrders); b.Settle();
                    Order rest = b.Place(b.M, OrderAction.Buy, 2, OrderType.Limit, 4980);
                    Order twin = b.F[0].LiveOrders.Single();
                    b.Fill(a); b.Place(b.M, OrderAction.Sell, 3);
                    b.Fill(followerFirst ? twin : rest); b.Settle(1300);
                    b.Fill(followerFirst ? rest : twin); b.Settle(1300);
                    b.Nets("kept", 2); b.Eq(2, b.F[0].Submits, "no close sent");
                }
        }

        public static void Late_ClosedByHandIsNotSoldAgain()
        {
            using (Bench b = OrderBench(1))
            {
                b.Enable();
                b.Fill(b.Place(b.M, OrderAction.Buy, 2, OrderType.Limit, 4990)); b.Place(b.M, OrderAction.Sell, 2);
                b.F[0].Cancel(b.F[0].LiveOrders); b.Settle(1300);
                b.SetPosition(b.F[0], 2); b.Settle(1300);
                b.Nets("the trader's own position is left alone", 2); b.Eq(1, b.F[0].Submits, "no close sent");
            }
        }

        public static void Late_RejectedCloseIsFlaggedNotRepeated()
        {
            using (Bench b = OrderBench(1))
            {
                b.Enable();
                b.Fill(b.Place(b.M, OrderAction.Buy, 2, OrderType.Limit, 4990)); b.Place(b.M, OrderAction.Sell, 2);
                b.F[0].RejectNext = 1;
                b.Fill(b.F[0].LiveOrders.Single()); b.Settle(1300);
                b.Eq(2, b.F[0].Submits, "tried once"); b.True(b.OutOfSync, "flagged");
            }
        }

        public static void Late_AutoCorrectDoesNotCloseTwice()
        {
            using (Bench b = AutoBench())
            {
                b.Settings.Mode = CopyGroupMode.Order; b.Enable();
                b.Fill(b.Place(b.M, OrderAction.Buy, 2, OrderType.Limit, 4990)); b.Place(b.M, OrderAction.Sell, 2);
                b.Fill(b.F[0].LiveOrders.Single()); Thread.Sleep(7000); b.Settle();
                b.Nets("flat", 0); b.Eq(2, b.F[0].Submits, "one close"); b.True(!b.OutOfSync, "in sync");
            }
        }

        public static void Order_ExitCappedToFollowerPosition()
        {
            using (Bench b = OrderBench(1))
            {
                b.Enable();
                Order entry = b.Place(b.M, OrderAction.Buy, 3, OrderType.Limit, 4990);
                b.Fill(entry);
                b.Place(b.M, OrderAction.Sell, 3, OrderType.StopMarket, 0, 4980);
                Order twin = b.F[0].LiveOrders.Single();
                b.Fill(twin, 1);
                Order stop = b.F[0].LiveOrders.Single(o => o != twin);
                b.Eq(1, stop.Quantity, "stop covers the partial fill");
                Thread.Sleep(300); b.Fill(twin);
                b.Until(() => stop.Quantity == 3, "stop grows with the position");
            }
        }

        public static void Order_ExitPulledWhenFollowerGoesFlat_AndRebuiltWithNewOco()
        {
            using (Bench b = OrderBench(1))
            {
                b.Enable();
                b.Place(b.M, OrderAction.Buy, 1);
                b.Place(b.M, OrderAction.Sell, 1, OrderType.StopMarket, 0, 4980, "x");
                string firstOco = b.F[0].LiveOrders.Single().Oco;
                b.SetPosition(b.F[0], 0);
                b.Eq(0, b.F[0].LiveOrders.Count, "exit pulled"); b.Eq(1, b.Engine.GetStatus().TwinsHeld, "held again");
                b.SetPosition(b.F[0], 1);
                Order again = b.F[0].LiveOrders.SingleOrDefault();
                b.True(again != null && again.Oco != firstOco, "rebuilt with an unused OCO id"); b.True(!b.OutOfSync, "in sync");
            }
        }

        public static void Order_RejectedTwinFlagsAndIsNotRetried()
        {
            using (Bench b = OrderBench())
            {
                b.Enable();
                b.F[0].RejectNext = 1;
                b.Place(b.M, OrderAction.Buy, 1, OrderType.Limit, 4990);
                b.True(b.OutOfSync, "flagged"); b.Eq(1, b.F[0].Submits, "not retried"); b.Eq(1, b.F[1].LiveOrders.Count, "other follower unaffected");
            }
        }

        public static void Order_FollowerCancelledByHandFlags()
        {
            using (Bench b = OrderBench(1))
            {
                b.Enable();
                b.Place(b.M, OrderAction.Buy, 1, OrderType.Limit, 4990);
                b.F[0].Cancel(new[] { b.F[0].LiveOrders.Single() }); b.Settle();
                b.True(b.OutOfSync, "flagged");
            }
        }

        public static void Order_ResetRebuildsLostExit()
        {
            using (Bench b = OrderBench(1))
            {
                b.Enable();
                b.Place(b.M, OrderAction.Buy, 1);
                b.F[0].RejectNext = 1;
                b.Place(b.M, OrderAction.Sell, 1, OrderType.StopMarket, 0, 4980);
                b.True(b.OutOfSync && b.F[0].LiveOrders.Count == 0, "exit lost");
                b.Reset();
                b.Eq(1, b.F[0].LiveOrders.Count, "exit rebuilt"); b.True(!b.OutOfSync, "cleared"); b.Nets("position untouched", 1);
            }
        }

        public static void Order_ResetRefusedWhileTwinsWorkAndPositionsDiffer()
        {
            using (Bench b = OrderBench(1))
            {
                b.Enable();
                b.Place(b.M, OrderAction.Buy, 1, OrderType.Limit, 4990);
                b.SetPosition(b.F[0], 2);
                int before = b.F[0].Submits;
                b.Reset();
                b.True(b.Warnings.Any(w => w.Contains("RESET is refused")), "refused"); b.Eq(before, b.F[0].Submits, "nothing sent");
                b.True(b.Engine.IsLocked, "still copying"); b.Disable(); b.True(!b.Engine.IsLocked, "a refused RESET leaves no hold");
            }
        }

        public static void Order_FractionalMultiplierRefused()
        {
            using (Bench b = OrderBench(1))
            {
                b.Settings.UseQuantityMultiplier = true; b.Settings.QuantityMultiplier = 1.5;
                b.EnableRefused("WHOLE-NUMBER");
            }
        }

        public static void Order_MultiplierAndCap()
        {
            using (Bench b = OrderBench(1))
            {
                b.Settings.UseQuantityMultiplier = true; b.Settings.QuantityMultiplier = 2; b.Settings.MaxPositionPerAccount = 5;
                b.Enable();
                b.Place(b.M, OrderAction.Buy, 2); b.Nets("x2", 4);
                b.Place(b.M, OrderAction.Buy, 2); b.Nets("capped", 5);
                b.Place(b.M, OrderAction.Buy, 6, OrderType.Limit, 4990);
                b.True(b.OutOfSync && b.Log.Contains("exceeds 2 x Max Position"), "12 > 10 is blocked");
            }
        }

        public static void Order_DisableThenEnableRelinks()
        {
            using (Bench b = OrderBench())
            {
                b.Enable();
                Order o = b.Place(b.M, OrderAction.Buy, 1, OrderType.Limit, 4990);
                b.Disable();
                b.True(b.F.All(f => f.LiveOrders.Count == 1), "twins stay active"); b.True(b.Warnings.Any(w => w.Contains("still ACTIVE")), "warned");
                b.Enable();
                b.Eq(1, b.F[0].Submits, "not duplicated");
                b.M.Cancel(new[] { o }); b.Settle();
                b.True(b.F.All(f => f.LiveOrders.Count == 0), "managed again");
            }
        }

        public static void Order_AdoptYes()
        {
            using (Bench b = OrderBench(1))
            {
                b.Place(b.M, OrderAction.Buy, 1, OrderType.Limit, 4990);
                b.Enable();
                b.True(b.Prompts.Any(p => p.Contains("Already Working")), "asked"); b.Eq(1, b.F[0].LiveOrders.Count, "adopted");
            }
        }

        public static void Order_AdoptNoStaysIgnored()
        {
            using (Bench b = OrderBench(1))
            {
                b.Answers["Already Working"] = PromptAnswer.No;
                Order o = b.Place(b.M, OrderAction.Buy, 1, OrderType.Limit, 4990);
                b.Enable(); b.Modify(o, 2, 4980, 0);
                b.Eq(0, b.F[0].Submits, "ignored");
            }
        }

        public static void Order_OrphanCancelledOrKept()
        {
            foreach (bool cancel in new[] { true, false })
                using (Bench b = OrderBench(1))
                {
                    b.Answers["Orphan"] = cancel ? PromptAnswer.Yes : PromptAnswer.No;
                    b.Place(b.F[0], OrderAction.Buy, 1, OrderType.Limit, 4990, name: "TCA_O_gone");
                    b.Enable();
                    b.Eq(cancel ? 0 : 1, b.F[0].LiveOrders.Count, "orphan"); b.Eq(!cancel, b.OutOfSync, "flag");
                }
        }

        // ---------------------------------------------------------------- Enabling: changes from V5

        public static void Enable_MissingAccountRefused()
        {
            using (Bench b = new Bench(1))
            {
                b.Settings.FollowerAccounts.Add("nowhere");
                b.EnableRefused("nowhere"); b.True(!b.Engine.IsLocked, "unlocked");
            }
        }

        public static void Enable_AccountsLookedUpLate()
        {
            using (Bench b = new Bench(1))
            {
                b.Settings.FollowerAccounts = b.Settings.FollowerAccounts.Concat(new[] { b.F[0].Name.Replace("F1", "Late") }).ToList();
                b.EnableRefused("Late");
                b.F.Add(b.AddAccount("Late"));
                b.Enable(); b.Place(b.M, OrderAction.Buy, 1); b.Nets("late account copied", 1, 1);
            }
        }

        public static void Enable_MasterDisconnectedRefused()
        {
            using (Bench b = new Bench(1)) { b.M.Connection.Set(ConnectionStatus.Disconnected); b.EnableRefused("not connected"); }
        }

        public static void Enable_NoMasterOrFollowersRefused()
        {
            using (Bench b = new Bench(1)) { b.Settings.MasterAccount = ""; b.EnableRefused("No master"); }
            using (Bench b = new Bench(1)) { b.Settings.FollowerAccounts.Clear(); b.EnableRefused("No valid follower"); }
        }

        public static void Enable_OutOfRangeSettingRefused()
        {
            using (Bench b = new Bench(1)) { b.Settings.MaxPositionPerAccount = 0; b.EnableRefused("Max position"); }
            using (Bench b = new Bench(1)) { b.Settings.QuantityMultiplier = double.NaN; b.EnableRefused("multiplier"); }
        }

        public static void Enable_V5OrdersRefusedOnMasterOrFollower()
        {
            foreach (bool onMaster in new[] { true, false })
                using (Bench b = new Bench(1))
                {
                    Account a = onMaster ? b.M : b.F[0];
                    Order o = b.Place(a, OrderAction.Buy, 1, OrderType.Limit, 4990, name: "TCv5_O_1");
                    b.EnableRefused(a.Name);
                    a.Cancel(new[] { o }); b.Settle(); b.Enable();
                }
        }

        public static void Enable_SharedAccountRefusedForEnableAndReset()
        {
            using (Bench b = new Bench(2))
            {
                CopyGroupSettings other = b.Settings.Clone();
                b.Settings.FollowerAccounts = new[] { b.F[0].Name }.ToList();
                b.Enable();
                other.MasterAccount = b.F[1].Name; other.FollowerAccounts = new[] { b.F[0].Name }.ToList();
                CopyEngine e2 = b.NewEngine(other);
                e2.ToggleCopying(b);
                b.True(!e2.GetStatus().Copying && b.Warnings.Last().Contains(b.F[0].Name), "enable refused, naming the account");
                e2.Reset(b);
                b.True(b.Warnings.Last().Contains("RESET is refused") && !e2.IsLocked, "RESET refused");
                b.Disable(); e2.ToggleCopying(b); b.Settle();
                b.True(e2.GetStatus().Copying, "allowed once the first group is off");
            }
        }

        public static void Enable_TwoGroupsAtOnce()
        {
            using (Bench b = new Bench(2))
            {
                Account m2 = b.AddAccount("M2");
                CopyGroupSettings other = b.Settings.Clone();
                b.Settings.FollowerAccounts = new[] { b.F[0].Name }.ToList();
                other.MasterAccount = m2.Name; other.FollowerAccounts = new[] { b.F[1].Name }.ToList();
                b.Enable(); CopyEngine e2 = b.NewEngine(other); e2.ToggleCopying(b); b.Settle();
                b.Place(b.M, OrderAction.Buy, 1); b.Place(m2, OrderAction.SellShort, 2);
                b.Nets("each follows its own master", 1, -2);
            }
        }

        public static void Enable_OutOfSyncNoReleasesAccounts()
        {
            using (Bench b = new Bench(1))
            {
                b.Answers["Out Of Sync"] = PromptAnswer.No;
                b.SetPosition(b.F[0], 1);
                b.Engine = b.NewEngine(b.Settings); b.Engine.ToggleCopying(b); b.Settle();
                b.True(!b.Engine.IsLocked, "still off");
                CopyEngine e2 = b.NewEngine(b.Settings); b.Answers.Clear(); e2.ToggleCopying(b); b.Settle();
                b.True(e2.GetStatus().Copying, "accounts were released");
            }
        }

        public static void Enable_ErrorInPromptReleasesAccounts()
        {
            using (Bench b = new Bench(1))
            {
                b.SetPosition(b.F[0], 1);
                b.Engine = b.NewEngine(b.Settings);
                b.OnPrompt = () => { throw new InvalidOperationException("window closed"); };
                try { b.Engine.ToggleCopying(b); b.True(false, "the error should reach the caller"); }
                catch (InvalidOperationException) { }
                CopyEngine e2 = b.NewEngine(b.Settings); e2.ToggleCopying(b); b.Settle();
                b.True(e2.GetStatus().Copying, "another group can use the accounts");
            }
        }

        public static void Settings_LockedWhileCopying()
        {
            using (Bench b = new Bench(1))
            {
                b.Enable(); b.True(!b.Engine.TrySetSettings(b.Settings), "locked");
                b.Disable(); b.True(b.Engine.TrySetSettings(b.Settings), "unlocked");
            }
        }

        // ---------------------------------------------------------------- Master disconnect

        public static void MasterDisconnect_FlagsWithoutOrdersUntilReset()
        {
            using (Bench b = new Bench())
            {
                b.Enable(); b.Place(b.M, OrderAction.Buy, 1);
                int sent = b.F.Sum(f => f.Submits + f.Changes + f.Cancels);
                b.M.Connection.Set(ConnectionStatus.ConnectionLost); b.M.Connection.Set(ConnectionStatus.Disconnected); b.Settle();
                b.True(b.OutOfSync && b.Engine.GetStatus().Copying, "flagged, still on");
                b.M.Connection.Set(ConnectionStatus.Connected); b.Settle();
                b.True(b.OutOfSync, "flag stays after reconnecting");
                b.Eq(1, b.Log.Split('\n').Count(l => l.Contains("disconnected - copying")), "one warning per drop");
                b.Eq(sent, b.F.Sum(f => f.Submits + f.Changes + f.Cancels), "no orders");
                b.Reset(); b.True(!b.OutOfSync, "RESET clears it");
            }
        }

        public static void MasterDisconnect_BlipIsStillSeen()
        {
            using (Bench b = new Bench(1))
            {
                b.Enable();
                b.M.Connection.Set(ConnectionStatus.ConnectionLost); b.M.Connection.Set(ConnectionStatus.Connected); b.Settle();
                b.True(b.OutOfSync, "flagged");
            }
        }

        public static void MasterDisconnect_OtherConnectionsIgnored()
        {
            using (Bench b = new Bench(1)) { b.Enable(); b.F[0].Connection.Set(ConnectionStatus.Disconnected); b.Settle(); b.True(!b.OutOfSync, "not flagged"); }
        }

        // ---------------------------------------------------------------- RESET

        public static void Reset_SyncsWithCopyingOff()
        {
            using (Bench b = new Bench(3))
            {
                b.SetPosition(b.M, 2); b.SetPosition(b.F[1], -1); b.SetPosition(b.F[2], 5);
                b.Engine = b.NewEngine(b.Settings); b.Reset();
                b.Nets("synced", 2, 2, 2); b.True(!b.Engine.IsLocked, "hold released");
                b.True(b.F[0].AllOrders.Single().Name == "TCA_SYNC", "tag");
            }
        }

        public static void Reset_CancelledPromptSendsNothing()
        {
            using (Bench b = new Bench(1))
            {
                b.SetPosition(b.F[0], 1); b.Answers["Confirm Position Sync"] = PromptAnswer.No;
                b.Engine = b.NewEngine(b.Settings); b.Reset();
                b.Eq(0, b.F[0].Submits, "sent"); b.True(!b.Engine.IsLocked, "unlocked");
            }
        }

        public static void Reset_CancelsStopsBeforeFlattening()
        {
            using (Bench b = new Bench(1))
            {
                b.SetPosition(b.F[0], 1);
                b.Place(b.F[0], OrderAction.Sell, 1, OrderType.StopMarket, 0, 4980, name: "Stop1");
                b.Engine = b.NewEngine(b.Settings); b.Reset();
                b.Nets("flat", 0); b.Eq(0, b.F[0].LiveOrders.Count, "stop cancelled first");
            }
        }

        public static void Reset_AbortsIfAStopAppearsBeforeReversing()
        {
            using (Bench b = new Bench(1))
            {
                b.SetPosition(b.M, -1); b.SetPosition(b.F[0], 1);
                b.OnPrompt = () => b.Place(b.F[0], OrderAction.Sell, 1, OrderType.StopMarket, 0, 4980, name: "Stop1");
                b.Engine = b.NewEngine(b.Settings); b.Reset();
                b.Nets("nothing sent", 1); b.True(b.OutOfSync, "flagged");
            }
        }

        public static void Reset_CancelsStopsBeforeReversing()
        {
            using (Bench b = new Bench(1))
            {
                b.SetPosition(b.M, -1); b.SetPosition(b.F[0], 1);
                Order stop = b.Place(b.F[0], OrderAction.Sell, 1, OrderType.StopMarket, 0, 4980, name: "Stop1");
                b.Engine = b.NewEngine(b.Settings); b.Reset();
                b.Nets("reversed", -1); b.True(!stop.Live, "old stop cancelled"); b.True(b.Prompts.Any(p => p.Contains("Unmanaged")), "asked first");
            }
        }

        public static void Reset_AbortsIfAStopAppearsWhileCancelling()
        {
            using (Bench b = new Bench(1))
            {
                b.SetPosition(b.F[0], 1);
                Order first = b.Place(b.F[0], OrderAction.Sell, 1, OrderType.StopMarket, 0, 4980, name: "Stop1");
                b.F[0].IgnoreCancels = true;
                b.Engine = b.NewEngine(b.Settings); b.Engine.Reset(b);
                b.Until(() => b.F[0].Cancels > 0, "cancel");
                Order second = b.Place(b.F[0], OrderAction.Sell, 1, OrderType.StopMarket, 0, 4975, name: "Stop2", settle: false);
                b.Until(() => second.Live, "the second stop");
                b.Market.Post(() => b.Market.DoCancel(first));
                b.Until(() => !b.Engine.IsLocked, "RESET to end"); b.Settle();
                b.Nets("not sold", 1); b.True(second.Live, "new stop kept"); b.True(b.Log.Contains("already CANCELLED"), "says so");
            }
        }

        public static void Reset_KeepsStopsOfAFollowerItCannotMove()
        {
            foreach (bool tooLarge in new[] { true, false })
                using (Bench b = new Bench(2))
                {
                    b.Settings.MaxPositionPerAccount = 1;
                    b.SetPosition(b.M, -1); b.SetPosition(b.F[0], tooLarge ? 2 : 1); b.SetPosition(b.F[1], 1);
                    Order[] stops = b.F.Select(f => b.Place(f, OrderAction.Sell, 1, OrderType.StopMarket, 0, 4980, name: "Stop1")).ToArray();
                    if (!tooLarge) b.F[0].Connection.Set(ConnectionStatus.Disconnected);
                    b.Engine = b.NewEngine(b.Settings); b.Reset();
                    b.Nets("only the second one moves", tooLarge ? 2 : 1, -1);
                    b.True(stops[0].Live && !stops[1].Live, "stop kept where the position stays"); b.True(b.OutOfSync, "flagged");
                }
        }

        public static void Reset_AbortsIfCancelNotConfirmed()
        {
            using (Bench b = new Bench(1))
            {
                b.SetPosition(b.F[0], 1);
                b.Place(b.F[0], OrderAction.Sell, 1, OrderType.StopMarket, 0, 4980, name: "Stop1");
                b.F[0].IgnoreCancels = true;
                b.Engine = b.NewEngine(b.Settings); b.Engine.Reset(b);
                b.True(b.Engine.IsLocked, "locked while running");
                b.Until(() => !b.Engine.IsLocked, "RESET to give up", 12000);
                b.Nets("not flattened", 1); b.True(b.OutOfSync, "flagged");
            }
        }

        public static void Reset_WhileCopyingThenCopiesOn()
        {
            using (Bench b = new Bench(1))
            {
                b.Enable(); b.Place(b.M, OrderAction.Buy, 1);
                b.SetPosition(b.F[0], 4); b.Reset(); b.Nets("synced", 1);
                b.Place(b.M, OrderAction.Buy, 1); b.Nets("still copying", 2);
            }
        }

        public static void Reset_AbortsIfTwinAppearsWhilePromptIsOpen()
        {
            using (Bench b = OrderBench(1))
            {
                b.Enable();
                b.SetPosition(b.F[0], 1);
                b.OnPrompt = () => b.Place(b.M, OrderAction.Buy, 1, OrderType.Limit, 4990);
                b.Reset();
                b.Nets("not flattened under a working twin", 1); b.True(b.OutOfSync && b.Log.Contains("RESET aborted"), "aborted and flagged");
            }
        }

        public static void Reset_RefusedWhileMasterDisconnected()
        {
            using (Bench b = new Bench(1))
            {
                b.Enable(); b.Place(b.M, OrderAction.Buy, 1);
                b.M.Connection.Set(ConnectionStatus.Disconnected); b.SetPosition(b.M, 0);
                b.Reset(); b.Nets("kept", 1); b.True(b.Warnings.Any(w => w.Contains("not connected")), "told why");
                b.Disable(); b.Reset(); b.Nets("kept when off", 1); b.True(!b.Engine.IsLocked, "unlocked");
            }
        }

        public static void Reset_AbortsIfMasterDisconnectsWhilePromptIsOpen()
        {
            using (Bench b = new Bench(2))
            {
                b.SetPosition(b.M, 1); b.SetPosition(b.F[0], 1);
                b.Engine = b.NewEngine(b.Settings);
                b.OnPrompt = () => { b.M.Connection.Set(ConnectionStatus.Disconnected); b.SetPosition(b.M, 0); };
                b.Reset(); b.Nets("untouched", 1, 0); b.True(b.OutOfSync, "flagged");
            }
        }

        public static void Reset_AbortsIfPositionsChangeWhilePromptIsOpen()
        {
            using (Bench b = new Bench(2))
            {
                b.SetPosition(b.M, 1); b.SetPosition(b.F[0], 1);
                Order stop = b.Place(b.F[0], OrderAction.Sell, 1, OrderType.StopMarket, 0, 4980, name: "Stop1");
                b.Engine = b.NewEngine(b.Settings); b.OnPrompt = () => b.SetPosition(b.M, 0);
                b.Reset(); b.Nets("nothing unconfirmed", 1, 0); b.True(stop.Live && b.OutOfSync, "stop kept, flagged");
            }
        }

        public static void Reset_AbortsIfAStopAppearsWhilePromptIsOpen()
        {
            using (Bench b = new Bench(1))
            {
                b.SetPosition(b.F[0], 1);
                b.Engine = b.NewEngine(b.Settings);
                b.OnPrompt = () => b.Place(b.F[0], OrderAction.Sell, 1, OrderType.StopMarket, 0, 4980, name: "Stop1");
                b.Reset(); b.Nets("not flattened under a new stop", 1); b.True(b.OutOfSync, "flagged");
            }
        }

        public static void Reset_AbortHappensBeforeStopsAreCancelled()
        {
            using (Bench b = new Bench(2))
            {
                b.SetPosition(b.F[0], 1);
                Order stop = b.Place(b.F[0], OrderAction.Sell, 1, OrderType.StopMarket, 0, 4980, name: "Stop1");
                b.Engine = b.NewEngine(b.Settings); b.OnPrompt = () => { b.SetPosition(b.M, 1); b.SetPosition(b.F[1], -1); };
                b.Reset(); b.True(stop.Live, "stop kept"); b.Nets("untouched", 1, -1); b.True(b.OutOfSync, "flagged");
            }
        }

        public static void Reset_AbortsIfAnOrderFillsInsteadOfCancelling()
        {
            using (Bench b = new Bench(1))
            {
                b.SetPosition(b.F[0], 1);
                Order stop = b.Place(b.F[0], OrderAction.Sell, 1, OrderType.StopMarket, 0, 4980, name: "Stop1");
                b.F[0].IgnoreCancels = true;
                b.Engine = b.NewEngine(b.Settings); b.Engine.Reset(b);
                b.Until(() => b.F[0].Cancels > 0, "cancel");
                b.Market.Post(() => { stop.Filled = 1; b.F[0].Raise(stop, OrderState.Filled); });   // position not updated yet
                b.Until(() => !b.Engine.IsLocked, "RESET to end");
                b.True(b.F[0].AllOrders.All(o => o.Name != "TCA_SYNC"), "did not sell a second time"); b.True(b.OutOfSync, "flagged");
            }
        }

        public static void MasterDisconnect_DuringEnablePromptIsFlagged()
        {
            using (Bench b = new Bench(1))
            {
                b.SetPosition(b.F[0], 1);
                b.OnPrompt = () => b.M.Connection.Set(ConnectionStatus.Disconnected);
                b.Enable();
                b.True(b.Log.Contains("disconnected - copying"), "warned");
            }
        }

        // ---------------------------------------------------------------- Auto-Correct

        private static Bench AutoBench(int followers = 1)
        {
            Bench b = new Bench(followers);
            b.Settings.AutoCorrect = true; b.Settings.AutoCorrectIntervalSec = 3; b.Settings.AutoCorrectSettleSec = 1; b.Settings.AutoCorrectCooldownSec = 10;
            return b;
        }

        public static void Auto_FlattensStrayAfterCancellingItsStop()
        {
            using (Bench b = AutoBench())
            {
                b.Enable(); b.SetPosition(b.F[0], 2);
                b.Place(b.F[0], OrderAction.Sell, 2, OrderType.StopMarket, 0, 4980, name: "Stop1");
                b.Until(() => b.F[0].Net(b.Es) == 0, "flatten", 11000); b.Settle();
                b.Eq(0, b.F[0].LiveOrders.Count, "stop cancelled"); b.True(b.F[0].AllOrders.Any(o => o.Name == "TCA_AUTO"), "tag");
            }
        }

        public static void Auto_OversizedAndWrongSide()
        {
            using (Bench b = AutoBench(2))
            {
                b.Enable(); b.Place(b.M, OrderAction.Buy, 1);
                b.SetPosition(b.F[0], 3); b.SetPosition(b.F[1], -1);
                b.Until(() => b.F.All(f => f.Net(b.Es) == 1), "correction", 11000);
            }
        }

        public static void Auto_MissedEntryAlertsOnlyThenClears()
        {
            using (Bench b = AutoBench())
            {
                b.Enable(); b.Place(b.M, OrderAction.Buy, 1); b.SetPosition(b.F[0], 0);
                int sent = b.F[0].Submits;
                b.Until(() => b.OutOfSync, "alert", 11000); b.Eq(sent, b.F[0].Submits, "alert only");
                b.SetPosition(b.F[0], 1); b.Until(() => !b.OutOfSync, "flag to clear itself", 8000);
            }
        }

        public static void Auto_MissedEntryCorrectedWhenAsked()
        {
            using (Bench b = AutoBench())
            {
                b.Settings.CorrectMissedEntries = true;
                b.Enable(); b.Place(b.M, OrderAction.Buy, 1); b.SetPosition(b.F[0], 0);
                b.Until(() => b.F[0].Net(b.Es) == 1, "correction", 11000);
            }
        }

        public static void Auto_GivesUpAfterMaxAttempts()
        {
            using (Bench b = AutoBench())
            {
                b.Settings.AutoCorrectMaxAttempts = 1;
                b.Enable(); b.F[0].RejectNext = 100; b.SetPosition(b.F[0], 1);
                b.Until(() => b.Log.Contains("gave up"), "giving up", 16000);
                Thread.Sleep(4000); b.Eq(1, b.F[0].Submits, "one attempt only"); b.True(b.OutOfSync, "flagged");
            }
        }

        private static Bench AutoOrderBench(int followers = 1)
        {
            Bench b = AutoBench(followers);
            b.Settings.Mode = CopyGroupMode.Order;
            return b;
        }

        public static void Auto_CancelsStopsBeforeReversing()
        {
            using (Bench b = AutoBench())
            {
                b.Enable(); b.Place(b.M, OrderAction.SellShort, 1); b.SetPosition(b.F[0], 1);
                Order stop = b.Place(b.F[0], OrderAction.Sell, 1, OrderType.StopMarket, 0, 4980, name: "Stop1");
                b.Until(() => b.F[0].Net(b.Es) == -1, "correction", 11000); b.True(!stop.Live, "old stop cancelled");
            }
        }

        public static void Auto_KeepsStopsWhenTheMoveIsTooLarge()
        {
            using (Bench b = AutoBench())
            {
                b.Settings.MaxPositionPerAccount = 1;
                b.Enable(); b.Place(b.M, OrderAction.SellShort, 1); b.SetPosition(b.F[0], 2);
                Order stop = b.Place(b.F[0], OrderAction.Sell, 2, OrderType.StopMarket, 0, 4980, name: "Stop1");
                b.Until(() => b.Log.Contains("BLOCKED"), "the size check", 11000); b.Settle();
                b.Nets("not moved", 2); b.True(stop.Live, "stop kept"); b.True(b.OutOfSync, "flagged");
            }
        }

        public static void Auto_FollowerEntryFillsFirstIsKept()
        {
            using (Bench b = AutoOrderBench())
            {
                b.Enable();
                Order o = b.Place(b.M, OrderAction.Buy, 1, OrderType.Limit, 4990);
                b.Fill(b.F[0].LiveOrders.Single()); Thread.Sleep(8000); b.Nets("kept", 1);
                b.M.Cancel(new[] { o });
                b.Until(() => b.F[0].Net(b.Es) == 0, "stray once the master gives up", 11000);
            }
        }

        public static void Auto_EntryFilledWhileOffIsKept()
        {
            using (Bench b = AutoOrderBench(2))
            {
                b.Enable();
                b.Place(b.M, OrderAction.Buy, 1, OrderType.Limit, 4990);
                b.Disable(); b.Fill(b.F[0].LiveOrders.Single()); b.Enable();
                Thread.Sleep(8000); b.Nets("kept", 1, 0);
            }
        }

        public static void Auto_FollowerExitFillsFirstIsNotReentered()
        {
            using (Bench b = AutoOrderBench())
            {
                b.Settings.CorrectMissedEntries = true;
                b.Enable();
                b.Place(b.M, OrderAction.Buy, 1);
                b.Place(b.M, OrderAction.Sell, 1, OrderType.Limit, 5010);
                b.Fill(b.F[0].LiveOrders.Single()); Thread.Sleep(8000);
                b.Nets("not bought back", 0); b.True(b.OutOfSync, "but flagged");
            }
        }

        public static void Auto_CancelsManagedExitBeforeFlattening()
        {
            using (Bench b = AutoOrderBench())
            {
                b.Enable();
                b.Place(b.M, OrderAction.Buy, 1);
                Order exit = b.Place(b.M, OrderAction.Sell, 1, OrderType.Limit, 5010);
                Order twin = b.F[0].LiveOrders.Single();
                b.F[0].HoldMarketOrders = true;
                b.Fill(exit);
                b.Until(() => b.F[0].LiveOrders.Any(o => o.Name == "TCA_AUTO"), "flatten", 11000);
                b.True(!twin.Live, "exit cancelled first");
                b.Fill(b.F[0].LiveOrders.Single()); b.Nets("flat, not reversed", 0);
            }
        }

        public static void Auto_ExitReturnsWhenPositionArrivesBeforeTheFill()
        {
            using (Bench b = AutoOrderBench())
            {
                b.Settings.CorrectMissedEntries = true;
                b.Enable();
                b.Place(b.M, OrderAction.Buy, 1);
                b.Place(b.M, OrderAction.Sell, 1, OrderType.StopMarket, 0, 4980);
                b.F[0].HoldMarketOrders = true;
                b.SetPosition(b.F[0], 0);
                b.Until(() => b.F[0].LiveOrders.Any(o => o.Name == "TCA_AUTO"), "correction", 11000);
                Order auto = b.F[0].LiveOrders.Single(o => o.Name == "TCA_AUTO");
                b.SetPosition(b.F[0], 1);
                b.Market.Post(() => { auto.Filled = 1; b.F[0].Raise(auto, OrderState.Filled); });
                b.Until(() => b.F[0].LiveOrders.Any(o => o.OrderType == OrderType.StopMarket), "stop to be placed", 2000);
            }
        }

        public static void Auto_PartFillDuringCancelDoesNotUseUpAnAttempt()
        {
            using (Bench b = AutoOrderBench())
            {
                b.Settings.AutoCorrectMaxAttempts = 1;
                b.Enable();
                b.Place(b.M, OrderAction.Buy, 2);
                Order exit = b.Place(b.M, OrderAction.Sell, 2, OrderType.Limit, 5010);
                Order twin = b.F[0].LiveOrders.Single();
                b.F[0].IgnoreCancels = true;
                b.Fill(exit);
                b.Until(() => b.F[0].Cancels > 0, "cancel", 11000);
                b.Market.Post(() => { b.Market.DoFill(twin, 1, 5010); b.Market.DoCancel(twin); });
                b.Until(() => b.F[0].Net(b.Es) == 0, "the rest to be flattened", 12000);
            }
        }

        public static void Auto_DoesNotSellTwiceIfExitFillsDuringCancel()
        {
            using (Bench b = AutoOrderBench())
            {
                b.Enable();
                b.Place(b.M, OrderAction.Buy, 1);
                Order exit = b.Place(b.M, OrderAction.Sell, 1, OrderType.Limit, 5010);
                Order twin = b.F[0].LiveOrders.Single();
                b.F[0].IgnoreCancels = true;
                b.Fill(exit);
                b.Until(() => b.F[0].Cancels > 0, "cancel", 11000);
                b.Market.Post(() => { twin.Filled = 1; b.F[0].Raise(twin, OrderState.Filled); Thread.Sleep(500); FakeMarket.SetPosition(b.F[0], b.Es, 0); });
                Thread.Sleep(1500); b.Nets("flat, not reversed", 0);
                b.True(b.F[0].AllOrders.All(o => o.Name != "TCA_AUTO"), "no second sell");
            }
        }

        // ---------------------------------------------------------------- Lifetime and log

        public static void Dispose_ReleasesAccountsAndStopsCopying()
        {
            using (Bench b = new Bench(1))
            {
                b.Enable(); b.Engine.Dispose();
                b.Place(b.M, OrderAction.Buy, 1); b.Nets("stopped", 0);
                b.Engine = null; b.Enable();
            }
        }

        public static void FileLog_WritesEveryLineInOrder()
        {
            string dir = Path.Combine(Path.GetTempPath(), "TradeCopierTests-" + Guid.NewGuid().ToString("N"));
            try
            {
                using (FileLog log = new FileLog(dir)) for (int i = 0; i < 5000; i++) log.Write("line " + i);
                string[] lines = File.ReadAllLines(Directory.GetFiles(dir, "TradeCopier-*.log").Single());
                if (lines.Length != 5000 || Enumerable.Range(0, 5000).Any(i => !lines[i].EndsWith(" line " + i))) throw new Exception("lines lost or reordered: " + lines.Length);
            }
            finally { Directory.Delete(dir, true); }
        }

        public static void FileLog_BadFolderNeverThrows()
        {
            using (FileLog log = new FileLog("Z?:\\<bad>")) { log.Write("a"); log.Write("b"); }
        }
    }
}
