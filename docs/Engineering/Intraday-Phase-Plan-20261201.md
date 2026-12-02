# Intraday phase plan (2026-12-01)

Status: **plan**. Step 1 (phase label + Morning leaders list) is built in the commit that adds this file. The other steps need replay evidence or an operator decision first. Discovery and display only: nothing here changes a V2 state, the 2.00 ATR entry block, READY, or order handling (order submission stays NOT IMPLEMENTED).

## Why

Operator observation, 2026-12-01, about 11:30 AZ (INTRADAY MOMENTUM):

> after the first 2-3 hours of market open, our systems will never allow chasing and the Scan D will almost always be blocked.

Evidence from the same day:

- APLD: 2.a flagged it all morning, but its 1M close stayed 14–16 ATR from VWAP (1m ATR14 about $0.03), so EXECUTION READY was withheld every minute. On a strong mover the session VWAP falls further behind the price as the day goes on, and the 1m ATR shrinks at midday. The block therefore gets stricter as the day goes on.
- Extension-block replay (`scripts/Replay-ExtensionBlock.ps1`, results in `docs/Master-To-Do.md` §3): 132 withheld signals were flat over the next hour (+60 min median +0.01%; −1% touched first 25 times vs +1% first 19). The 8+ ATR group did slightly worse. **So the block is not the problem and stays at 2.00 ATR.**
- The problem is *which stocks the scans hand to the Red Zone at each time of day*. Scan D (% change ≥ +2.99%, day volume ≥ 250K) ranks the day's biggest movers. By late morning these are mostly the most stretched names, the ones the block correctly refuses. The Red Zone 4 then fills with stocks that can never turn READY, and nothing points at the stocks that *could*.

The aim is to stop chasing *and* stop staring at un-tradeable names. The scans should look for different things as the day changes:

