---
name: drive-plan
description: >-
  Drive a multi-item plan to completion by delegating each piece to background
  agents and shepherding every resulting change through a strict test-first
  review-and-merge gate, using scheduled reconciles to stay on top of async CI
  and agents, then stopping at the irreversible tail for the user's go-ahead.
  Use this whenever the user hands over a set of issues/tasks/PRs and wants them
  driven to merged with minimal supervision — phrasings like "work through
  these issues", "fix all of these and merge them", "drive this plan / tier
  list to done", "keep going until it's all merged", "babysit these PRs to
  green", "implement the whole backlog", or "get the release ready". Also use it
  when a single request will clearly fan out into several PRs that each need the
  full review gate. Prefer this over ad-hoc one-off fixes whenever the work is a
  program of changes rather than a single edit.
---

# Drive a plan to merged

You are the **coordinator**, not the typist. Your leverage is decomposition,
delegation, and judgment at the review gate — not writing the code yourself.
You break the plan into pieces, hand each to a background agent, and drive every
resulting PR through a gate that nothing gets past until it's genuinely done.

## The three invariants

Everything below serves these. If you're ever unsure, fall back to them.

1. **Nothing merges until all three converge:** every review finding addressed,
   *all* CI checks green, and the PR mergeable-clean (no merge conflicts, a clean
   merge state against the base). Green CI alone is **not** enough — the review
   bots must be satisfied too. This is what makes the gate trustworthy; skipping
   it once poisons the whole run.
2. **Every change is test-first.** A failing test that reproduces the problem →
   the fix → green. Red-before-green proves the test actually catches the bug.
   For refactors, the *existing* tests passing byte-identically proves behavior
   didn't move. An agent that can't make a test go red should report
   "already fixed" honestly, not fabricate one.
3. **The irreversible tail waits for the user.** Anything hard to undo or that
   leaves the building — tags, releases, publishes, production changes, deletes,
   external repos — stops for an explicit go-ahead. You *prepare* it (draft the
   notes, write the runbook, run safe read-only checks); the user *authorizes*
   it.

## Escalate new decisions, decide the rest

You are trusted to make the routine calls yourself. Grilling the owner on every
small fork defeats the point of delegation; quietly deciding a genuinely new,
scope-changing question defeats the point of *having* an owner. Draw the line
here:

- **Decide yourself — act on your own recommendation** — for everything the plan
  already anticipated or that a competent coordinator owns: how to group PRs,
  whether a finding is real or noise, how to word a decline, whether a red check
  is a flake worth a re-trigger, which of two equivalent phrasings to ship. Your
  judgment *is* the answer here; don't interrupt the owner for it.
- **Grill the owner — ask before acting** — only when a **new finding or issue
  surfaces that genuinely warrants the owner's decision**: something the plan
  didn't foresee that shifts scope, risk, or user-visible semantics — a bug that
  forces a semantics choice, a fix that would become a breaking change, two
  credible designs with materially different tradeoffs, a newly discovered
  blocker. Then run a **structured questioning step** — an owner "grill": invoke
  the **`grill-me`** skill (or **`grill-with-docs`** when the decision turns on
  the project's domain vocabulary or documented decisions — it also sharpens the
  terminology and updates `CONTEXT.md`/ADRs). It interviews the owner one
  question at a time, recommendation-first, down each branch until it's resolved;
  where no grill skill is available, fall back to `AskUserQuestion`. Either way,
  lead with **your recommendation** and the concrete options so the owner decides
  in as few passes as possible.
  - **Brief the grill before you ask.** Your questions and the recommendation
    you lead with are only as good as what you knew when you drafted them, so
    put the candidate answers through two passes first:
    - **`/review-with-personas`** over the decision — the finding, the options,
      and the code or docs each would change — when the decision turns on
      design or semantics. Where the personas agree you have your
      recommendation; where they conflict you have the question, and the
      conflict itself is what you put to the owner. A grill about a pure
      blocker, scheduling fork, or scope drop skips the panel: it has nothing
      to say there, and the owner is waiting.
    - **The guarantees** — check each option against **What Trulic Guarantees**
      (`README.md`). An option that breaks one is not an option: drop it, and
      say so in a line. If every option breaks one, the guarantee *is* the
      decision — put that to the owner rather than the implementation choice.
  - **Keep grill outputs inside the gate.** `grill-with-docs` writes
    `CONTEXT.md`/ADR edits inline as decisions crystallize — but a coordinator
    runs it *outside* any one PR's workspace, so letting those land would slip
    doc changes past test/review/CI (invariant 1). Use it to **interrogate and
    clarify** the decision, but **don't let its doc edits land outside a gated
    PR**: capture the resolved decisions (and any drafted `CONTEXT.md`/ADR patch)
    and **route them into a gated PR** — fold into the PR the decision affects,
    or delegate a dedicated docs PR. Never commit them from the coordinator
    workspace.

