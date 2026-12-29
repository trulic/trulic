---
status: accepted
date: 2026-12-29
---

# ADR-0122. Let the input types select a transition's overload

Two transitions of a block can share a name when their parameter types differ.
A row and a claim name one of them only by their inputs.
The evaluator chose by the number of inputs and took the first match, so `trulic check` could run one transition while the generated C# called the other (#2183).
The guide used the same choice to find the protected parameters of a row.

Choose once, where the types of the row are known, and let each later step read that choice.
Only the overloads that take as many inputs as the row passes are candidates.
Each input must then fit its parameter by the rules of an ordinary argument.
If several overloads fit, take the closest one: at least as close at each input and closer at one.
C# chooses an overload in this way, so the row and the host call agree.

Closeness is the closeness of C#: the type of the parameter, then a type that C# converts to without a cast, then a type that needs a cast.
When one overload takes each input without a cast, the overloads that need a cast are no candidates.
A plain number thus calls a `Decimal` overload before one that takes an alias of `Integer`, because the generated conversion into an alias is explicit.
A decimal literal counts as a `Decimal`, the type that a host writes for it.
A generic union compares the parameters in the instance of the state, because a host call passes a state that has its type already.
The inputs give the instance only when no overload fits the one of the state.

Report an error when no overload fits, and when two fit equally well.
The author can give a constant the type of the parameter.

Rejected alternatives:

- **The first declared overload.** The order of the declarations would change what a proof is about.
- **An error whenever two overloads fit.** `Pay(Draft, 1)` would fail beside a `Decimal` overload, although the host accepts that call.
- **A ranking of Trulic's own.** An alias can look closer to a number than a wider type does. The row would then prove a transition that the host call does not run.
- **A written type at the call.** It adds syntax for a case that a typed constant covers.

This depends on three rules that hold today.
A block rejects two transitions with the same name and the same parameter types.
A row passes values, so its types are known before it runs.
The generated types convert as the ranking says: an alias reads as its base without a cast, and a base value enters it with one.
