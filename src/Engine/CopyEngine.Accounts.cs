using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using NinjaTrader.Cbi;

namespace NinjaTrader.NinjaScript.AddOns.TradeCopier
{
    // Finding, claiming and listening to the group's accounts, and the Master connection.
    public sealed partial class CopyEngine
    {
        #region Finding accounts

        private class ResolvedAccounts
        {
            public Account Master;
            public List<Account> Followers = new List<Account>();
            public List<string> Missing = new List<string>();

            public IEnumerable<Account> All { get { return new[] { Master }.Concat(Followers); } }
        }

        // Accounts are looked up when needed, because the add-on loads before any connection exists
        private ResolvedAccounts ResolveAccounts()
        {
            ResolvedAccounts r = new ResolvedAccounts();
            CopyGroupSettings s = settings;
            HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);

            lock (Account.All)
            {
                if (!string.IsNullOrEmpty(s.MasterAccount))
                {
                    r.Master = Account.All.FirstOrDefault(a => a.Name == s.MasterAccount);
                    if (r.Master == null)
                        r.Missing.Add(s.MasterAccount);
                }

                foreach (string accName in s.FollowerAccounts)
                {
                    if (string.IsNullOrEmpty(accName))
                        continue;

                    if (accName == s.MasterAccount)
                    {
                        LogWarning("WARNING: '" + accName + "' is the master - ignored as a follower");
                        continue;
                    }

                    if (!seen.Add(accName))
                    {
                        LogWarning("WARNING: '" + accName + "' selected more than once - duplicate ignored");
                        continue;
                    }

                    Account acc = Account.All.FirstOrDefault(a => a.Name == accName);
                    if (acc != null)
                        r.Followers.Add(acc);
                    else
                        r.Missing.Add(accName);
                }
            }
            return r;
        }

        private ResolvedAccounts CurrentAccounts()
        {
            ResolvedAccounts r = new ResolvedAccounts();
            r.Master = masterAccount;
            r.Followers = followerAccounts;
            return r;
        }

        // Only while copying is off and HasWorkingCopierOrders is false. Handlers stay attached after copying is turned
        // off, so orders still in flight are followed to the end.
        private void CommitAccounts(ResolvedAccounts r)
        {
            bool changed = r.Master != masterAccount || !r.Followers.SequenceEqual(followerAccounts);
            if (!changed) return;

            SubscribeAccounts(r.Master, r.Followers);

            lock (syncLock)
            {
                ClearHistoryLocked();
            }

            Log("Accounts: Master=" + r.Master.Name + ", Followers=" + string.Join(", ", r.Followers.Select(f => f.Name))
                + ", Mode=" + ModeName());
        }

        private void SubscribeAccounts(Account newMaster, List<Account> newFollowers)
        {
            Account oldMaster = masterAccount;
            List<Account> oldFollowers = followerAccounts;

            if (oldMaster != null)
            {
                oldMaster.ExecutionUpdate -= OnMasterExecutionUpdate;
                oldMaster.OrderUpdate -= OnMasterOrderUpdate;
            }
            foreach (Account f in oldFollowers)
            {
                f.OrderUpdate -= OnFollowerOrderUpdate;
                f.PositionUpdate -= OnFollowerPositionUpdate;
            }

            // The lists are replaced, never changed in place: the worker may still be reading the old one
            masterAccount = newMaster;
            followerAccounts = newFollowers;

            if (newMaster != null)
            {
                newMaster.ExecutionUpdate += OnMasterExecutionUpdate;
                newMaster.OrderUpdate += OnMasterOrderUpdate;
            }
            foreach (Account f in newFollowers)
            {
                f.OrderUpdate += OnFollowerOrderUpdate;
                f.PositionUpdate += OnFollowerPositionUpdate;
            }
        }

        // The first account with working orders from the V5 indicator, or null. No locks held.
        private static string FindAccountWithV5Orders(ResolvedAccounts r)
        {
            foreach (Account acc in r.All)
            {
                lock (acc.Orders)
                {
                    foreach (Order o in acc.Orders)
                    {
                        string nm = o.Name;
                        if (nm == null || !nm.StartsWith(V5OrderNamePrefix, StringComparison.Ordinal)) continue;
                        OrderState s = o.OrderState;
                        if (!IsTerminal(s) && s != OrderState.Initialized) return acc.Name;
                    }
                }
            }
            return null;
        }

