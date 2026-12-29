using System;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using NinjaTrader.Cbi;
using NinjaTrader.NinjaScript.AddOns.TradeCopier;

namespace TradeCopier.Tests
{
    internal static partial class ViewTests
    {
        /// <summary>Draws the pictures in docs/images, with demo data. Run with: screenshots folder</summary>
        public static void DocScreenshots(string folder)
        {
            Directory.CreateDirectory(folder);
            OnUiThread(() =>
            {
                using (Ui ui = new Ui(3, true))
                {
                    Account lead = ui.B.M, a = ui.B.F[0], b = ui.B.F[1];
                    Account lead2 = ui.B.AddAccount("Sim104"), c = ui.B.AddAccount("Sim105");
                    Account lead3 = ui.B.AddAccount("Sim106"), d = ui.B.AddAccount("Sim107");
                    ui.Save(0, DemoGroup("Morning", CopyGroupMode.Execution, lead, a, b));
                    ui.Save(1, DemoGroup("Brackets", CopyGroupMode.Order, lead2, c));
                    ui.Save(2, DemoGroup("Practice", CopyGroupMode.Execution, lead3, d));
                    foreach (Account x in new[] { lead, a, b, lead2, c, lead3, d }) x.CommissionEach = 1.24;

                    ui.Open(true);
                    ui.Click("Copying for Morning");
                    ui.Click("Copying for Brackets");
                    ui.Until(() => !ui.Engine(0).GetStatus().Enabling && !ui.Engine(1).GetStatus().Enabling, "copying on");

                    foreach (double move in new[] { 4, -2, 3, 5, -1.5 }) DemoTrade(ui, lead, move);
                    foreach (double move in new[] { 2.5, -1, 3 }) DemoTrade(ui, lead2, move);
                    DemoOrder(ui, lead, OrderAction.Buy, 2);
                    DemoOrder(ui, lead2, OrderAction.Buy, 1);
                    DemoOrder(ui, lead2, OrderAction.Sell, 1, OrderType.Limit, ui.B.Es.Last + 10, 0, "bracket");
                    DemoOrder(ui, lead2, OrderAction.Sell, 1, OrderType.StopMarket, 0, ui.B.Es.Last - 8, "bracket");

                    double[] realized = { 412.60, 412.60, 412.60, 217.56, 217.56, 0, 0 };
                    double[] open = { 150, 150, 150, 62.50, 62.50, 0, 0 };
                    int n = 0;
                    foreach (Account x in new[] { lead, a, b, lead2, c, lead3, d })
                    {
                        x.Money[AccountItem.RealizedProfitLoss] = realized[n];
                        x.Money[AccountItem.UnrealizedProfitLoss] = open[n];
                        x.Money[AccountItem.CashValue] = 50000 + realized[n];
                        n++;
                    }
                    Wait(ui, 2.5);
                    Shot(ui, folder, "dashboard");
                    ui.Click("Trading performance");
                    Shot(ui, folder, "performance");
                    ui.Click("Accounts");

                    b.RejectNext = 1;
                    DemoOrder(ui, lead, OrderAction.Buy, 1);
                    Wait(ui, 2.5);
                    Shot(ui, folder, "out-of-sync");

                    ui.Click("Copy Groups");
                    ui.SelectGroup("Practice");
                    Shot(ui, folder, "copy-groups");

                    DispatcherTimer t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
                    t.Tick += (s, e) => { t.Stop(); Shot(ui, folder, "reset"); ui.Find<Button>("No").RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent)); };
                    t.Start();
                    ui.Click("RESET Morning");

                    ui.Click("Logging");
                    ui.Check("Debug log", true);
                    DemoOrder(ui, lead, OrderAction.Sell, 1);
                    DemoOrder(ui, lead2, OrderAction.Buy, 1, OrderType.Limit, ui.B.Es.Last - 12);
                    Wait(ui, 1);
                    Shot(ui, folder, "logging");
                }
            });
        }

        private static CopyGroupSettings DemoGroup(string name, CopyGroupMode mode, Account master, params Account[] followers)
        {
            CopyGroupSettings s = new CopyGroupSettings { Name = name, Mode = mode, MasterAccount = master.Name };
            foreach (Account f in followers) s.FollowerAccounts.Add(f.Name);
            return s;
        }

        private static void DemoOrder(Ui ui, Account account, OrderAction action, int quantity,
            OrderType type = OrderType.Market, double limit = 0, double stop = 0, string oco = "")
        {
            ui.B.Place(account, action, quantity, type, limit, stop, oco);
            Wait(ui, 0.4);
        }

        private static void DemoTrade(Ui ui, Account master, double move)
        {
            DemoOrder(ui, master, OrderAction.Buy, 1);
            ui.B.Es.Last += move;
            DemoOrder(ui, master, OrderAction.Sell, 1);
        }

        private static void Wait(Ui ui, double seconds)
        {
            DateTime end = DateTime.UtcNow.AddSeconds(seconds);
            ui.Until(() => DateTime.UtcNow > end, "a pause");
        }

        private static void Shot(Ui ui, string folder, string name)
        {
            ui.Render(Path.Combine(folder, name + ".png"), 1060, 800, 2);
        }
    }
}
