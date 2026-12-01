---
status: accepted
date: 2026-10-27
amended: 2026-10-27
---

> **Amendment 2026-10-27 (#751, landing gate).** The later work in the
> consequences below is decided in
> [ADR-0042](0042-an-unproven-landing-does-not-build.md). A constant that fails
> its alias at a landing is TRULIC2173. A landing outside the clause builds
> only when Z3 proves it valid (else TRULIC3020), and mutation judges the
> landings of each variant.

# A landing is a call that can reject

This ADR closes Open Decision #751. It amends ADR-0009 and ADR-0010.

## Context

Trulic had two models for a rejection, with no bridge between them. A
constrained alias named its rejection inline:

```trulic ignore
type WireId: Integer
  check value >= 0 rejects WireIdOutOfRange("a wire id is not negative")
```

The name was an opaque label. It was not an error type, and a function could
not name it in its `rejects` clause. A function declared its rejections against
an `error` declaration. A value that entered an alias slot in a function body
(an annotated `let`, a `return`, an argument, a field) ran the alias's checks
and threw `AliasValidationException` when one failed, also in a function that
declared no `rejects`. The closed rejection set did not see that throw, and a
failed alias check was not a defect in the closed list of ADR-0009 either.

`TypeAliasDecl.RejectsType`, a Result-bearing alias, existed in the syntax
tree, the emitter and the docs, but no source could write it.

## Decision

1. **A landing is a call that can reject.** A landing is a position where a
   base value becomes an alias value: an annotated `let`, a `return`, an
   argument, a record field, and `Alias(value)`. In a function whose `rejects`
   clause carries the rejection that a failed check names, the landing rejects
   the function with it, as a `reject` statement does. Elsewhere the landing
   throws `AliasValidationException`. A landing inside a lambda always throws,
   because the lambda can run after the function returns.
2. **An inline name is a real, scoped error member.** `rejects OutOfRange("…")`
   on a check of `WireId` declares the member `WireId.OutOfRange` of the alias's
   own closed rejection set. A function, a row and a match arm name it as
   `WireId.OutOfRange`. The bare name `OutOfRange` is legal when exactly one
   visible alias declares it (else TRULIC2170). An inline name that is also an
   error type, a member of a visible error, or a member of the alias's
   generated type is TRULIC2003.
3. **The text is a message, not a payload.** `("…")` stays the check's message.
   A row or an arm that writes it is TRULIC2172; a `rejects` clause that writes
   it is a parse error. See the [language reference](../language-reference.md#33-constrained-aliases-validated-types).
4. **A check that names a declared member rejects on that error's channel.**
   `check value >= 0 rejects MathError.Overflow` raises `MathError.Overflow`,
   which a function carries through `rejects MathError` or
   `rejects MathError.Overflow`.
5. **A `rejects` clause is a set of channels.** `rejects MathError |
   WireId.OutOfRange` joins whole errors, single members and alias rejections
   with `|`. The alias name alone is TRULIC2171, because the clause names each
   rejection. A caller propagates a callee's rejections when the callee's set is
   inside the caller's set. A function whose channels name more than one owner
   has one generated error union, `<Function>Rejection`, with one variant for
   each owner and a `From` conversion.
6. **The handling form.** `match WireId(i) { WireId.OutOfRange => … w => … }`
   handles the rejection in place. The subject does not land, so it needs no
   clause, and the form is legal in a lambda. The alias's checks may name
   rejections of several owners; each arm is read against the owner its
   qualifier names. Where two owners declare a member of one name, a
   qualified arm names one, and a bare arm is TRULIC2170.
7. **Generated C#.** `Alias.Create(value)` returns `Result<Alias, E>`, where `E`
   is the alias's nested `Rejection` type, the declared error, or a
   `CreateRejection` union for checks with several owners. The constructor and
   the implicit conversion throw `AliasValidationException`, which now carries
   the typed rejection and the check's message. `default(Alias)` stays the one
   unchecked construction. `RejectsType` is deleted.
8. **The obligations count a landing.** A rejection a landing raises owes a
   `rejects` row (TRULIC3002) like a `reject` statement. A raised rejection that
   the clause does not carry is TRULIC3004. A declared rejection that the body
   never raises and no callee hands on is TRULIC3003. A landing in one of the
   function's own `check` preconditions counts as one in the body.

## Amendments

- **ADR-0009.** A failed alias check is not a defect. At a landing it is the
  alias's rejection. The closed defect list does not change. The Z3 tier
  encodes a `reject` statement and a landing that rejects as a rejection of
  the function. An input the function rejects leaves a value claim's domain,
  as an input an inlined callee's `check` rejects does, and an alias's
  `.Value` carries the alias's checks.
- **ADR-0010.** Rejection completeness runs for each channel of a `rejects`
  clause that names a whole declared error, not only the first one. A row that
  names a member of any channel is a witness for it.

## Consequences

- A function that lands a value it cannot prove valid states the rejection in
  its contract, handles it with the handling form, or throws as before.
- An alias with inline names gains a nested `Rejection` type, and `Create`
  changes its return type. Host code that called `Create` and read the alias
  directly must read the `Result`.
- A sure failure at a landing (a constant that fails the check), the Z3 proof
  that a landing outside the clause cannot fail, and mutation per landing are
  later work.

## Alternatives

- **Every alias points at a declared `error` block.** The message would move
  to a doc comment, and each alias would need a second declaration. Rejected
  for the extra ceremony.
- **The function names the alias type (`rejects WireId`).** The clause would
  hide which rejections the function can raise, and a new check would widen
  every contract in silence. Rejected; the spelling is TRULIC2171.
- **A Result-bearing alias (`RejectsType`).** It gave the alias one error type
  but no way to reach a function's contract. Removed.
