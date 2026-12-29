using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using NinjaTrader.Gui;
using NinjaTrader.Gui.Tools;

namespace NinjaTrader.NinjaScript.AddOns.TradeCopier
{
    /// <summary>
    /// Adds Control Center > New > Trade Copier and owns the Copy Groups, so copying outlives the window.
    /// </summary>
    public class TradeCopierAddOn : AddOnBase
    {
        private NTMenuItem newMenu;
        private NTMenuItem menuItem;

        private readonly object ownerLock = new object();
        private bool closed;
        private CopyGroups groups;
        private readonly List<CopierWindow> windows = new List<CopierWindow>();

        protected override void OnStateChange()
        {
            if (State == State.SetDefaults)
            {
                Name        = "Trade Copier";
                Description = "Copies a Master account's trading to its Followers.";
            }
            else if (State == State.Terminated)
            {
                Close();
            }
        }

        protected override void OnWindowCreated(Window window)
        {
            // Called for every NinjaTrader window, on that window's own thread. Copier windows that NinjaTrader restored
            // with a workspace get their groups here.
            CopierWindow copierWindow = window as CopierWindow;
            if (copierWindow != null)
            {
                Attach(copierWindow);
                return;
            }

            ControlCenter controlCenter = window as ControlCenter;
            if (controlCenter == null || menuItem != null)
                return;

            newMenu = controlCenter.FindFirst("ControlCenterMenuItemNew") as NTMenuItem;
            if (newMenu == null)
                return;

            menuItem = new NTMenuItem
            {
                Header = "Trade Copier",
                Style  = Application.Current.TryFindResource("MainMenuItem") as Style
            };
            menuItem.Click += OnMenuItemClick;
            newMenu.Items.Add(menuItem);
        }

        protected override void OnWindowDestroyed(Window window)
        {
            if (menuItem == null || !(window is ControlCenter))
                return;

            menuItem.Click -= OnMenuItemClick;
            newMenu.Items.Remove(menuItem);
            menuItem = null;
            newMenu  = null;
        }

        // Shows the copier window of the current workspace, or opens one
        private async void OnMenuItemClick(object sender, RoutedEventArgs e)
        {
            List<CopierWindow> open;
            lock (ownerLock) { open = windows.ToList(); }
            foreach (CopierWindow w in open)
            {
                try
                {
                    if (await w.Dispatcher.InvokeAsync<bool>(w.TryActivate)) return;
                }
                catch (OperationCanceledException) { }      // its thread has ended
            }

            // NinjaTrader spreads its windows over a few threads
            _ = Core.Globals.RandomDispatcher.BeginInvoke(new Action(() =>
            {
                CopierWindow w = new CopierWindow();
                if (Attach(w)) w.Show();
            }));
        }

        // On the window's own thread. Returns false if the add-on is closing.
        private bool Attach(CopierWindow window)
        {
            CopyGroups shown;
            lock (ownerLock)
            {
                if (closed) return false;
                if (groups == null)     // on first use: NinjaTrader also makes short-lived instances of the add-on
                    groups = new CopyGroups(Path.Combine(Core.Globals.UserDataDir, "TradeCopier"), GetType().Assembly.GetName().Version.ToString());
                shown = groups;
                if (!windows.Contains(window))
                {
                    windows.Add(window);
                    window.Closed += (s, e) => { lock (ownerLock) { windows.Remove(window); } };
                }
            }
            window.Attach(shown);
            return true;
        }

        private void Close()
        {
            CopyGroups oldGroups;
            List<CopierWindow> oldWindows;
            lock (ownerLock)
            {
                closed = true;
                oldGroups = groups;
                groups = null;
                oldWindows = windows.ToList();
            }

            if (oldGroups != null)
                oldGroups.Dispose();
            foreach (CopierWindow w in oldWindows)
                if (!w.Dispatcher.HasShutdownStarted)
                    w.Dispatcher.InvokeAsync(w.CloseWithoutQuestions);
        }
    }
}
