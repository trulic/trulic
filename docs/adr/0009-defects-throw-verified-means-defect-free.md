---
status: accepted
date: 2026-07-15
---

# ADR-0009. A proof must rule out defects on its domain

An accidental overflow and a refusal of an order tell the caller different things.
The refusal belongs to the business contract. The overflow means the author allowed an operation outside its domain.
Turning each arithmetic operation into a possible business rejection would obscure the decisions a caller must handle.

Keep a closed set of [defects](../language-reference.md#311-defects-vs-rejections-adr-0009).
They throw at runtime. A new partial operation needs a deliberate choice about the meaning of failure.
A missing list element, for example, has an ordinary representation ([ADR-0078](0078-list-lookups-return-an-option.md)).

## What a proof covers

A universal claim could appear true if all inputs that overflow simply disappeared.
Require the proof to establish that each operation is defined where execution reaches it.
A short-circuit guard can protect an operation. A later check cannot protect an earlier one.

The filter itself owes a Boolean answer on every admitted input.
Only a returned `false` excludes an input. A rejection or defect in the filter cannot narrow the domain.
Each assertion also needs a reachable input. Requiring a common witness would exclude valid claims with disjoint cases.

A solver model can describe an input the host cannot represent.
[Replay the counterexample](../language-reference.md#697-the-run-checks-z3s-answer) before reporting a concrete defect.
Only `proven` establishes the claim and defect-freedom across its domain.
A sample can expose a defect but cannot exclude one on an input it missed ([ADR-0065](0065-evidence-for-each-sampled-assertion.md)).
