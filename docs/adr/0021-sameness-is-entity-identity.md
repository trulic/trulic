---
status: accepted
date: 2026-08-13
---

# Sameness is `entity` identity

A specification says when two things are the same thing. Trulic answers with
`entity` identity: an entity's identity fields name what makes two values the
same value, and every other type compares structurally. `==` therefore means
DECLARED equality, at every type and every depth (§3.7.5).

## Decision

**Sameness is modelled, in the domain, by `entity` identity.**

`entity Customer { Id, Name }` says two customers are the same customer exactly
when their `Id` matches. That sentence is the whole model, and it carries three
properties a specification needs.

**A reader can evaluate it.** The fields that decide sameness are written in the
declaration, so a `check` predicate, a `match` arm and a verify row all mean the
same thing by `==`, and a reviewer can tell whether a rule is right by reading
it.

**A failure can show it.** When a row fails, the identity fields are values that
render, so the report names which customer was produced and which was expected.

**The SMT layer can encode it.** Identity is a comparison of values, which is
what an obligation is discharged over — so a proof about sameness closes, and
does so for a reason stated in the specification.

The domain therefore decides what makes two values the same, and it does so in
terms it can also verify. Two values that carry the same identity fields ARE the
same value; distinguishing them means giving the domain a field that says how,
which is specification work rather than a property of the running host.

## Consequences

- **`==` is declared equality everywhere.** A Trulic type lowering to a host
  reference type carries value equality in its emitted code; ADR-0020 is that
  rule applied to `Bytes`, whose host type is `byte[]`.
- **Physical instance is a host concern.** A host that keys a cache or a
  registry by object identity does so in host code at the boundary. It is not
  something the specification claims, so nothing in the generated API depends
  on it.
- **Identity is declared, not inherited.** A shape carrying an entity field
  compares that field by the entity's identity, so `==` on the outer value
  answers the domain's question rather than the host's.

## Enforcement

`DeclaredEqualityGateTests` runs `a == b` in the emitted program over two values
of equal content, for every built-in type name derived by reflecting
`SymbolTable`'s own sets, and asserts the answer is true. It executes the
comparison, so its answer moves when the emitter changes.

One cell is baselined: two bare `Bytes` operands compare by reference (#723).
The entry is asserted in both directions, so it fails and must be retired the
day that lands.
