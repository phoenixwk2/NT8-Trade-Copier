using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Threading;
using NinjaTrader.Cbi;
using NinjaTrader.NinjaScript.AddOns.TradeCopier;

namespace TradeCopier.Tests
{
    /// <summary>One test's own market, accounts and engine. Names are unique, so tests can run side by side.</summary>
    internal sealed class Bench : IDisposable, ICopyPrompts, ICopyLog
    {
        private static int next;
        private readonly string id;
        private readonly List<CopyEngine> engines = new List<CopyEngine>();

        public readonly FakeMarket Market = new FakeMarket();
        public readonly Instrument Es;
        public readonly Instrument Nq;
        public readonly Account M;
        public readonly List<Account> F = new List<Account>();
        public readonly CopyGroupSettings Settings = new CopyGroupSettings();
        public CopyEngine Engine;
        public readonly CopyFigures Figures = new CopyFigures();

        // Prompts: answers by caption fragment, default Yes
        public readonly Dictionary<string, PromptAnswer> Answers = new Dictionary<string, PromptAnswer>();
        public Action<string> OnLog;   // called on the logging thread, before the engine goes on
        public Action OnPrompt;     // runs once, while the next prompt is open
        public readonly List<string> Prompts = new List<string>();
        public readonly List<string> Warnings = new List<string>();
        public readonly List<string> Infos = new List<string>();
        private readonly List<string> log = new List<string>();
        private readonly List<string> debugLog = new List<string>();
        private readonly List<string> alerts = new List<string>();      // warnings and errors

        /// <param name="demo">Names fit for the documentation's screenshots. They are not unique, so for one bench at a time.</param>
        public Bench(int followers = 2, bool demo = false)
        {
            id = demo ? string.Empty : "T" + Interlocked.Increment(ref next) + "-";
            Es = new Instrument { FullName = id + (demo ? "ES 03-27" : "ES") };
            Nq = new Instrument { FullName = id + (demo ? "NQ 03-27" : "NQ") };
            M = AddAccount(demo ? "Sim101" : "M");
            for (int i = 1; i <= followers; i++) F.Add(AddAccount(demo ? "Sim" + (101 + i) : "F" + i));
            Settings.Name = id + "group";
            Settings.MasterAccount = M.Name;
            Settings.FollowerAccounts = F.Select(f => f.Name).ToList();
        }

        public Account AddAccount(string name)
        {
            Account a = new Account { Name = id + name, Market = Market, Connection = new Connection() };
            lock (Account.All) Account.All.Add(a);
            return a;
        }

        public CopyEngine NewEngine(CopyGroupSettings s)
        {
            CopyEngine e = new CopyEngine(s, this, Figures);
            LockRule.Locks[Private(e, "syncLock")] = true;
            engines.Add(e);
            return e;
        }

        // Debug is on unless a test turns it off, so that every test also proves the debug lines harmless
        public volatile bool DebugOn = true;
        bool ICopyLog.DebugOn { get { return DebugOn; } }
        void ICopyLog.Write(LogKind kind, string line)
        {
            lock (log)
            {
                if (kind == LogKind.Debug) { debugLog.Add(line); return; }
                log.Add(line);
                alerts.AddRange(kind == LogKind.Info ? new string[0] : new[] { kind + " " + line });
            }
            Action<string> h = OnLog;
            if (h != null) h(line);
        }

        /// <summary>Creates the engine from Settings on first use and turns copying on.</summary>
        public void Enable()
        {
            if (Engine == null) Engine = NewEngine(Settings);
            Engine.ToggleCopying(this);
            Until(() => !Engine.GetStatus().Enabling, "enable to finish");
            True(Engine.GetStatus().Copying, "copying should be ON. Warnings: " + string.Join(" / ", Warnings));
            Settle();
        }

        /// <summary>Tries to turn copying on and expects a refusal whose warning contains the text.</summary>
        public void EnableRefused(string warning)
        {
            if (Engine == null) Engine = NewEngine(Settings);
            Engine.ToggleCopying(this);
            Settle();
            True(!Engine.GetStatus().Copying && !Engine.GetStatus().Enabling, "copying should be refused");
            True(Warnings.Any(w => w.Contains(warning)), "expected a warning with '" + warning + "', got: " + string.Join(" / ", Warnings));
        }

        public void Reset() { Engine.Reset(this); Settle(); }
        public void Disable() { Engine.ToggleCopying(this); Settle(); }

