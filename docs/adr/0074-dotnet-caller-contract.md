---
status: accepted
date: 2026-12-18
---

# A .NET caller must supply a value before a rule can decide

An untouched array slot could supply null as a successful parse or as the
reason a rule rejected (#1868). A host can always zero a struct, even when
its constructors are private.

Reserve the zero state for absence of an outcome. A zero payload can be a
real success or a real error. Neither a sentinel payload nor a synthetic
rejection can distinguish all three cases. A reference type would move
the missing state to null and make error enumeration unsafe.

An incomplete form can have no errors under [ADR-0052](0052-alias-default-guards-input-wire-casing-and-json-alignment.md).
Partial validation can return errors without a value. Only a complete parse
can establish success for the form. Hosts that store results must check
the outcome before they dispatch it. The wire contract covers completed
parses and needs no new error code.

## Check the representation before the rule

A null coupon and an undeclared shipment state both authorized a shipment
(#1869). A .NET signature cannot enforce a non-null reference or a closed
enum. An unchecked record copy can introduce either defect after a parse.

Check the arguments at the typed boundary, before any domain predicate.
A check on field access would miss ignored fields and could let an earlier
rejection hide a host defect. Adding a new rejection to every rule would
change the domain contract for a value Trulic cannot express.

Keep the structural walk separate from the [entry checks](../language-reference.md#36-shapes-domain-records).
This can cost a second traversal. It preserves the first declared rejection
for valid representations. A replay consumes a stream, so the boundary is
one step. A scan of the entire stream would read past a rejection.

This relies on immutable values and stable host properties. Inside one
assembly, generated calls can trust values from Trulic construction and
checked extern returns. A referenced assembly exposes its public entry.
