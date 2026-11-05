# Sampling round 1 repair validation

Native Windows 10.0.26300; .NET SDK 10.0.400; Release. Parent source: 7078e94e2dfcb3f69eda653e19f9b0e5000d45dd. Prior phase evidence/approvals remain historical records. This repair supplies separate source and native counts. No Ubuntu or root artifact remeasurement.

## Red proof

| Run | Observed result | Source attribution |
|---|---|---|
| sampling-r1-conversion-red2 | 2 failed / 2 | Actual reviewed interpreter. Emitted execution returns 9223372036854775808 versus 9223372036854775806; interpreter falsely reports EquivalentBySampling. The agreeing control returns the same emitted result on min/-1/0/1/max but falsely reports Disproved. |
| sampling-r1-foreign-check-red2 | 1 failed / 1 | Central local conversion repair, before foreign check table ownership repair. Imported alias check still creates a shared overflow and hides a real difference. Both emitted programs execute successfully and differ. |
| sampling-r1-grid-red | 15 failed, 2 passed / 17 | Temporarily restore only Eval's raw EvalNode call; retain the conversion helper/API and tests. Every integration cell fails; independent closed-conversion mapping/error controls pass. Restore the recorded fixed interpreter afterwards. |
| sampling-r1-witness-red | 1 failed / 1 | The ordinary witness adapter's imported body loses its internal typed-let conversion. Emitted execution returns a Decimal; the adapter reports Unknown. Read the executing callee's table for these nodes. |

Compilation/namespace errors, invalid default syntax, a UFCS receiver outside the admitted domain and a mixed-type equality calibration are not red regression evidence. The two review repros and the final grid assert clean semantic analysis before invoking Roslyn or the equivalence mechanism.

## Green commands

Commands use `dotnet test <project> -c Release --filter '<filter>' --logger 'trx;LogFileName=<run>.trx' --results-directory artifacts/ship-plan-1273/numeric-domain`. Each captures stdout/stderr in `<run>.log` and `$LASTEXITCODE` immediately in `<run>.exit`. Native per-test outcomes and summary counters must agree, with nonzero executed counts and no aborted run.

| Run | Project / full filter | Native result |
|---|---|---|
| sampling-r1-affected-final | src/Trulic.Verification.Tests/Trulic.Verification.Tests.csproj; FullyQualifiedName~.Mutation\|FullyQualifiedName~.Smt\|FullyQualifiedName~Pipeline\|FullyQualifiedName~VerificationPolicyCorpusTests | 2357 passed, 0 failed/skipped, exit 0 |
| sampling-r1-cli-final | src/Trulic.Cli.Tests/Trulic.Cli.Tests.csproj; FullyQualifiedName~MutationGateTests\|FullyQualifiedName~MutationResults | 48 passed, 0 failed/skipped, exit 0 |
| sampling-r1-probes-citations | src/Trulic.Compiler.Tests.E2E/Trulic.Compiler.Tests.E2E.csproj; FullyQualifiedName~ProbeCorpusTests\|FullyQualifiedName~CitationIntegrityTests\|FullyQualifiedName~ProseSeverityClaimTests | 1479 passed, 0 failed/skipped, exit 0 |

The complete closed conversion grid asserts all seven kinds, five interpreted and two declined, plus five malformed/uninterpretable controls. The final integration grid has eighteen native cases, including both reviewed repros, six stored-slot routes, two imported/UFCS routes, payload, foreign check, two unsupported conversion routes, ordinary forall/pipeline, ordinary imported witness, mapping and error controls. The raw-interpreter red predates the final imported-witness cell; its separate red covers that addition.

The first affected run passed all 2356 cases and the CLI passed all 48. The full probe/index/citation run passed all 1479. The final ordinary imported-witness audit then found one more conversion owner route; affected verification and CLI runs repeat after that source change. The probe classifier uses semantic analysis and emitted host compilation, which the interpreter-only repair does not change. No broad gate is repeated without an input impact.

The final affected run reproduces the unchanged migration verdicts: two Proved, ten EquivalentBySampling, each sampled identity at 1000 attempted/compared with zero exclusions/loss and complete boundaries. All twelve root Accepted identities and historical evidence remain unchanged; the baseline bytes retain SHA-256 7fc9eee8b4aab703423127e094ca1a3b7bb7823631723c4b8729e1af7fd4643f. No root docs or baseline measurement ran. Final source attribution and native counts are in sampling-r1-source-identity.json and sampling-r1-native-counts.json.

The ordinary sampler, SMT, pipeline, policy mappings/counts, mutation execution and CLI grids are affected validation; the integrated repository gate remains a later parent step. The prose scanner retains its previously recorded limitations; runtime diagnostic behavior is protected by the direct CLI tests.

The final citation/prose-only command uses the same E2E project and filter FullyQualifiedName~CitationIntegrityTests|FullyQualifiedName~ProseSeverityClaimTests, with run name sampling-r1-citations-final: 26 passed, zero failures/skips, exit 0. The complete probe/index/classification run precedes the final interpreter-owner extension; the final citation run follows it.

All changed production code and its direct callers compile through the final Release verification/CLI/E2E commands, including Compiler, SourceGenerator, Runtime, Verification.Execution, Verification, BuildTools and LSP. Analyzer warnings fail these builds. git diff --check passes. Shared transition/SMT source, root baseline, schemas and canonical/generated docs have no repair delta.
