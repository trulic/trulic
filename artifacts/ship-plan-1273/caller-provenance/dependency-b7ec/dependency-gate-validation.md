# CP1/CP2 final native validation

Clean checkpoint: b7ecbba4f9687157a529f7669215723f5a8e3f86. Production/test source: f45ad177cdc2636104eb5d5a535a376ae3fd351b, based on approved2be30580. The b7 follow-through adds only the required harness audit row and its state receipt. source-delta.json pins all37 changed paths and hashes against2be; the complete C# source remains identical to f45. Main2f30684a and approved010bc/f992/f612 remain ancestors. No rewrite, other checkout mutation or external action occurred.

Native Windows; Release; normal analyzers; sampled grids; DOTNET_PROCESSOR_COUNT=4; xUnit.MaxParallelThreads=4; repository runsettings; no heap/deadline changes, filters that exclude dependency failures, or other-OS restart. Usage unavailable.

| Gate | Actual execution attribution | Native result |
|---|---|---|
| Normal solution build | Cleanf45; dotnet build src/Trulic.sln -c Release --no-restore -m:1 -nr:false -p:UseSharedCompilation=false | Exit0;0warnings/0errors |
| Compiler affected output/domain checks | Cleanf45; Doc,CheckOwner,TransitionCoverage,NumericArithmeticDomain selection |463passed;exit0 |
| Verification full, SMT shard | Cleanf45; fresh collector |2091passed;exit0 |
| Verification full, remaining shard | Cleanf45; fresh collector |1519passed;exit0;total3610,including32new cases |
| LSP full | Cleanf45; fresh collector |1239passed;exit0 |
| CLI full | Cleanf45 |298passed;exit0,including4new persistence cases and existing strict persisted severity controls |
| Full E2E initial attempt | Cleanf45; preserved under f45-e2e-registration-failure |48202passed/1failed/0skipped;exit1;only missing required new-class audit registration |
| Required audit/citation/prose/output selection | f45binaries with proposed audit row; source patch recorded |69passed;exit0 |
| Full E2E retake | Cleanb7; identical normalf45 C# binaries; fresh collector |48203passed/0failed/0skipped;exit0;no exclusions |
| BDN discovery and complete smoke | Cleanb7; identical normalf45 binaries |39classes/182methods,exact independent per-class mapping;21injection/5value-set controls;both exits0 |
| Source format | Cleanb7 |36files,nothing to fix;exit0 |
| Root cold/warm | Cleanb7; own cache safely archived before cold run |Both exits0;1130cases=1129Verified+1existingRefused;0newvariants/0changed declarations/0survivors;all42artifact hashes equal preflight and each other |

Native rows and every summary counter agree. gate-native-counts.json pins six passing reports, their hashes/exits, complete current runtime populations and independent discovery method sets. Existing full-project case multisets lose no cases; verification adds exactly32 from the new class,CLI adds exactly4 from the new persistence method. The compiler selection is explicitly a subset of the retained full12360 population. Deferred theories/console escaping limit discovery display-name equality; exact runtime case multisets supply case identity. The69 registration checks overlap full E2E and are not additional unique cases. Finalize-evidence.py also validates original failed E2E counters and root TRX counters independently; all failed evidence remains present.

final-gate.ps1 and gate-commands.jsonl preserve build/test/collector commands and source attribution. Tests use dotnet test src/<project>/<project>.csproj -c Release --no-build --no-restore --results-directory <this-directory> --logger trx;LogFileName=<report>.trx -- xUnit.MaxParallelThreads=4 RunConfiguration.TreatNoTestsAsError=true, with the recorded SMT/remaining or compiler filters. dotnet-coverage collect -f cobertura -o <report.xml> wraps the four affected lanes. finish-gate.ps1 records the audit-only E2E follow-through and complete benchmark commands. Each native exit is captured immediately. No old run is renamed as a new-head execution.

## Red/green and bounded cause grid

