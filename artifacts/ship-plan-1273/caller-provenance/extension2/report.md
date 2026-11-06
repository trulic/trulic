# Extension2: bounded investigation, no cause confirmed

Base/source pin:de2b827d5f80767da2d3a0a74619bbde2d907a15, source-equivalent tof5/d398. Explicit user authorization dated2026-11-06 is consumed before edits. Extension2, extension1 and correction remain CONSUMED; no third extension. CP-PROOFS-1 remains independently APPROVED. No product/test correction is committed.

## Corrected failure boundary

The proof-test stack points to line200 of `VerificationSchedulerTests.ApplyEditAsync_ProofClaimOnlyEdit_RedispatchesTheProof_NotTheVerify`:the INITIAL proof-result wait. ApplyEditAsync occurs at205 and the edited-proof wait at208. The original failure therefore does not establish wrong proof-edit selection. This narrows the shared candidate boundary to initial background execution/publication, alongside CodeLens's missing background measurement after ReverifyAllAsync.

Static trace:ExecuteAllAsync resolves instant entries and queues background descriptors. RunAsyncCycleAsync acquires worker and driver locks, executes the driver, then publishes results/coverage/dead reports unless cancelled. Cancellation is swallowed by policy; an unexpected exception faults the background task and cleanup removes cycle ownership. CodeLens's instant Verified rows alone do not establish that its background dead reports have arrived. No actual fault or ownership violation is demonstrated by this trace alone.

## Single authorized full observation

Temporary instrumentation changes only VerificationScheduler.cs and LiveVerificationCoordinator.cs. It logs targeted entry identities/hashes, queue/worker/driver boundaries, returned result states/report row counts, cancellation/faults, publication and coverage generations. It changes no test, assertion, timeout, concurrency, heap, analyzer, SDK or global-pool setting. Logs contain metadata only, no arguments/results payloads. Native Windows Release build exits0 with zero warnings/errors, sampled grids, four xUnit threads and serial MSBuild settings.

The one instrumented full LSP run executes1257/1257 passing cases, exit0, with the exact original complete case multiset and matching per-row outcomes/counters/unique IDs. It is an observation, not an unchanged-source gate or a repair. No further run follows.

| Observed cycle | Queue→start | Driver duration | Outcome |
|---|---:|---:|---|
| Initial proof | 0.8452ms | 624.9070ms | Failed proof result publishes; the test requires a result, not a proven verdict |
| Edited proof | 1508.5263ms | 3538.6454ms | New proof hash selected and Failed proof result publishes |
| Initial CodeLens measurement | 0.0899ms | cancelled | Reverify cancels the superseded cycle; OCE has cancellation requested |
| Replacement CodeLens measurement | 0.1080ms | 154.6633ms | Verified rejection VC and two current dead reports publish |

The replacement reports contain Helper rows0 and Caller rows2, with matching descriptor/report hashes. Before publication, measurement snapshots have zero reports/current owners. After publication, they have two reports/current owners, and the unchanged CodeLens assertion passes. One older captured generation remains visible in the trace after newer publication; the existing admission check is unchanged. No unexpected exception, absent queue registration, stuck worker/driver lock, incorrect entry hash selection or missing publication occurs in these observed cycles.

The edited proof's1.509second queue delay is real observed latency, but it does not reproduce the failed initial-result wait or establish starvation. Pool/task/context counters and read-only process samples are retained. Neither those samples nor this healthy execution establish infrastructure causation.

## Bound reached and unresolved question

The original failed runs have no corresponding driver-return, fault or publication events. At the natural failing boundary, did the initial async cycle remain queued/inside the backend, fault before returning, lose publication through cancellation, or return a report that current-hash/generation admission rejected? This experiment observed none of those failures. It cannot select one localized owner correction.

No deterministic red for the actual trigger is established. A forced driver/factory delay would manufacture a timer failure rather than reproduce a violated contract. A gated throwing-driver test would establish exception behavior but would not prove that an exception caused these failures. No speculative retry, blanket Task.Run/pool change, timeout increase, exclusion, cleanup patch or broader redesign is justified. The smallest next proposal is to capture this same boundary data on a naturally failing run under a separate parent disposition; no additional run or source change is inferred here.

## Restoration and handoff

All144 saved source/normal-output byte hashes restore exactly. Source Git blobs matchde2. The wrapper first reports KeyError(gitBlob) during restoration because its new receipt omits that field; the native build/test exits remain0. Independent restore-exact.py then restores and verifies every saved file and source blob. That bookkeeping failure and its correction are preserved; no source or test repair is hidden. The worktree is clean before evidence staging. The temporary patch, actual instrumented image hashes and source hashes remain separately attributed.

All original normal failures, the earlier diagnostic1257 pass, restored143/3462/root proofs and approved proof-root source remain intact. No new normal full-LSP gate, E2E, coverage merge, package build or root measurement runs. Those gates remain BLOCKED; an instrumented passing subset/full observation does not replace them. Parent review/disposition remains required; no new source approval or gate waiver is inferred from this report. Parent owns any next scope decision. No readiness or merge claim follows.

Full data, source patch, source preimages, commands, native outputs, TRX, coverage and exact restoration receipts route through [archive-manifest.json](archive-manifest.json), with byte counts/SHA256 for raw and encoded gzip-hex data and verified round-trip equality. Usage unavailable. No push/PR/Copilot/comment/thread resolution/watch/merge/subagent/new checkout/other OS/process kill occurs.
