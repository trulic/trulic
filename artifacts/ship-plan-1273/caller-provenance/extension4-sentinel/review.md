# Independent extension 4 review

VERDICT: APPROVE

Reviewed base `52444ebdcd35f40a14a8a9543b2ec401b1e98457` through head `8407b1d518e5546aae9f22a7ea66c4584d0edddc` in the assigned checkout. No blocker, should, or nit finding; no E4R1 entry is necessary.

Scope: LSP-PARTIAL-SENTINEL-1 helper repair, regression/taxonomy delta, causal claims and native evidence. Prior source, proof-root, drain, SGR and main4979 reviews retain their existing scope. This review does not reopen those implementations or establish their original natural failure causes.

Read the applicable AGENTS instructions, testing concurrency/output/matrix/probe rules, and ship-plan review, validation and smallest-fix guidance. Inspected the requested requirements, report, build report, validation, impact and archive manifest, surrounding fixture, callback and generation-commit code, and native records. The initial status had no untracked work. No tests, builds, production edits, GitHub actions or delegates were started by this reviewer.

## Cause and repair

The CI log identifies the final Sentinel wait at original line 419, after the initial Sentinel and final callee assertions. Its reported one-second case duration is consistent with success in the loop followed by failure in the helper's extra predicate evaluation. It does not reveal the original callback or thread order. The report preserves that distinction.

The refined native red record has exactly two failures with `Timed out waiting for the condition.` at the old helper assertion, reached from the final Sentinel wait. Their case durations are 6.75 and 14.12 seconds, below the 30-second budget. The committed red source `822abaf1` retains the original helper. The earlier exploratory reds instead fail whole-array equality against an empty result; the archive and report correctly distinguish those observables. The focused old-helper control also records true then false, two reads and the same assertion.

The seam establishes a relevant localized cause before the repair: after a successful final Sentinel read, the next read admits coverage before its generation check. Reflection invokes the actual private `OnCoverage(DriverRun)` callback. An empty run still increments `_historyGeneration` under the coordinator lock, without replacing claim credit. The existing commit check then correctly rejects the stale computation. The reading-thread guard prevents unrelated background queries from consuming the injection; the callback removes itself before invocation. No new production seam or policy is required.

The repaired helper asserts the Boolean from the predicate evaluation that ends the loop. The caller retains that evaluation's complete diagnostic array. A transient valid observation is sufficient for this polling contract: neither the former extra read nor the original test establishes durable quiescence. Keeping one accepted observation therefore does not weaken a stability guarantee. The explicit stale/fresh assertions still exercise generation safety.

The four cells cross both callee close states with ordinary and injected rechecks. Both original cases remain. The new cases require the exact accepted Sentinel message, zero implicit reads after acceptance, exactly one explicit stale read, exactly one admission, the next complete fresh Sentinel message, and the complete callee population with its former caller label. The whole messages, locations and counts remain asserted. The never-true control still fails after approximately 30 seconds with the exact message. The 30-second budget and 20-millisecond interval remain unchanged.

All 29 awaited consumers use this private helper. The six other private helpers are separate owners with no demonstrated trigger in this bounded investigation. Their existence does not justify speculative deadline, resource or concurrency changes. The taxonomy cites the committed regression. C# polling and callback orchestration require no Trulic policy module.

## Evidence checks

- Independently decoded all 89 gzip-hex entries and verified encoded/raw byte counts and SHA-256 hashes, rather than accepting manifest Boolean fields.
- Reconciled native TRX rows, definitions, unique execution/test IDs, result mappings, counters and completion states: normal LSP 1286 passed; instrumented observation 1284 passed; refined and exploratory reds two failed each; corpus 76 passed. Native normal test and collector receipts each record exit 0 separately; red exit is 1.
- Compared whole case multisets. The latest prior normal `extension3-ansi` LSP record equals the instrumented 1284 population. Current normal adds exactly the two false/true regression rows, with no losses. The caller class has 26 cases. The corpus equals the existing 76-case population and is wholly contained in the retained full E2E population.
- Verified actual current hashes for all 3468 archived source inputs and 88 normal runtime files. Independent base/head Git tree inventories contain exactly two changed nonartifact inputs: the LSP test file and taxonomy. The final test source equals repaired source `873e6f44`; execution remains attributed to that source, not the final evidence commit.
- Compared the archived current managed inventory with the retained post-retake inventory, and checked its actual current image hashes. All 37 image populations retain reference/resource equality; only the LSP test image changes methods. No observer method remains. Checked all 51 configuration hashes and Git blobs. Version attributes and MVIDs do not establish arbitrary PE/PDB or launch-configuration equality.
- Verified the five archived collector payload identities and the fresh LSP payload replacement. No changed measured source appears in the retained inputs. Both merged XML roots agree on all six totals: 281434/288040 lines, 105949/116540 branches, and their recorded rates. Both merge exits are 0. The 97.71%/90.91% result clears unchanged 97%/90.5% bars. The retained generated-source warning remains disclosed.
- Verified all 43 root file hashes and their equal base/head blobs. Direct inspection of the pinned JSON gives 297 declarations, 622 variants, 192 owners and CC677, with nine proved and ten sampled equivalent objects. This is inspection, not remeasurement or current reattribution of historical migrations.

The mixed 67792-case matrix correctly counts 1286 current LSP cases and 76 refreshed corpus cases, with 66430 retained cases after E2E overlap removal. It does not represent seven fresh suites. The corpus uses the actual a0f3 host. Retained unit/SMT/rest and E2E collectors keep ad712/a0f3 attribution. R1 remains limited to its Release DLL/PDB retake; distinct launch JSON records and withdrawn ordering claims remain preserved.

## Clearance limits

E4-1 through E4-7 have sufficient evidence for this bounded local delta approval. The single healthy instrumented full observation remains diagnostic evidence, not a normal gate or proof of the original CI trigger. The original callback order and older natural timeout/access-denial causes remain UNPROVEN. No production behavior fix is claimed.

The original correction and extensions 1, 2, 3 and user-authorized 4 remain consumed. Approval resets no allowance and infers no fifth extension. The parent may proceed with the authorized single batched push and full current-head CI. This review grants no merge clearance. Existing mandatory external review receipts retain their recorded scope; current-head CI remains pending. Usage is unavailable.

PR https://github.com/trulic/trulic/pull/1323, head 8407b1d518e5546aae9f22a7ea66c4584d0edddc, checks and reviews local extension4 APPROVE; native affected gates passed; full current-head CI pending; prior reviews retained.
