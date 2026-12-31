# Momentum Command Center V2 — Claude rules

Decision-support trading dashboard: ASP.NET Core API (`src/`), vanilla JS Dashboard (`frontend/index.html`), xUnit tests (`tests/`), Thinkorswim studies. Order submission is NOT IMPLEMENTED and must stay that way.

## Primary rules (always apply)

@docs/rules/primaryRules.md

## Task-specific rules — read before working in that area

- C# / API / Application / Infrastructure: `docs/rules/aspCoreBestPracticesAndCodingStandards.md`
- Dashboard HTML / CSS / JavaScript: `docs/rules/htmlTailwindCssVanillaJavascriptCodingRules.md` (and `docs/rules/jqueryBestPractices.md` only where jQuery is already used)
- ThinkScript studies: `docs/rules/thinkscript.md`

## Git

- ALWAYS work on `feature/opportunity-quality-classification`. NEVER commit to or modify `master`.
- Commit and Push every time.
- NEVER reset, discard or overwrite the user's local changes.
- When an operator commit undoes something the operator asked for (for example a reverted file from a stale editor buffer), do not quietly keep it or quietly re-apply it. Name the commit and what it undid at the top of the reply, and ask with a yes/no button whether to re-apply. Added 2026-11-16 after `528aa1d` reverted the Exclusions dock button and the operator did not know.

## Build and test

- Operator verification: `.\scripts\Get-Latest-And-Test.ps1` from the repository root (Release build + full tests; reports the exact source SHA).
- NEVER commit `frontend/app.js` without running the browser parse check (`docs/rules/htmlTailwindCssVanillaJavascriptCodingRules.md`) on the final file in the same step. HTML/attribute text inside a JS string literal must not reuse that literal's quote character. Added 2026-11-18 after `741806a` shipped a parse error (double quotes in a `title` inside a double-quoted string) and the Dashboard script did not run until `12f716d`.
- NEVER stage with `git add -A` on a source folder (`src`, `tests`) without first reading `git status --short` for untracked build output. NEVER set an environment variable that MSBuild reads as a property (`OutDir`/`OUTDIR`, `Configuration`, `Platform`, `OutputPath`, `BaseOutputPath`) when running `dotnet build`/`run`/`test`; use a project-specific name. Added 2026-11-25 after a replay harness run with `OUTDIR=outE` built into `src/*/outE` and `19590ed` committed those binaries (removed in `158e3e5`).
- A code-bearing head is verified only when exact-head CI and local Release tests pass. Browser, runtime, Thinkorswim compilation and data-source evidence are separate gates.

## Markdown rules

- `docs/Master-To-Do.md` is the single authoritative checklist. Update existing items in place; NEVER append dated duplicate sections. Move superseded history to `docs/archive/`.
- Tag every To-Do item **[Repo]** or **[Operator]**. NEVER mark operator-side, Thinkorswim, browser or provider-evidence items complete from code or CI alone.
- Use `- [ ]` / `- [x]` checklists. Dates as `YYYY-MM-DD`. Cite exact SHAs and CI run IDs as evidence.
- Missing data is written as "Data not found in sources." — never estimated.
- Operator click-path instructions MUST name the Dashboard WORKSPACE mode (INTRADAY MOMENTUM / BORING OVERNIGHT) for every step, and every named control MUST be checked as visible in that mode (some are hidden by `body.boring-overnight-mode` CSS). Added 2026-11-14 after the rank button was unreachable from the steps given.
- Arizona times MUST be converted from America/New_York for the date in question (Arizona has no DST: regular session is 06:30–13:00 AZ in daylight time, 07:30–14:00 AZ in standard time). State which applies. Added 2026-11-14.
- Operator steps MUST name the exact field each value goes into and what fills it ("the **Symbols** box in 4 READY check; MCC fills it from Boring Top 4"), never "enter your picks". Before handing over a workflow, run it end to end in the browser pane with the operator's real file and confirm each named control does what the step says. Added 2026-11-17 after an empty READY box silently checked SPY.
- Closing replies list **What I did** before **What changed** / **How it works**. Added 2026-11-17 (operator preference).
- Any summary of an operator flow, even a one-line one ("import → check chips → READY"), MUST be written as numbered click steps naming the workspace, the step number, and each control, and MUST say which steps are optional. Added 2026-11-17 after "check the Boring chips" left the operator unsure whether Fetch Daily + catalyst was required.
- After back-and-forth approvals or changes, end with ONE current action list that says it replaces all earlier ones, drops finished and superseded steps, and matches **Next operator actions** in `docs/Master-To-Do.md`. Added 2026-12-14 (operator could not tell which instructions were outdated).
- <!-- Add your additional Markdown rules here. -->

