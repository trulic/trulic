---
status: accepted (supersedes the pattern half of ADR-0013 in part)
date: 2026-10-24
---

# One pattern grammar, read by case

A bare name in a `match` arm had no single meaning. At the top of an arm it
was a variant; in a `Some(…)` payload it was a binding unless the union
declared the name; in a named field (`Holder { St: Draft }`) it was a
binding even when the union declared it; and over a call that can reject it
bound the success value by a rule of its own. Six rules policed the
difference (`TRULIC2098`, `TRULIC2100`, `TRULIC2131`, `TRULIC2070` and the
handling-form trio of §4.2), and §4.7.6 recorded a shape that no rule
reported. A value named like a union (`Status: Status`) needed the "Color
Color" rule, and a scalar subject could only be read through `_ when`.

The cause was that a name's spelling did not say what it was. Rust settles
the same question by case: an uppercase name in a pattern is a constructor
and a lowercase name binds. Trulic already spells types, variants, enum
members, fields and capabilities in PascalCase, so only value names were
free to collide with them.

The same change adds unions that list existing types as cases (#1241, D8),
so an arm must also name a type case (`Card c`) and destructure through it
(`Card { Number: n }`). Those forms need a grammar where a case head and a
binding can stand side by side.

## Decision

**A value name starts lowercase, and a pattern is read by case.** A
parameter, an entry parameter, a lambda parameter, an arm binding and a
`forall` binding start with a lowercase letter or `_`. A PascalCase value
name is the error `TRULIC2165` at its declaration, and the message names
the rename. A `let` and a projection's event binding are value names as
well, and the parser already reads only a lowercase identifier there, so
the rule never reports one; the rename still treats them as names it must
not capture. `trulic compile fix` and the editor apply
it to the declaration and every read the typing pass resolves to it.

The grammar of a pattern, at the top of an arm and at any depth:

```text
pattern := _ | literal | > v | >= v | < v | <= v
         | name                         // lowercase: binds the value
         | Case [name] [payload]        // a variant, an enum member, a type case, Some, None
         | { Field: pattern, … }        // destructure the subject's own shape
payload := ( pattern ) | { Field: pattern, … }
```

- A **lowercase name** binds the value at its position. At the top of an arm
  it binds the whole subject and closes the match (`m when m > 100 => …`).
- A **PascalCase name** is always a case of the position's type. One that
  another visible union declares is `TRULIC2098`; one nothing declares, a
  type's name, or `Some`/`None` over a subject that is no `Option`, is
  `TRULIC2100`. Each code has that one meaning.
- A case may bind the value it matches (`Ready r`, `Card c`) and may carry a
  payload (`Cash(amount)`, `Card { Number: n }`). A case with type arguments
  is written with them (`List<Money> xs`).
- Over a call that can reject, a lowercase name at the top binds the success
  value and a case names a kind of the error union. This is the same grammar
  at another subject, not a rule of its own.

Exhaustiveness, reachability and the redundant-arm rule read a type case as
they read a variant (`MatchPatternPolicy.trulic`).

## What this supersedes in ADR-0013

ADR-0013's construction rule stands unchanged: zero or one payload field is
positional, two or more is the named record, and its arity rule still
governs a payload pattern (`Circle(r)` at arity one, `TooManyItems { Count:
c, Max: m }` at two or more).

Its pattern bullet said that destructuring a multi-field variant "binds by
field name". That is replaced: each field's pattern is a pattern of this
grammar, so `{ St: s }` binds and `{ St: Draft }` matches the case `Draft`.
The positional payload follows the same reading, so `Some(Draft)` and
`S(Draft)` name the case, and `Some(d)` binds. Exhaustiveness derives the
nested case set from that position's declared type.

## Consequences

- **Breaking.** Every PascalCase value name is an error. `compile fix`
  renames it, and the repository's corpus migrated by the fix in the same
  change. A rename that would capture a name already in the declaration is
  not applied, and the error stays for the author.
- The "a bare name is a variant" rule, its `TRULIC2100` over a subject with
  no variants, the handling-form trio of §4.2, the `Some`-versus-field
  asymmetry, `TRULIC2104` for an entry parameter and the Color Color rule
  for a parameter named like a union are deleted.
- A field can still be spelled like its type (`Zone: Zone`), so a call on
  such a field keeps `TRULIC2130`. Fields are PascalCase by the same rule
  that makes them unable to collide with a binder.
- A script without case, such as a name in a language without letter case,
  counts as lowercase.
