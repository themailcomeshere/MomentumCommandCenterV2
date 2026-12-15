# Automated Overnight Stage 0: PROPOSED pass criteria (2026-12-15)

**Status: APPROVED by the operator on 2026-12-15 ("Approve the 7 pass criteria as written"), unchanged from the proposal.** The Dashboard scorecard now says "approved criteria". Passing all seven only lets the operator decide whether to look at Stage 1; it starts nothing, ends nothing and is never a trade instruction. Order submission stays NOT IMPLEMENTED. (The file name keeps "Proposed" so existing links work.)

Purpose: fix the pass marks before the data they judge arrives, so the numbers cannot be judged after the fact. Change them only by operator decision, and edit the constants in `AutomatedOvernightScorecard.cs` and this file together.

## Headline measure

Market-adjusted return = the simulated **Sell at open** return minus SPY's close-to-open for the same two sessions (SPY Daily close on the buy day to Daily open on the sell day, delayed SIP; Daily bars are an allowed use). A trade without a SPY pair is left out, never estimated. Why this measure: the 90-day replays showed the plain overnight gap was positive in some stretches for reasons unrelated to MCC's selection, and that a limit sell never beat selling at the open ([blind Daily replay](../Research/Auto-Overnight-Blind-Daily-20261215.md)). Sell at open is therefore the scored exit; the two limit variants are shown for comparison only.

## Criteria

| # | Name | Pass mark | Why this mark |
|---|---|---|---|
| 1 | Enough history | At least 20 buy sessions with a resolved trade and at least 60 resolved trades | Trades on one night share market moves; 20 independent nights is the least that gives a day-resampled range any meaning. |
| 2 | Beats the market by enough | Mean adjusted return at least +0.20 percentage points | Spread, fees and slippage are Data not found in sources; the mark leaves headroom for them. A guess, to be replaced by a measured cost. |
| 3 | Not luck | 95% lower bound of that mean (resampling whole days, fixed seed) above 0 | Same method as the replays. |
| 4 | Consistent | At least 55% of buy sessions have a positive adjusted mean | Stops a few big nights carrying the average. |
| 5 | READY beats not-READY | READY adjusted mean above the non-READY control mean, with at least 30 resolved control trades | The control group exists to test whether READY adds anything; stays "not measurable" until it has that many trades. |
| 6 | Buys fill | At least 50% of planned Limit-on-Close buys fill | The earlier replay saw about 60%; below half the plan is not viable. |
| 7 | No disaster | No resolved trade loses more than 10% | A single-trade stop-out check on the simulated path. |

Overall: "all met" only when all seven are measured and met.

## Informational (not pass or fail)

Mean over resolved trades for Sell at open, limit then open, and limit then close. If no limit variant beats Sell at open, a later stage should start with Sell at open.

## What would still be missing after a pass

Measured spread and slippage, a real order-handling path, and the explicit operator change to the CLAUDE.md rules that currently keep order submission NOT IMPLEMENTED and Schwab parked. Passing the scorecard only lets the operator decide whether to look at Stage 1.
