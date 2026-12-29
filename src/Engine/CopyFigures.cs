using System;

namespace NinjaTrader.NinjaScript.AddOns.TradeCopier
{
    /// <summary>
    /// What the copier did this trading day, all Copy Groups together. Starts again from zero with each new trading day.
    /// Safe from any thread and calls nothing while locked, so the engine may use it inside syncLock.
    /// </summary>
    public sealed class CopyFigures
    {
        private readonly object gate = new object();
        private readonly Func<DateTime> utcNow;
        private DateTime day;
        private Totals today = new Totals();

        public struct Totals
        {
            public int Sent;
            public int Filled;
            public int Failed;
            public int SlippageFills;
            public double SlippageTicks;    // sum, + = worse than the Master
            public int DelayFills;
            public double DelayMs;          // sum

            public double? AverageSlippage { get { return SlippageFills > 0 ? SlippageTicks / SlippageFills : (double?)null; } }
            public double? AverageDelayMs { get { return DelayFills > 0 ? DelayMs / DelayFills : (double?)null; } }
        }

        public CopyFigures(Func<DateTime> utcNow = null)
        {
            this.utcNow = utcNow ?? (() => DateTime.UtcNow);
        }

        public void AddSent() { lock (gate) { StartDay(); today.Sent++; } }
        public void AddFilled() { lock (gate) { StartDay(); today.Filled++; } }
        public void AddFailed() { lock (gate) { StartDay(); today.Failed++; } }
        public void AddSlippage(double ticks) { lock (gate) { StartDay(); today.SlippageFills++; today.SlippageTicks += ticks; } }
        public void AddDelay(double ms) { lock (gate) { StartDay(); today.DelayFills++; today.DelayMs += ms; } }

        public Totals Read()
        {
            lock (gate)
            {
                StartDay();
                return today;
            }
        }

        // Inside gate
        private void StartDay()
        {
            DateTime now = TradingDay.StartUtc(utcNow());
            if (now == day) return;
            day = now;
            today = new Totals();
        }
    }
}
