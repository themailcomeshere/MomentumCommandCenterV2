# New Chat Handoff — December 2, 2026

**Working branch:** `feature/opportunity-quality-classification` (never master). **Canonical checklist:** [Master-To-Do.md](Master-To-Do.md). **Earlier handoffs:** [NewChatHandoff-20261122.md](NewChatHandoff-20261122.md) (chart studies, EOD) and older.

## What changed since the 2026-11-22 handoff (2026-12-01 to 2026-12-02)

| Commit | Change | CI (exact head) |
|---|---|---|
| `3d6de93` | Morning leaders show distance from VWAP in Daily ATR | `46728665315` SUCCESS |
| `9d3cf90` | Opt-in **Phase-aware** Red Zone feed (default OFF) | `46730602398` SUCCESS |
| `03c7615` | Timeframe analysis added to the phase plan | docs only |
| `d50b35a` | Phase breakpoints moved to 10:30 / 12:30 / 15:00 ET; afternoon renamed **Thin afternoon** | `46733805358` SUCCESS |
| `d8f499f` | Boring Overnight: a catalyst-BLOCKED symbol leaves the Boring Top 4; next-highest takes its place; note on the page | `46742791918` SUCCESS |
| `7417401` | Intraday Red Zone: extended stocks labelled and listed as hot but extended | `46913899141` SUCCESS |
| `0de58ff` | Red Zone removal line raised to 4.00 ATR (label stays at 2.00), return under 3.50 | `46918880316` SUCCESS |
| `a1f38af` | HOT BUT EXTENDED alert sound; phase clock holiday and early-close aware | `46921211623` SUCCESS |

Plan and evidence for the phases: [Intraday-Phase-Plan-20261201.md](Engineering/Intraday-Phase-Plan-20261201.md).

## How the new pieces work

- **Phases (ET; AZ standard time in brackets):** Opening drive 09:30–10:30 (07:30–08:30), Midday pullback 10:30–12:30 (08:30–10:30), Thin afternoon 12:30–15:00 (10:30–13:00), Overnight window 15:00–16:00 (13:00–14:00). Holidays are CLOSED and early closes (13:00 ET) move the Overnight window to 12:00–13:00 ET with no Thin afternoon (2026-12-02). Display and logging only; no scan threshold changed.
- **Morning leaders:** top 20 symbols flagged by scan 2.a in the opening drive (peak % from open above 0), measured from 10:30 ET by one IEX 1m request: distance from VWAP in 1m ATR (the READY block's formula) and in Daily ATR. The book is rebuilt from the scan log after a restart by the current time-based clock.
- **Phase-aware feed:** opt-in button next to **Feed Red Zone**; BACK IN RANGE leaders take the first Red Zone places from 08:30 to 13:00 AZ. Default OFF: the replay showed no clear edge.
- **Catalyst BLOCKED replacement (Boring Overnight):** a READY result with `catalystState` BLOCKED removes the symbol from the Boring Top 4, the Red Zone shortlist and the READY box fill for that buy-session day (browser storage `mcc.overnightCatalystBlocked.v1`). A note says "X looks like a Top 4, but it is BLOCKED due to today's catalyst(s)". A re-check that is no longer BLOCKED lifts it. My Top 4 is only noted. Only the READY catalyst gate counts; earnings and pending-binary-catalyst blocks do not remove a symbol.
- **Extended stocks (INTRADAY MOMENTUM, Red Zone, Automatic mode):** trigger case IRWD 2026-12-02 08:19 AZ: PREPARE TO BUY at 8.45 ATR while TOS 1M showed CANDIDATE BLOCKED: EXTENSION DANGER. At 2.00+ ATR above VWAP the card shows **EXTENDED · WAIT FOR PULLBACK** (grey) and keeps its slot. At 4.00+ ATR it leaves the Red Zone, is listed in the HOT BUT EXTENDED note (a falling four-note sound plays when it newly appears and Sound alerts is ON), and returns under 3.50 ATR. Held, pinned and Manual-mode symbols are never removed.

## Evidence status and limits

- 2.00 ATR is the TOS 1M study's `extensionDangerATR`, adopted for parity (decision 2026-11-25). It is not a measured edge. The 4.00 ATR removal line and 3.50 ATR return line are judgements, not measured.
- Replay 2026-12-01 (one up-trending day): no clear edge for BACK IN RANGE over EXTENDED leaders. Unit comparison (n 94): Spearman vs 60-minute return −0.14 to −0.21 (chance about ±0.20). 1m ATR is 0.64% of price at the open and 0.14% at midday.
- Phase breakpoints: 20 sessions, 13 large-cap symbols; moderate evidence.
- The catalyst replacement and extended handling are Dashboard-only and were checked in the browser pane with stubbed data. Neither has been seen on a live case yet. Thinkorswim compilation and data-source evidence are separate gates: Data not found in sources for this stretch.

## Next steps

1. **[Operator]** Restart MCC (the phase change is an API change), then Ctrl+F5. WORKSPACE = INTRADAY MOMENTUM → 2.a: confirm the phase label matches the clock in AZ (08:30 / 10:30 / 13:00 standard time).
2. **[Operator]** Optional: WORKSPACE = INTRADAY MOMENTUM → 2.a: turn **Feed Red Zone** and **Phase-aware** ON between 08:30 and 13:00 AZ and report whether the first cards were worth watching.
3. **[Operator]** When a card shows EXTENDED, or the HOT BUT EXTENDED note appears, tell Claude the symbol and time so the case can be replayed.
4. **[Repo]** After about 10 sessions: re-run `scripts/Replay-ExtensionBlock.ps1` and `scripts/Compare-ExtensionUnits.ps1`; report by extension band (2–4 ATR, over 4 ATR), the phase-aware feed, and whether over-4-ATR stocks ever become READY later.
5. **[Repo]** Analyse FOMC/CPI days and early-close days against the phase profile once enough sessions exist.
6. Parked, do not start: Schwab integration and broker reconciliation. Order submission stays NOT IMPLEMENTED.

## Operator answers 2026-12-02

- Phase label confirmed on the live Dashboard (MIDDAY PULLBACK 8:30–10:30 AZ).
- `exclusions-watchlist.json` stays tracked: exclusions must keep working and untracking would make a `git pull` delete the local copy. The safer update-script fix was approved and built (`scripts/lib/MccExclusionsGuard.ps1`, used by `Get-Latest-And-Test.ps1`); first real run on the operator's checkout pending.
- The pre-market gap watch is an INTRADAY idea, not Overnight; still awaiting a yes or no.
- The READY shadow log is automatic; no manual logging. The 2026-12-24 early-close TOS check is low priority.
- Phase-aware and EXTENDED-card feedback not reported yet.

## Uncertainties

- The catalyst-block and extended-stock state is stored per browser; another browser or device will not share it.
- The Overnight READY shadow-session count (toward 10) was not re-checked in this stretch.
