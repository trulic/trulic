# The review gate — the round loop

The per-PR loop between "PR open" and "ready to merge": bots + review agents →
triage → fix → re-review, until a full round comes back clean. The PR's
**steward** session runs this; in inline mode (small plans, no sessions to
spawn) the coordinator runs it itself. Whoever runs it drives the rounds and
the threads — and **never merges or approves**: the coordinator merges, after
its own preflight.

## When the PR opens

- **Open it as a draft, and stay draft through the rounds.** The workflows
  skip every job on a draft (#848), so a fix push during the rounds costs the
  one always-on gate job instead of the full matrix — the re-run each round
  needs is the reviewers', not CI's. Local suites carry correctness between
  pushes: run the repo's verification bar before every push, because no CI
  will. When a full round comes back clean, mark the PR **ready for review**
  — that flip is what starts full CI — and hold the READY report until CI is
  green on that head. An adopted PR that arrived non-draft stays non-draft:
  flipping someone's open PR to draft is not the steward's call.
- **Subscribe** to its activity and **request the review bots** (a Copilot
  review + a bare `@codex review` comment; a third bot auto-reviews). This is a
  standing rule — every PR, even a trivial docs fix. It has failed silently
  before: one run's three heaviest PRs shipped with zero codex reviews while a
  2-file docs PR got nine, because nothing checked the rule ran. The
  coordinator's preflight now checks it; don't be the gate it catches.
- **Launch the review agents the brief picks** — reviewers *you* spawn, briefed
  by you, able to build the branch and run the repo's tests. Brief each under
  the scoping and pinning rules below. One agent per pick, each its own lens:
  - **Standards & spec** → the repo's own review skill (`/code-review` or
    equivalent): its documented conventions, plus the originating issue — or,
    for an issue-less item, the specification the brief designates (the task
    text or the PR body).
  - **Expert perspectives** → `/review-with-personas` — several specialist
    lenses over one diff.
  - **Trulic's guarantees** → the diff against the rules in **What Trulic
    Guarantees** (`README.md`). It reports a finding per rule the change
    breaks, and nothing else. The rules are the whole scope, which is what
    keeps it from returning an audit. Give it the rules, not a paraphrase.

  A guarantee finding **outranks** a standards one: a broken guarantee blocks
  the merge however clean the rest of the round is. With nothing picked, the
  bots are the PR's whole review and the rest of the gate is unchanged.
- **Two kinds of launched review, two cadences.** Standards & spec and the
  guarantees check are **convergence sources**: they hunt defects, their
  findings go to zero, and they re-run on every fix push alongside the bots.
  The persona panel is a **design review**: it generates perspectives and
  synthesizes their conflicts, so it never converges to zero — re-running it
  per push buys the same opinions on a slightly different diff. Launch it
  **once, when the PR opens**; triage its output in one pass (diff-linked
  defects join the fix loop; persona conflicts go up as owner-level or get
  decided and recorded); then it is done for that PR. Re-launch it only when
  the change's **shape** changes — a redo, re-scope, split, or a FIX-AT-CAUSE
  fix that replaces the approach — or on an explicit ask.

## Rules every review runs under

- **Scope every review to the diff.** A reviewer told to find anything wrong
  *nearby* returns an audit, and an audit's findings become tracker entries
  rather than fixes — the change under review cannot absorb them. Point each
  review at the diff, and say in the brief that **"no findings" is an expected,
  good outcome**, so the reviewer has no incentive to manufacture one. Make
  every accepted finding **state its link to the diff** — the changed line it
  lives on, or the causal chain from the change to the defect. A finding that
  cannot name its link is a pre-existing defect the PR is about to adopt: it
  goes to the cause list by default, and the PR takes it only as a stated
  scope decision.
- **Pin the review's base by SHA, never by a ref name.** A reviewer that
  compares against a local `main` is comparing against whatever that ref last
  fetched, and a stale one silently reintroduces every already-merged fix as a
  "difference this PR caused". Name the base SHA in the brief, and require the
  reviewer to report **the base SHA it actually compared against** — not just
  the head it built.
