# Change log

Every change to how the add-on behaves, newest version first, so that a later problem can be traced to a change and
that change undone.

- Each behavior change has a number (C01, C02...). Its commits have the number in their subject, so
  `git log --oneline --grep C05` lists them.
- To undo one, run `git revert` on its commits, newest first, then run all tests. Its own tests will fail, which is
  expected: revert or remove them too, and record the rollback here.
- A new entry says what was wrong, what changed, where, which tests guard it, and what to watch.
- The commits named here are all in `main`. A branch named in an entry is where they were made.

## 1.0.0 - 2026-12-29 - acceptance checklist passed (Sim check: N1 and N2, passed 2026-12-29)

Branch `feat/allow-live-accounts`. How orders are copied is unchanged.

**C24 - Every account can be used, live ones included**. Commit `d2bd159`
- Was: only simulation accounts were listed, and turning on or RESET was refused if the settings file named another (C16).
- Now: every account NinjaTrader knows is listed and can be Master or Follower. Decided by the user after the acceptance
  checklist passed on 0.5.0. There is no extra question or limit for a live account.
- Code: `src/Groups/AccountDirectory.cs`, `src/Groups/CopyGroups.cs`, and the "Simulation accounts only" line is gone from
  `src/Window/CopierView.cs`. Tests: `Groups_AnyAccountTypeCanBeUsed` replaces `Groups_LiveAccountIsRefusedUntilAllowed`.
- Watch: evaluation and funded accounts are not simulation accounts to NinjaTrader, and the window does not tell them from
  real-money accounts. Check the account names before turning a group on. To go back, install 0.5.0.

## 0.5.0 - 2026-12-29 - build step 5, the Dashboard (Sim check: D1 to D8, passed 2026-12-29)

Branch `feat/dashboard`. Which orders are sent, and when, is unchanged.

**C21 - The copier's own figures count per trading day**. Commit `e2e5f8d`
- Was: orders sent, filled and failed were counted per group, set back to 0 by RESET, and shown nowhere. Copy delay was not
  measured.
- Now: one set of figures for all groups, from 6:00 PM New York time: orders, slippage against the Master's fill, and copy
  delay in Execution Mode. RESET, turning copying off and removing a group no longer clear them. A restart does.
- Code: `src/Engine/CopyFigures.cs`, `src/Engine/TradingDay.cs`, and calls in `src/Engine`. Tests: `Day_*`, `Figures_*`.

**C22 - Slippage of Order Mode market orders** (26). Commit `cddd5ab`
- Was: a Follower's market order that filled before the Master's had "no price to compare", 7 of 68 in the logs so far. If
  the Master's order was part-filled at that moment, the unfinished average was used. V5 had the same faults.
- Now: the comparison waits until the Master's order is done. The log then has a FILL line ending in "no price to compare
  yet" and a SLIP line later.
- Code: `UpdateGroup`, `LogTwinFill`, `LogTwinSlippage` in `src/Engine/CopyEngine.OrderMode.cs`. Tests: `Order_MarketFill*`.
- Watch: only the log and the average change. If the Master's order is cancelled without a fill, nothing is compared.
  Without C22, `Figures_OrderModeCountsOnlyMarketSlippage` of C21 fails too.

**C23 - Dashboard tab**. Commits `cf6f8d6`, `59da996`
- Now: the window opens on a Dashboard with the day's key figures and a table that switches between the accounts and their
  trading performance. It reads NinjaTrader about once a second on its own thread, only while the tab is shown.
- Code: `src/Window/DashboardTab.cs`, `src/Groups/DashboardReader.cs`, `src/Groups/TradeStats.cs`,
  `src/Window/CopierView.cs`. Tests: `Trades_*`, `Read_*`, `View_Dashboard*`.
- Watch: a P&L that a connection does not supply looks like 0.00, because NinjaTrader reports it as 0. P&L on a live
  account with a trade is still to be seen. A result is in the instrument's own currency, so it is wrong for an
  instrument priced in another currency than the account.

## 0.4.1 - 2026-12-29 - found in the code review of 0.4.0 (installed 2026-12-29; C20 is proven by its automated test only)

**C20 - Closing the add-on could erase the saved Copy Groups**. Commit `519dc3a`. Branch `feat/logging`
- Was: only in 0.4.0. If the add-on closed while a new number of days was typed in the Logging tab but not yet in use, or
  could not be saved before, `settings.xml` was written without any groups. The groups are let go before the window closes.
