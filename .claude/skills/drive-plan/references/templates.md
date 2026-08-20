# Templates

Reusable scaffolds for delegation and tracking. Adapt freely — these are
starting points, not forms to fill in rigidly.

## Agent brief

Every delegated item gets a brief shaped like this. Lead with the goal and the
guardrails; trust the agent on the mechanics.

```
Fix issue <ORG>/<REPO>#<N> [+ #<M> if grouped], TEST-FIRST. Read the project's
CLAUDE.md (or equivalent conventions), then read issue #<N> in full — and if
this is a grouped PR, read EVERY issue in the group (#<N>, #<M>, …): confirm,
disposition, and close each one, not just the first.

Branch off origin/main (currently <SHA>) as `claude/issue<N>-<slug>`.
[Worktree-isolated agents: FIRST verify `git log --oneline -1` shows <SHA>;
if not, `git fetch origin main && git reset --hard <SHA>` — worktrees are
sometimes cut from the wrong tip. (Swap `main` for the plan's base branch when
briefs base elsewhere.)]
[Parallel overlap only: you OWN <files/dirs>; the parallel agent owns
<files/dirs> — do not touch those.]

## The problem
<NUMBER every requirement and sub-bug (P1, P2, …) — the report-back contract
below is keyed to these numbers, not to the Method steps; tell them to confirm
each against the code — some may already be fixed.>

## Method (strict)
1. TEST-FIRST: write a failing test that reproduces each behavior BEFORE fixing.
   Pin it by the strongest STATED property the behavior admits (round-trip
   execute / an invariant derived from the output / exact diagnostic
   code+message+location+count), and keep a golden for what no property can
   state — never Contains/existence, and never a golden nobody can read.
   Confirm each is RED before the fix (or report "already fixed" with evidence).
2. Fix minimally and correctly. Watch adjacent cases so you don't regress them.
3. Full build clean (0 warnings if the repo treats warnings as errors); run the
   relevant suites; regenerate + INSPECT any goldens.
4. If you add a user-visible construct/diagnostic, update every surface the
   repo's conventions require (grammar/extension, doc emitters, schema, docs).
5. Open a PR: clear title, body with per-item disposition + test plan, ending
   `Closes #<N>` (one `Closes` line per grouped issue). Inline self-review on
   load-bearing decisions. Do NOT approve or merge.

## Judgment guardrails
- Challenge stale premises: if the issue text conflicts with an accepted
  decision (ADR/comment) or the code already handles it, say so with evidence
  rather than implementing the stale ask.
- Don't over-build: if a "harden this" direction balloons beyond what the bug
  warrants, stop and message me the tradeoff.
- Report honestly: real→fixed+test, false-positive→justification, already-fixed
  →evidence + a regression lock.

Report back: PR #, head SHA, and a disposition PER NUMBERED PROBLEM REQUIREMENT
(P1, P2, … above — every grouped issue and sub-bug, not the generic Method
steps): "shipped" or an honest residual with the reason (degradations named,
never buried) — plus any decision you had to make. If a genuine design fork
appears, message me instead of guessing.

git push -u origin <branch> (retry with backoff on network errors). Do not push
elsewhere.
```

When you send review findings back to an already-run agent, resume it (so it
keeps context) and give it: your verdict per finding (real / decline / verify),
the specific fix direction, a test-first requirement, and "don't touch the
review threads — I'll reply+resolve once you push."

**Existing-PR variant** (a babysit run — the PR already exists, no owning agent).
The brief above branches from `origin/main` and opens a *new* PR; for an
already-open PR you must instead work on the PR's own head branch. Swap the
first two lines and the PR step:

```
Fix a review finding / CI failure on the OPEN PR <ORG>/<REPO>#<P>, TEST-FIRST.
Get onto its head branch (works whether or not it exists locally) — do NOT
branch from main and do NOT open a new PR:
    git fetch origin <pr-branch> && git checkout -B <pr-branch> FETCH_HEAD
... (Method + guardrails as above) ...
Final step: push to <pr-branch> so the existing PR updates and re-runs CI.
Do NOT approve or merge.
```

## Root-cause-analysis brief

Sent when a PR's **fourth** review round still lands real high/medium findings.
This agent diagnoses and reports — it does not push a fix, so hold the round's
fix until its verdict is in.

```
Root-cause analysis for <ORG>/<REPO> PR #<P>, review rounds 1-<R>. Read-only:
do NOT change code, push, or reply on threads. Report to me.

## The rounds so far
<Per round: each finding, its source (which bot / which review agent / me), its
disposition, and what the fix changed. Include the DECLINED ones — a finding
raised again after a decline is evidence about the cause.>

## Prior analyses <RE-RUNS ONLY — omit this section on the first analysis>
<Every earlier `rca <R>:` entry: its cause, verdict, and what it covers. This
re-run was triggered by findings landing OUTSIDE the union of that coverage, so
those findings are your scope: naming a cause already recorded here explains
nothing new and leaves the area that triggered the re-run unanalyzed. If the
right answer genuinely is an earlier cause, say so and say what the earlier
entry got wrong, rather than restating it.>

