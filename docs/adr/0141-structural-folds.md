---
status: accepted
date: 2027-01-01
---

# ADR-0141. Let the input bound a structural fold

A price rule can choose the best child offer and then apply a cap
([#2238](https://github.com/trulic/trulic/issues/2238)). A fixed number of
steps misses deeper offers. A host traversal moves part of the rule outside
the examples and mutation checks.

Keep the [ban on recursive calls](0002-unified-verification-runtime.md).
A [structural fold](../language-reference.md#structural-folds) gives the
compiler control of each step. Each child is a proper part of a finite
input. The walk can therefore finish without a depth limit or one call
frame per level. This assumes finite values. A cycle in host data violates
that assumption.

One recursive declaration lets every child have the same result type.
The function supplies that type at the return site. A general expression
would also need a way to specify it without an expected type. A cycle
across declarations would need a rule for each type.

Give each case a value. A rejection inside a child would need a rule for
which failure ends the walk. A decision value lets the parent decide.
Visit all children in declaration order so a change to the order of field
names in a pattern cannot change which failure a caller sees first.

A finite input bounds one run. It gives no common depth for all inputs.
A proof would need to account for every depth. Bounded samples can expose
a counterexample and can never establish that proof.
