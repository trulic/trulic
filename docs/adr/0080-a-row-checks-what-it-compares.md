---
status: accepted
date: 2026-12-20
---

# ADR-0080. A verify row checks only what it compares, and says what that is

## Context

Some rows passed without checking what they state (#1673, #1861):

- `("yes") is "yes" tagged [@Sensitive]` and `("yes") is "yes" not tagged [@Sensitive]` both passed, and the guide
  marked both verified. A run observes values, not tags. The positive claim checked a possible flow, and the
  negative claim checked nothing.
- `(Invoice.Open) == Invoice { Id: 1, Paid: true }` passed for an unpaid invoice. An entity compares by its identity
  (ADR-0021), so `Paid` was never compared. The same held in an event, a rejection payload, an `Option` and a
  `with`.
- `emits [...]` could follow only `== v`. To check events beside a pattern, an author had to write the whole
  result.
- `is v` and `is not v` were second spellings of `== v` and `!= v`.

A reader of the guide could not tell which fields a row compared.

## Decision

1. **A row claims no tag.** `tagged [...]` and `not tagged [...]` on a row are `TRULIC2221`. The guide shows the
   static flow of each tag, and a return tag (`: @Public String`) is the contract that the compiler checks. The
   editor removes a claim and keeps the value check only when the author chooses it. `trulic compile fix` does
   not remove a claim, because that changes what the source states.
2. **`is` starts a pattern.** `is v` and `is not v` are `TRULIC2220`, and `trulic compile fix` writes `==` or
   `!=`.
3. **A success row checks its result and its events together.** `emits [...]` follows `==`, any other comparison
   or `is { … }`. A missing, extra, reordered or different event fails the row. `emits []` states that the call
   emits nothing.
4. **Entity equality stays identity equality, and a field it ignores is an error.** A row compares as production
   code does (ADR-0021). A field that an expected value writes beside an entity's identity is `TRULIC2222`, where
   the compared value reaches it: through a `with` and its base, each result of `?:`, `match` and `table`, a
   list, an `Option`, a case, an event and a rejection payload. A condition and a call argument are not
   compared, so they are not reported. A deliberate identity check names an example, or checks only the identity
   fields in a pattern. For `== E { … }`, where `E` is the function's own result and the value writes every
   identity field, the editor offers to write `is { … }` with the same fields. Only the author can choose this,
   because the row then checks more and can fail.
5. **The guide shows what each row checks.** Each concrete row lists the paths it compares, and how: by value, by
   identity, by a predicate, the rejection member, or the event list. A success row of a function that can emit,
   but that states no `emits`, says that its events are not checked. The list holds paths only, so it shows no
   protected value.

A pattern inside an event or a rejection payload is the next step (#1861). Until then, the help for a payload
field names an example to compare by identity.

This rests on one assumption: an author who writes a field in an expected entity value means to check that field.

## Alternatives

- **Check a tag claim at run time.** A run holds values, and the tags exist only in the static analysis.
- **Keep a positive tag claim as a static check.** The analysis gives the tags that may flow, so it can prove
  that a tag is absent, never that it is present. A row verdict would then mix a static answer with a run.
- **Compare entities field by field in a row.** The row would disagree with `==` in production, and a row that
  passes would not show that the code behaves as written.
- **Let `trulic compile fix` turn `== E { … }` into a pattern.** The row would check more fields and could fail
  after a fix that states it changes nothing.
- **Make `TRULIC2222` a warning.** The row passes when it should not, which is the defect.
- **Print the checks under every row of the guide.** A row that compares one whole value already says so, so the
  guide prints the list only when it names a field, an identity or the events.

## Consequences

A module that used a retired form fails to build until it is rewritten. `compile fix` rewrites `is v`. A tag claim
and an ignored entity field need the author. The versioned docs model drops `spelledIs` and `tagged` and gains
`checks`. Constraint: rows and production share entity equality. If ADR-0021 changes, `TRULIC2222` changes with
it. See [§6.1.1](../language-reference.md#611-comparison-expectations),
[§7.5](../language-reference.md#75-verification-syntax) and
[§9.4](../language-reference.md#94-governance-verification).
