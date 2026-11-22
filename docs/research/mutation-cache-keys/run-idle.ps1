<#
.SYNOPSIS
Unattended measurement runner for issue #1474.

.DESCRIPTION
From a clean working tree, applies docs/research/mutation-cache-keys/instrumentation.patch
(pinned to eab84aefa), builds Release once, runs interleaved R1 and R2 BDN benchmarks across
modes, then runs synthetic, real, and root corpora + outcome-cache replays. Reverses the patch
in a finally block and prints the combined decision summary.

Pass -Confirmation to allow fewer than 5 repeats (e.g. -Confirmation -Repeats 3).
#>
[CmdletBinding()]
param(
    [string]$OutputDir,
    [int]$Repeats = 5,
    [switch]$Confirmation,
    [int]$BdnRounds = 2,
    [int]$TimeoutSeconds = 3600,
    [int]$Cores = 0,
    [string[]]$Modes = @("current", "shared", "requested")
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

# The CLI encodes redirected output with the console code page; reproduce.py reads it as UTF-8
# and strips the progress display by its box-drawing characters, so force UTF-8 for every child.
[Console]::OutputEncoding = [System.Text.UTF8Encoding]::new($false)

if (-not $Confirmation -and $Repeats -lt 5) {
    throw "Repeats must be at least 5 for a full decision run (got $Repeats). Pass -Confirmation to allow fewer repeats."
}
if ($Repeats -lt 1) {
    throw "Repeats must be at least 1 (got $Repeats)."
}

$RepoRoot = (Resolve-Path (Join-Path $PSScriptRoot "..\..\..")).Path
$PatchPath = Join-Path $PSScriptRoot "instrumentation.patch"
$ReproducePath = Join-Path $PSScriptRoot "reproduce.py"

if (-not $OutputDir) {
    $stamp = Get-Date -Format "yyyyMMdd-HHmmss"
    $OutputDir = Join-Path $RepoRoot "artifacts\mutation-cache-key-idle-$stamp"
}
$OutputDir = [System.IO.Path]::GetFullPath($OutputDir)
if (Test-Path $OutputDir) {
    throw "OutputDir already exists: $OutputDir. Pass a fresh output directory."
}

Push-Location $RepoRoot
$patchApplied = $false
try {
    $dirty = git status --porcelain
    if ($dirty) {
        throw "Working tree is not clean. Commit or stash changes before running run-idle.ps1:`n$($dirty -join "`n")"
    }

    New-Item -ItemType Directory -Path $OutputDir -Force | Out-Null
    $headSha = (git rev-parse HEAD).Trim()
    "Run started: $(Get-Date -Format o)`nHEAD: $headSha`nRepeats: $Repeats`nConfirmation: $Confirmation`nBdnRounds: $BdnRounds`nModes: $($Modes -join ', ')`nCores: $Cores`n" |
        Out-File -FilePath (Join-Path $OutputDir "run-meta.txt") -Encoding utf8

    Write-Host "[1/7] Checking and applying patch: $PatchPath"
    git apply --check $PatchPath
    if ($LASTEXITCODE -ne 0) { throw "git apply --check failed with exit $LASTEXITCODE" }
    git apply $PatchPath
    if ($LASTEXITCODE -ne 0) { throw "git apply failed with exit $LASTEXITCODE" }
    $patchApplied = $true

    $env:MSBUILDDISABLENODEREUSE = "1"
    $env:DOTNET_CLI_DO_NOT_USE_MSBUILD_SERVER = "1"

    Write-Host "[2/7] Building Release once (Trulic.Benchmarks + Trulic.Cli)"
    $buildLog = Join-Path $OutputDir "build-release.log"
    dotnet build src/Trulic.Benchmarks/Trulic.Benchmarks.csproj -c Release -nr:false -p:UseSharedCompilation=false *>&1 |
        Tee-Object -FilePath $buildLog
    if ($LASTEXITCODE -ne 0) { throw "Release build failed with exit $LASTEXITCODE. See $buildLog" }

    $cliDll = Join-Path $RepoRoot "src\Trulic.Cli\bin\Release\net10.0\trulic.dll"
    if (-not (Test-Path $cliDll)) {
        throw "Expected CLI binary not found after build: $cliDll"
    }

    function Assert-BdnExecuted([string]$ArtDir, [string]$Label, [string]$LogFile) {
        $jsonFiles = @(Get-ChildItem -Path (Join-Path $ArtDir "results") -Filter "*.json" -ErrorAction SilentlyContinue)
        if ($jsonFiles.Count -eq 0) {
            throw "$Label produced no JSON results. See $LogFile"
        }
        $executed = 0
        foreach ($jf in $jsonFiles) {
            $parsed = Get-Content $jf.FullName -Raw | ConvertFrom-Json
            foreach ($b in @($parsed.Benchmarks)) {
                if ($null -ne $b.Statistics -and $null -ne $b.Statistics.Mean) {
                    $executed++
                }
            }
        }
        if ($executed -eq 0) {
            throw "$Label executed 0 benchmarks (build timeout or error; see $LogFile)"
        }
    }

    Write-Host "[3/7] Running R1: MutationOutcomeCacheKeyBenchmarks interleaved ($BdnRounds round(s))"
    for ($round = 1; $round -le $BdnRounds; $round++) {
        $order = if ($round % 2 -eq 1) { $Modes } else { [string[]]@($Modes[($Modes.Length - 1)..0]) }
        foreach ($mode in $order) {
            $env:TRULIC_SPIKE_KEYS = $mode
            Remove-Item Env:TRULIC_SPIKE_TRACE -ErrorAction SilentlyContinue
            $artDir = Join-Path $OutputDir "bdn-r1-round$round-$mode"
            $logFile = Join-Path $OutputDir "r1-round$round-$mode.log"
            Write-Host "  R1 round=$round mode=$mode -> $logFile"
            dotnet run --project src/Trulic.Benchmarks/Trulic.Benchmarks.csproj --no-build -c Release -- `
                --filter "*MutationOutcomeCacheKeyBenchmarks*" `
                --buildTimeout 600 `
                --artifacts $artDir `
                --exporters json markdown *>&1 | Tee-Object -FilePath $logFile
            if ($LASTEXITCODE -ne 0) { throw "R1 benchmark failed for round=$round mode=$mode (exit $LASTEXITCODE). See $logFile" }
            Assert-BdnExecuted $artDir "R1 round=$round mode=$mode" $logFile
        }
    }

    Write-Host "[4/7] Running R2: NativePolicyMutationCacheBenchmarks.CliWarm interleaved ($BdnRounds round(s))"
    for ($round = 1; $round -le $BdnRounds; $round++) {
        $order = if ($round % 2 -eq 1) { $Modes } else { [string[]]@($Modes[($Modes.Length - 1)..0]) }
        foreach ($mode in $order) {
            $env:TRULIC_SPIKE_KEYS = $mode
            Remove-Item Env:TRULIC_SPIKE_TRACE -ErrorAction SilentlyContinue
            $artDir = Join-Path $OutputDir "bdn-r2-round$round-$mode"
            $logFile = Join-Path $OutputDir "r2-round$round-$mode.log"
            Write-Host "  R2 round=$round mode=$mode -> $logFile"
            dotnet run --project src/Trulic.Benchmarks/Trulic.Benchmarks.csproj --no-build -c Release -- `
                --filter "*NativePolicyMutationCacheBenchmarks.CliWarm*" `
                --buildTimeout 600 `
                --artifacts $artDir `
                --exporters json markdown *>&1 | Tee-Object -FilePath $logFile
            if ($LASTEXITCODE -ne 0) { throw "R2 benchmark failed for round=$round mode=$mode (exit $LASTEXITCODE). See $logFile" }
            Assert-BdnExecuted $artDir "R2 round=$round mode=$mode" $logFile
        }
    }

    Remove-Item Env:TRULIC_SPIKE_KEYS -ErrorAction SilentlyContinue
    Remove-Item Env:TRULIC_SPIKE_TRACE -ErrorAction SilentlyContinue

    $coreArgs = @()
    if ($Cores -gt 0) {
        $coreArgs = @("--cores", "$Cores")
    }

    Write-Host "[5/7] Running synthetic dependency equivalence checks"
    $synOut = Join-Path $OutputDir "synthetic"
    $synLog = Join-Path $OutputDir "synthetic.log"
    python $ReproducePath --skip-build --corpus synthetic --modes $Modes @coreArgs --timeout $TimeoutSeconds --output $synOut *>&1 |
        Tee-Object -FilePath $synLog
    if ($LASTEXITCODE -ne 0) { throw "Synthetic corpus failed (exit $LASTEXITCODE). See $synLog" }

    Write-Host "[6/7] Running paired real corpus ($Repeats alternating pairs per candidate) + outcome-cache replay"
    $realOut = Join-Path $OutputDir "real"
    $realLog = Join-Path $OutputDir "real.log"
    python $ReproducePath --skip-build --corpus real --repeats $Repeats --modes $Modes @coreArgs --timeout $TimeoutSeconds --output $realOut *>&1 |
        Tee-Object -FilePath $realLog
    if ($LASTEXITCODE -ne 0) { throw "Real corpus failed (exit $LASTEXITCODE). See $realLog" }

    $firstCand = ($Modes | Where-Object { $_ -ne "current" } | Select-Object -First 1)
    if ($firstCand) {
        $realSeed = Join-Path $realOut "real-$firstCand-pair1-current\system"
        $realReplayOut = Join-Path $OutputDir "real-replay"
        $realReplayLog = Join-Path $OutputDir "real-replay.log"
        python $ReproducePath --skip-build --modes $Modes @coreArgs --timeout $TimeoutSeconds --replay-from $realSeed --output $realReplayOut *>&1 |
            Tee-Object -FilePath $realReplayLog
        if ($LASTEXITCODE -ne 0) { throw "Real replay failed (exit $LASTEXITCODE). See $realReplayLog" }
    }

    Write-Host "[7/7] Running paired root corpus ($Repeats alternating pairs per candidate) + outcome-cache replay"
    $rootOut = Join-Path $OutputDir "root"
    $rootLog = Join-Path $OutputDir "root.log"
    python $ReproducePath --skip-build --corpus root --repeats $Repeats --modes $Modes @coreArgs --timeout $TimeoutSeconds --output $rootOut *>&1 |
        Tee-Object -FilePath $rootLog
    if ($LASTEXITCODE -ne 0) { throw "Root corpus failed (exit $LASTEXITCODE). See $rootLog" }

    if ($firstCand) {
        $rootSeed = Join-Path $rootOut "root-$firstCand-pair1-current\system"
        $rootReplayOut = Join-Path $OutputDir "root-replay"
        $rootReplayLog = Join-Path $OutputDir "root-replay.log"
        python $ReproducePath --skip-build --modes $Modes @coreArgs --timeout $TimeoutSeconds --replay-from $rootSeed --output $rootReplayOut *>&1 |
            Tee-Object -FilePath $rootReplayLog
        if ($LASTEXITCODE -ne 0) { throw "Root replay failed (exit $LASTEXITCODE). See $rootReplayLog" }
    }
}
finally {
    Remove-Item Env:TRULIC_SPIKE_KEYS -ErrorAction SilentlyContinue
    Remove-Item Env:TRULIC_SPIKE_TRACE -ErrorAction SilentlyContinue
    if ($patchApplied) {
        Write-Host "Reversing instrumentation patch..."
        git apply -R $PatchPath
        if ($LASTEXITCODE -ne 0) {
            Write-Warning "git apply -R exited with $LASTEXITCODE! Inspect git status manually."
        }
    }
    Pop-Location
}

Write-Host "`n================ COMBINED DECISION SUMMARY ================"
foreach ($corpus in @("real", "root")) {
    $summaryPath = Join-Path $OutputDir "$corpus\summary.json"
    if (Test-Path $summaryPath) {
        $data = Get-Content $summaryPath -Raw | ConvertFrom-Json
        foreach ($item in $data.summaries) {
            Write-Host "`n[$($item.corpus)] candidate=$($item.candidate) repeats=$($item.repeats) warmMaxAbs=$($item.warmControlMaxAbsDiffS)s => $($item.decision)"
            foreach ($phaseName in @("cold", "row", "warm")) {
                $p = $item.workloads.$phaseName
                if ($null -ne $p) {
                    Write-Host ("  {0,-5} curWall={1,7:F3}s candWall={2,7:F3}s medSave={3,8:+0.000;-0.000;0.000}s curKey={4,8:F1}ms candKey={5,8:F1}ms ({6,7:+0.0;-0.0;0.0}%) => {7}" -f `
                        $phaseName, $p.currentWallMedianS, $p.candidateWallMedianS, $p.medianWallSavingS, `
                        $p.currentKeyMedianMs, $p.candidateKeyMedianMs, $p.medianKeySavingPct, $p.verdict)
                }
            }
        }
    }
}
Write-Host "`nAll outputs written to: $OutputDir"
