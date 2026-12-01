<#
.SYNOPSIS
  Compares three units for the INTRADAY MOMENTUM entry extension block on every logged "entry conditions met" signal
  (EXECUTION READY, and READY withheld by the 1M extension block), against the next 60 minutes.
.DESCRIPTION
  For each signal-log line at 1m bar T (close C), from the running MCC API (bars are IEX; Daily is delayed SIP, split-adjusted):
    - Ext1m    = |C - session VWAP| / SMA(true range, 14) of 1m bars   (the current READY block; recomputed and checked
                 against the logged value)
    - Ext5m    = |C - session VWAP| / SMA(true range, 14) of the 5m bars completed by T + 1 min
    - ExtDaily = |C - session VWAP| / SMA(true range, 14) of the 14 completed Daily sessions before T's date
    - DistPct  = |C - session VWAP| / VWAP x 100
  Session VWAP = regular-session 1m bars through T, (H+L+C)/3 x volume, as the live assessment. Outcomes as in
  Replay-ExtensionBlock.ps1: return at +30/+60 min (only when the bar at exactly that minute exists; never filled), best
  high / worst low within 60 min, and whether +1% or -1% was touched first. Missing inputs stay empty; nothing is imputed.
  Research only: IEX is partial-exchange data, no costs, touches are not fills. Created 2026-12-01 (operator request
  "Compare units now"). WHEN CALLED: By the operator or Claude.
.EXAMPLE
  .\scripts\Compare-ExtensionUnits.ps1 -Out D:\source\repos\MCC-Data\ext-units.csv
#>
param([string]$Out = (Join-Path (Get-Location) "ext-units.csv"), [string]$Api = "http://localhost:53360")
$ny = [TimeZoneInfo]::FindSystemTimeZoneById("Eastern Standard Time")
$nowUtc = [DateTimeOffset]::UtcNow
function EtDate([DateTimeOffset]$t) { [TimeZoneInfo]::ConvertTime($t, $ny).Date }
function EtAt([datetime]$date, [string]$hm) { $l = $date.Date + [TimeSpan]$hm; [DateTimeOffset]::new($l, $ny.GetUtcOffset($l)) }
function IsRegular([DateTimeOffset]$t) { $l = [TimeZoneInfo]::ConvertTime($t, $ny); $l.TimeOfDay -ge [TimeSpan]'09:30' -and $l.TimeOfDay -lt [TimeSpan]'16:00' -and $l.DayOfWeek -notin 'Saturday','Sunday' }
function Get-Bars([string]$sym, [string]$tf, [DateTimeOffset]$from, [DateTimeOffset]$to) {
    if ($to -gt $nowUtc.AddMinutes(-1)) { $to = $nowUtc.AddMinutes(-1) }
    $u = "$Api/api/market-data/bars?symbol=$sym&timeframe=$tf&from=$($from.UtcDateTime.ToString('yyyy-MM-ddTHH:mm:ssZ'))&to=$($to.UtcDateTime.ToString('yyyy-MM-ddTHH:mm:ssZ'))&providerName=Alpaca"
    try { @((Invoke-RestMethod $u -TimeoutSec 90).bars) | Where-Object { $_ } | ForEach-Object {
            [pscustomobject]@{ T = [DateTimeOffset]$_.timestamp; O = [double]$_.open; H = [double]$_.high; L = [double]$_.low; C = [double]$_.close; V = [double]$_.volume } } |
          Where-Object { IsRegular $_.T } | Sort-Object T -Unique }
    catch { @() }
}
function Atr14($bars) {
    # SMA of the last 14 true ranges; the previous close comes from the bar before (needs 15 bars).
    if (@($bars).Count -lt 15) { return $null }
    $n = $bars.Count; $s = 0.0
    for ($i = $n - 14; $i -lt $n; $i++) { $p = $bars[$i - 1].C; $s += [math]::Max($bars[$i].H - $bars[$i].L, [math]::Max([math]::Abs($bars[$i].H - $p), [math]::Abs($bars[$i].L - $p))) }
    $s / 14
}

$entries = Get-Content "$env:LOCALAPPDATA\MomentumCommandCenterV2\live-signal-log.jsonl" | ForEach-Object { try { $_ | ConvertFrom-Json } catch {} }
$sel = foreach ($e in $entries) {
    $o = $e.observation
    if ($null -eq $o.lastClose -or $null -eq $o.oneMinuteBarUtc) { continue }
    $kind = if ($o.reason -like '*ATR from VWAP (entry block*') { 'EXT_WITHHELD' } elseif ($o.state -eq 'EXECUTION READY') { 'READY' } else { $null }
    if (-not $kind) { continue }
    $logged = $null; if ($o.reason -match '1M is ([0-9.]+) ATR from VWAP') { $logged = [double]$Matches[1] }
    [pscustomobject]@{ Kind = $kind; Symbol = $o.symbol; BarUtc = [DateTimeOffset]$o.oneMinuteBarUtc; Entry = [double]$o.lastClose; Logged = $logged }
}

