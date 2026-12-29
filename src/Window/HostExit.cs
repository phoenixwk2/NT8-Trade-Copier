using System.Diagnostics;
using System.Linq;
using System.Reflection;

namespace NinjaTrader.NinjaScript.AddOns.TradeCopier
{
    internal static class HostExit
    {
        /// <summary>
        /// True if NinjaTrader's exit is what is closing windows now. NinjaTrader 8.1.9.1 closes them from
        /// NTWindow.ApplicationExit while Core.Globals.IsApplicationExiting is still false, and offers no public signal
        /// that early, so the callers are searched for it. If a later version renames it, this returns false.
        /// </summary>
        internal static bool IsClosingWindows()
        {
            return new StackTrace().GetFrames().Any(frame =>
            {
                MethodBase method = frame.GetMethod();
                // A lambda inside ApplicationExit is compiled to a method named <ApplicationExit>b__...
                return method != null && method.Name.Contains("ApplicationExit")
                    && method.DeclaringType != null && method.DeclaringType.FullName.StartsWith("NinjaTrader.");
            });
        }
    }
}
