---
status: accepted (verification half extended by ADR-0009)
date: 2026-06-17
---

# Bounded runtime integers, unbounded verification integers

Trulic's `Integer` is one type with two faithful models: the verification tiers
reason about it as unbounded mathematical ℤ, while generated code lowers it to a
fixed-width machine integer. This ADR records that split, why it is sound, and
where the two models are reconciled.

## Decision

- **Runtime.** `Integer` and its explicit spelling `Int64` lower to C# `long`;
  `Int32` lowers to `int`. All arithmetic (`+`, `-`, `*`, unary `-`) is emitted
  **checked**, so an operation that exceeds the width throws `OverflowException`
  rather than silently wrapping (recorded with the numeric-safety work in #356).
- **Verification.** The proof tier encodes `Integer`/`Int32`/`Int64` as Z3
  `IntSort` (unbounded ℤ), and the conjecture sampler interprets integer
  arithmetic over `System.Numerics.BigInteger`. Neither wraps; both reason about
  the exact mathematical value.

The two models are deliberately different. They are reconciled by the
**checked-overflow contract**: because runtime overflow throws instead of
wrapping, every execution that *completes* agrees with the unbounded-ℤ proof,
and any execution that would disagree (an overflow) is a loud runtime defect,
not a silent wrong answer. A proof of `forall n: f(n) == n + 1` is therefore
sound for every input the runtime accepts — the boundary case where `n == long.MaxValue`
does not produce a wrong `n + 1`, it throws.

## Why not make them identical

Two alternatives were available and rejected:

- **Bound the prover to 64-bit (bit-vector `long` with overflow).** This would
  make the prover model the machine exactly, but it collapses the clean linear-
  arithmetic core into bit-blasted reasoning, costing decidability and speed for
  the common case, to model a boundary the checked-overflow contract already
  makes safe.
- **Emit `BigInteger` at runtime.** This would make runtime match the prover,
  but it pushes an unbounded-allocation numeric type into every domain value and
  every host-boundary field, contradicting the "domain core, not a general
  numeric library" stance. Fixed-width integers are what hosts and storage
  expect.

## The remaining gap this closes

The split has one sharp edge: a `check` whose constant bound lies outside the
runtime width is **satisfiable to the prover but dead in the emitted code**. For
example `type Big: Integer check value > 9223372036854775807` is satisfiable over
ℤ (`value = 2^63` witnesses it) yet no `long` can exceed `long.MaxValue`, so the
generated check rejects every value with no diagnostic.

`IntegerRangeAnalyzer` (TRULIC2054) closes this: a `check` comparing a
bounded-integer operand against a literal outside that operand's runtime range —
or a boundary comparison that can never hold (`value > MAX`, `value < MIN`) — is
reported at the source rather than shipping as silently-dead generated code.

## Consequences

- Authors get a diagnostic when an integer constraint cannot mean what it says
  at runtime, instead of a dead check or a Roslyn error in generated code.
- Proofs and conjectures keep the fast, decidable unbounded-ℤ model; the
  conjecture sampler does not report counter-examples produced by 64-bit
  wrapping (a product near the boundary stays exact, #358).
- Overflow remains a runtime defect by design: it throws, it is never a verified
  property and never a silent wrap.
