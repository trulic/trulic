---
status: accepted
date: 2026-12-25
---

# ADR-0107. Print a value the same at every depth

A failed `verify` row prints the expected and the actual value, and `.Text` gives a rule the text of a value.
Both used the canonical text for a value alone and the .NET default for a value inside another one.
A row that expected `09:30:02` and got `09:30:01` printed `09:30` twice, and a date printed as `01/02/2026`.
`["a, b"]` and `["a", "b"]` printed the same text, so a key made with `.Text` could join two different values.

Print each value with its [canonical text](../language-reference.md#312-string-semantics) at every depth, and print a `String` inside another value as a string literal.
Two values of one type that differ then print different texts, except where a tag hides a field or two type cases share a case name.
A value alone keeps its bare text, because a `String` alone has nothing to be confused with and `.Text` on it must return it unchanged.

We considered a repair in the failure report only.
The rule text would then still differ from the report, and `.Text` would still join two values.
We considered the Trulic construction spelling for a shape, `Card { Number: 4111 }`.
A generated shape is a C# record, a host reads its text in logs beside other records, and `=` hides no difference.

A host that asks for a format or a culture gets that format.
The text of a list, a map or a shape that holds a `String`, a `Boolean` or a date changes for a host that logs it.
