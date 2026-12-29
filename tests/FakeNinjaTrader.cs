// A small stand-in for the parts of NinjaTrader the engine uses. Each FakeMarket has one exchange thread that applies
// submits, changes and cancels in order and raises events, as NinjaTrader does, on a thread the engine does not own.
//
// Checked against NinjaTrader's logs of Sim accounts, 2026-12-27 and 28 (249 orders):
//   limit, market   Submitted, Accepted, Working, Filled     change: ChangeSubmitted, Accepted, Working
//   stop, MIT       Submitted, Accepted                      change: ChangeSubmitted, Accepted
//   any             CancelSubmitted, Cancelled
//   a fill          the order, then the execution, then the position (see FillLagMs)
// Not in those logs, so still assumptions: part fills, rejections, a triggered stop, disconnects and live brokers.
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;

namespace NinjaTrader.Core
{
    public static class Globals
    {
        public static readonly DateTime MaxDate = new DateTime(2099, 12, 1);
        public static readonly GeneralOptions GeneralOptions = new GeneralOptions();
    }

    public class GeneralOptions { public TimeZoneInfo TimeZoneInfo = TimeZoneInfo.FindSystemTimeZoneById("Tokyo Standard Time"); }
}

namespace NinjaTrader.NinjaScript
{
    public static class NinjaScript
    {
        /// <summary>What was sent to NinjaTrader's Log tab, by all tests.</summary>
        public static readonly ConcurrentQueue<string> LogTab = new ConcurrentQueue<string>();
        public static void Log(string text, NinjaTrader.Cbi.LogLevel level) { LogTab.Enqueue(level + " " + text); }
    }
}

namespace NinjaTrader.Gui.Tools
{
    public static class NTWindow
    {
        // As NinjaTrader 8.1.9.1 does when it exits: its windows are closed from a lambda inside ApplicationExit
        public static void ApplicationExit(Action closeWindow)
        {
            bool done = false;
            // Work after the call keeps the lambda on the stack in a Release build, where NinjaTrader's also is
            Action queued = () => { closeWindow(); done = true; };
            queued();
            GC.KeepAlive(done);
        }
    }
}

namespace NinjaTrader.Cbi
{
    public enum ConnectionStatus { Disconnected, Disconnecting, ConnectionLost, Connected, Connecting }
    public enum OrderState { Accepted, Cancelled, Filled, Initialized, PartFilled, CancelSubmitted, ChangeSubmitted, Submitted, TriggerPending, Rejected, Working, CancelPending, ChangePending, Suspended, AcceptedByRisk, Unknown }
    public enum OrderType { Limit, Market, MIT, StopLimit, StopMarket, Unknown }
    public enum OrderAction { Buy, BuyToCover, Sell, SellShort }
    public enum MarketPosition { Long, Short, Flat }
    public enum OrderEntry { Automated, Manual }
    public enum TimeInForce { Day, Gtc, Ioc, Opg, Gtd }
    public enum Provider { Simulator, Provider1 }
    public enum ErrorCode { NoError, OrderRejected }
    public enum Currency { UsDollar, Euro }
    public enum AccountItem { CashValue, RealizedProfitLoss, UnrealizedProfitLoss }
    public class AccountItemEventArgs : EventArgs { public double Value; }
    public enum LogLevel { Alert, Information, Warning, Error }
    public class CustomOrder { }

    /// <summary>Fails the run if the engine reads or calls NinjaTrader while holding its bookkeeping lock.</summary>
    public static class LockRule
    {
        public static readonly ConcurrentDictionary<object, bool> Locks = new ConcurrentDictionary<object, bool>();
        public static readonly ConcurrentQueue<string> Violations = new ConcurrentQueue<string>();

        public static void Check(string what)
        {
            foreach (object l in Locks.Keys)
                if (Monitor.IsEntered(l))
                    Violations.Enqueue(what + "\n" + Environment.StackTrace);
        }
    }

