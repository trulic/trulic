---
status: accepted
date: 2026-08-13
---

# `Bytes` compares by content, and the emitted type carries the rule

> The representation this decision reasons over is superseded by
> [ADR-0033](0033-bytes-is-an-immutable-value-type.md): `Bytes` lowers to
> `Trulic.Runtime.TrulicBytes`, an immutable value type that answers equality,
> hashing and rendering itself. The decision below stands — value equality
> lives in the emitted type — and every sentence about `byte[]` describes the
> representation at the time of writing.

At the time of this decision `Bytes` lowered to `byte[]`, whose host equality
is REFERENCE identity. Every
emitted composite compared its members with the host's default comparer, so the
hole reached a shape field, an entity's identity field, a union variant's
payload, a constrained alias wrapper, and the runtime `List` / `Map` / `Option`
/ `Result`. §3.7.5 promises that a composite compares each field or element by
that field's declared equality. For `Bytes` it did not, and it did not say so.

The symptoms read as separate defects at separate sites. An `emits` row over a
`Bytes` event field failed a correct program. A verify `==` against a shape
carrying a `Bytes` failed a correct program. An `is { }` expectation over one
did the same. `List.contains` missed an element the list held. One cause
produced all of them: each site asked the host how to compare a value the host
has no value equality for.

## Decision

**Value equality lives in the emitted type, not at the comparison site.**

Every emitted record — shape, entity, union variant, alias wrapper — emits its
own `Equals` and `GetHashCode`, and every member routes through
`Trulic.Runtime.Internal.TrulicEquality`, the single place that knows `Bytes` compares by
content. The runtime generics route through the same helper. Recursion is then
free: a composite member's own `Equals` arrives back at the helper, so a
`Bytes` nested under a list under a shape under a variant compares by content
without any caller knowing it is there.

A comparison site consequently compares whole values, and needs no field list,
no alias terminal and no declaring module. A site that resolves types is a site
that can resolve them in the wrong scope, so the comparison belongs where the
types are already known — inside the type itself.

**Emitted for every record.** Every record gets the same `Equals`,
`GetHashCode` and rendering. The rule therefore holds by construction, and it
costs one regeneration of the golden corpus.

**Hashing moves with equality.** Content equality with a reference hash breaks
the contract, so a `Bytes` hashes its content. That is O(n) in the length,
every time such a value is hashed. Without it, a value the domain calls equal
behaves as two distinct map keys.

**Rendering moves with equality.** `byte[].ToString()` is the type name, so two
different byte strings render identically and a failing row reports an actual
and an expected that read the same. Emitted records render their members
through `TrulicRender`, which shows a `Bytes` as hex at whatever depth it sits.
A comparison that can fail must produce a failure a reader can act on.

## Consequences

This changes the behaviour of programs that compile today.

- A shape carrying a `Bytes` compares equal to a shape with equal content where
  it previously did not. `==` in domain logic, `check` predicates and `match`
  comparisons all change with it.
- `GetHashCode` changes for every value carrying a `Bytes`, so a host keying a
  collection by such a value sees different bucketing.
- An `emits` row that passed against a value the code never produced now fails.
  That is the defect being removed, and it surfaces as newly red rows in suites
  that were green.
- **The rule reaches bare operands too.** `a == b` where both are typed
  `Bytes` goes through no emitted record. `ExpressionEmitter` routes `==`
  through the same runtime helper instead of the host operator. So the site
  needs no declared type, and C# infers `byte[]` from the operands (#723).

No proof fingerprint, logic hash or proof cache moves: `LogicHasher` runs over
modules, not over emitted text.

## Enforcement

Trulic's `==` is declared equality wherever a type declares one, and the
language has no spelling for reference identity. `entity` identity models
sameness (ADR-0021). So
the grammar has nothing to forbid, and the risk this gate covers is that `==`
silently DEGRADES.

`DeclaredEqualityGateTests` asks the question of the emitted program. Two
values of equal content must compare equal when it runs. The built-in names
come from reflecting `SymbolTable`'s own sets, so a built-in added later is
covered by construction. `NotCompared` holds the names the gate does not
compare, each with a reason. The test reads that list in both directions.
Clean is the default. `KnownDegraded` names the baselined cells, and it holds
none. Each cell asserts both directions, so a baselined entry fails the day its
fix lands.

The gate executes the comparison in the emitted program, so its answer moves
when the emitter changes. That is the property it needs. A defect like #723
lives in the emitter, and `byte[]` itself never changes. So a baselined cell
retires itself when its fix lands.

## What this does not reach

A `rejects` row is unaffected, because it does not compare a payload at all: a
row supplying one passes unconditionally, which is #589. Reaching it needs an
expectation classifier deciding whether the row names a variant and whether it
supplies a payload — a question about what a name BINDS to, which belongs in
analysis over a resolved scope rather than in the emitter reading syntax
(#689). That classifier is separate work; this decision is what makes it worth
having, because a classifier that produced an expectation would have had
nothing sound to compare it with.
