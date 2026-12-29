using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using NinjaTrader.Cbi;
using NinjaTrader.NinjaScript.AddOns.TradeCopier;

namespace TradeCopier.Tests
{
    /// <summary>The real view, laid out without a window, driving the real groups against the simulated NinjaTrader.</summary>
    internal static partial class ViewTests
    {
        private sealed class Ui : IDisposable
        {
            private readonly string dir = Path.Combine(Path.GetTempPath(), "TradeCopierTests-" + Guid.NewGuid().ToString("N"));
            public readonly Bench B;
            public readonly CopyGroups Groups;
            public CopierView View;

            public Ui(int groups = 1, bool demo = false)
            {
                B = new Bench(demo ? 2 : 3, demo);
                Groups = new CopyGroups(dir, "test");
                for (int i = 0; i < groups; i++)
                {
                    CopyEngine e;
                    Groups.Add(out e);
                }
                if (groups > 0) Save(0, B.Settings);
                Open();
            }

            public string SettingsPath { get { return Path.Combine(dir, "settings.xml"); } }
            public CopyEngine Engine(int i = 0) { return Groups.Engines[i]; }

            public void Save(int i, CopyGroupSettings s)
            {
                bool applied;
                string problem = Groups.Save(Engine(i), s, out applied);
                True(applied && problem == null, "save: " + problem);
            }

            public void Open(bool onDashboard = false)
            {
                if (View != null) View.Detach();
                View = new CopierView(Groups);
                Pump();
                if (!onDashboard) Click("Copy Groups");
            }

            // Runs what is queued on this thread and lays the view out
            public void Pump()
            {
                View.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
                View.Measure(new Size(1060, 800));
                View.Arrange(new Rect(0, 0, 1060, 800));
                View.UpdateLayout();
            }

            public void Until(Func<bool> condition, string what)
            {
                DateTime end = DateTime.UtcNow.AddSeconds(8);
                while (!condition())
                {
                    if (DateTime.UtcNow > end) throw new Exception("timed out waiting for " + what);
                    Thread.Sleep(10);
                    Pump();
                }
            }

            private static IEnumerable<DependencyObject> All(DependencyObject root)
            {
                yield return root;
                for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
                    foreach (DependencyObject d in All(VisualTreeHelper.GetChild(root, i)))
                        yield return d;
            }

            public T Find<T>(string name, bool must = true) where T : FrameworkElement
            {
                T found = All(View).OfType<T>().FirstOrDefault(x => AutomationProperties.GetName(x).StartsWith(name, StringComparison.Ordinal)
                    || (x is ContentControl && (((ContentControl)(object)x).Content as string) == name));
                if (found == null && must) throw new Exception("not found: " + typeof(T).Name + " '" + name + "'");
                return found;
            }

            public bool Shows(string text)
            {
                return All(View).OfType<TextBlock>().Any(t => t.Text.Contains(text) && IsShown(t));
            }

            public IEnumerable<T> All<T>() { return All(View).OfType<T>(); }

            private static bool IsShown(DependencyObject d)
            {
                for (; d != null; d = VisualTreeHelper.GetParent(d))
                    if (d is UIElement && ((UIElement)d).Visibility != Visibility.Visible) return false;
                return true;
            }

            public ListBox Log { get { return All(View).OfType<ListBox>().Single(); } }
            public string LogText { get { return string.Join("\n", Log.Items.Cast<LogLine>().Select(l => l.Text)); } }

            public void Click(string name)
            {
                Click(Find<Button>(name), name);
            }

            private void Click(ButtonBase b, string name)
            {
                True(b.IsEnabled, "'" + name + "' is disabled");
                b.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                Pump();
            }

            public void Check(string name, bool on)
            {
                CheckBox c = Find<CheckBox>(name);
                c.IsChecked = on;
                Click(c, name);
            }

            /// <summary>For a check box found by the text beside it.</summary>
            public void CheckLabelled(string text, bool on)
            {
                CheckBox c = All(View).OfType<CheckBox>().Single(x => x.Content is TextBlock && ((TextBlock)x.Content).Text == text);
                c.IsChecked = on;
                Click(c, text);
            }

            public void SelectGroup(string name)
            {
                Click(All(View).OfType<Button>().Single(b => b.Content is DockPanel && ((DockPanel)b.Content).Children[1] is TextBlock
                    && ((TextBlock)((DockPanel)b.Content).Children[1]).Text == name), name);
            }

