---
name: create-pr
description: Create a pull request that closes one or more issues. Analyse the issue, resolve uncertainties, drive a test-first multi-commit PR through to green CI, then self-review it with inline comments.
---

# Create PR

End-to-end loop: issue → branch → failing tests → incremental commits → green CI → self-review. The completion condition is set in step 2. The skill is **not** done until the self-review in step 12 is posted, even after every check is green.

## 1. Identify the target issue(s)

Issue numbers come from (in priority order):

1. Arguments passed to this skill (`207`, `#207`, `207,209`, `closes 207 and 209`)
2. The user's most recent prompt in the conversation (look for `#NNN`, "issue NNN", "closes NNN", "fix NNN")
3. Linked context (PRD, plan, handoff doc) already loaded into the conversation

Extract **all** issue numbers — a PR may close several. If none can be inferred with confidence, ask the user which issue(s) before proceeding.

## 2. Set the completion goal

Record this completion condition in the environment's durable task state.
Use a goal feature only when the environment permits it. Substitute the
issue numbers from step 1:

```text
/goal PR is open with "Closes #<N>" for every target issue,
every acceptance criterion from the issue body is satisfied,
the full local test suite passes and the tree holds no skipped test,
`gh pr view --json mergeable,mergeStateStatus` reports the PR has no merge conflicts,
and `gh pr checks` shows every required check green.
```

## 3. Fetch and analyse each issue

For every identified issue:

Use the issue read command in `docs/agents/issue-tracker.md` so the result
includes the body and every comment.

Read the full body and every comment. Build a checklist of:

- [ ] What is being asked for (the change)
- [ ] Stated acceptance criteria (explicit checkboxes or implied requirements)
- [ ] Constraints called out in comments (decisions, ADR references, deferred concerns)
- [ ] Files / modules / areas mentioned by name

While you read, cross-reference with the codebase. The issue may be stale, partially done, or use terminology that has drifted. Note any contradictions.

## 4. Resolve uncertainties before coding

If, after reading the issue and exploring the relevant code, any of the following are true:

- The scope is ambiguous (could be solved in radically different ways)
- The issue conflicts with code you can see, or with an ADR
- Acceptance criteria are missing or open-ended
- Multiple issues overlap and the boundary between them is unclear

…then **stop and grill the user**:

- If the project has `CONTEXT.md` / `docs/adr/`, invoke `/grill-with-docs` so the session sharpens domain terms and updates docs inline.
- Otherwise invoke `/grill-me`.

Do not start writing code with unresolved branches in the decision tree. A wrong PR is worse than a delayed one.

If the issue(s) are unambiguous and the path is clear, skip the grill and continue.

## 5. Plan the slices

Sketch the work as a short ordered list of **vertical slices** (tracer bullets — see `/to-tickets` for the vocabulary). Each slice should be one commit's worth of progress that moves the issue toward green.

Confirm the plan with the user in one message before starting. Keep it tight — bullet list, no prose essay.

## 6. Branch

Create a working branch off `main` (or the configured main branch). Naming: `closes-<issue-number>-<kebab-summary>`, e.g. `closes-207-decimal-smt-encoding`. For multi-issue PRs use the lowest issue number plus a topical slug.

## 7. Tests first, multiple commits

Drive the work with `/tdd`. For each slice:

1. **Red commit** — write the failing test(s) for this slice. Commit them, even though they fail. Use a message like `test: add failing test for <behavior> (#NNN)`.
2. **Green commit** — implement the minimal code to pass. Commit with `feat:` / `fix:` / `refactor:` as appropriate, referencing the issue.

A slice blocked on another slice gets its own PR. `CitationIntegrityTests.NoTestProjectCarriesASkipMarker` reddens on a skip marker anywhere in a test project, on a branch exactly as on `main`, so parking the blocked slice in the suite breaks the E2E run this branch has to pass. Land what is ready; file or open the rest separately, and carry the reproducer on the issue (see `AGENTS.md`).

Make **multiple commits**, one per slice. Do not squash locally — the PR history should read like a story of how the issue was solved.

## 8. Verify locally before pushing

Before the first push:

