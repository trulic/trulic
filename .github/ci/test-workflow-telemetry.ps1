param([string]$Workflow = "$PSScriptRoot/../workflows/dotnet-tests.yml")
$ErrorActionPreference = 'Stop'
$text = Get-Content $Workflow -Raw
$lanes = [regex]::Matches($text, '(?ms)^  (suites|e2e):.*?(?=^  [a-z][\w-]*:|\z)')
if ($lanes.Count -ne 2) { throw 'Expected exactly suites and e2e' }
foreach ($lane in $lanes) {
    $body = $lane.Value
    $expectedGuard = if ($lane.Groups[1].Value -eq 'e2e') { "always() && (steps.changes.outputs.run == 'true' || steps.changes.outputs.docs == 'true')" } else { "always() && steps.changes.outputs.run == 'true'" }
    foreach ($step in @('Summarize performance evidence', 'Upload temporary performance evidence')) {
        $guard = [regex]::Match($body, "name: $step\r?\n\s+if: ([^\r\n]+)").Groups[1].Value
        if ($guard -ne $expectedGuard) { throw "$($lane.Groups[1].Value) $step guard must cover every telemetry producer" }
    }
    if ([regex]::Matches($body, 'run: bash .github/ci/summarize.sh').Count -ne 1) { throw 'Lane summary missing/duplicated' }
    if ($body.IndexOf('Summarize performance evidence') -ge $body.IndexOf('Upload temporary performance evidence')) { throw 'Summary must precede upload' }
    if ($body -notmatch 'CI_PERF_PR_HEAD:' -or $body -notmatch 'vars.CI_PERF_DISABLED') { throw 'Revision/emergency control absent' }
}
$e2e = ($lanes | Where-Object { $_.Groups[1].Value -eq 'e2e' }).Value
foreach ($required in @('run: bash .github/ci/coverage-pair.sh', '--version 10.0.750501', 'dotnet-coverage collect -f cobertura -o "coverage/e2e-${{ matrix.name }}.xml"')) {
    if (-not $e2e.Contains($required)) { throw "Missing $required" }
}
foreach ($required in @('bash .github/ci/test-sample-resources.sh', 'bash .github/ci/test-deep-active.sh', 'Summary.csproj -c Release -- --self-test', 'test-workflow-telemetry.ps1', 'test-resource-summary.ps1', 'test-coverage-pair.sh', 'test-recorder-budget.ps1')) {
    if (-not $text.Contains($required)) { throw "Contract not connected: $required" }
}
'PASS: both lane integrations, original covered gate, expiry tool and connected contracts'
