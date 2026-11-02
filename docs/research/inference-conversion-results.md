# Inference conversion traversal: local implementation and results

Workspace: `C:/Dev/trulic-inference-conversion-spike`, branch `spike/inference-conversion-hot-path`.
Baseline source: `5a3c3a373d6de819a74b0aba5549a9073b94010b`. The local measurement stage uses no commits, pushes, PRs, or CI dispatches. The user subsequently requests a PR for the implementation and evidence.

## Implementation

`HostInference.ConversionCandidates` walks Roslyn operations at executable roots. Only implicit user-defined conversion operations nominate syntax for the existing `GetConversion` check. The syntax walk still determines diagnostic order, multiplicity, location, truncation, and classification precedence. Invocation-symbol queries, generic inference, unresolved type parameters, lambda parameters, explicit-cast handling, and host-file exclusion retain their existing owners.

The candidate does not decide conversion semantics from syntax. Syntax selects roots and preserves output order; Roslyn operations select possible conversions; the original semantic query decides whether each candidate violates the gate. Parenthesized operands nominate their enclosing parentheses too.

The root inventory includes methods, constructors, operators, accessors, initializers, arrows, attributes, and global statements. Local initializers already belong to statement operations; method/accessor arrows already belong to their declaration operations. Parameter defaults and attributes keep separate queries. Every expression outside the inventory must be an omitted array-size placeholder or type syntax without a Roslyn operation. Otherwise the gate throws. Unsupported primary-constructor base expressions demonstrate this guard, including a bare identifier that Roslyn also represents as type syntax. New root forms need an explicit decision and a fixture.

The unchanged implementation remains in `HostInferenceOracle.cs`. Small invalid fixtures compare complete ordered record lists on normal runs. Set `TRULIC_INFERENCE_ORACLE=1` to compare every corpus row too; normal CI does not pay for that duplicate full walk.

## Reproduction and identity

All shell commands use this spike as cwd. `artifacts/inference-spike/source-identity.json` identifies the two implementation files and the tracked binary diff. The oracle was untracked during measurement, so its separate hash is essential. `implementation.diff` captures the tracked change. The earlier performance reports retain their historical measurements; the spike brief links this result.

Measured implementation SHA-256:

| Input | SHA-256 |
|---|---|
| `EmittedCodeInferenceGateTests.cs` | `fc5df70c934c914aecfbca2b1cb5babfd062f7e93bd7d354103fd6e3ec796e1a` |
| `HostInferenceOracle.cs` | `fd70aa871f9318bd31bc326aca1057ae81aa6ff4f2b792b5c955cf7d620da1a6` |
| Tracked binary diff | `04375bbb9afc19ad2c2420d50b7e7cbc8bc8793946b505af450742a39d2bfe44` |

The oracle body is checked against the baseline Git blob after only the class-name substitution. SDK/environment details are captured in `dotnet-info.txt` beside the raw results.


The copied measurement tool uses the existing psutil installation at `C:/Dev/trulic-perf-local-20261102/artifacts/local-perf/python-tools`. The baseline project is used only with `--no-build`; its assembly locates the unchanged baseline corpus from its own bin path. The candidate assembly locates this spike's corpus. Exact executed identities must agree.

```powershell
$env:TRULIC_GRIDS = 'sampled'
dotnet build src/Trulic.Compiler.Tests.E2E/Trulic.Compiler.Tests.E2E.csproj -c Release --no-restore
$env:TRULIC_INFERENCE_ORACLE = '1'
python artifacts/inference-spike/measure.py equivalence dotnet test src/Trulic.Compiler.Tests.E2E/Trulic.Compiler.Tests.E2E.csproj --no-build -c Release --filter FullyQualifiedName~Trulic.Compiler.Tests.E2E.EmittedCodeInferenceGateTests --logger 'trx;LogFileName=results.trx' --results-directory '{results}'
Remove-Item Env:TRULIC_INFERENCE_ORACLE
python artifacts/inference-spike/compare.py
```

Use new measurement labels for reproduction: the tool refuses existing output directories. `compare.py` records the exact alternating baseline/candidate commands. Both sides use Release, sampled grids, fresh processes, no coverage collector, and the same filter, which excludes only the newly added `Operations_` tests. No build or test workload overlaps another.

