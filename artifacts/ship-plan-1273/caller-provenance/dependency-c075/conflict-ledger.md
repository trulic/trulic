# Conflict and source-impact ledger

Inputs: approved caller/integration fe090f5ecd273549077918798de61d63183c7749; pinned incoming c075d3aced156b6d41fb31e1991b9df841d37450; approved incoming source 14138301a15cc6d421a42b5d644acf87d8724f7b. The actual merge base is 2f30684a103ed812045c95bc9244ac9f43f79f6f, not the later shared end tree. Native stack history duplicates earlier patches; f275 restores the b7 end tree. End-tree equality checks, not a flattened commit list, determine preservation.

| Actual conflict | Resolution and source authority |
|---|---|
| docs/coverage.md | Keep the incoming checked-extern paragraph and the existing caller-history reference. |
| docs/generated/README.md | Exact c075 blob. fe090 has no generated-output delta from b7. |
| docs/generated/Standard.Security.md | Exact c075 blob; no root regeneration. |
| docs/generated/docs.json | Exact c075 blob; no partial conflict-hunk projection. |
| docs/generated/index.html | Exact c075 blob; no root regeneration. |
| docs/testing/output-validation-inventory.md | Retain the caller-history row from fe090. Final file is identical to fe090. |
| docs/testing/unfalsifiable-surface-taxonomy.md | Retain caller provenance and stale-reader paragraphs alongside CP1/CP2 entries. Final file is identical to fe090. |
| src/Trulic.Cli.Tests/EvidencePersistenceTests.cs (add/add) | Exact c075 file: retain CP1 cases and add the two approved zero-host-coverage extern cases. |
| src/Trulic.Compiler/CodeGen/DocOutcomeOwners.cs (add/add) | Exact approved c075 predicate: body OR declared checks. Existing target, kind and extern CC remain unchanged. |

Other changes merge automatically. The entire LiveVerificationCoordinator is identical to fe090 after the merge. CallerContext, OutcomeObligationRule, VerifyRunner, CallerRows and all caller-history test files are also identical. Their authority/generation checks, read-only wording, current credit and callee fix destination survive. The complete historical caller-evidence subtree is identical before adding this phase's new metadata; source-binding.json records both tree IDs. No old evidence or merge-only source is removed.

The imported ClaimCredit, DocEvidenceEntries, mutation owner/persistence producers and identity grid match c075 exactly. ClaimCredit.Target remains the credited executable owner; ClaimTarget and Name identify the actual recorded host and entry. Default/clone behavior and transition owner mapping stay intact. CheckOwners keeps check:Module.Type distinct from Module.Function. No new traversal or type resolver enters this integration.

The imported descriptor change enumerates existing CheckOwners functions whose body exists OR whose declared check count is positive. It adds checked extern descriptors with raw function identity/kind and existing CC 1; an opaque extern stays absent. DocEvidenceEntries gets no modeled extern outcomes from the unchanged coverage producer. No BranchSites, wrapper/host instrumentation, proof/sample semantics or result classification changes. The checked-extern CLI cases assert exact owner/variant sets, empty outcomes, all six zero coverage buckets, omitted optional measured totals, whole baseline/JSON/Markdown/HTML persistence and schema validity.

The approved incoming root record attributes only the two checked extern descriptors and CC totals. Its 190 owners, CC 625, complete 609 variants and twelve migration records retain the reviewed attribution; this phase does not remeasure or regenerate them. Incoming baseline and generated files match c075. The imported internal preflight evidence keeps FirstBuild.ExecutedCount=0; the metadata-only rename is retained, not replayed from 141.

Only the existing three approved C# changes remain relative to fe090: the descriptor predicate, its six-case compiler theory and the two CLI persistence cases. No manual behavior or test edit is introduced beyond that merge. No unexpected semantic defect is established by static integration.

Next final source requires the separately reviewed CC adapter dependency: metadata-only checked-extern FunctionCoverage, CC 1 and zero coverage. This worker neither implements nor reopens that contract. Focused integration checks are permitted; full seven suites, five collectors, full E2E, benchmark/root final gate remain held until the approved CC input arrives. Caller review count 2 and fe090 integration approval remain recorded; caller correction UNUSED, other budgets unchanged. Parent integration review follows this checkpoint. Usage unavailable.
