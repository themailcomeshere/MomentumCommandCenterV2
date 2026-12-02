$script:ExclusionsRelativePath = "src/MomentumCommandCenterV2.API/App_Data/exclusions-watchlist.json"

<#
.SYNOPSIS
Returns the `git status --porcelain` lines that are NOT the operator's exclusions file.
.DESCRIPTION
Adding an exclusion in the Dashboard rewrites the tracked exclusions-watchlist.json, which makes the working tree dirty.
That one file is allowed to be dirty when updating; every other change still blocks the update.
Called by Get-Latest-And-Test.ps1 (added 2026-12-02, operator decision: the file stays tracked).
#>
function Get-NonExclusionDirtyLines {
    [CmdletBinding()]
    param([AllowEmptyCollection()][string[]]$Porcelain = @())

    @($Porcelain | Where-Object {
        if (-not $_) { return $false }
        $path = $_.Substring(3).Trim().Trim('"') -replace '\\', '/'
        $path -ne $script:ExclusionsRelativePath
    })
}

<#
.SYNOPSIS
Stashes the operator's modified exclusions file (after saving a plain copy) so a fast-forward pull can run.
.DESCRIPTION
Stops with a message, changing nothing, when the file also changed upstream (origin/<Branch> differs from HEAD for it).
Returns an object with Stashed and BackupPath. Pair with Restore-LocalExclusions in a finally block.
#>
function Protect-LocalExclusions {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory = $true)][string]$RepoRoot,
        [Parameter(Mandatory = $true)][string]$Branch
    )

    git diff --quiet HEAD "origin/$Branch" -- $script:ExclusionsRelativePath
    if ($LASTEXITCODE -ne 0) {
        throw "exclusions-watchlist.json changed upstream as well as locally. Nothing was changed. Back it up and merge it by hand, then run this script again."
    }

    $source = Join-Path $RepoRoot $script:ExclusionsRelativePath
    $backup = Join-Path ([IO.Path]::GetTempPath()) ("exclusions-watchlist-" + (Get-Date -Format "yyyyMMdd-HHmmss") + ".json")
    Copy-Item -LiteralPath $source -Destination $backup -Force

    git stash push -m "MCC exclusions (saved by Get-Latest-And-Test)" -- $script:ExclusionsRelativePath | Out-Host
    if ($LASTEXITCODE -ne 0) { throw "Could not stash exclusions-watchlist.json. Your copy is untouched; backup at $backup." }
    Write-Host "Your exclusions file was set aside for the update (backup copy: $backup)." -ForegroundColor Yellow
    [pscustomobject]@{ Stashed = $true; BackupPath = $backup }
}

<#
.SYNOPSIS
Puts the operator's exclusions file back after the update.
.DESCRIPTION
Runs `git stash pop`. If that fails the stash stays in `git stash list` and the backup copy remains; the message says where.
#>
function Restore-LocalExclusions {
    [CmdletBinding()]
    param([Parameter(Mandatory = $true)]$State)

    if (-not $State -or -not $State.Stashed) { return }
    git stash pop | Out-Host
    if ($LASTEXITCODE -ne 0) {
        Write-Host "Could not restore exclusions-watchlist.json automatically. It is still in 'git stash list' and a copy is at $($State.BackupPath)." -ForegroundColor Red
    }
    else {
        Write-Host "Your exclusions file was restored." -ForegroundColor Green
    }
}
