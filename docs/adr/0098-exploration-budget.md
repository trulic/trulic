---
status: accepted
date: 2026-12-23
---

# ADR-0098. Share the exploration budget across open questions

The same number of inputs buys different evidence for a finite comparison and a rule with a solver gap.
A finite rule can finish early. A rule with no generator cannot use its share.
Count each distinct candidate once for each question. Keep proof controls and fresh confirmation outside this budget
([ADR-0102](0102-default-exploration.md)).

Reserve an independent sample, then try boundaries before a weighted allocation.
A survivor can justify more work, but it does not make the other rules safe.
The [control project](../testing/verification-work.md#project-budgets) exposed the risk.
At 50 inputs, weighting after the first turn missed one of two overflows.
Seven initial turns reached both. This assumes a small set of common boundaries remains useful.
Measure again if the generator changes.

Use the strongest current signal once. Multiple signals can describe the same gap.
A matching mutation baseline can guide the allocation. It cannot certify a new call.
Recompute the plan and repeat the searches on each build.
A local cache of old failures would give two authors different verdicts on the same project.
Use the [same settings and seed](../language-reference.md#6101-explore-extra-inputs) to repeat a run.
Vary the nightly seed in a separate project so it cannot change the published artifacts.
