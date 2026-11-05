# Step 1 native validation

Working directory C:/Users/ander/.t3/worktrees/trulic/t3-82b4f041. Windows, PowerShell, .NET SDK 10.0.400; verification project uses its committed runsettings. Base fe42ff6cad3042279cdc0606c42f9a9d6d23f946 plus step1-tested.patch, SHA256 c695945f190763e4a60623ecdaf27a6d0057e523af93806e901703112a98f87a. step1-source-identity.json pins the three source files. Final successful runs use this source; only artifact files change afterward. Do not relabel these dirty-source runs as execution on the later commit.

All test commands run `dotnet test src/Trulic.Verification.Tests/Trulic.Verification.Tests.csproj -c Release`, with `--logger 'trx;LogFileName=<ID>.trx' --results-directory artifacts/ship-plan-1273/numeric-domain`. Complete output is <ID>.log, native report <ID>.trx and immediate captured process status <ID>.exit. Native counters for every completed attempt are in step1-native-counts.json; missing TRX means no completed test run.

| ID | Additional command arguments | Exit | Executed / passed / failed / skipped |
|---|---|---:|---|
| step1-red-valid | --filter FullyQualifiedName~SharedDefectEquivalenceTests | 1 | 6 / 2 / 4 / 0 |
| step1-domain-red | --filter FullyQualifiedName~Equivalence_QuantifiesOnlyDeclaredRuntimeInputs | 1 | 1 / 0 / 1 / 0 |
| step1-fragment6 | --filter 'FullyQualifiedName~SharedDefectEquivalenceTests\|FullyQualifiedName~MutationProofAndEquivalenceTests\|FullyQualifiedName~SmtDefectFreedomTests' | 0 | 89 / 89 / 0 / 0 |
| step1-affected | TRULIC_GRIDS=sampled; --no-build --filter 'FullyQualifiedName~Trulic.Verification.Tests.Smt\|FullyQualifiedName~Trulic.Verification.Tests.Mutation' | 0 | 2265 / 2265 / 0 / 0 |

All final counts are native TRX counters with no aborted, not-executed or pending results. The affected run contains exactly 14 SharedDefectEquivalenceTests cases; all pass. The build inside fragment6 compiles the verification project and its compiler/generator/execution dependencies in Release with no warnings or errors. Final diff whitespace check passes.

Red evidence:
- step1-red-valid runs the six initial valid fixtures against unfixed fe42 production code. Abs reports Refused/TRULIC3016 instead of Proved; introduced/removed/differently located fault-domain controls expose the missing comparison. Two existing behaviors already pass. No invalid analysis fixture is used as evidence.
- step1-domain-red adds the runtime-domain control to an intermediate implementation: it reports Disproved with n=9223372036854775808, outside Integer. The final runtime-width assumption fixes it.
- step1-fragment4 exposes a unilateral candidate-own-check fault classification on identical checked functions. The final floor partition leaves own-check arithmetic to the existing safety check and returns the expected refusal.

Attempt dispositions (logs retained locally): step1-red and step1-green fail all six initial fixtures for missing happy-path verify rows; they are invalid-fixture attempts, not regression proof. step1-green-valid passes 6/6. step1-fragment passes 74/83: eight bounded-integer default-strategy limits plus a malformed same-line row fixture. step1-disproof-debug reproduces one strategy limit alone. step1-fragment2 passes 83/83 on an intermediate conditional-width design. step1-fragment3 fails compilation because a public theory uses an internal enum parameter; no tests run. step1-fragment4 passes 86/88: the own-check partition bug and an incorrect expectation that identical multiplication by 0.1 must refuse. The precision control now uses the known-refused Decimal division construct; no multiplication behavior changes. step1-fragment5 passes 88/88 before the runtime-domain control. step1-domain-green passes 14/15: domain fixed but bounded default strategy still refuses one existing case. Reuse of coreFallback fixes that case; final fragment6 and affected supersede the intermediate runs. No budget increase, solver-worker edit or broad fallback policy change occurs.

E1/E2: Abs, five asymmetric/different-success controls, checked/callee/branch controls and actual MutationRunner pipeline; existing exact witness, check-edit, rejection payload and subject-kind tests. E3: ordinary forall refusal and Decimal-division refusal plus the entire affected SMT suite. E4: native counters, source identity, red records and unchanged 12 acceptances. Existing MutationPolicyAdapterTests run in the affected selection and retain full outcome/denominator mapping checks.

No root compile, baseline/docs regeneration, other OS checks or full repository gate ran in this phase. Those remain integration work under explicit user scope. The narrower fragment runs follow code changes or diagnosed failures; the broad affected run executes once on the final source.
