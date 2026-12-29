using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace NinjaTrader.NinjaScript.AddOns.TradeCopier
{
    /// <summary>The debug switch, how long log files are kept, and the live log while debug is on.</summary>
    internal sealed class LoggingTab : DockPanel
    {
        private readonly CopyGroups groups;
        private readonly CheckBox debug = Theme.CheckBox(Theme.Label("Debug log"));
        private readonly TextBox keepDays = Theme.TextBox();
        private readonly TextBlock keepNote = Theme.Label("", Theme.Dim);
        private readonly TextBlock hint = Theme.Label("Turn on Debug log to see the live log here. Log files are written either way.", Theme.Dim);
        private readonly ObservableCollection<LogLine> lines = new ObservableCollection<LogLine>();
        private readonly ListBox list = Theme.List();
        private readonly DispatcherTimer timer;
        private long position;          // in the log, of the last line shown
        private int keepDaysShown;

        public event Action DebugChanged;
        public event Action OpenFolderClicked;

        public LoggingTab(CopyGroups groups)
        {
            this.groups = groups;
            Build();
            // The list asks for new lines, instead of being sent each one, because this thread also draws charts
            timer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher) { Interval = TimeSpan.FromMilliseconds(250) };
            timer.Tick += (s, e) => ShowNewLines();
            ShowKeepDays();
        }

        public void Detach()
        {
            timer.Stop();
            SaveKeepDays();
        }

        private void Build()
        {
            StackPanel row = new StackPanel { Orientation = Orientation.Horizontal };
            debug.Click += (s, e) =>
            {
                groups.Log.DebugOn = debug.IsChecked == true;
                DebugChanged();
            };
            AutomationProperties.SetName(debug, "Debug log");
            debug.Margin = new Thickness(0, 0, 28, 0);
            row.Children.Add(debug);

            row.Children.Add(Theme.Label("Keep log files for"));
            AutomationProperties.SetName(keepDays, FileLog.KeepDaysLimit.Name);
            keepDays.Width = 52;
            keepDays.Margin = new Thickness(8, 0, 8, 0);
            keepDays.TextAlignment = TextAlignment.Right;
            // Only when done typing: on the way from 30 to 90 the box holds 3
            keepDays.LostKeyboardFocus += (s, e) => SaveKeepDays();
            keepDays.KeyDown += (s, e) => { if (e.Key == Key.Enter) SaveKeepDays(); };
            row.Children.Add(keepDays);
            row.Children.Add(Theme.Label("days"));
            keepNote.Margin = new Thickness(12, 0, 12, 0);

            Button openLogs = Theme.Link("Open log folder");
            openLogs.Click += (s, e) => OpenFolderClicked();
            DockPanel top = new DockPanel { Margin = new Thickness(12, 10, 12, 10) };
            SetDock(row, Dock.Left);
            SetDock(openLogs, Dock.Right);
            top.Children.Add(row);
            top.Children.Add(openLogs);
            top.Children.Add(keepNote);
            Border head = new Border { BorderBrush = Theme.Line, BorderThickness = new Thickness(0, 0, 0, 1), Child = top };
            SetDock(head, Dock.Top);
            Children.Add(head);

            FrameworkElementFactory text = new FrameworkElementFactory(typeof(TextBlock));
            // OneTime: any other binding to a plain object keeps that object in memory
            text.SetBinding(TextBlock.TextProperty, new Binding("Text") { Mode = BindingMode.OneTime });
            text.SetBinding(TextBlock.ForegroundProperty, new Binding("Kind") { Mode = BindingMode.OneTime, Converter = new KindToBrush() });
            text.SetValue(TextBlock.TextWrappingProperty, TextWrapping.Wrap);
            list.ItemTemplate = new DataTemplate { VisualTree = text };
            list.FontFamily = new FontFamily("Consolas");
            list.FontSize = 12;
            list.Margin = new Thickness(4, 6, 0, 6);
            list.ItemsSource = lines;
            list.CommandBindings.Add(new CommandBinding(ApplicationCommands.Copy, (s, e) => CopySelected()));
            hint.HorizontalAlignment = HorizontalAlignment.Center;
            Grid log = new Grid();
            log.Children.Add(hint);
            log.Children.Add(list);
            Children.Add(log);
        }

        /// <summary>Shows the present state. Debug may have been switched in another copier window.</summary>
        public void Refresh()
        {
            bool on = groups.Log.DebugOn;
            debug.IsChecked = on;
            hint.Visibility = on ? Visibility.Collapsed : Visibility.Visible;
            list.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
            // Only a change made elsewhere: what is being typed, or was refused, must stay
            if (groups.Log.KeepDays != keepDaysShown) ShowKeepDays();

            bool live = on && Visibility == Visibility.Visible;
            if (live == timer.IsEnabled) return;
            timer.IsEnabled = live;
            if (live) ShowNewLines();
        }

        #region Days to keep

        private void ShowKeepDays()
        {
            keepDaysShown = groups.Log.KeepDays;
            keepDays.Text = keepDaysShown.ToString(CultureInfo.InvariantCulture);
            keepDays.BorderBrush = Theme.InputLine;
            keepNote.Text = "Older files are deleted at the next start or the next day.";
            keepNote.ToolTip = null;
            keepNote.Foreground = Theme.Dim;
        }

        private void SaveKeepDays()
        {
            int days;
            string problem = int.TryParse(keepDays.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out days)
                ? groups.SetKeepLogDays(days)
                : FileLog.KeepDaysLimit.Name + " must be " + FileLog.KeepDaysLimit.RangeText + ".";
            if (problem == null)
            {
                ShowKeepDays();
                return;
            }
            keepDaysShown = groups.Log.KeepDays;        // it may be in use although it could not be saved
            keepDays.BorderBrush = Theme.Red;
            keepNote.Text = problem;
            keepNote.ToolTip = problem;
            keepNote.Foreground = Theme.Red;
        }

        #endregion

        #region Live log

        private void ShowNewLines()
        {
            List<LogLine> added = groups.Log.ReadNew(ref position);
            if (added.Count == 0) return;

            list.ApplyTemplate();
            ScrollViewer scroll = (ScrollViewer)list.Template.FindName("scroll", list);
            bool atEnd = scroll.VerticalOffset >= scroll.ScrollableHeight - 1;
            double offset = scroll.VerticalOffset;

            int drop = Math.Max(0, lines.Count + added.Count - FileLog.RecentLines);
            if (drop >= lines.Count) lines.Clear();
            else for (int i = 0; i < drop; i++) lines.RemoveAt(0);
            foreach (LogLine line in added) lines.Add(line);

            // Someone who scrolled up is reading: keep the same lines in view. The offset counts lines.
            if (atEnd) scroll.ScrollToEnd();
            else if (drop > 0) scroll.ScrollToVerticalOffset(Math.Max(0, offset - drop));
        }

        private void CopySelected()
        {
            HashSet<LogLine> chosen = new HashSet<LogLine>(list.SelectedItems.Cast<LogLine>());
            if (chosen.Count == 0) return;
            try { Clipboard.SetText(string.Join(Environment.NewLine, lines.Where(chosen.Contains).Select(l => l.Text))); }
            catch (ExternalException) { }       // another program is using the clipboard
        }

        private sealed class KindToBrush : IValueConverter
        {
            public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
            {
                switch ((LogKind)value)
                {
                    case LogKind.Error: return Theme.Red;
                    case LogKind.Warning: return Theme.Amber;
                    case LogKind.Debug: return Theme.Dim;
                    default: return Theme.Text;
                }
            }

            public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
            {
                throw new NotSupportedException();
            }
        }

        #endregion
    }
}
