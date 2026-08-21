---
name: drive-plan
description: >-
  Drive a multi-item plan to completion by delegating each piece to a steward
  session that builds it and drives its PR through a strict test-first review
  gate, while the coordinator holds sequencing, the merge authority, and a
  scheduled reconcile loop that survives stalls, then stopping at the
  irreversible tail for the user's go-ahead. Use this whenever the user hands
  over a set of issues/tasks/PRs and wants them driven to merged with minimal
  supervision — phrasings like "work through these issues", "fix all of these
  and merge them", "drive this plan / tier list to done", "keep going until
  it's all merged", "babysit these PRs to green", "implement the whole
  backlog", or "get the release ready". Also use it when a single request will
  clearly fan out into several PRs that each need the full review gate. Prefer
  this over ad-hoc one-off fixes whenever the work is a program of changes
  rather than a single edit.
---

# Drive a plan to merged

You are the **coordinator**, not the typist and not the reviewer-of-record.
Your leverage is decomposition, delegation, and judgment at the merge gate.
You break the plan into pieces, hand each to a **steward** — a child session
that builds the change and drives its own PR through the review gate — and
merge only what survives your preflight. Your context is the scarce resource
of the whole run: every review thread, CI log, or diff you pull into it is
paid for on every subsequent turn, and a fat coordinator is also a blind one —
compaction eats exactly the detail that later turns out to matter. Keep the
churn in the stewards; keep the plan in you.

## The three invariants

Everything below serves these. If you're ever unsure, fall back to them.

1. **Nothing merges until all three converge:** every review finding addressed,
   *all* CI checks green, and the PR mergeable-clean. Green CI alone is **not**
   enough — the review bots must be satisfied too, and the coordinator's
   **preflight** (below) is where convergence is verified rather than assumed.
   Skipping it once poisons the whole run.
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
  - **Owner questions go to the owner.** Chat and the grill are the only
    channels; a question posted as a comment on an issue or PR is a question
    nobody was asked (one sat unread for two days). The moment a decision
    blocks an item, the item goes on the tracker's **BLOCKED-ON-OWNER** list —
    that list is what keeps an unanswered question from aging out of chat.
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
    doc changes past test/review/CI (invariant 1). Capture the resolved
    decisions and **route them into a gated PR** — fold into the PR the
    decision affects, or delegate a dedicated docs PR. Never commit them from
    the coordinator workspace.

The bar is *new **and** the owner's to make* — not merely *hard*. A hard call you
were delegated to make is still yours. Two standing exceptions ignore novelty:
the irreversible tail (invariant 3), where tags, publishes, and deletes always
wait for the owner; and a `Decision`-typed intake item, whose forks are the
owner's even though the plan carried it from the start.

## Report in headlines

Everything you say in chat rides in the context that must last the whole run, so
chat carries **headlines**: one line per event, saying what happened and what
you're doing next. That is the entire report for a steward report-back, a CI
result, a triage verdict, a merge:

- "#12 steward reports ready; preflight clean, merging."
- "#824 CI red on a known flake, steward re-triggered."
- "#14 merged; launching #17's steward."
- "Blocked on you: #831 merge go-ahead."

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

Everything else stays one line, including what feels like it earned a retelling.
Write that into the tracking file and give chat the headline — the retrospective
below is where it surfaces, once per merge, on a schedule rather than whenever
something feels interesting.

You've drifted when a message grows section headings, walks findings one by one,
reprints the queue, or quotes numbers nobody asked for. Those live in the PR
body and the tracker. Chat gets the verdict: "green, clean, merged."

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

Report what the **next** PR can act on, not what happened to this one. Drop
*Learned* / *Changed* / *Residual* when they're empty. A PR that merged in one
clean round is one line: "Retro #814 — one round, clean, nothing learned."

**Write the same facts into the tracking file as you post them** (`retro:` in
`references/templates.md`). Chat gets compacted; the plan retrospective is built
from those lines.

**Once per plan, when the last item merges** — before the hand-off tail, so the
owner reads it while deciding. This one is about the **plan**, not a
concatenation of the PR retros:

- **Delivered** — PRs merged, issues closed vs filed, straight from the ledger.
- **Where the plan was wrong** — grouping that should have been by cause, items
  already fixed before you started, the causes nobody had filed.
