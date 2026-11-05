param([string]$SummaryDll="$PSScriptRoot/../../eng/ci-telemetry/bin/Release/net10.0/Summary.dll")
$ErrorActionPreference='Stop'
$root=Join-Path ([IO.Path]::GetTempPath()) ([guid]::NewGuid().ToString('N'))
[IO.Directory]::CreateDirectory($root) | Out-Null
try {
    $fixture=(Get-Content "$PSScriptRoot/fixtures/telemetry.resources" -Raw).ReplaceLineEndings("`n")
    $cases=@(
        @{name='reset/recovery'; text=$fixture; cpu='unknown'; throttle='2'},
        @{name='monotonic'; text=$fixture.Replace('usage_usec 50','usage_usec 200'); cpu='200'; throttle='2'},
        @{name='intermediate gap'; text=$fixture.Replace('usage_usec 50', 'unknown'); cpu='unknown'; throttle='2'},
        @{name='scope return'; text=$fixture.Replace("sample=1`nuptime=5 0`ncgroup_v2_path=/lane", "sample=1`nuptime=5 0`ncgroup_v2_path=/other"); cpu='unknown'; throttle='unknown'; scopeChanged=$true}
    )
    foreach($case in $cases){
        [IO.File]::WriteAllText((Join-Path $root 'step.abcdefgh.resources'),$case.text)
        dotnet $SummaryDll $root
        if($LASTEXITCODE -ne 0){throw "Summary failed: $($case.name)"}
        $line=Get-Content (Join-Path $root summary.md) | Where-Object { $_.StartsWith('Resource ') }
        $memory=if($case.scopeChanged){'unknown (unknown snapshots=3)'}else{'3145728 (unknown snapshots=0)'}
        $io=if($case.scopeChanged){'unknown/unknown'}else{'2000/4000'}
        $expected='Resource `step.abcdefgh.resources`: 3 snapshots; shared-cgroup CPU delta='+$case.cpu+' us; throttle-event delta='+$case.throttle+'. Shared-cgroup memory peak observed bytes='+$memory+'; I/O read/write byte deltas='+$io+'; PSI some total deltas cpu/memory/io us=unknown/unknown/unknown. VM MemAvailable minimum observed KiB=unknown (unknown snapshots=3); VM PSI some total deltas cpu/memory/io us=unknown/unknown/unknown. Gauges are sampled; shared scopes are not exclusive job totals; gaps/resets/scope changes make interval deltas unknown.'
        if($line -cne $expected){throw "$($case.name): $line"}
    }
    $rich=(Get-Content "$PSScriptRoot/fixtures/telemetry-summary.resources" -Raw).ReplaceLineEndings("`n")
    $normal='Resource `step.abcdefgh.resources`: 3 snapshots; shared-cgroup CPU delta=200 us; throttle-event delta=2. Shared-cgroup memory peak observed bytes=3145728 (unknown snapshots=0); I/O read/write byte deltas=2000/4000; PSI some total deltas cpu/memory/io us=60/15/10. VM MemAvailable minimum observed KiB=7000 (unknown snapshots=0); VM PSI some total deltas cpu/memory/io us=4/6/4. Gauges are sampled; shared scopes are not exclusive job totals; gaps/resets/scope changes make interval deltas unknown.'
    $extra=@(
        @{name='IO reset/recovery';text=$rich.Replace('rbytes=0','rbytes=100').Replace('rbytes=1000','rbytes=50').Replace('rbytes=2000','rbytes=300');expected=$normal.Replace('=2000/4000','=unknown/4000')},
        @{name='IO device gap';text=$rich.Replace('8:0 rbytes=1000 wbytes=2000','unknown');expected=$normal.Replace('=2000/4000','=unknown/unknown')},
        @{name='PSI reset/recovery';text=$rich.Replace('total=30','total=5');expected=$normal.Replace('=60/15/10','=unknown/15/10')},
        @{name='PSI intermediate gap';text=$rich.Replace("[cgroup/memory.pressure]`nsome avg10=0 total=10", "[cgroup/memory.pressure]`nunknown");expected=$normal.Replace('=60/15/10','=60/unknown/10')},
        @{name='memory intermediate gap';text=$rich.Replace('2097152','unknown');expected=$normal.Replace('3145728 (unknown snapshots=0)','3145728 (unknown snapshots=1)')},
        @{name='VM clock reset';text=$rich.Replace('uptime=0 0','uptime=6 0');expected=$normal.Replace('us=4/6/4','us=unknown/unknown/unknown')}
    )
    foreach($case in $extra){
        [IO.File]::WriteAllText((Join-Path $root 'step.abcdefgh.resources'),$case.text)
        dotnet $SummaryDll $root
        if($LASTEXITCODE -ne 0){throw "Summary failed: $($case.name)"}
        $line=Get-Content (Join-Path $root summary.md) | Where-Object {$_.StartsWith('Resource ')}
        if($line -cne $case.expected){throw "$($case.name): $line"}
    }
    'PASS: independent three-sample reset/recovery, gap, scope return and monotonic resource fixtures'
}
finally {
    $resolved=[IO.Path]::GetFullPath($root)
    if(-not $resolved.StartsWith([IO.Path]::GetFullPath([IO.Path]::GetTempPath()),[StringComparison]::OrdinalIgnoreCase)){throw 'Unexpected cleanup path'}
    Remove-Item -LiteralPath $resolved -Recurse -Force
}
