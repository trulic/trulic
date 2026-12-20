---
status: accepted
date: 2026-07-15
amended: 2026-12-20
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
  projection) and may appear anywhere in an expectation or a law, any number
  of times.
- A **row-leading parenthesized argument list applies the subject** — a
  leading `(` at row start is always an application, so the one-argument case
  is unambiguous by definition. A function row has this one spelling:
  `(args)`, or `()` with no inputs.
- Explicit `it` is needed only where the row's application cannot express the
  claim: multiple applications (`(a, b) == it(b, a)`, `it(it(x, 0, 10), 0, 10)
  == it(x, 0, 10)`) — the algebraic-property ceiling is removed.
- Transition and projection verify blocks use the same application rule.
- Alias construction verification uses the restricted row form in
  [language reference §6.1.4](../language-reference.md#614-alias-construction-verification).
  It exercises the same validating factory as the callable `Alias(value)`
  syntax. The uniform `it` application rule remains limited to functions,
  transitions, and projections.
- Known accepted residual: moving a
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

**Amendment (#1672, #1862): one row spelling, `assert` laws, and checks that
can fail.**

- *Row-leading `it` is retired for functions.* `it(args) == v` and
  `(args) == v` were two spellings of one application, and the first read as
  an expression whose `it` a reader had to know was the row's call. It is now
  an error at the `it`, and `trulic compile fix` deletes the token and nothing
  else, so labels, capabilities, order and comments stay. Transition, row-of-
  facts and alias rows keep their own forms.
- *A Boolean law is `assert <condition>` in a function's `verify … forall`.*
  A claim that is not one call compared with one value had to hide in
  `(args) is { it(args) … }`, where the row's own call did nothing but narrow
  the domain to inputs the function accepts. A law has no row call, so it
  states its domain with `where`. Rejected: a bare Boolean row (`it(a) +
  it(b) == …`), which reads like the retired row-leading `it`, and
  `assert` in a concrete block, where an example states one input. A
  transition claim keeps its named command call. An input on which an
  `it(…)` call rejects says nothing, as in a predicate.
- *A check must be able to fail.* An `is { }` with no item, a predicate item
  that reads nothing of the result, and a comparison of the subject with
  itself on the same written inputs and capabilities hold or fail whatever
  the function does, so each is an error. A law must apply the subject
  itself, with `it(…)` or by name; a law that only calls a helper which
  applies it is an error too, because the rule cannot tell it from a law
  that reads nothing.
  The rules read how the row is written. Rejected: a solver pass that proves
  a predicate can fail, which costs a query per row and still answers
  "unknown". The assumption is that vacuity in practice is the written forms
  above; a predicate that reads the result and still cannot fail
  (`Total == Total + 0`) is not caught.
- Each rule is an error, so a row it rejects stops the run and earns no
  evidence.

**Amendment (#1863). A row fixes each capability once.**

A February deadline could fail a comparison with the current time because
`it` read the January default. The assumption is that a row describes one
invocation context. Calls in its expectation inherit the subject's declared
capabilities, including any [verification defaults](../language-reference.md#handling-contextual-logic-in-verifications).
A label on `it(…)` changes only that call. The self-comparison rule accounts
for inherited values.

A positional capability would tie a check to the order of the `using` list
and prevent a call from changing only the second capability. Require labels
for explicit capabilities. Keep ordinary parameters positional in `it(…)`.
The host still supplies all capabilities ([ADR-0011](0011-capabilities-required-host-supplied.md)).

## Consequences

- LSP hover/references/signature help work on verify rows (`it` resolves to
  the subject; the sugar synthesizes the same reference).
- The docs' property-verification examples are corrected to claim real
  algebraic properties.
- CONTEXT.md defines **Subject** and **Law**.
- A law has its own form in the docs model (`law`), so readers see the
  condition, redacted like a predicate.