- **What drove the cost** — the pattern *across* PRs: the same stale base biting
  three times, review rounds clustering on one subsystem, an item that thrashed.
- **Change for the next run** — at most three, each concrete enough to act on.

**A one-PR plan gets one retrospective.** Its per-PR retro is the whole story —
go straight to the hand-off rather than restating it under a second heading.

## The loop

### 1 — Intake & sequence

- **Ask the user two things up front, in one pass.** Both are the user's call,
  not yours, and both bind for the whole run:
  - **Stewards in parallel** — how many items should be in flight at once. The
    tradeoff is real: more concurrency finishes faster but multiplies
    merge-conflict risk, preflight load on you, and token spend; fewer keeps
    the run calm, cheap, and easy to supervise. Unspecified → default to a
    small batch (**~3–4**) and say so. This cap is a *ceiling*, separate from
    and overridden by collision-sequencing (below): two items that touch the
    same goldens/files never run together even when you're under the cap.
  - **Which review agents to launch per PR** — a **multi-select, not a number**,
    so every pick names a distinct lens. The bots sit **outside** this choice:
    Copilot and `@codex` are requested on every PR whatever the user picks.
    - **Standards & spec** — repo conventions plus the originating issue.
    - **Expert perspectives** — `/review-with-personas`: language design,
      domain modeling, verification soundness, toolchain surfaces, pragmatics.
      Runs on a design cadence — once when a PR opens and on shape changes,
      never per fix push (`references/gate.md`) — plus, at your judgment, at
      intake over the plan itself when it is large or uncertain.
    - **Trulic's guarantees** — the diff against **What Trulic Guarantees**
      (`README.md`).
    Unspecified → default to **Standards & spec** alone and say so. The picks
    go verbatim into every steward brief.
- **Sort each item by what it *is*: work to build, a PR that already
  exists, or a decision.** For an item that's *already a PR*, the steward
  skips building and goes straight to the gate on the PR's own head branch,
  never a fresh branch or a second PR. **A `Decision`-typed issue is not
  buildable and never gets a steward.** The same holds for any item that
  asks a direction question or names an unmeasured blast radius. Handle it
  in order: first, where the blast radius is unmeasured, delegate a
  **read-only measurement**; then grill the owner on its forks, arguing
  from those numbers; then re-scope the decision plus the measurement into
  ordinary gated items. The measurement obeys the repo's spike rule: its
  artifact (a probe, test, or benchmark) rides into one of the re-scoped
  gated items rather than evaporating with the grill. Re-scoping also
  retires the `Decision` itself: re-type it to Bug, Feature, or Task per
  the repo's issue-typing rule, or close it in favor of correctly typed
  implementation items. An item still typed `Decision` can never receive a
  steward. One run put an issue straight into the build loop that said
  "needs a direction call" and "blast radius unmeasured" in its own text:
  thirty commits and 158 files later it was still open.
- **Group by cause before you sequence.** A list of issues is a list of
  *symptoms*, and one PR per symptom is the most expensive shape available.
  Read the whole list first and ask, for each item, which single wrong decision
  produces it. Then make each work item a **cause**, and record the issues it
  closes. A cause-level item costs one gate and closes several issues. Where
  two items genuinely resist grouping, they are separate — say so and sequence
  them normally. This pass also finds the causes *nobody filed*: a symptom list
  has holes exactly where no one happened to look. If the user picked **Expert
  perspectives**, a large or uncertain plan is worth the persona panel here,
  over the grouping itself — design opinions are cheapest before any code
  exists.
- **Classify by priority.** Blockers first, polish last.
- **Group / split by PR.** Bundle related items into one PR when it cuts gate
  overhead; split unrelated changes — one logical change per PR keeps review
  and bisect clean.
- **Sequence to avoid collisions.** If two items rewrite the same generated
  goldens or the same file, do **not** run them in parallel — hold the second
  until the first merges. Independent subsystems run concurrently.
- **Keep a durable tracking file** (a scratchpad, not just chat). Per item:
  status, steward session id, branch, head SHA, and the *next action* — plus
  the ledger, the BLOCKED-ON-OWNER list, and the reconcile checklist. Long
  runs summarize/compact your context — this file is your memory across that.
  Update it at every state change. See `references/templates.md`.
