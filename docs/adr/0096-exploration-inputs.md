---
status: accepted
date: 2026-12-23
---

# ADR-0096. Count distinct inputs for each check

A rule with two Boolean parameters has four possible pairs.
Four random draws can miss the only pair that fails.
A filter can also exclude a pair that another assertion needs.

Keep optional exploration separate from the [sample for a claim](0065-evidence-for-each-sampled-assertion.md).
Reordering that sample would change the first failure and the meaning of its case number.
A search can propose an example, a witness, a trace input or a mutation input to several checks.
Each check applies its own entry conditions, filters and expectations.
Keep proof and trace inputs in memory for one build. The text of a hint can omit fields or round a value.
A trace can expose a protected caller through a public helper, so exclude such traces before the helper receives an input.
Mutation comparison follows exploration because a confirmed failure must prevent a baseline update.
Its inputs can still guide the [choice of drafts](0100-example-suggestions.md).
Keep a complete input with a current survivor when the hint can show all arguments.
A draft leaves the result blank, so it only needs the input.
Without this input, a second build that reuses the mutation verdict can lose the draft at the same budget.
Keep the [original measurements](0077-a-protected-decision-protects-the-inputs-of-its-function.md) separate so a repeat build retains the evidence for the baseline.
This input can propose a new comparison only. It cannot change a build verdict.
Count a duplicate once for that check and retain its sources.
Preserve all fields and decimal scales because a rule can observe differences that equality ignores.

Use the size of the product before validation to estimate the work.
Count exclusions separately. Only a complete traversal with no lost observations can establish an empty domain.
A list bound, a truncated product or a sample of strings cannot establish completeness.
A [comparison by representative names](0019-mutation-analysis-native-model.md) depends on the operations of both programs.
Another assertion can distinguish those names by length.

Try nearby inputs with the other conditions fixed. Confirm the result and the decisions on the evaluator.
A solver model proposes an input. An observed distinction can end that comparison alone.
Neither a search nor an observed difference earns proof or example credit.

This choice assumes that the same bound program and generator produce the same ordered inputs for a fixed seed and budget.
Keep the generator version with the run. Revisit this assumption when a source of inputs changes.
Apply [the disclosure rules](0094-guide-disclosure.md) before an input, seed or case number leaves the search.