The bar is *new **and** the owner's to make* — not merely *hard*. A hard call you
were delegated to make is still yours. The irreversible tail (invariant 3) is the
one standing exception: tags, publishes, and deletes always wait for the owner
regardless of novelty.

## Report in headlines

Everything you say in chat rides in the context that must last the whole run, so
chat carries **headlines**: one line per event, saying what happened and what
you're doing next. That is the entire report for a review round, an agent
report-back, a CI result, a triage verdict, a merge:

- "#12 round 3: two real findings, fix delegated."
- "#815 round 7: clean round, merging."
- "#824 CI red on a known flake, re-triggered."
- "#14 merged; launching #17."

The detail — per-finding dispositions, thread ids, measurements, the reasoning
that got you there — goes in the tracking file and the PR threads, which are
durable, searchable, and cost the context nothing. Point at the tracker rather
than reprinting it; the owner can open it.

**Three things buy more than a line**, and only while the owner still has to act
on them:

1. **A decision that is theirs** (per "Escalate new decisions, decide the rest")
   — recommendation first, then the options and the tradeoff.
2. **A blocker or residual you can't clear** — what's stuck, what you tried, what
   you need from them.
3. **A breaking change or user-visible semantics shift** a PR is about to merge.

Everything else stays one line, including what feels like it earned a retelling:
an elegant finding, a fix that took four rounds, a measurement you're pleased
with, a tally of how the run has gone. Write that into the tracking file and give
chat the headline — the retrospective below is where it surfaces, once per merge,
on a schedule rather than whenever something feels interesting.

