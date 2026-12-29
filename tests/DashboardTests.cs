using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using NinjaTrader.Cbi;
using NinjaTrader.NinjaScript.AddOns.TradeCopier;

namespace TradeCopier.Tests
{
    /// <summary>The Dashboard's figures: the trading day, what the copier did, trades and what is read from accounts.</summary>
    internal static class DashboardTests
    {
        private static void True(bool ok, string what) { if (!ok) throw new Exception(what); }
        private static void Eq<T>(T expected, T actual, string what) { True(Equals(expected, actual), what + ": expected " + expected + ", got " + actual); }
        private static void Near(double expected, double? actual, string what) { True(actual != null && Math.Abs(expected - actual.Value) < 0.0001, what + ": expected " + expected + ", got " + actual); }
        private static DateTime Utc(int month, int day, int hour, int minute = 0) { return new DateTime(2026, month, day, hour, minute, 0, DateTimeKind.Utc); }

        // ---------------------------------------------------------------- trading day

        public static void Day_StartsAtSixInNewYork()
        {
            Eq(Utc(12, 28, 23), TradingDay.StartUtc(Utc(12, 29, 22, 59)), "just before 6 PM in winter");
            Eq(Utc(12, 29, 23), TradingDay.StartUtc(Utc(12, 29, 23)), "6 PM in winter");
            Eq(Utc(7, 1, 22), TradingDay.StartUtc(Utc(7, 2, 21, 59)), "just before 6 PM in summer");
            Eq(Utc(7, 2, 22), TradingDay.StartUtc(Utc(7, 2, 22)), "6 PM in summer");
            Eq(Utc(3, 7, 23), TradingDay.StartUtc(Utc(3, 8, 12)), "the day the clocks go forward");
            Eq(Utc(10, 31, 22), TradingDay.StartUtc(Utc(11, 1, 12)), "the day the clocks go back");
        }

        public static void Figures_StartAgainWithEachDay()
        {
            DateTime now = Utc(12, 29, 20);
            CopyFigures f = new CopyFigures(() => now);
            True(f.Read().AverageSlippage == null && f.Read().AverageDelayMs == null, "no average without fills");
            f.AddSent(); f.AddFilled(); f.AddFailed();
            f.AddSlippage(2); f.AddSlippage(-1);
            f.AddDelay(100); f.AddDelay(50);
            Near(0.5, f.Read().AverageSlippage, "slippage");
            Near(75, f.Read().AverageDelayMs, "delay");
            now = Utc(12, 29, 22, 59);
            Eq(1, f.Read().Sent, "sent, one minute before the day ends");
            now = Utc(12, 29, 23);
            CopyFigures.Totals t = f.Read();
            Eq(0, t.Sent + t.Filled + t.Failed + t.SlippageFills + t.DelayFills, "all, on the new day");
        }

        // ---------------------------------------------------------------- the copier's own figures

        public static void Figures_ExecutionModeSlippageAndDelay()
        {
            using (Bench b = new Bench())
            {
                b.Enable();
                foreach (Account f in b.F) f.HoldMarketOrders = true;
                b.Place(b.M, OrderAction.Buy, 1);
                Eq(0, b.Figures.Read().DelayFills, "delay before the Followers fill");
                foreach (Account f in b.F)
                {
                    Order o = f.LiveOrders.Single();
                    b.Market.Post(() => b.Market.DoFill(o, 1, 5000.5));
                }
                b.Settle();
                CopyFigures.Totals t = b.Figures.Read();
                Eq(2, t.SlippageFills, "fills compared");
                Near(2, t.AverageSlippage, "two ticks worse");
                Eq(2, t.DelayFills, "fills timed");
                // Settle waits 120 ms before the Followers are filled
                True(t.AverageDelayMs >= 100 && t.AverageDelayMs < 10000, "delay " + t.AverageDelayMs);
            }
        }

        public static void Figures_ResetAndTurningOffKeepThem()
        {
            using (Bench b = new Bench())
            {
                b.Enable();
                b.Place(b.M, OrderAction.Buy, 1);
                b.SetPosition(b.F[0], 0);
                b.Reset();
                b.Nets("after RESET", 1, 1);
                CopyFigures.Totals t = b.Figures.Read();
                Eq(3, t.Sent, "sent, with the RESET's own order");
                Eq(3, t.Filled, "filled");
                Eq(2, t.DelayFills, "a RESET order has no Master fill to time");
                Eq(2, t.SlippageFills, "nor one to compare with");
                b.Disable();
                Eq(3, b.Figures.Read().Sent, "sent, copying off");
            }
        }