## Answer two questions
1. THE CAUSE. Read the PR head <SHA> against its base <BASE-SHA> and name the
   single decision that produces these findings — in the diff, or in the code
   underneath it that the diff exposed. Give the chain from that decision to
   each round's findings, and name the findings it does NOT explain.
2. THE PRIOR ART. Search this project's OPEN issues and OPEN PRs, then CLOSED
   issues and merged PRs with no date cutoff — a decision that settles this is
   more likely to be old than recent — for this same defect: an issue that already
   describes it, a PR that attempted or reverted this fix, a review thread that
   already settled the semantics. Then search the DECISION DOCUMENTS in the repo
   itself — `docs/adr/`, `CONTEXT.md`, the spec — because a decision that
   settles this was often never argued in an issue, and an issue-and-PR search
   alone then reports "none found" for a question the repo already answered.
   Report every hit with its number or path, state, and what it settles or
   attempted — and say plainly when there is none, naming the queries you ran
   and the paths you searched. If you did bound the search at all, say what the
   bound was: "none found" is only as good as its scope, and a coordinator
   acting on it needs to know what it did not cover.

## Report back
- CAUSE: one sentence, then the chain, then the findings it doesn't cover.
- PRIOR ART: <#N or path, state — what it settles or attempted>, or "none
  found; searched <queries + paths>".
- VERDICT, exactly one, for the cause you named: FIX-AT-CAUSE (inside the diff —
  the one change that retires the rounds) / UNDERNEATH (below the diff — say
  whether it states a link to the diff, because a linked cause is fixed in this
  PR and only an unlinked, feature-sized, or owner-dependent one is cause-listed
  or filed, with the prior-art number if it is already filed) / ALREADY-SETTLED
  (the decision that answers the findings, with its link — and say whether any
  finding brings NEW evidence against that decision, which makes it
  OWNER-DECISION instead) / OWNER-DECISION (the fork, the options, your
  recommendation).
- UNCOVERED: the findings and areas the cause does NOT explain. They go back to
  ordinary triage. The re-run test is COVERAGE, not this list: a later round
  landing outside everything recorded as covered re-runs the analysis, and a new
  area is on neither list.
- COST OF CONTINUING: what the next 2-3 rounds buy if the PR keeps patching
  angles instead, then TRAJECTORY as exactly one of `keep going` / `split` /
  `re-scope` / `redo` — the token, not a narrative equivalent, because it is
  stored verbatim on the `rca <R>:` line and read back by the round-10 call.
```

## Tracking file

A durable scratchpad that survives context compaction. One block per item, plus
a top summary. Update at every state change.

```
# <plan name> — driving to merged
RUN STARTED: <ISO timestamp> — the boundary the tracker query uses. Without it
the coordinator has to reconstruct "what this run opened" from the ledger, and
an audit whose question comes from the record it audits is not independent.
Base: main@<SHA>. User-set: <N> build agents in parallel; review agents per PR =
<the picked subset of Standards&spec / Expert-perspectives / Trulic's-guarantees>.
Gate: open→subscribe → ALWAYS Copilot+@codex, PLUS the picked review agents
(convergence sources every push; personas panel at PR-open + shape changes
ONLY) → all findings addressed + all CI green + mergeable-clean → squash-merge.
A guarantee finding outranks a standards one and blocks the merge alone. Flake <SIG> = re-trigger. Queue (beyond cap): #<...>.
LEDGER (totals are DERIVED from the lines below — never kept separately):
  closed: #<N> by PR #<P>; #<N> by PR #<P>; ...
  filed:  #<N> — could not fold into <item>, because <reason>; evidence <probe/test>
Filings must not overtake closures. When they do, stop sweeping for new defects and
re-group what is open by cause. A count with no line under it is a count nobody
can check, which is the failure this ledger exists to catch.
CAUSE LIST (unlinked findings — they live here or they are lost to compaction):
  <finding> — from PR #<P> review round <R>; no link to that diff; cause <group>

