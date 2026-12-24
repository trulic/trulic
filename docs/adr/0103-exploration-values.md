---
status: accepted
date: 2026-12-24
---

# ADR-0103. Generate each input from its type and its checks

An order line with a quantity and a price could overflow.
[Exploration](../language-reference.md#6101-explore-extra-inputs) found that defect only while every field was a number.
One item code, date or `Option` in the line left the whole rule without inputs.
This left 102 gaps in the workspace of this repository.
A contextual rule had no search at all, and the build did not count it as a gap.

Generate every built-in type, and treat each [capability](../../CONTEXT.md) as an input of the rule.
We considered values from the author's examples only. They cover each type at once, but they repeat the cases the author already thought of.
Keep one description of each built-in scalar for the draws, the saved case, the reduction and the draft row.
Separate descriptions could replay a value that differs from the one that failed.

Let the checks of a type decide which values exist.
A host cannot supply a value that its type rejects, so a rejected draw only spends the budget.
In a list of order lines with three constrained fields, 918 of 1,000 inputs failed a check of their own type.
Reject only on a failed check. A defect inside a check must still reach the search, or the search would hide it.
If no value of a scalar type passes, name a gap. A search of rejected values looks complete and tests nothing.
Checks that relate several fields defeat independent draws, so change one or two fields of a record from a row or an attached example.
We assume that an author who writes such a check also writes a record that passes it.

A report shows the inputs of a search, and a row or an example can state a protected value.
If the module or its imports use a redacting tag, such a search does not start from a row or an example.
We considered following each protected value through constants, calls and fields. One missed path would disclose the value.
The cost is more gaps in those modules. A search with withheld evidence still uses the rows and examples.

Treat an `Integer` between two limits as finite. Without this rule, a percentage would end as an incomplete search after its 101 values.
Read a limit only from a condition that must hold. A limit read from one side of an `||` would hide valid values.

Keep dates within 70 years of the default `Moment`, and most of them within 400 days.
Dates at the ends of the host range make almost any addition overflow. Such a failure says nothing about the business rule.
This assumes that rules do not depend on dates outside that range. A literal in the rule or a check still moves the search to its date.
For the same reason, keep most decimal amounts at two decimals and below one million.

Leave a trait, a generic union and a rule that emits events as named gaps.
A trait has no values of its own, and the [evaluator](0049-core-ir-evaluator.md) does not run a case of a generic union.
Use only the default `Collation`, because the host chooses the others by name.

The evaluator runs calendar and clock operations, because the search loses each input that the evaluator refuses.
Mutations of date rules then also run without a compiler.
