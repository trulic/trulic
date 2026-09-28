---
status: accepted
date: 2026-06-13
---

# No IEEE 754 floating-point types in the language

Trulic models the domain core — what is valid, what transitions are allowed,
how decisions are derived. Its numeric surface is two types: `Integer` (Z3
`IntSort`) and `Decimal` (Z3 `RealSort`). Authors declare higher-level domain
types such as `Money`, `Quantity`, `Weight`, `Length`, and `Volume` over the
numeric base that matches their model. A
recurring request is to add `float` / `double`. This ADR records that Trulic
**does not** admit IEEE 754 floating-point as a domain type, and why that
follows from the verification guarantee rather than from missing effort.

## Decision

**No `float`, `double`, or any IEEE 754 type is a Trulic domain type.** The
numeric domain surface stays `Integer` + `Decimal`. Floating-point values are
permitted **only** as an input format at the boundary parser, where they are
validated and coerced into `Integer` or `Decimal` — never surfaced into module
logic, fields, or proofs.

The guarantee Trulic keeps is not "we verify everything." It is: **a `verified`
result is trustworthy, and anything we cannot soundly prove is visibly
`refused`, never silently passed.** Floating-point breaks that guarantee in three
independent ways, any one of which is disqualifying.

### 1. It is unsound against the existing Real encoding

`Decimal` maps to Z3 `RealSort`, and the gap between the two is narrow and
STATED: a `Decimal` is an exact decimal, so the proof reasons about the value
the generated code computes, up to two limits the tier answers for rather than
inherits. Its range is finite, so every `Real` arithmetic result carries a
defect-freedom obligation against it (ADR-0009's note, language reference
§3.1.4), and its precision is finite, so the refusal predicate keeps a
rounding-bearing operation away from the solver (§4.8.8) and §3.1.4 states what
that predicate does not reach. IEEE 754 doubles are *not* reals, and no
statement narrows that gap. Addition is non-associative,
`0.1 + 0.2 ≠ 0.3`, `NaN ≠ NaN`, and there are signed zeros and infinities. A
`proof` reasoning over reals while the emitted C# computes doubles would assert
properties the runtime does not hold — the worst failure mode for a
verification language. The Real encoding cannot be reused; floating-point would
require Z3's bit-blasted `FPSort` theory.

### 2. The FP theory collapses the narrow, decidable core

The SMT tier is deliberately narrow — linear arithmetic, booleans, structural
equality — which is what makes discharge fast and the always-available guarantee
(Z3 always bundled, ADR-0002) credible. `FPSort` turns linear arithmetic into
nonlinear bit-vector reasoning. Proofs that discharge in milliseconds today
would time out and land in `unverified` (an error). Admitting `double` would
trade the cheap, decidable core for an expensive, frequently-undischargeable
one across every proof that touched it.

### 3. It leaks platform non-determinism

Trulic guarantees deterministic logic. IEEE 754 results vary with FMA
contraction, x87 vs SSE code paths, and library rounding modes. A domain type
whose value depends on where the code runs is incompatible with "valid by
construction."

### Domain fit, not just tooling

Even with a perfect solver, floating-point would be the wrong tool for this
domain. Business invariants are exact; the quantity types exist precisely
because money and measures must not carry rounding surprises. `double` invites
authors to express exact domain quantities in a type whose equality and
rounding cannot be reasoned about — exactly the footgun the language exists to
remove. Floating point is the right tool for physics, graphics, and ML, none of
which is the domain core Trulic claims.

## Boundaries

- **Floats live at the boundary only.** The generated boundary parser already
  accepts incoming `double` / `float` from JSON, guards against NaN / ±Infinity
  / out-of-range, and rejects non-integral coercions into `Integer` rather than
  truncating (`TryDecimal` / `TryInt` in `ParserEmitter.cs`, covered by
  `BoundaryParserCoercionTests`). This is the correct and only home for
  floating-point: an input format to be validated into an exact type, not a
  domain type.

- **If irrational / transcendental math is ever needed** (compounding,
  geometry), the language-consistent answer is *not* `double`. It is either a
  `refused`-by-default extern capability (ADR-0001), so the impurity is explicit
  and quarantined from proofs, or an exact rational / fixed-point type that
  preserves decidable reasoning. Neither is in scope here; this ADR only forecloses
  IEEE 754 as a domain type.

- **This is a language-surface decision.** It changes no name resolution or
  emit behavior; it records why a numeric type is absent.

## Consequences

- Authors cannot model quantities as `double`; they use `Decimal` (or a quantity
  type) and get arithmetic a proof can reason about: exact between the bounds
  the language reference states for the type, rounding at the scale limit
  rather than drifting there, and throwing rather than saturating outside them.
  A `double` gives none of the three. Division and `rounded` over `Decimal`
  remain `refused` in proof discharge (ADR-0002) — the same refuse-don't-pretend
  posture extends here by excluding the type rather than refusing every operation
  on it.
- A request for `float` / `double` in a module has a documented, principled
  answer instead of an ad-hoc "no."
- If a future exact-rational or extern-math path is pursued, it starts from this
  ADR's framing rather than reopening the floating-point question.

## Related

- **ADR-0001** — `extern module` discipline; the quarantine path for any future
  impure numeric capability.
- **ADR-0002** — unified verification runtime: narrow SMT tier, Decimal-as-Real
  with refusal, four-state model, Z3 always bundled. This ADR is a direct
  consequence of those commitments.