            public void Type(string box, string text)
            {
                Find<TextBox>(box).Text = text;
                Pump();
            }

            /// <summary>Clicks, and answers the questions that follow, each with a button's text.</summary>
            public List<string> ClickAndAnswer(string name, params string[] answers)
            {
                return Answering(() => Click(name), answers);
            }

            public List<string> Answering(Action action, params string[] answers)
            {
                List<string> texts = new List<string>();
                Queue<string> left = new Queue<string>(answers);
                Exception failed = null;
                DispatcherTimer t = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(15) };
                DateTime end = DateTime.UtcNow.AddSeconds(8);
                t.Tick += (s, e) =>
                {
                    if (!View.IsAsking) return;
                    try
                    {
                        View.Measure(new Size(1060, 800));
                        View.Arrange(new Rect(0, 0, 1060, 800));
                        if (left.Count == 0) throw new Exception("unexpected question");
                        texts.Add(string.Join("\n", All(View.Children[View.Children.Count - 1]).OfType<TextBlock>().Select(x => x.Text)));
                        Find<Button>(left.Dequeue()).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                    }
                    catch (Exception exc)
                    {
                        failed = failed ?? exc;
                        t.Stop();
                        View.Detach();
                    }
                };
                t.Start();
                action();
                t.Stop();
                if (failed != null) throw failed;
                True(left.Count == 0, "not asked: " + string.Join(", ", left));
                True(DateTime.UtcNow < end, "questions took too long");
                return texts;
            }

            public void Render(string file, int width = 1060, int height = 800, int scale = 1)
            {
                Pump();
                View.Measure(new Size(width, height));
                View.Arrange(new Rect(0, 0, width, height));
                View.UpdateLayout();
                RenderTargetBitmap bmp = new RenderTargetBitmap(width * scale, height * scale, 96 * scale, 96 * scale, PixelFormats.Pbgra32);
                bmp.Render(View);
                PngBitmapEncoder png = new PngBitmapEncoder();
                png.Frames.Add(BitmapFrame.Create(bmp));
                using (FileStream f = File.Create(file)) png.Save(f);
            }

            public void Dispose()
            {
                View.Detach();
                Groups.Dispose();
                B.Dispose();
                Directory.Delete(dir, true);
            }
        }

        private static void True(bool ok, string what) { if (!ok) throw new Exception(what); }
        private static void Eq<T>(T expected, T actual, string what) { True(Equals(expected, actual), what + ": expected " + expected + ", got " + actual); }

        private static void OnUiThread(Action test)
        {
            Exception failed = null;
            Thread t = new Thread(() =>
            {
                try { test(); }
                catch (Exception e) { failed = e; }
                finally { Dispatcher.CurrentDispatcher.InvokeShutdown(); }
            });
            t.SetApartmentState(ApartmentState.STA);
            t.IsBackground = true;
            t.Start();
            if (!t.Join(40000)) throw new Exception("the window hung");
            if (failed != null) ExceptionDispatchInfo.Capture(failed).Throw();
        }

        // ---------------------------------------------------------------- tests

        public static void View_NinjaTraderExitIsRecognized()
        {
            bool duringExit = false;
            NinjaTrader.Gui.Tools.NTWindow.ApplicationExit(() => duringExit = HostExit.IsClosingWindows());
            True(duringExit, "a close coming from NinjaTrader's exit is not recognized");
            True(!HostExit.IsClosingWindows(), "an ordinary close is taken for NinjaTrader's exit");
        }

