[CmdletBinding()]
param(
    [string]$Branch = "feature/opportunity-quality-classification"
)

$ErrorActionPreference = "Stop"
$repoRoot = Split-Path -Parent $PSScriptRoot
Push-Location $repoRoot

function Invoke-Checked {
    param(
        [Parameter(Mandatory = $true)][string]$Command,
        [Parameter(Mandatory = $true)][string[]]$Arguments
    )

    Write-Host "`n> $Command $($Arguments -join ' ')" -ForegroundColor Cyan
    & $Command @Arguments
    if ($LASTEXITCODE -ne 0) {
        throw "$Command failed with exit code $LASTEXITCODE."
    }
}

try {
    if (-not (Test-Path (Join-Path $repoRoot "MomentumCommandCenterV2.sln"))) {
        throw "Run this script from a MomentumCommandCenterV2 repository checkout."
    }

    # A running MCC API locks the Release DLLs and the build fails with MSB3021 "file is being used by another
    # process". Detect it first and stop with the fix instead (added 2026-11-16).
    $releaseDir = Join-Path $repoRoot "src\MomentumCommandCenterV2.API\bin\Release"
    $running = @(Get-CimInstance Win32_Process -Filter "Name = 'dotnet.exe'" -ErrorAction SilentlyContinue |
        Where-Object { $_.CommandLine -and $_.CommandLine.IndexOf($releaseDir, [StringComparison]::OrdinalIgnoreCase) -ge 0 })
    if ($running.Count -gt 0) {
        $ids = ($running | ForEach-Object { $_.ProcessId }) -join ", "
        throw "MCC is still running (PID $ids) and locks the Release build. Run .\scripts\MCC.ps1 stop, then run this script again."
    }

    # 2026-12-02 (operator decision: exclusions-watchlist.json stays tracked): adding an exclusion in the Dashboard dirties
    # that one file. It no longer blocks the update; it is saved, set aside for the pull, and restored. Any other change
    # still stops the script.
    . (Join-Path $PSScriptRoot "lib\MccExclusionsGuard.ps1")
    $dirty = @(git status --porcelain)
    if ($LASTEXITCODE -ne 0) { throw "Unable to read Git working-tree status." }
    $blocking = @(Get-NonExclusionDirtyLines -Porcelain $dirty)
    if ($blocking.Count -gt 0) {
        $blocking | ForEach-Object { Write-Host $_ -ForegroundColor Yellow }
        throw "Working tree is not clean. Commit or safely stash your changes before updating; this script will not overwrite them."
    }
    $exclusionsDirty = $dirty.Count -gt 0

    Invoke-Checked -Command "git" -Arguments @("fetch", "origin", "+refs/heads/${Branch}:refs/remotes/origin/${Branch}")

    $exclusionsState = $null
    if ($exclusionsDirty) { $exclusionsState = Protect-LocalExclusions -RepoRoot $repoRoot -Branch $Branch }

    try {
        $currentBranch = (git branch --show-current).Trim()
        if ($LASTEXITCODE -ne 0) { throw "Unable to determine current Git branch." }

        if ($currentBranch -ne $Branch) {
            $localBranch = git branch --list $Branch
            if ($LASTEXITCODE -ne 0) { throw "Unable to inspect local branches." }
            if ([string]::IsNullOrWhiteSpace(($localBranch -join ""))) {
                Invoke-Checked -Command "git" -Arguments @("switch", "--track", "-c", $Branch, "origin/$Branch")
            }
            else {
                Invoke-Checked -Command "git" -Arguments @("switch", $Branch)
            }
        }

        Invoke-Checked -Command "git" -Arguments @("pull", "--ff-only", "origin", $Branch)
    }
    finally {
        if ($exclusionsState) { Restore-LocalExclusions -State $exclusionsState }
    }
    $head = (git rev-parse HEAD).Trim()
    if ($LASTEXITCODE -ne 0) { throw "Unable to read the updated commit SHA." }
    Write-Host "`nUpdated branch: $Branch" -ForegroundColor Green
    Write-Host "Commit: $head" -ForegroundColor Green

    Invoke-Checked -Command "dotnet" -Arguments @("restore", ".\MomentumCommandCenterV2.sln")
    Invoke-Checked -Command "dotnet" -Arguments @("build", ".\MomentumCommandCenterV2.sln", "-c", "Release", "--no-restore")
    Invoke-Checked -Command "dotnet" -Arguments @("test", ".\MomentumCommandCenterV2.sln", "-c", "Release", "--no-build", "--logger", "console;verbosity=normal")

    Write-Host "`nGET LATEST + RELEASE BUILD + TESTS: PASSED" -ForegroundColor Green
    Write-Host "Verified local source SHA: $head" -ForegroundColor Green
}
finally {
    Pop-Location
}