- **A gate has a size, and its runner owns it.** Deriving an axis properly has
  no natural stopping point — a wider one is always available. Widening the
  axis and strengthening the pin multiply: one run reached 130,369 lines of
  golden before anyone asked what the product cost. Before a widening, ask
  what it costs in lines and what it buys that the current gate misses; when a
  reviewer shows a pin is blind to something, the answer is usually to **state
  the missing property**, not to pin more text.

## Watching CI

- **Poll CI yourself.** The PR-activity subscription wakes you for failures,
  comments, and reviews — a PR *going green* arrives only when you poll. Build
  the poll into your check-ins. While the PR is a draft there is no CI to
  watch beyond the always-on gate job; the poll starts at the
  ready-for-review flip.
- **Poll cheap.** Status polls request the minimal fields the decision needs;
  a failing check's logs are fetched by a throwaway subagent that reports the
  one relevant error, not pasted whole into your context. Never pull the full
  PR diff into your own context — reading the diff is what the review agents
  are for.

## Triaging findings

- **Triage every finding.** Verify against the *actual code* — don't
  reflexively forward a bot's output, and don't reflexively dismiss it either:
  - **Real** → a test-first fix (resume the owning agent so it keeps context;
    on a PR with no owning agent, fix on the PR's own head branch — never a
    new branch or PR). The fix rides in the round's single batch push
    (below), then re-pull the threads.
  - **Noise / over-engineering / false-positive** → reply with a concrete
    rationale; when declining a "harden this" suggestion, back it with a
    negative test proving no regression → resolve the thread.
  - **Stale premise / already-fixed** → say so with evidence (a compile error
    on the supposed repro, a failing test that no longer fails, the merged
    change that already fixed it).
  - **Corroboration** — the same thing flagged by two *different* sources —
    is a strong signal it's real. Fix it.
  - **Owner-level finding** — one that exposes a *new decision* (a semantics
    fork, a scope/breaking-change jump, an unforeseen blocker) → don't settle
    it in the threads. A steward escalates: BLOCKED status, the fork and a
    recommendation in its status report, and waits; the coordinator grills the
    owner.
- **Sweep the suppressed bot comments every round.** Copilot reviews carry
  "suppressed" (collapsed, low-confidence) comments that never become review
  threads, so a threads-only loop never sees them. Across six audited PRs, 61
  of them went unread and at least three shipped as real defects — one a live
  flaky test. Enumerate them from each review's payload and disposition every
  one exactly like a thread finding: fix, decline with a reason, or stale —
  recorded in the round's triage table. Repetition across rounds is
  corroboration, not noise: two of the shipped defects had been repeated in
  six consecutive reviews.
- **Fix what you find; filing is the last resort.** A defect the review
  surfaces is fixed in the PR that found it — grow the PR's scope rather than
  the tracker, even when the defect is pre-existing — provided it states its
  link to the diff. An unlinked finding goes to the coordinator's cause list;
  taking it anyway is a scope decision stated out loud. File only when the fix
  is feature-sized or hinges on an owner decision, and say which; a filed
  issue carries committed evidence (probe or skipped test), never an
  intention.

## Comment discipline — say it once

Every disposition is written exactly once: a thread-backed finding's in the
**inline reply on its thread**; a finding with no thread — suppressed or
launched-agent — has its only disposition in the **gate log**. Everything
else stays minimal, because each extra copy is context some session re-reads
forever:

- Re-review requests are **bare** — `@codex review`, nothing appended. One
  audited PR spent ~1,700 chars per request restating fixes already written in
  the inline replies and again in the PR body: the same content stored three
  times.
- The PR body describes the change and its test plan. Round-by-round history
  lives in the threads and the tracking file, not the body.
- **Reply, then resolve — never silently.** A thread resolved with no reply,
  or fixed in code and left open, is indistinguishable from a dropped one; a
  recovering coordinator (or the owner) has to re-read the code to find out.
  One line naming the fixing commit is enough.