        public static void View_EditIsUsedOnlyAfterSave()
        {
            OnUiThread(() =>
            {
                using (Ui ui = new Ui())
                {
                    string f1 = ui.B.F[0].Name, before = File.ReadAllText(ui.SettingsPath);
                    True(!ui.Find<Button>("Save").IsEnabled, "nothing to save yet");
                    ui.Type("Max position", "3");
                    ui.Check(f1, false);
                    ui.Click("Order");
                    Eq(10, ui.Engine().GetSettings().MaxPositionPerAccount, "in use before saving");
                    Eq(before, File.ReadAllText(ui.SettingsPath), "file before saving");
                    True(ui.Shows("Unsaved changes"), "strip says unsaved");
                    True(!ui.Find<SwitchButton>("Copying for").IsEnabled, "ON must be blocked");
                    True(!ui.Find<Button>("RESET ").IsEnabled, "RESET must be blocked");

                    ui.Click("Save");
                    CopyGroupSettings s = ui.Engine().GetSettings();
                    Eq(3, s.MaxPositionPerAccount, "max position");
                    Eq(CopyGroupMode.Order, s.Mode, "mode");
                    True(!s.FollowerAccounts.Contains(f1) && s.FollowerAccounts.Count == 2, "followers");
                    True(!ui.View.HasUnsavedChanges && ui.Find<SwitchButton>("Copying for").IsEnabled, "ready again");
                    True(File.ReadAllText(ui.SettingsPath).Contains("maxPositionPerAccount=\"3\""), "file");
                }
            });
        }

        public static void View_FailedDiskWriteCanBeSavedAgain()
        {
            OnUiThread(() =>
            {
                using (Ui ui = new Ui())
                {
                    ui.Type("Max position", "2");
                    using (new FileStream(ui.SettingsPath, FileMode.Open, FileAccess.Read, FileShare.None))
                    {
                        string text = ui.ClickAndAnswer("Save", "OK").Single();
                        True(text.Contains("could not be written"), "warning: " + text);
                    }
                    ui.Pump();
                    ui.Click("Save");
                    True(File.ReadAllText(ui.SettingsPath).Contains("maxPositionPerAccount=\"2\""), "written the second time");
                    True(!ui.View.HasUnsavedChanges, "nothing left to save");
                }
            });
        }

        public static void View_DiscardBringsSavedValuesBack()
        {
            OnUiThread(() =>
            {
                using (Ui ui = new Ui())
                {
                    ui.Type("Group name", "Other");
                    ui.Type("Max position", "abc");
                    ui.Check(ui.B.F[1].Name, false);
                    ui.Find<ComboBox>("Master").SelectedItem = ui.B.F[0].Name;
                    ui.Pump();
                    ui.Click("Discard");
                    Eq(ui.B.Settings.Name, ui.Find<TextBox>("Group name").Text, "name");
                    Eq("10", ui.Find<TextBox>("Max position").Text, "max position");
                    Eq(ui.B.M.Name, (string)ui.Find<ComboBox>("Master").SelectedItem, "Master");
                    True(ui.B.F.All(f => ui.Find<CheckBox>(f.Name).IsChecked == true), "followers ticked");
                    True(!ui.View.HasUnsavedChanges, "no edits left");
                }
            });
        }

        public static void View_BadNumbersCannotBeSaved()
        {
            OnUiThread(() =>
            {
                using (Ui ui = new Ui())
                {
                    foreach (string bad in new[] { "", "0", "1001", "2.5", "1,5", "ten", "-3", "1e2" })
                    {
                        ui.Type("Max position", bad);
                        True(!ui.Find<Button>("Save").IsEnabled, "'" + bad + "' must not be saved");
                    }
                    ui.Type("Max position", "1000");
                    True(ui.Find<Button>("Save").IsEnabled, "1000 is allowed");

                    // Order Mode needs whole multipliers
                    ui.CheckLabelled("Quantity multiplier", true);
                    ui.Type("Quantity multiplier", "1.5");
                    True(ui.Find<Button>("Save").IsEnabled, "1.5 is allowed in Execution Mode");
                    ui.Click("Order");
                    True(!ui.Find<Button>("Save").IsEnabled, "1.5 is not allowed in Order Mode");

                    // A wrong value of a setting that no longer applies can still be corrected
                    ui.Type("Quantity multiplier", "2");
                    ui.Type("Modify throttle", "5");
                    ui.Click("Execution");
                    True(ui.Find<TextBox>("Modify throttle").IsEnabled, "wrong throttle reachable");
                    ui.Type("Modify throttle", "250");
                    True(!ui.Find<TextBox>("Modify throttle").IsEnabled, "throttle does not apply");
                }
            });
        }