        public Order Place(Account a, OrderAction action, int qty, OrderType type = OrderType.Market, double limit = 0, double stop = 0, string oco = "", string name = "", bool settle = true)
        {
            Order o = a.CreateOrder(Es, action, type, OrderEntry.Manual, TimeInForce.Gtc, qty, limit, stop, oco, name, DateTime.MaxValue, null);
            a.Submit(new[] { o });
            if (settle) Settle();
            return o;
        }

        public void Fill(Order o, int qty = int.MaxValue, bool settle = true)
        {
            Market.Post(() => Market.DoFill(o, qty, o.LimitPrice > 0 ? o.LimitPrice : o.StopPrice > 0 ? o.StopPrice : o.Instrument.Last));
            if (settle) Settle();
        }

        public void Modify(Order o, int qty, double limit, double stop, bool settle = true)
        {
            o.QuantityChanged = qty; o.LimitPriceChanged = limit; o.StopPriceChanged = stop;
            o.Account.Change(new[] { o });
            if (settle) Settle();
        }

        public void SetPosition(Account a, int signed) { Market.Post(() => FakeMarket.SetPosition(a, Es, signed)); Settle(); }

        /// <summary>Waits until the exchange and the engine's worker have both been idle for a moment.</summary>
        public void Settle(int quietMs = 120)
        {
            Stopwatch quiet = Stopwatch.StartNew(), total = Stopwatch.StartNew();
            int last = -1;
            while (quiet.ElapsedMilliseconds < quietMs)
            {
                int now; lock (log) now = log.Count;
                now += F.Concat(new[] { M }).Sum(a => a.Submits + a.Changes + a.Cancels);
                if (!Market.Idle || now != last || engines.Any(WorkerBusy)) { last = now; quiet.Restart(); }
                if (total.ElapsedMilliseconds > 15000) throw new Exception("did not settle\n" + Log);
                Thread.Sleep(5);
            }
        }

        public static object Private(CopyEngine e, string field)
        {
            return typeof(CopyEngine).GetField(field, BindingFlags.NonPublic | BindingFlags.Instance).GetValue(e);
        }

        private static bool WorkerBusy(CopyEngine e)
        {
            object q = Private(e, "jobQueue");
            return (int)q.GetType().GetProperty("Count").GetValue(q) > 0;
        }

        public void Until(Func<bool> condition, string what, int ms = 5000)
        {
            Stopwatch w = Stopwatch.StartNew();
            while (!condition())
            {
                if (w.ElapsedMilliseconds > ms) throw new Exception("timed out waiting for " + what + "\n" + Log);
                Thread.Sleep(5);
            }
        }

        public string Log { get { lock (log) return string.Join("\n", log); } }
        public string DebugLog { get { lock (log) return string.Join("\n", debugLog); } }
        public List<string> Alerts { get { lock (log) return alerts.ToList(); } }
        public bool OutOfSync { get { return Engine.GetStatus().OutOfSync; } }

        public void True(bool ok, string what) { if (!ok) throw new Exception(what + "\n--- log ---\n" + Log + "\n--- orders ---\n" + string.Join("\n", F.Concat(new[] { M }).SelectMany(a => a.AllOrders))); }
        public void Eq<T>(T expected, T actual, string what) { True(Equals(expected, actual), what + ": expected " + expected + ", got " + actual); }
        public void Nets(string what, params int[] expected) { Eq(string.Join(",", expected), string.Join(",", F.Select(f => f.Net(Es))), what + " (follower positions)"); }

        private PromptAnswer Answer(string caption, string text)
        {
            True(!Monitor.IsEntered(Private(Engine, "syncLock")), "prompt with lock held");
            Prompts.Add(caption + ": " + text);
            Action during = OnPrompt;
            OnPrompt = null;
            if (during != null) during();
            foreach (KeyValuePair<string, PromptAnswer> kv in Answers) if (caption.Contains(kv.Key)) return kv.Value;
            return PromptAnswer.Yes;
        }
        public bool Confirm(string text, string caption) { return Answer(caption, text) == PromptAnswer.Yes; }
        public PromptAnswer AskYesNoCancel(string text, string caption) { return Answer(caption, text); }
        public void Inform(string text) { Infos.Add(text); }
        public void Warn(string text) { Warnings.Add(text); }

        public void Dispose()
        {
            foreach (CopyEngine e in engines) e.Dispose();
            Market.Dispose();
        }
    }
}
