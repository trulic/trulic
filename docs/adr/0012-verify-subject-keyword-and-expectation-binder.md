---
status: accepted
date: 2026-07-15
amended: 2026-12-18
---

# Verification rows: `it` subject keyword with tuple sugar; colon is the `is { }` field binder

Verify rows applied the enclosing declaration implicitly (`(0, 10, 100) == 10`
with the function named nowhere), making a one-argument row ambiguous with
grouping, hiding the call from tooling, and capping every row at exactly one
subject application — so algebraic properties were unwritable: the corpus's
"addition commutes" proof read `(a, b) == b + a`, restating the body rather
than claiming `Sum(a, b) == Sum(b, a)` (#382). Separately, `is { }` blocks
mixed three assertion grammars with no rule for which applies (#383).

## Decision

**Subject keyword `it`, with the existing tuple form as sugar.**

- `it` denotes the block's subject (the attached function, transition, or
  projection) and may appear anywhere in a row expression, any number of times.
- A **row-leading parenthesized argument list desugars to `it(args)`** — the
  existing terse form stays valid and becomes formally defined; a leading
  `(` at row start is always an application, so the one-argument case is
  unambiguous by definition.
- Explicit `it` is needed only where the sugar cannot express the claim:
  multiple applications (`(a, b) == it(b, a)`, `it(it(x, 0, 10), 0, 10) ==
  it(x, 0, 10)`) — the algebraic-property ceiling is removed.
- Transition and projection verify blocks use the same application rule.
- Alias construction verification uses the restricted row form in
  [language reference §6.1.4](../language-reference.md#614-alias-construction-verification).
  It exercises the same validating factory as the callable `Alias(value)`
  syntax. The uniform `it` application rule remains limited to functions,
  transitions, and projections.
- Non-breaking: the corpus parses unchanged. Known accepted residual: moving a
  verify block between same-signature declarations retargets `it` silently —
  the price of not repeating the subject name, judged acceptable.
  [ADR-0073](0073-a-functions-verification-goes-last-in-its-body.md) narrows
  this residual for functions: the body's braces own the block, so only a
  block moved by hand into another function retargets.

**`is { }` entries: colon is the single field binder; the expectation slot is
wide.**

- An assertion about one field is `Field: <expectation>`, where the
  expectation is a value (equality), a comparison predicate (`Total: > 30.00`),
  a predicate chain (`Total: > 30.00 && < 100.00`, desugaring to a
  conjunction), or a nested `{ }` block (structural).
- An assertion about the subject as a whole stays a bare boolean expression
  (`Items.contains(x)`).
- The rule in one sentence: *about one field → colon; about the whole subject
  → bare expression.*

## Consequences

- LSP hover/references/signature help work on verify rows (`it` resolves to
  the subject; the sugar synthesizes the same reference).
- The docs' property-verification examples are corrected to claim real
  algebraic properties.
- CONTEXT.md defines **Subject**.