        #endregion

        #region Claims

        // An account can be claimed by only one engine at a time, as Master or Follower. An engine keeps its claims while
        // it is copying or enabling (copyHold) and while a RESET is previewed or running (resetHolds).
        private static readonly ConcurrentDictionary<string, CopyEngine> AccountClaims =
            new ConcurrentDictionary<string, CopyEngine>();
        private readonly List<string> myClaims = new List<string>();
        private readonly object claimsLock = new object();
        private bool copyHold;
        private int resetHolds;

        private bool IsResetRunning
        {
            get { lock (claimsLock) { return resetHolds > 0; } }
        }

        private bool TryClaimAccounts(ResolvedAccounts r, bool forReset, out string conflict)
        {
            conflict = null;
            lock (claimsLock)
            {
                foreach (string name in r.All.Select(a => a.Name))
                {
                    CopyEngine owner = AccountClaims.GetOrAdd(name, this);
                    if (owner != this)
                    {
                        conflict = name;
                        break;
                    }
                    if (!myClaims.Contains(name))
                        myClaims.Add(name);
                }

                if (conflict != null)
                {
                    ReleaseUnheldLocked();
                    return false;
                }

                if (forReset) resetHolds++;
                else copyHold = true;
                return true;
            }
        }

        private void ReleaseClaims()
        {
            lock (claimsLock)
            {
                copyHold = false;
                ReleaseUnheldLocked();
            }
        }

        private void EndResetHold()
        {
            lock (claimsLock)
            {
                if (resetHolds > 0) resetHolds--;
                ReleaseUnheldLocked();
            }
            UpdateStatusAsync();
        }

        private void ReleaseAllClaims()
        {
            lock (claimsLock)
            {
                copyHold = false;
                resetHolds = 0;
                ReleaseUnheldLocked();
            }
        }

        // Inside claimsLock
        private void ReleaseUnheldLocked()
        {
            if (copyHold || resetHolds > 0) return;
            ICollection<KeyValuePair<string, CopyEngine>> coll = AccountClaims;
            foreach (string name in myClaims)
                coll.Remove(new KeyValuePair<string, CopyEngine>(name, this));
            myClaims.Clear();
        }

        #endregion

        #region Master connection

        // Runs on NinjaTrader's thread, for every connection: capture and hand off
        private void OnConnectionStatusUpdate(object sender, ConnectionStatusEventArgs e)
        {
            if (!isCopyEnabled) return;
            Account master = masterAccount;
            if (master == null) return;

            // Captured now, so a drop that recovers before the worker runs is still seen
            bool lost = e.Connection != null && e.Connection == master.Connection && e.Status != ConnectionStatus.Connected;
            Enqueue("Connection check", () => CheckMasterConnection(lost));
        }

        // Worker thread. A Master disconnect only flags the group and logs; it never sends orders.
        private void CheckMasterConnection(bool lost)
        {
            if (!isCopyEnabled || masterAccount == null) return;

            bool down = masterAccount.Connection == null || masterAccount.Connection.Status != ConnectionStatus.Connected;

            if ((lost || down) && !masterDown)
            {
                masterDown = true;
                outOfSync = true;
                LogWarning("WARNING: Master '" + masterAccount.Name + "' disconnected - copying stays ON, but fills made while it is "
                    + "disconnected may be missed. Flagged OUT OF SYNC until RESET or the next enable.");
                UpdateStatusAsync();
            }

            if (masterDown && !down)
            {
                masterDown = false;
                Log("Master '" + masterAccount.Name + "' is connected again - verify followers, then RESET");
            }
        }

        // Worker thread. Enabling and RESET clear the flag; put it back if the Master is disconnected right now.
        private void RecheckMasterConnection()
        {
            masterDown = false;
            CheckMasterConnection(false);
        }

        #endregion
    }
}
