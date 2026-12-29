using System;

namespace NinjaTrader.NinjaScript.AddOns.TradeCopier
{
    /// <summary>The futures trading day, which starts at 6:00 PM in New York.</summary>
    public static class TradingDay
    {
        private const int StartHour = 18;
        private static readonly TimeZoneInfo NewYork = TimeZoneInfo.FindSystemTimeZoneById("Eastern Standard Time");

        /// <summary>When the trading day that contains this moment started, in UTC.</summary>
        public static DateTime StartUtc(DateTime utc)
        {
            DateTime local = TimeZoneInfo.ConvertTimeFromUtc(utc, NewYork);
            DateTime start = local.Date.AddHours(StartHour);
            if (local < start) start = start.AddDays(-1);
            return TimeZoneInfo.ConvertTimeToUtc(start, NewYork);
        }
    }
}
