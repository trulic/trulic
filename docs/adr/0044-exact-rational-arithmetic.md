---
status: accepted
date: 2026-11-06
---

# ADR-0044. Keep fractional arithmetic exact until the rule chooses a grid

A share of an amount can have an exact value that no finite decimal represents.
If division silently rounds to the storage type, the application loses information before it can apply its settlement policy.
Rounding each share independently can also change the total.

Use `Rational` for [fractional arithmetic](../language-reference.md#48-arithmetic-division-and-rounding).
The operands determine the arithmetic. A destination cannot change earlier operations ([ADR-0008](0008-bounded-runtime-integers-unbounded-verification.md)).
Represent equal fractions identically so that equality, order and hashing agree.

## Three separate decisions

A rule can select a point on a grid, require a value to fit a storage type and check a business constraint.
Each answers a different question.
For example, a payment can fall on a cent boundary yet exceed the range of its ledger or the limit of an account.

Keep the result of quantization rational even for a whole-number grid.
Otherwise a change in precision could also change the arithmetic of the next operation.
Make bounded conversion explicit and exact.
An arbitrary cap on fraction size would add an unstated business precondition.

## What the solver can establish

The reals include every rational and also values no rational can represent.
Absence of a counterexample over the larger domain suffices.
A candidate witness in that domain requires exact inputs and a replay of the path and result.
An irrational model alone establishes neither a defect nor the existence of a legal value.
Rejecting all such proofs would lose useful evidence for variable allocations.

Preserve bounds and representation requirements for each input.
A check under examination cannot supply its own assumption, including when a mutation changes that check.
For rounding, exact ties and the sign of the value matter. Random samples rarely reach a tie.

## Backend encoding resources

A decimal grid can require a large power of ten just to state the solver query.
Limit that encoding to 1024 places.
An operand already on the grid can avoid the numeral when its declared domain or exact value establishes that fact.
A conversion on one branch alone gives no such guarantee.

A sampled call can repeat the allocation for every input.
Apply the same limit before a sample evaluates the grid, even if a particular operand already fits.
The limit leaves the mathematical domain and runtime precision unchanged.
An exhausted budget grants no evidence and cannot become a domain rejection.
See [numeric evidence](../language-reference.md#488-smt-evidence-and-operational-limits).

An implicit conversion of stored container elements to checked aliases would need a proof for each element.
Without that proof the [landing gate](0042-an-unproven-landing-does-not-build.md) must refuse the conversion.
The author can construct and check each element before storage.