- Now: nothing is written once the add-on is closing. A number still being typed at that moment is not saved.
- Code: `SetKeepLogDays` in `src/Groups/CopyGroups.cs`. Tests: `Groups_LogDaysAfterClosingKeepTheSavedGroups`.
- Watch: compiling NinjaScript does not close the add-on in NinjaTrader 8.1.9.1, as first suspected, so what could set this off
  there is not known. The groups must still be there after every restart.

## 0.4.0 - 2026-12-29 - build step 4, logging (Sim check: L1 to L8, passed 2026-12-29)

Branch `feat/logging`. How orders are copied is unchanged.

**C18 - Logging in full**. Commit `79bbba8`
- Was: one file per day, kept for ever, with no size limit and no debug detail. The window could only open the folder.
- Now: a Logging tab with a debug switch, the number of days to keep log files, and the live log while debug is on. Debug
  can be switched while copying and is off at every start. It adds each order event, why a copy was or was not sent, and
  how long jobs waited and took. A file holds 10 MB at most, then `-2`, `-3` and so on follow.
- Log files older than 30 days (1 to 365) are deleted at the first line of a run and of each day. Only names the add-on
  gives its own files are deleted. If the settings file cannot be read, 365 days is used.
- Warnings and errors also go to NinjaTrader's Log tab, starting with "Trade Copier".
- Turning on a group with an account that is not a simulation account (C16) is now logged too. It only gave a message.
- `settings.xml` has a new value, `keepLogDays`. Version 0.3.1 ignores it, and drops it at its next save.
- Code: `src/FileLog.cs`, `src/Engine/ICopyLog.cs`, `src/Window/LoggingTab.cs`, `src/Groups`, and log calls in
  `src/Engine`. Tests: `FileLog_*`, `Log_*`, `File_DaysToKeepLogsSurvive`, `Groups_LogDays*`, `View_LiveLog*`,
  `View_DaysToKeepLogsCountWhenDoneTyping`. The engine tests now run with debug on.
- Watch: whether NinjaTrader shows anything more than a line in the Log tab for an error. Its code for this cannot be read.
  An order that stays stuck gives a warning at every Auto-Correct check, so it now repeats in the Log tab too.

**C19 - Some answers to questions were not logged** (25). Commit `bbed27a`
- Was: turning copying on although Followers did not match, cancelling orders before a RESET, and the answers when closing
  the window left no line saying what was chosen. V5 had the same gap in the first two.
- Now: the window logs every question's title and the button that was clicked. Debug adds the question's text.
- Code: `Ask` in `src/Window/CopierView.cs`. Tests: `View_AnswersAreLogged`.

## 0.3.1 - 2026-12-28 - found in Sim test W10 (Sim check: W6 and W10 passed)

**C17 - No question while NinjaTrader is closing**. Commit `0ad3d69`. Branch `feat/copier-window`
- Was: closing NinjaTrader with the copier window open while copying asked "Copying stays ON after this window closes".
  That was wrong: copying stopped, and Keep open did not stop NinjaTrader closing.
- Cause: NinjaTrader 8.1.9.1 closes its windows from `NTWindow.ApplicationExit` before it sets
  `Core.Globals.IsApplicationExiting`, the flag the window checked. Seen in a stack trace from a diagnostic build.
- Now: the window also looks for that method among its callers, and closes without asking.
- Code: `src/Window/HostExit.cs`, `src/Window/CopierWindow.cs`. Test: `View_NinjaTraderExitIsRecognized`.
- Watch: this relies on a method name inside NinjaTrader. After a NinjaTrader update, if the question comes back on
  exit, the name has changed. Unsaved edits are dropped without a question on exit, as before the question had no
  effect there.

## 0.3.0 - 2026-12-28 - build step 3, the window (Sim check: W1 to W11, E1, O3, R1 and A1 passed, W12 not testable)

**C15 - The production window, and Copy Groups that are saved**. Commits `facee8e`, `6cfc8d7` and `aea884a`. Branch
`feat/copier-window`
- Was: a temporary test window with two fixed groups. Nothing was saved, so after a restart every group was back in
  Execution Mode with default settings.
- Now: any number of groups, kept in `TradeCopier\settings.xml` in the NinjaTrader user folder. Edits count only after
  Save. ON and RESET are blocked for a group with unsaved edits; turning it off never is. Copying still starts off.
- The engine trades as before. It gained `TryClose`, which refuses while copies it sent are still working, and the
  setting ranges moved into `CopyGroupSettings`.
