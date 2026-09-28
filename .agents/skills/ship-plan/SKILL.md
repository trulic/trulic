---
name: ship-plan
description: Deliver an issue plan or existing PRs through implementation, bounded review, CI, and merge. Use when the user wants a plan shipped with controlled spending and scope growth for confirmed bugs.
---

# Ship a plan

Complete the agreed requirements with tests, documentation, independent review,
and green CI. Bound the coordination and review work. A spending limit changes
whether work continues; it never makes an unresolved defect safe to merge.

## Set the contract

Use the user's existing decisions and authorization. State the defaults once
and proceed; ask only about a missing decision that blocks the work.

A request to ship and merge covers the necessary branch pushes, PR creation,
publication, and merge. An implementation-only request ends at local completion
unless external work is also authorized. Respect any narrower user instruction.
Explicit invocation authorizes the brief local-review PR summaries required
by the [review procedure](references/review.md). Other review requests and
comments follow the existing messaging authorization; prepare their concrete
content before asking for any missing permission.

- One active builder, one combined independent reviewer, and no automatic
  specialist panel. Parallelize a second build only when its files and
  dependencies are independent and the expected saving justifies another worker.
- Per PR: one complete review and, if code changes, one focused recheck.
  Sources reviewing unchanged code share a pass, including after publication;
  the limit counts reviewed code revisions, not reviewer count. **Review** below
  allows one bounded correction and mechanical follow-through, and defines
  when to stop.
- Run this workflow directly. Loading another orchestration or review skill
  must not silently add agents, bot requests, review rounds, or intake rituals.
  Honor any review sources the user or repository explicitly requires.

Read the named issues, their comments, and the umbrella's acceptance criteria.
Follow references only when they settle a requirement, decision, or dependency;
record unresolved references instead of treating unread assumptions as settled.
Check the owning code before grouping related requirements into a PR. Respect
the plan's build order and sequence changes to shared files.

Record each PR's observable requirements, exclusions, expected subsystems,
validation commands, review sources, and completion criteria in
`artifacts/ship-plan-<id>/state.md`. Include the pinned base SHA, existing PR
branch when adopting one, and authorization for push, review requests, and merge.
Preserve an umbrella's extra completion criteria beyond its child issues.

## Keep scope stable

Complete necessary integration, regression tests, documentation, and required
toolchain changes in the same PR. Prefer a small shared fix to repeated patches.
Required work stays required even when it crosses another file or project.

Fix confirmed bugs found during the work, including pre-existing bugs outside
the original issue, when the expected behavior is established, the cause and
repair are understood, and regression coverage is practical. A confirmed bug
has a reproducible violation of a requirement, documented contract, or existing
design invariant. A preference, speculative risk, or new behavior is not a bug.
Honor explicit exclusions and narrower user scope.

Add each admitted bug to the requirements in `state.md`, with its evidence,
expected behavior, affected owner, and validation plan. Announce the scope change
and proceed without a new permission question when the repair is localized and
fits the remaining budget and review allowance. Fix at the owner and audit
consumers of the same wrong assumption. A small diff alone does not establish
small risk. Keep necessary fixes in the same PR; use a separate planned PR for
an independent fix when that makes review clearer, without resetting allowances.