        public static void View_LockedWhileCopyingAndSwitchesOff()
        {
            OnUiThread(() =>
            {
                using (Ui ui = new Ui())
                {
                    ui.Click("Copying for");
                    ui.Until(() => ui.Shows("Locked while copying"), "lock");
                    True(ui.Find<SwitchButton>("Copying for").IsOn, "switch shows ON");
                    True(!ui.Find<TextBox>("Max position").IsEnabled && !ui.Find<ComboBox>("Master").IsEnabled
                         && !ui.Find<CheckBox>(ui.B.F[0].Name).IsEnabled && !ui.Find<Button>("Remove group").IsEnabled, "locked");
                    ui.Open();
                    True(ui.Find<SwitchButton>("Copying for").IsOn && ui.Shows("Locked while copying"), "a reopened window shows the same");
                    ui.Click("Copying for");
                    ui.Until(() => !ui.Shows("Locked while copying"), "unlock");
                    True(ui.Find<TextBox>("Max position").IsEnabled, "unlocked");
                }
            });
        }

        // Another window can turn the group on while this one has edits
        public static void View_UnsavedEditsNeverBlockTurningOff()
        {
            OnUiThread(() =>
            {
                using (Ui ui = new Ui())
                {
                    ui.Type("Max position", "5");
                    ui.B.Engine = ui.Engine();
                    ui.Groups.Toggle(ui.Engine(), ui.B);
                    ui.Until(() => ui.Shows("Locked while copying"), "copying");
                    True(!ui.Find<Button>("Save").IsEnabled, "no saving while copying");
                    ui.Click("Copying for");
                    ui.Until(() => !ui.Engine().IsLocked, "off");
                    Eq("5", ui.Find<TextBox>("Max position").Text, "edit kept");
                }
            });
        }

        public static void View_OutOfSyncQuestionAndAnswer()
        {
            OnUiThread(() =>
            {
                using (Ui ui = new Ui())
                {
                    ui.B.SetPosition(ui.B.F[0], 1);
                    string text = ui.ClickAndAnswer("Copying for", "No").Single();
                    True(text.Contains("don't match the master") && text.StartsWith(ui.B.Settings.Name), "question names the group: " + text);
                    True(!ui.Engine().IsLocked, "No leaves copying off");
                    ui.ClickAndAnswer("Copying for", "Yes");
                    ui.Until(() => ui.Shows("Out of Sync"), "Out of Sync shown");
                }
            });
        }

        public static void View_ClosingAnswersAnOpenQuestionSafely()
        {
            OnUiThread(() =>
            {
                using (Ui ui = new Ui())
                {
                    ui.B.SetPosition(ui.B.F[0], 1);
                    int sent = ui.B.F[0].Submits;
                    ui.View.Dispatcher.InvokeAsync(ui.View.Detach, DispatcherPriority.Background);
                    ui.Find<Button>("RESET ").RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                    ui.B.Settle();
                    Eq(sent, ui.B.F[0].Submits, "orders sent");
                    True(!ui.Engine().IsLocked, "nothing left running");
                }
            });
        }

        // In a real window, off screen and never activated: popups and keys need one
        public static void View_MasterListOpensAndEscapeIsSafe()
        {
            OnUiThread(() =>
            {
                using (Ui ui = new Ui())
                {
                    Window w = new Window { Content = ui.View, Left = -5000, Top = -5000, Width = 1060, Height = 800, ShowActivated = false, ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.Manual };
                    w.Show();
                    try
                    {
                        ComboBox master = ui.Find<ComboBox>("Master");
                        master.IsDropDownOpen = true;
                        ui.Pump();
                        Popup popup = (Popup)master.Template.FindName("PART_Popup", master);
                        ComboBoxItem item = (ComboBoxItem)master.ItemContainerGenerator.ContainerFromItem(ui.B.M.Name);
                        True(popup.IsOpen && item != null && item.IsVisible && item.ActualHeight > 10, "list shows the accounts");
                        master.IsDropDownOpen = false;

                        ui.B.SetPosition(ui.B.F[0], 1);
                        ui.View.Dispatcher.InvokeAsync(() =>
                        {
                            UIElement veil = ui.View.Children[ui.View.Children.Count - 1];
                            veil.RaiseEvent(new System.Windows.Input.KeyEventArgs(System.Windows.Input.Keyboard.PrimaryDevice, PresentationSource.FromVisual(veil), 0,
                                System.Windows.Input.Key.Escape) { RoutedEvent = UIElement.PreviewKeyDownEvent });
                        }, DispatcherPriority.Background);
                        ui.Find<Button>("RESET ").RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                        ui.B.Settle();
                        Eq(0, ui.B.F[0].Submits, "orders sent after Escape");
                    }
                    finally { w.Close(); }
                }
            });
        }