- Answer a reviewer on their thread; everything addressed to the owner goes
  through the coordinator, never as a comment on an issue or PR — a question
  posted to an issue sat unread for two days.

## Re-review until every source converges

Reviewing once is not enough. **One push per round:** land every fix the
round's triage produced as a single batch — a push per finding multiplies
every re-review below by the finding count for nothing (one audited PR paid
the full cycle twice a round, fourteen pushes across seven rounds). Then put
the new head back through **both** paths on their own terms: **re-request the bots** (Copilot +
`@codex`; the auto-reviewer re-runs on the push), and separately **re-launch
the convergence sources** the brief picked — the persona panel sits these
rounds out per its cadence above. Scope a re-launch at the **delta**: the
commits since the head that source last reviewed, plus a verdict on whether
each finding it raised is actually fixed — the bots re-review the whole head
every push, so full coverage does not ride on the re-launch. Keep the loop
running — fix → push → re-review — for as long as *any* source keeps raising
**real high/medium** concerns. Stop only when a full round comes back clean or
with only minor/nit-level comments (reply and resolve those). Fixing one
finding routinely exposes an adjacent one, and a concern raised again after a
partial fix is signal, not noise.

**Rounds that stop converging have their own machinery —
`convergence.md`** (same directory). Two triggers, both read from the
per-round history in the tracking data: a **fourth round** still landing real
high/medium findings pauses the fixes for a root-cause-analysis agent (act on
its verdict, not the round); past **~10 rounds** the PR is thrashing — stop
fixing; the split/re-scope/redo call is the coordinator's.

**Flakes:** a known-flaky check (host crash, `Failed: 0`, infra segfault) is a
re-trigger, not a real failure — but re-kick until green; one red round is not
the terminal state. A failure reported for a superseded head is checked
against the current head's run before any diagnosis.

## The steward's report

After every round, refresh your status line (it is what the coordinator polls)
with: PR #, head SHA, round number, findings open/total, next action.

**Keep the gate log on the PR.** Maintain **one** PR comment (edited in place
where the environment can edit comments; otherwise post a versioned
replacement — the newest log comment is the record), `<details>`-collapsed,
holding the per-round table: source → finding → disposition → fixing
commit. **Findings enter the log verbatim, before
triage begins** — the entry precedes its disposition, which fills in as triage
settles; a finding that never entered the log is invisible to the preflight
and to every successor. Suppressed-comment and launched-agent findings have no
thread of their own, so this log is their only durable record — and your
session is not durable: `convergence.md`'s analyses and any successor steward
read their history from here. A thread-backed finding's row is a one-liner
pointing at its thread (its full disposition lives only in the inline
reply); an unthreaded finding — suppressed or launched-agent — is stored
**in full**, rationale included: this log is its only record, and verbatim
beats compact where nothing else holds the evidence.
Root-cause analyses append an `rca` entry here too, carrying the **full entry
`convergence.md` specifies** — cause, prior art, verdict, covers, uncovered,
cost, trajectory — because the ~10-round replacement brief is built from
those fields.

When a full round is clean, run the **self-check** — every thread
replied+resolved, suppressed comments dispositioned, **every review source
covered per its cadence** (both requested bots, the auto-reviewer, and each
picked convergence source on this head or its delta up to it; the persona
panel, when picked, ran on the current *shape* — its last run must postdate
any redo/re-scope/FIX-AT-CAUSE rewrite), the PR flipped to ready for review
and CI green on the current head, base
tip contained in the head — then report **ready to merge** in at most ~20
lines: head SHA, base SHA verified against, rounds, **per-source reviewed
head, compared base, and finding count** (each bot; each picked convergence
source — a launched reviewer reports the base SHA it actually compared
against, per the pinning rule above; the persona panel's last-run head when
picked — the counts let the coordinator cross-check the gate log), findings
totals by disposition, self-check
results, and residuals **as proposals**: the coordinator accepts a residual
as a stated scope decision or bounces the READY — you do not grant your own.
The detail already lives in the threads and the gate log; do not retell it.
