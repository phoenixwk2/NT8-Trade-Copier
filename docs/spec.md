# Trade Copier: V1 specification

A compiled NinjaTrader 8 add-on that copies trading from a Master to its Followers without a chart. It ports the V5
indicator, `SimpleTradeCopierV5.cs`, which is kept locally and is not part of this repository.

Terms in capitals are defined in [GLOSSARY.md](../GLOSSARY.md). Items marked **Verify** are assumptions about
NinjaTrader that must be checked on the Windows PC before code relies on them.

## Ground rules

- V5 is the authority on trading behavior. Unless "Changes from V5" lists a difference, port the logic as it is,
  including its safety limits, prompts, retry counts and timings.
- A fault is always fixed, even one V5 has: anything that gives a result other than the intended one, or makes copying
  less reliable or accurate. Test it first, then list it under "Changes from V5" and in the
  [change log](../CHANGELOG.md).
- Keep V5's threading rules: one worker thread per Copy Group, no NinjaTrader calls while the bookkeeping lock is held,
  and NinjaTrader event handlers that only capture data and hand it off.
- This software sends live orders. Until the whole checklist passed, it was tested on Sim accounts only and the
  add-on itself refused other accounts. Three things are the exception, because Sim cannot produce them, and are watched in live
  use: O11 and O12, which need part fills, and a Follower that disconnects on its own.
- The checklist passed on 2026-12-29 and the refusal was removed in 1.0.0 (C24). No staged start in live use is planned
  (decided by the user, 2026-12-29).

## Deliverable

- One file, `TradeCopier.dll`, C# on .NET Framework 4.8, built with `dotnet build`. See [development](development.md#build).
- Opened from Control Center > New > Trade Copier. No chart is needed.
- It runs inside the NinjaTrader process. It is not a separate program.

## Copy Groups

- V1 supports several Copy Groups. Each has its own Master, Followers, mode, settings, ON/OFF switch and RESET, and is
  one instance of the copy engine.
- An account may belong to only one active Copy Group, as Master or Follower. Enabling a group that shares an account
  with an active group is refused, naming the account.
- Followers are picked from a checklist of known accounts, with no fixed limit. Saved accounts that are not connected
  stay listed as "not connected".
- A group refuses to enable if any saved account cannot be found.
- Accounts and settings are locked while the group is copying or enabling.

### Settings per group

Sizing applies to every Follower in the group.

| Setting | Default | Range |
|---|---|---|
| Mode | Execution | Execution, Order |
| Use quantity multiplier | Off | |
| Quantity multiplier | 1.0 | 0.1 to 10 (whole numbers only in Order Mode) |
| Max position per account | 10 | 1 to 1000 |
| Modify throttle (ms) | 250 | 100 to 5000 |
| Auto-Correct | Off | |
| Correct missed entries | Off | |
| Auto-Correct interval (s) | 10 | 3 to 900 |
| Auto-Correct settle time (s) | 3 | 1 to 60 |
| Auto-Correct max attempts | 2 | 1 to 5 |
| Auto-Correct cooldown (s) | 60 | 10 to 600 |

## Changes from V5

1. **Host.** The add-on owns copying and the window is a view of it. See
   [ADR 0001](adr/0001-add-on-owns-copying-window-is-a-view.md).
2. **Instruments.** All instruments are always copied. The "chart's instrument only" setting is gone.
3. **Reload handoff.** Removed. Copying always starts off after a NinjaTrader restart or add-on reload.
4. **Closing the window** while any group is copying shows a warning, then leaves copying on.
5. **Master disconnect.** The group stays on, is flagged Out of Sync and logs a warning. The flag stays until RESET or
   the next enable. This sends no orders. V5 gave no warning, and Master fills it missed left its position count wrong.
6. **Missing accounts** block enabling. V5 warned and carried on without them.
7. **Order tag.** Orders are tagged `TCA` instead of `TCv5`.
8. **V5 on the same accounts.** Enabling is refused if any account in the group has working orders tagged `TCv5`. An
   idle V5 that is switched on cannot be detected, so the README and the [user guide](guide.md) must say never to run both on the same accounts.
9. **RESET on a group that is off** is refused if any of its accounts belongs to an active group. V5 had no such check;
   it follows from the one-active-group rule.
10. **Logging** goes to the add-on's own files instead of the NinjaScript Output window. "Log to Output" and "Show
    Statistics" are gone.

Faults in V5 that the add-on fixes. The [change log](../CHANGELOG.md) has the details under the number in brackets.

