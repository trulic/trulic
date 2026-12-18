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
