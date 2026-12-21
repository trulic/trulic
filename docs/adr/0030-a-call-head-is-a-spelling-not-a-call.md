---
status: accepted
date: 2026-08-20
---

# ADR-0030. Resolve a call in the scope that uses it

A function, a variant and a transition command can all put arguments after a name.
A qualifier can name a module or a type.
A decision based on punctuation or the last segment alone can therefore check arguments against the wrong declaration.

Use the [typing pass](../language-reference.md#31510-names-resolve-once) to resolve each use under its imports ([ADR-0070](0070-an-import-reaches-only-what-it-lists.md)).
A pattern takes its type from its subject. A transition row takes its parameter types from the command of its own block.
A local variant can also take precedence over a module qualifier in a braced construction.

Keep that answer through analysis, code generation, verification and editor help.
A separate lookup in any one of them can accept a program that the generated call cannot express.
[ADR-0048](0048-typed-hir-lowered-core-ir-and-runtime-internal-quarantine.md) explains how the compiler carries the answer.
