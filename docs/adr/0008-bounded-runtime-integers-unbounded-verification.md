---
status: accepted (verification half extended by ADR-0009)
date: 2026-06-17
amended: 2026-10-22
---

# Bounded runtime integers, unbounded verification integers

> **Amendment 2026-10-22 (#1246).** `Integer` is the only whole number
> ([ADR-0038](0038-one-spelling-per-built-in.md)). The `Int64` and `Int32`
> sentences below are superseded: `Int64`, `Int32` and `Byte` are no longer
> Trulic types, and each is `TRULIC2159` in a type position. Every `Integer`
> lowers to `long`, and a narrower range is a `check` clause. The split this ADR
> records, a 64-bit run-time model and an unbounded proof model, stands.

> **Amendment 2026-10-21 (#922).** The `proof` and `conjecture` keywords are
> removed. A universal claim has one spelling, `verify "label" forall (…) [where
> …] { … }`, allowed only on a function's `verify` block. Z3 answers it first.
> Only when Z3 refuses does the sampler answer it, and the refusal still warns
> (`TRULIC3006`). The claim carries one of four badges: `proven`, `sampled(N)`,
> `failed` or `refused`. Below, read "`proof`" as the Z3 tier of a `verify …
> forall` claim and "`conjecture`" as the sampler tier that answers after a Z3
> refusal. Z3 keeps the unbounded-ℤ model. The sampler, which now runs only
> after a Z3 refusal, keeps the full-runtime-width rule of ADR-0009.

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

The split has two sharp edges. A `check` can state a bound that no value of its
operand can meet. Also, an emitted comparison can contain an integer literal
that C# cannot compare with `long` or `int`. The host then reports CS0034.

`IntegerRangeAnalyzer` (TRULIC2054) closes both edges. It reports a representable
dead `check` as advice. It refuses an emitted comparison whose literal is below
`Int64.MinValue` or above `Int64.MaxValue`. The refusal covers typed wrappers,
calls, and aliases through the shared binder. Proof and conjecture rows stay
outside this emission rule because no emitter lowers them.

## Consequences

- Authors get a diagnostic when an integer constraint cannot mean what it says
  at runtime, instead of a dead check or a Roslyn error in generated code.
- Proofs and conjectures keep the fast, decidable unbounded-ℤ model; the
  conjecture sampler does not report counter-examples produced by 64-bit
  wrapping (a product near the boundary stays exact, #358).
- Overflow remains a runtime defect by design: it throws, it is never a verified
  property and never a silent wrap.
