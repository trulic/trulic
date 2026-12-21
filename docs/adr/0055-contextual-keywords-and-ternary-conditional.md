---
status: accepted
date: 2026-12-15
---

# ADR-0055. Reserve words only where the grammar needs them

A business field or a local name can share a word with a verification clause.
Reserving every clause word everywhere would take familiar terms away from authors.
Keep [structural keywords](../language-reference.md#23-names-and-identifiers) unambiguous and recognize other words where the grammar assigns their role.
The parser records that role so the editor and formatter need no second grammar.
For example, `it` has a special meaning inside verification ([ADR-0012](0012-verify-subject-keyword-and-expectation-binder.md)).

## Conditional values

A small choice between two values should fit inside an expression.
Use `?:` for that choice and `if` for statements ([ADR-0056](0056-statement-and-item-list-separators.md)).
Only the selected branch runs, and each branch retains its own evidence.

Require explicit grouping where a nested choice or rounding operation could obscure the boundary.
That costs parentheses, but makes the scope of the operation visible.
A decision with several cases can use `match` ([ADR-0081](0081-match-decides-over-one-or-more-inputs.md)).
