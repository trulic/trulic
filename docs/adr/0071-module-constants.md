---
status: accepted
date: 2026-12-18
---

# ADR-0071. A module constant has one value for the build

A shared threshold should have a name and a value that a reader can see beside each rule.
A function with no arguments would require its own example and could obscure that value in the guide.

Evaluate each [constant](../language-reference.md#49-module-constants) at build time, even if no rule reads it.
A cycle, a defect or an escaping rejection must surface at the declaration.
A capability, an extern or a verification example cannot supply a stable production value.
Use the same evaluator as for pure rules ([ADR-0049](0049-core-ir-evaluator.md)).

Give proofs the computed value even across module boundaries.
Include the dependency in the Logic Hash so that an edit reaches every measurement that relies on it.
The first row to read a constant earns no credit for the work that produced it.
Otherwise row order could decide coverage and which examples can judge a mutation.

A constant can be subject to redaction in the guide.
The host can still read a public value. This assumes the generated code has the same trust as the source.