    public class MasterInstrument { public double TickSize = 0.25, PointValue = 50; }

    public class Instrument
    {
        public string FullName;
        public MasterInstrument MasterInstrument = new MasterInstrument();
        public double Last = 5000;
    }

    public class ConnectionStatusEventArgs : EventArgs
    {
        public Connection Connection;
        public ConnectionStatus Status;
    }

    public class Connection
    {
        public static event EventHandler<ConnectionStatusEventArgs> ConnectionStatusUpdate;
        private ConnectionStatus status = ConnectionStatus.Connected;

        public ConnectionStatus Status { get { LockRule.Check("Connection.Status"); return status; } }

        public void Set(ConnectionStatus s)
        {
            status = s;
            EventHandler<ConnectionStatusEventArgs> h = ConnectionStatusUpdate;
            if (h != null) h(this, new ConnectionStatusEventArgs { Connection = this, Status = s });
        }
    }

    public class Position
    {
        public Instrument Instrument;
        public int Signed;
        public MarketPosition MarketPosition { get { return Signed > 0 ? MarketPosition.Long : Signed < 0 ? MarketPosition.Short : MarketPosition.Flat; } }
        public int Quantity { get { return Math.Abs(Signed); } }
    }

    public class Execution
    {
        public Order Order;
        public Account Account;
        public Instrument Instrument;
        public string ExecutionId;
        public MarketPosition MarketPosition;
        public int Quantity;
        public double Price, Commission, Fee;
        public bool IsSod;
        public DateTime Time;       // in the time zone of GeneralOptions
    }

    public class Order
    {
        internal OrderState state = OrderState.Initialized;
        public Account Account;
        public Instrument Instrument;
        public OrderAction OrderAction;
        public OrderType OrderType;
        public TimeInForce TimeInForce;
        public string Name, Oco, OrderId;
        public int Quantity, QuantityChanged, Filled;
        public double LimitPrice, LimitPriceChanged, StopPrice, StopPriceChanged, AverageFillPrice;

        public OrderState OrderState { get { LockRule.Check("Order.OrderState"); return state; } }
        public int Dir { get { return OrderAction == OrderAction.Buy || OrderAction == OrderAction.BuyToCover ? 1 : -1; } }
        public bool Live { get { return state != OrderState.Filled && state != OrderState.Cancelled && state != OrderState.Rejected && state != OrderState.Initialized; } }
        public override string ToString()
        {
            return Account.Name + " " + OrderAction + " " + Quantity + " " + OrderType + " L" + LimitPrice + " S" + StopPrice + " " + state + " " + Name + " oco=" + Oco;
        }
    }

    public class OrderEventArgs : EventArgs { public Order Order; public OrderState OrderState; public double AverageFillPrice; public ErrorCode Error; }
    public class ExecutionEventArgs : EventArgs { public Execution Execution; }
    public class PositionEventArgs : EventArgs { public Position Position; }

    public class Account
    {
        public static readonly Collection<Account> All = new Collection<Account>();

        public string Name;
        public Provider Provider = Provider.Simulator;
        public Connection Connection;
        public FakeMarket Market;
        public readonly Collection<Order> Orders = new Collection<Order>();
        public readonly Collection<Position> Positions = new Collection<Position>();
        public readonly Collection<Execution> Executions = new Collection<Execution>();

        public event EventHandler<OrderEventArgs> OrderUpdate;
        public event EventHandler<ExecutionEventArgs> ExecutionUpdate;
        public event EventHandler<PositionEventArgs> PositionUpdate;

        public Currency Denomination;
        public readonly ConcurrentDictionary<AccountItem, double> Money = new ConcurrentDictionary<AccountItem, double>();
        public AccountItemEventArgs GetAccountItem(AccountItem item, Currency currency)
        {
            LockRule.Check("GetAccountItem");
            double value;
            return currency == Denomination && Money.TryGetValue(item, out value) ? new AccountItemEventArgs { Value = value } : null;
        }

