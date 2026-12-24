---
status: accepted
date: 2026-08-05
---

# ADR-0019. Measure which changes the evidence can detect

Two examples can visit every branch of a fee rule and still miss a change from `<` to `<=`.
Coverage answers whether execution reached the decision.
[Mutation analysis](../language-reference.md#612-mutation-analysis) asks whether the evidence distinguishes the original from a specific change.
Even perfect detection cannot establish that the author chose the right policy.

## Independent evidence

Change one part of the executable rule at a time. Leave the specification intact.
An expectation that calls the changed helper can follow the same mistake as the rule.
Exclude that expectation for this variant. Report the absence of an independent check explicitly.

A row that already fails proves nothing about the change.
Use the [same evidence standard](0067-one-verification-standard.md) for every declaration.
The build can use universal claims as well as examples. The editor identifies its narrower result ([ADR-0046](0046-live-editor-mutation-evidence.md)).
A failed obligation can distinguish a variant. A timeout or refusal cannot do so and must leave other evidence available.

## Equivalence

A shipping rule changed at exactly 20 characters. A thousand samples missed that length.
Use samples to find differences. Remove a variant as equivalent only after a proof or a complete comparison.

Compare where each version faults and what a caller can observe where neither faults, including rejection payloads.
A common fault can leave the programs equivalent. It still prevents a proof of defect-freedom for the original ([ADR-0009](0009-defects-throw-verified-means-defect-free.md)).

A complete comparison can sometimes cover an infinite set of names.
If every operation respects a rename that preserves literals, only the equality relations matter.
Include the literals of both programs and enough distinct fresh names for all parameters.
An unsupported operation in any callee or an incomplete comparison invalidates that argument.

A contextual rule reads the time or another capability that the host supplies.
Compare it over every value that the host can supply, as over its other inputs.

## Order

The first `match` arm that takes an input decides it, and the first failed `check` rejects it.
An author who swaps two of them changes the rule only for an input that both take.
Most neighbours share no such input: `paid > total` and `paid == total` exclude each other in either order.

Leave out a pair when constants, cases or an earlier arm show that no input takes both.
Ask the equivalence check about the rest. It finds an input, or it proves that the order decides nothing.

An exchange can stay open, for example inside a lambda.
No row can catch a harmless exchange, and a baseline grants no exemption.
Measure an exchange only when a row notices it, or when the check finds an input that the order decides. Count the others in the verbose output.
Two conditions that seem to share an input are not enough: a guard, an earlier arrow or a type's own check can exclude it.
The other edits stay measured when they stay open. Each one changes a value or a condition, so a row can normally catch it.
This accepts that the build can miss an order that matters. The alternative blocks an author on a correct rule.

## What the build can reuse

A caller can route an unchanged example away from a boundary. A named example can change without an edit to the rule.
Include those dependencies and the edits excluded by outcome evidence in the [rows hash](../../CONTEXT.md#compiler-and-runtime).
This can cost extra work after unrelated edits on the same type.
Recompute a measurement if its evidence or edit catalog no longer matches.

A baseline saves work. It cannot grant an exemption for a surviving variant.
A percentage could hide a new survivor behind many easy edits.
Fail the build for a survivor even when the baseline already records it.
Keep a lost variant distinct from a rule for which the catalog derives no edit.
A run that loses variants or assesses nothing for lack of an independent check cannot certify the rule.

## Layout

Use the same execution semantics for the original and its variants ([ADR-0049](0049-core-ir-evaluator.md)).
Derive edits from the bound source so that a field label or an unrelated declaration cannot add a dependency.
Use recorded control flow to avoid unnecessary executions.
When the evidence cannot establish which rows reach an edit, run the extra rows.
The command and the reports must share the same judgment of what the run established or lost.