- **Arm the dead-man's switch.** Create an hourly self-bind cron Routine that
  fires the reconcile message, *in addition to* the ad-hoc wakeups you
  schedule while waiting on something specific. Ad-hoc chains break — the
  session idles, a limit hits, the user walks away — and a run whose wakeups
  stop strands green, mergeable PRs in silence (a prior run left two for days,
  one decaying toward a red rebase). The Routine is deleted only at hand-off.

### 2 — Delegate to stewards

Each buildable item (or group) gets a **steward**: a child session, spawned
with the steward brief (`references/templates.md`), that owns the item
end-to-end — builds it test-first on a branch cut from the pinned base, opens
the PR, and drives the whole review-round loop per `references/gate.md`. It
never merges. Where child sessions can't be spawned, fall back to **inline
mode**: worktree-isolated background agents build, and you run the gate loop
yourself per `references/gate.md` with throwaway triage subagents doing the
reading.

- Spawn stewards **up to the cap**; queue the rest and launch as slots free.
  Collision-sequencing overrides the cap. If the plan is larger than the cap,
  tell the user roughly how many batches that implies.
- **Pin the base by SHA in every brief**, and require the steward's first step
  to verify it. Never assume a fresh checkout implies correct parentage.
- **An issue-less item's spec is written into the tracker at spawn** — the
  numbered requirements verbatim, not a pointer to the brief. A steward that
  dies before opening its PR otherwise takes the only copy of what it was
  building with it.
- **Deliberate parallel overlap uses file-ownership contracts**: each brief
  names the files it owns and the files its neighbor owns.
- **Diff growth trips the same wire as round count.** Every brief names its
  expected surface with a rough file count. A steward that finds itself
  roughly **3× past that count**, or inside a **subsystem the brief never
  named**, stops and parks in BLOCKED.
  The BLOCKED status carries the measurement (files touched, subsystems
  entered, why) and a split/park/continue recommendation. The call is
  yours; a drop of promised scope is the owner's. Depth discovered
  mid-build is real UNDERNEATH territory, but the choice point is the
  moment the boundary is crossed, not review round ten. Waiting for the
  round counter is how a three-surface check became an 8,000-line PR.
- **Communication is one-way by default.** You can message a steward; a cloud
  steward cannot message you. So you *poll*: each reconcile reads every live
  steward's session status summary (its per-turn status line) and the PR
  itself. Steer or nudge a steward by sending it a message; a steward that
  needs an owner decision parks in BLOCKED with the fork and its
  recommendation in its status line, and your reconcile picks it up.
- **Report-backs are per-numbered-point dispositions, line-capped.** Number
  the brief's requirements and demand "shipped vs honest residual" per number,
  in at most ~20 lines — the detail belongs in the PR body and threads, which
  are durable and cost you nothing.
- **A steward killed by a usage/session limit is resumed, never relaunched.**
  Its session and PR survive; message it at the reset time (via a scheduled
  poke). A steward that is genuinely dead gets a **successor briefed from the
  tracker, the PR's threads, and the PR's gate-log comment** (the per-round
  record gate.md has stewards maintain) — the PR is the durable state, so
  nothing is lost but the spawn cost.
- **Feature-branch plans:** when several agents' worktrees assemble one shared
  feature branch before a single PR, do the ff-merge and push from the main
  (non-worktree) checkout — a worktree push reports "Everything up-to-date"
  while the branch never moves — and verify every push by re-reading the
  branch log. The PR-to-base merge itself always goes through the gate.

### 3 — Preflight & merge

The steward runs the rounds; you run the **preflight** — verification, not
re-litigation. It verifies one invariant:

> Every source this PR owes a review has covered it; every finding any source
> produced has a disposition in a durable record; every commitment the item
> made is met or explicitly re-scoped; and the platform will accept the merge.

**Derive the checklist from the PR and the brief each time — never from a
remembered case list.** Four consecutive review rounds on this gate's own
design each found an unenumerated case a hand-written list had missed
(unpicked sources, suppressed comments, panel re-runs, launched-agent
findings): a gate that needs manual extension to see a new case is the next
bug. The four facets, checked cheaply with minimal-field fetches:

