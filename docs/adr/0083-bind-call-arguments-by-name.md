---
status: accepted
date: 2026-12-20
---

# Bind labelled arguments by name and evaluate them in source order

Two amounts of the same type can trade places without a type error.
A row can name them. The call that states the rule needs the same precision
([#1878](https://github.com/trulic/trulic/issues/1878)).

A call to a declared function can start with positional arguments. After
the first label, name each remaining parameter in any order. Each argument
runs once, in source order, until one fails. A label selects the parameter
that receives the result.

A declaration order requirement would prevent the author from choosing
which check runs first. An evaluation order based on parameter names would
change the first failure if a declaration moved a parameter. Both choices
conflict with [ADR-0072](0072-operands-run-once-in-source-order.md).

This relies on parameter names as part of the Trulic contract, as rows
already do. A rename must reach labels in other modules. Capabilities still
come from the caller. A rule cannot replace its clock as a row can.
A variant with several fields still requires the record form in
[ADR-0013](0013-arity-based-variant-construction.md).