- Questions are shown inside the copier window. A normal dialog could freeze charts that share its thread.
- An unreadable settings file gives no groups and a message. A copy is kept before it is overwritten.
- Found in the code review and fixed in `aea884a`, before the first Sim check. A save that failed on disk could not be
  tried again: now the edits stay open and Save works again. A Follower listed twice in the file was still copied after
  being unticked: now it is read once. Tests: `View_FailedDiskWriteCanBeSavedAgain`, `File_RepeatedFollowerIsReadOnce`.
- Code: `src/Groups`, `src/Window`, `src/TradeCopierAddOn.cs`. Tests: `File_*`, `Groups_*`, `View_*`.
- Watch: the title bar, workspaces and closing with NinjaTrader are not covered by the automated tests, only by W1 to W12.
- Gone until build step 4 (C18): the live log. "Open log folder" opens the files.

**C16 - Accounts that are not simulation accounts are refused**. Commits `facee8e` and `6cfc8d7`
- Was: the test window did not list them, and nothing else checked.
- Now: turning a group on, or RESET, is also refused if the settings file names one. Lifted by C24.
- Tests: `Groups_LiveAccountIsRefusedUntilAllowed`.

## 0.2.4 - 2026-12-28 - found in Sim test C3 (Sim check: E8 passed)

**C14 - Execution Mode could be turned on over Order Mode's working copies without a word** (24). Commit `c6b726e`
- Was: only Order Mode looked for copies left working. Turning on Execution Mode said nothing, so a copy could fill on
  top of the market order sent for the same Master fill, and a Follower ended bigger than the Master. V5 did the same.
  Seen on Sim in C3, where copying was on in Execution Mode for a moment after a restart. Nothing filled then.
- Now: the copies are listed and the user chooses: cancel them, leave them working (flagged OUT OF SYNC), or leave
  copying off. Only the copier's own Order Mode copies are listed. The shutdown warning now says that Order Mode is
  what re-links them.
- Code: `AskAboutOrderModeCopies` and `RunEnable` in `CopyEngine.Enable.cs`, `FlagUnmanagedOrders` in
  `CopyEngine.Adoption.cs`. Branch `feat/exec-leftover-warning`.
- Tests: `Exec_LeftoverCopiesCancelledAtEnable`, `Exec_LeftoverCopiesLeftWorkingAreFlagged`,
  `Exec_LeftoverPromptCancelLeavesCopyingOff`.
- Known, not changed: copies left working get no second warning when copying is turned off or the add-on closes.
- The box also says that cancelling can remove a position's stop or target (added in the pre-merge review).
- Watch: if a copy fills while it is being cancelled, the Follower is flagged out of sync, not corrected at once.

## 0.2.3 - 2026-12-28 - found in the pre-merge review (short Sim check: see the test checklist)

**C12, continued - An ignored order's fills could turn a later exit into an entry** (22). Commit `a5f30f6`
- Was: if a Master order that had been declined at adoption had part-filled, and was reported as Accepted or Working again
  while a RESET was running, its fills were kept as "waiting to be copied". Later orders on that instrument were judged by
  the wrong Master position. In the reproduction, a Master exit sold a flat Follower short.
- Now: ignored orders are left out.
- Code: `ApplyMasterSnapshot` in `CopyEngine.Enable.cs`.
- Tests: `Order_IgnoredOrderChangedDuringResetIsNotCountedAgain`.
- Watch: whether NinjaTrader reports a changed part-filled order that way is not confirmed. The test sends it directly.
- Known, not changed: a late close (C13) that is dropped because the position never showed leaves no log line.

## 0.2.2 - 2026-12-28 - found in Sim testing of 0.2.1

**C13, continued - A late entry that had waited could still be left open** (23). Commit `53b6435`
- Was: if the late entry had sat unfilled for more than a second and then showed filled before the position did, the close
  that was due was dropped. Nothing was logged and nothing was flagged. Seen on Sim with 0.2.1 (O13, first run).
- Now: a new fill keeps the close due until the position shows it.
- Code: `CloseLateEntries` in `CopyEngine.LateEntry.cs`.
- Tests: `Late_EntryThatWaitedFillsBeforeThePositionShows`.
- Watch: a position that shows more than a second after the fill would still be missed.

## 0.2.1 - 2026-12-28 - fixes from the code review (quick Sim run: see the test checklist)

Found by reviewing 0.2.0 before merging. Each one had a failing test before it was fixed.

