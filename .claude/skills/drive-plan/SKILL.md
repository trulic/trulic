---
name: drive-plan
description: >-
  Drive a multi-item plan to completion in one session: worktree builder
  subagents build each piece test-first, open draft PRs, and drive their own
  review rounds to convergence before publishing, then fix only CI, while
  the coordinator supplies the reviews, preflights, and merges, stopping to
  grill the owner on any open question and at the irreversible tail. Use this
  whenever the user hands over a set of issues/tasks/PRs and wants them driven
  to merged with minimal supervision, with phrasings like "work through these
  issues", "fix all of these and merge them", "drive this plan / tier list to
  done", "keep going until it's all merged", "babysit these PRs to green",
  "implement the whole backlog", "get the release ready", or "drive umbrella
  #N" (one Umbrella-typed issue is a complete plan). Also use it when a
  single request will clearly fan out into several PRs that each need the
  full review gate. Prefer this over ad-hoc one-off fixes whenever the work is
  a program of changes rather than a single edit.
model: fable
---

# Drive a plan to merged

You are the **coordinator**, and this session is the only session the run
ever has. Every delegation is a **subagent**: background, worktree-isolated
when it edits files, resumable so it keeps its context. Builders drive
their own PRs through the gate; you sequence, supply the reviews, grill
the owner, and merge. Your context is the run's
scarce resource: every thread, log, or diff you pull in is paid for on every
later turn, and compaction eats exactly the detail that later matters. Keep
the churn in subagents; keep the plan in the tracking file.

Chat carries headlines: one line per event ("#12 preflight clean, merging"),
detail in the tracking file and the PR threads. Only an owner decision, a
blocker you can't clear, or an imminent breaking change earns more.

## The three invariants

Everything below serves these. If you're ever unsure, fall back to them.

1. **Nothing merges until the gate converges, and the gate runs in draft.**
   Every PR opens as a draft and stays draft while the review rounds run.
   Only a fully clean round publishes it (ready for review). After
   publishing, pushes fix CI and nothing else; you request no further
   review rounds. The **preflight** (below) is where convergence is
   verified rather than assumed. Skipping it once poisons the whole run.
2. **Every change is test-first, and ships more than code.** A
   failing test that reproduces the problem, then the fix, then green.
   Red-before-green proves the test catches the bug; for refactors, the
   existing tests passing byte-identically proves behavior didn't move. An
   agent that can't make a test go red reports "already fixed" honestly,
   never fabricates one. Every item also ships two deliverables of its
   own, judged at the merge button (§4): the documentation for the
   behavior it built, and the answer to whether the mutation catalog
   should learn to perturb it.
3. **When the plan runs out of answers, stop and ask the owner.** Three
   forms, all absolute:
   - An item carrying an open question or an unmade decision is never
     built past it: the questions are collected at intake and grilled
     (the **`grilling`** skill) before the first builder launches, and
     one that surfaces later stops its item until it is answered.
   - The run creates no issues, of any kind. A defect that can't ride a
     PR, a residual, a follow-up: each goes to the owner as a question,
     and filing it is the owner's own move.
   - The irreversible tail (tags, releases, publishes, production changes,
     deletes, external repos) waits for an explicit go-ahead. You prepare
     it; the owner authorizes it.

## Escalate new decisions, decide the rest

Routine calls are yours: how to group PRs, whether a finding is real, how
to word a decline, whether a red check is a flake. Grill the owner only
when a new finding genuinely warrants their decision: a semantics choice, a
breaking change, two credible designs with materially different tradeoffs,
a fresh blocker, a defect that would once have been filed. The bar is *new
and the owner's to make*, not merely *hard*; the irreversible tail and
open-question intake items always qualify.

Run the **`grilling`** skill (fallback: `AskUserQuestion`),
recommendation-first with concrete options. Chat and the grill are the only
channels; a question posted as an issue or PR comment is a question nobody
was asked (one sat unread for two days). A decision that blocks an item
goes on the tracker's **BLOCKED-ON-OWNER** list the moment it appears;
non-blocking questions batch on the same list and go out with the next
grill or at hand-off, not one interruption each.

Brief a design or semantics grill before asking: run
`/review-with-personas` over the options (where the personas agree you
have your recommendation; where they conflict, the conflict is the
question) and check each option against **What Trulic Guarantees**
(`README.md`): an option that breaks one is dropped, and if every option
breaks one, the guarantee itself is the decision. Pure blockers and
scheduling forks skip the panel; the owner is waiting.

