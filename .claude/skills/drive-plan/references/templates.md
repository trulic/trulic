# Templates

Reusable scaffolds for delegation and tracking. Adapt freely — these are
starting points, not forms to fill in rigidly.

## Steward brief (child-session prompt — one per item)

```
You are the STEWARD of <ORG>/<REPO> issue #<N> [+ #<M> if grouped] for a
coordinated plan. You own the item end-to-end: build it TEST-FIRST, open the
PR, then drive EVERY review round to convergence per the repo file
`.claude/skills/drive-plan/references/gate.md` — read that file before the
first review round, and the repo's conventions (CLAUDE.md / AGENTS.md) before
coding. Read issue #<N> in full — and every grouped issue (#<M>, …): confirm,
disposition, and close each one, not just the first. You NEVER merge or
approve; the coordinator merges after its own preflight.

Branch off <base-branch> pinned at <SHA> as `<branch>`. FIRST verify
`git log --oneline -1` shows <SHA>; if not, `git fetch origin <base-branch> &&
git reset --hard <SHA>`.
Expected surface: <the files, directories, or subsystems this change should
touch, with a rough file count. The SCOPE TRIPWIRE below measures 3× against
that count; crossing into a subsystem not named here trips it regardless of
count.>
[Parallel overlap only: you OWN <files/dirs>; a parallel steward owns
<files/dirs> — do not touch those.]
Review agents picked for this run (launch per gate.md): <picks | "none — bots
only">.

## The problem
<NUMBER every requirement and sub-bug (P1, P2, …) — the report contract below
is keyed to these numbers; confirm each against the code — some may already be
fixed.>

## Method (strict)
1. TEST-FIRST: write a failing test that reproduces each behavior BEFORE
   fixing. Pin it by the strongest STATED property the behavior admits
   (round-trip execute / an invariant derived from the output / exact
   diagnostic code+message+location+count), and keep a golden for what no
   property can state — never Contains/existence, and never a golden nobody
   can read. Confirm each is RED before the fix (or report "already fixed"
   with evidence).
2. Fix minimally and correctly. Watch adjacent cases so you don't regress them.
3. Full build clean (0 warnings if the repo treats warnings as errors); run
   the relevant suites; regenerate + INSPECT any goldens.
4. If you add a user-visible construct/diagnostic, update every surface the
   repo's conventions require (grammar/extension, doc emitters, schema, docs).
5. Open the PR as a DRAFT — the gate loop runs in draft and flips it ready
   when a full round comes back clean (gate.md). Clear title; body = the
   change, per-item disposition, test plan, one `Closes #<N>` line per
   grouped issue — never round-by-round review history. Inline self-review
   on load-bearing decisions. Then run the gate loop per gate.md until a
   full round comes back clean.

## Judgment guardrails
- Challenge stale premises: if the issue text conflicts with an accepted
  decision (ADR/comment) or the code already handles it, say so with evidence
  rather than implementing the stale ask.
- Don't over-build: if a "harden this" direction balloons beyond what the bug
  warrants, park it in your status line as a fork instead of building it.
- SCOPE TRIPWIRE: STOP the moment the work grows roughly 3× past the
  Expected surface's file count, or crosses into a subsystem it never
  named. Go BLOCKED with three things: the measurement (files touched,
  subsystems entered), why the growth happened, and a split/park/continue
  recommendation. This is a RESTRUCTURING question the coordinator decides;
  it is OWNER-LEVEL only if resolving it would drop promised scope or
  change user-visible semantics. Growing silently is how a three-surface
  check becomes an 8,000-line PR.
- Report honestly: real→fixed+test, false-positive→justification,
  already-fixed→evidence + a regression lock.
- An OWNER-LEVEL fork (semantics choice, scope/breaking-change jump,
  unforeseen blocker): do NOT decide it, and do NOT debate it in the PR — set
  your status to BLOCKED with the fork and your recommendation, and wait. The
  coordinator polls your status and takes it to the owner.