        public static void View_CloseWarnings()
        {
            OnUiThread(() =>
            {
                using (Ui ui = new Ui())
                {
                    True(ui.View.ConfirmClose(), "nothing to ask");
                    ui.Click("Copying for");
                    ui.Until(() => ui.Engine().GetStatus().Copying, "copying");
                    bool close = true;
                    string text = ui.Answering(() => close = ui.View.ConfirmClose(), "Keep open").Single();
                    True(!close && text.Contains("Copying stays ON") && text.Contains(ui.B.Settings.Name), "warning: " + text);
                    ui.Answering(() => close = ui.View.ConfirmClose(), "Close window");
                    True(close && ui.Engine().GetStatus().Copying, "closes and keeps copying");
                    ui.Click("Copying for");
                    ui.Until(() => !ui.Engine().IsLocked, "off");
                    ui.Type("Group name", "X");
                    text = ui.Answering(() => close = ui.View.ConfirmClose(), "Keep open").Single();
                    True(!close && text.Contains("not saved"), "unsaved warning: " + text);
                }
            });
        }

        public static void View_AddAndRemoveGroups()
        {
            OnUiThread(() =>
            {
                using (Ui ui = new Ui(0))
                {
                    True(ui.Shows("No Copy Groups yet"), "first run");
                    ui.Click("+ Add group");
                    ui.Click("+ Add group");
                    Eq("Copy Group 2", ui.Find<TextBox>("Group name").Text, "new group is shown");
                    ui.ClickAndAnswer("Remove group", "Keep");
                    Eq(2, ui.Groups.Engines.Count, "kept");
                    ui.ClickAndAnswer("Remove group", "Remove");
                    ui.Pump();
                    Eq("Copy Group 1", ui.Engine().GetSettings().Name, "removed the right one");
                    Eq("Copy Group 1", ui.Find<TextBox>("Group name").Text, "the other is shown");
                }
            });
        }

        public static void View_AccountNotes()
        {
            OnUiThread(() =>
            {
                using (Ui ui = new Ui(2))
                {
                    CopyGroupSettings s = ui.Engine(1).GetSettings();
                    s.FollowerAccounts.Add("Gone " + ui.B.M.Name);
                    ui.Save(1, s);
                    ui.B.F[2].Connection.Set(ConnectionStatus.Disconnected);
                    ui.Pump();
                    ui.Until(() => ui.Shows("1 not connected"), "strip note");
                    ui.SelectGroup("Copy Group 2");
                    True(ui.Find<CheckBox>("Gone " + ui.B.M.Name).IsChecked == true, "a saved account NinjaTrader does not know stays listed");
                    True(ui.Shows("Not connected") && ui.Shows("Also in " + ui.B.Settings.Name), "notes");
                    ui.Find<ComboBox>("Master").SelectedItem = ui.B.F[0].Name;
                    ui.Pump();
                    True(ui.Find<CheckBox>(ui.B.F[0].Name, false) == null, "the Master is not offered as a Follower");
                }
            });
        }

        public static void View_UnreadableFileIsShown()
        {
            OnUiThread(() =>
            {
                using (Ui ui = new Ui(0))
                {
                    string dir = Path.Combine(Path.GetTempPath(), "TradeCopierTests-" + Guid.NewGuid().ToString("N"));
                    Directory.CreateDirectory(dir);
                    File.WriteAllText(Path.Combine(dir, "settings.xml"), "broken");
                    try
                    {
                        using (CopyGroups g = new CopyGroups(dir, "test"))
                        {
                            CopierView old = ui.View;
                            old.Detach();
                            ui.View = new CopierView(g);
                            ui.Pump();
                            True(ui.Shows("could not be read"), "problem shown");
                            ui.Click("+ Add group");
                            ui.Pump();
                            True(!ui.Shows("could not be read"), "gone after saving");
                            ui.View.Detach();
                        }
                    }
                    finally { Directory.Delete(dir, true); }
                }
            });
        }

