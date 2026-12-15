# Automated Overnight: 90-day shadow replay (2026-12-15)

Research only. Never READY, never a quote, never a trade instruction. No order is placed.

**Question:** over the last 90 days, how would the Stage 0 order mechanics (Limit-on-Close buy, sell limit, fallback exits) have done?

**Script:** `scripts/validation/auto_overnight_90d.py`. Full numbers: [fixed +0.5% target](Auto-Overnight-90d-Shadow-fixed-20261215.json) and [median-overnight target](Auto-Overnight-90d-Shadow-median-20261215.json). Per-trade rows stay outside the repository in `D:\source\repos\MCC-Data\research\auto-overnight-90d-trades-{fixed,median}-20261215.csv` (Alpaca storage terms are not yet reviewed).

## Data and method

- **Data:** delayed-SIP 1m bars already in MCC's bar store (no new provider request): 62 symbols, 59 sessions, 2026-09-16 to 2026-12-14 (buy dates), 2,156 symbol-sessions with a usable reference bar. Skipped, never filled in: 181 without a 15:30 ET bar, 51 without Day 2 bars, 4 without the 15:59 close bar.
- **Same mechanics as Stage 0** (`AUTO-OVERNIGHT-SHADOW-1`, nothing fitted): buy limit = reference x (1 + max(1 tick, min(25% of target, 0.15%))), target = the untested +0.5% READY heuristic. Buy fills at the 15:59 ET 1m close if at or below the limit, otherwise zero position. Sell limit = fill x 1.005, a one-tick trade-through counts as filled (a limit fills at the 09:30 open when the open is at or above it).
- **Reference price** = the 15:30 ET 1m close (proxy for the first READY, which came between 15:02 and 15:55 ET in the shadow log). Sensitivity with 15:10 and 15:45 gives the same picture (JSON).
- **Four exits on the filled trades:** V0 sell at the Day 2 09:30 open (no limit, benchmark); V1 limit 07:00 to 09:29, else open; V2 limit 07:00 to 15:50, else close; V3 limit 09:30 to 15:50 only, else close.
- **Pre-market bars (07:00 to 09:29 ET) exist for only 596 of the 2,156 symbol-sessions**, so V1 and V2 run on that subset; V3 and V0 run on everything.
- **Groups:** ALL; BW PASS and BW NOT PASS (the Boring Winner daily rule from `ThinkorswimDailyGapCalculator.cs` as of that buy close, 20 earlier nights needed); REAL READY (the 20 signals in the READY shadow log).
- **Confidence ranges** resample whole trading days (2,000 draws), because names on the same night move together.
- **Cross-check:** for the 35 names that also have Alpaca Daily history, the store's close-to-open mean over the same window is +0.27% and the Daily file's is +0.28%.

## Results (gross, 15:30 ET reference)

| Group (trades) | Buy to next open, all candidates | V0 sell at open | V3 limit in regular hours, else close |
|---|---|---|---|
| ALL (2,149 / 1,288 / 1,285) | +0.24% [+0.09, +0.40] | +0.26% [+0.12, +0.41] | +0.23% [+0.02, +0.43]; median +0.52%; 962 limit fills; worst -36.6% |
| BW PASS (337 / 191 / 188) | +0.02% [-0.22, +0.22] | +0.05% | -0.04% |
| BW NOT PASS (915 / 551 / 550) | +0.41% [+0.12, +0.71] | +0.45% | +0.47% |
| REAL READY (20 / 15 / 15; 8 buy days) | -0.56% [-0.99, -0.06]; 30% up | -0.77% [-1.14, -0.17] | -0.91% |

Buy fill rate (Limit-on-Close): 59.9% for ALL, 75% for REAL READY. Unfilled sessions had a plain close-to-open mean of +0.20% against +0.26% for filled ones, so the cap did not systematically miss the winners.

**Pre-market subset (347 filled trades with 07:00 to 09:29 bars):**

