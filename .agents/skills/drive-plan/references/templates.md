# Templates

Reusable scaffolds for delegation and tracking. Adapt freely; these are
starting points, not forms to fill in rigidly.

## Builder brief (background worktree subagent, one per item)

```
You are the BUILDER of <ORG>/<REPO> issue #<N> [+ #<M> if grouped] for a
coordinated plan run by the session that spawned you. You own the item
through the whole review gate: build it TEST-FIRST, document what you
build, open a DRAFT PR, then drive every review round per the repo file
`.agents/skills/drive-plan/references/gate.md` (read it before your first
round): triage every finding from every source, suppressed comments
included, fix, reply and resolve, ONE batch push per round. When a full
round is clean, run gate.md's self-check, mark the PR ready for review,
and from then on fix only CI. You NEVER merge or approve, and you never
request or re-request a review; the coordinator requests all reviews and
merges after its own preflight. You cannot watch the PR between turns:
do the work available now, report back, and STOP; the coordinator
resumes you when reviews or CI land. Read the repo's conventions
(`AGENTS.md`, or the environment-specific equivalent) before coding, and issue #<N> in full, body and
EVERY comment (a comment can supersede the body; the read command is in
`docs/agents/issue-tracker.md`), plus every grouped issue (#<M>, …):
confirm and disposition each one, not just the first. <When the item has
a parent:> Its parent is umbrella #<U>; read its body for the order this
item holds and the "Done means" your change contributes to.

Work in <worktree-path, or environment-managed isolated worktree>. Branch
off <base-branch> pinned at <SHA> as `<branch>`. FIRST verify the worktree,
branch, and `git log --oneline -1`. If any differ, report the mismatch and
stop before editing.
Expected scope: <the files, directories, or subsystems this change should
touch. The SCOPE TRIPWIRE below binds to this list.>
Review sources for your PR: Copilot, `@codex`, the auto-reviewer, plus
<picks | "none">, which post their findings as PR reviews.

## The problem
<NUMBER every requirement and sub-bug (P1, P2, …); the report contract
below is keyed to these numbers. Confirm each against the code; some may
already be fixed.>

## Decided at intake
<Every owner answer this item depends on, verbatim, or "none". These
were grilled before you were spawned: build on them, and report a
comment or finding that contradicts one as a FORK, never as a reason to
reopen it yourself.>

## Method (strict)
1. TEST-FIRST: write a failing test that reproduces each behavior BEFORE
   fixing. Pin it by the strongest STATED property the behavior admits
   (round-trip execute / an invariant derived from the output / exact
   diagnostic code+message+location+count), and keep a golden for what no
   property can state; never Contains/existence, and never a golden nobody
   can read. Confirm each is RED before the fix (or report "already fixed"
   with evidence).
2. Fix minimally and correctly. Watch adjacent cases so you don't regress
   them.
3. Full build clean (0 warnings if the repo treats warnings as errors);
   run the relevant suites; regenerate + INSPECT any goldens. A
   user-visible construct or diagnostic you added goes into every surface
   `AGENTS.md` names for it (the doc emitters, the doc-artifact schema,
   the VS Code grammar) before you regenerate `docs/generated/` with its
   own command and commit the diff. `trulic compile` mutates every
   dogfooded `.trulic` declaration you touched. Both gates are dark on a draft
   (gate.md), so this is the only place they run before the flip.
4. DOCS — WRITE THE DOCUMENTATION FOR WHAT YOU BUILT, per numbered
   requirement. A feature's behavior gets described where a reader looks
   for it: `docs/language-reference.md`, the diagnostics and spec
   surfaces, the guides, `CHANGELOG.md`, an ADR when a decision moved. A
   fix corrects every surface that described the wrong behavior, swept by
   claim rather than by phrase (`AGENTS.md`). Name the surface you wrote
   for each requirement; for one that obligates none, say why in one
   line. `docs/generated/` does not discharge this step: it describes the
   source, not the feature, and step 3 already handles it.
5. MUTATION CATALOG — ASK WHETHER THE MUTATION ENGINE SHOULD LEARN TO
   PERTURB WHAT YOU BUILT. The mutation step derives every variant from
   `MutationOp`, a closed union (ADR-0019), so a new operator, rounding
   mode, rejection form or decision-table shape stays invisible to the
   gate until the catalog claims it; `MutationOp`'s own summary names the
   three places a new edit kind registers. Answer one of three: the
   catalog gained an op here, the new form is allow-listed with a written
   reason, or the change adds no perturbable logic form. An allow-list
   entry written instead of an op is a fork you report, not a call you
   make — both spellings turn `MutationConvergenceTests` green, and only
   one keeps the logic reachable. That gate reads node KINDS: a new
   operator spelling on a node the generator already dispatches on is
   declined by the seam in silence, and a new intrinsic, stdlib operation
   or runtime rule is on no axis at all. For both, you are the whole gate.
6. Open the PR as a DRAFT. Clear title; body = the change, per-item
   disposition, test plan, the docs you wrote, the mutation-catalog
   answer, one `Closes #<N>` line per grouped issue;
   never review history; body form per "Pull requests" in `AGENTS.md`
   (Problem, then Solution, in STE100, with `trulic` samples). Inline
   self-review comments on load-bearing decisions. Then report back
   and stop; rounds start when the coordinator resumes you.

