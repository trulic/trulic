---
status: accepted
date: 2026-12-10
---

# ADR-0048. Keep the written rule and its execution in separate representations

An author expects the editor and guide to describe the decision as written.
Generated code needs the exact order of tests, bindings, conversions and exits.
A single tree optimized for execution can lose the source decision.
A tree that leaves execution implicit makes every consumer choose how the rule runs.

Bind each module once into the [typed representation](../../CONTEXT.md#compiler-and-runtime).
Resolve names, types and conversions there ([ADR-0030](0030-a-call-head-is-a-spelling-not-a-call.md)).
Preserve the written constructs for analysis, proofs, documentation and the editor.
Lower those decisions to explicit operations for code generation and evaluation ([ADR-0049](0049-core-ir-evaluator.md)).
The extra representation costs a translation step, but keeps execution choices in one place.

## Host API

Generated code can live in an assembly whose name the runtime cannot predict.
A list of friend assemblies therefore cannot grant it access to runtime support.
Keep the support it needs separate from the public domain vocabulary.
A helper accessible to generated code carries no promise that an application should call it.
