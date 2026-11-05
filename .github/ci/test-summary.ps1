$ErrorActionPreference='Stop'
$root=Join-Path ([IO.Path]::GetTempPath()) ([guid]::NewGuid().ToString('N'))
[IO.Directory]::CreateDirectory($root) | Out-Null
try {
    $phase="action=fixture`nwall_seconds=2`nuser_seconds=1`nsystem_seconds=0.5`nexit=37`n"
    [IO.File]::WriteAllText((Join-Path $root 'step.abcdefgh'),$phase)
    dotnet run --project "$PSScriptRoot/../../eng/ci-telemetry/Summary.csproj" -c Release -- $root
    if($LASTEXITCODE -ne 0){throw 'Summary command failed'}
    $data=Get-Content (Join-Path $root summary.json) -Raw | ConvertFrom-Json
    if((($data.PSObject.Properties.Name | Sort-Object) -join ',') -ne 'inventory,phases,reports'){throw 'Unknown/missing summary fields'}
    if($data.phases.Count -ne 1 -or $data.reports.Count -ne 0){throw 'Wrong phase/report population'}
    $entry=$data.phases[0]
    if($entry.file -ne 'step.abcdefgh'){throw 'Phase identity missing'}
    if((($entry.values.PSObject.Properties.Name | Sort-Object) -join ',') -ne 'action,exit,system_seconds,user_seconds,wall_seconds'){throw 'Phase fields drift'}
    if($entry.values.action -ne 'fixture' -or $entry.values.wall_seconds -ne '2' -or $entry.values.user_seconds -ne '1' -or $entry.values.system_seconds -ne '0.5' -or $entry.values.exit -ne '37'){throw 'Phase values drift'}
    if($data.inventory.Count -ne 2){throw 'Wrong inventory count'}
    $input=$data.inventory | Where-Object file -eq 'step.abcdefgh'
    if($input.bytes -ne [Text.Encoding]::UTF8.GetByteCount($phase)){throw 'Wrong artifact bytes'}
    $empty=$data.inventory | Where-Object file -eq 'analyzers.txt'
    if($empty.bytes -ne 0){throw 'Wrong analyzer bytes'}
    $markdown=Get-Content (Join-Path $root summary.md)
    if($markdown.Count -ne 7 -or $markdown[4] -ne '| fixture (step.abcdefgh) | 2 | 1 | 0.5 | 37 |'){throw 'Phase missing from rendered summary'}
    'PASS: actual summary process, whole JSON field populations, values, byte inventory and rendered phase'
}
finally {
    $resolved=[IO.Path]::GetFullPath($root)
    $temporary=[IO.Path]::GetFullPath([IO.Path]::GetTempPath()).TrimEnd([IO.Path]::DirectorySeparatorChar)+[IO.Path]::DirectorySeparatorChar
    if(-not $resolved.StartsWith($temporary,[StringComparison]::OrdinalIgnoreCase)){throw 'Unexpected cleanup path'}
    Remove-Item -LiteralPath $resolved -Recurse -Force
}
