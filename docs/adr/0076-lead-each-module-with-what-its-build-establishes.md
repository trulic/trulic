---
status: accepted
date: 2026-12-18
---

# ADR-0076. Lead each module with what its build establishes

A price claim can change from a proof to 200 successful samples while the overall state remains `verified`.
A single score could also hide an uncovered outcome behind hundreds of successful examples.

Lead with the author's guarantees and scenarios, including each verdict and reason.
A reader can check the claim before the counts. Keep a build failure visible above both.

Give the [module summary](../language-reference.md#225-what-the-rendered-pages-add) separate results for examples, universal claims, outcomes, mutations and trust.
Keep the verdict of each claim when a build policy rejects it.
For example, a project can reject sampled evidence without turning it into a counterexample.

Distinguish a failed example that took an outcome from an example that never reached it.
Coverage needs to know what ran. The evidence obligation needs to know what passed.
Keep missing, stale and skipped evidence visible ([ADR-0061](0061-evidence-for-documented-examples.md)).

Derive counts from the individual results and link gaps to the declarations that need attention.
Links to every successful example could push the rule off the first screen.
Keep inputs with their rows so the summary cannot disclose a value that the row protects ([ADR-0077](0077-a-protected-decision-protects-the-inputs-of-its-function.md)).

A large number of engine agreements can hide an assertion that had no input (#2038).
Show the domain, limits and result of each [exploration question](../language-reference.md#6101-explore-extra-inputs) separately.
Keep the proof verdict even if a check cannot run. Put engine measurements after the rules so readers can find the policy first. Keep failures and limits visible when the reader closes the details.
Count executions at the rule and checks at each assertion. One observation can answer several assertions.
Retain these counts with a sample so that a repeat build can explain the same evidence.
