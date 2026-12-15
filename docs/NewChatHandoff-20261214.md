# New Chat Handoff — December 14, 2026

**Working branch:** `feature/opportunity-quality-classification` (never master). **Canonical checklist:** [Master-To-Do.md](Master-To-Do.md). **Previous handoff:** [NewChatHandoff-20261202.md](NewChatHandoff-20261202.md).

## What changed (2026-12-14 evening)

- Operator decision: begin work toward **Automated Overnight** (automated Boring Overnight), staged: 0 shadow simulation → 1 paper → 2 human-approved live → 3 capped auto live.
- **Stage 0 built:** `AutomatedOvernightShadow.cs` (`AUTO-OVERNIGHT-SHADOW-1`). For every READY session in the existing shadow log it plans a Limit-on-Close buy, simulates the fill against the 15:59 ET SIP close proxy, works a sell limit from 07:00 ET Day 2 counted only on a one-tick trade-through, and records two fallback exits: Day 2 open (09:30 bar open) and Day 2 close (final regular bar close). Shown in `GET /api/boring-overnight/ready/shadow-log` and in BORING OVERNIGHT step 4 **Shadow log and Day 2 outcomes**. Design: [Automated-Overnight-Stage0-Shadow.md](Engineering/Automated-Overnight-Stage0-Shadow.md).
- No new data source: reads only the persisted delayed-SIP Day 2 bars the existing outcome check already captures. No order code.

## Evidence status

- Claude's session could not reach nuget.org, so no local build or test run. Exact-head CI for `4658958`: run `49449029314` SUCCESS, 731/731 tests.
- `frontend/app.js` parse-checked with Node and the new cell helpers render on sample payloads. Not checked in the browser against the live API.
- Research context that bears on automation: trailing 20-night stats did not predict the next night (`Research/Overnight-Prior-Gap-And-History-Predictiveness-20261202.md`); Boring Winner PASS had no next-night edge (`Research/Boring-Winner-Walk-Forward-20261209.md`). Stage 0 measures the executable version of the strategy before anything goes further.

- Later the same day, on the operator PC at `e307467`: local Release tests 731/731; Stage 0 replayed on copies of the real shadow log and bars (result in the design doc). Then rebuilt and restarted MCC at `9049488` (731/731); Stage 0 lines and columns checked on the live Dashboard. Note: `MCC.ps1 start` does not build.

- 2026-12-15: 90-day replay of the Stage 0 mechanics on the stored SIP bars: [Auto-Overnight-90d-Shadow-20261215.md](Research/Auto-Overnight-90d-Shadow-20261215.md). Main points: strong overnight period; the +0.5% limit sell did not beat selling at the open; the 20 real READY signals trailed the universe. Not a real-READY replay (not possible for past days).

## Conflict to resolve before Stage 1

`CLAUDE.md` says order submission is NOT IMPLEMENTED and must stay that way, and Schwab integration is parked. Stage 1 (paper trading) needs the operator to change those rules explicitly. Stage 0 does not.

## Next steps

1. Done: exact-head CI for `4658958`, run `49449029314` SUCCESS, 731/731.
2. **[Operator]** Pull, test, restart; check the Stage 0 lines and Auto columns (Master To-Do, Next operator actions).
3. **[Repo]** After about 20 resolved Stage 0 plans: report buy fill rate, trade-through rate, OPEN vs CLOSE fallback; propose Stage 1 criteria.

## Uncertainties

- The 15:59 close and 09:30 open bars are proxies for the official auction prints.
- Broker support for LOC orders by API and the exact auction cutoffs: Data not found in sources.
- Stage 0 parameters (0.25 edge share, 0.15% cap, 10-minute cutoff) are provisional, not fitted.
