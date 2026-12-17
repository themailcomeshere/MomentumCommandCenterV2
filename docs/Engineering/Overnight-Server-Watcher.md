# Server-side Overnight READY watcher (operator "Yes, build it", 2026-12-15)

Shadow mode only. It places no order, makes no sound, types no price and signs off no catalyst.

## Why
The Dashboard's "Re-check every 2 min during the buy windows" is a browser timer. If the tab is closed, the computer sleeps or the mode is switched, nothing is checked and the shadow log gets no rows for the night (Fridays 2026-12-04 and 2026-12-11 have none). The server now does the same check on its own.

## What it does
1. The Dashboard hands the server the READY symbols when the operator clicks **Use Top 4**, types in the **Symbols** box, or runs **Check READY now** (manual or automatic). The Top 4 is worked out in the browser from the imported scan, so the server cannot know it otherwise. It never posts on page load (the box can hold yesterday's restored symbols).
2. `POST /api/boring-overnight/ready/watch-list` stores the list stamped with the current or next buy session date. A list for another session is never used.
3. `OvernightReadyWatchWorker` wakes every 2 minutes. While the final-hour or late buy window is open (13:00-15:00 AZ in standard time) and a list exists for that session, it posts `capture-history` (at most every 10 minutes per symbol) and `ready/evaluate` for each symbol, over loopback, to the same endpoints the Dashboard uses. Qualification, exclusions, catalyst sign-offs, gates and the shadow log therefore behave identically.
4. A symbol the shadow log shows as evaluated in the last 100 seconds is skipped, so an open Dashboard and the watcher do not double up.
5. `GET /api/boring-overnight/ready/watcher-status` and the **Server watcher** line in BORING OVERNIGHT step **4 READY check** show the list, the window state and each symbol's last result.

## Limits
- It needs one operator action per day (Use Top 4 or Check READY now) so the server has today's list. It cannot rebuild the Top 4 itself.
- It sends no operator price, so late-window entries that need a typed price stay DATA?. Type the price on the card as before.
- Disabled with `BoringOvernight:ReadyWatcher:Enabled=false`.
- First live use: the 2026-12-16 buy window. Not yet seen on a real session.

## Stale-scan guard (operator "Yes, build it", 2026-12-16)
Found on 2026-12-16 when Thinkorswim was down: the Dashboard kept re-checking yesterday's four symbols all day and the server watcher stamped them as today's list, so 4 symbols got 2026-12-16 shadow rows although no scan from that day existed.
1. The Dashboard sends the date of the imported scan (the file name, else the file time, else the import time) with every check and with the watch list.
2. **Automatic re-check:** when that date is not today, it does nothing and says why on the READY status line. A manual **Check READY now** still runs and says its rows are stale-source.
3. **Server watcher:** a list whose scan date is not the buy session's date is PAUSED: nothing is captured, checked or logged. The **Server watcher** line says so.
4. **Shadow log:** each entry stores the scan date. An entry whose scan date differs from its buy session is kept in the file for audit but is left out of the logged-session count, the shadow rows, Stage 0, the control group and the scorecard. The Shadow log panel shows how many were left out. An entry with no scan date (before 2026-12-16, or no import known) is unknown and counted as before.
5. One-off: the four 2026-12-16 rows written from yesterday's scan were stamped scan date 2026-12-15 so they are left out (backup of the log kept next to it).

## Wider shadow pool (operator "Yes, build it", 2026-12-16)
Why: the READY check only runs on the symbols in the Symbols box, usually the Top 4. Nights with 11 to 13 symbols checked gave 2 to 4 READY signals; 4-symbol nights gave 0 or 1. More checks per night is the fastest way to more Stage 0 trades.
1. **Use shortlist (up to 12)** (BORING OVERNIGHT, step 4 READY check, next to **Use Top 4**) fills the box with up to 12 symbols that pass the Boring shortlist rules: the Top 4 first, then the next ranked, minus catalyst-blocked and Exclusions symbols. The box and the READY check now accept 12; the server watcher cap is 12.
2. **Pool tag.** Each check is tagged TOP4, SHORTLIST (ranked 5th onward) or MANUAL (typed, not in the shortlist). Entries logged before 2026-12-16 are UNTAGGED. A symbol-night's pool is TOP4 if any check came from the Top 4, else SHORTLIST, else MANUAL.
3. **Reporting.** The approved Stage 0 scorecard counts all READY trades. The shadow log report also returns per-pool summaries (`poolGroups`) and the Dashboard shows a **By candidate pool** line, so the Top 4 rule stays measurable on its own and the wider pool never hides it.
4. Shadow only. No order is sent. Lower-ranked names are weaker candidates by your own ranking, so a result on the wider pool is not a result for the Top 4 rule.
