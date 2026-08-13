---
status: accepted
date: 2026-08-13
---

# Sameness is `entity` identity

A specification says when two things are the same thing. Trulic answers with
`entity` identity. An entity's identity fields name what makes two values the
same value. `==` therefore means DECLARED equality, and means it at every
depth. §3.7.5 defines each: identity for entities, structural for shapes,
ordinal for `String`, content-based for `Bytes`. `Decimal` compares by value,
and an alias by its underlying value. A trait declares none, so it is not a
comparable operand.

## Decision

**`entity` identity models sameness, in the domain.**

`entity Customer { Id, Name }` says two customers are the same customer exactly
when their `Id` matches. That sentence is the whole model. It carries three
properties a specification needs.

**A reader can evaluate it.** The declaration names the fields that decide
sameness. A `check` predicate, a `match` arm and a verify row all mean the same
thing by `==`. A reviewer can therefore tell whether a rule is right.

**A failure can show it.** When a row fails, the identity fields are values that
render. The report names which customer the code produced, and which the row
expected.

**The SMT layer can encode it.** Identity compares values, and an obligation
discharges over values. So the encoder expands an identity comparison, and a
proof about sameness closes. Where a position stays opaque, the encoder refuses
the obligation rather than discharge it (§6.9.2).

The domain therefore decides what makes two values the same. It does so in terms
it can also verify. Two values with the same identity fields ARE the same value.
To distinguish them, give the domain a field that says how.

## Consequences

- **An emitted composite carries the rule.** A Trulic type may lower to a host
  reference type. Its emitted record then carries value equality, so the
  composite compares by content. ADR-0020 applies this to `Bytes`, whose host
  type is `byte[]`. Two bare `Bytes` operands reach no emitted record, and still
  compare by reference (#723).
- **Physical instance is a host concern.** A host may key a cache or a registry
  by object identity. It does that in host code, at the boundary. The
  specification makes no such claim.
- **Identity is declared, not inherited.** A shape carrying an entity field
  compares that field by the entity's identity. So `==` on the outer value
  answers the domain's question.

## Enforcement

`DeclaredEqualityGateTests` asks the question of the emitted program. It runs
`a == b` over two values of equal content, then asserts the answer is true. The
type names come from reflecting `SymbolTable`'s own sets. `NotCompared` holds
the names it does not compare, each with a reason. The test reads that list in
both directions. The gate compares every other name. It executes the
comparison, so its answer moves when the emitter changes.

`KnownDegraded` names the cells the gate baselines. `Bytes` is there, because
two bare operands compare by reference (#723). Each baselined cell asserts both
directions. So it fails, and someone must retire it, the day its fix lands.
