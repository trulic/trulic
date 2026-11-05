# Caller provenance contract

Base: 2be30580d90f5258573d09c99f7a9754a7791d5f. Prepared branch: t3/caller-provenance-diagnostics.
DECIDE YOURSELF; initial bounded implementation only; no external writes, agents or dependency integration.

R1: Shared TRULIC3005 wording names former caller, block and row position. History is advisory and never coverage.
R2: Bind to canonical target, transitive logic hash and outcome key; discard changed/deleted owners and toolchain versions. Duplicate owners decline.
R3: Keep one latest caller set per outcome while unmet; replace on fresh coverage. Preserve only labels and row positions, never argument/result payloads. CallerRows owns label lookup. Position distinguishes duplicate rows without exposing values.
R4: CLI uses a separate versioned .trulic/caller-context.json snapshot, with best-effort IO like ProofCache. Commit only after full execution and cancellation check. Missing/malformed/stale data falls back to generic diagnostics.
R5: Editor snapshots verified report coverage before replacement; shared owner handles retention. Quick fixes remain on the callee.
R6: Native Release .NET 10, sampled grids, normal analyzers, four threads; exact exits and TRX populations. Final combined gate waits for parent-approved CP1/CP2 head.

Tradeoff: omit row text entirely, including redacted text; caller/block plus original line/column is unambiguous metadata and avoids storing secrets from expected expressions. No new language constructs, artifact schema fields or configuration. Cache selection/retention is data indexing, not a new business decision table.

Review: round 0; correction unused for this separate cause. Prior umbrella ledgers remain consumed and unchanged. Parent owns independent review and final integration. Usage unavailable.

Completion: initial bounded build is ready for independent parent review. No approved CP1/CP2 head has been supplied; no integration occurs. Final combined gate remains pending. Verification-final2 has 104 passes; context-completion retakes all 11 history cases after adding exact prune assertions. Editor-completion has 57 passes, CLI-final2 67, compiler-docs 34, e2e-docs 41. Native-counts reconciles each TRX against its exact per-test population. The red record has one executed failure before production changes.

Round 1: CHANGES at fb9b867c. P1-001/P1-002 are repaired in one loop batch; see round1/dispositions.md, round1/build-report.md and round1/validation.md. Independent parent round 2 is next. This cause's correction allowance remains UNUSED; prior umbrella ledgers remain consumed. The approved dependency and full combined gate remain pending. No external actions or dependency integration occur. Usage unavailable.

Pinned dependency receipt: CP1/CP2 source b7ecbba4f9687157a529f7669215723f5a8e3f86 has scoped independent approval. The bounded integration preserves caller approval 97c8a3c2 and the dependency as merge parents; dependency-b7ec/conflict-ledger.md and integration-report.md record its source impact. One documentation conflict retains both taxonomy entries; no manual production/test source changes occur. Normal Release build and focused combined checks pass; see dependency-b7ec/validation.md. Parent integration review is next. Full final native validation remains HELD by the extern-owner population input and pending USER extension2 reply. No mutable branch, main update or extern expansion is integrated. Caller rounds spent 2; correction UNUSED; prior budgets unchanged. Usage unavailable.

Pinned extern source receipt and integration: incoming c075d3aced156b6d41fb31e1991b9df841d37450 has independently approved 14138301 source plus the one-key neutral evidence correction and lower native PASS. dependency-c075/conflict-ledger.md records the actual duplicated-history conflicts and preserved caller/source/evidence identities. Focused combined checks pass; see dependency-c075/validation.md. The earlier extern authorization hold is superseded. The final combined gate remains HELD for the parent-reviewed newer lower and approved CC metadata-only adapter input. Main event 77598fcc901e075ba50f0b4164a529e36bc8c90c is not integrated here. Parent integration review is next. Caller reviews 2 plus fe090 integration approval remain recorded, caller correction UNUSED, other budgets unchanged. No full final gate or external action. Usage unavailable.

Approved dependency-c075 integration 2dd85bfd has no PC1 findings. The next bounded phase integrates only approved immutable14207f3, including reviewed df2/main775 and CC metadata. See dependency-14207/state.md, audit.md and requirements.md. Full combined native validation stays held for parent source review/resource sequencing; no allowance reset. Caller correction UNUSED; usage unavailable.

Caller correction batch explicitly authorized and CONSUMED before edits for CP-I1/CP-I3/CP-I4. See correction-14207/dispositions.md and validation.md for bounded fixes and passing affected controls; reusable CP-I3 row commit cfaf66a7894d0628627de07c936cce25b0c2cea1. CP-I2 remains UNEXPLAINED with no new class rerun. Parent fresh full integration/correction review and resource clearance precede the held heavy gate. All other budgets unchanged; usage unavailable.