11. **RESET** is refused while the Master is disconnected. (C01)
12. **RESET** sends only the moves that were confirmed, and aborts if anything changed since the preview. (C02)
13. **Brackets.** A Follower keeps its bracket when the Master's own bracket ends because one side filled. (C03)
14. **OCO ids** are never reused after copying is turned off and on. (C04)
15. **Part-filled Follower orders** follow the Master's price and quantity changes. (C05)
16. **Adopting a part-filled Master entry** sends only what the Follower lacks, and re-linking keeps to the same rule. (C06)
17. **Master orders placed while copying is being turned on** are mirrored, and a Master fill in that time is
    flagged. (C07)
18. **Auto-Correct** leaves a Follower's entry alone if it filled before the Master's, and never buys back one that
    exited first. (C08)
19. **Auto-Correct** cancels the copier's own exits, and confirms it, before flattening. (C09)
20. **Reversing a Follower** through RESET or Auto-Correct deals with its old exit orders first, as flattening does. (C10)
21. **A Follower that cannot be corrected**, because the order is too large or it is disconnected, keeps its exit
    orders. (C11)
22. **A Master exit made while copying is being turned on**, or during a RESET, is never copied as an entry. (C12)
23. **A Follower entry that fills after the Master is already out** is closed at market (Order Mode). (C13)
24. **Turning on Execution Mode** while Order Mode's copies are still working asks whether to cancel them, leave them or
    leave copying off. (C14)
25. **Answers to every question** are logged, by the button that was clicked. V5 left some out. (C19)
26. **Slippage of an Order Mode market order** that fills before the Master's is worked out too. V5 left it out. (C22)

Two V5 details that are easy to lose in the port:

- V5 finds its accounts when the indicator loads. The add-on loads before connections exist, so accounts must be looked
  up when a group is enabled or RESET.
- V5 keeps listening to Follower order events after copying is turned off, so orders still in flight are followed to the
  end. Do not unsubscribe while any remain.

## Window

- **Status strip**, always visible: one compact row per Copy Group with Master, Follower count, mode, status, ON/OFF and
  RESET.
- **Dashboard tab**, first and read-only. The window opens on it, or on Copy Groups while there are no groups. Clicking a
  row in the status strip shows that group in Copy Groups.
- **Copy Groups tab**: add, edit and remove groups, their Followers and their settings.
  - Edits count only after Save. A group with unsaved edits cannot be turned on or RESET, but can always be turned off.
  - Each Follower shows whether it is not connected or also in another group.
- **Logging tab**: the debug switch, the number of days to keep log files, a link to the log folder, and the live log.
  - The live log is shown only in debug mode, newest line at the bottom, and keeps the last 1,000 lines.
  - The tab's name says when debug is on. Changes here need no Save.
- There is no single switch for all groups.
- Questions and warnings appear inside the window, so charts keep working while one is open.

### Dashboard

Covers the current trading day only. It refreshes about once a second, only while it is shown, and never on the order path.
ON/OFF and Out of Sync changes show immediately.

The trading day starts at 6:00 PM New York time. Orders, slippage, copy delay and trades count from then. RESET, turning
copying off and removing a group clear nothing. The figures the copier measures itself start again from zero when
NinjaTrader restarts. P&L and balance come from NinjaTrader or the broker and follow their own day.

KPI tiles:

- Total P&L for the day across all accounts in Copy Groups. An account in more than one group counts once. The tile says
  how many accounts it covers. It is blank if they are in different currencies.
- Followers in sync, for example 9 of 10. Only groups that are copying count. In sync means connected and holding the
  Follower Target in every instrument. A failed copy can leave a group Out of Sync with every position right.
- Orders sent, filled and failed
- Average slippage against the Master's fill, in ticks. This counts Execution Mode copies and Order Mode market orders.
  V5 compares Order Mode limit and stop fills with their own order price, so those stay in the log and out of this figure.
  A market order that fills before the Master's is compared when the Master's order is done.
- Average copy delay, from the add-on receiving the Master fill to it receiving the Follower fill, on this PC's clock.
  Execution Mode only.

One table with two buttons switches between the accounts and their trading performance.

Account table, one row per account under its Master:

- Connection status
- Net position against its Follower Target, per instrument. While copying is off, only the position.
- Working order count
- Unrealized, realized and total P&L for the day
- Account balance

Checked on NinjaTrader 8.1.9.1, 2026-12-29, on Tradovate accounts and on Sim accounts over that connection: balance is
supplied on both. Realized P&L is after commission, and on Sim it equals the sum of the day's trades. The Tradovate
accounts had no trades that day, so their P&L was 0 and is still to be seen with a trade.

NinjaTrader reports a figure it does not have as 0, never as missing. A balance of 0 is therefore shown as a blank, and so
is every figure of an account that is not connected. A P&L of 0 is shown as 0.00, because it can be true. **Verify** this
again for any other connection type.

### Trading performance

Per account, for the current trading day. A trade is counted when a position returns to flat or reverses. Every trade on
the account counts, copied or not, including those before the add-on started if NinjaTrader still lists them. Figures are
after commission and fees. A trade whose entry NinjaTrader no longer lists is left out, because its result is unknown.

