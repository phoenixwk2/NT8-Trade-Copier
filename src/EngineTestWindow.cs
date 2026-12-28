using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using NinjaTrader.Cbi;

namespace NinjaTrader.NinjaScript.AddOns.TradeCopier
{
    /// <summary>
    /// TEMPORARY: drives the engine for build step 2 and is replaced by the real window in step 3. Lists simulation
    /// accounts only and saves nothing.
    /// </summary>
    public class EngineTestWindow : Window
    {
        private const int MaxLogLines = 500;

        private readonly List<CopyEngine> engines;
        private readonly FileLog log;
        private readonly List<GroupPanel> panels = new List<GroupPanel>();
        private readonly ListBox logList = new ListBox { FontFamily = new FontFamily("Consolas"), FontSize = 11 };
        private bool skipWarning;

        public EngineTestWindow(List<CopyEngine> engines, FileLog log)
        {
            this.engines = engines;
            this.log = log;

            Title = "Trade Copier - engine test (Sim accounts only)";
            Width = 900;
            Height = 800;
            Background = SystemColors.ControlBrush;

            Grid grid = new Grid();
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            for (int i = 0; i < engines.Count; i++)
            {
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                GroupPanel panel = new GroupPanel(this, engines[i]);
                panels.Add(panel);
                Grid.SetColumn(panel, i);
                grid.Children.Add(panel);
            }
            Grid.SetRow(logList, 1);
            Grid.SetColumnSpan(logList, engines.Count);
            grid.Children.Add(logList);
            Content = grid;

            log.LineWritten += OnLogLine;
            Closing += (s, e) =>
            {
                if (skipWarning || !engines.Any(x => x.GetStatus().Copying)) return;
                e.Cancel = MessageBox.Show(this, "Copying stays ON after this window closes.\n\nClose the window anyway?",
                    "Trade Copier", MessageBoxButton.OKCancel, MessageBoxImage.Warning) != MessageBoxResult.OK;
            };
            Closed += (s, e) =>
            {
                log.LineWritten -= OnLogLine;
                foreach (GroupPanel p in panels) p.Detach();
            };
        }

        public void CloseWithoutWarning()
        {
            skipWarning = true;
            Close();
        }

        private void OnLogLine(string line)
        {
            Dispatcher.InvokeAsync(() =>
            {
                logList.Items.Add(line);
                while (logList.Items.Count > MaxLogLines) logList.Items.RemoveAt(0);
                logList.ScrollIntoView(line);
            });
        }

        private sealed class GroupPanel : StackPanel, ICopyPrompts
        {
            private readonly Window owner;
            private readonly CopyEngine engine;
            private readonly StackPanel inputs = new StackPanel();
            private readonly ComboBox master = new ComboBox();
            private readonly ListBox followers = new ListBox { SelectionMode = SelectionMode.Multiple, Height = 110 };
            private readonly ComboBox mode = new ComboBox();
            private readonly CheckBox useMultiplier = new CheckBox { Content = "Use quantity multiplier" };
            private readonly CheckBox autoCorrect = new CheckBox { Content = "Auto-Correct" };
            private readonly CheckBox missedEntries = new CheckBox { Content = "Correct missed entries" };
            private readonly TextBox multiplier = new TextBox();
            private readonly TextBox maxPosition = new TextBox();
            private readonly TextBox throttle = new TextBox();
            private readonly TextBox interval = new TextBox();
            private readonly TextBox settle = new TextBox();
            private readonly TextBox attempts = new TextBox();
            private readonly TextBox cooldown = new TextBox();
            private readonly Button copyButton = new Button { Height = 28, Foreground = Brushes.White, FontWeight = FontWeights.Bold };
            private readonly Button resetButton = new Button { Height = 28, Content = "RESET" };
            private readonly TextBlock status = new TextBlock { TextWrapping = TextWrapping.Wrap, MinHeight = 34 };

            public GroupPanel(Window owner, CopyEngine engine)
            {
                this.owner = owner;
                this.engine = engine;
                Margin = new Thickness(8);

                CopyGroupSettings s = engine.GetSettings();
                Children.Add(new TextBlock { Text = s.Name, FontWeight = FontWeights.Bold });

                Button refresh = new Button { Content = "Refresh account list" };
                refresh.Click += (o, e) => LoadAccounts(ReadLists());
                inputs.Children.Add(refresh);
                AddRow("Master", master);
                AddRow("Followers", followers);
                mode.Items.Add(CopyGroupMode.Execution);
                mode.Items.Add(CopyGroupMode.Order);
                AddRow("Mode", mode);
                inputs.Children.Add(useMultiplier);
                AddRow("Multiplier", multiplier);
                AddRow("Max position", maxPosition);
                AddRow("Modify throttle (ms)", throttle);
                inputs.Children.Add(autoCorrect);
                inputs.Children.Add(missedEntries);
                AddRow("Interval (s)", interval);
                AddRow("Settle (s)", settle);
                AddRow("Max attempts", attempts);
                AddRow("Cooldown (s)", cooldown);
                Children.Add(inputs);
                Children.Add(copyButton);
                Children.Add(resetButton);
                Children.Add(status);

                LoadAccounts(s);
                mode.SelectedItem = s.Mode;
                useMultiplier.IsChecked = s.UseQuantityMultiplier;
                multiplier.Text = s.QuantityMultiplier.ToString(CultureInfo.InvariantCulture);
                maxPosition.Text = s.MaxPositionPerAccount.ToString();
                throttle.Text = s.ModifyThrottleMs.ToString();
                autoCorrect.IsChecked = s.AutoCorrect;
                missedEntries.IsChecked = s.CorrectMissedEntries;
                interval.Text = s.AutoCorrectIntervalSec.ToString();
                settle.Text = s.AutoCorrectSettleSec.ToString();
                attempts.Text = s.AutoCorrectMaxAttempts.ToString();
                cooldown.Text = s.AutoCorrectCooldownSec.ToString();

                copyButton.Click += (o, e) => { if (ApplySettings()) engine.ToggleCopying(this); };
                resetButton.Click += (o, e) => OnReset();
                engine.StatusChanged += PostStatus;
                ShowStatus();
            }