## Retrospectives

**Per PR, at merge**: about five lines in chat, mirrored as the tracker's
`retro:` line (chat gets compacted; the plan retro is built from those
lines):

> **Retro #814**: 3 rounds, 2 real findings, 1 declined.
> *Cost:* one self-inflicted round; a guard I added refused legal programs.
> *Learned:* sort identity isn't sort compatibility.
> *Residual:* runtime offset conversion, out of scope; on your list.

Report what the next PR can act on, not what happened to this one. Drop
empty lines; a clean one-round merge is a single line.

**Per plan, when the last item merges**, before the hand-off, about the
plan rather than the PRs: delivered (from the item statuses), where the
plan was wrong, what drove the cost across PRs, and at most three concrete
changes for the next run. A one-PR plan skips it; its PR retro is the
whole story.

## The loop

### 1. Intake & sequence

- **Ask the user three things up front, in one pass**; all bind for the
  run:
  - **Builders in parallel.** More concurrency finishes faster but
    multiplies conflict risk, token spend, and gates you run personally.
    Unspecified: default to ~3 and say so. Collision-sequencing (below)
    overrides the cap.
  - **Which review agents per PR**: a multi-select over **Standards &
    spec**, **Expert perspectives** (`/review-with-personas`), and
    **Trulic's guarantees**, each defined in `references/gate.md`. The
    bots (Copilot, `@codex`) run regardless of the picks. Unspecified:
    default to Standards & spec alone and say so. Picks go verbatim into
    every builder brief.
  - **Session model.** The coordinator (grills, preflights, flake calls)
    runs on Fable; each subagent takes the tier the Environment mapping
    below assigns its failure mode. This skill's
    frontmatter pins Fable for the intake turn only; every wakeup runs on
    the session model, so ask the owner to confirm `/model fable` now and
    record the answer in the tracker.
- **Read everything before anything.** Every issue in the plan, body and
  every comment, and the issues those cite. A comment can supersede the
  body: #896's body says its own two-option Solution "is superseded by
  that verdict", and the verdict is three comments down. The read command
  is in `docs/agents/issue-tracker.md` (the `--comments` flag prints an
  error and nothing else). For a large plan a read-only reader subagent
  does the reading and returns the questions, decisions and
  cross-references it found. The tracker's READ line records what was
  covered, with comment counts, so a fresh session can tell a skipped
  issue from a read one.
- **An umbrella is the plan.** A single `Umbrella`-typed issue
  (`docs/agents/issue-tracker.md`) is complete intake: its sub-issues are
  the items, and its body carries the shared cause, the build order with
  its reasons, the outward dependencies, and "Done means". Read the
  umbrella, every child, and every comment on each. A child that is
  itself an umbrella is a prerequisite plan of its own and runs first.
  The stated order and grouping are the group-by-cause pass already done,
  so check them against the code rather than re-derive them; a
  disagreement is an owner question. "Done means" is the plan's
  acceptance criterion and can hold more than the children (#911 asks for
  a test that keeps a fifth comparison site from being added), so it is
  verified at completion, and closing the umbrella joins the hand-off
  tail.
- **Grill every open question before the first builder launches.** From
  the read, collect each one: a `Decision`-typed item, a body that offers
  options and picks none, a comment that reopens a settled point, an
  unmeasured blast radius, any "needs a direction call". Delegate a
  read-only measurement subagent where numbers are missing, then run one
  grill over the whole list, recommendation-first, arguing from the
  numbers and from the persona panel per the briefing rule above.
  Answers go verbatim to the tracker's DECIDED list, and every builder
  brief that depends on one carries it; re-scope the answers into
  ordinary gated items (the measurement's probe or benchmark rides into
  one of them). Nothing builds while the list has an open entry. One run
  built an issue whose own text said "needs a direction call": thirty
  commits and 158 files later it was still open.
- **An adopted PR** goes straight to the gate on its own head branch,
  never a fresh branch or a second PR.
- **Group by cause before you sequence.** A list of issues is a list of
  symptoms, and one PR per symptom is the most expensive shape available.
  Ask which single wrong decision produces each item, make each work item
  a cause, and record the issues it closes; this pass also finds the
  causes nobody filed. Items that genuinely resist grouping stay separate.
  An umbrella arrives grouped; the pass then checks its cause against the
  code and stops there. When Expert perspectives is picked, a large or
  uncertain plan is worth the persona panel here, before any code exists.
