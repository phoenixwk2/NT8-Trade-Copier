using System;
using System.Collections.Generic;
using System.Linq;
using NinjaTrader.Cbi;

namespace NinjaTrader.NinjaScript.AddOns.TradeCopier
{
    /// <summary>The accounts NinjaTrader knows now, of every type.</summary>
    public static class AccountDirectory
    {
        /// <summary>Account names, sorted, each with whether it is connected.</summary>
        public static SortedDictionary<string, bool> Read()
        {
            SortedDictionary<string, bool> result = new SortedDictionary<string, bool>(StringComparer.Ordinal);
            foreach (Account a in All()) result[a.Name] = IsConnected(a);
            return result;
        }

        public static List<Account> All()
        {
            lock (Account.All) { return Account.All.ToList(); }
        }

        public static bool IsConnected(Account a)
        {
            return a.Connection != null && a.Connection.Status == ConnectionStatus.Connected;
        }

        /// <summary>False also for an account that is not in the list.</summary>
        public static bool IsConnected(SortedDictionary<string, bool> accounts, string name)
        {
            bool connected;
            return accounts.TryGetValue(name, out connected) && connected;
        }
    }
}
