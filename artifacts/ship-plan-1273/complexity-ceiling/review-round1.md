# Complexity ceiling: independent review round 1

VERDICT: CHANGES

Reviewed head: `8f41bffe5423518b270104aeeba4d029482b37d0`.
Pinned base: `b3441358f76d127e98e079656777780375732621`.
Checkout: `C:/Users/ander/.t3/worktrees/trulic/t3-fa9c469c`.
The checkout was clean at entry. Review covers the complete base-to-head delta and its affected consumers. Only this report is written.

## Findings ledger

### C1 — blocker — transition CC omits executable fallback payloads

Open, round 1. `src/Trulic.Compiler/Analysis/TransitionOwners.cs:17–21`.

The expanded counter visits arrow guards, checks, targets and updates, but does not visit `Command.OtherwiseRejects` or the corresponding fact-entry payloads. `CodeRootEnumerator.TransitionRoots` already identifies these as executable rejection roots. This leaves the complete executable-owner correction unfinished (R2/R4), and the shared descriptor propagates the wrong figure to reporting (R5).

Reproduction, parsed and semantically analyzed through the existing Release compiler assembly on native Windows:

```trulic
module Test.Metrics
error E { Bad(Amount: Integer) }
union State {
  Idle
  Ready
  transitions {
    init Idle
    Go(flag: Boolean) {
      Idle => Ready when flag
      otherwise rejects E.Bad(if (flag) { 1 } else { 0 })
    }
  }
}
```

With `{"complexity":{"max":2}}`, semantic analysis returns zero diagnostics, and `DocOutcomeOwners.Of` returns `Test.Metrics.State.Go`, CC **2**. The source has base 1, one guard and one nested `if`: expected CC **3**, and one ceiling warning. The fallback expression executes when the guard fails; solver reachability is not needed to establish this omission.

Consequence: an above-ceiling owner passes the lint, and Cobertura/JSON/evidence share the understated count.

Smallest fix: count each locally written fallback rejection expression once at the transition-owner counter, including each fact entry's fallback. Preserve decoration ownership and avoid counting inherited/callee bodies. Add demonstrated-red command and fact cases, including a nested decision and a no-decision control; pin exact CC, warning count and reporting agreement.

### C2 — blocker — decimal rounding accepts non-integral configuration

Open, round 1. `src/Trulic.Compiler/Config/TrulicProjectConfigLoader.cs:618–625`.

`TryGetDecimal` rounds JSON values that exceed decimal precision before the bounds and integer checks. Testing the rounded value does not enforce R1's positive integral Int32 contract.

Native Windows calls to `TrulicProjectConfigLoader.Parse(json, "trulic.json")` through the existing Release compiler assembly produce:

| JSON `complexity.max` token | Loaded maximum | Diagnostic count | Required result |
|---|---:|---:|---|
| `1.00000000000000000000000000001` | 1 | 0 | Config error: fractional |
| `0.99999999999999999999999999999` | 1 | 0 | Config error: fractional and below 1 |
| `1e0` | 1 | 0 | Accept 1 |

Consequence: invalid configuration silently enables a ceiling with a different value. The existing `1.5` test cannot distinguish exact validation from rounded validation. This finding does not assert that the current schema library preserves arbitrary precision; independently enforcing the stated input contract is required.

Smallest fix: validate integrality and bounds from the JSON number's exact decimal representation, including its exponent, before conversion. Keep valid integral `1.0`/`1e0` notation and existing config diagnostic policy. Extend the numeric boundary grid with these fractional controls and demonstrate red before repair. Avoid introducing a general configuration framework.

### C3 — blocker — required independent owner population and counting grid is absent

Open, round 1. `src/Trulic.Compiler.Tests/Config/ComplexityConfigTests.cs:24–62` and `src/Trulic.Compiler.Tests/Analysis/CyclomaticComplexityTests.cs:15–42`.

`EveryOwnerUsesTheSameStrictThreshold` selects six handwritten family names and parses one fixture for each. Nothing independently bounds the governed declaration/owner population or fails when a supported form disappears. Its location assertion compares the diagnostic to the same descriptor used to produce that diagnostic, rather than an independently expected source location. The two new count regressions exercise one function check and one command target; they do not cross the newly admitted counting positions with owner kinds. C1 is an executable rejection position this selection misses.

This fails the explicit R6/full-grid requirement and the planning contract's independent population requirement. Existing lambda/table/shadowed-arm and decoration tests provide useful retained coverage, but do not establish this new grid's completeness. Command overloads, multiple fact entries, same-named function/check owners, inherited clauses and nested update/rejection expressions need independent identities/counts at this boundary. A six-item list cannot certify its own completeness.

Smallest fix: extend the existing tests with a population check derived independently from the governed declaration shapes, with explicit exclusions for non-executable declarations and bodyless externs. Build the threshold/count cases from declared axes, pin independent target/kind/location/CC expectations and exact counts, and cover the new root positions across their applicable owner kinds. Name any inexpressible sub-cube beside its axis. Include a sensitivity check that detects omission of a supported owner or root. Reuse the existing counting/coverage fixtures instead of adding a second production owner enumerator.

## Requirement assessment