**C11 - A Follower could lose its stop and keep its position** (21). Commit `f9f2cec`
- Was: RESET and Auto-Correct cancelled a Follower's exit orders first, and only then found that the correction was over
  2 x Max Position or that the Follower was disconnected. No order was sent, and the stop was gone. V5 did the same when
  flattening, and C10 had extended it to reversals.
- Now: that check comes first. A Follower that cannot be corrected keeps its exit orders and is flagged. RESET also checks
  for new exit orders again after cancelling.
- Code: `WhyBlocked` in `CopyEngine.Execution.cs`, `FindNewExitOrder` in `CopyEngine.Reset.cs`, `CopyEngine.AutoCorrect.cs`.
- Tests: `Reset_KeepsStopsOfAFollowerItCannotMove`, `Reset_AbortsIfAStopAppearsWhileCancelling`,
  `Auto_KeepsStopsWhenTheMoveIsTooLarge`.

**C06, continued - An Orphan that filled was not counted** (16). Commit `5516601`
- Was: Orphans were cancelled after positions had been read. If one filled instead, the Follower ended too large, unflagged.
- Now: Orphans are cancelled before positions are read, and before copying shows as on. A fill is counted and flagged.
- Code: `RunEnable` in `CopyEngine.Enable.cs`, `ApplyAdoptionPlan` in `CopyEngine.Adoption.cs`.
- Tests: `Order_OrphanThatFillsWhileAdoptingIsCounted`, `Order_TurnedOffWhileOrphansAreCancelled`.
- Watch: cancelling Orphans can take up to 6 seconds, and copying shows as being turned on until it is done.

**C12 - A Master exit could be copied as an entry** (22). Commit `561faa4`
- Was: an order the Master placed and filled while copying was being turned on, or during a RESET, was judged by a
  position that already included its own fill. Closing a long looked like opening a short, so a flat Follower was sold short.
- Now: such an order is judged by the Master's position before its own fills. Those fills also count when working out what
  a Follower lacks.
- Code: `queuedOrders` and `uncopiedFills`, used in `CopyEngine.OrderMode.cs`, `CopyEngine.Enable.cs` and
  `PositionOnceCopied` in `CopyEngine.Adoption.cs`.
- Tests: `Order_MasterExitWhileAdoptingIsNotCopiedAsAnEntry`, `Order_MasterEntryWhileAdoptingIsNotCountedTwice`,
  `Order_RoundTripWhileAdoptingIsClassedInOrder`, `Order_MasterExitDuringResetIsNotCopiedAsAnEntry`.
- Watch: relies on NinjaTrader's executions naming their order. The property exists, but this is not yet confirmed on Sim.

**C13 - A Follower was left in a position when the Master got out first** (23). Commit `1fb3720`
- Was: if the Master's exit filled before a Follower's entry did, the Held exit was dropped. When the entry then filled, the
  Follower stayed in the position with no exit and no flag. V5 did the same.
- Now (decided by the user, 2026-12-28): the Follower's late entry is left working, and what fills is closed at market. The
  copier never closes more than the late entry filled, than the Master closed, or than the Follower holds beyond the Master's
  position. A close is sent once. If it is rejected, the Follower is flagged and the close is not repeated.
- Code: `CopyEngine.LateEntry.cs`, called from `CopyEngine.OrderMode.cs`. Auto-Correct waits while a close is due.
- Tests: the eleven `Late_` tests.
- Watch: after another exit has just filled, the close waits a second so the position can catch up. Turning copying off
  forgets a close that is still due.

## 0.2.0 - 2026-12-27 - copy engine (Sim testing under way)

### Faults inherited from V5, fixed on purpose

