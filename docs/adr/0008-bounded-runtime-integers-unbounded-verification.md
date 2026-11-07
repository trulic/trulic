---
status: accepted (amended by ADR-0009 and ADR-0044)
date: 2026-06-17
amended: 2026-11-06
---

# Bounded Integer inputs and checked arithmetic obligations

## Decision

Integer is the only whole-number type and lowers to Int64. Integer-only addition, subtraction and multiplication are checked. A Rational destination does not change those operations; authors widen an operand explicitly when they intend exact fractional arithmetic. Narrower domain ranges belong in alias checks.

Verification uses mathematical Z3 Int operators with bounded Integer inputs and checked-operation definedness obligations. Every numeric VC owner retains the input domain; an unbounded SMT sort does not make an unrepresentable Integer input legal. A claim that could overflow cannot receive a defect-free proof. The sampler executes the same checked operations and keeps operational losses separate from arithmetic defects.

[ADR-0044](0044-exact-rational-arithmetic.md) supersedes the former unbounded-input proof statement and adds unbounded exact Rational values. Decimal inputs retain their finite representation and bounds. Rational results inherit neither bounded representation's limits.

## Reasons and trade-offs

Mathematical integer operators retain useful linear reasoning without modeling every operation as a bit vector. Explicit input bounds and definedness obligations establish the runtime contract. Overflow cannot be excused merely because it throws: ADR-0009 requires verified code to be defect-free on its claimed domain.

Making every Integer a BigInteger would change host/storage representation and remove the bounded count contract. Rational supplies unbounded exact computations where that model is wanted, while explicit representation checks select bounded outputs.

## Consequences

The shared binder and numeric analyzers judge literal capture and slot conversions. Typed proof and witness owners preserve bounded inputs, full refinements and definedness. Exact widening never silently chooses different arithmetic. See `RationalTests`, `EmittedCodeExecutionTests` and the production Rational verification tests for executable controls.