- Run the full relevant test suite (unit + E2E for this project; read the repository's agent instructions for exact commands)
- Confirm `CitationIntegrityTests.NoTestProjectCarriesASkipMarker` is green, so the branch adds no skipped test
- Re-read the acceptance-criteria checklist from step 3 — tick off each item against the actual diff

If anything fails, go back to step 7.

## 9. Open the PR

Push the branch and open the PR with `gh pr create`. The PR body **must** include a `Closes #N` line for every issue the PR resolves (GitHub auto-closes on merge):

```
Closes #207
Closes #209
```

The body follows this repo's PR conventions — see "Pull requests" in `AGENTS.md`: **Problem** first, then **Solution**, both in ASD-STE100 Simplified Technical English, with `trulic` code blocks that show the behaviour. It reflects what was actually built, not the original plan. Include the test-plan checklist.

## 10. Watch CI to green and resolve merge conflicts

After `gh pr create`:

1. `gh pr checks --watch` (or poll `gh pr checks <N>`)
2. If any check fails, fetch the failing job's logs (`gh run view <run-id> --log-failed`), diagnose, fix, commit, push.
3. Check mergeability with `gh pr view <N> --json mergeable,mergeStateStatus`. If `mergeable` is `CONFLICTING` (or `mergeStateStatus` is `DIRTY`), the PR has merge conflicts with the base branch.
4. Repeat until **all** required checks pass and the PR is mergeable.

**Merge conflicts are not done-state.** When conflicts exist:

- Bring the base branch into your branch — rebase your branch onto it (`git fetch origin && git rebase origin/main`), or merge the base branch in (`git merge origin/main`) if the project prefers merge commits.
- Analyse each conflict — do not blindly accept "theirs" or "ours". Read both sides, understand why each change exists, and write the resolution that preserves both intents.
- If a conflict reveals that an acceptance criterion from step 3 is no longer met after rebasing (e.g. base branch removed something the PR depended on), re-run the relevant slices from step 7.
- Re-run the local test suite (step 8) after resolving conflicts before pushing.
- Push and return to watching CI.

A PR with failing CI **or unresolved merge conflicts** is not done. Do not declare the work complete, do not ask the user to merge, and do not move on until both are green.

Paste the final `gh pr checks` table and the mergeability output into your response once everything is clean, and explicitly state the PR URL and the issues closed.

## 11. Final handoff

Once CI is green and the PR is mergeable:

- Post a short message linking the PR, listing the issues it closes, and noting anything the reviewer should pay extra attention to.
- Defects the work uncovered are fixed in this PR — fix what you find; filing is the last resort (see `AGENTS.md`). If something genuinely had to be filed instead — it was its own feature-sized effort, or blocked on a decision only a human can make — link the issue, say which case applied, and confirm it carries committed evidence and an issue type.

## 12. Self-review with inline comments

This is the **last** step, run only after the PR is otherwise done (CI green, mergeable, handoff posted). Review your own PR and leave the reasoning trail a human reviewer needs, anchored to the exact lines it concerns.

Walk the final diff (`gh pr diff <N>`) and collect three kinds of note:

- **Findings** — anything a reviewer should scrutinise: a risky change, a non-obvious edge case, a known-but-acceptable limitation, a spot you're unsure about, a place that needed a workaround.
- **High-level decisions taken automatically** — every design choice you made on the user's behalf without explicit instruction: an architectural split, a chosen algorithm or data structure, a public API shape, a naming convention, a trade-off (perf vs. clarity, scope cut), an assumption about intended behaviour. If you decided it rather than the issue, it belongs here.
- **Other findings during development** — discoveries that don't fit above: pre-existing bugs you noticed (fixed in this PR per fix-what-you-find, or in the rare filed case, which extreme justified it), dead code, surprising behaviour in adjacent modules, drift between the issue and the codebase.

Post everything as **one review** — not a stream of separate reviews, and not a single summary blob. Build it as a pending review, attach every note as its own inline comment anchored to the file and line it refers to, then submit once. Each comment is then an individually resolvable thread, so the reviewer can tick them off one at a time:

1. Create a pending review on the PR.
2. For each note, add an inline comment on the relevant line(s) of the diff. Prefix it so the kind is scannable: `Decision:`, `Finding:`, or `Note:`. State the *why*, not just the *what*. One note per comment — don't bundle several into one.
3. Submit the review as `COMMENT` (do not `APPROVE` your own PR).

A note that genuinely spans the whole PR rather than any one line still gets its own resolvable comment — keep it out of the review summary body so it stays tickable; just don't force a file or line anchor onto it. Prefer a line anchor wherever a note does map to specific code.

Every automatic decision and every finding must end up as a comment on the line that motivated it. A decision made silently and left unexplained is the failure mode this step exists to prevent. Once the review is submitted, the skill is done.