        public static void Figures_OrderModeCountsOnlyMarketSlippage()
        {
            using (Bench b = new Bench())
            {
                b.Settings.Mode = CopyGroupMode.Order;
                b.Enable();
                b.Place(b.M, OrderAction.Buy, 1);
                Eq(2, b.Figures.Read().SlippageFills, "market fills compared");
                Order limit = b.Place(b.M, OrderAction.Buy, 1, OrderType.Limit, 4990);
                b.Fill(limit);
                foreach (Account f in b.F) b.Fill(f.LiveOrders.Single());
                b.Eq(4, b.Figures.Read().Filled, "filled");
                Eq(2, b.Figures.Read().SlippageFills, "limit fills left out");
                Eq(0, b.Figures.Read().DelayFills, "delay is for Execution Mode only");
            }
        }

        public static void Order_MarketFillBeforeTheMasterIsComparedLater()
        {
            using (Bench b = new Bench())
            {
                b.Settings.Mode = CopyGroupMode.Order;
                b.Enable();
                b.M.HoldMarketOrders = true;
                Order m = b.Place(b.M, OrderAction.Buy, 2);
                b.Nets("Followers filled first", 2, 2);
                Eq(0, b.Figures.Read().SlippageFills, "nothing to compare with yet");
                b.True(b.Log.Contains("no price to compare yet"), "the log says so");

                b.Market.Post(() => b.Market.DoFill(m, 1, 4999));
                b.Settle();
                Eq(0, b.Figures.Read().SlippageFills, "the Master's average is not final yet");
                b.Market.Post(() => b.Market.DoFill(m, 1, 4999.5));
                b.Settle();
                CopyFigures.Totals t = b.Figures.Read();
                Eq(2, t.SlippageFills, "each fill compared once");
                Near(3, t.AverageSlippage, "5000 against an average of 4999.25");
                b.True(b.Log.Contains("vs master fill 4999.25 = +3 ticks"), "logged");
                Eq(2, b.F.Sum(f => f.Submits), "no other order was sent");
            }
        }

        public static void Order_MarketFillWaitsForTheRestOfTheMaster()
        {
            using (Bench b = new Bench(1))
            {
                b.Settings.Mode = CopyGroupMode.Order;
                b.Enable();
                b.M.HoldMarketOrders = b.F[0].HoldMarketOrders = true;
                Order m = b.Place(b.M, OrderAction.Buy, 2);
                b.Market.Post(() => b.Market.DoFill(m, 1, 4999));
                b.Settle();
                b.Fill(b.F[0].LiveOrders.Single());
                Eq(0, b.Figures.Read().SlippageFills, "the Master is only part-filled");
                b.Market.Post(() => b.Market.DoFill(m, 1, 4999.5));
                b.Settle();
                Eq(1, b.Figures.Read().SlippageFills, "fills compared");
                Near(3, b.Figures.Read().AverageSlippage, "against the full average");
            }
        }

        // ---------------------------------------------------------------- trades

        private static readonly DateTime Start = Utc(12, 28, 23);
        private static int fillId;

        private static Fill F(int minute, int signed, double price, double cost = 0, string instrument = "ES")
        {
            return new Fill { Id = "x" + Interlocked.Increment(ref fillId), Instrument = instrument, Signed = signed, Price = price, PointValue = 50, Cost = cost, Utc = Start.AddMinutes(minute) };
        }

        private static TradeStats Trades(int positionNow, params Fill[] fills)
        {
            return TradeStats.Calculate(fills, new Dictionary<string, int> { { "ES", positionNow } }, Start);
        }

        public static void Trades_AllFigures()
        {
            // +100, -50, -100, +200, 0
            TradeStats t = Trades(0, F(1, 1, 5000), F(2, -1, 5002), F(3, -1, 5000), F(4, 1, 5001), F(5, 1, 5000), F(6, -1, 4998),
                F(7, 1, 5000), F(8, -1, 5004), F(9, 1, 5000), F(10, -1, 5000));
            Eq(5, t.Trades, "trades");
            Near(0.4, t.WinRate, "win rate, the even trade is not a win");
            Near(2, t.ProfitFactor, "profit factor");
            Near(150, t.AverageWin, "average win");
            Near(-75, t.AverageLoss, "average loss");
            Near(30, t.Expectancy, "expectancy");
            Near(-150, t.MaxDrawdown, "drawdown");
        }