| Requirement | Reviewed evidence and remaining gap |
|---|---|
| R1: optional positive bounded Int32; no default, coverage config or syntax | Config model/loader/editor schema provide the intended narrow surface. Empty/absent config and common malformed cases are pinned. `1.0`/`1e0` now work. C2 prevents approval of exact input validation. |
| R2: shared strict per-owner warning and complete severity mapping | `ComplexityPolicy.Exceeds` owns `cc > maximum`; default warning and all override states are tested. Local TRULIC3023 occurs once in DiagnosticCodes on this base and is reflected in the generated inventories. C1 understates some owners. Final-main reconciliation remains required. |
| R3: CLI/generator/LSP parity | W1/W2/W3 cover default/warning/error/info/none; CLI exits are 0/0/1/0/0. LSP pins the complete published diagnostic set for its fixture. Generator pins the selected code's count and severity. No new channel-specific reporting implementation is introduced. |
| R4: source owner descriptor, identity/location, complete source counts | Descriptor moved to Analysis; docs, ceiling, coverage and evidence consume it. Check and overload/fact identities retain their existing owners. Function checks and transition target decisions have demonstrated-red fixes. Primary-error refusal is tested; band-3 evidence errors do not suppress the lint. C1/C3 remain. |
| R5: coverage metadata, sums, cross-surface consistency | FunctionCoverage carries nullable source CC. Missing metadata throws; empty export totals zero. Whole-document exporter pins and the independent 2/2/1/4 owner vector exercise class/package/root sums and JSON/evidence totals. Existing docs/evidence tests cover rendering. No new doc field requires a schema extension. C1 affects the source count these surfaces share; passing agreement does not prove that count correct. |
| R6: dogfood, schemas, inventories, canonical docs and sensitive grids | Pure threshold decision is dogfooded with a thin adapter and bootstrap. Canonical coverage/language/CONTEXT claims and editor schema are updated. Generated inventories and bootstrap are validated. C3 leaves population/grid coverage incomplete. Root generated docs and mutation-baseline regeneration are explicitly deferred to integration, not waived. |

## Validation evidence inspected

Read AGENTS.md, compiler/binder/dogfood/diagnostic guidance, testing guidance, ship-plan contract/scope/smallest-fix/Build/Review and validation procedure. Read state.md, build-report.md, validation.md and source-identity.txt. Read the planning document at `C:/Users/ander/.t3/worktrees/trulic/t3-82b4f041/artifacts/ship-plan-1273/evidence-integration/complexity-next-plan.md`; it is absent from this checkout. Read #1282/#1275 bodies and their empty comment lists through read-only `gh` calls.

The decompressed `source.patch.gz` SHA256 matches its recorded identity: `cdde4e90de3aeabd07a8853453e8299a85cd912d8f7d810bf5412e1cd2664dfa`. Its paths cover the production/test/docs source delta. This is evidence from the recorded dirty-base patch, not a claim that tests originally ran on a clean committed head.

Parsed native TRX results directly and checked per-result counts against summaries:

| Record | TRX | Executed / passed / failed |
|---|---|---:|
| G5 | final-compiler.trx | 123 / 123 / 0 |
| V1 | green-verification-2.trx | 223 / 223 / 0 |
| W1 | green-lsp.trx | 7 / 7 / 0 |
| W2 | green-generator.trx | 5 / 5 / 0 |
| W3 | green-cli.trx | 8 / 8 / 0 |
| F2 | final-bootstrap.trx | 1 / 1 / 0 |

All six summaries are Completed. Counts are per invocation, not distinct tests. Read G5's log: it explicitly rebuilds Runtime and Compiler in Release. Read R3's log: it explicitly builds Runtime, Compiler, Analyzers, SourceGenerator, Verification.Execution and Verification. Read B1's successful explicit Verification build and V1's subsequent test run. These support the recorded recovery from stale assemblies under `BuildProjectReferences=false`; that flag alone would not establish source provenance. Normal analyzers remain enabled in the recorded commands. Earlier aborted/stale runs remain excluded.

Red evidence has bounded meaning:

- R1/red.trx: 24 failures. The config branch and check-count failures establish those missing mechanisms. Reserved `Ceiling` fixtures do not establish a valid complete ceiling pipeline regression. No full valid-owner red grid is claimed.
- R2/red-transition.trx: one failure, nested target expected 2 versus actual 1; valid count-specific evidence.
- R3/red-cobertura.trx: one failure, whole document expected nonzero complexity versus literal zero after restoring the old exporter; metadata was retained deliberately. It isolates the exporter, not every owner count.
- R4/red-numeric-notation.trx: 15 executed, 13 passed, two failures for `1.0`/`1e0`; evidence for notation acceptance, not arbitrary-precision correctness.

No broad suite was rerun. Additional checks only reproduced C1/C2 through public compiler APIs in PowerShell, loading `src/Trulic.Compiler/bin/Release/netstandard2.0/Trulic.Compiler.dll`. C1's final successful reproduction parses and analyzes the complete fixture above, enumerates `result.Modules`, and reads `DocOutcomeOwners.Of(module)`. C2 directly calls the public config parser on the listed tokens. These are one-off review observations recorded here; they are not committed regression tests or CI assertions. Earlier exploratory C1 snippets with lowercase variant-field names failed parsing and are not evidence for the finding. The final fixture uses `Amount` and has no analysis diagnostics.

## Boundaries and next action

This verdict does not reopen approved b344 underlying behavior, #1280 persistence/hash, #1285 sampler, primary transition reachability or SourceFileLocator. Existing boolean-spine and syntactically shadowed-arm conventions remain unchanged by this review.

Builder should repair C1/C2 at their owners and complete C3, demonstrate the focused regressions red, then validate the affected selection and return an immutable head for a scoped re-check. Round 1 is spent; no correction batch is consumed by this review.

Parent still must integrate the approved immutable dependency owners. Primary `f99216ba7ff6ed60c5f8953e53713adf4fafe26d` is approved and published with CI pending; reader `3fdb943d` is approved separately. Their combined integration, root docs/baseline regeneration, final dependency review and full native Windows Release gate remain **PENDING**. This review grants no PR readiness or umbrella completion. No commit, push, external message, subagent, watch or production/test edit occurred.

Usage: host token/cost telemetry is unavailable; no usage totals or percentages are inferred. One independent review agent; no delegated work.