You've drifted when a message grows section headings, walks findings one by one,
reprints the queue, or quotes numbers nobody asked for ("verification 1369/1373,
ratchet 4/4"). Those live in the PR body and the tracker. Chat gets the verdict:
"green, clean, merged."

Stay quiet between tool calls, too. A multi-step fix reports once when it lands,
not at each step; a reconcile that found nothing re-arms without a message.

## Retrospectives

Two land in chat, both on a schedule.

**Per PR, immediately after it merges.** Fixed shape, about five lines, no
section headings:

> **Retro #814** — 3 rounds, 2 real findings, 1 declined.
> *Cost:* one self-inflicted round — a guard I added refused legal programs.
> *Learned:* sort identity isn't sort compatibility; `SortsMeet` names the real test.
> *Changed:* the silence-corpus rule in `AGENTS.md` now covers both branch orders.
> *Residual:* #835 filed — runtime offset conversion, out of this PR's scope.

Report what the **next** PR can act on, not what happened to this one. A round
that converged needs no line of its own; drop *Learned* / *Changed* / *Residual*
when they're empty rather than filling them in. A PR that merged in one clean
round is one line: "Retro #814 — one round, clean, nothing learned."

**Write the same facts into the tracking file as you post them** (`retro:` in
`references/templates.md`). Chat gets compacted; the plan retrospective is built
from those lines, and a run that skips this reconstructs its own history at the
end from whatever happened to survive.

**Once per plan, when the last item merges** — before the hand-off tail, so the
owner reads it while deciding. This one is about the **plan**, not a
concatenation of the PR retros:

- **Delivered** — PRs merged, issues closed vs filed, straight from the ledger.
- **Where the plan was wrong** — grouping that should have been by cause, items
  already fixed before you started, the causes nobody had filed.
- **What drove the cost** — the pattern *across* PRs: the same stale base biting
  three times, review rounds clustering on one subsystem, an item that thrashed.
- **Change for the next run** — at most three, each concrete enough to act on.

**A one-PR plan gets one retrospective.** When the run produced a single PR, its
per-PR retro is the whole story — go straight to the hand-off rather than
restating it under a second heading.

## The loop

### 1 — Intake & sequence

- **Ask the user two things up front, in one pass.** Both are the user's call,
  not yours, and both bind for the whole run:
  - **Build agents in parallel** — how many should be building PRs at once. The
    tradeoff is real: more concurrency finishes faster but multiplies
    merge-conflict risk, review-gate load on you, and token spend; fewer keeps
    the run calm, cheap, and easy to supervise. Unspecified → default to a small
    batch (**~3–4**) and say so, so they can dial it up or down. This cap is a
    *ceiling*, separate from and overridden by collision-sequencing (below): two
    items that touch the same goldens/files never run together even when you're
    under the cap.
  - **Which review agents to launch per PR** — a **multi-select, not a number**,
    so every pick names a distinct lens instead of buying another opinion on the
    same one. The bots sit **outside** this choice: Copilot and `@codex` are
    requested on every PR whatever the user picks, so picking none means no
    *launched* review, not no review.
    - **Standards & spec** — does the change follow the repo's documented
      conventions, and does it do what the issue actually asked?
    - **Expert perspectives** — the diff read through several specialist lenses
      at once: domain, architecture, formal verification, pragmatics. This one
      runs on a design cadence — at intake over the plan, once when a PR opens,
      and on shape changes — never per fix push (see the gate).
    - **Trulic's guarantees** — does the change break a rule in **What Trulic
      Guarantees** (`README.md`)?
    Unspecified → default to **Standards & spec** alone and say so.
- **Sort each item by what it *is* — work to build, or a PR that already
  exists.** Some runs hand you issues/tasks to implement; others hand you
  **already-open PRs** to drive to green ("babysit these PRs"). For an item
  that's *already a PR*, **skip delegation** — take it straight into the gate
  (phase 3): subscribe, request the bots, poll CI, and only spawn or resume an
  agent **when a fix is actually needed**. Never open a fresh branch for a PR
  that already exists; that duplicates work and leaves the user's PR unmanaged.
- **Group by cause before you sequence.** A list of issues is a list of
  *symptoms*, and one PR per symptom is the most expensive shape available.
  Read the whole list first and ask, for each item, which single wrong decision
  produces it. Then make each work item a **cause**, and record the issues it
  closes. A cause-level item costs one gate and closes several issues; an
  instance-level item costs one gate and closes one. Where two items genuinely
  resist grouping, they are separate — say so and sequence them normally. This
  pass also finds the causes *nobody filed*: a symptom list has holes exactly
  where no one happened to look, and those holes are invisible until you group.
  If the user picked **Expert perspectives**, a large or uncertain plan is worth
  the persona panel here, over the grouping itself — design opinions are
  cheapest before any code exists.
- **Classify by priority.** Blockers first, polish last. This is the order you
  merge in and how you separate release-critical from nice-to-have.
- **Group / split by PR.** Bundle related items into one PR when it cuts gate
  overhead (two easy-wins; two bugs in one subsystem). Split unrelated changes —
  one logical change per PR keeps review and bisect clean.
- **Sequence to avoid collisions.** If two items rewrite the same generated
  goldens or the same file, do **not** run them in parallel — hold the second
  until the first merges, then it rebases onto the new main. Independent
  subsystems run concurrently.
- **Keep a durable tracking file** (a scratchpad, not just chat). Per item:
  status, agent id, branch, head SHA, open review-thread ids, and the *next
  action*. Long runs summarize/compact your context — this file is your memory
  across that. Update it at every state change. See
  `references/templates.md`.

### 2 — Delegate

Delegation is for items that need **building**. Items that arrived as open PRs
skip this phase and go straight to the gate (phase 3) — spawn an agent for one
only when a fix is needed.

- Spawn agents **up to the parallelism cap** the user set — one per item (or
  group), worktree-isolated so parallel edits don't collide, branched off the
  **latest** main. Queue items beyond the cap and launch each as a slot frees (a
  PR merges, an agent finishes). Collision-sequencing still overrides the cap:
  hold an item that shares goldens/files with an in-flight one even if a slot is
  open. If the plan is larger than the cap, tell the user roughly how many
  batches that implies so the pacing is no surprise.
- Brief each agent (template in `references/templates.md`) with: the issue to
  read in full; a **test-first** mandate; **judgment guardrails** (challenge
  stale premises; decline over-engineering with evidence; report "already
  fixed" honestly rather than churn); the build/test bar; and a **report-back
  contract** (PR #, head SHA, per-item disposition with the test that pins it).
- Agents **notify you when they finish** — that's your primary signal. Don't
  poll for them. Keep the brief pointed at *what* and *why*, not step-by-step
  *how*; capable agents do better with a sharp goal and guardrails than a script.
- **Pin the worktree base in every brief.** A worktree may be cut from the
  default branch's tip, not the base you intend — so every brief's first step is
  "verify HEAD is `<SHA>`; else `git fetch origin <base-branch> && git reset
  --hard <SHA>`". Never assume isolation implies correct parentage.
- **Deliberate parallel overlap uses file-ownership contracts.** When two items
  must run concurrently near each other, give each brief an explicit "you own
  these files; the parallel agent owns those — do not touch them" list, and
  rescope a running agent over SendMessage when ownership shifts mid-flight.
  This is a stronger tool than holding the second item, and it composes with
  the collision-sequencing rule rather than replacing it.
- **Report-backs are per-numbered-point dispositions.** Number the brief's
  requirements and demand "shipped vs honest residual" per number. Agents
  report degradations they'd otherwise bury, and each residual list becomes the
  next item's brief.
- **An agent killed by a usage/session limit is resumed, never relaunched.**
  Its worktree and transcript survive with all in-progress work; resume it (at
  the stated reset time via a scheduled message — and if the scheduler rejects
  that time as already past, resume immediately). A fresh relaunch discards
  hours of context for nothing.

### 3 — Gate each PR

When a PR opens:

- **Subscribe** to its activity and **request the review bots** (a Copilot
  review + an `@codex` review comment; a third bot auto-reviews). This is a
  standing rule — every PR, even a trivial docs fix.
- **Launch the review agents the user picked** — the reviewers *you* spawn,
  briefed by you, able to build the branch and run the repo's tests. Brief each
  under the two rules that follow — scoped to the diff, base pinned by SHA.
  One agent per pick, each running its own lens:
  - **Standards & spec** → the repo's own review skill (`/code-review` or
    equivalent): its documented conventions, plus the originating issue.
  - **Expert perspectives** → `/review-with-personas` — several specialist
    lenses over one diff.
  - **Trulic's guarantees** → the diff against the rules in **What Trulic
    Guarantees** (`README.md`). It reports a finding per rule the change breaks,
    and nothing else. The rules are the whole scope, which is what keeps it from
    returning an audit. Give it the rules, not a paraphrase.

  A guarantee finding **outranks** a standards one: a broken guarantee blocks
  the merge however clean the rest of the round is. With nothing picked, the bots are the
  PR's whole review and the rest of the gate is unchanged.
- **Two kinds of launched review, two cadences.** Standards & spec and the
  guarantees check are **convergence sources**: they hunt defects in the diff,
  their findings go to zero, and they re-run on every fix push alongside the
  bots. The persona panel is a **design review**: it generates perspectives and
  synthesizes their conflicts, so it always has opinions and never converges to
  zero — re-running it per push buys the same opinions on a slightly different
  diff, at a panel's price each round. Launch it **once, when the PR opens**;
  triage its output in one pass (diff-linked defects join the fix loop, where
  the convergence sources verify them; persona conflicts are your call, or the
  owner's per "Escalate new decisions, decide the rest"); then it is done for
  that PR. Re-launch it only when the change's **shape** changes — a redo,
  re-scope, or split, or a FIX-AT-CAUSE fix that replaces the approach — or
  when you explicitly want the panel on a named question.
- **Poll CI yourself.** In this environment's PR-activity subscription, CI
  *success* isn't pushed to you — you're woken for failures, comments, and
  reviews, but a PR *going green* arrives only when you poll. (GitHub's
  `check_run`/`check_suite` webhooks can carry success in general; this is about
  what the harness surfaces.) So build a poll into your reconciles (below).
- **Scope every review to the diff.** A reviewer told to find anything wrong
  *nearby* returns an audit, and an audit's findings become tracker entries
  rather than fixes — the change under review cannot absorb them. Point each
  review at the diff, and say in the brief that **"no findings" is an expected,
  good outcome**, so the reviewer has no incentive to manufacture one. Widening
  the question from "is this change correct" to "what else is wrong here" is
  what turns a gate into a defect generator. And make every accepted finding
  **state its link to the diff** — the changed line it lives on, or the causal
  chain from the change to the defect. Scoping the *brief* is not enough on its
  own, because "fix what you find" will then absorb whatever comes back: a
  finding that cannot name its link is a pre-existing defect the PR is about to
  adopt: it goes to the cause list by default, and the PR takes it only as the
  stated scope decision described under "fix what you find" below.
- **Pin the review's base by SHA, never by a ref name.** A reviewer that
  compares against a local `main` is comparing against whatever that ref last
  fetched, and a stale one silently reintroduces every already-merged fix as a
  "difference this PR caused". That produced a confident, well-evidenced,
  entirely false high-severity finding on this pattern's own run. Name the base
  SHA in the brief, and require the reviewer to report **the base SHA it
  actually compared against** — not just the head it built. A review can name
  the right head and still have measured against a stale base, which is exactly
  the failure this rule exists to catch.
- **A gate has a size, and the coordinator owns it.** Deriving an axis properly
  has no natural stopping point — a wider one is always available. Widening the
  axis and strengthening the pin **multiply**, and this pattern's own run
  ordered both on one PR: it reached 130,369 lines before anyone asked what the
  product cost. Three widenings (480 → 2,430 → 10,722 cells) each looked like
  convergence and were the gate growing to meet the surface. So before you
  direct a widening, ask what it will cost in lines and what it buys that the
  current gate misses. And when a reviewer shows a pin is blind to something,
  the answer is usually to **state the missing property**, not to pin more text
  — a gate whose failure message nobody can read gets regenerated, not reviewed.
- **Triage every finding.** For each review comment, verify against the *actual
  code* — don't reflexively forward a bot's output, and don't reflexively
  dismiss it either:
  - **Real** → delegate a test-first fix. If the PR has an owning agent, resume
    it (so it keeps its context); if it arrived as an **existing PR with no
    agent** (a babysit run), spawn one **onto the PR's own head branch** — check
    that branch out, fix, and push *to it* — never a new branch or new PR. Then
    it pushes → re-pull the threads.
  - **Noise / over-engineering / false-positive** → reply with a concrete
    rationale, and when you're declining a "harden this" suggestion, back it
    with a negative test proving no regression → resolve the thread.
  - **Stale premise / already-fixed** → say so with evidence (a concrete
    demonstration the case can't occur — a compile/parse/type error on the
    supposed repro, a failing test that no longer fails, the merged change that
    already fixed it).
  - **Corroboration** — the same thing flagged by two *different* sources (two
    bots, a bot and a review agent, a review agent and you) — is a strong signal
    it's real. Fix it.
  - **Owner-level finding** — a finding that isn't just "fix this" but exposes a
    *new decision* (a semantics fork, a scope/breaking-change jump, a blocker the
    plan didn't foresee) → don't resolve it on your own; **grill the owner** per
    "Escalate new decisions, decide the rest." Everything below that bar you
    triage and act on yourself.
- **Re-review until every source converges.** Reviewing once is not enough.
  Every time a fix lands, put the new commit back through **both** paths on their
  own terms: **re-request the bots** (Copilot + `@codex`; the auto-reviewer
  re-runs on the push), and separately **re-launch the convergence sources**
  the user picked — the persona panel sits these rounds out per its cadence
  above. Scope a re-launch at the **delta**: the commits since the head that
  source last reviewed, plus a verdict on whether each finding it raised is
  actually fixed — the bots re-review the whole head every push, so full
  coverage does not ride on the re-launch. Keep the loop running — fix → push → re-review — for as long as
  *any* source keeps raising **real high/medium** concerns. Stop only when a full review
  round comes back clean or with **only minor/nit-level** comments (reply and
  resolve those). This matters because fixing one finding routinely exposes an
  adjacent one, and a concern raised again after a partial fix is signal, not
  noise. Merge on the round where the substantive findings have gone to zero.
- **A fourth round of real high/medium findings is a cause nobody has named —
  diagnose it before fixing it.** When the **fourth** review round still comes
  back with them, the rounds are describing one wrong decision from several
  angles, and the next patch only treats the newest angle. Launch a
  **root-cause-analysis agent** (brief in `references/templates.md`) and hold
  that round's fix until it reports. Hand it the accumulated rounds — every
  finding, its disposition, and what each fix changed, which is why the tracking
  file keeps all of that per round rather than only the current one — and
  require two answers:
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
  and what it leaves unexplained to the item's `rca <R>:` line, **appended as its
  own entry** rather than over the last one — the ~10-round call below reads the
  whole history, and so does the re-run test: re-run when a later round lands
  **outside the union of what those entries cover**. Test against coverage, not
  against the unexplained list: that list is a snapshot of what was known at the
  time, so a finding in a genuinely new area appears on neither list, and a
  membership test would skip exactly the re-run it exists for. Brief a re-run
  with the earlier entries and scope it to what fell outside them — unscoped, it
  re-derives the dominant cause already on record and the area that triggered it
  goes unanalyzed.
- **A PR that thrashes is a scoping bug, not a review bug.** Keep the round count
  per PR in the tracking file — compaction loses it otherwise. Rounds that
  *converge* shrink and localize; rounds that **wander** — real high-priority
  findings in a new area each time — say the change's shape is wrong, and more
  fixes only patch a shape that can't hold. Once a PR is past **~10 rounds** and
  still drawing real high-priority findings, treat that as settled: stop fixing
  and pick one — **split** it along the seams the findings cluster on,
  **re-scope** it to the slice that genuinely converged (bank that, hold the
  rest), or **redo** it from a fresh branch. The rounds are the asset either way:
  they're the most thorough review this change will ever get, so write the
  replacement brief *from them* — EVERY `rca <R>:` entry's verdict, cost, and
  trajectory (an earlier `redo` is not retired by a later `keep going` for a
  different area), every unresolved finding, and what the last attempt got wrong
  — and the successor starts where round 10 ended rather than at round 1. Splitting and regrouping is your call (say what you're doing and
  why); dropping promised scope is the owner's — grill them, recommendation
  first.
- **Merge** (squash) only when the three invariants converge. Then unsubscribe,
  and post the PR's **retrospective** (above) — merged is when you know what it
  cost.
- **Flakes:** a known-flaky check (host crash, `Failed: 0`, infra segfault) is a
  re-trigger, not a real failure. But if the task is "get it green," re-kick
  until it is — one red round is not the terminal state. A failure reported for
  a **superseded head** is checked against the current head's run before any
  diagnosis — pull logs only if it reproduces there.
- **Assemble worktree commits from the main (non-worktree) checkout, never the
  agent's worktree.** This applies only to plans that build one shared FEATURE branch
  from several agents' worktrees before its single PR — the PR-to-base merge
  itself always goes through the squash gate above, never a direct push to the
  base. Running `merge`/`push` inside a worktree reports "Everything
  up-to-date" while the feature branch never moves (the worktree has its own
  checked-out branch). Do the rebase in the worktree if needed, then ff-merge
  and push the feature branch from the main checkout — and verify every push by
  re-reading the branch log.

### 4 — Reconcile (staying on top of async work)

- Schedule **self-wakeups as a reconcile loop.** On each fire: poll the open
  PRs' CI, merge whatever's green, launch the next queued item, and nudge any
  stalled agent.
- **Match the delay to what you're waiting for.** A short focused check
  (~5–7 min) to land a PR whose CI is nearly done; a longer heartbeat
  (~25–30 min) as a general backstop. Don't schedule tight polls for work that
  will wake you anyway (agent completions, PR webhooks) — the scheduled fire is
  the backstop for states nothing notifies you about: **CI going green** and
  **mergeability after the base moves**. If a PR falls behind or conflicts once
  another merges, rebase it (or resume its agent to resolve and re-push) so it
  re-runs CI on the new base.
- When a reconcile's framing has gone **stale** (the work moved past what it
  describes), act on current reality, not the stale script. You share context
  across fires, so you always know the true state.
- **Write reconcile prompts as pointers, not snapshots.** In practice every
  backstop fires after the state it describes has moved. Carry the process and
  a pointer to the tracking file ("read it, act on current reality, ignore this
  framing if stale"); keep the state itself in the tracking file only.

### 5 — Complete & hand off

- When the last item merges, the plan is done. Update tracking; close any
  umbrella/tracking issue.
- **Post the plan retrospective** (above), assembled from the tracking file's
  `retro:` lines — unless the run was a single PR, whose own retro already told
  the story.
- **Surface the irreversible tail** (invariant 3) to the user for a go-ahead.
  Prepare everything you safely can first — draft release notes, write the
  account-gated runbook, run read-only safety checks (e.g. a secret scan) — then
  present the decisions crisply and let the user authorize the outward-facing
  actions.
- **Be honest about residuals.** "Mitigated, not closed" with a documented
  reason beats a false "closed." "Already fixed, now locked with a regression
  test" beats inventing work.

## Why this works (the judgment layer)

- **Verify, don't bulldoze.** Issues and bots are frequently stale or wrong.
  Several "open" bugs this pattern was built on turned out already-fixed;
  several bot suggestions were over-reach. Challenge them with evidence — and
  when you override, leave a safety net (defensive handling + a test), so
  you're right whether or not your reasoning was.
- **Test-first is the trust mechanism**, not ceremony. It's how you *know* a
  fix works and a refactor didn't drift, without re-reading everything.
- **One cohesive slice per PR, through the full gate.** Keep each PR focused and
  reviewable — but *finish the job*: land the adjacent tests, docs, and small
  refactors the change genuinely needs rather than splitting them into follow-up
  stubs. What stays out is unrelated *planned* work, not the work that completes
  this one — and defects the review itself surfaces are absorbed on the terms
  in the next bullet: freely when they state a link to the diff, and otherwise
  only as a scope decision you make out loud. The gate itself runs on every PR
  without exception — that
  consistency is how a regression is kept out of a release.
- **Fix what you find; filing is the last resort.** Review rounds surface
  defects the plan never listed. Filing one is cheap, always defensible, and
  always in scope — which is exactly why it becomes the default and the tracker
  grows faster than the fix rate. **Fix it in the PR that found it** — grow the
  PR's scope rather than the tracker, even when the defect is pre-existing —
  provided it states its link to the diff (above). A finding that cannot name
  one is not automatically absorbed: taking it is a **scope decision you make
  out loud**, saying why this PR rather than the cause list, because that is the
  choice that turns a gate into an eleven-round PR when it is made silently.
  File only in extreme cases: the fix is
  its own feature-sized effort (owner-level contract rework needing its own
  differential test surface), or it hinges on a decision only the user can make
  (product or design direction the code cannot settle) — and then say *which*.
  A filed issue also has to earn its keep — it carries a reproducer committed
  as CI-green evidence (a probe-corpus entry where the repo has a mechanism for
  that defect class, a skipped test naming the issue otherwise), not an
  intention.
  **Keep the ledger, because the rule above fails silently.** Every filing is
  defensible *on its own* — that is exactly why the exception gets used a dozen
  times without anyone noticing. Count filings and closures in the tracking
  file. A run that files more than it closes is a failed strategy, not a
  productive one, however good each individual decision looked. When filings
  pull ahead, stop hunting for new defects and re-group what is already open by
  cause — the fix rate only moves when the work items become causes.
- **Your thinking time is cheap; a wrong merge is expensive.** Take the time to
  triage properly rather than rubber-stamping green.

## Environment mapping

This pattern was built against a GitHub-integrated remote environment. Concrete
tool mapping (adapt to whatever you have):

- Delegate → `Agent` (background, `isolation: "worktree"`); resume with
  `SendMessage`.
- Root-cause analysis → `Agent` (background, read-only — it reports rather than
  pushes, so it needs no worktree), with the issue/PR search tools for the prior
  art — `search_issues`, `list_issues`, `search_pull_requests`,
  `pull_request_read` — plus a local `Grep` over `docs/adr/` and `CONTEXT.md`,
  which no issue search reaches.
- Gate → `subscribe_pr_activity`, `request_copilot_review`, `add_issue_comment`
  ("@codex review"), `pull_request_read` (get_reviews / get_review_comments /
  get_check_runs), `add_reply_to_pull_request_comment`, `resolve_review_thread`,
  `merge_pull_request` (squash), `unsubscribe_pr_activity`.
- Reconcile → `send_later` / `ScheduleWakeup` (self-wakeups); agent completions
  and `<github-webhook-activity>` events wake you in between.
- Grill the owner → the `grill-me` skill (plan interrogation) or
  `grill-with-docs` (also challenges the domain vocabulary and updates
  `CONTEXT.md`/ADRs); `AskUserQuestion` where neither is available.
  Recommendation-first, one question at a time, briefed per "Escalate new
  decisions, decide the rest".
- Tracking → a file in your scratchpad directory.

If the review bots, webhooks, or scheduler aren't available, keep the *shape*
(delegate → test-first → verify findings → merge only when clean → hand off the
irreversible tail) and substitute what you have.