| Exit | Mean [range] | Median | Limit fills |
|---|---|---|---|
| V0 sell at open | +0.28% [+0.01, +0.53] | +0.43% | none |
| V1 limit, else open | -0.25% [-0.45, -0.07] | +0.50% | 211 |
| V2 limit to 15:50, else close | -0.35% [-0.66, -0.09] | +0.50% | 262 |
| V3 regular hours, else close | +0.15% [-0.23, +0.50] (344) | +0.54% | 243 |

By month, V3: September -0.21% (23 trades, 7 days), October +0.15%, November +0.37%, December +0.00% (9 days).

## Median-overnight target (operator decision 2026-12-15: the target is not a fixed 0.5%)

Same run with the target set to each symbol's 20-night median overnight return as of that buy close (the Median ON % MCC already computes), run once and not tuned. It needs 20 clean earlier nights, which the store gives for 1,031 candidates; 1,054 were skipped for lack of that history (27 of the 62 names have only about 40 stored sessions) and 228 for a median at or below zero.

| Group | LOC fill rate | Sell at open (filled) | V3 limit in regular hours, else close |
|---|---|---|---|
| ALL (1,031 candidates) | 55.0% | +0.22% [-0.01, +0.48] (566) | +0.24% [-0.06, +0.55] (563) |
| BW PASS | 52.8% | +0.01% | -0.12% |
| BW NOT PASS | 56.1% | +0.32% | +0.40% |
| REAL READY (18 with a median) | 72.2% | -0.82% (13) | -1.14% (13) |

Pre-market subset (144 filled trades): sell at open +0.11%; limit then open -0.35% [-0.70, -0.04]; limit to 15:50 then close -0.37% [-0.89, +0.04].

A median target changes nothing in the conclusions below: limits placed in the pre-market still lose to selling at the open, and a regular-hours limit is no better than the open.

## Reading

1. **The 90 days were a strong overnight stretch for these names**: +0.24% a night for all candidates, 60% up, against +0.065% over two years in the Daily history for 50 scanner names. Any strategy buying the close looked fine here. Do not carry the level forward.
2. **The +0.5% limit sell did not add anything over selling at the open.** On the 347 trades with pre-market data, limit variants lost money (-0.25% and -0.35%) while selling at the open made +0.28%. A fixed +0.5% cap fills often (211 of 347) but truncates the nights that gap up, and keeps the nights that fall. With regular-hours-only limits the cap and the open-price improvement roughly cancel (+0.23% against +0.26%).
3. **Boring Winner PASS was no better than the rest** (+0.02% against +0.41%), consistent with the 2026-12-09 walk-forward on two years of Daily data. PASS is not a reason to trust a candidate.
4. **The 20 real READY signals did worse than the universe they came from**: -0.56% buy-close to next open against +0.24%, 30% up. Eight buy days, so this is weak evidence, but it points the same way as the Boring Winner result. Whatever else READY checks (5M structure, catalyst, exclusions) has not shown an overnight edge yet.
5. Gross returns. Spread, fees and slippage: Data not found in sources.

## Limits (read before using)

- **A real READY cannot be rebuilt for past days.** 5M structure, catalyst sign-offs and exclusions were not logged historically; the only true READY decisions are the 20 logged since 2026-11-17. The ALL and Boring Winner groups are proxies for "what MCC could have picked", not what it would have picked.
- **Hindsight universe:** the 62 symbols are names MCC later tracked, not a list fixed before each night.
- The 15:30 reference and the 15:59 and 09:30 1m bars are proxies for the real first-READY price and the auction prints. A one-tick trade-through is not a fill.
- The target is the untested +0.5% heuristic. Nothing was tuned; do not read this as a search for a better number. The results are a reason to add a sell-at-open benchmark to Stage 0, and the choice of exit needs its own decision.
- 62 names over 59 sessions on one market regime. One stretch is not a test of stability.
