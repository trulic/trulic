# Review and merge procedure

## One combined review

Use the main skill's worker brief for one independent reviewer. Include the
applicable repository rules and builder validation links.
The reviewer checks correctness, requirements, relevant standards, and affected
Trulic guarantees in the same pass. Read only their dependencies and changed
code. Expand investigation when a concrete failure path needs it.

Apply [Choose the smallest complete fix](../SKILL.md#choose-the-smallest-complete-fix)
to added abstractions and configuration. For unnecessary machinery, identify
what can be removed or replaced directly while preserving the requirements.
Resolve this in the existing review pass; stylistic preferences do not justify
another architecture exercise or review round.

Each finding names the changed line or causal path, observable consequence,
severity, and reproduction or missing evidence. Separate blocking correctness
or requirement failures from nonblocking preferences. A clean result is valid.
Return a file with findings and a brief verdict to the builder; use the main
skill's completion-message format for the coordinator. Link shared validation
records instead of repeating their results. Do not launch nested review agents.

Use the repository's severity vocabulary. A required standard can block even
when it does not change runtime behavior. Classify a finding by its consequence,
not by the review source's headline or the remaining spending allowance.

## Expected review sources

Keep one source registry in `state.md`: the combined local reviewer and every
required, user-requested, or configured automatic review source. For each source,
record its activation trigger, phase, mandatory status, required approval or
finding disposition, reviewed SHA, and completion evidence. Add a newly discovered
automatic source to the registry and triage its results.

Derive two expected-source lists from that registry. The draft phase includes
the local review and sources that can complete before publication. The published
phase includes sources triggered by publication or dependent on full CI. A source
with obligations in both phases appears in both lists with those obligations.
Keep merge-only approvals in the published phase even when early feedback is
available. Record CI and branch requirements separately from review sources.

Include the mandatory Copilot review required and authorized by
[AGENTS.md](../../../../AGENTS.md#pull-requests), alongside the combined local
review. Request Copilot on the first validated draft head and collect its review
before the repair batch. Record the request and reviewed SHA in `state.md`.
Add other manual bot requests only when requested or required and authorized.
Request each at its recorded trigger,
once on the validated head. Re-request only when a mandatory rule requires it
or an unresolved finding needs that source's follow-up. Local review can verify
a bot finding's fix unless the repository requires that bot's approval on the
final head. Authorization for Copilot requests and local-review summaries does
not cover other external messages.

A completed local review report satisfies that source's obligation when it
covers the required diff and findings. After each local review or recheck,
the coordinator posts a PR comment of two or three sentences with the reviewed
SHA, verdict, key findings, and fix status. Distinguish verified fixes from
pending fixes; state when there are no findings. Keep the detailed report local.
Record the report and comment URL in `state.md`, then advance the phase.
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
repair that diagnosed prerequisite within the existing scope and review allowance.
Validate the fix, independently review its delta, and refresh affected evidence.
Then collect the expected sources on the resulting head. Their obligations
remain required before merge; prerequisite repairs do not reset the allowance.

A stalled source gets one status check at its expected completion deadline.
A required source then becomes a named blocker; preserve required approvals.
Record an unavailable optional source and proceed without a waiver. User-
required completion makes a source mandatory even if its default is optional.
Triage findings already received regardless of source availability. Apply the
main skill's monitoring fallback to required sources.

## One repair batch and focused recheck

The builder triages each distinct finding against the code. Combine duplicates.
Apply [Keep scope stable](../SKILL.md#keep-scope-stable) to confirmed bugs,
including pre-existing bugs outside the original issue. Decline false positives
with evidence. A reviewer preference does not become a new feature. A small
nonblocking change still needs validation.

Write each disposition once. Reply and resolve external threads when authorized;
otherwise prepare the replies and identify the pending external action. Keep
local dispositions in the review file. Include suppressed findings in that record.

Use [Expected review sources](#expected-review-sources) to determine when repairs
can start. Batch fixes into one push. Resume the reviewer with the last reviewed
SHA, new head, prior findings, and test evidence. Recheck changed code and affected behavior, including
dependencies needed to judge it; verify every prior blocker. Apply the main
skill's correction allowance to any subsequent bounded correction. Use
[mechanical follow-through](../SKILL.md#mechanical-follow-through) to finish an
established metadata or presentation correction without another owner checkpoint
or review pass. Verify its exact delta and affected checks as part of the current
finding. Do not reread the whole repository or repeat clean checks without a cause.

A semantic correction may require wider review than its line count suggests.
If that exceeds the agreed review or scope allowance, use the main skill's
checkpoint. Do not constrain the reviewer into missing an introduced regression.

## Before publication

The coordinator verifies the evidence without repeating the code review:

- Every requirement is satisfied; any reduced scope has the owner's decision.
- The independent review covers the final head through the original diff plus
  reviewed deltas. No unresolved correctness or requirement finding blocks this
  PR; independent bugs have dispositions under the main skill's scope rule.
- Every required draft-phase source completed its obligation for the head,
  with any authorized substitution or waiver recorded in the registry.
  Optional sources have a recorded result or unavailability disposition.
- Required tests, documentation, generated artifacts, extension changes, and
  mutation obligations have local evidence appropriate to the changed behavior.
- PR title, body, and closing references describe the final change and scope.

Publish when those conditions hold and publication is authorized. Activate the
published-phase sources at their recorded triggers, including any that require
CI to finish. Green full CI, merge-only approvals, and merge eligibility are
conditions of the next gate.

## Before merge

Verify that requirements, validation, review coverage, and finding dispositions
still hold on the current head. Every required published-phase source must have
completed its obligation or have an authorized substitution or waiver recorded.
Optional sources follow the unavailable-source rule; all received findings have
dispositions. Unfixed bugs follow the main skill's scope and tracking rules.
Required CI, mandatory approvals, branch rules, and mergeability must hold on
the actual current head and current base.

Fixes after publication use the same review-pass count and correction allowance.
Validate and review changed behavior and refresh any evidence invalidated by the
change. If the base moved, follow branch policy and validate the integration;
examine conflict resolutions and changed assumptions as code changes. Old
approvals or old CI results do not certify changed code. Reapply the main skill's
checkpoint when needed.

Summarize one actionable lesson when the process exceeded its allowance. Keep
the plan history in files and return a short result to the owner.
