---
name: council
description: "Review or get feedback from three delegates on strong models from different providers, then fix and re-review in up to three rounds. Trigger this if the user says 'council'."
---

# Council

Adapted from the `council` skill in
[t3dotgg/tstack](https://github.com/t3dotgg/tstack), under the MIT license
in [LICENSE](LICENSE).

Council gets variety from models, not roles. It runs in up to three rounds. For
one-shot design review through repo-specific lenses, use
`/review-with-personas` instead. Its personas are meant to disagree, so never
loop them until they are all satisfied.

Before an audit, address outstanding PR comments, fix known issues, and run
relevant checks. Give council the updated implementation; do not defer known
fixes until reviews return. If the user wants to discard the implementation
and explore new ideas, skip fixes to code being replaced.

## Choose the models

Bring in three delegates to help with the user's request, usually for review
or feedback. Use one strong model from each of three different providers, at
high reasoning effort. If the user's instructions name council members, use
those. Otherwise prefer Claude, Codex, and Antigravity when reachable. Use
the latest flagship for each provider.

In T3 Code, use `orchestrator_capabilities` to resolve the models and their
effort options. Use `delegate_task` to start one delegate per model in parallel.
Elsewhere, use the harness's subagent tools. Report when fewer than three
providers are reachable or a named member is unavailable.

## Run the review

Give each delegate the request and relevant context: for Trulic changes, point
them at `AGENTS.md` and at **What Trulic guarantees** in `README.md`. For
review or feedback, keep their work read-only. Collect their responses and
summarize the useful findings, disagreements, and recommended next steps.

For a code review, ask each delegate for a score out of 10.
Count each full review pass as one round.
A fresh review after fixes starts a new round.

If the work ends in a pull request, put the results in the PR description.
Put this section immediately above the closing references (`Closes`,
`Fixes`, or `Refs`):

```markdown
## Council review

Rounds: 2

| Delegate | Round 1 | Round 2 |
| --- | --- | --- |
| Claude Opus | 7/10 | 9/10 |
| GPT Sol | 8/10 | 10/10 |
| Gemini 4 Neon | 7/10 | 9/10 |
```

If a delegate gives no score, write `no score`. Do not invent one.
If the PR is open, edit the description. Do not post a comment for this.
If there is no PR, put the same results in the final reply only.

Aim to finish in two or three rounds:

- Round 1 reviews the whole change. Each later round gets the previous
  findings, how each was resolved or declined, and the delta. It confirms the
  fixes and checks the delta, because unchanged code was already reviewed.
- Fix the blockers that the change introduces: a wrong result, a crash, or a
  failure of the request. File a pre-existing or adjacent defect as an issue.
  Put minor findings and polish in the PR notes.
- The review is done when a round reports no such blocker, or after round 3.
  If round 3 still finds one, check the approach and bring it to the user with
  a recommendation. Otherwise report what remains and move on.

Inside `/ship-plan`, council is the loop's reviewer, and **Extra review
sources** in
[ship-plan's review procedure](../ship-plan/references/review.md#extra-review-sources)
replaces this skill's model choice, unreachable-provider rule, table
placement, and the paragraph above.

Do not let repeated reviews result in scope creep. It is your job to fight to
keep scope limited.
