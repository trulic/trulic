---
status: accepted
date: 2026-12-18
---

# ADR-0077. A decision that reads a protected value protects the inputs of its function

## Context

Redaction followed data flow only. In `if (n == Pin() + 5)`, the result of the function does not depend on the
protected value, but each input that reaches the `then` branch is that value plus five. The `TRULIC3005` hint
named the input `n = 917338`, a mutation hint named it, and `trulic compile fix` wrote the row `(917338) == ___`
into the source (#1940). The build output, the reports and the guide showed the same input.

The fix must not change a verdict, a failure count or a location. A public rule must keep its rows.

## Decision

A function whose decision reads a protected value has protected evidence. A decision is an `if` or `?:`
condition, a match subject, pattern or guard, an input of a decision table, or a `check` condition. It reads the value
directly or through a `let`. A function that calls such a function also has protected evidence, because the
result of the call depends on the value through control flow. The hints of the function name no input or row,
`compile fix` and the editor add no row, and the reports and the guide hide its diagnostics as they hide those
of a function with a protected result. The source text of a
decision stays visible in a mutation edit, because it holds no sample value.

This assumes that the function is the right grain. A finer grain needs a rule for each outcome that the decision
does not dominate.

## Alternatives

- **Treat a control dependency as taint.** The taint analysis would then report flows that the author did not
  write, and the verdicts of `propagates` checks would change.
- **Protect only the outcomes under the decision.** Z3 picks an input at the edge of a condition, so an input
  that reaches the `else` branch can also state the value, for example `n = 917333` for `n > Pin()`.
- **Hide the decision text in the mutation edit.** The edit would show `[redacted]` for code that states no
  value, and the reader could not see which code the variant changes.

## Consequences

The build output keeps each failure and its location, and says that an input exists. A change to the `redacts`
of a tag changes the Logic Hash of each declaration that uses the tag, so the editor runs and solves that code
again. The editor also applies the decision each time it reads a cached suggestion. The local mutation evidence under `.trulic` and `mutation-baseline.json` keep the raw inputs; they sit
beside the source, which holds the value. See [§9.6](../language-reference.md#96-generated-documentation-governance-406) and
[ADR-0066](0066-tag-arguments-and-redaction.md).
