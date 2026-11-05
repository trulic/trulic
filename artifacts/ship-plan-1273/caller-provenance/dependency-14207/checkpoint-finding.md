# Integration checkpoint finding CP-I1

Status: OPEN; no source/test repair attempted. The focused verification run executes 578 cases: 577 pass and one fails, native exit1. TrulicCoverageTests.ProofCredit_IsReadBackFromTheProofCache_OnAWarmBuild fails at line1371 with Assert.Single observing two JSON files. Complete failure text and TRX rows remain in the archived native evidence.

Cause is an interaction in the existing test's cache population assumption. It recursively selects every JSON file under cacheRoot. The approved caller implementation adds a separate .trulic/caller-context.json advisory snapshot; the proof entry remains under .trulic/proof-cache. The single proof entry assertion never reaches its later whole-entry checks. This is a deterministic failing integration control, not demonstrated production loss or permission to waive the test.

Smallest proposed correction: select the existing proof-cache directory for this proof-entry population, assert the separate advisory file explicitly, retain the exact proof-entry payload and warm-build credit assertions, and run the affected verification/CLI/citation controls. Do not change production cache lifetimes, history location, current credit, concurrency or proof semantics. Demonstrated red is the preserved 578-case run on the bound merged source. Parent approval of this bounded test integration correction is pending; the caller correction allowance remains UNUSED until authorized/recorded.

Cause sweep finds one other recursive JSON read in TrulicCoverageTests at line1455. It checks persisted secret redaction across the entire cache and passes; broadening its input to safe advisory metadata is appropriate and requires no speculative edit. ProofCache production enumeration itself remains scoped to .trulic/proof-cache. No new resolver or scheduler work follows.

Unaffected lanes continue without source changes. The checkpoint cannot claim all-focused PASS or readiness. Full combined native gates remain held pending parent disposition and fresh source integration review. Usage unavailable.

## CP-I2: gated rerun timeout

The first LSP selection executes 260 cases, 259 passed/one failed, exit1. ClosedRerunTests.UnansweredRun_RetriesTheSameHash(failure: 2) times out at line70 while awaiting the second fake driver. The complete coordinator and this test remain approved2dd-exact. No new semantic cause follows from this timing observation. A single isolated class recheck with unchanged settings follows the remaining lanes. Original failed rows remain evidence; no timeout, scheduler, concurrency, heap, analyzer or exclusion change is authorized or made. This checkpoint cannot erase the failed execution even if the recheck passes.

## CP-I3: missing harness audit row

HarnessAltitudeAuditTests.EveryClassThatParsesSource_HasARow fails because the incoming ExternMetadataCoverageTests has no row in docs/testing/harness-altitude-audit.md. Its one module entry point names analysis. Proposed bounded follow-through: document that actual analysis path and risk in the canonical table and re-run the relevant harness/citation gates. No test exclusion or gate reduction. This is an incoming omission exposed by the broader caller selection, not proof of runtime failure. No repair is applied.

## CP-I4: historical evidence crosses the residual corpus

ForeignSpellingResidualTests.TheRetiredSpellings_SurviveOnlyWhereAReasonIsWritten flags two existing tracked caller artifacts, cli-final2.trx and native-counts.json. Both remain approved2dd-exact; no historical evidence is deleted or reclassified. The initial run also flags one new report phrase; that phrase is corrected mechanically to describe the host bounds without the retired token. Proposed parent-approved follow-through: preserve the two original artifacts losslessly in verified hex/gzip envelopes with exact byte/hash receipts, then remove raw authored-corpus inputs or choose an explicitly reviewed evidence-routing policy. Do not weaken the residual gate or silently expand its exception table. The saved first run retains both original failure messages.

LSP diagnostic recheck executes the complete nine-case ClosedRerunTests class with normal unchanged four-thread settings: nine passed, exit0. CP-I2 remains an unexplained original timeout observation; the recheck does not erase it or establish an integration cause. No runtime/source/test changes are made for any finding.
