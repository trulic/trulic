# Independent CP1/CP2 delta review

VERDICT: APPROVE — implemented CP1/CP2 scope only.

Base: `2be30580d90f5258573d09c99f7a9754a7791d5f`.
Reviewed head: `b7ecbba4f9687157a529f7669215723f5a8e3f86`.
Production and test source: `f45ad177cdc2636104eb5d5a535a376ae3fd351b`.
The final commit changes only the required harness audit row and its state receipt.
The worktree was clean before this report. This report is the only review edit.

## Finding ledger

| ID | Severity | Status | Source and assessment |
|---|---|---|---|
| CP1 | should | resolved | Copilot review 5779785562, inline 4476532615, at the base. Canonical mutation owners now survive fresh projection and unchanged persistence. |
| CP2 | should | resolved | The second finding in the complete body of review 5779785562. Proof/sample references now identify the recorded claim host, entry and kind. |

No new CI IDs or open blocker/should findings arise in this delta. The known extern population defect remains a separate held requirement, as described below.

## Source assessment

CP1 fixes the producer's wrapper traversal. `MutationEvidence.Owners` uses existing binder expression roots and canonical check/transition descriptors. It restricts checked projections by declaration identity and returns function/Unknown targets directly. This preserves legal same-name function/type namespaces. Rejection conditions and payloads share the checked owner; command/fact roots retain their separate targets, including overloads and creation seeds. The reader uses `MutationRunner.OrderedVariants`, so filtering, ordering and occurrence identities agree with measurement. It replaces only `Owners`; it does not reinterpret measured verdicts or sample data.

CP2 keeps `ClaimCredit.Target` as the credited executable owner. `ClaimTarget` defaults to the constructor target and survives a clone that changes the credited target. Transition producers set the actual `VerificationResult.TargetFunction`; the ordinary producer's default remains correct. The LSP constructor records the host and entry explicitly. Documentation selects credits by credited owner, then emits the recorded host. Coverage grouping and proof/sample classification retain their existing semantics. I inspected all constructor and consumer references, including transition matrix references through the shared evidence report.

The 32-case verification grid and four persistence cases cover the implemented distinctions. They include mixed same-name declarations, equal/different edits, checked rejection payloads, command overloads/facts, named function rows, proof/sample hosts, cold/warm claims, exact coverage counts and all four result states. Unsupported fact-list forall, named transition calls, sampled union bindings and sampled record hosts have explicit rejection/refusal cells. Those cells do not claim new grammar or execution support.

## Evidence checked

I read the repository/compiler/binder/testing/output/matrix/probe rules, ship-plan review/validation procedures, build/disposition/checkpoint records, sensitivity runner and restoration receipt, source changes and affected dependencies. I used existing native evidence; I ran no additional test suite and made no source or test changes.

Independent read-only parsing of raw TRX rows and summary counters confirms:

- Sensitivity replay: 24 failed and eight passed verification cases; all four persistence cases failed. Final focused runs: 32 and four passed. Native exits agree.
- Release gate: compiler subset 463; verification shards 2091 + 1519; CLI 298; LSP 1239; final E2E 48203. All passed with exit zero. Gate report hashes match the raw TRX files.
- The original E2E failure remains preserved: one missing `DocEvidenceIdentityTests` audit registration. The 69-case selection and complete E2E retake pass. This was metadata follow-through, not a changed test gate.
- Root TRX: 1130 records, 1129 Passed and one existing NotExecuted/refusal. All 42 current artifact hashes match both cold and warm receipts.

The sensitivity patch restores the unfixed walk and reference selector. Its internal visibility bridge supplies no repaired behavior. Saved restoration hashes match the current repaired files. See [validation.md](validation.md) and [gate-validation.md](gate-validation.md) for actual source attribution, native commands, normal analyzer settings, sampled grids and four-thread configuration.

Independent baseline and documentation comparisons confirm 294 unchanged declaration hash/count objects and 609 unchanged whole measurements after excluding only owner arrays. Exactly 44 owner arrays at 21 subjects change: 24 checked, 17 command and three fact variants. All 12 complete migration objects match the historical measurement; the active/retired identity record preserves 13 historical rows. Every modeled owner's complete variant list and count matches the baseline, and system/module lists preserve all variants without duplication. Documentation has exactly 14 reference-target leaf changes and 161 ownership/list/count changes across 11 changed root files. Baseline 0.4/catalog 2 and documentation 0.32 remain unchanged; schema constraints remain identical after removing descriptions.

The five collector hashes match their inputs. Both coverage merges have identical six totals: 278103/284674 lines and 104235/114778 branches, or 97.69%/90.81%. The unit collector remains attributed to 010bc. Unchanged source/config closures support retained compiler/runtime/framework/analyzer/extension/package/bootstrap evidence; those records are not new executions. F3/workflows remain unchanged from approved 2be. Benchmark discovery/smoke records cover 39 classes and 182 methods. See [gate-result.json](gate-result.json), [coverage-result.json](coverage-result.json), [retained-source-proof.json](retained-source-proof.json) and [managed-retention.json](managed-retention.json).

## Limits and next action

Whole-PR readiness and full owner conservation remain BLOCKED. There are 605 modeled owner memberships plus four existing module-only extern-check variants, totaling 609. The proposed two-owner extern descriptor expansion is NOT APPLIED or approved here. No omission waiver, host-body credit, second extension authorization or whole-item completion follows from this scoped approval. Both correction allowances and extension1 remain consumed. See [extern-check-checkpoint.md](extern-check-checkpoint.md) and [extern-descriptor-next-slice.md](extern-descriptor-next-slice.md).

The parent must obtain the pending explicit extern decision, then complete authorized integration and any affected validation. The parent owns the single batched push, native stack actions, Copilot dispositions and current-head CI. This review neither posts nor resolves findings and requests no second Copilot review. Drive remains READY, never merge; the umbrella remains active. Other-OS CI and current-head remote checks are not certified by local evidence. Usage telemetry is unavailable.
