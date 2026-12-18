---
status: accepted
date: 2026-12-18
---

# ADR-0072: Operands run once in source order

Related: #1856, #1858, #1815, #1173. Amends the §4.3 note in [ADR-0017](0017-spec-honesty-cuts-and-rejections.md).

## Context

#1173 made a rejecting or emitting call usable as an operand. The compiler moved each such call ahead of its statement and ran the rest of the statement after it. The order of evaluation then depended on the callee's signature, not on the source. In `(n + 9223372036854775800) - First(n)`, `First` rejected at `n = 8` before the sum could overflow. In `Wrap(n, First(n))`, where `n` lands at a checked alias, `First`'s rejection won over the landing's rejection on its left. A case written by name, `Pair.Both { High: n, Low: n }`, ran its payload in declaration order, and a `with` ran the values of a nested path, `r with { A.X: n, B: G(n), A.Y: H(n) }`, together with the other values of that field. #1815 showed that the proof tier must model the actual order, and #1892 taught it the moved calls. A reader could not predict which failure a caller sees.

## Decision

- A statement evaluates each operand and argument that it reaches once, left to right, in the order the source writes it. A record or a case built by name and a `with`, nested and indexed paths included, run their values in written order.
- The first rejection or defect ends the statement. A later operand does not run.
- A conditional position runs only when reached: a branch of `?:`, a `match` arm or guard, the right operand of `&&` or `||`, a lambda body and a table row. The existing refusals stay: TRULIC2139 for a rejecting or emitting call in such a position, and TRULIC2141 in a position with no channel.
- Events join the caller's events in the same order.
- One plan decides the order for a statement in the core IR. The generated C#, the Core-IR evaluator (and so mutation runs, samples and traces) run it. The proof tier reads the typed IR in written order and assumes a callee's checks only for what runs after the call.

## Constraints

- Generated C# evaluates operands and arguments left to right. A value that a later effect must wait for goes to a temporary first.
- A proof result, a sample or a mutation verdict must describe the order that the program runs.
- Cached evidence carries the toolchain fingerprint, so a result from the earlier order is not reused.

## Alternatives considered

- **Keep the calls ahead of the statement and document it.** The order still depends on the callee's signature, and an edit that adds a `rejects` clause moves a call silently.
- **Move all fallible work ahead of the statement.** A landing or an overflow would still race a call, and the rule needs a second list of what can fail.
- **Refuse a statement whose order matters.** This refuses ordinary arithmetic beside a call, and the author gets no predictable model.

## Consequences

- A caller can see a different first failure after this change: a defect or a landing on the left now wins over a call on the right. A function whose rows named the later rejection needs new rows.
- The proof tier reads a check payload with two calls without the refusal that the moved calls needed.
- Generated C# writes more temporaries when an operand stands to the left of a rejecting or emitting call.
- A new core-IR value that can fail or run work when it is read must not count as inert in the plan.
