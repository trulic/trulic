# Validation index

Working directory for every new run: C:/Users/ander/.t3/worktrees/trulic/t3-39a17f69. SDK10.0.400, Windows, normal Release outputs. Pinned code77598fcc901e075ba50f0b4164a529e36bc8c90c. TRULIC_GRIDS=sampled; serial MSBuild; node reuse false; shared compilation false; four xUnit threads. No timeout, heap, analyzer or exclusion changes.

R1 RED: dotnet test src/Trulic.Cli.Tests/Trulic.Cli.Tests.csproj -c Release -m:1 -nr:false -p:UseSharedCompilation=false --filter FullyQualifiedName~RegistrationReportTests --logger trx;LogFileName=red.trx --results-directory artifacts/ship-plan-1273/cli-report-registration -- xUnit.MaxParallelThreads=4
Completed native exit1,16 executed/14passed/2failed/0skipped/0aborted. Product source unchanged; untracked test exactly red-test.cs.txt (blob69b57a7dc91da4d39b6e5860650b8b0824ee21c2). red.log/red.trx/red-counters.json retain diagnostics, per-row outcomes and consistent summary counts. This is the complete failing population, not an excerpt.

N1 BEFORE: normal Release dotnet src/Trulic.Cli/bin/Release/net10.0/trulic.dll, with each Args array in native-before.json. Four completed controls; exits[1,-1,1,1]. Whole output logs are named per row. Product code77598fcc, same dirty test only. No source read on invalid kind paths; repeated parse failure occurs before command execution.

X1 CANDIDATE: same test command with --no-restore and filter FullyQualifiedName~RegistrationReportTests|FullyQualifiedName~HelpRenderingTests; logger strict-experiment.trx. Product dirty delta exactly strict-candidate.patch; same temporary test. Completed native exit0,25executed/25passed/0failed/0skipped/0aborted. strict-input-hashes.json binds candidate source and test. strict-experiment.log/TRX/counters retain evidence. This is candidate-only evidence, not a pass of final product source.

N2 CANDIDATE: same four native controls, strict-candidate.patch applied. native-strict.json exits[1,1,1,-1], whole logs per row. Fourth control proves unknown-option policy drift. The source edit is reverted after these runs. Current binaries still contain the candidate experiment; rebuild before further native use.

Original df2 evidence: original-df2/ verbatim files from numeric worker t3-82b4f041. Attribution remains df2b57f5f6406992fa1da27ab86a401ddf316934; no re-execution attribution. source-inputs.json independently records all three source blob IDs across main775/c075/8f/df2. Full CompileCommand differs downstream as original parser-controls.json explains; unchanged settings prefix attribution remains original evidence.

No final-source gate, full CLI suite, bootstrap, citation/doc E2E, valid report outputs or full causal grid is claimed. They remain required after the checkpoint decision. Other OS checks are CI-only. No broad seven-suite/coverage work runs here.

## Resume after parent option-policy authorization

All commands use original working directory and execution settings stated above. Product base is775; candidate runtime diff is one UseStrictParsing line. Test closure is archived in prepared/ with source-hashes.json; policy-red-input.json binds pre-fix test source. None of the new candidate results replaces the first-turn evidence.

PRED: same Release test command as R1, logger policy-red.trx. Full registration21cases, native exit1,15passed/6failed/0skipped/aborted. Four newly red unknown-option command routes and the two prior report cases fail. Root unknown refusal already passes. Product source remains unchanged775 at execution.

PREP: grid-draft, grid-generate2, expanded-candidate and valid-generate retain exact logs/TRX/exits. First three contain authored test-expectation mistakes enumerated in help-checkpoint.md; last is64/64pass exit0 with UPDATE_GOLDENS=1. Generation is preparation, not the final acceptance gate. grid-generate.log records a compilation failure (missing TrulicVersion import); no test execution is inferred for it.

FINAL-CANDIDATE: dotnet test src/Trulic.Cli.Tests/Trulic.Cli.Tests.csproj -c Release -m:1 -nr:false -p:UseSharedCompilation=false --no-build --no-restore --filter 'FullyQualifiedName~RegistrationReportTests|FullyQualifiedName~HelpRenderingTests' --logger 'trx;LogFileName=expanded-final-candidate.trx' --results-directory artifacts/ship-plan-1273/cli-report-registration -- xUnit.MaxParallelThreads=4
Complete exit1,189executed/188passed/1failed/0skipped/0aborted. No golden regeneration. Only compile supported-options help fails. Builds preceding this use normal Release outputs/analyzers and identical serial/thread settings. resume-counters.json cross-checks every per-row count with its TRX summary.

NATIVE-HAPPY: cwd artifacts/ship-plan-1273/cli-report-registration/native-happy, dotnet <checkout>/src/Trulic.Cli/bin/Release/net10.0/trulic.dll compile --report trx=results.trx --report cobertura=coverage.xml. Completed exit0, actual real row+forall2Verified. native-happy.log/.exit and native-happy/results.trx,coverage.xml retain whole console/artifacts. Source is strict candidate bound by prepared/source-hashes.json. native-happy-hashes.json records all original outputs before the following legacy help check.

