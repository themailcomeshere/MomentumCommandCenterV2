<#
.SYNOPSIS
  Replays INTRADAY MOMENTUM signal-log lines whose EXECUTION READY was withheld by the 1M extension block (2.00 ATR),
  and the actual EXECUTION READY lines, against the next 60 minutes of Alpaca IEX 1m bars.
.DESCRIPTION
  Reads %LOCALAPPDATA%\MomentumCommandCenterV2\live-signal-log.jsonl, asks the running MCC API
  (GET /api/market-data/bars, which also stores the bars) for each signal's following hour, and writes one CSV row per
  signal: return at +15/+30/+60 min (only when the bar at exactly that minute exists; never filled), best high and worst
  low within 60 min, and whether +1% or -1% was touched first. Research only: IEX is partial-exchange data, no costs,
  touches are not fills. Created 2026-12-01 (operator request after APLD). WHEN CALLED: By the operator or Claude.
.EXAMPLE
  .\scripts\Replay-ExtensionBlock.ps1 -Out D:\source\repos\MCC-Data\ext-replay.csv
#>
param([string]$Out = (Join-Path (Get-Location) "ext-replay.csv"))
$p = "$env:LOCALAPPDATA\MomentumCommandCenterV2\live-signal-log.jsonl"
$entries = Get-Content $p | ForEach-Object { try { $_ | ConvertFrom-Json } catch {} }
$nowUtc = [DateTimeOffset]::UtcNow
$sel = foreach ($e in $entries) {
    $o = $e.observation
    if ($null -eq $o.lastClose -or $null -eq $o.oneMinuteBarUtc) { continue }
    $kind = if ($o.reason -like '*ATR from VWAP (entry block*') { 'EXT_WITHHELD' } elseif ($o.state -eq 'EXECUTION READY') { 'READY' } else { $null }
    if (-not $kind) { continue }
    $ext = $null; if ($o.reason -match '1M is ([0-9.]+) ATR from VWAP') { $ext = [double]$Matches[1] }
    [pscustomobject]@{ Kind = $kind; Symbol = $o.symbol; BarUtc = [DateTimeOffset]$o.oneMinuteBarUtc; Entry = [double]$o.lastClose; Ext = $ext }
}
$rows = foreach ($s in $sel) {
    $closeAt = $s.BarUtc.AddMinutes(1)                       # the logged close is the close of this 1m bar
    $ny = [TimeZoneInfo]::FindSystemTimeZoneById("Eastern Standard Time"); $etDate = [TimeZoneInfo]::ConvertTime($s.BarUtc, $ny).Date
    $sessionEnd = [DateTimeOffset]::new($etDate.AddHours(16), $ny.GetUtcOffset($etDate.AddHours(16)))  # 16:00 ET (DST-aware; early closes not handled)
    $to = $closeAt.AddMinutes(61); if ($to -gt $sessionEnd) { $to = $sessionEnd }
    if ($to -gt $nowUtc.AddMinutes(-1)) { $to = $nowUtc.AddMinutes(-1) }
    $bars = @()
    try {
        $u = "http://localhost:53360/api/market-data/bars?symbol=$($s.Symbol)&timeframe=1m&from=$($closeAt.ToString('yyyy-MM-ddTHH:mm:ssZ'))&to=$($to.ToString('yyyy-MM-ddTHH:mm:ssZ'))&providerName=Alpaca"
        $r = Invoke-RestMethod $u -TimeoutSec 60
        $bars = @($r.bars) | Where-Object { $_ -and ([DateTimeOffset]$_.timestamp) -ge $closeAt -and ([DateTimeOffset]$_.timestamp) -lt $closeAt.AddMinutes(60) }
    } catch { }
    $byTime = @{}; foreach ($b in $bars) { $byTime[([DateTimeOffset]$b.timestamp).ToUnixTimeSeconds()] = $b }
    function Fwd([int]$k) {
        # bar that starts at closeAt + k - 1 minutes closes at closeAt + k minutes
        $t = $closeAt.AddMinutes($k - 1).ToUnixTimeSeconds()
        if ($byTime.ContainsKey($t)) { [math]::Round(([double]$byTime[$t].close / $s.Entry - 1) * 100, 3) } else { $null }
    }
    $mfe = $null; $mae = $null; $hitUp = $null
    if ($bars.Count -gt 0) {
        $mfe = [math]::Round((($bars | Measure-Object high -Maximum).Maximum / $s.Entry - 1) * 100, 3)
        $mae = [math]::Round((($bars | Measure-Object low -Minimum).Minimum / $s.Entry - 1) * 100, 3)
        # Which comes first within 60 min: +1% high or -1% low (same bar = AMBIGUOUS).
        $hitUp = 'NEITHER'
        foreach ($b in ($bars | Sort-Object { [DateTimeOffset]$_.timestamp })) {
            $up = [double]$b.high -ge $s.Entry * 1.01; $dn = [double]$b.low -le $s.Entry * 0.99
            if ($up -and $dn) { $hitUp = 'AMBIGUOUS'; break } elseif ($up) { $hitUp = 'UP_FIRST'; break } elseif ($dn) { $hitUp = 'DOWN_FIRST'; break }
        }
    }
    [pscustomobject]@{ Kind = $s.Kind; Symbol = $s.Symbol; BarAz = $s.BarUtc.ToOffset([TimeSpan]::FromHours(-7)).ToString('yyyy-MM-dd HH:mm'); Entry = $s.Entry; Ext = $s.Ext
        Bars60 = $bars.Count; R15 = Fwd 15; R30 = Fwd 30; R60 = Fwd 60; MFE60 = $mfe; MAE60 = $mae; FirstTouch1Pct = $hitUp; WindowMin = [math]::Round(($to - $closeAt).TotalMinutes) }
}
$rows | Export-Csv -NoTypeInformation -Encoding UTF8 $Out
"wrote $(@($rows).Count) rows to $Out"

