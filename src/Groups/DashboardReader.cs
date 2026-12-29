using System;
using System.Collections.Generic;
using System.Linq;
using NinjaTrader.Cbi;

namespace NinjaTrader.NinjaScript.AddOns.TradeCopier
{
    /// <summary>What the Dashboard shows, read at one moment.</summary>
    public sealed class DashboardData
    {
        public readonly List<DashboardGroup> Groups = new List<DashboardGroup>();
        public CopyFigures.Totals Copied;

        public double? TotalPnl;            // null if no account has one, or in more than one currency
        public bool MixedCurrencies;
        public int AccountsWithPnl;
        public int Accounts;                // each once, however many groups it is in

        public int InSync;
        public int CopyingFollowers;        // Followers of the groups that are copying
    }

    public sealed class DashboardGroup
    {
        public CopyGroupSettings Settings;
        public CopyStatus Status;
        public readonly List<DashboardAccount> Accounts = new List<DashboardAccount>();     // the Master first
    }

    public sealed class DashboardAccount
    {
        public AccountFigures Figures;
        public bool IsMaster;
        public Dictionary<string, int> Targets;     // Follower Target by instrument, or null if there is none to compare with

        /// <summary>Instruments this account holds or should hold.</summary>
        public IEnumerable<string> Instruments
        {
            get { return Figures.Positions.Keys.Union(Targets != null ? Targets.Keys : Enumerable.Empty<string>()).OrderBy(i => i, StringComparer.Ordinal); }
        }

        public int Held(string instrument) { return Get(Figures.Positions, instrument); }
        public int Target(string instrument) { return Get(Targets, instrument); }

        public bool IsInSync
        {
            get { return Figures.Connected && Targets != null && Instruments.All(i => Held(i) == Target(i)); }
        }

        private static int Get(Dictionary<string, int> from, string instrument)
        {
            int value;
            return from.TryGetValue(instrument, out value) ? value : 0;
        }
    }

    /// <summary>One account as NinjaTrader reports it. Money is null where it is known to be missing.</summary>
    public sealed class AccountFigures
    {
        public string Name;
        public bool Connected;
        public Dictionary<string, int> Positions = new Dictionary<string, int>();      // signed, by instrument, never 0
        public int WorkingOrders;
        public double? Unrealized;
        public double? Realized;
        public double? Balance;
        public Currency Currency;
        public TradeStats Trades = new TradeStats();

        public double? TotalPnl { get { return Unrealized + Realized; } }
    }

    /// <summary>
    /// Reads the Dashboard's figures from NinjaTrader. Only reads. Not for the window's thread, which also draws charts:
    /// it waits for NinjaTrader's locks and works through a day's executions. One thread at a time.
    /// </summary>
    public sealed class DashboardReader
    {
        private readonly CopyGroups groups;
        private readonly Func<DateTime> utcNow;
        private readonly Dictionary<string, KnownTrades> known = new Dictionary<string, KnownTrades>();

        private sealed class KnownTrades
        {
            public string Seen;         // what the last read saw
            public string CountedFrom;  // what Stats was worked out from
            public TradeStats Stats;
        }

        public DashboardReader(CopyGroups groups, Func<DateTime> utcNow = null)
        {
            this.groups = groups;
            this.utcNow = utcNow ?? (() => DateTime.UtcNow);
        }

        public DashboardData Read()
        {
            DashboardData data = new DashboardData { Copied = groups.Figures.Read() };
            DateTime dayStart = TradingDay.StartUtc(utcNow());
            Dictionary<string, Account> accounts = new Dictionary<string, Account>();
            foreach (Account a in AccountDirectory.Allowed()) accounts[a.Name] = a;
            Dictionary<string, AccountFigures> read = new Dictionary<string, AccountFigures>();

            foreach (CopyEngine engine in groups.Engines)
            {
                DashboardGroup g = new DashboardGroup { Settings = engine.GetSettings(), Status = engine.GetStatus() };
                data.Groups.Add(g);
                foreach (string name in new[] { g.Settings.MasterAccount }.Concat(g.Settings.FollowerAccounts).Where(n => n.Length > 0))
                {
                    AccountFigures f;
                    if (!read.TryGetValue(name, out f))
                    {
                        Account account;
                        accounts.TryGetValue(name, out account);
                        read[name] = f = account != null ? ReadAccount(account, dayStart) : new AccountFigures { Name = name };
                    }
                    g.Accounts.Add(new DashboardAccount { Figures = f, IsMaster = name == g.Settings.MasterAccount });
                }
                if (g.Status.Copying) SetTargets(g, data);
            }

            List<AccountFigures> withPnl = read.Values.Where(f => f.TotalPnl != null).ToList();
            data.Accounts = read.Count;
            data.AccountsWithPnl = withPnl.Count;
            data.MixedCurrencies = withPnl.Select(f => f.Currency).Distinct().Count() > 1;
            if (withPnl.Count > 0 && !data.MixedCurrencies) data.TotalPnl = withPnl.Sum(f => f.TotalPnl);
            return data;
        }

