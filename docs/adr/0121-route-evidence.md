---
status: accepted
date: 2026-12-29
---

# ADR-0121. Distinguish an attempted command from a completed transition

A payment can reach the check on the arrow to Paid and leave the order in Draft.
An example that expects this rejection passes. A second example can take the same arrow and fail its expectation.
One verdict per arrow would hide one of those facts ([#2136](https://github.com/trulic/trulic/issues/2136)).

Keep each result with the arrow and source state the call exercised.
Keep the shared outcome obligation for an arrow with several sources.
A search can observe a move without an independent expectation.
A declared destination cannot establish the state a call returned.

The [offline guide](../language-reference.md#read-a-recorded-history) opens the first mismatch because a later failure can follow from it.
It uses the original run. A shorter replay can remove the step a reader wants to inspect.
Keep only route evidence from successful searches. Repeated prefixes would enlarge the guide without another failure to explain.

This assumes that the run can identify the subject and disclose its state.
A public step beside a protected step can reveal a hidden change by subtraction.
Withhold the walkthrough when the module or its imports use a redacting tag, as for [exploration](0101-transition-histories.md).
This can omit an unrelated public history in the same module. The ordinary [example evidence](0061-evidence-for-documented-examples.md) remains available under its own disclosure rules.
