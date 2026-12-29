# Trade Copier

Copies one trading account's activity onto other accounts inside NinjaTrader 8.

## Language

### Accounts

**Master**:
The account whose trading is copied.
_Avoid_: Leader, source account

**Follower**:
An account that receives copies of its **Master**'s trading.
_Avoid_: Slave, child account, target account

**Copy Group**:
One **Master** and its **Followers**, copied together under one set of settings and switched on or off as a unit. An account belongs to at most one active Copy Group.
_Avoid_: Copier, link, account group

**Follower Target**:
The net position a **Follower** should hold in an instrument, derived from the **Master**'s net position by the quantity multiplier and the max position cap.
_Avoid_: Desired position, expected quantity

### Copying

**Execution Mode**:
The way of copying in which **Followers** are moved to their **Follower Target** by market order after each **Master** fill.
_Avoid_: Fill mode, position mode

**Order Mode**:
The way of copying in which each **Master** order is reproduced as a **Twin** on every **Follower**.
_Avoid_: Mirror mode

**Twin**:
One **Follower**'s copy of one **Master** order.
_Avoid_: Child order, mirrored order

**Held**:
The state of an exit **Twin** that is not yet submitted because its **Follower** has no position to exit.
_Avoid_: Pending, queued

**Adopt**:
To start copying a **Master** order that was already working when copying was turned on.
_Avoid_: Import, pick up

**Re-link**:
To take a **Follower**'s still-working copy under management again instead of placing a new one.
_Avoid_: Reconnect, re-attach

**Orphan**:
A working **Follower** order created by the copier that matches no working **Master** order.
_Avoid_: Stale order, leftover

### Staying in line

**Out of Sync**:
The flagged condition in which a **Follower** does not match its **Follower Target**, or a copy failed and needs attention.
_Avoid_: Drifted, mismatched

**Reset**:
A user-confirmed action that brings every **Follower** to its **Follower Target** with market orders.
_Avoid_: Resync, flatten

**Auto-Correct**:
The optional periodic check that finds **Followers** away from their **Follower Target** and corrects or flags them.
_Avoid_: Auto-sync, reconcile
