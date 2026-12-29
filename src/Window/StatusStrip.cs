using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;

namespace NinjaTrader.NinjaScript.AddOns.TradeCopier
{
    /// <summary>One row per Copy Group: ON/OFF, Master, Followers, mode, status and RESET.</summary>
    internal sealed class StatusStrip : Border
    {
        private const int StatusColumn = 5;
        private static readonly string[] Headers = { "Copying", "Group", "Master", "Followers", "Mode", "Status", "" };

        private readonly Grid grid = new Grid();
        private readonly TextBlock empty = Theme.Label("No Copy Groups yet", Theme.Dim);
        private readonly List<Row> rows = new List<Row>();

        public event Action<CopyEngine> ToggleClicked;
        public event Action<CopyEngine> ResetClicked;
        public event Action<CopyEngine> RowClicked;

        public sealed class Row
        {
            public CopyEngine Engine;
            public Border Back;
            public SwitchButton Switch;
            public Button Reset;
            public TextBlock[] Cells;       // group, Master, Followers, mode
            public StackPanel Status;
            public string Shown;            // what Status was built from
        }

        public StatusStrip()
        {
            Background = Theme.Panel;
            BorderBrush = Theme.Line;
            BorderThickness = new Thickness(1);
            for (int i = 0; i < Headers.Length; i++)
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = i == StatusColumn ? new GridLength(1, GridUnitType.Star) : GridLength.Auto });
            empty.Margin = new Thickness(24);
            empty.HorizontalAlignment = HorizontalAlignment.Center;
        }

        public IEnumerable<Row> Rows { get { return rows; } }

        public void SetEngines(List<CopyEngine> engines)
        {
            Child = null;
            grid.Children.Clear();
            grid.RowDefinitions.Clear();
            rows.Clear();
            if (engines.Count == 0)
            {
                Child = empty;
                return;
            }

            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Border head = new Border { Background = Theme.Head, BorderBrush = Theme.Line, BorderThickness = new Thickness(0, 0, 0, 1) };
            Grid.SetColumnSpan(head, Headers.Length);
            grid.Children.Add(head);
            for (int i = 0; i < Headers.Length; i++)
                Theme.Place(grid, Cell(Theme.Label(Headers[i], Theme.Dim, true)), 0, i);

            foreach (CopyEngine engine in engines)
                AddRow(engine);
            Child = Theme.Scroll(grid);
        }

        private void AddRow(CopyEngine engine)
        {
            int n = grid.RowDefinitions.Count;
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto, MinHeight = 38 });
            Row row = new Row
            {
                Engine = engine,
                Back = new Border { BorderBrush = Theme.Line, BorderThickness = new Thickness(0, n > 1 ? 1 : 0, 0, 0), Background = Brushes.Transparent, Cursor = Cursors.Hand },
                Switch = new SwitchButton(),
                Reset = Theme.Button("RESET"),
                Cells = new[] { Theme.Label("", null, true), Theme.Label(""), Theme.Label(""), Theme.Label("") },
                Status = new StackPanel { Orientation = Orientation.Horizontal, IsHitTestVisible = false }
            };
            row.Back.MouseLeftButtonUp += (s, e) => RowClicked(engine);
            row.Switch.Click += (s, e) => ToggleClicked(engine);
            row.Reset.Click += (s, e) => ResetClicked(engine);

            Grid.SetColumnSpan(row.Back, Headers.Length);
            Theme.Place(grid, row.Back, n, 0);
            Theme.Place(grid, Cell(row.Switch), n, 0);
            for (int i = 0; i < row.Cells.Length; i++)
            {
                row.Cells[i].MaxWidth = 190;
                row.Cells[i].IsHitTestVisible = false;
                Theme.Place(grid, Cell(row.Cells[i]), n, i + 1);
            }
            Theme.Place(grid, Cell(row.Status), n, StatusColumn);
            Theme.Place(grid, Cell(row.Reset), n, StatusColumn + 1);
            rows.Add(row);
        }

        private static T Cell<T>(T e) where T : FrameworkElement
        {
            e.Margin = new Thickness(10, 5, 10, 5);
            return e;
        }

        /// <param name="unsaved">The group with edits that are not saved, or null: it cannot be turned on or RESET.</param>
        public void Refresh(CopyGroups groups, SortedDictionary<string, bool> accounts, CopyEngine selected, CopyEngine unsaved)
        {
            foreach (Row row in rows)
            {
                CopyGroupSettings s = row.Engine.GetSettings();
                CopyStatus st = row.Engine.GetStatus();
                bool on = st.Copying || st.Enabling;
                bool isUnsaved = row.Engine == unsaved;
                bool connected;
                int missing = s.FollowerAccounts.Concat(new[] { s.MasterAccount })
                    .Count(a => a.Length > 0 && !(accounts.TryGetValue(a, out connected) && connected));

                SetText(row.Cells[0], s.Name);
                SetText(row.Cells[1], s.MasterAccount.Length > 0 ? s.MasterAccount : "\u2013");
                SetText(row.Cells[2], s.FollowerAccounts.Count.ToString());
                SetText(row.Cells[3], s.Mode.ToString());
                row.Back.Background = row.Engine == selected ? Theme.Selected : Brushes.Transparent;

                // Turning off must always work
                row.Switch.Set(on, on || !isUnsaved, "Copying for " + s.Name);
                row.Reset.IsEnabled = !isUnsaved && !groups.IsResetLockedOut(row.Engine);
                AutomationProperties.SetName(row.Reset, "RESET " + s.Name);

                string state = st.Copying ? "Copying" : st.Enabling ? "Enabling\u2026" : row.Engine.IsLocked ? "RESET running" : "Off";
                string shown = state + "|" + st.OutOfSync + "|" + missing + "|" + isUnsaved;
                if (shown == row.Shown) continue;
                row.Shown = shown;
                row.Status.Children.Clear();
                row.Status.Children.Add(st.Copying ? Theme.Pill(state, Theme.Green, Theme.GreenBack)
                    : state == "Off" ? Theme.Pill(state, Theme.Text, Theme.GrayBack) : Theme.Pill(state, Theme.BlueText, Theme.BlueBack));
                if (st.OutOfSync) row.Status.Children.Add(Theme.Pill("\u26A0 Out of Sync", Theme.Amber, Theme.AmberBack));
                if (missing > 0) row.Status.Children.Add(Theme.Pill(missing + " not connected", Theme.Amber, Theme.AmberBack));
                if (isUnsaved) row.Status.Children.Add(Theme.Pill("Unsaved changes", Theme.BlueText, Theme.BlueBack));
            }
        }

        private static void SetText(TextBlock t, string text)
        {
            if (t.Text == text) return;
            t.Text = text;
        }
    }

    /// <summary>A sliding ON/OFF switch that also says ON or OFF.</summary>
    internal sealed class SwitchButton : Button
    {
        private readonly TextBlock text = Theme.Label("OFF", null, true);
        private readonly Ellipse knob = new Ellipse { Width = 13, Height = 13 };

        public bool IsOn { get; private set; }

        public SwitchButton()
        {
            Style = new Style(typeof(SwitchButton));
            FocusVisualStyle = null;
            Template = Theme.Flat(typeof(SwitchButton), 12);
            BorderThickness = new Thickness(1);
            Width = 60;
            Height = 24;
            HorizontalContentAlignment = HorizontalAlignment.Stretch;
            Padding = new Thickness(5, 0, 5, 0);
            text.FontSize = 11;
            DockPanel panel = new DockPanel { LastChildFill = true };
            panel.Children.Add(knob);
            panel.Children.Add(text);
            text.TextAlignment = TextAlignment.Center;
            text.TextTrimming = TextTrimming.None;
            Content = panel;
            Set(false, true, "Copying");
        }

        public void Set(bool on, bool enabled, string name)
        {
            IsOn = on;
            IsEnabled = enabled;
            text.Text = on ? "ON" : "OFF";
            text.Foreground = on ? Brushes.White : Theme.Text;
            knob.Fill = on ? Brushes.White : Theme.Dim;
            DockPanel.SetDock(knob, on ? Dock.Right : Dock.Left);
            Background = on ? Theme.SwitchOn : Theme.GrayBack;
            BorderBrush = on ? Theme.Green : Theme.InputLine;
            AutomationProperties.SetName(this, name + (on ? ", on" : ", off"));
        }
    }
}
