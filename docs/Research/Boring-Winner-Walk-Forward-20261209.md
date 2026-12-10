# Boring Winner walk-forward test (2026-12-09)

Research only. Never READY, never a quote, never a trade instruction.

**Question:** when a stock passes Boring Winner at a buy close, does its NEXT close-to-open return beat the nights it does not pass?

**Data:** `D:\source\repos\MCC-Data\overnight-history\20261210-031233\pairs.csv` (History export of 2026-12-09, 23,695 pairs, 50 scanner-selected symbols, split-adjusted delayed SIP Daily bars, 2024-12 to 2026-12-08). Pairs are only formed across consecutive sessions; a night is evaluated only when the 21 sessions behind it are unbroken. Result: 22,715 evaluated nights, 2025-01-10 to 2026-12-08.

**Method:** the exact rule from `ThinkorswimDailyGapCalculator.cs` (20-night win rate ≥ 60%, 20-night mean +0.10% to +3.00%, ≥ 10 of 20 in that range, sample standard deviation ≤ 3.00%, close above the 20-day SMA including that close), using only data known at that buy close. Nothing was tuned, so every night is out of sample for the rule; the halves only check stability. Script: `scripts/validation/boring_winner_walk_forward.py`; full numbers: `Boring-Winner-Walk-Forward-20261209.json`. Win = return above 0 (a 0.00% night is not a win).

## Result

| Group | Nights | Next-night win | Mean (95% range) | Median |
|---|---|---|---|---|
| all nights | 22,715 | 50.1% | +0.064% (+0.028 to +0.099) | +0.005% |
| Boring Winner PASS | 2,717 | 51.3% | +0.053% (-0.002 to +0.108) | +0.029% |
| not PASS | 19,998 | 49.9% | +0.065% (+0.025 to +0.105) | 0.000% |

- PASS minus not-PASS: **-0.012 percentage points (t = -0.35)**. PASS does not separate better nights.
- Halves (split 2025-12-24): PASS +0.009% then +0.086%; not-PASS +0.020% then +0.111%. In both halves PASS is not better than the rest.
- The 5th-percentile night is slightly less bad for PASS (-1.77% against -2.00%), a small downside-tail difference that is not a gain.
- PASS spread over 49 of 50 symbols (largest: RTX 152, AZN 130, TRMD 124, TS 117, LSCC 108 nights), so one stock does not drive it.

## Reading

On these 50 symbols over about two years, Boring Winner PASS had no measurable next-night edge: the win rate is +1.4 points higher and the mean slightly lower, both inside the noise. It stays RESEARCH ONLY, and the evidence does not support promoting it to a gate or a TOS study.

## Limits

- **Not a forward test.** The 50 symbols are scanner selections made with hindsight, so selection bias is unknown. The forward test (scanner picks on day D against their outcome on D+1) needs more distinct History exports: the exports so far cover about 11 distinct scan dates.
- The t-values and ranges treat nights as independent. PASS nights cluster on 436 trading days, so the true uncertainty is wider than shown.
- Other baselines in earlier notes (for example 53.0% win for all nights in `Overnight-Prior-Gap-And-History-Predictiveness-20261202.md`) are not comparable: this test requires 20 unbroken prior sessions and counts a 0.00% night as a loss.
- Open (operator): confirm the TOS Daily aggregation and extended-hours settings, because this test uses Alpaca delayed-SIP Daily bars, not TOS bars.
