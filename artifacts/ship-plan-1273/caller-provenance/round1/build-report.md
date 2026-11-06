# Round 1 build and cause audit

Base/reviewed head: fb9b867c6e80886415886ce3bf0963f95bb2f616. P1-001 and P1-002 form one review-loop batch. Requirements R1–R6 and the parent-owned dependency/final-gate boundary remain unchanged.

P1-001: CallerContext.Update now takes explicit population authority. A partial refresh touches only measured owners, because an open file can depend on a closed declaration omitted from that refresh. It neither deletes absent owners nor invalidates unmeasured owners with hashes computed from an incomplete closure. A measured owner still invalidates on a hash change. Complete workspace reconciliation retains global pruning. The CLI supplies a complete population. LSP pre-edit and report callbacks supply partial populations; diagnostic and measured-obligation requests with a workspace closure supply complete populations. Only complete populations can refresh closed reports.

P1-002: the coordinator admits history under its lifecycle gate. It captures a generation with reports and claim reachability, validates open-module references, and rejects a computation whose generation or driver entry snapshot changes. It also remembers the most recent complete workspace population by reference; a changed closed-module population advances the generation even without an open-document edit. Diagnostic/measurement requests capture their generation before invoking the workspace factory, so an older factory result cannot restore a superseded population. Module, report, result, claim and entry reconciliation mutations advance the generation under the gate. Disposal rejects admission.

OutcomeObligationRule.Check now only reads admitted labels. It cannot replay an older coverage snapshot into the metadata owner. VerifyRunner explicitly admits its complete sequential population before shared wording and preserves its completed-run/cancellation check before disk replacement. The snapshot format, version axis, redaction by omission, callee row planner, current evidence admission and mutation/proof caches do not change.

Mutator audit:
- CallerContext.ForRoot loads a disposable snapshot; Update is the sole in-memory admission operation; Save reads admitted metadata for disk replacement. Metadata remains advisory.
- The LSP has one Update call, at the validated commit inside CurrentOutcomeCoverage. Pre-edit, report, diagnostics and measured-obligation callers all reach this point with explicit authority.
- Initialize, OnDocumentChangedAsync, InvalidateFileAsync and OnDocumentClosedAsync advance the generation for module changes. Invalidate moves result removal under the same gate.
- OnResult, OnCoverage and accepted RecordDeadOutcomes writes advance the generation with their state changes. RunAndPublishAsync advances it with store/report pruning and repositioning. ReverifyAllAsync retires earlier computations at entry. Driver entries are compared again at commit, covering in-flight pool reconciliation independently of the completion callback.
- RunClosedAgain receives only a complete still-current closure from coverage requests. Existing closed-run owner/hash/cancellation validation remains intact.
- Production consumers of States only read it; the two direct States.Update call sites outside the coordinator are existing tests. No scheduler or general cache abstraction is introduced.

Regression population:
- PartialCallbacks_KeepClosedWorkspaceHistory crosses a closed dependency with an open/closed callee. A caller-only edit first establishes the complete low-outcome diagnostic with Price/price/7:5; an unrelated fully judged Sentinel refreshes; reopening preserves the whole callee and Sentinel populations. The dependency fixture uses the existing planner's explicit no-row-suggested fallback, pinned in full.
- OlderDiagnostic_CannotReplaceTheLatestVerifiedCaller uses a one-shot gate immediately before admission. A holds Price; B admits Checkout; Checkout loses low evidence; A finishes last. The whole low diagnostic must still name Checkout and preserve Other. Holding A through evidence removal prevents the pre-edit refresh from masking a stale write.
- SharedWording_DoesNotReplaceAdmittedCallerContext independently covers the former mutation in the wording consumer.
- PopulationAuthority_CrossesAbsentUnchangedAndChangedMeasuredOwners derives all six cells from two authority values and three owner states. An independent expected mapping requires exactly three retained and three removed contexts. The existing four-state row-admission mapping remains in the owner selection.

Scope of evidence: the full LSP suite covers its existing lifecycle and surface population; focused owner/CLI selections cover current credit, persistent metadata and callee-only fixes. The six-cell population grid does not claim every possible language construct or every event ordering. A concurrent closed-workspace identity change is protected by the same generation boundary; no separate exhaustive concurrency grid is claimed. The parent still owns the approved dependency integration, combined final gate, mandatory Copilot and publication CI. No pending mutable dependency is merged here.

The canonical history contract and the ineffective-verification taxonomy now describe authority and lifecycle admission. Other surfaces cite that contract. No grammar, AST, public generated artifact schema, configuration or dogfooded decision changes occur. The new gate seam exists solely to hold a diagnostic reader before history admission. It changes no production timeout.

Usage telemetry is unavailable.