$daily = @{}; $one = @{}; $five = @{}
$rows = foreach ($s in $sel) {
    $date = EtDate $s.BarUtc; $key = "$($s.Symbol)|$($date.ToString('yyyy-MM-dd'))"
    if (-not $one.ContainsKey($key)) { $one[$key] = @(Get-Bars $s.Symbol '1m' (EtAt $date.AddDays(-4) '09:30') (EtAt $date '16:00')) }
    if (-not $five.ContainsKey($key)) { $five[$key] = @(Get-Bars $s.Symbol '5m' (EtAt $date.AddDays(-6) '09:30') (EtAt $date '16:00')) }
    if (-not $daily.ContainsKey($s.Symbol)) {
        try { $daily[$s.Symbol] = @((Invoke-RestMethod "$Api/api/market-data/daily?symbol=$($s.Symbol)&adjustment=split" -TimeoutSec 90).sessions) } catch { $daily[$s.Symbol] = @() }
    }
    $closeAt = $s.BarUtc.AddMinutes(1)
    $through = @($one[$key] | Where-Object { $_.T -le $s.BarUtc })
    $sessionBars = @($through | Where-Object { (EtDate $_.T) -eq $date })
    $vwap = $null
    $vol = ($sessionBars | Measure-Object V -Sum).Sum
    if ($vol -gt 0) { $pv = 0.0; foreach ($b in $sessionBars) { $pv += ($b.H + $b.L + $b.C) / 3 * $b.V }; $vwap = $pv / $vol }
    $atr1 = Atr14 $through
    $atr5 = Atr14 @($five[$key] | Where-Object { $_.T.AddMinutes(5) -le $closeAt })
    $dd = @($daily[$s.Symbol] | Where-Object { [datetime]$_.sessionDate -lt $date } | ForEach-Object { [pscustomobject]@{ H = [double]$_.high; L = [double]$_.low; C = [double]$_.close } })
    $atrD = Atr14 $dd
    $dist = if ($null -ne $vwap) { [math]::Abs($s.Entry - $vwap) } else { $null }
    function Ratio($a) { if ($null -ne $dist -and $a -gt 0) { [math]::Round($dist / $a, 3) } else { $null } }

    $fwd = @($one[$key] | Where-Object { $_.T -ge $closeAt -and $_.T -lt $closeAt.AddMinutes(60) })
    $byTime = @{}; foreach ($b in $fwd) { $byTime[$b.T.ToUnixTimeSeconds()] = $b }
    function Fwd([int]$k) { $t = $closeAt.AddMinutes($k - 1).ToUnixTimeSeconds(); if ($byTime.ContainsKey($t)) { [math]::Round(($byTime[$t].C / $s.Entry - 1) * 100, 3) } else { $null } }
    $mfe = $null; $mae = $null; $first = $null
    if ($fwd.Count -gt 0) {
        $mfe = [math]::Round((($fwd | Measure-Object H -Maximum).Maximum / $s.Entry - 1) * 100, 3)
        $mae = [math]::Round((($fwd | Measure-Object L -Minimum).Minimum / $s.Entry - 1) * 100, 3)
        $first = 'NEITHER'
        foreach ($b in $fwd) { $up = $b.H -ge $s.Entry * 1.01; $dn = $b.L -le $s.Entry * 0.99
            if ($up -and $dn) { $first = 'AMBIGUOUS'; break } elseif ($up) { $first = 'UP_FIRST'; break } elseif ($dn) { $first = 'DOWN_FIRST'; break } }
    }
    [pscustomobject]@{ Kind = $s.Kind; Symbol = $s.Symbol; BarAz = $s.BarUtc.ToOffset([TimeSpan]::FromHours(-7)).ToString('yyyy-MM-dd HH:mm')
        Entry = $s.Entry; Above = if ($null -ne $vwap) { $s.Entry -gt $vwap } else { $null }; Vwap = if ($null -ne $vwap) { [math]::Round($vwap, 4) } else { $null }
        Logged1m = $s.Logged; Ext1m = Ratio $atr1; Ext5m = Ratio $atr5; ExtDaily = Ratio $atrD
        DistPct = if ($null -ne $dist -and $vwap -gt 0) { [math]::Round($dist / $vwap * 100, 3) } else { $null }
        Atr1m = $atr1; Atr5m = $atr5; AtrDaily = $atrD; DailySessions = $dd.Count
        R30 = Fwd 30; R60 = Fwd 60; MFE60 = $mfe; MAE60 = $mae; FirstTouch1Pct = $first; Bars60 = $fwd.Count }
}
$rows | Export-Csv -NoTypeInformation -Encoding UTF8 $Out
"wrote $(@($rows).Count) rows to $Out"
