# Inference conversion hot-path spike

Branch: `spike/inference-conversion-hot-path`.
Worktree: `C:/Dev/trulic-inference-conversion-spike`.
Baseline: `5a3c3a373d6de819a74b0aba5549a9073b94010b`, the main commit used for the local investigation.

## Objective

Reduce the cost of `HostInference.Violations` and `HostInference.Classify` in `src/Trulic.Compiler.Tests.E2E/EmittedCodeInferenceGateTests.cs`. Preserve the complete inference gate and every corpus row. The [follow-up measurements](local-ci-performance-followup-2026-11-02.md#exact-query-attribution) identify `SemanticModel.GetConversion` as the dominant query; the [first report](local-ci-performance-2026-11-02.md) records the environment and full-suite limitations.

## Investigation and implementation

1. Retain the current implementation as an independent oracle during the spike.
2. Prototype conversion discovery through bound operations or another Roslyn-owned semantic traversal. Do not infer conversions from Trulic types or syntax alone.
3. Compare complete ordered violation records, including kind, file, line, and text, across every corpus program and deliberately invalid host fixtures. Check multiplicity, not only set membership.
4. Cover implicit user-defined conversions, explicit casts, generic inference, open type parameters, lambda parameters, nested expressions, and the host-implementation exclusion. Inspect every executable root the candidate traverses; reject unfamiliar roots instead of silently omitting them.
5. Demonstrate that regression fixtures fail when the relevant detection is disabled. Keep the negative controls and the full corpus gate in the resulting implementation. The slow full-corpus oracle is spike evidence, not automatically a permanent second CI pass.
6. Measure baseline and candidate in alternating fresh-process runs. Compare exact executed populations and outcomes, elapsed time, allocations, and memory. Keep coverage settings consistent within each comparison.

## Local commands

```powershell
$env:TRULIC_GRIDS = 'sampled'
dotnet build src/Trulic.Compiler.Tests.E2E/Trulic.Compiler.Tests.E2E.csproj -c Release
dotnet test src/Trulic.Compiler.Tests.E2E/Trulic.Compiler.Tests.E2E.csproj --no-build -c Release --filter 'FullyQualifiedName~Trulic.Compiler.Tests.E2E.EmittedCodeInferenceGateTests' --logger 'trx;LogFileName=inference.trx' --results-directory artifacts/spike
```

Check the process exit status and actual test population after each command. The baseline focused class passes; the full Windows E2E baseline has three recorded line-ending failures. Do not suppress those failures or confuse them with a regression from this spike.

Raw evidence: `C:/Dev/trulic/artifacts/local-ci-performance-followup-2026-11-02.zip`.
Existing measurement scripts and an unchanged built baseline: `C:/Dev/trulic-perf-local-20261102/artifacts/local-perf/`.

The local implementation and measurements are recorded in [the results note](inference-conversion-results.md). The user subsequently requests a PR for the implementation and evidence. The change preserves the CI configuration, all gate assertions, and all coverage thresholds.