        // Test controls
        public double CommissionEach;           // per contract
        public int RejectNext;                  // reject this many submits
        public volatile bool HoldMarketOrders;  // market orders stay Working
        public volatile bool IgnoreCancels;
        public volatile int FillLagMs;          // the order shows a fill this long before the execution and position do
        public volatile bool RejectChanges;     // the order goes on as it was
        public int Submits, Changes, Cancels;
        internal readonly HashSet<string> SpentOco = new HashSet<string>();

        public Order CreateOrder(Instrument i, OrderAction a, OrderType t, OrderEntry e, TimeInForce tif, int qty,
            double limit, double stop, string oco, string name, DateTime gtd, CustomOrder c)
        {
            LockRule.Check("CreateOrder");
            if (qty <= 0) throw new ArgumentException("quantity");
            return new Order
            {
                Account = this, Instrument = i, OrderAction = a, OrderType = t, TimeInForce = tif, Name = name, Oco = oco ?? "",
                OrderId = Guid.NewGuid().ToString("N"), Quantity = qty, QuantityChanged = qty,
                LimitPrice = limit, LimitPriceChanged = limit, StopPrice = stop, StopPriceChanged = stop
            };
        }

        public void Submit(IEnumerable<Order> orders)
        {
            LockRule.Check("Submit");
            foreach (Order o in orders.ToArray())
            {
                Interlocked.Increment(ref Submits);
                lock (Orders) Orders.Add(o);
                Market.Post(() => Market.DoSubmit(o));
            }
        }

        public void Change(IEnumerable<Order> orders)
        {
            LockRule.Check("Change");
            foreach (Order o in orders.ToArray())
            {
                Interlocked.Increment(ref Changes);
                int q = o.QuantityChanged; double l = o.LimitPriceChanged, s = o.StopPriceChanged;
                Market.Post(() => Market.DoChange(o, q, l, s));
            }
        }

        public void Cancel(IEnumerable<Order> orders)
        {
            LockRule.Check("Cancel");
            foreach (Order o in orders.ToArray())
            {
                Interlocked.Increment(ref Cancels);
                if (!IgnoreCancels) Market.Post(() => Market.DoCancel(o));
            }
        }

        internal void Raise(Order o, OrderState s, ErrorCode e = ErrorCode.NoError)
        {
            o.state = s;
            EventHandler<OrderEventArgs> h = OrderUpdate;
            if (h != null) h(this, new OrderEventArgs { Order = o, OrderState = s, AverageFillPrice = o.AverageFillPrice, Error = e });
        }

        internal void Raise(Execution x)
        {
            EventHandler<ExecutionEventArgs> h = ExecutionUpdate;
            if (h != null) h(this, new ExecutionEventArgs { Execution = x });
        }

        internal void Raise(Position p)
        {
            EventHandler<PositionEventArgs> h = PositionUpdate;
            if (h != null) h(this, new PositionEventArgs { Position = p });
        }

        public int Net(Instrument i)
        {
            lock (Positions) { Position p = Positions.FirstOrDefault(x => x.Instrument == i); return p == null ? 0 : p.Signed; }
        }

        public List<Order> LiveOrders { get { lock (Orders) return Orders.Where(o => o.Live).ToList(); } }
        public List<Order> AllOrders { get { lock (Orders) return Orders.ToList(); } }
    }

    public class FakeMarket : IDisposable
    {
        private readonly BlockingCollection<Action> work = new BlockingCollection<Action>();
        private int pending;

        public FakeMarket()
        {
            new Thread(() => { foreach (Action a in work.GetConsumingEnumerable()) { a(); Interlocked.Decrement(ref pending); } }) { IsBackground = true, Name = "exchange" }.Start();
        }

        public bool Idle { get { return Volatile.Read(ref pending) == 0; } }
        public void Post(Action a) { Interlocked.Increment(ref pending); work.Add(a); }
        public void Dispose() { work.CompleteAdding(); }