## Equivalence and discriminators

The `equivalence` run exits zero: 603 passed, no failures or skips. All 298 corpus programs compare complete ordered violation records against the old implementation. Existing gate assertions and both corpus theories remain intact. Invalid fixtures cover all existing refusal kinds plus conversions in fields, property initializers, arrows, accessors, constructors, nested conditionals, lambdas, and arrays. Explicit casts and excluded host trees have silence checks.

`Operations_PreserveOrderedViolationsAcrossExecutableRoots` compares the full oracle list and asserts exactly eleven implicit conversions. Its nested-parenthesis assignment places `((age))` directly in a `long` slot and preserves all three ordered reports: `((age))`, `(age)`, and `age`. `Operations_DoNotQueryExplicitConversions` asserts that explicit casts nominate no conversion queries. `Operations_RejectAnUncoveredExecutableRoot` asserts the exact rejection for both a composite expression and a bare identifier.

Demonstrated red evidence:

- `red-detection`: disable nomination of user-defined conversions; one selected test fails with an empty candidate list against the oracle's violations.
- `red-explicit`: remove the implicit-operation filter; one selected test fails because explicit casts nominate queries.
- `red-root`: before the semantic type-syntax guard, the composite case passes but the bare-identifier case fails because no exception occurs.
- `parentheses-red`: remove parenthesis propagation; the expanded fixture fails the complete oracle comparison because the two parenthesized reports disappear. The mutation is restored before validation.

The restored nested-parenthesis fixture and the focused, inventory, and citation checks pass all 636 tests in `review-validation`, with no failures or skips and process exit zero.

All mutations are restored. The final equivalence run includes the fixed guard and all four added test rows.

## Measurement results

| Sequential order | Source | Wall seconds | Sampled CPU seconds | Peak tree RSS MiB |
|---|---|---:|---:|---:|
| 1 | baseline1 | 75.027 | 98.516 | 840.24 |
| 2 | candidate1 | 32.066 | 50.438 | 868.26 |
| 3 | baseline2 | 67.138 | 89.031 | 833.82 |
| 4 | candidate2 | 33.077 | 50.078 | 868.74 |

All four processes exit zero with exactly 599 passed tests, no failures or skips. The complete sorted identity/outcome lists agree, not only their counts. Each SHA-256 is `1776091ec108907e7c723ea09aecf464146e17ef9fcdb845124935317ea27e33`.

Mean wall time falls from 71.082 to 32.572 seconds: 54.2% less wall time, or 2.18 times the throughput for this fixed population. Mean sampled CPU falls from 93.773 to 50.258 seconds. Peak RSS increases slightly; this is not evidence of lower peak memory.

A separate instrumented run passes exactly 298 corpus rows, exit zero. Across those rows, the candidate makes 12 `GetConversion` queries, versus 1,095,844 in the earlier baseline attribution. The entire candidate walk sums to 12.084 seconds and 828,436,392 calling-thread allocated bytes (0.772 GiB). The earlier baseline whole-walk measurement sums to 52.369 seconds and 11.043 GiB; these attribution runs are separate observations, not the alternating timing comparison above. The candidate query count includes final semantic checks that nominate no violations.

Instrumentation exists only under ignored artifacts: `prepare-instrumentation.py`, `instrumented.cs`, `uninstrumented.cs`, `query-allocation.jsonl`, and the `query-allocation/` TRX directory. It wraps the actual gate call and counts the actual semantic-query calls. It is removed byte-for-byte, source hashes are checked, and the restored project builds before the broader run.

The full E2E run executes exactly 45,016 tests: 45,012 passed, four failed, no skips; exit 1. It takes 291.643 seconds. Every class count matches baseline except the inference class, which adds four regression rows. Absolute paths and xUnit truncation change some full-suite display identities across workspaces, so this does not establish exact full-suite identity equality. The focused timing comparison does establish exact identity equality.

