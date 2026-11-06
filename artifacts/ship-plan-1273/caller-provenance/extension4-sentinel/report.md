# LSP-PARTIAL-SENTINEL-1 disposition

The localized defect is the private polling helper's extra evaluation after success. The repair asserts the successful observation instead. No production scheduling, report-admission, hash, history, or authority rule changes.

## Evidence and causal boundary

The supplied CI log for run 42223070046, job 127909620624, reports `PartialCallbacks_KeepClosedWorkspaceHistory(closeCallee: False)` at line 419. The initial Sentinel whole message and the reopened callee population already passed. The final assertion throws at the helper's assertion after its loop. The log reports a one-second case duration, whereas the helper uses a 30-second monotonic budget. An early failure at that assertion requires a successful loop read followed by a false re-evaluation. The case duration is a runner observation, not an independently captured CI stopwatch trace.

The focused old-helper control records true then false, two evaluations, and the same timeout assertion in less than one second. The single instrumented native observation passed all 1284 cases. Both Sentinel variants had four successful Sentinel answers and no recorded Sentinel commit rejection. Those healthy traces do not identify the original CI callback or prove a natural trigger.

The deterministic regression reuses the entire four-module fixture, both close states, the existing `BeforeCallerContextCommit` seam, and the production coverage-admission callback. After the first successful final Sentinel observation, the seam admits an empty `DriverRun` through `OnCoverage`, exactly the callback the scheduler invokes even without claim credit. Its generation increment correctly rejects the read already in computation. No fake clock, sleep, changed timeout, global pool setting, or altered production admission policy establishes that order.

The initial snapshot-loss probe retained a sticky success predicate. It exposed the whole-message loss as expected versus `[]`, but did not reproduce the exact helper assertion. That exploratory source and its two failures remain separate. The refined regression returns the actual current predicate. Both cases then fail with the exact timeout message against the original helper. Their full case durations are below 30 seconds. The red source is committed at 822abaf188792a263ba5ae05a35601b1817b6800. The repair follows at 873e6f44b6ed87d29d34b88afd15c74b1a5dbc26.

This establishes the extra-read failure mechanism at the same final partial-close/reopen Sentinel boundary. The precise callback and thread ordering in the original CI run remain unobserved. It does not establish a production loss of Sentinel's report. It does not identify or fix the older private-owner, proof-edit, ClosedRerun, or access-denial triggers.

## One owner correction

`CallerRowGatingTests.WaitUntilAsync` keeps the Boolean from each evaluated predicate. It asserts the Boolean that ends the loop. It keeps the same 30-second budget, 20-millisecond interval, assertion message, and whole diagnostic assertions. The successful callback also keeps its whole Sentinel array for the existing exact assertion.

The change covers all 29 awaited call sites of this private helper. Six other private test helpers have similar syntax. The audit lists them; they are not consumers of this private owner and have no demonstrated failure at their boundaries in this investigation. They are not changed speculatively. The production coordinator, scheduler, pool, verification runner and caller context retain their original source blobs.

This is C# test orchestration over an existing callback seam. No new pure toolchain policy, DSL module, scheduler, abstraction, configuration, or production interface is necessary.

## Consumer grid and limitations

| Callee tab | Admission during extra read | Cases | Required result |
|---|---|---:|---|
| open | absent | 1 original | same whole callee population and one Sentinel message |
| closed then reopened | absent | 1 original | same whole callee population and one Sentinel message |
| open | present | 1 new | accept one whole Sentinel snapshot; reject one stale read; accept the fresh whole message |
| closed then reopened | present | 1 new | accept one whole Sentinel snapshot; reject one stale read; accept the fresh whole message |

The new cells assert zero reads after acceptance by the wait, exactly one subsequent stale read, exactly one admission, the fresh whole Sentinel message, and the unchanged callee messages with the former caller label. They add two cases to the old complete 1284 population; they do not replace either original case. The three one-off helper controls independently cover stable true, true then false, and never true. The last still fails after the unchanged 30-second budget with the exact assertion message. Those controls are investigation evidence, not additional CI test cases.

The focused callback injection bypasses the queue producer; it tests admission at the existing commit seam. The original real-driver fixture and partial close/reopen flow remain. It does not identify the actual CI callback.

The omitted sub-cube is injected rechecks across every unrelated AST, proof, checked-owner, overload, and cancellation fixture. The private helper consumes only a Boolean predicate and retains no such discriminator. The full LSP run retains those existing consumers; the focused cross establishes both lifecycle close states at the reported boundary. No claim of exhaustively reproducing natural interleavings follows.

## Disposition

E4-1 through E4-6 have source-bound evidence and the localized repair. E4-7 requires the final archive/corpus receipt and the parent's one independent Sol6.1 high delta review. The fresh normal LSP gate passes1286/1286. Publication remains held for that review and current-head CI. No external action or delegate was started.

The process lesson is to keep the successful generation-bound observation rather than ask a polling predicate to certify two different reads. The regression keeps the whole output assertion and explicit stale/fresh controls.

## Requirements disposition

| ID | Disposition | Evidence route |
|---|---|---|
| E4-1 | complete | supplied whole CI log and start receipt |
| E4-2 | complete, bounded observation healthy | instrumentation patch/source, event sequence, restored source hashes |
| E4-3 | localized extra-read defect demonstrated and repaired | committed red source822abaf1; refined2-case RED; repaired source873e6f44; full normal1286 |
| E4-4 | preserved |3466 unchanged nonartifact inputs,37-image/51-config closure, protected production blobs |
| E4-5 | preserved | exact command settings and never-true30-second control |
| E4-6 | explicit causal limit | original CI callback/order and older natural causes remain unobserved; no runtime redesign |
| E4-7 | local evidence complete only after final receipt; review pending | lossless archive manifest, staged corpus counters, parent-owned independent review |

The independent delta review must assess the causal connection at the reported assertion, the callback seam, the whole-output controls and the retention limits. No current source approval is inferred from prior reviews or native success.
