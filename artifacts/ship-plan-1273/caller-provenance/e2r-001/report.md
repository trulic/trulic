# E2R-001 source checkpoint

Submitted source fix:9a96312df4b4b799a0543124e3ac421895536c12. All native green results below execute the recorded working-source patch before that commit; no fresh commit build is claimed.

The committed regression proves the reviewer's disposal defect against unchanged production source. Cancellation removed the cycle from the active list while its driver still executed. Dispose then freed resources and the pending removal never completed. This is a demonstrated lifecycle defect; its relationship to the archived CodeLens/initial-proof/ClosedRerun deadlines remains UNPROVEN.

## Red and green

Regression source starts at9b232a88. A setup build reports CA2016 before test execution; the fake then explicitly uses CancellationToken.None to hold unwind, as the reviewer intended. The actual unfixed red executes one test, exit1:expected `(False, True, 1, null)`, actual `(True, False, 1, "TimeoutException")`. Tuple fields are driver disposed during execution, removal completed, driver dispose count and removal exception type. Production scheduler/pool source is unchanged throughout this red. The corrected regression is committed at3a4d966b before the production edit; red-source.patch preserves the exact test source.

Initial focused green executes29/29, exit0. The final working-source run executes85/85, exit0:25 new causal controls plus the exact60-case historical scheduler/pool/closed-rerun/caller-history population. The separately affected complete CodeLens class executes5/5, exit0. Every TRX row, unique execution ID, summary counter, whole case multiset and class population reconciles. These are90 unique final focused cases; the earlier29 overlap and are not added. The new normal full LSP population is1282, not1257.

Native Windows .NET10 Release/analyzers, sampled grids, four xUnit threads and repository settings remain unchanged. Builds use -m:1 -nr:false -p:UseSharedCompilation=false. Source hashes and the final working patch bind these runs; they are not executions of a later clean commit. No full suite/observation loop, timeout increase, exclusion, heap/global-pool change or process kill occurs. The ignored reviewer Probe PID17096 is untouched; no locked apphost is overwritten.

## One ownership correction and consumers

VerificationScheduler keeps active cancellation/salvage cycles separate from unfinished resource uses. Both admitted driver APIs and background cycles register unfinished ownership under the scheduler gate. Background registration and queuing share that gate; shutdown cannot omit a registered job whose Task property has not yet been assigned. All three cancellation routes still signal and remove active selection, while unfinished ownership survives until cleanup finishes.

ApplyEditAsync, ExecuteAllAsync and RemoveModuleAsync retain admitted ownership through driver-lock waits and release. New calls after shutdown throw ObjectDisposedException. Dispose keeps its existing five-second synchronous bound. If work has not unwound, it defers resource release rather than disposing a live driver/lock/owned worker semaphore. DisposalCompleted signals actual release. Cancellation, exceptional async completion and driver-lock/worker release paths converge on the same pending-use cleanup. No pure semantic policy changes; this is C# resource orchestration with a private owner-local lease, not a generic scheduling framework.

DriverPool is the shared-resource consumer. It retains superseded schedulers at retirement under its existing gate, including before a replacement factory can fail. Off-lock disposal tracks actual scheduler resource completion. Pool shutdown closes routing and defers shared-semaphore disposal until current/retired schedulers and disposal tasks finish. A pending removal can finish without rebuilding shards after pool shutdown. The existing five-second wait bounds remain unchanged; late resource completion is distinct from bounded caller return.

The canonical lifetime statement is the scheduler class remarks/DisposalCompleted documentation. ADR-0004 cites it. The defect taxonomy records why the prior dispose test missed earlier cancellation. Hash diff, cancellation-before-driver-lock, current generation/partial authority, caller-history privacy, callee fix destination and the complete CP-PROOFS-1 VerifyRunner file remain unchanged.

## Population and limits

The running-driver cube derives3 cancellation routes ×2 owned/shared worker modes ×3 pending API operations =18 cells, with explicit enum/count pins. Add the original actual-removal red regression, one DriverPool pending-removal/shutdown case, three shared-worker-queued cancellation cases, and two empty-shutdown modes:25 new cases. Each running cell holds execution before cancellation/disposal, then releases it and checks successful waiter completion, no disposal during execution, one driver disposal, no remaining unfinished users, and shared permit conservation. The existing dispose/drain test remains selected and unchanged.

The queued-worker sub-cube uses a shared permit for all three routes. An owned queue behind another running cycle is not independently crossed with every pending API; existing selected scheduler/pool controls cover their prior queued/running behavior. This omission is explicit. The new grid does not add a faulting-publisher or throwing-driver-dispose dimension; the existing exception/cancellation behavior is preserved, not redefined. Parent recheck must assess these limits against the correction's scope.

## Impact and held gates

Only VerificationScheduler, DriverPool, the new regression class and two canonical/citation documents change. VerifyRunner.cs remains byte-for-byte unchanged relative toca0/f5/d398, preserving the approved root/sink fix. All43 root raw hashes match;295baseline objects/611variants/191owners CC642/12whole migrations/13historical identities remain unchanged by exact file conservation. No root command or regeneration runs.

The LSP assembly and dependency copies change. Old LSP/full-gate/coverage results are not current passes. Full normal LSP1282, E2E48218 and the refreshed coverage cohort/dual merges remain HELD for the requested fresh parent delta recheck. E2E source cases are unchanged; doc/citation scans have changed inputs. Current CLI/verification proof-history results keep their original d3983 attribution, but final combined retention or refresh requires current dependency/reader/managed-body proof; no new retention PASS is invented. No package/benchmark/extension or seven-project blind rerun occurs at this checkpoint.

All earlier natural failures and instrumented healthy observations retain their exact provenance. Focused green does not identify their trigger or establish full normal gate success. No speculative fixture cleanup or timeout fix is included. The existing independent review finding E2R-001 is submitted as fixed for recheck, not independently approved by this builder. All allowances remain CONSUMED; no third extension or review reset. Parent owns review/publication; no external action occurs. Usage unavailable.

Complete raw commands/logs/TRX/patches/source hashes and counts route through archive-manifest.json with lossless gzip-hex byte/hash receipts and independent round-trip verification.