        public static void Trades_NoneOrOnlyWins()
        {
            TradeStats none = Trades(1, F(1, 1, 5000));
            Eq(0, none.Trades, "an open position is not a trade");
            True(none.WinRate == null && none.ProfitFactor == null && none.AverageWin == null && none.AverageLoss == null && none.Expectancy == null, "blank without trades");
            TradeStats wins = Trades(0, F(1, 1, 5000), F(2, -1, 5001));
            True(double.IsPositiveInfinity(wins.ProfitFactor.Value) && wins.AverageLoss == null && wins.MaxDrawdown == 0, "only wins");
            Near(-50, Trades(0, F(1, 1, 5000), F(2, -1, 4999)).MaxDrawdown, "a first loss counts from zero");
        }

        public static void Trades_PartsAreOneTrade()
        {
            TradeStats t = Trades(0, F(1, 1, 5000), F(2, 2, 5003), F(3, -1, 5004), F(4, -2, 5005));
            Eq(1, t.Trades, "trades");
            Near(400, t.Won, "result");      // 5004 + 2 x 5005 - 5000 - 2 x 5003 = 8 points
        }

        public static void Trades_ReversalEndsOneAndStartsAnother()
        {
            TradeStats t = Trades(0, F(1, 1, 5000, 2), F(2, -3, 5010, 6), F(3, 2, 5020, 4));
            Eq(2, t.Trades, "trades");
            Near(500 - 2 - 2, t.Won, "long, with a third of the reversal's cost");
            Near(-1000 - 4 - 4, t.Lost, "short, with the other two thirds");
        }

        public static void Trades_CostCanTurnAWinIntoALoss()
        {
            TradeStats t = Trades(0, F(1, 1, 5000, 10), F(2, -1, 5000.25, 10));
            Eq(1, t.Losses, "losses");
            Near(-7.5, t.Lost, "after cost");
        }

        public static void Trades_OnlyThoseThatEndToday()
        {
            TradeStats t = Trades(0, F(-30, 1, 5000), F(-20, -1, 5100), F(-10, 1, 5000), F(10, -1, 5001));
            Eq(1, t.Trades, "trades");
            Near(50, t.Won, "the overnight trade, with yesterday's entry");
        }

        public static void Trades_UnknownEntryIsLeftOut()
        {
            // Long 2 from before the first known fill
            TradeStats t = Trades(0, F(1, -2, 5000), F(2, 1, 5000), F(3, -1, 5001));
            Eq(1, t.Trades, "only the trade whose entry is known");
            Near(50, t.Won, "its result");
            t = Trades(1, F(1, -1, 5000), F(2, 1, 5000));
            Eq(0, t.Trades, "sold to flat and bought again: the first is unknown, the second is open");
        }

        public static void Trades_InstrumentsAreSeparateAndRepeatsCountOnce()
        {
            Fill again = F(4, -1, 5002);
            TradeStats t = Trades(0, F(1, 1, 5000), F(2, -1, 100, 0, "NQ"), F(3, 1, 101, 0, "NQ"), again, again);
            Eq(2, t.Trades, "trades");
            Near(100, t.Won, "ES");
            Near(-50, t.Lost, "NQ");
        }

        public static void Trades_EmptyAndReusedIdsAreNotRepeats()
        {
            Fill[] f = { F(-60, 1, 5000), F(-50, -1, 5001), F(1, 1, 5000), F(2, -1, 5001), F(3, 1, 5000), F(4, -1, 5001) };
            f[0].Id = f[2].Id = "1";
            f[1].Id = f[3].Id = "2";
            f[4].Id = f[5].Id = "";
            Eq(2, Trades(0, f).Trades, "today's trades");
        }

        public static void Trades_OrderOfTheListDoesNotMatter()
        {
            TradeStats t = Trades(0, F(2, -1, 5001), F(1, 1, 5000));
            Near(50, t.Won, "bought first, by time");
        }

        // ---------------------------------------------------------------- reading accounts

        private sealed class Desk : IDisposable
        {
            private readonly string dir = Path.Combine(Path.GetTempPath(), "TradeCopierTests-" + Guid.NewGuid().ToString("N"));
            public readonly Bench B = new Bench();
            public readonly CopyGroups Groups;
            public DashboardReader Reader;
            public DateTime? Now;

