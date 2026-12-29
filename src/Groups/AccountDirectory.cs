using System;
using System.Collections.Generic;
using System.Linq;
using NinjaTrader.Cbi;

namespace NinjaTrader.NinjaScript.AddOns.TradeCopier
{
    /// <summary>The accounts NinjaTrader knows now that Copy Groups may use.</summary>
    public static class AccountDirectory
    {
        /// <summary>True until the acceptance checklist has passed. See the ground rules in docs/spec.md.</summary>
        public static readonly bool SimulationOnly = true;

        /// <summary>Account names, sorted, each with whether it is connected.</summary>
        public static SortedDictionary<string, bool> Read()
        {
            SortedDictionary<string, bool> result = new SortedDictionary<string, bool>(StringComparer.Ordinal);
            foreach (Account a in Allowed()) result[a.Name] = IsConnected(a);
            return result;
        }

        public static List<Account> Allowed()
        {
            return All().Where(IsAllowed).ToList();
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

        /// <summary>The group's accounts that exist but may not be used.</summary>
        public static List<string> NotAllowed(CopyGroupSettings s)
        {
            return All().Where(a => !IsAllowed(a) && (a.Name == s.MasterAccount || s.FollowerAccounts.Contains(a.Name)))
                .Select(a => a.Name).ToList();
        }

        private static bool IsAllowed(Account a)
        {
            return !SimulationOnly || a.Provider == Provider.Simulator;
        }

        private static List<Account> All()
        {
            lock (Account.All) { return Account.All.ToList(); }
        }
    }
}
