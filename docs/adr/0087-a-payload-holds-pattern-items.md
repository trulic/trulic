---
status: accepted
date: 2026-12-20
---

# ADR-0087. The braces of an expected payload hold pattern items

## Context

A row could check an event or a rejection payload only by declared equality, field by field (#1861). An entity
field compares by identity (ADR-0021), so `rejects Late { Bill: Invoice { Id: 1, Paid: true } }` could not check
`Paid`. ADR-0080 made that field `TRULIC2222`, and a path such as `Bill.Paid: true` was `TRULIC2070`. So an author
had no way to check a field of an entity in a payload, and no way to check a payload field by a comparison.

## Decision

1. **The braces hold the items of an `is { … }` pattern.** A path (`Bill.Paid: false`), a comparison chain
   (`Max: >= 10`), a nested block (`Bill: { Id: 1 }`) and a bare predicate read the case that the call produced.
   They follow the rules of a result pattern (§6.3.1), and the same diagnostics apply.
2. **A plain `Field: value` keeps its meaning.** It compares by the declared equality of the field, as before.
   An existing row keeps its verdict.
3. **The row checks the case first.** Then it checks the count and order of the events, then the plain fields,
   then the items. An item never reads another case, and it reads the held event or rejection once.
4. **A predicate that reads no field of the payload is `TRULIC2215`**, as in a result pattern.
5. **The guide shows each item as written, with its path.** A protected value stays hidden in the item and in a
   failure. An item that reads a tagged field hides its condition, as a `check` condition does. The rule is
   shared with result patterns, which showed that condition before.

This rests on one assumption: an author reads `Field: value` in an expected payload as "this field is this
value", whether the braces also hold a pattern item or not.

## Alternatives

- **A separate clause, such as `rejects Late is { … }`.** It gives a payload two braces with two rules, and the
  author must choose between them for each field.
- **Make every payload field a pattern item.** `Bill: Invoice.Open` would then compare the fields of the example
  one by one, and the verdict of an existing row could change.
- **Compare an entity field by field in a payload.** The row would disagree with `==` in production (ADR-0080).

## Consequences

A row can check any field of a payload. A path that names no field is `TRULIC2010`, not `TRULIC2070`. The help of
`TRULIC2222` for a payload names a pattern item. Constraint: the braces of a payload and of a result pattern share
one item grammar. If §6.3.1 changes, the payload braces change with it. See
[§6.1.3](../language-reference.md#613-rejection-expectations) and
[§7.5](../language-reference.md#75-verification-syntax).