            public Desk()
            {
                Groups = new CopyGroups(dir, "test");
                Reader = new DashboardReader(Groups, () => Now ?? DateTime.UtcNow);
                AddGroup(B.Settings);
            }

            public CopyEngine AddGroup(CopyGroupSettings s)
            {
                CopyEngine e;
                Groups.Add(out e);
                bool applied;
                string problem = Groups.Save(e, s, out applied);
                True(applied, "save: " + problem);
                return e;
            }

            public void TurnOn()
            {
                CopyEngine e = Groups.Engines[0];
                B.Engine = e;
                Groups.Toggle(e, B);
                B.Until(() => e.GetStatus().Copying, "copying");
                B.Settle();
            }

            public void Money(Account a, double unrealized, double realized, double balance)
            {
                a.Money[AccountItem.UnrealizedProfitLoss] = unrealized;
                a.Money[AccountItem.RealizedProfitLoss] = realized;
                a.Money[AccountItem.CashValue] = balance;
            }

            public void Dispose()
            {
                Groups.Dispose();
                B.Dispose();
                Directory.Delete(dir, true);
            }
        }

        public static void Read_MoneyBlankWhenMissingAndTotalled()
        {
            using (Desk d = new Desk())
            {
                DashboardData none = d.Reader.Read();
                True(none.TotalPnl == null && none.AccountsWithPnl == 0 && none.Accounts == 3, "no figures at all");

                d.Money(d.B.M, 10, 20, 50000);
                d.Money(d.B.F[0], -5, 0, 25000);
                d.B.F[1].Money[AccountItem.RealizedProfitLoss] = 99;
                DashboardData r = d.Reader.Read();
                Near(25, r.TotalPnl, "total of the accounts that have both parts");
                Eq(2, r.AccountsWithPnl, "accounts in it");
                AccountFigures m = r.Groups[0].Accounts[0].Figures;
                Near(30, m.TotalPnl, "Master's total");
                Near(50000, m.Balance, "balance");
                AccountFigures f2 = r.Groups[0].Accounts[2].Figures;
                True(f2.Unrealized == null && f2.TotalPnl == null && f2.Balance == null, "missing stays blank");

                d.Money(d.B.M, 0, 0, 0);
                m = d.Reader.Read().Groups[0].Accounts[0].Figures;
                True(m.Balance == null && m.TotalPnl == 0, "NinjaTrader reports a missing figure as 0: blank for a balance only");
                d.Money(d.B.M, 10, 20, 50000);

                d.B.F[0].Connection.Set(ConnectionStatus.ConnectionLost);
                r = d.Reader.Read();
                True(r.Groups[0].Accounts[1].Figures.TotalPnl == null, "figures of a lost connection are old");
                Near(30, r.TotalPnl, "total without it");
                d.B.F[0].Connection.Set(ConnectionStatus.Connected);
                d.B.F[0].Denomination = Currency.Euro;
                r = d.Reader.Read();
                True(r.TotalPnl == null && r.MixedCurrencies, "different currencies are not added up");
            }
        }

        public static void Read_AccountInTwoGroupsCountsOnce()
        {
            using (Desk d = new Desk())
            {
                CopyGroupSettings second = new CopyGroupSettings { Name = "Second", MasterAccount = d.B.F[0].Name };
                second.FollowerAccounts.Add(d.B.F[1].Name);
                second.FollowerAccounts.Add("Unknown account");
                d.AddGroup(second);
                foreach (Account a in d.B.F.Concat(new[] { d.B.M })) d.Money(a, 1, 1, 1);
                DashboardData r = d.Reader.Read();
                Near(6, r.TotalPnl, "total");
                Eq(4, r.Accounts, "accounts");
                Eq("3,3", string.Join(",", r.Groups.Select(g => g.Accounts.Count)), "shown under each group");
                True(!r.Groups[1].Accounts[2].Figures.Connected, "an unknown account is not connected");
            }
        }