        internal void DoSubmit(Order o)
        {
            Account a = o.Account;
            a.Raise(o, OrderState.Submitted);
            bool spent; lock (a.SpentOco) spent = o.Oco != "" && a.SpentOco.Contains(o.Oco);
            if (a.RejectNext > 0 || spent)
            {
                if (!spent) a.RejectNext--;
                End(o, OrderState.Rejected);
                return;
            }
            a.Raise(o, OrderState.Accepted);
            if (!Triggered(o)) a.Raise(o, OrderState.Working);
            if (o.OrderType == OrderType.Market && !a.HoldMarketOrders)
                DoFill(o, o.Quantity, o.Instrument.Last);
        }

        internal void DoChange(Order o, int q, double l, double s)
        {
            if (!o.Live) return;
            o.Account.Raise(o, OrderState.ChangeSubmitted);
            if (!o.Account.RejectChanges) { o.Quantity = q; o.LimitPrice = l; o.StopPrice = s; }
            if (o.Filled > 0) { o.Account.Raise(o, OrderState.PartFilled); return; }     // not seen in a NinjaTrader log
            o.Account.Raise(o, OrderState.Accepted);
            if (!Triggered(o)) o.Account.Raise(o, OrderState.Working);
        }

        // NinjaTrader's Sim leaves stop and MIT orders Accepted; only limit and market orders go on to Working
        private static bool Triggered(Order o)
        {
            return o.OrderType == OrderType.StopMarket || o.OrderType == OrderType.StopLimit || o.OrderType == OrderType.MIT;
        }

        internal void DoCancel(Order o)
        {
            if (!o.Live) return;
            o.Account.Raise(o, OrderState.CancelSubmitted);
            End(o, OrderState.Cancelled);
        }

        internal void DoFill(Order o, int qty, double price)
        {
            if (!o.Live) return;
            Account a = o.Account;
            qty = Math.Min(qty, o.Quantity - o.Filled);
            o.AverageFillPrice = (o.AverageFillPrice * o.Filled + price * qty) / (o.Filled + qty);
            o.Filled += qty;
            bool done = o.Filled >= o.Quantity;
            Execution x = new Execution { Order = o, Account = a, Instrument = o.Instrument, ExecutionId = Guid.NewGuid().ToString("N"),
                MarketPosition = o.Dir > 0 ? MarketPosition.Long : MarketPosition.Short, Quantity = qty, Price = price,
                Commission = qty * a.CommissionEach, Time = TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, NinjaTrader.Core.Globals.GeneralOptions.TimeZoneInfo) };
            if (done) End(o, OrderState.Filled); else a.Raise(o, OrderState.PartFilled);
            if (a.FillLagMs > 0) Thread.Sleep(a.FillLagMs);
            lock (a.Executions) a.Executions.Add(x);
            SetPosition(a, o.Instrument, a.Net(o.Instrument) + o.Dir * qty);
            a.Raise(x);
        }

        internal static void SetPosition(Account a, Instrument i, int signed)
        {
            Position p;
            lock (a.Positions)
            {
                p = a.Positions.FirstOrDefault(q => q.Instrument == i);
                if (p == null) a.Positions.Add(p = new Position { Instrument = i });
                p.Signed = signed;
                if (signed == 0) a.Positions.Remove(p);
            }
            a.Raise(p);
        }

        private void End(Order o, OrderState s)
        {
            Account a = o.Account;
            a.Raise(o, s, s == OrderState.Rejected ? ErrorCode.OrderRejected : ErrorCode.NoError);
            if (o.Oco == "") return;
            lock (a.SpentOco) a.SpentOco.Add(o.Oco);
            if (s == OrderState.Rejected) return;
            foreach (Order sib in a.LiveOrders.Where(x => x != o && x.Oco == o.Oco).ToList())
                DoCancel(sib);
        }
    }
}