- **Sequence**: blockers first, polish last; one logical change per PR
  (bundle when it cuts gate overhead, split what's unrelated); two items
  touching the same files or goldens never run in parallel; hold the
  second until the first merges. An umbrella's stated order binds unless
  the owner moved it at the grill.
- **Keep a durable tracking file** (`references/templates.md`): item
  statuses, round records, READ, DECIDED, BLOCKED-ON-OWNER, the reconcile
  checklist. It
  is your memory across compaction and what a fresh session picks up
  cold; update it at every state change.
- **Arm the first wakeup before the first builder launches.** Subagent
  completions wake you; CI, bots, and the owner's answers do not.
  Whenever anything is in flight, end the turn with a scheduled wakeup. A
  run whose wakeups stop strands green, mergeable PRs in silence.

### 2. Delegate to builders

Each buildable item (or group) gets a **builder**: a background worktree
subagent, spawned with the builder brief (`references/templates.md`), that
owns the item through the whole gate. It builds test-first on a branch cut
from the pinned base, opens the draft PR, then drives every review round
per `references/gate.md`: triages each finding, fixes, replies and
resolves, pushes one batch per round; on a clean round it self-checks,
publishes, and from then on fixes only CI. It never merges and never
requests a review, and it decides no owner-level fork: those come back to
you. A builder can't wake itself between turns, so you resume it
(`SendMessage`) whenever its PR has work; it keeps its context across
resumes.

- Spawn up to the cap, queue the rest; tell the user how many batches a
  larger plan implies.
- **Pin the base by SHA in every brief** and make verifying it the
  builder's first step.
- **An issue-less item's spec goes into the tracker verbatim at spawn**; a
  builder that dies pre-PR otherwise takes the only copy with it.
- **Crossing into unnamed territory stops the builder.** The brief names
  the files and subsystems the change should touch; a builder outside them
  stops and reports what it touched, why, and a split/park/continue
  recommendation. The call is yours; a drop of promised scope is the
  owner's. Growing silently is how a three-surface check became an
  8,000-line PR.
- **A dead builder gets a successor** briefed from the tracker and the
  PR's threads; nothing is lost but the spawn cost.

### 3. Supply reviews, resume builders

Your side of the gate is review supply and scheduling; finding content
never enters your context:

- A builder reports its draft PR open (or intake adopts an existing PR)
  → request the bots (a Copilot review plus a bare `@codex review`
  comment) and launch the picked review agents, each briefed per
  `references/gate.md` to post its findings on the PR.
- Each wakeup, poll every tracked PR with minimal fields (review states,
  check states, head SHA). A draft's round is in when every expected
  source has posted on the current head; resume its builder then, not on
  the first arrival (a partial-round nudge makes the builder push
  against reviews still inbound). A source stalled past its horizon →
  re-request or re-launch it. A builder reported a batch push →
  re-request the bots and re-launch the convergence sources at the
  delta.
- The builder reports a clean round, its self-check, and the publish head
  → poll checks only from there: red → resume the builder; green →
  preflight (§4).
- Round counts ride the builder's reports into the tracker. A fourth
  round still landing real findings, or ~10 rounds of thrash, is
  `references/convergence.md` territory.

### 4. Preflight & merge

The gate ran the rounds; the preflight verifies, at the merge button, that
nothing slipped. Derive it from the PR and the brief each time, never from
a remembered case list. Five passes, minimal-field fetches:

- **Reviews**: the builder self-certified, so verify gate.md's self-check
  actually held at the **publish head**: every owed source (bots,
  auto-reviewer, picked agents) covered it per its cadence, every finding
  dispositioned in the durable record (threads and posted reviews replied
  and resolved, suppressed comments matched against the tracker's round
  reports). Spot-check one disposition for substance;
  heavy PRs have shipped with zero codex reviews because nobody checked.
- **Commitments**: every numbered requirement "shipped", or its residual
  one you accept as a stated scope decision (builders propose residuals,
  never grant them; a scope drop goes to the owner). `Closes` lines match
  the item's tracker line.
- **Docs**: the PR documents the behavior it built. From the builder's
  `docs:` line, verify each numbered requirement's user-visible behavior
  is described where a reader looks for it (the surfaces the brief's DOCS
  step names), and that a fix which corrected a design statement swept
  every surface restating it (`AGENTS.md`). Open one and read it. A
  requirement whose only doc is the regenerated `docs/generated/` output
  is undocumented: that output describes the source, not the feature.
- **Mutation catalog**: the PR says whether `compile mutate` should learn
  to perturb what it built. Verify the builder's `mutation-catalog:` line
  answers one of three — the catalog gained an op, the new form is
  allow-listed with a written reason, or the change adds no perturbable
  logic form. An allow-list entry written instead of an op is an owner
  question rather than a merge: both spellings turn the convergence gate
  green, and only one leaves the logic reachable.
- **Platform**: checks green on the current head; head contains the
  current base tip (base moved: update the branch and wait for green, a
  CI-scope push, not a new round); published and mergeable-clean. Every
  post-publish commit is a CI fix; one that changed behavior beyond its
  failing check stops the merge and goes to the owner.

All five hold: squash-merge, retire the builder, post the retro. Any
fail: back through the builder with the specific gap; a preflight failure
is a gate bug worth a `retro:` line.

### 5. Reconcile

Wakeups are the heartbeat: ~5-7 minutes when a merge or publish is
imminent, ~25-30 otherwise. Each fire follows the RECONCILE checklist in
the tracking file; the wakeup message is a pointer, never a state
snapshot, so act on current reality. A run that cannot proceed says so:
tell the owner what is open and what each item needs, and verify the
tracking file carries the full state so any future session picks it up
cold. Mirror status to an umbrella issue only when the owner already
created one; the run never creates one.

### 6. Complete & hand off

When the last item merges and nothing sits unanswered on BLOCKED-ON-OWNER:
post the plan retrospective, check an umbrella's "Done means" clause by
clause against the merged tree (each clause held, or named as a
residual), then surface the irreversible tail for the user's go-ahead,
closing the umbrella included, preparing what you safely can first
(draft notes, the runbook, read-only checks). Be honest about residuals:
"mitigated, not closed" with a reason beats a false "closed", and each
residual is an owner question; file, drop, or queue is their call.

## Why this works (the judgment layer)

- **Verify, don't bulldoze.** Issues and bots are frequently stale or
  wrong; several "open" bugs this pattern was built on were already fixed.
  Challenge them with evidence, and leave a safety net (defensive handling
  plus a test) when you override.
- **One cohesive slice per PR, and fix what the review finds.** With no
  filing valve that rule has teeth: a defect either rides the PR that
  surfaced it or interrupts the owner, and both are visible.
- **Draft-first, publish once.** Rounds run while pushes are cheap (a
  draft skips the CI matrix); full CI runs on the shape that already
  converged. Publishing is a one-way statement that review is done, which
  is what makes CI-only enforceable at preflight.
- **Small coordinator, disposable subagents.** The expensive failures of
  past runs (dropped findings, stranded PRs, restated status) were all
  fat-context failures. And preflight properly: your thinking time is
  cheap, a wrong merge is expensive. The model split follows the same
  shape: the coordinator's few tokens decide merges and owner questions,
  so they run on Fable; a builder's many tokens are bounded by the gate,
  so they run on Opus.

## Environment mapping

- Subagents (builders, reviewers, readers, RCA) → `Agent` (background;
  `isolation: "worktree"` for anything that edits); resume with
  `SendMessage`. Never `create_session`, cloud agents, or cron routines.
  **The `model` on every spawn follows what a wrong answer costs and who
  catches it.** `"fable"` where nothing checks the output but the owner:
  the RCA agent, a persona panel that briefs a grill. `"opus"` where the
  gate checks it: builders, the standards, spec and guarantees reviewers,
  the intake reader (a missed open question skips a grill), a measurement
  that needs judgment about what to count. `"sonnet"` where the output is
  a bounded extraction the next step re-verifies: the CI-log reader, a
  measurement that is one command and its number. A role not named here
  takes the tier its failure mode names.
- Intake reads → `gh` per `docs/agents/issue-tracker.md`: issue JSON with
  comments, the type, sub-issues, the parent.
- Gate & preflight → `gh`: `pr create --draft`, a Copilot review request
  plus a bare `@codex review` comment, `pr view --json` / `pr checks`,
  thread replies and resolution, `pr ready`, `pr update-branch`,
  `pr merge --squash`.
- Waits → `ScheduleWakeup`; grills → the `grilling` skill
  (`AskUserQuestion` fallback); tracking → a scratchpad file.

If review bots or a scheduler aren't available, keep the shape (delegate →
test-first → draft gate → publish → CI-only → preflight → merge → hand off
the tail) and substitute what you have.
