---
status: accepted
date: 2026-12-20
---

# ADR-0083. Bind labelled arguments by name and evaluate them in source order

Two amounts of the same type can trade places without a type error.
Labels let an author state which amount fills each parameter.
After the first label, require labels for the remaining arguments so that an omitted position cannot shift their meaning.

A label selects the destination. Evaluate the arguments in written order ([ADR-0072](0072-operands-run-once-in-source-order.md)).
Declaration order would prevent the author from choosing which check runs first.
It could also change the first failure after a parameter move.

Parameter names therefore form part of the Trulic contract.
A rename must reach labels in other modules.
Capabilities still come from the caller. A rule cannot replace its clock as an example can.
A variant with several fields retains its record form ([ADR-0013](0013-arity-based-variant-construction.md)).