        public static void View_LiveLogOnlyInDebugMode()
        {
            OnUiThread(() =>
            {
                using (Ui ui = new Ui())
                {
                    ListBox list = ui.Log;
                    ui.Click("Logging");
                    True(ui.Shows("Turn on Debug log") && list.Visibility != Visibility.Visible, "no live log while debug is off");
                    ui.Check("Debug log", true);
                    True(ui.Groups.Log.DebugOn, "debug on");
                    ui.Click("Logging (debug on)");
                    ui.Until(() => ui.LogText.Contains("Debug logging ON"), "the live log");

                    // Copying goes on while debug is switched
                    ui.Click("Copying for " + ui.B.Settings.Name);
                    ui.Until(() => ui.Engine().GetStatus().Copying, "copying");
                    ui.B.Place(ui.B.M, OrderAction.Buy, 1);
                    ui.Until(() => ui.LogText.Contains("DEBUG Master execution"), "debug lines");
                    ui.Check("Debug log", false);
                    True(list.Visibility != Visibility.Visible && ui.Find<Button>("Logging", false) != null, "live log gone");
                    ui.B.Place(ui.B.M, OrderAction.Buy, 1);
                    ui.B.Nets("copied with debug on and off", 2, 2, 2);

                    ui.Click("Copy Groups");
                    True(ui.Shows("Mode") && !ui.Shows("Turn on Debug log"), "back on the Copy Groups tab");
                }
            });
        }

        public static void View_LiveLogKeepsTheLastLinesAndTheReadersPlace()
        {
            OnUiThread(() =>
            {
                using (Ui ui = new Ui())
                {
                    ui.Click("Logging");
                    ui.Check("Debug log", true);
                    for (int i = 0; i < FileLog.RecentLines; i++) ui.Groups.Log.Write(LogKind.Info, "line " + i);
                    ui.Until(() => ui.LogText.EndsWith("line 999"), "the lines");
                    Eq(FileLog.RecentLines, ui.Log.Items.Count, "lines kept");
                    ScrollViewer scroll = (ScrollViewer)ui.Log.Template.FindName("scroll", ui.Log);
                    True(scroll.ScrollableHeight > 0 && scroll.VerticalOffset >= scroll.ScrollableHeight - 1, "newest line in view");

                    scroll.ScrollToVerticalOffset(500);
                    ui.Pump();
                    string reading = ((LogLine)ui.Log.Items[(int)scroll.VerticalOffset]).Text;
                    for (int i = 0; i < 10; i++) ui.Groups.Log.Write(LogKind.Info, "more " + i);
                    ui.Until(() => ui.LogText.EndsWith("more 9"), "more lines");
                    Eq(FileLog.RecentLines, ui.Log.Items.Count, "lines kept");
                    Eq(reading, ((LogLine)ui.Log.Items[(int)scroll.VerticalOffset]).Text, "top line while reading");
                }
            });
        }

        public static void View_DaysToKeepLogsCountWhenDoneTyping()
        {
            OnUiThread(() =>
            {
                using (Ui ui = new Ui())
                {
                    ui.Click("Logging");
                    TextBox box = ui.Find<TextBox>("Days to keep logs");
                    Action done = () => box.RaiseEvent(new KeyboardFocusChangedEventArgs(Keyboard.PrimaryDevice, 0, box, null) { RoutedEvent = Keyboard.LostKeyboardFocusEvent });
                    Eq("30", box.Text, "default");
                    ui.Type("Days to keep logs", "9");
                    Thread.Sleep(1100);     // the window refreshes itself every second
                    ui.Pump();
                    Eq("9", box.Text, "typed so far");
                    Eq(30, ui.Groups.Log.KeepDays, "while typing");
                    ui.Type("Days to keep logs", "90");
                    done();
                    Eq(90, ui.Groups.Log.KeepDays, "in use");
                    True(File.ReadAllText(ui.SettingsPath).Contains("keepLogDays=\"90\""), "saved");
                    foreach (string bad in new[] { "0", "366", "", "x", "1.5" })
                    {
                        ui.Type("Days to keep logs", bad);
                        done();
                        ui.Pump();
                        True(ui.Shows("must be 1 to 365"), "refused: " + bad);
                        Eq(90, ui.Groups.Log.KeepDays, "in use after " + bad);
                    }
                    ui.Type("Days to keep logs", "45");
                    ui.Open();      // closing the window is also done typing
                    Eq(45, ui.Groups.Log.KeepDays, "after closing the window");
                }
            });
        }

