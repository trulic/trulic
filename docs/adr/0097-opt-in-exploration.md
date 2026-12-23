---
status: superseded
date: 2026-12-23
---

# ADR-0097. Explore extra inputs on request

[ADR-0102](0102-default-exploration.md) supersedes this decision.

A claim about a discount can hold at zero even if both engines add the discount.
A second assertion can expose that error. An input outside every assertion can also expose an overflow.

Keep [exploration](../language-reference.md#6101-explore-extra-inputs) optional.
The project chooses a budget and a seed. The command can override them for one build.
We assume authors need a reproducible check before they make it part of every build.
An automatic search would change build time and could fail a build outside the domains of its claims.

Keep separate evidence for each [assertion](0065-evidence-for-each-sampled-assertion.md) and each [engine comparison](0049-core-ir-evaluator.md).
A proof releases its share of the search. An existing input can still contradict the proof.
Keep required proof checks and fresh confirmation outside the search budget.
Agreement earns no proof, outcome or mutation credit.

Fail the build when a fresh execution confirms a defect, a violated assertion or a disagreement.
A contradiction of a proof or a difference between the engines indicates a toolchain error.
A waiver for an ordinary claim cannot hide a confirmed failure of the requested check.
A refusal or a lost execution leaves an explicit gap. Treating every gap as a defect would make unsupported types fail the build.
