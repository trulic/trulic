---
status: accepted
date: 2026-12-22
---

# ADR-0095. Share a pure call within one sample

Two assertions can ask different questions about the same call.
In [the workspace measurement](https://github.com/trulic/trulic/pull/2051), 16,669 of 20,000 scalar input pairs repeated within a comparison.
A second call adds cost. A shared verdict could hide a failed assertion.

For a sampled assertion, keep an observation only within one [evaluator](0049-core-ir-evaluator.md) sample of one bound pure rule.
Give the original and each variant separate observations.
This fixes the engine, imports, rule revision and execution context for the life of each observation.
A wider cache would need independent evidence that all those inputs still match.

Share only complete sample results with exact scalar arguments and no capabilities or host effects.
Keep the source, calls, decisions and step cost. Repeat the call if the consumer needs more evidence.
Each [assertion](0065-evidence-for-each-sampled-assertion.md) keeps its own inputs, admission, expectation and source location.
A sample can reuse a repeated draw within a comparison. It cannot supply an independent check or a fresh replay.

A [comparison of two engines](0049-core-ir-evaluator.md) has a separate budget for each public call.
The batch fixes the program, imports, settings and step limit.
This lets a second check reuse a complete observation from the same engine for the same rule and exact input.
Include every field and the order of list elements. Keep no observations after the batch ends.
Independent draws and replays always call the engines again.

Run all entitled examples before optional [mutation checks](0019-mutation-analysis-native-model.md).
The first distinction decides the verdict. Later failed examples still explain which rows detect the change.
Once a variant differs, another claim or comparison cannot change that verdict.
Only the project needs outcome credit. A variant needs the verdict of each eligible claim up to the first failure.

This choice assumes deterministic pure rules and separate budgets for each call context.
Revisit it if a sampler acquires mutable state, reports a trace or credits a variant with project coverage.
Keep [solver controls](0047-internal-smt-solver-and-z3-cross-check.md) independent.
See [how to compare runs](../testing/verification-work.md).
