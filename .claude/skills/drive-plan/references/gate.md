# The review gate: the round loop

The per-PR loop between "draft PR open" and "merged": reviews land, the
builder triages and fixes, reviews are re-requested, until a full round
comes back clean; then publish, then CI only. The **builder** runs the loop
for its own PR: it has the branch, the tests, and the threads. The
**coordinator** supplies the reviews (bot requests and launched review
agents), resumes the builder when something lands, and merges after its
preflight; finding content never enters its context. "You" below is the
builder unless marked coordinator.

## When the PR opens

- **It opens as a draft, and stays draft through the rounds.** The
  workflows skip every job on a draft (#848), so a fix push costs the one
  always-on gate job instead of the full matrix. Local suites carry
  correctness between pushes: run the repo's verification bar before every
  push, because no CI will. The docs-drift job and the per-PR mutation
  gate go dark with the rest, so the builder runs both locally before it
  pushes (`templates.md`). When a full round comes back clean, run the
  self-check (below) and mark the PR ready for review; that flip starts
  full CI and ends review. An adopted PR that arrived published stays
  published: its rounds run with full CI on every push, and the same flip
  point applies (once a round is clean, CI only).
- **The coordinator requests the review bots**: a Copilot review plus a
  bare `@codex review` comment; a third bot auto-reviews. A standing rule
  for every PR, even a trivial docs fix; it has failed silently before
  (three heavy PRs shipped with zero codex reviews), and the preflight
  checks it ran.
- **The coordinator launches the review agents the run's picks name**:
  reviewer subagents briefed under the scoping and pinning rules below,
  able to build the branch and run the tests. Each posts its result on the
  PR as one review/comment, findings or an explicit "no findings", naming
  the head and base SHA it compared, so the builder reads every source in
  one place and each finding has a durable record. One agent per pick,
  each its own lens:
  - **Standards & spec** → the repo's own review skill (`/code-review` or
    equivalent): its documented conventions, plus the originating issue
    or, for an issue-less item, the specification the brief designates.
  - **Expert perspectives** → `/review-with-personas`: several specialist
    lenses over one diff.
  - **Trulic's guarantees** → the diff against the rules in **What Trulic
    Guarantees** (`README.md`). A finding per rule the change breaks, and
    nothing else; the rules are the whole scope, which is what keeps it
    from returning an audit. Give it the rules, not a paraphrase.

  A guarantee finding outranks a standards one: a broken guarantee blocks
  the merge however clean the rest of the round is. With nothing picked,
  the bots are the PR's whole review and the rest of the gate is
  unchanged.
- **Two cadences.** Standards & spec and the guarantees check are
  convergence sources: their findings go to zero, and they re-run on every
  fix push alongside the bots. The persona panel is a design review that
  never converges to zero: launch it once when the PR opens, triage its
  output in one pass (diff-linked defects join the fix loop; persona
  conflicts go to the owner or get decided and recorded), and re-launch it
  only when the change's shape changes (redo, re-scope, split, a
  FIX-AT-CAUSE rewrite) or on an explicit ask.

## Rules every launched review runs under

- **Scope every review to the diff.** A reviewer told to find anything
  wrong nearby returns an audit, and an audit's findings are work the
  change cannot absorb. Say in the brief that "no findings" is an
  expected, good outcome. Every accepted finding states its link to the
  diff: the changed line it lives on, or the causal chain from the change
  to the defect. A finding that cannot name its link is a pre-existing
  defect the PR is about to adopt: it goes to BLOCKED-ON-OWNER by
  default, and the PR takes it only as a stated scope decision.
- **Pin the review's base by SHA, never by a ref name.** A stale local
  `main` silently reintroduces every already-merged fix as a "difference
  this PR caused". Name the base SHA in the brief, and require the posted
  review to name the base SHA it actually compared against.
- **A gate has a size, and its runner owns it.** Deriving an axis
  properly has no natural stopping point; one run reached 130,369 lines
  of golden before anyone asked what the product cost. Before a widening,
  ask what it costs and what it buys; when a reviewer shows a pin is
  blind to something, the answer is usually to state the missing
  property, not to pin more text.

## Triaging findings (the builder, each resume)

- **Triage every finding** from every source (threads, posted agent
  reviews, suppressed comments) against the actual code; don't
  reflexively accept a bot's output, and don't reflexively dismiss it
  either:
  - **Real** → a test-first fix, riding in the round's single batch push
    (below).
  - **Noise / over-engineering / false-positive** → reply with a concrete
    rationale (decline a "harden this" with a negative test proving no
    regression); resolve the thread.
  - **Stale premise / already-fixed** → say so with evidence.
  - **Corroboration**, the same thing flagged by two different sources,
    is a strong signal it's real. Fix it.
  - **Owner-level**, one that exposes a new decision (semantics fork,
    breaking-change jump, unforeseen blocker): don't settle it in the
    threads and don't build it. Park it in your report with the fork and
    your recommendation; the coordinator grills the owner and resumes
    you with the answer. The rest of the round proceeds.
