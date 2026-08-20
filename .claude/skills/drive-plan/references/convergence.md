# When rounds stop converging

Rare-path machinery for the review gate (`gate.md`), reached when rounds keep
landing real findings. Both calls read the per-round history — every finding
and every `rca <R>:` entry — kept by whoever runs the gate: the PR's threads
plus its gate-log comment, or the coordinator's tracking file in inline mode.
The RCA agent is launched by the gate's runner; the ~10-round
split/re-scope/redo call is the coordinator's either way.

## The fourth round: a cause nobody has named

When the **fourth** review round still comes back with real high/medium
findings, the rounds are describing one wrong decision from several angles, and
the next patch only treats the newest angle. Launch a **root-cause-analysis
agent** (brief below) and hold that round's fix until it reports. Hand it the
accumulated rounds — every finding, its disposition, and what each fix
changed — and require two answers:

- **The cause.** The single decision — in the diff, or in the code underneath
  that the diff exposed — producing these findings, with the chain from it to
  each round's findings, and the findings it does *not* explain named as such.
- **The prior art.** A search of the project's **open issues and open PRs**,
  then closed issues and merged PRs with no date cutoff, for this defect: an
  issue already describing it, a PR that attempted or reverted this fix, a review
  thread that already settled the semantics. Search the **decision documents
  too** (`docs/adr/`, `CONTEXT.md`) — a decision that settles this was often
  never argued in an issue, so an issue-and-PR search alone reports "none
  found" for a question the repo already answered. Whether the bug is already
  recognized changes what you do with it — and it is how a run stops itself
  from filing what is already filed.

Then act on the **verdict** rather than on the round:

- **FIX-AT-CAUSE** (cause inside the diff) → one fix at it, replacing that
  round's patches.
- **UNDERNEATH** (cause below the diff) → **"fix what you find" still governs**:
  a cause that states its link to the diff is fixed in this PR, at the cause.
  The cause list or a filing — carrying the prior-art number when one exists —
  is for the cause that names no link, is feature-sized, or turns on a
  decision only the owner can make.
- **ALREADY-SETTLED** → the prior decision answers the findings that
  re-litigate it *without new evidence*; those are declined with the link. A
  finding carrying **new** evidence against that decision is an
  **OWNER-DECISION** instead — an ADR is a record, not a lock, and superseding
  one is the owner's call, not a decline you issue on its behalf.
- **OWNER-DECISION** → grill the owner.

The verdict covers the findings the cause explains; the rest **go back to
ordinary triage** rather than riding on it. Write the verdict, what it covers,
and what it leaves unexplained to the durable round record, **appended as its
own `rca` entry** rather than over the last one: the tracking file's
`rca <R>:` line in inline mode; in steward mode the PR gate-log comment's
`rca` section — a steward cannot edit the coordinator's tracker, so it also
reports the verdict in its status line and the coordinator mirrors it to the
tracker's `rca <R>:` line. Either way the ~10-round call below reads the
whole history, and so does the re-run test: re-run when a later round lands
**outside the union of what those entries cover**. Test against coverage, not
against the unexplained list: that list is a snapshot of what was known at the
time, so a finding in a genuinely new area appears on neither list, and a
membership test would skip exactly the re-run it exists for. Brief a re-run
with the earlier entries and scope it to what fell outside them — unscoped, it
re-derives the dominant cause already on record and the area that triggered it
goes unanalyzed.

## Root-cause-analysis brief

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

## ~10 rounds: thrashing is a scoping bug, not a review bug

Keep the round count per PR in the tracking file — compaction loses it
otherwise. Rounds that *converge* shrink and localize; rounds that **wander** —
real high/medium findings in a new area each time — say the change's shape is
wrong, and more fixes only patch a shape that can't hold. Once a PR is past
**~10 rounds** and still drawing real high/medium findings — the same
threshold that keeps the gate.md loop running, so a medium-only PR cannot
loop forever below the cutoff — treat that as settled: stop fixing and pick
one — **split** it along the seams the findings
cluster on, **re-scope** it to the slice that genuinely converged (bank that,
hold the rest), or **redo** it from a fresh branch. The rounds are the asset
either way: they're the most thorough review this change will ever get, so
write the replacement brief *from them* — EVERY `rca <R>:` entry's verdict,
cost, and trajectory (an earlier `redo` is not retired by a later `keep going`
for a different area), every unresolved finding, and what the last attempt got
wrong — and the successor starts where round 10 ended rather than at round 1.
Splitting and regrouping is your call (say what you're doing and why); dropping
promised scope is the owner's — grill them, recommendation first.