NATIVE-HELP-FAIL: cwd checkout root, same normal candidate DLL, compile --help --verbose --update-baseline. Native exit0 but actual build executes1128rows instead of help. Whole help-boolean-tail.log/exit; unintended-help-build.patch and unintended-help-mutation-baseline.json archive effects. This invocation was a mistaken unsafe fixture choice. Every generated tracked output is restored to HEAD and source comparison confirms exact restoration. It is not an authorized heavy gate or a passing help check.

LEGACY-HELP: remove runtime config candidate, retain test closure; same Release build/test command as R1 with filter 'FullyQualifiedName~SupportedOptions_PreserveTheirCommandHelp|FullyQualifiedName~HelpRenderingTests', logger legacy-help-control.trx. Complete exit0,13/13pass. Product equals original775. Native same help/boolean invocation from native-happy workspace renders compile help/exit0; legacy-native-help.log/exit. No process termination or library change.

Final tracked source/tests/generated docs/baseline equal775; no implementation or final-source acceptance pass is claimed. Current binaries contain reverted nonstrict product plus temporary test closure from the legacy build. Prepared source/snapshots are archived locally, not installed as failing corpus/CI fixtures. Next validation requires a parent-authorized help-boundary solution, followed by complete affected CLI and appropriate docs/citation/probe E2E checks and independent review.

## Public-seam investigation continuation

Same cwd, pinned775 product input, normalRelease serial build, no shared compiler/node reuse, sampled grids/four xUnit threads. Parent authorizes bounded help/default public-seam work. All dirty source executions are attributed to the archived attempted patch in public-seams-attempt/ and original test closures, not the final restored baseline.

PUBLIC-INVOCATION: dotnet test src/Trulic.Cli.Tests/Trulic.Cli.Tests.csproj -c Release -m:1 -nr:false -p:UseSharedCompilation=false --no-restore --filter FullyQualifiedName~PublicInvocationProbeTests --logger 'trx;LogFileName=public-invocation.trx' --results-directory artifacts/ship-plan-1273/cli-report-registration -- xUnit.MaxParallelThreads=4. Complete exit0,1/1pass; the fact iterates four no-op help shapes. Public-root-default-0..3.log preserve whole help output with the ambient Swedish locale/80column console. They are mechanism evidence, not the production help golden.

ROOT-ATTEMPT: same command with filter RegistrationReportTests|HelpRenderingTests, logger root-invocation-draft2.trx. Complete exit1,189executed/187passed/2failed/0skipped/aborted. Only two authored expectations retaining the old compile-prefix diagnostic context fail; the public invocation's context is relative to its selected app. Existing help golden, real reports and proof artifacts pass. Initial root-invocation-draft.log is a build failure from blocking task operations in tests; no tests execute and no analyzer policy changes.

HELP-AXIS: same command, UPDATE_GOLDENS=1, filter MissingValuesAndUnsupportedCommandOptions|ReportHelp_DoesNotReadSource|DeclaredOptions, logger help-boundaries.trx. Complete exit1,692rows/691passed/1failed. All690help rows and the independent population control pass. The missing-value expectation fails. No malformed-output golden is accepted. Help expected output compares the complete option-bearing page with the independently golden-pinned bare compile help page; this replaces the earlier candidate snapshot that incorrectly listed the root commands on a compile help page.

REAL-MISSING: same command with filter MissingValuesAndUnsupportedCommandOptions, logger parse-errors-generate.trx. Complete exit1,1row/0passed/1failed. --report without a value yields exit1 with the inserted marker as its malformed value. Poisoned fixture refuses before source read. The attempted parser-output generation stops before any golden write.

PUBLIC-MISSING: same command with filter FullyQualifiedName~PublicMissingValueProbeTests, logger public-missing-value.trx. Complete exit1,3rows/1passed/2failed/0skipped/aborted. Leaf/root-default no-op apps each execute at37 with an invented required value; branch-default refuses at-1. Exact observations in missing-public-*.log. Source/package hashes: public-seams-attempt/source-hashes.json. No real init or source-writing command runs. Public-seams-counters.json independently reconciles all per-row totals/outcomes with TRX summary counters.

RESTORED-BUILD: dotnet build src/Trulic.Cli.Tests/Trulic.Cli.Tests.csproj -c Release -m:1 -nr:false -p:UseSharedCompilation=false --no-restore, log restored-baseline-build.log, captured exit restored-baseline-build.exit. Source/tests/docs restored to original tracked baseline before the command. This rebuild prevents later use of stale attempted binaries; it is not a behavior-fix acceptance gate.

No new native parser/help experiments use the repo's real source or write-capable flags. All public-shape commands are no-op test seams. Full affected CLI/doc/citation/E2E acceptance remains blocked by the demonstrated library defect; no broad heavy gate, dependency change or external action occurs.