- **Read each bot on the channel it actually posts to.** The channels are
  not interchangeable and a bot is not clean because the channel you
  looked at is empty. `@codex` posts its findings as REVIEW THREADS; its
  review BODY is boilerplate ("If Codex has suggestions, it will
  comment…"), so a body-only read reports clean every round no matter
  what it found, and a long run of "clean" rounds is what that looks
  like from the outside. Copilot posts threads AND a
  separate collapsed block, and its headline count ("generated 1
  comment") counts only the threads. So each round, per bot: enumerate
  the threads, then the suppressed block, then read the body — and treat
  a bot as clean only when all three are.
- **Sweep the suppressed bot comments every round.** Copilot reviews
  carry collapsed low-confidence comments that never become threads, so a
  threads-only loop never sees them; across six audited PRs, 61 went
  unread and at least three shipped as real defects. Enumerate them from
  each review's payload (the review bodies, not the threads) and
  disposition every one like a thread finding, in your round report:
  that report is their only durable record. Repetition across rounds is
  corroboration, not noise.
- **Fix what you find; the run files nothing.** A defect the review
  surfaces is fixed in the PR that found it, growing the PR's scope
  rather than a tracker, provided it states its link to the diff. An
  unlinked, feature-sized, or owner-dependent defect goes into your
  report as an owner question; the coordinator parks it on
  BLOCKED-ON-OWNER, and creating an issue for it is the owner's move,
  never yours.

## Comment discipline: say it once

Every disposition is written exactly once: a thread-backed finding's in
the inline reply on its thread; a posted agent review's in a reply on that
review; a suppressed finding's in your round report. Everything else stays
minimal; each extra copy is context someone re-reads forever:

- The PR body describes the change and its test plan; round-by-round
  history lives in the threads and the round reports.
- **Reply, then resolve, never silently.** A thread resolved without a
  reply, or fixed in code and left open, is indistinguishable from a
  dropped one. One line naming the fixing commit is enough.
- Answer a reviewer on their thread; anything for the owner goes into
  your report to the coordinator, never as an issue or PR comment.

## Re-review until every source converges

Reviewing once is not enough. **One push per round**: land every fix the
round's triage produced as a single batch (a push per finding multiplies
every re-review by the finding count; one PR paid fourteen pushes across
seven rounds), then report back and stop. The coordinator re-requests the
bots (bare `@codex review`, nothing appended) and re-launches the
convergence sources scoped at the delta: the commits since the head each
source last reviewed, plus a verdict on whether each of its findings is
actually fixed (the bots re-review the whole head, so full coverage
doesn't ride on the re-launch). The loop keeps running while any source
raises real high/medium concerns; it stops when a full round comes back
clean or with only nit-level comments (reply and resolve those). That
round is the one that publishes the PR. Fixing one finding routinely
exposes an adjacent one, and a concern raised again after a partial fix
is signal, not noise.

Rounds that stop converging: `convergence.md` (same directory, the
coordinator's call). A fourth round still landing real high/medium
findings pauses the fixes for a root-cause-analysis agent; past ~10
rounds the PR is thrashing, so stop fixing and make the
split/re-scope/redo call.

## The self-check, then publish (the builder)

When a full round is clean, check before the flip: every thread and
posted review replied and resolved, every suppressed comment
dispositioned, every review source covered per its cadence (both bots,
the auto-reviewer, each picked convergence source on this head or its
delta; the persona panel, when picked, ran on the current shape), and the
head contains the base tip (update the branch first so full CI runs on
the merged head). Then mark the PR ready for review and report the
**publish head** with the self-check results; the coordinator's preflight
review pass is judged against it.

## After the flip: CI only

- **The coordinator polls the checks** (minimal fields; a failing check's
  log read by a throwaway `model: "sonnet"` subagent that reports the one
  relevant error) and resumes the builder on red.
- **Resumed with a red check, fix it**: test-first when it's a genuine
  bug, a plain fix when it's build or config. The push stays scoped to
  the failing check. Re-kick a known-flaky check (host crash,
  `Failed: 0`, infra segfault) until green; a failure reported for a
  superseded head is checked against the current head's run first.
- **No reviews are requested after the flip**: no bot re-requests, no
  re-launches. An unsolicited late comment gets ordinary triage on your
  next resume (reply and resolve with reasons); a finding that would
  force a substantive change post-publish is an owner question, not
  another round.

Green on the current head hands the PR to the preflight (SKILL.md).
