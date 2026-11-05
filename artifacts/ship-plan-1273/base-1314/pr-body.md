## Problem

The old baseline stores hashes and twelve manual acceptances. It loses the verdict counts and sample evidence that the build computes.
The pages omit the complete evidence mix.

An `Abs` variant changes `<` to `<=`. It preserves successful results and the shared overflow domain.
The old equivalence route rejects that shared overflow. Other equivalent variants exceed the supported SMT fragment.
An unrelated union named `Evidence` also changes existing hashes through a payload field name.

Before: schema 0.3 stores `Logic`, `Rows` and `Accepted` with a human `Reason`.
An unchanged declaration retains no measured verdict mix or sample provenance.

## Solution

Schema 0.4 stores every typed variant, its verdict and exact counts.
The build retains unchanged evidence and reapplies the current diagnostic policy.
The reader rejects retired acceptance keys and contradictory sample records with migration guidance for #1285.

Numeric operands use the two-case `NumericKind`. The wider `NumericWidth` includes `NotNumeric` and cannot express that domain.
The proof route compares fault domains inputwise and successful results where both sides succeed.
Ordinary universal claims still require defect freedom.

The sampler uses the same deterministic assignments for both versions when the prover cannot decide.
Named policy constants fix 1,000 cases and seed 1285. Unsupported operations, lost inputs and asymmetric faults cannot establish equivalence.
The interpreter reads the binder's recorded conversions, including imported and UFCS calls.
Extern-tainted variants use the row oracle and remain survivors when it cannot distinguish them.

All twelve current migration identities remain: two Z3 proofs and ten sampled results.
The historical thirteen-row fixture retains retired row 6.
Sampled results produce `TRULIC3006`. The project can promote it through existing diagnostic configuration without another mutation measurement.
Distinguishable behavior produces a survivor finding with an input. A sampled witness leaves its expected side blank.

After: the root retains 609 variants: 557 by rows, five by defects, 28 by analysis, nine Z3-equivalent and ten sampled-equivalent.
No variant survives or lacks a measurement. Cold and warm builds preserve all 42 root output files byte-for-byte.
The baseline contains no retired acceptance or reason key.

Markdown, HTML, JSON and trust totals show exact coverage, mutation and CC counts per owner and module.
The evidence block replaces the Obligations line. Owners without variants say so.
Pages show counts; JSON retains every variant and complete sample provenance.
The root has 651 outcomes: 648 by rows, one proof-only and two plain arrows that owe no row.
CC totals 623. No coverage configuration key or CC ceiling is added.
The shared hover/status pipeline provides editor parity without a second live cache or new decoration.

The hasher follows binder-owned identities and implicit rejection domains.
Unrelated declarations and payload field names cannot create false dependency edges.
The interpreter fragment remains bounded instead of adding broad String or datatype SMT encodings.

The branch integrates main #1314 through a local merge with pinned parents, without rewriting the approved history.
`ForallBindingTypes` owns written-first binding types. Named rows land on their binder-owned parameter slots.
Landing facts stay local to each row. Proof assumptions tolerate unavailable facts; outcome credit requires strict encoding.
Alias and nested record checks retain their evaluation order and overflow obligations.
The shared-fault mode, recorded conversions and transition entry domains remain intact.

The reviewed benchmark correction stays unchanged.
Its native ledgers include the measured ninth zero count. Its generator assertion checks exactly the local function file and manifest.
All 500 generated files, emitted execution, cold/incremental equality and negative controls remain checked.

## Test plan

Native Windows Release uses normal analyzers, sampled grids, four xUnit threads and repository runsettings.
The merged-input runs pass 12,360 compiler, 3,578 verification, 1,239 LSP, 294 CLI, 184 framework and 69 analyzer tests.
The complete E2E run passes 48,203 tests with no exclusions, failures or skips.
Node 22 passes 463 extension tests, lint and bundle. Full benchmark smoke passes 39 classes and 182 methods.

Bootstrap regeneration passes 15 checks with no output change.
The root has zero logic-hash, row-hash, verdict or count delta against the approved parent.
All twelve complete migration evidence objects remain identical.
One existing encoder refusal remains outside the default failing set.

Proof: `HashBindingIdentityTests`, `SampledConversionTests`, `SharedDefectEquivalenceTests`, `MutationEvidenceTests` and `EvidencePersistenceTests` retake the mechanism regressions.
`ForallBindingTypeTests`, `ClaimScopeTierAgreementTests` and `OutcomeReachabilityTests` protect the integrated binding and landing domains.
The native record is `artifacts/ship-plan-1273/base-1314/validation.md`.

The prior integration and immutable f612 correction have independent approval with no findings.
The correction batch remains consumed. This new base integration requires independent parent review, then the invalidated full native gate.
The CC owner retains the pending cold telemetry output repair and analyzer convergence rows. Publication cannot waive that repair.
Other operating systems have CI-only checks. No GitHub CI success is claimed.

Reviewed locally: 2 combined rounds with gpt-6.1-sol (high). Verdict: approved through f612; this base integration awaits review.
Prior numeric, shared-fault and sampling approvals remain retained. No review budget is reset.

## Linked issues

- Closes #1280.
- Closes #1285.
- Refs #1273 and the integrated #1314 contract.
- Configured CC ceiling remains #1282. Later completion audits remain separate.
