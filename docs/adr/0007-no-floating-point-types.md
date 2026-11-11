---
status: accepted (numeric arithmetic and boundaries superseded by ADR-0044)
date: 2026-06-13
amended: 2026-11-06
---

# No IEEE 754 floating-point types in the language

Trulic's domain core uses Integer, Decimal and Rational. It admits no float,
double, NaN, infinity or signed-zero domain semantics. The exact numeric contract
is [ADR-0044](0044-exact-rational-arithmetic.md) and language reference §4.8.

## Decision

Generated boundary parsers reject float and double rather than converting them
into apparently exact values. An adapter that starts with an approximate measurement
must explicitly define its approximation before supplying an exact domain value.
A supplied Decimal is preserved exactly; Trulic cannot recover information lost
upstream. Plain JSON numeric tokens are scanned without a floating-point intermediate.

Real-based verification cannot silently stand for IEEE 754 arithmetic. NaN equality,
rounding and platform-dependent operations would require a different model and
contract. Exact business quantities use Rational arithmetic, explicit quantization
and bounded storage conversion. Domain aliases state the business restrictions.

## Consequences

The prior float/double coercion boundary and Decimal arithmetic/refusal statements
are superseded by ADR-0044. Floating point remains excluded as a domain type.
An extern capability may supply an explicitly modeled approximate calculation;
its verification limits remain visible under ADR-0001.
