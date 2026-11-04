# Review and merge procedure

## Local review rounds

Use the main skill's worker brief for one independent reviewer on the main
skill's reviewer model, unless [council](#extra-review-sources) replaces it. Include the applicable repository rules and builder
validation links. The reviewer checks correctness, requirements, relevant
standards, and affected Trulic guarantees in the same round. Read only their
dependencies and changed code. Expand investigation when a concrete failure
path needs it.

Apply [Choose the smallest complete fix](../SKILL.md#choose-the-smallest-complete-fix)
to added abstractions and configuration. For unnecessary machinery, identify
what can be removed or replaced directly while preserving the requirements.
Resolve this in the existing round; stylistic preferences do not justify
another architecture exercise or review round.

Use one diff command in every round: the pinned base to the builder's head,
including untracked files in scope. Before round 1, run the checks that cover
the change; do not send code that this change breaks. Note missing or failing
checks in the brief. The round-1 brief contains:

```
Review only. Do not edit, commit, push, comment on PRs, or start subagents.
Repo: <abs worktree path> Base: <sha> Head: <sha>
Requirements: <IDs and one line each> Out of scope: <exclusions>
Validation: <validation.md record IDs and results>
Rules: <AGENTS.md sections and guides that apply>
See: git diff <base> [-- <paths>]; git status --short (read untracked).
Read surrounding code. Find bugs, broken callers, requirement gaps, missing
regression tests, and broken Trulic guarantees. Skip style unless it hides a
bug. Hold to the smallest change; flag code, tests, or guards the requirements
do not need.
blocker = a requirement or Trulic guarantee fails, or a required standard is
broken. should = a real bug that callers will hit, in scope. nit = the rest.
Reply:
VERDICT: APPROVE or CHANGES
R1 [blocker|should|nit] <file>:<line> <claim>. Consequence: <...>.
Evidence: <reproduction or missing evidence>. Fix: <suggestion>
```

Use stable IDs across rounds. Each later round gets the round-1 brief, the
ledger (`fixed:`, `disagree:`, `declined:` with evidence), the same base diff,
and the change since the last reviewed SHA. The reviewer marks each old ID
`resolved` or `still open: <reason>` and reviews only open IDs and changed code.

A clean result is valid. The reviewer returns a file with findings and the
verdict to the builder; use the main skill's completion-message format for the
coordinator. Link shared validation records instead of repeating their results.
Do not launch nested review agents.

The builder checks each finding and its severity against the code. Classify a
finding by its consequence, not by the source's headline, the round count, or
the remaining allowance. Rarity, an alternate path, or a small repair cost does not make a
confirmed bug a nit. A required standard can block even when it does not
change runtime behavior.

Keep the ledger in the plan's review file: ID, round, severity, outcome
(`fixed`, `disagree`, `declined`, `open`), evidence, and reviewed SHA. Record
reviewer usage only when the host reports it; never estimate it as reported.

## Extra review sources

The extra review answer in the run modes selects these. The coordinator
launches them; reviewers still start no subagents. Register personas in
`state.md` as a draft-phase source, and record council as the loop's reviewer.

**Personas** is a design review, so it does not converge. Run
`/review-with-personas` once per PR on the round-1 diff, alongside round 1.
It shares that round and adds no round. The coordinator files its
output before the builder starts. A confirmed bug linked to the diff gets the
next ledger ID, a severity, and outcome `open`. A conflict between personas
is not a ledger row: triage it under
[Keep scope stable](../SKILL.md#keep-scope-stable), so a decision the plan
needs goes to the checkpoint and otherwise the current behavior stays. A
preference is declined in one line in the review file. Re-run the panel only
when the PR's shape changes, such as a redo or a re-scope; a split PR gets
its own round-1 panel. A re-run shares the restart's round 1 and adds no
round.

**Council** replaces the single independent reviewer for the local loop. The
Codex delegate is the main skill's reviewer model; the other two are the
latest flagship of two other providers at high effort. Record all three in
`state.md`. Add `SCORE: n/10` after `VERDICT` in the brief. Each round sends
the same brief, merged ledger, and delta to all three delegates. The
coordinator merges their reports, combines duplicates, and assigns the ledger
IDs; delegate IDs are provisional, and later rounds use only the ledger's.
Three delegates on one revision count as one round, and the loop's round,
early-stop, and convergence rules do not change. A delegate whose open findings
are all nits counts as approving. The loop approves when every delegate has
returned and no `blocker` or `should` is open. A finding one delegate raises
and another rejects goes to the builder's triage like any other; the other
delegate's rejection is not a reply under the stuck rule. After the loop approves, the Codex
delegate alone verifies the correction delta, Copilot fixes, and mechanical
follow-through; the score table does not change. Put council's score table in
the PR body above the local-review line, and name `council (<models>)` as that
line's model. If another provider is unreachable, report it, run the loop
with the single reviewer, and record the fallback in `state.md`. If the
reviewer model is unreachable, the main skill's reviewer-model blocker
applies.

## Expected review sources

Keep one source registry in `state.md`: the local review loop and every
required, user-requested, or configured automatic review source. For each source,
record its activation trigger, phase, mandatory status, required approval or
finding disposition, reviewed SHA, and completion evidence. Add a newly discovered
automatic source to the registry and triage its results.

Derive two expected-source lists from that registry. The draft phase includes
the local review loop and sources that can complete before publication. The published
phase includes sources triggered by publication or dependent on full CI. A source
with obligations in both phases appears in both lists with those obligations.
Keep merge-only approvals in the published phase even when early feedback is
available. Record CI and branch requirements separately from review sources.

Include the mandatory Copilot review required and authorized by
[AGENTS.md](../../../../AGENTS.md#pull-requests). Copilot review runs on GitHub
Actions minutes, so request it exactly once: on the draft head that the local
loop approved and that meets the
[local CI gate's advancement conditions](validation.md#local-ci-gate).
Collect its review before the
correction batch. Record the request and reviewed SHA in `state.md`. The local
reviewer verifies the fixes for its findings; do not request Copilot again
unless a mandatory rule requires it.
Add other manual bot requests only when requested or required and authorized.
Request each at its recorded trigger, once on the validated head. Re-request
only when a mandatory rule requires it or an unresolved finding needs that
source's follow-up. Local review can verify a bot finding's fix unless the
repository requires that bot's approval on the final head. Authorization for
Copilot requests and the local-review line does not cover other external
messages.

A completed loop satisfies the local review obligation when its rounds cover
the required diff and findings. Do not post a PR comment per round. Put one line
in the PR body, above the closing references:
`Reviewed locally: <N> rounds with <model> (<effort>). Verdict: <approved | stuck: reason>.`
Count every round of every attempt, and name any restart. Name the effort
only when the host confirms it. Update the line when the
correction batch changes the round count or verdict, in the same push as the
fix. Keep the detailed report and ledger local, and record them in `state.md`.
Do not wait for a GitHub review badge or request another bot round to make the
local review visible. Separate mandatory external approvals remain required.

For each relevant bot response, read new threads, the review body, and suppressed
findings. Track review/comment IDs and reviewed SHAs so subsequent reads retrieve
new material. Empty threads alone do not establish a clean bot result.

Collect required sources and available optional feedback for the current phase
and head before a batch of review fixes, including automatic sources that need
no request. Apply the unavailable-source rule below. Publication does not wait
for the published-phase list.

If a required source cannot start because CI or another prerequisite fails,
repair that diagnosed prerequisite within the existing scope and correction
allowance.
Validate the fix, independently review its delta, and refresh affected evidence.
Then collect the expected sources on the resulting head. Their obligations
remain required before merge; prerequisite repairs do not reset the allowance.

A stalled source gets one status check at its expected completion deadline.
A required source then becomes a named blocker; preserve required approvals.
Record an unavailable optional source and proceed without a waiver. User-
required completion makes a source mandatory even if its default is optional.
Triage findings already received regardless of source availability. Apply the
main skill's monitoring fallback to required sources.

## Repair batches

The builder triages each distinct finding against the code. Combine duplicates.
Apply [Keep scope stable](../SKILL.md#keep-scope-stable) to confirmed bugs,
including pre-existing bugs outside the original issue. Decline false positives
with evidence. A reviewer preference does not become a new feature. A small
nonblocking change still needs validation.

Write each disposition once. Reply and resolve external threads when authorized;
otherwise prepare the replies and identify the pending external action. Keep
local dispositions in the review file. Include suppressed findings in that record.

In the loop, batch each round's fixes into one local commit. After the PR
exists, batch the correction into one push. Use
[Expected review sources](#expected-review-sources) to determine when the
correction can start. Give the reviewer the last reviewed SHA, new head, the
ledger, and test evidence. Recheck changed code and affected behavior, including
dependencies needed to judge it; verify every prior blocker. Apply the main
skill's loop rules in the loop and its correction allowance after it. Use
[mechanical follow-through](../SKILL.md#mechanical-follow-through) to finish an
established metadata or presentation correction without another owner checkpoint
or review round. Verify its exact delta and affected checks as part of the current
finding. Do not reread the whole repository or repeat clean checks without a cause.

A semantic correction may require wider review than its line count suggests.
If that exceeds the agreed review or scope allowance, use the main skill's
checkpoint. Do not constrain the reviewer into missing an introduced regression.

## Before publication

The coordinator verifies the evidence without repeating the code review:

- Every requirement is satisfied; any reduced scope has a decision under the
  checkpoint mode.
- The local loop approved, and its rounds plus the reviewed correction delta
  cover the final head. No `blocker` or `should` is open, and every confirmed
  bug is fixed in this plan.
- The head is rebased on the current `origin/main`, and the
  exact head meets the
  [local CI gate's advancement conditions](validation.md#local-ci-gate).
- Copilot reviewed the approved head, and each of its findings is fixed or
  declined with a written reason.
- Every required draft-phase source completed its obligation for the head,
  with any authorized substitution or waiver recorded in the registry.
  Optional sources have a recorded result or unavailability disposition.
- Required tests, documentation, generated artifacts, extension changes, and
  mutation obligations have local evidence appropriate to the changed behavior.
- PR title, body, and closing references describe the final change and scope.
  The body carries the local-review line and one line that names the proof:
  the reproduction, the regression test, or the gate record.

Publish when those conditions hold and publication is authorized. Activate the
published-phase sources at their recorded triggers, including any that require
CI to finish. Green full CI, merge-only approvals, and merge eligibility are
conditions of the next gate.

## Before merge

Verify that requirements, validation, review coverage, and finding dispositions
still hold on the current head. Every required published-phase source must have
completed its obligation or have an authorized substitution or waiver recorded.
Optional sources follow the unavailable-source rule; all received findings have
dispositions. No confirmed bug is left unfixed; only prepared decision issues
stay open.
Required CI, mandatory approvals, branch rules, and mergeability must hold on
the actual current head and current base.

Fixes after publication use the same correction allowance and go out in one
push. Validate and review changed behavior and refresh any evidence invalidated
by the change. If the base moved, apply the main skill's rebase rule: a behind
branch alone is no reason to push. When a rebase is needed, validate the
integration locally and examine conflict resolutions and changed assumptions as
code changes. Old
approvals or old CI results do not certify changed code. Reapply the main skill's
checkpoint when needed.

Summarize one actionable lesson when the process exceeded its allowance or
needed more than one CI run after publication, or when a bot found a real bug
that the local loop missed. Keep
the plan history in files and return a short result to the owner.
