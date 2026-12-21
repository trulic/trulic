---
status: accepted
date: 2026-12-13
---

# ADR-0051. Preserve the author's source through a parse

A formatter that loses a comment can erase the reason for a business rule.
An editor must also work on a half-written declaration, where a tree of only valid constructs would lose the text nearest the cursor.

Keep every token, comment, space and unrecognized fragment in one concrete syntax tree.
Give each piece of text a single owner so a traversal can reproduce the original exactly.
Keep position-independent structure separate from its location in a particular document.
This permits reuse when an edit shifts a whole declaration.

Typed views give each reader the syntax it needs.
Keep inferred facts and synthesized operations in the separate representations of [ADR-0048](0048-typed-hir-lowered-core-ir-and-runtime-internal-quarantine.md).
A parallel syntax model would need a second answer for every recovery and every source span.

This costs more space than a tree of semantic values.
It lets edits refer to exact source and lets the formatter check an independent property of its output ([ADR-0059](0059-formatter-checks-comment-order.md)).
