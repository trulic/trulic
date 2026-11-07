# Numeric SDK and runtime upgrade gate

Run this gate when upgrading the SDK or runtime. It supplements the full per-project Release/CI checks; it does not replace them.

The [.NET 11 conversion change](https://learn.microsoft.com/en-us/dotnet/core/compatibility/core-libraries/11/decimal-biginteger-floating-point-conversions) affects Decimal/binary-float and BigInteger/binary-float conversions. Correct rounding still loses information. Rebuilding a constant cast can change an older-target assembly. No compatibility switch restores the prior algorithms.

Trulic decodes supplied Decimal bits and constructs exact bounded representations explicitly. The [numeric host-boundary contract](../language-reference.md#314-decimal-precision-scale-and-range) covers opaque scalar, value and key routes; `EmittedCodeExecutionTests` rechecks their exact formats and explicit refusals. A host that converts a binary float to Decimal first supplies that Decimal value; Trulic preserves it and cannot infer its prior provenance. Text or JSON created upstream can lose provenance too. Do not add a legacy floating conversion helper.

## Required matrix

Keep the existing target frameworks during these four cells. Install both SDKs and both runtimes first. An unavailable cell is **not executed**, not passed. Record exact installed versions, source SHA/patch, commands, logs, TRX counters, exit status and completion for each cell.

| Build SDK | Test runtime | Purpose |
| --- | --- | --- |
| Current SDK | Current runtime | Establish the baseline |
| Current SDK | New runtime | Detect runtime conversion changes in existing binaries |
| New SDK | Current runtime | Detect changed constant folding in older-target output |
| New SDK | New runtime | Check their combined behavior |

Select each SDK through `global.json` on the upgrade branch and confirm `dotnet --version` before building. Keep target frameworks unchanged. Save separate build outputs under this checkout's ignored artifacts directory so source-root discovery stays in the checkout. Do not overwrite one SDK's output with another's.

For each SDK, build and run the projects sequentially. Use the same SDK/output path for both runtime runs. With .NET 10 and 11 installed, `LatestPatch` selects the existing target's major version and `LatestMajor` selects the newest installed major. The requested-runtime assertion below rejects an unexpected third runtime or a missing upgrade runtime.

```powershell
$repo = (Get-Location).Path
$buildLabel = 'sdk10' # Use sdk11 for the candidate build, after selecting its exact SDK.
$buildArtifacts = Join-Path $repo "artifacts/numeric-upgrade/$buildLabel"
$projects = @(
  'src/Trulic.Compiler.Tests/Trulic.Compiler.Tests.csproj',
  'src/Trulic.Compiler.Tests.E2E/Trulic.Compiler.Tests.E2E.csproj',
  'src/Trulic.Verification.Tests/Trulic.Verification.Tests.csproj',
  'src/Trulic.Cli.Tests/Trulic.Cli.Tests.csproj',
  'src/Trulic.Lsp.Tests/Trulic.Lsp.Tests.csproj',
  'src/Trulic.Testing.Tests/Trulic.Testing.Tests.csproj',
  'src/Trulic.Analyzers.Tests/Trulic.Analyzers.Tests.csproj'
)
$runtimeDescriptions = @{ '10' = '.NET <installed 10 version>'; '11' = '.NET <installed 11 version>' }
$env:TRULIC_GRIDS = 'sampled'
$env:DOTNET_ROLL_FORWARD = 'LatestPatch'
dotnet --version
dotnet --list-runtimes
foreach ($project in $projects) {
  dotnet build $project -c Release --artifacts-path $buildArtifacts
  if ($LASTEXITCODE -ne 0) { throw "Build failed: $project" }
}
foreach ($runtime in @('10', '11')) {
  $env:TRULIC_EXPECT_RUNTIME_MAJOR = $runtime
  $env:TRULIC_EXPECT_FRAMEWORK_DESCRIPTION = $runtimeDescriptions[$runtime]
  $env:DOTNET_ROLL_FORWARD = if ($runtime -eq '10') { 'LatestPatch' } else { 'LatestMajor' }
  foreach ($project in $projects) {
    $name = [IO.Path]::GetFileNameWithoutExtension($project)
    $results = Join-Path $repo "artifacts/numeric-upgrade/$buildLabel/runtime$runtime/$name"
    dotnet test $project -c Release --no-build --no-restore --artifacts-path $buildArtifacts --logger 'trx;LogFileName=results.trx' --results-directory $results
    if ($LASTEXITCODE -ne 0) { throw "Tests failed: $project on runtime $runtime" }
  }
}
Remove-Item Env:TRULIC_EXPECT_RUNTIME_MAJOR
Remove-Item Env:TRULIC_EXPECT_FRAMEWORK_DESCRIPTION
Remove-Item Env:DOTNET_ROLL_FORWARD
```

Capture full command output and validate every TRX population/counter. A missing TRX or zero matching tests fails the gate even if a command exits zero. Run the current repository's complete local Release gate after the matrix, including extension, benchmark smoke and artifact drift checks. Retarget to the new framework only after the older-target matrix is understood, then run that full gate again.

## Regression owners

- `RationalTests` checks exact Decimal decoding, explicit bounded failures, large integers and requested runtime identity. Its expected fractions use integer coefficients, not affected casts.
- `EmittedCodeExecutionTests` checks exact text/Decimal/JSON input, raw token precision, opaque/nested generic JSON, rejected approximate inputs, exact thirds and emitted arithmetic. Supplied Decimal values with different provenance remain different values.
- `NumericPlatformConversionTests` scans the complete emitted-program corpus for affected casts, constructors, generic math, Convert/IConvertible and numeric JSON getters. Injected controls include a compiler-folded cast. Hand-written extern implementations are outside that generated-code gate and require a separate supplied-value audit.
- Production Rational evidence, sampler, witness replay and mutation tests remain part of the verification project run. Their exact counts and sampled/loss provenance must survive the upgrade.

Cold or expired mutation metadata must trigger current-producer measurement even when committed source hashes match. `MutationGateTests` and `MutationStatusTests` cover the CLI and editor sides; committed counts remain ratchet expectations.

The .NET 11 matrix has not been executed in this change: only .NET 5, 8 and 10 SDKs are installed on the builder machine. Available .NET 10 results and the deliberately mislabeled-runtime negative control are recorded in the Rational plan's validation artifacts. They are not .NET 11 results.

`NumericPlatformConversionTests.UpgradeGate_CoversEveryNativeTestProject` compares this project list with every native test project. Testing and analyzer tests participate because generated boundaries and diagnostics are part of the numeric contract.