        public static void View_AnswersAreLogged()
        {
            OnUiThread(() =>
            {
                using (Ui ui = new Ui())
                {
                    string name = ui.B.Settings.Name;
                    ui.B.SetPosition(ui.B.F[0], 1);
                    ui.ClickAndAnswer("Copying for " + name, "No");
                    ui.ClickAndAnswer("Copying for " + name, "Yes");
                    ui.Until(() => ui.Engine().GetStatus().Copying, "copying");
                    ui.Answering(() => ui.View.ConfirmClose(), "Keep open");
                    string log = null;
                    ui.Until(() => { log = LogTests.Read(ui.Groups.Log.Folder); return log.Contains("Keep open"); }, "log lines");
                    foreach (string line in new[]
                    {
                        "[" + name + "] Asked 'Trade Copier - Followers Out Of Sync', answered: No",
                        "[" + name + "] Asked 'Trade Copier - Followers Out Of Sync', answered: Yes",
                        "Asked 'Trade Copier - Close While Copying', answered: Keep open"
                    })
                        True(log.Contains(line), "missing: " + line + "\n" + log);
                }
            });
        }

        // ---------------------------------------------------------------- pictures

        /// <summary>Draws the window's main states to PNG files, to be looked at. Run with: render folder</summary>
        public static void View_DashboardOpensFirstAndFollowsCopying()
        {
            OnUiThread(() =>
            {
                using (Ui ui = new Ui())
                {
                    ui.Open(true);
                    foreach (Account a in ui.B.F.Concat(new[] { ui.B.M }))
                    {
                        a.Money[AccountItem.UnrealizedProfitLoss] = 0;
                        a.Money[AccountItem.RealizedProfitLoss] = 1000.5;
                    }
                    ui.Until(() => ui.Shows("+4,002.00"), "the total");
                    True(ui.Shows("nothing is copying") && ui.Shows("4 accounts"), "tiles while off");
                    ui.ClickAndAnswer("Copying for " + ui.B.Settings.Name);
                    ui.Until(() => ui.Shows("3 of 3"), "Followers in sync");
                    ui.B.F[0].RejectNext = 1;
                    ui.B.Place(ui.B.M, OrderAction.Buy, 1);
                    ui.Until(() => ui.Shows("2 of 3") && ui.Shows("Flat, target Long 1") && ui.Shows("Long 1 of 1"), "the Follower that failed");
                    ui.Until(() => ui.Shows("2 filled") && ui.Shows("3 sent, 1 failed"), "order counts");
                    ui.Click("Copying for " + ui.B.Settings.Name);
                    ui.Until(() => !ui.Shows("target Long"), "no targets once off");

                    ui.Click("Trading performance");
                    True(ui.Shows("Profit factor") && !ui.Shows("Working orders"), "the other table");
                    ui.B.Es.Last = 5001;
                    ui.B.Place(ui.B.M, OrderAction.Sell, 1);
                    ui.Until(() => ui.Shows("no losses") && ui.Shows("100%"), "the Master's trade");
                    ui.Click("Accounts");
                    True(ui.Shows("Working orders"), "back again");
                }
                using (Ui ui = new Ui(0))
                {
                    ui.Open(true);
                    True(ui.Shows("Add a Copy Group to choose"), "without groups the window opens on Copy Groups");
                }
            });
        }

        public static void View_DashboardReadsOnlyWhileShown()
        {
            OnUiThread(() =>
            {
                using (Ui ui = new Ui())
                {
                    ui.B.M.Money[AccountItem.CashValue] = 1234;
                    ui.Open(true);
                    ui.Until(() => ui.Shows("1,234.00"), "the balance");
                    ui.Click("Logging");
                    ui.B.M.Money[AccountItem.CashValue] = 5678;
                    DateTime end = DateTime.UtcNow.AddSeconds(2.5);
                    ui.Until(() => DateTime.UtcNow > end, "two ticks");
                    TextBlock hidden = ui.All<TextBlock>().First(t => t.Text == "1,234.00");
                    ui.Click("Dashboard");
                    ui.Until(() => hidden.Text == "5,678.00", "a new read, in the same row");
                }
            });
        }

