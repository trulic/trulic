---
status: accepted
date: 2026-12-21
---

# ADR-0090. Observe rejections before they restrict a claim

An author can show that a price is positive whenever a function returns one.
The same proof can still pass if the function starts to reject a valid order ([#1574](https://github.com/trulic/trulic/issues/1574)).

Keep both questions in the owner's [verification block](../language-reference.md#69-universal-claims-verify--forall).
A value assertion needs each call it reads to return a value. Show those calls with the claim.
A rejection assertion observes the outcome of the subject for every input that reaches it.
If we assumed the subject's checks first, we would exclude the counterexamples to a guarantee of success.
If every value assertion required success, an author would have to repeat those checks in the claim.

This distinction assumes a valid call. The bindings, the filter and the argument types still determine which inputs can reach the subject.
A defect on the path to a rejection still fails the claim, even when the author checks only the error kind.

Keep payload expectations and [rejection witnesses](0010-witness-first-rejection-completeness.md) in concrete examples.
A proof about one error kind cannot show a reader which values the caller receives.
A reason explains why the author chose the claim. It adds no assumption to the proof.
