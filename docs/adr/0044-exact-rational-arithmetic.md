---
status: accepted
date: 2026-11-06
---

# Exact Rational arithmetic and explicit bounded storage

Fractional business arithmetic must preserve the exact supplied value. Decimal
storage cannot represent every quotient or product. Using host Decimal operators
therefore allowed a computation to lose information before settlement.

## Decision

The numeric contract is [language reference §4.8](../language-reference.md#48-arithmetic-division-and-rounding).
`Rational` is an immutable canonical fraction backed by BigInteger. Its default
is zero; equality, hashing and ordering use the value. It targets netstandard2.0.
Integer-only arithmetic remains checked. Fractional arithmetic produces Rational
independently of its destination. Fractional literals default to Rational; exact
contextual literal capture does not choose arithmetic for a surrounding term.

Quantization chooses a positive zero-origin grid and retains Rational, including
`to 0`. Exact representation methods separately check Decimal or Integer storage.
A grid point retains Rational even when its value does not change; removing the
quantization can therefore change later arithmetic. Whole-number quantization
has no redundant-operation refusal. A nominal domain checks meaning after those choices. WeightedSettlement separates
its cent-grid Money domain from its explicit Decimal storage adapter. Its ordered
remainder policy preserves the total rather than rounding each share independently.

Generated parsers enforce the exact numeric host boundary in the
[language reference §3.1.4](../language-reference.md#314-decimal-precision-scale-and-range).
It also governs opaque generic fields and dictionary keys.

The SMT encoding uses Real as an overapproximation, not as a claim that every
Real model inhabits Rational. Permitted universal absence follows from UNSAT.
SAT evidence requires exact Rational inputs, refinements, path and outcome replay.
Algebraic-only models grant neither positive witnesses nor concrete failures.
Unsupported native quantified Real patterns refuse honestly. Decimal and Integer
inputs retain their typed bounds and representation restrictions. Conversion and
checked Integer operations retain definedness obligations. Strict alias gates
require proof; samples cannot replace it.

`rounded` encodes exactly. The encoder divides the value by the grid step and
floors the result with `to_int`. Each mode then selects the floor or the next
grid index from the remainder against one half, the sign, and, for HalfEven,
the parity of the floor. Three shortcuts return the operand without this logic
or a grid numeral: an Integer operand at `to N`, a declared Decimal input at
`to N` with `N >= 28`, and a constant already on the grid. Random samples
almost never meet a tie, so `RoundingTieGridTests` sends each decision point
through Z3 and the run: a tie for a half mode, a grid point for a directed mode,
for each sign, grid form and operand. Its shortcut cells use a grid past the
numeral budget, so a lost shortcut becomes visible. A hand edit of each mode's
rule turned that mode's cells red once (#1261); CI does not repeat that edit.
An exact conversion of a rounded value keeps its definedness obligation: Z3
proves it on a bounded domain, and on an unbounded domain Z3 gives an input
outside the range, which the run confirms (ADR-0009, amendment 2026-11-09).

There is no mathematical bit cap. Allocation, cancellation and solver budgets are
operational failures; they grant no proof, rejection or successful sample. Finite
sampling retains its bounds, provenance and loss. Mutants are retyped, and invalid
variants remain separate from row kills. Changed toolchain assemblies invalidate
proof/landing caches. Committed mutation counts are ratchet expectations, not current
producer evidence. Reusing a verdict requires matching source, catalog and a complete
live measurement under the current toolchain fingerprint; a cold or expired build
remeasures. The editor exposes only current-producer measurements. The existing
outcome cache keeps warm runs efficient. `MutationGateTests` and
`RationalMutationTests` hold both cold and warm routes.

Check-edit equivalence compares predicates under earlier checks. Checked aliases
use their shared evaluation parameters at the base type, preserving parent-domain
restrictions without assuming the edited check. Unchanged rejecting bodies do not
enter this comparison. Error-label edits still refuse; alias disproofs report exact
inputs without offering a synthetic Boolean row as a constructor row.
`MutationProofAndEquivalenceTests` covers numeric bases, parent aliases, grid fixed
points, rational witnesses and irrational-only refusal.

Pure classifications and mappings stay in dogfooded Trulic policies. Host JSON codecs inspect CLR numeric interfaces in C# so the netstandard2.0 bootstrap can reject newer host scalars without referencing their framework types or loading compiler policies into the host. BigInteger
arithmetic and exact text scanning remain C# because the language lacks the required
primitive arithmetic and scanning facilities. Z3 interop, CLR emission and I/O stay
thin C# adapters at their existing owners.

## Consequences and alternatives

This supersedes the Decimal arithmetic/refusal portions of ADR-0002, ADR-0007,
ADR-0009 and ADR-0042. ADR-0008's checked Integer rule remains. ADR-0038 retains
one spelling per built-in; Rational adds a fractional value, not another Integer width.

Implicit Decimal rounding was rejected because it loses information before the
business policy can choose a grid. A Rational bit cap was rejected because it adds
an unstated mathematical precondition. Treating every Real SAT model as Rational
was rejected because irrational witnesses can invent inhabitants and failures.
Rejecting every Rational proof was rejected because ordinary variable-weight
allocation has a useful exact proof. The remaining solver incompleteness is visible.

Existing computed Decimal slots must widen to Rational or request an explicit exact
conversion after settlement. No compatibility cast restores the old rounding path.
The reference, generated artifacts and corpus migrate with the implementation.

## Backend encoding resources

The backend bounds decimal-grid numeral encoding at 1024 places, through
`NumericEvidencePolicy.EncodesDecimalGrid`. This bounds power construction,
decimal rendering and the numeral sent to the solver. It is an operational
budget, not a mathematical value limit or a runtime arithmetic precondition.
Already-on-grid Integer terms, declared Decimal inputs and exact constants need no such numeral. A conditional conversion tag alone supplies no input-domain guarantee.
An exhausted encoding budget yields operational Unverified evidence, never a
sampled success or a domain rejection. `RationalProductionTests.ExtremeGrid_EncodingBudgetIsOperationalWithoutSampling`
and `CompileCommandTests.ExtremeRoundingPrecision_CompileReportsOperationalLoss`
exercise the discharge and command boundaries.

An implicit conversion of a stored List, Option or Map into checked alias
elements requires an element proof. The current encoder declines this
conversion with TRULIC3020. Construct each checked element before storing the container, proving its checks
or handling its rejection. Existing checked containers and explicit element
construction retain their ordinary rules. `RationalProductionTests.StoredContainerLanding_AllCheckedSlotsDecline`
crosses the supported containers, numeric representations and executable slots.
