---
status: accepted
date: 2026-05-27
---

# ADR-0002. Use one verification runtime

A rule should give the same answer in the editor, in a test and in the build.
Separate test generators would have to agree on capability defaults, rejection comparisons, failures and the source location of each row.
A binary pass or fail would also hide the difference between a refusal and a counterexample.

Share the verification runtime. Each [verification surface](../../CONTEXT.md#compiler-and-runtime) declares which work it runs ([ADR-0016](0016-verification-channels-not-dotnet-build.md)).
Reject recursive calls so that a rule cannot require an arbitrary execution limit to terminate.
A limit on the verifier itself establishes nothing about the rule.

## Four-state model

Keep the result of a check separate from the evidence behind it.
A counterexample disproves a claim. A timeout leaves the claim unverified. A refusal identifies a limit of the tool.
A successful example, a successful sample and a proof can all yield `verified`.
The [badge on a universal claim](../language-reference.md#693-four-state-outcome) distinguishes a proof from a successful sample.

A missing result must remain visible as unverified. Otherwise the loss of a check can improve the verdict.
A failed check takes precedence so that a missing result cannot hide a known counterexample.

## Reuse and isolation

A cached result is trustworthy only while the rule, the evidence it uses and the toolchain agree with the original run.
A release number alone misses local changes. A manually maintained version for each component can miss a change too.
Use the [Logic Hash](../language-reference.md#67-logic-hash), evidence dependencies and a fingerprint of the toolchain.

Bundle the solver so that each installation can attempt proofs ([ADR-0031](0031-solver-package-from-the-upstream-release.md)).
A native check can miss its own timeout. A separate process lets the runtime stop it without losing the editor.
Reuse healthy workers to limit startup cost. [ADR-0047](0047-internal-smt-solver-and-z3-cross-check.md) explains which checks can run in process.

## Result format

Keep each result with its source location and evidence. A separate log would force each reader to reconstruct the association.
A CI publisher can ignore the summary and count individual failures alone.
Give independent build failures their own entries in the [CI reports](../guide/getting-started/README.md#ci-reports).
Changing a successful example to convey a different failure would misrepresent that example.
