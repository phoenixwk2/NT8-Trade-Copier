using System;
using System.Collections.Generic;
using System.Linq;

namespace NinjaTrader.NinjaScript.AddOns.TradeCopier
{
    /// <summary>One execution, reduced to what a trade's result needs.</summary>
    public sealed class Fill
    {
        public string Id;
        public string Instrument;
        public int Signed;              // + bought, - sold
        public double Price;
        public double PointValue;
        public double Cost;             // commission and fees
        public DateTime Utc;
    }

    /// <summary>One account's trades of the day. A trade ends when its position returns to flat or reverses.</summary>
    public sealed class TradeStats
    {
        public int Trades { get; private set; }
        public int Wins { get; private set; }
        public int Losses { get; private set; }
        public double Won { get; private set; }             // sum of the wins
        public double Lost { get; private set; }            // sum of the losses, zero or less
        public double MaxDrawdown { get; private set; }     // zero or less

        public double? WinRate { get { return Trades > 0 ? (double)Wins / Trades : (double?)null; } }
        public double? AverageWin { get { return Wins > 0 ? Won / Wins : (double?)null; } }
        public double? AverageLoss { get { return Losses > 0 ? Lost / Losses : (double?)null; } }
        public double? Expectancy { get { return Trades > 0 ? (Won + Lost) / Trades : (double?)null; } }

        /// <summary>Infinite if there are wins and no losses.</summary>
        public double? ProfitFactor
        {
            get { return Losses > 0 ? Won / -Lost : Wins > 0 ? double.PositiveInfinity : (double?)null; }
        }

        private sealed class OpenTrade
        {
            public int Net;
            public double Result;
            public bool EntryUnknown;       // the position is older than the first fill
        }

        /// <param name="fills">All that are known, also from before the day: a trade that ends today may have begun earlier.</param>
        /// <param name="positions">Signed net position now, by instrument. Shows which positions the fills do not explain.</param>
        public static TradeStats Calculate(IEnumerable<Fill> fills, IDictionary<string, int> positions, DateTime dayStartUtc)
        {
            // The same execution can be listed twice. An id alone does not prove that: it may be empty, or used again another day.
            HashSet<Tuple<string, string, DateTime>> seen = new HashSet<Tuple<string, string, DateTime>>();
            List<Fill> ordered = fills.Where(f => string.IsNullOrEmpty(f.Id) || seen.Add(Tuple.Create(f.Id, f.Instrument, f.Utc))).OrderBy(f => f.Utc).ToList();
            Dictionary<string, OpenTrade> open = new Dictionary<string, OpenTrade>();
            foreach (IGrouping<string, Fill> g in ordered.GroupBy(f => f.Instrument))
            {
                int now;
                positions.TryGetValue(g.Key, out now);
                int before = now - g.Sum(f => f.Signed);
                open[g.Key] = new OpenTrade { Net = before, EntryUnknown = before != 0 };
            }

            TradeStats stats = new TradeStats();
            double total = 0, peak = 0;
            foreach (Fill f in ordered)
            {
                OpenTrade t = open[f.Instrument];
                int closing = t.Net * f.Signed < 0 ? Math.Sign(f.Signed) * Math.Min(Math.Abs(t.Net), Math.Abs(f.Signed)) : 0;
                if (closing != 0)
                {
                    Add(t, f, closing);
                    if (t.Net == 0)
                    {
                        if (!t.EntryUnknown && f.Utc >= dayStartUtc)
                        {
                            double result = Math.Round(t.Result, 4);        // without the noise of adding fractions
                            stats.Count(result);
                            total += result;
                            peak = Math.Max(peak, total);
                            stats.MaxDrawdown = Math.Min(stats.MaxDrawdown, total - peak);
                        }
                        t.Result = 0;
                        t.EntryUnknown = false;
                    }
                }
                if (f.Signed != closing) Add(t, f, f.Signed - closing);
            }
            return stats;
        }

        // A fill that reverses is part of two trades, and so is its cost
        private static void Add(OpenTrade t, Fill f, int signed)
        {
            t.Net += signed;
            t.Result -= signed * f.Price * f.PointValue + f.Cost * signed / f.Signed;
        }

        private void Count(double result)
        {
            Trades++;
            if (result > 0) { Wins++; Won += result; }
            else if (result < 0) { Losses++; Lost += result; }
        }
    }
}
