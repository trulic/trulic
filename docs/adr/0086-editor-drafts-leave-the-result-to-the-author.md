---
status: accepted
date: 2026-12-20
---

# Editor drafts leave the result to the author

A surviving mutation offered the row that tells it apart with the result
read from the code: `(20) == 5`. An author who accepts that row states what
the code does, not what the rule requires. The variant then counts as killed
on the code's own answer. The editor also had no action for a missing
`match` case, a function with no row, a declared rejection with no row, a
boundary or positional arguments
([#1880](https://github.com/trulic/trulic/issues/1880)).

Each editor action that drafts evidence now leaves the result as the blank
`___`:

- A survivor's draft keeps the input that tells the variant apart and
  blanks the result: `(20) == ___`. The `TRULIC3017` message and the quick
  fix use the same draft. The validated row of
  [ADR-0019](0019-mutation-analysis-native-model.md) stays as evidence in
  the mutation results and the docs. It still decides whether the input is
  offered, because the row must pass the original and fail the variant.
- A missing `match` case gets one arm per case after the written arms,
  with a blank result and no catch-all.
- A function with no happy-path row gets a block. A declared rejection with
  no row gets a row that names the kind. Each input names its parameter or
  capability and is blank.
- A comparison of a parameter with a number or a named constant offers
  rows at the threshold and one step to each side. The step is the grid of
  the parameter's declared type. The other inputs and the result are blank.
- **Name arguments** puts the parameter name before each positional
  argument and leaves each argument in place.

A blank is an error, so a draft keeps the build red and earns no evidence
until the author states the row.

Each edit names the version of the text that it was planned on. VS Code
does not check that version when it applies a code action, so the
language server offers no action until its analysis has read the newest
text that the client sent. An action never lands at the places of an older
text.

Rejected alternatives:

- **Offer the validated row as it is.** It copies the implementation into
  the specification, which is the drift that a `verify` block exists to
  catch.
- **An editor snippet placeholder in place of `___`.** It differs between
  clients, the CLI cannot print it, and an accepted default is a guessed
  result again.
- **A cent grid for every `Decimal`.** A `Decimal` grid is not a cent grid
  (§3.1.4). Only an `Integer` or an alias check that keeps the value
  rounded (`value == value rounded HalfUp by 0.01`) declares a step. Any
  other number gets no boundary rows.
- **A catch-all arm for the missing cases.** It also takes a case that the
  union gains later, so the match stops naming it.
- **Name arguments in declaration order.** Arguments run in the order
  written ([ADR-0083](0083-bind-call-arguments-by-name.md)), so a reorder
  can change the first failure.

This decision depends on these constraints:

- The blank `___` is an error wherever it stands, so no command can count
  a draft as evidence.
- A boundary input that an alias check refuses is left out only when the
  check compares `value` with a number. A row with any other refused input
  gets the error of the row's own analysis.
- A function whose evidence a protected value decides gets no boundary
  rows, as it gets no suggested row.
