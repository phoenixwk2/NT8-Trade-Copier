using System;
using System.Collections.Generic;
using NinjaTrader.Cbi;

namespace NinjaTrader.NinjaScript.AddOns.TradeCopier
{
    // Bookkeeping records used by the engine.
    public sealed partial class CopyEngine
    {
        private class TrackedOrder
        {
            public string Key;
            public int Direction;       // +1 buy side, -1 sell side
            public string AccountName;
            public DateTime SubmitTime;
            public string InstrumentName;
            public string Reason;
            public double TickSize;
            public double MasterPrice;      // master fill price that triggered this order (COPY orders only)
            public bool HasMasterPrice;
            public long MasterReceived;     // Stopwatch time the add-on received that fill, 0 if there is none
        }

        private class SlipStat
        {
            public int Count;
            public double SumTicks;
        }

        private class PendingMove
        {
            public Account Account;
            public Instrument Instrument;
            public OrderAction Action;
            public int Quantity;
            public int Direction;
            public string Key;
            public string Reason;
            public int FromPos;
            public int ToPos;
            public double MasterPrice;
            public bool HasMasterPrice;
            public long MasterReceived;
        }

        private class FollowerState
        {
            public int Position;
            public bool Connected;
        }

        private class MasterSnapshot
        {
            public Dictionary<string, int> Net = new Dictionary<string, int>();
            public Dictionary<string, Instrument> Instruments = new Dictionary<string, Instrument>();
            public HashSet<string> ExecutionIds = new HashSet<string>();
            public Dictionary<Order, int> OrderFills = new Dictionary<Order, int>();     // Order Mode: filled quantity at the same moment
            public Dictionary<Order, int> UncopiedFills = new Dictionary<Order, int>();   // Order Mode: part of Net from orders the worker has yet to copy
            public bool Stable;
        }

        private class FillJob
        {
            public string ExecutionId;
            public Instrument Instrument;
            public MarketPosition Side;
            public int Quantity;
            public double Price;
            public long Received;       // Stopwatch time
        }

        private class SyncItem
        {
            public Account Follower;
            public Instrument Instrument;
            public int Current;
            public int Target;
        }

        // Everything the worker needs about one master order event, captured on NinjaTrader's thread
        private class MasterOrderEvent
        {
            public Order Order;
            public OrderState State;
            public Instrument Instrument;
            public OrderAction Action;
            public OrderType Type;
            public TimeInForce Tif;
            public int Quantity;
            public int Filled;
            public int FilledAtSnapshot;    // adopted orders only
            public double LimitPrice;
            public double StopPrice;
            public double AvgFill;
            public string Oco;
            public string OrderId;
        }

        // One master order and its per-follower twins
        private class MirrorGroup
        {
            public string MasterId;
            public Instrument Instrument;
            public double TickSize;
            public int Dir;                 // +1 buy side, -1 sell side
            public bool IsExit;
            public OrderType Type;
            public TimeInForce Tif;
            public string MasterOco;        // master's OCO id ("" if none)
            public int MasterQty;
            public double Limit;
            public double Stop;
            public double MasterAvgFill;
            public bool HasMasterFill;
            public int MasterFilled;        // set when the master order ends
            public bool MasterTerminal;     // master order filled / cancelled / rejected
            public Dictionary<string, MirrorTwin> Twins = new Dictionary<string, MirrorTwin>();
        }

        // One follower's copy of a master order. Order == null and not Done/Failed means HELD (exit gating).
        private class MirrorTwin
        {
            public Account Account;
            public MirrorGroup Group;
            public Order Order;
            public int SentQty;
            public double SentLimit;
            public double SentStop;
            public int EntryCap;            // max qty this follower may hold for an entry (position cap room)
            public int QtyOffset;           // adopted or re-linked entry: part of the Master's order this Follower does not need
            public bool CancelRequested;    // the copier asked for this cancel
            public bool ReHold;             // after our cancel, go back to HELD instead of finishing
            public bool Failed;
            public bool Done;
            public bool Filled;             // done because it filled
            public double UncomparedFill;   // market order: average fill still to be compared with the Master's (0 = none)
            public string Oco = string.Empty;       // follower-side OCO id of the live order ("" if none)
            public string OcoUsedSuffix;            // suffix of the OCO id this twin last submitted with (null = never submitted by this copier run)
            public DateTime GrowSince;              // UTC time a part-filled exit first looked too small (default = it does not)
            public DateTime LastChange;             // UTC time the last Change was planned (modify throttle)
        }

        private class TwinAction
        {
            public int Kind;
            public MirrorTwin Twin;
            public Order Order;
            public int Qty;
            public double Limit;
            public double Stop;
            public bool LimitChanged;
            public bool StopChanged;
            public int FollowerPos;
        }

        // Terminal-order values read outside syncLock (reconcile of missed events)
        private class TermInfo
        {
            public int Qty;
            public int Filled;
            public double Avg;
        }

        // Existing follower order being re-linked to a master order (values read outside syncLock)
        private class RelinkInfo
        {
            public Order Order;
            public int Qty;
            public double Limit;
            public double Stop;
            public string Oco;
        }

        // A tagged (TCA_O_...) follower order found working with no managed twin
        private class LeftoverOrder
        {
            public Account Account;
            public Order Order;
        }

        private class AutoState
        {
            public int Cur;
            public int Target;
            public int Seen;            // consecutive checks that saw this same Cur/Target mismatch
            public int Attempts;        // corrections sent in this episode
            public DateTime LastAttempt = DateTime.MinValue;    // UTC
            public bool GaveUp;
            public bool Alerted;
            public Instrument Instrument;   // kept so a key stays checked until it matches again (even flat/flat)
        }

        private class AutoItem
        {
            public Account Follower;
            public Instrument Instrument;
            public int Cur;
            public int Target;
            public string Kind;
            public AutoState State;
        }

        // One master order to bring under management at Enable
        private class AdoptItem
        {
            public Order Master;
            public Dictionary<string, Order> Relink;    // follower name -> existing follower order
            public bool RelinkMode;                      // true: previously mirrored (never recreate entries for followers without an order)
        }

        private class AdoptionPlan
        {
            public List<AdoptItem> Adopt = new List<AdoptItem>();
            public HashSet<Order> Seen = new HashSet<Order>();      // every working master order, for comparing preview and worker
            public int Appeared;                                     // placed after the preview
            public Dictionary<string, int> FollowerPos = new Dictionary<string, int>();      // FollowerKey -> position, read with the snapshot
            public Dictionary<Order, int> FollowerFills = new Dictionary<Order, int>();      // re-linked order -> filled, read with the snapshot
            public List<Order> Ignore = new List<Order>();
            public List<Order> Fresh = new List<Order>();           // working master orders with no follower orders and no history
            public List<LeftoverOrder> Orphans = new List<LeftoverOrder>();
            public int RelinkedOrders;
            public int RelinkedMasters;
        }
    }
}
