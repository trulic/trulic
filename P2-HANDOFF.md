# P2 handoff — refuse the temporal mismatches (#793 item 2)

Branch `claude/793-refuse-temporal-mismatch`, five commits on `aa658bf`.
Delete this file before merge.

Closes **#835**, **#854**, **#793 item 2**, and carries the analyzer-side cause
routed from **#853**. Two new diagnostic codes: **TRULIC2114** (#854) and
**TRULIC2115** (#835). No new code for #793 item 2 — it lands under the existing
TRULIC2107, as specified.

---

## 1. The measurement, re-taken

The brief said to re-verify the four operations and to believe the measurement
over the brief. Measured on `main` at `aa658bf` through `InvariantClassifier`
(parse → analyze → emit → Roslyn):

| Expression | On `main` |
| :--- | :--- |
| `Date - Date` | `invariant-violation CS0019` |
| `Date + Integer` | `invariant-violation CS0019` |
| `-Date` | `invariant-violation CS0023` |
| `Time - Time` | **clean** |

**The brief's correction is right on all four**, including the important one.
`Time - Time` compiles: the host's `TimeOnly - TimeOnly` yields a `TimeSpan`, so
the subtraction succeeds into a type §3.1 never named and no Trulic rule governs.
It is a silent wrong-type ACCEPTANCE, not a peer of the other three.

**One correction to the brief.** `Time - Time` is not alone.
`DateTime - DateTime` is the same cell one name over — `System.DateTime`
subtracts to a `TimeSpan` too — and it also compiled clean. `OperandTypeGridTests`
already recorded both, as `clean-unnamed-result-type = 2`. Refusing one and not
the other would have left that family at 1, so both are refused and both are
pinned by their ACCEPTANCE rather than by the absence of a code:
`CivilTemporalArithmeticTests.SubtractingTwoOfOneCivilName_WasAcceptedIntoAnUnnamedType_AndIsNowRefused`,
and `probes/793-civil-subtraction-into-an-unnamed-type`.

Two more facts the work turned on, both measured, not assumed:

- `Date < Date`, `Time < Time` and `DateTime < DateTime` are **legal and work**
  on `main`. Widening `IsTemporalBase` without writing the ordering rows first
  would have put a non-overridable error on legal code. The rows are written.
- `DateTime → Instant` at a declared slot **compiled** on `main`, at every
  position and every feed (51 grid cells). Roslyn does not catch it because the
  host defines an implicit `DateTime`→`DateTimeOffset` conversion that reads
  `TimeZoneInfo.Local`. `ScalarSlotFitTests.TheZoneInventingConversion_MovesTheTicks`
  asserts that against the host, so the rule's reason is re-taken rather than
  restated.

---

## 2. Test runs — exit codes, captured before anything else

Run at `68a2bee`, each redirected to a file (no pipe), `$?` read immediately:

```
dotnet test src/Trulic.Compiler.Tests/Trulic.Compiler.Tests.csproj            exit=0
dotnet test src/Trulic.Compiler.Tests.E2E/Trulic.Compiler.Tests.E2E.csproj    exit=0
dotnet test src/Trulic.Verification.Tests/Trulic.Verification.Tests.csproj    exit=0
```

Counts, for reference only — **the exit code is the gate**:

| Project | Failed | Passed | Skipped | Total |
| :--- | ---: | ---: | ---: | ---: |
| `Trulic.Compiler.Tests` | 0 | 6,048 | 1 | 6,049 |
| `Trulic.Compiler.Tests.E2E` | 0 | 17,224 | 2 | 17,226 |
| `Trulic.Verification.Tests` | 0 | 1,595 | 2 | 1,597 |

E2E grew from 15,295 on `main` to 17,226.

The other four projects in `src/Trulic.sln` were run too — a broken LSP or CLI
suite would be a bad handoff even though the brief did not name them. All four
exit 0: `Trulic.Lsp.Tests` (597), `Trulic.Analyzers.Tests` (68),
`Trulic.Cli.Tests` (132), `Trulic.Testing.Tests` (108). That is all seven
projects `ls -d src/*Tests*` reports, so no project is unaccounted for.

Not run: the benchmark smoke gate and the `compile mutate` gate, both CI-only.
`ConfigSeverityPolicy.trulic` gained two verify rows, which can only kill more
mutants, so the `--fail-on-new` ratchet should not move.

---

## 3. The golden delta against #852's grid

`TheGrid_HasExactlyThesePerFamilyCounts`, `Cell_MatchesItsExpectedClassification`
(10,790 measured cells) and `TheOperatorTable_HasExactlyTheseCounts` are all
green. The **total is unmoved at 11,475** — no axis gained or lost a value.

### Slot grid, per family

| Family | Before | After | Charged to |
| :--- | ---: | ---: | :--- |
| `slot-argument` | 4,008 | **0** | #835 |
| `slot-assignment` | 3,134 | **0** | #835 |
| `slot-assignment-explicit-only` | 74 | **0** | #835 |
| `slot-type-mismatch` | 0 | **7,056** | #835 |
| `slot-value-untypeable` | 0 | **196** | #835 (decline) |
| `accepted-inventing-a-zone` | 48 | **12** | #835 |
| `literal-parsed-at-runtime` | 21 | **0** | #854 |
| `literal-not-target-typed` | 3 | **0** | #854 |
| `literal-text-TRULIC2114` | 0 | **24** | #854 |
| `accepted` | 1,714 | 1,714 | — |
| `literal-target-typed` | 32 | 32 | — |
| `not-classified-here` | 1,125 | 1,125 | — |
| `merge-common-type` | 1,176 | 1,176 | — (see §5) |
| `equality-bytes-result` | 52 | 52 | — (#789, out of scope) |
| `equality-bytes-result-string-expectation` | 4 | 4 | — (#789) |
| `equality-literal-cast` | 60 | 60 | — (#789) |
| `literal-text-TRULIC2105` | 8 | 8 | — |
| `literal-text-TRULIC2108` | 8 | 8 | — |
| `literal-text-TRULIC2109` | 8 | 8 | — |
| **Total** | **11,475** | **11,475** | |

Arithmetic: 4,008 + 3,134 + 74 = 7,216 move to `slot-type-mismatch`, which also
absorbs 36 of the 48 zone-inventing cells (the declared-slot half) minus the 196
that DECLINE — 7,216 + 36 − 196 = 7,056. The 24 `literal-text-TRULIC2114` cells
are exactly 21 + 3.

`slot-value-untypeable` is counted apart from the refusals on purpose. **The rule
declined** and **the rule does not exist** are different claims: the binder
resolves no type for `Zone.Utc` or `Bytes.FromHex(…)`, so those cells still reach
the host. A separate count is what notices the day the binder learns those two
spellings.

### Operator grid

`CivilScalars()` is derived from `TemporalArithmeticOperands`, so widening the
temporal refusal to the three civil names moved every cell over them off this
axis. `Uuid` is what remains.

| Family | Before | After |
| :--- | ---: | ---: |
| `clean` | 16 | 4 |
| `clean-unnamed-result-type` | 2 | **0 (family retired)** |
| `division-left-not-numeric` | 16 | 4 |
| `division-left-not-numeric-divisor-unguardable` | 36 | 6 |
| `host-refusal` | 342 | 65 |
| `implicit-rendering` | 4 | 1 |
| `temporal-refusal` | 64 | 40 |
| **Total** | **480** | **120** |

Those 360 cells are not lost. They moved onto `TemporalArithmeticGridTests`'
operand axis — the retirement path `OperandTypeGridTests` itself named — which
grew **from 448 cells to 1,000**, all green. A cell there states what the
language DENOTES; a cell here could only state what the host happened to do.
This grid loses 360 cells and that one gains 552, so measured coverage is up by
192 cells net.

`clean-unnamed-result-type` held `Time - Time` and `DateTime - DateTime` and is
now empty. The classifier keeps the branch, renamed `clean-naming-a-defect`, and
the count table does not list it — so a cell that starts being accepted while
naming a defect fails on the first member.

**Cost of the derived form**, restated for the next person: retirement is not
uniform with the `ConstructMatrix/matrix-baseline.txt` convention. Fixing a cell
edits rules and counts, not baseline lines.

---

## 4. What each item does

### A — `Date`, `Time`, `DateTime` arithmetic (#793 item 2)

`ExpressionTypes.IsTemporalBase` names all five temporal bases, so
`ClassifyTemporalArithmetic` is ASKED for a civil pair instead of declining it.
The table answers by refusing, with ordering over two values of ONE civil name
written out first as a defined row.

Widening the predicate does **not** widen what the encoder reasons over: the
added names give a null `Result` for every operator but ordering, and `Result` is
the only half the SMT tier reads.

`TimelineNameSetTests` held the line as *any name temporal arithmetic READS is on
the timeline*, which `DateTime` now violates by design (#831 took it off). The
invariant is restated on what the table **denotes**: a row producing a value on a
scale must have its temporal operands and its result on the timeline. That is
strictly stronger — it fails on a hypothetical `DateTime + Duration => DateTime`,
which the old form could not see — and it leaves ordering alone, since a
`Boolean` puts no term on a tick line.

### B — the scalar slot rule (#835)

`ScalarSlotFit` is the owner: identical names fit, a whole number fits a wider
numeric slot, nothing else. The governed set is read from
`CommonEmitter.HostMappedScalarNames`.

The site walk is `NumericNarrowingAnalyzer`'s, unchanged — it is already the
owner of *does this value fit this declared slot*, and `OperandTypeGridTests`
closes its position axis against the site kinds in its IL. The one addition is
SCOPE, taken from `BoundSites` over `ExpressionRootEnumerator`'s roots.

### D — proof and conjecture row inputs (from #853)

`TypeChecker.CheckVerifyRowInputs` walked `fn.VerifyBlocks` alone. It asks a new
`RowsOf(fn)` for every verify-shaped row, and
`RowInputTextGateTests.EveryRowKindAFunctionCarries_IsGated` DERIVES the axis
from `FunctionDecl`'s own shape, so a fourth row kind is covered when it is added
rather than when someone notices.

**Confirmed from the brief and kept measured:** the `where` clause was never the
hole. `ScalarLiteralOperands.Collect` already covered a comparison operand there.
`AWhereClauseOperand_WasAlreadyCovered` keeps that a measurement, so this change
cannot be credited with coverage it did not add.

### E — a literal naming no value (#854)

`ScalarLiteralTextRules.Check` gains `Date`, `Time` and `Uuid`. Adding rows to the
OWNER is what makes all three routes agree — the declared-type walk, the literal
SPELLING and the target-typed comparison operand all ask this one table.

### C — ADR-0029's `DateTime` row

**Settled: the `DateTime` row is right and TRULIC2107's refusal is correct.** The
`Duration` row promises that TIMELINE arithmetic discharges; a `DateTime` is not
on the timeline (#831), so the promise never reached the pair and the two rows
never actually disagreed. What was missing was the table saying which TIER its
last column speaks for — the same column says ordering refuses, and ordering two
`DateTime` values is legal at `compile check`. Both are true, of different tiers.
The column is renamed *At the proof tier* and the section says so.

---

## 5. What is NOT closed, stated rather than implied

Each has a committed test that fails the day it closes, so none is a note that
can go stale.

1. **The branch merge** — `merge-common-type` (1,176 cells) and the 12 remaining
   zone-inventing cells. A merge is typed by the host's common-type rule rather
   than by a declaration, so it is a different rule over the same table.
   `TheZoneInventingCells_AreExactlyThese` now asserts `branch-merge` is the ONLY
   position left, so the residual is a count.
2. **An alias-typed slot** — `AnAliasTypedSlot_IsNotCheckedAndSaysSo`. Cause in
   §7.1.
3. **An arithmetic value at a slot** — `AnArithmeticValue_IsNotJudgedHere`. Cause
   in §7.2.
4. **`Zone.Utc` / `Bytes.FromHex(…)` at a slot** — 196 cells,
   `ASpellingTheBinderDoesNotType_ClassifiesUnlikeItsCallFeed`. Cause in §7.3.
5. **#854's acceptance parity** — the text rule buys REFUSAL parity, which now
   holds. A transition `with` still does not target-type a bare literal, so a
   text that NAMES a value is CS0029 there and clean at an `example`. That is the
   emitter half. `AValidTextAtATransitionWith_IsStillNotTargetTyped` measures it.
6. **#854's residual texts** — the `Date`/`Time` check is an UNDER-approximation
   and says so. The compiler targets netstandard2.0, where `DateOnly` and
   `TimeOnly` do not exist, so those two arms ask `System.DateTime.TryParse`
   instead. It is a strict SUPERSET —
   `TheAcceptedSet_IsASupersetOfTheParseTheEmittedCodeRuns` measures the
   containment against the real parses under net10.0 — so the rule can never
   refuse a text the boundary accepts. What it lets through is named text by
   text in `TheResidualGap`: `"09:30"` at a `Date`, `"2026-01-20"` at a `Time`,
   `"2026-06-11 09:30"` and `"2026-06-11T09:30:00Z"` at either. Each row asserts
   BOTH that the gate accepts the text AND that the narrower parse rejects it, so
   a row whose gap closes fails and asks to be removed.

---

## 6. Mutation evidence

Every new rule was reverted in place and the tests that went red were named.
These are one-shot checks done by hand; **CI does not re-run them.**

| Rule reverted | Rows that went red |
| :--- | :--- |
| The three ordering rows in `ClassifyTemporalArithmetic` | 15 `CivilTemporalArithmeticTests.TheSilenceCorpus` rows (`order-Date<` … `datetime-time-order`) |
| The three rows in `ScalarLiteralTextRules.Check` | 30 `CivilLiteralTextTests` rows |
| `fn.ProofBlocks` dropped from `TypeChecker.RowsOf` | 10 `RowInputTextGateTests` rows, the derived convergence gate among them |
| The `ReportIfSlotMismatch` call in `CheckValue` | 1,458 `ScalarSlotFitTests` rows |

Each was restored and the suite re-run green before committing.

`CivilTemporalArithmeticTests` and `CivilLiteralTextTests` were also demonstrated
RED **before** their production change: 12 and 30 fire rows failed while every
silence row already passed, which is the shape a silence corpus has to have.
`ScalarSlotFitTests` was demonstrated red at 1,461 with the code constant and the
fit owner present but the rule unwired.

---

## 7. CAUSE LIST

Real defects found while doing this work. **Not fixed, not filed** — out of scope
per the brief. Each is reachable from a committed test.

### 7.1 `ModuleAnalysis.ResolveBaseTypeName` answers in the wrong scope for a cross-module alias chain

`probes/602-alias-chain-intermediate-collision` is a **legal program** where
`type Flag: Bit` in `B.Lib` unfolds against the CONSUMER's unrelated
`type Bit: Integer`, and the resolver answers `Integer` for a field whose base is
`Boolean`. Harmless today because nothing asked; the first cut of TRULIC2115
asked and put a false non-overridable error on it. The rule now reads DECLARED
names and never unfolds, which is why §5.2 is open. Related to #630. Fixing it is
owner-level: the probe's own comment warns that the obvious repair — indexing the
chain's intermediates into the consumer's flat map — is wrong.

### 7.2 `ExpressionTypes.ResolveDeclaredType` GUESSES a type for arithmetic with one untypeable operand

The `+ - *` case ends `return Synthesised(leftBase ?? rightBase, analysis)`. With
one operand untypeable that is a positive claim built from the other operand
alone, so `(if (a <= b) { at } else { other }) + (b - a)` over instants answers
**`Duration`**. AGENTS.md names this shape exactly — *a decline that still returns
an answer is a positive claim*. Caught by `TemporalDomainTests`' if-fed shift row,
which is a proof that DISCHARGES; TRULIC2115 would have refused a correct
program. §5.3 is the decline that avoids it. The narrow fix is to return null when
either operand base is null, but that moves typing for every consumer including
the SMT tier and needs its own differential surface.

### 7.3 The binder resolves no type for `Zone.Utc` or `Bytes.FromHex(…)`

A static member access and an intrinsic constructor. `ResolveDeclaredType`
answers null for both, so any rule needing a positive determination on the value
declines — 196 grid cells. `Zone` and `Bytes` both have analyzer owners
(`ZoneConstructors`, `BytesConstructorAnalyzer`) that already know these
spellings, so the fix looks small, but `ExpressionTypes` is owner-level.

### 7.4 A transition `with` does not target-type a bare literal

The `example` emitter spells a bare literal through the string-literal scalar
table and the transition emitter does not, so one field walk answers two ways.
This is #854's other half and it is an EMITTER change, outside this PR's surface.
See §5.5.

---

## 8. Notes for the reviewer

- **`docs/diagnostic-codes.md` and `DiagnosticCodes.Snapshot.txt` are generated.**
  Both were regenerated with `UPDATE_GOLDENS=1`, never hand-edited.
  `docs/generated/toolchain/compiler/` too, after
  `ConfigSeverityPolicy.trulic` gained the two band rows.
- **Codes allocated last.** TRULIC2114 and TRULIC2115 follow TRULIC2113, the
  highest 2xxx on `main`.
  `grep -oE '"TRULIC[0-9]+"' src/Trulic.Compiler/Diagnostics/DiagnosticCodes.cs | sort | uniq -d`
  is empty. **Re-check after any rebase** — concurrent PRs collide here.
- **No ADR number was taken.** ADR-0029 is amended in place, not superseded: the
  decision did not change, only the tier its table speaks for.
- **No VS Code extension change.** No new keyword, token or grammar rule.
- **21 construct-matrix cells** added across three axes, each with its legal
  twin. `matrix-baseline.txt` gains nothing: every cell agrees with its intent in
  both directions.
- **Probes**: `796-date-division-and-addition` retires
  (`invariant-violation CS0019 CS0030` → `rejected TRULIC2107`) — its rationale
  had prescribed this exact fix, *"it needs the ordering rows written out
  first"*. Two new probes.
  `796-rejecting-callee-timeline-arithmetic` keeps its classification: the
  arithmetic decline in §5.3 leaves it a CS0019.
- **Nine verification-tier fixtures** were reworked because the analyzer now
  refuses them before the encoder runs — their own analysis-clean gates reported
  it, which is that convention working. Where the encoder's guard is still
  load-bearing (`SmtEquivalenceProver` reaches it with no analyzer in the path)
  the test now calls `ProofDischargeEngine.Discharge` directly and asserts BOTH
  tiers. Where the cell is genuinely unreachable from source, the test became a
  differential twin asserting the diagnostic AND an empty result set.
  `RunUnchecked` exists for exactly those and says so, so the analysis-clean gate
  is not quietly weakened for everything else.
- **The proof `where` vacuity gap** named in the brief was left alone, as
  instructed.
- Out-of-scope issues (#789, #825, #830, #823, #834, #809, #810, #822, #812,
  #739, #675, #83, #124) were not touched. #789's three equality families are
  unmoved at 52 / 4 / 60.
