---
status: accepted
date: 2026-12-20
---

# ADR-0081. A `match` decides over one input or several

## Context

A decision over one input was a `match`, and a decision over several was a `table` (#1677). The two forms had
the same first-match order, the same coverage and reach checks, and the same outcome per row. An author who
added a second input had to rewrite the arms as rows under another keyword. A table input had to be a
lower-case name, so `order.Zip` needed a `let` first, and a row could not reject. A negative number in a
comparison pattern needed parentheses: `< (-1)` (#1879).

Principle 8 of the [design philosophy](../design-philosophy.md) collapses two constructs that share the
mechanism and the meaning.

## Decision

`match` takes one input or a parenthesized list of two or more. `match (zip, total) { (p, q) => r }` is a
decision table: the source keeps the grid, and the generated guide shows it as a table. `match (x)` is a
`match` over the parenthesized value `x`, and `match ()` is a parse error.

- An input of a `match` over several inputs is a name or a field path, such as `order.Zip`. Each input runs
  once, from left to right. Another expression is TRULIC2226; a `let` before the `match` names it.
- A row result can be `reject E.Kind` where the `match` is the whole value of a `return` or a `let` in a
  function. The first row that matches decides, so an earlier success row wins over a later rejection.
- The `table` keyword stays reserved. A `table` decision is TRULIC2225, and `trulic compile fix` rewrites it:
  one column becomes `match x { p => r }`, several columns become `match (…)`. The fix keeps the comments.
- A comparison pattern takes a signed number literal directly, so `< -1` is `< (-1)`.

This assumes that a list of two or more inputs is the only tuple an author writes. A general tuple type would
make `match (a, b)` a `match` over one tuple value, and the rule for `match (x)` would need a new reading.

## Alternatives

- **Keep `table` and `match` as two keywords.** Each new decision feature, such as a rejection row, then needs
  two spellings and two sets of tests, and a second input still means a rewrite.
- **Accept any expression as an input.** A call or an arithmetic input hides a step that a reader cannot see in
  the guide, and the evaluation order of the inputs becomes a rule to learn. A `let` gives the step a name
  that the guide and the evidence show.
- **Read `match (x)` as a one-column table.** A parenthesized subject is valid source today, and the two
  readings give the same result. One column as a plain subject keeps one form for one input.

## Consequences

A `match` over several inputs keeps the decision-table checks of §4.7: TRULIC2191 for a row width, TRULIC2101
for a cell of the wrong type, and the coverage and reach checks with their witnesses. The guide still shows a
table, and the generated documentation model does not change shape. Code that reads a `table` decision gets
an error until `trulic compile fix` runs once. The parser still reads `table`, so the fix and the editor can
offer the rewrite.
