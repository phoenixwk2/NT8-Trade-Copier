# Sim test checklist

Detailed steps for the [acceptance checklist](spec.md#acceptance-checklist). This version covers the engine,
the window, logging and the Dashboard, build steps 2 to 5.

**Use Sim accounts for these steps.** No other trade copier may be running on any account used here. The automated tests in `tests/` cover the same cases
against a simulated NinjaTrader. These steps check what a simulation cannot: how NinjaTrader itself behaves.

## Setup

1. In NinjaTrader, have three simulation accounts: one Master (M) and two Followers (F1, F2). Add more under Control
   Center > Accounts if needed. All start flat with no working orders.
2. Open Control Center > New > Trade Copier. Since 1.0.0 live accounts are listed too: **choose only
   Sim accounts for these steps.**
3. Add a group, name it Test 1, choose M as Master, and F1 and F2 as Followers, and press Save. Add Test 2 for the steps
   that name it. Use a liquid instrument, quantity 1 or 2.
4. Trade M from a SuperDOM or Chart Trader. Watch the Positions and Orders tabs and the log file.

The log is saved in `Documents\NinjaTrader 8\TradeCopier\logs`. It contains account names, so do not share or commit it.

## Window and saved settings

| # | Do | Expect |
|---|---|---|
| W1 | Open the window the first time | NinjaTrader's own title bar, "No Copy Groups yet", all text readable |
| W2 | Add a group, choose accounts, change Max position, do not save | "Unsaved changes". ON and RESET are greyed out |
| W3 | Save, set Order Mode, save, then restart NinjaTrader | Group, accounts and Order Mode are back. Copying is off |
| W4 | Turn it ON | Status Copying. Settings greyed out with a note saying why |
| W5 | F1 long 1, press RESET. While the question is open, scroll and click on a chart | The question names the group. The chart still works. Answer No |
| W6 | Copying ON, close the window | Asked first. Keep open keeps it. Close window closes it and copying goes on |
| W7 | Open it again from the New menu, then choose Trade Copier again while it is open | Shows Copying. The second time it comes to the front, no second window |
| W8 | Move and resize it, save the workspace, restart NinjaTrader | Same place and size, with the groups in it |
| W9 | Copying ON, switch to another workspace, trade M, then switch back | Copying goes on. Note what the New menu does in the other workspace |
| W10 | Copying ON, close NinjaTrader with the window open | NinjaTrader closes and does not hang. Note whether the window asks first |
| W11 | Compile any NinjaScript while copying | Copying is off afterwards or still runs. Note which, and that the window agrees |
| W12 | Disconnect a Follower's connection, if it has one of its own | "1 not connected" within about a second |

## Logging

| # | Do | Expect |
|---|---|---|
| L1 | Open the Logging tab | Debug log is off, 30 days, a note instead of the live log. All text readable |
| L2 | Copying ON in Order Mode. Turn on Debug log, then M buys 1 at market with an ATM bracket | The tab says "debug on". Lines appear while you trade, newest at the bottom. Both Followers copy as before |
| L3 | Scroll up in the live log while M's stop is dragged. Then select a few lines and press Ctrl+C | The lines you are reading stay in view. The copied lines can be pasted |
| L4 | Turn off Debug log while still copying, then close M's position | The live log goes. The Followers close too. The log file has no DEBUG lines after the switch |
| L5 | Copying ON in Order Mode with a limit on M, away from the market. Cancel F1's copy of it by hand, then cancel M's limit | A line starting with "Trade Copier" in NinjaTrader's Log tab. Note whether a box or sound comes with it |
| L6 | Change 30 to 60, press Enter, turn on Debug log, restart NinjaTrader | 60 is still there. Debug is off |
| L7 | With NinjaTrader closed, copy an old log file and name it `TradeCopier-2026-01-02.log`. Start NinjaTrader and open the copier | That file is gone. All other files are still there |
| L8 | Charts open and debug on, trade for a few minutes | Charts and order entry feel as quick as before |

## Execution Mode

| # | Do | Expect |
|---|---|---|
| E1 | Copying on. M buys 2 at market | F1 and F2 long 2, orders tagged `TCA_COPY` |
| E2 | M buys 1 more, then sells 2 | Followers long 3, then long 1 |
| E3 | M sells 3 | Followers short 2, each in one order |
| E4 | M goes flat | Followers flat, not OUT OF SYNC, Sent equals Filled |
| E5 | Multiplier 2, then M buys 1 and goes flat | Followers long 2, then flat |
| E6 | Max position 1, then M buys 2 and goes flat | Followers long 1, then flat |
| E7 | Copying off, M buys 1 | Followers unchanged |
| E8 | In Order Mode, with a limit working: copying off, switch to Execution Mode, copying on. Try Cancel, then No, then Yes | Asked about the copies each time. Cancel leaves copying off. No leaves them working, OUT OF SYNC. Yes cancels them, and M's own limit keeps working (C14) |

## Order Mode

| # | Do | Expect |
|---|---|---|
| O1 | Copying on. M places a buy limit, stop market, stop limit and MIT, away from the market | Same orders on both Followers |
| O2 | Drag the limit on M, then cancel all four | Followers follow each change, then cancel |
| O3 | M buys 1 at market with an ATM bracket (stop and target) | Followers long 1, each with a stop and a target sharing an OCO id |
| O4 | Drag M's stop several times quickly | Followers' stops end at the same price |
| O5 | Let M's target fill, with a Follower's target one tick further away so that it fills later | The Follower keeps both its stop and target until one fills (C03) |
| O6 | M buys with a limit near the market plus a bracket, so that a Follower may fill later | Follower exits stay Held until it has a position |
| O7 | Cancel one Follower order by hand | OUT OF SYNC |
| O8 | With a limit working, copying off, then on | Warning that orders are still active, then they are re-linked, not duplicated |
| O9 | Place a limit on M with copying off, then turn it on | Asked whether to adopt it |
| O10 | With O3's bracket live: copying off, cancel the Followers' orders, copying on, adopt | Bracket is placed again, not rejected (C04) |
| O11 | If a Follower order part-fills, move the Master's order | The rest follows. Note the order state NinjaTrader shows (C05) |
| O12 | If a Master entry part-fills while copying is off, turn copying on and adopt | Follower gets only what it lacks and ends equal to M (C06) |
| O13 | Auto-Correct off. M places a buy limit. Drag F1's copy well below it. Let M fill, then close M at market. Then drag F1's order up so that it fills | F1's order is left working. When it fills, F1 is closed at market once and ends flat (C13) |

## Enable, RESET and claims

| # | Do | Expect |
|---|---|---|
| R1 | Copying off. F1 buys 1 by hand. RESET | Preview shows F1 going flat. After Yes it is flat |
| R2 | Same, with a stop on F1's position | Asked about the stop. Yes cancels it before F1 is flattened |
| R3 | F1 long 1, turn copying on | Out-of-sync prompt. No leaves copying off |
| R4 | Test 1 copying. In Test 2 use F1, turn it ON and then press RESET | Both refused, naming F1 |
| R5 | Test 2 with its own Master and Follower, both groups on | Each Follower follows only its own Master |
| R6 | Close and reopen the window while copying | Warned on closing. Copying continues and shows on reopening |
| R7 | Copying off, M flat, F1 long 1. Press RESET. While the preview is open, **sell** 1 on M, then Yes | RESET aborts, nothing sent, OUT OF SYNC (C02). If M buys 1 instead, F1 already matches: 0 orders and no abort |
| R8 | M short 1, F1 long 1 with its own sell stop, copying off. Press RESET, Yes | Asked about the stop. It is cancelled, then F1 is short 1 (C10) |
| R9 | Max Position 1, M short 1, F1 long 2 with its own sell stop, copying off. Press RESET, Yes | Not asked about the stop. Log says BLOCKED, F1 stays long 2, its stop still works, OUT OF SYNC (C11) |

## Auto-Correct

Turn it on with interval 3 and settle 1.

| # | Do | Expect |
|---|---|---|
| A1 | Copying on, M flat, F1 buys 1 by hand | F1 flattened after about two checks |
| A2 | M long 1, F1 buys 1 more by hand | F1 back to long 1 |
| A3 | M long 1, F1 sells to flat by hand | Alert only, OUT OF SYNC, no order |
| A4 | Same with Correct missed entries on | F1 back to long 1 |
| A5 | Order Mode. M goes flat by its limit exit while F1's copy of it still works | F1's exit is cancelled, then F1 is flattened, never short (C09) |

## Connections and shutdown

| # | Do | Expect |
|---|---|---|
| C1 | Copying on, M long 1. Disconnect, then reconnect | Warning and OUT OF SYNC, no orders sent on disconnecting or reconnecting. RESET while disconnected is refused (C01) |
| C2 | After C1, once reconnected, M buys 1 | Followers follow once. No old trade is copied again |
| C3 | Order Mode with a limit working. Close and restart NinjaTrader | Copying is off. Turning it on offers to re-link or adopt |

## Dashboard

Keep NinjaTrader's Accounts tab in view to compare.

| # | Do | Expect |
|---|---|---|
| D1 | Copying off. Open the copier window | It opens on the Dashboard. Every account is listed under its group, with positions and no targets. "Nothing is copying" |
| D2 | Compare unrealized, realized and balance with the Accounts tab | The same figures. Blank for an account that is not connected, or whose balance is 0 |
| D3 | Execution Mode on. M buys 2, then sells 2 | Followers show "Long 2 of 2", then Flat. Filled goes up by one per Follower for each of M's fills. Copy delay and slippage appear |
| D4 | Trading performance | One more trade for M and each Follower. The result matches the change in realized P&L, commission included |
| D5 | Copying on, M long 1. F1 sells 1 by hand | F1 shows "Flat, target Long 1" in amber and the tile counts one less in sync. Back in line after RESET, and the order counts are not set to 0 |
| D6 | Order Mode. M buys 1 at market with an ATM bracket | Slippage counts every Follower's market fill. Working orders show 2 for each account |
| D7 | Click a row in the status strip, then Logging, then Dashboard | Copy Groups with that group, the log, and up-to-date figures again |
| D8 | Trade on a chart with the Dashboard open | No lag in the chart |

## Acceptance on 0.5.0

The gaps left by the earlier rounds. Everything else in the acceptance checklist rests on the results below. Unless a step
says otherwise: ATM strategy None on M, multiplier off, max position 10, Auto-Correct off, all accounts flat.

| # | Do | Expect |
|---|---|---|
| S1 | Execution Mode, multiplier 2. M buys 1, buys 1, sells 1, sells 2, buys 1 | Followers long 2, long 4, long 2, short 2, flat, one order each time. In sync, nothing failed |
| S2 | Execution Mode, max position 1, copying off. F1 sells 2 by hand. Copying on, Yes at the prompt. M buys 2, then sells 2 | Prompt lists F1. After the buy: F2 long 1, F1 BLOCKED and still short 2, OUT OF SYNC. After the sell: both flat |
| S3 | Execution Mode, Auto-Correct and Correct missed entries on, check every 3, settle 1, max attempts 2, cooldown 10. Risk template on F1 that allows 1 contract. M buys 2. Afterwards M goes flat and the template is removed | F1's order rejected, F2 long 2, OUT OF SYNC. Auto-Correct tries twice, then gives up. Note what NinjaTrader shows for an error |
| S4 | Order Mode. M places a buy limit, stop market, stop limit and MIT away from the market, drags one, cancels all. Then an ATM entry whose stop trails by itself | Followers have the same orders, follow the drag and cancel. Their stops end at the price of M's |
| S5 | Copying off. Leave a limit far from the market working on F1 with a name that starts `TCv5`, as an older copier left it. Turn copying on. Then cancel it | Refused, naming F1 |
| S6 | Live accounts flat with no orders. Execution Mode, M long 1. Internet off, then on. M buys 1, then goes flat | Warning and OUT OF SYNC. No order while disconnecting or reconnecting. Then each fill is copied once |

## Check of 1.0.0

| # | Do | Expect |
|---|---|---|
| N1 | Open the copier after installing 1.0.0. Look at the Master list and the Followers | The group is as it was and copying is off. All accounts are listed, live ones too |
| N2 | Sim accounts only, Execution Mode, copying on. M buys 1, then goes flat | Both Followers long 1, then flat |

## Results

**1.0.0.** Installed 2026-12-29.

| Steps | Result |
|---|---|
| N1 | Passed. 1.0.0 loaded, with the saved group and copying off. Live accounts are listed, as seen by the user |
| N2 | Passed in both logs. M's buy and close of 1 were each copied once to both Followers. No trade on a live account yet |

**0.5.0, acceptance.** Run 2026-12-29: S1 to S6 passed. Checked against the copier's log and NinjaTrader's own log.

| Steps | Result |
|---|---|
| S1 | Passed. Each Follower went long 2, long 4, long 2, short 2, flat, with one order per Master fill. The reversal was one order for 4. 10 sent, 10 filled |
| S2 | Passed. Yes at the prompt. M bought 2: F2 bought 1, and F1's order for 3 was BLOCKED, with a warning in NinjaTrader's log. M sold 2: both went flat. The OUT OF SYNC display is as seen by the user |
| S3 | Passed. NinjaTrader rejected F1's order ("Exceeds the instrument's maximum order quantity") while F2 went long 2. Auto-Correct tried twice, 12 s apart, was rejected both times, then gave up with a warning. F2 went flat with M. Each rejection gave an error line starting with "Trade Copier" in NinjaTrader's log, next to NinjaTrader's own. The user reported that the error came back with each attempt |
| S4 | Passed. All four order types reached both Followers at M's prices. The limit's two moves were followed and all copies were cancelled. The ATM's stop trailed twice by itself, 25 s apart, and all three stops ended at 7482 and filled there. Moves that overlap were again not seen, and are covered by automated tests only |
| S5 | Passed. An older copier's order (`TCv5_O_...`) was working on F1 when copying was turned on. It was refused, naming F1. Both limits were then cancelled |
| S6 | Passed. All connections were down for 37 s. One warning, no order while disconnecting or reconnecting, and nothing copied twice. M's next buy of 1 and sell of 2 were each copied once, and all went flat. OUT OF SYNC stayed on after reconnecting, as intended, because RESET was not pressed (as seen by the user) |

In S6, F1's market order for 2 part-filled: 1, then 1 more 50 ms later. It is the first part fill seen on Sim, and was
followed correctly. O11 and O12 are still open, because they need a part-filled order that is then changed or adopted.

Accepted from earlier rounds, by the user's decision of 2026-12-29. Recorded on Sim only for 0.2.0, but covered by automated
tests on the current build: E7, O5 to O8, R3 to R5 and A2 to A4. S2 repeats R3's prompt. Covered by automated tests only: Auto-Correct
on a Follower that is on the wrong side, and a Master order that part-fills.

**0.5.0, 2026-12-29.** Checked against the copier's log and NinjaTrader's own log.

| Steps | Result |
|---|---|
| D1 | Passed, as reported by the tester |
| D2 | Passed for connected accounts. Live accounts had no trades, so their P&L was 0. A disconnected account was not looked at |
| D3 | Passed. 4 sent, 4 filled, 0 failed, slippage 0 ticks over 4 fills. Copy delay 154 ms, and 153 ms worked out from the log's times |
| D4 | Passed. Trades for M, F1 and F2 (12, 16, 11) equal a separate count from NinjaTrader's executions. Results after commission equalled realized P&L earlier the same day |
| D5 | Passed in the logs, with 2 contracts instead of 1. RESET bought back F1's 2 and the order counts carried on. The tester saw F1 shown as out of sync |
| D6 | Passed in the logs. All 4 Follower market fills were compared, including one that filled 53 ms before M's (C22). The tester saw the Followers' bracket orders |
| D7 | Passed, as reported by the tester. Clicks on tabs are not logged |
| D8 | Passed: no lag seen by the tester. Two limit entries with brackets and one market exit in Order Mode, every Follower order filled or cancelled as M's was |

**0.2.0, 2026-12-27 and 28.** Checked against the copier's log and NinjaTrader's own log.

| Steps | Result |
|---|---|
| E1 to E7 | Passed |
| O1 to O10 | Passed. O4's moves were about a second apart, so moves that overlap were not tested |
| O11, O12 | **Not testable on Sim** (no part fills seen). To be watched in live use, see below |
| R1 to R8 | Passed |
| A1 to A5 | Passed |
| C1 | Passed on 0.2.3 (2026-12-28), in Order Mode |
| C2 | Passed on 0.2.3 (2026-12-28), in Order Mode |
| E8 | Passed on 0.2.4 (2026-12-28): Cancel, No and Yes. Box text rechecked on the reviewed build |
| C3 | Passed on 0.2.3 (2026-12-28). Order Mode re-linked both copies, and cancelling the Master's limit cancelled them |

**0.2.1.** Installed 2026-12-28. Sim tests **open**, postponed until there is time. Repeat E1, O3, O9, O10, R1, R2, R7, R8 and A1 to A5, and run O13 and R9.

Quick run, 2026-12-28, checked against both logs. E1 to C06 ran on 0.2.1; O13 was repeated and the rest run on 0.2.2:

| Steps | Result |
|---|---|
| E1, E4 | Passed |
| O3, O4 | Passed. Moves were at least 0.7 s apart and accepted in about 0.1 s, so moves that overlap were not tested |
| O9, O10 | Passed on the second run. The first did not count (the Master's orders were cancelled instead) |
| C06 Orphans | Passed: copying off, Master limit cancelled, copying on, Orphans cancelled |
| O13 | **Failed** on the first run (Follower left long, no flag), passed on the second. Fixed in 0.2.2, then passed 3 of 3 |
| R1, R2, R8 | Passed |
| R7 | Passed |
| R9 | Passed |
| A1, A5 | Passed. The Follower's target was moved well away from the Master's, not one tick |

**0.2.2.** Installed 2026-12-28 and quick run complete. **Still open then:** O11 and O12. E2 to E7, O1, O2,
O5 to O8, R3 to R6 and A2 to A4 were not repeated after 0.2.0. A Master exit filling while copying is being turned on or
during a RESET (C12), and an Orphan that fills instead of cancelling, are covered only by automated tests.

**0.2.3.** E1, O13 and a RESET of two flat Followers to a long Master passed, checked against both logs. The C12 fault fixed
in 0.2.3 is covered only by its automated test.

**0.3.0.** Installed 2026-12-28.

| Steps | Result |
|---|---|
| W1, W2 | Passed as seen by the user. Nothing in either log contradicts it |
| W3 | Passed. The saved file has the group, its accounts and Order Mode, and it was loaded after the restart with copying off |
| W4 | Passed. The log shows Order Mode turned on. Status and greyed settings as seen by the user |
| W5 | Passed. The log shows RESET cancelled at the position-sync prompt. F1's buy had an ATM bracket, so RESET asked about its orders first and they were left. The group name and the usable chart are as seen by the user |
| W6 | Passed. Asking, Keep open and Close window are as seen by the user. The logs show copying still on afterwards: a buy and a close on M were copied to both Followers |
| O3 | Passed, in the W6 check. Turned on from the new window, which was closed by then. M's ATM entry: each Follower got its own stop and target sharing one OCO id |
| W7 | Passed as seen by the user. Nothing in either log contradicts it |
| W8 | Passed. The logs show the workspace saved, the restart and the group loaded with copying off. The window was saved at its new size. Its place and size after the restart are as seen by the user |
| W9 | Passed. Copying went on in the other workspace: a buy and a close on M were copied to both Followers. The New menu there opened a second window, as the code suggested, showing the same groups at the same size. Closing it left the first as it was |
| W10 | Passed: NinjaTrader closed without hanging, and the copier log shows copying stopped as the add-on closed. The window did ask first, which the code means to skip during exit. Choosing Keep open did not stop the exit (as seen by the user), so the question is misleading there |
| W11 | Passed on the second attempt: copying stayed on through a compile, and a buy and a close on M were then copied to both Followers. On the first attempt, with the Market Analyzer open, the PC crashed during the compile (bugcheck 0x3B in the AMD display driver, amdkmdag); the cause is not established |
| W12 | **Not testable** here: the Sim Followers have no connection of their own, as far as known |
| E1 | Passed, turned on from the new window in Execution Mode: M's buy of 2 reached both Followers as `TCA_COPY`, and they went flat with M |
| R1 | Passed: F1's long 1 was flattened by RESET. The preview is as seen by the user |
| A1 | Passed: F1's stray long 1 was flattened about 6 s after it filled |

**Open:** nothing in this round. The misleading question found in W10 is fixed in 0.3.1.

**0.3.1.** Installed 2026-12-28. Only the steps C17 touches were repeated.

| Steps | Result |
|---|---|
| W6 | Passed: closing the window while copying still asked, and Keep open kept it. As seen by the user |
| W10 | Passed: NinjaTrader closed with no question from the copier (as seen by the user), and the logs show copying stopped as the add-on closed |

**0.4.0.** Installed 2026-12-29.

| Steps | Result |
|---|---|
| L1 | Done by the user, who reported no problem. The log shows the start with debug off and 30 days |
| L2 | Passed on the second run; the first had no bracket. With debug on, M's ATM entry reached both Followers, each with its own stop and target sharing one OCO id |
| L3 | Passed. M's stop was moved 11 times with debug on, and all three stops ended at the same price. The user saw the live log stay in place while new lines came in, and pasted the copied lines into Notepad |
| L4 | Passed. Debug was turned off while copying and M's close was copied to both Followers. No DEBUG line follows the switch |
| L5 | Passed. F1's copy was cancelled by hand, and one warning starting with "Trade Copier" is in NinjaTrader's log 1 ms later. The user saw it there in yellow, with no box or sound. This was a warning; an error, as for a rejected order, has not been seen yet |
| L6 | Passed. 60 days was saved and used after the restart, with no sign of debug being on. NinjaTrader closed without a question while copying was on |
| L7 | Passed. A dummy log file dated 2026-01-02 was gone after the restart. The files of December 27, 28 and 29 were still there |
| L8 | Passed. A short trade with a target order, debug on: the user noticed no lag. No job waited longer than 8 ms or took longer than 38 ms |

**0.4.1.** Installed 2026-12-29. With copying off, the user compiled a NinjaScript with the copier window open: the window
stayed open and the add-on did not restart. The group and the days to keep were still saved. Because the add-on did not
close, this did not exercise C20. It agrees with W11, which passed earlier with copying on.

**Open:** none of L1 to L8. An error in the Log tab, as for a rejected order, is still to be seen.

## Watched in live use

O11 and O12 need a part-filled order. The automated tests cover C05 and C06 against the simulated NinjaTrader, but how
NinjaTrader and the broker treat a part-filled order is not confirmed. The first times it happens live:

- **O11, a Follower's order part-fills.** After moving or resizing the Master's order, check in the Orders tab that the
  Follower's order followed and was not rejected. Note the order state shown.
- **O12, copying is turned on and a part-filled Master entry is adopted.** Check that each Follower ends equal to M.
- **A Follower disconnects on its own.** The Sim accounts share one connection, so this could not be tested. Check that the
  window shows it as not connected and, in Execution Mode, that it is skipped, flagged and caught up by the next Master
  fill after it returns.
- If any of these is wrong, check every account's position and working orders, fix them by hand or with RESET, and keep that
  day's copier log and NinjaTrader log.
