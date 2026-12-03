# IEX vs consolidated (SIP) 1-minute ATR and the 2.00 extension block (2026-12-03)

Question (from the IONQ check, MCC 12.93 ATR vs TOS 9.96): does MCC's free IEX feed make the 1M extension read high enough to block entries that consolidated data would allow?

**Answer: IEX ATR is about 25% smaller, but the blocked / not-blocked verdict at 2.00 agrees on 95% of eligible minutes. No rule change.**

## Method
- Operator decision 2026-12-03 ("Yes, measure it"): delayed SIP 1m bars used for this one research comparison.
- Sessions 2026-11-30, 12-01, 12-02; symbols that appear in MCC's live signal log on each date: 402 symbol-days.
- Alpaca 1m bars, `feed=iex` and `feed=sip`, `adjustment=raw`, same windows. Both feeds run through MCC's own `LiveSymbolTechnicalCalculator.Calculate` (regular-session VWAP, 14-bar simple ATR).
- Compared only minutes where both feeds have a bar, 09:45-16:00 ET: 98,343 minutes. Nothing filled.
- "Eligible" = IEX coverage at least 80% of the last 15 minutes (the V2 requirement for EXECUTION READY): 63,691 minutes.
- "Blocked" = close above VWAP by 2.00 ATR or more.
- Data, harness and full output: `D:\source\repos\MCC-Data\iex-sip-atr\20261203-171840` (not in the repo).

## Results (eligible minutes)
| Measure | Value |
|---|---|
| IEX ATR / SIP ATR, median (middle half) | 0.75 (0.66 to 0.82) |
| VWAP difference, median / 90th percentile | 0.10% / 0.47% |
| Same verdict at 2.00 | 95.1% |
| Of IEX blocks, SIP under 2.00 | 5.3% |
| Of SIP blocks, IEX under 2.00 | 2.4% |

Daily agreement: 94.3%, 96.1%, 95.2%.

Where they disagree is near the line:

| IEX extension | Share of eligible minutes | SIP under 2.00 | Median SIP extension |
|---|---|---|---|
| 1.5 to 2.0 | 2.8% | 73.7% | 1.60 |
| 2.0 to 2.5 | 2.8% | 51.1% | 1.98 |
| 2.5 to 3.0 | 2.8% | 31.7% | 2.33 |
| 3.0 to 4.0 | 5.2% | 13.4% | 2.95 |
| 4.0 and up | 53.6% | 0.8% | 7.76 |

Signal-log moments in the sample: of 237 extension-withheld moments, SIP also said 2.00+ on 227 (96%) and under 2.00 on 10. All 26 EXECUTION READY moments were under 2.00 on both feeds.

## Why no change
- Raising MCC's line to copy SIP (best fit 2.25) lifts agreement only from 95.1% to 95.3%.
- The 4.00 ATR "hot but extended" line is solid: SIP is under 2.00 on 0.8% of those minutes.

## Separate observation
On both feeds, these scanner-selected names sat 2.00+ ATR above VWAP on about 6 of 10 compared minutes (IEX 64%, SIP 62%). Whether blocking at 2.00 helps or hurts results is a different question that this comparison does not answer.

## Limits
- Three sessions of scanner-selected stocks.
- SIP from Alpaca is not guaranteed identical to Thinkorswim's bars.
- Minutes with no IEX trade are excluded; MCC shows stale data there.
- No outcomes, costs or fills.
