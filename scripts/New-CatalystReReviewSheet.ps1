<#
.SYNOPSIS
    Builds a blind second-label worksheet (CSV) from articles you labelled at least a week ago.

.DESCRIPTION
    Reads GET /api/market-data/catalyst-re-reviews/queue, which returns headlines and links without your first label,
    notes or MCC's prediction. Fill Label and Notes, then run Submit-CatalystReviews.ps1 -ReReview. Nothing is submitted
    by this script. Second labels are stored separately and change nothing in READY or validation.

.EXAMPLE
    .\scripts\New-CatalystReReviewSheet.ps1
    .\scripts\New-CatalystReReviewSheet.ps1 -Count 30 -MinDays 14
#>
[CmdletBinding()]
param(
    [ValidateRange(1, 100)][int]$Count = 20,
    [ValidateRange(0, 365)][int]$MinDays = 7,
    [int]$Port = 53360,
    [string]$OutFile = (Join-Path (Split-Path (Split-Path $PSScriptRoot -Parent) -Parent) ("MCC-Reviews\catalyst-rereview-" + (Get-Date).ToUniversalTime().ToString("yyyyMMdd-HHmmss") + ".csv"))
)

$ErrorActionPreference = "Stop"
$response = Invoke-RestMethod "http://localhost:$Port/api/market-data/catalyst-re-reviews/queue?count=$Count&minDays=$MinDays" -TimeoutSec 30
$rows = @($response.items | ForEach-Object {
        [pscustomobject]@{
            Symbol = $_.symbol; ArticleId = $_.articleId; PublishedAtUtc = $_.publishedAtUtc; Headline = $_.headline
            Url = $_.url; Source = $_.source; PredictedSeverity = ""; PredictedCategories = ""; RuleSetVersion = "MCC-CATALYST-TRIAGE-1.0"
            Label = ""; Notes = ""
        }
    })
if ($rows.Count -eq 0) { Write-Host "Nothing to re-label: no first label is at least $MinDays days old and not yet repeated." -ForegroundColor Yellow; exit 0 }
New-Item -ItemType Directory -Force -Path (Split-Path -Parent $OutFile) | Out-Null
$rows | Export-Csv -Path $OutFile -NoTypeInformation -Encoding UTF8
Write-Host "Sheet written: $OutFile ($($rows.Count) articles)" -ForegroundColor Green
Write-Host "Fill Label and Notes (40+ characters), then: .\scripts\Submit-CatalystReviews.ps1 -Path `"$OutFile`" -ReReview   (add -Submit to save)"
