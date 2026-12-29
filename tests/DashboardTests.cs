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
    }
}