| Phase | ET | AZ (standard time, Nov–Mar) | AZ (daylight time, Mar–Nov) | What to look for | Scans that fit |
|---|---|---|---|---|---|
| **Opening drive** | 09:30–10:30 | 07:30–08:30 | 06:30–07:30 | Fresh movers with volume. Extension is still small because VWAP is close to price. | D, 1, 2A |
| **Midday pullback** | 10:30–12:30 | 08:30–10:30 | 07:30–09:30 | **Morning leaders** that have come back to VWAP (within 2.0 ATR, the READY block's own measure) and start up again. | Morning leaders list, 2B, Pivot (VWAP reclaim) |
| **Thin afternoon** (was "Afternoon breakout") | 12:30–15:00 | 10:30–13:00 | 09:30–12:00 | Lowest volume of the day; new 5m-scan names appear but the block withholds most. Wait for volume. | Pivot, 2A, 2B |
| **Overnight window** | 15:00–16:00 | 13:00–14:00 | 12:00–13:00 | Switch to BORING OVERNIGHT (its own buy window and READY). | Boring Overnight pipeline |

Arizona has no daylight saving time, so the AZ times move by an hour in March and November. MCC computes phases in America/New_York and shows them in America/Phoenix.

**Breakpoints moved 2026-12-01 to 10:30 / 12:30 ET after the Timeframe analysis below (operator: "Yes, move them"). The original 11:00 and 13:00 ET breakpoints were a hypothesis**, not a measured fact. They follow the common intraday U-shape of volume (heavy at the open and close, light at midday). Data not found in sources for MCC-specific breakpoints. They must be checked against the logged phases (step 4) before any scan is gated by phase.

## Changes, in order

1. **Phase label and Morning leaders list (built, display only).**
   - 2.a shows the current phase and its AZ window.
   - Each scan-log line records `phase`, so every flag carries the phase it was raised in.
   - **Morning leaders** = symbols 2.a flagged during the opening drive today. The top 20 are kept, ranked by the highest % move from today's open seen while flagged. The list is rebuilt from the scan log after an MCC restart.
   - Leaders stay in the 2.a bar request (after the operator's added symbols) after they drop off the Alpaca screeners, so the scans keep evaluating them all day. They carry the `LEADER` tag.
   - From the midday pullback on, each leader shows its 1m distance from VWAP in ATR. This uses the same formula as the READY block: |1m close − session VWAP| ÷ SMA(true range, 14), IEX 1m bars, regular session.
   - Status per leader:
     - **BACK IN RANGE**: above VWAP and under 2.00 ATR;
     - **EXTENDED**: above VWAP at 2.00 ATR or more;
     - **BELOW VWAP**;
     - **DATA?**: fewer than 15 1m bars today, or no fresh bar in the last 10 minutes.
   - Each scan-log line records each leader's signed distance (`leaderExtension`) so it can be replayed later.
   - The list never feeds the Red Zone and never changes the 2.a order (step 4 needs an operator decision).
2. **Collect evidence (about 10 sessions).** No code change. The scan log gives the phase of every flag and the leaders' distance every 2 minutes. The signal log gives every EXECUTION READY and every withheld one.
3. **Replay before changing any scan.** For each phase:
   - which scans flagged stocks that later turned READY;
   - how BACK IN RANGE leaders moved over the next 15/30/60 minutes (exact minutes only, never filled);
   - how often D-only flags after 11:00 ET were already withheld by the block.

   Report by phase before proposing anything.
4. **Phase-aware ranking (operator decision needed).** Only after step 3, and only if the operator decides. Candidate changes:
   - after the opening drive, rank D-only flags after 5m-scan flags;
   - feed the Red Zone from BACK IN RANGE leaders in the midday pullback.

   No scan threshold changes. The scans stay the operator's TOS scans as written, for TOS parity.
5. **Overnight hand-off.** At 15:00 ET the 2.a phase label points the operator to BORING OVERNIGHT. Intraday momentum gates are never reused as Boring Overnight gates (CLAUDE.md trading guardrail).

## Findings when step 1 was built (2026-12-01, real data)

**Morning leaders replay, 11:47 AZ (13:47 ET, afternoon breakout).** Today's book was rebuilt from the real scan log. It has 73 symbols. The log starts at 08:19 AZ, so 07:30–08:19 AZ was not logged today. Each of the top 20 was measured on IEX 1m bars from the running MCC:
- 1 BACK IN RANGE (NBIS +1.72);
- 12 EXTENDED, from 2.18 to 23.54 ATR;
- 5 BELOW VWAP;
- 3 DATA? (no IEX 1m bar for 14–27 minutes).

The 19 leaders with 50+ bars matched `LiveSymbolTechnicalCalculator` (the live 1M extension) exactly to two decimals.

The 1m ATR is tiny at midday, so small moves read as large distances:
- SNAP is 0.24% above VWAP: 2.18 ATR (ATR $0.0064).
- PLTR is 1.1% above VWAP: 12.81 ATR.
- SMMT is 5.1% above VWAP: 23.54 ATR.

**2.a flags per scan run by phase.** Source: scan log 2026-11-25, 11-30 and 12-01 (373 runs).

| Session | Phase | Flags per run | 1 | 2A | 2B | PIV | D | D only |
|---|---|---|---|---|---|---|---|---|
| 11-30 | Opening drive | 48.7 | 5.8 | 0.1 | 1.2 | 1.0 | 46.6 | 42.7 |
| 11-30 | Midday | 49.4 | 5.7 | 0.4 | 1.4 | 1.2 | 46.2 | 43.6 |
| 11-30 | Afternoon | 56.2 | 10.5 | 0.5 | 3.2 | 2.1 | 49.5 | 45.6 |
| 11-30 | Last hour | 65.2 | 20.8 | 2.0 | 8.8 | 4.5 | 48.5 | 42.7 |
| 12-01 | Opening drive | 42.4 | 2.9 | 0.5 | 1.5 | 1.1 | 41.1 | 39.2 |
| 12-01 | Midday | 56.6 | 9.7 | 0.4 | 3.7 | 1.1 | 49.5 | 46.7 |
| 12-01 | Afternoon | 62.1 | 11.4 | 0.1 | 3.2 | 1.0 | 53.7 | 50.7 |

**Signal log by phase** (all sessions; ET phase of the 1m bar):
- EXECUTION READY: opening drive 5, midday 5, afternoon 1;
- withheld by the 2.00 ATR block: opening drive 7, midday 62, afternoon 82, last hour 4.

**Assessment of the other scans (step "determine if we need to update the other Scans"):**
- **No scan change now.**
  - The 2.a order already puts symbols that pass a 5m scan (1, 2A, 2B, PIV) before D-only ones in every phase.
  - The withheld signals come from stocks that already passed the 5M and 1M gates.
  - So gating D by phase would change little in the Red Zone.
  - Changing thresholds would also break TOS parity.
- **What blocks the afternoon is the measuring unit, not the scans.**
  - The withheld signals cluster at midday and in the afternoon (144 of 155), when the 1m ATR is smallest.
  - Even the Morning leaders that came back toward VWAP read EXTENDED.
  - This is the open §3 To-Do: re-run the extension replay after about 10 sessions and compare 1m ATR, 5m ATR and daily ATR % before any change. Any change must also go into the TOS 1M study.
- **Scan 1 becomes the main 5m source after 11:00 ET** (3–6 per run in the opening drive, 10–21 later). This fits the afternoon-breakout focus.
- **2A almost never passes** (0.1–2 per run). Its RVOL ≥ 2.0, acceleration and 20-bar breakout conditions use IEX bar volume, so they are approximate. This is a data-coverage question, not a phase question. It belongs with the paid-data decision.

**Unit comparison** (same day, `scripts/Compare-ExtensionUnits.ps1`; full numbers in `docs/Master-To-Do.md` §3). The 155 withheld signals were measured in 1m ATR, 5m ATR, Daily ATR and % of VWAP:
- **The 1m unit shrinks at midday.** The median 1m ATR falls from 0.64% of price in the opening drive to 0.14% at midday and in the afternoon. The Daily-ATR distance stays about level (median 0.17–0.22 in every phase).
- **The edge is tiny.** The signals a 5m < 2.0 or Daily < 0.10 rule would let through leaned slightly up: median +0.16% / +0.09% at +60 min, with ±1% touches even.
- **No unit predicts the outcome clearly.** Rank correlation with the +60 min return was −0.14 to −0.21 for every unit (n 94; chance ±0.20).

So the phase plan's blocker is confirmed, but changing the unit is not justified on 2–3 sessions. Re-run both scripts after about 10 sessions.

## Timeframe analysis: where should the phases change? (2026-12-01)

Three independent looks at the data, all in ET (AZ standard time is 2 hours earlier).

**1. Volume and volatility profile.** 20 sessions (2026-11-02 to 12-01, the 11-27 half day excluded), 13 symbols (SPY, QQQ, AVGO, PANW, CRWD, DELL, SNAP, MARA, RKLB, IREN, CIFR, APLD, NBIS), 260 symbol-days, IEX 1m bars. Medians per 30 minutes: share of the day's volume, and 1m bar range compared with that symbol-day's average.

| ET | AZ | Volume share | Range vs day |
|---|---|---|---|
| 09:30 | 07:30 | 13.9% | 2.79x |
| 10:00 | 08:00 | 10.1% | 1.64x |
| 10:30 | 08:30 | 8.5% | 1.32x |
| 11:00 | 09:00 | 6.5% | 1.00x |
| 11:30 | 09:30 | 5.6% | 0.81x |
| 12:00 | 10:00 | 4.9% | 0.70x |
| 12:30 | 10:30 | 4.5% | 0.64x |
| 13:00 | 11:00 | 3.6% | 0.51x |
| 13:30 | 11:30 | 4.0% | 0.50x |
| 14:00 | 12:00 | 4.3% | 0.50x |
| 14:30 | 12:30 | 4.5% | 0.53x |
| 15:00 | 13:00 | 5.5% | 0.60x |
| 15:30 | 13:30 | 17.3% | 0.94x |

The profile decays smoothly (no step). The volume and range trough is **13:00–14:30 ET**, which is exactly where the plan placed the "afternoon breakout". The volume surge starts at **15:00–15:30 ET**, which fits the overnight window.

**2. When new names first get flagged** (scan log, the 5 sessions whose log starts by about 10:10 ET: 11-17, 11-18, 11-19, 11-20, 11-30; each symbol counted once, at its first flag of the session):

| ET | New first flags | Of which a 5m scan (1/2A/2B/PIV) |
|---|---|---|
| 09:30 | 197 (includes the start-up flood) | 129 |
| 10:00 | 71 | 30 |
| 10:30 | 20 | 16 |
| 11:00 | 21 | 17 |
| 11:30 | 14 | 13 |
| 12:00 | 18 | 14 |
| 12:30 | 41 | 39 |
| 13:00 | 47 | 45 |
| 13:30 | 50 | 50 |
| 14:00 | 39 | 37 |
| 14:30 | 29 | 29 |
| 15:00 | 33 | 33 |
| 15:30 | 87 | 86 |

Discovery ends about 10:30 ET, not 11:00. A dry spell runs 10:30–12:30 ET. A second wave of new names, almost all from 5m scans, starts at 12:30 ET.

**3. Signals by time** (the 166 logged entry-conditions-met signals; 11 READY, 155 withheld):
- 9 of the 11 READY fall between 10:30 and 12:00 ET.
- 113 of the 155 withheld fall between 12:30 and 14:00 ET.
- The 1m ATR as % of price is flat from 10:30 on (0.11–0.14%). What changes is the **distance from VWAP**: the READY population sits 0.16–0.25% from VWAP, the afternoon withheld ones 1.2–2.0%. That is partly the VWAP lag in trending stocks (VWAP is a running session average) and partly who signals: READY were index ETFs and large caps (SPY, QQQ, TSM, NOK, BKLN); the withheld ones are movers.

**What the data supports (ET / AZ standard time):**

| Phase | ET | AZ | Evidence |
|---|---|---|---|
| Opening discovery | 09:30–10:30 | 07:30–08:30 | Volume ≥ 8.5% per half hour, range ≥ 1.3x; 268 new first flags; discovery then drops off. |
| Entry window | 10:30–12:30 | 08:30–10:30 | New flags dry up; 9 of 11 READY; range 1.3x down to 0.64x. Morning leaders pull back to VWAP here. |
| Thin afternoon wave | 12:30–15:00 | 10:30–13:00 | New 5m-scan names appear (40–50 per half hour) but volume is at its trough and the block withholds nearly everything. A different kind of setup, not a breakout window. |
| Overnight window | 15:00–16:00 | 13:00–14:00 | Volume surge; the existing Boring Overnight buy window. |

**Compared with the current clock (11:00 / 13:00 / 15:00 ET):** the data points to moving the first breakpoint to **10:30** and the second to **12:30**; 15:00 is confirmed. Both are 30 minutes away from the guess, so the effect is modest. Leaders would then be collected 09:30–10:30 and measured from 10:30.

**Limits (this is moderate evidence, not proof):**
- The profile uses 13 mostly large, liquid names; small caps may differ.
- The "new flags" table has 5 sessions, the signal table 3. Both come from a short, mostly rising period.
- The scan log starts at MCC start-up each day, so the first bucket includes a one-off flood.
- Not analysed: day type. Early-close days (the data excludes 11-27) compress the whole clock (since 2026-12-02 the clock puts the Overnight window in the final regular hour on early closes and marks holidays CLOSED; that rule is not measured); FOMC/CPI days (in `macro-events.json`) likely shift the profile; Monday/Friday effects are unknown. The phase clock ignores holidays and early closes.
- Applied 2026-12-01 after the operator's decision: phases are now 10:30 / 12:30 / 15:00 ET.

## What does not change

- The 2.00 ATR 1M entry block, the 2.25 held exit and the TOS 1M study.
- The five scans' thresholds (docs/Scanners), the 2.a order, the Hot score (display only) and the Red Zone 4 selection.
- IEX for live data. Missing bars are reported as DATA?, never filled.

## Open questions

- Should the 20-leader cap or the "flagged in the opening drive" rule change? For example, require a 5m scan pass, not D alone. Decide after a few sessions of the list.
- Should a leader that is BACK IN RANGE but below its 5m EMA20 be shown differently? Data not found in sources yet.
