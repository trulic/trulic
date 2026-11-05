param([string]$SummaryDll='')
$ErrorActionPreference='Stop'
$repo=[IO.Path]::GetFullPath("$PSScriptRoot/../..")
$sandbox=Join-Path ([IO.Path]::GetTempPath()) ([guid]::NewGuid().ToString('N'))
$root=Join-Path $sandbox 'artifacts/ci-performance-telemetry'
[IO.Directory]::CreateDirectory($root) | Out-Null
try {
    $phase="action=fixture`nwall_seconds=2`nuser_seconds=1`nsystem_seconds=0.5`nexit=37`n"
    $resource=(Get-Content "$PSScriptRoot/fixtures/telemetry-summary.resources" -Raw).ReplaceLineEndings("`n")
    $trx=(Get-Content "$PSScriptRoot/fixtures/diagnostic-wrong-pair.xml" -Raw).ReplaceLineEndings("`n")
    $helper="owner`tcase`t1`t2`t100`t1.25`t100`nowner`tcase`t1`t2`t200`t2.75`t50`nowner`tcase`t1`t2`t300`t4.0`t-1`n"
    $inputs=@{'step.abcdefgh'=$phase; 'step.abcdefgh.resources'=$resource; 'observed.trx'=$trx; 'operations.fixture.tsv'=$helper}
    foreach($file in $inputs.Keys){[IO.File]::WriteAllText((Join-Path $root $file),$inputs[$file])}
    $huge=Join-Path $root 'zz-huge.payload'
    $stream=[IO.File]::Create($huge)
    $stream.SetLength(134217729)
    $stream.Dispose()
    $job=Join-Path $sandbox 'job-summary.md'
    $previous=$env:GITHUB_STEP_SUMMARY
    $disabled=$env:CI_PERF_DISABLED
    $env:CI_PERF_DISABLED='0'
    $env:GITHUB_STEP_SUMMARY=$job
    try {
        if($SummaryDll){
            dotnet $SummaryDll $root
            if($LASTEXITCODE -ne 0){throw 'Original Summary failed'}
        } else {
            $shell=if($IsWindows){Join-Path $env:ProgramFiles 'Git/bin/bash.exe'}else{'bash'}
            Push-Location $sandbox
            try { & $shell "$($PSScriptRoot.Replace('\','/'))/summarize.sh"; $status=$LASTEXITCODE }
            finally { Pop-Location }
            if($status -ne 0){throw 'Actual summarize shell failed'}
        }
    } finally {$env:GITHUB_STEP_SUMMARY=$previous; $env:CI_PERF_DISABLED=$disabled}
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
    $expected=[ordered]@{
        phases=@([ordered]@{file='step.abcdefgh';values=[ordered]@{action='fixture';wall_seconds='2';user_seconds='1';system_seconds='0.5';exit='37'}})
        reports=@([ordered]@{File=[IO.Path]::GetFullPath((Join-Path $root 'observed.trx'));Count=2;Valid=$true;Population=(Hash $population);Outcomes=(Hash $outcomes);PeakConcurrency=2;LastClass='Unrelated';AllPassed=$true;LastClassSpanSeconds=1})
        inventory=$inventory
        retention=[ordered]@{retained=$retained;omitted=$omitted}
    }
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
    $actual=[IO.File]::ReadAllText((Join-Path $root summary.md)).ReplaceLineEndings("`n")
    $wanted=($expectedLines -join "`n")+"`n"
    if($actual -cne $wanted){throw "Whole Markdown differs. Actual:`n$actual`nExpected:`n$wanted"}
    $data=Get-Content (Join-Path $root summary.json) -Raw | ConvertFrom-Json
    if(($data | ConvertTo-Json -Depth 20 -Compress) -cne ($expected | ConvertTo-Json -Depth 20 -Compress)){throw 'Whole JSON differs'}
    if([IO.File]::ReadAllText($job).ReplaceLineEndings("`n") -cne $wanted){throw 'Job summary differs from retained summary'}
    if(Test-Path $huge){throw 'Oversized input survived pruning'}
    if([IO.File]::ReadAllText((Join-Path $root omitted.tsv)).ReplaceLineEndings("`n") -cne "134217729`tzz-huge.payload`n"){throw 'Omission population differs'}
    'PASS: actual summary/pruning shell; whole Markdown/JSON/job output, resource scopes, allocations, retained/omitted populations and bytes'
}
finally {
    $resolved=[IO.Path]::GetFullPath($sandbox)
    $temporary=[IO.Path]::GetFullPath([IO.Path]::GetTempPath()).TrimEnd([IO.Path]::DirectorySeparatorChar)+[IO.Path]::DirectorySeparatorChar
    if(-not $resolved.StartsWith($temporary,[StringComparison]::OrdinalIgnoreCase)){throw 'Unexpected cleanup path'}
    Remove-Item -LiteralPath $resolved -Recurse -Force
}
