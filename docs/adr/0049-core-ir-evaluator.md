---
status: accepted
date: 2026-12-11
---

# ADR-0049. Evaluate pure rules without a new compilation for each variant

A row can execute quickly while a mutation run spends most of its time on code generation, compilation and loading.
Batching compiled variants still requires the compiler to produce and compare their code.
A separate interpreter for each consumer would give Trulic several definitions of execution.

Use one evaluator for the explicit operations of [ADR-0048](0048-typed-hir-lowered-core-ir-and-runtime-internal-quarantine.md).
Share runtime value semantics and source order ([ADR-0072](0072-operands-run-once-in-source-order.md)).
This lets the editor, sampler and checks of constant values use the same rules as mutation analysis.
A host implementation still requires compiled execution.

## Evidence before speed

A matching return value alone cannot establish that two runs exercised the same decisions.
Compare the original rows with the compiled results before using the evaluator for pure variants.
Include outcomes, calls, traces and failures.
Keep branch identities local to one execution and compare the source decisions they represent.
A mismatch sends the scope back to compiled execution.

When [exploration compares both engines](0102-default-exploration.md), compile the pure rule and its imports once per batch.
Give each engine the same typed input through its public entry.
Compare every field, the decimal representation, rejection payloads, defect kinds, calls and source decisions in order.
A shared defect still fails. Agreement alone cannot detect an error that both engines inherit from the same source.
Keep independent expectations and repeat both calls before reporting a difference.

Keep an [attached example](../language-reference.md#8-attached-examples) for one row execution.
A mutation scope can omit the first reader of a shared example from another module.
With a project cache, even identical row order would then give different calls and checks ([#1968](https://github.com/trulic/trulic/issues/1968)).
Each row pays for its own first read so that its evidence stands alone.
A second read can reuse the value because the row cannot change it.

A refusal, an unsupported operation or an exhausted evaluation budget says nothing about the truth of a row.
Fall back to compiled execution where available. Never turn an evaluator fault into evidence against the author's rule.
In live verification, keep all rows from the same execution so that coverage cannot combine incompatible branch identities.

A local edit can also change an import dependency or a call cycle.
Reuse analysis only where the effect stays local.
Extra compilation costs time. A missed dependency can change the verdict.