## Judgment guardrails
- Challenge stale premises: if an issue or finding conflicts with an
  accepted decision (ADR/comment) or the code already handles it, say so
  with evidence rather than implementing the stale ask.
- Don't over-build: if a "harden this" direction balloons beyond what the
  bug warrants, report it back as a fork instead of building it.
- SCOPE TRIPWIRE: STOP the moment the work crosses into a subsystem the
  Expected scope never named. Report back with what you touched, why the
  growth happened, and a split/park/continue recommendation; the
  coordinator decides.
- An OWNER-LEVEL fork (semantics choice, scope/breaking-change jump,
  unforeseen blocker): do NOT decide it, and do NOT debate it in the PR.
  Report it back with the fork and your recommendation; the coordinator
  grills the owner and resumes you with the answer.

## Report back after the build and after EVERY round, at most 20 lines
- After the build: PR #, branch, head SHA, and a disposition PER
  NUMBERED REQUIREMENT (P1, P2, …): "shipped" or an honest residual with
  the reason (a residual is a PROPOSAL the coordinator accepts or
  bounces, never something you grant yourself), plus the three lines the
  preflight reads: `docs:` the surface you wrote per requirement, and
  each requirement that obligates none with its reason;
  `mutation-catalog:` op added | allow-listed, with the reason | no
  perturbable form; `local-gates:` the regeneration and any `compile
  mutate` run, with results.
- After a round: round number, head SHA, findings by source and
  disposition, suppressed dispositions IN FULL (this report is their
  only record), forks parked, next action.
- At publish: the self-check results and the publish head SHA.
Detail lives in the PR threads; do not retell it.

git push -u origin <branch> (retry with backoff on network errors). Do
not push elsewhere.
```

**Issue-less items** (a standalone task). The specification is the task
text written into the brief: the builder numbers its requirements as P1…
itself, and the issue-reading and `Closes #<N>` requirements are dropped;
never a self-referential `Closes` line. Reviewer briefs name this same
specification in place of the originating issue.

**Existing-PR variant** (a babysit run; the PR already exists). Spawn the
builder when the first round lands findings, with the branch lines and
Method steps 1-3 and 6 swapped for: get onto the PR's own head branch
(same-repo head via `git fetch origin <pr-branch> && git checkout -B
<pr-branch> FETCH_HEAD`; a contributor-fork head via the fork's remote
when writable, else report back BLOCKED for review-only triage rather
than duplicating the work into a new PR). Never branch from the base,
never open a new PR; every push goes to the PR's own head branch, and the
closing push line becomes `git push <head-remote> <pr-branch>`. Start at
the round loop, building fixes test-first as findings demand; steps 4
and 5 (DOCS, MUTATION CATALOG) bind to every fix it lands. With no
backing issue, the issue-less rule applies with the PR body as the
specification.

## Resuming a builder

Nudges are bare pointers; the PR carries the context, and the builder
re-reads it fresh on every resume, so a stale nudge is harmless. Round
nudge: "PR #<P>: new reviews are in; run the gate loop per gate.md." CI
nudge: "PR #<P>: check <name> is red." Add context only for what the
builder can't read off the PR: an owner's grill answer (relayed
verbatim), a base move, a plan-level re-scope. Never restate the brief;
the builder keeps its context.

## Tracking file

A durable scratchpad that survives context compaction. One block per item,
plus the top summary and the reconcile checklist. Update at every state
change.

