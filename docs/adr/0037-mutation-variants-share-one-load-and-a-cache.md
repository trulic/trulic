---
status: accepted
date: 2026-10-16
---

# ADR-0037. Reuse the results of mutation rows

Repeated execution of the same variants made local builds expensive.
A cache keyed only by the rule would miss a change to an expectation, an example or a helper used solely by a row.

Reuse complete executions for the same selected rows, rule, specifications, toolchain and host text behavior.
A different collation or case table can change a comparison.
Exclude scopes with extern implementations because host state can make the result depend on the order of the rows.
An incomplete run or an invalid entry cannot supply evidence.

Cache row outcomes separately from the judgment of the variant ([ADR-0019](0019-mutation-analysis-native-model.md)).
This preserves the current rules for equivalence and measurement loss on every run.
A cache miss or a failed write then costs time alone.
[ADR-0049](0049-core-ir-evaluator.md) explains why pure variants can avoid a separate compilation.
