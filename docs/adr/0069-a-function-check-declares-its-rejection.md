---
status: accepted
date: 2026-12-18
---

# ADR-0069: A function check declares its rejection

Related: #1805, #1858. Supersedes the throwing-precondition bullet and the #1805 alternative of [ADR-0060](0060-lambda-parameter-lists-and-block-bodies.md).

## Context

A function could write `check n > 0 rejects E.Invalid` without a `rejects` clause. The language reference called this a throwing precondition: the check threw, and no caller declared it. A caller that promised success could then reject. In #1805 a `verify` row of the caller reported an unexpected rejection, a `rejects` row of the caller was TRULIC2007, and a `forall` claim of the caller passed over the same input. A direct call and a call in a lambda had the same gap. ADR-0060 kept the convention because the rule belongs to all callers or none.

## Decision

- Each `check … rejects` of a function names a rejection that the function's `rejects` clause carries. A check without a clause is TRULIC3004 at its head, as a clause-free `reject` is, and the help names the clause to declare.
- A caller handles the rejection with a `match` or declares it, under the call rule that every other rejection follows. A call in a lambda body handles it in place: a callback has no channel to carry a rejection (TRULIC2139, ADR-0060).
- An extern's check stays on the channel that its `Result<T, E>` declares.
- A restriction that belongs to the input's domain can be a constrained alias on the parameter. The caller then builds a valid value, and the function needs no check.
- Alias and record construction keep their own rules ([ADR-0041](0041-a-landing-is-a-call-that-can-reject.md), [ADR-0042](0042-an-unproven-landing-does-not-build.md)): a landing rejects on a clause that carries its rejection, and elsewhere it must be proven not to fail.

## Constraints

- Every rejection that reaches a caller is in a declared channel. The host sees it in the generated `Result`, the proof tiers read it as a path with no value, and the docs list it.
- A callback runs inside an intrinsic and has no channel for a rejection (ADR-0060).

## Alternatives considered

- **Keep the throwing precondition.** A caller promises success and can still reject, and the proof of a caller's claim then assumes a check that the caller never states.
- **Infer the clause from the checks.** The signature would no longer show the closed set, and a new check would change the host type with no edit to the signature.
- **Let the caller assume the callee's checks.** The caller would need a precondition language for its own inputs, and the run would still throw on a host call.

## Consequences

- Each clause-free function check is a compile error. Its help names the clause; the corpus and the docs moved in the same change.
- The generated method of a migrated function returns `Result<T, E>` in place of `T`.
- A `check` condition cannot call a function that now declares a rejection (TRULIC2141). Such a call moves into the body, where its result is tested.
- The runtime no longer carries a thrown check rejection to a `rejects` row. Such a row reads the returned error, as for every other function.
