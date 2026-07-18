---
status: accepted
date: 2026-06-01
---

# Emit namespaces are prefixes to the module name, never replacements

> **Amended by [ADR-0014](0014-module-identity-and-folder-derived-names.md):**
> the file-level `namespace` clause described below has been removed from the
> language. The emit namespace is now configured **only** via `trulic.json`
> `namespace_prefix`. The prefix-not-replacement rule and everything about the
> module name being the domain identity are unchanged.


The Trulic module name doubles as the C# namespace generated code lands in.
Adopters integrating Trulic into an existing .NET solution can't make the
generated code land under their org prefix (`Acme.Billing.Domain.*`) without
renaming every Trulic `module` — which pollutes the domain identifier with
deployment trivia. This ADR introduces the **emit namespace** as a concept
distinct from the module name, and locks how the two relate.

## Decision

**The Trulic module name and the emit namespace are distinct concepts.** The
module name is the domain identity: it is what `import` statements,
`fulfills` references, the doc artifact's `name` field, the cross-module
`referenceIndex`, and verification grouping all use. The emit namespace is
where the generated C# lands — a host-binding concern only.

**A namespace is always a *prefix* to the module name — never a replacement.**
The emit namespace for module `M` resolves as:

1. file-level `namespace P` clause → `P.M` (wins absolutely; does **not**
   stack on the json prefix),
2. else `trulic.json` `namespace_prefix: P` → `P.M`,
3. else → `M` (the pre-#306 behavior, unchanged).

`namespace Acme.Billing.Domain` on `module Refunds` emits into
`Acme.Billing.Domain.Refunds`, not `Acme.Billing.Domain`. Developers coming
from C#/Java/Rust will read the clause as a replacement; it is not, and that is
deliberate:

- The module name as immutable suffix guarantees that within a compilation of
  unique module names, prefix-free emit namespaces can never collide, and a
  shared prefix only collides when module names (or their last segments)
  collide — rare and detectable.
- Cross-module C# references (`<EmitNamespace>.<ShortName>Functions`) stay
  predictable from the Trulic source alone.
- Replacement semantics let the module name and emit namespace drift
  unboundedly, destroying the source-to-generated-code correspondence.

**Two syntactic homes, two scopes.** The file-level `namespace` clause is a
separate line after the module header (not a modifier on `module`): the module
line answers *what is this domain unit*, the namespace line answers *where does
its C# go*. The `trulic.json` `namespace_prefix` is the project-wide answer for
the 80% case ("stamp our org prefix on everything"); the file-level clause is
the per-module override. File-level wins; they never stack.

**Extern modules ignore the json prefix.** An extern module's bundled host
implementation (`impl "…"`, ADR-0005) declares partial classes in a namespace
fixed by the library author. A consumer-side knob that moves the generated
partials out from under that implementation can only break compilation, and
post-ADR-0005 externs are not host-callable, so there is no host-binding reason
to move them. An extern module's own file-level `namespace` clause still
applies — the author owns both files and keeps them in agreement.

**Co-location is allowed; type collisions are refused.** Two modules may share
a resolved emit namespace (matching normal C# multi-file namespace usage). What
is refused — `TRULIC2045`, one diagnostic per colliding declaration — is two
modules emitting identically-named types into that shared namespace. Letting
C# diagnose it instead would degrade the error to CS0101 against generated
code, with no back-reference to the responsible `.trulic` source.

**Validation is minimal.** The file-level clause is ordinary Trulic dotted-name
syntax (lexer/parser errors apply). The json prefix must be dot-separated
segments matching `[A-Za-z_][A-Za-z0-9_]*` (`TRULIC4008` otherwise). C#-keyword
or PascalCase enforcement is style, not correctness — C# itself permits
keyword-looking namespace segments.

## Boundaries

- This ADR covers where generated C# lands. It does not change name resolution,
  imports, or any in-language semantics — Trulic source is identical with or
  without namespace prefixes.
- A map-form config (`namespaces: { "Module": "Custom.Place" }`) was rejected:
  it duplicates what the file-level clause expresses better and separates the
  answer from the source.
- LSP surfacing (hover showing the resolved emit namespace) is a follow-up,
  not part of this decision.

## Interaction with refactoring (#267)

Two cross-feature rules, decided when the LSP refactoring suite and emit
namespaces landed together:

- **Move to a new module does not inherit the source module's `namespace`
  clause.** A new module is a new domain unit: it picks up the project-wide
  `namespace_prefix` like any other module, and the author adds a file-level
  clause deliberately. Inheriting the clause would smuggle a host-binding
  detail through a domain-level refactor.
- **A module rename that creates an emit-namespace collision is applied, not
  refused.** Refactoring refusals (`TRULIC5xxx`) guard against edits that
  corrupt or ambiguate *source*; an emit-namespace collision is a semantic
  error in the result, and it surfaces immediately as `TRULIC2045` at both
  module declarations (the workspace re-analyzes with the project config after
  every edit). The user sees the collision and can undo or rename again.