- Number of trades
- Win rate. A trade that ends at exactly zero is a trade but not a win.
- Profit factor
- Average win and average loss
- Expectancy per trade
- Maximum drawdown: the largest fall of the day's running result, counted in closed trades and starting from zero

Sharpe and Sortino are left to the multi-day version, because both are normally worked out from a series of daily
returns, which one session does not have.

## Settings storage

- Copy Groups and settings are saved in the add-on's own file in the NinjaTrader user folder.
- The workspace remembers only the window's placement.
- An unreadable file must not be overwritten without keeping a copy, and must not stop NinjaTrader from starting.

## Logging

- Daily files in the add-on's own folder under the NinjaTrader user folder.
- **Normal:** orders, fills, warnings, errors and answers to prompts.
- **Debug:** one global switch that can be changed while copying. It is off at every start and never saved. It adds
  order-event detail, decision detail and timings.
- Files are deleted after 30 days, adjustable from 1 to 365 and saved with the Copy Groups. This happens at the first line
  of a run and of each day, so a mistyped number can still be corrected. Only the add-on's own log files are deleted.
- If the saved number cannot be read, 365 is used, so that logs are kept.
- Each file holds 10 MB at most. The day's next files end in `-2`, `-3` and so on.
- A background thread writes the files, so logging never delays an order.
- Warnings and errors also go to NinjaTrader's Log tab.
- Log files contain account names, so they never go in the repository.

## Project structure

- One C# project, with the UI written in C# rather than XAML.
- V5's single file is split into a few files by responsibility. The engine knows nothing about the window.
- The NinjaTrader folder is a build setting kept out of the repository. No personal paths and no NinjaTrader DLLs are
  committed.

## Build order

All coding, building and testing happens on the Windows PC.

1. **Load test.** A minimal add-on that only adds the menu item. **Verify** whether NinjaTrader finds it when the DLL is
   placed in `bin\Custom`, or whether it needs importing; which NinjaTrader DLLs it must reference; and what updating the
   DLL requires, including whether NinjaTrader must be restarted. The answers are in
   [development](development.md#how-ninjatrader-loads-the-add-on).
2. **Engine**, ported with Execution Mode, Order Mode, RESET and Auto-Correct.
3. **Window**: status strip, Copy Groups tab, saved settings.
4. **Logging** in full, including debug mode and retention. Basic file logging comes with the engine.
5. **Dashboard.**
6. **Acceptance checklist** on Sim accounts.

## Acceptance checklist

Run on Sim accounts, comparing with V5's expected behavior. Write the detailed steps in `docs/test-checklist.md`. What
earlier rounds passed is accepted, and only the gaps are tested on 0.5.0 (decided by the user, 2026-12-29). They passed the same day. The
test checklist says what rests on automated tests alone.

- [x] Execution Mode: entry, add, partial fill, partial exit, reversal, flat
- [x] Order Mode: market, limit, stop market, stop limit and MIT orders; modify; cancel
- [x] Order Mode: OCO brackets, trailing stop, exits Held until the Follower has a position
- [x] Multiplier, max position cap and the 2 x max position block
- [x] Rejected Follower order flags Out of Sync
- [x] Follower disconnects and reconnects: automated tests only, then watched in live use
- [x] Master disconnects and reconnects: warning and flag, no orders sent
- [x] Enable with Followers out of line, Master orders already working, and Orphans
- [x] RESET with copying on and off, including the prompt about unmanaged orders
- [x] Auto-Correct: stray, oversized, wrong side, missed entry, giving up after max attempts
- [x] Two active groups at once; a shared account is refused, both for enabling and for RESET
- [x] Working `TCv5` orders block enabling
- [x] Closing and reopening the window while copying
- [x] Switching workspaces while copying
- [x] NinjaTrader restart: copying off, settings kept, leftover orders offered for re-linking
- [x] NinjaScript recompile while copying
- [x] Debug switched on and off while copying; old logs deleted

## Not in V1

- Multi-day performance tracking and history, including Sharpe and Sortino, planned for a later version
- Charts and equity curves
- Sizing per Follower
- An instrument list
- Licensing, obfuscation or an installer

## To look at later

Known behavior left as it is for now. Nothing here changes without a decision first. The rule for all of them: the
copier must not overrule the trader.

- **Exits placed before the entry fills** (Order Mode, seen on Sim 2026-12-28). An order counts as an exit only if the
  Master already has a position when it is placed. A target or stop placed while the Master is flat is therefore copied
  as an entry, not Held. If a Follower misses the real entry and that order then fills, the Follower ends up with a
  position the wrong way round. ATM brackets are not affected, because they are placed after the fill. Left as it is
  (decided by the user, 2026-12-29), with a warning in the README: use an ATM or place exits once in the position.