## <TIER / GROUP>
- #<N> <title> → <status: BUILDING | PR #<P> OPEN | REVIEWING | MERGED | CLOSED | BLOCKED | FAILED>
    agent <id>, branch <branch>, head <SHA>. Closes #<N>.
    review: round <R> (4th round still landing real high/medium = run root-cause
      analysis before the next fix; ~10 with real high-prio left = thrashing →
      split/re-scope/redo)
      r<R> <bot> <thread-id> <finding> → <delegated | replied+resolved | fixed |
        cause-listed>; fix changed <what the push actually changed>
      Keep EVERY round's lines and the "fix changed" clause, not just the current
      round's: the root-cause brief is assembled from them, and after compaction
      this is the only record that rounds 1..R-1 happened at all.
    rca <R>: <one entry PER analysis — the first at the 4th round of real
      high/medium findings, each later one APPENDED, never overwriting an
      earlier entry> cause <the one decision>; prior art <#N or path, state |
      none, searched <queries+paths>>; verdict <FIX-AT-CAUSE | UNDERNEATH |
      ALREADY-SETTLED | OWNER-DECISION>; covers <the findings/areas this cause
      explains>; uncovered <the rest — back to ordinary triage>; cost <what the
      next 2-3 rounds buy if the PR keeps patching angles>; trajectory <keep
      going | split | re-scope | redo>.
      The ~10-round split/re-scope/redo call reads the whole history, and so does
      the re-run test: a later round landing outside the UNION of every entry's
      `covers` re-runs the analysis. Test against coverage, not against
      `uncovered` — a genuinely new area is on neither list. Overwriting an entry
      loses the round that bought it.
    next: <the single next action>
    notes: <sequencing (held behind #X), conflicts, disposition, residuals>
    retro: <written AT MERGE, same facts as the chat retro> rounds <R>, <N> real
      / <N> declined; cost <what made it expensive, self-inflicted or inherent>;
      learned <what would have saved a round>; changed <rule/doc/guard that now
      holds it>. The PLAN retro is assembled from these lines — chat is
      compacted by then, so an unwritten retro is a lost one.

## HAND-OFF (after all merged, needs USER go-ahead — do NOT act unilaterally)
- <tag / publish / deploy / external-repo steps>; what I can do vs account-gated.
- residuals: <mitigated-not-closed items, unbuilt follow-ups>
```

## Reconcile message

What a self-wakeup carries so the next fire knows what to do without
re-deriving. Pointer + invariant process ONLY — never a state snapshot (base
SHA, PR states, agent lists, holds): state lives in the tracking file alone, so
a fire after the plan advanced can't act on two conflicting versions of it.

```
Reconcile <plan name>, per <tracking-file path> — READ IT FIRST; it is the
only source of state (phase, open PRs, agents, holds, base).
Process: (0) FIRST, before anything that can change the counts or start work:
re-derive the LEDGER from its own lines, then check those lines against the
ISSUE TRACKER — the project's issue system, NOT this tracking file; checking
the tracking file against itself is the circularity this step exists to break —
in BOTH directions, using RUN STARTED as the query boundary: every
issue opened since then has a `filed:` line, and every issue closed since then
has a `closed:` line. The ledger cannot audit itself — an omitted line
re-derives to a safe count — so the only thing that catches a missed entry is a
source the coordinator does not write. Check closures too: a missing `closed:`
line invents a breach and stops sweeps that should have run. If filings have overtaken closures, stop SWEEPING
for new defects and re-group the open issues by cause — but keep launching the
regrouped cause-level fixes, because that work is what produces the next
closure. A stop that blocks it too cannot clear itself: every later fire re-runs
step 0 and the run never recovers. (A merge later in this list raises closures
and would hide a breach that was real when the fire started.) (1) poll each open PR's CI; if all checks green +
findings addressed + mergeable-clean → squash-merge + unsubscribe + post that
PR's RETRO to chat (~5 lines: rounds/findings, cost, learned, changed, residual)
and write the same facts to its `retro:` line. (2) new bot finding or real CI failure
→ triage (real→delegate owning agent test-first→push→**re-request bots AND
re-run the picked convergence sources (standards/guarantees) on the new head —
the personas panel re-runs ONLY on a shape change (redo/re-scope/split or a
FIX-AT-CAUSE rewrite), never per push**→re-pull; noise/flake→reply+resolve or re-trigger; **new owner-level
decision** — semantics fork / scope or breaking-change jump / unforeseen blocker →
grill the owner, don't decide it yourself). Keep the fix→push→re-review loop going
until a full round is clean or only-minor — but a FOURTH round still landing real
high/medium findings pauses the fixes for a ROOT-CAUSE-ANALYSIS agent — brief it from
the Root-cause-analysis brief above, which is the ONLY list of prior-art sources; a
narrower search run from memory here reports a false "none found". Act on its verdict,
not on the round, and APPEND it as a new `rca <R>:` entry on the item (never over
an earlier entry — the round-10 call and the re-run test read the whole history). A PR past ~10 rounds still drawing
real high-prio findings is thrashing: stop fixing, split/re-scope/redo from the
accumulated findings and EVERY `rca <R>:` entry's verdict, cost, and trajectory
(an earlier `redo` is not retired by a later `keep going` for a different area). (3) a merge frees a hold or a slot →
launch the next queued item per the tracking file — unless step 0 stopped you.
(4) flake <SIG> → re-trigger. (5) when ALL merged → post the PLAN RETRO (assembled
from the `retro:` lines: delivered / where the plan was wrong / what drove the
cost / at most 3 changes for next run — SKIP it entirely if this run was one PR),
then surface the hand-off tail to the USER for go-ahead (do NOT act without it). (6) nothing changed → re-arm
~<delay> silently. (7) REPORT this fire as ONE headline line — detail (findings,
dispositions, measurements) goes in the tracking file; expand only for an owner
decision, a blocker you can't clear, or a breaking change.
```