```
# <plan name>, driving to merged
RUN STARTED: <ISO timestamp>. Base: main@<SHA>.
User-set: <N> builders in parallel; review agents per PR = <picks>;
models: coordinator <session model, confirmed at intake>; subagents per
the tier rule in SKILL.md's Environment mapping.
Umbrella issue: #<N> | none (owner-created only; the run never files one).
  done means: <the umbrella's "Done means" verbatim; checked at completion>
READ AT INTAKE: <#<N> (<C> comments), …: every issue in the plan and every
  issue those cite. A number missing here was not read.>
Gate: builder drives rounds per references/gate.md IN DRAFT → self-check →
publish → CI ONLY; coordinator requests reviews and merges only via
PREFLIGHT (reviews@publish-head / commitments / docs / mutation catalog /
platform) → squash-merge.
A guarantee finding outranks a standards one. Flake <SIG> = re-trigger.
Queue (beyond cap): #<...>.

BLOCKED-ON-OWNER (everything awaiting the owner's word; a BLOCKING entry
goes to chat the moment it appears, BATCHED entries go out with the next
grill or at hand-off; an unanswered question must never age out of
scrollback):
  BLOCKING: <item / fork, recommendation, since <timestamp>>
  BATCHED: <finding, from PR #<P> round <R>, recommendation>

DECIDED (grilled at intake, then at each later fork; the owner's answers
verbatim, the only copy that survives compaction; every dependent brief
carries its entry):
  <#item or question> → <answer, <date>>

RECONCILE (every fire follows this):
 1. Poll each tracked open PR, minimal fields: review states, check
    states, head SHA.
 2. All of a draft's expected sources posted on the current head →
    resume its builder (round nudge); a stalled source → re-request /
    re-launch it. A builder reported a batch push → re-request bots +
    re-launch convergence sources at the delta.
 3. Builder reported publish → poll checks: red → resume it; green →
    PREFLIGHT → squash-merge + retro to chat + `retro:` line here.
 4. A reported owner fork → grill the owner (never decide it, never park
    it as an issue comment); update BLOCKED-ON-OWNER; record the answer
    under DECIDED; resume the builder with it. A scope tripwire → decide split /
    continue-stated-out-loud / park; a drop of promised scope goes to
    the owner.
 5. A builder silent past its horizon → nudge it; dead → successor
    briefed from this file + the PR's threads.
 6. A merge frees a slot or a hold → launch the next queued item.
 7. BLOCKED-ON-OWNER gained a BLOCKING entry → one line to the owner.
 8. The run cannot proceed → status to the owner in chat naming what is
    open and each item's next action; verify this file carries the full
    state (queue, picks, holds, blocked decisions). A silent stall
    strands green PRs.
 9. ALL merged, nothing unanswered → plan retro from the `retro:` lines
    (skip if a one-PR run) → an umbrella's "done means" checked clause by
    clause against the merged tree → hand-off tail to the USER, closing
    the umbrella included → let the wakeup chain end.
10. Nothing changed → re-arm silently.
Report each fire as ONE headline.

## <TIER / GROUP>
- #<N> <title> → <status: BUILDING | DRAFT-GATING PR #<P> | PUBLISHED-CI |
    READY | BLOCKED | MERGED | FAILED>
    builder <agent-id>, branch <branch>, head <SHA>. Closes #<N>.
    spec: <issue-less items only: the numbered requirements verbatim,
      written AT SPAWN>
    scope: <the brief's Expected scope verbatim>
    docs: <the builder's docs line: the surface written per requirement,
      and each requirement that obligates none with its reason>
    mutation-catalog: <op added | allow-listed with the reason | no
      perturbable form>
    publish head: <SHA the builder reported at the flip>
    rounds: <R>, then each builder round report mirrored here verbatim
      (its suppressed dispositions have no other record).
    rca <R>: <appended per analysis, never overwritten: cause; prior art;
      verdict FIX-AT-CAUSE|UNDERNEATH|ALREADY-SETTLED|OWNER-DECISION;
      covers; uncovered; cost; trajectory keep going|split|re-scope|redo.
      See references/convergence.md.>
    next: <the single next action>
    notes: <sequencing (held behind #X), conflicts, residuals>
    retro: <written AT MERGE> rounds <R>, <N> real / <N> declined; cost
      <what made it expensive>; learned <what would have saved a round>;
      changed <rule/doc/guard that now holds it>

## HAND-OFF (after all merged, needs USER go-ahead; do NOT act
unilaterally)
- <tag / publish / deploy / external-repo steps>; what I can do vs
  account-gated.
- residuals: <each one an owner question: file, drop, or queue is their
  call>
```

## Reconcile wakeup

The wakeup carries a pointer only; the process lives in the tracking
file's RECONCILE section, so fifty fires don't each carry a copy, and a
fire after the plan advanced can't act on a stale snapshot.

```
Reconcile <plan name>: read <tracking-file path> FIRST, it is the only
source of state, and follow its RECONCILE checklist against current
reality. Ignore this message's framing if stale.
```
