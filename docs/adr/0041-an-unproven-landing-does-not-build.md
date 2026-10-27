---
status: accepted
date: 2026-10-27
---

# An unproven landing does not build

This ADR completes the follow-through of #751. It amends ADR-0040 and
ADR-0009.

## Context

ADR-0040 made a landing a call that can reject. In a function whose
`rejects` clause carries the rejection, a failed check rejects the function.
Elsewhere, the landing still throws `AliasValidationException` at run time.
ADR-0040 left three items for later work: a sure failure at a landing, the Z3
proof that a landing outside the clause cannot fail, and mutation per landing.

So a function could compile, pass its rows and then throw on an input that no
row tried. The proof tier also could not see the throw: it assumed the checks
of every alias-typed binding, so a claim over `Sum(a, b): Amount` was
`Verified` while the run rejected the result.

The proof tier also refused every `Decimal` `+`, `-` or `*` whose exact result
a `Decimal` may not hold. Laws that hold whatever the run rounds, such as
"addition commutes", were refused with the others and fell to the sampler.

## Decision

1. **A sure failure is an error.** A numeric constant that fails a check of
   its alias at a landing is TRULIC2173, an error, even when the function's
   clause carries the rejection. The value fails on every path, so the author
   writes `reject`. The source generator judges it with the host's `long` and
   `decimal`, without a solver. Each result of an `if`, a `match` or a `table`
   is its own landing. An operand of an operator and a verify row's
   expectation are not landings, because the host builds no alias value
   there. A constant of another type is left to the run, and a row that
   throws at it reports TRULIC2173 at the row.
2. **A possible failure needs a proof.** A landing whose rejection the clause
   does not carry, and that no `match Alias(value)` handles, is a claim. The
   proof gate is `trulic compile` and the editor. It asks Z3 to prove the
   alias's checks from the facts in scope only: the checks of an alias-typed
   parameter, field or callee result, the path conditions, an earlier exit
   from the path, and an earlier landing on the path. A fact the tier cannot
   read is left out, which is sound, and the message names it.
3. **An unproven landing is TRULIC3020**, an error at the value, locked
   against `trulic.json`. The message is Z3's counterexample, or "cannot
   prove: Z3 does not read X". The help line gives the remedies in order: an
   alias-typed parameter, a guard, `match Alias(value)`, and then a declared
   rejection. There is no annotation that skips the gate, and the sampler
   does not answer a landing.
4. **A proven landing keeps its run-time check.** A row or a sample that
   throws at a landing the gate proved is TRULIC3021, an error locked against
   `trulic.json`: a soundness alarm for the gate.
5. **Landing results use the per-function proof cache**, keyed by the target
   and the landing, so an unchanged function is not proved again.
6. **Mutation judges the landings of each variant.** A variant whose landing
   no longer proves does not build, and it is distinguished by analysis.
7. **The editor offers two quick fixes on TRULIC3020**: declare the rejection
   with the row from Z3's counterexample, and wrap the value in
   `match Alias(value)`. `trulic compile fix` does not migrate a landing,
   because each remedy changes what the function means.
8. **The proof tier reads host rounding.** An inexact `Decimal` `+`, `-` or
   `*` is `rnd(t)` of its exact result `t`, a function Z3 does not interpret.
   Z3 knows that `rnd` keeps a value the host holds exactly, does not cross
   zero or an operand that the host holds exactly, and moves the result by at
   most 1. A law that holds for every such `rnd` proves. When the
   counterexample depends on a value the host rounds, the tier refines the
   model, and refuses the claim if the model still depends on it. The landing
   gate reads `/` and `rounded … to N` the same way. The proof tier keeps its
   refusal of `/`, because a claim must answer for the inputs on which the
   division throws.

## Amendments

- **ADR-0040.** The "later work" consequence is done: a sure failure, the Z3
  proof of a landing, and mutation per landing are decided here. A landing
  outside the clause no longer throws as before. It builds only when it is
  proved.
- **ADR-0009.** The closed defect list does not change. The proof tier no
  longer refuses an inexact `Decimal` `+`, `-` or `*` before the solver runs.
  It refuses a claim whose counterexample depends on the rounded value.

## Consequences

- A function that lands a value it cannot prove valid does not build. The
  corpus had four such sites: `SplitEvenly` and `SplitBill` divided by an
  `Integer` that can be negative (now a `Quantity`), and `AmountDue` took its
  discount as a `Decimal` (now a `Rate`), in the examples and the README.
- `dotnet build` judges constants only. A project that builds only with the
  source generator does not run the gate; `trulic compile` does.
- A Z3 limit becomes a build error with a named reason, not a sampled
  verdict. A filter's result and the condition of a `table` row are such
  limits today.

## Alternatives

- **Sample a landing that Z3 cannot decide.** A sample is not a proof, and
  the run would still throw on the inputs the sampler missed. Rejected.
- **An annotation that accepts an unproven landing.** It would bring the throw
  back under a name. Rejected; the handling form states the same intent and
  says what happens.
- **Fail the build on any landing outside the clause.** Most such landings
  are safe by a guard or a parameter type, and the author would declare
  rejections the function never raises. Rejected.
