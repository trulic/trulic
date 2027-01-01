---
status: accepted
date: 2026-12-30
---

# ADR-0133. Show a limit that Trulic finds apart from what the author requires

A rule can keep a limit that nobody wrote down ([#1845](https://github.com/trulic/trulic/issues/1845)).
A reviewer cannot tell from passing examples that every fee is at most 490, or that nobody requires it.

[Look for these limits](../language-reference.md#6108-discover-limits) on every build and show them below the rule.
Keep each one apart from the claims. If a found limit counted as evidence, the code would certify itself: coverage and mutation results would improve with no decision by an author.
A found limit therefore changes no build verdict, and only an author can turn it into a requirement.
Say in each place that a limit describes the current code and that no input may reach it.

Require a proof and a separate run. A proof alone rests on the encoder, and a sample alone can miss an input.
A disagreement points to a fault in Trulic, so report it and do not save it.

On an ordinary build, ask only about the numbers that the rule returns.
A comparison with an input or with zero gave mostly disproved candidates in this repository, and a reader learns little from them. Keep these in a command that the author starts.
Leave out what a claim or the result type already gives. A repeated limit hides the new one.
[Comparison across revisions](0137-check-a-change-against-an-independent-condition.md) can need the original bound even when the result type implies it.

Give each rule its two questions, and share the project limit across the modules. A large module then cannot hide the others.
Give a candidate a tenth of the solver steps of a claim. All limits in this repository settle within that share, and it bounds the cost of a rule that the solver cannot decide.
Save the answers apart from the answers to claims. A claim can have any name, so a shared store could mix the two.

We assume that the search stays cheap: at most 3% on a cold or edited build, and no repeated check on an unchanged build.
Reopen the default if a project misses that mark. An opt-in search would reach only the authors who already suspect a missing limit.
