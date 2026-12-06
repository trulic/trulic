---
name: ship-plan
description: Deliver an issue plan or existing PRs through implementation, local review, CI, and merge. Use when the user wants a plan shipped against agreed acceptance criteria, with few GitHub Actions minutes, controlled spending, and no regressions.
---

# Ship a plan

Complete the agreed acceptance criteria with tests, documentation, independent
review, and green CI. Bound the coordination and review work. A spending limit
changes whether work continues; it never makes an unresolved defect safe to
merge.

## Set the contract

Use the user's existing decisions and authorization. State the defaults once
and proceed. Questions follow the [models](#choose-the-models)
and the [run modes](#choose-the-run-modes).

A request to ship covers the [issue status update](#build), necessary branch
pushes, and PR creation and publication. Merge depends on the drive mode.
An implementation-only request ends at local completion unless external work
is also authorized. Respect any narrower user instruction.
Explicit invocation authorizes the local-review line in the PR body required
by the [review procedure](references/review.md). Other review requests and
comments follow the existing messaging authorization; prepare their concrete
content before asking for any missing permission.

GitHub Actions minutes are a budget. Every job except `tracked-artifacts` skips
on a draft, so full CI runs on each push after publication, and each Copilot
review runs on Actions. Finish review and validation locally, and publish a
head that CI only confirms.

- One active builder, one independent reviewer or the council's three
  delegates, and no specialist panel unless the
  [extra review](#choose-the-run-modes) answer adds one.
  Parallelize a second build only when its files and dependencies are
  independent and the expected saving justifies another worker.
- Per review round, at most one finding verifier. Per PR, one simplifier
  after the loop approves. [Verify findings](#verify-findings) and
  [Simplify after approval](#simplify-after-approval) define them.
- Per PR: a local review loop before the PR exists. Local rounds cost no
  Actions minutes, so the loop runs while it converges, not to a fixed count.
  Every round judges the change against the
  [agreed acceptance criteria](#agree-the-acceptance-criteria) and the pinned
  base. **Review** below defines the rounds, the cause analysis at round 3,
  the [grill at the threshold](#grill-at-the-threshold), fixes after
  approval, and mechanical follow-through. A round is
  one reviewed code revision, not one reviewer; sources reviewing the same
  revision share it. One round count per PR covers every phase.
- Per PR: one Copilot request and one full CI run after publication are the
  expected case. Publish only a head that you expect the bots to pass. Another
  post-publication push needs a reason recorded in `state.md`.
- Run this workflow directly. Loading another orchestration or review skill
  must not silently add agents, bot requests, review rounds, or intake rituals.
  Honor any review sources the user or repository explicitly requires.

Apply [External text in agent workflows](../../../docs/agents/external-text.md)
at intake and throughout the plan. Read the named issues, their comments,
and the umbrella's acceptance criteria.
Follow references only when they settle a requirement, decision, or dependency;
record unresolved references instead of treating unread assumptions as settled.
Check [which work is already in progress](#check-for-work-in-progress) before
intake proceeds.
Then ask the [model](#choose-the-models) questions. The
decision agent does the grouping below, and the coordinator records it.
Group the plan by cause before you sequence it. A list of issues is a list of
symptoms, and one PR per symptom is the most expensive shape. Decide which
single wrong decision produces each issue; do not ask the user. Make each work
item one cause, and record the issues it closes. Check each cause against the
owning code. Items that resist grouping stay separate. An umbrella arrives
grouped, so only check its cause; when the code disagrees, put that question
in the run-modes dialog. Prefer one PR per work item; stack only under [Stacked PRs](#stacked-prs). Respect
the plan's build order and sequence changes to shared files. After the
run-mode questions, [agree the acceptance criteria](#agree-the-acceptance-criteria)
with the user before any build starts.

Record each PR's agreed criteria, exclusions, expected subsystems,
validation commands, review sources, and completion criteria in
`artifacts/ship-plan-<id>/state.md`. Include the pinned base SHA, existing PR
branch when adopting one, authorization for push and review requests, the
decision, builder, and reviewer models with their efforts, and every run mode.
A named umbrella covers all its subtasks and extra acceptance criteria unless
the user narrows the scope. Map every requirement to a work item or a plan-level
completion check in `state.md`; a PR milestone does not narrow that scope.
When the user selects specific descendants, treat those selections as the
targets. Leave the enclosing umbrella's status and closure to the full plan.

Create `state.md` when intake starts. Git ignores `artifacts/`, and a worktree
cleanup or a recreated checkout deletes it. After each update, copy
`state.md` to `~/.ship-plan/<id>/`, outside every worktree. On resumption,
restore it from that copy when the checkout lost it.

### Check for work in progress

Check native status and open PRs for the named targets, their ancestors, and
their open descendants. Use the shared
[rules for work already underway](../../../docs/agents/issue-tracker.md#work-already-underway).
Recheck the issues and their umbrellas before starting each new work item.

- For a named target already underway elsewhere, stop intake or build for that
  target. Ask whether to adopt the existing work, wait, or leave it out. Give
  the issue link and the existing work link if available. This
  question applies in either checkpoint mode. Work already recorded as this
  plan's own, or covered by a PR the user explicitly asks to adopt, can proceed.
- If the named target is an umbrella, exclude descendants already underway
  elsewhere from builder assignments. An excluded nested umbrella keeps its
  subtree out of the build. Record the exclusions in `state.md` and report
  them at handoff. Continue with eligible work in plan order. Keep dependencies
  and the umbrella's "Done means" checks in scope, and close the umbrella only
  once those checks hold.

### Choose the models

After reading the named issues and before grouping them, ask two questions in
one dialog with the host's question tool: which model the decision agent runs,
and which model the builders run. Skip a question when the invoking request
already answers it. Offer the available models in each question:

| Option | Provider | Tier | Model |
| --- | --- | --- | --- |
| **Fable** | Claude | flagship | Fable 5.1 |
| **Astra** | Codex | flagship | `gpt-6-astra` |
| **Opus** | Claude | standard | Opus 5.5 |
| **Sol** | Codex | standard | `gpt-6.1-sol` |
| **Neon** | Antigravity | standard | `gemini-4-neon` |

Opus, Sol, and Neon run at high effort for intake and builds. Fable and Astra
run at medium effort unless the follow-up below raises them. In T3 Code, call
`orchestrator_capabilities` before asking. Search for it with the host's tool
search if it is deferred. Offer models with a route from the current session.
Without that tool, offer only the session's own provider. For Neon, use
provider `antigravity` and set `thought_level` to `high` in `target.options`.
Use the sole available model directly if there is only one.

When the question tool allows at most three options, as Codex's
`request_user_input` does, ask which provider the user wants first if more
than three models are available. Ask which model to use only if that
provider offers more than one. Ask in a second dialog if the tool limits
how many questions one dialog can hold.

When an answer picks Fable or Astra and the task is big, ask a follow-up
before the decision agent starts the intake: medium or high effort, with high
recommended, one question per role that picked a flagship. A task is big when
it is an umbrella, reaches several subsystems, or changes a public contract or
a Trulic soundness guarantee. Otherwise ask nothing more and use medium.

In T3 Code, use `delegate_task` for another provider's model or a separate
worktree. A builder gets its own worktree. Use native subagents for same-provider
work when the harness can provide the selected model and effort.
If a chosen model's route fails later, report it and ask again with the models
that remain; do not substitute one. Record both choices and their efforts in
`state.md`; they hold for the plan and survive resumption.

**Decision model.** The decision agent is a read-only subagent. It does the
judgment work of the plan, and only that:

- the intake: grouping the issues by cause and checking each cause against
  the owning code;
- the draft of the [acceptance criteria](#agree-the-acceptance-criteria);
- the [direction questions](#question-the-direction), before each item and
  whenever new information asks them again;
- each checkpoint's evidence, options, and recommendation; and
- the analysis of [rounds that do not converge](#rounds-that-do-not-converge),
  and the brief for the [grill at the threshold](#grill-at-the-threshold).

It returns its verdict with the evidence. The coordinator records the verdict,
asks the user when the checkpoint mode says so, and acts on the answer. The
choice changes only this agent. The coordinator stays on the user's session
model; never ask the user to switch it, and never start another coordinator.
When the session already runs the chosen model at the chosen effort, the
coordinator may do this work itself. Reuse the decision agent across the plan when the host can resume
it; otherwise start a fresh one with `state.md` and the question.

Recommend the flagship tier when the named issues change a public
contract or a Trulic soundness guarantee, or leave the intended behavior
unsettled. For other work, recommend the standard tier. Prefer the session's
provider at that tier. With no question tool or no answer, use the session
provider's standard model if available. Otherwise use the builder's standard
model recommendation.

**Builder model.** Every builder in the plan runs this model, including a
builder reused for follow-up work and fixes after approval. Recommend Sol when
available, then Neon, then Opus. Recommend that provider's flagship, if
offered, only when the named issues need a subsystem redesign or a change to a
Trulic soundness guarantee. With no question tool or no answer, use the
standard recommendation.

### Choose the run modes

At plan start, before building, ask the run-mode questions in one dialog with the
host's question tool (`AskUserQuestion` in Claude Code, `request_user_input` in
Codex). Skip a question when the invoking request already answers it. Put the
plan, its PRs, and any planned stack in the dialog.

**Checkpoints during build and review:**

- **Ask me:** stop at a checkpoint and ask with the question tool. Put the PR
  link, the blocker, and the options with the recommendation first in the
  question itself. Continue other ready work while the question waits.
- **Decide yourself:** never ask, except to agree or change the acceptance
  criteria. At each checkpoint, take the recommended option, including a
  public-contract change, and record the decision with its reason in
  `state.md`, the PR body, and the final report.

**Drive mode, after the review loop:**

- **Drive to merged:** take each PR through the draft, Copilot, publication,
  CI, and merge. Merge when the merge checks pass.
- **Drive to ready:** do the same work through each PR's merge checks. Never
  merge or enter a merge queue. A ready PR completes that item's delivery stage;
  continue the remaining plan under
  [Coordinate only when something changes](#coordinate-only-when-something-changes).
  Hand off under [Publish and finish](#publish-and-finish).

Both drive modes ask nothing. After a PR's loop approves, that PR's checkpoints
use decide yourself, whatever the checkpoint mode, except the
[grill at the threshold](#grill-at-the-threshold).

**Extra review, a single choice:**

- **Neither:** the single independent reviewer runs the local loop.
- **Personas:** add one `/review-with-personas` design review per PR shape.
- **Council:** `/council` runs the local loop instead of the single reviewer.
- **Both:** personas, and council for the loop.

When the question tool allows at most three options, as Codex's
`request_user_input` does, ask two yes-or-no questions instead: personas,
then council. Ask in a second dialog if the tool limits how many questions
one dialog can hold. Record one mode from the answers: yes and yes is Both,
and no and no is Neither.

[Extra review sources](references/review.md#extra-review-sources) defines how
each one fits the loop and its rounds.

**Coordination, asked only in T3 Code for a plan of two or more PRs:**

- **One thread:** this thread coordinates every PR.
- **A thread per PR:** this thread keeps the plan, and each PR gets its own
  coordinator thread under [Threads per PR](#threads-per-pr).

Recommend a thread per PR for a named umbrella or a plan of three or more PRs,
and one thread otherwise. A long plan fills one thread's context, and a full
context loses state and decisions.

Recommend drive to ready when the plan changes a public contract or a Trulic
soundness guarantee; otherwise recommend drive to merged. Recommend decide
yourself only when the requirements are settled. Recommend personas when the
plan adds or changes a language construct or public contract. Recommend
council when it touches a Trulic soundness guarantee, security, data loss, or
concurrency, and only when this host can reach three providers. Recommend
both when both conditions hold, and neither when neither does. If the host
has no question tool or returns no answer, use ask me, drive to ready,
neither, and one thread, and make each checkpoint a handoff. Record every mode in `state.md`;
they hold for every PR in the plan and survive resumption.

Decide yourself still stops for an explicit user spending limit, an action
outside the authorization, a change to the agreed acceptance criteria, and
dropping a work item without a replacement. Then mark that PR blocked, record the cause and the smallest next step,
continue other items, and ask the user with the question tool, or report it in
the final handoff without one. A blocked PR is not
filed as an issue.

### When GitHub Actions is blocked

Copilot and CI run on GitHub Actions minutes. At intake, check the latest
workflow runs on `main` and on any adopted PR. A job that fails with no steps,
or a Copilot review that reports the budget, shows that the budget blocks
Actions. Then add two questions to the run-mode dialog:

- which reviewer stands in for Copilot. Recommend a strong model from another
  provider at high effort, such as Opus.
- whether a PR can merge on the evidence of the local CI gate while CI cannot
  run. Recommend yes when the gate runs on the final head.

Ask once for the plan, not per PR. When the block starts during the run, ask
then. Record the answers in `state.md`; they hold until the block ends. The
stand-in reviews the approved head before the gate, as
[Expected review sources](references/review.md#expected-review-sources)
defines. Still request Copilot once on each PR's validated head, as
[AGENTS.md](../../../AGENTS.md#pull-requests) requires, and report the block
on the PR.

With a yes, the full local CI gate on the exact merge head stands in for
required CI. No CI runs the rest, so any edit or rebase after the gate reruns
the whole gate on the new head. Jobs that this machine cannot run stay named
gaps in the PR body. On a PR that merges on local evidence, comment which CI
jobs did not run. Never bypass a branch rule.

### Agree the acceptance criteria

The criteria are the plan's goal, and the user owns them. Reviews measure the
change against them and against the pinned base, not against every behavior a
reviewer can construct. Agree them after the run modes and before the first
build.

The decision agent drafts them from the issues, their comments, the umbrella's
"Done means", and the owning code. For each work item:

- **Criteria:** numbered and observable. Each names an input, such as a
  module, a command, or a page, and its expected result, and cites the issue
  text it comes from. A criterion can cover a defect that `main` has; that
  defect is then the work.
- **Main path:** one criterion says that the ordinary input the item serves,
  and programs that do not use the change, behave as intended and as on the
  base. Round 1 and the review before the gate check it first.
- **Non-goals:** nearby behavior that the item leaves as it is, including
  gaps that `main` shares. Name the ones intake already found.
- **Rule boundary:** when the item adds or changes a rule, the forms that the
  rule covers. The change's documentation claims only these forms.

Show the whole draft to the user, then settle it in the
[grilling](../grilling/SKILL.md) format with the question tool: one question
per work item, with keep, change, and delete options and the recommendation
first. Ask in both checkpoint modes. Without a question tool, show the draft
in a message and hand off; no build starts until the user agrees. Record the
agreed text verbatim in
`state.md`. Every builder, reviewer, and verifier brief carries it. The
repository obligations, such as tests, documentation, mutation coverage, and
the local CI gate, apply on top of the criteria.

Rewording a criterion without changing its outcome follows the checkpoint
mode. Any other change needs the user in both modes: adding, widening,
narrowing, or dropping a criterion, or making a non-goal or a residual into
one. A checkpoint option that makes the change's rule cover more forms widens
the criteria. From round 3 on, recommend the narrower option and offer the
wider rule as its own work item.

A split or a re-scope divides the agreed criteria between the new work items.
Any other work item that the run adds needs criteria that the user agrees
before its build.

## Keep scope stable

Complete necessary integration, regression tests, documentation, and required
toolchain changes in the same PR. Prefer a small shared fix to repeated patches.
Required work stays required even when it crosses another file or project.

A confirmed bug has a reproducible violation of a requirement, documented
contract, or existing design invariant. A preference, speculative risk, or
new behavior is not a bug. Honor explicit exclusions and narrower user scope.

Run the same input on the pinned base, and sort each confirmed bug by what
that shows. The pinned base is the commit that the PR's branch starts from.
After each rebase or merge of `main`, pin the new base in `state.md` and
publish a base CLI for it:

- **Introduced:** the head behaves worse than the base on that input. It
  refuses what the base accepted, accepts what the base refused, fails where
  the base worked, or loses or misplaces a diagnostic that the base gave.
  This is a regression. Fix it in this PR, whatever its size, and whether or
  not the diff touches the code where it shows.
- **In the criteria:** an agreed criterion fails, even if the base fails the
  same way. That is the work. Fix it in this PR.
- **Shared with main:** the base shows the same defect, and no criterion
  covers it. It is a residual. Do not fix it in this PR and do not add it to
  the plan, even when the diff touches its code or a stricter rule would
  reach it.

Fix at the owner. Audit the consumers that the change reaches; a consumer
outside the change with the same wrong assumption holds a residual. A small
diff alone does not establish small risk. When the change's documentation
claims more than the code does, narrow the claim to the code and the agreed
rule boundary. Do not extend the code to meet a claim that no criterion makes.

Record each residual in `residuals.md` under the plan's artifacts: the
smallest reproduction, its output on the base and on the head, the base SHA,
and the work item that found it. Save the probe so that the residual meets the
evidence rule for a filed defect in
[AGENTS.md](../../../AGENTS.md#testing-guidelines); the agreed criteria are
what "the request covers" means there. Do not file a residual when you find
it; the handoff files the residuals by cause, under
[File what does not ship](#file-what-does-not-ship). A residual comes into
scope only when the user makes it a criterion or a work item: at a
[grill](#grill-at-the-threshold), at handoff, or on request.

Add each introduced bug and failed criterion to the requirements in
`state.md`, with its evidence, expected behavior, affected owner, and
validation plan. Announce it and proceed; it needs no permission question.
When the cause is not yet understood, investigate it. Large work is not a
reason to defer it: put an independent fix in its own PR in the plan, and
keep dependent fixes in the same PR. Do not file an issue for a regression, a
review finding against the change, a CI failure, or a gap in the change's
tests or documentation. Fix it. A test gap is Trulic behaviour that a
criterion names and no test covers. A missing gate over CI, documentation, or
other tests is not a gap; it is out of scope.

Only an actual decision leaves the plan unresolved. A decision is a choice that
the code, the issues, and the documentation do not settle: the intended
behavior is uncertain, or valid designs or public contracts compete. Reaching
a round count or a large repair is not a decision.

- A decision that the plan needs goes to a checkpoint. Present the evidence,
  the options, and the recommendation; the checkpoint mode decides whether to
  ask or to take the recommendation. A new feature, a public-contract change,
  a subsystem redesign, and an exhausted explicit user budget also go to a
  checkpoint.
- A decision that the plan does not need keeps the current behavior. Prepare
  it under the plan's artifacts as one section of the plan's `Decision`
  issue, with the evidence, the options, the recommendation, and the source
  SHA. The handoff files that issue under
  [File what does not ship](#file-what-does-not-ship).

Investigate a suspicion until it is confirmed and fixed, or refuted with
evidence. Preferences do not become required fixes, and they are not filed.

Keep `state.md` current: each admitted fix with its owner PR and acceptance
criteria, and each open decision with its checkpoint or prepared issue.
`deferred.md` lists only the prepared decisions; `residuals.md` lists the
residuals.

## Question the direction

A plan and its solutions are hypotheses, not commitments. Code is cheap to
write, so a fresh branch or a closed PR costs little. A wrong direction merged
costs more. Work already done is never a reason to continue.

Before you build a work item, write one line each in `state.md`:

- **Problem:** the observable behavior that is wrong or missing, and who hits it.
- **Cost of not doing it.**
- **Cheapest direction:** the smallest way to solve it, including a
  documentation change, an existing feature, or no change.

If nothing hits the problem, or an existing feature already solves it, do not
build. Send the item to the checkpoint with a recommendation to close or
narrow it.

Ask the question again when the work gives new information:

- the cause is not where the plan put it;
- the diff reaches subsystems that `state.md` did not expect, or grows to
  about twice its expected size;
- a reviewer, verifier, simplifier, or Copilot shows a clearly smaller or
  better-fitting approach, or questions whether the change is needed;
- a test or prototype shows that a requirement conflicts with a documented
  contract or a Trulic guarantee; or
- a change on `main`, or the user, changes the premise.

Then stop new fixes on that item and compare the current approach with the
alternatives, including no change. Judge each by the cost and risk that
remain from here, not by the work done. Act on the result:

- **Same requirements, another approach:** the coordinator takes the
  decision agent's recommendation, with no question to the user. Reshape
  in place or redo from a fresh branch, and record the reason in `state.md`.
  A redo starts at round 1 and uses the PR's one restart without the user, as
  [Grill at the threshold](#grill-at-the-threshold) defines.
- **The requirements change, or the item leaves the plan:** go to the
  checkpoint with the evidence, the options (narrow and close among them), and
  the recommendation. A published PR can close too; close it with one line
  that gives the reason and links any replacement.
- **The direction holds:** record one line that says why, and continue.

A solution can change freely within the agreed requirements. The goal is the
user's: dropping an item, or changing what it must achieve, needs the
checkpoint.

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

Write the logic a change adds or rewrites in Trulic whenever Trulic can express
it, not in the implementation language. Pure decision logic, such as mappings,
decision tables, precedence folds, and classification rules, goes in a
`.trulic` module behind a thin adapter, as
[Dogfooding](../../../docs/agents/compiler.md#dogfooding) defines. Scanning
loops, hot paths, I/O, and logic that Trulic cannot yet express stay in the
implementation language; record that reason in the PR description. A shorter
diff in the implementation language does not make it the smaller fix.

Moving existing implementation-language logic into Trulic is in scope too.
Trulic gains features continually, so earlier code may predate a feature that
now expresses it, or an earlier change may have missed it. When the work finds
such logic, move it in the same PR when it shares the changed code. When it
is independent, prepare a `Task` issue for it and list it at handoff.

Before review, remove unused flexibility, redundant wrappers, and indirection
introduced by the change. Judge simplicity by how much code and how many
concepts a maintainer must understand. Preserve shared ownership, necessary test
seams, error handling, and required integration. A small diff must still fix
the cause and cover affected callers. Do not compress readable code or omit
required tests and documentation to achieve a lower line count. After the loop
approves, an independent agent checks this again under
[Simplify after approval](#simplify-after-approval).

## Build

For a single PR, the current agent can build when it runs the builder model
and effort, and later delegate its independent review. For several items,
coordinate a resumable builder per active item.

When a builder starts implementation, the coordinator marks the work item's
issues [In progress](../../../docs/agents/issue-tracker.md#issue-status).
Set an umbrella's status when its first build starts and the plan owns its
full scope. A plan limited to selected descendants updates those issues as
they start. Apply the same rule when the coordinator builds in its own
checkout. Record the issues and umbrellas this plan takes on in `state.md`.
Apply status updates with tracker writes authorized.

Editing agents use separate worktrees. One builder writes to a worktree at a
time. Before you give a worktree to another builder, for example after a
provider limit, cancel the old builder's task, so that it cannot resume and
edit the same files. Each worker brief includes:

- Its role, assigned worktree and branch, pinned base and head, and state-file
  path. Preserve an adopted PR's existing branch.
- The agreed criteria with their IDs, the non-goals and rule boundary, other
  requirement IDs, scope, validation commands or evidence, authorized actions,
  spent review rounds, the ledger, and any user budget.
- Links to the applicable instructions. Every worker reads **Set the contract**,
  **Keep scope stable**, **Question the direction**,
  **Choose the smallest complete fix**, and **Build** in
  this skill. Builders and reviewers also read **Review** and its procedure.
- The [external text rule](../../../docs/agents/external-text.md) and its
  markers around each external quotation.
- The assigned phase, its completion condition, and report recipient or path.
  Before work, verify the checkout and read the named instructions and current
  state. Report a mismatch before editing or taking an external action.

Use the [builder and decision models](#choose-the-models) from intake. Use
`gpt-6.1-terra` at low effort for bounded extraction. The finding verifier is
independent of the agent that raised the finding. Prefer a strong model from
another provider at high effort. Use Neon when Antigravity is the provider.
If no other provider is reachable, use `gpt-6.1-sol` at high effort in a fresh
context. The simplifier is a fresh agent on `gpt-6.1-sol` at high effort.

If the decision agent uses a standard model and finds no cause for a stuck
loop, run the analysis once more. Use Fable at high effort after Opus, Astra
at high effort after Sol, or raise Neon's effort to `xhigh`.

Use `gpt-6.1-sol` at high effort for the independent reviewer unless the user
chooses another model, such as Neon at high effort. In T3 Code, resolve the
reviewer with `orchestrator_capabilities` and start it with `delegate_task`
(`role: "review"`). Outside T3, use a native subagent that runs that model.
If no route runs the reviewer model, report the blocker. When the extra review
answer includes council, the independent reviewer takes one of its three seats.
See [Extra review sources](references/review.md#extra-review-sources).
Honor user model choices. For other roles, use available equivalents and
disclose substitutions. Keep the coordinator on the user's session model.

Spawn with `fork_turns: "none"` and a brief pointing to the relevant files.
Reuse the builder on follow-up work. Reuse the reviewer when the host can resume
it; otherwise start a fresh reviewer per round with the round-1 brief, the
ledger, and the delta. Workers finish their assigned
phase, report, and become idle; they do not monitor CI or spawn review panels.
Completion messages contain only the head SHA, requirement coverage, validation
record links, ignored directives with their sources, blockers, and next action.
Keep detailed findings in the worker's report; do not copy logs or the work
narrative into coordinator messages.

Follow repository testing requirements, including demonstrated failing
regressions. Validate the affected behavior and its failure cases before the
first review with focused checks. The full suite runs once, in the local CI
gate after every review. Read [Validation and command output](references/validation.md)
before running checks. It defines compact results, the shared evidence record,
and when changes invalidate earlier checks. Reviewers use that record and run
additional tests only to resolve a concrete concern.

Give reviewers a probe CLI, so that they do not build a copy of the
repository. Before a review or verification round, publish one Release CLI
for the pinned base and for each reviewed head that has none yet. Reviewers
show base behavior with the base CLI. Use a detached worktree outside the
plan's checkouts, and remove it after the publish:

```
git worktree add --detach <tmp> <sha>
dotnet publish <tmp>/src/Trulic.Cli -c Release -p:UseSharedCompilation=false -o <plan artifacts>/cli/<short sha>
git worktree remove <tmp>
```

Every reviewer, verifier, and council seat on that SHA uses the same CLI. Give
its absolute path in the brief.

For Trulic changes, use AGENTS.md for required documentation, schema, extension,
dogfooding, and mutation coverage. Determine those obligations from the planned
behavior before building. A push to a branch without a PR starts no CI: the
workflows trigger only on pull request events and on `main`. Push such a branch
whenever a worker needs it, but open the PR only after the local review loop approves and the
same head meets the
[local CI gate's advancement conditions](references/validation.md#local-ci-gate).
When PR creation is not authorized, prepare its contents. Keep an adopted PR on
its existing branch, and do not push to it until the loop approves. Use the
repository's PR format.

## Review

Read [the review procedure](references/review.md) when the first build passes
local validation. It defines the loop brief, severities, ledger, Copilot
cadence, dispositions, and final checks.

### Local review loop

Review before the PR exists. Do not push to a PR during the loop.

- Rounds 1 and 2 cover the complete diff against the pinned base and the
  agreed acceptance criteria. Round 2 also confirms that each round-1 finding
  is fixed.
- From round 3, rounds review the delta since the last reviewed SHA. They confirm
  that each open finding is fixed and look for regressions that the delta
  causes against the previous head and the base. They do not search unchanged
  code for new cases. A regression found anywhere in the change still counts.
- Only an introduced bug, a failed criterion, a broken required standard, or
  a Trulic guarantee that the change weakens is a `blocker` or `should`. A bug
  shared with main is a residual under [Keep scope stable](#keep-scope-stable)
  and does not count.
- The loop has no fixed round count. A round converges when it returns fewer
  open `blocker` and `should` findings than the round before, and the last
  fix introduced none of them. Count findings after triage: a finding
  declined, moved to another work item, or recorded as a residual does not
  count. A finding whose verification was skipped stays open until it is
  fixed. [Rounds that do not converge](#rounds-that-do-not-converge) defines
  the analysis at round 3, and [Grill at the threshold](#grill-at-the-threshold)
  when the fixes stop.
- One round count per PR covers every phase. Each review of a new revision is
  the next round: in the loop, after approval, and a review that stands in
  for Copilot. Simplification checks and mechanical
  follow-through count in the PR body but not toward the thresholds.
- Verify the round's larger findings under [Verify findings](#verify-findings).
  Batch each round's fixes, validate them, then start the next round. Stop
  early when a round returns only nits. Declined nits need no new round.
  Edits qualify for no new round only under
  [Mechanical follow-through](#mechanical-follow-through). Review changes to
  documented behavior or skill instructions as substantive changes.
- The loop ends approved when the reviewer approves the current behavior diff,
  no `blocker` or `should` is open, and the builder has no concern of its own.
- The loop ends stuck when a finding stays disputed after two replies; use
  the checkpoint below. A loop that stops converging ends under
  [Rounds that do not converge](#rounds-that-do-not-converge).

A `direction` finding questions whether the change is needed or proposes a
clearly smaller approach. It goes to the coordinator under
[Question the direction](#question-the-direction), not to the builder, and it
does not count toward convergence.

Fight scope growth in every round. Answer a finding with the smallest fix,
prefer deleting or narrowing code, and decline out-of-scope work in one line.
Do not agree with a finding only to end the loop. Status messages do not count
as rounds.

### Verify findings

A reviewer can be wrong, raise an edge that no caller reaches, or flag code
the change does not touch. Before the builder fixes a larger finding, one
fresh agent tries to refute it. A larger finding is a `blocker` or `should`,
or any finding whose fix adds a code path, a test file, a change in another
project, or a public-contract change. The same rule covers confirmed bugs from
personas and the findings from Copilot.

Skip verification, and record why, when:

- the evidence is an executed reproduction, such as a failing test or command
  output, and the builder reruns it and sees it fail;
- two or more council delegates raise the finding independently; or
- the fix is [mechanical](#mechanical-follow-through).

Send all of the round's remaining larger findings to one verifier with the
[verifier brief](references/review.md#verifier-brief). Give it each claim,
consequence, location, and evidence, but not the reviewer's severity or
suggested fix. The verifier reads only the committed head, so the builder can
fix the other findings while it runs. Act on
each verdict:

- **Confirmed:** the builder fixes it at the verifier's severity, or at the
  reviewer's when the builder shows that one is correct.
- **Unreachable:** the trigger needs input, state, or configuration that no
  caller, requirement, documented contract, or Trulic guarantee admits.
  Decline it; a guard for it is speculative. A rare trigger that a caller can
  reach is confirmed, not unreachable.
- **Pre-existing:** the base shows the same defect for the same input, and no
  agreed criterion covers it. Record it as a residual under
  [Keep scope stable](#keep-scope-stable). A defect that is worse on the head
  than on the base is confirmed, not pre-existing.
- **Out of scope:** a preference, new behavior, or an explicit exclusion.
  Decline it in one line.
- **Refuted:** the claim is false. Decline it with the verifier's evidence.

Record each verdict in the ledger. When the reviewer keeps a declined finding
open with new evidence, verify that evidence once. If the reviewer still holds
it open, it is a dispute under the stuck rule, and the verifier's evidence is
the builder's reply.

### Rounds that do not converge

When round 3 still returns a `blocker` or `should`, the rounds probably
describe one wrong decision from several angles. Hold that round's fixes,
and the coordinator gives the analysis to the decision agent, not the
checkpoint's specialist. Give it the agreed criteria, the ledger, each fix,
and what each fix changed. It answers four questions:

- **The cause:** the single decision, in the diff or in the code under it,
  that produces the findings. It shows the chain to each finding and names the
  findings it does not explain.
- **The prior art:** open and closed issues and PRs with their review
  threads, `docs/adr/`, `CONTEXT.md`, and `docs/language-reference.md` that
  describe this defect or settle the decision. "None found" names the queries
  and paths searched.
- **The classes:** which open findings the last fix introduced, which are
  earlier regressions, which are failed criteria, and which are shared with
  main and move to the residuals.
- **The cost of continuing:** what the next two rounds would buy, and one
  trajectory: keep going, narrow, split, re-scope, redo, or ship the last good
  head.

Act on the verdict:

- **Cause in the diff:** one fix at the cause replaces that round's fixes.
- **Cause under the diff:** fix it in this PR under
  [Keep scope stable](#keep-scope-stable) when it produces a regression or a
  failed criterion. When every finding that it explains is shared with main,
  it is a residual, and those findings close as `residual`. When a criterion
  needs a fix that is independent of this PR, it gets its own PR in the plan,
  and that PR comes first if this one depends on it. A feature-sized cause
  goes to the checkpoint.
- **Already settled:** decline the findings that argue against the settled
  decision without new evidence, with the link. New evidence against it goes
  to the checkpoint.
- **Owner decision:** the code, the issues, and the docs do not settle the
  behavior. It goes to the checkpoint.

Fix the findings that the cause does not explain in the same batch. Record the
verdict in `state.md`. Run the analysis again when a later round returns a
`blocker` or `should` outside what the recorded verdicts cover; scope it to
those findings and give it the earlier verdicts. Check the stop below first;
a round that stops the loop gets no new analysis.

After the first analysis, two rounds in a row that do not converge, or a
`blocker` or `should` at round 6 or any later round, mean that the shape of
the change is wrong.
Stop the fixes and go to [Grill at the threshold](#grill-at-the-threshold).

### Grill at the threshold

The threshold stops the fixes and puts the PR's goal back in front of the
user. The stop above reaches it, in any phase, including a finding that
first arrives after the loop approved. Nothing replaces it: a "final batch"
or a "short close check" after the stop is another round. When the answer is
to continue, the line moves three rounds on: the next `blocker` or `should`
from that round on reaches the threshold again.

The decision agent prepares the brief from the ledger, `state.md`, and the
latest analysis:

- each agreed criterion, met or failed, with its evidence;
- the open findings by class: introduced by the last fix, earlier
  regressions, and failed criteria;
- the residuals that this PR's reviews recorded;
- the last good head: the newest reviewed head where every criterion holds
  and no open `blocker` or `should` in the current ledger reproduces, or
  "none". A later finding that reproduces on that head disqualifies it;
- the diff size against the expected size in `state.md`, and the cost of
  continuing.

It recommends one option:

- **Ship the last good head.** Reset the branch to it, keep the later commits
  on a backup branch, and record the open findings that the base shares as
  residuals. Recommend this when the criteria held at that head and the open
  findings came from later fixes.
- **One narrow round.** Fix the named regressions only, with the smallest
  change, such as a refusal or a local guard, then one review that blocks
  only on regressions.
- **Split** the PR along the seams where the findings cluster, **re-scope** it
  to the slice that converged, or **redo** it from a fresh branch. A re-scope
  makes the rest its own work item in the plan. Each choice starts again at
  round 1, with the round-1 brief plus the analysis verdicts, every open
  finding, and what the last attempt got wrong. The analysis at round 3 and
  the threshold count only the new attempt's rounds. Each PR gets one restart
  without the user, including a redo under
  [Question the direction](#question-the-direction); a second restart needs
  the user in both modes.
- **Amend the criteria** when they ask for something that the code cannot
  deliver cleanly, or when a residual turns out to be required.
- **Continue** for at most three more rounds.

Show the whole brief to the user, then ask in the
[grilling](../grilling/SKILL.md) format with the question tool, one decision at
a time. Ask in ask me mode, also after the PR's loop approves. In decide
yourself mode, take the recommendation and record it, unless it is to
continue, a second restart, a change to the criteria, or removing work from
the plan; those go to the user in both modes.
Record the answer and the last good head in `state.md`.

### Simplify after approval

The loop proves the change is correct, not that it is the smallest. After the
loop approves, and before the rebase and the local CI gate, one fresh agent
tries to make the diff smaller with the
[simplifier brief](references/review.md#simplifier-brief). It works on the
approved head in the PR's worktree, keeps behavior, and puts all its edits in
one commit. It runs the affected checks. "No change" is a valid result.

Skip it, and record why, when the diff has fewer than 40 changed lines outside
tests, documentation, and generated files, or when every edit is
[mechanical](#mechanical-follow-through). Run it once per approved loop. A
split, a re-scope, or a redo gets its own pass.

The existing reviewer then checks only the simplification delta: the same
behavior, every requirement still met, no test of Trulic behavior or guard
weakened. Revert each
simplification that the check flags as a `blocker` or `should`; do not fix it
forward. Ignore nits. Kept edits can depend on reverted ones, so after a
partial revert, run the affected checks and have the reviewer check the
remaining delta once more. If that check flags a `blocker` or `should`, revert
the whole simplification commit. Each check is one more round in the PR-body
count, but neither reopens the loop. A bug
that the simplifier reports is a new finding. It goes through
[Verify findings](#verify-findings) and the builder, and that does reopen the
loop. A different approach that the simplifier proposes goes to
[Question the direction](#question-the-direction).

### Fixes after approval

After the loop approves, a finding from Copilot or its stand-in, a gate or CI
failure that needs a behavior fix, or a defect found later is fixed as the
PR's next round. It needs no owner decision while it fits the agreed criteria,
existing design, authorization, and any user budget. Verify larger findings
under [Verify findings](#verify-findings) first. Record the reason, change,
and validation before editing, then have the reviewer check only the delta.
Batch a round's fixes into one commit, and after publication into one push.
Validate them with the checks they affect, not a second full local gate;
required CI on the published head runs the rest. The round count and the
[grill at the threshold](#grill-at-the-threshold) bound these rounds. A fix
for an infrastructure failure, a mechanical fix, and a clean rebase are not
rounds.

### Mechanical follow-through

A mechanical edit needs no approval and no round, in every phase.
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
as completion of the current finding, without counting a round or requesting
another bot review. A mechanical fix
for a local CI gate failure needs no reviewer; the
[gate rule](references/validation.md#local-ci-gate) says how to check it.
Preserve mandatory review obligations and any explicit user spending limit.

If verification exposes a semantic change, an uncertain result, a failed
mechanism, or broader work, stop treating it as mechanical and use the checkpoint
below. Do not turn successive substantive repairs into mechanical follow-through.

### Checkpoint for further repairs

For a finding still disputed after two replies, present both positions with
evidence and recommend one; the decision settles the finding, and the loop
continues. For a failed repair, an uncertain cause, or design expansion, stop
that PR's repairs and present the exact remaining defect, the evidence, the
rounds spent, and the smallest repair with the validation and review it needs.
Propose investigation for an uncertain cause. Do not defer the defect to a
report. Use at most one specialist for an unresolved question. Get the
decision under the checkpoint mode before restarting; unaffected items can
proceed. Replacing an agent or starting a fresh session preserves the spent
rounds and any user budget. In ask me mode, ask with the question tool so the
thread shows that it waits. In decide yourself mode, and after the PR's loop
approves, take the recommendation instead and record it.

A checkpoint is not permission to waive review or merge defects. Do not chase
successive clean verdicts from every source after every push.

## Coordinate only when something changes

Treat a worker completion or a user status/continue message as a reconciliation
trigger. Consume completed reports, compare their SHAs with the current head,
and take the next authorized action in the same turn unless the user asks only
for information or pauses the work:

- Build complete: start the next local review round, with the personas
  panel when it shares that round.
- Round complete, once every source sharing the round has returned: record
  findings that the base shares and no criterion covers as residuals, and send a
  finding still disputed after two replies to the checkpoint. Start the
  verifier for the larger findings under [Verify findings](#verify-findings).
  Send the other open findings, and then the confirmed ones, to the builder,
  unless [Rounds that do not converge](#rounds-that-do-not-converge) holds
  them for the analysis or the threshold stops the fixes. A direction concern goes to
  [Question the direction](#question-the-direction) first.
- Loop approved: start the simplifier under
  [Simplify after approval](#simplify-after-approval), or record its skip.
- Simplification checked: run any review that stands in for Copilot, such as
  the [stand-in](#when-github-actions-is-blocked) while the Actions budget
  blocks Copilot, and fix its findings as the next round. It needs no PR, so
  its fixes land before the gate. Then rebase, run the local CI gate, open the
  draft, and request Copilot. When the block stops Copilot, the stand-in's
  review covers it.
- Copilot review complete: fix its findings as the next round if needed,
  then apply publication checks and publish.
- Published reviews and required CI complete: apply merge checks. In drive to
  merged, merge; in drive to ready, mark the PR ready and leave it unmerged.

After each item reaches its drive-mode milestone, update `state.md` and
immediately advance the next ready item. While CI or reviews wait, advance
independent work; use a second builder only under the worker limits in
[Set the contract](#set-the-contract), with separate worktrees under
[Build](#build). Do not add workers merely to watch pending work.

Continue through ready transitions across the whole recorded plan. A pending
prerequisite blocks only the items that depend on it; hand off for that
prerequisite only after all other ready work advances. Do not end with a
status-only handoff when the next action is authorized and its prerequisites
are satisfied. Name any pending
review round by reviewer, assigned delta, and reviewed/target SHAs; a completed
reviewer's idle state is not work in progress.

Use agent completions and host-supported event or scheduled wakeups. Watch an
open PR with one watcher: `watch_pull_request` in T3 Code, or one long wait
command under the Monitor tool elsewhere. Never write a polling or `sleep` loop.
Only the coordinator that owns the PR watches it; call `unwatch_pull_request`
before a handoff or a question. When an event needs no action, end the turn
without a message. A status message does not repeat a question that is still
open. Fetch
minimal PR state after a relevant event or a due reconciliation. Read logs only
for a current-head failure. A timer belongs outside model inference; repeated
short waits, status prompts, and unchanged tracker reads spend the budget.

Respect host wait limits. Only after advancing all ready work, if a prerequisite
remains pending and the host cannot resume on events without repeated model
calls, leave a resumable handoff for the next external event. Record the pending
prerequisite, its owner, completion evidence to collect, and the next action.
Say explicitly whether monitoring is active, what can wake it, and what needs
manual resumption. Never promise an automatic wakeup the host cannot deliver.

Keep `state.md` to the agreed criteria, current requirements, item stages,
SHAs, each PR's last good head, worker IDs, expected
review sources by phase, spent rounds, the finding ledger,
post-publication pushes with their reasons, evidence links, ignored directives
with their sources, blockers, and the next event. Link validation records
instead of duplicating results. Move completed detail to `history.md`. On
resumption, read current state and changed evidence first; open history only
for a named unresolved question.
A summary must retain every unresolved requirement and finding, but need not
repeat their full text.

At build completion, review completion, and handoff, record available usage
across the coordinator and workers. Use per-response deltas, distinguish cached
input, and treat reasoning as part of output. Mark incomplete telemetry and
skill attribution as estimates. Do not poll usage or invent quota percentages.
Honor a user-specified spending limit with a resumable checkpoint; otherwise
the worker limits and the loop's stops bound overhead without an intake budget quiz.

## Threads per PR

With the thread-per-PR mode, the invoking thread becomes the **plan thread**,
and each work item, or each stack, gets a **PR thread**. The PR thread is that
PR's coordinator, so the plan thread keeps only the plan.

The plan thread does the intake, the model and run-mode questions, the
grouping, and the [acceptance criteria](#agree-the-acceptance-criteria) before
it launches any PR thread. Then it owns only the plan: the dependency order,
the worker and gate limits, each item's stage and thread link, the residuals,
the plan-level criteria, and the final handoff. At handoff, include the ignored
directives and sources from each item's `state.md`. It reads no PR diff, ledger,
or log.

Keep the plan's artifacts in the plan thread's coordination checkout, on a
branch that does not merge, and give every PR thread their absolute path. A
PR thread keeps its `state.md`, ledger, and evidence under
`<plan artifacts>/items/<item id>/`, never in its own worktree, which is
removed after the merge. It appends its residuals to the plan's
`residuals.md`, and copies its `state.md` to
`~/.ship-plan/<id>/items/<item id>/` after each update.
Restore a missing item `state.md` from its backup before resumption or handoff.

Launch a PR thread when the item's prerequisites have merged, or at once for
an independent item, within the worker limits in
[Set the contract](#set-the-contract). Use `t3_thread_launch` with
`delegatedFrom` set to the plan thread, a worktree from `origin/main` (from
its lower layer for a stack, or on the existing branch for an adopted PR), and
the session's model and modes. Its message
holds:

- `$ship-plan`, its role as the PR thread, and the plan thread's ID and link;
- the item ID, issues, agreed criteria verbatim, non-goals, rule boundary,
  expected subsystems, and dependencies;
- the plan's models, efforts, run modes, and authorization, and its own
  pinned base: the commit its worktree starts from;
- the plan artifacts path and the reporting rules below.

A PR thread skips intake and every question that the plan answered. It runs
**Question the direction**, **Build**, **Review**, and **Publish and finish**
for its PR, and drives it to the drive-mode milestone. It asks the user its
own checkpoints, including the [grill at the threshold](#grill-at-the-threshold),
in its own thread. When it changes the criteria, it tells the plan thread in
the same turn.

The PR threads report to the plan thread with `t3_thread_send`, one short
message each, so that the plan thread wakes on events and never polls:

- the item reached its milestone: the PR, head SHA, and criteria status;
- the item is blocked: the cause and the smallest next step;
- the criteria changed, or a residual needs the user's decision;
- the item needs the local CI gate;
- the item's gate ended: passed, failed, or canceled.

The full local gate loads the whole machine, so the plan grants one gate at a
time. The plan thread answers a gate request when no other gate runs, and
otherwise queues it. It records the holder and the start time in `state.md`.
On a gate-ended message, it clears the holder and grants the next queued
request. A holder can stop before it reports, so on every wake the plan
thread also reads the holder thread's status, not its history. When the
holder is idle, failed, or interrupted and sent no gate-ended message, the
plan frees the gate, grants the next request, and tells the holder to request
the gate again when it resumes. When only a held gate is left and nothing can
wake the plan thread, it says so at handoff.

On each message, the plan thread updates its `state.md`, launches each item
whose prerequisites now hold, and ends its turn. On resumption, it reads each
open PR thread's latest messages, not its history. After the last item, it
checks the plan-level criteria and hands off under
[Publish and finish](#publish-and-finish), with each PR thread's link.

## Publish and finish

Before opening the draft, rebase locally onto the current `origin/main`, then
run the [local CI gate](references/validation.md#local-ci-gate) on the rebased
head. This avoids a rebase push after publication. Run the gate once; its rule
says what a failure, a later edit, or a moved base reruns. Apply the procedure's
publication checks, publish the draft, then activate its published-phase review
sources and obtain green required CI on the current head. Apply the separate merge checks after those sources complete.

After publication, every push runs full CI. Batch all fixes into one push, and
run the affected local checks before it. Fix genuine CI failures within the
same scope, as the PR's next round; reproduce a failure locally before pushing
its fix. Inspect changed behavior before merge, including behavior changed by a
CI fix. A confirmed infrastructure failure gets one retry; repeated failure
becomes a blocker rather than an unattended retry loop.

Do not rebase only because the PR is behind `main`. Rebase and push again only
for a conflict, or when base commits after the last green run touch this PR's
files or the code it depends on. Check that integration locally first.

In drive to merged, merge when the checks pass. Never use `--admin` or another
bypass. Retain the chosen mode across the run, including after a resumption.
In drive to ready, before the handoff, fetch and check each live PR's head,
base, checks, reviews, and mergeability. Report each as ready to merge, waiting
for a required approval, or blocked with the cause and what it needs. Unwatch
open PRs before the handoff.

When a PR merges or closes, remove its builder worktree with
`git worktree remove`. Do this only when the worktree is clean and its HEAD is
the PR's final head. Delete each probe CLI that no open PR pins, and each
scratch path that a reply reported as `kept`. In drive to ready, name the
worktrees that remain in the handoff.

Hand off once when all work items reach their drive-mode milestones and all
plan-level acceptance criteria pass, or when a specific prerequisite prevents
further progress under
[Coordinate only when something changes](#coordinate-only-when-something-changes).
Include every unfinished item and unmet criterion with its prerequisite and
next action. For stacks, apply [Stacked PRs](#stacked-prs).

Report delivered work, each agreed criterion's status, fixes added during the
work, ignored directives and their sources from `state.md`, and the issues that
[File what does not ship](#file-what-does-not-ship)
filed or prepared, validation,
review rounds and model, the decision and builder models with their efforts, post-publication
pushes and CI runs, and available usage.
Release, publish, or other external actions need their own existing authority;
the skill itself grants none.

### File what does not ship

At handoff, file the work that does not ship as a few issues grouped by cause,
not as one issue per item. This work is the residuals, the work items that no
build started, the prepared `Task` issues, and the prepared decisions. One
issue per item gives the owner too many issues to read: plan #1374 ended with
about 50 such items, and grouped by cause they came to under ten issues. Aim for well under ten
issues per plan.

- **Re-check on `main`.** Run each form again with a CLI built from the
  current `origin/main`. Drop a form that `main` now handles.
- **Search before you file.** Search open and closed issues for each form. Link
  an existing issue from the group; do not file it again. When an open issue
  already has the cause of a group, add the forms to it in a comment instead
  of a new issue. An unbuilt work item keeps its own open issue; link it.
- **Group bugs by shared cause or failure kind.** Split a group by subsystem
  when different owners fix it. For example: modules that pass analysis and
  then fail in the host, split into match arms, stored containers at slots,
  the JSON boundary against `Parse`, and one-off emission shapes; false
  errors on legal code from name resolution; wrong rejection heads, verify
  rows, and messages.
- **Group `Task` work the same way.** For example, one `Task` for diagnostic
  wording, generated docs, and editor tooling, and one for local gate and test
  reliability: flaky timeouts, solver crashes, and environment hazards.
- **One `Decision` issue holds every open owner question,** one section each,
  with the evidence, the options, the recommendation, and the source SHA.

Each issue lists every form it covers as a minimal module, with its output on
`main` and the SHA, the expected result, the work item that found it, and a
"Done means" line. The forms are the issue's reproduction; keep the rest of
the issue to one screen. Set the issue type under
[Issue types](../../../docs/agents/issue-tracker.md#issue-types).

Show the groups to the user before you file: each issue's title, type, and
forms, and each link to an existing issue. Ask with the question tool in both
checkpoint modes, and file only on a yes. With no question tool or no answer,
keep the groups under the plan's artifacts, list them in the handoff, and
file nothing.

## Stacked PRs

Stack only when you have to. Every PR costs at least one full CI run and one
Copilot review, and a stack costs one per layer. Put dependent work for one
plan item in one PR. Stack only when one of these holds:

- A lower layer must merge before the upper work can finish, for example
  because another item or the owner needs it in `main` first.
- One PR would be too large to review well, and the split follows a real
  dependency, such as a shared type below its consumers.

Record the reason in `state.md`. Independent items are separate PRs on `main`,
not a stack.

When you stack, use GitHub's native stacked pull requests through the
`gh stack` extension (`gh extension install github/gh-stack`). Do not build a
stack by hand with manual base branches, retargeting, or `git rebase --onto`,
and do not link a stack by hand in the GitHub UI. Exit code 9 means stacks are
not enabled for the repository; report that blocker.

Each layer's PR shows only its own diff against the layer below. CI that runs
for pull requests to `main` runs on every layer, and `main`'s branch rules apply
to every layer. So each published layer costs a full CI run on every push.

- Create layers with `gh stack init` and `gh stack add`. Register only the
  contiguous lower portion ready for submission; keep unfinished upper work
  local and outside that registered stack until its review approves and it
  meets the [local CI gate's advancement conditions](references/validation.md#local-ci-gate).
  Run the local review loop on each layer's own diff. Run the local CI gate
  on each layer's head.
- When every layer in that lower portion has review approval and meets those
  gate conditions, run
  `gh stack submit --auto`, which submits all registered layers as draft PRs.
  Request Copilot once per submitted layer. Do not wait for unfinished upper
  work; use the partial-merge rule below when it needs the lower portion merged.
- After a lower layer changes, run `gh stack rebase --upstack` locally, then one
  `gh stack push`. A clean cascade is a base change, not a new review round,
  and does not re-request Copilot. Review conflict resolutions and changed
  assumptions as code changes.
- Do not run `gh stack sync` or `gh stack rebase` only because `main` moved.
  The main skill's rebase rule applies to the whole stack.
- Publish the layers together when all of them are ready, then merge them with
  one `gh stack merge <top PR> --squash`. The merge is all-or-nothing, so no
  layer is rebased and rerun between merges. Drive to merged covers this
  command. In drive to ready, the stack is ready when every layer is published
  and passes the merge checks; use the whole-plan handoff in
  [Publish and finish](#publish-and-finish).
- Merge a lower part first only when the upper work needs it in `main`, or the
  upper layers cannot be ready in this run. Use `gh stack merge <PR>` for that
  part. Keep any submitted upper layers as drafts and unfinished upper work
  local until its review approves and it meets those gate conditions.
  In drive to ready, the stack
  cannot pass that point without a merge; record the lower part as ready and
  the upper layers as waiting on it. Continue independent items before the
  whole-plan handoff. GitHub rebases them after the merge, and
  their later publication is their one full CI run.
