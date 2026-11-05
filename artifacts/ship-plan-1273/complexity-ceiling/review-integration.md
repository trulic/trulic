# Complexity ceiling integration review

VERDICT: APPROVE

Reviewed SHA: `9f1ccc3513e53de5779c737ef23cff9a3c4fa834`.
Checkout: `C:/Users/ander/.t3/worktrees/trulic/t3-fa9c469c`, clean at entry.

This approval covers the integration delta. It does not certify the final native gate or publication readiness.

## Scope and findings

Reviewed the remerge diff of `a70619aca41ebd1767b8c2290c03b2f65e9ebc6b`, its automerge interactions, and `git diff a70619a 9f1ccc35`. Compared the combined non-artifact diff against approved dependency `bddc0aadfd596360be90a7c485265e3684cabcb1`. The ordered merge parents match `integration/merge-inputs.json`: approved CC `01df289f9c4a3acd8fe85eb978dd9e47cbf94fbf`, then the approved dependency.

The sole actual conflict is `docs/testing/unfalsifiable-surface-taxonomy.md`. Its resolution keeps both independent entries. Unchanged approved CC, numeric and evidence behavior is outside this review. C1–C3 remain resolved; this review consumes no correction batch.

K1 finding ledger: empty. No blocker, should or nit finding. There is no required integration fix.

Read AGENTS.md, compiler/binder/dogfooding guidance, the testing guide, and the ship-plan skill with its review and native validation references. Read build-report.md, validation.md, review-round2.md, the integration records and the relevant changed consumers.

## Requirements checked

- **Shared ownership and automerge.** `DocOutcomeOwners` still supplies identities, source locations and CC to the ceiling, JSON docs, coverage and evidence. `CheckOwners` and `TransitionOwners` retain distinct projected checks, commands and fact groups. Coverage reads descriptor CC by owner identity; evidence reads the same descriptor and declaration key. The named-row dependency's `TypedModule`, `Typer` and `CodeRootEnumerator` match the frozen dependency. Documentation uses its typed metadata. No integration adapter reconstructs row alignment or expression typing. Local checks, transition values, updates and local fallback payloads remain counted at their existing owners.
- **Diagnostic and token parser.** Independently counted 243 constant codes, all unique, with exactly one `TRULIC3023` allocation. The analyzer retains its default severity and the ordinary band-three override route. Generated inventories and native selections cover that route. The exact numeric-token parser matches approved CC code except for one comment that spells out the numeric range. The dependency's severity policy adds an unrelated verification row; its decision body does not change.
- **Root preservation.** Re-evaluated the archived measurement assertions in memory with both file-write statements removed. The resulting measurement exactly equals `integration/measurement.json`. All 294 common baseline entries remain deeply equal to the frozen dependency. Only `ComplexityPolicy.Exceeds` is added. All 12 active migration evidence records, the retired historical row, all 609 old documentation variant objects and all 651 outcome records remain unchanged. The historical fixture retains normalized bytes and JSON. Schema 0.4, catalog 2 and doc version 0.32 remain; no Accepted/Reason escape or schema fork appears.
- **New policy.** Its six rows carry the twelve required input labels. Bootstrap manifests retain the same arguments, expectations and locations. The recorded bootstrap check passes. Its two variants are distinguished by row failure, with six oracle and executed rows, no disqualified rows and no survivors. Provisional-to-canonical comparison changes only the new declaration's row hash, as expected from the named syntax; no hash reader changes.
- **Root CC.** The 623-to-640 delta consists of 13 function-check points, two command-check points, one fact-check point and the new policy's base point. Checked every recorded source line against the actual source and inspected the archived semantic-owner attribution command. The full owner comparison contains 189 identities. Every owner, package and root Cobertura CC agrees with JSON. All nine verdict mappings agree with individual baseline variants and exact totals, including zero buckets.
- **Summary claims.** Inspected the changed overview, obligation, mutation, reachability and usage summaries alongside the canonical owner/entry-domain rule. ADR-0002, CONTEXT and design-philosophy use the canonical citations. Obligation remains in section 6.6.1 and CC in 6.6.2. No section shuffle substitutes for the claim correction. The issue acceptance-pointer update remains the parent's task.
- **Inventory repairs.** Read the five original full-E2E failures and the later four scoped failures from native reports. The fixes retain test methods, populations, classifiers, floors, scope and assertions. Harness altitude records the second parse and the fact AST limitation. Historical foreign spellings retain exact History entries. The prose census adds the new code and re-takes its two additional claims. The CLI whole-page pin changes only CC 2 to 3 for its base, local check and if. Staging repairs make the governed population match the tracked corpus.
- **Archive routing.** Decoded and verified all 12 integration native reports and all 20 manifest-listed logs against byte lengths and SHA256. Native per-result populations equal summary counters and recorded outcomes. All 37 earlier native archives remain byte-identical to the approved CC parent and decompress to their original recorded hashes. Hex around gzip prevents binary bytes from impersonating authored citations; raw native reports remain recoverable. No citation extractor, assertion or exclusion changes. Renaming the invented evidence key removes a false type citation rather than exempting an authored claim.

## Source and validation evidence

Both decoded source patches equal the corresponding final Git diffs byte for byte: merge-to-head and dependency-to-head, excluding artifacts. All 3,422 indexed input files match their native-byte hashes. The input index's own recorded hash is its Git-normalized LF hash; the Windows checkout has CRLF. All 43 output-index entries match native bytes and hashes. Both frozen dependency archives exactly equal their original Git blobs. Archived command hashes and source-site attribution agree with their records.

Inspected the exact commands, source applicability, exits, logs and native counters for validation records I01–I17. The class census independently matches all 1,681 selected compiler results, including 345 owner-grid cases and 37 dedicated configuration cases. These are selected compiler results, not a full compiler run. Full verification has 3,561 passes and full LSP has 1,243 passes. Commands use native Windows Release and normal analyzers.

The first full E2E run executes 48,208 tests: 48,203 pass and five fail. I16 and I17 each pass all 45 affected gates after the inventory/staging repairs. These scoped passes do not establish a second full E2E pass. The first full CLI run has one stale CC pin; its affected two-test class passes after the single expected-value repair. Counts overlap across invocations and must not be summed as distinct tests.

This review uses read-only Git, archive, hash, XML, JSON and source comparisons. No new test run is necessary: inspection exposes no concrete unresolved failure path. The root regeneration and source attribution are retained investigation evidence, not newly committed CI assertions. A generated footer's existing blank-line convention is recorded in validation.md and does not require an integration change.

The final benchmark corrections described in the brief are known dependency work and are absent from this reviewed dependency. This review neither reports them as new CC findings nor certifies their pending fix. Combined historical evidence ledgers retain their identities.

## Next action and usage

The parent obtains the reviewed immutable dependency correction, checks the resulting integration delta, and completes the final applicable native Release gate. Only then may it advance the native gh stack PR workflow toward READY. Leave the stack unmerged and the umbrella active. This approval supplies no final gate or readiness claim.

Only this report is written. No production/test edit, commit, push, external message, subagent or watcher occurs. No monitoring is active. Usage telemetry is unavailable; no token, cost or quota total is inferred.