        public static void Read_InSyncOnlyWhileCopying()
        {
            using (Desk d = new Desk())
            {
                Bench b = d.B;
                CopyGroupSettings s = d.Groups.Engines[0].GetSettings();
                s.UseQuantityMultiplier = true;
                s.QuantityMultiplier = 2;
                bool applied;
                d.Groups.Save(d.Groups.Engines[0], s, out applied);
                b.SetPosition(b.F[0], 1);
                DashboardData r = d.Reader.Read();
                Eq(0, r.CopyingFollowers, "Followers while off");
                True(r.Groups[0].Accounts[1].Targets == null, "no target while off");
                b.SetPosition(b.F[0], 0);

                d.TurnOn();
                b.Place(b.M, OrderAction.Buy, 1);
                r = d.Reader.Read();
                Eq("2 of 2", r.InSync + " of " + r.CopyingFollowers, "in sync");
                DashboardAccount f1 = r.Groups[0].Accounts[1];
                Eq(2, f1.Target(b.Es.FullName), "target with the multiplier");

                b.SetPosition(b.F[0], 1);
                Eq(1, d.Reader.Read().InSync, "one short");
                b.SetPosition(b.F[0], 2);
                b.Market.Post(() => FakeMarket.SetPosition(b.F[1], b.Nq, 1));
                b.Settle();
                r = d.Reader.Read();
                Eq(1, r.InSync, "a stray in another instrument");
                Eq(2, r.Groups[0].Accounts[2].Instruments.Count(), "instruments listed");
                b.Market.Post(() => FakeMarket.SetPosition(b.F[1], b.Nq, 0));
                b.Settle();
                b.M.Connection.Set(ConnectionStatus.ConnectionLost);
                r = d.Reader.Read();
                Eq("0 of 2", r.InSync + " of " + r.CopyingFollowers, "unknown while the Master is disconnected");
                b.M.Connection.Set(ConnectionStatus.Connected);
                b.F[0].Connection.Set(ConnectionStatus.ConnectionLost);
                Eq(1, d.Reader.Read().InSync, "a disconnected Follower is not in sync");
            }
        }

        public static void Read_WorkingOrders()
        {
            using (Desk d = new Desk())
            {
                d.B.Place(d.B.M, OrderAction.Buy, 1, OrderType.Limit, 4990);
                d.B.Place(d.B.M, OrderAction.Sell, 1, OrderType.StopMarket, 0, 4980);
                Order gone = d.B.Place(d.B.M, OrderAction.Buy, 1, OrderType.Limit, 4991);
                d.B.M.Cancel(new[] { gone });
                d.B.Settle();
                Eq(2, d.Reader.Read().Groups[0].Accounts[0].Figures.WorkingOrders, "working orders");
            }
        }

        public static void Read_TradesOfTheDayFromExecutions()
        {
            using (Desk d = new Desk())
            {
                d.B.M.CommissionEach = 2;
                d.Reader.Read();
                d.B.Place(d.B.M, OrderAction.Buy, 1);
                d.B.Es.Last = 5001;
                d.B.Place(d.B.M, OrderAction.Sell, 1);
                lock (d.B.M.Executions) d.B.M.Executions.Add(new Execution { ExecutionId = "sod", IsSod = true, Instrument = d.B.Es, MarketPosition = MarketPosition.Long, Quantity = 5, Price = 1 });
                Func<TradeStats> master = () => d.Reader.Read().Groups[0].Accounts[0].Figures.Trades;
                Eq(0, master().Trades, "not before two reads agree");
                TradeStats t = master();
                Eq(1, t.Trades, "trades");
                Near(46, t.Won, "50 less two commissions; the start-of-day entry is not a fill");
                d.Now = DateTime.UtcNow.AddDays(1);
                master();
                Eq(0, master().Trades, "the next day");
            }
        }

        // The execution is listed before the position it leads to
        public static void Read_HalfShownFillDoesNotDisturbTheTrades()
        {
            using (Desk d = new Desk())
            {
                Bench b = d.B;
                b.Place(b.M, OrderAction.Buy, 1);
                b.Es.Last = 5001;
                b.Place(b.M, OrderAction.Sell, 1);
                Func<TradeStats> master = () => d.Reader.Read().Groups[0].Accounts[0].Figures.Trades;
                Eq(1, master().Trades, "first read");
                Execution early = new Execution { ExecutionId = "early", Instrument = b.Es, MarketPosition = MarketPosition.Long, Quantity = 1, Price = 5001, Time = b.M.Executions.Last().Time.AddSeconds(1) };
                lock (b.M.Executions) b.M.Executions.Add(early);
                Eq(1, master().Trades, "while the position is behind");
                b.SetPosition(b.M, 1);
                Eq(1, master().Trades, "when it shows");
                Eq(1, master().Trades, "and after");
                Near(50, master().Won, "result");
            }
        }
    }
}
