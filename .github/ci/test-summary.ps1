param([string]$SummaryDll='')
$ErrorActionPreference='Stop'
$repo=[IO.Path]::GetFullPath("$PSScriptRoot/../..")
# Every caller path holds spaces, and a caller global.json that no SDK satisfies sits outside the telemetry input.
$sandbox=Join-Path ([IO.Path]::GetTempPath()) "telemetry summary $([guid]::NewGuid().ToString('N'))"
[IO.Directory]::CreateDirectory($sandbox) | Out-Null
$saved=@{}
foreach($name in 'GITHUB_STEP_SUMMARY','CI_PERF_DISABLED','PATH'){$saved[$name]=[Environment]::GetEnvironmentVariable($name)}
try {
    $phase="action=fixture`nwall_seconds=2`nuser_seconds=1`nsystem_seconds=0.5`nexit=37`n"
    $resource=(Get-Content "$PSScriptRoot/fixtures/telemetry-summary.resources" -Raw).ReplaceLineEndings("`n")
    $trx=(Get-Content "$PSScriptRoot/fixtures/diagnostic-wrong-pair.xml" -Raw).ReplaceLineEndings("`n")
    $helper="owner`tcase`t1`t2`t100`t1.25`t100`nowner`tcase`t1`t2`t200`t2.75`t50`nowner`tcase`t1`t2`t300`t4.0`t-1`n"
    $inputs=@{'step.abcdefgh'=$phase; 'step.abcdefgh.resources'=$resource; 'observed.trx'=$trx; 'operations.fixture.tsv'=$helper}
    $shell=if($IsWindows){Join-Path $env:ProgramFiles 'Git/bin/bash.exe'}else{'bash'}
    $script="$($PSScriptRoot.Replace('\','/'))/summarize.sh"
    function New-Caller([string]$name){
        $caller=Join-Path $sandbox $name
        $root=Join-Path $caller 'artifacts/ci-performance-telemetry'
        [IO.Directory]::CreateDirectory($root) | Out-Null
        foreach($file in $inputs.Keys){[IO.File]::WriteAllText((Join-Path $root $file),$inputs[$file])}
        $stream=[IO.File]::Create((Join-Path $root 'zz-huge.payload'))
        $stream.SetLength(134217729)
        $stream.Dispose()
        $caller
    }
    function Invoke-Summarize([string]$caller){
        $env:CI_PERF_DISABLED='0'
        if($SummaryDll){
            dotnet $SummaryDll (Join-Path $caller 'artifacts/ci-performance-telemetry')
            if($LASTEXITCODE -ne 0){throw 'Original Summary failed'}
            return
        }
        Push-Location $caller
        try { & $shell $script; $status=$LASTEXITCODE }
        finally { Pop-Location }
        if($status -ne 0){throw 'Actual summarize shell failed'}
    }
    function Get-Files([string]$directory){
        @(Get-ChildItem -LiteralPath $directory -Recurse -File | ForEach-Object {
            "$([IO.Path]::GetRelativePath($directory,$_.FullName).Replace('\','/'))`t$($_.Length)`t$($_.LastWriteTimeUtc.Ticks)"
        } | Sort-Object)
    }
    function Hash([string]$text){[Convert]::ToHexStringLower([Security.Cryptography.SHA256]::HashData([Text.Encoding]::UTF8.GetBytes($text)))}
    $population="Unrelated|A|A`nUnrelated|B|B"
    $outcomes="Unrelated|A|A|Passed`nUnrelated|B|B|Passed"
    $retained=@([ordered]@{file='analyzers.txt';bytes=0})
    foreach($file in @('observed.trx','operations.fixture.tsv','step.abcdefgh','step.abcdefgh.resources')){
        $retained += [ordered]@{file=$file;bytes=[Text.Encoding]::UTF8.GetByteCount($inputs[$file])}
    }
    $bytes=($retained | ForEach-Object {$_.bytes} | Measure-Object -Sum).Sum
    $omitted=@([ordered]@{file='zz-huge.payload';bytes=134217729})
    $inventory=@($retained)+@($omitted)
    $expectedLines=@(
        '### CI telemetry',
        "Times overlap across tests, helpers, analyzers and parallel jobs. CPU below is GNU time's reaped-command scope; detached servers are visible only in resource snapshots.",
        '| Phase | wall s | user s | system s | exit |',
        '|---|---:|---:|---:|---:|',
        '| fixture (step.abcdefgh) | 2 | 1 | 0.5 | 37 |',
        ('TRX `observed.trx`: 2 rows; counters valid=True; peak active rows=2; last class=Unrelated (span 1.00s); identity SHA256='+ (Hash $population)+'.'),
        'Helper owner/case: 3 observed invocations (32,768-record host cap), 8.0 inclusive ms; known current-thread allocated bytes sum=150; unknown allocation rows=1. Nested/parallel scopes overlap; sums are not exclusive totals.',
        'Resource `step.abcdefgh.resources`: 3 snapshots; shared-cgroup CPU delta=200 us; throttle-event delta=2. Shared-cgroup memory peak observed bytes=3145728 (unknown snapshots=0); I/O read/write byte deltas=2000/4000; PSI some total deltas cpu/memory/io us=60/15/10. VM MemAvailable minimum observed KiB=7000 (unknown snapshots=0); VM PSI some total deltas cpu/memory/io us=4/6/4. Gauges are sampled; shared scopes are not exclusive job totals; gaps/resets/scope changes make interval deltas unknown.',
        "Artifact inputs: 6 files, $($bytes+134217729) bytes before pruning/upload. Upload/download action durations: unknown in this step; obtain completed job step timestamps from GitHub Jobs API.",
        'Environment: see environment.txt for actual revision, PR head, main/full versus PR/sampled, SDK/image/model/affinity. Raw .resources counters retain VM/shared-cgroup/process scopes; unknown is not zero. See trace-status for observed phase and profiler version.',
        "Retained evidence: 5 files, $bytes bytes; omitted: 1 files, 134217729 bytes. Generated summaries and omission ledger excluded."
    )
    $wanted=($expectedLines -join "`n")+"`n"
    # Checks one caller's whole output: Markdown, JSON, job summary (when set), pruning and the file population.
    function Assert-Summary([string]$caller,[string]$job,[string]$jobBefore,[string[]]$jobFiles){
        $root=Join-Path $caller 'artifacts/ci-performance-telemetry'
        $missing=@('summary.md','summary.json','omitted.tsv' | Where-Object {-not (Test-Path -LiteralPath (Join-Path $root $_))})
        if($missing.Count){throw "Summary outputs missing in '$caller': $($missing -join ', ')"}
        $expected=[ordered]@{
            phases=@([ordered]@{file='step.abcdefgh';values=[ordered]@{action='fixture';wall_seconds='2';user_seconds='1';system_seconds='0.5';exit='37'}})
            reports=@([ordered]@{File=[IO.Path]::GetFullPath((Join-Path $root 'observed.trx'));Count=2;Valid=$true;Population=(Hash $population);Outcomes=(Hash $outcomes);PeakConcurrency=2;LastClass='Unrelated';AllPassed=$true;LastClassSpanSeconds=1})
            inventory=$inventory
            retention=[ordered]@{retained=$retained;omitted=$omitted}
        }
        $actual=[IO.File]::ReadAllText((Join-Path $root summary.md)).ReplaceLineEndings("`n")
        if($actual -cne $wanted){throw "Whole Markdown differs. Actual:`n$actual`nExpected:`n$wanted"}
        $data=Get-Content (Join-Path $root summary.json) -Raw | ConvertFrom-Json
        if(($data | ConvertTo-Json -Depth 20 -Compress) -cne ($expected | ConvertTo-Json -Depth 20 -Compress)){throw 'Whole JSON differs'}
        if($job){
            if(-not (Test-Path -LiteralPath $job)){throw "Job summary missing at '$job'"}
            if([IO.File]::ReadAllText($job).ReplaceLineEndings("`n") -cne "$jobBefore$wanted"){throw 'Job summary differs from one append of the retained summary'}
        }
        if(Test-Path (Join-Path $root 'zz-huge.payload')){throw 'Oversized input survived pruning'}
        if([IO.File]::ReadAllText((Join-Path $root omitted.tsv)).ReplaceLineEndings("`n") -cne "134217729`tzz-huge.payload`n"){throw 'Omission population differs'}
        $files=@(Get-ChildItem -LiteralPath $caller -Recurse -File | ForEach-Object {[IO.Path]::GetRelativePath($caller,$_.FullName).Replace('\','/')} | Sort-Object)
        $wantedFiles=@(@($retained.file)+'omitted.tsv'+'summary.json'+'summary.md' | ForEach-Object {"artifacts/ci-performance-telemetry/$_"})+$jobFiles | Sort-Object
        if(($files -join "`n") -cne ($wantedFiles -join "`n")){throw "Caller files differ. Actual:`n$($files -join "`n")`nExpected:`n$($wantedFiles -join "`n")"}
    }

    # The poisoned caller pin is real: the host refuses it before any SDK runs, whichever SDKs are installed.
    # A malformed file is no poison: the host ignores it and picks the newest SDK, whose CLI may ignore it.
    $callerPin=Join-Path $sandbox 'global.json'
    [IO.File]::WriteAllText($callerPin,'{ "sdk": { "version": "1.0.100", "rollForward": "disable" } }')
    Push-Location $sandbox
    try { $poisoned=(& dotnet --version 2>&1 | Out-String); $poisonedStatus=$LASTEXITCODE } finally { Pop-Location }
    $refusal=@('A compatible .NET SDK was not found','Requested SDK version: 1.0.100',"global.json file: $callerPin")
    if($poisonedStatus -eq 0 -or @($refusal | Where-Object {-not $poisoned.Contains($_)}).Count){throw "Caller global.json was not refused by the host (exit $poisonedStatus):`n$poisoned"}
    $major=(Get-Content (Join-Path $repo 'global.json') -Raw | ConvertFrom-Json).sdk.version.Split('.')[0]
    Push-Location $repo
    try { $pinned=(& dotnet --version 2>&1 | Out-String).Trim(); $pinnedStatus=$LASTEXITCODE } finally { Pop-Location }
    if($pinnedStatus -ne 0 -or -not $pinned.StartsWith("$major.")){throw "Repository SDK pin $major not selected (exit $pinnedStatus): $pinned"}

    # A dotnet that records each call, to show the early exits make none.
    $shim=Join-Path $sandbox 'shim bin'
    [IO.Directory]::CreateDirectory($shim) | Out-Null
    $calls=(Join-Path $sandbox 'shim calls.txt').Replace('\','/')
    [IO.File]::WriteAllText((Join-Path $shim 'dotnet'),"#!/usr/bin/env bash`nprintf 'called\n' >> '$calls'`nexit 1`n")
    if(-not $IsWindows){[IO.File]::SetUnixFileMode((Join-Path $shim 'dotnet'),[IO.UnixFileMode]'UserRead,UserWrite,UserExecute')}
    $env:PATH="$shim$([IO.Path]::PathSeparator)$($saved.PATH)"
    try {
        & $shell -c 'dotnet --version' | Out-Null
        if($LASTEXITCODE -ne 1 -or [IO.File]::ReadAllText($calls) -cne "called`n"){throw 'The recording dotnet is not the one the shell finds'}
        [IO.File]::Delete($calls)
        $absent=Join-Path $sandbox 'caller without input'
        [IO.Directory]::CreateDirectory($absent) | Out-Null
        $preseed=Join-Path $absent 'job summary.md'
        [IO.File]::WriteAllText($preseed,"preseeded`n")
        $env:GITHUB_STEP_SUMMARY=$preseed
        $before=Get-Files $absent
        Push-Location $absent
        try { & $shell $script; $status=$LASTEXITCODE } finally { Pop-Location }
        if($status -ne 0 -or (Test-Path -LiteralPath $calls) -or ((Get-Files $absent) -join "`n") -cne ($before -join "`n")){throw 'Missing input called dotnet or changed output'}
        $disabled=New-Caller 'caller disabled'
        [IO.File]::WriteAllText((Join-Path $disabled 'job summary.md'),"preseeded`n")
        $env:GITHUB_STEP_SUMMARY=Join-Path $disabled 'job summary.md'
        $env:CI_PERF_DISABLED='1'
        $before=Get-Files $disabled
        Push-Location $disabled
        try { & $shell $script; $status=$LASTEXITCODE } finally { Pop-Location }
        if($status -ne 0 -or (Test-Path -LiteralPath $calls) -or ((Get-Files $disabled) -join "`n") -cne ($before -join "`n")){throw 'Disabled telemetry called dotnet or changed output'}
    } finally {$env:PATH=$saved.PATH}

    # An absolute destination that does not exist yet.
    $caller=New-Caller 'caller absolute'
    $job=Join-Path $sandbox 'job summaries/absolute summary.md'
    [IO.Directory]::CreateDirectory((Split-Path $job)) | Out-Null
    $env:GITHUB_STEP_SUMMARY=$job
    Invoke-Summarize $caller
    Assert-Summary $caller $job '' @()
    # A relative destination, resolved against the caller and appended to exactly once.
    $caller=New-Caller 'caller relative'
    [IO.Directory]::CreateDirectory((Join-Path $caller 'job dir')) | Out-Null
    [IO.File]::WriteAllText((Join-Path $caller 'job dir/job summary.md'),"preseeded`n")
    $env:GITHUB_STEP_SUMMARY='job dir/job summary.md'
    Invoke-Summarize $caller
    Assert-Summary $caller (Join-Path $caller 'job dir/job summary.md') "preseeded`n" @('job dir/job summary.md')
    if(Test-Path -LiteralPath (Join-Path $repo 'job dir')){throw 'Relative job summary resolved against the repository'}
    # No destination.
    $caller=New-Caller 'caller unset'
    $env:GITHUB_STEP_SUMMARY=$null
    Invoke-Summarize $caller
    Assert-Summary $caller '' '' @()
    'PASS: actual summary/pruning shell under a caller global.json the host refuses; whole Markdown/JSON/job output for absolute, relative and unset destinations, resource scopes, allocations, retained/omitted populations and bytes; disabled and missing input make no dotnet call'
}
finally {
    foreach($name in $saved.Keys){[Environment]::SetEnvironmentVariable($name,$saved[$name])}
    $resolved=[IO.Path]::GetFullPath($sandbox)
    $temporary=[IO.Path]::GetFullPath([IO.Path]::GetTempPath()).TrimEnd([IO.Path]::DirectorySeparatorChar)+[IO.Path]::DirectorySeparatorChar
    if(-not $resolved.StartsWith($temporary,[StringComparison]::OrdinalIgnoreCase)){throw 'Unexpected cleanup path'}
    Remove-Item -LiteralPath $resolved -Recurse -Force
}