All three baseline Windows CRLF failures recur with byte-identical failure messages: `EndToEndTests.Governance_MermaidOutput_NotEmpty`, `LifecycleAcceptanceTests.ThePage_ShowsTheDiagram_TheStartNode_TheFinalStates_AndTheMatrix`, and `TransitionHandlesExecutionTests.AFieldMachineWithAStateSeed_HasNoReplay`.

The fourth failure is `DerivedProseClaimTests.TheGovernedCorpus_EqualsTheTrackedSourceAndDocumentationPopulation`: the filesystem includes untracked setup reports and the new source/note, but the Git inventory excludes them. The five initially untracked files receive intent-to-add entries, without a commit or content changes. This includes the three pre-existing setup documents. The affected inventory/citation checks are rerun afterward. No test is suppressed. `broader-comparison.json` captures per-class counts and failure messages; full-suite timing is not a controlled performance comparison.

Inventory/citation recheck: exit zero, exactly 33 passed, no failures or skips. Command: `python artifacts/inference-spike/measure.py inventory-recheck dotnet test src/Trulic.Compiler.Tests.E2E/Trulic.Compiler.Tests.E2E.csproj --no-build -c Release --filter 'FullyQualifiedName~DerivedProseClaimTests|FullyQualifiedName~CitationIntegrityTests|FullyQualifiedName~ProseSeverityClaimTests' --logger 'trx;LogFileName=results.trx' --results-directory '{results}'`. The full suite is not repeated after this Git-index bookkeeping correction.

## Rejected trials and limitations

The first traversal queried nested local initializers separately and included explicit conversion operations. Those redundant roots/queries are removed. The first corpus audit rejected omitted array-size syntax; the inventory now names that non-executable placeholder explicitly. The original fixture has eight violations; the nested-parenthesis assignment adds three reports without changing the gate implementation.

`differential-final` is invalid as candidate evidence: restoration preserved an old source timestamp and MSBuild reused the preceding mutation binary. Its two failures are retained in raw evidence. Source was touched and rebuilt afterward; `equivalence` is the valid final full comparison. Earlier `differential*` runs describe intermediate candidates, not the measured source.

These are shared Windows workstation observations with two fresh processes per side, not hosted CI predictions or statistical significance claims. CPU and peak process-tree RSS are sampled every half second; short-lived processes or peaks can escape observation. Calling-thread allocation excludes other threads. The one-off full oracle comparison is evidence for this source/corpus pair, not a future completeness proof. The root guard and negative fixtures remain executable checks.

Raw evidence root: `C:/Dev/trulic-inference-conversion-spike/artifacts/inference-spike/`. Each measurement directory contains command, exit code, counters, identities, console output, TRX, process samples, and summary JSON. Earlier full baseline evidence is `C:/Dev/trulic-perf-local-20261102/artifacts/local-perf/e2e-uncovered/`.

## Parent review

Review the root inventory and fail-closed policy for unfamiliar host syntax, the retained independent oracle, and the small permanent differential fixtures. Normal runs keep the full 298-program corpus gate and all original assertions, with no duplicate full oracle pass. No compiler production code, coverage setting, concurrency setting, or workflow changes. No production-performance claim follows from this test-helper optimization.

The three unchanged Windows line-ending failures remain outside this spike. The measurement stage leaves the setup documents uncommitted and uses intent-to-add for their index visibility. The PR records those documents with the implementation. The recorded gate hash identifies the measured fixture version, before the nested-parenthesis assignment. The traversal implementation remains unchanged. After instrumentation removal, both files matched their measured hashes; final cleanup then removes one blank line at EOF from the oracle. Its body remains identical. `final-code.diff` includes both code files for review; `implementation.diff` is the original measured tracked-file diff before intent-to-add made the new oracle visible to Git.

Final cleanup: oracle SHA-256 `6be6f27a15ae9e9afc0dc0759cfc831ddd1f2bcb8b984d2f2fd334114787c1f5`; final code diff SHA-256 `4bef15c015500f47fde1add3b9d5c26d45263fa7bb1cfc226302e0c8b67f29e1`. A final Release build passes with zero warnings/errors, and `final-fixtures` executes all six selected walker/root fixtures successfully, exit zero. The only code-file change after measurements is the oracle's EOF whitespace cleanup. `git diff --check` passes. The full E2E run is not repeated for that whitespace edit.
