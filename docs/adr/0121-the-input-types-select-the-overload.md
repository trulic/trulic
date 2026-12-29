---
status: accepted
date: 2026-12-29
---

# ADR-0121. Let the input types select a transition's overload

Two transitions of a block can share a name when their parameter types differ.
A row and a claim name one of them only by their inputs.
The evaluator chose by the number of inputs and took the first match, so `trulic check` could run one transition while the generated C# called the other (#2183).
The guide used the same choice to find the protected parameters of a row.

Choose once, where the types of the row are known, and let each later step read that choice.
Only the overloads that take as many inputs as the row passes are candidates.
Each input must then fit its parameter by the rules of an ordinary argument.
If several overloads fit, take the closest one: at least as close at each input and closer at one.
C# chooses an overload in this way, so the row and the host call agree.

Report an error when no overload fits, and when two fit equally well.
The author can give a constant the type of the parameter.

Rejected alternatives:

- **The first declared overload.** The order of the declarations would change what a proof is about.
- **An error whenever two overloads fit.** `Pay(Draft, 1)` would fail beside a `Decimal` overload, although the host accepts that call.
- **A written type at the call.** It adds syntax for a case that a typed constant covers.

This depends on two rules that hold today: a block rejects two transitions with the same name and the same parameter types, and a row passes values, so its types are known before it runs.
