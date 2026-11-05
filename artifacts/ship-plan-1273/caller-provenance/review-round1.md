VERDICT: CHANGES

Reviewed head: fb9b867c6e80886415886ce3bf0963f95bb2f616.
Base: 2be30580d90f5258573d09c99f7a9754a7791d5f.
Round 1 for the separate caller-provenance cause. Two open blockers; no should or nit findings. This review does not reset the umbrella's consumed allowances.

P1-001 [blocker] src/Trulic.Lsp/Verification/LiveVerificationCoordinator.cs:988 — Open-document snapshots can erase valid workspace history.

The new report callback and pre-edit callback (line 275) construct their closure only from `_modules`. Closed documents are absent from that dictionary. Diagnostic requests can instead supply the complete workspace through `resolutionClosure`. Both routes mutate the same CallerContext. CallerContext.Update (CallerContext.cs:44–45) treats every target absent from its supplied closure as deleted and prunes it globally. An open-document set is not authoritative evidence of deletion.

Reproduction: establish caller history for Lib.Clamp, lose its low outcome through a caller-only edit, and close Lib while keeping its unchanged source in the workspace. Keep an independent, fully judged Sentinel module open. On a subsequent report or edit, Sentinel's open-only CurrentOutcomeCoverage calls Update without Lib and deletes Clamp's history. Reopen Lib with the edited caller still missing the low outcome: complete current coverage has no fresh caller identity with which to restore it. The diagnostic becomes generic even though the unchanged outcome remains unmet. The same mechanism can invalidate an open callee's hash when its dependency is closed and another judged module triggers reconciliation.

Evidence: an in-memory check against the existing Release assemblies seeds one valid Entry with the real DeadOutcomeHashes value for Gate.Lib.Clamp. Update([Gate.Other], []) removes it; Update([Gate.Lib, Gate.Other], []) cannot restore it. Exact observed output:

```text
Before: . Previously reached through Gate.App.Price: Price "price" row at 4:20
After open-only reconciliation:
After full workspace reconciliation:
```

The check exits 0 and writes no files. It uses reflection only to seed the private index, not to change production behavior. It proves the pruning mechanism; the editor lifecycle sequence above follows the inspected callback paths and was not executed as an end-to-end test.

Consequence: R3/R5 retention fails for ordinary closed workspace files. A UI lifecycle event destroys an explanation that must survive while the unchanged outcome remains unmet.

Smallest complete fix: distinguish partial coverage refresh from authoritative workspace reconciliation. Prune missing owners only against a complete current workspace population; update covered owners without globally deleting absent owners. Preserve existing hash invalidation for owners that are present. Add a deterministic closed-callee/unrelated-open-module regression with complete diagnostic populations, and demonstrate it red. No general cache abstraction is necessary.

P1-002 [blocker] src/Trulic.Lsp/Verification/LiveVerificationCoordinator.cs:770 — History commits do not validate that their captured population is still current.

CurrentOutcomeCoverage copies reports under `_gate` at lines 655–659, then computes coverage outside the lock. Its new Update at line 770 reacquires `_gate` but does not compare the captured modules/reports with the current generation. OutcomeObligationRule.Check then mutates the same history again at line 127, through the call at coordinator line 779, outside the coordinator gate. Locking the dictionary prevents collection corruption; it does not prevent an obsolete request from replacing a newer caller set.

Reproduction interleaving: a diagnostic request A captures coverage in which Price takes Clamp's low outcome, then pauses before the history update. A caller-only edit renames Price to Checkout and completes its report. Request/callback B records Checkout as the latest fresh caller set for the unchanged Clamp outcome. A resumes and writes Price from its older snapshot. A later caller edit stops taking the low outcome. Update retains the stale Price set because the outcome is now unmet. The diagnostic names Price instead of the latest verified Checkout row. A stale request can likewise reconcile against an older owner population after a newer invalidation. These are mutations introduced by this diff; the existing scheduler cancellation tests do not exercise history admission from concurrent diagnostic readers.

Evidence: the report snapshot and history commit are separated by the unlocked computation at lines 661–769, with no generation/reference check at either mutation site. This is a source-level interleaving proof, not a newly executed concurrency test.

Consequence: R3's latest-set replacement and R5's current-report-only admission fail. Scheduler cancellation cannot cancel a diagnostic reader that independently rewrites advisory state.

Smallest complete fix: commit history only after validating the captured module/report generation under its lifecycle owner's lock. Ensure the shared wording call cannot subsequently reapply an obsolete snapshot. Keep computation outside the lock if needed, but reject stale commits. Add a gated test that holds A, admits B, releases A, then checks the whole diagnostic after evidence disappears. Demonstrate the test red. Reuse the existing ownership boundary rather than adding a cache service.

Review scope and retained evidence

Read AGENTS.md, compiler/binder/dogfooding rules, testing output/matrix/lifecycle requirements, ship-plan review and validation references, issue #1278 including its explicit former-caller wording requirement, the parent completion audit, original acceptance report, and caller-provenance state/build/validation records. Inspected the full base-to-head behavior diff, new tests, metadata owner, runner, shared rule, editor adapters and relevant consumers. Initial and final pre-report git status are clean; no untracked in-scope source exists.

The shared wording, metadata-only row identity, callee-directed suggestions, separate versioned CLI snapshot, post-execution cancellation check, and authoritative documentation direction fit the authorized scope. Failed row states cannot enter history through Update. Historical entries do not enter current coverage or obligation discharge. No mutation/proof cache schema, configuration, language construct, decoration or general cache abstraction is added. Hash invalidation conservatively includes callee rows and locations. No separate finding is raised for these reviewed paths.

Independently reconciled every selected TRX's result population, counters, native-counts population length, SHA256 and recorded exit: red has exactly one executed failure with exit 1; verification-final2 has 104 passes; context-completion 11; editor-completion 57; cli-final2 67; compiler-docs 34; e2e-docs 41. All six passing records have exit 0, matching total/executed/passed counts and zero failures. Inspected the red assertion failure and relevant build/test logs. The production-tree object 7ae79ae5f90088dc245554659466c42b5d254d0f has no src/docs/CONTEXT differences from reviewed HEAD. Evidence therefore binds the dirty implementation source rather than claiming a clean-base pass. The recorded Release/sample-grid/normal-analyzer/four-thread settings remain builder evidence; this review does not invent independent environment telemetry. No broad tests were repeated.

The focused grid limits are explicitly acknowledged. Existing scheduler tests establish their own cancellation/drain contracts, but cannot establish the new history generation contract described in P1-002. Citation and prose gates do not prove arbitrary documentation claims. Snapshot replacement remains explicitly best effort and last-writer-wins; loss through failed IO is distinct from P1-001's deterministic successful in-memory deletion.

Next action: the builder fixes P1-001/P1-002 in one bounded batch, demonstrates the regressions red, validates affected contracts, and requests delta review against this SHA. Both findings remain open. Parent-approved CP1/CP2 integration and the full combined native gate are pending prerequisites, not findings against this code. The parent owns publication, mandatory Copilot review and current-head CI. Drive to READY, never merge; umbrella #1273 remains active.

Usage: unavailable. No production/test edits, commits, pushes, external comments, subagents or watchers occur. Only this report is written.
