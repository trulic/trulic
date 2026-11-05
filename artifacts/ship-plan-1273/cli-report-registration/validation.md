# Validation index

Working directory for every new run: C:/Users/ander/.t3/worktrees/trulic/t3-39a17f69. SDK10.0.400, Windows, normal Release outputs. Pinned code77598fcc901e075ba50f0b4164a529e36bc8c90c. TRULIC_GRIDS=sampled; serial MSBuild; node reuse false; shared compilation false; four xUnit threads. No timeout, heap, analyzer or exclusion changes.

R1 RED: dotnet test src/Trulic.Cli.Tests/Trulic.Cli.Tests.csproj -c Release -m:1 -nr:false -p:UseSharedCompilation=false --filter FullyQualifiedName~RegistrationReportTests --logger trx;LogFileName=red.trx --results-directory artifacts/ship-plan-1273/cli-report-registration -- xUnit.MaxParallelThreads=4
Completed native exit1,16 executed/14passed/2failed/0skipped/0aborted. Product source unchanged; untracked test exactly red-test.cs.txt (blob69b57a7dc91da4d39b6e5860650b8b0824ee21c2). red.log/red.trx/red-counters.json retain diagnostics, per-row outcomes and consistent summary counts. This is the complete failing population, not an excerpt.

N1 BEFORE: normal Release dotnet src/Trulic.Cli/bin/Release/net10.0/trulic.dll, with each Args array in native-before.json. Four completed controls; exits[1,-1,1,1]. Whole output logs are named per row. Product code77598fcc, same dirty test only. No source read on invalid kind paths; repeated parse failure occurs before command execution.

X1 CANDIDATE: same test command with --no-restore and filter FullyQualifiedName~RegistrationReportTests|FullyQualifiedName~HelpRenderingTests; logger strict-experiment.trx. Product dirty delta exactly strict-candidate.patch; same temporary test. Completed native exit0,25executed/25passed/0failed/0skipped/0aborted. strict-input-hashes.json binds candidate source and test. strict-experiment.log/TRX/counters retain evidence. This is candidate-only evidence, not a pass of final product source.

N2 CANDIDATE: same four native controls, strict-candidate.patch applied. native-strict.json exits[1,1,1,-1], whole logs per row. Fourth control proves unknown-option policy drift. The source edit is reverted after these runs. Current binaries still contain the candidate experiment; rebuild before further native use.

Original df2 evidence: original-df2/ verbatim files from numeric worker t3-82b4f041. Attribution remains df2b57f5f6406992fa1da27ab86a401ddf316934; no re-execution attribution. source-inputs.json independently records all three source blob IDs across main775/c075/8f/df2. Full CompileCommand differs downstream as original parser-controls.json explains; unchanged settings prefix attribution remains original evidence.

No final-source gate, full CLI suite, bootstrap, citation/doc E2E, valid report outputs or full causal grid is claimed. They remain required after the checkpoint decision. Other OS checks are CI-only. No broad seven-suite/coverage work runs here.
