# Blind Daily replay of the Automated Overnight exits (2026-12-15)

Research only. Never READY, a quote or a trade instruction. No order is placed. Gross returns.

**Question (operator, 2026-12-15):** go in blind over an earlier 90 days, then measure against the actual history: Sell at Open, a +0.5% limit sell, and a Median ON % limit sell.

## Method

- **Windows:** prior = buy days 2026-06-18 to 2026-09-15 (the 90 days before the earlier replay). last = 2026-09-16 to 2026-12-11, run through the same code so the two can be compared.
- **Blind rules:** at each buy-day close the replay uses only the symbol's previous 20 overnight returns ([pairs.csv](../../scripts/validation/boring_winner_walk_forward.py) history) for the Boring Winner rule and for the Median ON % target. Day 2 data is read only to settle the trade. Nothing is fitted, tuned or re-run with different settings.
- **Exits on the same entries:**
  - Sell at open: the Day 2 Daily open.
  - 0.5% limit: limit = fill x 1.005 (ceil to tick), else the Day 2 Daily close.
  - Median ON % limit: limit = fill x (1 + Median ON %), else the Day 2 Daily close. Skipped (no order) when the median is missing or not positive.
- **Data:** the Daily open and close match the 2-year pairs file on every row (0 mismatches). Day 2 Daily highs were fetched on 2026-12-15 (completed Daily bars, delayed SIP, operator "Fetch Daily highs"); they stay outside the repo in `D:\source\repos\MCC-Data\research\`.
- **Code:** [fetch_daily_bars.py](../../scripts/validation/fetch_daily_bars.py), [auto_overnight_blind_daily.py](../../scripts/validation/auto_overnight_blind_daily.py). Aggregates: [prior 90](Auto-Overnight-Blind-Daily-prior90-20261215.json), [last 90](Auto-Overnight-Blind-Daily-last90-20261215.json). Per-trade CSVs are outside the repo.

## Results (mean return per trade, gross; 95% range from a bootstrap by trading day)

**Prior 90 days (2,253 symbol-nights, 37 symbols, 61 sessions)**

| Exit | All candidates | Median-eligible subset (1,164) |
|---|---|---|
| Sell at open | +0.098% [-0.07, +0.27] | -0.054% [-0.21, +0.10] |
| 0.5% limit, else close | +0.062% [-0.13, +0.25] | -0.071% [-0.26, +0.10] |
| Median ON % limit, else close | not applicable | -0.063% [-0.25, +0.11] |

Limit fill rate: 70.9% (0.5%), 75.2% (median). SPY overnight mean on the same nights: +0.043%.

**Last 90 days, same code (2,359 symbol-nights, 39 symbols)**

| Exit | All candidates | Median-eligible subset (1,525) |
|---|---|---|
| Sell at open | +0.382% [+0.13, +0.64] | +0.368% [+0.05, +0.72] |
| 0.5% limit, else close | +0.387% [+0.11, +0.69] | +0.343% [-0.00, +0.74] |
| Median ON % limit, else close | not applicable | +0.339% [-0.01, +0.74] |

Limit fill rate: 75.8% (0.5%), 78.6% (median). SPY overnight mean: +0.067%.

**Boring Winner:** PASS did not beat NOT PASS in either window (prior: -0.07% vs +0.12%, sell at open; last: +0.22% vs +0.43%). Neither difference is outside its range.

**Market-adjusted (sell at open minus SPY's close-to-open that night):** prior +0.054% [-0.06, +0.17]; last +0.315% [+0.13, +0.53].

## What this says

1. **Sell at open was never worse than a limit sell, and the limits did not earn their cost.** Compared on the same trades (median-eligible subset), the open beat the 0.5% limit by 0.02 points (prior) and 0.03 points (last), and beat the median limit by 0.01 and 0.03. All gaps are far inside the ranges, so the honest reading is "no measurable benefit from the limit", not "the open is better".
2. **Why the limits do not help:** a limit caps the winners at about the target while the 21% to 29% that never fill are held to the Day 2 close and keep the full close-to-close risk. The open exit avoids both.
3. **Median ON % is not better than a flat 0.5%.** The two limit rules differ by 0.01 points in the prior window and 0.004 in the last.
4. **The edge is the market, not the selection.** Prior window: roughly zero in all variants, and the market-adjusted figure is not distinguishable from zero. Last window: about +0.37% a night gross, but this universe was already strong in that stretch.
5. These results agree with the earlier 1-minute replay (a limit adds nothing over selling at the open), now on a second, independent 90 days.

## Limits (read before relying on any number)

- **The universe is hindsight:** the 37 to 39 symbols are names MCC tracked later. Selecting them already used knowledge of which names were active. A fully blind universe cannot be rebuilt from stored data.
- **The buy is assumed to fill at the Daily close.** The LOC limit cannot be tested without a 15:30 ET price, which Daily bars do not have. The earlier 1-minute replay found only about 60% of LOC buys filled, so every figure here includes trades the real rule would have skipped.
- **A real READY cannot be rebuilt for past days:** 5M structure, catalyst sign-off and the exclusion list were not logged. This tests the exits on the candidate pool, not MCC's signals.
- **Limit fill proxy:** filled if the Day 2 Daily high reaches the limit plus one tick, at the limit, or at the open if the open is higher. I checked the Daily high against the stored 1-minute bars for 331 symbol-days: it equals the regular-session high on 327, so it excludes pre-market and after-hours. A limit working before 09:30 is therefore not covered here; the earlier replay found pre-market limits lost to the open.
- **Outliers:** JLHL has 61 rows in the prior window including one-day moves of -22% to -34% from a close of $4 to $16. I cannot verify these as real rather than a data or corporate-action artifact: Data not found in sources. Excluding JLHL moves the prior-window means to about +0.049% (open) and +0.049% (0.5% limit), and the median-eligible subset to -0.020%, -0.016% and -0.006%. The ordering does not change.
- **Not independent:** trades on the same night share market moves; the ranges above account for that by resampling days.
- Spread, fees and slippage: Data not found in sources.
- Two different 90-day stretches with opposite market tone is still a small sample of regimes.