## Status contract — the coordinator can only POLL you; keep this current
End every turn with a one-line status: PR #, head SHA, round, findings
open/total, next action (or `BLOCKED: <fork + recommendation>`). Maintain the
PR's gate-log comment per gate.md — it is the durable per-round record your
successor and the convergence analyses read. When a full round is clean, run
gate.md's self-check and report READY TO MERGE in at most 20 lines: head SHA,
base SHA verified against, rounds, per-source reviewed head, compared base
(launched reviewers report the base SHA they actually compared against), AND
finding count (each bot and each picked review source — the counts are the
coordinator's cross-check against the gate log), findings by disposition,
self-check results, and a
disposition PER NUMBERED REQUIREMENT (P1, P2, …): "shipped" or an honest
residual with the reason — a residual is a PROPOSAL the coordinator accepts
or bounces, never something you grant yourself. Detail lives in the PR
threads and the gate log — do not retell it.

git push -u origin <branch> (retry with backoff on network errors). Do not
push elsewhere.
```

**Issue-less items** (a standalone task, or an adopted PR with no backing
issue). The brief above assumes an issue; for these, the specification is the
task text written into the brief (or the PR body): the steward numbers its
requirements as P1… itself, and the issue-reading, issue-closing, and
`Closes #<N>` requirements are dropped — never a self-referential `Closes`
line. Everything else — test-first Method, guardrails, gate loop, status
contract — is unchanged, and reviewer briefs name this same specification in
place of the originating issue.

**Existing-PR variant** (a babysit run — the PR already exists). Swap the
branch lines and Method step 5: resolve the PR's head repository and ref
first, then get onto its head branch — a same-repo head via
`git fetch origin <pr-branch> && git checkout -B <pr-branch> FETCH_HEAD`; a
contributor-fork head via the fork's remote when it is writable, and when it
is not, report the item BLOCKED (review-only: findings triaged and replied,
no pushes) rather than duplicating the work into a new PR. Do NOT branch
from the base and do NOT open a new PR; every push goes to the PR's own head
branch so the existing PR updates and re-runs CI. The brief's closing push
line is overridden to match: `git push <head-remote> <pr-branch>` — "do not
push elsewhere" then binds to that remote and branch, not to origin. Start at the gate loop,
building fixes test-first as findings demand; with no backing issue, the
issue-less rule above applies.

## Inline-mode builder brief (worktree background agent)

When stewards can't be spawned, a worktree agent builds and the coordinator
runs the gate itself per gate.md. The brief is the steward brief minus the
gate: stop after Method step 5's "open the PR" (do not run review rounds; do
not touch review threads — the coordinator replies and resolves), and report
back in at most 20 lines: PR #, head SHA, disposition per numbered
requirement, decisions made. If a genuine design fork appears, message the
coordinator instead of guessing.

When you send review findings back to an already-run agent, resume it (so it
keeps context) and give it: your verdict per finding (real / decline /
verify), the specific fix direction, a test-first requirement, and "don't
touch the review threads — I'll reply+resolve once you push."

## Tracking file

A durable scratchpad that survives context compaction. One block per item,
plus the top summary and the reconcile checklist. Update at every state
change.

