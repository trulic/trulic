# Local review procedure

## Reviewer brief

For a local reviewer, launch one read-only delegate on the diff against the pinned base with the brief below. A cloud reviewer (Copilot or Codex) reads the PR itself, guided by `docs/agents/review.md` through `AGENTS.md`. Either way, run focused local checks first so you do not review broken code.

```text
Review only. Do not edit, commit, push, comment on PRs, or start subagents.
Repo: <abs path> Base: <sha> Head: <sha>
Request: <concise summary of goal and non-goals>
Checks run: <commands and pass/fail summary>
Rules: docs/agents/review.md; <applicable AGENTS.md sections>
Inspect: git diff <base> and git status --short (read untracked files).

Review the main path first, then edge cases and callers. Follow docs/agents/review.md.
Flag unnecessary code, abstractions, or tests of repository structure/CI as direction.
No findings is a good result.

Severities:
- blocker: fails the request, weakens a Trulic guarantee, or breaks a required standard.
- should: regression (head behaves worse than base on a reachable input).
- nit: minor improvement (max 3; omit nits if there is a blocker).
- pre-existing: base shows the same defect on the same input and the request does not cover it (non-blocking).
- direction: change may be unnecessary, or a clearly smaller approach exists.

Give file:line and a reachable trigger for every finding. Run against base only when a finding looks pre-existing.

Reply:
VERDICT: APPROVE or CHANGES
R1 [blocker|should|nit|pre-existing|direction] <file>:<line> <claim>.
Consequence: <...>
Evidence: <trigger or reproduction>
Fix: <smallest fix>
```

For each later round, pass the same brief plus the previous findings, how each was resolved or declined, and the delta since the last round. A later round confirms the fixes and checks the delta for regressions; unchanged code was already reviewed.

## Extra review sources

[Personas and council](../SKILL.md#personas-and-council) says when each fits.

- **Personas (`/review-with-personas`):** run once as a design review: on the plan when a design choice is open, otherwise alongside round 1. Its personas are meant to disagree, so it runs once rather than in a loop. Fix confirmed in-scope bugs. If personas split on a choice that blocks this PR, bring the conflict and a recommendation to the user; otherwise keep current behavior. Decline pure preferences in one line.
- **Council (`/council`):** replaces the single local reviewer with three strong models from different providers at high effort, using [council's model guidance](../../council/SKILL.md#choose-the-models). Add `SCORE: n/10` after `VERDICT` in the brief. Send all three delegates the same brief each round, merge duplicate findings, and treat a delegate with only nits as approving. Run it in the same rounds as a single reviewer: a round approves when no delegate reports a blocker that the change introduces. Put the council score table in the PR body immediately above the `Reviewed locally:` line, naming `council (<models>)` on that line. After local approval, a single reviewer (not the full council) verifies CI fixes. If fewer than three providers are reachable, report it and fall back to the single reviewer.