These differ from V5. All were reproduced in the simulated NinjaTrader before being fixed. Numbers in brackets are the
items in the [specification](docs/spec.md#changes-from-v5).

**C01 - RESET while the Master is disconnected** (11). Commit `8bda0c4`
- Was: RESET ran. If NinjaTrader reported no positions, it would flatten every Follower.
- Now: refused, and checked again by the worker before anything is sent.
- Code: `CopyEngine.Reset.cs`, `IsConnected` in `CopyEngine.Helpers.cs`.
- Tests: `Reset_RefusedWhileMasterDisconnected`, `Reset_AbortsIfMasterDisconnectsWhilePromptIsOpen`.
- Watch: a Master whose connection NinjaTrader never reports as Connected cannot be RESET.

**C02 - RESET sent moves that were not confirmed** (12). Commits `5787b0a`, `d821dac`
- Was: positions were read again after the prompt and acted on, whatever had been shown. Stops found before the prompt
  were the only ones cancelled.
- Now: RESET aborts and flags Out of Sync if positions changed, a new exit order appeared, or an order filled while it
  was being cancelled. It checks before cancelling anything, and again afterwards. If the second check fails, the log
  says that exit orders were already cancelled.
- Code: `CopyEngine.Reset.cs`, `TotalFilled` in `CopyEngine.Adoption.cs`.
- Tests: `Reset_AbortsIfPositionsChangeWhilePromptIsOpen`, `Reset_AbortHappensBeforeStopsAreCancelled`,
  `Reset_AbortsIfAStopAppearsWhilePromptIsOpen`, `Reset_AbortsIfAnOrderFillsInsteadOfCancelling`.
- Watch: RESET aborts more often while the Master is trading. Press it again once things are quiet.

**C03 - Follower lost its bracket when the Master exited first** (13). Commit `337b318`
- Was: the Master's target filled, OCO cancelled its stop, and the copier cancelled the Follower's stop. OCO then took
  the Follower's target as well, leaving it in the position with no protection.
- Now: when a Master exit is cancelled because its OCO sibling filled, the Follower's bracket keeps working. Cancelling
  a bracket by hand still cancels the Follower's. OCO entry pairs behave as in V5.
- Code: `CancelledBySibling` and `UpdateGroup` in `CopyEngine.OrderMode.cs`.
- Tests: `Order_MasterTargetFillsFirst_FollowerKeepsBracket`, `Order_MasterCancelsBracketByHand_FollowerCancelsToo`,
  `Order_OcoEntries_UnfilledPairIsStillCancelled`.
- Watch: the Follower can stay in a trade after the Master is out. Auto-Correct, if on, then closes it.

**C04 - OCO id reused after copying was turned off and on** (14). Commit `9446b13`
- Was: an adopted bracket got the id of the cancelled one, which NinjaTrader rejects.
- Now: every enable uses new ids. A leg that joins a re-linked bracket takes that bracket's id.
- Code: `NewOcoSuffix` and `ExecuteCreate` in `CopyEngine.OrderMode.cs`, `RunEnable`, `ApplyAdoptionPlan`.
- Tests: `Order_ReAdoptedBracketGetsUnusedOco`, `Order_NewLegJoinsRelinkedOco`.

**C05 - Part-filled Follower orders ignored the Master's changes** (15). Commits `80ae842`, `0fe5cb8`
- Was: a change was sent only to Working or Accepted orders, and a part-filled one was skipped silently.
- Now: price and quantity changes reach part-filled orders. Quantities count what has already filled. If the Master
  cuts its order to no more than the Follower has filled, the rest is cancelled, and flagged if the Follower has too much.
  An order counts as finished by its own quantity, not by the last one asked for, because a change can be rejected.
- Code: `ReconcileAll` in `CopyEngine.OrderMode.cs`.
- Tests: `Order_PartFilledTwinFollowsMasterPrice`, `Order_PartFilledStopKeepsCoveringTheRest`,
  `Order_MasterShrinksBelowFollowerFill_RestCancelled`, `Order_RejectedChangeDoesNotLeaveAnExitBehind`.
- Watch: assumes NinjaTrader and the broker accept a change to a part-filled order. Not yet confirmed on Sim.

**C06 - Adopting a part-filled Master entry oversized the Follower** (16). Commits `1d3317a`, `63e93dd`,
`c21c25a`, `871305b`
- Was: the Master's full quantity was sent. A Follower already holding 2 of 5 ended with 7.
- Now: only what the Follower lacks is sent, and later Master changes keep that difference. What it lacks is shared out
  once over all part-filled orders on that side, for adopted and re-linked orders alike. The numbers are read together,
  after fills and positions have been still for 250 ms. After 3 seconds of nonstop fills it goes on and flags Out of Sync.
- Code: `PlanShortfalls` in `CopyEngine.Adoption.cs`, `ReadSettledSnapshot` in `CopyEngine.Enable.cs`, `CreateGroup` and
  `QtyOffset` in `CopyEngine.OrderMode.cs`.
- Tests: `Order_AdoptPartFilledEntryEndsLikeMaster`, `Order_AdoptTwoPartFilledEntriesEndsLikeMaster`,
  `Order_RelinkedPartAdoptionFollowsMasterQuantity`, `Order_MasterIncreaseWhileOffIsFollowedAfterRelink`,
  `Order_RelinkAfterMasterWentFlatKeepsTwinSize`, `Order_RelinkDoesNotSwapSizesBetweenOrders`,
  `Order_RelinkSkipsAnOrderTheFollowerNoLongerHas`, `Order_FillWhileAdoptingIsNotDropped`,
  `Order_AdoptWaitsForMasterPositionToCatchUp`, `Order_RelinkWaitsForFollowerPositionToCatchUp`,
  `Order_NonstopFillsWhileAdoptingAreFlagged`.
- Watch: turning copying on takes at least 250 ms longer when a Master order is part-filled. If NinjaTrader's position
  lags a fill by more than that, the quantity can still be wrong.

**C07 - Master orders placed while copying was being turned on were ignored** (17). Commit `a0a38b4`
- Was: an order placed after the preview was ignored with only a log line.
- Now: it is mirrored, like any order placed while copying is on. Orders you declined stay ignored. A Master fill in
  that time flags the group Out of Sync.
- Code: `BuildAdoptionPlan` in `CopyEngine.Adoption.cs`, `RunEnable` in `CopyEngine.Enable.cs`.
- Tests: `Order_PlacedWhileEnablingIsMirrored`, `Order_DeclinedOrdersStayIgnoredWhenOneIsPlacedWhileEnabling`,
  `Order_MasterFillsWhileEnablingIsFlagged`.

**C08 - Auto-Correct undid Followers that filled before the Master** (18). Commit `463fa89`
- Was: a Follower whose entry filled first was sold as a stray. With Correct missed entries on, one whose exit filled
  first was bought back in.
- Now: an early entry is left alone while the Master's order still works. An early exit is flagged, never bought back.
- Code: `RunAutoCorrect` in `CopyEngine.AutoCorrect.cs`, `MirrorTwin.Filled`.
- Tests: `Auto_FollowerEntryFillsFirstIsKept`, `Auto_EntryFilledWhileOffIsKept`,
  `Auto_FollowerExitFillsFirstIsNotReentered`.
- Watch: while the Master's entry rests, other faults on that Follower and instrument are not corrected either.

**C09 - Auto-Correct flattened while the copier's own exit was live** (19). Commits `770d81a`, `2f1f511`
- Was: if that exit filled too, the Follower was reversed.
- Now: the exit is cancelled and confirmed first. If it fills meanwhile, nothing is sold until the next check. Held
  exits wait while a market order is working and go out about 250 ms after it ends.
- Code: `TakeManagedExits` in `CopyEngine.AutoCorrect.cs`, `HasTrackedOrderLocked` in `CopyEngine.OrderMode.cs`,
  `HandleTerminalOrder` in `CopyEngine.Execution.cs`.
- Tests: `Auto_CancelsManagedExitBeforeFlattening`, `Auto_DoesNotSellTwiceIfExitFillsDuringCancel`,
  `Auto_PartFillDuringCancelDoesNotUseUpAnAttempt`, `Auto_ExitReturnsWhenPositionArrivesBeforeTheFill`.

**C10 - Reversing a Follower left its old stop and target working** (20). Commit `59bd424`
- Was: RESET and Auto-Correct dealt with a Follower's exit orders only when taking it flat. When turning a long into a
  short, the old sell stop stayed and could fill later, making the short too large.
- Now: a reversal is treated like a flatten. RESET asks about those orders, and Auto-Correct cancels them first.
- Code: `EndsPosition` in `CopyEngine.Helpers.cs`, used in `CopyEngine.Reset.cs` and `CopyEngine.AutoCorrect.cs`.
- Tests: `Reset_CancelsStopsBeforeReversing`, `Reset_AbortsIfAStopAppearsBeforeReversing`,
  `Auto_CancelsStopsBeforeReversing`.

### Other changes

- `ad22f96` An error while enabling no longer leaves the group's accounts locked. Test:
  `Enable_ErrorInPromptReleasesAccounts`. README warns never to run V5 on the same accounts.
- `dd5d86a` Cleanup after review, no change in behavior. Sim test checklist added.
- `cebe85e`, `8c20b0a` Simulator can reject changes and delay positions, and runs 24 tests at once.
- `c41c6dc`, `1c77249` Automated tests against a simulated NinjaTrader.
- `fdf152c` V5 engine ported, with a daily log file and a temporary Sim-only test window.

## 0.1.1 - 2026-12-27 - load test

- `c0a2733` Minimal add-on that adds the menu item, to learn how NinjaTrader loads and updates the DLL.
