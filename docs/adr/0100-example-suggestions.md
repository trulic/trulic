---
status: accepted
date: 2026-12-23
---

# ADR-0100. Choose examples by the gaps still open

One input can distinguish several surviving variants and reach a missed outcome.
One suggestion per gap repeats work for the author. A difference alone cannot tell the author which result is correct.

Give each open gap one vote. Choose the input with the most votes and remove its gaps before the next choice.
This assumes that the author has no other measure of the relative cost of a missed change.
A short draft wins a tie because the author must read and complete it.
A stable text order resolves the remaining ties across runs.
This local choice can miss a smaller set. It avoids a search over all combinations of examples.

Require a fresh comparison at the selected rule. A caller can hide a difference in a helper.
Bound the comparisons across the project. A small population can have many surviving edits.
A limit of one comparison per distinct input could exclude most edits even after the author increases the budget.
Count the outcomes separately so an untested edit cannot hide an observed outcome.
The author supplies the expected result. The next build judges the completed row independently.

See [Choose an example](../language-reference.md#6103-choose-an-example) for the limits and the order.
