# Build report

Local implementation for #1278, based only on immutable 2be30580. The prepared branch is t3/caller-provenance-diagnostics. The parent owns independent review, approved CP1/CP2 integration and the combined final gate. No dependency, external branch, PR, issue, or review ledger is changed.

The shared OutcomeObligationRule appends advisory former caller context. CallerContext indexes a bounded latest caller set by canonical outcome target, existing dead-entry identity hash and outcome key. CallerRows supplies the caller/block label; original line and column distinguish rows without retaining arguments, expected expressions, results or call records. This deliberately omits row text, even redacted text. Existing hashes conservatively also expire context after callee row or location changes.

CLI verification reads a separate version-1 .trulic/caller-context.json snapshot and replaces it only after execution completes and cancellation is checked. It uses ProofCache's best-effort IO convention and the existing toolchain fingerprint. Missing, malformed and stale snapshots decline to generic wording. The snapshot is disposable and last-writer-wins; IO failure may lose an explanation but cannot award coverage. It never changes mutation-baseline.json or proof-cache formats.

The editor captures complete current coverage on accepted reports and before a document update replaces its AST. CurrentOutcomeCoverage still owns report admission, hash validation and caller completeness. The adapter snapshots before later reports replace the last completed population. The cache helper accepts only Verified caller rows. The history index has a local monitor because diagnostics and report callbacks can overlap. The existing scheduler and its cancellation/drain contracts remain the lifecycle owner.

Cause sweep: the two production rule consumers are VerifyRunner and LiveVerificationCoordinator. Remaining consumers are tests and OutcomeObligationBenchmarks. The CLI's compile and compile-fix paths use the shared runner/row plan; no new call graph, traversal, type resolver or fix destination exists. IncrementalDriver creates DeadOutcomeReport after pending rows and dead-outcome analysis complete; cancelled analysis does not publish that report. The CLI snapshot write is after the last verification phase, never on the early analysis/emit exits.

The canonical contract is Caller diagnostic history in docs/language-reference.md. Coverage prose, CONTEXT and ADR-0004 cite it. The output inventory and unfalsifiable-surface taxonomy record the former refresh-only blind spot. There is no AST, language syntax, public documentation-artifact or verification-result field change, so extension grammar, generated docs and artifact schemas need no change. No dogfooded rule changes: this is metadata indexing and diagnostic presentation.

Requirement evidence:
- Whole before/after populations, unchanged callee location, unrelated sentinel, repeated diagnostic and callee suggestion targets: CallerRowGatingTests.AnEditOfTheCallersRow_RefreshesTheCalleesFile. The regression is demonstrated red before production edits.
- Checked namespace and deleted row: CallerRowGatingTests.ACallerEdit_RefreshesCheckOwnerEvidence. Transition caller identity: ATransitionsRow_CreditsTheHelperItsGuardCalls.
- Independent CLI processes, persistent explanation across failure and callee-only whole rewritten output: CallerProvenanceTests.SeparateProcesses_RetainFormerRows_AndFixOnlyTheCallee.
- Retention, redaction by omission, fresh replacement, multiple/deleted/renamed callers, changed/renamed/deleted callee and absent/malformed/stale history: CallerContextTests.
- Full four-state admission mapping and exact one admitted/three excluded counts: OnlyVerifiedCallerRows_EnterHistory.
- Existing CallerRowsTests and OutcomeObligationTests exercise subject-only calls, inputs/expected-side exclusion, public-own-row obligations and current evidence admission. No historical evidence enters those owners.

Population limits: focused owner tests cross ordinary, checked and transition caller routes. They do not claim an exhaustive Cartesian product of all language constructs, history states and editor lifecycle states. Ambiguous same-name declarations remain declined by the existing rule; no overload resolver is introduced. The broad final native gate and additional combined-head grid reconciliation remain parent work after dependency approval. This report does not label earlier umbrella measurements as new executions.

Review round 0 and this cause's correction allowance remain unused. All prior ledgers remain consumed. Usage telemetry is unavailable.
