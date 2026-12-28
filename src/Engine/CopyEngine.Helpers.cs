using System;
using System.Collections.Generic;
using System.Linq;
using NinjaTrader.Cbi;

namespace NinjaTrader.NinjaScript.AddOns.TradeCopier
{
    // Position and quantity helpers.
    public sealed partial class CopyEngine
    {
        // Minimum 1 contract whenever the master is in a position (intentional)
        private int ScaleTarget(int masterSigned)
        {
            if (masterSigned == 0) return 0;

            int abs = Math.Abs(masterSigned);
            int q = UseQuantityMultiplier
                ? (int)Math.Round(abs * QuantityMultiplier, MidpointRounding.AwayFromZero)
                : abs;

            q = Math.Max(1, Math.Min(q, MaxQuantityPerAccount));
            return Math.Sign(masterSigned) * q;
        }

        // No locks held (reads NinjaTrader state)
        private Dictionary<Account, FollowerState> ReadFollowerStates(Instrument inst)
        {
            Dictionary<Account, FollowerState> states = new Dictionary<Account, FollowerState>();
            foreach (Account f in followerAccounts)
            {
                FollowerState st = new FollowerState();
                st.Position = GetSignedPosition(f, inst);
                st.Connected = f.Connection != null && f.Connection.Status == ConnectionStatus.Connected;
                states[f] = st;
            }
            return states;
        }

        private static bool IsConnected(Account acc)
        {
            return acc.Connection != null && acc.Connection.Status == ConnectionStatus.Connected;
        }

        private static int GetSignedPosition(Account acc, Instrument inst)
        {
            lock (acc.Positions)
            {
                foreach (Position p in acc.Positions)
                {
                    if (p.Instrument.FullName == inst.FullName)
                        return SignedQty(p);
                }
            }
            return 0;
        }

        private static int SignedQty(Position p)
        {
            if (p.MarketPosition == MarketPosition.Long) return p.Quantity;
            if (p.MarketPosition == MarketPosition.Short) return -p.Quantity;
            return 0;
        }

        // True if a move from cur to target ends the present position, flat or reversed. Its exit orders must go first:
        // left working, they would open or add to a position on the other side.
        private static bool EndsPosition(int cur, int target)
        {
            return cur != 0 && Math.Sign(cur) != Math.Sign(target);
        }

        private int GetMasterNet(string instKey)
        {
            int v;
            return masterNet.TryGetValue(instKey, out v) ? v : 0;
        }

        private static string FollowerKey(Account acc, Instrument inst)
        {
            return acc.Name + "|" + inst.FullName;
        }

        private static string FormatPos(int signed)
        {
            if (signed == 0) return "Flat";
            return signed > 0 ? "Long " + signed : "Short " + (-signed);
        }

        // Inside syncLock
        private void CleanupOldExecutions()
        {
            if ((DateTime.Now - lastCleanupTime).TotalSeconds < CleanupIntervalSeconds)
                return;

            lastCleanupTime = DateTime.Now;
            DateTime cutoff = DateTime.Now.AddMinutes(-ExecutionRetentionMinutes);

            List<string> old = processedExecutions.Where(kv => kv.Value < cutoff).Select(kv => kv.Key).ToList();
            foreach (string k in old)
                processedExecutions.Remove(k);

            List<string> oldOco = ocoFills.Where(kv => kv.Value < cutoff).Select(kv => kv.Key).ToList();
            foreach (string k in oldOco)
                ocoFills.Remove(k);

            List<string> oldMasterOco = masterOcoFills.Where(kv => kv.Value < cutoff).Select(kv => kv.Key).ToList();
            foreach (string k in oldMasterOco)
                masterOcoFills.Remove(k);
        }
    }
}