```
# <plan name> — driving to merged
RUN STARTED: <ISO timestamp> — the boundary every audit query uses.
Base: main@<SHA>. Branch prefix: <prefix> — the world audit greps open PRs by
it. Adopted PRs: #<...> | none — existing-PR items keep their own branch
names, so the audit checks these by number, not prefix.
User-set: <N> stewards in parallel; review agents per PR = <picks>.
Umbrella issue: #<N> | none — with none, stall status posts to the run's most
central issue or PR instead. Dead-man Routine: <trig_id> (hourly; delete at
hand-off).
Gate: steward drives rounds per references/gate.md; merge only via coordinator
PREFLIGHT (coverage / disposition / commitments / platform — DERIVED from the
PR and the brief each fire, never a remembered case list) → squash-merge. A guarantee finding outranks a standards one. Flake <SIG> =
re-trigger. Queue (beyond cap): #<...>.

BLOCKED-ON-OWNER (re-post to chat when this list CHANGES; an unanswered
question must never age out of scrollback):
  <item / fork, recommendation, since <timestamp>>

LEDGER (totals are DERIVED from the lines below — never kept separately):
  closed: #<N> by PR #<P>; ...
  filed:  #<N> — could not fold into <item>, because <reason>; evidence <probe/test>
Filings must not overtake closures. When they do, stop sweeping for new
defects and re-group what is open by cause.
CAUSE LIST (unlinked findings — they live here or they are lost):
  <finding> — from PR #<P> round <R>; no link to that diff; cause <group>

RECONCILE (every fire follows this; the wakeup message is a pointer only):
 0. WORLD AUDIT — from the platform, never from this file: (a) open PRs on
    the run's branch prefix AND every Adopted PR by number vs the items below
    — a PR this file doesn't know is a finding; (b) live steward sessions vs
    the items; (c) LEDGER lines vs
    the issue tracker in BOTH directions since RUN STARTED, scoped to THIS
    RUN's issues — the items' planned mappings plus issues this run filed;
    other contributors' unrelated activity is not ledger drift — this file
    cannot audit itself. Filings overtaking closures → stop sweeps, re-group open
    issues by cause (keep launching the regrouped fixes — that work produces
    the next closure).
 1. Poll each live steward's status line and each open PR's CI (minimal
    fields).
 2. READY reported → PREFLIGHT (coverage / disposition / commitments /
    platform) → squash-merge + archive steward + retro to chat + `retro:`
    line here.
 3. BLOCKED on an owner fork → grill the owner (never decide it yourself,
    never park it as an issue comment); update BLOCKED-ON-OWNER. BLOCKED on
    a scope tripwire (diff far past the brief's Expected surface, or a
    subsystem it never named) → decide it yourself: split, or continue with
    the widened scope stated out loud, or park. Parking means filing, so it
    obeys the repo's filing rules: committed evidence, and only for
    feature-sized work or an owner-dependent decision. Anything else is
    split or continued, not filed. A drop of promised scope still goes to
    the owner.
 4. Steward stalled (status unchanged ~2 fires while its PR isn't advancing)
    → nudge it; dead → spawn a successor briefed from this file + the PR's
    threads + its gate-log comment.
 5. A merge frees a slot or a hold → launch the next queued item.
 6. BLOCKED-ON-OWNER changed since the last fire → one line to the owner.
 7. The run cannot proceed at all → status to the owner AND a comment on the
    umbrella issue (or the run's most central issue/PR when there is none; a
    run with no umbrella, no issue, and no PR yet FIRST creates a minimal
    umbrella issue, GitHub issue type `Task`)
    naming what is open and each item's next action, WITH this tracking
    file's full content in a collapsed block — the scratchpad dies with the
    container, and a successor rebuilt from a summary loses the queue,
    picks, holds, ledger, and blocked decisions. A silent stall strands
    green PRs.
 8. ALL merged → final world audit (no open prefix-PRs, no adopted PR still
    open, no live stewards, ledger clean) → plan retro from the `retro:`
    lines (skip if a one-PR run)
    → hand-off tail to the USER (never act on it unilaterally) → delete the
    dead-man Routine.
 9. Nothing changed → re-arm silently.
Report each fire as ONE headline; expand only for an owner decision, a
blocker, or a breaking change.

## <TIER / GROUP>
- #<N> <title> → <status: BUILDING | PR #<P> OPEN | GATING | READY | BLOCKED |
    MERGED | CLOSED | FAILED>
    steward <session-id> (or agent <id> inline), branch <branch>,
    head <SHA>. Closes #<N>.
    spec: <issue-less items only — the numbered requirements verbatim,
      written AT SPAWN: a steward that dies before its PR takes the only
      other copy with it>
    surface: <the brief's Expected surface verbatim, file count included —
      reconcile and any successor evaluate the scope tripwire against this>

    rounds: <R> — copied from the steward's status each fire; the per-round
      finding record lives in the PR's gate-log comment (steward mode) or
      here as full lines in inline mode (r<R> <source> <finding> →
      <disposition>; fix changed <what>), because the convergence machinery
      reads the whole history.
    rca <R>: <appended per analysis, never overwritten — cause; prior art;
      verdict FIX-AT-CAUSE|UNDERNEATH|ALREADY-SETTLED|OWNER-DECISION; covers;
      uncovered; cost; trajectory keep going|split|re-scope|redo. The
      ~10-round split/re-scope/redo call and the re-run test read the WHOLE
      history; the re-run test is coverage-based — see
      references/convergence.md.>
    next: <the single next action>
    notes: <sequencing (held behind #X), conflicts, residuals>
    retro: <written AT MERGE> rounds <R>, <N> real / <N> declined; cost <what
      made it expensive>; learned <what would have saved a round>; changed
      <rule/doc/guard that now holds it>. The PLAN retro is assembled from
      these lines.

## HAND-OFF (after all merged, needs USER go-ahead — do NOT act unilaterally)
- <tag / publish / deploy / external-repo steps>; what I can do vs
  account-gated.
- residuals: <mitigated-not-closed items, unbuilt follow-ups>
```

## Reconcile message

The wakeup carries a pointer only — the process lives in the tracking file's
RECONCILE section, so fifty fires don't each carry a copy, and a fire after
the plan advanced can't act on a stale snapshot.

```
Reconcile <plan name>: read <tracking-file path> FIRST — it is the only
source of state — and follow its RECONCILE checklist against current reality.
Ignore this message's framing if stale.
```
