using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace NinjaTrader.NinjaScript.AddOns.TradeCopier
{
    /// <summary>
    /// Everything inside the Trade Copier window: status strip, the tabs and the questions the engine asks. It
    /// only shows and drives CopyGroups, so it can be closed and opened again while copying.
    /// </summary>
    internal sealed class CopierView : Grid, ICopyPrompts
    {
        private readonly CopyGroups groups;
        private readonly StatusStrip strip = new StatusStrip();
        private readonly StackPanel groupList = new StackPanel();
        private readonly Button addButton = Theme.Button("+ Add group");
        private readonly GroupEditor editor = new GroupEditor();
        private readonly TextBlock noGroup = Theme.Label("Add a Copy Group to choose its Master, Followers and settings.", Theme.Dim);
        private readonly TextBlock loadProblem = Theme.Label("", Theme.Amber);
        private readonly Button dashboardTab = Theme.Tab("Dashboard");
        private readonly Button groupsTab = Theme.Tab("Copy Groups");
        private readonly Button loggingTab = Theme.Tab("Logging");
        private readonly DashboardTab dashboard;
        private readonly LoggingTab logging;
        private readonly Grid groupsBody = new Grid();
        private readonly Grid body = new Grid { Margin = new Thickness(10) };
        private readonly DispatcherTimer timer;

        private List<CopyEngine> engines = new List<CopyEngine>();
        private SortedDictionary<string, bool> accounts = new SortedDictionary<string, bool>();
        private string accountsShown;
        private int refreshQueued;
        private bool detached;
        private Question question;
        private string askingFor;       // the group whose button was clicked, named in the questions that follow

        public CopierView(CopyGroups groups)
        {
            this.groups = groups;
            Background = Theme.Outer;
            UseLayoutRounding = true;
            dashboard = new DashboardTab(groups);
            logging = new LoggingTab(groups);
            Build();
            ShowTab(groups.Engines.Count > 0 ? dashboardTab : groupsTab);

            strip.RowClicked += e => { ShowTab(groupsTab); Select(e); };
            strip.ToggleClicked += OnToggle;
            strip.ResetClicked += OnReset;
            editor.Edited += Refresh;
            editor.SaveClicked += OnSave;
            editor.DiscardClicked += () => Show(editor.Engine);
            editor.RemoveClicked += OnRemove;
            addButton.Click += (s, e) => OnAdd();
            foreach (Button tab in new[] { dashboardTab, groupsTab, loggingTab })
                tab.Click += (s, e) => ShowTab((Button)s);
            logging.DebugChanged += Refresh;
            logging.OpenFolderClicked += OpenLogFolder;

            groups.Changed += PostReload;
            Reload();

            // The Dashboard's figures, connections and the end of the RESET lockout. Copy status changes are shown at once, by StatusChanged.
            timer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher) { Interval = TimeSpan.FromSeconds(1) };
            timer.Tick += (s, e) =>
            {
                Refresh();
                dashboard.Refresh();
            };
            timer.Start();
        }

        /// <summary>Stops listening, and answers an open question the safe way.</summary>
        public void Detach()
        {
            detached = true;
            timer.Stop();
            logging.Detach();
            dashboard.Detach();
            groups.Changed -= PostReload;
            foreach (CopyEngine e in engines) e.StatusChanged -= PostRefresh;
            if (question != null) question.Close(question.SafeAnswer);
        }

        public bool HasUnsavedChanges { get { return editor.IsDirty; } }
        public bool IsAsking { get { return question != null; } }

        #region Layout

        private void Build()
        {
            body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto, MaxHeight = 260 });
            body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            body.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            Theme.Place(body, strip, 0, 0);
            loadProblem.TextWrapping = TextWrapping.Wrap;
            loadProblem.Margin = new Thickness(2, 8, 2, 0);
            Theme.Place(body, loadProblem, 1, 0);

            StackPanel tabs = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 12, 0, 0) };
            tabs.Children.Add(dashboardTab);
            tabs.Children.Add(groupsTab);
            tabs.Children.Add(loggingTab);
            Theme.Place(body, tabs, 2, 0);

            groupsBody.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(180) });
            groupsBody.ColumnDefinitions.Add(new ColumnDefinition());
            StackPanel left = new StackPanel { Margin = new Thickness(10) };
            left.Children.Add(groupList);
            addButton.Margin = new Thickness(0, 8, 0, 0);
            left.Children.Add(addButton);
            Theme.Place(groupsBody, new Border { BorderBrush = Theme.Line, BorderThickness = new Thickness(0, 0, 1, 0), Child = Theme.Scroll(left) }, 0, 0);
            noGroup.HorizontalAlignment = HorizontalAlignment.Center;
            Theme.Place(groupsBody, noGroup, 0, 1);
            Theme.Place(groupsBody, editor, 0, 1);
            Grid tabBodies = new Grid();
            tabBodies.Children.Add(dashboard);
            tabBodies.Children.Add(groupsBody);
            tabBodies.Children.Add(logging);
            Theme.Place(body, Theme.Box(tabBodies), 3, 0);

            TextBlock foot = Theme.Label(AccountDirectory.SimulationOnly ? "Simulation accounts only" : string.Empty, Theme.Dim);
            foot.Margin = new Thickness(0, 8, 0, 0);
            Theme.Place(body, foot, 4, 0);
            Children.Add(body);
        }

        #endregion

        #region Showing

        private void ShowTab(Button tab)
        {
            ShowTab(dashboardTab, dashboard, tab);
            ShowTab(groupsTab, groupsBody, tab);
            ShowTab(loggingTab, logging, tab);
            logging.Refresh();
            dashboard.Refresh();
        }

        private static void ShowTab(Button tab, UIElement content, Button chosen)
        {
            content.Visibility = tab == chosen ? Visibility.Visible : Visibility.Collapsed;
            Theme.SelectTab(tab, tab == chosen);
        }

        private void PostReload() { Dispatcher.InvokeAsync(Reload); }
        
        // Every order event may raise StatusChanged, and this thread also draws charts: one refresh covers them all
        private void PostRefresh()
        {
            if (Interlocked.Exchange(ref refreshQueued, 1) == 1) return;
            Dispatcher.InvokeAsync(() =>
            {
                Interlocked.Exchange(ref refreshQueued, 0);
                Refresh();
            });
        }

        // The list of groups, or a group's saved settings, changed
        private void Reload()
        {
            if (detached) return;
            foreach (CopyEngine e in engines) e.StatusChanged -= PostRefresh;
            engines = groups.Engines;
            foreach (CopyEngine e in engines) e.StatusChanged += PostRefresh;
            strip.SetEngines(engines);
            accountsShown = null;

            if (!engines.Contains(editor.Engine)) Show(engines.FirstOrDefault());
            else if (!editor.IsDirty) Show(editor.Engine);
            else Refresh();
        }

        private void Show(CopyEngine engine)
        {
            editor.Visibility = engine != null ? Visibility.Visible : Visibility.Collapsed;
            noGroup.Visibility = engine != null ? Visibility.Collapsed : Visibility.Visible;
            accountsShown = null;
            if (engine != null) editor.Load(engine);
            else editor.Clear();
            Refresh();
        }

        private void Refresh()
        {
            if (detached) return;
            accounts = AccountDirectory.Read();
            Dictionary<string, string> usedBy = new Dictionary<string, string>();
            foreach (CopyEngine e in engines.Where(e => e != editor.Engine))
            {
                CopyGroupSettings s = e.GetSettings();
                foreach (string a in s.FollowerAccounts.Concat(new[] { s.MasterAccount })) usedBy[a] = s.Name;
            }
            // Only when something changed: rebuilding would close the Master list while it is being used
            string now = string.Join("\n", accounts.Select(a => a.Key + "|" + a.Value).Concat(usedBy.Select(u => u.Key + "|" + u.Value)));
            if (now != accountsShown)
            {
                accountsShown = now;
                editor.SetAccounts(accounts, usedBy);
            }

            editor.RefreshState();
            strip.Refresh(groups, accounts, editor.Engine, editor.IsDirty ? editor.Engine : null);
            loadProblem.Text = groups.LoadProblem ?? string.Empty;
            loadProblem.Visibility = groups.LoadProblem != null ? Visibility.Visible : Visibility.Collapsed;
            addButton.IsEnabled = !editor.IsDirty;
            loggingTab.Content = groups.Log.DebugOn ? "Logging (debug on)" : "Logging";
            logging.Refresh();
            dashboard.RefreshIfChanged();
            ShowGroupList();
        }

        private void ShowGroupList()
        {
            while (groupList.Children.Count > engines.Count) groupList.Children.RemoveAt(engines.Count);
            while (groupList.Children.Count < engines.Count) groupList.Children.Add(NewListButton(groupList.Children.Count));
            for (int i = 0; i < engines.Count; i++)
            {
                Button b = (Button)groupList.Children[i];
                CopyStatus st = engines[i].GetStatus();
                bool selected = engines[i] == editor.Engine;
                b.Background = selected ? Theme.Selected : Brushes.Transparent;
                b.BorderBrush = selected ? Theme.Blue : Brushes.Transparent;
                b.IsEnabled = selected || !editor.IsDirty;
                DockPanel content = (DockPanel)b.Content;
                ((Ellipse)content.Children[0]).Fill = st.OutOfSync ? Theme.Amber : st.Copying ? Theme.Green : Theme.Gray;
                ((TextBlock)content.Children[1]).Text = engines[i].GetSettings().Name;
            }
        }

        private Button NewListButton(int index)
        {
            DockPanel content = new DockPanel();
            content.Children.Add(new Ellipse { Width = 9, Height = 9, Margin = new Thickness(0, 0, 8, 0) });
            content.Children.Add(Theme.Label(string.Empty));
            Button b = Theme.Button(null);
            b.Content = content;
            b.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            b.Padding = new Thickness(8, 6, 8, 6);
            b.Click += (s, e) => { if (index < engines.Count) Select(engines[index]); };
            return b;
        }

        #endregion

        #region Commands

        private void Select(CopyEngine engine)
        {
            if (!editor.IsDirty && engine != editor.Engine) Show(engine);
        }

        private void OnToggle(CopyEngine engine)
        {
            askingFor = engine.GetSettings().Name;
            groups.Toggle(engine, this);
            askingFor = null;
            Refresh();
        }

        private void OnReset(CopyEngine engine)
        {
            askingFor = engine.GetSettings().Name;
            groups.Reset(engine, this);
            askingFor = null;
            Refresh();
        }

        private void OnAdd()
        {
            CopyEngine added;
            string problem = groups.Add(out added);
            Reload();
            if (added != null) Show(added);
            if (problem != null) Warn(problem);
        }

        private void OnSave(CopyGroupSettings value)
        {
            CopyEngine engine = editor.Engine;
            bool applied;
            string problem = groups.Save(engine, value, out applied);
            if (problem == null) Show(engine);
            // Written to disk or not, the edits stay open after a problem, so that Save can be tried again
            else Warn(applied ? problem + "\n\nPress Save to try again, or Discard to go on without it." : problem);
        }

        private void OnRemove()
        {
            CopyEngine engine = editor.Engine;
            if (Ask("Remove " + engine.GetSettings().Name + " and its settings?\n\nThis does not touch any positions or orders.",
                    "Trade Copier - Remove Copy Group", 1, "Remove", "Keep") != 0) return;
            string problem = groups.Remove(engine);
            Reload();
            if (problem != null) Warn(problem);
        }

        private void OpenLogFolder()
        {
            try
            {
                Directory.CreateDirectory(groups.Log.Folder);
                Process.Start(groups.Log.Folder);
            }
            catch (Exception exc) { Warn("The log folder could not be opened: " + exc.Message); }
        }

        /// <summary>Asks whatever closing the window needs asking. Returns true if it may close.</summary>
        public bool ConfirmClose()
        {
            List<string> copying = engines.Where(e => e.GetStatus().Copying || e.GetStatus().Enabling).Select(e => e.GetSettings().Name).ToList();
            if (copying.Count > 0 && Ask("Copying stays ON after this window closes.\n\nStill copying: " + string.Join(", ", copying)
                    + "\n\nClose the window anyway?", "Trade Copier - Close While Copying", 1, "Close window", "Keep open") != 0) return false;
            return !editor.IsDirty || Ask("The changes to " + editor.Engine.GetSettings().Name + " were not saved.\n\nClose the window without saving them?",
                "Trade Copier - Close Without Saving", 1, "Close window", "Keep open") == 0;
        }

        #endregion

        #region Questions

        // Shown inside the window. A real dialog would disable every window on this thread, which NinjaTrader shares
        // with charts, and the user must be able to trade while a question is open.
        private sealed class Question
        {
            public int SafeAnswer;
            public int Answer;
            public readonly DispatcherFrame Frame = new DispatcherFrame();

            public void Close(int answer)
            {
                Answer = answer;
                Frame.Continue = false;
            }
        }

        // Blocks until answered and returns the button's index. Escape, or closing the window, gives the safe answer.
        private int Ask(string text, string caption, int safeAnswer, params string[] buttons)
        {
            if (detached || question != null || Dispatcher.HasShutdownStarted) return safeAnswer;

            Question q = new Question { SafeAnswer = safeAnswer, Answer = safeAnswer };
            StackPanel row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(16, 0, 16, 14) };
            for (int i = 0; i < buttons.Length; i++)
            {
                int answer = i;
                Button b = Theme.Button(buttons[i]);
                b.MinWidth = 74;
                b.Margin = new Thickness(8, 0, 0, 0);
                b.Click += (s, e) => q.Close(answer);
                row.Children.Add(b);
            }

            TextBlock title = Theme.Label(askingFor != null ? askingFor + ": " + caption : caption);
            TextBlock words = Theme.Label(text);
            words.TextWrapping = TextWrapping.Wrap;
            words.TextTrimming = TextTrimming.None;
            words.Margin = new Thickness(16);
            DockPanel panel = new DockPanel();
            Border head = new Border { Background = Theme.Panel, Padding = new Thickness(12, 8, 12, 8), Child = title };
            DockPanel.SetDock(head, Dock.Top);
            DockPanel.SetDock(row, Dock.Bottom);
            panel.Children.Add(head);
            panel.Children.Add(row);
            panel.Children.Add(Theme.Scroll(words));
            Border veil = new Border
            {
                Background = Theme.Veil,
                Padding = new Thickness(16),
                Child = new Border
                {
                    Background = Theme.Outer, BorderBrush = Theme.InputLine, BorderThickness = new Thickness(1), MaxWidth = 620, MinWidth = 380,
                    HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Child = panel
                }
            };
            KeyboardNavigation.SetTabNavigation(veil, KeyboardNavigationMode.Cycle);
            KeyboardNavigation.SetControlTabNavigation(veil, KeyboardNavigationMode.Cycle);
            KeyboardNavigation.SetDirectionalNavigation(veil, KeyboardNavigationMode.Cycle);
            veil.PreviewKeyDown += (s, e) =>
            {
                if (e.Key != Key.Escape) return;
                e.Handled = true;
                q.Close(safeAnswer);
            };

            question = q;
            body.IsHitTestVisible = false;
            Children.Add(veil);
            // Enter must never be the risky answer
            Dispatcher.InvokeAsync(() => row.Children[safeAnswer].Focus(), DispatcherPriority.Input);
            try { Dispatcher.PushFrame(q.Frame); }
            finally
            {
                Children.Remove(veil);
                body.IsHitTestVisible = true;
                question = null;
            }
            if (buttons.Length > 1)
            {
                string about = askingFor != null ? "[" + askingFor + "] " : string.Empty;
                groups.Log.Write(LogKind.Info, about + "Asked '" + caption + "', answered: " + buttons[q.Answer]);
                if (groups.Log.DebugOn)
                    groups.Log.Write(LogKind.Debug, about + "DEBUG The question was: " + string.Join(" / ", text.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries).Select(l => l.Trim())));
            }
            return q.Answer;
        }

        public bool Confirm(string text, string caption)
        {
            return Ask(text, caption, 1, "Yes", "No") == 0;
        }

        public PromptAnswer AskYesNoCancel(string text, string caption)
        {
            int answer = Ask(text, caption, 2, "Yes", "No", "Cancel");
            return answer == 0 ? PromptAnswer.Yes : answer == 1 ? PromptAnswer.No : PromptAnswer.Cancel;
        }

        public void Inform(string text)
        {
            Ask(text, "Trade Copier", 0, "OK");
        }

        public void Warn(string text)
        {
            Ask(text, "\u26A0 Trade Copier", 0, "OK");
        }

        #endregion
    }
}
