# User guide

How to install, set up and run Trade Copier. Capitalized terms are defined in the [glossary](../GLOSSARY.md).

- [Install, update, remove](#install-update-remove)
- [Your first Copy Group](#your-first-copy-group)
- [Choosing a mode](#choosing-a-mode)
- [Settings](#settings)
- [Turning copying on and off](#turning-copying-on-and-off)
- [Staying in sync](#staying-in-sync)
- [RESET](#reset)
- [Auto-Correct](#auto-correct)
- [Dashboard](#dashboard)
- [Logging](#logging)
- [When something goes wrong](#when-something-goes-wrong)

## Install, update, remove

You need NinjaTrader 8. Trade Copier is tested on 8.1.9.1.

### Install

1. Download `TradeCopier-1.0.0.zip` from the
   [latest release](https://github.com/phoenixwk2/NT8-Trade-Copier/releases/latest). Do not unzip it.
2. In the Control Center, choose **Tools > Import > NinjaScript Add-On** and pick the zip.
3. NinjaTrader warns that the archive holds an add-on that runs automatically. Answer **Yes**.
4. When it says a restart is required, close NinjaTrader and start it again. If it asks whether to authorize the add-on,
   answer yes.

**Control Center > New > Trade Copier** then opens the window.

### Update

Turn every group off and check your positions and working orders first, because the restart stops copying. Then import
the new zip as above. NinjaTrader also asks whether to replace the existing `TradeCopier` file: answer **Yes**. After the
restart it asks you to authorize the add-on again. Your groups and settings are kept.

### Remove

In the Control Center, choose **Tools > Remove NinjaScript Assembly**, pick Trade Copier, and restart when asked. Use this
rather than deleting the DLL by hand: the import also adds a reference to it in NinjaTrader's NinjaScript project.

Your groups and logs stay in `Documents\NinjaTrader 8\TradeCopier` until you delete that folder.

### Without the import

With a DLL you [built yourself](development.md#build), close NinjaTrader (while it runs, it locks the file), copy
`TradeCopier.dll` into `Documents\NinjaTrader 8\bin\Custom`, and start it. To update, copy the new file over the old one
the same way.

## Your first Copy Group

Try it on Sim accounts first. To get more than one, add them under Control Center > Accounts.

![The Copy Groups tab](images/copy-groups.png)

1. Open the **Copy Groups** tab and press **+ Add group**.
2. Give the group a name and choose its **Master**.
3. Tick its **Followers**. A note beside an account says if it is not connected or also in another group.
4. Choose the [mode](#choosing-a-mode) and check the [settings](#settings).
5. Press **Save**. A group with unsaved changes cannot be turned on or RESET.
6. Turn the switch in the top strip to **ON**. The status reads **Copying**.

Now trade the Master as usual, from a chart, a SuperDOM or Chart Trader. All instruments are copied.

The strip at the top is always visible, with one row per group. Click a row to open that group.

## Choosing a mode

| | Execution Mode | Order Mode |
|---|---|---|
| What is copied | The Master's **fills** | The Master's **orders** |
| Follower orders | Market orders that move each Follower to its target | A copy of each order: market, limit, stop market, stop limit, MIT |
| Working limits and stops on Followers | None | Yes, and they follow price and quantity changes and cancels |
| Quantity multiplier | 0.1 to 10 | Whole numbers only |
| Price | Followers pay the market price after the Master fills | Each Follower's order fills on its own |

**Execution Mode** is the simpler one: Followers end up holding what the Master holds. Their protection is whatever the
Master does next, because no stop rests on a Follower.

**Order Mode** puts real stops and targets on each Follower. Three things behave differently:

- An exit order is **Held**, not sent, until that Follower has a position to exit.
- An order counts as an exit only if the Master already has a position when it is placed. Place targets and stops once
  in the position, or use an ATM.
- A Follower can fill when the Master does not, or the other way round. If the Master is already out when a Follower's
  entry fills late, the copier closes it at market.

## Settings

Each group has its own. They are locked while the group is copying.

The **Follower Target** is the Master's net position, times the multiplier if it is on, rounded to the nearest contract,
at least 1, and no more than the maximum position.

| Setting | Default | Range | What it does |
|---|---|---|---|
| Mode | Execution | Execution, Order | See [Choosing a mode](#choosing-a-mode) |
| Quantity multiplier | Off (1) | 0.1 to 10 | Scales every Follower's size |
| Max position per account | 10 | 1 to 1000 | Caps each Follower. An order over twice this is blocked |
| Modify throttle (ms) | 250 | 100 to 5000 | Order Mode: the shortest time between two changes to one order |
| Auto-Correct | Off | | See [Auto-Correct](#auto-correct) |
| Correct missed entries | Off | | Lets Auto-Correct add to a Follower that holds too little |
| Check every (s) | 10 | 3 to 900 | How often Auto-Correct looks |
| Settle time (s) | 3 | 1 to 60 | How long after a Master fill before it looks |
| Max attempts | 2 | 1 to 5 | Tries before it gives up |
| Cooldown (s) | 60 | 10 to 600 | Wait between tries |

The multiplier never takes a Follower to zero: with 0.1, a Master position of 1 is still copied as 1.

## Turning copying on and off

A group will not turn on if a saved account cannot be found, the Master is not connected, an account is already in
another active group, or another copier's orders are still working on one of its accounts.

Questions appear inside the window, so your charts keep working. Each one is named after the group it is about.

| Question | When | What to think about |
|---|---|---|
| Followers do not match the Master | A Follower's position is not at its target | **No**, then [RESET](#reset), is the safe way |
| Master orders already working | Order Mode, and the Master has orders resting | **Yes** copies them, **No** leaves them uncopied |
| Orphan Follower orders | Order Mode, and an earlier copy matches no Master order | **Yes** cancels them, **No** leaves them and flags the group |
| Follower orders still working | Execution Mode, and Order Mode's copies are still resting | They can fill on top of the new copies. Cancelling them can remove a position's stop |

Turning a group **OFF** sends nothing and changes no positions. In Order Mode, copies already working on Followers
**stay working and are no longer managed**. The window says how many. Turning the group on again in Order Mode links them
back up.

**Closing the window** does not stop copying. You are warned, and the window shows the live state when reopened.
**Closing NinjaTrader** stops it. After a restart every group is off.

## Staying in sync

A group is flagged **Out of Sync** when a Follower does not match its target, a copy was rejected or blocked, or the
Master disconnected.

![A Follower that does not match its target](images/out-of-sync.png)

To fix it:

1. Find the account on the Dashboard. The position column says what it holds and what it should hold.
2. Check the reason in the [log](#logging) and NinjaTrader's Log tab.
3. Press **RESET**, or correct the account by hand.

In Execution Mode a rejected or skipped Follower is tried again at the next Master fill. In Order Mode a rejected order
is not retried.

## RESET

RESET brings every Follower to its target with **market orders**. It lists each move first and sends nothing until you
answer **Yes**.

![The RESET question](images/reset.png)

- If working orders, such as ATM stops and targets, would be left behind, it first asks whether to cancel them.
- It stops without sending anything if positions change while the question is open. Press it again when things are quiet.
- It is refused while the Master is disconnected, while the copier's market orders are still working, or if an account
  belongs to another active group. In Order Mode it is also refused if a position needs changing while copied orders
  are working or Held.
- It works with the group on or off. After it sends orders, the button is locked for 5 seconds.

## Auto-Correct

Off by default. When on, it checks Followers against their targets while the group is copying, and acts only on a
mismatch it sees twice in a row.

| Follower is | Auto-Correct |
|---|---|
| Holding a position the Master does not have | Closes it |
| On the wrong side, or holding too much | Corrects it |
| Holding too little, or missed the entry | Flags it. Corrects it only with **Correct missed entries** on |
| Out before the Master | Flags it. Never buys back in |

Before closing or reversing a position it cancels that Follower's exit orders. After the maximum number of attempts it
gives up and warns you.

## Dashboard

The window opens here once you have a group. It covers the current trading day, which starts at **6:00 PM New York
time**, and changes nothing.

| Tile | Meaning |
|---|---|
| Total P&L today | All accounts in Copy Groups. Blank if they use different currencies |
| Followers in sync | Followers of copying groups that are connected and at their target |
| Orders | Orders the copier sent, filled and failed |
| Average slippage | Ticks against the Master's fill: Execution Mode and Order Mode market orders |
| Average copy delay | From receiving the Master fill to receiving the Follower fill. Execution Mode only |

The **Accounts** table shows each account's connection, position, working orders, P&L and balance.
**Trading performance** shows trades, win rate, profit factor, average win and loss, expectancy and maximum drawdown,
after commission and fees.

![Trading performance](images/performance.png)

NinjaTrader reports a figure it does not have as 0, so a balance of 0 is shown as blank. P&L and balance come from your
broker and follow its own day. The copier's own counts start again from zero when NinjaTrader restarts.

## Logging

Every order, fill, warning, error and answer is written to `Documents\NinjaTrader 8\TradeCopier\logs`. Warnings and
errors also appear in NinjaTrader's Log tab.

![The Logging tab with debug on](images/logging.png)

- **Debug log** adds detail and timings and shows the log live. It is off at every start.
- **Keep log files for** 1 to 365 days, 30 by default. Each file holds 10 MB at most.

> [!IMPORTANT]
> Log files contain account names. Check them before you share one.

## When something goes wrong

**Stop first.** Turn the group off, then check every account's positions and working orders in NinjaTrader. Flatten or
cancel by hand if needed. Turning a group off does not do it for you.

| You see | Likely cause and what to do |
|---|---|
| No **Trade Copier** under New | The add-on is not installed or was not authorized. Restart NinjaTrader and check its Log tab |
| The DLL cannot be copied by hand | NinjaTrader is still running |
| A group will not turn on | The message names the reason and the account |
| **Out of Sync** | See [Staying in sync](#staying-in-sync) |
| **not connected** | Reconnect it in NinjaTrader. After a Master disconnect, check the Followers and use RESET |
| Every trade copied twice | Another copier is running on the same accounts. Turn one off |
| "The saved Copy Groups could not be read" | `settings.xml` is damaged and was left as it is. The message says why. The next save keeps a copy of it |

Your groups are saved in `Documents\NinjaTrader 8\TradeCopier\settings.xml`.
