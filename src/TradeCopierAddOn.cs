using System;
using System.Collections.Generic;
using System.IO;
using System.Windows;
using NinjaTrader.Gui;
using NinjaTrader.Gui.Tools;

namespace NinjaTrader.NinjaScript.AddOns.TradeCopier
{
    /// <summary>
    /// Adds Control Center > New > Trade Copier and owns the copy engines, so copying outlives the window.
    /// </summary>
    public class TradeCopierAddOn : AddOnBase
    {
        private NTMenuItem newMenu;
        private NTMenuItem menuItem;

        private readonly object ownerLock = new object();
        private bool closed;
        private FileLog log;
        private List<CopyEngine> engines;
        private EngineTestWindow window;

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
            // Called for every NinjaTrader window, on that window's own thread.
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

        private void OnMenuItemClick(object sender, RoutedEventArgs e)
        {
            lock (ownerLock)
            {
                if (closed) return;

                // Created on first use: NinjaTrader also makes short-lived instances of the add-on
                if (engines == null)
                {
                    log = new FileLog(Path.Combine(Core.Globals.UserDataDir, "TradeCopier", "logs"));
                    log.Write("Trade Copier " + GetType().Assembly.GetName().Version + " started");
                    engines = new List<CopyEngine>
                    {
                        new CopyEngine(new CopyGroupSettings { Name = "Test 1" }, log.Write),
                        new CopyEngine(new CopyGroupSettings { Name = "Test 2" }, log.Write)
                    };
                }

                if (window != null)
                {
                    window.Activate();
                    return;
                }

                window = new EngineTestWindow(engines, log);
                window.Closed += (s, args) => { lock (ownerLock) { window = null; } };
                window.Show();
            }
        }

        private void Close()
        {
            List<CopyEngine> oldEngines;
            FileLog oldLog;
            EngineTestWindow oldWindow;
            lock (ownerLock)
            {
                closed = true;
                oldEngines = engines;
                oldLog = log;
                oldWindow = window;
                engines = null;
                log = null;
            }

            if (oldEngines != null)
                foreach (CopyEngine engine in oldEngines)
                    engine.Dispose();
            if (oldLog != null)
                oldLog.Dispose();
            if (oldWindow != null && !oldWindow.Dispatcher.HasShutdownStarted)
                oldWindow.Dispatcher.InvokeAsync(oldWindow.CloseWithoutWarning);
        }
    }
}
