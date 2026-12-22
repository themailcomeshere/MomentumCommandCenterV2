# MCC Operator Guide — daily use

**Updated:** 2026-11-16 (code head `703bf03`). This is the single page for using MCC day to day. Step numbers match the blue badges on the Dashboard. The detailed map is in [MCC-Workflow-Steps.md](Engineering/MCC-Workflow-Steps.md).

**Times are Arizona time.** In **standard time** (early November to mid-March, now) the regular session is **07:30–14:00 AZ**. In **daylight time** subtract one hour from every time below (06:30–13:00 AZ).

**Golden rules:**
- MCC never places orders. You act in Schwab/Thinkorswim.
- READY is decision support. **BORING OVERNIGHT** READY stays **shadow** (logged, no sound) until you've reviewed 10 sessions. For INTRADAY MOMENTUM see the observe-only rule in section A (approved 2026-12-04).
- **Thin stocks in the final hour (2026-12-02):** BORING OVERNIGHT READY needs fresh **Daily** data only. A stock with no recent IEX 1M/5M bar (thin trading) used to show **DATA?**; it now shows a "thin IEX" note. A fresh 1M SELL still blocks. Catalyst sign-off and a trade in the last 2 minutes for the sell limit are still required.
- **Qualification-blocked stocks leave the Top 4 (2026-12-02), BORING OVERNIGHT:** once a READY check shows a stock's QUALIFICATION gate BLOCKED or WATCH (for example "overnight move 3%+, too hot", or "Price is not above the 20-day SMA"), it leaves the Boring Top 4, the next-highest takes its place and a note says so. It returns on the first re-check that no longer shows it BLOCKED. Saved in this browser only.
- **Similar past nights (2026-12-02), BORING OVERNIGHT step 4:** each READY card has a research line under the History line: how past nights with the same previous-overnight-move band and the same history-gate state turned out (nights, win rate, mean with a 95% range, median, all-night baseline). It is history, not a forecast; in the 2026-12-02 data it sits close to the all-night average. It needs a History export on disk.
- **READY watcher (2026-12-03), no Dashboard needed:** while MCC runs, it checks up to 60 flagged 2.a symbols about once a minute during the regular session (07:30-14:00 AZ, standard time) and, on a new **EXECUTION READY**, beeps and says the ticker on this computer. See INTRADAY MOMENTUM, panel 2.a, **READY watcher**: status, today's alerts, **Test alert sound**. The newest alert also shows in INTRADAY MOMENTUM, panel 4 **Red Zone**, in the line directly above the cards (2026-12-04): bold green **READY WATCHER: <ticker>** for 2 minutes, then grey **Last READY watcher alert**. The time is when the alert fired, not a promise the stock is still READY, and the stock may have no Red Zone card. The computer must be awake with sound on. A READY lasts about two 1-minute bars: confirm in Thinkorswim before acting. Not an order.
- **HOT · EXTENDED alert (2026-12-07), not READY:** when every EXECUTION READY condition passes except the 2.00 ATR extension block AND the stock's 2.a **Hot** score is 70 or higher (the HOT band; setting `MarketData:ReadyWatch:HotExtended:MinHot`, off with `...HotExtended:Enabled=false`), the READY watcher beeps with falling tones and says "Hot but extended. Your call." and the ticker. INTRADAY MOMENTUM, panel **4 Red Zone**: an amber bold line above the READY watcher line names it for 2 minutes, then goes grey; panel **2.a**, **READY watcher** lists today's alerts under **HOT · EXTENDED alerts today**; **After-alert prices** and **Day's Winners** report them separately. It does NOT change EXECUTION READY, so READY, the Thinkorswim parity and the observe-only session count are unchanged. Only symbols the 2.a scan flagged are watched. Awareness only: the decision to act is yours; confirm in Thinkorswim.
- **End of Day: Day's Winners (2026-12-07):** INTRADAY MOMENTUM, panel **2.a**, open **End of Day: Day's Winners vs MCC**, pick the **Date**, click **Check Day's Winners**. It ranks the day's biggest gainers (Alpaca's top-50 gainers list, saved every 30 seconds in the regular session) by peak percent and shows how far MCC got with each: **READY alert**, **Extended, READY withheld**, **Assessed, never READY** (the **States seen** column says why, for example INSUFFICIENT_HISTORY or STALE_MARKET_DATA), **Flagged, not assessed**, **Scanned, not flagged**, or **Not scanned**. Warrants, rights, and units are set aside by symbol pattern and named under the table. It reads MCC's own logs (no provider request), works for any past date with saved data, and shows today as provisional until the close. History only: not a signal. Alpaca's list is consolidated (SIP-based) while MCC assesses IEX, so the READY-to-peak figure is approximate.
- **Pre-market gap watch (2026-12-02), automatic:** while MCC is running, it checks every 5 minutes on weekdays from 02:00 to 07:30 AZ (standard time) for symbols 20% or more from the prior close, with the newest headline, and logs each new one once a day (`%LOCALAPPDATA%\MomentumCommandCenterV2\premarket-gap-log.jsonl`). Nothing to click. Read it later in INTRADAY MOMENTUM, panel 2.a, **Pre-market gap watch** (the title shows how many were logged today); **Check gaps now** still runs a live check. Detection only: not a signal, not READY. IEX shows few pre-market trades, so confirm in Thinkorswim; excluded symbols are skipped. MCC must be running; it does not wake the computer.
- **Block log (2026-12-02):** every Top 4 block or lift, including your own marks, is also saved by MCC in `%LOCALAPPDATA%\MomentumCommandCenterV2\operator-block-log.jsonl` (time, symbol, buy date, kind, source, reason). The Top 4 itself still uses this browser's copy. Restart MCC once after updating so the log starts.
- **Mark catalyst negative (2026-12-02), BORING OVERNIGHT:** every READY card (step 4 READY check) has a **Mark catalyst negative** form under the article labels. Pick the reason, write 40+ characters of facts, click **Mark negative and block**. The symbol leaves the Boring Top 4 for that buy day, the next-highest takes its place, and a note says so. **Lift block** on the card undoes it. It is saved in this browser only and never creates READY. A price drop alone is not a catalyst.
- Missing data shows as DATA?, never as a pass.

---

## Start and stop (from `D:\source\repos\MomentumCommandCenterV2`, PowerShell)

| When | Command |
|---|---|
| After Claude pushes changes (stop first, the build is locked while MCC runs) | `.\scripts\MCC.ps1 stop` then `.\scripts\Get-Latest-And-Test.ps1` (note the SHA and test count) |
| Start | `.\scripts\MCC.ps1 start`, then about 15 s later `.\scripts\MCC.ps1 warmup` |
| Open | `http://localhost:53360/`, then **Ctrl+F5** after any update |
| Status / stop | `.\scripts\MCC.ps1 status` · `.\scripts\MCC.ps1 stop` |
| Backup (MCC stopped) | `.\scripts\Backup-MccData.ps1` (goes to `D:\source\repos\MCC-Backups`) |

**Header (one slim row, pinned at the top):**
- title, **Morning Command Brief**, **History export**, the market clock;
- **Market chip:**
  - **▲ RISK-ON** (green): SPY and QQQ both trade above VWAP with EMA9 above EMA20.
  - **▼ RISK-OFF** (red): both are below VWAP with EMA9 below EMA20.
  - **◆ MIXED** (amber): anything in between.
  - **· closed** outside the regular session.
  - **· DATA?** when the data is stale.
  - Hover over the chip to see the inputs. It is awareness only, not a signal.
- **⚑ event flag** (shown only when one applies):
  - CPI, FOMC or the Jobs report **today** (red) or **next session** (amber; an overnight hold is exposed to it).
  - Times are shown in Arizona time;
- in BORING OVERNIGHT, one buy-window countdown: Buy window in → Buy window · closes in → Late window (LMT EXT) · ends in → CLOSED;
- **SYSTEM READINESS** (click to drop down the details).

Switch workspaces with the left **WORKSPACE** toggle: **INTRADAY MOMENTUM** or **BORING OVERNIGHT**. Each workspace shows only its own panels and step numbers.

---

## A. INTRADAY MOMENTUM (regular hours, 07:30–14:00 AZ)

**Before the open (about 07:15 AZ):**
1. Start MCC (above). Open the Dashboard and set WORKSPACE = **INTRADAY MOMENTUM**.
2. **Morning Command Brief** (button in the header): optional market lay of the land in a pop-up. It is awareness only; MCC's decisions do not use it.

**From 07:35 AZ (first completed 5-minute bar):**

3. **2.a Automatic momentum scan:**
   - The status line should read `COMPLETED`; it runs every 2 minutes, or click **Scan now**.
   - Check **Sources, feeds and limits** for any FAILED source.
   - The table shows symbols passing your scans 1 / 2A / 2B / PIV / D. Hover a ✓ / · / ? chip for the conditions.
   - Order: scans passed, then **From open** (% move since today's open). A **CHASE** row (red tag, dimmed) ranks last: **GAP_FADING** = up 10%+ on the day but below today's open (the move happened before the open, like SLS on 2026-11-17); **OFF_HIGH** = 10%+ below today's high.
   - **Hot** column (added 2026-11-30): a provisional 0–100 "how exciting" score, **🔥 Hot 70+** (orange), **Hot 40–69** (yellow, WARM), **Hot under 40** (blue, COOL), **Hot DATA?** (fewer than two inputs known). Hover the chip to see its four inputs: 5m RVOL (IEX, approximate), % move from the open, % change, and day volume. An unknown input shows DATA? and is left out, not counted as zero. **It is shown only:** it does not change the 2.a order, which 4 go to the Red Zone, or any state. It also ignores CHASE: a stock up 200% and fading can still read Hot 75, so read it with the CHASE tag. Each Red Zone card shows the same chip next to its rank (DATA? when the symbol is not in the latest 2.a scan, for example from a TOS import).
   - **Feed Red Zone** is ON by default (since 2026-12-22), so the top 4 go to the Red Zone on their own. Click it to turn it off; a TOS CSV import also turns it off until you click it again.
   - **Phase line (added 2026-12-01)**, under the status line:
     - **OPENING DRIVE** 07:30–08:30 AZ (fresh movers);
     - **MIDDAY PULLBACK** 08:30–10:30 AZ (leaders back near VWAP);
     - **THIN AFTERNOON** 10:30–13:00 AZ (lowest volume; the entry block withholds most);
     - **OVERNIGHT WINDOW** 13:00–14:00 AZ (switch to BORING OVERNIGHT).

     On an exchange holiday the phase is CLOSED all day. On an early-close day (13:00 ET close: day after Thanksgiving, Dec 24, Jul 3) the **OVERNIGHT WINDOW** is the final regular hour (10:00–11:00 AZ in standard time) and the earlier phases are clipped to it, so there is no THIN AFTERNOON (added 2026-12-02; the early-close rule is taken from the Boring Overnight buy window, not measured). These are standard-time AZ hours; in daylight time (March–November) subtract one hour. The breakpoints are a hypothesis. Plan: `docs/Engineering/Intraday-Phase-Plan-20261201.md`.
   - **Morning leaders (added 2026-12-01)**, the drop-down under the phase line:
     - **What it lists:** up to 20 stocks 2.a flagged in the opening drive, biggest % move from the open first. MCC keeps scanning them all day; they carry the **LEADER** tag in the table.
     - **Distance (ATR):** from 08:30 AZ (standard time), each one's 1m distance from VWAP in ATR. This is the same measure as the 2.00 EXECUTION READY entry block.
     - **Distance (Daily ATR):** the same distance in Daily ATR (14 completed sessions before today). It stays level through the day, while the 1m ATR shrinks at midday. For reference only: no threshold is decided, and the status and the 2.00 block still use the 1m distance. DATA? (shown as —) when fewer than 15 completed Daily sessions exist.
     - **Statuses:** **BACK IN RANGE** (green) = above VWAP and under 2.00. **EXTENDED** = 2.00 or more (READY would be withheld). **BELOW VWAP**. **DATA?** = no recent IEX 1m bar; hover the chip for the reason.
     - **Extended stocks (2026-12-02), INTRADAY MOMENTUM, Red Zone in Automatic mode:** two levels. At **2.00 ATR or more above VWAP** on 1M (the READY entry block; TOS shows CANDIDATE BLOCKED: EXTENSION DANGER) the card shows **EXTENDED · WAIT FOR PULLBACK** (grey, no PREPARE alert) but keeps its Red Zone slot. At **4.00 ATR or more** the stock also leaves the Red Zone, the next candidate takes its slot, and a note under the Red Zone status line lists it: "HOT BUT EXTENDED, not in the Red Zone: IRWD (Hot 88, 8.45 ATR)". It is re-checked every 15 seconds and returns when it is back under **3.50 ATR**. Held stocks, pinned symbols and **Mode: Manual** are never removed. When a stock newly goes over 4.00 ATR and **Sound alerts: ON** (click **Enable sound alerts** after each page load), MCC plays a falling four-note tone; it stays silent for the first 20 seconds after a page load. The 2.00 line is the TOS study's value, not a measured edge; the 4.00 removal line is a judgement for the obvious cases, also not measured.
     - **Phase-aware button (added 2026-12-01; default ON since 2026-12-22),** next to **Feed Red Zone**:
       - **What it does:** with **Feed Red Zone: ON** and **Phase-aware: ON**, from 08:30 to 13:00 AZ (standard time) the BACK IN RANGE leaders take the first Red Zone places, even if no scan flags them right then. Their normal 5M/1M card assessment still decides the state. Outside those hours, or with either button OFF, the Red Zone keeps the plain 2.a order.
       - **Unproven:** keep it OFF unless you want to try it. The 2026-12-01 replay found BACK IN RANGE leaders did about as well as EXTENDED ones.
       - **EXECUTION READY** still moves to #1 on top of this.
     - **How to use it:** a BACK IN RANGE leader is worth watching in the Red Zone and on TOS 1M. It is not a buy signal, and it never feeds the Red Zone on its own.
   - **Add one symbol from a TOS alert (added 2026-11-30):** when your TOS scanner D (MARKET MOVERS / DISCOVERY) alert names a new stock, type its ticker in **Add a symbol (TOS alert)** (above the 2.a status line) and click **Add to scan** (or press Enter). MCC scans it at once (10–30 seconds) and every 2 minutes for the rest of today.
     - The line under the box says **FLAGGED by MCC** (it passed one of MCC's five scans) or **not flagged yet** with the reason (no scan passes, no fresh 5m bar, price outside $3–$501, or on your Exclusions list).
     - Flagged: it ranks in the table like any other row (tag ADDED) and can reach the Red Zone through **Feed Red Zone**. Not flagged: it shows dimmed at the bottom of the table with "· added"; hover for the reason.
     - Its **Day vol** is DATA? unless Alpaca's most-active or gainer lists include it, so scans that need day volume may show **?**.
     - Click its yellow chip (for example **ABCD ×**) to remove it. The list starts empty each trading day.
     - To put a stock straight into the Red Zone instead, use **4.2 Add a symbol → Pin to Red Zone**.
   - **Automatic adds from TOS alert emails (added 2026-11-30, needs the one-time setup in "TOS alert email bridge" below):** MCC checks the alert mailbox every 45 s and adds each ticker it finds in today's scan D alert emails, exactly as if you had typed it in the box. Those chips show **✉** and are blue (for example **✉ ABCD ×**).
     - The line under the box reads **TOS alert email: ON · checked … · last alert …: added ABCD**. **OFF** = not set up. **ERROR** = the mailbox login failed. **NO SYMBOL FOUND in "…"** = MCC could not read a ticker from that email; send that subject line to Claude.
     - **Which tickers get in (operator decision 2026-11-30, "skip known, keep newest"):** scanner D sends 14–50 new tickers per email, so MCC skips any ticker its own scan already fetches 5m bars for ("already scanned by MCC"). When all 25 places are full, a new email ticker replaces the oldest email ticker that MCC has already scanned at least once and did **not** flag; only if every one of those was flagged does the oldest flagged one go. A ticker MCC has not scanned yet is never replaced by another email ticker ("not added: all 25 places hold tickers MCC has not scanned yet"). Tickers you type are never replaced; a typed ticker replaces the oldest email ticker when the list is full.
     - **Check email now** (next to that line, shown only once set up) checks at once.
     - Emails from earlier days are marked read and ignored. MCC marks every email it reads as read.
4. **Optional: 2.b Import TOS CSV** (bar below 2.a, tagged **OPTIONAL**; operator decision 2026-12-01). INTRADAY MOMENTUM does not need an import: 2.a, the TOS alert emails and **Feed Red Zone** fill the Red Zone on their own. Import only when you want to:
   - record the side-by-side comparison with 2.a (export the TOS Watchlist after your scans; once per session is enough; target 5 sessions); or
   - fill the Red Zone from your own TOS list. The import takes over the Red Zone; click **Feed Red Zone** again to switch back.
   - BORING OVERNIGHT is different: its step **1 Import TOS CSV** is required.
5. **Exclusions** (INTRADAY MOMENTUM: left-dock button, the number = excluded symbols): opens the list in a pop-up; add a symbol you never want suggested.
   - **Catalysts** (left-dock button below it, in both workspaces): the list of pending binary events, such as trial readouts or FDA decisions.
   - **Earnings** (left-dock button below Catalysts, in both workspaces): this week's reports from the Nasdaq calendar, Monday to Friday with today highlighted; companies of $40B+ plus your symbols (imported scan, READY Symbols box, Red Zone cards), each tagged **before open** / **after close** / **time n/a**. The badge counts your symbols reporting this week. **‹ Prev / This week / Next ›** move between weeks; **Show every company** lists all reports. A report between the buy-day close and the sell-day open **BLOCKS** Boring Overnight READY (gate EARNINGS).
     - Add the symbol, the event, and the expected window as the source states it.
     - Listed symbols show **⚑ Binary catalyst pending** on Red Zone cards and can never reach READY in BORING OVERNIGHT.
     - Click **Remove (readout public)** once the result is out.
6. **4 Red Zone:**
   - Sound is **ON by default** (2026-12-03). If the button reads **Sound alerts: ON (click page to unlock)**, click anywhere on the page once (the browser blocks sound until then); it then reads **Sound alerts: ON**. Turning it off with that button is remembered in this browser. The sounds (updated 2026-12-01):
     - **EXECUTION READY:** a rising two-note chime, played twice, when a card turns EXECUTION READY. This also fires after STALE/DATA? and when a stock arrives in the Red Zone already READY. A READY that only flickers through STALE does not repeat within 5 minutes.
     - **🔥 Hot 70+:** three quick rising notes when a Red Zone card's Hot score reaches 70 or more. It sounds again only after the stock drops back to WARM or COOL; Hot DATA? does not re-arm it.
     - **New stock in the Red Zone:** a soft low two-note tone (was the same chime as EXECUTION READY until 2026-12-01).
     - **PREPARE TO BUY** one soft tone; **RUNNER WANING / PREPARE TO SELL** a falling pair; **SELL / GET OUT** a low buzz.
     - For the first 30 seconds after the page loads, MCC only notes what is already true, so opening the Dashboard does not set off every READY or HOT card at once. Each sound is also listed in the **State changes** line with its AZ time.
   - Each card's banner colour is its state:
     - **WAIT** grey;
     - **PREPARE TO BUY** yellow;
     - **EXECUTION READY** solid green;
     - **RUNNER** green outline;
     - **RUNNER WANING / PREPARE TO SELL** yellow;
     - **SELL / GET OUT** solid red;
     - **DATA?** dashed.
   - **4.1 Rank quality pool · top 50**: a live quality ranking of the imported list. It opens in a box above the 4 Red Zone cards (it does not change the cards). Click **↓ Back to the Red Zone 4 (hide ranking)** (top or bottom of the list) to fold it and jump to the cards; click the yellow **4.1 Quality ranking · … click to show** line to open it again (added 2026-11-30).
   - **4.2 Add a symbol → Pin to Red Zone**: keep a symbol on screen.
   - Each card's gate line reads **5M Permission: YES (TOS latch since h:mm AZ)** or **NO · reason**. This is the same latch as your TOS 5m study: once granted, it stays YES through a pullback until 2 bars close below VWAP with EMA9 under EMA20. The **V2 5M score n/6** above it is alignment only.
   - **Mode: Automatic / Manual**: switch between the automatic top 4 and your pins.
   - **EXECUTION READY moves to #1 (operator decision 2026-12-01):** when a card turns EXECUTION READY it moves to the first place and the other cards shift down in their list order (2.a, import or pin order). With two READY cards, the one that turned READY first stays on top. When it leaves READY (including STALE/DATA?), it returns to its list place. Hover the **#n** pill for its list order. Only the four cards shown move; a READY stock ranked below 4th in 2.a is not pulled in. Display order only.
7. **5 Focused symbol:** click a card to load its chart, classification, decision explanation and 5M→1M handoff.
8. **6 Act in Schwab/TOS:**
   - **EXECUTION READY** → limit buy.
   - After you buy, click **Mark holding** on the card. Sell-side states then appear:
     - **RUNNER WANING / PREPARE TO SELL** → plan your limit sell;
     - **SELL / GET OUT** → sell.
   - Click the button again after you sell (or **Clear** on its Position watch tile).
   - **Position watch** (top of Main Chart, INTRADAY MOMENTUM): one gold tile per held stock with its state, last price, data age, **Focus** and **Clear**. Held Red Zone cards and a held Main Chart symbol get a gold outline.
   - When IEX has had no trade in the last 2 minutes but the 5M bar is fresh, a held stock shows a **5M ONLY** state instead of STALE: **HOLDING · 5M TREND INTACT** (permission YES), **HOLDING · 5M PERMISSION LOST** (plan your sell) or **HOLDING · 5M STRUCTURE BROKEN** (2 bars below VWAP with EMA9 < EMA20; plan your exit). The line says how long IEX has been quiet; check TOS 1M.

**EXECUTION READY is a 2-bar event (INTRADAY MOMENTUM, 4 Red Zone; added 2026-11-25):** as on the Thinkorswim 1M chart, EXECUTION READY needs a new 1M trigger (breakout, VWAP/EMA9 reclaim or retest, in-trend, continuation or confirmation candle) and lasts at most 2 bars. A stock whose conditions still pass after that shows **PREPARE TO BUY · WAIT FOR 1M TRIGGER** until the next trigger. Sell states and **HOLDING** cards are not affected. The Signal log reason for these lines starts "Entry conditions met, but no 1M execution window".

**Opening hold (INTRADAY MOMENTUM, 4 Red Zone header; added 2026-11-21):** for the first minutes after the 09:30 ET open, MCC shows a stock that meets every entry condition as **PREPARE TO BUY · OPENING HOLD** instead of EXECUTION READY. Like the Thinkorswim study, the hold goes by the 1M bar start (2026-12-04): with 15 minutes the 07:44 AZ bar is still held after 07:45, and the first possible EXECUTION READY is the 07:45 bar once it completes (about 07:46 AZ, standard time). Sell states and **HOLDING** cards are never held. Boring Overnight does not use it; the bar is hidden there.
1. WORKSPACE = **INTRADAY MOMENTUM**. In **4 Red Zone**, the **Opening hold** bar sits under the Red Zone heading, above **Add a symbol**.
2. Optional: change the **Opening hold** dropdown (**Off / 15 / 30 / 45 / 60 / 90 / 120 min**; default 15, see [Opening-Hold-Evidence-20261121.md](Research/Opening-Hold-Evidence-20261121.md)). The choice is saved on the API computer (`%LOCALAPPDATA%\MomentumCommandCenterV2\intraday-settings.json`), survives a restart, and the Red Zone refreshes at once.
3. Read the status text beside it. With 15 min in standard time: before the open it reads "today 7:30 AM–7:45 AM AZ (9:30 AM–9:45 AM ET)"; during the hold "ACTIVE · new entries held until 7:45 AM AZ · 9m 30s left" (yellow border); afterwards "ended 7:45 AM AZ". In daylight time the open is 06:30 AZ, so a 15-minute hold ends at 06:45 AZ.
4. Optional: in the **Signal log** (left dock), withheld entries are PREPARE TO BUY lines whose reason starts **OPENING HOLD**. They are kept so we can later check whether the hold helped.
5. Thinkorswim 1M study **V14.4.12** (once installed, [Chart-Study-MCC-Parity-20261122.md](Engineering/Chart-Study-MCC-Parity-20261122.md)) applies the same 15-minute hold: its 1M STATE label reads **PREPARE - OPENING HOLD** and no EXECUTION READY or AGG. BUY bubble appears before 07:45 AZ (standard time). Its input `openingEntryHoldMinutes` is separate from the MCC dropdown: if you change one, change the other.

**End of day (both MCC and the TOS studies V4.1.8 / V14.4.12, decided 2026-11-22):** **EOD: GET OUT** starts at **15:55 ET** — **13:55 AZ in standard time**, 12:55 AZ in daylight time. From then on, 5M permission is NO and no new entry is signalled for the rest of the Eastern day, including after-hours. For Boring Overnight this EOD is a note only; the TOS 1M label **OVERNIGHT BUY WINDOW** (final regular hour, 13:00–14:00 AZ in standard time) reads **DATA? - CHECK MCC READY**, or **1M SELL - NO HOLD** in red. The READY decision itself is in BORING OVERNIGHT → **4 READY check**.

**Thin data:** a card's freshness line showing **1M data x/15 min THIN** means fewer than 80% of the last 15 minutes had an IEX trade. MCC then shows **PREPARE TO BUY** instead of EXECUTION READY, because its 1-minute picture rests on a few prints; check TOS 1M. Sell signals are not affected.

**Audit a signal:** click **Signal log** in the left dock (either workspace; the badge counts today's EXECUTION READY lines). Pick the **Date (Eastern)**, type a **Symbol** or leave it blank, and untick **Signals only** to also see WAIT and data-only changes; hover a row for the reason. The **Quality** column shows the grade at that moment.

**DAY % CHANGE tile (INTRADAY MOMENTUM, Main Chart metric row):** latest 1M close vs the prior session's Daily close (delayed SIP; a fallback feed is labelled), green up / red down; the small line shows both prices, the 1M bar time in AZ and the prior session date. "(extended hours)" marks a pre/post-market 1M bar. DATA? when either price is missing. The metric row is hidden in BORING OVERNIGHT.

**Hot or boring? (INTRADAY MOMENTUM):** when a no-position card or the Main Chart shows EXECUTION READY, MCC adds a grade: **QUALITY HIGH** (hot: 5M RVOL 2.5x+, momentum and range OK), **QUALITY MODERATE** (RVOL 1.5–2.5x), **QUALITY LOW** (ready but not exciting: RVOL under 1.5x, 1M momentum not confirmed, or the last 30 1M bars span under 1 ATR) or **EXTENDED** (late: 1.5+ ATR extended or a prior high within 0.5 ATR). The reason follows the step hint on the card. The grade is provisional and never changes EXECUTION READY; held stocks show the holder state instead. The same data is at `http://localhost:53360/api/market-data/signal-log?symbol=MWH` (add `&date=YYYY-MM-DD`). It lists every state change MCC showed for that symbol, with the time, price, coverage and reason. Only symbols the Dashboard was assessing are logged.

**Keep TOS open beside MCC:**
- MCC's 1M/5M states aren't yet proven to match your installed TOS studies (To-Do §5).
- MCC's live data is IEX, a partial feed, so volume figures differ from TOS.

---

### Intraday observe-only period (approved 2026-12-04; in effect now)

1. **No buying** from an INTRADAY MOMENTUM **EXECUTION READY**, whether it comes from a Red Zone card, the READY watcher, or the Signal log.
2. **Length:** no buying from today (2026-12-04) on; at least 10 counted sessions, starting 2026-12-07. 2026-12-04 does not count because the opening-hold rule changed during that session.
3. **A session counts** when MCC ran with the READY watcher on from 07:30 to 14:00 AZ (standard time).
4. **Rule changes restart the count:** any change to what makes EXECUTION READY starts again at session 1. Display and sound changes do not.
5. **Optional each session:** compare one alert with the Thinkorswim 1-minute chart and tell Claude whether they matched.
6. **Review before it ends:** number of alerts, matches and mismatches with Thinkorswim, and what the price did after each alert. For the prices: INTRADAY MOMENTUM, panel **2.a**, open **After-alert prices (observe-only review)** (**Refresh report** re-reads it). A day appears 15 minutes after its close (14:15 AZ in standard time). It measures from the first whole minute after each alert at 5, 15, 30, and 60 minutes and at the close, plus the 60-minute high and low, using IEX bars; a missing minute stays blank. History, not a trade result. Saved in `%LOCALAPPDATA%\MomentumCommandCenterV2eady-watch-outcomes.jsonl`.
7. **It ends only when you say so.** Ten sessions alone do not end it. Since 2026-12-14 there are [six pass criteria](Engineering/Observe-Only-Pass-Criteria-20261214.md), scored under **After-alert prices**; passing them lets you decide, and ends nothing by itself.
8. **HOT · EXTENDED alerts (2026-12-07)** are intraday signals and fall under this same rule (observe only) unless you amend it. Amend it here if you want them treated differently.
9. **Not covered:** exits and positions you already hold. This is a written rule; MCC does not enforce it, and sounds stay on.

## B. BORING OVERNIGHT (buy 13:00–14:00 AZ; late window to 15:00 AZ is observe-only; sell next day)

**About 12:30 AZ (prepare):**
1. Set WORKSPACE = **BORING OVERNIGHT**. In TOS, run your **Overnight scanner** (optionally with the V3 Edge / V3 Boringness / V3 Status columns) and export it to CSV.
2. **1 Import TOS CSV** (bar at the top): choose the export.
3. **2.1 Red Zone (BORING OVERNIGHT · HISTORICAL SHORTLIST):** the top 4 passing:
   - win ≥ 60%;
   - average ≥ 0.10%;
   - median ≥ average;
   - 5D > 20D;
   - today's gap under 3%;
   - above the 20-day SMA.
4. **Exclusions**, **Catalysts** and **Earnings** (BORING OVERNIGHT: left-dock buttons): check that nothing on the shortlist should be excluded or has a pending readout. A ⚑ card is blocked at READY (gate PENDING_BINARY_CATALYST).
5. **2.3 Candidate qualification:** read the **Boring** chips (your Top 4) and the counts row. The one-row heading has **Boring Top 4 / My Top 4**, **Choose My Top 4** (drop-down picker), **Fetch Daily + catalyst** and **ⓘ**.
6. **Optional, closed by default (click to open; MCC remembers):** **All imported rows** (the full table), **2.4 Daily Data Audit**, **2.5 Top 4 evidence**, **2.6 Catalyst review queue and label guide**. None is needed for READY: step 4 fetches its own 20-session history, Daily data and news, and READY cards label articles inline.
7. In **BORING OVERNIGHT · WORKFLOW**, only the four step bubbles and **4 READY check** are open; **3 Single-symbol diagnostics** (3.2–3.7) and **6.2 Thinkorswim Daily OHLC reference** are closed-by-default toggles. **Fetch Daily + catalyst** (2.3 heading) is optional too: every **Check READY now** fetches its own 20-session history, Daily data and news.

**13:00–14:00 AZ (buy window): 4 READY check**

8. **Pick and check:**
   - the **Symbols** box is filled from your active Top 4 group after the import (or click **Use Top 4**); edit it if you want other symbols, then click **Check READY now**;
   - **Catalyst BLOCKED replaces the symbol (2026-12-01):** when a card's catalyst check comes back **BLOCKED**, MCC drops that symbol from the **Boring Top 4** and the next-highest candidate takes its place. A note under the Top 4 list, above the READY cards and in the Red Zone status line reads "CTRI looks like a Top 4, but it is BLOCKED due to today's catalyst(s)" with the reason. The new fourth symbol is put in the **Symbols** box; the next **Check READY now** (or the 2-minute re-check) checks it. Label the article NON_MATERIAL or IRRELEVANT and re-check to lift the block. **My Top 4** is your own list, so it is only noted, not replaced. The block lasts for that buy-session day and is remembered in this browser.
   - **Updating with exclusions (2026-12-02):** adding an exclusion no longer blocks `.\scripts\Get-Latest-And-Test.ps1`. The script sets your `exclusions-watchlist.json` aside, updates, and puts it back (a backup copy goes to your temp folder). If any other file is changed it still stops, and if that file also changed upstream it stops with your file untouched.
   - **Shadow log is automatic:** every **Check READY now** and every 2-minute re-check inside the buy window is logged by MCC with its Day 2 outcome; you never enter anything. A buy session counts toward the 10 needed for live mode once one in-window check is logged. Day 2 outcomes fill in by themselves (2026-12-04): once after MCC starts and after each Day 2 window ends (18:16 AZ in standard time). The BORING OVERNIGHT step **4** section title **Shadow log and Day 2 outcomes** shows the counts and when they were checked; opening it loads the table. **Refresh shadow log** is optional.
   - **Re-check every 2 min during the buy windows** is on by default (MCC remembers if you untick it). It runs only inside the buy windows and skips any card you are typing in, so your notes are never wiped.
9. **Catalyst, on each card:**
   - for every article listed, open it, choose a label, write 40+ characters of facts and click **Save label**;
   - to fix an earlier label, open **Change label · LABEL · headline** under the article list, choose the new label, write the facts and click **Save label** (the newest label counts);
   - then tick the sources you checked and click **Sign off: nothing blocking**. Good news (an upgrade, a target raise) is not blocking: say so in the note.
10. **Read the card label:**
    - **READY (SHADOW — not yet validated)**: every gate passes;
    - **· LIMIT UNTESTED**: the limit is your +0.5% heuristic, not a tested target;
    - **WAITING FOR BUY WINDOW** (blue): outside the buy windows, and the only missing inputs are ones the live session fills (1-minute state, volume, a live trade for the sell limit). Nothing is wrong; check again in the window;
    - **ℹ notes** under the gates (5M permission, 5M structure, **1M extension**) are information only and never stop READY (1M extension: operator decision 2026-11-30, because the 1-minute value swings within minutes on a quiet afternoon);
    - **NOT READY / BLOCKED / DATA?**: read the red or grey gates; the arrows (→) say what to do. **BLOCKED** always shows first (for example negative news you labelled MATERIAL_RISK). **DATA?** now means a real gap (for example missing history).
11. **Act in Schwab:**
    - buy with a limit order;
    - then place the **GTC_EXT limit sell** at the card's limit, re-checked against your actual fill.

**14:00–15:00 AZ (late window): observe only, do not buy** (operator decision 2026-11-17)

12. The card shows **NOW IN LATE WINDOW**. Buy in the final hour (13:00–14:00 AZ) instead.
    - A late READY reads **READY · LATE — OBSERVE ONLY (do not buy)** on an amber card, never plays the sound, and is logged with its Day 2 outcome. The shadow log marks it **LATE (observe only)**.
    - To record a late check anyway, type the after-hours price you see in TOS into **Your after-hours price** and click **Re-check with this price** (the free feed has no after-hours trades). Above the regular close the card shows **WATCH — AFTER-HOURS UP x%**.
    - After about 20 logged late signals, compare their Day 2 outcomes with final-hour signals before deciding whether late READY should become actionable.

**After 14:16 AZ (research, optional, about 5 minutes):**

13. Click **History export** in the Dashboard header (next to Morning Command Brief). It exports 2-year overnight history and weekday statistics for your imported scan to `D:\source\repos\MCC-Data` (about a minute).
    - **Amber:** not run today. **Blue:** running. **Green "History ✓ time":** done today.
    - Hover for the summary. The script `.\scripts\Export-OvernightHistory.ps1` does the same and also counts. Research only.
    - **Old scan (added 2026-11-29):** MCC keeps your last import after a reload. If that scan is not from today (the date at the start of the TOS file name, for example `2026-11-24-WatchListScanner.csv`), step **1** shows ⚠ "This scan is from …" and the button reads **History export · scan is from …**. Run the Overnight scan in Thinkorswim, export it, and import it in step **1** first. Exporting the old scan anyway needs a second click within 10 seconds, and the run is marked as an old scan (amber **History ✓ old scan**), because it adds no new snapshot.
14. V3 parity, until done: open `http://localhost:53360/api/boring-overnight/v3-column?symbol=PRU` and compare with the TOS V3 columns.

**Next day, 05:00–18:00 AZ (GTC_EXT sell window):** the limit order works on its own. The shadow log (**4 READY → Shadow log and Day 2 outcomes**) records whether the limit was touched.

---

## C. Thinkorswim scanners and watchlist columns: what each one is for

| Tool | Still needed? | How to use it |
|---|---|---|
| **TOS Overnight scanner** | **Yes.** MCC has no full-market daily scan (TOS scans about 15,500 stocks) | Show the eight Overnight columns MCC imports: **ON Win %, AVG ON %, Median ON %, 5D ON %, ON Momentum, Current ON %, Above 20 SMA, and Overnight Score**, plus **V3 Edge / V3 Boringness / V3 Status**. Without the eight, the import works but every historical gate is DATA? and Boring Top 4 stays empty (MCC now says so at import and on Fetch). TOS exports whatever column set is showing, so switch the scan results to this set before exporting. Add the **V3 Rank** column and set **Sorted by → Custom Quotes → V3 Rank → Descending**: CANDIDATEs come first, best Boringness on top (300–400 = CANDIDATE, 200s WATCH, 100s BLOCKED). The labelled V3 columns can't be chosen in "Sorted by", because Thinkorswim greys out text-label columns. Export, then use **1 Import TOS CSV** in BORING OVERNIGHT. You don't need to add the symbols to a watchlist. |
| **TOS intraday scans 1, 2A, 2B, Pivot, D** | **For now, as the benchmark.** MCC 2.a runs the same rules automatically on free data | Keep running them until the optional 5-session comparison (step 2.b) shows how much MCC misses. Then decide whether to keep them. |
| **TOS intraday watchlist** | Yes, for charts | Columns, left to right: Symbol, Last, % Change, Volume, **VWAP Dist %**, **5M Trend**, **5M RVOL**, **5M Trigger**, **Ext ATR**. Files and install steps: `docs/Column Formulas/Intraday/README.md`. A candidate row is green across VWAP Dist / Trend 3/3 / RVOL / Trigger with Ext ATR not red. |
| **Scan aggregation** | — | Each **Study** row in a TOS scan has an aggregation button at its right: `D` = daily bars, `5m` = 5-minute bars. All your intraday scans, including Scanner 1, use `5m` (confirmed 2026-11-16). |

**What the history says (2026-11-16):**
- When your scanner's rules fired over the past 2 years, the next night won about **53%**, not the 60–80% the 20-night columns show.
- Treat each pick as a small edge, not a near-certainty.
- Details: [Overnight-History-Findings-20261116.md](Research/Overnight-History-Findings-20261116.md).

## TOS alert email bridge (one-time setup, added 2026-11-30)

What it does: TOS emails you when scanner D (MARKET MOVERS / DISCOVERY) gains a stock. MCC reads that mailbox and adds the ticker to today's 2.a scan (INTRADAY MOMENTUM). It only adds symbols to the scan. It never places an order and never pins the Red Zone.

1. **Make a mailbox only for TOS alerts** (recommended: a new Gmail account). MCC marks every unread email in it as read, so do not use your personal inbox.
2. **Gmail app password:** in that Google account, turn on **2-Step Verification**, then open **App passwords** (`myaccount.google.com/apppasswords`) and create one named `MCC`. Copy the 16-letter password. Your normal Gmail password will not work over IMAP.
3. **Thinkorswim (desktop):**
   1. **Setup** (top right) → **Application Settings** → **Notifications**: put the new Gmail address in the email field and save.
   2. **Scan** tab → open **D - MARKET MOVERS / DISCOVERY** → the scan menu (☰ at the right of the results) → **Alert when scan results change** → choose **Symbols added** and tick the email notification. Save.
4. **Give MCC the login** (PowerShell, from any folder; run the lines one at a time; the password prompt keeps it out of your command history):

   ```powershell
   [Environment]::SetEnvironmentVariable("MarketData__TosAlertEmail__Username", "the-new-address@gmail.com", "User")
   ```
   ```powershell
   $p = Read-Host "Gmail app password"; [Environment]::SetEnvironmentVariable("MarketData__TosAlertEmail__Password", $p.Replace(" ", ""), "User"); Remove-Variable p
   ```
   ```powershell
   [Environment]::SetEnvironmentVariable("MarketData__TosAlertEmail__Enabled", "true", "User")
   ```
   Change the address in the first line to yours. The defaults are Gmail IMAP (`imap.gmail.com`, port 993), folder INBOX, and checks every 45 s. To turn it off later, set `Enabled` to `false`.
5. **Restart MCC** from `D:\source\repos\MomentumCommandCenterV2` (any PowerShell window, including the Claude app's terminal): `.\scripts\MCC.ps1 stop`, `.\scripts\Get-Latest-And-Test.ps1`, `.\scripts\MCC.ps1 start`. MCC reads these settings only when it starts; `MCC.ps1 start` reads them fresh from Windows (since `MCC.ps1` of 2026-11-30), so you do not need to close any window.
6. **Check it (WORKSPACE = INTRADAY MOMENTUM, panel 2.a):** the line under **Add a symbol (TOS alert)** reads **TOS alert email: ON · checked …**. If it reads **ERROR**, the address or the app password is wrong; repeat step 4 and 5.
7. **First real alert:** when the next scan D alert email arrives, the line shows **added XYZ** and a blue **✉ XYZ ×** chip appears. If it shows **NO SYMBOL FOUND in "…"**, copy that email's subject and body text to Claude so the ticker pattern can be fixed. Until a real alert email has been checked, the ticker patterns are provisional.

## Weekly

- Back up: `MCC.ps1 stop`, then `Backup-MccData.ps1`.
- Label a catalyst batch (To-Do §7).
- Review the shadow log, and the 2.a vs TOS comparison line (5 sessions).
