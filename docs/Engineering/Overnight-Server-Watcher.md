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
