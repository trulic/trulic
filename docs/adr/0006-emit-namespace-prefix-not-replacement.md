---
status: accepted
date: 2026-06-01
---

# ADR-0006. A namespace prefix preserves the module name

A host can place a domain library under its own C# namespace without a change to the identity of a rule.
Imports, requirement references and verification results must still identify the same module.

Prepend the [namespace prefix](../language-reference.md#2-file-structure--modules) to the full module name ([ADR-0014](0014-module-identity-and-folder-derived-names.md)).
A replacement could collapse two modules into one namespace and introduce collisions.
A per-module map would also need an edit after each rename.

An extern implementation already declares the namespace of its partial class.
A project prefix cannot move that class along with the generated declaration, so extern modules keep their own namespace.