New features, public-contract changes, uncertain intended behavior, subsystem
redesign, materially larger risk or validation work, or an exhausted explicit
user budget requires a checkpoint. An exhausted repair allowance also requires
a checkpoint unless the remaining work qualifies as
[mechanical follow-through](#mechanical-follow-through).
Present the reproduction, consequence, smallest complete repair, and added work;
recommend a bounded scope extension. Do not silently defer a confirmed bug
because it predates the change or lies outside the original file list.

Every unfixed confirmed bug stays visible in `state.md` with its disposition:
a pending scope decision, a planned fix with an owner and acceptance criteria,
or an owner-approved deferral with a reason and durable tracking. Keep admitted
fixes in the active plan until completed or explicitly moved to follow-up.
Use a GitHub issue of type `Bug`, with reproducible evidence and source SHA,
under the repository's defect
and issue-tracker rules. Reuse an existing issue when appropriate. Issue creation
still requires existing authorization; otherwise prepare the issue body and
surface filing as a pending action. `deferred.md` is an index of these decisions
and links, not closure. Suspicions need bounded investigation or an explicit
unconfirmed status. Preferences do not become required fixes.

A bug that blocks a requested requirement or invalidates this PR's validation
blocks completion; filing it does not satisfy the requirement. Independent bugs
may move to an explicit follow-up without blocking an otherwise valid PR.

## Choose the smallest complete fix

Start with a direct change in the code that owns the behavior. When a few lines
and a focused regression test satisfy the requirement, ship that solution.
Reuse existing functions, types, and conventions. Keep unrelated cleanup,
renaming, and formatting outside the diff.

Add an abstraction, interface, service, dependency, configuration option, or
extension point only for a concrete current requirement or caller. State that
need in one sentence in the PR description. Hypothetical future consumers and
generic flexibility do not justify extra machinery. Use a small local helper
when it is sufficient; expand the design only when the direct fix cannot meet
the agreed behavior cleanly.

Before review, remove unused flexibility, redundant wrappers, and indirection
introduced by the change. Judge simplicity by how much code and how many
concepts a maintainer must understand. Preserve shared ownership, necessary test
seams, error handling, and required integration. A small diff must still fix
the cause and cover affected callers. Do not compress readable code or omit
required tests and documentation to achieve a lower line count.

## Build

For a single PR, the current agent can build and later delegate its independent
review. For several items, coordinate a resumable builder per active item.
Editing agents use separate worktrees. Each worker brief includes:

- Its role, assigned worktree and branch, pinned base and head, and state-file
  path. Preserve an adopted PR's existing branch.
- Requirement IDs, scope, validation commands or evidence, authorized actions,
  spent review passes, correction allowance, and any user budget.
- Links to the applicable instructions. Every worker reads **Set the contract**,
  **Keep scope stable**, **Choose the smallest complete fix**, and **Build** in
  this skill. Builders and reviewers also read **Review** and its procedure.
- The assigned phase, its completion condition, and report recipient or path.
  Before work, verify the checkout and read the named instructions and current
  state. Report a mismatch before editing or taking an external action.

Use explicit Codex worker models: `gpt-5.6-sol` at medium effort for builds and
combined reviews, `gpt-5.6-terra` at low effort for bounded extraction. Reserve
`gpt-6-astra` for a named hard decision after cheaper investigation fails.
Honor user model choices; use available equivalents and disclose substitutions.
Recommend Sol for routine coordination, but do not silently change the user's
session model or create another coordinator to imitate a model switch.

Spawn with `fork_turns: "none"` and a brief pointing to the relevant files.
Reuse the builder and reviewer on follow-up work. Workers finish their assigned
phase, report, and become idle; they do not monitor CI or spawn review panels.
Completion messages contain only the head SHA, requirement coverage, validation
record links, blockers, and next action. Keep detailed findings in the worker's
report; do not copy logs or the work narrative into coordinator messages.

Follow repository testing requirements, including demonstrated failing
regressions. Validate the affected behavior and its failure cases before the
first review. Read [Validation and command output](references/validation.md)
before running checks. It defines compact results, the shared evidence record,
and when changes invalidate earlier checks. Reviewers use that record and run
additional tests only to resolve a concrete concern.

For Trulic changes, use AGENTS.md for required documentation, schema, extension,
dogfooding, and mutation coverage. Determine those obligations from the planned
behavior before building. When PR creation is authorized, open a draft after
local validation; otherwise prepare its contents. Keep an adopted PR on its
existing branch. Use the repository's PR format.

## Review

Read [the review procedure](references/review.md) when the first PR is ready.
It defines the combined review, bot cadence, dispositions, and final checks.

The first review covers the complete diff against the pinned base and agreed
requirements. Batch fixes, then use the same reviewer for one recheck of the
delta, affected behavior, and prior findings. The procedure defines one expected
source list per phase and the order for prerequisite repairs and review batches.
Reviews of unchanged code in a later phase stay in the same pass; another
changed head needing review uses another pass, except for mechanical
follow-through below. Status messages do not count as passes.

After the focused recheck, allow one bounded correction batch without another
owner decision when the cause and fix are understood, affected behavior is
localized, and validation is identified. It must fit the agreed scope, existing
design, authorization, and remaining user budget. Record the reason, change,
and validation before editing, then have the same reviewer check the delta.
This allowance also covers an eligible CI fix; it is shared across all phases
and is consumed once, even if its verification fails.

### Mechanical follow-through

Do not ask for another approval solely because a review or correction allowance
is exhausted when the remaining edit is mechanical. This applies in every phase.
The exact intended result must already follow from an approved decision,
accepted finding, or authoritative source, with no unresolved choice or new
investigation. Examples include correcting an issue link, citation, typo, or
formatting, and refreshing an artifact from already reviewed inputs.

The edit must preserve runtime behavior, public contracts, test populations,
assertions, expected outcomes, and the recorded status and diagnostic
classification. Changing
only a baseline's issue attribution to an already established owner qualifies;
changing its expected diagnostic or marking a failing cell clean does not.
A small diff alone does not qualify a change as mechanical.

Batch the remaining mechanical edits, record their source of truth and exact
scope in `state.md`, and apply them without another permission question. Run the
checks affected by the edit. Have the existing reviewer verify the exact delta
as completion of the current finding, without consuming another review pass,
requesting another bot review, or resetting spent allowances. Preserve mandatory
review obligations and any explicit user spending limit.

If verification exposes a semantic change, an uncertain result, a failed
mechanism, or broader work, stop treating it as mechanical and use the checkpoint
below. Do not turn successive substantive repairs into mechanical follow-through.

### Checkpoint for further repairs

After the correction allowance, first apply the mechanical follow-through rule.
For other work, distinguish a known localized correction from a failed repair,
an uncertain cause, or design expansion. Stop that PR's repair loop and
present the exact remaining defect, evidence, spent allowance, and smallest
repair plus validation and review needed. Recommend a bounded extension for a
known fix; propose investigation for an uncertain cause. Do not stop with only
"review budget exhausted" or defer the defect to a report. Use at most one
specialist for an unresolved question. Get the owner's decision on additional
work before restarting; unaffected items can proceed. Splitting, replacing an
agent, or starting a fresh session preserves spent review passes, the correction
allowance, and any user budget. Record an explicit extension with its limit.

The cap is a checkpoint, not permission to waive review or merge defects.
Do not chase successive clean verdicts from every source after every push.

## Coordinate only when something changes

Treat a worker completion or a user status/continue message as a reconciliation
trigger. Consume completed reports, compare their SHAs with the current head,
and take the next authorized action in the same turn unless the user asks only
for information or pauses the work:

- Build complete: collect the expected review sources.
- Review complete: send unresolved findings to the builder within the repair
  allowance or mechanical follow-through rule, or apply publication checks
  and publish.
- Published reviews and required CI complete: apply merge checks and merge.

Continue through ready transitions until the plan is complete or a specific
prerequisite remains pending. Do not end with a status-only handoff when the
next action is authorized and its prerequisites are satisfied. Name any pending
recheck by reviewer, assigned delta, and reviewed/target SHAs; a completed
reviewer's idle state is not work in progress.

Use agent completions and host-supported event or scheduled wakeups. Fetch
minimal PR state after a relevant event or a due reconciliation. Read logs only
for a current-head failure. A timer belongs outside model inference; repeated
short waits, status prompts, and unchanged tracker reads spend the budget.

Respect host wait limits. Only after advancing all ready work, if a prerequisite
remains pending and the host cannot resume on events without repeated model
calls, leave a resumable handoff for the next external event. Record the pending
prerequisite, its owner, completion evidence to collect, and the next action.
Say explicitly whether monitoring is active, what can wake it, and what needs
manual resumption. Never promise an automatic wakeup the host cannot deliver.

Keep `state.md` to current requirements, item stages, SHAs, worker IDs, expected
review sources by phase, spent passes and correction allowance, evidence links,
blockers, and the next event. Link validation records instead of duplicating
results. Move completed detail to `history.md`. On resumption, read current state
and changed evidence first; open history only for a named unresolved question.
A summary must retain every unresolved requirement and finding, but need not
repeat their full text.

At build completion, review completion, and handoff, record available usage
across the coordinator and workers. Use per-response deltas, distinguish cached
input, and treat reasoning as part of output. Mark incomplete telemetry and
skill attribution as estimates. Do not poll usage or invent quota percentages.
Honor a user-specified spending limit with a resumable checkpoint; otherwise
the worker and review limits above bound overhead without an intake budget quiz.

## Publish and finish

Apply the procedure's publication checks, publish the draft, then activate its
published-phase review sources and obtain green required CI on the current head.
Apply the separate merge checks after those sources complete. Fix genuine CI
failures within the same scope and review allowance. Inspect changed behavior
before merge, including behavior changed by a CI fix. A confirmed infrastructure
failure gets one retry; repeated failure becomes a blocker rather than an
unattended retry loop.

Merge when the checks pass and the user's authorization covers merge. Retain
that authorization across the run. Otherwise prepare the concrete merge result
and ask once. Finish the plan against its recorded acceptance criteria and
report delivered work, deferred findings, validation, and available usage.
Release, publish, or other external actions need their own existing authority;
the skill itself grants none.
