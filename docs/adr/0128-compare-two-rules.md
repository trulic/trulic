---
status: accepted
date: 2026-12-30
---

# ADR-0128. Compare two rules on the same named inputs

Two fees can pass their own examples and disagree at a threshold ([#2109](https://github.com/trulic/trulic/issues/2109)).
Neither rule supplies an independent expectation.

[Compare the rules](../language-reference.md#6106-compare-two-rules) by parameter name and declared type.
Assume that the same names and types in one project describe the same inputs.
Position alone can exchange a price and a discount. A rename therefore requires the author to align the names first.
Keep each rule’s checks inside the comparison. A new refusal can be the change that the reviewer needs to see.

A difference can matter even when the rules return the same entity or reject with the same error.
A caller can read the entity’s other fields or the limit in the error.
Require both full answers again after [replay and reduction](0099-replay-original-input.md).
This can keep a larger input when a smaller one would change the amounts.

Let a script distinguish a confirmed difference from an incomplete search.
A completed sample can miss a difference. It gives no proof or approval.
Keep the [review question](0126-generated-questions.md) with both observations and leave its answer to the policy owner.
