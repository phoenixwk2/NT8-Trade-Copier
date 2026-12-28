using System;
using System.IO;
using System.Linq;
using System.Threading;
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

        // Records V5's behavior, which the port keeps; it is not what we would want. The Master's target fills first, its
        // stop is cancelled by OCO, the engine cancels the Follower's stop, and OCO then takes the Follower's target too.
        // The Follower is left in the position without a bracket, flagged. Assumes cancelling one OCO leg cancels the other.
        public static void Order_V5Behavior_MasterTargetFillsFirst_FollowerLosesBracket()
        {
            using (Bench b = OrderBench(1))
            {
                b.Enable();
                b.Place(b.M, OrderAction.Buy, 2);
                b.Place(b.M, OrderAction.Sell, 2, OrderType.StopMarket, 0, 4980, "brk");
                Order target = b.Place(b.M, OrderAction.Sell, 2, OrderType.Limit, 5010, 0, "brk");
                b.Eq(2, b.F[0].LiveOrders.Count, "bracket live");
                b.Fill(target);
                b.Nets("still long", 2); b.Eq(0, b.F[0].LiveOrders.Count, "bracket gone"); b.True(b.OutOfSync, "flagged");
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