            public void Detach()
            {
                engine.StatusChanged -= PostStatus;
            }

            private void AddRow(string label, UIElement input)
            {
                DockPanel row = new DockPanel { Margin = new Thickness(0, 2, 0, 0) };
                TextBlock text = new TextBlock { Text = label, Width = 130 };
                DockPanel.SetDock(text, Dock.Left);
                row.Children.Add(text);
                row.Children.Add(input);
                inputs.Children.Add(row);
            }

            private void LoadAccounts(CopyGroupSettings selected)
            {
                List<string> names;
                lock (Account.All)
                {
                    names = Account.All.Where(a => a.Provider == Provider.Simulator).Select(a => a.Name).OrderBy(n => n).ToList();
                }

                master.Items.Clear();
                followers.Items.Clear();
                foreach (string name in names)
                {
                    master.Items.Add(name);
                    followers.Items.Add(name);
                }
                master.SelectedItem = selected.MasterAccount;
                foreach (string name in selected.FollowerAccounts.Where(names.Contains))
                    followers.SelectedItems.Add(name);
            }

            private CopyGroupSettings ReadLists()
            {
                CopyGroupSettings s = engine.GetSettings();
                s.MasterAccount = master.SelectedItem as string ?? string.Empty;
                s.FollowerAccounts = followers.SelectedItems.Cast<string>().ToList();
                return s;
            }

            // True if the engine has what the inputs show (they are disabled while the group is locked)
            private bool ApplySettings()
            {
                if (engine.IsLocked) return true;

                CopyGroupSettings s = ReadLists();
                s.Mode = (CopyGroupMode)mode.SelectedItem;
                s.UseQuantityMultiplier = useMultiplier.IsChecked == true;
                s.AutoCorrect = autoCorrect.IsChecked == true;
                s.CorrectMissedEntries = missedEntries.IsChecked == true;
                if (!double.TryParse(multiplier.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out s.QuantityMultiplier)
                    || !int.TryParse(maxPosition.Text, out s.MaxPositionPerAccount)
                    || !int.TryParse(throttle.Text, out s.ModifyThrottleMs)
                    || !int.TryParse(interval.Text, out s.AutoCorrectIntervalSec)
                    || !int.TryParse(settle.Text, out s.AutoCorrectSettleSec)
                    || !int.TryParse(attempts.Text, out s.AutoCorrectMaxAttempts)
                    || !int.TryParse(cooldown.Text, out s.AutoCorrectCooldownSec))
                {
                    Warn("A setting is not a number.");
                    return false;
                }
                return engine.TrySetSettings(s);
            }

            private void OnReset()
            {
                if (!ApplySettings() || !engine.Reset(this)) return;

                resetButton.IsEnabled = false;
                DispatcherTimer timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(CopyEngine.ResetLockoutMs) };
                timer.Tick += (o, e) =>
                {
                    timer.Stop();
                    resetButton.IsEnabled = true;
                };
                timer.Start();
            }

            private void PostStatus()
            {
                Dispatcher.InvokeAsync(ShowStatus);
            }

            private void ShowStatus()
            {
                CopyStatus s = engine.GetStatus();
                inputs.IsEnabled = !engine.IsLocked;
                copyButton.Content = s.Copying ? "COPYING" : s.Enabling ? "ENABLING..." : "COPY OFF";
                copyButton.Background = s.Copying ? Brushes.DarkGreen : s.Enabling ? Brushes.DarkGoldenrod : Brushes.Maroon;
                status.Text = "Sent " + s.OrdersSent + "  Filled " + s.OrdersFilled + "  Failed " + s.OrdersFailed
                    + "  Twins live " + s.TwinsLive + "  Held " + s.TwinsHeld
                    + (s.OutOfSync ? "\nOUT OF SYNC - check the log / RESET" : string.Empty);
                status.Foreground = s.OutOfSync ? Brushes.DarkOrange : Brushes.Black;
            }

            #region ICopyPrompts

            public bool Confirm(string text, string caption)
            {
                return MessageBox.Show(owner, text, caption, MessageBoxButton.YesNo, MessageBoxImage.Warning) == MessageBoxResult.Yes;
            }

            public PromptAnswer AskYesNoCancel(string text, string caption)
            {
                MessageBoxResult r = MessageBox.Show(owner, text, caption, MessageBoxButton.YesNoCancel, MessageBoxImage.Warning);
                return r == MessageBoxResult.Yes ? PromptAnswer.Yes : r == MessageBoxResult.No ? PromptAnswer.No : PromptAnswer.Cancel;
            }

            public void Inform(string text)
            {
                MessageBox.Show(owner, text, "Trade Copier", MessageBoxButton.OK, MessageBoxImage.Information);
            }

            public void Warn(string text)
            {
                MessageBox.Show(owner, text, "Trade Copier", MessageBoxButton.OK, MessageBoxImage.Warning);
            }

            #endregion
        }
    }
}
