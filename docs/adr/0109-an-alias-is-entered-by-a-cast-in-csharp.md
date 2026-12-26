---
status: accepted
date: 2026-12-26
---

# ADR-0109. Require a cast where C# puts a base value into an alias

In C#, `Price p = 0m;` compiled and threw, because the generated conversion runs the alias's check.
A comparison threw too: C# read `p == 0m` as a comparison of two prices and put the zero into the alias first.
The reader saw neither check. [ADR-0041](0041-a-landing-is-a-call-that-can-reject.md) refuses a conversion that hides a rejection, and the host had one.

Make C# follow the [coercion rule of a module](../language-reference.md#331-coercion-lattice-nominal-isolation):

- An alias reads as its base type, and as each type on its alias chain, without a cast. This direction runs no check.
- A base value enters an alias only where the host writes it: `Create`, `Parse`, the constructor or a cast. The cast `(Alias)value` is the C# form of `Alias(value)` in a module.
- A host analyzer refuses `==` and `!=` between two aliases when neither is built on the other. Both sides read as the base type, so C# accepts the comparison by itself.

The rule is the same for an alias without a check. A plain number that enters `UserId` and `OrderId` without a word can put one id in the place of the other.
The first check on an alias also stays a local change, because each entry already stands in the host's code.

## Alternatives

A cast only for checked aliases leaves the ids unprotected, and the first check on an alias would break each host call.
A cast in both directions makes C# refuse the comparison without an analyzer. It also puts `.Value` on each read, sum and format, which a module does not ask for.
Entry only through `Create` has no short form for a value that the host knows is valid, such as a constant.

## Limits

The comparison rule needs the analyzer. A host that turns analyzers off can compare two ids by their base values.
The analyzer ships with the runtime package, so a host that references a compiled domain library gets it too.
`alias.Equals(baseValue)` still compiles. It calls `Equals(object)` and answers false, because a base value is not the alias.
Order comparisons stay legal, as they are in a module.
Reopen this decision if C# gets a way to refuse an operator between two types.
