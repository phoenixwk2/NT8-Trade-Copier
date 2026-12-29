using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace NinjaTrader.NinjaScript.AddOns.TradeCopier
{
    /// <summary>
    /// One Copy Group's accounts and settings. Edits stay here until Save; nothing is sent to the engine before that.
    /// </summary>
    internal sealed class GroupEditor : DockPanel
    {
        private readonly TextBox name = Theme.TextBox();
        private readonly ComboBox master = Theme.ComboBox();
        private readonly TextBlock followerCount = Theme.Label("", Theme.Dim);
        private readonly StackPanel followerRows = new StackPanel();
        private readonly Button executionMode = Theme.Button("Execution");
        private readonly Button orderMode = Theme.Button("Order");
        private readonly TextBlock modeHint = Theme.Label("", Theme.Dim);
        private readonly CheckBox useMultiplier = Theme.CheckBox(Theme.Label("Quantity multiplier"));
        private readonly CheckBox autoCorrect = Theme.CheckBox(Theme.Label("Auto-Correct", null, true));
        private readonly CheckBox missedEntries = Theme.CheckBox(Theme.Label("Correct missed entries"));
        private readonly List<NumberField> numbers = new List<NumberField>();
        private readonly TextBlock lockText = Theme.Label("", Theme.BlueText);
        private readonly Border lockBar;
        private readonly TextBlock message = Theme.Label("");
        private readonly Button save = Theme.Button("Save");
        private readonly Button discard = Theme.Button("Discard");
        private readonly Button remove = Theme.Button("Remove group");

        private SortedDictionary<string, bool> accounts = new SortedDictionary<string, bool>();
        private Dictionary<string, string> usedBy = new Dictionary<string, string>();
        private CopyGroupSettings draft = new CopyGroupSettings();
        private List<string> savedFollowers = new List<string>();
        private bool filling;

        /// <summary>The group shown, or null.</summary>
        public CopyEngine Engine { get; private set; }

        /// <summary>True while there are edits that were not saved.</summary>
        public bool IsDirty { get; private set; }

        public event Action Edited;
        public event Action<CopyGroupSettings> SaveClicked;
        public event Action DiscardClicked;
        public event Action RemoveClicked;

        private sealed class NumberField
        {
            public SettingLimit Limit;
            public bool Whole;
            public TextBox Box;
            public FrameworkElement Label;
            public TextBlock Range;
            public Func<CopyGroupSettings, double> Get;
            public Action<CopyGroupSettings, double> Set;
            public Func<CopyGroupSettings, bool> Applies;

            // What is wrong with the text, or null
            public string Read(CopyGroupSettings target)
            {
                double value;
                if (!double.TryParse(Box.Text.Trim(), NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out value))
                    return Limit.Name + " is not a number.";
                string wrong = Limit.Check(value);
                if (wrong != null) return wrong;
                if (Whole && value != Math.Floor(value)) return Limit.Name + " must be a whole number.";
                Set(target, value);
                return null;
            }
        }

        public GroupEditor()
        {
            Margin = new Thickness(14, 12, 14, 10);
            LastChildFill = true;

            lockBar = new Border { Background = Theme.BlueBack, Padding = new Thickness(10, 6, 10, 6), Margin = new Thickness(0, 0, 0, 10), Child = lockText };
            Dock(lockBar, System.Windows.Controls.Dock.Top);
            Dock(BuildTop(), System.Windows.Controls.Dock.Top);
            Dock(BuildActions(), System.Windows.Controls.Dock.Bottom);

            Grid columns = new Grid { Margin = new Thickness(0, 12, 0, 0) };
            columns.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 200 });
            columns.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(18) });
            columns.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.12, GridUnitType.Star), MinWidth = 330 });
            Theme.Place(columns, BuildFollowers(), 0, 0);
            Theme.Place(columns, Theme.Scroll(BuildSettings()), 0, 2);
            Children.Add(columns);
        }

        #region Building

        private void Dock(UIElement e, Dock side)
        {
            SetDock(e, side);
            Children.Add(e);
        }

        private UIElement BuildTop()
        {
            DockPanel top = new DockPanel { LastChildFill = false };
            remove.VerticalAlignment = VerticalAlignment.Bottom;
            remove.Click += (s, e) => RemoveClicked();
            SetDock(remove, System.Windows.Controls.Dock.Right);
            top.Children.Add(remove);

            name.Width = 180;
            name.MaxLength = 40;
            name.TextChanged += (s, e) => Edit(() => draft.Name = name.Text);
            top.Children.Add(Captioned("Group name", name));
            master.Width = 190;
            master.SelectionChanged += (s, e) => Edit(OnMasterChosen);
            top.Children.Add(Captioned("Master", master));
            return top;
        }

        private static UIElement Captioned(string caption, Control input)
        {
            StackPanel p = new StackPanel { Margin = new Thickness(0, 0, 14, 0) };
            TextBlock label = Theme.Label(caption, Theme.Dim);
            label.Margin = new Thickness(0, 0, 0, 3);
            p.Children.Add(label);
            p.Children.Add(input);
            AutomationProperties.SetName(input, caption);
            return p;
        }

        private UIElement BuildFollowers()
        {
            DockPanel panel = new DockPanel();
            StackPanel title = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 6) };
            title.Children.Add(Theme.Label("Followers", null, true));
            followerCount.Margin = new Thickness(6, 0, 0, 0);
            title.Children.Add(followerCount);
            SetDock(title, System.Windows.Controls.Dock.Top);
            panel.Children.Add(title);
            panel.Children.Add(Theme.Box(Theme.Scroll(followerRows)));
            return panel;
        }

        private UIElement BuildSettings()
        {
            StackPanel p = new StackPanel { Margin = new Thickness(0, 0, 6, 0) };
            TextBlock title = Theme.Label("Mode", null, true);
            title.Margin = new Thickness(0, 0, 0, 6);
            p.Children.Add(title);

            Grid modes = new Grid();
            modes.ColumnDefinitions.Add(new ColumnDefinition());
            modes.ColumnDefinitions.Add(new ColumnDefinition());
            executionMode.Click += (s, e) => Edit(() => draft.Mode = CopyGroupMode.Execution);
            orderMode.Click += (s, e) => Edit(() => draft.Mode = CopyGroupMode.Order);
            Theme.Place(modes, executionMode, 0, 0);
            Theme.Place(modes, orderMode, 0, 1);
            p.Children.Add(modes);
            modeHint.Margin = new Thickness(0, 5, 0, 10);
            modeHint.TextWrapping = TextWrapping.Wrap;
            p.Children.Add(modeHint);

            useMultiplier.Click += (s, e) => Edit(() => draft.UseQuantityMultiplier = useMultiplier.IsChecked == true);
            AddNumber(p, useMultiplier, CopyGroupSettings.MultiplierLimit, false, s => s.QuantityMultiplier, (s, v) => s.QuantityMultiplier = v, s => s.UseQuantityMultiplier);
            AddNumber(p, null, CopyGroupSettings.MaxPositionLimit, true, s => s.MaxPositionPerAccount, (s, v) => s.MaxPositionPerAccount = (int)v, s => true);
            AddNumber(p, null, CopyGroupSettings.ThrottleLimit, true, s => s.ModifyThrottleMs, (s, v) => s.ModifyThrottleMs = (int)v, s => s.Mode == CopyGroupMode.Order);

            p.Children.Add(new Border { Height = 1, Background = Theme.Line, Margin = new Thickness(0, 9, 0, 10) });
            autoCorrect.Click += (s, e) => Edit(() => draft.AutoCorrect = autoCorrect.IsChecked == true);
            autoCorrect.HorizontalAlignment = HorizontalAlignment.Left;
            p.Children.Add(autoCorrect);
            missedEntries.Click += (s, e) => Edit(() => draft.CorrectMissedEntries = missedEntries.IsChecked == true);
            missedEntries.HorizontalAlignment = HorizontalAlignment.Left;
            missedEntries.Margin = new Thickness(0, 7, 0, 3);
            p.Children.Add(missedEntries);
            AddNumber(p, null, CopyGroupSettings.IntervalLimit, true, s => s.AutoCorrectIntervalSec, (s, v) => s.AutoCorrectIntervalSec = (int)v, s => s.AutoCorrect);
            AddNumber(p, null, CopyGroupSettings.SettleLimit, true, s => s.AutoCorrectSettleSec, (s, v) => s.AutoCorrectSettleSec = (int)v, s => s.AutoCorrect);
            AddNumber(p, null, CopyGroupSettings.AttemptsLimit, true, s => s.AutoCorrectMaxAttempts, (s, v) => s.AutoCorrectMaxAttempts = (int)v, s => s.AutoCorrect);
            AddNumber(p, null, CopyGroupSettings.CooldownLimit, true, s => s.AutoCorrectCooldownSec, (s, v) => s.AutoCorrectCooldownSec = (int)v, s => s.AutoCorrect);
            return p;
        }

        private void AddNumber(Panel parent, FrameworkElement label, SettingLimit limit, bool whole,
            Func<CopyGroupSettings, double> get, Action<CopyGroupSettings, double> set, Func<CopyGroupSettings, bool> applies)
        {
            NumberField f = new NumberField
            {
                Limit = limit, Whole = whole, Get = get, Set = set, Applies = applies,
                Label = label ?? Theme.Label(limit.Name.Replace("Auto-Correct ", "").Replace("interval", "Check every").Replace("settle", "Settle")
                    .Replace("max attempts", "Max attempts").Replace("cooldown", "Cooldown")),
                Box = Theme.TextBox(),
                Range = Theme.Label(limit.RangeText, Theme.Dim)
            };
            f.Box.TextAlignment = TextAlignment.Right;
            f.Box.TextChanged += (s, e) => Edit(null);
            AutomationProperties.SetName(f.Box, limit.Name);
            f.Range.Margin = new Thickness(10, 0, 0, 0);

            Grid row = new Grid { MinHeight = 32 };
            row.ColumnDefinitions.Add(new ColumnDefinition());
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(76) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(100) });
            Theme.Place(row, f.Label, 0, 0);
            Theme.Place(row, f.Box, 0, 1);
            Theme.Place(row, f.Range, 0, 2);
            parent.Children.Add(row);
            numbers.Add(f);
        }

        private UIElement BuildActions()
        {
            DockPanel p = new DockPanel { Margin = new Thickness(0, 10, 0, 0) };
            save.BorderBrush = Theme.Blue;
            save.Margin = new Thickness(8, 0, 0, 0);
            save.Click += (s, e) => { if (ReadAll() == null) SaveClicked(draft.Clone()); };
            discard.Click += (s, e) => DiscardClicked();
            SetDock(save, System.Windows.Controls.Dock.Right);
            SetDock(discard, System.Windows.Controls.Dock.Right);
            p.Children.Add(save);
            p.Children.Add(discard);
            p.Children.Add(message);
            return p;
        }

        #endregion

        #region Filling and editing

        /// <summary>Shows the group's saved settings, dropping any edits.</summary>
        public void Load(CopyEngine engine)
        {
            Engine = engine;
            draft = engine.GetSettings();
            savedFollowers = draft.FollowerAccounts.ToList();
            IsDirty = false;

            filling = true;
            name.Text = draft.Name;
            useMultiplier.IsChecked = draft.UseQuantityMultiplier;
            autoCorrect.IsChecked = draft.AutoCorrect;
            missedEntries.IsChecked = draft.CorrectMissedEntries;
            foreach (NumberField f in numbers)
                f.Box.Text = f.Get(draft).ToString(CultureInfo.InvariantCulture);
            filling = false;
            FillAccounts();
            RefreshState();
        }

        public void Clear()
        {
            Engine = null;
            IsDirty = false;
        }

        /// <param name="usedBy">Account name to the other group that has it.</param>
        public void SetAccounts(SortedDictionary<string, bool> accounts, Dictionary<string, string> usedBy)
        {
            this.accounts = accounts;
            this.usedBy = usedBy;
            if (Engine != null) FillAccounts();
        }

        // Keeps what is chosen, including saved accounts that NinjaTrader does not know now
        private void FillAccounts()
        {
            filling = true;
            master.Items.Clear();
            foreach (string a in accounts.Keys) master.Items.Add(a);
            if (draft.MasterAccount.Length > 0 && !master.Items.Contains(draft.MasterAccount)) master.Items.Add(draft.MasterAccount);
            master.SelectedItem = draft.MasterAccount.Length > 0 ? draft.MasterAccount : null;
            filling = false;

            followerRows.Children.Clear();
            foreach (string a in accounts.Keys.Concat(savedFollowers).Concat(draft.FollowerAccounts).Distinct()
                .Where(a => a != draft.MasterAccount).OrderBy(a => !savedFollowers.Contains(a)))
                followerRows.Children.Add(FollowerRow(a));
            ShowFollowerCount();
        }

        private UIElement FollowerRow(string account)
        {
            bool connected;
            connected = accounts.TryGetValue(account, out connected) && connected;
            string other;
            string note = !connected ? "Not connected" : usedBy.TryGetValue(account, out other) ? "Also in " + other : string.Empty;

            CheckBox box = Theme.CheckBox(Theme.Label(account, connected ? Theme.Text : Theme.Dim));
            box.IsChecked = draft.FollowerAccounts.Contains(account);
            AutomationProperties.SetName(box, account);
            box.Click += (s, e) => Edit(() =>
            {
                draft.FollowerAccounts.Remove(account);
                if (box.IsChecked == true) draft.FollowerAccounts.Add(account);
                ShowFollowerCount();
            });

            Grid row = new Grid { MinHeight = 28, Margin = new Thickness(10, 0, 10, 0) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            Theme.Place(row, box, 0, 0);
            TextBlock noteText = Theme.Label(note, connected ? Theme.Dim : Theme.Amber);
            noteText.Margin = new Thickness(8, 0, 0, 0);
            noteText.ToolTip = note.Length > 0 ? note : null;
            Theme.Place(row, noteText, 0, 1);
            return new Border { BorderBrush = Theme.Head, BorderThickness = new Thickness(0, 0, 0, 1), Child = row, ToolTip = account };
        }

        private void ShowFollowerCount()
        {
            followerCount.Text = draft.FollowerAccounts.Count + " selected";
        }

        private void OnMasterChosen()
        {
            draft.MasterAccount = master.SelectedItem as string ?? string.Empty;
            draft.FollowerAccounts.Remove(draft.MasterAccount);
            FillAccounts();
        }

        private void Edit(Action change)
        {
            if (filling) return;
            if (change != null) change();
            IsDirty = true;
            RefreshState();
            Edited();
        }

        // Puts the typed numbers in the draft. Returns the first thing that is wrong, or null.
        private string ReadAll()
        {
            string first = null;
            foreach (NumberField f in numbers)
            {
                string wrong = f.Read(draft);
                if (wrong == null && f.Limit == CopyGroupSettings.MultiplierLimit && !draft.MultiplierFitsMode)
                    wrong = "Order Mode needs a whole-number multiplier.";
                f.Box.BorderBrush = wrong != null ? Theme.Red : Theme.InputLine;
                f.Box.ToolTip = wrong;
                // A wrong value must stay reachable even if its setting does not apply now
                f.Box.IsEnabled = wrong != null || f.Applies(draft);
                f.Range.Foreground = f.Box.IsEnabled ? Theme.Dim : Theme.Gray;
                if (f.Label is TextBlock) ((TextBlock)f.Label).Foreground = f.Box.IsEnabled ? Theme.Text : Theme.Gray;
                first = first ?? wrong;
            }
            return first;
        }

        /// <summary>Updates what can be used. Call when the group may have been locked or unlocked.</summary>
        public void RefreshState()
        {
            if (Engine == null) return;
            CopyStatus st = Engine.GetStatus();
            bool locked = Engine.IsLocked;
            string wrong = ReadAll();

            executionMode.Background = draft.Mode == CopyGroupMode.Execution ? Theme.Chosen : Theme.Outer;
            orderMode.Background = draft.Mode == CopyGroupMode.Order ? Theme.Chosen : Theme.Outer;
            modeHint.Text = draft.Mode == CopyGroupMode.Execution
                ? "Sends market orders to Followers after each Master fill."
                : "Copies each Master order to every Follower.";
            missedEntries.IsEnabled = draft.AutoCorrect && !locked;

            lockBar.Visibility = locked ? Visibility.Visible : Visibility.Collapsed;
            lockText.Text = st.Copying || st.Enabling
                ? "Locked while copying. Turn " + Engine.GetSettings().Name + " off to change it."
                : "Locked while RESET is running.";
            foreach (Control c in new Control[] { name, master, executionMode, orderMode, useMultiplier, autoCorrect, remove })
                c.IsEnabled = !locked;
            foreach (NumberField f in numbers)
                f.Box.IsEnabled = f.Box.IsEnabled && !locked;
            followerRows.IsEnabled = !locked;

            message.Text = IsDirty ? wrong ?? "Save or discard before turning this group on." : locked ? string.Empty : wrong ?? "All changes saved";
            message.Foreground = wrong != null ? Theme.Red : Theme.Dim;
            save.IsEnabled = IsDirty && wrong == null && !locked;
            discard.IsEnabled = IsDirty;
        }

        #endregion
    }
}
