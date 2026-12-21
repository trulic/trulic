---
status: accepted
date: 2026-12-18
---

# ADR-0070. An import list limits qualified names too

A reader should be able to tell from an import list which declarations a module uses.
If a qualifier bypassed the list, a name could be available in a construction yet unavailable in a rejection contract.

Apply the same list to each [qualified name](../language-reference.md#qualified-names).
An alias replaces the short module name and leaves the full path available.
An additive alias would keep the collision the author tried to resolve.
An explicit alias also lets a module distinguish an imported type from a local type of the same name.

A caller can name the kind of an error it handles through an import of the declaring module.
The arm needs that name to handle the call. It grants no visibility elsewhere.

Keep generated C# container names out of Trulic lookup.
A change to the host representation must not change the spelling of a case in a rule.
