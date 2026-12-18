---
status: accepted
date: 2026-12-18
---

# ADR-0070. An import reaches only the names it lists, through the spellings it declares

## Context

Three import rules surprised authors (#1681):

- `import Finance.Common.Rates as R` still bound `Rates`. The alias did not
  free that name for a local field or type.
- A selective import limited only the bare names. `L.Fig` reached a union that
  `import Hf.Lib as L { Make }` leaves out, in a value and in an arm, but a
  `rejects` clause refused the same spelling.
- `Status.Variants.Full(n)` built a case. `Variants` is the nested class of the
  generated C#, so the C# shape leaked into Trulic source.

## Decision

An `as` alias replaces the module path's last segment. The full path still
names the import. A head that only the replaced segment would name is an
error with a fix that writes the alias.

An import list limits each spelling of the import. A qualifier reaches only
the names the list brings in, in a value, a construction, a pattern, and a
`rejects` clause alike. One exception stays: an arm of the handling form may
name a kind of the callee's error through any import of the declaring module.
The author handles an error that a call returns, and the arm does not make
that error visible anywhere else.

An alias also reaches a type that a declaration of the importing module
shadows. The bare name stays local, and the list must still name the type.
Without an alias, that import stays a collision (`TRULIC2003`). Before this
rule, a qualifier past the list was the only way to use both types; the
alias keeps that use and keeps the list as the boundary.

A case or a check's rejection is written after its owner, never through
`Variants`. The compiler
refuses the holder spelling and drops it with a fix. A type or a member that
an author names `Variants` keeps its own meaning.

## Alternatives

- Keep the alias additive and document the collision. Each `as` then needs a
  check of the last segment against every local name. TypeScript and C#
  aliases replace, so an author expects that.
- Make the `rejects` clause follow the old reach of a qualifier. A list then
  stops nothing that a qualifier writes, and the list is no record of what a
  module uses.
- Refuse an imported name that a local declaration shadows, also behind an
  alias. Two modules that each declare a `Fig` then cannot meet in one
  module without a rename at the source.
- Let an unaliased import reach a shadowed name through its last segment.
  The bare name then depends on which declaration the author reads first,
  and the alias already names the import clearly.
- Refuse the handling arm too. A caller then has to import an error only to
  name the kinds that the callee already returns to it.

## Consequences

The rule assumes that a list states what the module uses. An author who
needs another type adds it to the list. `trulic compile fix` adds a left-out
type, writes the alias for a replaced segment, and drops `.Variants`. The
editor offers the same fixes.

Generated C# keeps its `Variants` class. Host code still reads cases through
it. See [§2, Qualified names](../language-reference.md#qualified-names).
