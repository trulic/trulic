---
status: accepted (the pattern bullet superseded in part by ADR-0040)
date: 2026-07-15
amended: 2026-11-04
---

# Variant construction and patterns: named-record required at two or more fields

> **Amendment 2026-10-24 (#1241).** [ADR-0040](0040-one-pattern-grammar-read-by-case.md)
> reads every pattern by case. The arity rule below still governs construction
> and a payload pattern. A field's pattern no longer always binds: a
> lowercase name binds and a PascalCase name is a case, so `{ St: Draft }`
> matches the case `Draft` and `{ St: s }` binds.

> **Amendment 2026-11-04 (#748).** Function verify rows can label parameters
> with `name: value`. This syntax identifies call inputs; it does not construct
> a variant. Multi-field variants continue to use the record form below.

A union/error variant with named payload fields could be constructed both
positionally (`OrderSubmitted(order.Id, order.CustomerId, Moment)`) and as a
named record (`OrderSubmitted { OrderId: …, CustomerId: …, At: … }`) — and the
positional form compiles with two same-typed fields swapped, reintroducing the
argument-order bug class that named fields exist to remove (#384).

## Decision

The permitted construction form is derived from the variant's payload arity:

- **Zero or one payload field → positional** (`Pending`,
  `InvalidZipCode("…")`). Nothing can be misordered; naming would be ceremony.
- **Two or more payload fields → named-record required**
  (`TooManyItems { Count: order.Items.length + 1, Max: 10 }`). Positional
  construction is a diagnostic with a quick-fix (declaration order is known,
  so the rewrite is mechanical via `compile fix`).
- The same arity rule applies to **patterns**: destructuring a multi-field
  variant in `match` binds by field name, closing the mirror-image swap bug.
- Named form remains legal at any arity.

The rule explains itself: *if the order could lie, you must name.* Reject
sites pay the most ceremony (`rejects E.Kind { … }`), deliberately — that
payload feeds structured error data and generated docs, where field names are
the point. Construction (`{ Field: value }`), immutable update
(`with { Field: value }`), and verification expectations
(`is { Field: expectation }`, ADR-0012) now present one consistent
fields-bind-by-colon surface.

## Consequences

- Breaking for multi-field positional sites; the examples corpus is swept in
  the same change. `compile fix` migrates only the sites where the bare record
  literal provably builds the same case (#1374, D45): a bare call or bare
  positional pattern of a case its own module declares, whose owner has no
  type parameters, with no type of that name in scope and no other visible
  declarer. It leaves every other site
  to its author, whom `TRULIC2067` tells which fields to write
  ([language reference §3.5.1](../language-reference.md#351-variant-construction-and-patterns-adr-0013)).
- Variant construction does not accept C#-style named arguments
  (`TooManyItems(count: x, max: 10)`). Function verify rows use labelled call
  inputs, while variants use the record form.
