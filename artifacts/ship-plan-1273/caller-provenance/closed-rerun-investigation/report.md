# Closed rerun investigation: trigger not reproduced

Source pin:f5c8ecef83d0d632a77c83a185816767f2a64806, with CP-PROOFS-1 implementation at d3983f27. The parent reviews those immutable sources. This investigation adds no persisted production/test change or repair. All consumed budgets remain unchanged; no second caller extension is authorized.

One instrumented full LSP observation executes1257/1257 passing cases, native exit0, with zero skips or aborted rows. The complete case multiset equals the original failed full run. This is temporary instrumented execution, not an unchanged-source gate PASS. The original two failures, older CP-I2/F2 evidence and nine-case passing recheck remain intact. No retry or later native gate follows. E2E and coverage completion remain HELD pending parent disposition.

## What the observation establishes

The four inputs of `ClosedRerunTests.UnansweredRun_RetriesTheSameHash` each admit two jobs. Each job starts, calls the intended factory, matches exactly one entry and enters the intended fake. Both factory dequeues occur in order,2→1→0. Both active/pending memberships clear before each completion signal. There is no skipped admission, premature cancellation, wrong-entry filter or retained owner in these observed sequences. All eight fake waits return with Release set; none reaches its15second fallback. The missing-finally amplification hypothesis does not occur here.

| Failure input | First job queue→start, ms | Second job queue→start, ms | First signal→test resume, ms | Second signal→test resume, ms |
|---|---:|---:|---:|---:|
| 1 | 0.0552 | 0.0307 | 0.3560 | 0.0231 |
| 2 | 0.3832 | 0.0531 | 1.1435 | 0.0401 |
| 3 | 0.0824 | 0.0434 | 0.3564 | 0.0289 |
| 4 | 0.0508 | 0.0572 | 0.3139 | 0.0270 |

The pool has15 created workers throughout these four traces, with at most two pending work items at sampled events. Its recorded minimum is4 and maximum32767. Task starts use ThreadPoolTaskScheduler with no synchronization context. Test entry initially has Xunit's AsyncTestSyncContext; continuation observations record the actual context and thread identity separately. GetAvailableThreads measures maximum minus busy, not created idle workers, so its large value cannot independently disprove starvation. The observer can perturb timing.

The retry path uses the injected IIncrementalDriver fake and does not directly execute the changed VerifyRunner root/sink path. Other tests share the process and pool, so this does not exclude indirect load interactions.

## Earlier evidence and its limits

The retained input2 durations include millisecond passes, a4.533second pass, and15.180/15.946second failures. Input3's latest failure lasts11.676seconds. Input2 appears first in result-report order in each inspected population. TRX start/end timestamps are nearly coincident even for those long cases. They are not valid execution windows and cannot establish cross-test overlap or queue order. The diagnostic census records this limit explicitly.

Static ownership is consistent:admission and pending registration happen under the gate before Task.Run; cleanup removes active/pending state before it completes the idle task. The fixture's synchronous15second wait and five-second Entered wait allow a delayed worker or delayed continuation to look like a lifecycle failure. Missing finally releases on some paths can amplify a failed wait if a fake remains blocked. Neither is a demonstrated trigger in this observation.

Read-only process samples confirm concurrent work during the88.315277second observation interval. Matching surviving t3-39a17f69 processes consume114.796875 CPU-seconds; a t3-7ab97f32 test host consumes222.9375 CPU-seconds. Other process identities arrive or depart. These are partial process samples, not complete utilization or proof of infrastructure causation. Commands, environment secrets and unrelated process control are absent.

## Unresolved question and smallest next decision

When the original second Entered wait times out, is the second job absent, queued but unstarted, inside the factory/filter, or already signalled with its test continuation delayed? The failed runs lack those events. This single healthy observation rules out a persistent mismatch for these inputs, but cannot answer that question for the failures. No deterministic red for the actual trigger is established. Forcing a factory delay would manufacture a timeout rather than reproduce its cause.

No runtime repair or separate confirmed cause is proposed. A finally release of both fake gates is a possible fixture-cleanup improvement, not a proven trigger fix. It requires a separate parent cause/scope decision and must retain every original assertion and deadline. A later authorized failing observation needs the same job/continuation boundary data; no further run is taken here.

## Source and evidence restoration

The experiment changes only the coordinator and retry fixture temporarily. The archived instrumentation patch records every observation point; assertions,5/15second waits, cancellation behavior, test population, analyzers, heap settings and concurrency remain unchanged. Native Windows SDK10.0.400 Release build exits0 with zero warnings/errors. Sampled grids, four xUnit threads, repository settings and serial -m:1 -nr:false -p:UseSharedCompilation=false remain in force. The original coverage collector is retained for comparable observation; its report is diagnostic data and joins no gate cohort.

Both source files restore to their exact pre-probe bytes and f5 Git blobs. All143 saved source/normal-output files restore with matching byte hashes; no new owned obj file remains. The restored test assembly, coordinator images and references contain no temporary observer. HEAD remainsf5 during restoration, with no tracked changes. Instrumented image hashes and patch/source hashes stay separately attributed. Backups remain local and ignored; the evidence archive preserves the two original source files and complete patch.

Use [archive-manifest.json](archive-manifest.json) for complete events, data, commands, TRX, coverage, source patch, process samples and restoration receipts. Each gzip-hex record includes raw/encoded byte counts and SHA256 hashes and passes independent reread/decompression. Decode the referenced hex to gzip bytes and decompress to recover the exact original file. Original failed evidence remains at [the repair checkpoint](../extension1-proofs/validation.md).

No push, PR, comment, review request, watch, merge, subagent, new checkout, other OS, process kill or global ThreadPool change occurs. Parent source review and gate disposition remain pending. Usage unavailable.
