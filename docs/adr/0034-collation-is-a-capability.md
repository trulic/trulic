---
status: accepted
date: 2026-09-15
---

# ADR-0034. Make linguistic order a capability

A Swedish directory and an English directory can require different orders for the same text.
Even the same locale name can select different data on different hosts.
An ordinary parameter that hid a host comparer would make a pure rule depend on undeclared state.

Use the [Collation capability](../language-reference.md#21-function-kinds-and-capabilities) for linguistic order.
An ordinary sort retains the reproducible order of [ADR-0032](0032-string-orders-by-code-point.md).
A verification can name a locale, but that example cannot establish agreement across versions of the host tables.
The proof tier cannot assume a table the toolchain does not supply.

Bundling those tables would add a distribution and update obligation.
The host owns the lifetime of a comparer it supplies and must keep it stable for the call.
A rule that requires the same order everywhere must account for that choice.