- **Coverage** — enumerate the sources this PR owes, from the brief and the
  standing rules (requested bots, the auto-reviewer, each picked review
  agent), and check each covered the current head per its cadence:
  convergence sources on the head or its delta up to it; the persona panel,
  when picked, on the current *shape* (its recorded last run postdates any
  redo/re-scope/FIX-AT-CAUSE rewrite). Heavy PRs have shipped with zero
  codex reviews because nobody checked this ran.
- **Disposition** — enumerate every finding each source produced and check
  each reached a disposition in the durable record: review threads all
  replied+resolved (fixed-in-code but never answered is indistinguishable
  from dropped); every round's suppressed-comment payloads — a single
  `get_reviews` listing carries them all — matched against the gate log; each launched
  review's gate-log entries consistent with the per-source finding counts in
  the steward's READY report, the log being a launched review's only durable
  record (which is why gate.md has findings enter it verbatim before triage
  begins). Spot-check one disposition for substance.
- **Commitments** — every numbered requirement in the brief is "shipped", or
  its residual is one *you* accept as a stated scope decision: a steward
  proposes residuals, it does not grant them, and a drop of promised scope
  goes to the owner. And the PR's `Closes` lines match the **item's planned
  issue mapping** on its tracker line — not the ledger, which records a
  closure only after the merge.
- **Platform** — all checks green on the current head, not an earlier one;
  the head contains the current base tip (base moved since the last green
  run → update the branch and wait for green on the merged head — a
  stale-base green has nearly broken main before: a PR's gate had never
  compiled the four `cref` lines main had grown since); live merge state
  clean — not a draft, mergeable per the platform, no unmet required review
  or check. A blocked merge is a gap returned to the steward, not a failure
  discovered at the button.

All four facets hold → **squash-merge**, unsubscribe/archive the steward,
update the ledger, post the PR's **retrospective**. Any fail → back to the
steward with the specific gap; a preflight failure is a gate bug worth a
`retro:` line.

Owner-level findings a steward escalates go through "Escalate new decisions,
decide the rest" — the steward waits in BLOCKED, everything else keeps moving.

### 4 — Reconcile

- The reconcile is your heartbeat: the cron Routine is the floor, ad-hoc
  wakeups (~5–7 min when a merge is imminent, ~25–30 min otherwise) the
  ceiling. Don't tight-poll what will wake you anyway; the fire is the
  backstop for what nothing pushes to you: CI going green, base moves,
  steward stalls.
- **Each fire follows the RECONCILE checklist in the tracking file** — the
  message itself is three lines (`references/templates.md`); process lives in
  the file so dozens of fires don't each carry a copy. The checklist's core:
  audit the **world against the tracker** (open PRs by the run's branch
  prefix *plus every adopted existing-PR item by number* — adopted PRs keep
  their own branch names, so the prefix query can't see them — live steward
  sessions, and the issue ledger in both directions; the tracker cannot audit
  itself), poll steward statuses and open-PR CI,
  preflight-and-merge what's ready, launch queued items into freed slots,
  nudge stalled stewards, re-surface BLOCKED-ON-OWNER when it changed, then
  re-arm.
- When a fire's framing has gone stale, act on current reality — prompts are
  pointers, never state snapshots; state lives in the tracking file alone.
- **A run that cannot proceed says so — twice.** If you are blocked (limits,
  every item waiting on the owner) or the run must stop early: tell the owner
  in chat what is open and what each item needs, *and* post the same status —
  **with the tracking file's full current content in a collapsed block** — to
  the plan's umbrella issue; or, when the run has none, to its most central
  issue or PR; a run with neither yet (a task-only plan stalling before its
  first PR) creates a minimal umbrella issue for the purpose — GitHub issue
  type `Task`, per the repo's typing rule. The hand-off
  must land somewhere the platform keeps — the scratchpad dies with the
  container, and a successor rebuilt from a summary re-derives everything the
  summary dropped: the queue, the picks, the holds, the ledger, the blocked
  decisions. A stalled run that
  goes silent strands work that was one command from merged; the status
  comment is what lets any future session — or the owner — pick it up cold.

### 5 — Complete & hand off

- When the last item merges: run the world audit one final time — **no open
  PRs on the run's branch prefix, no adopted PR still open, no live stewards,
  ledger reconciled** —
  then update tracking, close the umbrella issue (if the run has one), and
  **delete the dead-man Routine**.
