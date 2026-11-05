$ErrorActionPreference='Stop'
$bin=[IO.Path]::GetFullPath("$PSScriptRoot/../../src/Trulic.Compiler.Tests.E2E/bin/Release/net10.0")
Get-ChildItem $bin -Filter 'xunit*.dll' | ForEach-Object {[Reflection.Assembly]::LoadFrom($_.FullName) | Out-Null}
$assembly=[Reflection.Assembly]::LoadFrom((Join-Path $bin 'Trulic.Compiler.Tests.E2E.dll'))
$telemetry=$assembly.GetType('Trulic.Compiler.Tests.E2E.CompilationTelemetry',$true)
$field=$telemetry.GetField('records',[Reflection.BindingFlags]'NonPublic,Static')
$test=$assembly.GetType('Trulic.Compiler.Tests.E2E.CompilationTelemetryTests',$true)
$completed=0
foreach($budget in @(0,32768)) {
    $field.SetValue($null,$budget)
    foreach($name in @('Enabled_RecordsOneAttributedInclusiveOperation','ExhaustedRecorder_FailsOpen')) {
        $test.GetMethod($name).Invoke([Activator]::CreateInstance($test),@())
        if($field.GetValue($null) -ne $budget){throw 'Contract changed its parent budget'}
        "records=$budget $name PASS; parent unchanged"
        $completed++
    }
}
if($completed -ne 4){throw 'Incomplete recorder boundary population'}
'PASS: four isolated parent/child boundary contracts'
