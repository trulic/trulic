# #1285 sampling build report

Historical report for 7078e94e. Round 1 found S1-1: its green checks did not establish faithful typed slot conversion. See sampling-r1-repair.md for the repair, extended cause audit and separate validation; prior measurements below remain attributed to the original sampling phase.

Source lineage and decisions: sampling-state.md. Independent phase review is pending; no push or PR. No genuine unmade product choice or source ownership blocker remains in this phase.

| Requirement | Implementation and regression observable |
|---|---|
| Refused/unknown fallback | Mutation/EquivalenceChecker.cs composes the unchanged SMT contract with ConjectureSampler.SampleEquivalence. UnknownSolver_UsesExactlyOneReproducibleAssignmentSchedule checks repeatability, full typed evidence and prover provenance. |
| Fixed constants and shared inputs | MutationPolicy.trulic EquivalenceSampling; Smt/ConjectureSampler.Equivalence.cs builds mandatory per-position boundaries, an optional complete cross that fits, then seeded fill. InsufficientBoundaryBudget_RefusesBeforeAnyComparison prevents silent truncation. |
| Concrete numeric/String/record facts | Reachable code roots supply literals. RecordFields_IncludeBodyConstantsAndStringLiterals independently crosses numeric and String fields. ComparedStringLiteral_ReachesEitherParameterAndRejectionPayload requires both argument positions. No arbitrary distinctness axiom or table machinery. |
| Observation semantics | SharedFaultsAgree_AndAsymmetricFaultsDistinguish covers shared/introduced/removed overflow. SharedFaultInRejectionPayload_IsComparedAsAFault crosses that behavior through payload evaluation. Rejection kinds use canonical rejection-domain ownership and payloads use their declaring interpreter. ImportedBody_ResolvesItsOwnPrivateHelper and ImportedRejectionPayload_UsesItsDeclaringModule expose wrong-module false equivalence. |
| Honest limits | Unsupported domain, unsupported interpreter, cancellation and extern-taint controls. A loss/refusal never becomes sampled equivalence. Unsupported List boundary domains/body rejection still refuse; no host effects are sampled. |
| Typed policy/counts | Sampled is distinct evidence. MutationPolicyAdapterTests crosses all nine outcomes with all four verdicts: 36 cells, exact buckets 5/5/2 and six buckets of 4. Complete denominator and native adapters retain both equivalence kinds. Legacy aggregate results count both as equivalent pending #1280. |
| Diagnostics | CLI tests pin the whole configured diagnostic output. TRULIC3017 carries the distinguishing input and blank expected side. Effective TRULIC3006 error forces fresh assessment on unchanged declarations while schema 0.3 cannot persist sampled evidence. |
| Current migration population | EquivalenceMigration.json preserves 12 identities across 8 declarations, original reasons and retired row 6. EveryCurrentAcceptance_IsMeasuredWithoutDeletingMigrationEvidence independently finds generated variants and asserts all verdicts and ten complete lossless samples. |

## Cause sweep

The sampler previously assumed one flat function-name environment. That is invalid for imported bodies and deferred rejection payloads. Both now resolve through CallGraph and per-module ModuleAnalysis; a call's arguments stay in its caller. Recursive execution refuses rather than exhausting the host stack. The all-module UFCS lowering and literal reachability share the compiler's resolution owners. Existing ordinary-claim interpretation retains its mode; the nested-if fallthrough fix applies to both modes and is exercised by the actual TemporalResult identity and the ordinary sampler suites.

The SMT-only prover API remains SMT-only. The runner's default and its reassessment path use the composed checker. Audit of native outcome consumers found the policy adapter, CLI gate, report denominator/score and legacy MutationResults aggregate/reconciliation; all relevant mappings compile and are covered by the affected tests. The CLI compiles the Compiler, SourceGenerator, Runtime, Verification.Execution, Verification and LSP callers.

## Current migration verdicts

| Historical rows | Current verdict | Cause |
|---|---|---|
| 1 Abs; 2 Money.Add | Proved | Existing encoding plus approved shared-fault comparison |
| 3,4 NumericJoin; 5 ScalarStep | EquivalentBySampling | Concrete match-defined ranks and String input classes |
| 7,8,9,10,11 NumericResult/SumResult | EquivalentBySampling | Closed NumericKind input, String-valued output outside SMT fragment |
| 12 TemporalResult; 13 TimelineOrderResult | EquivalentBySampling | Concrete String comparisons and call semantics |
| 6 RequiredTraces | Retired before this phase | Historical entry preserved, no current variant claimed |

The duplicate-rank fixture disproves all three rank identities. This is evidence about the actual data dependence, not a fabricated uniqueness assumption. Runtime quantities above are asserted by the migration test, not root baseline remeasurement.

## Remaining integration

#1280 must persist each verdict and sample evidence, preserve it on unchanged builds, and render weaker sampled evidence in Markdown/JSON/HTML/trust with actual counts. Replace the temporary strict-severity refresh with persisted diagnostic replay. Remove Accepted/Reason and the CLI acceptance path with one coordinated schema bump and an explicit old-key diagnostic naming #1285. Preserve the migration fixture while retiring all root acceptance keys. Regenerate root baseline/docs only after reviewed owners are integrated; update coverage.md and remaining shared restatements there, then run the integrated full gate. Foundation generated docs/baseline drift remains deferred as already recorded. No schema or persistence readiness is claimed here.