validation.md and preflight-native-counts.json retain original before-fix reds, fixture investigation limits and exact native exits. The final replay of the unfixed expression walk/reference selector fails24of32identity cases and4of4persistence cases; the eight passing controls remain counted. The internal visibility bridge only permits the new caller to compile; it supplies no repaired behavior. sensitivity-restoration.json pins finally-restored bytes. Final green32/32 and4/4; clean full-suite runs above include all36 cases.

The grid crosses checked alias/shape/entity owners with legal same-name functions and equal/different edits, checked rejection conditions/payloads, command/fact roots and overloads, cold/warm/unchanged persistence, named function rows, real proof/sample claim hosts, nested fact rows, host forms, all four result states, exact evidence-kind/outcome counts and constructor/default/clone behavior. Fact-list forall and named transition calls reject; sampled union bindings and sampled record-return hosts refuse. Successful record-host proofs and creation samples are covered. The repair does not widen grammar, SMT, sampler or credit semantics. Native root TRX serializes entry/source/status, not TargetFunction; the committed real-VerifyRun grid asserts originalhost+entry+kind against actual recorded results.

## Five-report coverage and retained inputs

The workflow independently names exactly unit.xml,lsp.xml,verification-smt.xml,verification-rest.xml,e2e.xml. Unit is the actual010bc collector, retained because Compiler/Runtime/unit source/project/package closure is unchanged. The schema changes only two descriptions; complete schema shape equality and fresh compiler output tests cover that input. Three collectors execute atf45; E2E executes atb7 with identicalf45 C# inputs. coverage-inputs.json pins all five hashes. ReportGenerator5.5.11 merges them twice and compares all six totals:278103/284674lines,104235/114778branches;97.69%/90.81%,above unchanged97%/90.5%bars. Both merges exit0 and all six totals match. See coverage-result.json and coverage-impact.md. C# test/source coverage is separate from Trulic trust counts.

Retained-source-proof.json and managed-retention.json bound unchanged whole closures and corroborate six unchanged managed bodies/signatures. Retain the actual approved010/saved-merge full compiler12360,Framework184,Analyzers69,Node22extension463 lint/test/bundle,packages/adopter37files/2659649bytes,bootstrap15/staged-doc35 checks and platform inputs; these are applicability proofs, not new executions or new package hashes. No compiler/runtime/Execution/source-generator/analyzer/Testing/extension/workflow/config/F3 source changes. Fresh full E2E retakes affected workflow/docs/schema/output/citation/prose surfaces. F3's actual2be native46-invocation comparer contract and four shell syntax checks remain attributable there. Linux ABBA/resource/signal and other OS jobs remain required CI-only, not waived or locally passed.

## Root attribution and remaining requirement

root-attribution.json,baseline-owner-deltas.json,reference-deltas.json and all-doc-leaf-deltas.json explain every root delta:44Owners arrays at21subjects (24check/17command/3fact),14reference-target leaves for2existing claims,161mutation ownership/list/count leaves,11changed root files. All294 Logic/Rows/count objects and609variant verdict/provenance objects remain unchanged. gate-root-applicability.json independently checks complete system/module lists and each of188modeled owner lists against the baseline, all12whole migration objects against f992measurement, historical12active+retired6=13 identities,CC623/coverage651unchanged,no Accepted/Reason root key and all42hashes. Cold/warm replay remeasures nothing and retains sampled diagnostic provenance. The doc schema stays0.32;baseline stays0.4/catalog2.

The distinct population requirement remains BLOCKED pending explicit extension2 authorization:605modeled owner memberships+4module-only extern-check variants=609. Both Standard.Security externs keep their two measured row-distinguished variants at module/system scope. This is not accepted omission or complete conservation. No descriptor/CC/host-body source expansion is made. extern-descriptor-next-slice.md gives exact2-owner/4-variant/CC+2proposal and negative controls. Both corrections and extension1 remainCONSUMED; no second extension is inferred.

Authorized CP1/CP2 affected native gate: PASS. Whole item/owner conservation: BLOCKED,not complete. Fresh parent independent delta review is required before replies/push. No current-head remote review/CI success is claimed. gate-result.json supplies the machine summary. Source checkpoint stays clean; post-commit native reports remain local beside committed preflight/disposition evidence so this immutable head is not relabelled.