## Trading-data guardrails

- Keep Alpaca on IEX for intraday, live and stream data; IEX_PARTIAL is diagnostic only, never consolidated coverage. No recent-SIP requests unless the operator reports an entitlement change.
- Exception (operator decisions 2026-11-14): completed **Daily** bars (`MarketData:Alpaca:DailyFeed=sip_delayed`) and completed historical **1m bars for the GTC_EXT sell-window history and the 20-pair close/open history** (`MarketData:Alpaca:AllowDelayedHistoricalSipMinutes=true`) may be requested on SIP as delayed historical queries (request end ≥ 16 minutes old). Live, stream and recent requests stay on IEX. Research exception (operator "Yes, measure it" 2026-12-03): delayed SIP 1m bars were also read for the IEX-vs-SIP ATR comparison (`docs/Research/IEX-vs-SIP-1m-ATR-Extension-20261203.md`); any other new use needs its own operator decision. Control-group and cost exceptions (operator "Yes, allow it" 2026-12-15): (a) `BoringOvernight:ControlGroupCapture=true` lets the Stage 0 shadow summary request delayed SIP 1m sell-window history (request end ≥ 16 minutes old) for evaluated symbols that never signalled READY; (b) delayed SIP historical quotes (request end ≥ 16 minutes old) for the spread/cost study only (`scripts/validation/quote_spread_study.py`, `docs/Research/Quote-Spread-Study-20261215.md`). Neither feeds READY, a live decision or a quote shown as current; any other use needs its own decision. Parity-diagnosis exception (operator "Yes, allow it" 2026-12-23): delayed SIP 1m bars (request end ≥ 16 minutes old) may be read offline, outside the live bar store, to explain TOS 1M comparison mismatches; they never feed READY or a Dashboard value. Extended to replaying matched TOS comparisons too, same limits (operator "Yes, replay all" 2026-12-31). SIP readiness test (operator "Get MCC ready" 2026-12-23): delayed SIP bar requests (end ≥ 16 minutes old) may be made offline to test the SIP switch (`docs/Engineering/SIP-Feed-Switch-20261223.md`); the live setting stays `iex` until the operator reports the entitlement. Signal-outcome study (operator "Yes, measure it" 2026-12-29): delayed SIP 1m, 5m and daily bars (request end ≥ 16 minutes old) may be read offline, outside the live bar store, to measure how READY signals computed on consolidated data performed in past sessions; they never feed READY, the scorecard or a Dashboard value. Day-volume exception (operator "Yes, build it" 2026-12-14): the scanner may sum same-day SIP 5m bars that all ended at least 16 minutes ago (`MarketData:Alpaca:AllowDelayedSipDayVolume=true`) for symbols with no screener volume; the sum is only a lower bound that can prove a day-volume minimum is met, never that it is not. Gap-and-hold entry test (operator "Yes, test it" 2026-12-31): delayed SIP 1m and daily bars (request end ≥ 16 minutes old) may be read offline, outside the live bar store, to test that entry rule on past sessions (`docs/Research/Gap-And-Hold-Test-Plan-20261231.md`); never feeds READY, the scorecard or a Dashboard value. A Daily SIP refusal falls back to IEX and is labelled; it never becomes qualification-usable.
- NEVER impute missing bars, sessions, prices, timestamps, ATR observations, reference closes or catalyst facts; no nearest-bar substitution.
- Zero news is UNKNOWN, not CLEAR. Research results (Boring Winner PASS, research quantiles) are never READY, a quote, or a trade instruction.
- Schwab integration and broker reconciliation are parked; do not start them.
- NEVER reuse an intraday momentum gate (5M permission/structure, 1M execution) as a hard gate for a Boring Overnight decision without an explicit operator decision. Before calling a multi-gate signal "built", replay it on at least one real candidate snapshot and show which gates would pass or fail. Added 2026-11-16 after READY blocked every boring candidate on "5M permission NO".
