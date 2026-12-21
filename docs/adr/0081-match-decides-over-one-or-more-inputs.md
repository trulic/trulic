---
status: accepted
date: 2026-12-20
---

# ADR-0081. Use one decision construct for one or several inputs

A fee rule can start with an amount and later depend on a postal code too.
The extra input changes the cases, but first-match order, coverage and reachability still mean the same thing.
Two keywords would require two versions of each rule and each check.

Use `match` for both forms.
A [decision table](../language-reference.md#47-decision-tables-combinatorial-logic) has a pattern for each input in every row.
A single parenthesized expression still names one subject.
Keep the grid in the guide because the columns help a reader compare rows.

A column names a value or field path. A separate local gives a more complex calculation a name the guide can show.
Read inputs once in order ([ADR-0072](0072-operands-run-once-in-source-order.md)).
A row can reject where the enclosing statement can carry that rejection.

This relies on a list of several inputs being distinguishable from a single tuple value.
A general tuple type would require a new decision about that syntax.
