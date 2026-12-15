# Why EXECUTION READY missed today's big gainers (2026-12-15)

Research only: it changes no gate, threshold or order behaviour. History, not a trade instruction. All times are Arizona standard time (UTC-7). Prices are IEX bars as MCC saw them; spread, fees and slippage are Data not found in sources.

## Question
The scan flagged the day's top three tradable gainers early (PPCB +88.8%, YAAS +66.7%, BYND +35.4%), but none received an EXECUTION READY alert. Which gate held each one back?

## Method
Every `live-signal-log.jsonl` observation written on 2026-12-15 for BYND, PPCB, YAAS, ORCU, ORCX and XXI was classified by its logged reason text (the engine's own words, `V2SignalEngine.cs`). Nothing was re-computed or imputed. First-flag times and prices come from `auto-momentum-scans.jsonl` and the stored 1m bars.

## Findings
| Symbol | Observations | Not evaluated | 5M ok, 1M not confirmed | WAIT (5M partial) | Entry ok, extension block | Entry ok, no new 1M trigger |
|---|---|---|---|---|---|---|
| BYND | 89 | 30 (stale data) | 19 | 31 | 7 | 1 |
| ORCU | 104 | 41 (35 stale, 6 RVOL) | 21 | 24 | 12 | 4 |
| ORCX | 106 | 56 (34 stale, 22 RVOL) | 22 | 19 | 6 | 0 |
| XXI | 112 | 41 (stale data) | 18 | 47 | 4 | 1 |
| YAAS | 56 | 56 (28 RVOL baseline, 28 stale) | 0 | 0 | 0 | 0 |
| PPCB | 13 | 13 (7 RVOL baseline, 5 stale, 1 history) | 0 | 0 | 0 | 0 |

1. **PPCB and YAAS were never evaluated.** RVOL_BASELINE_INSUFFICIENT: the same-time-of-day 5m relative-volume baseline needs at least five prior regular-session observations for the slot, and these symbols are new to MCC. STALE_MARKET_DATA (no recent IEX print) added to it. MCC refuses to guess a baseline, so no READY was possible. This clears itself only after five sessions of observations.
2. **BYND was held back by the 2.00 ATR entry-extension block** (operator decision 2026-11-25). At 07:50 every entry condition was met except extension: 1M was 2.09 ATR from VWAP at 8.595. It closed 10.605 (+23.4% from that price). It was 2.82 to 3.06 ATR at 07:51 and 07:54, then 5.3 to 8.5 ATR for the rest of the day. At 07:56 the only blocker was no new 1M trigger window. The other 19 evaluations were 5M ok, 1M not confirmed.
3. **ORCU, ORCX and XXI** gapped before the first scan (07:35) and then mostly sat in PREPARE TO BUY or WAIT. For ORCU, 12 evaluations were extension-blocked at 2.2 to 11.1 ATR. The price after the first flag moved only +0.4% (ORCU) to -0.2% (ORCX) by the close.
4. **Thin names also lose evaluations to stale data.** 30 to 41 of each missed name's observations were STALE_MARKET_DATA (no recent IEX print). Coverage was not the cause for BYND: no BYND reason mentions the 1M thin-coverage gate (80% of the last 15 minutes).

## What this does and does not show
- The gates did what they were written to do. This is a design trade-off, not a defect: the 2.00 ATR block avoids chasing, and it also avoided the first leg of BYND's +23% day.
- One day, one symbol with a clear case. It does not show that loosening the extension block would add edge. The intraday scorecard (4 counted sessions, 85 alerts) is still far from its pass marks.

## Options (each needs an operator decision; none was applied)
1. **Leave the gates alone** and keep collecting. Recommended while the observe-only scorecard is incomplete.
2. **Log a research-only "withheld by extension" list** with its after-alert prices, so the effect of the 2.00 ATR block can be measured over 20 sessions before anyone changes it.
3. **Seed RVOL baselines for new symbols** from earlier observations (needs 5 sessions; no data can be imputed).