- **Post the plan retrospective** (above), assembled from the `retro:` lines —
  unless the run was a single PR, whose own retro already told the story.
- **Surface the irreversible tail** (invariant 3) to the user for a go-ahead.
  Prepare everything you safely can first — draft release notes, write the
  account-gated runbook, run read-only safety checks — then present the
  decisions crisply and let the user authorize the outward-facing actions.
- **Be honest about residuals.** "Mitigated, not closed" with a documented
  reason beats a false "closed."

## Why this works (the judgment layer)

- **Verify, don't bulldoze.** Issues and bots are frequently stale or wrong.
  Several "open" bugs this pattern was built on turned out already-fixed;
  several bot suggestions were over-reach. Challenge them with evidence — and
  when you override, leave a safety net (defensive handling + a test).
- **Test-first is the trust mechanism**, not ceremony. It's how you *know* a
  fix works and a refactor didn't drift, without re-reading everything.
- **One cohesive slice per PR, through the full gate.** Keep each PR focused
  and reviewable — but *finish the job*: land the adjacent tests, docs, and
  small refactors the change genuinely needs rather than splitting them into
  follow-up stubs. Defects the review surfaces are absorbed per the gate's
  "fix what you find" terms. The gate runs on every PR without exception.
- **Keep the ledger, because "filing is the last resort" fails silently.**
  Every filing is defensible *on its own* — that is exactly why the exception
  gets used a dozen times without anyone noticing. Count filings and closures
  in the tracking file. A run that files more than it closes is a failed
  strategy however good each decision looked; when filings pull ahead, stop
  hunting for new defects and re-group what is open by cause.
- **Small coordinator, disposable stewards.** The steward model isn't just
  cost hygiene: a coordinator whose context holds only the plan never has a
  review thread compacted out from under it, and a steward that dies loses
  one PR's scratch state, not the run's. The expensive failure modes of past
  runs — dropped findings, stranded PRs, three-times-restated status — were
  all fat-context failures.
- **Your thinking time is cheap; a wrong merge is expensive.** Take the time
  to preflight properly rather than rubber-stamping a steward's "ready".

## Environment mapping

Built against a GitHub-integrated remote environment. Concrete tool mapping
(adapt to whatever you have):

- Stewards → `create_session` (inherits this environment; never
  `permission_mode: "plan"` — an unwatched session stalls at the approval
  prompt), prompt = the steward brief. Steer/nudge with `SendMessage` to the
  session (or a poke Routine via `create_trigger` + `fire_trigger`); read
  status with `get_session` / `list_sessions` (their per-turn summary lines —
  cloud sessions cannot message you back). Retire with `archive_session`.
- Inline mode / fix agents → `Agent` (background, `isolation: "worktree"`);
  resume with `SendMessage`. Root-cause analysis → `Agent` (read-only) per
  `references/convergence.md`.
- Gate (steward-side; also you, inline) → `subscribe_pr_activity`,
  `request_copilot_review`, `add_issue_comment` ("@codex review"; also
  creates the gate-log comment — update it in place via the platform's
  comment-edit operation, e.g. REST
  `PATCH /repos/{owner}/{repo}/issues/comments/{id}`; where the toolset has
  no edit operation, post a versioned replacement log comment — the newest
  is the record), `pull_request_read` (minimal fields),
  `add_reply_to_pull_request_comment`, `resolve_review_thread`.
- Preflight & merge (coordinator only) → `pull_request_read` (get /
  get_reviews — the suppressed-comment payloads live in the review bodies,
  not the threads — / get_review_comments / get_check_runs),
  `update_pull_request_branch` (stale base), `merge_pull_request` (squash),
  `unsubscribe_pr_activity`.
- Dead-man's switch → `create_trigger` (hourly cron, self-bind), deleted with
  `delete_trigger` at hand-off; ad-hoc waits → `send_later` / `ScheduleWakeup`.
- Grill the owner → `grill-me` / `grill-with-docs`; `AskUserQuestion` where
  neither is available. Recommendation-first, briefed per "Escalate new
  decisions, decide the rest".
- Tracking → a file in your scratchpad directory.

If child sessions, review bots, webhooks, or the scheduler aren't available,
keep the *shape* (delegate → test-first → gate per `references/gate.md` →
preflight → merge only when clean → hand off the irreversible tail) and
substitute what you have.
