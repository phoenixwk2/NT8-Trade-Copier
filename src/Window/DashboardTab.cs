using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace NinjaTrader.NinjaScript.AddOns.TradeCopier
{
    /// <summary>The day's key figures, and a table with either the accounts or their trading performance. Read-only.</summary>
    internal sealed class DashboardTab : DockPanel
    {
        private const string None = "\u2013";

        private static readonly string[] AccountHeads = { "Account", "Connection", "Position", "Working orders", "Unrealized", "Realized", "Total P&L", "Balance" };
        private static readonly string[] TradeHeads = { "Account", "Trades", "Win rate", "Profit factor", "Avg win", "Avg loss", "Expectancy", "Max drawdown" };

        private readonly CopyGroups groups;
        private readonly DashboardReader reader;
        private readonly Tile pnl = new Tile("Total P&L today");
        private readonly Tile sync = new Tile("Followers in sync");
        private readonly Tile orders = new Tile("Orders");
        private readonly Tile slippage = new Tile("Average slippage");
        private readonly Tile delay = new Tile("Average copy delay");
        private readonly Button accountsButton = Theme.Button("Accounts");
        private readonly Button tradesButton = Theme.Button("Trading performance");
        private readonly Grid table = new Grid();

        private bool showTrades;
        private DashboardData data;
        private string stateShown;              // ON/OFF and Out of Sync of every group at the last read
        private bool reading, readAgain, detached, problemLogged;
        private string tableShape;              // what the table's rows were built for
        private readonly List<TextBlock[]> cells = new List<TextBlock[]>();
        private readonly List<GroupHead> heads = new List<GroupHead>();

        private sealed class Tile : Border
        {
            public readonly TextBlock Value = Theme.Label(None, null, true);
            public readonly TextBlock Note = Theme.Label("", Theme.Dim);

            public Tile(string name)
            {
                Background = Theme.Head;
                BorderBrush = Theme.Line;
                BorderThickness = new Thickness(1);
                Padding = new Thickness(12, 7, 12, 8);
                Margin = new Thickness(4, 0, 4, 0);
                Value.FontSize = 21;
                StackPanel panel = new StackPanel();
                panel.Children.Add(Theme.Label(name, Theme.Dim));
                panel.Children.Add(Value);
                panel.Children.Add(Note);
                Child = panel;
            }

            public void Set(string value, string note, bool warn = false)
            {
                Value.Text = value;
                Note.Text = (warn ? "\u26A0 " : string.Empty) + note;
                Note.Foreground = warn ? Theme.Amber : Theme.Dim;
            }
        }

        private sealed class GroupHead
        {
            public StackPanel Panel;
            public string Shown;
        }

        public DashboardTab(CopyGroups groups)
        {
            this.groups = groups;
            reader = new DashboardReader(groups);

            Grid tiles = new Grid { Margin = new Thickness(6, 10, 6, 0) };
            foreach (Tile t in new[] { pnl, sync, orders, slippage, delay })
            {
                tiles.ColumnDefinitions.Add(new ColumnDefinition());
                Theme.Place(tiles, t, 0, tiles.Children.Count);
            }
            SetDock(tiles, Dock.Top);
            Children.Add(tiles);

            StackPanel choice = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(10, 12, 10, 8) };
            choice.Children.Add(accountsButton);
            choice.Children.Add(tradesButton);
            accountsButton.Click += (s, e) => ShowTable(false);
            tradesButton.Click += (s, e) => ShowTable(true);
            SetDock(choice, Dock.Top);
            Children.Add(choice);

            Border frame = new Border { BorderBrush = Theme.Line, BorderThickness = new Thickness(1), VerticalAlignment = VerticalAlignment.Top, Child = table };
            ScrollViewer scroll = Theme.Scroll(frame);
            scroll.Margin = new Thickness(10, 0, 10, 10);
            Children.Add(scroll);
            ShowTable(false);
        }

        public void Detach() { detached = true; }

        #region Reading

        /// <summary>Reads again if a group was turned on or off, or went in or out of sync, since the last read.</summary>
        public void RefreshIfChanged()
        {
            if (State() != stateShown) Refresh();
        }

        /// <summary>Reads on another thread, because this one also draws charts, and then shows the result.</summary>
        public void Refresh()
        {
            if (detached || Visibility != Visibility.Visible) return;
            if (reading)
            {
                readAgain = true;
                return;
            }
            reading = true;
            stateShown = State();
            Task.Run(() =>
            {
                DashboardData result = null;
                Exception problem = null;
                try { result = reader.Read(); }
                catch (Exception exc) { problem = exc; }
                Dispatcher.InvokeAsync(() => OnRead(result, problem));
            });
        }

        private void OnRead(DashboardData result, Exception problem)
        {
            reading = false;
            if (detached) return;
            if (result != null)
            {
                data = result;
                problemLogged = false;
                Show();
            }
            else if (!problemLogged)
            {
                problemLogged = true;       // not again every second
                groups.Log.Write(LogKind.Warning, "WARNING: The Dashboard could not be refreshed and shows older figures: " + problem.Message);
            }
            if (!readAgain) return;
            readAgain = false;
            Refresh();
        }

        private string State()
        {
            return string.Join("|", groups.Engines.Select(e => e.GetStatus()).Select(s => s.Copying + "," + s.Enabling + "," + s.OutOfSync));
        }

        #endregion

        #region Showing

        private void ShowTable(bool trades)
        {
            showTrades = trades;
            Choose(accountsButton, !trades);
            Choose(tradesButton, trades);
            if (data != null) Show();
        }

        private static void Choose(Button b, bool chosen)
        {
            b.Background = chosen ? Theme.Chosen : Theme.Outer;
        }

        private void Show()
        {
            ShowTiles();

            string[] columns = showTrades ? TradeHeads : AccountHeads;
            string shape = showTrades + "\n" + string.Join("\n", data.Groups.Select(g => "group\n" + string.Join("\n", g.Accounts.Select(a => a.IsMaster + a.Figures.Name))));
            if (shape != tableShape)
            {
                tableShape = shape;
                BuildTable(columns);
            }

            int row = 0;
            for (int i = 0; i < data.Groups.Count; i++)
            {
                ShowHead(heads[i], data.Groups[i]);
                foreach (DashboardAccount a in data.Groups[i].Accounts)
                {
                    if (showTrades) ShowTrades(cells[row++], a);
                    else ShowAccount(cells[row++], a);
                }
            }
        }

        private void ShowTiles()
        {
            string accounts = data.AccountsWithPnl == data.Accounts ? Count(data.Accounts, "account") : data.AccountsWithPnl + " of " + Count(data.Accounts, "account");
            pnl.Set(data.TotalPnl != null ? Signed(data.TotalPnl) : None, data.MixedCurrencies ? "different currencies" : accounts);

            int off = data.CopyingFollowers - data.InSync;
            if (data.CopyingFollowers == 0) sync.Set(None, "nothing is copying");
            else sync.Set(data.InSync + " of " + data.CopyingFollowers, off == 0 ? "all match their target" : off + (off == 1 ? " does not match" : " do not match"), off > 0);

            CopyFigures.Totals c = data.Copied;
            orders.Set(c.Filled + " filled", c.Sent + " sent, " + c.Failed + " failed", c.Failed > 0);

            double? ticks = c.AverageSlippage != null ? Math.Round(c.AverageSlippage.Value, 2) : (double?)null;
            slippage.Set(ticks != null ? ticks.Value.ToString("+0.##;-0.##;0", CultureInfo.InvariantCulture) + " ticks" : None,
                ticks == null ? "no copies yet" : (ticks > 0 ? "worse, " : ticks < 0 ? "better, " : string.Empty) + Count(c.SlippageFills, "fill"));
            delay.Set(c.AverageDelayMs != null ? c.AverageDelayMs.Value.ToString("0", CultureInfo.InvariantCulture) + " ms" : None,
                c.AverageDelayMs != null ? Count(c.DelayFills, "fill") : "Execution Mode only");
        }

        private void BuildTable(string[] columns)
        {
            table.Children.Clear();
            table.RowDefinitions.Clear();
            table.ColumnDefinitions.Clear();
            cells.Clear();
            heads.Clear();

            int stretched = showTrades ? 0 : 2;     // the account's name, or its positions
            for (int i = 0; i < columns.Length; i++)
                table.ColumnDefinitions.Add(new ColumnDefinition { Width = i == stretched ? new GridLength(1, GridUnitType.Star) : GridLength.Auto });

            AddLine(Theme.Head);
            for (int i = 0; i < columns.Length; i++) AddCell(Theme.Label(columns[i], Theme.Dim, true), i);

            foreach (DashboardGroup g in data.Groups)
            {
                AddLine(Theme.Head);
                GroupHead head = new GroupHead { Panel = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(10, 5, 10, 5) } };
                Grid.SetColumnSpan(head.Panel, columns.Length);
                Theme.Place(table, head.Panel, table.RowDefinitions.Count - 1, 0);
                heads.Add(head);

                foreach (DashboardAccount a in g.Accounts)
                {
                    AddLine(null);
                    TextBlock[] row = new TextBlock[columns.Length];
                    for (int i = 0; i < columns.Length; i++) AddCell(row[i] = Theme.Label(""), i);
                    if (!showTrades) row[2].TextWrapping = TextWrapping.Wrap;       // in a narrow window
                    row[0].Text = a.Figures.Name + (a.IsMaster ? "  (Master)" : string.Empty);
                    row[0].ToolTip = row[0].Text;
                    row[0].MaxWidth = 210;
                    row[0].HorizontalAlignment = HorizontalAlignment.Left;
                    if (!a.IsMaster) row[0].Margin = new Thickness(26, 6, 10, 6);
                    cells.Add(row);
                }
            }
        }

        private void AddLine(Brush back)
        {
            table.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto, MinHeight = 31 });
            int n = table.RowDefinitions.Count - 1;
            Border line = new Border { Background = back, BorderBrush = Theme.Line, BorderThickness = new Thickness(0, n > 0 ? 1 : 0, 0, 0) };
            Grid.SetColumnSpan(line, table.ColumnDefinitions.Count);
            Theme.Place(table, line, n, 0);
        }

        private void AddCell(TextBlock t, int column)
        {
            t.Margin = new Thickness(10, 6, 10, 6);
            if (column > (showTrades ? 0 : 2)) t.TextAlignment = TextAlignment.Right;
            Theme.Place(table, t, table.RowDefinitions.Count - 1, column);
        }

        private static void ShowHead(GroupHead head, DashboardGroup g)
        {
            string shown = g.Settings.Name + "|" + g.Settings.Mode + "|" + g.Status.Copying + "|" + g.Status.Enabling + "|" + g.Status.OutOfSync;
            if (shown == head.Shown) return;
            head.Shown = shown;
            head.Panel.Children.Clear();
            head.Panel.Children.Add(Theme.Label(g.Settings.Name, null, true));
            TextBlock mode = Theme.Label(g.Settings.Mode + " Mode", Theme.Dim);
            mode.Margin = new Thickness(10, 0, 10, 0);
            head.Panel.Children.Add(mode);
            foreach (Border pill in Theme.StatusPills(g.Status, false)) head.Panel.Children.Add(pill);
        }

        private static void ShowAccount(TextBlock[] row, DashboardAccount a)
        {
            AccountFigures f = a.Figures;
            Set(row[1], f.Connected ? "Connected" : "Not connected", !f.Connected);
            Set(row[2], Positions(a), f.Connected && a.Targets != null && !a.IsInSync);
            Set(row[3], f.Connected ? f.WorkingOrders.ToString() : string.Empty);
            Set(row[4], Signed(f.Unrealized));
            Set(row[5], Signed(f.Realized));
            Set(row[6], Signed(f.TotalPnl));
            Set(row[7], f.Balance != null ? f.Balance.Value.ToString("#,0.00", CultureInfo.InvariantCulture) : string.Empty);
        }

        private static void ShowTrades(TextBlock[] row, DashboardAccount a)
        {
            TradeStats t = a.Figures.Trades;
            Set(row[1], t.Trades > 0 ? t.Trades.ToString() : None);
            Set(row[2], t.WinRate != null ? (t.WinRate.Value * 100).ToString("0", CultureInfo.InvariantCulture) + "%" : None);
            Set(row[3], t.ProfitFactor == null ? None : double.IsInfinity(t.ProfitFactor.Value) ? "no losses" : t.ProfitFactor.Value.ToString("0.00", CultureInfo.InvariantCulture));
            Set(row[4], t.AverageWin != null ? Signed(t.AverageWin) : None);
            Set(row[5], t.AverageLoss != null ? Signed(t.AverageLoss) : None);
            Set(row[6], t.Expectancy != null ? Signed(t.Expectancy) : None);
            Set(row[7], t.Trades > 0 ? Signed(t.MaxDrawdown) : None);
        }

        // One line per instrument
        private static string Positions(DashboardAccount a)
        {
            if (!a.Figures.Connected) return string.Empty;
            List<string> lines = new List<string>();
            foreach (string i in a.Instruments)
            {
                int held = a.Held(i);
                string text = i + "  " + CopyEngine.FormatPos(held);
                if (a.Targets != null)
                {
                    int target = a.Target(i);
                    text += held * target > 0 ? " of " + Math.Abs(target) : ", target " + CopyEngine.FormatPos(target);
                    if (held != target) text = "\u26A0 " + text;
                }
                lines.Add(text);
            }
            return lines.Count > 0 ? string.Join("\n", lines) : "Flat";
        }

        private static string Signed(double? money)
        {
            return money != null ? money.Value.ToString("+#,0.00;-#,0.00;0.00", CultureInfo.InvariantCulture) : string.Empty;
        }

        private static string Count(int n, string what) { return n + " " + what + (n == 1 ? string.Empty : "s"); }

        private static void Set(TextBlock t, string text, bool warn = false)
        {
            t.Text = text;
            t.Foreground = warn ? Theme.Amber : Theme.Text;
        }

        #endregion
    }
}
