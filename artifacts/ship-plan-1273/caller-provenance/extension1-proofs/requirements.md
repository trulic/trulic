# CP-PROOFS-1 requirements and population

Published base:61f009c5513d1fcf06fc1d0b494b87a0d65df505. The parent authorizes one bounded caller extension. Extension1 and the earlier correction remain CONSUMED. No new review allowance or external action follows.

| ID | Requirement | Independent control |
|---|---|---|
| CP-PROOFS-1 | A proof report preserves advisory history at an explicit root and obtains a fresh proof query | `CallerProvenanceTests.ProofReport_PreservesLatestHistoryAcrossProcesses`; four report-mode/history-seed cells, real separate CLI processes |
| ROOT | Null root disables disk access even with a configuration directory | `RunnerHistoryRootTests.OnlyExplicitRootPersistsHistory_QuerySinkBypassesOnlyProofCache`; all four entry routes |
| CACHE | Query mode neither reads nor writes the proof cache | The runner grid seeds a supported poisoned claim; normal mode returns its failed sentinel, query mode proves the real claim, rechecks its SMT query and preserves whole cache bytes/write times |
| HISTORY | Missing, valid, malformed and stale history retain their current policy | The runner grid crosses four policies with legal root/sink/API cells; CLI pins complete versioned history JSON, stable owner hash, labels and current unmet diagnostics |
| ARTIFACT | A report supplies actual checked artifacts | CLI rechecks the actual query/proof, pins the entire check-result JSON and compares all three complete files across cold/warm/caller edits |
| LIFETIME | Incomplete runs do not replace either disk snapshot | Eight runner controls cover analysis-only, analysis errors, cancellation before execution, cancellation from the query sink and a throwing sink |
| DESTINATION | History never discharges the current obligation or changes the fix owner | Whole diagnostics stay errors after two failing rebuilds; only the unchanged callee receives the suggested row |

The shared cube has four routes, two explicit-root states, two sink states and four history policies:64 conceptual cells. The existing APIs express36 cells:Directory8, Files8, Parsed16, Queries4. Directory/Files cannot accept a sink; Queries cannot accept a root or omit its sink. Those28 cells are API-inexpressible, not excluded failures. The CLI exposes the explicit workspace-root route; its four cells cross report mode with missing/valid history. Malformed/stale cross-process CLI variants are omitted because the shared owner covers those policies. Type/overload/secret/lifecycle dimensions remain in the existing complete caller controls; this bounded extension does not take their Cartesian product with report mode.

The CLI phase order is seed if requested, cold report, warm report, fresh caller identity, caller-only coverage removal, repeated failed rebuild and callee-only fix. The callee text and outcome locations stay unchanged until the explicit fix. Expected messages, row coordinates, artifact filenames, field values and counts come from the fixture, not from the observed diagnostic population. The first query/proof bytes are measured once and then compared in full; independent proof checking supplies their semantic control.

No language, proof meaning, sampler, evidence/privacy, cache format, history lifetime, CLI parser/vendor or editor policy changes. The production delta forwards the existing root and predicates only proof-cache allocation. RunWithProofQueries remains explicitly rootless. Existing entrypoint consumers and completion order remain intact. Canonical history and proof-artifact documentation cite the new controls.
