---
name: create-pr
description: Create a pull request that closes one or more issues. Analyse the issue, resolve uncertainties, then drive a test-first multi-commit PR through to green CI.
argument-hint: "issue number(s), e.g. 207 or 207,209"
---

# Create PR

End-to-end loop: issue → branch → failing tests → incremental commits → green CI → merged PR. The completion condition is set in step 2.

## 1. Identify the target issue(s)

Issue numbers come from (in priority order):

1. Arguments passed to this skill (`207`, `#207`, `207,209`, `closes 207 and 209`)
2. The user's most recent prompt in the conversation (look for `#NNN`, "issue NNN", "closes NNN", "fix NNN")
3. Linked context (PRD, plan, handoff doc) already loaded into the conversation

Extract **all** issue numbers — a PR may close several. If none can be inferred with confidence, ask the user which issue(s) before proceeding.

## 2. Set the completion goal

Always set this goal, regardless of how the skill was invoked. Substitute the issue numbers from step 1:

```text
/goal PR is open with "Closes #<N>" for every target issue,
every acceptance criterion from the issue body is satisfied,
the full local test suite passes with no Skip markers added on this branch,
`gh pr view --json mergeable,mergeStateStatus` reports the PR has no merge conflicts,
and `gh pr checks` shows every required check green.
```

## 3. Fetch and analyse each issue

For every identified issue:

```
gh issue view <N> --comments
```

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

Sketch the work as a short ordered list of **vertical slices** (tracer bullets — see `/to-issues` for the vocabulary). Each slice should be one commit's worth of progress that moves the issue toward green.

Confirm the plan with the user in one message before starting. Keep it tight — bullet list, no prose essay.

## 6. Branch

Create a working branch off `main` (or the configured main branch). Naming: `closes-<issue-number>-<kebab-summary>`, e.g. `closes-207-decimal-smt-encoding`. For multi-issue PRs use the lowest issue number plus a topical slug.

## 7. Tests first, multiple commits

Drive the work with `/tdd`. For each slice:

1. **Red commit** — write the failing test(s) for this slice. Commit them, even though they fail. Use a message like `test: add failing test for <behavior> (#NNN)`.
2. **Green commit** — implement the minimal code to pass. Commit with `feat:` / `fix:` / `refactor:` as appropriate, referencing the issue.

Skipping or breaking tests *during development* is fine — mark them `[Fact(Skip = "Requires #NNN: ...")]` (per project convention) if blocked on another slice — but any Skip marker introduced on this branch must be resolved before the PR is ready.

Make **multiple commits**, one per slice. Do not squash locally — the PR history should read like a story of how the issue was solved.

## 8. Verify locally before pushing

Before the first push:

- Run the full relevant test suite (unit + E2E for this project — see `CLAUDE.md` for exact commands)
- Confirm no `Skip = "..."` markers remain that were introduced by this branch and haven't been removed
- Re-read the acceptance-criteria checklist from step 3 — tick off each item against the actual diff

If anything fails, go back to step 7.

## 9. Open the PR

Push the branch and open the PR with `gh pr create`. The PR body **must** include a `Closes #N` line for every issue the PR resolves (GitHub auto-closes on merge):

```
Closes #207
Closes #209
```

The summary should reflect what was actually built, not the original plan. Include the test-plan checklist.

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
- If the work uncovered follow-up issues that were genuinely out of scope, mention them — but per project convention, prefer finishing the job cleanly in this PR over leaving TODO stubs.
