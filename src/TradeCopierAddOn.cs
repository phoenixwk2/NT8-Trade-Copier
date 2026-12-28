using System.Windows;
using NinjaTrader.Gui;
using NinjaTrader.Gui.Tools;

namespace NinjaTrader.NinjaScript.AddOns.TradeCopier
{
    /// <summary>
    /// Load test (build step 1): adds Control Center > New > Trade Copier. The item does nothing when clicked.
    /// </summary>
    public class TradeCopierAddOn : AddOnBase
    {
        private NTMenuItem newMenu;
        private NTMenuItem menuItem;

        protected override void OnStateChange()
        {
            if (State == State.SetDefaults)
            {
                Name        = "Trade Copier";
                Description = "Copies a Master account's trading to its Followers.";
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
            newMenu.Items.Add(menuItem);
        }

        protected override void OnWindowDestroyed(Window window)
        {
            if (menuItem == null || !(window is ControlCenter))
                return;

            newMenu.Items.Remove(menuItem);
            menuItem = null;
            newMenu  = null;
        }
    }
}