        private static void RenderDashboard(Ui ui, string folder)
        {
            int n = 0;
            foreach (Account a in ui.B.F.Concat(new[] { ui.B.M }))
            {
                a.CommissionEach = 1.24;
                a.Money[AccountItem.UnrealizedProfitLoss] = 84 - 20 * n;
                a.Money[AccountItem.RealizedProfitLoss] = 310.5 - 200 * n;
                a.Money[AccountItem.CashValue] = 150310.5 + n++;
            }
            foreach (double move in new[] { 4, -2, 3, 5, -1.5 })
            {
                ui.B.Place(ui.B.M, OrderAction.Buy, 1);
                ui.B.Es.Last += move;
                ui.B.Place(ui.B.M, OrderAction.Sell, 1);
            }
            ui.B.Place(ui.B.M, OrderAction.Buy, 2);
            ui.B.Place(ui.B.F[0], OrderAction.Sell, 1);
            ui.B.Market.Post(() => FakeMarket.SetPosition(ui.B.F[0], ui.B.Nq, -1));
            ui.Click("Dashboard");
            DateTime end = DateTime.UtcNow.AddSeconds(2.5);
            ui.Until(() => DateTime.UtcNow > end, "two reads");
            ui.Render(Path.Combine(folder, "8-dashboard.png"));
            ui.Render(Path.Combine(folder, "9-dashboard-narrow.png"), 820, 480);
            ui.Click("Trading performance");
            ui.Render(Path.Combine(folder, "10-dashboard-trades.png"));
            ui.Click("Copy Groups");
        }

        public static void Render(string folder)
        {
            Directory.CreateDirectory(folder);
            OnUiThread(() =>
            {
                using (Ui ui = new Ui(3))
                {
                    CopyGroupSettings a = ui.B.Settings;
                    a.Name = "Morning";
                    a.Mode = CopyGroupMode.Order;
                    a.FollowerAccounts.RemoveRange(1, 2);
                    ui.Save(0, a);
                    Account m2 = ui.B.AddAccount("M2"), f9 = ui.B.AddAccount("F9");
                    CopyGroupSettings b = new CopyGroupSettings { Name = "Evaluations", MasterAccount = m2.Name, AutoCorrect = true, UseQuantityMultiplier = true, QuantityMultiplier = 2 };
                    b.FollowerAccounts.Add(ui.B.F[1].Name);
                    ui.Save(1, b);
                    CopyGroupSettings c = new CopyGroupSettings { Name = "Practice", MasterAccount = ui.B.AddAccount("M3").Name };
                    c.FollowerAccounts.Add(f9.Name);
                    c.FollowerAccounts.Add("Saved but unknown");
                    ui.Save(2, c);
                    ui.B.SetPosition(ui.B.F[1], 1);
                    ui.Open();
                    ui.Click("Copying for Morning");
                    ui.ClickAndAnswer("Copying for Evaluations", "Yes");
                    ui.Until(() => ui.Shows("Out of Sync"), "Out of Sync");
                    ui.Render(Path.Combine(folder, "1-copying.png"));
                    RenderDashboard(ui, folder);
                    ui.SelectGroup("Practice");
                    ui.Render(Path.Combine(folder, "2-off.png"));
                    ui.Type("Max position", "1500");
                    ui.Render(Path.Combine(folder, "3-unsaved.png"));
                    ui.Click("Discard");
                    DispatcherTimer t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
                    t.Tick += (s, e) => { t.Stop(); ui.Render(Path.Combine(folder, "4-question.png")); ui.Find<Button>("No").RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent)); };
                    t.Start();
                    ui.Click("RESET Evaluations");
                    ui.Click("Logging");
                    ui.Render(Path.Combine(folder, "6-logging-off.png"));
                    ui.Check("Debug log", true);
                    ui.B.F[0].RejectNext = 1;
                    ui.B.Place(ui.B.M, OrderAction.Buy, 1, OrderType.Limit, 4990);
                    ui.B.Place(ui.B.M, OrderAction.Buy, 1, OrderType.Limit, 4991);
                    ui.Until(() => ui.LogText.Contains("4991"), "the live log");
                    ui.Render(Path.Combine(folder, "7-logging-debug.png"));
                }
                using (Ui ui = new Ui(0)) ui.Render(Path.Combine(folder, "5-first-run.png"));
            });
        }
    }
}
