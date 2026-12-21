---
status: accepted
date: 2026-12-15
---

# ADR-0056. Give statements and list items different separators

A reader should be able to wrap a long calculation without changing where the statement ends.
An author should also be able to put one field or arm on each line without punctuation after every item.

Each statement starts with a keyword. A line break within it can therefore act as whitespace.
A block gives a result through an explicit `return`.
An implicit result would make the last expression of a block different from every earlier line.
Keep a conditional value distinct from an `if` statement ([ADR-0055](0055-contextual-keywords-and-ternary-conditional.md)).

A braced item list has no such start marker.
Let a comma or line break separate items. A trailing operator shows that an item continues.
A leading operator alone could instead begin a new pattern.
The [separator rules](../language-reference.md#362-separators-statements-and-item-lists) preserve that distinction.

This depends on statement keywords that cannot also continue an expression.
A bare call as a statement would require a new way to identify the boundary.