        // Without a connected Master its position, and so every target, is unknown
        private static void SetTargets(DashboardGroup g, DashboardData data)
        {
            DashboardAccount master = g.Accounts.FirstOrDefault(a => a.IsMaster);
            foreach (DashboardAccount follower in g.Accounts.Where(a => !a.IsMaster))
            {
                if (master != null && master.Figures.Connected)
                    follower.Targets = master.Figures.Positions.ToDictionary(p => p.Key, p => g.Settings.FollowerTarget(p.Value));
                data.CopyingFollowers++;
                if (follower.IsInSync) data.InSync++;
            }
        }

        private AccountFigures ReadAccount(Account a, DateTime dayStart)
        {
            AccountFigures f = new AccountFigures { Name = a.Name, Connected = AccountDirectory.IsConnected(a), Currency = a.Denomination };

            // Copied first, so that NinjaTrader's lists are locked only for a moment
            Position[] positions;
            lock (a.Positions) { positions = a.Positions.ToArray(); }
            Execution[] executions;
            lock (a.Executions) { executions = a.Executions.ToArray(); }
            Order[] orders;
            lock (a.Orders) { orders = a.Orders.ToArray(); }

            foreach (Position p in positions)
            {
                int signed = CopyEngine.SignedQty(p);
                if (signed != 0) f.Positions[p.Instrument.FullName] = signed;
            }
            f.Trades = ReadTrades(f, executions, dayStart);
            if (!f.Connected) return f;         // what is left is old

            f.WorkingOrders = orders.Count(o => CopyEngine.IsLive(o.OrderState));
            f.Unrealized = Money(a, AccountItem.UnrealizedProfitLoss);
            f.Realized = Money(a, AccountItem.RealizedProfitLoss);
            f.Balance = Money(a, AccountItem.CashValue);
            if (f.Balance == 0) f.Balance = null;       // NinjaTrader gives 0 for a figure it does not have. For P&L, 0 can be true
            return f;
        }

        private static double? Money(Account a, AccountItem item)
        {
            AccountItemEventArgs value = a.GetAccountItem(item, a.Denomination);
            return value == null || double.IsNaN(value.Value) || double.IsInfinity(value.Value) ? (double?)null : value.Value;
        }

        // An execution can show before the position it leads to, which would look like a position nobody can explain. So
        // new trades count once two reads in a row saw the same.
        private TradeStats ReadTrades(AccountFigures f, Execution[] executions, DateTime dayStart)
        {
            string sees = dayStart.Ticks + "|" + executions.Length + "|" + string.Join("|", f.Positions.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => p.Key + "=" + p.Value));
            KnownTrades k;
            if (!known.TryGetValue(f.Name, out k)) known[f.Name] = k = new KnownTrades { Seen = sees };
            bool settled = k.Seen == sees;
            k.Seen = sees;
            if (settled && k.CountedFrom != sees)
            {
                k.Stats = TradeStats.Calculate(executions.Where(x => x.Instrument != null && !x.IsSod && x.Quantity > 0 && x.MarketPosition != MarketPosition.Flat).Select(ToFill), f.Positions, dayStart);
                k.CountedFrom = sees;
            }
            return k.Stats;
        }

        private static Fill ToFill(Execution x)
        {
            return new Fill
            {
                Id = x.ExecutionId,
                Instrument = x.Instrument.FullName,
                Signed = x.MarketPosition == MarketPosition.Long ? x.Quantity : -x.Quantity,
                Price = x.Price,
                PointValue = x.Instrument.MasterInstrument.PointValue,
                Cost = x.Commission + x.Fee,
                Utc = ToUtc(x.Time)
            };
        }

        // NinjaTrader's times are in the time zone chosen in its options
        private static DateTime ToUtc(DateTime time)
        {
            TimeZoneInfo zone = Core.Globals.GeneralOptions.TimeZoneInfo ?? TimeZoneInfo.Local;
            time = DateTime.SpecifyKind(time, DateTimeKind.Unspecified);
            return TimeZoneInfo.ConvertTimeToUtc(zone.IsInvalidTime(time) ? time.AddHours(1) : time, zone);
        }
    }
}
