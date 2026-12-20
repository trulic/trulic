---
status: accepted
date: 2026-12-16
---

# ADR-0057: Every Binding Is Read, and a `let` Binds a New Name

Related: #1668, #1363, #1684.

## Context

A lowercase name in a pattern binds and matches every value. A misspelled case, `padi =>` over a union that declares `Paid`, compiled as a catch-all with no report (#1668). `TRULIC2190` caught only a name that spells a case when case is ignored, and it was a warning.

A `let`, a parameter, or a pattern binder that nothing read also compiled silently (#1363). A `let` could bind a name that was already in scope, so `let n = n + n` read one `n` and then hid it.

## Decision

1. **A pattern binder that nothing reads, where a case can stand, is an error** (`TRULIC2202`). Its position has cases, and no case comes before it. The cases of a position are those of its type, and at the top of an arm of a handling `match`, also the kinds it handles. A transition source and a fact head bind a payload, so no case can stand there. At the top of a handling arm, `_` also takes the kinds, so a binder is the only way to take every success value: there the binder is an error only when its name is near a case or a kind, and otherwise a warning whose fix writes `_name`. Such a binder matches every value, so a typo for a case changes which arm runs. The message names the nearest case of the position: one edit away, or one edit for each three letters. A case that an earlier arm takes whole, or a success case that a handled kind spells, is no suggestion, because writing it adds a redundant arm or names the kind.
2. **Every other binding that nothing reads is a warning**: a `let` or another pattern binder (`TRULIC2203`), and a parameter (`TRULIC2204`). It changes no result. `c` in `Captured c` and `r` in `Closed(r)` over a `String` field cannot be a case. A function keeps a parameter for its callers, such as a redaction that ignores its input. A name in a `verify` row or a `forall` claim is never a read of a parameter.
3. **A read counts only when its reader has an effect.** A name that only the value of an unread `let` reads is unread too, and the message names that `let`. A read in an arm or a row that cannot match never runs, so it keeps nothing live; a fix is still withheld, because it would leave that read undefined. A binder that only such a `let` reads is a warning, because the binder goes with the `let`. A `let` whose value can reject or emit has an effect: a call that can reject, fail or emit, or a landing on a checked type, runs whether or not the name is read. A rejection that a function does not declare propagates through it as a throw, so a call fails when anything it calls, unhandled, in its body or in a `check` predicate, can reject, fails a `check`, or lands on a checked type. A handling `match` takes only the rejections its subject declares, so the subject counts when it emits or can throw: it lands on a checked type that its `rejects` clause does not take, or calls a function that throws. A call or an `emit` in an arm or a row that cannot match never runs, in the `let` or in a function it calls, so it gives no effect. Its reads count, and its own warning asks for a name that starts with `_`, not removal.
4. **A name that starts with `_` opts out.** `_` alone in a pattern stays the wildcard.
5. **`TRULIC2190` is an error**, and this pass reports it. A quick fix that writes a case, for `TRULIC2190` or `TRULIC2202`, comes only when nothing reads the binder, no earlier pattern names the case at a position of the same type, and the `match` stays whole: another arm takes every other case, or a later arm matches every value. Over a read binder the fix would leave the read undefined, a named case can repeat an earlier arm or row, and a case that leaves another with no arm stops the module from compiling. A binder in a payload position or a `table` row gets no such fix. When an earlier arm takes the case whole, the message asks for `_` instead, and at the top of a handling arm for a fresh `_name`, because there `_` also takes the kinds. A name that a fix or a message suggests, such as `_v`, is one that the declaration does not already spell.
6. **A `let` cannot bind a name that is in scope** (`TRULIC2205`): a parameter, an earlier `let`, or a pattern, lambda or `forall` binder. The message names the earlier binding.
7. **No second report.** A binding under a pattern that already has an error, or in an arm or a decision-table row that cannot match, gets no report from this rule, `TRULIC2190` included. `TRULIC2205` has a cause of its own, so it stands down only under an error.

The owner chose one pass for all four codes, with the `_` opt-out (#1684 D4), and item 6 (D5). Items 1, 2 and 5 follow the proposals of #1668 and #1363, with item 1 narrowed to the positions where a case can stand. They rest on one assumption: an unread binding that cannot be a misspelled case is noise in review, not a defect in behaviour.

## Consequences

- A read of a source's or a fact head's binder on an arrow counts as a read of that binder, as a read in a `match` arm does. Every source of a list binds the same names, so one report covers the name, and its fix writes `_` in each source.
- A pattern that binds one name twice, `Both { Left: r, Right: r }`, now reports the first `r`, which nothing reads.
- A module that rebinds a name with `let` no longer compiles. The fix is a new name.

## Constraints

- A new binding form, such as a `for` loop variable, must report its unread names through this pass.
- If an unread binding of item 2 starts to change behaviour, for example through an effect in its value, reopen item 2.

## Alternatives

| Option | Outcome |
| --- | --- |
| Make every unread binding an error | Rejected. An unread parameter is often deliberate, and an error blocks work in progress for no change in behaviour. |
| Make every unread pattern binder a warning | Rejected. Where a case can stand, the arm matches every value, so the typo changes behaviour, and a warning lets it ship. |
| Make every unread pattern binder an error | Rejected. A binder after a case, or over a field with no cases, changes no match, and an error there only adds churn. |
| Allow a `let` to shadow, as in Rust | Rejected by the owner (#1684 D5). A reader must find the last binding to know which value a name holds. |
| Report each unread name only, without the transitive rule | Rejected. `let c = b * 2` with `c` unread hides that `b` is unread too, and the author removes one and keeps the other. |
